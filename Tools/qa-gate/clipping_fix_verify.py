#!/usr/bin/env python3
"""Targeted visual & functional verification gate for Clipping Fix v17.

Captures labeled contact sheets for:
  1. Forehead bangs close-ups during low-head / nod / stretch / dorm-cook poses.
  2. Skirt / leg-lift poses on non-XPBD rabbit/dress skins (1103902 Suomi Snow Rabbit,
     1105603 Leva Rabbit, 1106901 Loreley regression, clukay_1105204 XPBD regression).
  3. Automatic pose_mode=dorm linkage when playing Dorm* / Bedroom* clips.

Usage (PowerShell 5.1):
  python Tools/qa-gate/clipping_fix_verify.py --out-dir temp/clipping_fix_v17
"""

import argparse
import io
import json
import os
import subprocess
import sys
import time
import urllib.error
import urllib.request
from pathlib import Path
from PIL import Image, ImageDraw, ImageFont

REPO_ROOT = Path(__file__).resolve().parents[2]
DEFAULT_EXE = REPO_ROOT / "Builds" / "DeskPet.exe"
DEFAULT_USERDATA = REPO_ROOT / "UserData"


def http_json(base_url, method, path, payload=None, timeout=20.0):
    data = json.dumps(payload).encode("utf-8") if payload is not None else None
    req = urllib.request.Request(
        base_url + path,
        data=data,
        method=method,
        headers={"Content-Type": "application/json"} if data is not None else {},
    )
    with urllib.request.urlopen(req, timeout=timeout) as resp:
        raw = resp.read().decode("utf-8", errors="replace")
        return json.loads(raw) if raw.strip() else {}


def http_png(base_url, width=720, height=1024, timeout=20.0):
    url = f"{base_url}/capture.png?width={width}&height={height}"
    with urllib.request.urlopen(url, timeout=timeout) as resp:
        return Image.open(io.BytesIO(resp.read())).convert("RGBA")


def wait_health(base_url, timeout=30.0):
    deadline = time.time() + timeout
    while time.time() < deadline:
        try:
            res = http_json(base_url, "GET", "/health", timeout=2.0)
            if res.get("ok"):
                return True
        except Exception:
            pass
        time.sleep(0.4)
    return False


def corner_alpha_values(img):
    w, h = img.size
    return [img.getpixel(pt)[3] for pt in ((0, 0), (w - 1, 0), (0, h - 1), (w - 1, h - 1))]


def check_corners_alpha_zero(img, closeup=False):
    """Mirror gold_skin_audit.analyze_png: full-body shots need all 4 corners Alpha=0;
    tight face close-ups may have shoulders/chest naturally extending past the bottom edge,
    so only the top two background corners are gated (raw 4-corner alphas are recorded)."""
    alphas = corner_alpha_values(img)
    checked = alphas[:2] if closeup else alphas
    return all(a == 0 for a in checked)


def composite_on_dark(img, bg=(28, 32, 42)):
    canvas = Image.new("RGB", img.size, bg)
    canvas.paste(img, (0, 0), img.split()[3])
    return canvas


def build_contact_sheet(tiles, cols=4, tile_w=540, tile_h=768, header_h=44):
    if not tiles:
        return None
    rows = (len(tiles) + cols - 1) // cols
    sheet = Image.new("RGB", (cols * tile_w, rows * (tile_h + header_h)), (20, 23, 30))
    draw = ImageDraw.Draw(sheet)
    font = ImageFont.load_default()
    for idx, (label, img) in enumerate(tiles):
        r, c = divmod(idx, cols)
        x0 = c * tile_w
        y0 = r * (tile_h + header_h)
        resized = composite_on_dark(img).resize((tile_w, tile_h), Image.Resampling.LANCZOS)
        sheet.paste(resized, (x0, y0 + header_h))
        draw.rectangle([x0, y0, x0 + tile_w, y0 + header_h], fill=(32, 36, 48))
        draw.text((x0 + 10, y0 + 14), f"[{idx + 1}] {label}", fill=(235, 240, 250), font=font)
    return sheet


def pick_available_clip(char_dir, candidates):
    manifest_path = char_dir / "pet.manifest.json"
    if not manifest_path.exists():
        return None
    data = json.loads(manifest_path.read_text(encoding="utf-8"))
    actions = {a.get("clip") for a in data.get("animation", {}).get("actions", []) if a.get("clip")}
    default_idle = data.get("animation", {}).get("defaultIdle")
    if default_idle:
        actions.add(default_idle)
    for c in candidates:
        if c in actions:
            return c
    return None


def capture_case(base_url, userdata, char_id, clip_candidates, seek_sec, cam_payload, width=720, height=1024, settle_steps=36):
    char_dir = userdata / "Characters" / char_id
    if not char_dir.exists():
        return None, {"char": char_id, "skipped": "character_dir_missing"}
    clip = pick_available_clip(char_dir, clip_candidates)
    if not clip:
        return None, {"char": char_id, "skipped": f"no_clip_in_{clip_candidates}"}

    http_json(base_url, "POST", "/character/load", {"id": char_id, "forceReload": False})
    time.sleep(0.35)
    http_json(base_url, "POST", "/physics/control", {"frozen": True})
    http_json(base_url, "POST", "/anim/play", {"clip": clip, "loop": True})
    http_json(base_url, "POST", "/anim/seek", {"timeSec": seek_sec})
    http_json(base_url, "POST", "/physics/control", {"frozen": True, "steps": settle_steps, "dt": 1.0 / 60.0})
    http_json(base_url, "POST", "/camera/set", cam_payload)
    time.sleep(0.12)
    img = http_png(base_url, width=width, height=height)
    telem = http_json(base_url, "GET", "/telemetry")
    closeup = str(cam_payload.get("preset", "")).lower() == "face"
    corner_alphas = corner_alpha_values(img)
    corners_ok = check_corners_alpha_zero(img, closeup=closeup)
    return img, {
        "char": char_id,
        "clip": clip,
        "seekSec": seek_sec,
        "cameraPreset": cam_payload.get("preset"),
        "cornerRule": "top2(closeup)" if closeup else "all4",
        "cornerAlpha": corner_alphas,
        "cornersAlphaZero": corners_ok,
        "springStepP95Ms": telem.get("springStepP95Ms"),
        "clothStepP95Ms": telem.get("clothStepP95Ms"),
        "springClaimOverlap": telem.get("springClaimOverlap"),
    }


def verify_auto_pose_mode(base_url, userdata):
    """Checks whether playing Dorm* auto-switches pose_mode to dorm and restores on BarrackIdle."""
    candidates = ["clukay_1105205", "gfl2_1103902", "gfl2_1106901"]
    target = None
    for cid in candidates:
        mp = userdata / "Characters" / cid / "pet.manifest.json"
        if not mp.exists():
            continue
        m = json.loads(mp.read_text(encoding="utf-8"))
        groups = [g.get("id") for g in m.get("rendering", {}).get("partGroups", [])]
        if "pose_mode" in groups:
            target = cid
            break
    if not target:
        return {"skipped": "no_pose_mode_character"}

    http_json(base_url, "POST", "/character/load", {"id": target, "forceReload": False})
    time.sleep(0.35)
    before = http_json(base_url, "GET", "/parts/list")
    dorm_clip = pick_available_clip(
        userdata / "Characters" / target,
        ["DormClothIdle", "DormCookStart", "DormClothBefore", "Bedroom01"],
    )
    if not dorm_clip:
        return {"char": target, "skipped": "no_dorm_clip"}

    http_json(base_url, "POST", "/anim/play", {"clip": dorm_clip, "loop": True})
    time.sleep(0.25)
    during = http_json(base_url, "GET", "/parts/list")

    http_json(base_url, "POST", "/anim/play", {"clip": "BarrackIdle", "loop": True})
    time.sleep(0.25)
    after = http_json(base_url, "GET", "/parts/list")

    def active_pose(parts_resp):
        for g in parts_resp.get("groups", []):
            if g.get("id") == "pose_mode":
                return g.get("active") or g.get("activeOption")
        return None

    return {
        "char": target,
        "dormClip": dorm_clip,
        "beforePoseMode": active_pose(before),
        "duringDormPoseMode": active_pose(during),
        "afterBarrackPoseMode": active_pose(after),
        "autoSwitchOk": active_pose(during) == "dorm" and active_pose(after) == active_pose(before),
    }


def main():
    parser = argparse.ArgumentParser(description="Verify Clipping Fix v17 (bangs + skirts + auto pose_mode)")
    parser.add_argument("--exe", type=Path, default=DEFAULT_EXE)
    parser.add_argument("--userdata", type=Path, default=DEFAULT_USERDATA)
    parser.add_argument("--port", type=int, default=18793)
    parser.add_argument("--out-dir", type=Path, default=REPO_ROOT / "temp" / "clipping_fix_v17")
    args = parser.parse_args()

    args.out_dir.mkdir(parents=True, exist_ok=True)
    base_url = f"http://127.0.0.1:{args.port}"

    proc = subprocess.Popen(
        [str(args.exe), "--no-tray", "--control-port", str(args.port), "--userdata", str(args.userdata)],
        stdout=subprocess.DEVNULL,
        stderr=subprocess.DEVNULL,
    )
    report = {"bangs": [], "skirts": [], "autoPoseMode": None, "ok": False}
    try:
        if not wait_health(base_url, timeout=35.0):
            raise RuntimeError("DeskPet.exe did not become healthy within 35s")

        bang_cases = [
            ("clukay_1105204", ["DormCookStart", "TouchHead"], 1.2, {"preset": "face", "yawDeg": -10, "pitchDeg": 6, "distance": 0.78}),
            ("clukay_1105204", ["TouchHead", "Stretch"], 0.9, {"preset": "face", "yawDeg": 14, "pitchDeg": 4, "distance": 0.78}),
            ("gfl2_1103902", ["DormCookStart", "Stretch"], 1.1, {"preset": "face", "yawDeg": -12, "pitchDeg": 6, "distance": 0.76}),
            ("gfl2_1103902", ["Stretch", "TouchHead"], 1.4, {"preset": "face", "yawDeg": 15, "pitchDeg": 4, "distance": 0.76}),
            ("gfl2_1105603", ["DormCookStart", "TouchHead"], 1.1, {"preset": "face", "yawDeg": -12, "pitchDeg": 6, "distance": 0.76}),
            ("gfl2_1105603", ["TouchHead", "Stretch"], 1.0, {"preset": "face", "yawDeg": 14, "pitchDeg": 4, "distance": 0.76}),
            ("gfl2_1106901", ["DormCookStart", "EndingIdle"], 1.2, {"preset": "face", "yawDeg": -10, "pitchDeg": 6, "distance": 0.78}),
            ("gfl2_dorm_clukay", ["Bedroom02", "Bedroom05", "DormCookStart"], 1.0, {"preset": "face", "yawDeg": -12, "pitchDeg": 6, "distance": 0.76}),
        ]

        skirt_cases = [
            ("gfl2_1103902", ["Stretch"], 1.2, {"preset": "front"}),
            ("gfl2_1103902", ["Bedroom01", "Bedroom02", "DormCookStart"], 1.0, {"preset": "yaw45"}),
            ("gfl2_1103902", ["Entrance", "Ending"], 1.1, {"preset": "yaw45"}),
            ("gfl2_1105603", ["Stretch"], 1.2, {"preset": "front"}),
            ("gfl2_1105603", ["DormCookStart", "TouchGun"], 1.1, {"preset": "yaw45"}),
            ("gfl2_1105603", ["Entrance", "Ending"], 1.1, {"preset": "yaw45"}),
            ("gfl2_1106901", ["EndingIdle"], 0.8, {"preset": "front"}),
            ("clukay_1105204", ["Climb", "Stretch"], 0.6, {"preset": "yaw45"}),
        ]

        bang_tiles = []
        for cid, clips, seek_s, cam in bang_cases:
            img, meta = capture_case(base_url, args.userdata, cid, clips, seek_s, cam)
            report["bangs"].append(meta)
            if img is not None:
                bang_tiles.append((f"{cid} {meta['clip']}@{seek_s}s", img))

        skirt_tiles = []
        for cid, clips, seek_s, cam in skirt_cases:
            img, meta = capture_case(base_url, args.userdata, cid, clips, seek_s, cam)
            report["skirts"].append(meta)
            if img is not None:
                skirt_tiles.append((f"{cid} {meta['clip']}@{seek_s}s", img))

        report["autoPoseMode"] = verify_auto_pose_mode(base_url, args.userdata)

        bang_sheet = build_contact_sheet(bang_tiles, cols=4)
        if bang_sheet is not None:
            bang_sheet.save(args.out_dir / "clipping_fix_bangs_sheet.png")
        skirt_sheet = build_contact_sheet(skirt_tiles, cols=4)
        if skirt_sheet is not None:
            skirt_sheet.save(args.out_dir / "clipping_fix_skirts_sheet.png")

        all_cases = [m for m in report["bangs"] + report["skirts"] if not m.get("skipped")]
        corners_ok = all(m.get("cornersAlphaZero", False) for m in all_cases)
        overlap_ok = all((m.get("springClaimOverlap") or 0) == 0 for m in all_cases)
        auto_pose_ok = bool((report.get("autoPoseMode") or {}).get("autoSwitchOk"))
        report["autoPoseModeOk"] = auto_pose_ok
        report["ok"] = bool(all_cases) and corners_ok and overlap_ok and auto_pose_ok
        (args.out_dir / "clipping_fix_report.json").write_text(
            json.dumps(report, indent=2, ensure_ascii=False), encoding="utf-8"
        )
        print(json.dumps({
            "ok": report["ok"],
            "bangCases": len(bang_tiles),
            "skirtCases": len(skirt_tiles),
            "autoPoseMode": report["autoPoseMode"],
            "outDir": str(args.out_dir),
        }, indent=2, ensure_ascii=False))
        return 0 if report["ok"] else 1
    finally:
        try:
            proc.terminate()
            proc.wait(timeout=5)
        except Exception:
            try:
                proc.kill()
            except Exception:
                pass


if __name__ == "__main__":
    sys.exit(main())
