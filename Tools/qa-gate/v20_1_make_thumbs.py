#!/usr/bin/env python3
"""v20.1 roster thumbnails: offline generator from existing temp/ runtime captures.

Creates UserData/Cache/thumbs/<manifestId>.png (256x256 RGBA, transparent bg,
face/portrait-focused, square crop -> no stretching) for as many visible manifests
as possible, plus temp/v20_1_work/thumbs_report.json and thumbs_preview.png.

Design / contract:
  * Read-only inputs: UserData/Characters/*/pet.manifest.json and temp/ captures.
  * Hidden manifests (hidden == true, 4 files) are excluded: 211 visible of 215.
  * Only temp/ runtime captures/screenshots are used as art. We never read from
    UserData/Characters/**/textures, and never write under Characters/**.
  * No background matting is performed: every chosen source already has an alpha
    background (RGBA). Transparent pixels are preserved through a premultiplied-
    alpha Lanczos resize so edges do not get dark/white halos.
  * Direct captures are preferred. If a skin has no distinct capture, a same-
    character mainline capture is reused (then same-character dorm capture);
    every reuse is recorded in the report (sourceType + donorManifestId).
  * Missing characters are skipped (no fabrication); UI falls back to badge.

Run (bundled Python has Pillow + numpy):
  <bundled python> Tools/qa-gate/v20_1_make_thumbs.py
  <bundled python> Tools/qa-gate/v20_1_make_thumbs.py --check   # validate only
  <bundled python> Tools/qa-gate/v20_1_make_thumbs.py --dry-run
"""
from __future__ import annotations

import argparse, hashlib, json, math, sys, time
from collections import Counter, OrderedDict, defaultdict
from pathlib import Path

import numpy as np
import PIL
from PIL import Image, ImageDraw, ImageFont

OUT_SIZE = 256
GAME_ORDER = ["gfl2", "wuwa", "zzz", "endfield", "snowbreak", "scsp", "gakumas"]
GAME_LABEL = {
    "gfl2": "少女前线2：追放 (GFL2)",
    "wuwa": "鸣潮 (Wuthering Waves)",
    "zzz": "绝区零 (ZZZ)",
    "endfield": "明日方舟：终末地 (Endfield)",
    "snowbreak": "尘白禁区 (Snowbreak)",
    "scsp": "闪耀色彩 SCSP (Shiny Colors)",
    "gakumas": "学园偶像大师 (Gakuen Idolmaster)",
}

# Source framing / crop rules -------------------------------------------------
# 720x1024 face-cam frame: a 576x576 square from just above the hair top is the
# face + shoulders portrait crop that was visually checked on the contact sheet.
DEFAULT_720_CROP = {"size": 576, "top_pad": 26}
DEFAULT_540_CROP = {"size": 432, "top_pad": 20}
# Zoomed face-cam frames (SCSP / gakumas): the face is much larger in frame; a
# full-width 720 square starting just below hair top keeps the whole face.
ZOOM_CROP_IDS = {
    "scsp_hiori", "scsp_kaho", "scsp_kogane", "scsp_mamimi", "scsp_mano",
    "scsp_meguru", "gakumas_hski",
}
# Explicit pixel boxes (source coordinates, square side S). Used only where the
# default framing does not fit: ultra-close-up face cams, or face extraction
# from an otherwise full-body screenshot. Comments include the reason.
FIXED_CROPS = {
    # Alva (gfl2_1106501/1106502): supplied "face" capture is an extreme close-up
    # (only top of head at y<200; chin reaches y~1000). A 720 square from y=304
    # includes eyes/glasses/mouth/chin; top hair is cropped (checked visually).
    "gfl2_1106501": {"x": 0, "y": 304, "size": 720},
    "gfl2_1106502": {"x": 0, "y": 304, "size": 720},
    # Lewis (刘易斯 1106201): only capture is Stage-C face-cam aux shot 540x760.
    "gfl2_1106201": {"x": 54, "y": 175, "size": 432},
    # Koleda/克莱妲 (1107901): only capture is a 540x760 full-body shot with eyes
    # closed; 216 px head-only crop, 1.185x upscale (reported in validation).
    "gfl2_1107901": {"x": 148, "y": 92, "size": 216},
    # Victor/维克托 (1104401): only capture is the 1040x1492 stock_regular
    # full-body screenshot; 300 px head/upper crop (fits 256 without upscale).
    "gfl2_1104401": {"x": 410, "y": 195, "size": 300},
}


def _rel(root: Path, p: Path) -> str:
    try:
        return p.resolve().relative_to(root.resolve()).as_posix()
    except Exception:
        return p.as_posix()


def game_norm(mid: str, game: str) -> str:
    """Tolerate both old (custom) and cleaned (scsp/gakumas) game enum values."""
    if game in GAME_ORDER:
        return game
    if mid.startswith("scsp_"):
        return "scsp"
    if mid.startswith("gakumas_"):
        return "gakumas"
    return game or "unknown"


def collect_visible(root: Path):
    ch = root / "UserData" / "Characters"
    rows, hidden, errors = [], [], []
    all_n = 0
    for mf in sorted(ch.glob("*/pet.manifest.json")):
        all_n += 1
        try:
            data = json.loads(mf.read_text(encoding="utf-8"))
        except Exception as e:  # a broken manifest just gets reported
            errors.append({"path": _rel(root, mf), "error": str(e)})
            continue
        mid = str(data.get("id") or mf.parent.name)
        item = {
            "id": mid, "game": game_norm(mid, data.get("game", "")),
            "displayName": data.get("displayName") or mid,
            "dir": mf.parent.name, "manifest": _rel(root, mf),
        }
        if data.get("hidden") is True:
            hidden.append(mid)
            continue
        rows.append(item)
    def sk(v):
        return (GAME_ORDER.index(v["game"]) if v["game"] in GAME_ORDER else 99, v["id"])
    rows.sort(key=sk)
    return rows, all_n, hidden, errors


def _char_key(v):
    # displayName is "<角色>·<皮肤名>" (dorm: "<角色>·休息室常服").
    return v["displayName"].split("·")[0].strip()


def direct_candidates(mid: str):
    """Ordered, explicit per-id candidate source lists (first existing wins).

    All paths are relative to temp/. IDs come from visible manifests. Every list
    was verified against the temp/ capture tree; fallbacks make the script robust
    if a newer/older capture copy exists instead. No userdata/texture copies here.
    """
    o = []
    if mid.startswith("wuwa_"):
        o += [f"v20_ab/v20_runs/v20_A/shots/{mid}/r1__face.png"]
        if mid == "wuwa_1304":
            o += [f"wuwa/frames/{mid}_face.png"]
        o += [f"wuwa/batch1/frames/{mid}_face.png",
              f"wave2_expand/wuwa_work/batch2/frames/{mid}_face.png"]
    elif mid.startswith("zzz_"):
        if mid == "zzz_ellen":
            o += [f"v20_ab/v20_runs/v20_A/shots/{mid}/r1__face.png"]
        o += [f"zzz/batch1/shots/{mid}_face.png",
              f"wave2_expand/zzz_work/batch2/shots/{mid}_face.png"]
    elif mid.startswith("endfield_"):
        al = mid.split("_", 1)[1]
        if mid in ("endfield_aglina", "endfield_laevat", "endfield_pelica"):
            o += [f"v20_ab/v20_runs/v20_A/shots/{mid}/r1__face.png",
                  f"endfield/batch1_{al}_face.png"]
        elif mid in ("endfield_aurora", "endfield_avywen", "endfield_azrila",
                     "endfield_chen", "endfield_seraph", "endfield_yvonne"):
            o += [f"v20_ab/v20_runs/v20_endfield_other_face/shots/{mid}/r1__face.png",
                  f"endfield/batch1_{al}_face.png"]
        else:
            o += [f"wave2_expand/endfield_work/batch2_{al}_face.png",
                  f"endfield/batch2_{al}_face.png"]
    elif mid.startswith("snowbreak_"):
        o += [f"snowbreak/batch1/frames/{mid}_face.png",
              f"snowbreak/frames/{mid}_face.png"]
    elif mid.startswith("scsp_"):
        o += [f"scsp/batch1/captures/{mid}/frames/{mid}_face.png",
              f"scsp_mano/frames/{mid}_face.png"]
    elif mid == "gakumas_hski":
        o += ["gakumas/frames/gakumas_hski_face.png",
              "gakumas/ab_no_outline/gakumas_hski_face.png"]
    else:  # gfl2: per-character best/latest capture (visually checked sheet)
        if mid == "clukay_1105200":
            o += ["v20_ab/v20_runs/v20_A/shots/clukay_1105200/r1__face.png",
                  "v20_ab/gold_audit/gold-clukay_1105200/frames/cam_face.png",
                  "realfix_audit/clukay_1105200/frames/cam_face.png"]
        elif mid == "clukay_1105201":
            o += ["realgame_audit/clukay_1105201/frames/cam_face.png"]
        elif mid == "clukay_1105203":
            o += ["realfix_audit_final/clukay_1105203/frames/cam_face.png",
                  "realfix_audit/clukay_1105203/frames/cam_face.png"]
        elif mid == "clukay_1105204":
            o += ["realfix_audit_final/clukay_1105204/frames/cam_face.png",
                  "realgame_audit/clukay_1105204/frames/cam_face.png"]
        elif mid == "gfl2_1106701":
            o += ["v20_ab/gold_audit/gold-gfl2_1106701/frames/cam_face.png",
                  "phase3_xpbd/stage2/audit/gfl2_1106701/frames/cam_face.png"]
        elif mid == "gfl2_1106702":
            o += ["realfix_audit_final/gfl2_1106702/frames/cam_face.png",
                  "realfix_audit/gfl2_1106702/frames/cam_face.png"]
        elif mid == "gfl2_1106402":
            o += ["realgame_audit/gfl2_1106402/frames/cam_face.png",
                  "stage_c2_verify/gold_1106402/frames/cam_face.png",
                  "stage_c_verify/gold_1106402/frames/cam_face.png"]
        elif mid == "gfl2_dorm_helen":
            o += ["phase3_dorm_batch1_qa/audit/gfl2_dorm_helen/frames/cam_face.png",
                  "v20_ab/gold_audit/gold-gfl2_dorm_helen/frames/cam_face.png",
                  "v20_ab/v20_runs/v20_A/shots/gfl2_dorm_helen/r1__face.png"]
        elif mid == "gfl2_dorm_clukay":
            o += ["stage_c2_verify/d2_gfl2_dorm_clukay_face.png",
                  "realfix_audit_final/gfl2_dorm_clukay/frames/cam_face.png",
                  "phase3_dorm_batch1_qa/audit/gfl2_dorm_clukay_control/frames/cam_face.png"]
        elif mid == "gfl2_dorm_loreley":
            o += ["stage_c2_verify/d2_gfl2_dorm_loreley_face.png",
                  "realfix_audit/gfl2_dorm_loreley/frames/cam_face.png"]
        elif mid in ("gfl2_dorm_florence", "gfl2_dorm_suomi"):
            o += [f"stage_c2_verify/d2_{mid}_face.png"]
        elif mid.startswith("gfl2_dorm_"):
            o += [f"phase3_dorm_batch1_qa/audit/{mid}/frames/cam_face.png"]
        elif mid in ("gfl2_1103902", "gfl2_1105603", "gfl2_1106901"):
            o += [f"clipping_fix_v17/audit/{mid}/frames/cam_face.png"]
        elif mid in ("gfl2_1104700", "gfl2_1104701", "gfl2_1107401",
                     "gfl2_1108200", "gfl2_1108300"):
            o += [f"phase3_xpbd/stage2/audit/{mid}/frames/cam_face.png"]
        elif mid in ("gfl2_1108301", "gfl2_1108500"):
            o += [f"phase3_xpbd/audit/{mid}/frames/cam_face.png"]
        elif mid in ("gfl2_1106501", "gfl2_1106502"):
            o += [f"v19_fix_work/shots/alva_{mid}_face.png"]
        elif mid == "gfl2_1106100":
            # face capture is a 9x extreme close-up; the mesh-fix upper shot gives
            # a consistent face/head portrait matching all other cards.
            o += ["v19_fix_work/shots/mesh_gfl2_1106100_upper.png",
                  "v19_fix_work/shots/mesh_gfl2_1106100_face.png"]
        elif mid == "gfl2_1104800":
            o += ["v19_fix_work/shots/mesh_gfl2_1104800_upper.png",
                  "v19_audit/captures/qiuhua_upper.png"]
        elif mid in ("gfl2_1107600", "gfl2_1108000", "gfl2_1108400", "gfl2_1108800"):
            o += [f"v19_fix_work/shots/mesh_{mid}_upper.png"]
        elif mid == "gfl2_1106201":
            # Stage-C aux face-cam capture (glasses OFF avoids covering the face)
            o += ["stage_c_verify/s1_lewis_off.png", "stage_c_verify/s1_lewis_on.png"]
        elif mid == "gfl2_1107901":
            o += ["stage_c_verify/s1_koleda_p2.png", "stage_c_verify/s1_koleda_p3_f.png"]
        elif mid == "gfl2_1104401":
            # only capture for Victor is the v19 stock full-body screenshot
            o += ["v19_audit/captures/stock_regular_gfl2_1104401.png",
                  "v19_fix_work/shots/stock_regular_gfl2_1104401.png"]
    return o


def find_direct(vis, temp: Path):
    direct = {}
    for v in vis:
        for rel in direct_candidates(v["id"]):
            if (temp / rel).is_file():
                direct[v["id"]] = rel
                break
    return direct


def _tail_num(mid: str):
    try:
        return int(mid.rsplit("_", 1)[-1])
    except Exception:
        return 10 ** 9


def build_reuse(vis, direct):
    """Return {missing_id: (donor_id, sourceType)} for same-character reuse."""
    groups = defaultdict(list)
    for v in vis:
        if v["game"] == "gfl2":
            groups[_char_key(v)].append(v["id"])
    reuse, missing = {}, []
    for v in vis:
        mid = v["id"]
        if mid in direct or v["game"] != "gfl2":
            continue
        donors = [d for d in groups[_char_key(v)] if d in direct]
        if not donors:
            missing.append(mid)
            continue
        mainline = [d for d in donors if not d.startswith("gfl2_dorm_")]
        if mainline:
            if _char_key(v) == "可露凯":
                # no distinct capture for 5202/5205; 5201 is same pale-green hair/
                # green eyes as the 5205 full-body evidence shot and has eyes open
                # (5200 face-cam is obscured by the cap).
                donor = "clukay_1105201" if "clukay_1105201" in mainline else sorted(mainline)[0]
            else:
                # nearest captured mainline skin of the same character
                donor = min(mainline, key=lambda d: (abs(_tail_num(d) - _tail_num(mid)), d))
            reuse[mid] = (donor, "reuse_same_character")
        else:
            # only a dorm-outfit face capture exists for this character
            donor = sorted(donors)[0]
            reuse[mid] = (donor, "reuse_same_character_dorm_capture")
    return reuse, missing


def robust_top(alpha: np.ndarray) -> int:
    rows = (alpha > 8).sum(axis=1)
    ys = np.where(rows >= 4)[0]
    return int(ys[0]) if len(ys) else 0


def resolve_crop(mid: str, src_rel: str, im: Image.Image):
    """Return square crop (x0,y0,x1,y1) in source pixels. No resizing here."""
    W, H = im.size
    alpha = np.asarray(im.getchannel("A"))
    ytop = robust_top(alpha)
    if mid in FIXED_CROPS:
        c = FIXED_CROPS[mid]
        S, x0, y0 = c["size"], c["x"], c["y"]
    elif mid in ZOOM_CROP_IDS:
        S = min(720, W, H)
        x0 = (W - S) // 2
        y0 = max(0, min(ytop + 30, H - S))
    elif (W, H) == (720, 1024):
        S = DEFAULT_720_CROP["size"]
        x0 = (W - S) // 2
        y0 = max(0, min(ytop - DEFAULT_720_CROP["top_pad"], H - S))
    elif (W, H) == (540, 760):
        S = DEFAULT_540_CROP["size"]
        x0 = (W - S) // 2
        y0 = max(0, min(ytop - DEFAULT_540_CROP["top_pad"], H - S))
    else:
        S = int(round(min(W, H) * 0.8))
        x0 = (W - S) // 2
        y0 = max(0, min(ytop - int(round(S * 0.045)), H - S))
    x0 = max(0, min(int(x0), W - S)); y0 = max(0, min(int(y0), H - S))
    box = (x0, y0, x0 + S, y0 + S)
    assert box[2] - box[0] == box[3] - box[1] and 0 <= box[0] < box[2] <= W and 0 <= box[1] < box[3] <= H, (mid, box, (W, H))
    return box


def render_thumb(src_im: Image.Image, crop, out_size: int = OUT_SIZE) -> Image.Image:
    """Square crop -> premultiplied-alpha Lanczos resize -> straight-alpha RGBA."""
    region = src_im.convert("RGBA").crop(crop)
    arr = np.asarray(region).astype(np.float32)
    a = arr[..., 3:4] / 255.0
    pm = arr[..., :3] * a  # premultiplied RGB avoids halos on transparent edges
    pm_im = Image.fromarray(np.clip(pm + 0.5, 0, 255).astype(np.uint8), "RGB")
    a_im = Image.fromarray(arr[..., 3].astype(np.uint8), "L")
    res = Image.Resampling.LANCZOS
    pm_r = np.asarray(pm_im.resize((out_size, out_size), res)).astype(np.float32)
    a_r = np.asarray(a_im.resize((out_size, out_size), res)).astype(np.float32)
    af = a_r / 255.0
    rgb = np.zeros_like(pm_r)
    m = af > 1e-4
    rgb[m] = np.clip(pm_r[m] / af[m][:, None], 0, 255)
    out = np.dstack([np.clip(rgb + 0.5, 0, 255).astype(np.uint8), np.clip(a_r + 0.5, 0, 255).astype(np.uint8)])
    out[out[..., 3] == 0, :3] = 0
    return Image.fromarray(out, "RGBA")


def direct_type(mid: str, src_rel: str) -> str:
    base = src_rel.rsplit("/", 1)[-1]
    if src_rel.startswith("stage_c_verify/s1_lewis"):
        return "direct_facecam_stage_c"
    if mid in ("gfl2_1107901", "gfl2_1104401"):
        return "direct_fullbody_crop"
    if base.endswith("_upper.png"):
        return "direct_upper_capture"
    return "direct_face_capture"


def sha256_file(p: Path) -> str:
    h = hashlib.sha256()
    with open(p, "rb") as f:
        for chunk in iter(lambda: f.read(1 << 20), b""):
            h.update(chunk)
    return h.hexdigest()


def alpha_stats(path: Path):
    im = Image.open(path)
    a = np.asarray(im.convert("RGBA").getchannel("A"))
    return {
        "width": im.width, "height": im.height, "mode": im.mode,
        "alphaMin": int(a.min()), "alphaMax": int(a.max()),
        "transparentPct": round(float((a < 8).mean() * 100.0), 2),
        "opaquePct": round(float((a > 240).mean() * 100.0), 2),
        "meanAlpha": round(float(a.mean()), 2),
    }


# ------------------------------ main build ----------------------------------
def build(root: Path, dry_run: bool = False, write_preview: bool = True, skip_existing: bool = False):
    temp = root / "temp"
    work = temp / "v20_1_work"
    thumbs = root / "UserData" / "Cache" / "thumbs"
    work.mkdir(parents=True, exist_ok=True)
    if not dry_run:
        thumbs.mkdir(parents=True, exist_ok=True)
    vis, all_n, hidden, manifest_errors = collect_visible(root)
    byid = {v["id"]: v for v in vis}
    direct = find_direct(vis, temp)
    reuse, no_capture = build_reuse(vis, direct)
    missing = [v["id"] for v in vis if v["id"] not in direct and v["id"] not in reuse]
    plan = {}  # id -> dict for report
    source_images = {}

    def get_img(rel):
        if rel not in source_images:
            source_images[rel] = Image.open(temp / rel).convert("RGBA")
        return source_images[rel]

    # --- direct ids ---
    for v in vis:
        mid = v["id"]
        if mid not in direct:
            continue
        rel = direct[mid]
        im = get_img(rel)
        crop = resolve_crop(mid, rel, im)
        S = crop[2] - crop[0]
        st = direct_type(mid, rel)
        plan[mid] = {
            "manifestId": mid, "displayName": v["displayName"], "game": v["game"],
            "thumb": f"UserData/Cache/thumbs/{mid}.png",
            "source": f"temp/{rel}", "sourceType": st,
            "sourceManifestId": mid, "donorManifestId": None, "isReuse": False,
            "uniqueSource": True, "crop": list(crop), "sourceSize": [im.width, im.height],
            "cropSize": S, "resampleScale": round(OUT_SIZE / S, 4),
        }
        if not dry_run:
            dst = thumbs / f"{mid}.png"
            if not (skip_existing and dst.is_file()):
                out = render_thumb(im, crop)
                out.save(dst, "PNG", optimize=True)

    # --- reuse ids: byte-copy the donor render, record the donor source/crop ---
    for mid, (donor, stype) in reuse.items():
        d = plan[donor]
        v = byid[mid]
        plan[mid] = {
            "manifestId": mid, "displayName": v["displayName"], "game": v["game"],
            "thumb": f"UserData/Cache/thumbs/{mid}.png",
            "source": d["source"], "sourceType": stype,
            "sourceManifestId": donor, "donorManifestId": donor, "isReuse": True,
            "uniqueSource": False, "crop": d["crop"], "sourceSize": d["sourceSize"],
            "cropSize": d["cropSize"], "resampleScale": d["resampleScale"],
            "reuseNote": ("No distinct capture of this skin; same-character face capture reused."
                          if stype == "reuse_same_character" else
                          "No mainline capture; same-character dorm-outfit face capture reused."),
        }
        if not dry_run:
            dst = thumbs / f"{mid}.png"; src_bytes = (thumbs / f"{donor}.png").read_bytes()
            # skip_existing: leave already-good reuse files untouched unless the donor
            # itself was regenerated (byte difference => refresh so twins stay identical)
            if not (skip_existing and dst.is_file() and dst.read_bytes() == src_bytes):
                dst.write_bytes(src_bytes)

    # deterministic report ordering: game order then id
    ordered_ids = [v["id"] for v in vis]
    per_manifest = OrderedDict()
    for mid in ordered_ids:
        if mid in plan:
            per_manifest[mid] = plan[mid]
        else:
            v = byid[mid]
            why = ("no runtime face capture found under temp/ for this character "
                   "(mainline or dorm); skipped rather than fabricate art")
            per_manifest[mid] = {
                "manifestId": mid, "displayName": v["displayName"], "game": v["game"],
                "thumb": None, "source": None, "sourceType": None,
                "sourceManifestId": None, "donorManifestId": None, "isReuse": False,
                "uniqueSource": False, "missing": True, "reason": why,
            }
    missing_rows = [{"manifestId": mid, "displayName": byid[mid]["displayName"],
                     "game": byid[mid]["game"], "reason": "no runtime face capture for this character under temp/"}
                    for mid in ordered_ids if mid not in plan]

    # ----- validation of PNG outputs -----
    checks = []
    validation = {"expected": {"size": [OUT_SIZE, OUT_SIZE], "mode": "RGBA", "transparentBackground": True},
                  "checkedFiles": 0, "failures": [], "warnings": []}
    if not dry_run:
        for mid in ordered_ids:
            if mid not in plan:
                continue
            p = thumbs / f"{mid}.png"
            c = {"manifestId": mid}
            if not p.is_file():
                c["ok"] = False; c["error"] = "file missing"
                validation["failures"].append(c); checks.append(c); continue
            try:
                st = alpha_stats(p)
            except Exception as e:
                c["ok"] = False; c["error"] = str(e)
                validation["failures"].append(c); checks.append(c); continue
            c.update(st)
            c["bytes"] = p.stat().st_size
            c["sha256"] = sha256_file(p)
            errs = []
            if (st["width"], st["height"]) != (OUT_SIZE, OUT_SIZE): errs.append("size")
            if st["mode"] != "RGBA": errs.append("mode")
            if st["alphaMin"] != 0: errs.append("no fully transparent pixels")
            if st["alphaMax"] < 250: errs.append("no opaque pixels")
            if st["transparentPct"] < 5.0: errs.append("transparentPct<5")
            if st["opaquePct"] < 2.0: errs.append("opaquePct<2")
            if st["meanAlpha"] < 20: errs.append("meanAlpha<20 (empty image)")
            if errs:
                c["ok"] = False; c["errors"] = errs
                validation["failures"].append(c)
            else:
                c["ok"] = True
            if st["transparentPct"] < 10.0:
                validation["warnings"].append({"manifestId": mid, "warning": "low transparentPct", "value": st["transparentPct"]})
            checks.append(c)
            plan[mid]["output"] = {**st, "bytes": c["bytes"], "sha256": c["sha256"]}
        validation["checkedFiles"] = len(checks)
        validation["okCount"] = sum(1 for c in checks if c.get("ok"))
        validation["passed"] = not validation["failures"] and validation["okCount"] == len(plan)
        # reuse must be byte-identical to its donor, and donor crop/report equal
        bad_reuse = []
        for mid, (donor, _st) in reuse.items():
            hp = thumbs / f"{mid}.png"; dp = thumbs / f"{donor}.png"
            if not (hp.is_file() and dp.is_file() and hp.read_bytes() == dp.read_bytes()):
                bad_reuse.append(mid)
        validation["reuseByteIdentical"] = (not bad_reuse)
        validation["reuseMismatches"] = bad_reuse
        if bad_reuse: validation["failures"].append({"reuseNotIdentical": bad_reuse})
        # unexpected files in thumbs/ (not ours; report only, never delete)
        expected_names = {f"{mid}.png" for mid in plan}
        actual_names = {p.name for p in thumbs.glob("*.png")} if thumbs.is_dir() else set()
        validation["unexpectedThumbFiles"] = sorted(actual_names - expected_names)
        # crop validation from plan (record-time, independent of PNG render)
        bad_crop = []
        ups = []
        for mid, e in plan.items():
            x0, y0, x1, y1 = e["crop"]; W, H = e["sourceSize"]
            if not (x1 - x0 == y1 - y0 and x0 >= 0 and y0 >= 0 and x1 <= W and y1 <= H):
                bad_crop.append(mid)
            if e["resampleScale"] > 1.0: ups.append({"manifestId": mid, "scale": e["resampleScale"]})
        validation["allCropsSquareInBounds"] = (not bad_crop)
        validation["badCrops"] = bad_crop
        validation["upscaled"] = sorted(ups, key=lambda x: -x["scale"])
        validation["downscaledCount"] = len(plan) - len(ups)
        validation["allSourcesExist"] = all((temp / e["source"][5:]).is_file() for e in plan.values())
        validation["transparentPctRange"] = [min(e["output"]["transparentPct"] for e in plan.values()), max(e["output"]["transparentPct"] for e in plan.values())]
        validation["opaquePctRange"] = [min(e["output"]["opaquePct"] for e in plan.values()), max(e["output"]["opaquePct"] for e in plan.values())]
    else:
        validation["skipped"] = "dry-run"

    # ----- coverage & source accounting -----
    by_game = OrderedDict()
    for g in GAME_ORDER:
        gv = [v for v in vis if v["game"] == g]
        cov = [v for v in gv if v["id"] in plan]
        dct = [v for v in cov if plan[v["id"]]["sourceType"].startswith("direct_")]
        reu = [v for v in cov if plan[v["id"]]["isReuse"]]
        by_game[g] = {"label": GAME_LABEL[g], "visible": len(gv), "covered": len(cov),
                      "direct": len(dct), "reused": len(reu), "missing": len(gv) - len(cov),
                      "coveragePct": round(100.0 * len(cov) / len(gv), 2) if gv else 0.0}
    if manifest_errors or any(v["game"] not in GAME_ORDER for v in vis):
        by_game["other"] = {"label": "other/unclassified", "visible": len([v for v in vis if v["game"] not in GAME_ORDER]),
                            "covered": len([v for v in vis if v["game"] not in GAME_ORDER and v["id"] in plan]),
                            "direct": 0, "reused": 0, "missing": 0, "coveragePct": 0.0}
    src_to_ids = defaultdict(list)
    for mid in ordered_ids:
        if mid in plan:
            src_to_ids[plan[mid]["source"]].append(mid)
    src_list = []
    for src, ids in sorted(src_to_ids.items()):
        a = next(mid for mid in ids if plan[mid]["sourceManifestId"] == mid and not plan[mid]["isReuse"])
        src_list.append({"source": src, "directManifestId": a, "sourceType": plan[a]["sourceType"],
                         "usedBy": ids, "n": len(ids)})
    cov_n = len(plan)
    direct_n = sum(1 for e in plan.values() if not e["isReuse"])
    reuse_main_n = sum(1 for e in plan.values() if e["sourceType"] == "reuse_same_character")
    reuse_dorm_n = sum(1 for e in plan.values() if e["sourceType"] == "reuse_same_character_dorm_capture")
    st_counts = dict(sorted(Counter(e["sourceType"] for e in plan.values()).items()))
    type_legend = {
        "direct_face_capture": "exact manifest id; per-id face-cam / face-framed capture (720x1024 or 540x760 RGBA)",
        "direct_upper_capture": "exact manifest id; upper-body capture from mesh-fix shots (no face-cam existed)",
        "direct_facecam_stage_c": "exact manifest id; Stage-C face-cam aux capture (540x760)",
        "direct_fullbody_crop": "exact manifest id; face/upper crop from the only available fullbody screenshot",
        "reuse_same_character": "no distinct face capture of this skin; nearest same-character mainline face capture reused",
        "reuse_same_character_dorm_capture": "no mainline capture for this character; same-character dorm-outfit face capture reused",
    }
    clukay_ids = [mid for mid in ordered_ids if mid.startswith("clukay_") or mid == "gfl2_dorm_clukay"]
    clukay = {
        "visible": len(clukay_ids), "covered": sum(1 for mid in clukay_ids if mid in plan),
        "direct": [mid for mid in clukay_ids if mid in plan and not plan[mid]["isReuse"]],
        "reused": [mid for mid in clukay_ids if mid in plan and plan[mid]["isReuse"]],
        "missing": [mid for mid in clukay_ids if mid not in plan],
        "uniqueSourceFiles": len({plan[mid]["source"] for mid in clukay_ids if mid in plan}),
        "sources": {mid: plan[mid]["source"] for mid in clukay_ids if mid in plan},
    }
    missing_by_char = Counter()
    for mid in ordered_ids:
        if mid in plan or byid[mid]["game"] != "gfl2":
            continue
        missing_by_char[_char_key(byid[mid])] += 1
    report = {
        "schema": "deskpet.v20_1.thumbs_report/1",
        "generatedAt": time.strftime("%Y-%m-%dT%H:%M:%S%z"),
        "generator": {"script": _rel(root, Path(__file__)), "python": sys.version.split()[0],
                      "pillow": PIL.__version__, "numpy": np.__version__},
        "projectRoot": str(root),
        "inputs": {"manifestGlob": "UserData/Characters/*/pet.manifest.json",
                   "visibleRule": "manifest.hidden is not True",
                   "captureRoot": "temp/ (read-only)",
                   "texturesUsedAsArt": False,
                   "sourceDirExclusions": ["v19_userdata / userdata copies", "Characters/*/textures",
                         "temp/v20_ab/qa_work duplicate captures", "contact sheets (unless an individual face capture existed)"]},
        "counts": {
            "totalManifests": all_n, "hiddenExcluded": len(hidden), "visible": len(vis),
            "covered": cov_n, "missing": len(vis) - cov_n,
            "coveragePct": round(100.0 * cov_n / len(vis), 2) if vis else 0.0,
            "direct": direct_n, "reused": cov_n - direct_n,
            "reuseSameCharacter": reuse_main_n, "reuseSameCharacterDormCapture": reuse_dorm_n,
            "uniqueSourceFiles": len(src_list), "uniqueSourceManifestIds": len(src_list),
            "outputPngs": cov_n,
        },
        "hiddenExcludedIds": sorted(hidden),
        "countsByGame": by_game,
        "clukay7": clukay,
        "sourceTypeLegend": type_legend,
        "sourceTypeCounts": st_counts,
        "uniqueSourceUsage": src_list,
        "perManifest": per_manifest,
        "missing": missing_rows,
        "missingByGame": {g: by_game[g]["missing"] for g in by_game},
        "missingGfl2Characters": dict(sorted(missing_by_char.items(), key=lambda kv: (-kv[1], kv[0]))),
        "validation": validation,
        "issues": [],
    }
    # human-readable issues / caveats
    issues = []
    issues.append(f"Coverage {cov_n}/{len(vis)} ({report['counts']['coveragePct']}%). Missing {len(vis)-cov_n} are ALL GFL2 characters with no runtime face capture anywhere under temp/; no textures/art was fabricated, UI badge fallback should be used.")
    issues.append("No distinct capture exists for clukay_1105202 and clukay_1105205; both reuse the clukay_1105201 face (recorded in perManifest with sourceType=reuse_same_character, donorManifestId=clukay_1105201). clukay has 5 direct source images for 7 skins.")
    issues.append("GFL2 mains with only a dorm-outfit face capture (used for their mainline skins): gfl2_1101500-1502, 1102100-2102, 1102300-2301, 1102500-2502, 1102700-2701, 1102900-2901, 1103400-3403, 1104200-4201, 1105300-5301, 1103200/3203. Visually checked: same character face; outfit is dorm variant.")
    issues.append("Quality caveats: gfl2_1107901 (Koleda) only exists in a 540x760 full-body capture with eyes closed -> 216px crop upscaled 1.185x; gfl2_1104401 (Victor) only exists in a 1040x1492 stock_regular full-body screenshot -> 300px head crop (no upscale); gfl2_1106201 (Lewis) is a Stage-C 540x760 face-cam aux shot.")
    issues.append("gfl2_1106100, 1104800, 1107600, 1108000, 1108400, 1108800 use the v19_fix_work mesh-fix upper-body captures (exact id, no face-cam existed for 4800/7600/8000/8400/8800; 6100 face-cam was an extreme 9x zoom and rejected for the consistent upper shot).")
    issues.append("SCSP/gakumas captures are zoomed-in face framing; cropped as full-width 720 squares starting ytop+30 to keep the whole face. Alva 1106501/1106502 extreme close-ups are cropped 0,304,720,1024 (top hair trimmed, full eyes/glasses/mouth/chin kept); Alva 1106500 reuses the 1106501 face.")
    issues.append("All used sources already had transparent alpha backgrounds; no background was removed/matted. Alpha preserved via premultiplied Lanczos. Sources under temp only; no v19_userdata/texture copies used.")
    issues.append("Hidden manifests excluded (not generated): " + ", ".join(sorted(hidden)))
    report["issues"] = issues

    # ----- write report -----
    rp = work / "thumbs_report.json"
    if not dry_run:
        rp.write_text(json.dumps(report, ensure_ascii=False, indent=2), encoding="utf-8")
    # ----- preview contact sheet -----
    if write_preview and not dry_run:
        preview_path = work / "thumbs_preview.png"
        make_preview(root, vis, byid, plan, report, preview_path)
        report["preview"] = _rel(root, preview_path)
        rp.write_text(json.dumps(report, ensure_ascii=False, indent=2), encoding="utf-8")
    print(json.dumps({"covered": cov_n, "visible": len(vis), "direct": direct_n, "reused": cov_n - direct_n,
                      "missing": len(vis) - cov_n, "uniqueSources": len(src_list),
                      "byGame": {g: (by_game[g]["covered"], by_game[g]["visible"]) for g in by_game},
                      "validationPassed": validation.get("passed"),
                      "dryRun": dry_run}, ensure_ascii=False, indent=2))
    return report


def _font(size: int, bold: bool = False):
    cands = ["C:/Windows/Fonts/msyhbd.ttc" if bold else "C:/Windows/Fonts/msyh.ttc",
             "C:/Windows/Fonts/simhei.ttf", "C:/Windows/Fonts/arial.ttf"]
    for c in cands:
        try:
            return ImageFont.truetype(c, size)
        except Exception:
            pass
    return ImageFont.load_default()


def _fit_text(draw, text, font, maxw):
    if draw.textlength(text, font=font) <= maxw:
        return text
    t = text
    while t and draw.textlength(t + "…", font=font) > maxw:
        t = t[:-1]
    return (t + "…") if t else "…"


def _rounded_mask(size, radius):
    m = Image.new("L", (size, size), 0)
    ImageDraw.Draw(m).rounded_rectangle([0, 0, size - 1, size - 1], radius=radius, fill=255)
    return m


def make_preview(root: Path, vis, byid, plan, report, out_path: Path):
    """PIL contact sheet: covered thumbs on dark cards, grouped by game, all labeled; missing list footer."""
    cols = 8
    cell_w, cell_h = 212, 196
    thumb_px = 148
    M = 24
    W = cols * cell_w + 2 * M
    covered = [v for v in vis if v["id"] in plan]
    # group per game, GFL2 skins of same character adjacent; clukay first for emphasis
    ordered = []
    for g in GAME_ORDER + sorted({v["game"] for v in vis if v["game"] not in GAME_ORDER}):
        gv = [v for v in vis if v["game"] == g and v["id"] in plan]
        if g == "gfl2":
            gv.sort(key=lambda v: (0 if _char_key(v) == "可露凯" else 1, _char_key(v), _tail_num(v["id"]), v["id"]))
        else:
            gv.sort(key=lambda v: v["id"])
        ordered.append((g, gv))
    # measure footer (missing list) to compute height
    f_title = _font(17, True); f_body = _font(12); f_small = _font(11)
    probe = ImageDraw.Draw(Image.new("RGB", (W, 10), (0, 0, 0)))
    miss = [v for v in vis if v["id"] not in plan]
    miss_lines = []
    line = ""
    max_line_w = W - 2 * M - 20
    for v in miss:
        token = f"{v['id']}（{v['displayName']}）"
        test = (line + "   " + token).strip() if line else token
        if probe.textlength(test, font=f_body) > max_line_w:
            if line:
                miss_lines.append(line)
            line = token
        else:
            line = test
    if line:
        miss_lines.append(line)
    miss_line_h = 21
    footer_h = 46 + 24 + len(miss_lines) * miss_line_h + 36
    # compute height per game
    height = 118 + footer_h
    for g, gv in ordered:
        if not gv: continue
        rows = math.ceil(len(gv) / cols)
        height += 44 + rows * cell_h + 8
    sheet = Image.new("RGB", (W, height), (17, 19, 26))
    dr = ImageDraw.Draw(sheet)
    title = "DeskPet Engine v20.1  ·  Roster Thumbnails  ·  Contact Sheet"
    dr.text((M, 22), title, fill=(244, 246, 252), font=_font(27, True))
    covn = report["counts"]["covered"]; visn = report["counts"]["visible"]
    sub = f"{covn}/{visn} visible manifests covered ({report['counts']['coveragePct']}%)   ·   direct {report['counts']['direct']}  ·  same-character reuse {report['counts']['reused']}  ·  unique source images {report['counts']['uniqueSourceFiles']}   ·  256×256 RGBA PNG, transparent background shown on dark cards"
    dr.text((M, 60), sub, fill=(168, 178, 198), font=_font(13))
    # legend
    lx = M
    for lab, col, txt in [("●", (126, 226, 168), "direct capture (exact manifest id)"),
                          ("●", (246, 193, 119), "reuse: same-character mainline capture"),
                          ("●", (240, 168, 104), "reuse: same-character dorm capture"),
                          ("●", (235, 110, 120), "missing: no capture (UI badge fallback)")]:
        dr.text((lx, 86), lab, fill=col, font=_font(14)); dr.text((lx + 16, 88), txt, fill=(160, 170, 190), font=_font(11))
        lx += 24 + int(probe.textlength(txt, font=_font(11)))
    y = 118
    # cache images
    for g, gv in ordered:
        if not gv:
            continue
        bg = byid[gv[0]["game"]] if False else None
        gs = report["countsByGame"].get(g, {})
        dr.rectangle([M, y, W - M, y + 34], fill=(28, 32, 44))
        dr.rectangle([M, y, M + 4, y + 34], fill=(76, 201, 240) if g == "gfl2" else (216, 179, 106))
        dr.text((M + 14, y + 6), f"{GAME_LABEL.get(g, g)}   —   {gs.get('covered', len(gv))} / {gs.get('visible', len(gv))} covered  (direct {gs.get('direct', 0)}, reused {gs.get('reused', 0)}, missing {gs.get('missing', 0)})", fill=(238, 242, 250), font=_font(15, True))
        y += 44
        for k, v in enumerate(gv):
            r, c = divmod(k, cols)
            x0 = M + c * cell_w; yy = y + r * cell_h
            e = plan[v["id"]]
            # card
            card_x = x0 + (cell_w - 160) // 2
            card = Image.new("RGBA", (160, 160), (34, 38, 50, 255))
            cd = ImageDraw.Draw(card)
            cd.rounded_rectangle([0, 0, 159, 159], radius=16, fill=(35, 39, 51, 255), outline=(58, 64, 82, 255), width=1)
            tp = root / e["thumb"]
            try:
                tim = Image.open(tp).convert("RGBA").resize((thumb_px, thumb_px), Image.Resampling.LANCZOS)
                card.alpha_composite(tim, ((160 - thumb_px) // 2, (160 - thumb_px) // 2))
            except Exception:
                pass
            sheet.paste(card.convert("RGB"), (card_x, yy))
            # badge colour
            st = e["sourceType"]
            if st.startswith("direct_"):
                badge, bcol = "direct", (126, 226, 168)
            elif st == "reuse_same_character_dorm_capture":
                badge, bcol = "reuse·dorm", (240, 168, 104)
            else:
                badge, bcol = "reuse", (246, 193, 119)
            # label lines
            dr.text((card_x, yy + 164), _fit_text(dr, v["displayName"], _font(12, True), 132), fill=(234, 238, 248), font=_font(12, True))
            dr.text((card_x, yy + 180), _fit_text(dr, v["id"], _font(10), 108), fill=(150, 160, 180), font=_font(10) if False else _font(10))
            bw = int(dr.textlength(badge, font=_font(9)))
            dr.text((card_x + 160 - bw, yy + 180), badge, fill=bcol, font=_font(9))
            # tiny donor hint for reuse
            if e["isReuse"]:
                dr.text((card_x + 1, yy + 177), "", fill=(0, 0, 0), font=_font(1))
        y += math.ceil(len(gv) / cols) * cell_h + 8
    # missing footer
    y += 4
    dr.rectangle([M, y, W - M, y + 32], fill=(42, 26, 32))
    dr.rectangle([M, y, M + 4, y + 32], fill=(235, 110, 120))
    dr.text((M + 14, y + 5), f"MISSING — {len(miss)} IDs  ·  no runtime capture for this character under temp/  ·  no image generated, UI falls back to game-coloured badge", fill=(255, 224, 228), font=_font(14, True))
    y += 44
    dr.text((M, y), "IDs (display name):", fill=(180, 190, 208), font=_font(11, True)); y += 22
    for ln in miss_lines:
        dr.text((M, y), ln, fill=(165, 172, 190), font=f_body); y += miss_line_h
    y += 14
    dr.text((M, y), "Source: temp/ runtime captures only (no textures/, no UserData/Characters edits). Per-ID source, crop, validation: temp/v20_1_work/thumbs_report.json", fill=(120, 130, 150), font=_font(10))
    sheet = sheet.crop((0, 0, W, min(height, y + 32)))
    sheet.save(out_path, "PNG", optimize=True)


def check_only(root: Path):
    """Re-open produced files and report structural validation (no writes)."""
    vis, all_n, hidden, errs = collect_visible(root)
    thumbs = root / "UserData" / "Cache" / "thumbs"
    problems, ok = [], 0
    for v in vis:
        p = thumbs / f"{v['id']}.png"
        if not p.is_file():
            continue
        try:
            im = Image.open(p); a = np.asarray(im.convert("RGBA").getchannel("A"))
            if im.size != (OUT_SIZE, OUT_SIZE): problems.append((v["id"], "size", im.size))
            elif im.mode != "RGBA": problems.append((v["id"], "mode", im.mode))
            elif int(a.min()) != 0: problems.append((v["id"], "no alpha zero"))
            elif int(a.max()) < 250: problems.append((v["id"], "no opaque"))
            elif float((a < 8).mean() * 100) < 5.0: problems.append((v["id"], "low transparency"))
            else: ok += 1
        except Exception as e:
            problems.append((v["id"], "error", str(e)))
    print(json.dumps({"checked": ok, "problems": problems, "visible": len(vis)}, ensure_ascii=False, indent=2))
    return 0 if not problems else 1


def main(argv=None):
    ap = argparse.ArgumentParser(description="Generate v20.1 256px roster thumbnails from temp runtime captures")
    ap.add_argument("--root", default=None, help="project root (default: two levels above this script)")
    ap.add_argument("--check", action="store_true", help="validate existing output PNGs only")
    ap.add_argument("--dry-run", action="store_true", help="plan/report only; write no files")
    ap.add_argument("--no-preview", action="store_true", help="skip thumbs_preview.png")
    ap.add_argument("--skip-existing", action="store_true", help="do not rewrite existing PNGs (report/preview still refreshed; reuse twins refreshed only if donor bytes differ)")
    args = ap.parse_args(argv)
    root = Path(args.root).resolve() if args.root else Path(__file__).resolve().parents[2]
    if args.check:
        return check_only(root)
    build(root, dry_run=args.dry_run, write_preview=not args.no_preview, skip_existing=args.skip_existing)
    return 0


if __name__ == "__main__":
    raise SystemExit(main())
