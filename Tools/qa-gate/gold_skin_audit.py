#!/usr/bin/env python3
"""黄金单皮肤全维审计与自动拼图门禁（Gold Skin Audit & Contact Sheet Generator）。

基于 DeskPetUnity v16.2 ControlServer HTTP 接口，针对单个皮肤自动完成：
  1. 6 机位渲染拼图（front / yaw45 / back / top30 / low22 / face）
  2. 多动作 × 多时间点物理抽帧拼图（检验待机、转身、大幅动作穿模与布料稳定度）
  3. 表情 / 眨眼特写条（face 机位遍历 manifest 声明的 expression presets）
  4. 硬性机检门禁（四角 Alpha=0、0 品红、springClaimOverlap=0、cloth P95 < 2.5ms、
     clothMaterialCompatibilityFailures=0、totalAllocatedMb <= 260MB 硬门禁、
     workingSetMb 观察档（>520MB WARN、>650MB 才 FAIL；OS 缓存抖动不误杀）、可选原包对账 JSON 校验）

用法示例：
  # 启动 DeskPet.exe 并对可露凯婚纱 1105204 执行完整审计
  python Tools/qa-gate/gold_skin_audit.py --character clukay_1105204

  # 复用已运行的 DeskPet.exe 实例，并指定动作与内存红线
  python Tools/qa-gate/gold_skin_audit.py \\
      --character clukay_1105205 \\
      --url http://127.0.0.1:18723 \\
      --clips idle,touch_01,victory \\
      --times 0.15,0.90,1.80 \\
      --max-ws-mb 450

  # 附带原包对账门禁结果（asset_reconcile_gate.py 输出）
  python Tools/qa-gate/gold_skin_audit.py \\
      --character clukay_1105204 \\
      --reconcile-json UserData/gate-reports/reconcile_clukay_1105204.json

  # 无 Unity 环境下的离线自检（验证拼图绘制、像素分析与 JSON 输出）
  python Tools/qa-gate/gold_skin_audit.py --self-test
"""

from __future__ import annotations

import argparse
import json
import math
import socket
import subprocess
import sys
import tempfile
import time
import urllib.error
import urllib.request
from pathlib import Path
from typing import Any, Dict, List, Optional, Sequence, Tuple

from PIL import Image, ImageDraw

SCRIPT_DIR = Path(__file__).resolve().parent
PROJECT_ROOT = SCRIPT_DIR.parent.parent
CORNER_PATCH = 4
READY_TIMEOUT_SEC = 45.0

# 与 CameraFitter.SetPreset(preset, yawDeg, pitchDeg, distance) 严格对齐的 6 机位
SIX_CAMERAS: List[Tuple[str, Dict[str, Any]]] = [
    ("front", {"preset": "front", "yawDeg": 0.0, "pitchDeg": 0.0, "distance": -1.0}),
    ("yaw45", {"preset": "yaw45", "yawDeg": 45.0, "pitchDeg": 0.0, "distance": -1.0}),
    ("back", {"preset": "back", "yawDeg": 180.0, "pitchDeg": 0.0, "distance": -1.0}),
    ("top30", {"preset": "custom", "yawDeg": 0.0, "pitchDeg": 30.0, "distance": -1.0}),
    ("low22", {"preset": "custom", "yawDeg": 0.0, "pitchDeg": -22.0, "distance": -1.0}),
    ("face", {"preset": "face", "yawDeg": 0.0, "pitchDeg": 0.0, "distance": 1.15}),
]


def free_port() -> int:
    with socket.socket() as s:
        s.bind(("127.0.0.1", 0))
        return int(s.getsockname()[1])


def http_get(url: str, timeout: float = 30.0) -> bytes:
    with urllib.request.urlopen(url, timeout=timeout) as resp:
        return resp.read()


def http_get_json(url: str, timeout: float = 30.0) -> Dict[str, Any]:
    return json.loads(http_get(url, timeout=timeout).decode("utf-8"))


def http_post_json(url: str, payload: Dict[str, Any], timeout: float = 65.0) -> Dict[str, Any]:
    data = json.dumps(payload).encode("utf-8")
    req = urllib.request.Request(
        url, data=data, headers={"Content-Type": "application/json"}, method="POST"
    )
    with urllib.request.urlopen(req, timeout=timeout) as resp:
        return json.loads(resp.read().decode("utf-8"))


def wait_ready(base_url: str, timeout_sec: float = READY_TIMEOUT_SEC, proc: Optional[subprocess.Popen] = None) -> bool:
    deadline = time.time() + timeout_sec
    while time.time() < deadline:
        if proc is not None and proc.poll() is not None:
            return False
        try:
            health = http_get_json(f"{base_url}/health", timeout=3.0)
            if health.get("ok") and health.get("ready"):
                return True
        except Exception:
            pass
        time.sleep(0.35)
    return False


def launch_exe(exe: Path, port: int, userdata: Path) -> subprocess.Popen:
    """拉起 DeskPet.exe（参数必须为空格分隔，不能写 --control-port=xxx）。"""
    cmd = [str(exe), "--no-tray", "--control-port", str(port), "--userdata", str(userdata)]
    print(f"[gold-audit] launch: {' '.join(cmd)}")
    return subprocess.Popen(cmd)


def percentile(values: Sequence[float], p: float) -> float:
    if not values:
        return 0.0
    ordered = sorted(float(v) for v in values)
    idx = (len(ordered) - 1) * (p / 100.0)
    lo = int(math.floor(idx))
    hi = int(math.ceil(idx))
    if lo == hi:
        return ordered[lo]
    return ordered[lo] + (ordered[hi] - ordered[lo]) * (idx - lo)


def analyze_png(path: Path, closeup: bool = False) -> Dict[str, Any]:
    """检查透明背景、有效主体像素与品红错误材质像素。
    全身机位要求四角 Alpha 全为 0；特写机位（face/表情）因肩胸自然延伸出底边，校验顶边两角 Alpha=0。"""
    img = Image.open(path).convert("RGBA")
    w, h = img.size
    alpha = img.getchannel("A")
    apx = alpha.load()

    corners: List[float] = []
    for x0, y0 in (
        (0, 0),
        (w - CORNER_PATCH, 0),
        (0, h - CORNER_PATCH),
        (w - CORNER_PATCH, h - CORNER_PATCH),
    ):
        total = 0
        for y in range(y0, y0 + CORNER_PATCH):
            for x in range(x0, x0 + CORNER_PATCH):
                total += apx[x, y]
        corners.append(round(total / float(CORNER_PATCH * CORNER_PATCH), 2))

    cx0, cx1 = int(w * 0.15), int(w * 0.85)
    cy0, cy1 = int(h * 0.08), int(h * 0.92)
    opaque = 0
    semi = 0
    magenta = 0
    sampled = 0
    rgb_px = img.load()
    for y in range(cy0, cy1, 2):
        for x in range(cx0, cx1, 2):
            sampled += 1
            r, g, b, av = rgb_px[x, y]
            if av == 255:
                opaque += 1
                if r >= 250 and g <= 5 and b >= 250:
                    magenta += 1
            elif av > 10:
                semi += 1

    opaque_ratio = round(opaque / float(max(sampled, 1)), 4)
    checked_corners = corners[:2] if closeup else corners
    bg_transparent = all(c == 0.0 for c in checked_corners)
    return {
        "width": w,
        "height": h,
        "cornerAlphaMean": corners,
        "closeupMode": closeup,
        "cornersTransparent": bg_transparent,
        "opaqueSamples": opaque,
        "semiTransparentSamples": semi,
        "opaqueRatio": opaque_ratio,
        "magentaSamples": magenta,
        "ok": bg_transparent and opaque > 100 and magenta == 0,
    }


def make_checkerboard(w: int, h: int, cell: int = 16) -> Image.Image:
    """生成用于检视透明边缘与蕾丝半透排序的灰白棋盘格底图。"""
    bg = Image.new("RGB", (w, h), (210, 214, 220))
    draw = ImageDraw.Draw(bg)
    dark = (176, 182, 192)
    for y in range(0, h, cell):
        for x in range(0, w, cell):
            if ((x // cell) + (y // cell)) % 2 == 1:
                draw.rectangle([x, y, min(x + cell - 1, w - 1), min(y + cell - 1, h - 1)], fill=dark)
    return bg


def build_contact_sheet(
    tiles: Sequence[Tuple[Path, str, bool]],
    out_path: Path,
    cols: int,
    tile_w: int = 420,
    tile_h: int = 580,
    title: str = "",
) -> Path:
    """将多张透明 PNG 叠加棋盘格底图并拼接成带顶栏标签与状态色带的联络表。"""
    if not tiles:
        raise ValueError("tiles must not be empty")

    cols = max(1, min(cols, len(tiles)))
    rows = int(math.ceil(len(tiles) / float(cols)))
    header_h = 44 if title else 0
    label_h = 34
    pad = 12

    sheet_w = cols * tile_w + (cols + 1) * pad
    sheet_h = header_h + rows * (tile_h + label_h) + (rows + 1) * pad
    canvas = Image.new("RGB", (sheet_w, sheet_h), (28, 31, 38))
    draw = ImageDraw.Draw(canvas)

    if title:
        draw.rectangle([0, 0, sheet_w, header_h], fill=(20, 23, 29))
        draw.text((pad, 14), title, fill=(235, 240, 248))

    checker_cache = make_checkerboard(tile_w, tile_h, cell=16)

    for idx, (img_path, label, tile_ok) in enumerate(tiles):
        r = idx // cols
        c = idx % cols
        x0 = pad + c * (tile_w + pad)
        y0 = header_h + pad + r * (tile_h + label_h + pad)

        bar_color = (34, 102, 68) if tile_ok else (168, 42, 42)
        draw.rectangle([x0, y0, x0 + tile_w, y0 + label_h], fill=bar_color)
        draw.text((x0 + 10, y0 + 10), label[:62], fill=(255, 255, 255))

        fg = Image.open(img_path).convert("RGBA")
        fg.thumbnail((tile_w, tile_h), Image.Resampling.LANCZOS)
        tile_bg = checker_cache.copy()
        ox = (tile_w - fg.width) // 2
        oy = (tile_h - fg.height) // 2
        tile_bg.paste(fg, (ox, oy), fg)
        canvas.paste(tile_bg, (x0, y0 + label_h))

    out_path.parent.mkdir(parents=True, exist_ok=True)
    canvas.save(out_path, format="PNG")
    return out_path


def find_manifest(userdata: Path, char_id: str) -> Optional[Dict[str, Any]]:
    chars_dir = userdata / "Characters"
    if not chars_dir.exists():
        return None
    for mf in chars_dir.rglob("pet.manifest.json"):
        try:
            data = json.loads(mf.read_text(encoding="utf-8-sig"))
        except Exception:
            continue
        if data.get("id") == char_id:
            return data
    return None


def discover_clips(manifest: Optional[Dict[str, Any]], max_clips: int = 3) -> List[str]:
    """从 manifest 自动挑选最具代表性的 3 个动作（待机 + 转身/互动 + 大幅/高抬腿）。"""
    if not manifest:
        return []
    anim = manifest.get("animation") or {}
    clips_cfg = anim.get("clips") or anim.get("actions") or []
    names: List[str] = []
    default_idle = anim.get("defaultIdle")
    if isinstance(default_idle, str) and default_idle.strip():
        names.append(default_idle.strip())
    for item in clips_cfg:
        if isinstance(item, str):
            names.append(item)
        elif isinstance(item, dict):
            n = item.get("clip") or item.get("name") or item.get("id")
            if n:
                names.append(str(n))
    # 去重保持顺序
    seen = set()
    uniq = [n for n in names if not (n in seen or seen.add(n))]
    if len(uniq) <= max_clips:
        return uniq

    chosen: List[str] = []
    # 1. 优先选 1 个 idle
    for n in uniq:
        if "idle" in n.lower() or "stand" in n.lower():
            chosen.append(n)
            break
    # 2. 再选 1 个转身/环顾/伸展/胜利类动作
    for kw in ("around", "turn", "stretch", "victory", "win", "touch", "show"):
        if len(chosen) >= min(2, max_clips):
            break
        for n in uniq:
            if kw in n.lower() and n not in chosen:
                chosen.append(n)
                break
    # 3. 再选大幅/高抬腿/技能类高危物理动作
    for kw in ("climb", "jump", "skill", "attack", "run", "touch", "victory", "show"):
        for n in uniq:
            if len(chosen) >= max_clips:
                break
            if kw in n.lower() and n not in chosen:
                chosen.append(n)
                break
    for n in uniq:
        if len(chosen) >= max_clips:
            break
        if n not in chosen:
            chosen.append(n)
    return chosen[:max_clips]


def discover_expressions(manifest: Optional[Dict[str, Any]], max_exprs: int = 6) -> List[str]:
    if not manifest:
        return []
    expr = manifest.get("expression") or {}
    presets = expr.get("presets")
    if isinstance(presets, dict):
        return list(presets.keys())[:max_exprs]
    if isinstance(presets, list):
        out: List[str] = []
        for item in presets:
            if isinstance(item, str):
                out.append(item)
            elif isinstance(item, dict) and item.get("name"):
                out.append(str(item["name"]))
        return out[:max_exprs]
    return []


def capture_png(base_url: str, out_path: Path, width: int, height: int) -> Path:
    data = http_get(f"{base_url}/capture.png?width={width}&height={height}", timeout=30.0)
    out_path.parent.mkdir(parents=True, exist_ok=True)
    out_path.write_bytes(data)
    return out_path


def run_self_test() -> int:
    """无 DeskPet.exe 的离线自检：生成模拟透明 PNG 并验证像素分析 + 拼图生成。"""
    with tempfile.TemporaryDirectory() as tmp:
        tmp_dir = Path(tmp)
        tiles: List[Tuple[Path, str, bool]] = []
        colors = [
            ("front", (90, 150, 220, 255)),
            ("yaw45", (110, 170, 200, 255)),
            ("back", (130, 140, 210, 255)),
            ("top30", (100, 180, 160, 255)),
            ("low22", (150, 130, 200, 255)),
            ("face", (235, 200, 185, 255)),
        ]
        for name, rgba in colors:
            p = tmp_dir / f"{name}.png"
            im = Image.new("RGBA", (360, 512), (0, 0, 0, 0))
            d = ImageDraw.Draw(im)
            d.ellipse([90, 80, 270, 440], fill=rgba)
            im.save(p, format="PNG")
            stats = analyze_png(p)
            assert stats["ok"], f"self-test analyze_png failed on {name}: {stats}"
            tiles.append((p, f"{name} | opaque={stats['opaqueRatio']*100:.1f}%", stats["ok"]))

        sheet = build_contact_sheet(
            tiles, tmp_dir / "self_test_6cam.png", cols=3, title="SELF-TEST 6-CAMERA SHEET"
        )
        assert sheet.exists() and sheet.stat().st_size > 1000
        print(f"[self-test] PASS: 6 tiles analyzed & stitched -> {sheet.name} ({sheet.stat().st_size} B)")
    return 0


def parse_csv_list(raw: str) -> List[str]:
    return [x.strip() for x in raw.split(",") if x.strip()]


def main() -> int:
    parser = argparse.ArgumentParser(description="黄金单皮肤全维审计与 6 机位/动作抽帧拼图工具")
    parser.add_argument("--character", help="目标角色 ID（如 clukay_1105204）")
    parser.add_argument("--exe", default=str(PROJECT_ROOT / "Builds" / "DeskPet.exe"), help="DeskPet.exe 路径")
    parser.add_argument("--userdata", default=str(PROJECT_ROOT / "UserData"), help="UserData 目录")
    parser.add_argument("--url", default="", help="复用已运行的 ControlServer URL（如 http://127.0.0.1:18723）")
    parser.add_argument("--out-dir", default="", help="输出目录（默认 UserData/gate-reports/gold-<character>）")
    parser.add_argument("--width", type=int, default=720, help="单张截屏宽度（默认 720）")
    parser.add_argument("--height", type=int, default=1024, help="单张截屏高度（默认 1024）")
    parser.add_argument("--clips", default="", help="逗号分隔的动作名列表（留空则自动从 manifest 选最多 3 个）")
    parser.add_argument("--times", default="0.15,0.85,1.65", help="每个动作的抽帧时间点（秒），默认 0.15,0.85,1.65")
    parser.add_argument("--expressions", default="", help="逗号分隔的表情 preset 列表（留空则从 manifest 自动读取）")
    parser.add_argument("--settle-steps", type=int, default=18, help="动作抽帧前确定性物理步进帧数（默认 18）")
    parser.add_argument("--face-distance", type=float, default=1.15, help="face 特写机位距离（米，默认 1.15，兼顾全脸清晰与四角透明）")
    parser.add_argument("--max-cloth-p95-ms", type=float, default=2.5, help="XPBD 布料 P95 耗时红线（默认 2.5ms）")
    parser.add_argument("--max-total-alloc-mb", type=float, default=260.0, help="Unity totalAllocatedMb 硬红线（默认 260MB，无 OS 抖动）")
    parser.add_argument("--ws-warn-mb", type=float, default=520.0, help="WorkingSet 观察阈值（超过仅 WARN，默认 520MB）")
    parser.add_argument("--ws-hard-mb", type=float, default=650.0, help="WorkingSet 极端熔断阈值（超过 FAIL，默认 650MB）")
    parser.add_argument("--reconcile-json", default="", help="可选：asset_reconcile_gate.py 生成的对账报告路径")
    parser.add_argument("--self-test", action="store_true", help="运行离线自检（无需 DeskPet.exe）")
    args = parser.parse_args()

    if args.self_test:
        return run_self_test()

    if not args.character:
        parser.error("必须指定 --character <id>（或使用 --self-test）")

    userdata = Path(args.userdata).resolve()
    out_dir = Path(args.out_dir).resolve() if args.out_dir else (userdata / "gate-reports" / f"gold-{args.character}")
    raw_dir = out_dir / "frames"
    raw_dir.mkdir(parents=True, exist_ok=True)

    manifest = find_manifest(userdata, args.character)
    clips = parse_csv_list(args.clips) if args.clips else discover_clips(manifest, max_clips=3)
    times = [float(t) for t in parse_csv_list(args.times)]
    expressions = parse_csv_list(args.expressions) if args.expressions else discover_expressions(manifest, max_exprs=6)

    proc: Optional[subprocess.Popen] = None
    if args.url:
        base_url = args.url.rstrip("/")
    else:
        exe = Path(args.exe).resolve()
        if not exe.exists():
            print(f"[gold-audit] ERROR: DeskPet.exe not found at {exe}", file=sys.stderr)
            return 2
        port = free_port()
        base_url = f"http://127.0.0.1:{port}"
        proc = launch_exe(exe, port, userdata)

    report: Dict[str, Any] = {
        "characterId": args.character,
        "timestamp": time.strftime("%Y-%m-%d %H:%M:%S"),
        "gates": {},
        "cameras": {},
        "actions": [],
        "expressions": [],
        "warnings": [],
        "failures": [],
        "artifacts": {},
        "ok": False,
    }

    try:
        if not wait_ready(base_url, proc=proc):
            raise RuntimeError(f"DeskPet ControlServer not ready at {base_url}")

        # 1. 加载目标角色
        print(f"[gold-audit] loading character '{args.character}'...")
        load_res = http_post_json(
            f"{base_url}/character/load", {"id": args.character, "forceReload": True}, timeout=65.0
        )
        if not load_res.get("ok"):
            raise RuntimeError(f"/character/load failed: {load_res}")

        # 预热 1.5 秒让首帧与物理收敛
        time.sleep(1.5)
        base_tel = http_get_json(f"{base_url}/telemetry")
        report["telemetryInitial"] = {
            "activeCharacterId": base_tel.get("activeCharacterId"),
            "activeClip": base_tel.get("activeClip"),
            "workingSetMb": base_tel.get("workingSetMb"),
            "peakWorkingSetMb": base_tel.get("peakWorkingSetMb"),
            "totalAllocatedMb": base_tel.get("totalAllocatedMb"),
            "graphicsDriverMb": base_tel.get("graphicsDriverMb"),
            "fpsAvg": base_tel.get("fpsAvg"),
            "springChains": base_tel.get("springChains"),
            "springClaimOverlap": base_tel.get("springClaimOverlap"),
            "clothParticles": base_tel.get("clothParticles"),
            "clothMaterialCompatibilityFailures": base_tel.get("clothMaterialCompatibilityFailures"),
        }

        # 2. 6 机位静态渲染截屏 + 拼图
        print("[gold-audit] capturing 6-camera views...")
        cameras = [
            (name, {**cmd, "distance": args.face_distance} if name == "face" else dict(cmd))
            for name, cmd in SIX_CAMERAS
        ]
        face_cam_cmd = cameras[5][1]
        cam_tiles: List[Tuple[Path, str, bool]] = []
        cam_all_ok = True
        for cam_name, cam_cmd in cameras:
            http_post_json(f"{base_url}/camera/set", cam_cmd)
            time.sleep(0.25)
            png_path = capture_png(base_url, raw_dir / f"cam_{cam_name}.png", args.width, args.height)
            stats = analyze_png(png_path, closeup=(cam_name == "face"))
            report["cameras"][cam_name] = stats
            cam_all_ok = cam_all_ok and stats["ok"]
            label = f"{cam_name} | opq={stats['opaqueRatio']*100:.1f}% mag={stats['magentaSamples']}"
            cam_tiles.append((png_path, label, stats["ok"]))
            if not stats["ok"]:
                report["failures"].append(f"camera:{cam_name} failed PNG check ({stats})")

        cam_sheet = build_contact_sheet(
            cam_tiles,
            out_dir / f"{args.character}_6cam_sheet.png",
            cols=3,
            title=f"GOLD 6-CAM | {args.character} | WS={base_tel.get('workingSetMb')}MB",
        )
        report["artifacts"]["sixCamSheet"] = str(cam_sheet)

        # 3. 动作 × 时间点物理抽帧拼图
        action_tiles: List[Tuple[Path, str, bool]] = []
        cloth_samples_all: List[float] = []
        if not clips and base_tel.get("activeClip"):
            clips = [str(base_tel["activeClip"])]

        if clips:
            print(f"[gold-audit] capturing action keyframes for clips={clips} at times={times}...")
            http_post_json(f"{base_url}/camera/set", SIX_CAMERAS[0][1])  # front
            for clip_name in clips:
                try:
                    http_post_json(f"{base_url}/anim/play", {"clip": clip_name, "loop": True})
                except Exception as ex:
                    report["warnings"].append(f"clip '{clip_name}' play failed: {ex}")
                    continue

                for t_sec in times:
                    http_post_json(f"{base_url}/physics/control", {"frozen": True, "steps": 0, "dt": 1.0 / 60.0})
                    http_post_json(f"{base_url}/anim/seek", {"timeSec": t_sec})
                    http_post_json(
                        f"{base_url}/physics/control",
                        {"frozen": True, "steps": args.settle_steps, "dt": 1.0 / 60.0},
                    )
                    time.sleep(0.15)
                    tel = http_get_json(f"{base_url}/telemetry")
                    samples = tel.get("clothStepSamplesMs") or []
                    cloth_samples_all.extend(float(s) for s in samples)

                    safe_clip = "".join(ch if ch.isalnum() or ch in "-_" else "_" for ch in clip_name)
                    png_path = capture_png(
                        base_url, raw_dir / f"act_{safe_clip}_{t_sec:.2f}s.png", args.width, args.height
                    )
                    stats = analyze_png(png_path)
                    rec = {
                        "clip": clip_name,
                        "timeSec": t_sec,
                        "png": stats,
                        "clothStepMs": tel.get("clothStepMs"),
                        "clothCollisionHits": tel.get("clothCollisionHits"),
                    }
                    report["actions"].append(rec)
                    label = f"{clip_name} @ {t_sec:.2f}s | hits={tel.get('clothCollisionHits', 0)}"
                    action_tiles.append((png_path, label, stats["ok"]))
                    if not stats["ok"]:
                        report["failures"].append(f"action:{clip_name}@{t_sec:.2f}s failed PNG check")

            # 恢复物理非冻结态
            http_post_json(f"{base_url}/physics/control", {"frozen": False, "steps": 0, "dt": 1.0 / 60.0})

            if action_tiles:
                act_sheet = build_contact_sheet(
                    action_tiles,
                    out_dir / f"{args.character}_action_sheet.png",
                    cols=len(times),
                    title=f"GOLD ACTIONS | {args.character} | settle={args.settle_steps}f",
                )
                report["artifacts"]["actionSheet"] = str(act_sheet)

        # 4. 表情 / 眨眼特写条（先复位到默认待机直立姿态，再切 face 机位）
        expr_tiles: List[Tuple[Path, str, bool]] = []
        if expressions:
            idle_clip = (
                (manifest or {}).get("animation", {}).get("defaultIdle")
                or base_tel.get("activeClip")
                or (clips[0] if clips else "")
            )
            if idle_clip:
                try:
                    http_post_json(f"{base_url}/anim/play", {"clip": idle_clip, "loop": True})
                    http_post_json(f"{base_url}/physics/control", {"frozen": True, "steps": 0, "dt": 1.0 / 60.0})
                    http_post_json(f"{base_url}/anim/seek", {"timeSec": 0.15})
                    http_post_json(f"{base_url}/physics/control", {"frozen": True, "steps": 12, "dt": 1.0 / 60.0})
                    http_post_json(f"{base_url}/physics/control", {"frozen": False, "steps": 0, "dt": 1.0 / 60.0})
                    time.sleep(0.25)
                except Exception as ex:
                    report["warnings"].append(f"reset to idle '{idle_clip}' before expressions failed: {ex}")
            print(f"[gold-audit] capturing expression presets={expressions}...")
            http_post_json(f"{base_url}/camera/set", face_cam_cmd)  # face
            time.sleep(0.25)
            for preset in expressions:
                try:
                    http_post_json(f"{base_url}/expression/set", {"preset": preset, "weight": 1.0})
                    time.sleep(0.18)
                    safe_p = "".join(ch if ch.isalnum() or ch in "-_" else "_" for ch in preset)
                    png_path = capture_png(base_url, raw_dir / f"expr_{safe_p}.png", args.width, args.height)
                    stats = analyze_png(png_path, closeup=True)
                    report["expressions"].append({"preset": preset, "png": stats})
                    expr_tiles.append((png_path, f"expr: {preset}", stats["ok"]))
                    if not stats["ok"]:
                        report["failures"].append(f"expression:{preset} failed PNG check ({stats})")
                except Exception as ex:
                    report["warnings"].append(f"expression '{preset}' failed: {ex}")
            # 切回 neutral 保持终态干净
            try:
                http_post_json(f"{base_url}/expression/set", {"preset": "neutral", "weight": 1.0})
            except Exception:
                pass
            if expr_tiles:
                expr_sheet = build_contact_sheet(
                    expr_tiles,
                    out_dir / f"{args.character}_expr_sheet.png",
                    cols=min(3, len(expr_tiles)),
                    title=f"GOLD EXPRESSIONS | {args.character}",
                )
                report["artifacts"]["expressionSheet"] = str(expr_sheet)

        # 5. 汇总终态 Telemetry 与 5 大硬门禁判分
        time.sleep(0.4)
        final_tel = http_get_json(f"{base_url}/telemetry")
        if final_tel.get("clothStepSamplesMs"):
            cloth_samples_all.extend(float(s) for s in final_tel["clothStepSamplesMs"])

        cloth_p95 = round(percentile(cloth_samples_all, 95.0), 3) if cloth_samples_all else 0.0
        ws_mb = float(final_tel.get("workingSetMb") or 0.0)
        overlap = int(final_tel.get("springClaimOverlap") or 0)
        cloth_mat_fail = int(final_tel.get("clothMaterialCompatibilityFailures") or 0)

        # 可选：检验原包对账报告
        reconcile_ok = True
        if args.reconcile_json:
            rec_path = Path(args.reconcile_json)
            if not rec_path.exists():
                reconcile_ok = False
                report["failures"].append(f"reconcile JSON not found: {rec_path}")
            else:
                rec_data = json.loads(rec_path.read_text(encoding="utf-8-sig"))
                reconcile_ok = bool(rec_data.get("ok") or rec_data.get("passed"))
                if not reconcile_ok:
                    report["failures"].append(f"asset_reconcile_gate failed in {rec_path}")

        if overlap != 0:
            report["failures"].append(f"springClaimOverlap={overlap} (expected 0)")
        if cloth_mat_fail != 0:
            report["failures"].append(f"clothMaterialCompatibilityFailures={cloth_mat_fail} (expected 0)")
        if cloth_samples_all and cloth_p95 > args.max_cloth_p95_ms:
            report["failures"].append(f"clothP95Ms={cloth_p95} > {args.max_cloth_p95_ms}ms")

        # P2-pre 云端裁断（2026-12-15）：内存门禁改双口径。
        # 硬门禁 = Unity totalAllocatedMb <= 260MB（无 OS 抖动，对贴图未压缩/资源泄漏敏感）；
        # workingSetMb 是 Windows 驻留页 + D3D11 驱动文件缓存的观察值（同资产可 ±70MB 漂移）→
        # >520MB 仅 WARN、>650MB 才极端熔断 FAIL。
        total_alloc_mb = float(final_tel.get("totalAllocatedMb") or 0.0)
        alloc_ok = total_alloc_mb <= args.max_total_alloc_mb
        if not alloc_ok:
            report["failures"].append(f"totalAllocatedMb={total_alloc_mb} > {args.max_total_alloc_mb}MB")
        ws_hard_fail = ws_mb > args.ws_hard_mb
        ws_warn = (not ws_hard_fail) and ws_mb > args.ws_warn_mb
        if ws_hard_fail:
            report["failures"].append(f"workingSetMb={ws_mb} > {args.ws_hard_mb}MB (extreme)")
        elif ws_warn:
            report["warnings"].append(f"workingSetMb={ws_mb} > {args.ws_warn_mb}MB (observation only)")

        report["gates"] = {
            "A_assetReconcile": reconcile_ok if args.reconcile_json else "skipped",
            "B_sixCameraRender": cam_all_ok,
            "C_actionsCaptured": len(report["actions"]),
            "C_expressionsCaptured": len(report["expressions"]),
            "D_springClaimOverlapZero": overlap == 0,
            "D_clothMaterialCompatZero": cloth_mat_fail == 0,
            "D_clothP95Ms": cloth_p95,
            "D_clothP95Pass": (not cloth_samples_all) or (cloth_p95 <= args.max_cloth_p95_ms),
            "E_totalAllocatedMb": total_alloc_mb,
            "E_totalAllocatedPass": alloc_ok,
            "E_workingSetMb": ws_mb,
            "E_workingSetPass": not ws_hard_fail,
            "E_workingSetWarn": ws_warn,
        }
        report["ok"] = len(report["failures"]) == 0

    finally:
        if proc is not None and proc.poll() is None:
            proc.terminate()
            try:
                proc.wait(timeout=5.0)
            except subprocess.TimeoutExpired:
                proc.kill()

    report_path = out_dir / f"{args.character}_gold_audit.json"
    report_path.write_text(json.dumps(report, indent=2, ensure_ascii=False), encoding="utf-8")
    print(f"\n[gold-audit] Report -> {report_path}")
    for k, v in report["artifacts"].items():
        print(f"[gold-audit] Sheet ({k}) -> {v}")
    print(f"[gold-audit] RESULT: {'PASS' if report['ok'] else 'FAIL'} (failures={len(report['failures'])}, warnings={len(report['warnings'])})")
    for f in report["failures"]:
        print(f"  [FAIL] {f}")
    for w in report["warnings"]:
        print(f"  [WARN] {w}")
    return 0 if report["ok"] else 1


if __name__ == "__main__":
    raise SystemExit(main())
