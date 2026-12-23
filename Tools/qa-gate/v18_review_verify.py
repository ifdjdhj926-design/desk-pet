#!/usr/bin/env python3
"""v18 Project Review & Fix Verification Script (stdlib + Pillow only).

Modes:
  1) --audit-only: Static audit across all UserData/Characters/*/pet.manifest.json
     - Verifies no unanchored 'Lens' regex false-positives on Helen or other skins
     - Verifies gfl2_1106701 has explicit _ZWrite >= 0.5 and anchored Lens regex
     - Verifies Draft202012 schema (if jsonschema is installed)
  2) Live mode (--exe Builds/DeskPet.exe or --url http://127.0.0.1:19415):
     - Runs static audit + live render verification
     - Checks /health exposes boolean 'isBusy'
     - Captures v18_helen_fix_sheet.png (gfl2_1106701 6 views)
     - Captures v18_black_stocking_sheet.png (7 dark/white/oil stocking targets)
     - Emits v18_review_fix_report.json
"""
from __future__ import annotations

import argparse
import io
import json
import os
import re
import subprocess
import sys
import time
import urllib.error
import urllib.request
from pathlib import Path
from typing import Any

from PIL import Image, ImageDraw, ImageFont


HELEN_VIEWS = [
    ("full",   {"preset": "full",  "yawDeg": 0.0,   "pitchDeg": 4.0,  "distance": 0.0}),
    ("front_3q", {"preset": "full", "yawDeg": 25.0,  "pitchDeg": 4.0,  "distance": 0.0}),
    ("left",   {"preset": "full",  "yawDeg": -75.0, "pitchDeg": 4.0,  "distance": 0.0}),
    ("right",  {"preset": "full",  "yawDeg": 75.0,  "pitchDeg": 4.0,  "distance": 0.0}),
    ("back",   {"preset": "full",  "yawDeg": 180.0, "pitchDeg": 4.0,  "distance": 0.0}),
    ("face",   {"preset": "face",  "yawDeg": 0.0,   "pitchDeg": 2.0,  "distance": 0.0}),
]

STOCKING_TARGETS = [
    ("gfl2_dorm_leva",     "Dorm Leva (Dark Stocking)",    "full", 15.0),
    ("gfl2_dorm_helen",    "Dorm Helen (Dark Stocking)",   "full", 15.0),
    ("gfl2_dorm_macqiato", "Dorm Macqiato (Dark Stocking)","full", 15.0),
    ("gfl2_dorm_clukay",   "Dorm Clukay (Dark Stocking)",  "full", 15.0),
    ("clukay_1105200",     "Clukay 1105200 (Base Ref)",    "full", 15.0),
    ("clukay_1105203",     "Clukay 1105203 (Oil/Wet Reg)", "full", 15.0),
    ("gfl2_1103902",       "1103902 (White Stocking Reg)", "full", 15.0),
]


def http_json(url: str, payload: dict[str, Any] | None = None, timeout: float = 30.0) -> tuple[int, Any]:
    data = json.dumps(payload).encode("utf-8") if payload is not None else None
    headers = {"Content-Type": "application/json"} if data is not None else {}
    req = urllib.request.Request(url, data=data, headers=headers, method="POST" if data is not None else "GET")
    try:
        with urllib.request.urlopen(req, timeout=timeout) as resp:
            raw = resp.read().decode("utf-8", errors="replace")
            return resp.status, json.loads(raw) if raw.strip() else {}
    except urllib.error.HTTPError as e:
        raw = e.read().decode("utf-8", errors="replace")
        try:
            parsed = json.loads(raw)
        except Exception:
            parsed = {"raw": raw}
        return e.code, parsed


def http_bytes(url: str, timeout: float = 30.0) -> bytes:
    req = urllib.request.Request(url, method="GET")
    with urllib.request.urlopen(req, timeout=timeout) as resp:
        return resp.read()


def wait_health(base_url: str, timeout_sec: float = 60.0) -> dict[str, Any]:
    deadline = time.time() + timeout_sec
    last_err = ""
    while time.time() < deadline:
        try:
            code, data = http_json(f"{base_url}/health", timeout=5.0)
            if code == 200 and isinstance(data, dict) and data.get("ok"):
                return data
        except Exception as e:
            last_err = str(e)
        time.sleep(0.5)
    raise RuntimeError(f"ControlServer /health did not become ready in {timeout_sec}s: {last_err}")


def wait_not_busy(base_url: str, timeout_sec: float = 120.0) -> None:
    deadline = time.time() + timeout_sec
    while time.time() < deadline:
        try:
            code, data = http_json(f"{base_url}/health", timeout=5.0)
            if code == 200 and isinstance(data, dict) and not data.get("isBusy", False):
                return
        except Exception:
            pass
        time.sleep(0.5)


def get_telemetry(base_url: str, timeout_sec: float = 180.0) -> dict[str, Any]:
    deadline = time.time() + timeout_sec
    last_err = ""
    while time.time() < deadline:
        try:
            code, data = http_json(f"{base_url}/telemetry", timeout=12.0)
            if code == 200 and isinstance(data, dict) and data.get("ok"):
                return data
            last_err = f"HTTP {code}"
        except Exception as e:
            last_err = str(e)
        time.sleep(1.0)
    raise RuntimeError(f"ControlServer main thread did not become responsive in {timeout_sec}s: {last_err}")


def wait_main_thread_ready(base_url: str, timeout_sec: float = 180.0) -> None:
    get_telemetry(base_url, timeout_sec=timeout_sec)


def set_camera(base_url: str, cam: dict[str, Any], total_timeout: float = 240.0) -> None:
    # QA environment note: the main thread of DeskPet.exe is sporadically very slow
    # (5-15 s/frame), so a single request can miss the server's 10 s main-thread window.
    # Keep re-sending until a request lands in a responsive window (same retry model
    # used by temp/phase3_dorm_batch1_qa/gold_skin_audit_preloaded.py).
    deadline = time.time() + total_timeout
    last_err = ""
    attempts = 0
    while time.time() < deadline:
        attempts += 1
        try:
            code, data = http_json(f"{base_url}/camera/set", cam, timeout=15.0)
            if code == 200 and isinstance(data, dict) and data.get("ok"):
                return
            last_err = f"HTTP {code}: {data}"
        except Exception as e:
            last_err = str(e)
        if attempts % 5 == 0:
            print(f"[v18] /camera/set retry {attempts}: {last_err}", flush=True)
        time.sleep(0.4)
    raise RuntimeError(f"/camera/set failed after {attempts} attempts: {last_err}")


def capture_png(base_url: str, width: int, height: int, total_timeout: float = 240.0) -> bytes:
    deadline = time.time() + total_timeout
    last_err = ""
    attempts = 0
    while time.time() < deadline:
        attempts += 1
        try:
            return http_bytes(f"{base_url}/capture.png?width={width}&height={height}", timeout=15.0)
        except urllib.error.HTTPError as e:
            last_err = f"HTTP {e.code}: {e.read()[:200]!r}"
        except Exception as e:
            last_err = str(e)
        if attempts % 5 == 0:
            print(f"[v18] /capture.png retry {attempts}: {last_err}", flush=True)
        time.sleep(0.4)
    raise RuntimeError(f"/capture.png failed after {attempts} attempts: {last_err}")


def load_character(base_url: str, char_id: str, retries: int = 3) -> dict[str, Any]:
    for attempt in range(1, retries + 1):
        wait_not_busy(base_url, timeout_sec=120.0)
        try:
            code, data = http_json(
                f"{base_url}/character/load",
                {"id": char_id, "forceReload": False},
                timeout=130.0,
            )
        except Exception as e:
            if attempt < retries:
                wait_not_busy(base_url, timeout_sec=180.0)
                wait_main_thread_ready(base_url, timeout_sec=180.0)
                time.sleep(1.0)
                continue
            raise
        if code == 200 and isinstance(data, dict) and data.get("ok"):
            # Even after load returns, the first rendered frame can still block Update().
            wait_main_thread_ready(base_url, timeout_sec=180.0)
            return data
        if code == 503 and attempt < retries:
            # The queued load continues after the 503; let it finish and let the main
            # thread become responsive before retrying with forceReload=false.
            wait_not_busy(base_url, timeout_sec=180.0)
            wait_main_thread_ready(base_url, timeout_sec=180.0)
            time.sleep(1.0)
            continue
        raise RuntimeError(f"Failed to load {char_id} (HTTP {code}): {data}")
    raise RuntimeError(f"Exhausted retries loading {char_id}")


def analyze_rgba(img: Image.Image, camera_preset: str) -> dict[str, Any]:
    rgba = img.convert("RGBA")
    w, h = rgba.size
    tl = rgba.getpixel((0, 0))[3]
    tr = rgba.getpixel((w - 1, 0))[3]
    bl = rgba.getpixel((0, h - 1))[3]
    br = rgba.getpixel((w - 1, h - 1))[3]
    corners = {"tl": tl, "tr": tr, "bl": bl, "br": br}
    if camera_preset == "face":
        rule = "top2"
        corners_ok = (tl == 0 and tr == 0)
    else:
        rule = "all4"
        corners_ok = (tl == 0 and tr == 0 and bl == 0 and br == 0)

    # Non-zero alpha coverage & lower-half (50%-90% Y) dark-pixel luminance stats
    alpha_band = rgba.getchannel("A")
    hist = alpha_band.histogram()
    total = w * h
    non_zero = total - hist[0]
    ratio = non_zero / float(total) if total else 0.0

    # Lower-body crop (y: 50%..88%, x: 25%..75%) opaque pixel mean luma (diagnostic)
    crop = rgba.crop((int(w * 0.25), int(h * 0.50), int(w * 0.75), int(h * 0.88)))
    luma_sum = 0.0
    luma_cnt = 0
    dark_luma_sum = 0.0
    dark_cnt = 0
    for r, g, b, a in crop.getdata():
        if a > 200:
            y = 0.2126 * r + 0.7152 * g + 0.0722 * b
            luma_sum += y
            luma_cnt += 1
            if y < 110.0:
                dark_luma_sum += y
                dark_cnt += 1

    return {
        "width": w,
        "height": h,
        "cameraPreset": camera_preset,
        "cornerRule": rule,
        "cornerAlpha": corners,
        "cornersAlphaZero": corners_ok,
        "nonZeroAlphaRatio": round(ratio, 4),
        "lowerBodyOpaquePixels": luma_cnt,
        "lowerBodyMeanLuma": round(luma_sum / luma_cnt, 2) if luma_cnt else 0.0,
        "lowerBodyDarkMeanLuma": round(dark_luma_sum / dark_cnt, 2) if dark_cnt else 0.0,
    }


def composite_on_checker(img: Image.Image, tile: int = 16) -> Image.Image:
    rgba = img.convert("RGBA")
    w, h = rgba.size
    bg = Image.new("RGBA", (w, h), (220, 224, 232, 255))
    draw = ImageDraw.Draw(bg)
    for y in range(0, h, tile):
        for x in range(0, w, tile):
            if ((x // tile) + (y // tile)) % 2 == 1:
                draw.rectangle([x, y, x + tile - 1, y + tile - 1], fill=(196, 202, 212, 255))
    return Image.alpha_composite(bg, rgba).convert("RGB")


def make_contact_sheet(
    panels: list[tuple[str, str, Image.Image]],
    cols: int,
    title: str,
    out_path: Path,
) -> None:
    if not panels:
        return
    pw, ph = panels[0][2].size
    pad = 16
    header_h = 44
    label_h = 42
    rows = (len(panels) + cols - 1) // cols
    sheet_w = pad + cols * (pw + pad)
    sheet_h = header_h + pad + rows * (ph + label_h + pad)

    canvas = Image.new("RGB", (sheet_w, sheet_h), (24, 26, 32))
    draw = ImageDraw.Draw(canvas)
    font = ImageFont.load_default()
    draw.text((pad, 14), title, fill=(240, 244, 255), font=font)

    for idx, (label, sub, im) in enumerate(panels):
        r = idx // cols
        c = idx % cols
        x = pad + c * (pw + pad)
        y = header_h + pad + r * (ph + label_h + pad)
        comp = composite_on_checker(im)
        canvas.paste(comp, (x, y))
        draw.rectangle([x, y + ph, x + pw, y + ph + label_h], fill=(34, 38, 46))
        draw.text((x + 8, y + ph + 6), label, fill=(235, 240, 255), font=font)
        draw.text((x + 8, y + ph + 22), sub, fill=(168, 184, 208), font=font)

    out_path.parent.mkdir(parents=True, exist_ok=True)
    canvas.save(out_path, format="PNG")


def run_static_audit(repo_root: Path) -> dict[str, Any]:
    chars_dir = repo_root / "UserData" / "Characters"
    manifests = sorted(chars_dir.glob("*/pet.manifest.json"))
    unanchored_lens: list[str] = []
    helen_hits: list[dict[str, Any]] = []
    helen_1106701_ok = False
    schema_checked = 0
    schema_failed: list[dict[str, str]] = []

    validator = None
    schema_candidates = [
        repo_root / "Tools" / "asset-compiler" / "schema" / "pet_manifest.schema.json",
        repo_root / "Schemas" / "pet.manifest.schema.json",
        repo_root / "docs" / "pet.manifest.schema.json",
    ]
    schema_path = next((p for p in schema_candidates if p.exists()), None)
    if schema_path is not None:
        try:
            import jsonschema
            schema = json.loads(schema_path.read_text(encoding="utf-8"))
            validator = jsonschema.Draft202012Validator(schema)
        except Exception:
            validator = None

    for mf in manifests:
        cid = mf.parent.name
        data = json.loads(mf.read_text(encoding="utf-8"))
        if validator is not None:
            schema_checked += 1
            errs = sorted(validator.iter_errors(data), key=lambda e: e.path)
            if errs:
                schema_failed.append({"id": cid, "error": errs[0].message})

        ren = data.get("rendering", {}) or {}
        mesh_rules = ren.get("meshRules", {}) or {}
        # The real manifest stores queue rules under rendering.meshRules; accept the
        # legacy rendering-level location as a fallback for old fixtures.
        tq = mesh_rules.get("transparentQueue", []) or ren.get("transparentQueue", []) or []
        bq = mesh_rules.get("blendedQueue", []) or ren.get("blendedQueue", []) or []
        mat_names = [k for k in (ren.get("materialOverrides") or {}).keys() if isinstance(k, str)]
        for pat in tq + bq:
            if not isinstance(pat, str):
                continue
            if pat.strip().lower() == "lens":
                unanchored_lens.append(cid)
            try:
                # Only a real underscore-delimited Lens token is allowed. Test actual
                # material names so the historical "Lens" -> "HelenSSR" bug is caught.
                if "lens" in pat.lower():
                    for name in mat_names:
                        if re.search(pat, name, re.IGNORECASE) and not re.search(r"(?:^|_)lens(?:_|$)", name, re.IGNORECASE):
                            helen_hits.append({"id": cid, "pattern": pat, "material": name})
            except re.error:
                pass

        if cid == "gfl2_1106701":
            has_anchored = "(?:^|_)Lens(?:_|$)" in tq and "Lens" not in tq
            mo = ren.get("materialOverrides", {}) or {}
            cloth1_zwrite = False
            for k, v in mo.items():
                if "cloth1" in k.lower() and isinstance(v, dict):
                    fl = v.get("floats", {}) or {}
                    if fl.get("_ZWrite", 0) >= 0.5:
                        cloth1_zwrite = True
            helen_1106701_ok = has_anchored and cloth1_zwrite

    return {
        "manifestCount": len(manifests),
        "unanchoredLensCount": len(unanchored_lens),
        "unanchoredLensSkins": unanchored_lens,
        "helenFalsePositiveHits": helen_hits,
        "helen1106701ManifestOk": helen_1106701_ok,
        "schemaPath": str(schema_path) if schema_path is not None else None,
        "schemaChecked": schema_checked,
        "schemaFailCount": len(schema_failed),
        "schemaFailures": schema_failed[:10],
        "staticAuditOk": (
            len(unanchored_lens) == 0
            and len(helen_hits) == 0
            and helen_1106701_ok
            and len(schema_failed) == 0
            and schema_checked == len(manifests)
        ),
    }


def main() -> int:
    ap = argparse.ArgumentParser(description="v18 Project Review & Fix Verification")
    ap.add_argument("--repo", default=".", help="DeskPetUnity repo root")
    ap.add_argument("--exe", default="", help="Path to Builds/DeskPet.exe")
    ap.add_argument("--url", default="", help="Existing ControlServer URL (e.g. http://127.0.0.1:19415)")
    ap.add_argument("--port", type=int, default=19415, help="ControlServer port when launching --exe")
    ap.add_argument("--out", default="temp/v18_review_verify", help="Output directory")
    ap.add_argument("--width", type=int, default=520)
    ap.add_argument("--height", type=int, default=746)
    ap.add_argument("--audit-only", action="store_true", help="Run static manifest/schema audit only")
    args = ap.parse_args()

    repo_root = Path(args.repo).resolve()
    out_dir = Path(args.out).resolve()
    out_dir.mkdir(parents=True, exist_ok=True)

    static_res = run_static_audit(repo_root)
    report: dict[str, Any] = {
        "version": "v18",
        "timestamp": time.strftime("%Y-%m-%dT%H:%M:%S"),
        "staticAudit": static_res,
    }

    if args.audit_only:
        report["ok"] = static_res["staticAuditOk"]
        out_json = out_dir / "v18_review_fix_report.json"
        out_json.write_text(json.dumps(report, ensure_ascii=False, indent=2), encoding="utf-8")
        print(json.dumps(report, ensure_ascii=False, indent=2))
        return 0 if report["ok"] else 1

    proc = None
    base_url = args.url.rstrip("/")
    try:
        if not base_url:
            if not args.exe:
                raise SystemExit("Provide --exe Builds/DeskPet.exe or --url http://127.0.0.1:19415 (or --audit-only)")
            exe_path = Path(args.exe).resolve()
            proc = subprocess.Popen(
                [str(exe_path), "--control-port", str(args.port), "--no-tray"],
                cwd=str(exe_path.parent),
                stdout=subprocess.DEVNULL,
                stderr=subprocess.DEVNULL,
            )
            base_url = f"http://127.0.0.1:{args.port}"

        health = wait_health(base_url, timeout_sec=60.0)
        health_has_is_busy = isinstance(health.get("isBusy"), bool)
        report["healthCheck"] = {"response": health, "hasIsBusy": health_has_is_busy}

        # 1) Helen gfl2_1106701 6-view sheet
        load_character(base_url, "gfl2_1106701")
        time.sleep(0.8)
        helen_panels: list[tuple[str, str, Image.Image]] = []
        helen_shots: list[dict[str, Any]] = []
        for view_name, cam in HELEN_VIEWS:
            set_camera(base_url, cam)
            time.sleep(0.35)
            png_bytes = capture_png(base_url, args.width, args.height)
            im = Image.open(io.BytesIO(png_bytes))
            stats = analyze_rgba(im, cam["preset"])
            stats["view"] = view_name
            helen_shots.append(stats)
            sub = f"alpha={stats['nonZeroAlphaRatio']:.3f} c={stats['cornerRule']}:{'OK' if stats['cornersAlphaZero'] else 'FAIL'}"
            helen_panels.append((f"gfl2_1106701 · {view_name}", sub, im))

        helen_tel = get_telemetry(base_url)
        make_contact_sheet(
            helen_panels,
            cols=3,
            title="v18 F1 Verification — gfl2_1106701 Helen Front Skirt Restoration (6 Views)",
            out_path=out_dir / "v18_helen_fix_sheet.png",
        )
        helen_all_ok = all(s["cornersAlphaZero"] and s["nonZeroAlphaRatio"] > 0.05 for s in helen_shots)
        report["helenFix"] = {
            "id": "gfl2_1106701",
            "allCornersOk": helen_all_ok,
            "telemetry": helen_tel,
            "shots": helen_shots,
        }

        # 2) Black stocking + white/oil regression sheet
        stock_panels: list[tuple[str, str, Image.Image]] = []
        stock_shots: list[dict[str, Any]] = []
        for cid, label, preset, yaw in STOCKING_TARGETS:
            mf = repo_root / "UserData" / "Characters" / cid / "pet.manifest.json"
            if not mf.exists():
                stock_shots.append({"id": cid, "skipped": True, "reason": "manifest_not_found"})
                continue
            load_character(base_url, cid)
            time.sleep(0.7)
            set_camera(base_url, {"preset": preset, "yawDeg": yaw, "pitchDeg": 4.0, "distance": 0.0})
            time.sleep(0.35)
            png_bytes = capture_png(base_url, args.width, args.height)
            im = Image.open(io.BytesIO(png_bytes))
            stats = analyze_rgba(im, preset)
            tel = get_telemetry(base_url)
            stats["id"] = cid
            stats["label"] = label
            stats["totalAllocatedMb"] = tel.get("totalAllocatedMb") if isinstance(tel, dict) else None
            stock_shots.append(stats)
            sub = f"darkLuma={stats['lowerBodyDarkMeanLuma']:.1f} mem={stats['totalAllocatedMb']}MB c:{'OK' if stats['cornersAlphaZero'] else 'FAIL'}"
            stock_panels.append((f"{cid} · {label}", sub, im))

        make_contact_sheet(
            stock_panels,
            cols=4,
            title="v18 F2 Verification — Dark Stocking Calibration & White/Oil Regressions",
            out_path=out_dir / "v18_black_stocking_sheet.png",
        )
        stock_all_ok = all(
            s.get("skipped") or (s["cornersAlphaZero"] and s["nonZeroAlphaRatio"] > 0.05)
            for s in stock_shots
        )
        report["stockingCalibration"] = {
            "allCornersOk": stock_all_ok,
            "shots": stock_shots,
        }

        report["ok"] = bool(
            static_res["staticAuditOk"]
            and health_has_is_busy
            and helen_all_ok
            and stock_all_ok
        )
        out_json = out_dir / "v18_review_fix_report.json"
        out_json.write_text(json.dumps(report, ensure_ascii=False, indent=2), encoding="utf-8")
        print(json.dumps({"ok": report["ok"], "out": str(out_dir)}, ensure_ascii=False))
        return 0 if report["ok"] else 1
    finally:
        if proc is not None:
            try:
                proc.terminate()
                proc.wait(timeout=10)
            except Exception:
                try:
                    proc.kill()
                except Exception:
                    pass


if __name__ == "__main__":
    sys.exit(main())
