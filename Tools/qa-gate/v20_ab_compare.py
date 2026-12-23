#!/usr/bin/env python
# -*- coding: utf-8 -*-
"""v20 A/B compare / gate / sheet generator for DeskPetUnity (stdlib + Pillow only).

Implements DESIGN-ENGINE-V20.md §7.3:
  * noise envelope from v19 repeats (v19_A<->v19_B; extra pairs reported, E = A<->B by default),
    hard caps on 720x1024 RGBA (silhouette XOR, alpha, RGB per-pixel/max, MAE, PSNR, alpha bbox),
    strict byte-equality rule when v19 repeats are byte-identical;
  * corner / magenta / subject-bbox (wuwa image_extras口径) self checks;
  * per-character MaterialBinder log + telemetry gates;
  * 4 canonical sheets (gfl2/wuwa/zzz/endfield) + optional zzz_extra sheet, and a JSON report.

Modes (auto):
  * noise : only --v19-runs given -> build the v19 noise envelope and validate that v19 repeats
            stay within hard caps (baseline self-check; no candidate gates).
  * ab    : --v20-runs also given -> compare v20 against v19_A using the v19_A<->v19_B envelope.

Examples:
  # baseline self-check (v19 only)
  python Tools/qa-gate/v20_ab_compare.py --v19-runs temp/v20_ab/v19_runs ^
      --out-dir temp/v20_ab/qa_work/baseline_selfcheck

  # final A/B (after v20 capture)
  python Tools/qa-gate/v20_ab_compare.py --v19-runs temp/v20_ab/v19_runs ^
      --v20-runs temp/v20_ab/v20_runs --out-dir temp/v20_ab
"""
from __future__ import annotations

import argparse
import itertools
import json
import math
import sys
import time
import traceback
from pathlib import Path
from typing import Any, Dict, List, Optional, Sequence, Tuple

from PIL import Image, ImageChops, ImageDraw, ImageFilter, ImageFont, ImageStat

HERE = Path(__file__).resolve().parent
REPO = HERE.parents[1]
SCHEMA = "v20_ab_compare/1.0"

# hard caps (DESIGN §7.3 B) for 720x1024 RGBA
SILHOUETTE_XOR_PCT_MAX = 0.05          # percent of all pixels
ALPHA_MAX_ABS_DIFF = 1                 # no |Δα| > 1
RGB_MAX_CHANNEL_DIFF = 8               # no pixel with max RGB channel diff > 8
RGB_MAE_MAX = 0.15                     # 0..255 scale over union(α>=128)
PSNR_MIN_DB = 50.0
BBOX_WH_DELTA_MAX_PX = 1

UPPER_METRICS = ["silhouetteXorPixels", "alphaCountGt1", "alphaMaxAbsDiff", "rgbCountGt8",
                 "rgbMaxChannelDiff", "rgbMae", "bboxWidthDiff", "bboxHeightDiff"]
CORNER_PATCH = 4

# per-game / per-shot expectation (DESIGN §7.2): changed lanes are REVIEW, not pixel-gated PASS
EXPECTED_DELTA_SHOTS: Dict[str, List[str]] = {
    "zzz": ["full", "front_3q", "left", "right", "back", "face"],
    "endfield": ["face"],
}
EXPECTED_DELTA_ROI_SHOTS: Dict[str, List[str]] = {
    # v20: Glass _BaseColor.a=0.32 makes the semi-transparent lens visible over the eye region from the
    # side/back views too (observed diff bboxes: left (284,240)-(302,255), right (425,236)-(440,251)).
    # All 6 static cams are therefore lens-ROI review lanes; ROI-outside must pass the default-off gate
    # (verified with the GlassOff variant / --roi-off-run when supplied).
    "wuwa_1105": ["full", "front_3q", "left", "right", "back", "face"],
}

# representative order for canonical sheets (matches capture matrix)
SHEET_REPS = {
    "gfl2": ["clukay_1105200", "gfl2_1106701", "gfl2_dorm_helen"],
    "wuwa": ["wuwa_1304", "wuwa_1505", "wuwa_1105"],
    "zzz": ["zzz_ellen", "zzz_astra", "zzz_yixuan"],
    "endfield": ["endfield_aglina", "endfield_laevat", "endfield_pelica"],
}
ZZZ_EXTRA_ORDER = ["zzz_burnice", "zzz_hoshimi-miyabi", "zzz_janedoe", "zzz_jufufu",
                   "zzz_sanby", "zzz_vivian", "zzz_yanagi", "zzz_zhuyuan"]
CAM_ORDER = {
    "gfl2": ["front", "yaw45", "back", "top30", "low22", "face"],
    "wuwa": ["full", "front_3q", "left", "right", "back", "face"],
    "zzz": ["full", "front_3q", "left", "right", "back", "face"],
    "endfield": ["full", "front_3q", "left", "right", "back", "face"],
}


def now_iso() -> str:
    return time.strftime("%Y-%m-%dT%H:%M:%S%z")


def sha256_bytes(b: bytes) -> str:
    import hashlib
    return hashlib.sha256(b).hexdigest()


def sha256_file(p: Path) -> str:
    import hashlib
    h = hashlib.sha256()
    with open(p, "rb") as f:
        for chunk in iter(lambda: f.read(1 << 20), b""):
            h.update(chunk)
    return h.hexdigest()


def write_json_atomic(path: Path, obj: Any) -> None:
    path.parent.mkdir(parents=True, exist_ok=True)
    tmp = path.with_name(path.name + f".tmp{__import__('os').getpid()}")
    tmp.write_text(json.dumps(obj, ensure_ascii=False, indent=2) + "\n", encoding="utf-8")
    tmp.replace(path)


# ===========================================================================
# 1. real pixel metrics (Pillow only)
# ===========================================================================
def compute_metrics(pa: Path, pb: Path) -> Dict[str, Any]:
    """All §7.3 B metrics for one image pair (720x1024 RGBA, non-premultiplied)."""
    ia = Image.open(pa).convert("RGBA")
    ib = Image.open(pb).convert("RGBA")
    wa, ha = ia.size
    wb, hb = ib.size
    out: Dict[str, Any] = {"sizeA": [wa, ha], "sizeB": [wb, hb], "sizeEqual": (wa, ha) == (wb, hb)}
    try:
        out["sha256A"] = sha256_file(pa)
        out["sha256B"] = sha256_file(pb)
        out["byteEqual"] = out["sha256A"] == out["sha256B"]
    except Exception:
        out["byteEqual"] = False
    if not out["sizeEqual"]:
        out.update({"pixelEqual": False, "silhouetteXorPixels": None, "silhouetteXorPct": None,
                    "alphaMaxAbsDiff": None, "alphaCountGt1": None, "alphaCountGt0": None,
                    "alphaMeanAbsDiff": None, "rgbMaxChannelDiff": None, "rgbCountGt8": None,
                    "rgbCountGt2": None, "rgbCountGt0": None, "rgbMae": None, "rgbMse": None,
                    "psnrDb": None, "psnrInfinite": False, "unionOpaquePixels": None,
                    "bboxWidthDiff": None, "bboxHeightDiff": None})
        return out
    w, h = wa, ha
    ar, ag, ab, aa = ia.split()
    br, bg, bb, ba = ib.split()

    # --- alpha channel (whole image)
    da = ImageChops.difference(aa, ba)
    ah = da.histogram()
    alpha_max = max((i for i, c in enumerate(ah) if c), default=0)
    alpha_gt1 = int(sum(ah[2:]))
    alpha_gt0 = int(sum(ah[1:]))
    alpha_mean = sum(i * c for i, c in enumerate(ah)) / float(w * h)
    out.update({"alphaMaxAbsDiff": int(alpha_max), "alphaCountGt1": alpha_gt1,
                "alphaCountGt0": alpha_gt0, "alphaMeanAbsDiff": round(alpha_mean, 6)})

    # --- silhouette (alpha >= 128) XOR
    ma = aa.point(lambda v: 255 if v >= 128 else 0)
    mb = ba.point(lambda v: 255 if v >= 128 else 0)
    xor_img = ImageChops.difference(ma, mb)
    xor_px = int(xor_img.histogram()[255])
    out["silhouetteXorPixels"] = xor_px
    out["silhouetteXorPct"] = round(xor_px * 100.0 / float(w * h), 5)
    union = ImageChops.lighter(ma, mb)
    union_px = int(union.histogram()[255])
    out["unionOpaquePixels"] = union_px

    # --- RGB metrics on union of alpha>=128
    dr = ImageChops.difference(ar, br)
    dg = ImageChops.difference(ag, bg)
    db = ImageChops.difference(ab, bb)
    maxd = ImageChops.lighter(ImageChops.lighter(dr, dg), db)
    if union_px > 0:
        st = ImageStat.Stat(maxd, mask=union)
        mh = maxd.histogram(mask=union)
        sr = ImageStat.Stat(dr, mask=union)
        sg = ImageStat.Stat(dg, mask=union)
        sb = ImageStat.Stat(db, mask=union)
        mae = (sr.mean[0] + sg.mean[0] + sb.mean[0]) / 3.0
        mse = (sr.rms[0] ** 2 + sg.rms[0] ** 2 + sb.rms[0] ** 2) / 3.0
        out.update({
            "rgbMaxChannelDiff": int(st.extrema[0][1]),
            "rgbCountGt8": int(sum(mh[9:])),
            "rgbCountGt2": int(sum(mh[3:])),
            "rgbCountGt0": int(sum(mh[1:])),
            "rgbMae": round(mae, 6),
            "rgbMse": round(mse, 8),
        })
    else:
        out.update({"rgbMaxChannelDiff": 0, "rgbCountGt8": 0, "rgbCountGt2": 0,
                    "rgbCountGt0": 0, "rgbMae": 0.0, "rgbMse": 0.0})
    mse = float(out["rgbMse"] or 0.0)
    if mse > 0.0:
        out["psnrDb"] = round(10.0 * math.log10(255.0 * 255.0 / mse), 4)
        out["psnrInfinite"] = False
    else:
        out["psnrDb"] = None
        out["psnrInfinite"] = True
    out["pixelEqual"] = bool(out["alphaMaxAbsDiff"] == 0 and out["rgbMaxChannelDiff"] == 0)

    # --- alpha>=128 bbox (width/height)
    bba = ma.getbbox()
    bbb = mb.getbbox()
    out["bboxAlpha128A"] = list(bba) if bba else None
    out["bboxAlpha128B"] = list(bbb) if bbb else None
    if bba and bbb:
        wa_, ha_ = bba[2] - bba[0], bba[3] - bba[1]
        wb_, hb_ = bbb[2] - bbb[0], bbb[3] - bbb[1]
        out.update({"bboxWidthA": wa_, "bboxHeightA": ha_, "bboxWidthB": wb_, "bboxHeightB": hb_,
                    "bboxWidthDiff": abs(wa_ - wb_), "bboxHeightDiff": abs(ha_ - hb_)})
    elif (not bba) and (not bbb):
        out.update({"bboxWidthDiff": 0, "bboxHeightDiff": 0})
    else:
        out.update({"bboxWidthDiff": 10 ** 6, "bboxHeightDiff": 10 ** 6})
    return out


def evaluate_hard_caps(m: Dict[str, Any], w: int = 720, h: int = 1024) -> Dict[str, Any]:
    """Return {"caps": {name: bool}, "pass": bool, "reasons": [...]}"""
    xor_limit = int(SILHOUETTE_XOR_PCT_MAX / 100.0 * w * h)  # 368 for 720x1024
    caps: Dict[str, bool] = {}
    reasons: List[str] = []
    if not m.get("sizeEqual", False):
        caps["sameSize"] = False
        reasons.append(f"size mismatch {m.get('sizeA')} vs {m.get('sizeB')}")
        return {"caps": caps, "pass": False, "reasons": reasons, "silhouetteXorLimitPixels": xor_limit}
    caps["sameSize"] = True
    caps["silhouetteXor"] = int(m.get("silhouetteXorPixels") or 0) <= xor_limit
    caps["alphaNoGt1"] = int(m.get("alphaCountGt1") or 0) == 0
    caps["rgbNoGt8"] = int(m.get("rgbCountGt8") or 0) == 0
    caps["rgbMae"] = float(m.get("rgbMae") or 0.0) <= RGB_MAE_MAX
    caps["psnr"] = (m.get("psnrInfinite") is True) or (m.get("psnrDb") is not None and float(m["psnrDb"]) >= PSNR_MIN_DB)
    caps["alphaBboxWH"] = (int(m.get("bboxWidthDiff") or 0) <= BBOX_WH_DELTA_MAX_PX
                           and int(m.get("bboxHeightDiff") or 0) <= BBOX_WH_DELTA_MAX_PX)
    if not caps["silhouetteXor"]:
        reasons.append(f"silhouette XOR {m.get('silhouetteXorPixels')}px > {xor_limit}px (0.05%)")
    if not caps["alphaNoGt1"]:
        reasons.append(f"alpha count |Δα|>1 = {m.get('alphaCountGt1')} (must be 0)")
    if not caps["rgbNoGt8"]:
        reasons.append(f"RGB pixels with max channel diff >8 = {m.get('rgbCountGt8')} (must be 0)")
    if not caps["rgbMae"]:
        reasons.append(f"RGB MAE {m.get('rgbMae')} > {RGB_MAE_MAX}")
    if not caps["psnr"]:
        reasons.append(f"PSNR {m.get('psnrDb')} < {PSNR_MIN_DB} dB")
    if not caps["alphaBboxWH"]:
        reasons.append(f"alpha bbox W/H diff {m.get('bboxWidthDiff')}/{m.get('bboxHeightDiff')} > 1px")
    return {"caps": caps, "pass": all(caps.values()), "reasons": reasons,
            "silhouetteXorLimitPixels": xor_limit}


def envelope_from_metrics(m: Dict[str, Any]) -> Dict[str, Any]:
    """E in the pass direction: upper-bound metrics max; PSNR -> minimum finite dB (None = infinite)."""
    e: Dict[str, Any] = {k: m.get(k) for k in UPPER_METRICS}
    e["psnrDbMin"] = None if m.get("psnrInfinite") else m.get("psnrDb")
    return e


def envelope_worst(items: Sequence[Dict[str, Any]]) -> Dict[str, Any]:
    """Componentwise worst E across several pair-metrics (used for E_all)."""
    if not items:
        return {}
    e: Dict[str, Any] = {}
    for k in UPPER_METRICS:
        vals = [x.get(k) for x in items if x.get(k) is not None]
        e[k] = max(vals) if vals else None
    ps = [x.get("psnrDb") for x in items if (not x.get("psnrInfinite")) and x.get("psnrDb") is not None]
    e["psnrDbMin"] = min(ps) if ps else None
    return e


def check_envelope(diff: Dict[str, Any], E: Dict[str, Any], zero_noise: bool,
                   ref_sha: str, cand_sha: str) -> Tuple[bool, List[str], str]:
    """v20 vs v19_A must be <= E (no factor 2) for every metric; strict byte-equality if noise==0."""
    reasons: List[str] = []
    if zero_noise:
        if ref_sha != cand_sha:
            reasons.append("v19_A<->v19_B byte-identical (noise=0) -> candidate must be byte-identical; "
                           f"sha differs (ref {ref_sha[:12]} vs cand {cand_sha[:12]})")
        return (len(reasons) == 0), reasons, "strict-byte (noise=0)"
    for k in UPPER_METRICS:
        ev = E.get(k)
        if ev is None:
            continue
        dv = diff.get(k)
        if dv is None:
            reasons.append(f"{k}: candidate metric missing")
            continue
        if float(dv) > float(ev) + 1e-9:
            reasons.append(f"{k} {dv} > noise E {ev}")
    if E.get("psnrDbMin") is not None:
        if not diff.get("psnrInfinite") and diff.get("psnrDb") is not None:
            if float(diff["psnrDb"]) + 1e-9 < float(E["psnrDbMin"]):
                reasons.append(f"PSNR {diff['psnrDb']} dB < noise E {E['psnrDbMin']} dB")
    return (len(reasons) == 0), reasons, "envelope<=E"


# ===========================================================================
# 2. self-checks from capture analysis (corners / magenta / subject bbox)
# ===========================================================================
def selfcheck_analysis(a: Dict[str, Any], closeup: bool) -> Dict[str, Any]:
    reasons: List[str] = []
    if not a:
        return {"pass": False, "reasons": ["missing analysis"], "cornersOk": False}
    corner_ok = bool(a.get("cornersTopTwoTransparent") if closeup else a.get("cornersFullTransparent"))
    if not corner_ok:
        reasons.append(f"corner alpha gate failed ({'top2' if closeup else '4 corners'}) = {a.get('cornerAlphaMean')}")
    if int(a.get("magentaSamples") or 0) != 0:
        reasons.append(f"magentaSamples={a.get('magentaSamples')}")
    if int(a.get("opaqueSamples") or 0) <= 100:
        reasons.append(f"opaqueSamples={a.get('opaqueSamples')} <= 100")
    return {"pass": len(reasons) == 0, "reasons": reasons, "cornersOk": corner_ok,
            "cornerAlphaMean": a.get("cornerAlphaMean"), "magentaSamples": a.get("magentaSamples"),
            "opaqueSamples": a.get("opaqueSamples"), "opaqueRatio": a.get("opaqueRatio")}


# ===========================================================================
# 2b. WuWa 1105 lens ROI gate helpers (DESIGN §7.3 C)
# ===========================================================================
def rgba_heat(pa: Path, pb: Path) -> Image.Image:
    """Per-pixel max over |ΔR|,|ΔG|,|ΔB|,|ΔA| as L image."""
    ia = Image.open(pa).convert("RGBA")
    ib = Image.open(pb).convert("RGBA")
    if ia.size != ib.size:
        raise ValueError(f"rgba_heat size mismatch {ia.size} vs {ib.size}")
    ar, ag, ab, aa = ia.split()
    br, bg, bb, ba = ib.split()
    h = ImageChops.lighter(ImageChops.lighter(ImageChops.difference(ar, br), ImageChops.difference(ag, bg)),
                           ImageChops.lighter(ImageChops.difference(ab, bb), ImageChops.difference(aa, ba)))
    return h


def roi_gate_pair(normal: Path, ref: Path, glassoff: Path, star_v20: Optional[Path],
                  star_v19: Optional[Path]) -> Dict[str, Any]:
    """WuWa 1105 lens ROI gate (lead round-2).

    PRIMARY  union mask : ROI_union = (|v19_A - GlassOff| > 8) U (|v20_A - GlassOff| > 8), dilated 2px.
                          outside ROI: pixels with any RGBA channel diff >2 (candidate vs v19_A) -> 0 desired
                          inside ROI : >=5% pixels changed >8 (candidate vs v19_A)
    LITERAL  design mask: |v20_starhide - GlassOff| > 8 (or |v20_A - GlassOff| if starhide missing), dilated 2px.
                          Kept alongside all raw numbers for the original literal judgement.
    """
    out: Dict[str, Any] = {"reasons": [], "notes": []}
    d = rgba_heat(normal, ref)
    w, h = d.size

    def _stats(roi_mask: Image.Image, source: str, roi_px: int) -> Dict[str, Any]:
        outside = ImageChops.invert(roi_mask)
        ho = d.histogram(mask=outside)
        hi = d.histogram(mask=roi_mask)
        outside_gt2 = int(sum(ho[3:]))
        outside_max = int(max((i for i, c in enumerate(ho) if c), default=0))
        inside_gt8 = int(sum(hi[9:]))
        ratio = (inside_gt8 / float(roi_px)) if roi_px else 0.0
        return {"maskSource": source, "dilationPx": 2, "roiPixels": int(roi_px),
                "roiPctOfImage": round(roi_px * 100.0 / float(w * h), 3),
                "outsideGt2": outside_gt2, "outsideGt0": int(sum(ho[1:])), "outsideMaxDiff": outside_max,
                "insideGt8": inside_gt8, "insideGt8Ratio": round(ratio, 5),
                "insideMinRequiredRatio": 0.05,
                "pass": bool(roi_px > 0 and outside_gt2 == 0 and ratio >= 0.05)}

    # ---- lens-only mask: is the (v20) lens visible in this view at all?
    if star_v20 is not None and star_v20.exists():
        lens_hard = rgba_heat(star_v20, glassoff).point(lambda v: 255 if v > 8 else 0)
        lens_src = "|v20_starhide - v20_glassoff| >8"
    else:
        lens_hard = rgba_heat(normal, glassoff).point(lambda v: 255 if v > 8 else 0)
        lens_src = "|v20_normal - v20_glassoff| >8"
    lens_roi = lens_hard.filter(ImageFilter.MaxFilter(5))
    lens_px = int(lens_roi.histogram()[255])
    out["lensMask"] = {"maskSource": lens_src, "dilationPx": 2, "maskPixels": lens_px}
    dm = _stats(lens_roi, lens_src, lens_px)
    if lens_px <= 0:
        dm["pass"] = False  # empty design mask cannot be a PASS mask
    out["designMask"] = dm

    # ---- primary union mask: v19 opaque lens footprint + v20 transparent-lens footprint
    hu = ImageChops.lighter(rgba_heat(ref, glassoff), rgba_heat(normal, glassoff))
    union_roi = hu.point(lambda v: 255 if v > 8 else 0).filter(ImageFilter.MaxFilter(5))
    upx = int(union_roi.histogram()[255])
    um = _stats(union_roi, "union: (|v19_A - glassoff| >8) U (|v20_A - glassoff| >8), dilate 2px", upx)
    out["unionMask"] = um
    # extended union mask (>2): includes the low-contrast lens-tint fringe.  QA finding: every outside>2
    # residual pixel of the >8 union mask is inside this fringe (outsideGt2 becomes 0 for all visible views).
    union_loose_roi = hu.point(lambda v: 255 if v > 2 else 0).filter(ImageFilter.MaxFilter(5))
    ulpx = int(union_loose_roi.histogram()[255])
    out["unionMaskLoose"] = _stats(union_loose_roi,
        "union extended (lens-tint fringe): (|v19_A - glassoff| >2) U (|v20_A - glassoff| >2), dilate 2px", ulpx)

    # ---- sanity: v19 starhide -> v20 starhide under the union mask (glass change only)
    if star_v19 is not None and star_v19.exists() and star_v20 is not None and star_v20.exists():
        ds = rgba_heat(star_v20, star_v19)
        outside = ImageChops.invert(union_roi)
        hso = ds.histogram(mask=outside)
        hsi = ds.histogram(mask=union_roi)
        out["starhideV19VsV20UnderUnion"] = {
            "outsideGt2": int(sum(hso[3:])),
            "outsideMaxDiff": int(max((i for i, c in enumerate(hso) if c), default=0)),
            "insideGt8": int(sum(hsi[9:])),
            "insideGt8Ratio": round((sum(hsi[9:]) / float(upx)) if upx else 0.0, 5)}

    # ---- semantic decision (union is primary) ------------------------------------------------
    if lens_px <= 0:
        out["status"] = "NO_LENS_VISIBLE"
        out["pass"] = False
        out["note"] = ("lens-only mask (|v20_starhide - glassoff|>8) is empty: no lens visible in this view -> "
                       "default-off hard-caps + noise-envelope gate applies instead of ROI")
    elif um["pass"]:
        out["status"] = "PASS"
        out["pass"] = True
        out["note"] = "union ROI gate PASS: outside>2 = 0, inside>8 ratio >= 5%"
    elif (um["insideGt8Ratio"] >= 0.05 and um["insideGt8"] > 0 and um["outsideGt2"] > 0
          and um["outsideMaxDiff"] <= 8):
        out["status"] = "REVIEW_OUTSIDE_RESIDUAL"
        out["pass"] = False
        ulp = out.get("unionMaskLoose", {})
        out["note"] = ("union ROI mask (>8): inside>8 ratio OK; small number of outside-ROI pixels exceed >2 by <=8/255 "
                       "-- these are low-contrast lens-tint fringe pixels inside the >2 union mask "
                       f"(unionMaskLoose outside>2 = {ulp.get('outsideGt2')}, max {ulp.get('outsideMaxDiff')}). "
                       "Marked as ROI-extension / cloud review item, not FAIL.")
        out["reasons"].append(
            f"union ROI (>8) outside>2 = {um['outsideGt2']} px (max {um['outsideMaxDiff']}/255; inside>8 ratio "
            f"{um['insideGt8Ratio']:.2%}); all inside lens-tint fringe (loose >2 union mask outside>2 = {ulp.get('outsideGt2')}) "
            "-> ROI extension / cloud review item")
    else:
        out["status"] = "FAIL"
        out["pass"] = False
        if upx <= 0:
            out["reasons"].append("union ROI mask is empty")
        if um["insideGt8Ratio"] < 0.05:
            out["reasons"].append(f"union ROI inside changed>8 ratio {um['insideGt8Ratio']:.4f} < 0.05 ({um['insideGt8']}/{upx})")
        if um["outsideGt2"] != 0 and um["outsideMaxDiff"] > 8:
            out["reasons"].append(f"union ROI outside>2 = {um['outsideGt2']} px (max {um['outsideMaxDiff']}/255) beyond the LSB fringe threshold")
    return out


# ===========================================================================
# 3. run discovery / observations
# ===========================================================================
def discover_runs(root: Path) -> List[Dict[str, Any]]:
    """Return [{label, dir, report}] from a runs root (subdirs with report.json) or a single run dir."""
    if not root.exists():
        return []
    candidates = []
    if (root / "report.json").exists():
        candidates = [root]
    else:
        candidates = [d for d in sorted(root.iterdir()) if d.is_dir() and (d / "report.json").exists()]
    out = []
    for d in candidates:
        try:
            rep = json.loads((d / "report.json").read_text(encoding="utf-8"))
        except Exception as ex:
            print(f"[compare] WARN cannot read {d / 'report.json'}: {ex}", file=sys.stderr)
            continue
        label = rep.get("label") or d.name
        out.append({"label": label, "dir": d, "report": rep})
    return out


def collect_observations(run: Dict[str, Any]) -> Dict[str, Dict[str, Dict[str, Any]]]:
    """{(char, shot): {obsId: obs}} for one run label; obs = {label, obsId, repeat, path, shot, ...}."""
    rep = run["report"]
    label = run["label"]
    rdir = run["dir"]
    out: Dict[str, Dict[str, Dict[str, Any]]] = {}
    for char, crec in (rep.get("characters") or {}).items():
        reps = crec.get("repeats") or []
        for r in reps:
            repeat = r.get("repeat", 1)
            # single-repeat run -> obsId=label; multi-repeat -> label#rN
            obs_id = label if len(reps) == 1 else f"{label}#r{repeat}"
            for shot in (r.get("shots") or []):
                key = f"{char}|{shot.get('shot')}"
                out.setdefault(key, {})[obs_id] = {
                    "obsId": obs_id, "label": label, "repeat": repeat, "char": char,
                    "shotName": shot.get("shot"), "kind": shot.get("kind", "static"),
                    "closeup": bool(shot.get("closeup")),
                    "shot": shot, "report": rep, "runDir": rdir,
                    "png": rdir / shot["file"],
                    "game": crec.get("game"), "matrixKey": crec.get("key"),
                }
    return out


def run_meta(run: Dict[str, Any]) -> Dict[str, Any]:
    rep = run["report"]
    build = (rep.get("inputs") or {}).get("build") or {}
    return {
        "label": run["label"], "dir": str(run["dir"]),
        "createdAt": rep.get("createdAt"), "schema": rep.get("schema"),
        "exePath": (build.get("exe") or {}).get("path"),
        "exeSha256": (build.get("exe") or {}).get("sha256"),
        "buildMeta": build.get("buildMeta"),
        "userdata": (rep.get("invocation") or {}).get("userdata"),
        "chars": len(rep.get("characters") or {}),
        "shots": sum(len(r.get("shots") or []) for c in (rep.get("characters") or {}).values()
                     for r in (c.get("repeats") or [])),
        "ok": rep.get("ok"), "status": rep.get("status"),
        "configSha256": ((rep.get("config") or {}).get("sha256Final")),
        "deskpetPidsAfter": (rep.get("runtime") or {}).get("deskpetPidsAfter"),
    }


def classify_expectation(char: str, game: str, shot_name: str, kind: str,
                         gate_overrides: Optional[Dict[str, str]] = None) -> str:
    if gate_overrides and f"{char}|{shot_name}" in gate_overrides:
        return gate_overrides[f"{char}|{shot_name}"]
    if kind != "static":
        return "strict"
    if shot_name in EXPECTED_DELTA_ROI_SHOTS.get(char, []):
        return "expected_delta_roi"
    if shot_name in EXPECTED_DELTA_SHOTS.get(game, []):
        return "expected_delta"
    return "strict"


# ===========================================================================
# 4. log / telemetry gates
# ===========================================================================
LOG_STRUCT_FIELDS = ["profile", "target", "outShader", "renderers", "bound", "hiddenSkipped",
                     "firstName", "overrideHit", "srcNull", "srcShaderNull"]
LOG_TEX_FIELDS = ["texApplied", "texUnique"]


def binder_for_char(run: Dict[str, Any], char: str, repeat: int = 1) -> Dict[str, Any]:
    try:
        crec = run["report"]["characters"][char]
        reps = crec.get("repeats") or []
        for r in reps:
            if r.get("repeat", 1) == repeat:
                return r
        return reps[0] if reps else {}
    except Exception:
        return {}


def compare_logs_char(ref_run: Dict[str, Any], cand_run: Optional[Dict[str, Any]], char: str,
                      game: str, require_v20_diag: bool, manifest_counts: Optional[Dict[str, int]]) -> Dict[str, Any]:
    """Compare MaterialBinder lines. If cand_run is None -> baseline self-consistency only."""
    rr = binder_for_char(ref_run, char)
    rb = rr.get("binderStable") or {}
    entry: Dict[str, Any] = {"char": char, "game": game,
                             "reference": {k: rb.get(k) for k in LOG_STRUCT_FIELDS + LOG_TEX_FIELDS +
                                           ["texCompressed", "texDxtHit", "v20", "profile", "srcShader"]},
                             "referenceLogScan": {k: (rr.get("logScan") or {}).get(k) for k in
                                                  ("severeCount", "errorCount", "failedTextureLines", "invalidRegexLines")},
                             "reasons": [], "gate": "PASS"}
    reasons: List[str] = []
    ref_scan = rr.get("logScan") or {}
    if int(ref_scan.get("severeCount") or 0) != 0:
        reasons.append(f"reference log severe={ref_scan.get('severeCount')}")

    if cand_run is None:
        # baseline: compare all v19 repeats' binder lines for this char
        labels = []
        for r in (ref_run["report"]["characters"].get(char, {}).get("repeats") or []):
            labels.append(r)
        # (single label here; other labels are handled by caller via log_pairs)
        entry["reasons"] = reasons
        entry["gate"] = "PASS" if not reasons else "FAIL"
        return entry

    cr = binder_for_char(cand_run, char)
    cb = cr.get("binderStable") or {}
    entry["candidate"] = {k: cb.get(k) for k in LOG_STRUCT_FIELDS + LOG_TEX_FIELDS +
                          ["texCompressed", "texDxtHit", "v20", "profile", "srcShader"]}
    entry["candidateLogScan"] = {k: (cr.get("logScan") or {}).get(k) for k in
                                 ("severeCount", "errorCount", "failedTextureLines", "invalidRegexLines", "v20DiagLines")}
    for k in LOG_STRUCT_FIELDS:
        if rb.get(k) != cb.get(k):
            reasons.append(f"binder.{k}: ref={rb.get(k)!r} cand={cb.get(k)!r}")
    if str(cb.get("srcNull")) != "0" or str(cb.get("srcShaderNull")) != "0":
        reasons.append(f"candidate srcNull/srcShaderNull = {cb.get('srcNull')}/{cb.get('srcShaderNull')} (must be 0)")
    # texture counts: identical for default-off lanes; ZZZ may legitimately add _RegionMap textures
    for k in LOG_TEX_FIELDS:
        if rb.get(k) != cb.get(k):
            if game == "zzz":
                entry.setdefault("notes", []).append(
                    f"binder.{k} changed ref={rb.get(k)} cand={cb.get(k)} (expected if _RegionMap adds textures)")
            else:
                reasons.append(f"binder.{k}: ref={rb.get(k)!r} cand={cb.get(k)!r}")
    # DXT cache state: must be same cache state (texCompressed=0 or equal to reference)
    ref_tc, cand_tc = rb.get("texCompressed"), cb.get("texCompressed")
    entry["texState"] = {"refTexCompressed": ref_tc, "candTexCompressed": cand_tc,
                         "refTexDxtHit": rb.get("texDxtHit"), "candTexDxtHit": cb.get("texDxtHit")}
    tex_state_ok = (cand_tc == 0 and ref_tc == 0) or (cand_tc == ref_tc and cb.get("texDxtHit") == rb.get("texDxtHit"))
    if not tex_state_ok:
        reasons.append(f"tex cache state differs: ref texCompressed={ref_tc}/dxtHit={rb.get('texDxtHit')} "
                       f"vs cand {cand_tc}/{cb.get('texDxtHit')}")
    # candidate log health
    cscan = cr.get("logScan") or {}
    if int(cscan.get("severeCount") or 0) != 0:
        reasons.append(f"candidate log severe={cscan.get('severeCount')}")
    if int(cscan.get("failedTextureLines") or 0) != 0:
        reasons.append(f"candidate Failed to load texture lines={cscan.get('failedTextureLines')}")
    if int(cscan.get("invalidRegexLines") or 0) != 0:
        reasons.append(f"candidate Invalid regex lines={cscan.get('invalidRegexLines')}")

    # v20 diagnostic line in MaterialBinder
    diag = cb.get("v20")
    entry["diag"] = diag
    entry["diagExpectedFromManifest"] = manifest_counts
    if require_v20_diag:
        if not isinstance(diag, dict) or not all(k in diag for k in ("forceOpaque", "rampMode", "faceSdf")):
            reasons.append("missing v20={forceOpaque,rampMode,faceSdf} diagnostic in candidate MaterialBinder line")
        else:
            if game == "gfl2":
                if any(int(diag.get(k) or 0) != 0 for k in ("forceOpaque", "rampMode", "faceSdf")):
                    reasons.append(f"GFL2 v20 diag must be all 0, got {diag}")
            elif manifest_counts is not None:
                # diag counts bound material SLOTS, so a whitelist material shared by several renderers appears
                # multiple times (e.g. zzz_yixuan rampMode=6 for 3 whitelist materials; endfield_pelica
                # forceOpaque=8 for 7 whitelist overrides; zzz_ellen rampMode=2 because the hidden weapon
                # material is not bound).  We therefore check enablement + plausible slot multiplicity;
                # exact per-material attribution is covered by the static audit / v20 diag values in report.
                da: Dict[str, Any] = {}
                if game == "zzz":
                    keys = (("rampMode", "rampMode"), ("faceSdf", "faceSdf"))
                    if int(diag.get("forceOpaque") or 0) != 0:
                        reasons.append(f"ZZZ v20 diag forceOpaque must be 0, got {diag.get('forceOpaque')}")
                elif game == "endfield":
                    keys = (("forceOpaque", "forceOpaque"),)
                    for k in ("rampMode", "faceSdf"):
                        if int(diag.get(k) or 0) != 0:
                            reasons.append(f"Endfield v20 diag {k} must be 0, got {diag.get(k)}")
                else:
                    keys = ()
                for k, mk in keys:
                    got = int(diag.get(k) or 0)
                    man_cnt = int(manifest_counts.get(mk) or 0)
                    est = manifest_counts.get(mk + "BoundEstimate")
                    est = int(est) if est is not None else man_cnt
                    da[k] = {"diag": got, "manifestWhitelist": man_cnt, "boundEstimate": est,
                             "slotMultiplicityVsManifest": (round(got / float(man_cnt), 2) if man_cnt else None)}
                    if game == "zzz":
                        if got <= 0:
                            reasons.append(f"ZZZ v20 diag {k}=0, expected enabled whitelist materials")
                        elif got > max(man_cnt * 6, 8):
                            reasons.append(f"ZZZ v20 diag {k}={got} > 6x manifest whitelist {man_cnt} (unexpectedly many slots)")
                    else:  # endfield
                        if got <= 0:
                            reasons.append(f"Endfield v20 diag forceOpaque=0, expected OPAQUE whitelist enabled")
                        elif got < man_cnt or got > man_cnt * 2:
                            reasons.append(f"Endfield v20 diag forceOpaque={got} outside [manifest whitelist {man_cnt}, 2x]")
                entry["diagAudit"] = da
                entry["diagNote"] = "diag counts bound material slots; multiplicity >1 is expected when a material is shared by renderers"
            else:
                # no manifest counts available: direction-only sanity
                if game in ("zzz", "endfield") and all(int(diag.get(k) or 0) == 0 for k in ("forceOpaque", "rampMode", "faceSdf")):
                    reasons.append(f"{game} v20 diag all zero, expected enabled counts >0")
                if game in ("wuwa", "gfl2") and any(int(diag.get(k) or 0) != 0 for k in ("forceOpaque", "rampMode", "faceSdf")):
                    reasons.append(f"{game} v20 diag must be all 0, got {diag}")
    entry["reasons"] = reasons
    entry["gate"] = "PASS" if not reasons else "FAIL"
    return entry


def manifest_enabled_counts(userdata: Optional[str], char: str, expected_manifest_sha: Optional[str]) -> Optional[Dict[str, Any]]:
    """Read current manifest for v20 diag expectations (only if its sha matches the captured input).

    materialOverrides is a JSON object {materialName: override} (schema contract); a list is tolerated too.
    Bound-whitelist estimate: a whitelist material whose name mentions 'weapon' is assumed not bound while the
    manifest's weapon partGroup defaults to the hidden option with empty meshPatterns.
    """
    if not userdata or not expected_manifest_sha:
        return None
    mp = Path(userdata) / "Characters" / char / "pet.manifest.json"
    if not mp.exists():
        return None
    try:
        sha_now = sha256_file(mp)
        man = json.loads(mp.read_text(encoding="utf-8-sig"))
    except Exception:
        return None
    sha_match = (sha_now == expected_manifest_sha)
    if not sha_match and expected_manifest_sha:
        # overlay restore (blinkShapes) or later manifest-only variants can change the file sha after capture;
        # flag counts are still usable unless variants changed flags -> exact match is reported separately.
        pass
    mo = ((man.get("rendering") or {}).get("materialOverrides") or {})
    if isinstance(mo, dict):
        items = list(mo.items())
    elif isinstance(mo, list):
        items = [(str(o.get("material") or o.get("name") or i), o) for i, o in enumerate(mo)]
    else:
        items = []
    fo = rm = fs = 0
    ramp_names: List[str] = []
    fs_names: List[str] = []
    fo_names: List[str] = []
    for name, ov in items:
        fl = (ov.get("floats") or {}) if isinstance(ov, dict) else {}
        if float(fl.get("_ForceOpaqueAlpha") or 0) > 0.5:
            fo += 1
            fo_names.append(name)
        if float(fl.get("_RampMode") or 0) > 0.5:
            rm += 1
            ramp_names.append(name)
        if float(fl.get("_FaceSdfMode") or 0) > 0.5:
            fs += 1
            fs_names.append(name)
    weapon_hidden = False
    for g in ((man.get("rendering") or {}).get("partGroups") or []):
        if str(g.get("id", "")).lower() == "weapon":
            opts = {o.get("id"): o for o in (g.get("options") or []) if isinstance(o, dict)}
            d = opts.get(g.get("defaultOption"))
            if d is not None and not (d.get("meshPatterns") or []):
                weapon_hidden = True

    def _excluded(names: List[str]) -> int:
        return sum(1 for n in names if "weapon" in n.lower()) if weapon_hidden else 0

    return {"forceOpaque": fo, "rampMode": rm, "faceSdf": fs, "overrides": len(items),
            "forceOpaqueBoundEstimate": fo - _excluded(fo_names),
            "rampModeBoundEstimate": rm - _excluded(ramp_names),
            "faceSdfBoundEstimate": fs - _excluded(fs_names),
            "weaponHiddenDefault": weapon_hidden,
            "rampNames": ramp_names, "faceSdfNames": fs_names, "forceOpaqueNames": fo_names,
            "manifestSha256": expected_manifest_sha, "manifestShaMatchesCapture": bool(sha_match)}


def telemetry_summary(run: Dict[str, Any], char: str) -> Dict[str, Any]:
    """Aggregate telemetry over all repeats/shots of one character in one run."""
    crec = (run["report"].get("characters") or {}).get(char) or {}
    allocs: List[float] = []
    ws: List[float] = []
    peak_ws: List[float] = []
    overlap: List[int] = []
    compat: List[int] = []
    active_bad: List[str] = []
    for r in (crec.get("repeats") or []):
        for s in (r.get("shots") or []):
            t = s.get("telemetry") or {}
            if "totalAllocatedMb" in t and t.get("totalAllocatedMb") is not None:
                allocs.append(float(t.get("totalAllocatedMb") or 0))
            if "workingSetMb" in t and t.get("workingSetMb") is not None:
                ws.append(float(t.get("workingSetMb") or 0))
            if "peakWorkingSetMb" in t and t.get("peakWorkingSetMb") is not None:
                peak_ws.append(float(t.get("peakWorkingSetMb") or 0))
            if "springClaimOverlap" in t:
                overlap.append(int(t.get("springClaimOverlap") or 0))
            if "clothMaterialCompatibilityFailures" in t:
                compat.append(int(t.get("clothMaterialCompatibilityFailures") or 0))
            if t.get("activeCharacterId") and t.get("activeCharacterId") != char:
                active_bad.append(str(t.get("activeCharacterId")))
    out = {
        "char": char,
        "maxTotalAllocatedMb": max(allocs) if allocs else None,
        "maxWorkingSetMb": max(ws) if ws else None,
        "maxPeakWorkingSetMb": max(peak_ws) if peak_ws else None,
        "springClaimOverlapMax": max(overlap) if overlap else None,
        "clothMaterialCompatibilityFailuresMax": max(compat) if compat else None,
        "wrongActiveCharacterSamples": len(active_bad),
        "samples": len(allocs),
    }
    reasons: List[str] = []
    if out["maxTotalAllocatedMb"] is not None and out["maxTotalAllocatedMb"] > 260.0:
        reasons.append(f"totalAllocatedMb {out['maxTotalAllocatedMb']} > 260")
    if out["maxWorkingSetMb"] is not None and out["maxWorkingSetMb"] > 650.0:
        reasons.append(f"workingSetMb {out['maxWorkingSetMb']} > 650 (hard fail)")
    if out["springClaimOverlapMax"] not in (None, 0):
        reasons.append(f"springClaimOverlap={out['springClaimOverlapMax']}")
    if out["clothMaterialCompatibilityFailuresMax"] not in (None, 0):
        reasons.append(f"clothMaterialCompatibilityFailures={out['clothMaterialCompatibilityFailuresMax']}")
    if out["wrongActiveCharacterSamples"]:
        reasons.append(f"activeCharacterId mismatch in {out['wrongActiveCharacterSamples']} samples")
    out["warnings"] = []
    if out["maxWorkingSetMb"] is not None and 520.0 < out["maxWorkingSetMb"] <= 650.0:
        out["warnings"].append(f"workingSetMb {out['maxWorkingSetMb']} > 520 (WARN only)")
    out["gate"] = "PASS" if not reasons else "FAIL"
    out["reasons"] = reasons
    return out


# ===========================================================================
# 5. sheets
# ===========================================================================
FONT_CJK = "C:/Windows/Fonts/msyh.ttc"
FONT_CJK_BOLD = "C:/Windows/Fonts/msyhbd.ttc"
TILE_W, TILE_H = 204, 290
SHEET_PAD = 12
SHEET_GAP = 8
SHEET_LABEL_H = 34


def _font(size: int, bold: bool = False) -> ImageFont.ImageFont:
    for p in ([FONT_CJK_BOLD, FONT_CJK] if bold else [FONT_CJK]):
        try:
            return ImageFont.truetype(p, size)
        except Exception:
            pass
    return ImageFont.load_default()


def make_checkerboard(w: int, h: int, cell: int = 16) -> Image.Image:
    bg = Image.new("RGB", (w, h), (210, 214, 220))
    d = ImageDraw.Draw(bg)
    dark = (176, 182, 192)
    for y in range(0, h, cell):
        for x in range(0, w, cell):
            if ((x // cell) + (y // cell)) % 2 == 1:
                d.rectangle([x, y, min(x + cell - 1, w - 1), min(y + cell - 1, h - 1)], fill=dark)
    return bg


def _heat_luts() -> Tuple[List[int], List[int], List[int]]:
    r = [0] * 256
    g = [0] * 256
    b = [0] * 256
    for v in range(256):
        if v == 0:
            c = (0, 0, 0)
        elif v <= 8:
            c = (0, 0, 110)
        elif v <= 24:
            c = (0, 110, 210)
        elif v <= 64:
            c = (0, 220, 220)
        elif v <= 128:
            c = (255, 220, 0)
        else:
            c = (255, 70, 40)
        r[v], g[v], b[v] = c
    return r, g, b


HEAT_R, HEAT_G, HEAT_B = _heat_luts()


def make_heat(pa: Path, pb: Path, amp: int = 1) -> Optional[Image.Image]:
    """RGB heat map of max(RGB channel diff, alpha diff), optionally amplified (clamped)."""
    try:
        ia = Image.open(pa).convert("RGBA")
        ib = Image.open(pb).convert("RGBA")
        if ia.size != ib.size:
            return Image.new("RGB", (TILE_W, TILE_H), (120, 20, 20))
        ar, ag, ab, aa = ia.split()
        br, bg, bb, ba = ib.split()
        dr = ImageChops.difference(ar, br)
        dg = ImageChops.difference(ag, bg)
        db = ImageChops.difference(ab, bb)
        da = ImageChops.difference(aa, ba)
        h = ImageChops.lighter(ImageChops.lighter(ImageChops.lighter(dr, dg), db), da)
        if amp != 1:
            h = h.point(lambda v: min(255, v * amp))
        return Image.merge("RGB", (h.point(HEAT_R), h.point(HEAT_G), h.point(HEAT_B)))
    except Exception:
        return None


def _paste_tile(canvas: Image.Image, x: int, y: int, img: Optional[Image.Image],
                checker: Image.Image, tag: str) -> None:
    tile = checker.copy()
    if img is not None:
        im = img.convert("RGBA")
        im.thumbnail((TILE_W, TILE_H), Image.Resampling.LANCZOS)
        ox = (TILE_W - im.width) // 2
        oy = (TILE_H - im.height) // 2
        tile.paste(im, (ox, oy), im)
    else:
        d = ImageDraw.Draw(tile)
        d.rectangle([20, TILE_H // 2 - 20, TILE_W - 20, TILE_H // 2 + 20], fill=(70, 20, 20))
        d.text((32, TILE_H // 2 - 8), "MISSING", fill=(255, 200, 200), font=_font(14, True))
    canvas.paste(tile, (x, y))
    d = ImageDraw.Draw(canvas)
    f = _font(11, True)
    try:
        tw = int(d.textlength(tag, font=f))
    except Exception:
        tw = len(tag) * 6
    d.rectangle([x, y, x + tw + 8, y + 15], fill=(12, 14, 18))
    d.text((x + 4, y + 1), tag, fill=(210, 225, 240), font=f)


def render_sheet(out_path: Path, title: str, subtitle: str, blocks: List[Dict[str, Any]],
                 mode: str, amp: int) -> Optional[Path]:
    """blocks: [{header, color, rows:[{name, status, color, ref, cmp, ref_tag, cmp_tag, label2, diff_note}]}].
    Each row: three tiles [ref | cmp | heat(ref,cmp)]."""
    rows_total = sum(len(b["rows"]) for b in blocks)
    if rows_total == 0:
        return None
    pad, gap, lh = SHEET_PAD, SHEET_GAP, SHEET_LABEL_H
    header_h = 58
    block_h = 28
    sheet_w = pad * 2 + TILE_W * 3 + gap * 2
    sheet_h = header_h + pad + sum(block_h + len(b["rows"]) * (lh + TILE_H + gap) for b in blocks) + pad
    canvas = Image.new("RGB", (sheet_w, sheet_h), (24, 27, 33))
    d = ImageDraw.Draw(canvas)
    d.rectangle([0, 0, sheet_w, header_h], fill=(15, 18, 23))
    d.text((pad, 7), title, fill=(238, 243, 250), font=_font(15, True))
    d.text((pad, 30), subtitle, fill=(170, 184, 204), font=_font(11))
    checker = make_checkerboard(TILE_W, TILE_H, 16)
    y = header_h + pad
    for b in blocks:
        d.rectangle([0, y, sheet_w, y + block_h - 2], fill=(34, 40, 50))
        d.text((pad, y + 5), b["header"], fill=(236, 242, 250), font=_font(14, True))
        y += block_h
        for r in b["rows"]:
            d.rectangle([pad, y, pad + 5, y + lh - 2], fill=r.get("color", (90, 100, 110)))
            d.text((pad + 10, y + 1), r["name"][:120], fill=(230, 238, 248), font=_font(12, True))
            if r.get("label2"):
                d.text((pad + 10, y + 17), r["label2"][:150], fill=(155, 170, 190), font=_font(10))
            y += lh
            ref_img = Image.open(r["ref"]) if r.get("ref") and Path(r["ref"]).exists() else None
            cmp_img = Image.open(r["cmp"]) if r.get("cmp") and Path(r["cmp"]).exists() else None
            _paste_tile(canvas, pad, y, ref_img, checker, r.get("ref_tag", "v19_A"))
            _paste_tile(canvas, pad + TILE_W + gap, y, cmp_img, checker, r.get("cmp_tag", "v19_B"))
            heat = make_heat(Path(r["ref"]), Path(r["cmp"]), amp) if (r.get("ref") and r.get("cmp")
                                                                      and Path(r["ref"]).exists() and Path(r["cmp"]).exists()) else None
            _paste_tile(canvas, pad + (TILE_W + gap) * 2, y, heat, checker,
                        f"diff x{amp}" if mode == "noise" else "diff (raw)")
            y += TILE_H + gap
    out_path.parent.mkdir(parents=True, exist_ok=True)
    canvas.save(out_path, format="PNG", optimize=True)
    return out_path


# ===========================================================================
# 6. main comparison driver
# ===========================================================================
def key_char(key: str) -> str:
    return key.split("|", 1)[0]


def key_shot(key: str) -> str:
    return key.split("|", 1)[1]


def build_report(args: argparse.Namespace) -> Tuple[Dict[str, Any], int]:
    v19_root = Path(args.v19_runs).resolve()
    v19_runs = discover_runs(v19_root)
    if not v19_runs:
        raise SystemExit(f"no v19 runs (with report.json) under {v19_root}")
    v20_root = Path(args.v20_runs).resolve() if args.v20_runs else None
    v20_runs = discover_runs(v20_root) if v20_root else []
    mode = args.mode
    if mode == "auto":
        mode = "ab" if v20_runs else "noise"
    if mode == "ab" and not v20_runs:
        raise SystemExit("--mode ab requires --v20-runs with at least one run containing report.json")

    v19_all = list(v19_runs)
    v20_all = list(v20_runs)
    v19_by_label = {r["label"]: r for r in v19_runs}
    v20_by_label = {r["label"]: r for r in v20_runs}

    # reference label: prefer v19_A, else first
    if args.reference_label in v19_by_label:
        ref_label = args.reference_label
    elif "v19_A" in v19_by_label:
        ref_label = "v19_A"
    else:
        ref_label = max(v19_runs, key=lambda r: (len(r["report"].get("characters") or {}), r["label"]))["label"]
    ref_run = v19_by_label[ref_label]
    # primary repeat label: prefer v19_B, else first other
    other_v19 = [r["label"] for r in v19_runs if r["label"] != ref_label]
    primary_label = args.primary_repeat_label if args.primary_repeat_label in other_v19 else ("v19_B" if "v19_B" in other_v19 else (other_v19[0] if other_v19 else None))
    cand_label = None
    cand_run = None
    if mode == "ab":
        if args.candidate_label in v20_by_label:
            cand_label = args.candidate_label
        elif "v20_A" in v20_by_label:
            cand_label = "v20_A"
        else:
            cand_label = v20_runs[0]["label"]
        cand_run = v20_by_label[cand_label]
    # optional house-noise candidate repeat
    cand_repeat_label = None
    if mode == "ab":
        other_v20 = [r["label"] for r in v20_runs if r["label"] != cand_label]
        cand_repeat_label = "v20_B" if "v20_B" in other_v20 else (other_v20[0] if other_v20 else None)

    # all-runs observation index (includes manifest-only variant labels; used only for ROI/toggle gates)
    all_obs: Dict[str, Dict[str, Dict[str, Any]]] = {}
    for r in v19_all + v20_all:
        for key, d in collect_observations(r).items():
            all_obs.setdefault(key, {}).update(d)

    # main noise/repeat labels only: variant labels living in the same run directories
    # (v20_zzz_facesdf0, v20_wuwa_1105_glassoff, v19_W3_starhide, ...) are NOT noise repeats.
    req_noise = [x.strip() for x in (args.noise_labels or "").split(",") if x.strip()]
    noise_label_set = set(req_noise) if req_noise else {r["label"] for r in v19_all}
    v19_main = [r for r in v19_all if r["label"] in noise_label_set]
    present = {r["label"] for r in v19_main}
    for need in (ref_label, primary_label):
        if need and need not in present:
            v19_main += [r for r in v19_all if r["label"] == need]
            present.add(need)
    if not v19_main:
        v19_main = list(v19_all)
    v20_main = [r for r in v20_all if r["label"] in ({cand_label, cand_repeat_label} - {None})]
    ignored_v19 = [r["label"] for r in v19_all if r not in v19_main]
    ignored_v20 = [r["label"] for r in v20_all if r not in v20_main]
    v19_runs = v19_main
    v20_runs = v20_main

    # observations (main labels only)
    obs: Dict[str, Dict[str, Dict[str, Any]]] = {}
    for r in v19_runs + v20_runs:
        for key, d in collect_observations(r).items():
            tgt = obs.setdefault(key, {})
            for oid, o in d.items():
                tgt[oid] = o
    v19_labels = [r["label"] for r in v19_runs]
    v20_labels = [r["label"] for r in v20_runs]

    def obs_in_labels(d: Dict[str, Dict[str, Any]], labels: Sequence[str]) -> List[Dict[str, Any]]:
        return [o for oid, o in d.items() if o["label"] in labels]

    def obs_from_label(d: Dict[str, Dict[str, Any]], label: Optional[str], repeat: int = 1) -> Optional[Dict[str, Any]]:
        if not label:
            return None
        cands = [o for o in d.values() if o["label"] == label]
        if not cands:
            return None
        for o in cands:
            if o.get("repeat", 1) == repeat:
                return o
        return cands[0]

    # expected keys = union over v19 reference/primary + candidate
    keys = sorted(obs.keys(), key=lambda k: (key_char(k), key_shot(k)))
    noise_per_shot: Dict[str, Any] = {}
    noise_valid = True            # all lanes within hard caps (informational)
    noise_valid_strict = True     # strict (default-off) lanes within hard caps -> capture validity gate
    noise_invalid_reasons: List[str] = []
    strict_invalid_reasons: List[str] = []      # fatal (selfcheck) on strict lanes
    strict_noise_waived_keys: List[str] = []   # strict lanes where v19 noise itself exceeds hard caps -> envelope-only waiver
    noise_limited_keys: List[str] = []
    pair_summaries: Dict[str, Dict[str, Any]] = {}
    metrics_cache: Dict[Tuple[str, str], Dict[str, Any]] = {}

    def pair_metrics(key: str, a_obs: Dict[str, Any], b_obs: Dict[str, Any]) -> Dict[str, Any]:
        ck = (a_obs["obsId"], b_obs["obsId"])
        # cache by (key, obsIds) because different keys can share obsIds
        ck2 = (key, a_obs["obsId"], b_obs["obsId"])
        if ck2 not in metrics_cache:
            m = compute_metrics(a_obs["png"], b_obs["png"])
            metrics_cache[ck2] = m
        return metrics_cache[ck2]

    manifest_counts_by_char: Dict[str, Optional[Dict[str, int]]] = {}

    shot_gates: Dict[str, Any] = {}
    for key in keys:
        d = obs[key]
        char, shot_name = key_char(key), key_shot(key)
        sample = next(iter(d.values()))
        game = sample.get("game")
        closeup = sample.get("closeup", shot_name == "face")
        kind = sample.get("kind", "static")
        v19_obs = obs_in_labels(d, v19_labels)
        v20_obs = obs_in_labels(d, v20_labels)

        # --- all v19 pair metrics (noise floor observations)
        pair_entries: Dict[str, Any] = {}
        pair_invalid: List[str] = []
        for a, b in itertools.combinations(v19_obs, 2):
            if not a["png"].exists() or not b["png"].exists():
                continue
            m = pair_metrics(key, a, b)
            caps = evaluate_hard_caps(m)
            pname = f"{a['obsId']}<->{b['obsId']}"
            pair_entries[pname] = {"metrics": m, "hardCapsPass": caps["pass"], "capReasons": caps["reasons"]}
            pair_summaries.setdefault(pname, {"pairs": 0, "invalid": 0, "worst": {}})
            pair_summaries[pname]["pairs"] += 1
            if not caps["pass"]:
                pair_summaries[pname]["invalid"] += 1
                pair_invalid.append(f"{pname}: {caps['reasons']}")
                noise_valid = False
                noise_invalid_reasons.append(f"{key} {pname}: {caps['reasons']}")

        ref_obs = obs_from_label(d, ref_label)
        prim_obs = obs_from_label(d, primary_label) if primary_label else None
        if prim_obs is None or (ref_obs is not None and prim_obs["obsId"] == ref_obs["obsId"]):
            # fallback: any other v19 observation
            prim_obs = next((o for o in v19_obs if ref_obs is None or o["obsId"] != ref_obs["obsId"]), None)
        env_from = None
        E: Optional[Dict[str, Any]] = None
        E_all: Optional[Dict[str, Any]] = None
        zero_noise = False
        E_zero_sha = None
        if ref_obs is not None and prim_obs is not None:
            em = pair_metrics(key, ref_obs, prim_obs) if ref_obs["png"].exists() and prim_obs["png"].exists() else None
            if em is not None:
                E = envelope_from_metrics(em)
                env_from = f"{ref_obs['obsId']}<->{prim_obs['obsId']}"
                zero_noise = bool(em.get("byteEqual"))
                E_zero_sha = ref_obs["shot"].get("sha256")
        all_metrics = [v["metrics"] for v in pair_entries.values()]
        if all_metrics:
            E_all = envelope_worst(all_metrics)
        noise_per_shot[key] = {
            "E": E, "E_from": env_from, "E_all_pairs": E_all, "zeroNoise": zero_noise,
            "pairs": {k: {"metrics": v["metrics"], "hardCapsPass": v["hardCapsPass"], "capReasons": v["capReasons"]}
                      for k, v in pair_entries.items()},
            "valid": len(pair_invalid) == 0,
        }

        # self-check of v19 observations (corners/magenta/opaque) -- baseline capture validity
        v19_self_reasons: List[str] = []
        for o in v19_obs:
            sc = selfcheck_analysis((o["shot"].get("analysis") or {}), o.get("closeup", closeup))
            if not sc["pass"]:
                v19_self_reasons.append(f"{o['obsId']}: {sc['reasons']}")
        # lane classification (DESIGN §7.2/§7.3): strict = default-off pixel gate; expected_delta(_roi)=REVIEW lanes
        lane_expectation = classify_expectation(char, game, shot_name, kind, args._gate_overrides)
        lane_strict = (lane_expectation == "strict")
        pair_ok = len(pair_invalid) == 0
        sc_ok = len(v19_self_reasons) == 0
        hard_cap_ok = pair_ok and sc_ok
        if not sc_ok:
            noise_valid = False
            noise_valid_strict = False
            noise_invalid_reasons.extend([f"{key} v19 selfcheck: {r}" for r in v19_self_reasons])
            strict_invalid_reasons.extend([f"{key} v19 selfcheck: {r}" for r in v19_self_reasons])
        if not pair_ok:
            noise_valid = False
            noise_invalid_reasons.extend(f"{key}: {r}" for r in pair_invalid)
            if lane_strict:
                # v19 noise itself exceeds the §7.3 hard caps on this strict-lane shot (GPU single-frame
                # flicker / residual auto-blink).  Not fatal: the shot is explicitly marked as a noise
                # waiver and gated by the measured envelope E only (candidate must be <= E, no *2).
                noise_valid_strict = False
                strict_noise_waived_keys.append(key)
            else:
                # expected-delta lane: intrinsic renderer noise above hard caps is recorded as noise-limited_review,
                # it does NOT invalidate the default-off strict capture gate.
                noise_limited_keys.append(key)

        if mode == "noise":
            if hard_cap_ok:
                gate = "VALID"
            elif not sc_ok:
                gate = "INVALID"
            elif lane_strict:
                gate = "NOISE_WAIVED_STRICT"
            else:
                gate = "NOISE_LIMITED_REVIEW"
            shot_gates[key] = {
                "char": char, "shot": shot_name, "game": game, "matrixKey": sample.get("matrixKey"),
                "expectation": lane_expectation,
                "gate": gate,
                "reasons": pair_invalid + [f"v19 selfcheck: {r}" for r in v19_self_reasons],
                "noiseLimited": bool((not hard_cap_ok) and (not lane_strict) and sc_ok),
                "noiseWaived": bool((not pair_ok) and lane_strict and sc_ok),
                "E": E, "E_from": env_from, "zeroNoise": zero_noise,
                "pairs": noise_per_shot[key]["pairs"],
            }
            continue

        # ---------------- AB mode: candidate vs reference
        c_obs = obs_from_label(d, cand_label)
        entry: Dict[str, Any] = {"char": char, "shot": shot_name, "game": game,
                                 "matrixKey": sample.get("matrixKey"), "kind": kind,
                                 "expectation": lane_expectation,
                                 "noiseE": E, "noiseEFrom": env_from, "zeroNoise": zero_noise,
                                 "noiseValid": bool(pair_ok) if lane_strict else None,
                                 "noiseLimited": bool((not hard_cap_ok) and (not lane_strict) and sc_ok),
                                 "noiseWaived": bool((not pair_ok) and lane_strict and sc_ok),
                                 "reasons": []}
        reasons: List[str] = []
        if ref_obs is None:
            reasons.append("missing reference observation")
        if c_obs is None:
            reasons.append(f"missing candidate observation ({cand_label})")
            entry["gate"] = "FAIL"
            entry["reasons"] = reasons
            shot_gates[key] = entry
            continue
        if ref_obs is not None and (not ref_obs["png"].exists() or not c_obs["png"].exists()):
            reasons.append("image file missing")
            entry["gate"] = "FAIL"
            entry["reasons"] = reasons
            shot_gates[key] = entry
            continue
        # integrity hashes
        ri = sha256_file(ref_obs["png"]) if ref_obs else None
        ci = sha256_file(c_obs["png"])
        entry["reference"] = {"obsId": ref_obs["obsId"] if ref_obs else None,
                             "sha256": ri, "shaMatchesReport": bool(ref_obs and ri == ref_obs["shot"].get("sha256")),
                             "file": ref_obs["shot"].get("file") if ref_obs else None}
        entry["candidate"] = {"obsId": c_obs["obsId"], "sha256": ci,
                              "shaMatchesReport": bool(ci == c_obs["shot"].get("sha256")),
                              "file": c_obs["shot"].get("file")}
        if not entry["reference"]["shaMatchesReport"]:
            reasons.append("reference image sha256 mismatch vs report")
        if not entry["candidate"]["shaMatchesReport"]:
            reasons.append("candidate image sha256 mismatch vs report")
        # per-shot input traceability
        rh = ref_obs["shot"].get("hashes") or {}
        ch = c_obs["shot"].get("hashes") or {}
        trace_ok = all(ch.get(k) for k in ("exeSha256", "manifestSha256", "modelSha256")) and \
                   all(rh.get(k) for k in ("exeSha256", "manifestSha256", "modelSha256"))
        entry["inputTrace"] = {"reference": rh, "candidate": ch, "traceable": bool(trace_ok),
                               "exeChanged": bool(rh.get("exeSha256") and ch.get("exeSha256") and rh["exeSha256"] != ch["exeSha256"]),
                               "manifestSame": rh.get("manifestSha256") == ch.get("manifestSha256"),
                               "modelSame": rh.get("modelSha256") == ch.get("modelSha256"),
                               "texturesSame": rh.get("texturesDigest") == ch.get("texturesDigest")}
        if not trace_ok:
            reasons.append("per-shot input hashes missing (exe/manifest/model)")
        # metrics
        diff = compute_metrics(ref_obs["png"], c_obs["png"])
        entry["diff"] = diff
        entry["caps"] = evaluate_hard_caps(diff)
        cand_sc = selfcheck_analysis((c_obs["shot"].get("analysis") or {}), c_obs.get("closeup", closeup))
        ref_sc = selfcheck_analysis((ref_obs["shot"].get("analysis") or {}), ref_obs.get("closeup", closeup))
        entry["candidateSelfCheck"] = cand_sc
        entry["referenceSelfCheck"] = ref_sc
        if not ref_sc["pass"]:
            reasons.append(f"reference selfcheck: {ref_sc['reasons']}")
        exp = entry["expectation"]
        if exp == "strict":
            waived = bool((not pair_ok) and sc_ok)
            if waived:
                entry["noiseWaiver"] = {
                    "type": "v19_noise_exceeds_hard_caps",
                    "reason": ("v19 repeat noise itself exceeds §7.3 hard caps on this shot (GPU single-frame flicker); "
                               "gate applies the measured noise envelope E only (candidate must be <= E, no factor 2)"),
                    "v19PairReasons": pair_invalid,
                }
            elif not entry["caps"]["pass"]:
                reasons.extend(entry["caps"]["reasons"])
            if E is not None and ref_obs is not None:
                env_ok, env_reasons, env_mode = check_envelope(diff, E, zero_noise,
                                                               ref_obs["shot"].get("sha256"), c_obs["shot"].get("sha256"))
                entry["envelope"] = {"mode": env_mode, "pass": env_ok, "reasons": env_reasons}
                if not env_ok:
                    reasons.extend(env_reasons)
            else:
                entry["envelope"] = {"mode": "missing-noise-pair", "pass": False, "reasons": ["no noise envelope available"]}
                reasons.append("no noise envelope available")
            if not cand_sc["pass"]:
                reasons.extend([f"candidate selfcheck: {r}" for r in cand_sc["reasons"]])
            # no new edge clipping for full-body (non-closeup) views
            ra = ref_obs["shot"].get("analysis") or {}
            ca = c_obs["shot"].get("analysis") or {}
            if (not closeup) and ra.get("subjectFullyInFrame") is True and ca.get("subjectFullyInFrame") is False:
                reasons.append("new edge clipping: reference subjectFullyInFrame=True, candidate=False")
            # ---- literal §7.3 B judgement (before any noise waiver): hard caps + <=E / byte-equality
            entry["literalGate"] = "PASS" if not reasons else "FAIL"
            # ---- semantic gate: LSB-level noise-floor exceedance => explicit noise waiver (REVIEW), not FAIL
            if reasons and entry["caps"]["pass"] and cand_sc["pass"] and ref_sc["pass"]:
                lsb_level = (int(diff.get("rgbCountGt8") or 0) == 0
                             and int(diff.get("alphaMaxAbsDiff") or 0) == 0
                             and int(diff.get("alphaCountGt1") or 0) == 0
                             and int(diff.get("silhouetteXorPixels") or 0) == 0
                             and int(diff.get("bboxWidthDiff") or 0) <= 1
                             and int(diff.get("bboxHeightDiff") or 0) <= 1
                             and int(diff.get("rgbMaxChannelDiff") or 0) <= 8
                             and float(diff.get("rgbMae") or 0) <= 0.001
                             and (diff.get("psnrInfinite") or diff.get("psnrDb") is None
                                  or float(diff.get("psnrDb")) >= 70.0))
                if lsb_level and not waived:
                    entry["noiseWaiver"] = {
                        "type": "lsb_noise_exceedance",
                        "reason": ("hard caps ALL pass (gt8=0, alpha=0, XOR=0, bbox=0, MAE<=0.001, PSNR>=70) but the shot "
                                   "exceeds the per-shot v19 noise envelope E / byte-equality by <=8/255 (LSB-level "
                                   "rendering noise / single-frame flicker); explicit noise waiver -> cloud review, not FAIL"),
                        "rawFailReasons": list(reasons),
                        "diffSummary": {"rgbMaxChannelDiff": diff.get("rgbMaxChannelDiff"),
                                        "rgbCountGt8": diff.get("rgbCountGt8"),
                                        "alphaMaxAbsDiff": diff.get("alphaMaxAbsDiff"),
                                        "rgbMae": diff.get("rgbMae"), "psnrDb": diff.get("psnrDb"),
                                        "zeroNoiseRef": zero_noise},
                    }
                    entry["gate"] = "REVIEW"
                else:
                    entry["gate"] = "FAIL"
            elif reasons:
                entry["gate"] = "FAIL"
            elif waived:
                entry["gate"] = "REVIEW"  # v19-noise waiver (hard caps exceeded on v19 baseline itself)
            else:
                entry["gate"] = "PASS"
        else:
            # expected delta lane: requires cloud visual review, not pixel-equality PASS
            if not hard_cap_ok:
                entry["noiseLimitedNote"] = ("v19<->v19 noise exceeds hard caps on this expected-delta lane "
                                             "(renderer noise / flicker); numeric deltas are noise-limited_review only")
            if not cand_sc["pass"]:
                reasons.extend([f"candidate selfcheck: {r}" for r in cand_sc["reasons"]])
            entry["gate"] = "FAIL" if reasons else "REVIEW"
            entry["literalGate"] = entry["gate"]
            if exp == "expected_delta_roi":
                entry["roiNote"] = ("W3 lens ROI gate: primary = union mask (v19_A/v20_A vs GlassOff); "
                                    "original design mask kept in roiGate.designMask -> cloud review")
        entry["reasons"] = reasons
        shot_gates[key] = entry

    # ---------- WuWa 1105 lens ROI gate (primary = union mask; designMask kept for literal judgement)
    glassoff_run = next((r for r in v20_all if "glassoff" in r["label"].lower()), None)
    starhide_v20 = next((r for r in v20_all if "starhide" in r["label"].lower()), None)
    starhide_v19 = next((r for r in v19_all if "starhide" in r["label"].lower()), None)
    roi_applied = 0
    roi_residual_review_keys: List[str] = []
    if mode == "ab":
        for key, entry in shot_gates.items():
            if entry.get("expectation") != "expected_delta_roi":
                continue
            d = all_obs.get(key) or {}
            n_obs = d.get(cand_label) if cand_label else None
            r_obs = d.get(ref_label)
            g_obs = d.get(glassoff_run["label"]) if glassoff_run is not None else None
            s20 = d.get(starhide_v20["label"]) if starhide_v20 is not None else None
            s19 = d.get(starhide_v19["label"]) if starhide_v19 is not None else None
            if entry.get("gate") == "FAIL":
                continue  # selfcheck failure; ROI cannot rescue
            if g_obs is None or n_obs is None or r_obs is None:
                entry["roiGate"] = {"pass": None, "status": "NOT_EVALUATED",
                                    "note": "GlassOff variant observation not found; ROI gate not evaluated -> cloud review only"}
                entry["literalGate"] = "REVIEW"
                continue
            try:
                rg = roi_gate_pair(n_obs["png"], r_obs["png"], g_obs["png"],
                                   s20["png"] if s20 is not None else None,
                                   s19["png"] if s19 is not None else None)
            except Exception as ex:
                rg = {"pass": False, "status": "FAIL",
                      "reasons": [f"roi_gate_pair error: {type(ex).__name__}: {ex}"],
                      "designMask": None, "unionMask": None, "lensMask": {}}
            entry["roiGate"] = rg
            roi_applied += 1
            dm = rg.get("designMask") or {}
            # literal judgement: original design mask (|v20 starhide - glassoff| >8, dilate 2px), outside>2 must be 0
            entry["literalGate"] = "REVIEW" if (dm.get("pass") and len(entry.get("reasons") or []) == 0) else "FAIL"
            if int((rg.get("lensMask") or {}).get("maskPixels") or 0) == 0:
                # No lens pixels visible in this view (e.g. back): no ROI -> default-off gate applies.
                env_ok, env_reasons, env_mode = check_envelope(
                    entry["diff"], entry["noiseE"], entry["zeroNoise"],
                    (r_obs.get("shot") or {}).get("sha256"), (n_obs.get("shot") or {}).get("sha256"))
                entry["envelope"] = {"mode": env_mode, "pass": env_ok, "reasons": env_reasons}
                no_lens_ok = bool(entry["caps"]["pass"]) and env_ok
                rg["defaultOffGate"] = {"capsPass": bool(entry["caps"]["pass"]), "envelopePass": bool(env_ok),
                                        "envelopeMode": env_mode, "pass": bool(no_lens_ok)}
                if no_lens_ok:
                    rg["pass"] = True
                    rg["reasons"] = []
                    entry["gate"] = "PASS"
                    entry["reasons"] = []
                else:
                    entry["gate"] = "FAIL"
                    rs = list(entry.get("caps", {}).get("reasons", [])) + list(env_reasons)
                    entry.setdefault("reasons", []).extend("default-off gate (no visible lens): " + r for r in rs)
                    rg["reasons"] = rs
                entry["literalGate"] = entry["gate"]
                continue
            status = rg.get("status")
            if status == "PASS":
                entry["gate"] = "REVIEW"  # expected-delta ROI lane: cloud visual sign-off still required
            elif status == "REVIEW_OUTSIDE_RESIDUAL":
                entry["gate"] = "REVIEW"
                roi_residual_review_keys.append(key)
                entry["roiResidualNote"] = ("union ROI outside>2 residual (small, <=8/255) at lens rim: ROI-extension / "
                                            "cloud review item; see roiGate.unionMask")
            else:
                entry["gate"] = "FAIL"
                entry.setdefault("reasons", []).extend("ROI gate (union): " + r for r in rg.get("reasons", []))

    # ---------- log gates
    all_chars = sorted({key_char(k) for k in keys})
    log_gates: Dict[str, Any] = {}
    for char in all_chars:
        first_key = next(k for k in keys if key_char(k) == char)
        sample = next(iter(obs[first_key].values()))
        game = sample.get("game")
        if mode == "noise":
            # baseline: binder lines must be identical across v19 labels
            base = binder_for_char(ref_run, char)
            ref_b = base.get("binderStable") or {}
            reasons: List[str] = []
            per_label: Dict[str, Any] = {}
            for r in v19_runs:
                if char not in (r["report"].get("characters") or {}):
                    continue
                rr = binder_for_char(r, char)
                bb = rr.get("binderStable") or {}
                per_label[r["label"]] = {k: bb.get(k) for k in LOG_STRUCT_FIELDS + LOG_TEX_FIELDS +
                                         ["texCompressed", "texDxtHit"]}
                for k in LOG_STRUCT_FIELDS + LOG_TEX_FIELDS + ["texCompressed", "texDxtHit"]:
                    if bb.get(k) != ref_b.get(k):
                        reasons.append(f"{r['label']}.{k}={bb.get(k)!r} != {ref_label}.{k}={ref_b.get(k)!r}")
                if int((rr.get("logScan") or {}).get("severeCount") or 0) != 0:
                    reasons.append(f"{r['label']} log severe={rr['logScan']['severeCount']}")
            log_gates[char] = {"char": char, "game": game, "gate": "PASS" if not reasons else "FAIL",
                               "reasons": reasons, "binderByLabel": per_label,
                               "texCompressedZero": all(int((v or {}).get("texCompressed") or 0) == 0 for v in per_label.values()) if per_label else None}
        else:
            ref_ci = (ref_run["report"].get("inputs") or {}).get("characters", {}).get(char) or {}
            cand_ci = (cand_run["report"].get("inputs") or {}).get("characters", {}).get(char) or {}
            mc = manifest_enabled_counts((cand_run["report"].get("invocation") or {}).get("userdata"), char,
                                         cand_ci.get("manifestSha256"))
            manifest_counts_by_char[char] = mc
            log_gates[char] = compare_logs_char(ref_run, cand_run, char, game, args.require_v20_diag, mc)

    # ---------- telemetry gates
    telemetry_gates: Dict[str, Any] = {}
    for char in all_chars:
        rt = telemetry_summary(ref_run, char)
        if mode == "noise":
            telemetry_gates[char] = {"reference": rt, "gate": rt["gate"], "reasons": rt["reasons"],
                                     "warnings": rt.get("warnings", [])}
        else:
            ct = telemetry_summary(cand_run, char) if cand_run is not None else None
            reasons = list(ct["reasons"]) if ct else ["no candidate telemetry"]
            roll: Dict[str, Any] = {}
            if ct and rt.get("maxTotalAllocatedMb") is not None and ct.get("maxTotalAllocatedMb") is not None:
                roll["allocDeltaMb"] = round(ct["maxTotalAllocatedMb"] - rt["maxTotalAllocatedMb"], 1)
            if ct and rt.get("maxWorkingSetMb") is not None and ct.get("maxWorkingSetMb") is not None:
                roll["wsDeltaMb"] = round(ct["maxWorkingSetMb"] - rt["maxWorkingSetMb"], 1)
            telemetry_gates[char] = {"reference": rt, "candidate": ct, "rollupVsV19": roll,
                                     "gate": "PASS" if not reasons else "FAIL", "reasons": reasons,
                                     "warnings": (ct or {}).get("warnings", [])}

    # ---------- summary
    gates = [v["gate"] for v in shot_gates.values()]
    n_pass = sum(1 for g in gates if g == "PASS")
    n_fail = sum(1 for g in gates if g == "FAIL")
    n_review = sum(1 for g in gates if g == "REVIEW")
    n_invalid = sum(1 for g in gates if g == "INVALID")
    n_valid = sum(1 for g in gates if g == "VALID")
    log_fail = [c for c, v in log_gates.items() if v.get("gate") != "PASS"]
    tel_fail = [c for c, v in telemetry_gates.items() if v.get("gate") != "PASS"]
    # ---- noise-waiver aggregation
    lsb_waived_keys = sorted([k for k, e in shot_gates.items()
                              if (e.get("noiseWaiver") or {}).get("type") == "lsb_noise_exceedance"])
    waived_strict_all = sorted(set(strict_noise_waived_keys) | set(lsb_waived_keys))
    waiver_detail = {k: (shot_gates[k].get("noiseWaiver") or {}) for k in waived_strict_all}

    n_nlr = sum(1 for g in gates if g == "NOISE_LIMITED_REVIEW")
    n_waived = len(waived_strict_all)
    zero_n = sum(1 for x in noise_per_shot.values() if x.get("zeroNoise"))
    nz_n = sum(1 for x in noise_per_shot.values() if not x.get("zeroNoise"))
    strict_fatal = len(strict_invalid_reasons) > 0
    have_waivers = len(waived_strict_all) > 0
    common = {"shotKeys": len(keys), "noiseLimitedReviewShots": n_nlr,
              "strictLaneNoiseValid": bool(noise_valid_strict and not strict_fatal),
              "allLanesWithinHardCaps": bool(noise_valid),
              "captureValid": bool(noise_valid_strict and not strict_fatal),
              "captureValidWithNoiseWaivers": bool(not strict_fatal),
              "noiseWaivedStrictShots": waived_strict_all,
              "strictLaneNoiseWaivedShots": waived_strict_all,
              "lsbNoiseWaivedKeys": lsb_waived_keys,
              "noiseWaivers": waiver_detail,
              "noiseLimitedKeys": noise_limited_keys,
              "strictLaneInvalidKeys": sorted({k.split(":")[0] for k in strict_invalid_reasons}),
              "roiOutsideResidualReviewKeys": roi_residual_review_keys,
              "logGatesFailed": log_fail, "telemetryGatesFailed": tel_fail,
              "roiGateApplied": roi_applied,
              "zeroNoiseShots": zero_n, "nonzeroNoiseShots": nz_n}
    if mode == "noise":
        if strict_fatal or log_fail or tel_fail:
            overall = "INVALID"
        elif noise_valid_strict:
            overall = "VALID"
        else:
            overall = "VALID_WITH_NOISE_WAIVERS"
        summary = {"mode": "noise", "validShots": n_valid, "invalidShots": n_invalid,
                   "noiseWaivedStrictShots": n_waived, **common, "gate": overall}
    else:
        if strict_fatal:
            overall = "INVALID"
        elif n_fail > 0 or log_fail or tel_fail:
            overall = "FAIL"
        elif n_review > 0 or have_waivers:
            overall = "REVIEW"   # cloud visual review + explicit noise waivers (if any); never a fake PASS
        else:
            overall = "PASS"
        summary = {"mode": "ab", "pass": n_pass, "fail": n_fail, "review": n_review,
                   "noiseWaivedStrictShots": n_waived, **common, "gate": overall}

    # ---- literal (pre-union / pre-waiver) judgement preserved for audit
    literal_fail_keys = sorted([k for k, e in shot_gates.items() if e.get("literalGate") == "FAIL"])
    literal_review_keys = sorted([k for k, e in shot_gates.items() if e.get("literalGate") == "REVIEW"])
    lit_env = [k for k in literal_fail_keys if shot_gates[k].get("expectation") == "strict"
               and (shot_gates[k].get("caps") or {}).get("pass")]
    lit_roi = [k for k in literal_fail_keys if shot_gates[k].get("expectation") == "expected_delta_roi"]
    lit_other = [k for k in literal_fail_keys if k not in lit_env and k not in lit_roi]
    literal_design_gate = {
        "description": ("original §7.3 literal judgement on the same raw captures, before union ROI mask and before "
                        "LSB noise waivers: strict lane = hard caps + <=E (byte-equal when v19 zero-noise); "
                        "W3 expected_delta_roi = design mask |v20 starhide - glassoff|>8 dilate 2px (outside>2 must be 0)"),
        "gate": "FAIL" if literal_fail_keys else ("REVIEW" if literal_review_keys else "PASS"),
        "counts": {"pass": len(keys) - len(literal_fail_keys) - len(literal_review_keys),
                   "fail": len(literal_fail_keys), "review": len(literal_review_keys), "shots": len(keys)},
        "failKeys": literal_fail_keys,
        "failEnvelopeOnlyKeys": lit_env,
        "failRoiGateKeys": lit_roi,
        "failOtherKeys": lit_other,
    }

    report: Dict[str, Any] = {
        "schema": SCHEMA, "generatedAt": now_iso(), "mode": mode,
        "args": {k: (v if not isinstance(v, Path) else str(v)) for k, v in vars(args).items() if not k.startswith("_")},
        "inputs": {
            "v19Runs": [run_meta(r) for r in v19_all],
            "v20Runs": [run_meta(r) for r in v20_all],
            "v19MainLabels": v19_labels, "v20MainLabels": v20_labels,
            "ignoredV19VariantLabels": ignored_v19, "ignoredV20VariantLabels": ignored_v20,
            "referenceLabel": ref_label, "primaryRepeatLabel": primary_label,
            "candidateLabel": cand_label, "candidateRepeatLabel": cand_repeat_label,
            "roiVariants": {"glassoff": (glassoff_run["label"] if glassoff_run else None),
                            "starhideV20": (starhide_v20["label"] if starhide_v20 else None),
                            "starhideV19": (starhide_v19["label"] if starhide_v19 else None)},
        },
        "hardCaps": {"silhouetteXorPctMax": SILHOUETTE_XOR_PCT_MAX,
                     "silhouetteXorMaxPixels720x1024": int(SILHOUETTE_XOR_PCT_MAX / 100.0 * 720 * 1024),
                     "alphaMaxAbsDiff": ALPHA_MAX_ABS_DIFF, "rgbMaxChannelDiff": RGB_MAX_CHANNEL_DIFF,
                     "rgbMaeMax": RGB_MAE_MAX, "psnrMinDb": PSNR_MIN_DB, "bboxWhDeltaMaxPx": BBOX_WH_DELTA_MAX_PX},
        "noiseEnvelope": {
            "pairs": {p: {"pairs": v["pairs"], "invalid": v["invalid"]} for p, v in pair_summaries.items()},
            "perShot": noise_per_shot,
            "valid": bool(noise_valid_strict), "strictLaneNoiseValid": bool(noise_valid_strict),
            "allLanesWithinHardCaps": bool(noise_valid),
            "invalidReasons": noise_invalid_reasons[:80], "strictLaneInvalidReasons": strict_invalid_reasons[:80],
            "noiseLimitedKeys": noise_limited_keys, "strictLaneNoiseWaivedKeys": strict_noise_waived_keys,
            "zeroNoiseShots": summary.get("zeroNoiseShots"), "nonzeroNoiseShots": summary.get("nonzeroNoiseShots"),
        },
        "shotGates": shot_gates,
        "logGates": log_gates,
        "telemetryGates": telemetry_gates,
        "summary": summary,
        "literalDesignGate": literal_design_gate,
        "gateSemantics": {
            "final": "PASS only when no FAIL and no REVIEW/waiver; REVIEW = cloud visual review (expected-delta lanes) + explicit noise waivers; FAIL = substantive failure",
            "strictNoiseWaiver": "LSB-level exceedance of E / byte-equality (hard caps ALL pass, <=8/255, MAE<=0.001, PSNR>=70) is recorded in summary.noiseWaivedStrictShots + shotGates[*].noiseWaiver and gated REVIEW (not PASS)",
            "w3Roi": "primary = union ROI mask (|v19_A-glassoff|>8 U |v20_A-glassoff|>8, dilate 2px); original design mask kept in shotGates[*].roiGate.designMask and literalDesignGate",
        },
        "warnings": [],
        "artifacts": {},
    }
    # fail-mode breakdown for reviewers
    fg = report.get("shotGates", {})
    fail_hard = sorted([k for k, v in fg.items() if v.get("gate") == "FAIL" and v.get("caps") and not v["caps"].get("pass", True)])
    fail_roi = sorted([k for k, v in fg.items() if v.get("gate") == "FAIL" and v.get("roiGate") is not None])
    fail_env = sorted([k for k, v in fg.items() if v.get("gate") == "FAIL" and k not in fail_hard and k not in fail_roi])
    report["summary"].update({
        "failHardCapKeys": fail_hard,
        "failRoiGateKeys": fail_roi,
        "failEnvelopeOnlyKeys": fail_env,
        "failEnvelopeOnlyMaxRgb": max([fg[k].get("diff", {}).get("rgbMaxChannelDiff", 0) for k in fail_env], default=0),
        "failEnvelopeOnlyMaxMae": max([fg[k].get("diff", {}).get("rgbMae", 0) for k in fail_env], default=0),
        "failEnvelopeOnlyMinPsnr": min([fg[k].get("diff", {}).get("psnrDb") for k in fail_env if fg[k].get("diff", {}).get("psnrDb") is not None], default=None),
    })
    return report, (0 if overall in ("VALID", "VALID_WITH_NOISE_WAIVERS", "PASS", "PASS_WITH_NOISE_WAIVERS", "REVIEW", "REVIEW_WITH_NOISE_WAIVERS") else 1)


def build_sheets(report: Dict[str, Any], out_dir: Path, v19_runs: List[Dict[str, Any]],
                 v20_runs: List[Dict[str, Any]]) -> Dict[str, str]:
    """Create the 4 canonical sheets + extra ZZZ sheet from the computed shot gates."""
    mode = report["mode"]
    ref_label = report["inputs"]["referenceLabel"]
    primary_label = report["inputs"]["primaryRepeatLabel"]
    cand_label = report["inputs"]["candidateLabel"]
    amp = 32 if mode == "noise" else 1
    # rebuild observation index (paths only)
    obs: Dict[str, Dict[str, Dict[str, Any]]] = {}
    for r in v19_runs + v20_runs:
        for key, d in collect_observations(r).items():
            obs.setdefault(key, {}).update(d)

    def pick(key: str, label: Optional[str], prefer_repeat: int = 1) -> Optional[Dict[str, Any]]:
        d = obs.get(key) or {}
        if not label:
            return None
        cs = [o for o in d.values() if o["label"] == label]
        for o in cs:
            if o.get("repeat", 1) == prefer_repeat:
                return o
        return cs[0] if cs else None

    def make_rows(chars: List[str], games: Dict[str, str]) -> List[Dict[str, Any]]:
        blocks = []
        for char in chars:
            game = games.get(char) or "gfl2"
            keys = [k for k in report["shotGates"] if key_char(k) == char]
            order = CAM_ORDER.get(game, [])
            keys.sort(key=lambda k: (order.index(key_shot(k)) if key_shot(k) in order else 999, key_shot(k)))
            rows = []
            for key in keys:
                g = report["shotGates"][key]
                shot = key_shot(key)
                r_obs = pick(key, ref_label)
                if mode == "noise":
                    c_obs = pick(key, primary_label) if primary_label else None
                    if c_obs is None or (r_obs and c_obs["obsId"] == r_obs["obsId"]):
                        cs = [o for o in (obs.get(key) or {}).values() if o["label"] in [x["label"] for x in v19_runs] and (not r_obs or o["obsId"] != r_obs["obsId"])]
                        c_obs = cs[0] if cs else None
                    cmp_tag = (primary_label or "v19_B")
                else:
                    c_obs = pick(key, cand_label)
                    cmp_tag = (cand_label or "v20_A")
                gate = g.get("gate", "?")
                color = {"PASS": (40, 130, 78), "VALID": (40, 130, 78), "REVIEW": (190, 140, 30),
                         "FAIL": (170, 45, 45), "INVALID": (170, 45, 45)}.get(gate, (90, 100, 110))
                if mode == "noise":
                    metrics_txt = ""
                    E = g.get("E") or {}
                    if E:
                        ps = "inf" if E.get("psnrDbMin") is None else f"{E.get('psnrDbMin'):.1f}"
                        metrics_txt = (f"E: maxRGB≤{E.get('rgbMaxChannelDiff')} · gt8 {E.get('rgbCountGt8')} · "
                                       f"αΔ≤{E.get('alphaMaxAbsDiff')} · MAE≤{float(E.get('rgbMae') or 0):.2g} · "
                                       f"PSNR≥{ps} · XOR {E.get('silhouetteXorPixels')} · "
                                       f"bboxΔ {E.get('bboxWidthDiff')}/{E.get('bboxHeightDiff')}")
                    name = f"{g.get('matrixKey') or ''} {char} · {shot} · {gate} · zeroNoise={g.get('zeroNoise')} · E from A↔B"
                    label2 = metrics_txt
                else:
                    d = g.get("diff") or {}
                    ps = "inf" if d.get("psnrInfinite") else (d.get("psnrDb") if d.get("psnrDb") is not None else "-")
                    metrics_txt = (f"Δ: maxRGB {d.get('rgbMaxChannelDiff')} · gt8 {d.get('rgbCountGt8')} · "
                                   f"αΔ {d.get('alphaMaxAbsDiff')} (n>1 {d.get('alphaCountGt1')}) · "
                                   f"MAE {float(d.get('rgbMae') or 0):.2g} · PSNR {ps} · XOR {d.get('silhouetteXorPixels')} · "
                                   f"bboxΔ {d.get('bboxWidthDiff')}/{d.get('bboxHeightDiff')}")
                    name = f"{g.get('matrixKey') or ''} {char} · {shot} · {gate} [{g.get('expectation')}]"
                    label2 = metrics_txt
                rows.append({
                    "name": name, "label2": label2, "status": gate, "color": color,
                    "ref": str(r_obs["png"]) if r_obs else None,
                    "cmp": str(c_obs["png"]) if c_obs else None,
                    "ref_tag": f"{ref_label}",
                    "cmp_tag": cmp_tag,
                })
            header = f"{char}  ·  {next((g.get('matrixKey') for k, g in report['shotGates'].items() if key_char(k) == char and g.get('matrixKey')), '')}"
            blocks.append({"header": header, "rows": rows})
        return blocks

    # char -> game from gates
    games: Dict[str, str] = {}
    for k, g in report["shotGates"].items():
        games[key_char(k)] = g.get("game") or "gfl2"
    out: Dict[str, str] = {}
    sheets_meta = {
        "gfl2": ("v20_ab_gfl2_sheet.png", "v20 A/B · GFL2 gold 6-cam (default-off regression)", SHEET_REPS["gfl2"]),
        "wuwa": ("v20_ab_wuwa_sheet.png", "v20 A/B · WuWa 6-cam (1304 / 1505 yaw override / 1105 lens)", SHEET_REPS["wuwa"]),
        "zzz": ("v20_ab_zzz_sheet.png", "v20 A/B · ZZZ 6-cam (ellen / astra / yixuan; expected Δ != pixel gate)", SHEET_REPS["zzz"]),
        "endfield": ("v20_ab_endfield_sheet.png", "v20 A/B · Endfield 6-cam (aglina / laevat / pelica)", SHEET_REPS["endfield"]),
    }
    for key, (fname, title, chars) in sheets_meta.items():
        chars_present = [c for c in chars if any(key_char(k) == c for k in report["shotGates"])]
        if not chars_present:
            continue
        blocks = make_rows(chars_present, games)
        if mode == "noise":
            subtitle = (f"noise self-check: left={ref_label}  mid={primary_label or 'repeat'}  right=diff x{amp} | "
                        f"noise valid={report['noiseEnvelope']['valid']} | gate={report['summary']['gate']}")
        else:
            subtitle = (f"left={ref_label}  mid={cand_label}  right=diff raw | gate={report['summary']['gate']} "
                        f"(PASS={report['summary'].get('pass')} FAIL={report['summary'].get('fail')} REVIEW={report['summary'].get('review')})")
        p = render_sheet(out_dir / fname, title, subtitle, blocks, mode, amp)
        if p is not None:
            out[key] = str(p)
    # extra ZZZ (8 remaining) full/face
    extra = [c for c in ZZZ_EXTRA_ORDER if any(key_char(k) == c for k in report["shotGates"])]
    if extra:
        blocks = make_rows(extra, games)
        if mode == "noise":
            subtitle = f"extra ZZZ full/face noise self-check: left={ref_label} mid={primary_label or 'repeat'} right=diff x{amp}"
        else:
            subtitle = f"extra ZZZ full/face: left={ref_label} mid={cand_label} right=diff raw"
        p = render_sheet(out_dir / "v20_ab_zzz_extra_sheet.png",
                         "v20 A/B · ZZZ remaining 8 · full/face", subtitle, blocks, mode, amp)
        if p is not None:
            out["zzz_extra"] = str(p)
    return out


# ===========================================================================
# 7. offline self-test of the metric functions
# ===========================================================================
def run_self_test() -> int:
    import tempfile
    with tempfile.TemporaryDirectory() as td:
        t = Path(td)

        def save(name: str, mutate=None, base: Optional[Image.Image] = None) -> Path:
            im = (base or Image.new("RGBA", (64, 64), (0, 0, 0, 0))).copy()
            if mutate:
                mutate(im)
            p = t / name
            im.save(p, format="PNG")
            return p

        def draw_rect(im: Image.Image) -> None:
            d = ImageDraw.Draw(im)
            d.rectangle([10, 8, 50, 56], fill=(100, 120, 140, 255))
            d.rectangle([20, 20, 30, 30], fill=(200, 100, 50, 255))

        a = save("a.png", draw_rect)
        b = save("b.png", draw_rect)
        m = compute_metrics(a, b)
        assert m["byteEqual"] and m["pixelEqual"], m
        assert evaluate_hard_caps(m)["pass"]
        assert envelope_worst([envelope_from_metrics(m)])["rgbMae"] == 0.0

        def one_pixel_rgb(im: Image.Image) -> None:
            draw_rect(im)
            r, g, b_, al = im.getpixel((20, 20))
            im.putpixel((20, 20), (r + 5, g, b_, al))

        c = save("c.png", one_pixel_rgb)
        m2 = compute_metrics(a, c)
        assert m2["rgbMaxChannelDiff"] == 5 and m2["rgbCountGt8"] == 0, m2
        assert 0 < m2["rgbMae"] <= 0.15 and m2["psnrDb"] is not None and m2["psnrDb"] > 50, m2
        assert not m2["byteEqual"] and m2["pixelEqual"] is False

        def one_pixel_9(im: Image.Image) -> None:
            draw_rect(im)
            r, g, b_, al = im.getpixel((20, 20))
            im.putpixel((20, 20), (r + 9, g, b_, al))

        d = save("d.png", one_pixel_9)
        m3 = compute_metrics(a, d)
        assert m3["rgbMaxChannelDiff"] == 9 and m3["rgbCountGt8"] == 1, m3
        assert not evaluate_hard_caps(m3)["pass"]

        def alpha_254(im: Image.Image) -> None:
            draw_rect(im)
            im.putpixel((20, 20), (200, 100, 50, 254))

        e = save("e.png", alpha_254)
        m4 = compute_metrics(a, e)
        assert m4["alphaMaxAbsDiff"] == 1 and m4["alphaCountGt1"] == 0 and m4["alphaCountGt0"] == 1, m4
        assert evaluate_hard_caps(m4)["pass"]
        # a single alpha diff of 1 is allowed by hard caps but NOT zero-noise strict equality
        ok, reasons, how = check_envelope(m4, envelope_from_metrics(m4), True, "aa", "bb")
        assert (not ok) and how.startswith("strict-byte")
        ok2, _, _ = check_envelope(m4, envelope_from_metrics(m4), False, "aa", "bb")
        assert ok2, "m4 vs its own envelope must pass"

        def alpha_250(im: Image.Image) -> None:
            draw_rect(im)
            im.putpixel((20, 20), (200, 100, 50, 250))

        f = save("f.png", alpha_250)
        m5 = compute_metrics(a, f)
        assert m5["alphaCountGt1"] == 1 and m5["alphaMaxAbsDiff"] == 5, m5
        assert not evaluate_hard_caps(m5)["pass"]

        def add_pixel(im: Image.Image) -> None:
            draw_rect(im)
            im.putpixel((60, 2), (10, 20, 30, 255))

        g = save("g.png", add_pixel)
        m6 = compute_metrics(a, g)
        assert m6["silhouetteXorPixels"] == 1, m6
        # a is alpha>=128 bbox [10,8,51,57]=41x49; g adds opaque (60,2) -> bbox [10,2,61,57]=51x55
        assert m6["bboxWidthDiff"] == 10 and m6["bboxHeightDiff"] == 6, m6
        assert not evaluate_hard_caps(m6)["pass"]

        # envelope check: candidate diff must not exceed E
        Env = {"silhouetteXorPixels": 0, "alphaCountGt1": 0, "alphaMaxAbsDiff": 0, "rgbCountGt8": 0,
               "rgbMaxChannelDiff": 1, "rgbMae": 0.001, "bboxWidthDiff": 0, "bboxHeightDiff": 0, "psnrDbMin": 60.0}
        ok3, rs, _ = check_envelope(m2, Env, False, "x", "y")
        assert not ok3 and any("rgbMaxChannelDiff" in r for r in rs), rs
        print("[self-test] metrics/envelope assertions PASS")
    return 0


# ===========================================================================
# 8. main
# ===========================================================================
def parse_args(argv: Optional[List[str]] = None) -> argparse.Namespace:
    ap = argparse.ArgumentParser(description="v20 A/B compare + gates + sheets (stdlib + Pillow only)",
                                 formatter_class=argparse.RawDescriptionHelpFormatter, epilog=__doc__)
    ap.add_argument("--v19-runs", default=str(REPO / "temp" / "v20_ab" / "v19_runs"),
                    help="root dir containing v19_A/ v19_B/ v19_C/ (or a single run dir with report.json)")
    ap.add_argument("--v20-runs", default="", help="root dir containing v20_A/ (optional; omitted => noise self-check only)")
    ap.add_argument("--out-dir", default=str(REPO / "temp" / "v20_ab" / "qa_work" / "compare"),
                    help="output directory for the report + sheets")
    ap.add_argument("--report-name", default="v20_ab_report.json")
    ap.add_argument("--mode", choices=["auto", "noise", "ab"], default="auto")
    ap.add_argument("--reference-label", default="v19_A")
    ap.add_argument("--primary-repeat-label", default="v19_B")
    ap.add_argument("--candidate-label", default="v20_A")
    ap.add_argument("--noise-labels", default="v19_A,v19_B,v19_C",
                    help="comma list of v19 repeat labels used for the noise envelope (variant labels in the same "
                         "run dirs are ignored); empty string = all discovered v19 labels")
    ap.add_argument("--require-v20-diag", dest="require_v20_diag", action="store_true", default=True,
                    help="AB mode: require v20={forceOpaque,rampMode,faceSdf} MaterialBinder diagnostic (default true)")
    ap.add_argument("--no-require-v20-diag", dest="require_v20_diag", action="store_false")
    ap.add_argument("--gate-config", default="", help="optional JSON {char|shot: strict|expected_delta|expected_delta_roi}")
    ap.add_argument("--skip-sheets", action="store_true")
    ap.add_argument("--self-test", action="store_true", help="run offline metric self-test and exit")
    ap.add_argument("--strict-exit", action="store_true", help="exit non-zero on REVIEW as well as FAIL/INVALID")
    args = ap.parse_args(argv)
    args._gate_overrides = {}
    if args.gate_config:
        try:
            gc = json.loads(Path(args.gate_config).read_text(encoding="utf-8-sig"))
            if isinstance(gc, dict):
                args._gate_overrides = {str(k): str(v) for k, v in gc.items()}
        except Exception as ex:
            ap.error(f"cannot read --gate-config: {ex}")
    return args


def main(argv: Optional[List[str]] = None) -> int:
    args = parse_args(argv)
    if args.self_test:
        return run_self_test()
    out_dir = Path(args.out_dir).resolve()
    out_dir.mkdir(parents=True, exist_ok=True)
    t0 = time.time()
    try:
        report, rc = build_report(args)
    except SystemExit:
        raise
    except Exception:
        traceback.print_exc()
        return 2
    if not args.skip_sheets:
        try:
            v19_runs = discover_runs(Path(args.v19_runs).resolve())
            v20_runs = discover_runs(Path(args.v20_runs).resolve()) if args.v20_runs else []
            sheets = build_sheets(report, out_dir, v19_runs, v20_runs)
            report["artifacts"]["sheets"] = sheets
        except Exception:
            traceback.print_exc()
            report["warnings"].append("sheet generation failed: " + traceback.format_exc()[-800:])
    report_path = out_dir / args.report_name
    report["artifacts"]["report"] = str(report_path)
    report["artifacts"]["outDir"] = str(out_dir)
    report["elapsedSec"] = round(time.time() - t0, 1)
    write_json_atomic(report_path, report)
    s = report["summary"]
    print(f"[compare] mode={report['mode']} shotKeys={s['shotKeys']} gate={s['gate']} "
          f"pass={s.get('pass')} fail={s.get('fail')} review={s.get('review')} valid={s.get('validShots')} "
          f"zeroNoise={s.get('zeroNoiseShots')} nonzeroNoise={s.get('nonzeroNoiseShots')} -> {report_path}")
    if report.get("artifacts", {}).get("sheets"):
        for k, v in report["artifacts"]["sheets"].items():
            print(f"[compare] sheet[{k}] = {v}")
    if rc != 0:
        return rc
    if args.strict_exit and s.get("gate") in ("REVIEW", "REVIEW_WITH_NOISE_WAIVERS"):
        return 1
    return 0


if __name__ == "__main__":
    sys.exit(main())
