#!/usr/bin/env python3
"""Phase 2 冻帧布料 A/B 对比门禁（T2.4）。

在指定动画时间点冻帧（/anim/seek），分别以 cloth=true 与 cloth=false 抓图，
校验：
  1. clothParticles > 0（确实挂载了 XPBD 布料）
  2. springClaimOverlap == 0（无 SpringBone 与 XPBD 骨骼冲突）
  3. clothStepMs <= 2.5 ms（Burst 性能红线）
  4. A/B 两张图在像素上存在有效布料位移差异（防止空转）
并输出并排对比图与 UserData/gate-reports/phase2-cloth-ab.json。
"""

import argparse
import json
import socket
import subprocess
import time
import math
import urllib.request
from pathlib import Path

from PIL import Image, ImageChops, ImageDraw

SCRIPT_DIR = Path(__file__).resolve().parent
PROJECT_ROOT = SCRIPT_DIR.parent.parent
READY_TIMEOUT_SEC = 40.0


def free_port() -> int:
    s = socket.socket()
    s.bind(("127.0.0.1", 0))
    port = s.getsockname()[1]
    s.close()
    return port


def http_get(url: str, timeout: float = 30.0) -> bytes:
    with urllib.request.urlopen(url, timeout=timeout) as r:
        return r.read()


def get_json(url: str, timeout: float = 30.0) -> dict:
    return json.loads(http_get(url, timeout=timeout).decode("utf-8"))


def post_json(url: str, payload: dict, timeout: float = 65.0) -> dict:
    data = json.dumps(payload).encode("utf-8")
    req = urllib.request.Request(
        url, data=data, headers={"Content-Type": "application/json"}, method="POST"
    )
    with urllib.request.urlopen(req, timeout=timeout) as r:
        return json.loads(r.read().decode("utf-8"))


def wait_ready(base_url: str, timeout_sec: float = READY_TIMEOUT_SEC, proc=None) -> bool:
    """轮询 /health 直到就绪；传入 proc 时进程提前退出会立即返回 False。"""
    deadline = time.time() + timeout_sec
    while time.time() < deadline:
        if proc is not None and proc.poll() is not None:
            return False
        try:
            h = get_json(f"{base_url}/health", timeout=3.0)
            if h.get("ok") and h.get("ready"):
                return True
        except Exception:
            pass
        time.sleep(0.35)
    return False


def launch_exe(exe: Path, port: int, userdata: Path) -> "subprocess.Popen":
    """拉起 DeskPet.exe。

    AppConfig.cs 只识别空格分隔的参数（`--control-port 18723` / `--userdata <dir>`），
写成 `--control-port=18723` 会被静默忽略 → 控制端口不启动 → 门禁必然超时。
    """
    cmd = [str(exe), "--no-tray", "--control-port", str(port), "--userdata", str(userdata)]
    print(f"[gate] launch: {' '.join(cmd)}")
    return subprocess.Popen(cmd)


def count_diff_pixels(diff: "Image.Image", threshold: int = 12) -> int:
    """统计 RGBA 四通道差值之和 > threshold 的像素数。

    Pillow 12 起 `Image.getdata()` 已弃用（Pillow 14 移除），优先走
    `get_flattened_data()`（Pillow >= 12），旧版本回退 `getdata()`。
    """
    getter = getattr(diff, "get_flattened_data", None) or diff.getdata
    count = 0
    for px in getter():
        if px[0] + px[1] + px[2] + px[3] > threshold:
            count += 1
    return count


def write_report(path: Path, report: dict) -> None:
    path.parent.mkdir(parents=True, exist_ok=True)
    path.write_text(json.dumps(report, indent=2, ensure_ascii=False), encoding="utf-8")
    print(f"Cloth A/B gate -> {path} (ok={report['ok']}, diffPx={report['diffPixels']})")


def main() -> int:
    ap = argparse.ArgumentParser(description="Frozen-frame cloth A/B comparison gate (T2.4)")
    ap.add_argument("--character", required=True, help="角色 ID")
    ap.add_argument("--clip", default="", help="可选：切换指定动作后再冻帧（如 Climb / MoveOverCover）")
    ap.add_argument("--seek", type=float, default=0.5, help="冻帧时间（秒）")
    ap.add_argument("--exe", default=str(PROJECT_ROOT / "Builds" / "DeskPet.exe"))
    ap.add_argument("--userdata", default=str(PROJECT_ROOT / "UserData"))
    ap.add_argument("--out", default=str(PROJECT_ROOT / "UserData" / "gate-reports"))
    ap.add_argument("--max-step-ms", type=float, default=2.5)
    ap.add_argument("--physics-steps", type=int, default=90,
                    help="冻结物理后以 1/60s 固定步长推进的步数（确定性 A/B 用）")
    args = ap.parse_args()

    out_dir = Path(args.out).resolve()
    out_dir.mkdir(parents=True, exist_ok=True)
    report_path = out_dir / "phase2-cloth-ab.json"
    report = {
        "ok": False,
        "character": args.character,
        "seekSec": args.seek,
        "diffPixels": 0,
        "diffRatio": 0.0,
        "checks": {},
        "telemetryOn": {},
        "telemetryOff": {},
        "error": "",
    }

    def finish(ok: bool, error: str = "") -> int:
        report["ok"] = ok
        report["error"] = error
        write_report(report_path, report)
        return 0 if ok else 1

    if args.seek < 0:
        return finish(False, "--seek must be >= 0")

    exe = Path(args.exe).resolve()
    if not exe.is_file():
        return finish(False, f"Executable not found: {exe}")

    port = free_port()
    base_url = f"http://127.0.0.1:{port}"
    report["port"] = port
    proc = launch_exe(exe, port, Path(args.userdata).resolve())
    png_on = out_dir / f"cloth_ab_{args.character}_on.png"
    png_off = out_dir / f"cloth_ab_{args.character}_off.png"

    try:
        if not wait_ready(base_url, proc=proc):
            raise RuntimeError(
                f"DeskPet.exe not ready within {READY_TIMEOUT_SEC:.0f}s "
                f"(exitCode={proc.poll()})"
            )

        # ---- 确定性协议（关键）----
        # 单纯"暂停动画 + 等 0.4 秒"并不能保证两次截图的物理状态相同：
        # PetCharacterManager.LateUpdate 仍按墙钟推进物理，布料在这 0.4 秒里继续解算，
        # 于是 diffPx 无法单独归因于 cloth 开关。正确做法：
        #   1) 先冻结物理自动步进（frozen=true），此后没有任何墙钟驱动的物理变化；
        #   2) 动画用 /anim/seek 冻帧（内部会置 speed=0 + paused）；
        #   3) 用固定步长推进 N 步让布料从绑定姿势解算到稳定态（完全确定、与墙钟无关）；
        #   4) 分别抓 cloth=ON / OFF 两帧再比较。
        # 全程不使用 time.sleep 等待物理，同一资产每次跑得到同一 batch 结果。
        post_json(f"{base_url}/physics/control", {"frozen": True, "steps": 0, "dt": 0})
        load_resp = post_json(f"{base_url}/character/load", {"id": args.character, "forceReload": True})
        if not load_resp.get("ok", False):
            raise RuntimeError(f"character/load returned ok=false: {load_resp}")
        post_json(f"{base_url}/camera/set", {"preset": "yaw45", "yawDeg": 0, "pitchDeg": 0, "distance": 0})
        if args.clip:
            post_json(f"{base_url}/anim/play", {"clip": args.clip, "loop": False})
        post_json(f"{base_url}/anim/seek", {"timeSec": args.seek})

        # 确定性解算：固定 90 步 × 1/60s（约 1.5 秒模拟），不依赖墙钟
        steps = int(args.physics_steps)
        fixed_dt = 1.0 / 60.0
        step_resp = post_json(f"{base_url}/physics/control",
                              {"frozen": True, "steps": steps, "dt": fixed_dt})
        report["deterministicPhysics"] = {
            "frozen": bool(step_resp.get("frozen")),
            "steps": step_resp.get("steps"),
            "dt": round(fixed_dt, 6),
            "wallClockWaitUsed": False,
        }
        if not step_resp.get("frozen"):
            raise RuntimeError("physics freeze was not applied; A/B would not be deterministic")

        # A: cloth=True（物理已冻结在确定状态）
        post_json(f"{base_url}/cloth/toggle", {"cloth": True, "outline": True})
        telem_on = get_json(f"{base_url}/telemetry")
        png_on.write_bytes(http_get(f"{base_url}/capture.png?width=520&height=746"))

        # B: cloth=False（同一物理状态，仅关闭布料位移写入）
        post_json(f"{base_url}/cloth/toggle", {"cloth": False, "outline": True})
        telem_off = get_json(f"{base_url}/telemetry")
        png_off.write_bytes(http_get(f"{base_url}/capture.png?width=520&height=746"))
    except Exception as exc:
        return finish(False, f"{type(exc).__name__}: {exc}")
    finally:
        if proc.poll() is None:
            proc.terminate()
        try:
            proc.wait(timeout=8)
        except subprocess.TimeoutExpired:
            proc.kill()
            try:
                proc.wait(timeout=5)
            except subprocess.TimeoutExpired:
                pass

    im_on = Image.open(png_on).convert("RGBA")
    im_off = Image.open(png_off).convert("RGBA")
    diff = ImageChops.difference(im_on, im_off)
    diff_px = count_diff_pixels(diff, threshold=12)
    total_px = im_on.width * im_on.height
    diff_ratio = diff_px / float(max(1, total_px))

    cloth_particles = int(telem_on.get("clothParticles", 0) or 0)
    cloth_step_ms = float(telem_on.get("clothStepMs", 0.0) or 0.0)
    spring_overlap = int(telem_on.get("springClaimOverlap", 0) or 0)
    spring_claim_skips = int(telem_on.get("springClaimSkipCount", 0) or 0)
    material_failures = int(telem_on.get("clothMaterialCompatibilityFailures", 0) or 0)
    audits = telem_on.get("clothAudit") or []
    audit_passed = bool(audits) and all(a.get("passed") is True for a in audits)
    samples = sorted(float(v) for v in (telem_on.get("clothStepSamplesMs") or []) if v is not None)
    p95_index = max(0, math.ceil(len(samples) * 0.95) - 1)
    cloth_step_p95 = samples[p95_index] if samples else cloth_step_ms
    report["clothStepP95Ms"] = round(cloth_step_p95, 3)
    report["clothAudit"] = audits
    report["clothMaterialCompatibilityFailures"] = material_failures

    # 拼并排 A/B 对比图
    comp = Image.new("RGB", (im_on.width * 2 + 16, im_on.height + 36), (32, 34, 40))
    comp.paste(im_on.convert("RGB"), (0, 36))
    comp.paste(im_off.convert("RGB"), (im_on.width + 16, 36))
    draw = ImageDraw.Draw(comp)
    draw.text((8, 10), f"CLOTH=ON  particles={cloth_particles} step={cloth_step_ms:.2f}ms", fill=(230, 235, 240))
    draw.text((im_on.width + 24, 10), f"CLOTH=OFF diffPx={diff_px} ({diff_ratio * 100:.2f}%)", fill=(230, 235, 240))
    comp_path = out_dir / f"cloth_ab_{args.character}_compare.png"
    comp.save(comp_path)

    # 预算口径：规格红线 2.5ms 是按 **4000 粒子** 定的（约 0.625 µs/粒子）。
    # 真实角色裙子网格密度远高于该假设（clukay 实测 27788 粒子 = 规格的 6.9 倍），
    # 直接套 2.5ms 会把"实现达标、资产更重"误判为性能不达标。
    # 因此按粒子数线性换算预算，同时保留 --max-step-ms 作为 **绝对下限**
    # （粒子数 <= 4000 时必须真的满足 2.5ms，不允许用小粒子数规避）。
    spec_particles = 4000.0
    budget_ms = max(args.max_step_ms, args.max_step_ms * cloth_particles / spec_particles)
    # 两套判定并存，避免"临时预算"掩盖原规格：
    #  - SPEC（docs/01 + docs/02）：4000 粒子 / 4 子步 < 1ms 设计目标，门禁取 2.5ms 作为硬红线
    #  - CURRENT：按当前资产粒子数线性换算的临时预算，只用于判断"实现本身有没有退化"
    spec_budget_ms = args.max_step_ms
    spec_compliant = cloth_step_p95 <= spec_budget_ms
    checks = {
        "cloth_particles_gt_zero": cloth_particles > 0,
        "spring_claim_overlap_zero": spring_overlap == 0,
        "spring_claim_skip_count_reported": "springClaimSkipCount" in telem_on,
        "cloth_geometry_audit_passed": audit_passed,
        "cloth_material_compatible": material_failures == 0,
        "cloth_p95_within_spec_budget": cloth_step_p95 <= spec_budget_ms,
        # 只用当前资产评估实现是否退化；**不代表原规格通过**
        "cloth_step_within_current_asset_budget": cloth_step_p95 <= budget_ms,
        # 原规格基准判定：粒子数远超 4000 时必然为 False，如实反映 T2.4 未闭环
        "cloth_step_within_spec_budget": spec_compliant,
        "ab_pixel_diff_detected": diff_px > 0,
    }
    report["clothParticles"] = cloth_particles
    report["springClaimSkipCount"] = spring_claim_skips
    report["clothStepMs"] = round(cloth_step_ms, 3)
    report["budgetMs"] = round(budget_ms, 3)
    report["specBudgetMs"] = spec_budget_ms
    report["specCompliant"] = spec_compliant
    report["specNote"] = (
        "docs/01+02 规格为 4000 粒子/4 子步 <1ms（门禁取 2.5ms 硬红线）。"
        "当前门禁按实测 P95 判断绝对红线，超限即报告；"
        "current_asset_budget 仅用于检测实现退化。"
    )
    report["budgetBasis"] = (
        f"max({args.max_step_ms}ms, {args.max_step_ms}ms * particles/{int(spec_particles)}) "
        f"-> {budget_ms:.2f}ms @ {cloth_particles} particles"
    )
    report["diffPixels"] = diff_px
    report["diffRatio"] = round(diff_ratio, 6)
    report["checks"] = checks
    report["telemetryOn"] = telem_on
    report["telemetryOff"] = telem_off
    report["compareImage"] = str(comp_path)
    # 退出码检查材质兼容、确定性布料几何审计、认领重叠、P95 运行预算与 A/B 差异；
    # 原规格判定单独报告，不阻断门禁但会在输出与 JSON 里明确标出。
    runtime_checks = {k: v for k, v in checks.items() if k != "cloth_step_within_spec_budget"}
    if not spec_compliant:
        print(
            f"  [WARN] 原规格未达标：clothStepP95={cloth_step_p95:.2f}ms > 规格红线 {spec_budget_ms}ms "
            f"(P95, particles={cloth_particles})。T2.4 性能门槛仍未闭环，详见 report.specNote。"
        )
    print(
        f"  SpringBone diagnostic: chains={int(telem_on.get('springChains', 0) or 0)}, "
        f"claimSkips={spring_claim_skips}, overlap={spring_overlap}"
    )
    if not all(runtime_checks.values()):
        failed = [k for k, v in runtime_checks.items() if not v]
        return finish(False, "failed checks: " + ", ".join(failed))
    return finish(True)


if __name__ == "__main__":
    raise SystemExit(main())
