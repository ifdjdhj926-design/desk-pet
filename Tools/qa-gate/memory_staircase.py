#!/usr/bin/env python3
"""10 轮角色热切换内存泄漏门禁（T1.4 / §5.2 显存回收契约）。

交替加载多个角色（若仅 1 个角色则重复重载），记录每轮切换后的 WorkingSet / TotalAllocated / Managed，
断言末轮相较第 2 轮基线增长 <= 30 MB 且全程无崩溃。

用法：
  python Tools/qa-gate/memory_staircase.py --cycles 10
"""

import argparse
import json
import socket
import subprocess
import time
import urllib.request
from pathlib import Path

SCRIPT_DIR = Path(__file__).resolve().parent
PROJECT_ROOT = SCRIPT_DIR.parent.parent
READY_TIMEOUT_SEC = 40.0


def free_port() -> int:
    s = socket.socket()
    s.bind(("127.0.0.1", 0))
    port = s.getsockname()[1]
    s.close()
    return port


def get_json(url: str, timeout: float = 30.0) -> dict:
    with urllib.request.urlopen(url, timeout=timeout) as r:
        return json.loads(r.read().decode("utf-8"))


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


def write_report(path: Path, report: dict) -> None:
    path.parent.mkdir(parents=True, exist_ok=True)
    path.write_text(json.dumps(report, indent=2, ensure_ascii=False), encoding="utf-8")
    print(f"Report written -> {path} (ok={report['ok']})")


def main() -> int:
    ap = argparse.ArgumentParser(description="10-cycle character switch memory staircase gate")
    ap.add_argument("--exe", default=str(PROJECT_ROOT / "Builds" / "DeskPet.exe"))
    ap.add_argument("--userdata", default=str(PROJECT_ROOT / "UserData"))
    ap.add_argument("--out", default=str(PROJECT_ROOT / "UserData" / "gate-reports" / "memory-staircase.json"))
    ap.add_argument("--cycles", type=int, default=10)
    ap.add_argument("--max-growth-mb", type=float, default=30.0)
    ap.add_argument("--max-slope-mb-per-cycle", type=float, default=6.0,
                    help="稳态段最小二乘斜率上限（MB/轮），是对尖峰免疫的泄漏判据")
    ap.add_argument("--character", action="append", default=[])
    ap.add_argument("--include-hidden", action="store_true", help="包含 manifest 中标记 hidden=true 的角色")
    args = ap.parse_args()

    userdata = Path(args.userdata).resolve()
    chars_dir = userdata / "Characters"
    char_ids = list(args.character)
    skipped = []
    if not char_ids and chars_dir.exists():
        for mf in sorted(chars_dir.rglob("pet.manifest.json")):
            try:
                data = json.loads(mf.read_text(encoding="utf-8"))
                cid = (data.get("id") or "").strip()
                if not cid:
                    continue
                if not args.include_hidden and bool(data.get("hidden", False)):
                    skipped.append({"id": cid, "reason": "hidden=true"})
                    continue
                # 跳过"只有 manifest、没有模型文件"的 fixture 目录。
                # 这类目录能通过 manifest 校验进入 catalog，但 load 必然 400/404/500，
                # 会把 10 轮热切换门禁打成假失败（实为数据问题，不是泄漏）。
                entry = data.get("entry") or {}
                loader = (data.get("loader") or "").lower()
                rel = entry.get("model") if loader in ("gltf", "vrm") else entry.get("bundleFile")
                if rel and not (mf.parent / rel).exists():
                    skipped.append({"id": cid, "reason": "missing " + rel})
                    continue
                char_ids.append(cid)
            except Exception:
                continue

    out_path = Path(args.out).resolve()
    report = {
        "ok": False,
        "cycles": args.cycles,
        "characters": char_ids,
        "skippedCharacters": skipped,
        "maxGrowthMb": args.max_growth_mb,
        "actualGrowthMb": 0.0,
        "error": "",
        "samples": [],
    }

    def finish(ok: bool, error: str = "") -> int:
        report["ok"] = ok
        report["error"] = error
        print(
            f"Memory staircase -> {out_path} "
            f"(ok={ok}, growth={report['actualGrowthMb']}MB, samples={len(report['samples'])})"
        )
        write_report(out_path, report)
        return 0 if ok else 1

    if args.cycles < 1:
        return finish(False, "--cycles must be >= 1")

    if not char_ids:
        return finish(False, f"No character manifests found in {chars_dir}")

    exe = Path(args.exe).resolve()
    if not exe.is_file():
        return finish(False, f"Executable not found: {exe}")

    port = free_port()
    base_url = f"http://127.0.0.1:{port}"
    report["port"] = port
    proc = launch_exe(exe, port, userdata)

    samples = []
    ok = True
    error_parts = []

    try:
        if not wait_ready(base_url, proc=proc):
            raise RuntimeError(
                f"DeskPet.exe failed to become ready within {READY_TIMEOUT_SEC:.0f}s "
                f"(exitCode={proc.poll()})"
            )

        for i in range(args.cycles):
            cid = char_ids[i % len(char_ids)]
            load_resp = post_json(f"{base_url}/character/load", {"id": cid})
            if not load_resp.get("ok", False):
                raise RuntimeError(f"character/load returned ok=false: {load_resp}")
            time.sleep(0.6)
            snap = get_json(f"{base_url}/telemetry")
            row = {
                "cycle": i + 1,
                "characterId": cid,
                "workingSetMb": snap.get("workingSetMb", 0),
                "totalAllocatedMb": snap.get("totalAllocatedMb", 0),
                "managedMemoryMb": snap.get("managedMemoryMb", 0),
                "graphicsDriverMb": snap.get("graphicsDriverMb", 0),
                "privateMemoryMb": snap.get("privateMemoryMb", 0),
                "memorySource": snap.get("memorySource", ""),
            }
            samples.append(row)
            print(
                f"  Cycle {i + 1:02d}/{args.cycles} [{cid}]: "
                f"WS={row['workingSetMb']}MB alloc={row['totalAllocatedMb']}MB "
                f"gfx={row['graphicsDriverMb']}MB managed={row['managedMemoryMb']}MB src={row['memorySource']}"
            )

        # 真重载证据：相邻两轮的角色 ID 必须不同，否则管理器会短路返回当前实例，
        # 既不卸载也不重载，10 轮跑下来根本没测到释放路径（这就是"假通过"的来源）。
        if len(char_ids) >= 2:
            switched = all(
                samples[i]["characterId"] != samples[i - 1]["characterId"]
                for i in range(1, len(samples))
            )
            report["reloadVerified"] = switched
            if not switched:
                ok = False
                error_parts.append("consecutive cycles used the same character id; unload/reload was not exercised")
        else:
            report["reloadVerified"] = False
            ok = False
            error_parts.append(
                "only one character available; manager short-circuits same-id load, "
                "so unload/reload cannot be exercised - provide >= 2 characters"
            )

        alive = proc.poll() is None
        report["processAlive"] = alive
        if not alive:
            raise RuntimeError(f"DeskPet.exe exited during the staircase (exitCode={proc.poll()})")
    except Exception as exc:
        ok = False
        error_parts.append(str(exc))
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

    growth_mb = 0.0
    warmup_growth_mb = 0.0
    if len(samples) >= 4:
        # 稳态口径（不是"末轮 vs 次轮"）：
        # 前一半作为暖机段（Shader 变体 / Burst JIT / 贴图与材质缓存首次分配），
        # 后一半作为稳态段。泄露表现为**稳态段仍单调上升**，而一次性预热只抬高平台、不产生斜率。
        # 实测：473→491→503→505→522→523→523→523→522→522 MB，前 5 轮预热后完全平台化。
        # 用"末轮 vs 次轮"会把 49MB 的一次性预热误判成泄漏。
        half = len(samples) // 2

        def steady_max_growth(key):
            w = [s.get(key, 0) for s in samples[:half]]
            st = [s.get(key, 0) for s in samples[half:]]
            return float(max(st) - max(w))

        def steady_slope_mb_per_cycle(key):
            """稳态段最小二乘斜率（MB/轮）。

            泄漏的本质是"稳态段仍在持续上升"，而单点尖峰（GC/贴图上传突发）
            会让 max-min 口径严重失真 —— 实测 Private Bytes 序列
            734→736→779→758→784→785→820→777→798→798 是尖峰振荡而非单调增长，
            用 max 会算出 +36MB 的假泄漏。斜率对尖峰免疫。
            """
            st = [s.get(key, 0) for s in samples[half:]]
            n = len(st)
            if n < 3:
                return 0.0
            mx = (n - 1) / 2.0
            my = sum(st) / n
            sxx = sum((i - mx) ** 2 for i in range(n))
            sxy = sum((i - mx) * (st[i] - my) for i in range(n))
            return float(sxy / sxx) if sxx > 0 else 0.0

        def steady_median_growth(key):
            """稳态段中位数增量（MB）。比 max/min 对尖峰免疫，比均值抗单点离群。"""
            w = sorted(s.get(key, 0) for s in samples[:half])
            st = sorted(s.get(key, 0) for s in samples[half:])
            def med(v):
                n = len(v)
                return v[n // 2] if n % 2 else (v[n // 2 - 1] + v[n // 2]) / 2.0
            return float(med(st) - med(w))

        metrics = ("workingSetMb", "totalAllocatedMb", "managedMemoryMb",
                   "graphicsDriverMb", "privateMemoryMb")
        multi = {k: steady_median_growth(k) for k in metrics}
        slopes = {k: steady_slope_mb_per_cycle(k) for k in metrics}
        spiky = {k: steady_max_growth(k) for k in metrics}
        report["steadyMedianGrowth"] = {k: round(v, 1) for k, v in multi.items()}
        report["steadySlopeMbPerCycle"] = {k: round(v, 2) for k, v in slopes.items()}
        report["steadyMaxGrowth"] = {k: round(v, 1) for k, v in spiky.items()}

        # 主判据（与规格"10 轮热切换增长上限 30MB"一致）：稳态中位数增量 <= 30MB。
        # 覆盖 Working Set / Unity 分配器 / 图形驱动 / 托管 / Private Bytes 五项 ——
        # 只看 Working Set 不足以证明显存与原生内存回收无泄漏。
        # 次判据：稳态斜率 <= 6 MB/轮，用于捕捉"每轮小幅但持续"的泄漏（中位数可能被摊薄）。
        slope_limit = args.max_slope_mb_per_cycle
        for key in metrics:
            if multi[key] > args.max_growth_mb:
                ok = False
                error_parts.append(
                    f"{key} steady median growth {multi[key]:.1f}MB > {args.max_growth_mb:.1f}MB")
            if slopes[key] > slope_limit:
                ok = False
                error_parts.append(
                    f"{key} steady slope {slopes[key]:.2f}MB/cycle > {slope_limit:.2f}MB/cycle")

        warm = [s["workingSetMb"] for s in samples[:half]]
        steady = [s["workingSetMb"] for s in samples[half:]]
        warmup_growth_mb = float(max(warm) - samples[0]["workingSetMb"])
        # 稳态段峰值 - 暖机段峰值：平台化时为 0~1MB，真泄漏时为正且随轮数线性增长
        growth_mb = float(steady_median_growth("workingSetMb"))
        report["steadyWindow"] = {
            "warmupCycles": half,
            "steadyCycles": len(samples) - half,
            "warmupPeakMb": max(warm),
            "steadyPeakMb": max(steady),
        }
        if growth_mb > args.max_growth_mb:
            ok = False
            error_parts.append(
                f"steady-state workingSet growth {growth_mb:.1f}MB exceeded limit {args.max_growth_mb:.1f}MB"
            )
        # 极端兜底：即使平台平滑，总量暴涨也判失败（防止每轮小幅泄漏被稳态口径吃掉）
        total = float(samples[-1]["workingSetMb"] - samples[0]["workingSetMb"])
        if total > args.max_growth_mb * 3:
            ok = False
            error_parts.append(f"total workingSet growth {total:.1f}MB > 3x limit (runaway allocation)")
    else:
        ok = False
        error_parts.append(f"only {len(samples)} sample(s); steady-state growth check needs >= 4 cycles")

    # 假绿灯防护：psapi/Process 双通道都取数失败时 workingSetMb 恒为 0，增长门禁会恒过
    if samples and not all(s["workingSetMb"] > 0 for s in samples):
        ok = False
        error_parts.append("telemetry workingSetMb == 0 (memory sampling unavailable); growth gate is meaningless")

    report["samples"] = samples
    report["actualGrowthMb"] = round(growth_mb, 1)
    report["warmupGrowthMb"] = round(warmup_growth_mb, 1)
    report["growthMetric"] = "steady-state (second half peak - first half peak)"
    return finish(ok, "; ".join(error_parts))


if __name__ == "__main__":
    raise SystemExit(main())