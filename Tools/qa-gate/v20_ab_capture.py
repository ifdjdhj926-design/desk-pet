#!/usr/bin/env python
# -*- coding: utf-8 -*-
"""v20 A/B deterministic capture for DeskPetUnity (stdlib + Pillow only).

Implements DESIGN-ENGINE-V20.md §7.1 / §7.2 static capture protocol:
  * one fresh DeskPet.exe per (character, repeat), serial, only own PID is terminated;
  * absolute --userdata, runtime_lock.py must be held (verified via lock file + env);
  * per process: /health -> /character/load forceReload (warm) -> forceReload (stable reload)
    -> /anim/play defaultIdle -> /physics/control {frozen:true,steps:0} -> /anim/seek
    -> /physics/control {frozen:true, steps:18} -> neutral expression (if preset)
    -> /camera/set (per-game yaw table) -> GET /capture.png?width=720&height=1024
    -> /telemetry + /parts/list per shot;
  * records per-shot sha256, exe/manifest/model/texture hashes, camera payload, pose state,
    trimmed telemetry, /parts/list, raw Unity -logFile log per process;
  * config.json (in the given --userdata only) is backed up before and restored byte-exact
    if touched; expected SHA256 a5755917...9f6ea is verified before/after.

Run inside the shared runtime lock (the wrapper sets DESKPET_RUNTIME_LOCK_HELD and cwd=repo):
  C:/Python314/python.exe temp/.locks/runtime_lock.py --lane v20 --timeout 3600 --wait-idle 900 -- ^
      C:/Python314/python.exe Tools/qa-gate/v20_ab_capture.py ^
        --exe temp/v20_ab/v19_build/DeskPet.exe --userdata temp/v20_ab/v19_userdata ^
        --label v19_A --out-dir temp/v20_ab/v19_runs --only all --repeats 1

v20 run (after build):
  ... --exe Builds/DeskPet.exe --userdata UserData --label v20_A --out-dir temp/v20_ab/v20_runs --only all

Custom shots / variants (example):
  ... --label v20_astra_glasses_off --out-dir temp/v20_ab/v20_runs --only zzz_astra ^
      --shot-json "{\"char\":\"zzz_astra\",\"name\":\"full_glasses_off\",\"camera\":{\"preset\":\"front\",\"yawDeg\":0.0,\"pitchDeg\":0.0,\"distance\":-1.0},\"parts\":{\"glasses\":\"off\"}}"

or --shots-file variants.json with {"shots":[{char,name,camera,pose?,parts?,closeup?}, ...]}.
"""
from __future__ import annotations

import argparse
import csv
import hashlib
import io
import json
import os
import re
import socket
import subprocess
import sys
import time
import traceback
import urllib.error
import urllib.request
from pathlib import Path
from typing import Any, Dict, List, Optional, Tuple

from PIL import Image, ImageChops

HERE = Path(__file__).resolve().parent
REPO = HERE.parents[1]
DEFAULT_EXE = REPO / "Builds" / "DeskPet.exe"
DEFAULT_USERDATA = REPO / "UserData"
DEFAULT_OUT_ROOT = REPO / "temp" / "v20_ab" / "runs"
LOCK_PATH = REPO / "temp" / ".locks" / "runtime.lock"
SCHEMA = "v20_ab_capture/1.0"
BASELINE_CONFIG_SHA = "a5755917c1201e2868e791177ffb1775af2badb80ab915ee4d5598453a19f6ea"
W, H = 720, 1024
FACE_DIST = 1.15
CORNER_PATCH = 4
SETTLE_STEPS = 0  # static 6-cam pose: freeze BEFORE load and do 0 deterministic steps (DESIGN §7.1; GFL2 actions use 18)
DT = 1.0 / 60.0

# ---------------------------------------------------------------------------
# Matrix (DESIGN-ENGINE-V20 §7.2): 12 representatives (6 cams) + 8 remaining ZZZ (full/face).
# key, char id, game, shot profile ("six" | "full_face"), default repeats
# ---------------------------------------------------------------------------
REPRESENTATIVES: List[Dict[str, str]] = [
    {"key": "G1", "char": "clukay_1105200", "game": "gfl2", "profile": "six"},
    {"key": "G2", "char": "gfl2_1106701", "game": "gfl2", "profile": "six"},
    {"key": "G3", "char": "gfl2_dorm_helen", "game": "gfl2", "profile": "six"},
    {"key": "W1", "char": "wuwa_1304", "game": "wuwa", "profile": "six"},
    {"key": "W2", "char": "wuwa_1505", "game": "wuwa", "profile": "six"},
    {"key": "W3", "char": "wuwa_1105", "game": "wuwa", "profile": "six"},
    {"key": "Z1", "char": "zzz_ellen", "game": "zzz", "profile": "six"},
    {"key": "Z2", "char": "zzz_astra", "game": "zzz", "profile": "six"},
    {"key": "Z3", "char": "zzz_yixuan", "game": "zzz", "profile": "six"},
    {"key": "E1", "char": "endfield_aglina", "game": "endfield", "profile": "six"},
    {"key": "E2", "char": "endfield_laevat", "game": "endfield", "profile": "six"},
    {"key": "E3", "char": "endfield_pelica", "game": "endfield", "profile": "six"},
]
ZZZ_EXTRAS: List[Dict[str, str]] = [
    {"key": "Z4", "char": "zzz_burnice", "game": "zzz", "profile": "full_face"},
    {"key": "Z5", "char": "zzz_hoshimi-miyabi", "game": "zzz", "profile": "full_face"},
    {"key": "Z6", "char": "zzz_janedoe", "game": "zzz", "profile": "full_face"},
    {"key": "Z7", "char": "zzz_jufufu", "game": "zzz", "profile": "full_face"},
    {"key": "Z8", "char": "zzz_sanby", "game": "zzz", "profile": "full_face"},
    {"key": "Z9", "char": "zzz_vivian", "game": "zzz", "profile": "full_face"},
    {"key": "Z10", "char": "zzz_yanagi", "game": "zzz", "profile": "full_face"},
    {"key": "Z11", "char": "zzz_zhuyuan", "game": "zzz", "profile": "full_face"},
]
MATRIX: List[Dict[str, str]] = REPRESENTATIVES + ZZZ_EXTRAS

# Camera yaw tables (ported verbatim from temp/{wuwa,zzz,endfield}/*_capture.py and
# Tools/qa-gate/gold_skin_audit.py; CameraFitter.SetPreset: face honours yawDeg, custom uses yawDeg).
CAMERA_TABLES: Dict[str, List[Tuple[str, Dict[str, Any]]]] = {
    "gfl2": [
        ("front", {"preset": "front", "yawDeg": 0.0, "pitchDeg": 0.0, "distance": -1.0}),
        ("yaw45", {"preset": "yaw45", "yawDeg": 45.0, "pitchDeg": 0.0, "distance": -1.0}),
        ("back", {"preset": "back", "yawDeg": 180.0, "pitchDeg": 0.0, "distance": -1.0}),
        ("top30", {"preset": "custom", "yawDeg": 0.0, "pitchDeg": 30.0, "distance": -1.0}),
        ("low22", {"preset": "custom", "yawDeg": 0.0, "pitchDeg": -22.0, "distance": -1.0}),
        ("face", {"preset": "face", "yawDeg": 0.0, "pitchDeg": 0.0, "distance": FACE_DIST}),
    ],
    "wuwa": [
        ("full", {"preset": "front", "yawDeg": 0.0, "pitchDeg": 0.0, "distance": -1.0}),
        ("front_3q", {"preset": "custom", "yawDeg": 35.0, "pitchDeg": 0.0, "distance": -1.0}),
        ("left", {"preset": "custom", "yawDeg": -90.0, "pitchDeg": 0.0, "distance": -1.0}),
        ("right", {"preset": "custom", "yawDeg": 90.0, "pitchDeg": 0.0, "distance": -1.0}),
        ("back", {"preset": "back", "yawDeg": 180.0, "pitchDeg": 0.0, "distance": -1.0}),
        ("face", {"preset": "face", "yawDeg": 0.0, "pitchDeg": 0.0, "distance": FACE_DIST}),
    ],
    "zzz": [
        ("full", {"preset": "front", "yawDeg": 0.0, "pitchDeg": 0.0, "distance": -1.0}),
        ("front_3q", {"preset": "yaw45", "yawDeg": 45.0, "pitchDeg": 0.0, "distance": -1.0}),
        ("left", {"preset": "custom", "yawDeg": 90.0, "pitchDeg": 0.0, "distance": -1.0}),
        ("right", {"preset": "custom", "yawDeg": -90.0, "pitchDeg": 0.0, "distance": -1.0}),
        ("back", {"preset": "back", "yawDeg": 180.0, "pitchDeg": 0.0, "distance": -1.0}),
        ("face", {"preset": "face", "yawDeg": 0.0, "pitchDeg": 0.0, "distance": FACE_DIST}),
    ],
    "endfield": [
        ("full", {"preset": "front", "yawDeg": 0.0, "pitchDeg": 0.0, "distance": -1.0}),
        ("front_3q", {"preset": "yaw45", "yawDeg": 45.0, "pitchDeg": 0.0, "distance": -1.0}),
        ("left", {"preset": "custom", "yawDeg": 90.0, "pitchDeg": 0.0, "distance": -1.0}),
        ("right", {"preset": "custom", "yawDeg": -90.0, "pitchDeg": 0.0, "distance": -1.0}),
        ("back", {"preset": "back", "yawDeg": 180.0, "pitchDeg": 0.0, "distance": -1.0}),
        ("face", {"preset": "face", "yawDeg": 0.0, "pitchDeg": 0.0, "distance": FACE_DIST}),
    ],
}
# Per-character camera orientation overrides (wuwa_1505 Shorekeeper; DESIGN §6.1 / §7.2).
CAMERA_OVERRIDES: Dict[str, Dict[str, Dict[str, Any]]] = {
    "wuwa_1505": {
        "full": {"preset": "custom", "yawDeg": -80.0, "pitchDeg": 0.0, "distance": -1.0},
        "face": {"preset": "face", "yawDeg": -65.0, "pitchDeg": 0.0, "distance": FACE_DIST},
    }
}
# Pose seek times per game (DESIGN §7.1): WuWa Idle t=0; GFL2 gold 0.15; ZZZ/Endfield Idle 0.15.
DEFAULT_SEEK: Dict[str, float] = {"gfl2": 0.15, "wuwa": 0.0, "zzz": 0.15, "endfield": 0.15}
GOLD_ACTION_CLIPS: Dict[str, List[str]] = {
    "clukay_1105200": ["BarrackIdle", "CameraAround", "Climb"],
    "gfl2_1106701": ["BarrackIdle", "CameraAround", "TouchHead"],
    "gfl2_dorm_helen": ["DormClothIdle", "DormClothBefore", "DormClothAfter"],
}
GOLD_TIMES = [0.15, 0.85, 1.65]

TELEMETRY_KEYS = [
    "ok", "fps", "fpsAvg", "frameTimeMsAvg", "targetFrameRate",
    "managedMemoryMb", "totalAllocatedMb", "workingSetMb", "privateMemoryMb", "peakWorkingSetMb",
    "graphicsDriverMb", "unityAllocatedMb", "memorySource", "memoryError",
    "activeCharacterId", "activeClip", "clipTime", "colliders", "springChains",
    "springClaimOverlap", "springClaimSkipCount", "clothParticles", "clothSubsteps",
    "clothMaterialCompatibilityFailures", "clothCollisionHits", "clothStepMs", "springStepMs",
]

SEVERE_PATTERNS = [
    "Exception", "NullReferenceException", "MissingReferenceException",
    "[MaterialBinder] Failed", "Failed to load animation bundle", "Failed to load texture",
    "Shader error", "shader compilation", "Could not load", "Cannot load",
    "validation failed", "manifest_invalid", "no_loader",
]


# ---------------------------------------------------------------------------
# small utilities
# ---------------------------------------------------------------------------
def now_iso() -> str:
    return time.strftime("%Y-%m-%dT%H:%M:%S%z")


def sha256_bytes(b: bytes) -> str:
    return hashlib.sha256(b).hexdigest()


def sha256_file(p: Path) -> str:
    h = hashlib.sha256()
    with open(p, "rb") as f:
        for chunk in iter(lambda: f.read(1 << 20), b""):
            h.update(chunk)
    return h.hexdigest()


def free_port() -> int:
    with socket.socket(socket.AF_INET, socket.SOCK_STREAM) as s:
        s.bind(("127.0.0.1", 0))
        return int(s.getsockname()[1])


def safe_name(s: str) -> str:
    return "".join(ch if (ch.isalnum() or ch in "-_.") else "_" for ch in s)


def write_json_atomic(path: Path, obj: Any) -> None:
    path.parent.mkdir(parents=True, exist_ok=True)
    tmp = path.with_name(path.name + f".tmp{os.getpid()}")
    tmp.write_text(json.dumps(obj, ensure_ascii=False, indent=2) + "\n", encoding="utf-8")
    os.replace(tmp, path)


class Logger:
    def __init__(self, path: Optional[Path] = None):
        self.path = path
        self.fh = None
        if path is not None:
            path.parent.mkdir(parents=True, exist_ok=True)
            self.fh = open(path, "a", encoding="utf-8")

    def __call__(self, msg: str) -> None:
        line = f"{time.strftime('%H:%M:%S')} {msg}"
        print(line, flush=True)
        if self.fh is not None:
            try:
                self.fh.write(line + "\n")
                self.fh.flush()
            except Exception:
                pass

    def close(self) -> None:
        try:
            if self.fh is not None:
                self.fh.close()
        except Exception:
            pass


def list_deskpet_pids() -> List[int]:
    try:
        out = subprocess.run(
            ["tasklist", "/FI", "IMAGENAME eq DeskPet.exe", "/FO", "CSV", "/NH"],
            capture_output=True, timeout=20,
            creationflags=getattr(subprocess, "CREATE_NO_WINDOW", 0),
        ).stdout
    except Exception:
        return []
    text = out.decode("mbcs", errors="ignore")
    pids: List[int] = []
    for row in csv.reader(io.StringIO(text)):
        if row and row[0].strip().lower() == "deskpet.exe":
            try:
                pids.append(int(row[1]))
            except Exception:
                pass
    return pids


def _pid_alive(pid: Any) -> bool:
    try:
        pid = int(pid)
    except Exception:
        return False
    if pid <= 0:
        return False
    if os.name != "nt":
        try:
            os.kill(pid, 0)
            return True
        except OSError:
            return False
    import ctypes
    PROCESS_QUERY_LIMITED_INFORMATION = 0x1000
    STILL_ACTIVE = 259
    k = ctypes.windll.kernel32
    h = k.OpenProcess(PROCESS_QUERY_LIMITED_INFORMATION, False, pid)
    if not h:
        return False
    try:
        code = ctypes.c_ulong(0)
        if not k.GetExitCodeProcess(h, ctypes.byref(code)):
            return False
        return code.value == STILL_ACTIVE
    finally:
        k.CloseHandle(h)


def _parent_pid(pid: int) -> Optional[int]:
    if os.name != "nt":
        try:
            return os.getppid() if pid == os.getpid() else None
        except Exception:
            return None
    import ctypes
    from ctypes import wintypes
    TH32CS_SNAPPROCESS = 0x2

    class PROCESSENTRY32W(ctypes.Structure):
        _fields_ = [
            ("dwSize", wintypes.DWORD), ("cntUsage", wintypes.DWORD), ("th32ProcessID", wintypes.DWORD),
            ("th32DefaultHeapID", ctypes.POINTER(ctypes.c_ulong)), ("th32ModuleID", wintypes.DWORD),
            ("cntThreads", wintypes.DWORD), ("th32ParentProcessID", wintypes.DWORD),
            ("pcPriClassBase", ctypes.c_long), ("dwFlags", wintypes.DWORD),
            ("szExeFile", wintypes.WCHAR * 260),
        ]

    k = ctypes.windll.kernel32
    snap = k.CreateToolhelp32Snapshot(TH32CS_SNAPPROCESS, 0)
    if not snap or snap == wintypes.HANDLE(-1).value:
        return None
    try:
        pe = PROCESSENTRY32W()
        pe.dwSize = ctypes.sizeof(PROCESSENTRY32W)
        if not k.Process32FirstW(snap, ctypes.byref(pe)):
            return None
        while True:
            if int(pe.th32ProcessID) == int(pid):
                return int(pe.th32ParentProcessID)
            if not k.Process32NextW(snap, ctypes.byref(pe)):
                break
    finally:
        k.CloseHandle(snap)
    return None


def lock_state() -> Dict[str, Any]:
    """Inspect the cooperative runtime lock (read-only) and whether our process is a descendant of its owner."""
    st: Dict[str, Any] = {"lockPath": str(LOCK_PATH), "exists": LOCK_PATH.exists(), "meta": None,
                          "ownerAlive": False, "ownerIsAncestor": False,
                          "envHeld": os.environ.get("DESKPET_RUNTIME_LOCK_HELD") == "1",
                          "envLane": os.environ.get("DESKPET_RUNTIME_LOCK_LANE")}
    if not st["exists"]:
        return st
    try:
        st["meta"] = json.loads(LOCK_PATH.read_text(encoding="utf-8"))
    except Exception as exc:
        st["metaError"] = f"{type(exc).__name__}: {exc}"
        return st
    owner = (st["meta"] or {}).get("pid")
    st["ownerAlive"] = _pid_alive(owner)
    anc: List[int] = []
    p: Optional[int] = os.getpid()
    for _ in range(12):
        try:
            p = _parent_pid(int(p)) if p else None
        except Exception:
            p = None
        if not p or p == 0:
            break
        anc.append(int(p))
        if int(p) == int(owner or -1):
            st["ownerIsAncestor"] = True
            break
    st["ancestorPids"] = anc
    return st


# ---------------------------------------------------------------------------
# HTTP (stdlib urllib) with transient retry
# ---------------------------------------------------------------------------
class HttpFailure(RuntimeError):
    def __init__(self, message: str, status: Optional[int] = None):
        super().__init__(message)
        self.status = status


def http_bytes(url: str, payload: Any = None, timeout: float = 60.0, retries: int = 3,
               retry_wait: float = 0.8) -> bytes:
    data = json.dumps(payload).encode("utf-8") if payload is not None else None
    method = "POST" if payload is not None else "GET"
    last: Optional[Exception] = None
    for attempt in range(max(1, retries)):
        try:
            req = urllib.request.Request(url, data=data, method=method)
            if data is not None:
                req.add_header("Content-Type", "application/json")
            with urllib.request.urlopen(req, timeout=timeout) as resp:
                return resp.read()
        except urllib.error.HTTPError as ex:
            try:
                body = ex.read()[:500].decode("utf-8", "replace")
            except Exception:
                body = ""
            last = HttpFailure(f"HTTP {ex.code} {method} {url}: {body}", status=ex.code)
            if ex.code not in (429, 500, 502, 503, 504):
                raise last
        except HttpFailure:
            raise
        except Exception as ex:
            last = ex
        if attempt + 1 < max(1, retries):
            time.sleep(retry_wait)
    raise last if last is not None else RuntimeError(f"request failed: {url}")


def get_json(url: str, timeout: float = 30.0, retries: int = 3) -> Dict[str, Any]:
    raw = http_bytes(url, None, timeout=timeout, retries=retries)
    return json.loads(raw.decode("utf-8"))


def post_json(url: str, payload: Dict[str, Any], timeout: float = 60.0, retries: int = 3) -> Dict[str, Any]:
    raw = http_bytes(url, payload, timeout=timeout, retries=retries)
    return json.loads(raw.decode("utf-8"))


def trim_telemetry(t: Optional[Dict[str, Any]]) -> Dict[str, Any]:
    if not isinstance(t, dict):
        return {}
    out = {k: t.get(k) for k in TELEMETRY_KEYS if k in t}
    if isinstance(t.get("clothStepSamplesMs"), list):
        out["clothStepSamplesCount"] = len(t.get("clothStepSamplesMs") or [])
    if isinstance(t.get("clothAudit"), list):
        out["clothAuditCount"] = len(t.get("clothAudit") or [])
    return out


# ---------------------------------------------------------------------------
# image analysis (ported from gold_skin_audit.analyze_png + wuwa_batch_capture.image_extras)
# ---------------------------------------------------------------------------
def analyze_image(path: Path) -> Dict[str, Any]:
    im = Image.open(path).convert("RGBA")
    w, h = im.size
    a = im.getchannel("A")
    apx = a.load()
    corners: List[float] = []
    corner_max: List[int] = []
    for x0, y0 in ((0, 0), (w - CORNER_PATCH, 0), (0, h - CORNER_PATCH), (w - CORNER_PATCH, h - CORNER_PATCH)):
        total = 0
        mx = 0
        for y in range(y0, y0 + CORNER_PATCH):
            for x in range(x0, x0 + CORNER_PATCH):
                v = apx[x, y]
                total += v
                if v > mx:
                    mx = v
        corners.append(round(total / float(CORNER_PATCH * CORNER_PATCH), 2))
        corner_max.append(int(mx))

    cx0, cx1 = int(w * 0.15), int(w * 0.85)
    cy0, cy1 = int(h * 0.08), int(h * 0.92)
    opaque = semi = magenta = sampled = 0
    rgb_px = im.load()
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

    hist = a.histogram()
    opaque128 = int(sum(hist[128:]))
    mask128 = a.point(lambda v: 255 if v >= 128 else 0)
    bb128 = mask128.getbbox()
    mask16 = a.point(lambda v: 255 if v > 16 else 0)
    bb16 = mask16.getbbox()

    extras: Dict[str, Any] = {"subjectBBox": None, "subjectBBoxNormalized": None,
                              "centerXRatio": None, "subjectFullyInFrame": False}
    if bb16:
        x0, y0, x1, y1 = bb16
        extras = {
            "subjectBBox": [x0, y0, x1, y1],
            "subjectBBoxNormalized": [round(x0 / w, 3), round(y0 / h, 3), round(x1 / w, 3), round(y1 / h, 3)],
            "centerXRatio": round((x0 + x1) / 2.0 / w, 3),
            "subjectFullyInFrame": x0 > 2 and y0 > 2 and x1 < w - 2 and y1 < h - 2,
        }
    return {
        "width": w, "height": h,
        "cornerAlphaMean": corners,
        "cornerAlphaMax": corner_max,
        "cornersFullTransparent": all(c == 0.0 for c in corners),
        "cornersTopTwoTransparent": corners[0] == 0.0 and corners[1] == 0.0,
        "opaqueSamples": opaque,
        "semiTransparentSamples": semi,
        "opaqueRatio": round(opaque / float(max(sampled, 1)), 4),
        "magentaSamples": magenta,
        "sampled": sampled,
        "opaquePixelRatio": round(opaque128 / float(max(w * h, 1)), 5),
        "bboxAlpha128": list(bb128) if bb128 else None,
        **extras,
    }


def median_png(png_list: List[bytes]) -> bytes:
    """Per-pixel median of 3 RGBA PNG byte buffers (median = max(min(a,b), min(max(a,b), c)) per channel)."""
    if len(png_list) == 1:
        return png_list[0]
    if len(png_list) != 3:
        raise ValueError("median_png supports exactly 3 frames")
    ims = [Image.open(io.BytesIO(b)).convert("RGBA") for b in png_list]
    size = ims[0].size
    if any(im.size != size for im in ims):
        raise ValueError("median_png: frame size mismatch")
    chans = [im.split() for im in ims]  # list of 4 L-channels per frame
    out_ch = []
    for ci in range(4):
        a, b, c = chans[0][ci], chans[1][ci], chans[2][ci]
        ab_min = ImageChops.darker(a, b)
        ab_max = ImageChops.lighter(a, b)
        out_ch.append(ImageChops.lighter(ab_min, ImageChops.darker(ab_max, c)))
    out = Image.merge("RGBA", tuple(out_ch))
    buf = io.BytesIO()
    out.save(buf, format="PNG")
    return buf.getvalue()


def shot_ok_and_reasons(analysis: Dict[str, Any], closeup: bool) -> Tuple[bool, List[str]]:
    reasons: List[str] = []
    corner_ok = analysis.get("cornersTopTwoTransparent") if closeup else analysis.get("cornersFullTransparent")
    if not corner_ok:
        reasons.append(f"corner alpha gate failed ({'top2' if closeup else '4 corners'}={analysis.get('cornerAlphaMean')})")
    if int(analysis.get("magentaSamples") or 0) != 0:
        reasons.append(f"magentaSamples={analysis.get('magentaSamples')}")
    if int(analysis.get("opaqueSamples") or 0) <= 100:
        reasons.append(f"opaqueSamples={analysis.get('opaqueSamples')} <= 100")
    return (len(reasons) == 0), reasons


# ---------------------------------------------------------------------------
# input hashing
# ---------------------------------------------------------------------------
def _hash_tree(root: Path, exts: Optional[Tuple[str, ...]] = None) -> Tuple[Optional[str], int, Dict[str, str]]:
    """sha256 over sorted relpath:sha256 lines; skips .dxtcache and temp files."""
    if not root.exists():
        return None, 0, {}
    files: List[Path] = []
    for p in root.rglob("*"):
        if not p.is_file():
            continue
        relparts = [x.lower() for x in p.relative_to(root).parts]
        if any(part == ".dxtcache" or part.endswith(".tmp") for part in relparts):
            continue
        if exts and p.suffix.lower() not in exts:
            continue
        files.append(p)
    files.sort(key=lambda p: str(p.relative_to(root)).replace("\\", "/").lower())
    lines = []
    hashes: Dict[str, str] = {}
    for p in files:
        rel = str(p.relative_to(root)).replace("\\", "/")
        try:
            h = sha256_file(p)
        except Exception:
            continue
        hashes[rel] = h
        lines.append(f"{rel}:{h}\n")
    digest = sha256_bytes("".join(lines).encode("utf-8")) if lines else None
    return digest, len(lines), hashes


def collect_build_info(exe: Path) -> Dict[str, Any]:
    bdir = exe.parent
    info: Dict[str, Any] = {"buildDir": str(bdir), "exe": {"path": str(exe), "sha256": sha256_file(exe),
                                                            "bytes": exe.stat().st_size}, "files": {}}
    for rel in ("DeskPet.exe", "DeskPet_Data/Managed/Assembly-CSharp.dll", "DeskPet_Data/globalgamemanagers",
                "DeskPet_Data/level0", "build_meta.json"):
        p = bdir / rel
        if p.exists():
            info["files"][rel] = {"sha256": sha256_file(p), "bytes": p.stat().st_size}
    bm = bdir / "build_meta.json"
    if bm.exists():
        try:
            info["buildMeta"] = json.loads(bm.read_text(encoding="utf-8-sig"))
        except Exception:
            info["buildMeta"] = None
    return info


def collect_char_inputs(userdata: Path, char_id: str) -> Dict[str, Any]:
    cdir = userdata / "Characters" / char_id
    mf = cdir / "pet.manifest.json"
    man = json.loads(mf.read_text(encoding="utf-8-sig"))
    entry = man.get("entry") or "model.glb"
    if isinstance(entry, dict):
        entry = entry.get("glb") or entry.get("file") or "model.glb"
    model = cdir / str(entry)
    tex_digest, tex_count, tex_hashes = _hash_tree(
        cdir / "textures", exts=(".png", ".jpg", ".jpeg", ".tga", ".exr", ".webp", ".bmp"))
    anim_digest, anim_count, anim_hashes = _hash_tree(
        cdir / "anims", exts=(".glb", ".gltf", ".json", ".bin"))
    # also include top-level animation JSON sidecars in anim digest candidates
    extra_anim: Dict[str, str] = {}
    for pat in ("anim_expressions.json", "animations.json"):
        p = cdir / pat
        if p.exists():
            extra_anim[pat] = sha256_file(p)
    return {
        "char": char_id,
        "dir": str(cdir),
        "manifestSha256": sha256_file(mf),
        "manifestBytes": mf.stat().st_size,
        "modelPath": str(model),
        "modelSha256": sha256_file(model) if model.exists() else None,
        "modelBytes": model.stat().st_size if model.exists() else None,
        "texturesDigest": tex_digest,
        "textureFileCount": tex_count,
        "textureHashes": tex_hashes,
        "animsDigest": anim_digest,
        "animFileCount": anim_count,
        "animSidecarSha256": extra_anim,
        "game": man.get("game"),
        "defaultIdle": (man.get("animation") or {}).get("defaultIdle"),
        "yawOffsetDeg": (man.get("transform") or {}).get("yawOffsetDeg"),
        "partGroupIds": [g.get("id") for g in ((man.get("rendering") or {}).get("partGroups") or [])],
    }


# ---------------------------------------------------------------------------
# log parsing
# ---------------------------------------------------------------------------
_KV_RE = re.compile(r"([A-Za-z_][A-Za-z0-9_]*)=('[^']*'|\"[^\"]*\"|[^ ,}]+)")
_V20_BLOCK_RE = re.compile(r"v20=\{([^}]*)\}")


def parse_binder_lines(text: str) -> List[Dict[str, Any]]:
    out: List[Dict[str, Any]] = []
    for i, ln in enumerate(text.splitlines()):
        if "[MaterialBinder] profile=" not in ln:
            continue
        rec: Dict[str, Any] = {"lineNo": i + 1}
        for k, v in _KV_RE.findall(ln):
            if k == "v20":
                continue
            rec[k] = v.strip("'\"")
        v20m = _V20_BLOCK_RE.search(ln)
        if v20m:
            v20: Dict[str, Any] = {}
            for part in v20m.group(1).split(","):
                if "=" in part:
                    kk, vv = part.split("=", 1)
                    try:
                        v20[kk.strip()] = int(vv.strip())
                    except Exception:
                        v20[kk.strip()] = vv.strip()
            rec["v20"] = v20
        for key in ("renderers", "bound", "hiddenSkipped", "srcNull", "srcShaderNull", "overrideHit",
                    "texApplied", "texUnique", "texCompressed", "texDxtHit"):
            if key in rec:
                try:
                    rec[key] = int(rec[key])
                except Exception:
                    pass
        out.append(rec)
    return out


def scan_log(path: Path) -> Dict[str, Any]:
    out: Dict[str, Any] = {"file": str(path), "exists": path.exists(), "bytes": 0, "lines": 0,
                           "severe": [], "severeCount": 0, "errorCount": 0, "warningCount": 0,
                           "binderLineCount": 0, "failedTextureLines": 0, "invalidRegexLines": 0,
                           "v20DiagLines": 0}
    if not path.exists():
        return out
    text = path.read_text(encoding="utf-8", errors="replace")
    out["bytes"] = len(text.encode("utf-8", "replace"))
    lines = text.splitlines()
    out["lines"] = len(lines)
    severe = []
    for i, ln in enumerate(lines):
        low = ln.lower()
        if any(p.lower() in low for p in SEVERE_PATTERNS) and "0 errors" not in low:
            severe.append({"line": i + 1, "text": ln[:500]})
    out["severe"] = severe[:40]
    out["severeCount"] = len(severe)
    out["errorCount"] = sum(1 for ln in lines if ln.lstrip().startswith(("Error", "ERROR", "[ERROR]")) or "error CS" in ln)
    out["warningCount"] = sum(1 for ln in lines if "warning" in ln.lower() or "[warn]" in ln.lower())
    out["binderLineCount"] = sum(1 for ln in lines if "[MaterialBinder] profile=" in ln)
    out["failedTextureLines"] = sum(1 for ln in lines if "Failed to load texture" in ln)
    out["invalidRegexLines"] = sum(1 for ln in lines if "Invalid regex" in ln)
    out["v20DiagLines"] = sum(1 for ln in lines if "v20={" in ln and "[MaterialBinder] profile=" in ln)
    return out


# ---------------------------------------------------------------------------
# plan building
# ---------------------------------------------------------------------------
def manifest_presets(manifest: Dict[str, Any]) -> List[str]:
    presets = ((manifest.get("expression") or {}).get("presets"))
    if isinstance(presets, dict):
        return list(presets.keys())
    if isinstance(presets, list):
        out = []
        for it in presets:
            if isinstance(it, str):
                out.append(it)
            elif isinstance(it, dict) and it.get("name"):
                out.append(str(it["name"]))
        return out
    return []


def default_pose(manifest: Dict[str, Any], game: str) -> Dict[str, Any]:
    presets = manifest_presets(manifest)
    anim = manifest.get("animation") or {}
    clip = anim.get("defaultIdle") or "Idle"
    return {
        "clip": clip,
        "timeSec": float(DEFAULT_SEEK.get(game, 0.15)),
        "steps": SETTLE_STEPS,
        "loop": True,
        "expression": "neutral" if "neutral" in presets else None,
    }


def load_manifest(userdata: Path, char_id: str) -> Dict[str, Any]:
    return json.loads((userdata / "Characters" / char_id / "pet.manifest.json").read_text(encoding="utf-8-sig"))


def build_static_shots(char_id: str, game: str, manifest: Dict[str, Any], profile: str) -> List[Dict[str, Any]]:
    table = CAMERA_TABLES.get(game)
    if not table:
        raise ValueError(f"no camera table for game={game!r} (char {char_id})")
    cam_overrides = CAMERA_OVERRIDES.get(char_id, {})
    pose = default_pose(manifest, game)
    shots: List[Dict[str, Any]] = []
    for name, cam in table:
        if profile == "full_face" and name not in ("full", "face"):
            continue
        cam_cmd = dict(cam_overrides.get(name) or cam)
        shots.append({
            "name": name, "kind": "static", "camera": cam_cmd,
            "pose": dict(pose), "parts": None, "closeup": name == "face",
        })
    return shots


def build_gold_extras(char_id: str, game: str, manifest: Dict[str, Any]) -> List[Dict[str, Any]]:
    if game != "gfl2":
        return []
    presets = manifest_presets(manifest)
    anim = manifest.get("animation") or {}
    idle = anim.get("defaultIdle") or "Idle"
    actions = [a.get("clip") or a.get("id") for a in (anim.get("actions") or []) if isinstance(a, dict)]
    clips = GOLD_ACTION_CLIPS.get(char_id)
    if not clips:
        clips = [idle] + [c for c in actions if c and c != idle][:2]
    clips = [c for c in clips if c]
    table = {n: c for n, c in CAMERA_TABLES["gfl2"]}
    front_cam = dict(table["front"])
    face_cam = dict(table["face"])
    expr_neutral = "neutral" if "neutral" in presets else None
    shots: List[Dict[str, Any]] = []
    for clip in clips:
        for t in GOLD_TIMES:
            shots.append({
                "name": f"act_{safe_name(clip)}_{t:.2f}s", "kind": "action", "camera": dict(front_cam),
                "pose": {"clip": clip, "timeSec": float(t), "steps": 18, "loop": True,
                         "expression": expr_neutral},
                "parts": None, "closeup": False,
            })
    for preset in presets[:6]:
        shots.append({
            "name": f"expr_{safe_name(preset)}", "kind": "expression", "camera": dict(face_cam),
            "pose": {"clip": idle, "timeSec": 0.15, "steps": 12, "loop": True, "expression": preset},
            "parts": None, "closeup": True,
        })
    return shots


def parse_custom_shots(args: argparse.Namespace) -> Optional[List[Dict[str, Any]]]:
    raw = None
    if args.shots_file:
        raw = json.loads(Path(args.shots_file).read_text(encoding="utf-8-sig"))
    elif args.shot_json:
        raw = json.loads(args.shot_json)
    if raw is None:
        return None
    if isinstance(raw, dict):
        raw = raw.get("shots", [raw])
    if not isinstance(raw, list):
        raise ValueError("custom shot JSON must be a list or {shots: [...]}")
    out = []
    for it in raw:
        if not isinstance(it, dict) or not it.get("char") or not isinstance(it.get("camera"), dict):
            raise ValueError(f"invalid custom shot entry: {it!r}")
        out.append(it)
    return out


def build_plan(args: argparse.Namespace, userdata: Path, log: Logger) -> List[Dict[str, Any]]:
    """Return [{char, key, game, profile, manifest, shots:[...]}]."""
    custom = parse_custom_shots(args)
    only_raw = [x.strip() for x in (args.only or "all").split(",") if x.strip()]
    only_all = (not only_raw) or any(x.lower() == "all" for x in only_raw)
    by_key = {m["key"].upper(): m for m in MATRIX}
    by_char = {m["char"]: m for m in MATRIX}
    plan: List[Dict[str, Any]] = []

    if custom is not None:
        # group custom shots by char (preserve order)
        grouped: Dict[str, List[Dict[str, Any]]] = {}
        for it in custom:
            grouped.setdefault(str(it["char"]), []).append(it)
        for char_id, items in grouped.items():
            if not only_all:
                hit = any(x == char_id or x.upper() == (by_char.get(char_id, {}) or {}).get("key", "").upper()
                          for x in only_raw)
                if not hit:
                    continue
            manifest = load_manifest(userdata, char_id)
            game = str(items[0].get("game") or (by_char.get(char_id) or {}).get("game") or manifest.get("game") or "gfl2")
            base_pose = default_pose(manifest, game)
            presets = manifest_presets(manifest)
            shots = []
            for i, it in enumerate(items):
                name = str(it.get("name") or f"custom_{i + 1}")
                pose = dict(base_pose)
                if isinstance(it.get("pose"), dict):
                    pose.update(it["pose"])
                pose.setdefault("loop", True)
                cam = dict(it["camera"])
                # normalise camera keys
                if "yawDeg" not in cam:
                    cam["yawDeg"] = 0.0
                if "pitchDeg" not in cam:
                    cam["pitchDeg"] = 0.0
                if "distance" not in cam:
                    cam["distance"] = -1.0
                closeup = bool(it.get("closeup", name == "face" or cam.get("preset") == "face"))
                shots.append({"name": name, "kind": str(it.get("kind") or "custom"), "camera": cam,
                              "pose": pose, "parts": it.get("parts") if isinstance(it.get("parts"), dict) else None,
                              "closeup": closeup})
            plan.append({"char": char_id, "key": (by_char.get(char_id) or {}).get("key"),
                         "game": game, "profile": "custom", "manifest": manifest, "shots": shots})
    else:
        for m in MATRIX:
            if not only_all:
                if m["key"].upper() not in [x.upper() for x in only_raw] and m["char"] not in only_raw:
                    continue
            manifest = load_manifest(userdata, m["char"])
            game = m["game"]
            shots = build_static_shots(m["char"], game, manifest, m["profile"])
            if args.with_gold_extras and game == "gfl2":
                shots.extend(build_gold_extras(m["char"], game, manifest))
            plan.append({"char": m["char"], "key": m["key"], "game": game, "profile": m["profile"],
                         "manifest": manifest, "shots": shots})

    if not plan:
        raise SystemExit("no characters selected (check --only)")

    # --shots filter (by shot name), keeps any match
    if args.shots:
        wanted = {x.strip() for x in args.shots.split(",") if x.strip()}
        for p in plan:
            p["shots"] = [s for s in p["shots"] if s["name"] in wanted]
        plan = [p for p in plan if p["shots"]]
        if not plan:
            raise SystemExit(f"--shots {args.shots!r} matched no shots")

    total = sum(len(p["shots"]) for p in plan) * int(args.repeats)
    log(f"[plan] chars={len(plan)} shotsPerPass={sum(len(p['shots']) for p in plan)} repeats={args.repeats} totalShots={total}")
    for p in plan:
        log(f"[plan] {p.get('key') or '-'} {p['char']} game={p['game']} profile={p['profile']} "
            f"shots={[s['name'] for s in p['shots']]}")
    return plan


# ---------------------------------------------------------------------------
# process capture
# ---------------------------------------------------------------------------
def wait_health(base: str, proc: subprocess.Popen, timeout: float = 120.0) -> Dict[str, Any]:
    t0 = time.time()
    last: Any = None
    while time.time() - t0 < timeout:
        if proc.poll() is not None:
            raise RuntimeError(f"DeskPet exited rc={proc.returncode} before /health ready")
        try:
            h = get_json(base + "/health", timeout=3.0, retries=1)
            last = h
            if h.get("ok") and h.get("ready"):
                return h
        except Exception as ex:
            last = str(ex)
        time.sleep(0.35)
    raise RuntimeError(f"/health not ready within {timeout}s (last={last})")


def wait_active(base: str, proc: subprocess.Popen, char_id: str, timeout: float = 180.0) -> Tuple[Dict[str, Any], float]:
    t0 = time.time()
    last: Any = None
    while time.time() - t0 < timeout:
        if proc.poll() is not None:
            raise RuntimeError(f"DeskPet exited rc={proc.returncode} while loading {char_id}")
        try:
            tel = get_json(base + "/telemetry", timeout=20.0, retries=2)
            last = tel
            if tel.get("activeCharacterId") == char_id:
                return tel, time.time() - t0
        except Exception as ex:
            last = str(ex)
        time.sleep(0.5)
    raise RuntimeError(f"load did not become active within {timeout}s (last={str(last)[:300]})")


def _read_text_retry(path: Path, min_binder: int, timeout: float = 3.0) -> str:
    deadline = time.time() + timeout
    text = ""
    while True:
        try:
            text = path.read_text(encoding="utf-8", errors="replace")
        except Exception:
            text = ""
        if text.count("[MaterialBinder] profile=") >= min_binder or time.time() >= deadline:
            return text
        time.sleep(0.2)


def apply_pose(api: str, pose: Dict[str, Any], log_ctx: str, logger: Logger) -> Dict[str, Any]:
    clip = pose.get("clip")
    if not clip:
        raise ValueError("pose.clip is required")
    res: Dict[str, Any] = {"play": None, "freeze0": None, "seek": None, "step": None, "expression": None}
    # Determinism: freeze FIRST, then /anim/play (ControlServer: driver.Play + Physics.ResetSpringState())
    # so that ResetSpringState happens while physics is frozen and no variable number of frames can step
    # physics between the reset and our explicit deterministic step count.  (play-before-freeze raced:
    # 0..N frames of live physics ran between the two HTTP calls, shifting hair/skirt/cloth pixels.)
    res["freeze0"] = post_json(api + "/physics/control", {"frozen": True, "steps": 0, "dt": DT}, timeout=60.0)
    res["play"] = post_json(api + "/anim/play", {"clip": clip, "loop": bool(pose.get("loop", True))}, timeout=90.0)
    res["seek"] = post_json(api + "/anim/seek", {"timeSec": float(pose.get("timeSec", 0.0))}, timeout=60.0)
    steps = int(pose.get("steps", 0) or 0)
    if steps > 0:
        res["step"] = post_json(api + "/physics/control", {"frozen": True, "steps": steps, "dt": DT}, timeout=180.0)
    expr = pose.get("expression")
    if expr:
        res["expression"] = post_json(api + "/expression/set", {"preset": expr, "weight": 1.0}, timeout=60.0)
    time.sleep(0.30)
    return res


def execute_shot(api: str, shot: Dict[str, Any], char_id: str, repeat: int, ctx: Dict[str, Any],
                 logger: Logger) -> Dict[str, Any]:
    """Apply camera, capture PNG, collect telemetry + parts + analysis. State (pose/parts) prepared by caller."""
    rec: Dict[str, Any] = {
        "char": char_id, "repeat": repeat, "shot": shot["name"], "kind": shot.get("kind", "static"),
        "closeup": bool(shot.get("closeup")), "camera": dict(shot["camera"]),
        "pose": dict(shot["pose"]), "partsRequested": shot.get("parts"),
        "preCommands": [],
    }
    t0 = time.time()
    cam = shot["camera"]
    # custom preset with distance <= 0 reuses CameraFitter.LastDistance: make sure a non-face fit happened.
    if cam.get("preset") == "custom" and float(cam.get("distance", -1.0) or -1.0) <= 0 and not ctx.get("cam_distance_ready"):
        fit_cmd = {"preset": "front", "yawDeg": 0.0, "pitchDeg": 0.0, "distance": -1.0}
        fit_res = post_json(api + "/camera/set", fit_cmd, timeout=60.0)
        rec["preCommands"].append({"path": "/camera/set", "payload": fit_cmd, "response": fit_res})
        ctx["cam_distance_ready"] = True
        time.sleep(0.15)
    r = post_json(api + "/camera/set", cam, timeout=60.0)
    rec["cameraResponse"] = r
    rec["cam_distance_ready_before"] = bool(ctx.get("cam_distance_ready"))
    if cam.get("preset") != "face":
        ctx["cam_distance_ready"] = True
    time.sleep(0.30)
    nf = int(ctx.get("median_frames") or 1)
    raw_pngs: List[bytes] = []
    for fi in range(nf):
        pg = http_bytes(api + f"/capture.png?width={ctx['width']}&height={ctx['height']}", timeout=120.0, retries=3)
        if not pg.startswith(b"\x89PNG\r\n\x1a\n"):
            raise RuntimeError(f"/capture.png returned non-PNG bytes ({len(pg)}): {pg[:120]!r}")
        raw_pngs.append(pg)
        if fi + 1 < nf:
            time.sleep(float(ctx.get("median_gap_sec") or 0.12))
    png = median_png(raw_pngs) if nf > 1 else raw_pngs[0]
    out_rel = f"shots/{char_id}/r{repeat}__{safe_name(shot['name'])}.png"
    out_path = ctx["run_dir"] / out_rel
    out_path.parent.mkdir(parents=True, exist_ok=True)
    out_path.write_bytes(png)
    rec["file"] = out_rel
    rec["sha256"] = sha256_bytes(png)
    rec["bytes"] = len(png)
    rec["medianFrames"] = nf
    rec["rawFrameSha256"] = [sha256_bytes(x) for x in raw_pngs]
    rec["rawFrameByteEqual"] = all(x == raw_pngs[0] for x in raw_pngs)
    if nf > 1:
        raw_dir = ctx["run_dir"] / "shots" / char_id / "raw"
        raw_dir.mkdir(parents=True, exist_ok=True)
        raw_files = []
        for fi, pg in enumerate(raw_pngs):
            rf = raw_dir / f"r{repeat}__{safe_name(shot['name'])}__f{fi + 1}.png"
            rf.write_bytes(pg)
            raw_files.append(str(rf.relative_to(ctx["run_dir"])).replace("\\", "/"))
        rec["rawFrameFiles"] = raw_files
    rec["analysis"] = analyze_image(out_path)
    rec["width"] = rec["analysis"]["width"]
    rec["height"] = rec["analysis"]["height"]
    ok, reasons = shot_ok_and_reasons(rec["analysis"], bool(shot.get("closeup")))
    rec["ok"] = ok
    rec["reasons"] = reasons
    # telemetry + parts per shot
    try:
        rec["telemetry"] = trim_telemetry(get_json(api + "/telemetry", timeout=30.0))
    except Exception as ex:
        rec["telemetryError"] = f"{type(ex).__name__}: {ex}"
        rec["telemetry"] = {}
    try:
        rec["parts"] = get_json(api + "/parts/list", timeout=30.0)
    except Exception as ex:
        rec["partsError"] = f"{type(ex).__name__}: {ex}"
        rec["parts"] = None
    rec["hashes"] = dict(ctx["shot_hashes"])
    rec["tookSec"] = round(time.time() - t0, 3)
    a = rec["analysis"]
    logger(f"[{ctx['label']}] {char_id} r{repeat} {shot['name']}: sha={rec['sha256'][:12]} {a['width']}x{a['height']} "
           f"corners={a['cornerAlphaMean']} opaque={a['opaqueRatio'] * 100:.1f}% mag={a['magentaSamples']} "
           f"bbox128={a['bboxAlpha128']} ok={ok} {rec['tookSec']:.2f}s" + (f" REASONS={reasons}" if reasons else ""))
    return rec


def capture_character_repeat(char_plan: Dict[str, Any], repeat: int, args: argparse.Namespace,
                             exe: Path, userdata: Path, run_dir: Path, ctx: Dict[str, Any],
                             logger: Logger, char_inputs: Dict[str, Any]) -> Dict[str, Any]:
    char_id = char_plan["char"]
    shots: List[Dict[str, Any]] = char_plan["shots"]
    log_rel = f"logs/{char_id}__r{repeat}.log"
    stdout_rel = f"logs/{char_id}__r{repeat}.stdout.log"
    log_path = run_dir / log_rel
    stdout_path = run_dir / stdout_rel
    log_path.parent.mkdir(parents=True, exist_ok=True)

    rep: Dict[str, Any] = {
        "repeat": repeat, "char": char_id, "key": char_plan.get("key"), "game": char_plan["game"],
        "logPath": log_rel, "stdoutLogPath": stdout_rel, "pid": None, "port": None, "cmd": None,
        "shots": [], "binderLines": [], "binderStable": None, "binderAfterShots": None,
        "timings": {}, "failures": [], "warnings": [],
    }
    shot_hashes = {
        "exeSha256": ctx["exe_sha256"],
        "manifestSha256": char_inputs["manifestSha256"],
        "modelSha256": char_inputs["modelSha256"],
        "texturesDigest": char_inputs["texturesDigest"],
        "animsDigest": char_inputs["animsDigest"],
    }
    proc: Optional[subprocess.Popen] = None
    stdout_fh = None
    t_char = time.time()
    timings: Dict[str, Any] = {}
    try:
        port = int(args.port) if args.port else free_port()
        base = f"http://127.0.0.1:{port}"
        rep["port"] = port
        cmd = [str(exe), "--no-tray", "--control-port", str(port), "--userdata", str(userdata),
               "-logFile", str(log_path.resolve())]
        rep["cmd"] = cmd
        # remove stale own log files (so binder-line parsing cannot see a previous attempt)
        for p in (log_path, stdout_path):
            try:
                p.unlink()
            except FileNotFoundError:
                pass
        stdout_fh = open(stdout_path, "wb")
        timings["launchEpoch"] = time.time()
        proc = subprocess.Popen(cmd, cwd=str(exe.parent), stdout=stdout_fh, stderr=subprocess.STDOUT)
        rep["pid"] = proc.pid
        logger(f"[{ctx['label']}] {char_id} r{repeat}: launch pid={proc.pid} port={port}")
        health = wait_health(base, proc, timeout=180.0)
        rep["health"] = health
        timings["healthSec"] = round(time.time() - timings["launchEpoch"], 2)
        logger(f"[{ctx['label']}] {char_id} r{repeat}: health {timings['healthSec']}s")

        # --- freeze physics BEFORE the first character load: PhysicsFrozen is a persistent manager field;
        # after load the manager calls Current.Animation.SetFrozen(true) (PetCharacterManager.cs:253), so
        # no auto LateUpdate physics step can ever run between load and the explicit pose phase. This removes
        # the pre-freeze Spring/XPBD integration race that otherwise varies hair/cloth pixels between repeats.
        pre_freeze = post_json(base + "/physics/control", {"frozen": True, "steps": 0, "dt": DT}, timeout=60.0)
        rep["preLoadFreeze"] = pre_freeze
        logger(f"[{ctx['label']}] {char_id} r{repeat}: pre-load freeze -> {pre_freeze}")

        # --- warm load (forceReload) + second forceReload for a stable binder state
        loads: List[Dict[str, Any]] = []
        t0 = time.time()
        lr = post_json(base + "/character/load", {"id": char_id, "forceReload": True}, timeout=180.0, retries=1)
        tel_warm, wait_w = wait_active(base, proc, char_id, timeout=240.0)
        sleep_wait = 0.7
        time.sleep(sleep_wait)
        tel_warm = get_json(base + "/telemetry", timeout=30.0)
        loads.append({"attempt": "warm", "response": lr, "activeWaitSec": round(wait_w, 2),
                      "elapsedSec": round(time.time() - t0, 2), "telemetry": trim_telemetry(tel_warm)})
        timings["warmLoadSec"] = round(time.time() - t0, 2)

        t0 = time.time()
        lr2 = post_json(base + "/character/load", {"id": char_id, "forceReload": True}, timeout=180.0, retries=1)
        tel_reload, wait_r = wait_active(base, proc, char_id, timeout=240.0)
        time.sleep(sleep_wait)
        tel_reload = get_json(base + "/telemetry", timeout=30.0)
        loads.append({"attempt": "reload", "response": lr2, "activeWaitSec": round(wait_r, 2),
                      "elapsedSec": round(time.time() - t0, 2), "telemetry": trim_telemetry(tel_reload)})
        timings["reloadSec"] = round(time.time() - t0, 2)
        rep["loads"] = loads
        rep["telemetryWarm"] = trim_telemetry(tel_warm)
        rep["telemetryReload"] = trim_telemetry(tel_reload)

        text = _read_text_retry(log_path, 2, timeout=3.0)
        binders = parse_binder_lines(text)
        rep["binderLinesAtReload"] = binders
        rep["binderStable"] = binders[-1] if binders else None
        b = rep["binderStable"] or {}
        logger(f"[{ctx['label']}] {char_id} r{repeat}: loaded warm={timings['warmLoadSec']}s reload={timings['reloadSec']}s "
               f"binders={len(binders)} stable(profile={b.get('profile')},renderers={b.get('renderers')},bound={b.get('bound')},"
               f"texCompressed={b.get('texCompressed')},texDxtHit={b.get('texDxtHit')},v20={b.get('v20')})")
        if not binders:
            rep["warnings"].append("no [MaterialBinder] profile= line found in -logFile yet")

        # static/default parts list
        try:
            rep["partsInitial"] = get_json(base + "/parts/list", timeout=30.0)
        except Exception as ex:
            rep["partsInitial"] = None
            rep["warnings"].append(f"parts/list initial failed: {type(ex).__name__}: {ex}")

        ctx_shot = dict(ctx)
        ctx_shot.update({"char": char_id, "repeat": repeat, "shot_hashes": shot_hashes,
                         "run_dir": run_dir, "label": ctx["label"]})
        # camera distance state is per-process
        state: Dict[str, Any] = {"poseKey": None, "partsKey": None, "cam_distance_ready": False}
        shot_recs: List[Dict[str, Any]] = []

        for shot in shots:
            # apply pose only when it changes (static cams apply it once -> identical state for all 6 cams)
            pose_key = json.dumps(shot["pose"], sort_keys=True)
            if pose_key != state["poseKey"]:
                t_pose = time.time()
                pose_res = apply_pose(base, shot["pose"], f"{char_id} r{repeat}", logger)
                state["poseKey"] = pose_key
                # Only clear cam_distance_ready if a pose re-application could invalidate LastDistance (it cannot:
                # LastDistance is only changed by camera/set), keep as is.
                shot_recs_pose = {"appliedAt": round(time.time() - t_pose, 3), "responses": pose_res}
                state["lastPoseResponses"] = pose_res
                state["lastPoseSec"] = round(time.time() - t_pose, 3)
            # apply parts requested by this shot
            req_parts = shot.get("parts") or {}
            parts_key = json.dumps(req_parts, sort_keys=True)
            if parts_key != state["partsKey"] and req_parts:
                for group, option in req_parts.items():
                    pr = post_json(base + "/parts/set", {"group": group, "option": option}, timeout=60.0)
                    if not pr.get("ok"):
                        rep["warnings"].append(f"parts/set {group}={option} response={pr}")
                state["partsKey"] = parts_key
                time.sleep(0.20)
            ctx_shot["cam_distance_ready"] = state["cam_distance_ready"]
            rec = execute_shot(base, shot, char_id, repeat, ctx_shot, logger)
            state["cam_distance_ready"] = ctx_shot["cam_distance_ready"]
            rec["poseApplied"] = {"key": pose_key, "responses": state.get("lastPoseResponses"),
                                  "poseApplySec": state.get("lastPoseSec")}
            rec["state"] = {"frozen": True, "steps": int(shot["pose"].get("steps", 0) or 0),
                            "clip": shot["pose"].get("clip"), "timeSec": shot["pose"].get("timeSec"),
                            "expression": shot["pose"].get("expression")}
            shot_recs.append(rec)
            rep["shots"] = shot_recs
            if not rec.get("ok"):
                rep["failures"].append(f"shot {shot['name']}: {rec.get('reasons')}")
        timings["shotsSec"] = round(time.time() - t_char, 2)

        # final telemetry snapshot
        try:
            rep["telemetryFinal"] = trim_telemetry(get_json(base + "/telemetry", timeout=30.0))
        except Exception as ex:
            rep["telemetryFinal"] = None
            rep["warnings"].append(f"final telemetry failed: {type(ex).__name__}: {ex}")
    except Exception as ex:
        rep["error"] = f"{type(ex).__name__}: {ex}"
        rep["traceback"] = traceback.format_exc()
        rep["failures"].append(rep["error"])
        logger(f"[{ctx['label']}] {char_id} r{repeat}: EXCEPTION {rep['error']}")
        try:
            logger(rep["traceback"])
        except Exception:
            pass
    finally:
        if proc is not None and proc.poll() is None:
            try:
                proc.terminate()
                try:
                    proc.wait(timeout=12.0)
                except subprocess.TimeoutExpired:
                    proc.kill()
                    proc.wait(timeout=8.0)
                logger(f"[{ctx['label']}] {char_id} r{repeat}: terminated own pid {proc.pid} rc={proc.returncode}")
            except Exception as ex:
                rep["warnings"].append(f"cleanup: {ex}")
        try:
            if stdout_fh is not None:
                stdout_fh.close()
        except Exception:
            pass
        # allow the OS to settle, then read the log written by -logFile
        time.sleep(0.6)
        try:
            text = log_path.read_text(encoding="utf-8", errors="replace") if log_path.exists() else ""
            binders = parse_binder_lines(text)
            rep["binderLines"] = binders
            rep["binderAfterShots"] = binders[-1] if binders else None
            rep["logScan"] = scan_log(log_path)
        except Exception as ex:
            rep["logScan"] = {"error": f"{type(ex).__name__}: {ex}"}
        rep["timings"] = timings
        rep["totalSec"] = round(time.time() - t_char, 2)
        rep["deskpetPidsAfterProcess"] = list_deskpet_pids()
        if rep.get("logScan", {}).get("severeCount", 0) > 0:
            rep["failures"].append(f"logScan severe={rep['logScan']['severeCount']}")
        rep["binderStable"] = rep.get("binderStable") or (rep.get("binderLines") or [None])[-1]
        # simple repeat-level success flag
        rep["ok"] = (not rep["failures"]) and len(rep.get("shots", [])) == len(shots) and all(s.get("ok") for s in rep.get("shots", []))
        logger(f"[{ctx['label']}] {char_id} r{repeat}: DONE ok={rep['ok']} shots={len(rep.get('shots', []))}/{len(shots)} "
               f"total={rep['totalSec']}s failures={len(rep['failures'])} pidsAfter={rep['deskpetPidsAfterProcess']}")
    return rep


# ---------------------------------------------------------------------------
# main
# ---------------------------------------------------------------------------
def parse_args(argv: Optional[List[str]] = None) -> argparse.Namespace:
    ap = argparse.ArgumentParser(
        description="Engine v20 A/B deterministic capture (run INSIDE temp/.locks/runtime_lock.py)",
        formatter_class=argparse.RawDescriptionHelpFormatter,
        epilog=__doc__,
    )
    ap.add_argument("--exe", default=str(DEFAULT_EXE), help="DeskPet.exe path (v19: temp/v20_ab/v19_build/DeskPet.exe)")
    ap.add_argument("--userdata", default=str(DEFAULT_USERDATA),
                    help="UserData dir (absolute recommended; v19: temp/v20_ab/v19_userdata)")
    ap.add_argument("--label", default="run", help="run label -> <out-dir>/<label>/")
    ap.add_argument("--out-dir", default=str(DEFAULT_OUT_ROOT), help="base output directory (default temp/v20_ab/runs)")
    ap.add_argument("--only", default="all",
                    help="comma list of matrix keys (G1..E3, Z4..Z11), character ids, or 'all'")
    ap.add_argument("--shots", default="", help="optional comma list of shot names to keep (e.g. full,face)")
    ap.add_argument("--repeats", type=int, default=1, help="number of complete passes in this invocation (default 1)")
    ap.add_argument("--with-gold-extras", action="store_true",
                    help="GFL2 only: append 3 actions x 3 times + 6 expressions (gold flow) after the 6 static cams")
    ap.add_argument("--shot-json", default="", help="single custom shot JSON (char,name,camera,pose?,parts?,closeup?)")
    ap.add_argument("--shots-file", default="", help="JSON file: {shots:[...]} or [...] of custom shot specs")
    ap.add_argument("--port", type=int, default=0, help="fixed control port (default: free port per process)")
    ap.add_argument("--median-frames", type=int, default=1, choices=[1, 3],
                    help="temporal median: capture N frames per shot and take the per-pixel median (1 or 3)")
    ap.add_argument("--median-gap-sec", type=float, default=0.12, help="sleep between median frames (default 0.12s)")
    ap.add_argument("--settle-steps", type=int, default=SETTLE_STEPS,
                    help="deterministic physics steps after seek (default 18); use 0 for reset-only pose")
    ap.add_argument("--width", type=int, default=W)
    ap.add_argument("--height", type=int, default=H)
    ap.add_argument("--expected-config-sha", default=BASELINE_CONFIG_SHA,
                    help="expected config.json sha256 before/after (default a5755917...9f6ea)")
    ap.add_argument("--allow-unlocked", action="store_true", help="do not require runtime.lock (NOT for real runs)")
    ap.add_argument("--allow-existing-deskpet", action="store_true", help="do not abort if DeskPet.exe is already running")
    ap.add_argument("--force", action="store_true", help="reuse an existing <out-dir>/<label> directory")
    ap.add_argument("--overlay-no-blink", action="store_true",
                    help="capture-only manifest overlay: set expression.blinkShapes=[] for selected chars; original "
                         "manifests are backed up under <run>/overlay_original_manifests/ and restored byte-exact at exit; "
                         "capture manifest SHA is recorded per char")
    ap.add_argument("--dry-run", action="store_true", help="print the plan and exit without launching anything")
    return ap.parse_args(argv)


def main(argv: Optional[List[str]] = None) -> int:
    global SETTLE_STEPS
    args = parse_args(argv)
    SETTLE_STEPS = int(args.settle_steps)
    exe = Path(args.exe).resolve()
    userdata = Path(args.userdata).resolve()
    out_root = Path(args.out_dir).resolve()
    if not re.match(r"^[A-Za-z0-9._-]+$", args.label or ""):
        print(f"ERROR: --label must be a simple name, got {args.label!r}", file=sys.stderr)
        return 2
    run_dir = out_root / args.label
    report_path = run_dir / "report.json"
    if args.repeats < 1:
        print("ERROR: --repeats must be >= 1", file=sys.stderr)
        return 2
    if not args.dry_run:
        if not exe.exists():
            print(f"ERROR: exe not found: {exe}", file=sys.stderr)
            return 2
        if not (userdata / "Characters").is_dir():
            print(f"ERROR: userdata Characters dir not found: {userdata}", file=sys.stderr)
            return 2
        if report_path.exists() and not args.force:
            print(f"ERROR: {report_path} already exists; pass --force or use a new --label", file=sys.stderr)
            return 2
        # runtime lock gate
        lk = lock_state()
        if not (lk["exists"] and lk["ownerAlive"] and (lk["ownerIsAncestor"] or lk["envHeld"])):
            print("ERROR: runtime.lock is not held by this process's wrapper. Run via:\n"
                  "  C:/Python314/python.exe temp/.locks/runtime_lock.py --lane v20 --timeout 3600 --wait-idle 900 -- "
                  "C:/Python314/python.exe Tools/qa-gate/v20_ab_capture.py ...\n"
                  f"lock state: {json.dumps(lk, ensure_ascii=False)}", file=sys.stderr)
            if not args.allow_unlocked:
                return 3
        pids_before = list_deskpet_pids()
        if pids_before and not args.allow_existing_deskpet:
            print(f"ERROR: DeskPet.exe already running before capture: {pids_before} (wrapper should wait for idle)",
                  file=sys.stderr)
            return 4
    else:
        lk = lock_state()
        pids_before = list_deskpet_pids()

    run_dir.mkdir(parents=True, exist_ok=True)
    (run_dir / "shots").mkdir(parents=True, exist_ok=True)
    (run_dir / "logs").mkdir(parents=True, exist_ok=True)
    logger = Logger(run_dir / "run.log")

    cfg_path = userdata / "config.json"
    cfg_before = cfg_path.read_bytes() if cfg_path.exists() else b""
    cfg_sha_before = sha256_bytes(cfg_before) if cfg_path.exists() else None
    report: Dict[str, Any] = {
        "schema": SCHEMA,
        "label": args.label,
        "createdAt": now_iso(),
        "protocol": {
            "name": "DESIGN-ENGINE-V20 §7.1/§7.2 static A/B capture",
            "width": args.width, "height": args.height,
            "processPerCharacterRepeat": True, "serial": True,
            "forceReloadWarmThenReload": True,
            "temporalMedianFrames": int(args.median_frames), "medianGapSec": float(args.median_gap_sec),
            "pose": {"order": "freeze0 -> play(defaultIdle,ResetSpringState while frozen) -> seek -> steps -> expression", "playDefaultIdle": True, "freezePhysics": True, "seekByGame": DEFAULT_SEEK,
                     "settleStepsStatic": SETTLE_STEPS, "gfl2ActionSteps": 18, "preLoadFreeze": True, "dt": round(DT, 6),
                     "neutralExpressionWhenPreset": True},
            "cameraTables": {k: [{"name": n, **c} for n, c in v] for k, v in CAMERA_TABLES.items()},
            "cameraOverrides": CAMERA_OVERRIDES,
            "dwm": {"captureChannel": "ControlServer /capture.png (RtCaptureService in-process readback)",
                    "desktopScreenshot": False, "desktopInput": False, "windowManipulation": False},
            "configExpectedSha256": args.expected_config_sha,
        },
        "invocation": {"argv": sys.argv, "exe": str(exe), "userdata": str(userdata),
                       "outDir": str(out_root), "only": args.only, "shots": args.shots,
                       "repeats": args.repeats, "withGoldExtras": bool(args.with_gold_extras)},
        "runtime": {"lock": lk, "deskpetPidsBefore": pids_before, "cwd": os.getcwd(),
                    "python": sys.version, "pid": os.getpid(), "startedAt": now_iso()},
        "config": {"path": str(cfg_path), "expectedSha256": args.expected_config_sha,
                   "sha256Before": cfg_sha_before, "bytesBefore": len(cfg_before),
                   "baselineMatchedBefore": (cfg_sha_before or "").lower() == args.expected_config_sha.lower(),
                   "backupPath": "config_before.json.bak", "restored": False,
                   "sha256AfterRun": None, "sha256Final": None, "baselineMatchedAfter": None},
        "inputs": {"build": None, "characters": {}},
        "characters": {},
        "failures": [], "warnings": [],
        "summary": {}, "artifacts": {"runDir": str(run_dir), "report": str(report_path),
                                     "runLog": str(run_dir / "run.log"), "shotsDir": str(run_dir / "shots"),
                                     "logsDir": str(run_dir / "logs")},
    }
    if cfg_before:
        (run_dir / "config_before.json.bak").write_bytes(cfg_before)
    if not report["config"]["baselineMatchedBefore"]:
        report["warnings"].append(
            f"config.json sha256 before={cfg_sha_before} != expected {args.expected_config_sha}")

    overall_t0 = time.time()
    exit_code = 1
    try:
        try:
            plan = build_plan(args, userdata, logger)
        except SystemExit as ex:
            report["failures"].append(f"plan: {ex}")
            logger(f"[fatal] plan: {ex}")
            return 1
        report["plan"] = [{"char": p["char"], "key": p.get("key"), "game": p["game"],
                           "profile": p["profile"], "shots": [s["name"] for s in p["shots"]]} for p in plan]
        report["expectedShots"] = sum(len(p["shots"]) for p in plan) * args.repeats
        if args.dry_run:
            logger("[dry-run] no process launched")
            return 0

        # ---- optional capture-only blink overlay (both A and B must use the same overlay)
        overlay_restore: Dict[str, bytes] = {}
        if args.overlay_no_blink:
            odir = run_dir / "overlay_original_manifests"
            odir.mkdir(parents=True, exist_ok=True)
            entries: Dict[str, Any] = {}
            for p in plan:
                cid = p["char"]
                mp = userdata / "Characters" / cid / "pet.manifest.json"
                orig = mp.read_bytes()
                sha_b = sha256_bytes(orig)
                (odir / f"{cid}.pet.manifest.json").write_bytes(orig)
                overlay_restore[cid] = orig
                try:
                    man = json.loads(orig.decode("utf-8-sig"))
                except Exception:
                    man = None
                changed = False
                before_blink = None
                if isinstance(man, dict) and isinstance(man.get("expression"), dict) and "blinkShapes" in man["expression"]:
                    before_blink = man["expression"].get("blinkShapes")
                    if before_blink != []:
                        man["expression"]["blinkShapes"] = []
                        mp.write_text(json.dumps(man, ensure_ascii=False, indent=2) + "\n", encoding="utf-8")
                        changed = True
                entries[cid] = {"path": str(mp), "sha256Before": sha_b, "sha256After": sha256_file(mp),
                                "changed": changed, "blinkShapesBefore": before_blink, "blinkShapesAfter": []}
            report["overlay"] = {"noBlink": True, "entries": entries}
            report["inputs"]["overlayManifestSha256ByChar"] = {c: e["sha256After"] for c, e in entries.items()}
            logger(f"[{args.label}] overlay-no-blink applied to {sum(1 for e in entries.values() if e['changed'])} manifest(s); "
                   f"originals backed up in {odir}")

        report["inputs"]["build"] = collect_build_info(exe)
        report["inputs"]["build"]["exe"]["path"] = str(exe)
        exe_sha = report["inputs"]["build"]["exe"]["sha256"]
        logger(f"[{args.label}] exe={exe} sha256={exe_sha} userdata={userdata} configSha={cfg_sha_before} "
               f"configMatch={report['config']['baselineMatchedBefore']}")
        ctx = {"label": args.label, "dir": str(run_dir), "exe_sha256": exe_sha, "width": args.width,
               "height": args.height, "median_frames": int(args.median_frames),
               "median_gap_sec": float(args.median_gap_sec)}

        total_shots = 0
        total_ok_shots = 0
        for char_plan in plan:
            char_id = char_plan["char"]
            try:
                ci = collect_char_inputs(userdata, char_id)
                report["inputs"]["characters"][char_id] = ci
            except Exception as ex:
                report["failures"].append(f"input hashing {char_id}: {type(ex).__name__}: {ex}")
                logger(f"[fatal] input hashing {char_id}: {ex}")
                continue
            crec = report["characters"].setdefault(char_id, {"key": char_plan.get("key"), "game": char_plan["game"],
                                                             "profile": char_plan["profile"], "inputs": ci,
                                                             "repeats": []})
            for repeat in range(1, int(args.repeats) + 1):
                rep = capture_character_repeat(char_plan, repeat, args, exe, userdata, run_dir, ctx, logger, ci)
                crec["repeats"].append(rep)
                for s in rep.get("shots", []):
                    total_shots += 1
                    total_ok_shots += 1 if s.get("ok") else 0
                report["summary"] = {"shotsSoFar": total_shots, "okShotsSoFar": total_ok_shots,
                                     "elapsedSec": round(time.time() - overall_t0, 1)}
                write_json_atomic(report_path, report)
                if rep.get("failures"):
                    report["failures"].append(f"{char_id} r{repeat}: " + "; ".join(str(x) for x in rep["failures"][:3]))
                time.sleep(0.4)
                ctx["cam_distance_ready"] = False

        report["summary"] = {
            "elapsedSec": round(time.time() - overall_t0, 1),
            "charsRequested": len(plan), "charsCaptured": len(report["characters"]),
            "passes": args.repeats,
            "shotsCaptured": total_shots, "shotsOk": total_ok_shots,
            "expectedShots": sum(len(p["shots"]) for p in plan) * args.repeats,
            "failedChars": [c for c, v in report["characters"].items()
                            if any(not r.get("ok") for r in v.get("repeats", []))],
        }
    finally:
        # restore capture-only manifest overlay byte-exact (always, even on partial failure)
        if report.get("overlay", {}).get("noBlink"):
            restored_overlay = 0
            for cid, e in (report["overlay"].get("entries") or {}).items():
                if not e.get("changed"):
                    continue
                try:
                    mp = Path(e["path"])
                    orig = (run_dir / "overlay_original_manifests" / f"{cid}.pet.manifest.json").read_bytes()
                    mp.write_bytes(orig)
                    e["restored"] = (sha256_file(mp) == e["sha256Before"])
                    restored_overlay += 1
                except Exception as ex:
                    e["restoreError"] = f"{type(ex).__name__}: {ex}"
                    report.setdefault("failures", []).append(f"overlay restore {cid}: {ex}")
            try:
                report["overlay"]["restoredCount"] = restored_overlay
                report["overlay"]["allRestored"] = all(e.get("restored", True) for e in report["overlay"]["entries"].values())
                logger(f"[{args.label}] overlay-no-blink restored {restored_overlay} manifest(s) byte-exact; allRestored="
                       f"{report['overlay']['allRestored']}")
            except Exception:
                pass
        # restore config byte-exact if the runtime touched it (only the given --userdata)
        try:
            sha_after = sha256_bytes(cfg_path.read_bytes()) if cfg_path.exists() else None
            report["config"]["sha256AfterRun"] = sha_after
            restored = False
            if sha_after != cfg_sha_before:
                cfg_path.write_bytes(cfg_before)
                restored = True
            final_bytes = cfg_path.read_bytes() if cfg_path.exists() else b""
            sha_final = sha256_bytes(final_bytes) if cfg_path.exists() else None
            report["config"].update({
                "restored": restored, "sha256Final": sha_final,
                "baselineMatchedAfter": (sha_final or "").lower() == args.expected_config_sha.lower(),
                "byteEqualBefore": final_bytes == cfg_before,
            })
            if sha_final != cfg_sha_before:
                report["failures"].append(f"config restore failed: final sha {sha_final} != before {cfg_sha_before}")
            if restored:
                logger(f"[{args.label}] config.json was touched by runtime; restored byte-exact (sha={sha_final})")
        except Exception as ex:
            report.setdefault("warnings", []).append(f"config restore error: {type(ex).__name__}: {ex}")
        report["runtime"]["deskpetPidsAfter"] = list_deskpet_pids()
        report["runtime"]["finishedAt"] = now_iso()
        report["runtime"]["lockAtEnd"] = lock_state()
        try:
            report["artifacts"]["configBackupSha256"] = sha256_file(run_dir / "config_before.json.bak") \
                if (run_dir / "config_before.json.bak").exists() else None
        except Exception:
            pass
        if not args.dry_run:
            s = report.get("summary", {})
            report["ok"] = bool(
                report.get("characters") and not report.get("failures")
                and s.get("shotsCaptured") == s.get("expectedShots")
                and s.get("shotsOk") == s.get("expectedShots")
                and not report["runtime"].get("deskpetPidsAfter")
                and report["config"].get("byteEqualBefore")
            )
            report["status"] = "PASS" if report.get("ok") else "FAIL"
            report["summary"]["ok"] = report["ok"]
            report["summary"]["failures"] = len(report.get("failures", []))
            report["summary"]["warnings"] = len(report.get("warnings", []))
            report["summary"]["configSha256Final"] = report["config"].get("sha256Final")
            report["summary"]["deskpetPidsAfter"] = report["runtime"].get("deskpetPidsAfter")
            write_json_atomic(report_path, report)
            exit_code = 0 if report.get("ok") else 1
            logger(f"[{args.label}] {report['status']} ok={report.get('ok')} shots={s.get('shotsOk')}/{s.get('expectedShots')} "
                   f"elapsed={s.get('elapsedSec')}s configSha={report['config'].get('sha256Final')} "
                   f"configRestored={report['config'].get('restored')} pidsAfter={report['runtime'].get('deskpetPidsAfter')} "
                   f"failures={len(report.get('failures', []))} -> {report_path}")
        logger.close()
    return exit_code


if __name__ == "__main__":
    sys.exit(main())
