#!/usr/bin/env python3
"""Phase 0 冒烟门禁（T0.4）。

自动拉起 DeskPet.exe，等待控制端口就绪，切换 3 个机位抓取透明 RT 截图并断言：
  1. 四角 4x4 像素平均 Alpha == 0（背景全透明，无黑底）
  2. 中心区域存在 Alpha == 255 像素（主体不透明）
  3. 常驻 Working Set < 250 MB
  4. 闲置降帧后稳态 FPS ≈ idleFps（连续采样取中位数）
  5. 全程进程不崩溃

用法（在 DeskPetUnity 目录下）：
    python Tools/qa-gate/smoke_test.py
    python Tools/qa-gate/smoke_test.py --exe Builds/DeskPet.exe --verbose

退出码：0 = 全绿；1 = 有检查失败；2 = 环境/启动错误。
"""

import argparse
import json
import socket
import statistics
import subprocess
import sys
import tempfile
import time
import urllib.error
import urllib.request
from pathlib import Path

from PIL import Image

SCRIPT_DIR = Path(__file__).resolve().parent
PROJECT_ROOT = SCRIPT_DIR.parent.parent  # Tools/qa-gate -> DeskPetUnity

CORNER_PATCH = 4
MAX_WORKING_SET_MB = 250
IDLE_FPS_TOLERANCE = 6.0
PRESETS = ("front", "yaw45", "yaw135")
IDLE_TELEMETRY_SAMPLES = 6
IDLE_SAMPLE_INTERVAL = 0.5
IDLE_TIMEOUT_IN_CONFIG = 2.0


class Gate:
    def __init__(self):
        self.checks = []

    def add(self, name, ok, detail):
        self.checks.append({"name": name, "ok": bool(ok), "detail": detail})
        mark = "PASS" if ok else "FAIL"
        print(f"  [{mark}] {name}: {detail}")
        return ok

    @property
    def ok(self):
        return all(c["ok"] for c in self.checks)


def free_port() -> int:
    s = socket.socket()
    s.bind(("127.0.0.1", 0))
    port = s.getsockname()[1]
    s.close()
    return port


def http_get(url, timeout=20.0, retries=3):
    last = None
    for attempt in range(retries):
        try:
            with urllib.request.urlopen(url, timeout=timeout) as r:
                return r.read()
        except Exception as exc:  # noqa: BLE001
            last = exc
            time.sleep(0.2 * (attempt + 1))
    raise RuntimeError(f"GET {url} failed: {last}")


def http_post_json(url, payload, timeout=20.0):
    data = json.dumps(payload).encode("utf-8")
    req = urllib.request.Request(url, data=data, headers={"Content-Type": "application/json"}, method="POST")
    with urllib.request.urlopen(req, timeout=timeout) as r:
        return json.loads(r.read().decode("utf-8"))


def get_json(url, timeout=20.0):
    return json.loads(http_get(url, timeout=timeout).decode("utf-8"))


def analyze_capture(path: Path, expect_w: int, expect_h: int) -> dict:
    """检查四角透明 + 中心不透明，返回统计结果。"""
    img = Image.open(path).convert("RGBA")
    w, h = img.size
    alpha = img.getchannel("A")
    px = alpha.load()

    corners = {}
    for name, (x0, y0) in {
        "top_left": (0, 0),
        "top_right": (w - CORNER_PATCH, 0),
        "bottom_left": (0, h - CORNER_PATCH),
        "bottom_right": (w - CORNER_PATCH, h - CORNER_PATCH),
    }.items():
        total = 0
        for y in range(y0, y0 + CORNER_PATCH):
            for x in range(x0, x0 + CORNER_PATCH):
                total += px[x, y]
        corners[name] = total / (CORNER_PATCH * CORNER_PATCH)

    # 中心区域：宽 40%、高 70% 的中央矩形
    cx0, cx1 = int(w * 0.30), int(w * 0.70)
    cy0, cy1 = int(h * 0.15), int(h * 0.85)
    opaque = 0
    scanned = 0
    for y in range(cy0, cy1, 2):
        for x in range(cx0, cx1, 2):
            scanned += 1
            if px[x, y] == 255:
                opaque += 1

    center_rgb = img.getpixel((w // 2, h // 2))[:3]

    return {
        "size": [w, h],
        "size_ok": (w == expect_w and h == expect_h),
        "corners": {k: round(v, 2) for k, v in corners.items()},
        "corner_max": round(max(corners.values()), 2),
        "opaque_pixels": opaque,
        "scanned_pixels": scanned,
        "opaque_ratio": round(opaque / scanned, 4) if scanned else 0.0,
        "center_rgb": list(center_rgb),
        # Unity 的 missing-shader 错误材质是纯品红 (255,0,255)：出现即说明着色器被剥离
        "error_material": tuple(center_rgb) == (255, 0, 255),
    }


def prepare_userdata(tmp_root: Path) -> Path:
    """构造一套测试用 UserData（把闲置超时压到 2s，让降帧门禁几秒内可测）。"""
    userdata = tmp_root / "UserData"
    (userdata / "Characters").mkdir(parents=True, exist_ok=True)
    config = {
        "windowWidth": 520,
        "windowHeight": 746,
        "windowX": 200,
        "windowY": 120,
        "alwaysOnTop": True,
        "activeFps": 60,
        "idleFps": 30,
        "idleTimeoutSec": IDLE_TIMEOUT_IN_CONFIG,
        "pauseOnFullscreenApp": True,
        "defaultCharacterId": "",
    }
    (userdata / "config.json").write_text(json.dumps(config, indent=4), encoding="utf-8")
    return userdata


def main() -> int:
    ap = argparse.ArgumentParser(description="Phase 0 smoke gate")
    ap.add_argument("--exe", default=str(PROJECT_ROOT / "Builds" / "DeskPet.exe"))
    ap.add_argument("--out", default=str(PROJECT_ROOT / "UserData" / "gate-reports"))
    ap.add_argument("--port", type=int, default=0, help="0 = 自动挑一个空闲端口")
    ap.add_argument("--keep", action="store_true", help="跑完后不杀进程（调试用）")
    ap.add_argument("--verbose", action="store_true")
    args = ap.parse_args()

    exe = Path(args.exe).resolve()
    out_dir = Path(args.out).resolve()
    out_dir.mkdir(parents=True, exist_ok=True)

    port = args.port or free_port()
    base = f"http://127.0.0.1:{port}"
    started_at = time.strftime("%Y-%m-%dT%H:%M:%S")

    if not exe.is_file():
        print(f"ERROR: exe not found: {exe}", file=sys.stderr)
        return 2

    gate = Gate()
    report = {"ok": False, "startedAt": started_at, "exe": str(exe), "port": port, "checks": [], "captures": []}

    tmp_root = Path(tempfile.mkdtemp(prefix="deskpet-smoke-"))
    userdata = prepare_userdata(tmp_root)

    cmd = [str(exe), "--control-port", str(port), "--userdata", str(userdata), "--no-tray", "--smoke-subject"]
    if args.verbose:
        print("launch:", " ".join(cmd))
    proc = subprocess.Popen(cmd, cwd=str(tmp_root))

    try:
        # --- 1. 启动 ---
        ready = False
        deadline = time.time() + 40
        while time.time() < deadline:
            if proc.poll() is not None:
                break
            try:
                if get_json(f"{base}/health", timeout=2).get("ready"):
                    ready = True
                    break
            except Exception:  # noqa: BLE001
                time.sleep(0.25)

        if not gate.add("process_alive_and_ready", ready, f"pid={proc.pid} exited={proc.poll()} ready={ready}"):
            raise RuntimeError("control server never became ready")

        health = get_json(f"{base}/health")
        gate.add("smoke_subject_present", health.get("smokeSubject") is True,
                 f"/health smokeSubject={health.get('smokeSubject')}")

        # 预热：等渲染/着色器编译稳定
        time.sleep(3.0)

        # --- 2. 三机位抓图与 Alpha 断言 ---
        all_corners_ok = True
        all_center_ok = True
        for preset in PRESETS:
            http_post_json(f"{base}/camera/set", {"preset": preset})
            time.sleep(0.6)
            png = http_get(f"{base}/capture.png?width=520&height=746")
            shot = out_dir / f"smoke_{preset}.png"
            shot.write_bytes(png)

            stats = analyze_capture(shot, 520, 746)
            stats["preset"] = preset
            stats["path"] = str(shot)
            report["captures"].append(stats)

            corners_ok = stats["corner_max"] == 0.0
            center_ok = stats["opaque_pixels"] > 0
            all_corners_ok = all_corners_ok and corners_ok and stats["size_ok"]
            all_center_ok = all_center_ok and center_ok

            if args.verbose:
                print(f"  capture {preset}: {stats}")

        gate.add("capture_size_520x746", all(c["size_ok"] for c in report["captures"]),
                 str([c["size"] for c in report["captures"]]))
        gate.add("corners_alpha_zero", all_corners_ok,
                 "corner max alpha per preset = " + str([c["corner_max"] for c in report["captures"]]))
        gate.add("center_alpha_255_present", all_center_ok,
                 "opaque ratio per preset = " + str([c["opaque_ratio"] for c in report["captures"]]))
        gate.add("no_error_magenta_material",
                 not any(c["error_material"] for c in report["captures"]),
                 "center RGB per preset = " + str([c["center_rgb"] for c in report["captures"]]))

        # --- 3. 闲置降帧：连续采样 ---
        samples = []
        for _ in range(IDLE_TELEMETRY_SAMPLES):
            samples.append(get_json(f"{base}/telemetry"))
            time.sleep(IDLE_SAMPLE_INTERVAL)

        fps_values = [s.get("fpsAvg", 0.0) for s in samples]
        target_fps = [s.get("targetFrameRate") for s in samples]
        # 丢掉第一个样本（可能跨着降帧切换点）
        steady = fps_values[1:] or fps_values
        median_fps = statistics.median(steady)

        report["idleFps"] = {
            "samples": [round(v, 2) for v in fps_values],
            "median": round(median_fps, 2),
            "targetFrameRate": target_fps,
            "expected": 30,
            "tolerance": IDLE_FPS_TOLERANCE,
        }

        gate.add("idle_fps_30", abs(median_fps - 30.0) <= IDLE_FPS_TOLERANCE,
                 f"median={median_fps:.2f} samples={[round(v, 1) for v in fps_values]} targets={target_fps}")

        # --- 4. 常驻内存 ---
        final_telemetry = get_json(f"{base}/telemetry")
        report["telemetry"] = final_telemetry
        working_set = final_telemetry.get("workingSetMb", 0)
        gate.add("working_set_under_250mb", 0 < working_set < MAX_WORKING_SET_MB,
                 f"workingSet={working_set}MB private={final_telemetry.get('privateMemoryMb')}MB "
                 f"peak={final_telemetry.get('peakWorkingSetMb')}MB")

        # --- 5. 进程仍然存活（无崩溃） ---
        alive = proc.poll() is None
        gate.add("process_still_alive", alive, f"exitCode={proc.poll()}")

    except Exception as exc:  # noqa: BLE001
        gate.add("gate_execution", False, f"{type(exc).__name__}: {exc}")
    finally:
        if not args.keep and proc.poll() is None:
            proc.terminate()
            try:
                proc.wait(timeout=10)
            except subprocess.TimeoutExpired:
                proc.kill()

    report["checks"] = gate.checks
    report["ok"] = gate.ok
    report["finishedAt"] = time.strftime("%Y-%m-%dT%H:%M:%S")

    report_path = out_dir / "phase0-smoke.json"
    report_path.write_text(json.dumps(report, indent=2, ensure_ascii=False), encoding="utf-8")

    print()
    print(f"{'ALL GREEN' if gate.ok else 'GATE FAILED'}  ({sum(c['ok'] for c in gate.checks)}/{len(gate.checks)} checks)")
    print(f"report: {report_path}")
    return 0 if gate.ok else 1


if __name__ == "__main__":
    sys.exit(main())
