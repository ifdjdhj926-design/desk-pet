#!/usr/bin/env python3
# -*- coding: utf-8 -*-
"""v22.4 hard visual quality gates (offline PNG analysis only).

Three "hard" gates ported from the previous desktop-pet project (Wave-4 gates
in desk-pet-project/code/tools/gfl2_verify.cjs + wuwa_verify.cjs):

  aspect     anti-lying-pose gate.  Effective foreground bbox height / width
             must be >= aspect_min (default 1.15).
             foreground = pixels with alpha > alpha_threshold (default 16).
             bbox = inclusive min/max of those pixels; h = y1-y0+1, w = x1-x0+1.

  face       anti-blown-out / anti-black-face gate.  Applies to face close-up
             shots only.  "Face centre region" is defined *relative to the
             foreground bbox* (same band as the old gate, which used the image
             frame):
                 x in [x0 + .25*W, x0 + .75*W), y in [y0 + .20*H, y0 + .80*H)
             where (x0,y0)-(x1,y1) is the alpha>16 foreground bbox and
             W=x1-x0+1, H=y1-y0+1.  Pixels are sampled with face_sample_step=2
             on both axes and only foreground pixels (alpha>16) count.
             Luminance = 0.299 R + 0.587 G + 0.114 B.
             PASS iff   25 <= mean luminance <= 242       (not too dark/bright)
                    and std luminance > 12                  (has facial detail)
                    and (optional, default on) every RGB channel mean is also
                        inside [25, 242]                    (task wording "mean RGB").
             If fewer than face_min_pixels foreground samples exist -> FAIL.

  fragments  anti-floating-debris gate.  Old detectFragments() algorithm,
             made resolution independent:
               block = max(1, round(min(w,h) / fragment_block_divisor))  (4 px @720p)
               a block is "masked" when >= fragment_block_coverage (25%) of its
               pixels are foreground; 4-connected components over the block grid.
               main = component with the most blocks.
               padX = round(fragment_pad_frac * mainW) + fragment_pad_blocks*block
               padY = round(fragment_pad_frac * mainH) + fragment_pad_blocks*block
               component is an outlier when blocks >= fragment_min_blocks AND it
               lies completely outside the main bbox expanded by padX/padY.
             PASS iff there are 0 outlier components.  Components that are
             separate but inside the padding (hair tips, feet close to body,
             accessories) are "nearOut" and are tolerated (reported, not failed).
             Returns fragmentCount / farComponents + nearOutComponents.

SCOPE / ROLE (this is the important part - do NOT run aspect on every PNG):
  capture ids are '<name>__<view>' or '<name>__<action>__t<sec>__<view>'.
  classify_capture() maps the filename to:
      fullbody_neutral   __front / __front_hi, no 't<sec>' token   (acceptance)
      face_neutral       __face / __face_hi / __face30_hi, no time (acceptance)
      fullbody_action    has a 't<sec>' token + fullbody view
      face_action        has a 't<sec>' token + face view
      yaw                __yaw45
      other              unknown name -> skipped
  scope=auto (default) evaluates ONLY the neutral acceptance scopes:
      fullbody_neutral -> aspect, fragments
      face_neutral     -> face
      all other roles  -> skipped with a skipReason (not a failure)
  scope=all (or --include-actions) additionally evaluates action/yaw roles
  with the same role -> gate map (action poses are EXPECTED to fail aspect).
  --gates a,b overrides the map for every selected role; --roles filters.

USAGE
  python Tools/qa-gate/v224_visual_quality_gates.py temp/v224/before/captures \
      --out temp/v224/ws9/before_validation.json
  python Tools/qa-gate/v224_visual_quality_gates.py temp/v224/before/before_index.json \
      --out report.json
  python Tools/qa-gate/v224_visual_quality_gates.py temp/v224/final/captures \
      --out temp/v224/final/visual_quality_gates.json \
      --waivers temp/v224/ws9/waivers.reviewed.json

  exit code: 0 = no un-waived gate failure, 1 = gate failure(s), 2 = usage/IO
  (use --no-fail-exit for report-only runs).

Importable API (Lead can call from the final gate report):
  from v224_visual_quality_gates import run_gate, evaluate_capture_set, \
      analyze_image, classify_capture, load_thresholds, DEFAULT_THRESHOLDS
  report = evaluate_capture_set(paths, scope="auto")   # dict, see build_report
  ok = report["summary"]["failed"] == 0

Only depends on numpy + Pillow.  It never launches Unity or DeskPet.
"""
from __future__ import annotations

import argparse
import fnmatch
import json
import math
import os
import re
import sys
import time
from collections import Counter
from pathlib import Path
from typing import Any, Dict, List, Optional, Sequence, Tuple

try:
    import numpy as np
    from PIL import Image
except Exception as exc:  # pragma: no cover - import error path
    sys.stderr.write("v224_visual_quality_gates requires numpy and Pillow: %r\n" % (exc,))
    raise

VERSION = "1.0.0"
SCRIPT_PATH = Path(__file__).resolve()
# Tools/qa-gate/v224_visual_quality_gates.py -> repo root is 2 parents up.
REPO_ROOT = SCRIPT_PATH.parents[2]

GATE_NAMES = ("aspect", "face", "fragments")
ROLE_NAMES = (
    "fullbody_neutral",
    "face_neutral",
    "fullbody_action",
    "face_action",
    "yaw",
    "other",
)
NEUTRAL_ROLES = ("fullbody_neutral", "face_neutral")
ACTIONISH_ROLES = ("fullbody_action", "face_action", "yaw")

# Role -> default gates, used by scope=auto (neutral roles only).
NEUTRAL_POLICY: Dict[str, Tuple[str, ...]] = {
    "fullbody_neutral": ("aspect", "fragments"),
    "face_neutral": ("face",),
}
# Role -> gates for scope=all (adds action / yaw views; for audit only).
ALL_POLICY: Dict[str, Tuple[str, ...]] = {
    "fullbody_neutral": ("aspect", "fragments"),
    "face_neutral": ("face",),
    "fullbody_action": ("aspect", "fragments"),
    "face_action": ("face",),
    "yaw": ("aspect", "fragments"),
}

DEFAULT_THRESHOLDS: Dict[str, Any] = {
    "alpha_threshold": 16,
    "min_foreground_pixels": 256,
    "aspect_min": 1.15,
    "face_mean_min": 25.0,
    "face_mean_max": 242.0,
    "face_std_min": 12.0,
    "face_sample_step": 2,
    "face_min_pixels": 16,
    "face_channel_mean_check": True,
    "fragment_block_divisor": 180,
    "fragment_block_coverage": 0.25,
    "fragment_pad_frac": 0.12,
    "fragment_pad_blocks": 8,
    "fragment_min_blocks": 5,
}

_ACTION_TIME_RE = re.compile(r"^t\d+(?:_\d+)?$")
_FACE_VIEWS = ("face", "face_hi", "face30_hi", "face45_hi")
_FULLBODY_VIEWS = ("front", "front_hi")


# --------------------------------------------------------------------------- utils
def load_image_rgba(path: os.PathLike | str) -> np.ndarray:
    """Load an image as an HxWx4 uint8 array (RGBA). Raises on unreadable input."""
    with Image.open(path) as im:
        if im.mode != "RGBA":
            im = im.convert("RGBA")
        arr = np.asarray(im, dtype=np.uint8)
    if arr.ndim != 3 or arr.shape[2] != 4:
        raise ValueError("not an RGBA image: %s" % (path,))
    return arr


def classify_capture(name: str) -> str:
    """Classify a capture filename/id into a shot role (see module docstring)."""
    stem = Path(str(name)).stem
    parts = stem.split("__")
    view = parts[-1].strip().lower()
    has_time = any(_ACTION_TIME_RE.match(p.strip().lower()) for p in parts[1:])
    if view in _FACE_VIEWS:
        return "face_action" if has_time else "face_neutral"
    if view in _FULLBODY_VIEWS:
        return "fullbody_action" if has_time else "fullbody_neutral"
    if view == "yaw45":
        return "yaw"
    if _ACTION_TIME_RE.match(view):
        # gfl2_dorm_action__<char>__<Action>__t0_60 (no view suffix)
        return "fullbody_action"
    return "other"


# ----------------------------------------------------------------------- thresholds
def load_thresholds(overrides: Optional[Dict[str, Any]] = None) -> Dict[str, Any]:
    """DEFAULT_THRESHOLDS merged with overrides (unknown key -> ValueError)."""
    out = dict(DEFAULT_THRESHOLDS)
    if overrides:
        for k, v in overrides.items():
            if k not in DEFAULT_THRESHOLDS:
                raise ValueError("unknown threshold key: %r (known: %s)" % (k, ", ".join(DEFAULT_THRESHOLDS)))
            if isinstance(DEFAULT_THRESHOLDS[k], bool):
                if isinstance(v, str):
                    v = v.strip().lower() in ("1", "true", "yes", "on")
                out[k] = bool(v)
            elif isinstance(DEFAULT_THRESHOLDS[k], int) and not isinstance(DEFAULT_THRESHOLDS[k], bool):
                out[k] = int(v)
            else:
                out[k] = float(v)
    # sanity
    if float(out["aspect_min"]) <= 0:
        raise ValueError("aspect_min must be > 0")
    if float(out["face_std_min"]) < 0:
        raise ValueError("face_std_min must be >= 0")
    if float(out["face_mean_min"]) > float(out["face_mean_max"]):
        raise ValueError("face_mean_min > face_mean_max")
    if int(out["fragment_block_divisor"]) < 1:
        raise ValueError("fragment_block_divisor must be >= 1")
    if int(out["face_sample_step"]) < 1:
        raise ValueError("face_sample_step must be >= 1")
    return out


def parse_threshold_overrides(items: Sequence[str]) -> Dict[str, Any]:
    out: Dict[str, Any] = {}
    for item in items:
        if "=" not in item:
            raise ValueError("--threshold expects KEY=VALUE, got %r" % (item,))
        k, _, v = item.partition("=")
        k = k.strip()
        if k not in DEFAULT_THRESHOLDS:
            raise ValueError("unknown threshold key: %r" % (k,))
        out[k] = v.strip()
    return out


# --------------------------------------------------------------------------- metrics
def _bbox_from_fg(fg: np.ndarray) -> Optional[List[int]]:
    """Inclusive [x0, y0, x1, y1] bbox of a boolean foreground mask, or None."""
    rows = np.flatnonzero(fg.any(axis=1))
    cols = np.flatnonzero(fg.any(axis=0))
    if rows.size == 0 or cols.size == 0:
        return None
    return [int(cols[0]), int(rows[0]), int(cols[-1]), int(rows[-1])]


def compute_aspect_metrics(arr: np.ndarray, th: Dict[str, Any]) -> Dict[str, Any]:
    fg = arr[:, :, 3] > int(th["alpha_threshold"])
    px = int(fg.sum())
    bbox = _bbox_from_fg(fg)
    out: Dict[str, Any] = {
        "foregroundPixels": px,
        "foregroundRatio": round(px / float(arr.shape[0] * arr.shape[1]), 6),
        "bbox": bbox,
        "bboxWidth": None,
        "bboxHeight": None,
        "aspect": None,
    }
    if bbox is not None:
        w = bbox[2] - bbox[0] + 1
        h = bbox[3] - bbox[1] + 1
        out.update({"bboxWidth": w, "bboxHeight": h, "aspect": round(h / float(w), 4)})
    return out


def compute_face_metrics(arr: np.ndarray, th: Dict[str, Any], bbox: Sequence[int]) -> Dict[str, Any]:
    """Center-band luma/RGB statistics of the foreground bbox (see docstring).

    Region: x in [x0+.25W, x0+.75W), y in [y0+.20H, y0+.80H), sampled every
    face_sample_step px; only alpha > alpha_threshold pixels are counted.
    """
    h, w = arr.shape[:2]
    x0, y0, x1, y1 = int(bbox[0]), int(bbox[1]), int(bbox[2]), int(bbox[3])
    bw = x1 - x0 + 1
    bh = y1 - y0 + 1
    step = int(th["face_sample_step"])
    rx0 = x0 + int(math.floor(0.25 * bw))
    rx1 = x0 + int(math.floor(0.75 * bw))
    ry0 = y0 + int(math.floor(0.20 * bh))
    ry1 = y0 + int(math.floor(0.80 * bh))
    rx0 = max(0, min(w, rx0)); rx1 = max(0, min(w, rx1))
    ry0 = max(0, min(h, ry0)); ry1 = max(0, min(h, ry1))
    sl = (slice(ry0, ry1, step), slice(rx0, rx1, step))
    sub = arr[sl].astype(np.float32)
    fg = sub[:, :, 3] > int(th["alpha_threshold"])
    n = int(fg.sum())
    out: Dict[str, Any] = {
        "pixelCount": n,
        "region": {"x0": int(rx0), "y0": int(ry0), "x1": int(rx1), "y1": int(ry1)},
        "sampleStep": step,
        "meanLuma": None,
        "stdLuma": None,
        "rgbMean": None,
        "rgbStd": None,
    }
    if n == 0:
        return out
    r = sub[:, :, 0][fg]; g = sub[:, :, 1][fg]; b = sub[:, :, 2][fg]
    luma = 0.299 * r + 0.587 * g + 0.114 * b
    mean = float(luma.mean())
    var = float((luma * luma).mean() - mean * mean)
    out["meanLuma"] = round(mean, 2)
    out["stdLuma"] = round(math.sqrt(max(0.0, var)), 2)
    rgb_mean = [float(r.mean()), float(g.mean()), float(b.mean())]
    out["rgbMean"] = [round(x, 2) for x in rgb_mean]
    out["rgbStd"] = [round(float(r.std()), 2), round(float(g.std()), 2), round(float(b.std()), 2)]
    return out


def _label_components_4(mask: np.ndarray) -> List[Dict[str, int]]:
    """4-connected components of a boolean block mask.  Returns block coords."""
    H, W = mask.shape
    labels = np.zeros((H, W), dtype=np.int32)
    comps: List[Dict[str, int]] = []
    for y in range(H):
        row = mask[y]
        for x in range(W):
            if not row[x] or labels[y, x] != 0:
                continue
            cid = len(comps) + 1
            labels[y, x] = cid
            stack = [(int(y), int(x))]
            n = 0; minx = W; maxx = -1; miny = H; maxy = -1
            while stack:
                cy, cx = stack.pop()
                n += 1
                if cx < minx: minx = cx
                if cx > maxx: maxx = cx
                if cy < miny: miny = cy
                if cy > maxy: maxy = cy
                ny = cy + 1
                if ny < H and mask[ny, cx] and labels[ny, cx] == 0:
                    labels[ny, cx] = cid; stack.append((ny, cx))
                ny = cy - 1
                if ny >= 0 and mask[ny, cx] and labels[ny, cx] == 0:
                    labels[ny, cx] = cid; stack.append((ny, cx))
                nx = cx + 1
                if nx < W and mask[cy, nx] and labels[cy, nx] == 0:
                    labels[cy, nx] = cid; stack.append((cy, nx))
                nx = cx - 1
                if nx >= 0 and mask[cy, nx] and labels[cy, nx] == 0:
                    labels[cy, nx] = cid; stack.append((cy, nx))
            comps.append({"blocks": n, "bx0": minx, "by0": miny, "bx1": maxx, "by1": maxy})
    return comps


def compute_fragment_metrics(arr: np.ndarray, th: Dict[str, Any]) -> Dict[str, Any]:
    """Down-sampled connected component outlier detection (old detectFragments)."""
    h, w = arr.shape[:2]
    fg = arr[:, :, 3] > int(th["alpha_threshold"])
    block = max(1, int(round(min(h, w) / float(th["fragment_block_divisor"]))))
    H = int(math.ceil(h / block)); W = int(math.ceil(w / block))
    padded = np.zeros((H * block, W * block), dtype=np.bool_)
    padded[:h, :w] = fg
    cov = padded.reshape(H, block, W, block).sum(axis=(1, 3))
    need = int(math.ceil(float(th["fragment_block_coverage"]) * block * block))
    if need < 1:
        need = 1
    mask = cov >= need
    comps = _label_components_4(mask)
    out: Dict[str, Any] = {
        "blockPx": block,
        "grid": [W, H],
        "blockCoverage": float(th["fragment_block_coverage"]),
        "minBlocks": int(th["fragment_min_blocks"]),
        "componentCount": len(comps),
        "mainComponent": None,
        "fragmentCount": 0,
        "farComponents": [],
        "nearOutCount": 0,
        "nearOutComponents": [],
    }
    if not comps:
        return out

    def _px(c: Dict[str, int]) -> Dict[str, Any]:
        return {
            "blocks": int(c["blocks"]),
            "areaPx": int(c["blocks"]) * block * block,
            "bbox": [c["bx0"] * block, c["by0"] * block,
                     min(w - 1, c["bx1"] * block + block - 1),
                     min(h - 1, c["by1"] * block + block - 1)],
            "center": [int((c["bx0"] + c["bx1"]) * block // 2), int((c["by0"] + c["by1"]) * block // 2)],
        }

    comps_sorted = sorted(comps, key=lambda c: (-c["blocks"], c["by0"], c["bx0"]))
    main = comps_sorted[0]
    main_px = _px(main)
    out["mainComponent"] = main_px
    main_x0 = main["bx0"] * block; main_y0 = main["by0"] * block
    main_x1 = main["bx1"] * block + block - 1; main_y1 = main["by1"] * block + block - 1
    padx = int(round(float(th["fragment_pad_frac"]) * (main_x1 - main_x0 + 1))) + int(th["fragment_pad_blocks"]) * block
    pady = int(round(float(th["fragment_pad_frac"]) * (main_y1 - main_y0 + 1))) + int(th["fragment_pad_blocks"]) * block
    min_blocks = int(th["fragment_min_blocks"])
    far = []; near = []
    for c in comps_sorted[1:]:
        if c["blocks"] < min_blocks:
            continue
        cx0 = c["bx0"] * block; cx1 = c["bx1"] * block + block - 1
        cy0 = c["by0"] * block; cy1 = c["by1"] * block + block - 1
        is_far = (cx1 < main_x0 - padx or cx0 > main_x1 + padx or
                  cy1 < main_y0 - pady or cy0 > main_y1 + pady)
        (far if is_far else near).append(_px(c))
    out["fragmentCount"] = len(far)
    out["farComponents"] = far[:16]
    out["nearOutCount"] = len(near)
    out["nearOutComponents"] = near[:16]
    out["padPx"] = [int(padx), int(pady)]
    return out


def analyze_image(path: os.PathLike | str, thresholds: Optional[Dict[str, Any]] = None) -> Dict[str, Any]:
    """Raw metrics for one PNG (all three metric families).

    The face metrics are computed only for face_* roles (callers know the
    role); this returns aspect + fragments stats plus optional 'face'.
    """
    th = load_thresholds(thresholds) if thresholds else dict(DEFAULT_THRESHOLDS)
    arr = load_image_rgba(path)
    h, w = arr.shape[:2]
    m: Dict[str, Any] = {"width": int(w), "height": int(h)}
    m.update(compute_aspect_metrics(arr, th))
    if m.get("bbox"):
        m["face"] = compute_face_metrics(arr, th, m["bbox"])
    m["fragments"] = compute_fragment_metrics(arr, th)
    return m


# --------------------------------------------------------------------------- gates
def _g_aspect(metrics: Dict[str, Any], th: Dict[str, Any]) -> Dict[str, Any]:
    aspect = metrics.get("aspect")
    fgpx = int(metrics.get("foregroundPixels") or 0)
    thr = {"aspect_min": float(th["aspect_min"]), "alpha_threshold": int(th["alpha_threshold"]),
           "min_foreground_pixels": int(th["min_foreground_pixels"])}
    if fgpx < int(th["min_foreground_pixels"]) or aspect is None:
        reason = ("empty/too small foreground: %d px < min_foreground_pixels %d"
                  % (fgpx, int(th["min_foreground_pixels"])))
        return {"gate": "aspect", "pass": False, "waived": False, "reason": reason,
                "measured": {"aspect": aspect, "foregroundPixels": fgpx}, "threshold": thr}
    ok = float(aspect) >= float(th["aspect_min"])
    reason = None if ok else (
        "aspect %.3f < %.2f: foreground bbox %dx%d is wider than tall (lying silhouette)"
        % (aspect, float(th["aspect_min"]), int(metrics["bboxWidth"]), int(metrics["bboxHeight"])))
    measured = {"aspect": aspect, "bbox": metrics["bbox"],
                "bboxWidth": metrics["bboxWidth"], "bboxHeight": metrics["bboxHeight"],
                "foregroundPixels": fgpx, "foregroundRatio": metrics.get("foregroundRatio")}
    return {"gate": "aspect", "pass": bool(ok), "waived": False, "reason": reason,
            "measured": measured, "threshold": thr}


def _g_face(face: Dict[str, Any], th: Dict[str, Any]) -> Dict[str, Any]:
    thr = {"face_mean_min": float(th["face_mean_min"]), "face_mean_max": float(th["face_mean_max"]),
           "face_std_min": float(th["face_std_min"]), "face_min_pixels": int(th["face_min_pixels"]),
           "face_channel_mean_check": bool(th["face_channel_mean_check"])}
    n = int(face.get("pixelCount") or 0)
    measured = {"meanLuma": face.get("meanLuma"), "stdLuma": face.get("stdLuma"),
                "rgbMean": face.get("rgbMean"), "rgbStd": face.get("rgbStd"),
                "pixelCount": n, "region": face.get("region"), "sampleStep": face.get("sampleStep")}
    if n < int(th["face_min_pixels"]) or face.get("meanLuma") is None:
        return {"gate": "face", "pass": False, "waived": False,
                "reason": "face centre region has only %d foreground samples (< %d)"
                          % (n, int(th["face_min_pixels"])),
                "measured": measured, "threshold": thr}
    problems = []
    mean = float(face["meanLuma"]); std = float(face["stdLuma"])
    if mean < float(th["face_mean_min"]):
        problems.append("face mean luma %.1f < %.0f (too dark)" % (mean, float(th["face_mean_min"])))
    if mean > float(th["face_mean_max"]):
        problems.append("face mean luma %.1f > %.0f (blown out)" % (mean, float(th["face_mean_max"])))
    if std <= float(th["face_std_min"]):
        problems.append("face luma std %.1f <= %.1f (flat / no facial detail)" % (std, float(th["face_std_min"])))
    if bool(th["face_channel_mean_check"]) and face.get("rgbMean"):
        for c, val in zip("RGB", face["rgbMean"]):
            if val < float(th["face_mean_min"]) or val > float(th["face_mean_max"]):
                problems.append("face %s mean %.1f outside [%.0f,%.0f]"
                                % (c, val, float(th["face_mean_min"]), float(th["face_mean_max"])))
    ok = not problems
    return {"gate": "face", "pass": ok, "waived": False,
            "reason": None if ok else "; ".join(problems),
            "measured": measured, "threshold": thr}


def _g_fragments(frag: Dict[str, Any], th: Dict[str, Any]) -> Dict[str, Any]:
    thr = {"fragment_block_divisor": int(th["fragment_block_divisor"]),
           "fragment_block_coverage": float(th["fragment_block_coverage"]),
           "fragment_pad_frac": float(th["fragment_pad_frac"]),
           "fragment_pad_blocks": int(th["fragment_pad_blocks"]),
           "fragment_min_blocks": int(th["fragment_min_blocks"])}
    n = int(frag.get("fragmentCount") or 0)
    measured = {k: frag.get(k) for k in (
        "blockPx", "grid", "blockCoverage", "minBlocks", "componentCount", "mainComponent",
        "fragmentCount", "farComponents", "nearOutCount", "nearOutComponents", "padPx")}
    if n:
        far0 = frag["farComponents"][0]
        reason = ("%d far foreground outlier(s) >= %d blocks outside main bbox (+padding): "
                  "largest %d blocks (%d px) at %s"
                  % (n, int(th["fragment_min_blocks"]), far0["blocks"], far0["areaPx"], far0["center"]))
    else:
        reason = None
    return {"gate": "fragments", "pass": n == 0, "waived": False, "reason": reason,
            "measured": measured, "threshold": thr}


# --------------------------------------------------------------------------- evaluation
def _match_waiver(waivers: Sequence[Dict[str, Any]], image_id: str, gate: str) -> Optional[Dict[str, Any]]:
    for wv in waivers or []:
        wid = str(wv.get("id", ""))
        if wid and not (fnmatch.fnmatchcase(image_id, wid) or fnmatch.fnmatchcase(Path(image_id).name, wid)):
            continue
        gates = wv.get("gates") or ["*"]
        if "*" in gates or "all" in gates or gate in gates:
            return wv
    return None


def evaluate_image(
    path: os.PathLike | str,
    image_id: str,
    role: str,
    *,
    scope: str = "auto",
    gates: Optional[Sequence[str]] = None,
    thresholds: Optional[Dict[str, Any]] = None,
    waivers: Optional[Sequence[Dict[str, Any]]] = None,
    file_display: Optional[str] = None,
) -> Dict[str, Any]:
    """Evaluate one capture image; returns one report record (see build_report)."""
    th = load_thresholds(thresholds) if thresholds else dict(DEFAULT_THRESHOLDS)
    if gates is not None:
        gate_list = list(gates)
    elif scope == "all":
        gate_list = list(ALL_POLICY.get(role, ()))
    else:
        gate_list = list(NEUTRAL_POLICY.get(role, ()))
    rec: Dict[str, Any] = {
        "id": image_id,
        "file": file_display if file_display is not None else str(path),
        "role": role,
        "status": "skipped",
        "pass": False,
        "waived": False,
        "skipReason": None,
        "gates": [],
        "metrics": {},
    }
    if not gate_list:
        rec["skipReason"] = (
            "scope=%s: role=%s is not gated by default (neutral acceptance scopes only); "
            "use --scope all / --gates to evaluate it" % (scope, role))
        return rec
    try:
        arr = load_image_rgba(path)
    except Exception as exc:
        rec["status"] = "fail"
        rec["pass"] = False
        rec["skipReason"] = None
        rec["gates"] = [{"gate": "io", "pass": False, "waived": False,
                         "reason": "cannot read image: %r" % (exc,), "measured": {}, "threshold": {}}]
        return rec
    h, w = arr.shape[:2]
    rec["width"] = int(w); rec["height"] = int(h)
    am = compute_aspect_metrics(arr, th)
    metrics: Dict[str, Any] = dict(am)
    if "fragments" in gate_list:
        metrics["fragments"] = compute_fragment_metrics(arr, th)
    if "face" in gate_list:
        if am.get("bbox"):
            metrics["face"] = compute_face_metrics(arr, th, am["bbox"])
        else:
            metrics["face"] = {"pixelCount": 0, "meanLuma": None, "stdLuma": None,
                               "rgbMean": None, "rgbStd": None, "region": None, "sampleStep": int(th["face_sample_step"])}
    rec["metrics"] = metrics

    gate_results: List[Dict[str, Any]] = []
    for g in gate_list:
        if g == "aspect":
            gr = _g_aspect(am, th)
        elif g == "face":
            gr = _g_face(metrics["face"], th)
        elif g == "fragments":
            gr = _g_fragments(metrics["fragments"], th)
        else:
            raise ValueError("unknown gate: %r" % (g,))
        if not gr["pass"]:
            wv = _match_waiver(waivers or [], image_id, g)
            if wv is not None:
                gr["waived"] = True
                gr["waiverReason"] = wv.get("reason", "")
        gate_results.append(gr)
    rec["gates"] = gate_results

    fails = [g for g in gate_results if not g["pass"] and not g["waived"]]
    waived = [g for g in gate_results if g["waived"]]
    if fails:
        rec["status"] = "fail"; rec["pass"] = False
    elif waived:
        rec["status"] = "waived"; rec["pass"] = False; rec["waived"] = True
    else:
        rec["status"] = "pass"; rec["pass"] = True
    rec["reason"] = "; ".join(g["reason"] for g in gate_results if g.get("reason")) or None
    return rec


def _summarize(records: Sequence[Dict[str, Any]], th: Dict[str, Any],
               scope: str, gate_override: Optional[Sequence[str]] = None) -> Dict[str, Any]:
    by_role: Dict[str, Dict[str, int]] = {}
    by_gate: Dict[str, Dict[str, int]] = {}
    failures: List[Dict[str, Any]] = []
    waived_list: List[Dict[str, Any]] = []
    status_counts = Counter(r["status"] for r in records)
    for r in records:
        br = by_role.setdefault(r["role"], {"images": 0, "evaluated": 0, "passed": 0, "failed": 0, "waived": 0, "skipped": 0})
        br["images"] += 1
        if r["status"] == "skipped":
            br["skipped"] += 1
        else:
            br["evaluated"] += 1
            br[{"pass": "passed", "fail": "failed", "waived": "waived"}[r["status"]]] += 1
        for g in r.get("gates", []):
            bg = by_gate.setdefault(g["gate"], {"evaluated": 0, "passed": 0, "failed": 0, "waived": 0})
            bg["evaluated"] += 1
            if g["pass"]:
                bg["passed"] += 1
            elif g.get("waived"):
                bg["waived"] += 1
            else:
                bg["failed"] += 1
        if r["status"] == "fail":
            failures.append({"id": r["id"], "role": r["role"], "gates": [g["gate"] for g in r["gates"] if not g["pass"] and not g.get("waived")],
                             "reasons": r["reason"], "file": r.get("file")})
        elif r["status"] == "waived":
            waived_list.append({"id": r["id"], "role": r["role"], "gates": [g["gate"] for g in r["gates"] if g.get("waived")],
                                "reasons": r["reason"]})
    return {
        "totalImages": len(records),
        "evaluated": sum(1 for r in records if r["status"] != "skipped"),
        "passed": status_counts.get("pass", 0),
        "failed": status_counts.get("fail", 0),
        "waived": status_counts.get("waived", 0),
        "skipped": status_counts.get("skipped", 0),
        "byRole": by_role,
        "byGate": by_gate,
        "failures": failures,
        "waivedList": waived_list,
        "scope": scope,
        "gateOverride": list(gate_override) if gate_override else None,
    }


def build_report(records: Sequence[Dict[str, Any]], th: Dict[str, Any], scope: str,
                 gate_override: Optional[Sequence[str]] = None,
                 context: Optional[Dict[str, Any]] = None) -> Dict[str, Any]:
    """Assemble the JSON report structure from evaluated records."""
    return {
        "tool": "v224_visual_quality_gates",
        "version": VERSION,
        "generatedAt": time.strftime("%Y-%m-%dT%H:%M:%S%z"),
        "context": context or {},
        "scope": scope,
        "thresholds": th,
        "summary": _summarize(records, th, scope, gate_override),
        "images": list(records),
    }


def evaluate_capture_set(
    items: Sequence[Tuple[str, os.PathLike | str]],
    *,
    scope: str = "auto",
    gates: Optional[Sequence[str]] = None,
    thresholds: Optional[Dict[str, Any]] = None,
    waivers: Optional[Sequence[Dict[str, Any]]] = None,
    roles: Optional[Sequence[str]] = None,
    assume_role: Optional[str] = None,
    context: Optional[Dict[str, Any]] = None,
) -> Dict[str, Any]:
    """Evaluate [(id, path), ...] and return the report dict.

    roles: if given, only these role values are kept (others skipped).
    assume_role: force every item to this role (bypass classify_capture).
    """
    th = load_thresholds(thresholds) if thresholds else dict(DEFAULT_THRESHOLDS)
    role_set = set(roles) if roles else None
    records: List[Dict[str, Any]] = []
    for image_id, path in items:
        role = assume_role or classify_capture(image_id if "__" in str(image_id) else str(path))
        if role_set is not None and role not in role_set:
            records.append({"id": image_id, "file": str(path), "role": role,
                            "status": "skipped", "pass": False, "waived": False,
                            "skipReason": "role filter: %s not in %s" % (role, sorted(role_set)),
                            "gates": [], "metrics": {}})
            continue
        try:
            rec = evaluate_image(path, image_id, role, scope=scope, gates=gates,
                                thresholds=th, waivers=waivers, file_display=str(path))
        except Exception as exc:  # unexpected per-image error must not kill the batch
            rec = {"id": image_id, "file": str(path), "role": role, "status": "fail",
                   "pass": False, "waived": False,
                   "gates": [{"gate": "error", "pass": False, "waived": False,
                              "reason": "evaluation error: %r" % (exc,), "measured": {}, "threshold": {}}],
                   "metrics": {}, "reason": "evaluation error: %r" % (exc,)}
        records.append(rec)
    return build_report(records, th, scope, gates, context)


def run_gate(
    paths: Sequence[os.PathLike | str],
    *,
    out: Optional[os.PathLike | str] = None,
    scope: str = "auto",
    gates: Optional[Sequence[str]] = None,
    thresholds: Optional[Dict[str, Any]] = None,
    waivers: Optional[Sequence[Dict[str, Any]]] = None,
    roles: Optional[Sequence[str]] = None,
    assume_role: Optional[str] = None,
) -> Dict[str, Any]:
    """Convenience wrapper: list of PNG paths -> report (+ optional JSON write).

    Returns the report; raises on no input / IO failure.
    Does NOT sys.exit (caller decides based on report['summary']['failed']).
    """
    items = [(Path(p).stem, p) for p in paths]
    report = evaluate_capture_set(items, scope=scope, gates=gates, thresholds=thresholds,
                                  waivers=waivers, roles=roles, assume_role=assume_role)
    if out:
        Path(out).parent.mkdir(parents=True, exist_ok=True)
        with open(out, "w", encoding="utf-8") as fh:
            json.dump(report, fh, ensure_ascii=False, indent=1)
    return report


# --------------------------------------------------------------------------- input collection
def _display_path(p: Path) -> str:
    try:
        return p.resolve().relative_to(REPO_ROOT).as_posix()
    except Exception:
        return str(p)


def _manifest_entries(data: Any) -> List[Dict[str, Any]]:
    """Normalize dict / list manifest / before_index.json to [{id,file},...]."""
    out: List[Dict[str, Any]] = []
    if isinstance(data, dict):
        # Accept both id->entry maps and {"images":[...]}/{"files":[...]} wrappers.
        if isinstance(data.get("images"), list) and len(data) <= 6:
            return _manifest_entries(data["images"])
        for k, v in data.items():
            if isinstance(v, str) and v.lower().endswith(".png"):
                out.append({"id": str(k), "file": v})
            elif isinstance(v, dict):
                f = v.get("file") or v.get("path") or v.get("png")
                if f:
                    out.append({"id": str(v.get("id", k)), "file": str(f)})
    elif isinstance(data, list):
        for i, v in enumerate(data):
            if isinstance(v, str):
                out.append({"id": Path(v).stem, "file": v})
            elif isinstance(v, dict):
                f = v.get("file") or v.get("path") or v.get("png")
                if f:
                    out.append({"id": str(v.get("id") or Path(f).stem), "file": str(f)})
    return out


def _resolve_entry(file_value: str, manifest_path: Optional[Path], root: Optional[Path]) -> Path:
    p = Path(file_value)
    if p.is_absolute():
        return p
    candidates: List[Path] = []
    if root is not None:
        candidates.append(root / p)
    if manifest_path is not None:
        candidates.append(manifest_path.parent / p)
    candidates.append(REPO_ROOT / p)
    candidates.append(Path.cwd() / p)
    for c in candidates:
        if c.exists():
            return c
    return candidates[0]


def collect_input_items(
    inputs: Sequence[str],
    manifest_paths: Sequence[str] = (),
    *,
    recursive: bool = False,
    root: Optional[str] = None,
) -> Tuple[List[Tuple[str, str]], List[str]]:
    """Turn CLI inputs (dirs / pngs / json / txt) into [(id, path_str), ...]."""
    items: List[Tuple[str, str]] = []
    notes: List[str] = []
    root_p = Path(root) if root else None

    def add_dir(d: Path) -> None:
        it = d.rglob("*.png") if recursive else d.glob("*.png")
        for p in sorted(it):
            items.append((p.stem, str(p)))

    def add_manifest(mp: Path) -> None:
        with open(mp, "r", encoding="utf-8") as fh:
            data = json.load(fh)
        for e in _manifest_entries(data):
            p = _resolve_entry(e["file"], mp, root_p)
            items.append((str(e["id"]), str(p)))

    def add_list(lp: Path) -> None:
        for line in lp.read_text(encoding="utf-8").splitlines():
            line = line.strip()
            if not line or line.startswith("#"):
                continue
            p = Path(line)
            if not p.is_absolute():
                p = (lp.parent / p) if (lp.parent / p).exists() else (REPO_ROOT / p)
            items.append((p.stem, str(p)))

    for inp in inputs:
        p = Path(inp)
        if p.is_dir():
            add_dir(p)
        elif p.is_file() and p.suffix.lower() == ".json":
            add_manifest(p)
        elif p.is_file() and p.suffix.lower() == ".txt":
            add_list(p)
        elif p.is_file() and p.suffix.lower() == ".png":
            items.append((p.stem, str(p)))
        else:
            notes.append("input not found or unsupported: %s" % (inp,))
    for mp in manifest_paths:
        p = Path(mp)
        if p.is_file():
            add_manifest(p)
        else:
            notes.append("manifest not found: %s" % (mp,))

    # de-dupe by resolved path, keep first
    seen = set(); ded: List[Tuple[str, str]] = []
    for image_id, path in items:
        try:
            key = str(Path(path).resolve()).lower()
        except Exception:
            key = path
        if key in seen:
            continue
        seen.add(key); ded.append((image_id, path))
    return ded, notes


def load_waivers(path: Optional[str]) -> List[Dict[str, Any]]:
    if not path:
        return []
    with open(path, "r", encoding="utf-8") as fh:
        data = json.load(fh)
    if isinstance(data, dict):
        data = data.get("waivers", [])
    if not isinstance(data, list):
        raise ValueError("waivers file must contain a JSON list (or {'waivers': [...]})")
    out = []
    for wv in data:
        if not isinstance(wv, dict) or not wv.get("id"):
            raise ValueError("each waiver needs an id: %r" % (wv,))
        out.append(wv)
    return out


# --------------------------------------------------------------------------- CLI
def _build_parser() -> argparse.ArgumentParser:
    ap = argparse.ArgumentParser(
        prog="v224_visual_quality_gates.py",
        description="v22.4 offline hard visual quality gates: aspect, face, fragments.",
        epilog=__doc__.split("USAGE")[1] if "USAGE" in __doc__ else None,
        formatter_class=argparse.RawDescriptionHelpFormatter)
    ap.add_argument("inputs", nargs="*",
                    help="capture directory, PNG files, before_index.json manifest, or newline .txt list")
    ap.add_argument("--manifest", action="append", default=[], help="extra manifest JSON (id -> {file})")
    ap.add_argument("--root", default=None, help="root for relative manifest file entries")
    ap.add_argument("--recursive", action="store_true", help="recursively scan directories")
    ap.add_argument("--scope", choices=("auto", "all"), default="auto",
                    help="auto = neutral acceptance captures only (default); all = also action/yaw")
    ap.add_argument("--include-actions", action="store_true", help="alias for --scope all")
    ap.add_argument("--roles", default=None, help="comma list of roles to keep (e.g. fullbody_neutral)")
    ap.add_argument("--gates", default=None, help="comma list override: aspect,face,fragments")
    ap.add_argument("--assume-role", default=None, choices=ROLE_NAMES,
                    help="force the role of every image (for non-standard names)")
    ap.add_argument("--out", "-o", default=None, help="write the full JSON report here")
    ap.add_argument("--thresholds-json", default=None, help="JSON file with threshold overrides")
    ap.add_argument("--threshold", action="append", default=[], metavar="KEY=VALUE",
                    help="override one threshold, repeatable (e.g. --threshold aspect_min=1.2)")
    ap.add_argument("--waivers", default=None, help="JSON waiver list: [{id, gates, reason}]")
    ap.add_argument("--no-fail-exit", action="store_true", help="always exit 0 after writing report")
    ap.add_argument("--quiet", action="store_true", help="suppress the text summary")
    ap.add_argument("--version", action="version", version="%(prog)s " + VERSION)
    return ap


def _print_summary(report: Dict[str, Any], out: Optional[str]) -> None:
    sm = report["summary"]
    print("v224 visual quality gates v%s  scope=%s" % (report["version"], report["scope"]))
    print("images: total=%d evaluated=%d passed=%d failed=%d waived=%d skipped=%d"
          % (sm["totalImages"], sm["evaluated"], sm["passed"], sm["failed"], sm["waived"], sm["skipped"]))
    for gname in GATE_NAMES:
        bg = sm["byGate"].get(gname)
        if bg:
            print("  %-9s evaluated=%3d passed=%3d failed=%2d waived=%d"
                  % (gname, bg["evaluated"], bg["passed"], bg["failed"], bg["waived"]))
    for f in sm["failures"][:30]:
        print("  FAIL %-48s [%s] %s" % (f["id"], ",".join(f["gates"]), (f["reasons"] or "")[:220]))
    if len(sm["failures"]) > 30:
        print("  ... and %d more failures (see report)" % (len(sm["failures"]) - 30))
    if sm["waived"]:
        print("  waived: %d image(s)" % sm["waived"])
    if out:
        print("report: %s" % (out,))


def main(argv: Optional[Sequence[str]] = None) -> int:
    ap = _build_parser()
    args = ap.parse_args(argv)
    if args.include_actions:
        args.scope = "all"
    if not args.inputs and not args.manifest:
        ap.error("no inputs: pass a capture directory / PNG / manifest, or --manifest")
    try:
        th_over = {}
        if args.thresholds_json:
            with open(args.thresholds_json, "r", encoding="utf-8") as fh:
                th_over.update(json.load(fh))
        th_over.update(parse_threshold_overrides(args.threshold))
        th = load_thresholds(th_over)
        waivers = load_waivers(args.waivers)
        gates = None
        if args.gates:
            gates = [g.strip() for g in args.gates.split(",") if g.strip()]
            for g in gates:
                if g not in GATE_NAMES:
                    raise ValueError("unknown gate in --gates: %r" % (g,))
        roles = None
        if args.roles:
            roles = [r.strip() for r in args.roles.split(",") if r.strip()]
            for r in roles:
                if r not in ROLE_NAMES:
                    raise ValueError("unknown role in --roles: %r" % (r,))
    except Exception as exc:
        ap.error(str(exc))
    items, notes = collect_input_items(args.inputs, args.manifest, recursive=args.recursive, root=args.root)
    for n in notes:
        sys.stderr.write("note: %s\n" % (n,))
    if not items:
        sys.stderr.write("error: no input images found\n")
        return 2

    # display path: keep repo-relative paths (compact, matches before_index.json)
    display_items: List[Tuple[str, str]] = []
    for iid, pstr in items:
        p = Path(pstr)
        try:
            disp = p.resolve().relative_to(REPO_ROOT).as_posix()
        except Exception:
            disp = str(p)
        display_items.append((iid, disp))

    t0 = time.time()
    # Evaluate with display paths; _resolve earlier already made sure they exist.
    report = evaluate_capture_set(display_items, scope=args.scope, gates=gates, thresholds=th,
                                  waivers=waivers, roles=roles, assume_role=args.assume_role,
                                  context={"inputs": list(args.inputs), "manifest": list(args.manifest),
                                           "cwd": os.getcwd(), "elapsedSec": None})
    report["context"]["elapsedSec"] = round(time.time() - t0, 2)
    report["context"]["waiversFile"] = args.waivers
    report["context"]["waiverCount"] = len(waivers)

    if args.out:
        outp = Path(args.out)
        outp.parent.mkdir(parents=True, exist_ok=True)
        with open(outp, "w", encoding="utf-8") as fh:
            json.dump(report, fh, ensure_ascii=False, indent=1)
    if not args.quiet:
        _print_summary(report, args.out)
    if args.no_fail_exit:
        return 0
    return 1 if report["summary"]["failed"] > 0 else 0


if __name__ == "__main__":
    raise SystemExit(main())
