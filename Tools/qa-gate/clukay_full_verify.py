#!/usr/bin/env python3
"""Comprehensive Clukay verification gate:
1. Close-up facial expressions & blink (verifies glTFast 0..1 blendshape scaling, no vertex explosion).
2. Weapon attachment toggle & rendering (verifies cw_ClukaySSR01 rifle attached to Weapon_Socket, zero magenta).
3. Expanded action suite across Clukay skins (Stretch, TouchHead, TouchGun, InspectExclusive, Climb, MoveOverCover, UltraSkill, etc.).
Outputs contact sheets + JSON report for visual inspection.
"""
import argparse
import json
import socket
import subprocess
import time
import urllib.request
from pathlib import Path
from PIL import Image, ImageChops, ImageDraw

ROOT = Path(__file__).resolve().parents[2]


def free_port() -> int:
    s = socket.socket()
    s.bind(("127.0.0.1", 0))
    p = s.getsockname()[1]
    s.close()
    return p


def http_get(url: str, timeout: float = 30.0) -> bytes:
    with urllib.request.urlopen(url, timeout=timeout) as r:
        return r.read()


def post_json(url: str, payload: dict, timeout: float = 60.0) -> dict:
    req = urllib.request.Request(
        url, json.dumps(payload).encode("utf-8"),
        headers={"Content-Type": "application/json"}, method="POST"
    )
    with urllib.request.urlopen(req, timeout=timeout) as r:
        return json.loads(r.read().decode("utf-8"))


def wait_ready(base: str, proc) -> bool:
    deadline = time.time() + 45.0
    while time.time() < deadline:
        if proc.poll() is not None:
            return False
        try:
            if json.loads(http_get(base + "/health", 2.0)).get("ready"):
                return True
        except Exception:
            pass
        time.sleep(0.3)
    return False


def diff_pixels(img_a: Image.Image, img_b: Image.Image, threshold: int = 12) -> int:
    d = ImageChops.difference(img_a.convert("RGBA"), img_b.convert("RGBA"))
    getter = getattr(d, "get_flattened_data", None) or d.getdata
    return sum(1 for px in getter() if px[0] + px[1] + px[2] + px[3] > threshold)


def opaque_and_magenta(img: Image.Image):
    rgba = img.convert("RGBA")
    getter = getattr(rgba, "get_flattened_data", None) or rgba.getdata
    opaque = 0
    magenta = 0
    for r, g, b, a in getter():
        if a > 20:
            opaque += 1
            if r > 220 and g < 40 and b > 220:
                magenta += 1
    return opaque, magenta


def make_grid(tiles, cols, out_path: Path):
    if not tiles:
        return
    tw, th = tiles[0][1].size
    header = 28
    rows = (len(tiles) + cols - 1) // cols
    canvas = Image.new("RGB", (cols * tw, rows * (th + header)), (28, 30, 36))
    draw = ImageDraw.Draw(canvas)
    for idx, (label, img) in enumerate(tiles):
        r, c = divmod(idx, cols)
        x, y = c * tw, r * (th + header)
        # Checkerboard backing for transparency clarity
        bg = Image.new("RGB", (tw, th), (42, 46, 54))
        bg.paste(img.convert("RGB"), (0, 0), img.convert("RGBA").split()[3])
        canvas.paste(bg, (x, y + header))
        draw.text((x + 8, y + 6), label, fill=(235, 240, 245))
    canvas.save(out_path)


def main() -> int:
    ap = argparse.ArgumentParser()
    ap.add_argument("--exe", default=str(ROOT / "Builds" / "DeskPet.exe"))
    ap.add_argument("--userdata", default=str(ROOT / "UserData"))
    ap.add_argument("--out", default=str(ROOT / "UnityLogs" / "clukay-full-verify"))
    args = ap.parse_args()

    out = Path(args.out).resolve()
    out.mkdir(parents=True, exist_ok=True)
    port = free_port()
    base = f"http://127.0.0.1:{port}"
    proc = subprocess.Popen([
        str(Path(args.exe).resolve()), "--no-tray",
        "--control-port", str(port),
        "--userdata", str(Path(args.userdata).resolve()),
    ])

    report = {"ok": False, "expressions": {}, "weapon": {}, "animations": {}}
    try:
        if not wait_ready(base, proc):
            raise RuntimeError(f"DeskPet.exe not ready (exit={proc.poll()})")

        # Freeze physics for deterministic expression/weapon/anim framing checks
        post_json(base + "/physics/control", {"frozen": True, "steps": 0, "dt": 0})

        # ------------------------------------------------------------------
        # 1. Facial Expressions & Blink across ALL 6 Clukay Skins
        # ------------------------------------------------------------------
        expr_tiles = []
        expr_results = {}
        presets = ["neutral", "blink", "smile", "happy", "surprised", "angry", "sad"]
        for cid in ["clukay_1105200", "clukay_1105201", "clukay_1105202", "clukay_1105203", "clukay_1105204", "clukay_1105205"]:
            post_json(base + "/character/load", {"id": cid, "forceReload": True})
            post_json(base + "/anim/seek", {"timeSec": 0.0})
            post_json(base + "/camera/set", {"preset": "face", "yawDeg": 0, "pitchDeg": 0, "distance": 0})
            imgs = {}
            for pr in presets:
                post_json(base + "/expression/set", {"preset": pr, "weight": 1.0})
                time.sleep(0.08)
                png = out / f"expr_{cid}_{pr}.png"
                png.write_bytes(http_get(base + "/capture.png?width=400&height=400"))
                imgs[pr] = Image.open(png).convert("RGBA")
                expr_tiles.append((f"{cid} | {pr}", imgs[pr]))
            base_opaque, base_mag = opaque_and_magenta(imgs["neutral"])
            skin_res = {"baseOpaque": base_opaque, "presets": {}, "ok": True}
            for pr in presets[1:]:
                dp = diff_pixels(imgs["neutral"], imgs[pr], threshold=10)
                op, mag = opaque_and_magenta(imgs[pr])
                area_ratio = abs(op - base_opaque) / float(max(1, base_opaque))
                # Must show clear facial movement AND must NOT explode (>15% silhouette jump)
                p_ok = dp >= 120 and area_ratio < 0.15 and mag == 0
                skin_res["presets"][pr] = {
                    "diffPixels": dp,
                    "opaqueRatioDelta": round(area_ratio, 4),
                    "magenta": mag,
                    "ok": p_ok,
                }
                if not p_ok:
                    skin_res["ok"] = False
            expr_results[cid] = skin_res
            post_json(base + "/expression/set", {"preset": "neutral", "weight": 1.0})
        make_grid(expr_tiles, cols=7, out_path=out / "expressions-contact-sheet.png")
        report["expressions"] = expr_results

        # ------------------------------------------------------------------
        # 2. Weapon Attachment (clukay_1105200)
        # ------------------------------------------------------------------
        post_json(base + "/character/load", {"id": "clukay_1105200", "forceReload": True})
        post_json(base + "/camera/set", {"preset": "yaw45", "yawDeg": 0, "pitchDeg": 0, "distance": 0})
        weapon_tiles = []
        weapon_checks = {}
        for clip, seek in [("BarrackIdle", 0.0), ("TouchGun", 2.0), ("InspectExclusive", 2.5)]:
            post_json(base + "/anim/play", {"clip": clip, "loop": False})
            post_json(base + "/anim/seek", {"timeSec": seek})
            r_off = post_json(base + "/weapon/toggle", {"id": "weapon", "visible": False})
            time.sleep(0.08)
            p_off = out / f"weapon_{clip}_off.png"
            p_off.write_bytes(http_get(base + "/capture.png?width=520&height=746"))
            im_off = Image.open(p_off).convert("RGBA")

            r_on = post_json(base + "/weapon/toggle", {"id": "weapon", "visible": True})
            time.sleep(0.08)
            p_on = out / f"weapon_{clip}_on.png"
            p_on.write_bytes(http_get(base + "/capture.png?width=520&height=746"))
            im_on = Image.open(p_on).convert("RGBA")

            dp = diff_pixels(im_off, im_on, threshold=12)
            op_on, mag_on = opaque_and_magenta(im_on)
            ok = bool(r_on.get("found")) and dp > 1500 and mag_on == 0
            weapon_checks[clip] = {
                "found": bool(r_on.get("found")),
                "diffPixels": dp,
                "magenta": mag_on,
                "ok": ok,
            }
            weapon_tiles.append((f"{clip} | Weapon OFF", im_off))
            weapon_tiles.append((f"{clip} | Weapon ON (diff={dp})", im_on))
        make_grid(weapon_tiles, cols=2, out_path=out / "weapon-compare.png")
        report["weapon"] = {"ok": all(v["ok"] for v in weapon_checks.values()), "clips": weapon_checks}
        post_json(base + "/weapon/toggle", {"id": "weapon", "visible": False})

        # ------------------------------------------------------------------
        # 3. Expanded Animations Showcase (clukay_1105200 + clukay_1105203)
        # ------------------------------------------------------------------
        anim_tiles = []
        anim_results = {}
        clips_to_test = [
            ("BarrackIdle", 0.0, False),
            ("Stretch", 3.0, False),
            ("TouchHead", 2.0, False),
            ("TouchPocket", 3.5, False),
            ("CameraLook", 2.5, False),
            ("EndingIdle", 0.5, False),
            ("Climb", 1.1, False),
            ("MoveOverCover", 0.55, False),
            ("Run", 0.25, True),
            ("NormalSkill", 1.8, True),
            ("UltraSkill", 2.0, True),
        ]
        post_json(base + "/character/load", {"id": "clukay_1105200", "forceReload": True})
        post_json(base + "/camera/set", {"preset": "yaw45", "yawDeg": 0, "pitchDeg": 0, "distance": 0})
        idle_img = None
        for clip, seek, show_weapon in clips_to_test:
            post_json(base + "/weapon/toggle", {"id": "weapon", "visible": show_weapon})
            post_json(base + "/anim/play", {"clip": clip, "loop": False})
            post_json(base + "/anim/seek", {"timeSec": seek})
            time.sleep(0.08)
            p = out / f"anim_{clip}.png"
            p.write_bytes(http_get(base + "/capture.png?width=520&height=746"))
            im = Image.open(p).convert("RGBA")
            op, mag = opaque_and_magenta(im)
            if clip == "BarrackIdle":
                idle_img = im
                dp = 0
                ok = op > 5000 and mag == 0
            else:
                dp = diff_pixels(idle_img, im, threshold=12)
                ok = dp > 3000 and mag == 0
            anim_results[clip] = {"seek": seek, "diffFromIdle": dp, "opaque": op, "magenta": mag, "ok": ok}
            anim_tiles.append((f"{clip} @{seek}s (diff={dp})", im))
        make_grid(anim_tiles, cols=4, out_path=out / "animations-contact-sheet.png")
        report["animations"] = {"ok": all(v["ok"] for v in anim_results.values()), "clips": anim_results}

        # ------------------------------------------------------------------
        # 4. Wedding (1105204) & Maid (1105205) High-Res Showcase + Actions
        # ------------------------------------------------------------------
        wm_tiles = []
        for cid, label in [("clukay_1105204", "Wedding"), ("clukay_1105205", "Maid")]:
            post_json(base + "/character/load", {"id": cid, "forceReload": True})
            for view, clip, seek, expr in [
                ("front", "BarrackIdle", 0.0, "smile"),
                ("yaw45", "TouchHead", 2.0, "happy"),
                ("yaw45", "Stretch", 3.0, "smile"),
                ("yaw135", "EndingIdle", 0.5, "neutral"),
            ]:
                post_json(base + "/camera/set", {"preset": view, "yawDeg": 0, "pitchDeg": 0, "distance": 0})
                post_json(base + "/anim/play", {"clip": clip, "loop": False})
                post_json(base + "/anim/seek", {"timeSec": seek})
                post_json(base + "/expression/set", {"preset": expr, "weight": 1.0})
                time.sleep(0.08)
                p = out / f"showcase_{cid}_{clip}_{view}.png"
                p.write_bytes(http_get(base + "/capture.png?width=640&height=920"))
                wm_tiles.append((f"{label} | {clip} ({view}, {expr})", Image.open(p).convert("RGBA")))
        make_grid(wm_tiles, cols=4, out_path=out / "wedding-maid-showcase.png")

        report["ok"] = (
            all(v["ok"] for v in expr_results.values())
            and report["weapon"]["ok"]
            and report["animations"]["ok"]
        )
    finally:
        if proc.poll() is None:
            proc.terminate()
        try:
            proc.wait(timeout=8)
        except subprocess.TimeoutExpired:
            proc.kill()

    (out / "report.json").write_text(json.dumps(report, ensure_ascii=False, indent=2) + "\n", "utf-8")
    print(f"clukay_full_verify -> {out / 'report.json'} (ok={report['ok']})")
    return 0 if report["ok"] else 1


if __name__ == "__main__":
    raise SystemExit(main())
