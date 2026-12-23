#!/usr/bin/env python3
# -*- coding: utf-8 -*-
"""Engine v20 static audit gate (read-only, repeatable).

Checks the v20 design contract (docs/DESIGN-ENGINE-V20.md, sha256 7cc7dae6...7f746)
plus the user's three approved micro-adjustments:
  1. _RegionMap must be FilterMode.Point (MaterialBinder), _ShadowLutTex stays Bilinear.
  2. _FaceSdfMode enum includes ApproxFlippedX=2 (mode 2 flips sdfUV.x inside the mode-1 path;
     legacy mode 0 is untouched).
  3. UV fields: _RegionMap + FaceSDF use IN.uv0 (raw uv), _BumpMap uses IN.uv (tiled uv).

It DOES NOT modify any data or source. It reads UserData/Characters, the shader/C# sources,
the git baseline commit, temp/v20_ab/v19_baseline_hashes.json and the frozen v19 snapshot,
and writes only temp/v20_ab/static_audit_report.json.

Exit code: 0 = every hard check passed; 1 = at least one hard check failed; 2 = audit could not run.
Advisories (transient runtime lock / DeskPet.exe process) are reported but do NOT fail the gate.
"""
from __future__ import annotations

import argparse
import datetime
import hashlib
import json
import math
import os
import re
import struct
import subprocess
import sys
import time
from collections import Counter
from pathlib import Path

HERE = Path(__file__).resolve().parent
DEFAULT_ROOT = HERE.parents[1]

BASELINE_COMMIT = "901f0581a2e2985c53a29d20d8bbca1158321353"
EXPECTED_DESIGN_SHA256 = "7cc7dae64ac545bb148cc5f2b9f7c9eea81f9c42bfea42222ea9238e7627f746"
EXPECTED_CONFIG_SHA256 = "a5755917c1201e2868e791177ffb1775af2badb80ab915ee4d5598453a19f6ea"
EXPECTED_RAW_GAME_COUNTS = {"gfl2": 155, "endfield": 9, "wuwa": 11, "zzz": 11, "fixture": 1, "snowbreak": 1}
EXPECTED_LANE_COUNTS = {"gfl2": 155, "endfield": 9, "wuwa": 11, "zzz": 11, "fixture": 2}
LANES = ("gfl2", "endfield", "wuwa", "zzz", "fixture")

BASE_JSON_REL = "temp/v20_ab/v19_baseline_hashes.json"
V19_SNAPSHOT_REL = "temp/v20_ab/v19_userdata"
DEFAULT_OUT_REL = "temp/v20_ab/static_audit_report.json"
SHADER_REL = "UnityProject/Assets/Shaders/AnimeToon_Unity.shader"
BINDER_REL = "UnityProject/Assets/_PetCore/Rendering/MaterialBinder.cs"
CAMERA_REL = "UnityProject/Assets/_PetCore/Rendering/CameraFitter.cs"
MANAGER_REL = "UnityProject/Assets/_PetCore/Loaders/PetCharacterManager.cs"
SCHEMA_REL = "Tools/asset-compiler/schema/pet_manifest.schema.json"
DESIGN_REL = "docs/DESIGN-ENGINE-V20.md"
GLASS_MAT = "MI_R2T1ZhezhiMd10011Glass"

PROTECTED_RELS = [
    "Tools/asset-compiler/schema/pet_manifest.schema.json",
    "UnityProject/Assets/_PetCore/Loaders/PetManifest.cs",
    "UnityProject/Assets/Editor/BuildPipeline.cs",
    "UnityProject/Assets/Editor/Phase0Validator.cs",
    "UnityProject/Assets/Shaders/AnimeToon_UE.shader",
]
ALLOWED_TRACKED_RES = [
    r"^UnityProject/Assets/Shaders/AnimeToon_Unity\.shader$",
    r"^UnityProject/Assets/_PetCore/Rendering/MaterialBinder\.cs$",
    r"^UnityProject/Assets/_PetCore/Rendering/CameraFitter\.cs$",
    r"^UnityProject/Assets/_PetCore/Loaders/PetCharacterManager\.cs$",
    r"^UserData/Characters/wuwa_1105/pet\.manifest\.json$",
    r"^UserData/Characters/zzz_[^/]+/pet\.manifest\.json$",
    r"^UserData/Characters/endfield_[^/]+/pet\.manifest\.json$",
    r"^Tools/asset-compiler/(zzz|endfield)/.*$",
    r"^Tools/qa-gate/.*$",
]

# 25 new properties: 13 half scalars + 10 half4 colors + 2 textures (textures never in CBUFFER).
SCALAR_NEW = [
    "_ForceOpaqueAlpha", "_RampMode", "_RampV", "_RegionSmoothness",
    "_RegionSmoothness1", "_RegionSmoothness2", "_RegionSmoothness3", "_RegionSmoothness4",
    "_RegionBias", "_ShadowLutSize", "_ShadowLutFlipV", "_ShadowLutStrength", "_FaceSdfMode",
]
COLOR_NEW = [
    "_ShadowColor0", "_ShadowColor1", "_ShadowColor2", "_ShadowColor3", "_ShadowColor4",
    "_ShallowColor0", "_ShallowColor1", "_ShallowColor2", "_ShallowColor3", "_ShallowColor4",
]
TEXTURE_NEW = ["_RegionMap", "_ShadowLutTex"]
NEW_PROPERTY_NAMES = SCALAR_NEW + COLOR_NEW + TEXTURE_NEW
NEW_ALL = set(NEW_PROPERTY_NAMES)

# (name, attr-inside-brackets (no spaces), type, default) - all whitespace-stripped when compared.
PROPERTY_SPECS = [
    ("_ForceOpaqueAlpha", "Enum(Off,0,On,1)", "Float", "0"),
    ("_RampMode", "Enum(Legacy,0,WuWa5Row,1,ZZZ5Region,2)", "Float", "0"),
    ("_RampV", "", "Range(0,1)", "0.1"),
    ("_RegionMap", "", "2D", '"black"{}'),
    ("_RegionSmoothness", "", "Range(0.001,0.25)", "0.05"),
    ("_RegionSmoothness1", "", "Range(0.001,0.25)", "0.05"),
    ("_RegionSmoothness2", "", "Range(0.001,0.25)", "0.05"),
    ("_RegionSmoothness3", "", "Range(0.001,0.25)", "0.05"),
    ("_RegionSmoothness4", "", "Range(0.001,0.25)", "0.05"),
    ("_RegionBias", "", "Range(0,1)", "0"),
    ("_ShadowColor0", "", "Color", "(1,1,1,1)"),
    ("_ShadowColor1", "", "Color", "(1,1,1,1)"),
    ("_ShadowColor2", "", "Color", "(1,1,1,1)"),
    ("_ShadowColor3", "", "Color", "(1,1,1,1)"),
    ("_ShadowColor4", "", "Color", "(1,1,1,1)"),
    ("_ShallowColor0", "", "Color", "(1,1,1,1)"),
    ("_ShallowColor1", "", "Color", "(1,1,1,1)"),
    ("_ShallowColor2", "", "Color", "(1,1,1,1)"),
    ("_ShallowColor3", "", "Color", "(1,1,1,1)"),
    ("_ShallowColor4", "", "Color", "(1,1,1,1)"),
    ("_ShadowLutTex", "", "2D", '"white"{}'),
    ("_ShadowLutSize", "", "Float", "32"),
    ("_ShadowLutFlipV", "Enum(Q11p,0,Flipped,1)", "Float", "0"),
    ("_ShadowLutStrength", "", "Range(0,1)", "0"),
    ("_FaceSdfMode", "Enum(Legacy,0,Approx,1,ApproxFlippedX,2)", "Float", "0"),
]
CBUF_EXPECTED = {n: "half" for n in SCALAR_NEW}
CBUF_EXPECTED.update({n: "half4" for n in COLOR_NEW})

RX_BODY = re.compile(r"^MAT_[A-Za-z0-9]+_Body_\d+$")
RX_WEAPON = re.compile(r"^MAT_[A-Za-z0-9]+_Weapon(_\d+)?$")
HEAD_ALIASES = ["Head_M", "Head", "Bip001 Head", "Bip001Head", "Bip001_Head", "J_Bip_C_Head"]
GLASSES_EXPECTED = {
    "id": "glasses",
    "label": "墨镜",
    "defaultOption": "on",
    "options": [
        {"id": "on", "label": "显示（原设）", "meshPatterns": ["^Astra_Sunglasses$"]},
        {"id": "off", "label": "隐藏", "meshPatterns": []},
    ],
}


# --------------------------------------------------------------------------- #
# generic helpers
# --------------------------------------------------------------------------- #
def now_iso() -> str:
    return datetime.datetime.now().astimezone().isoformat(timespec="seconds")

def _jsonschema_version():
    try:
        import importlib.metadata
        return importlib.metadata.version("jsonschema")
    except Exception:
        return None

def compact(s: str) -> str:
    return re.sub(r"\s+", "", s)

def squash(s: str) -> str:
    return re.sub(r"\s+", " ", s).strip()

def sha256_file(path) -> str:
    h = hashlib.sha256()
    with open(path, "rb") as fh:
        for chunk in iter(lambda: fh.read(1 << 20), b""):
            h.update(chunk)
    return h.hexdigest()

def load_json_file(path):
    return json.loads(Path(path).read_text(encoding="utf-8-sig"))

def read_text(path) -> str:
    return Path(path).read_text(encoding="utf-8-sig")

def brief(value, limit: int = 160) -> str:
    try:
        s = json.dumps(value, ensure_ascii=False)
    except Exception:
        s = repr(value)
    return s if len(s) <= limit else s[: limit - 3] + "..."

def git(root: Path, *args):
    proc = subprocess.run(["git", "-c", "core.quotepath=false", *args], cwd=str(root),
                          stdout=subprocess.PIPE, stderr=subprocess.PIPE)
    return proc.returncode, proc.stdout.decode("utf-8", "replace"), proc.stderr.decode("utf-8", "replace")

def is_number(v) -> bool:
    return isinstance(v, (int, float)) and not isinstance(v, bool) and math.isfinite(float(v))

def close(a, b, tol: float = 1e-5) -> bool:
    return is_number(a) and is_number(b) and abs(float(a) - float(b)) <= tol

def read_glb_json(path):
    with open(path, "rb") as fh:
        header = fh.read(12)
        if len(header) < 12:
            raise ValueError("short GLB header")
        magic, version, total = struct.unpack("<4sII", header)
        if magic != b"glTF":
            raise ValueError("not a GLB (bad magic)")
        while fh.tell() < total:
            ch = fh.read(8)
            if len(ch) < 8:
                break
            clen, ctype = struct.unpack("<I4s", ch)
            data = fh.read(clen)
            if ctype == b"JSON":
                return json.loads(data.decode("utf-8").rstrip("\x00 "))
    raise ValueError("GLB has no JSON chunk")

def strip_comments(s: str) -> str:
    s = re.sub(r"/\*.*?\*/", "", s, flags=re.S)
    return re.sub(r"//[^\n]*", "", s)

def extract_brace_block(s: str, marker: str):
    i = s.index(marker)
    j = s.index("{", i)
    depth = 0
    k = j
    while k < len(s):
        c = s[k]
        if c == "{":
            depth += 1
        elif c == "}":
            depth -= 1
            if depth == 0:
                return s[j + 1:k], j, k
        k += 1
    raise ValueError("unclosed block after marker " + marker)

def parse_properties(text: str):
    body, _, _ = extract_brace_block(strip_comments(text), "Properties")
    out = []
    rx = re.compile(r'^(?:\[([^\]]*)\]\s*)?(_\w+)\s*\((.*)\)\s*=\s*(.*)$')
    for raw in body.splitlines():
        ln = raw.strip()
        if not ln:
            continue
        m = rx.match(ln)
        if not m:
            raise ValueError("unparsed Properties line: " + ln[:120])
        attr = (m.group(1) or "").strip()
        name = m.group(2)
        inside = m.group(3).strip()
        default = m.group(4).strip()
        q = re.match(r'^"([^"]*)"\s*,\s*(.*)$', inside)
        if not q:
            raise ValueError("unparsed property type for " + name + ": " + inside[:120])
        out.append({"name": name, "attr": attr, "label": q.group(1),
                    "type": q.group(2).strip(), "default": default, "raw": " ".join(ln.split())})
    return out

def parse_cbuffer(text: str):
    s = strip_comments(text)
    m = re.search(r"CBUFFER_START\(UnityPerMaterial\)(.*?)CBUFFER_END", s, re.S)
    if not m:
        raise ValueError("CBUFFER_START(UnityPerMaterial) block not found")
    out = []
    for stmt in m.group(1).split(";"):
        st = " ".join(stmt.split())
        if not st:
            continue
        mm = re.match(r"^(half4|half|float4|float3|float2|float|uint)\s+(.+)$", st)
        if not mm:
            raise ValueError("unparsed CBUFFER statement: " + st[:120])
        typ = mm.group(1)
        for nm in mm.group(2).split(","):
            nm = nm.strip()
            if nm:
                out.append({"type": typ, "name": nm})
    return out

def parse_pragmas(text: str):
    out = []
    for raw in strip_comments(text).splitlines():
        s = " ".join(raw.strip().split())
        if s.startswith("#pragma"):
            out.append(s)
    return out

def keyword_pragmas(pragmas):
    return [p for p in pragmas if re.match(r"#pragma\s+(multi_compile|shader_feature)", p)]

def parse_st_names(text: str):
    return sorted(set(re.findall(r"\b_[A-Za-z0-9]+_ST\b", text)))

def json_diff(a, b, path: str = ""):
    out = []
    if isinstance(a, dict) and isinstance(b, dict):
        for k in sorted(set(a.keys()) | set(b.keys())):
            p = (path + "/" + str(k)) if path else str(k)
            if k not in a:
                out.append({"path": p, "op": "add", "before": None, "after": brief(b[k])})
            elif k not in b:
                out.append({"path": p, "op": "remove", "before": brief(a[k]), "after": None})
            else:
                out.extend(json_diff(a[k], b[k], p))
    elif isinstance(a, list) and isinstance(b, list):
        for i in range(max(len(a), len(b))):
            p = (path + "/" + str(i)) if path else str(i)
            if i >= len(a):
                out.append({"path": p, "op": "add", "before": None, "after": brief(b[i])})
            elif i >= len(b):
                out.append({"path": p, "op": "remove", "before": brief(a[i]), "after": None})
            else:
                out.extend(json_diff(a[i], b[i], p))
    else:
        if a != b:
            out.append({"path": path, "op": "replace", "before": brief(a), "after": brief(b)})
    return out

def collect_new_keys(obj, path: str, out: list):
    if isinstance(obj, dict):
        for k, v in obj.items():
            p = (path + "/" + str(k)) if path else str(k)
            if k in NEW_ALL:
                out.append({"path": p, "key": k, "value": v})
            collect_new_keys(v, p, out)
    elif isinstance(obj, list):
        for i, v in enumerate(obj):
            collect_new_keys(v, (path + "/" + str(i)) if path else str(i), out)

def png_ihdr(path):
    with open(path, "rb") as fh:
        head = fh.read(33)
    if head[:8] != b"\x89PNG\r\n\x1a\n":
        raise ValueError("not a PNG (bad signature)")
    ln, typ = struct.unpack(">I4s", head[8:16])
    if typ != b"IHDR" or ln != 13:
        raise ValueError("first PNG chunk is not IHDR")
    w, h, bit_depth, color_type, comp, filt, inter = struct.unpack(">IIBBBBB", head[16:29])
    return {"width": w, "height": h, "bitDepth": bit_depth, "colorType": color_type,
            "compression": comp, "filter": filt, "interlace": inter}

def png_chunk_types(path):
    data = Path(path).read_bytes()
    if data[:8] != b"\x89PNG\r\n\x1a\n":
        raise ValueError("not a PNG (bad signature)")
    pos = 8
    types = []
    while pos + 8 <= len(data):
        ln, typ = struct.unpack(">I4s", data[pos:pos + 8])
        types.append(typ.decode("ascii", "replace"))
        pos += 12 + ln
        if typ == b"IEND":
            break
    return types

class Audit:
    def __init__(self, max_fail_lines: int = 25):
        self.checks = []
        self.advisories = []
        self.notes = []
        self.max_fail_lines = max_fail_lines

    def add(self, cid, group, title, ok, detail="", failures=None, data=None, advisory=False, skipped=False):
        rec = {"id": cid, "group": group, "title": title, "ok": bool(ok) if not skipped else None}
        if skipped:
            rec["skipped"] = True
        if detail:
            rec["detail"] = detail
        failures = [str(x) for x in (failures or [])]
        if failures:
            rec["failureCount"] = len(failures)
            rec["failures"] = failures[:120]
        if data is not None:
            rec["data"] = data
        if advisory:
            self.advisories.append(rec)
        else:
            self.checks.append(rec)
        if skipped:
            tag = "SKIP"
        elif ok:
            tag = "PASS"
        else:
            tag = "WARN" if advisory else "FAIL"
        line = "[" + tag + "] " + cid + "  " + title
        if detail:
            line += " | " + str(detail)
        print(line)
        if not ok and not skipped and failures:
            for item in failures[: self.max_fail_lines]:
                print("         - " + item[:320])
            if len(failures) > self.max_fail_lines:
                print("         ... " + str(len(failures) - self.max_fail_lines) + " more (see JSON report)")
        return bool(ok)

    def note(self, text=""):
        print(text)
        self.notes.append(text)

# ============================== END PART 1 ==============================


# --------------------------------------------------------------------------- #
# main
# --------------------------------------------------------------------------- #
def main(argv=None):
    ap = argparse.ArgumentParser(description="Engine v20 static audit gate (read-only)")
    ap.add_argument("--repo-root", default=None, help="DeskPetUnity repo root (default: two levels above this script)")
    ap.add_argument("--json-out", default=None, help="report path (default: temp/v20_ab/static_audit_report.json)")
    ap.add_argument("--max-fail-lines", type=int, default=25, help="max failure lines printed per check")
    ap.add_argument("--skip-region-pixels", action="store_true", help="skip the 35 region-map pixel-equality check (format/dims still checked)")
    args = ap.parse_args(argv)

    root = Path(args.repo_root).resolve() if args.repo_root else DEFAULT_ROOT
    out_path = Path(args.json_out) if args.json_out else (root / DEFAULT_OUT_REL)
    if not out_path.is_absolute():
        out_path = (root / out_path).resolve()
    t0 = time.time()
    audit = Audit(max_fail_lines=args.max_fail_lines)
    extra = {}

    def check(cid, group, title, failures, detail_ok="", data=None, extra_ok=True):
        failures = list(failures or [])
        ok = bool(extra_ok) and not failures
        audit.add(cid, group, title, ok,
                  detail=(detail_ok if ok else "FAIL: " + str(len(failures)) + " issue(s)"),
                  failures=failures, data=data)
        return ok

    def build_report():
        hard_fail = [c for c in audit.checks if c.get("ok") is False]
        hard_skip = [c for c in audit.checks if c.get("skipped")]
        hard_pass = [c for c in audit.checks if c.get("ok") is True]
        advis_fail = [c for c in audit.advisories if c.get("ok") is False]
        return {
            "schemaVersion": "v20-static-audit/1",
            "generatedAt": now_iso(),
            "elapsedSec": round(time.time() - t0, 2),
            "repoRoot": str(root),
            "ok": len(hard_fail) == 0,
            "summary": {
                "hardChecks": len(audit.checks),
                "passed": len(hard_pass),
                "failed": len(hard_fail),
                "skipped": len(hard_skip),
                "advisoryChecks": len(audit.advisories),
                "advisoryFailures": len(advis_fail),
                "failedIds": [c["id"] for c in hard_fail],
                "advisoryFailedIds": [c["id"] for c in advis_fail],
            },
            "baseline": {
                "file": BASE_JSON_REL,
                "commit": BASELINE_COMMIT,
                "designDoc": DESIGN_REL,
                "designDocSha256Expected": EXPECTED_DESIGN_SHA256,
                "v19Snapshot": V19_SNAPSHOT_REL,
            },
            "checks": audit.checks,
            "advisories": audit.advisories,
            **extra,
        }

    def write_report():
        payload = build_report()
        out_path.parent.mkdir(parents=True, exist_ok=True)
        out_path.write_text(json.dumps(payload, ensure_ascii=False, indent=1), encoding="utf-8")
        return payload

    print("=" * 100)
    print("Engine v20 static audit (read-only)  " + now_iso())
    print("repo: " + str(root))
    print("=" * 100)

    # ---------------- dependencies ----------------
    try:
        import jsonschema as _jsmod
        jsonschema = _jsmod
        js_err = None
    except Exception as exc:
        jsonschema = None
        js_err = str(exc)
    try:
        from PIL import Image as _Image
        Image = _Image
        pil_err = None
    except Exception as exc:
        Image = None
        pil_err = str(exc)
    audit.add("env.dependencies", "env", "Python modules: jsonschema + Pillow",
              jsonschema is not None and Image is not None,
              detail=("jsonschema=" + ("available" if jsonschema is not None else "MISSING: " + str(js_err)) + "; Pillow=" + ("available" if Image is not None else "MISSING: " + str(pil_err))))

    # ---------------- design doc ----------------
    design_path = root / DESIGN_REL
    design_actual = sha256_file(design_path) if design_path.exists() else None
    audit.add("env.design_doc_sha256", "env", "authoritative design doc sha256 matches 7cc7dae6...7f746",
              design_actual is not None and design_actual.lower() == EXPECTED_DESIGN_SHA256,
              detail=("actual=" + str(design_actual)),
              data={"expected": EXPECTED_DESIGN_SHA256, "actual": design_actual})

    # ---------------- git baseline / head ----------------
    rc, head_out, head_err = git(root, "rev-parse", "HEAD")
    head = head_out.strip()
    rc_b, branch_out, _ = git(root, "rev-parse", "--abbrev-ref", "HEAD")
    branch = branch_out.strip()
    audit.add("env.git_head", "env", "HEAD is baseline commit 901f058 (no commit before cloud review)",
              rc == 0 and head == BASELINE_COMMIT,
              detail=("HEAD=" + head + " branch=" + branch),
              data={"head": head, "branch": branch})

    # ---------------- baseline json ----------------
    baseline_path = root / BASE_JSON_REL
    baseline = None
    try:
        baseline = load_json_file(baseline_path)
    except Exception as exc:
        audit.add("env.baseline_json_integrity", "env", "v19 baseline hashes json loads", False, detail=str(exc))
        write_report()
        print("FATAL: cannot load baseline hashes: " + str(exc))
        return 2
    base_chars = baseline.get("characters") or {}
    base_fail = []
    if len(base_chars) != 188:
        base_fail.append("baseline characters len=" + str(len(base_chars)) + " != 188")
    if baseline.get("characterCount") != 188:
        base_fail.append("baseline characterCount=" + str(baseline.get("characterCount")))
    if baseline.get("gameCounts") != EXPECTED_RAW_GAME_COUNTS:
        base_fail.append("baseline gameCounts=" + brief(baseline.get("gameCounts")))
    if str(baseline.get("configSha256", "")).lower() != EXPECTED_CONFIG_SHA256:
        base_fail.append("baseline configSha256=" + str(baseline.get("configSha256")))
    if baseline.get("gitHead") != BASELINE_COMMIT:
        base_fail.append("baseline gitHead=" + str(baseline.get("gitHead")))
    check("env.baseline_json_integrity", "env", "v19 baseline json: 188 chars, game counts, config sha, gitHead",
          base_fail, detail_ok="188 chars; gfl2=155, endfield=9, wuwa=11, zzz=11, fixture=2; config=a5755917...9f6ea",
          data={"manifestTotalHash": baseline.get("manifestTotalHash"), "createdAt": baseline.get("createdAt")})

    # ---------------- frozen v19 snapshot ----------------
    snap_root = root / V19_SNAPSHOT_REL
    snap_chars = snap_root / "Characters"
    snap_fail = []
    for cid, b in base_chars.items():
        p = snap_chars / cid / "pet.manifest.json"
        if not p.exists():
            snap_fail.append("snapshot missing manifest: " + cid)
        elif sha256_file(p) != b.get("manifest_sha256"):
            snap_fail.append("snapshot manifest hash != baseline: " + cid)
    snap_cfg = snap_root / "config.json"
    if not snap_cfg.exists():
        snap_fail.append("snapshot missing config.json")
    elif sha256_file(snap_cfg).lower() != EXPECTED_CONFIG_SHA256:
        snap_fail.append("snapshot config.json sha != " + EXPECTED_CONFIG_SHA256)
    check("env.v19_snapshot_integrity", "env", "frozen v19 snapshot manifests match baseline hashes (delta base valid)",
          snap_fail, detail_ok="188/188 snapshot manifests match baseline; snapshot config sha matches", data={"snapshot": V19_SNAPSHOT_REL})

    # ---------------- schema load + draft ----------------
    schema = None
    schema_err = None
    try:
        schema = load_json_file(root / SCHEMA_REL)
    except Exception as exc:
        schema_err = str(exc)
    draft_ok = bool(schema and "draft/2020-12" in str(schema.get("$schema", "")))
    audit.add("env.schema_draft_2020_12", "env", "schema $schema declares JSON Schema Draft 2020-12", draft_ok,
              detail=("$schema=" + str((schema or {}).get("$schema")) + ("; loadErr=" + str(schema_err) if schema_err else "")))

    # ---------------- load manifests ----------------
    chars_dir = root / "UserData" / "Characters"
    manifest_paths = sorted(chars_dir.glob("*/pet.manifest.json"))
    manifests = {}
    lane_of = {}
    manifest_load_errors = []
    lane_counts = Counter()
    raw_counts = Counter()
    for mp in manifest_paths:
        cid = mp.parent.name
        try:
            m = load_json_file(mp)
        except Exception as exc:
            manifest_load_errors.append(cid + ": " + str(exc))
            continue
        manifests[cid] = m
        g = m.get("game")
        raw_counts[g] += 1
        lane = "fixture" if g in ("fixture", "snowbreak") else g
        lane_of[cid] = lane
        lane_counts[lane] += 1
    extra["counts"] = {"manifests": len(manifests), "rawGames": dict(raw_counts), "lanes": dict(lane_counts)}

    roster_fail = []
    if manifest_load_errors:
        roster_fail.extend(["manifest load error: " + x for x in manifest_load_errors])
    actual_ids = set(manifests)
    expected_ids = set(base_chars)
    for cid in sorted(expected_ids - actual_ids):
        roster_fail.append("missing manifest: " + cid)
    for cid in sorted(actual_ids - expected_ids):
        roster_fail.append("unexpected manifest: " + cid)
    for cid in sorted(actual_ids & expected_ids):
        m = manifests[cid]
        if lane_of.get(cid) != "fixture" and m.get("id") != cid:
            roster_fail.append(cid + ": manifest id=" + str(m.get("id")))
        if m.get("game") != base_chars[cid].get("game"):
            roster_fail.append(cid + ": game=" + str(m.get("game")) + " != baseline " + str(base_chars[cid].get("game")))
    if dict(raw_counts) != EXPECTED_RAW_GAME_COUNTS:
        roster_fail.append("raw game counts=" + brief(dict(raw_counts)) + " expected " + brief(EXPECTED_RAW_GAME_COUNTS))
    if dict(lane_counts) != EXPECTED_LANE_COUNTS:
        roster_fail.append("lane counts=" + brief(dict(lane_counts)) + " expected " + brief(EXPECTED_LANE_COUNTS))
    if len(manifests) != 188:
        roster_fail.append("manifest total=" + str(len(manifests)) + " != 188")
    check("roster.188_game_counts", "roster", "188 manifests = 155 GFL2 + 9 Endfield + 11 WuWa + 11 ZZZ + 2 fixture",
          roster_fail, detail_ok="188 manifests; gfl2=155 endfield=9 wuwa=11 zzz=11 fixture=2",
          data={"rawGames": dict(raw_counts), "lanes": dict(lane_counts)})

    # ---------------- schema 188/188 ----------------
    schema_fail = []
    schema_passed = 0
    if jsonschema is None:
        schema_fail.append("jsonschema unavailable: " + str(js_err))
    elif schema is None:
        schema_fail.append("schema load failed: " + str(schema_err))
    else:
        try:
            validator = jsonschema.Draft202012Validator(schema)
            for cid in sorted(manifests):
                errs = sorted(validator.iter_errors(manifests[cid]), key=lambda e: [str(x) for x in e.absolute_path])
                if not errs:
                    schema_passed += 1
                    continue
                for e in errs[:3]:
                    schema_fail.append(cid + " @ /" + "/".join(str(x) for x in e.absolute_path) + ": " + str(e.message)[:200])
        except Exception as exc:
            schema_fail.append("validator error: " + str(exc))
    if schema_passed != 188:
        schema_fail.insert(0, "schema passed " + str(schema_passed) + "/188")
    audit.add("schema.188_of_188", "schema", "Draft 2020-12 schema validation 188/188 PASS", not schema_fail,
              detail=(str(schema_passed) + "/188 PASS" if not schema_fail else "FAIL: " + str(len(schema_fail)) + " issue(s)"),
              failures=schema_fail, data={"passed": schema_passed, "total": len(manifests),
                                           "validator": "jsonschema.Draft202012Validator",
                                           "schema": SCHEMA_REL})
    extra["counts"]["schemaPassed"] = schema_passed

    # ---------------- git diff check / scope / staged ----------------
    rc_dc, dc_out, dc_err = git(root, "diff", "--check")
    audit.add("git.diff_check", "git", "git diff --check clean (no whitespace errors)", rc_dc == 0 and not dc_out.strip(),
              detail=("clean" if rc_dc == 0 and not dc_out.strip() else (dc_out.strip() or dc_err.strip())[:400]))

    rc_st, staged_out, _ = git(root, "diff", "--cached", "--name-only")
    staged = [x for x in staged_out.splitlines() if x.strip()]
    audit.add("git.no_staged_changes", "git", "nothing staged (temp/ and config not staged)", not staged,
              detail=("staged=0" if not staged else "staged=" + str(staged)), failures=staged)

    rc_ch, changed_out, ch_err = git(root, "diff", "--name-only", BASELINE_COMMIT, "--")
    changed = [x.strip() for x in changed_out.splitlines() if x.strip()]
    allowed_rx = [re.compile(p) for p in ALLOWED_TRACKED_RES]
    unexpected = [p for p in changed if not any(rx.match(p) for rx in allowed_rx)]
    audit.add("git.scope_tracked_changes", "git", "tracked diff scope limited to shader/C#/compiler/QA/target manifests", not unexpected,
              detail=(str(len(changed)) + " tracked file(s) changed; all in allowed scope" if not unexpected else "unexpected: " + brief(unexpected)),
              failures=unexpected, data={"changedTracked": changed})

    rc_pf, pf_out, _ = git(root, "diff", "--name-only", BASELINE_COMMIT, "--", *PROTECTED_RELS)
    pf_changed = [x.strip() for x in pf_out.splitlines() if x.strip()]
    audit.add("git.protected_files_unchanged", "git", "schema / PetManifest / BuildPipeline / Phase0Validator / UE shader untouched", not pf_changed,
              detail=("all protected files unchanged vs baseline" if not pf_changed else brief(pf_changed)), failures=pf_changed)

    # ---------------- hygiene: config hash (hard); lock/process advisories ----------------
    cfg_path = root / "UserData" / "config.json"
    cfg_actual = sha256_file(cfg_path).lower() if cfg_path.exists() else None
    audit.add("hygiene.config_sha256", "hygiene", "UserData/config.json restored to baseline sha a5755917...9f6ea",
              cfg_actual == EXPECTED_CONFIG_SHA256,
              detail=("actual=" + str(cfg_actual) + (" (MATCH)" if cfg_actual == EXPECTED_CONFIG_SHA256 else " != " + EXPECTED_CONFIG_SHA256)))

    lock_path = root / "temp" / ".locks" / "runtime.lock"
    lock_detail = ""
    lock_ok = True
    if lock_path.exists():
        lock_ok = False
        try:
            lj = load_json_file(lock_path)
            lock_detail = "lock pid=" + str(lj.get("pid")) + " lane=" + str(lj.get("lane")) + " argv=" + brief(lj.get("argv"))[:220]
        except Exception as exc:
            lock_detail = "lock exists (unparsed: " + str(exc) + ")"
    audit.add("advisory.runtime_lock", "advisory", "temp/.locks/runtime.lock not held (advisory: QA capture may hold it briefly)",
              lock_ok, detail=(lock_detail if lock_detail else "no runtime.lock"), advisory=True)

    deskpet_running = None
    deskpet_detail = ""
    try:
        tp = subprocess.run(["tasklist", "/FI", "IMAGENAME eq DeskPet.exe", "/NH"],
                            stdout=subprocess.PIPE, stderr=subprocess.PIPE)
        txt = tp.stdout.decode("utf-8", "replace") + tp.stderr.decode("utf-8", "replace")
        deskpet_running = "deskpet.exe" in txt.lower()
        deskpet_detail = ("DeskPet.exe is running" if deskpet_running else "no DeskPet.exe process")
    except Exception as exc:
        deskpet_detail = "tasklist unavailable: " + str(exc)
    audit.add("advisory.deskpet_process", "advisory", "no DeskPet.exe process left running (advisory: QA capture may hold one briefly)",
              deskpet_running is not True, detail=deskpet_detail, advisory=True)


    # ---------------- frozen GLB hashes (all lanes; 187 GLBs) ----------------
    cur_glb = {}
    glb_fail = []
    glb_count = 0
    for cid, b in base_chars.items():
        if not b.get("glb_sha256"):
            continue
        glb_count += 1
        gp = chars_dir / cid / "model.glb"
        if not gp.exists():
            cur_glb[cid] = None
            glb_fail.append(cid + ": model.glb missing")
            continue
        info = {"sha256": sha256_file(gp), "bytes": gp.stat().st_size}
        cur_glb[cid] = info
        if info["sha256"] != b.get("glb_sha256") or info["bytes"] != b.get("glb_bytes"):
            glb_fail.append(cid + ": GLB sha/bytes changed vs baseline")
    if glb_count != 187:
        glb_fail.append("baseline GLB entries=" + str(glb_count) + " != 187")
    check("freeze.all_glb_187", "freeze", "all 187 baseline GLB (model.glb) sha256/bytes unchanged",
          glb_fail, detail_ok=str(glb_count) + "/187 GLB byte-identical",
          data={"glbWithBaselineHash": glb_count, "sample_snowbreakHasNoGlb": True})

    # ---------------- GFL2 155 + fixture 2 freeze ----------------
    cur_manifest = {}
    for cid in manifests:
        mp = chars_dir / cid / "pet.manifest.json"
        cur_manifest[cid] = {"sha256": sha256_file(mp), "bytes": mp.stat().st_size}
    ff_fail = []
    ff_m = 0
    ff_g = 0
    for cid, b in base_chars.items():
        if b.get("game") not in ("gfl2", "fixture", "snowbreak"):
            continue
        cur = cur_manifest.get(cid)
        if not cur:
            ff_fail.append("missing manifest: " + cid)
            continue
        ff_m += 1
        if cur["sha256"] != b.get("manifest_sha256") or cur["bytes"] != b.get("manifest_bytes"):
            ff_fail.append(cid + ": manifest sha/bytes changed vs baseline")
        if b.get("glb_sha256"):
            ff_g += 1
            info = cur_glb.get(cid)
            if not info:
                ff_fail.append(cid + ": model.glb missing")
            elif info["sha256"] != b.get("glb_sha256") or info["bytes"] != b.get("glb_bytes"):
                ff_fail.append(cid + ": GLB sha/bytes changed vs baseline")
    if ff_m != 157:
        ff_fail.append("frozen manifests=" + str(ff_m) + " != 157")
    if ff_g != 156:
        ff_fail.append("frozen GLBs=" + str(ff_g) + " != 156")
    check("freeze.gfl2_fixture_157_manifest_glb", "freeze", "GFL2 155 + 2 fixture: 157 manifests and 156 GLBs byte-identical to v19",
          ff_fail, detail_ok="157/157 manifests and 156/156 GLBs match v19 baseline sha256+bytes",
          data={"manifestFrozen": ff_m, "glbFrozen": ff_g})

    # ---------------- texture tree freeze (WuWa/Endfield/ZZZ) ----------------
    def dir_hashes(d: Path):
        out = {}
        if not d.exists():
            return out
        for p in sorted(d.rglob("*")):
            if p.is_file():
                out[p.relative_to(d).as_posix()] = sha256_file(p)
        return out

    def compare_textures(lane: str, allow_region_new: bool = False):
        fails = []
        old = 0
        extras = []
        for cid in sorted(c for c in base_chars if lane_of.get(c) == lane):
            sm = dir_hashes(snap_chars / cid / "textures")
            cm = dir_hashes(chars_dir / cid / "textures")
            for rel, h in sm.items():
                old += 1
                if rel not in cm:
                    fails.append(cid + ": missing texture " + rel)
                elif cm[rel] != h:
                    fails.append(cid + ": changed texture " + rel)
            for rel in sorted(set(cm) - set(sm)):
                if allow_region_new and rel.endswith("_region.png"):
                    extras.append((cid, rel))
                else:
                    fails.append(cid + ": unexpected new texture " + rel)
        return fails, old, extras

    w_fail, w_old, _w_extra = compare_textures("wuwa")
    check("freeze.wuwa_textures", "freeze", "WuWa textures unchanged vs frozen v19 snapshot (all 11 chars)",
          w_fail, detail_ok=str(w_old) + " texture files byte-identical", data={"files": w_old})
    e_fail, e_old, _e_extra = compare_textures("endfield")
    check("freeze.endfield_textures", "freeze", "Endfield textures unchanged vs frozen v19 snapshot (incl. 51 *_opaque.png)",
          e_fail, detail_ok=str(e_old) + " texture files byte-identical", data={"files": e_old})
    z_fail, z_old, z_extras = compare_textures("zzz", True)
    check("freeze.zzz_original_textures", "freeze", "ZZZ 293 original textures unchanged vs v19 snapshot (new *_region.png only, checked later)",
          z_fail, detail_ok=str(z_old) + " original texture files byte-identical; " + str(len(z_extras)) + " new *_region.png",
          data={"originalFiles": z_old, "newRegionFiles": len(z_extras)})
    extra["counts"]["textureFreeze"] = {"wuwa": w_old, "endfield": e_old, "zzzOriginal": z_old, "zzzNewRegion": len(z_extras)}

    # ---------------- 51 *_opaque.png freeze ----------------
    base_opaque = {}
    for cid, b in base_chars.items():
        for fn, h in (b.get("opaque_png_sha256") or {}).items():
            base_opaque[(cid, fn)] = h
    actual_opaque = {}
    for cid in sorted(manifests):
        td = chars_dir / cid / "textures"
        if td.exists():
            for p in td.rglob("*_opaque.png"):
                actual_opaque[(cid, p.name)] = p
    op_fail = []
    base_total = sum(int(b.get("opaque_png_count") or 0) for b in base_chars.values())
    if base_total != 51:
        op_fail.append("baseline opaque_png_count sum=" + str(base_total) + " != 51")
    if len(base_opaque) != 51:
        op_fail.append("baseline opaque hash entries=" + str(len(base_opaque)) + " != 51")
    for key in sorted(set(base_opaque) - set(actual_opaque)):
        op_fail.append("missing *_opaque.png: " + key[0] + "/" + key[1])
    for key in sorted(set(actual_opaque) - set(base_opaque)):
        op_fail.append("unexpected *_opaque.png: " + key[0] + "/" + key[1])
    for (cid, fn), p in sorted(actual_opaque.items()):
        if (cid, fn) not in base_opaque:
            continue
        if sha256_file(p) != base_opaque[(cid, fn)]:
            op_fail.append("sha changed: " + cid + "/" + fn)
    by_char = Counter(cid for cid, _ in actual_opaque)
    for cid, b in base_chars.items():
        want = int(b.get("opaque_png_count") or 0)
        if by_char.get(cid, 0) != want:
            op_fail.append(cid + ": opaque count " + str(by_char.get(cid, 0)) + " != baseline " + str(want))
    if len(actual_opaque) != 51:
        op_fail.append("actual *_opaque.png count=" + str(len(actual_opaque)) + " != 51")
    check("opaque.51_files_unchanged", "opaque", "51 *_opaque.png present and byte-identical to v19 baseline",
          op_fail, detail_ok="51/51 files present, sha256 identical; " + brief(dict(by_char)),
          data={"total": len(actual_opaque), "byCharacter": dict(by_char)})
    extra["counts"]["opaquePng"] = len(actual_opaque)
    extra["opaqueFiles"] = sorted(cid + "/" + fn for cid, fn in actual_opaque)

    # ---------------- override index + texture references ----------------
    overrides = []
    override_shape_fail = []
    for cid in sorted(manifests):
        m = manifests[cid]
        rn = m.get("rendering") or {}
        mos = rn.get("materialOverrides") or {}
        if not isinstance(mos, dict):
            override_shape_fail.append(cid + ": materialOverrides is not an object")
            continue
        for mat, ov in mos.items():
            if not isinstance(ov, dict):
                override_shape_fail.append(cid + "/" + mat + ": override is not an object")
                continue
            overrides.append({"cid": cid, "lane": lane_of.get(cid), "where": "materialOverrides", "material": mat,
                              "floats": ov.get("floats") or {}, "colors": ov.get("colors") or {},
                              "textures": ov.get("textures") or {}})
        for pg in (rn.get("partGroups") or []):
            for opt in (pg.get("options") or []):
                pmo = opt.get("materialOverrides") or {}
                if not isinstance(pmo, dict):
                    continue
                for mat, ov in pmo.items():
                    if not isinstance(ov, dict):
                        continue
                    overrides.append({"cid": cid, "lane": lane_of.get(cid),
                                      "where": "partGroups/" + str(pg.get("id")) + "/" + str(opt.get("id")),
                                      "material": mat, "floats": ov.get("floats") or {},
                                      "colors": ov.get("colors") or {}, "textures": ov.get("textures") or {}})
    ov_top = {(r["cid"], r["material"]): r for r in overrides if r["where"] == "materialOverrides"}

    tex_fail_all = []
    new_refs = []
    total_refs = 0
    for r in overrides:
        m = manifests[r["cid"]]
        td = (m.get("entry") or {}).get("texturesDir") or "textures/"
        tx = r["textures"]
        if not isinstance(tx, dict):
            tex_fail_all.append(r["cid"] + "/" + r["material"] + ": textures not an object")
            continue
        for key, ref in tx.items():
            total_refs += 1
            if not isinstance(ref, str) or not ref.strip():
                tex_fail_all.append(r["cid"] + "/" + r["material"] + " " + str(key) + ": empty/non-string ref")
                if key in NEW_ALL:
                    new_refs.append({"character": r["cid"], "material": r["material"], "key": key, "ref": ref, "exists": False, "where": r["where"]})
                continue
            rel = ref.replace("\\", "/")
            path = chars_dir / r["cid"] / td / rel
            exists = path.exists()
            if key in NEW_ALL:
                new_refs.append({"character": r["cid"], "material": r["material"], "key": key, "ref": ref,
                                 "exists": exists, "where": r["where"]})
            if not exists:
                tex_fail_all.append(r["cid"] + "/" + r["material"] + " " + str(key) + " -> " + ref + " MISSING")
    check("textures.all_refs_exist", "textures", "all texture references in all 188 manifests resolve to existing files",
          tex_fail_all + override_shape_fail, detail_ok=str(total_refs) + " texture refs, 0 missing",
          data={"totalTextureRefs": total_refs})
    extra["counts"]["totalTextureRefs"] = total_refs

    new_fail = [r["character"] + "/" + r["material"] + " " + r["key"] + " -> " + str(r["ref"]) + " MISSING"
                for r in new_refs if not r["exists"]]
    new_by_key = Counter(r["key"] for r in new_refs)
    if new_by_key.get("_RegionMap", 0) != 35:
        new_fail.append("_RegionMap references=" + str(new_by_key.get("_RegionMap", 0)) + " expected 35")
    if new_by_key.get("_ShadowLutTex", 0) != 0:
        new_fail.append("_ShadowLutTex references=" + str(new_by_key.get("_ShadowLutTex", 0)) + " expected 0 in build state (LUT canary is post-build manifest-only)")
    check("textures.new_refs_exist_and_count", "textures", "new textures: 35 _RegionMap refs exist, 0 _ShadowLutTex refs (build state)",
          new_fail, detail_ok="35 _RegionMap refs all exist; 0 _ShadowLutTex refs",
          data={"newRefsByKey": dict(new_by_key), "newRefs": new_refs})
    extra["counts"]["newTextureRefs"] = dict(new_by_key)


    # ---------------- helper: expected number in a mapping ----------------
    def expect_num(fails, label, mapping, key, expected, tol=1e-5, where="floats"):
        if not isinstance(mapping, dict) or key not in mapping:
            fails.append(label + ": missing " + where + "." + key + " (expected " + repr(expected) + ")")
            return False
        if expected is None or not close(mapping[key], expected, tol):
            fails.append(label + ": " + where + "." + key + "=" + repr(mapping[key]) + " expected " + repr(expected))
            return False
        return True

    # ========================================================================= #
    # Endfield: _ForceOpaqueAlpha = 1 on exactly the 67 effective OPAQUE overrides
    # ========================================================================= #
    endfield_ids = sorted(c for c, b in base_chars.items() if b.get("game") == "endfield")
    ef_modes = {}
    ef_glb_mode_counts = {}
    ef_load_fail = []
    for cid in endfield_ids:
        gp = chars_dir / cid / "model.glb"
        try:
            g = read_glb_json(gp)
        except Exception as exc:
            ef_load_fail.append(cid + ": GLB JSON parse failed: " + str(exc))
            ef_modes[cid] = {}
            continue
        modes = {}
        cnt = Counter()
        for mt in (g.get("materials") or []):
            nm = mt.get("name") or ""
            am = str(mt.get("alphaMode") or "NONE").upper()
            modes[nm] = am
            cnt[am] += 1
        ef_modes[cid] = modes
        ef_glb_mode_counts[cid] = dict(cnt)

    ef_fail = list(ef_load_fail)
    ef_flag1 = []
    ef_opaque_overrides = []
    ef_mask = []
    ef_blend = []
    ef_other_mode = []
    ef_cross = []
    ef_missing_flag = []
    ef_bad_flag = []
    ef_per_char = {}
    for cid in endfield_ids:
        rn = (manifests.get(cid) or {}).get("rendering") or {}
        ovs = rn.get("materialOverrides") or {}
        modes = ef_modes.get(cid, {})
        per = {"overrides": len(ovs), "opaqueOverrides": 0, "flag1": 0, "flag0": 0,
               "mask": 0, "blend": 0, "missingFlag": 0, "noOverride": 0, "noOverrideOpaque": 0}
        for mat in ovs:
            r = ov_top.get((cid, mat))
            if r is None:
                ef_fail.append(cid + "/" + mat + ": override not indexed")
                continue
            f = r["floats"]
            am = modes.get(mat)
            if am is None:
                ef_fail.append(cid + "/" + mat + ": material not present in GLB materials[]")
                continue
            has = "_ForceOpaqueAlpha" in f
            v = f.get("_ForceOpaqueAlpha")
            if not has:
                per["missingFlag"] += 1
                ef_missing_flag.append(cid + "/" + mat)
            if has and not is_number(v):
                ef_bad_flag.append(cid + "/" + mat + "=" + brief(v))
            num = float(v) if is_number(v) else None
            is_op = am in ("NONE", "OPAQUE")
            if is_op:
                per["opaqueOverrides"] += 1
                ef_opaque_overrides.append((cid, mat, am))
                if num == 1.0:
                    ef_flag1.append((cid, mat))
                    per["flag1"] += 1
                else:
                    ef_fail.append(cid + "/" + mat + ": alphaMode=" + am + " expected _ForceOpaqueAlpha=1.0, got " + repr(v))
            elif am in ("MASK", "BLEND"):
                if am == "MASK":
                    per["mask"] += 1
                    ef_mask.append((cid, mat))
                else:
                    per["blend"] += 1
                    ef_blend.append((cid, mat))
                if num == 0.0:
                    per["flag0"] += 1
                else:
                    ef_fail.append(cid + "/" + mat + ": alphaMode=" + am + " must write _ForceOpaqueAlpha=0.0, got " + repr(v))
            else:
                ef_other_mode.append(cid + "/" + mat + ": unsupported alphaMode=" + am)
            if num == 1.0 and not is_op:
                ef_cross.append(cid + "/" + mat + ": alphaMode=" + am + " has _ForceOpaqueAlpha=1.0")
        noov = [n for n in modes if n not in ovs]
        per["noOverride"] = len(noov)
        per["noOverrideOpaque"] = sum(1 for n in noov if modes.get(n) in ("NONE", "OPAQUE"))
        ef_per_char[cid] = per

    ef_all_overrides = set((c, m) for (c, m) in ov_top if lane_of.get(c) == "endfield")
    if len(ef_opaque_overrides) != 67:
        ef_fail.append("OPAQUE overrides=" + str(len(ef_opaque_overrides)) + " expected 67")
    if len(ef_flag1) != 67:
        ef_fail.append("_ForceOpaqueAlpha==1 count=" + str(len(ef_flag1)) + " expected 67")
    if set(ef_flag1) != set((c, m) for c, m, _a in ef_opaque_overrides):
        ef_fail.append("flag1 set != effective-OPAQUE override set")
    if len(ef_mask) != 6:
        ef_fail.append("MASK overrides=" + str(len(ef_mask)) + " expected 6")
    if len(ef_blend) != 12:
        ef_fail.append("BLEND overrides=" + str(len(ef_blend)) + " expected 12")
    if len(ef_mask) + len(ef_blend) + len(ef_opaque_overrides) != 85:
        ef_fail.append("override total=" + str(len(ef_mask) + len(ef_blend) + len(ef_opaque_overrides)) + " expected 85")
    if len(ef_all_overrides) != 85:
        ef_fail.append("indexed endfield overrides=" + str(len(ef_all_overrides)) + " expected 85")
    if len(ef_missing_flag) != 0:
        ef_fail.append("overrides missing explicit _ForceOpaqueAlpha: " + str(len(ef_missing_flag)) + " -> " + brief(ef_missing_flag))
    if ef_bad_flag:
        ef_fail.append("non-numeric _ForceOpaqueAlpha: " + brief(ef_bad_flag))
    if ef_other_mode:
        ef_fail.append("unexpected alphaMode: " + brief(ef_other_mode))
    if ef_cross:
        ef_fail.append("flag=1 on MASK/BLEND: " + brief(ef_cross))
    noov_total = sum(ef_per_char[c]["noOverride"] for c in endfield_ids)
    noov_opaque = sum(ef_per_char[c]["noOverrideOpaque"] for c in endfield_ids)
    if noov_total != 26 or noov_opaque != 26:
        ef_fail.append("no-override materials=" + str(noov_total) + " (opaque " + str(noov_opaque) + ") expected 26 OPAQUE shadows")
    ef_per_char_flag1 = {c: ef_per_char[c]["flag1"] for c in endfield_ids}
    check("endfield.forceopaque_67", "endfield", "Endfield _ForceOpaqueAlpha=1 exactly 67 effective-OPAQUE overrides (none MASK/BLEND); 6 MASK + 12 BLEND = 0; 26 no-override",
          ef_fail, detail_ok="67 flag=1 / 6 MASK+12 BLEND flag=0 / 85 overrides explicit / 26 no-override (OPAQUE shadows)",
          data={"flag1Count": len(ef_flag1), "opaqueOverrides": len(ef_opaque_overrides), "maskOverrides": len(ef_mask),
                "blendOverrides": len(ef_blend), "overrideTotal": len(ef_all_overrides), "noOverride": noov_total,
                "perCharacter": ef_per_char, "perCharacterFlag1": ef_per_char_flag1, "glbAlphaModeCounts": ef_glb_mode_counts})
    extra["counts"]["endfieldForceOpaque1"] = len(ef_flag1)
    extra["counts"]["endfieldOpaqueOverrides"] = len(ef_opaque_overrides)
    extra["counts"]["endfieldMaskOverrides"] = len(ef_mask)
    extra["counts"]["endfieldBlendOverrides"] = len(ef_blend)
    extra["counts"]["endfieldNoOverride"] = noov_total
    extra["whitelists"] = {"endfield_forceopaque": [{"character": c, "material": m, "glbAlphaMode": a} for c, m, a in ef_opaque_overrides]}

    ef_guard_fail = []
    for cid in endfield_ids:
        mr = ((manifests.get(cid) or {}).get("rendering") or {}).get("meshRules") or {}
        q_rx = []
        for p in (mr.get("transparentQueue") or []) + (mr.get("blendedQueue") or []):
            try:
                q_rx.append(re.compile(p, re.I))
            except re.error as exc:
                ef_guard_fail.append(cid + ": bad queue regex " + repr(p) + ": " + str(exc))
        for c, mat, am in ef_opaque_overrides:
            if c != cid:
                continue
            f = (ov_top.get((cid, mat)) or {}).get("floats") or {}
            label = cid + "/" + mat
            if not close(f.get("_ZWrite"), 1.0, 1e-9):
                ef_guard_fail.append(label + ": _ZWrite=" + repr(f.get("_ZWrite")) + " (guard requires >0.5)")
            if not (is_number(f.get("_Cutoff", 0.0)) and float(f.get("_Cutoff", 0.0)) <= 0.001):
                ef_guard_fail.append(label + ": _Cutoff=" + repr(f.get("_Cutoff")) + " (guard requires <=0.001)")
            mode = float(f.get("_SpecialMode", 0.0)) if is_number(f.get("_SpecialMode", 0.0)) else 0.0
            if 0.5 < mode < 2.5 or 4.5 < mode < 5.5:
                ef_guard_fail.append(label + ": _SpecialMode=" + repr(mode) + " is blocked by guard")
            if is_number(f.get("_UseStockingFalloff")) and float(f.get("_UseStockingFalloff")) > 0.5:
                ef_guard_fail.append(label + ": _UseStockingFalloff>0.5 is blocked by guard")
            if any(rx.search(mat) for rx in q_rx):
                ef_guard_fail.append(label + ": matches transparentQueue/blendedQueue")
    check("endfield.forceopaque_guard_preconditions", "endfield", "all 67 flagged Endfield overrides satisfy MaterialBinder guard allow-path (_ZWrite=1, _Cutoff=0, mode 0/3/4, not queue/stocking)",
          ef_guard_fail, detail_ok="67/67 flagged overrides eligible for guard allow path", data={"checked": len(ef_opaque_overrides)})

    opaque_use_fail = []
    opaque_use = 0
    opaque_exceptions = []
    for cid, mat, am in ef_opaque_overrides:
        bm = ((ov_top.get((cid, mat)) or {}).get("textures") or {}).get("_BaseMap")
        if isinstance(bm, str) and bm.endswith("_opaque.png"):
            opaque_use += 1
        else:
            opaque_exceptions.append((cid, mat, bm))
    if opaque_use != 65:
        opaque_use_fail.append("OPAQUE overrides using *_opaque.png=" + str(opaque_use) + " expected 65")
    if len(opaque_exceptions) != 2 or any(c != "endfield_aglina" for c, _m, _b in opaque_exceptions):
        opaque_use_fail.append("non-opaque exceptions expected exactly aglina face+eyebrow using original RGB D, got " + brief(opaque_exceptions))
    check("opaque.base_map_usage_65_of_67", "opaque", "first-round production keeps *_opaque.png for 65/67 OPAQUE overrides (2 aglina face/eyebrow use original RGB D)",
          opaque_use_fail, detail_ok="65 use *_opaque.png; 2 aglina face/eyebrow use original RGB D (alpha=255)",
          data={"opaqueBaseMapCount": opaque_use, "exceptions": [list(x) for x in opaque_exceptions]})
    extra["counts"]["opaqueBaseMapUsedByOpaqueOverrides"] = opaque_use

    # ========================================================================= #
    # ZZZ: 35 Body/Weapon ramp whitelist + 18 _SpecialMode==4 FaceSdf + region maps
    # ========================================================================= #
    zzz_ids = sorted(c for c, b in base_chars.items() if b.get("game") == "zzz")
    zzz_native = {}
    zzz_native_fail = []
    for cid in zzz_ids:
        p = chars_dir / cid / "reconcile" / "native_materials.json"
        try:
            zzz_native[cid] = (load_json_file(p).get("materials") or {})
        except Exception as exc:
            zzz_native[cid] = {}
            zzz_native_fail.append(cid + ": native_materials.json load failed: " + str(exc))

    whitelist = []
    nonwl_palette = []
    special4 = []
    for cid in zzz_ids:
        rn = (manifests.get(cid) or {}).get("rendering") or {}
        ovs = rn.get("materialOverrides") or {}
        nmats = zzz_native.get(cid, {})
        for mat in ovs:
            nat = nmats.get(mat) or {}
            lighting = nat.get("lighting") or {}
            pal = isinstance(lighting, dict) and len(lighting.get("shadow") or []) >= 5 and len(lighting.get("shallow") or []) >= 5
            if pal and (RX_BODY.match(mat) or RX_WEAPON.match(mat)):
                whitelist.append((cid, mat))
            elif pal:
                nonwl_palette.append((cid, mat))
            f = (ov_top.get((cid, mat)) or {}).get("floats") or {}
            if close(f.get("_SpecialMode"), 4.0, 1e-9):
                special4.append((cid, mat))
    wl_set = set(whitelist)
    face_set = set(special4)
    wl_per_char = {cid: [m for c, m in whitelist if c == cid] for cid in zzz_ids}
    face_per_char = {cid: [m for c, m in special4 if c == cid] for cid in zzz_ids}

    ramp_fail = list(zzz_native_fail)
    if len(whitelist) != 35:
        ramp_fail.append("computed Body/Weapon whitelist=" + str(len(whitelist)) + " expected 35")
    if len(nonwl_palette) != 19:
        ramp_fail.append("non-whitelist palette materials=" + str(len(nonwl_palette)) + " expected 19 (must stay mode 0)")
    for cid, mat in whitelist:
        r = ov_top.get((cid, mat))
        label = cid + "/" + mat
        if r is None:
            ramp_fail.append(label + ": override missing")
            continue
        f = r["floats"]
        c = r["colors"]
        t = r["textures"]
        nat = zzz_native.get(cid, {}).get(mat) or {}
        lighting = nat.get("lighting") or {}
        expect_num(ramp_fail, label, f, "_RampMode", 2.0, 1e-9)
        expect_num(ramp_fail, label, f, "_RampStrength", 1.0, 1e-6)
        expect_num(ramp_fail, label, f, "_RampIndiStrength", 0.0, 1e-6)
        expect_num(ramp_fail, label, f, "_RegionBias", 0.0, 1e-6)
        expect_num(ramp_fail, label, f, "_RegionSmoothness", lighting.get("smoothness"), 1e-5)
        sreg = lighting.get("smoothnessRegions") or []
        if len(sreg) < 4:
            ramp_fail.append(label + ": native lighting.smoothnessRegions has " + str(len(sreg)) + " entries (<4)")
        for i in range(4):
            expect_num(ramp_fail, label, f, "_RegionSmoothness" + str(i + 1), sreg[i] if i < len(sreg) else None, 1e-5)
        sh = lighting.get("shadow") or []
        sl = lighting.get("shallow") or []
        for i in range(5):
            for prefix, src in (("_ShadowColor", sh), ("_ShallowColor", sl)):
                key = prefix + str(i)
                if i >= len(src) or not isinstance(src[i], list) or len(src[i]) != 3:
                    ramp_fail.append(label + ": native lighting." + ("shadow" if prefix == "_ShadowColor" else "shallow") + "[" + str(i) + "] missing/not rgb")
                    continue
                exp = [float(x) for x in src[i]] + [1.0]
                if key not in c:
                    ramp_fail.append(label + ": missing colors." + key)
                    continue
                got = c[key]
                if not isinstance(got, list) or len(got) != 4:
                    ramp_fail.append(label + ": colors." + key + " must be color4, got " + brief(got))
                    continue
                if any((not is_number(x)) or float(x) < 0.0 or float(x) > 1.0 for x in got):
                    ramp_fail.append(label + ": colors." + key + " out of [0,1] or non-number: " + brief(got))
                for j in range(4):
                    if not close(got[j], exp[j], 1e-5):
                        ramp_fail.append(label + ": colors." + key + "[" + str(j) + "]=" + repr(got[j]) + " expected " + repr(exp[j]))
                        break
        if not isinstance(t.get("_RegionMap"), str) or not t.get("_RegionMap"):
            ramp_fail.append(label + ": textures._RegionMap missing (expected <source_stem>_region.png)")
        for key in ("_FaceSdfMode", "_RampV", "_ShadowLutSize", "_ShadowLutFlipV", "_ShadowLutStrength"):
            if key in f and not (is_number(f[key]) and float(f[key]) == 0.0):
                ramp_fail.append(label + ": unexpected active floats." + key + "=" + repr(f[key]))
        if "_ForceOpaqueAlpha" in f and not (is_number(f["_ForceOpaqueAlpha"]) and float(f["_ForceOpaqueAlpha"]) == 0.0):
            ramp_fail.append(label + ": unexpected active floats._ForceOpaqueAlpha=" + repr(f["_ForceOpaqueAlpha"]))

    for cid in zzz_ids:
        rn = (manifests.get(cid) or {}).get("rendering") or {}
        ovs = rn.get("materialOverrides") or {}
        for mat in ovs:
            f = (ov_top.get((cid, mat)) or {}).get("floats") or {}
            val = f.get("_RampMode")
            if val is None or (is_number(val) and float(val) == 0.0):
                continue
            if not (is_number(val) and float(val) == 2.0):
                ramp_fail.append(cid + "/" + mat + ": non-whitelist/live _RampMode=" + repr(val))
            elif (cid, mat) not in wl_set:
                ramp_fail.append(cid + "/" + mat + ": _RampMode=2 on non-whitelist material")
    check("zzz.ramp_whitelist_35", "zzz", "ZZZ _RampMode=2 exactly 35 Body/Weapon whitelist overrides: palette/smoothness/colors/_RegionMap match native",
          ramp_fail, detail_ok="35/35 whitelist match native palette, 5 smoothness, 10 colors, _RampStrength=1, _RampIndiStrength=0, _RegionBias=0",
          data={"whitelistCount": len(whitelist), "nonWhitelistPaletteCount": len(nonwl_palette),
                "perCharacter": wl_per_char, "nonWhitelistPalette": ["%s/%s" % x for x in nonwl_palette]})
    extra["counts"]["zzzRampMode2"] = len(whitelist)
    extra["whitelists"]["zzz_ramp"] = [{"character": c, "material": m} for c, m in whitelist]
    extra["whitelists"]["zzz_ramp_per_character"] = wl_per_char
    audit.note("  ZZZ _RampMode=2 whitelist (35) by character:")
    for cid in zzz_ids:
        audit.note("    " + cid + " (" + str(len(wl_per_char[cid])) + "): " + ", ".join(wl_per_char[cid]))

    fs_fail = []
    if len(special4) != 18:
        fs_fail.append("_SpecialMode==4 overrides=" + str(len(special4)) + " expected 18")
    face_n = sum(1 for _c, m in special4 if re.search(r"(^|_)Face$", m))
    brow_n = sum(1 for _c, m in special4 if "Eyebrow" in m)
    if face_n != 11 or brow_n != 7:
        fs_fail.append("breakdown Face=" + str(face_n) + " Eyebrows=" + str(brow_n) + " expected 11+7")
    face_mode_active = []
    for cid in zzz_ids:
        rn = (manifests.get(cid) or {}).get("rendering") or {}
        ovs = rn.get("materialOverrides") or {}
        for mat in ovs:
            f = (ov_top.get((cid, mat)) or {}).get("floats") or {}
            val = f.get("_FaceSdfMode")
            if val is not None and not (is_number(val) and float(val) == 0.0):
                face_mode_active.append((cid, mat, val))
    for cid, mat in special4:
        r = ov_top.get((cid, mat))
        label = cid + "/" + mat
        if r is None:
            fs_fail.append(label + ": override missing")
            continue
        f = r["floats"]
        expect_num(fs_fail, label, f, "_FaceSdfMode", 1.0, 1e-9)
        expect_num(fs_fail, label, f, "_Cutoff", 0.12, 1e-6)
        expect_num(fs_fail, label, f, "_UseBlendTex", 1.0, 1e-6)
        expect_num(fs_fail, label, f, "_FaceShadowStrength", 0.8, 1e-6)
        for key in ("_ForceOpaqueAlpha", "_RampMode", "_RampV", "_RegionBias", "_ShadowLutStrength", "_ShadowLutFlipV", "_ShadowLutSize"):
            if key in f and not (is_number(f[key]) and float(f[key]) == 0.0):
                fs_fail.append(label + ": unexpected active floats." + key + "=" + repr(f[key]))
    if set((c, m) for c, m, _v in face_mode_active) != face_set:
        fs_fail.append("_FaceSdfMode-active set != _SpecialMode==4 override set; active=" + brief(sorted(set((c, m) for c, m, _v in face_mode_active))))
    for c, m, v in face_mode_active:
        if (c, m) in face_set and (not is_number(v) or float(v) != 1.0):
            fs_fail.append(c + "/" + m + ": _FaceSdfMode=" + repr(v) + " (build default must be 1; 2 is variant-only)")
    check("zzz.facesdf_18", "zzz", "ZZZ _FaceSdfMode=1 exactly 18 _SpecialMode==4 overrides (11 Face + 7 Eyebrows), _Cutoff=0.12/_UseBlendTex=1 preserved",
          fs_fail, detail_ok="18/18 _SpecialMode==4 overrides have _FaceSdfMode=1, _Cutoff=0.12, _UseBlendTex=1, _FaceShadowStrength=0.8; no mode 2 in build state",
          data={"faceSdfCount": len(special4), "face": face_n, "eyebrows": brow_n, "perCharacter": face_per_char})
    extra["counts"]["zzzFaceSdfMode1"] = len(special4)
    extra["whitelists"]["zzz_facesdf"] = [{"character": c, "material": m} for c, m in special4]
    audit.note("  ZZZ _FaceSdfMode=1 (18) by character:")
    for cid in zzz_ids:
        if face_per_char[cid]:
            audit.note("    " + cid + " (" + str(len(face_per_char[cid])) + "): " + ", ".join(face_per_char[cid]))


    # ---------------- ZZZ prebaked region maps (<=1024, 8-bit R-only, source -> derived) ----------------
    expected_region_set = set()
    region_by_derived = {}
    region_map_fail = []
    for cid, mat in whitelist:
        r = ov_top.get((cid, mat))
        label = cid + "/" + mat
        if r is None:
            region_map_fail.append(label + ": override missing")
            continue
        tx = r["textures"]
        nat = zzz_native.get(cid, {}).get(mat) or {}
        slot = ((nat.get("mapSlots") or {}).get("_OtherDataTex") or {})
        src_file = slot.get("exportedFile")
        if not src_file:
            region_map_fail.append(label + ": native mapSlots._OtherDataTex.exportedFile missing")
            continue
        sw, sh = slot.get("width"), slot.get("height")
        if not is_number(sw) or not is_number(sh):
            region_map_fail.append(label + ": native _OtherDataTex width/height missing")
        src_path = chars_dir / cid / "textures" / src_file
        if not src_path.exists():
            region_map_fail.append(label + ": source M missing: " + src_file)
        stem = Path(src_file).stem
        exp_derived = stem + "_region.png"
        expected_region_set.add((cid, exp_derived))
        ref = tx.get("_RegionMap")
        if not isinstance(ref, str) or not ref:
            region_map_fail.append(label + ": textures._RegionMap missing (expected " + exp_derived + ")")
            continue
        if ref != exp_derived:
            region_map_fail.append(label + ": textures._RegionMap=" + repr(ref) + " expected " + repr(exp_derived))
        der_path = chars_dir / cid / "textures" / ref.replace("\\", "/")
        if not der_path.exists():
            region_map_fail.append(label + ": derived file missing: " + ref)
            continue
        key = (cid, ref)
        if key not in region_by_derived:
            region_by_derived[key] = {"character": cid, "derived": ref, "source": src_file,
                                      "sourceWidth": int(sw) if is_number(sw) else None,
                                      "sourceHeight": int(sh) if is_number(sh) else None,
                                      "materials": []}
        region_by_derived[key]["materials"].append(mat)
    if len(region_by_derived) != 35:
        region_map_fail.append("unique derived region maps=" + str(len(region_by_derived)) + " expected 35")
    if len(expected_region_set) != 35:
        region_map_fail.append("expected <stem>_region.png set=" + str(len(expected_region_set)) + " expected 35")
    check("zzz.regionmap_mapping", "zzz", "35 whitelist _RegionMap refs map 1:1 to native mapSlots._OtherDataTex source <stem>_region.png and exist",
          region_map_fail, detail_ok="35/35 unique derived files, manifest ref == <source_stem>_region.png, all exist",
          data={"uniqueDerived": len(region_by_derived), "expectedDerived": len(expected_region_set)})

    fmt_fail = []
    pix_fail = []
    region_report = []
    for key in sorted(region_by_derived):
        cid, der_name = key
        info = region_by_derived[key]
        label = cid + "/" + der_name
        der_path = chars_dir / cid / "textures" / der_name
        src_path = chars_dir / cid / "textures" / info["source"]
        rec = dict(info)
        try:
            ihdr = png_ihdr(der_path)
            chunks = png_chunk_types(der_path)
            rec.update({"derivedWidth": ihdr["width"], "derivedHeight": ihdr["height"],
                        "bitDepth": ihdr["bitDepth"], "colorType": ihdr["colorType"], "chunks": chunks})
            if ihdr["bitDepth"] != 8 or ihdr["colorType"] != 0:
                fmt_fail.append(label + ": PNG IHDR bitDepth=" + str(ihdr["bitDepth"]) + " colorType=" + str(ihdr["colorType"]) + " expected 8/0 (8-bit grayscale R-only)")
            if "tRNS" in chunks:
                fmt_fail.append(label + ": PNG has a tRNS chunk (not R-only)")
            if ihdr["width"] > 1024 or ihdr["height"] > 1024:
                fmt_fail.append(label + ": dims " + str(ihdr["width"]) + "x" + str(ihdr["height"]) + " exceed 1024")
            if Image is None:
                fmt_fail.append(label + ": Pillow unavailable; cannot inspect PNG mode/pixels")
                region_report.append(rec)
                continue
            im = Image.open(der_path)
            im.load()
            if im.mode != "L":
                fmt_fail.append(label + ": PIL mode=" + im.mode + " expected L")
            rec["derivedMode"] = im.mode
            dbytes = im.tobytes()
            simg = Image.open(src_path)
            simg.load()
            aw, ah = simg.size
            rec["sourceActualSize"] = [aw, ah]
            rec["sourceMode"] = simg.mode
            if is_number(info["sourceWidth"]) and (aw, ah) != (info["sourceWidth"], info["sourceHeight"]):
                fmt_fail.append(label + ": source actual dims " + str(aw) + "x" + str(ah) + " != native slot " + str(info["sourceWidth"]) + "x" + str(info["sourceHeight"]))
            expw, exph = min(aw, 1024), min(ah, 1024)
            if (ihdr["width"], ihdr["height"]) != (expw, exph):
                fmt_fail.append(label + ": derived dims " + str(ihdr["width"]) + "x" + str(ihdr["height"]) + " expected " + str(expw) + "x" + str(exph) + " (min(source,1024))")
            rec["derivedSha256"] = sha256_file(der_path)
            rec["sourceSha256"] = sha256_file(src_path)
            rimg = simg.getchannel("R") if "R" in simg.getbands() else simg.convert("L")
            sbytes = rimg.tobytes()
            if (aw, ah) == (1024, 1024):
                cands = [("identity-1024", sbytes)]
            elif (aw, ah) == (2048, 2048):
                cands = []
                for oy in (0, 1):
                    for ox in (0, 1):
                        rows = []
                        for yy in range(1024):
                            basei = (2 * yy + oy) * aw
                            rows.append(sbytes[basei + ox:basei + aw:2])
                        cands.append(("nearest-2x-phase(" + str(ox) + "," + str(oy) + ")", b"".join(rows)))
            else:
                cands = [("resize-nearest", rimg.resize((expw, exph), Image.Resampling.NEAREST).tobytes())]
            matched = None
            for cname, cand in cands:
                if cand == dbytes:
                    matched = cname
                    break
            if matched is None:
                pix_fail.append(label + ": derived bytes != source R-channel nearest-neighbour expectation (tried " + ", ".join(c[0] for c in cands) + ")")
            else:
                rec["pixelMatch"] = matched
                rec["pixelMatchVerified"] = True
        except Exception as exc:
            fmt_fail.append(label + ": " + type(exc).__name__ + ": " + str(exc))
        region_report.append(rec)
    if len(region_report) != 35:
        fmt_fail.append("region files inspected=" + str(len(region_report)) + " expected 35")
    dims_summary = Counter(str(r.get("derivedWidth")) + "x" + str(r.get("derivedHeight")) for r in region_report)
    check("zzz.regionmap_format", "zzz", "35 derived region maps: exist, <=1024, 8-bit grayscale PNG (IHDR colorType 0 / bitDepth 8, no tRNS), dims == min(source,1024)",
          fmt_fail, detail_ok="35/35 PNG L 8-bit, dims " + brief(dict(dims_summary)) + ", no tRNS; 33x 2048->1024 + 2x 1024 preserved",
          data={"inspected": len(region_report), "derivedDims": dict(dims_summary)})
    if args.skip_region_pixels:
        audit.add("zzz.regionmap_pixels", "zzz", "35 derived region maps pixel-identical to source R nearest-neighbour", True,
                  detail="SKIPPED by --skip-region-pixels", skipped=True)
    else:
        check("zzz.regionmap_pixels", "zzz", "35 derived region maps pixel-identical to source M R-channel nearest-neighbour (2x downsample; 1024 sources preserved)",
              pix_fail, detail_ok="35/35 derived bytes == source R nearest 2x (Pillow NEAREST phase) / identity for 1024 sources",
              data={"verified": sum(1 for r in region_report if r.get("pixelMatchVerified")), "phases": dict(Counter(r.get("pixelMatch") for r in region_report))})
    actual_region = set()
    for cid in sorted(manifests):
        td = chars_dir / cid / "textures"
        if td.exists():
            for p in td.rglob("*_region.png"):
                actual_region.add((cid, p.name))
    scope_fail = []
    for x in sorted(expected_region_set - actual_region):
        scope_fail.append("missing *_region.png: " + x[0] + "/" + x[1])
    for x in sorted(actual_region - expected_region_set):
        scope_fail.append("unexpected *_region.png: " + x[0] + "/" + x[1])
    if len(actual_region) != 35:
        scope_fail.append("actual *_region.png count=" + str(len(actual_region)) + " expected 35")
    check("zzz.regionmap_scope", "zzz", "only the 35 whitelist-referenced prebaked *_region.png exist (no extra prebakes, no non-ZZZ region files)",
          scope_fail, detail_ok="35/35 expected *_region.png present; 0 extras",
          data={"actualCount": len(actual_region), "expectedCount": len(expected_region_set),
                "files": sorted(c + "/" + f for c, f in actual_region)})
    extra["regionMaps"] = {"count": len(region_report), "entries": region_report}
    extra["counts"]["zzzRegionMaps"] = len(region_report)

    # ---------------- ZZZ astra glasses partGroup ----------------
    astra_cur = manifests.get("zzz_astra") or {}
    astra_fail = []
    v19_astra = {}
    try:
        v19_astra = load_json_file(snap_chars / "zzz_astra" / "pet.manifest.json")
    except Exception as exc:
        astra_fail.append("v19 astra manifest load failed: " + str(exc))
    rn_astra = astra_cur.get("rendering") or {}
    rn_astra_old = v19_astra.get("rendering") or {}
    pg_cur = rn_astra.get("partGroups") or []
    pg_old = rn_astra_old.get("partGroups") or []
    if len(pg_cur) != 2:
        astra_fail.append("astra partGroups len=" + str(len(pg_cur)) + " expected 2 (weapon preserved + glasses appended)")
    if pg_old and (not pg_cur or pg_cur[0] != pg_old[0]):
        astra_fail.append("astra original weapon partGroup changed or missing")
    glasses = pg_cur[1] if len(pg_cur) >= 2 else None
    if glasses != GLASSES_EXPECTED:
        astra_fail.append("astra glasses group != exact expected shape: " + brief(glasses, 400))
    if rn_astra.get("meshRules") != rn_astra_old.get("meshRules"):
        astra_fail.append("astra meshRules changed vs v19 (hidePatterns must stay Astra_Compact/Astra_HairShadow only)")
    for pat in (rn_astra.get("meshRules") or {}).get("hidePatterns") or []:
        if "sunglasses" in str(pat).lower():
            astra_fail.append("astra hidePatterns must not hide sunglasses: " + str(pat))
    glass_node_count = 0
    glass_prims = []
    try:
        g_astra = read_glb_json(chars_dir / "zzz_astra" / "model.glb")
        nodes = g_astra.get("nodes") or []
        meshes = g_astra.get("meshes") or []
        gmats = g_astra.get("materials") or []
        for n in nodes:
            nm = n.get("name") or ""
            if re.match(r"^Astra_Sunglasses$", nm):
                glass_node_count += 1
                mi = n.get("mesh")
                if mi is None or mi >= len(meshes):
                    astra_fail.append("Astra_Sunglasses node has no mesh")
                    continue
                mesh = meshes[mi]
                for prim in mesh.get("primitives") or []:
                    mti = prim.get("material")
                    if mti is not None and mti < len(gmats):
                        glass_prims.append(gmats[mti].get("name"))
        if glass_node_count != 1:
            astra_fail.append("GLB nodes matching ^Astra_Sunglasses$ = " + str(glass_node_count) + " expected 1")
        if sorted(x for x in glass_prims if x) != sorted(["MAT_Astra_Sunglasses", "MAT_Astra_Sunglasses_T"]):
            astra_fail.append("Astra_Sunglasses primitives materials=" + brief(glass_prims) + " expected 2 (MAT_Astra_Sunglasses, MAT_Astra_Sunglasses_T)")
    except Exception as exc:
        astra_fail.append("astra GLB read failed: " + str(exc))
    check("zzz.astra_glasses", "zzz", "zzz_astra partGroups: weapon preserved + glasses on/off appended (default on, ^Astra_Sunglasses$, empty off, hidePatterns untouched)",
          astra_fail, detail_ok="glasses group exact expected shape; weapon unchanged; 1 GLB node ^Astra_Sunglasses$ with 2 primitives (MAT_Astra_Sunglasses + _T); hidePatterns unchanged",
          data={"glassesGroup": glasses, "glbNodesMatched": glass_node_count, "glbPrimitiveMaterials": glass_prims})
    extra["astraPartGroups"] = {"before": pg_old, "after": pg_cur, "added": glasses}

    # ---------------- WuWa 1105 glass (only WuWa data change) ----------------
    wu_fail = []
    wu_glass = ov_top.get(("wuwa_1105", GLASS_MAT))
    if wu_glass is None:
        wu_fail.append("wuwa_1105/" + GLASS_MAT + ": override missing")
    else:
        label = "wuwa_1105/" + GLASS_MAT
        bc = wu_glass["colors"].get("_BaseColor")
        if not isinstance(bc, list) or len(bc) != 4:
            wu_fail.append(label + ": colors._BaseColor must be color4, got " + brief(bc))
        else:
            for i, expv in enumerate((0.88, 0.93, 1.0)):
                if not close(bc[i], expv, 1e-6):
                    wu_fail.append(label + ": _BaseColor[" + str(i) + "]=" + repr(bc[i]) + " expected " + repr(expv))
            if not (is_number(bc[3]) and 0.28 <= float(bc[3]) <= 0.40):
                wu_fail.append(label + ": _BaseColor alpha=" + repr(bc[3]) + " expected initial 0.32 (allowed tune 0.28-0.40)")
        f = wu_glass["floats"]
        for key, val in (("_ZWrite", 0.0), ("_Cutoff", 0.0), ("_SpecialMode", 0.0), ("_Cull", 0.0),
                         ("_SrcBlend", 5.0), ("_DstBlend", 10.0)):
            expect_num(wu_fail, label, f, key, val, 1e-9)
        if wu_glass["textures"].get("_BaseMap") != "T_GlassHeightLight_D.png":
            wu_fail.append(label + ": textures._BaseMap=" + repr(wu_glass["textures"].get("_BaseMap")) + " expected T_GlassHeightLight_D.png")
        if "_ForceOpaqueAlpha" in f and not (is_number(f["_ForceOpaqueAlpha"]) and float(f["_ForceOpaqueAlpha"]) == 0.0):
            wu_fail.append(label + ": _ForceOpaqueAlpha must stay 0 for transparent glass")
    check("wuwa.1105_glass", "wuwa", "wuwa_1105 Glass _BaseColor=[0.88,0.93,1.0,alpha in 0.28-0.40] (initial 0.32); _ZWrite=0/_Cutoff=0/_Cull=0/_SrcBlend=5/_DstBlend=10 unchanged",
          wu_fail, detail_ok="Glass _BaseColor=[0.88,0.93,1.0,0.32]; _ZWrite=0 _Cutoff=0 _SpecialMode=0 _Cull=0 _SrcBlend=5 _DstBlend=10; _BaseMap unchanged",
          data={"glassBaseColor": (wu_glass or {}).get("colors", {}).get("_BaseColor")})
    extra["wuwaGlass"] = {"material": GLASS_MAT, "baseColor": (wu_glass or {}).get("colors", {}).get("_BaseColor")}


    # ---------------- new-key policy / global switch matrix ----------------
    new_occ = []
    for cid in sorted(manifests):
        tmp = []
        collect_new_keys(manifests[cid], "", tmp)
        for o in tmp:
            o["cid"] = cid
            o["lane"] = lane_of.get(cid)
            new_occ.append(o)
    WL_ALLOWED = {"_RampMode", "_RegionSmoothness", "_RegionSmoothness1", "_RegionSmoothness2",
                  "_RegionSmoothness3", "_RegionSmoothness4", "_RegionBias"} | set(COLOR_NEW) | {"_RegionMap"}

    def occ_active(o):
        if o["key"] in COLOR_NEW or o["key"] in TEXTURE_NEW:
            return True
        return not (is_number(o["value"]) and float(o["value"]) == 0.0)

    def occ_allowed(o):
        lane = o["lane"]
        key = o["key"]
        parts = o["path"].split("/")
        top = (len(parts) == 5 and parts[0] == "rendering" and parts[1] == "materialOverrides"
               and parts[3] in ("floats", "colors", "textures"))
        if lane == "zzz" and top:
            cid = o["cid"]
            mat = parts[2]
            if (cid, mat) in wl_set:
                return key in WL_ALLOWED
            if (cid, mat) in face_set:
                return key == "_FaceSdfMode"
        if lane == "endfield" and top and key == "_ForceOpaqueAlpha":
            cid = o["cid"]
            mat = parts[2]
            am = ef_modes.get(cid, {}).get(mat)
            if am in ("NONE", "OPAQUE"):
                return is_number(o["value"]) and float(o["value"]) == 1.0
            if am in ("MASK", "BLEND"):
                return is_number(o["value"]) and float(o["value"]) == 0.0
        return None

    lane_off = {l: [] for l in LANES}
    lane_occ_count = Counter()
    for o in new_occ:
        lane_occ_count[o["lane"]] += 1
        if occ_allowed(o) is True:
            continue
        if not occ_active(o):
            continue
        lane_off[o["lane"]].append(o["cid"] + ":" + o["path"] + "=" + brief(o["value"]))

    def lane_key_counts(lane):
        return dict(Counter(o["key"] for o in new_occ if o["lane"] == lane))

    check("switches.gfl2_zero", "switches", "GFL2 155 + 2 fixture: every new switch/texture key is 0 or absent (0 active)",
          lane_off["gfl2"], detail_ok="0 active new-key occurrences in 157 manifests (" + str(lane_occ_count["gfl2"]) + " key occurrences total, all zero/absent)",
          data={"occurrences": lane_occ_count["gfl2"], "byKey": lane_key_counts("gfl2")})
    check("switches.wuwa_zero", "switches", "WuWa 11: every new switch/texture key is 0 or absent (W2 mode1 not enabled)",
          lane_off["wuwa"], detail_ok="0 active new-key occurrences in 11 manifests (" + str(lane_occ_count["wuwa"]) + " key occurrences total)",
          data={"occurrences": lane_occ_count["wuwa"], "byKey": lane_key_counts("wuwa")})
    check("switches.endfield_policy", "switches", "Endfield: only _ForceOpaqueAlpha active (1 on OPAQUE / 0 on MASK+BLEND); all other new keys absent/0",
          lane_off["endfield"], detail_ok="85 _ForceOpaqueAlpha occurrences (67 ones + 18 zeros); 0 other active new keys",
          data={"occurrences": lane_occ_count["endfield"], "byKey": lane_key_counts("endfield")})
    check("switches.zzz_policy", "switches", "ZZZ: only 35 whitelist ramp keys and 18 _FaceSdfMode=1 active; no other new keys active",
          lane_off["zzz"], detail_ok="only whitelist ramp keys (35) + _FaceSdfMode (18) active; 0 other active new keys",
          data={"occurrences": lane_occ_count["zzz"], "byKey": lane_key_counts("zzz")})

    by_key = {}
    for o in new_occ:
        by_key.setdefault(o["key"], []).append(o)
    matrix = {}
    for k in NEW_PROPERTY_NAMES:
        os_ = by_key.get(k, [])
        numeric = [float(o["value"]) for o in os_ if is_number(o["value"])]
        matrix[k] = {"occurrences": len(os_), "active": sum(1 for o in os_ if occ_active(o)),
                     "zero": sum(1 for x in numeric if x == 0.0),
                     "value1": sum(1 for x in numeric if x == 1.0),
                     "value2": sum(1 for x in numeric if x == 2.0)}
    gm_fail = []
    f1 = by_key.get("_ForceOpaqueAlpha", [])
    f1_ones = [o for o in f1 if is_number(o["value"]) and float(o["value"]) == 1.0]
    if len(f1_ones) != 67:
        gm_fail.append("_ForceOpaqueAlpha==1 occurrences=" + str(len(f1_ones)) + " expected 67")
    if any(o["lane"] != "endfield" for o in f1_ones):
        gm_fail.append("_ForceOpaqueAlpha==1 outside endfield: " + brief([o["cid"] for o in f1_ones if o["lane"] != "endfield"]))
    f1_bad = [o for o in f1 if not (is_number(o["value"]) and float(o["value"]) in (0.0, 1.0))]
    if f1_bad:
        gm_fail.append("_ForceOpaqueAlpha non-0/1 values: " + brief([(o["cid"], o["value"]) for o in f1_bad][:10]))
    rm = by_key.get("_RampMode", [])
    rm2 = [o for o in rm if is_number(o["value"]) and float(o["value"]) == 2.0]
    if set((o["cid"], o["path"].split("/")[2]) for o in rm2) != wl_set:
        gm_fail.append("_RampMode==2 material set != 35 whitelist")
    if any(is_number(o["value"]) and float(o["value"]) == 1.0 for o in rm):
        gm_fail.append("_RampMode==1 (WuWa5Row) present in production manifests")
    if any(not (is_number(o["value"]) and float(o["value"]) in (0.0, 2.0)) for o in rm):
        gm_fail.append("_RampMode has values outside {0,2}")
    fs = by_key.get("_FaceSdfMode", [])
    fs1 = [o for o in fs if is_number(o["value"]) and float(o["value"]) == 1.0]
    if set((o["cid"], o["path"].split("/")[2]) for o in fs1) != face_set:
        gm_fail.append("_FaceSdfMode==1 material set != 18 _SpecialMode==4 overrides")
    if any(is_number(o["value"]) and float(o["value"]) == 2.0 for o in fs):
        gm_fail.append("_FaceSdfMode==2 (ApproxFlippedX variant) present in build-state production manifests")
    if any(not (is_number(o["value"]) and float(o["value"]) in (0.0, 1.0)) for o in fs):
        gm_fail.append("_FaceSdfMode has values outside {0,1}")
    for k in ("_RampV", "_ShadowLutSize", "_ShadowLutFlipV", "_ShadowLutStrength"):
        act = [o for o in by_key.get(k, []) if occ_active(o)]
        if act:
            gm_fail.append(k + " active in build state: " + brief([(o["cid"], o["path"], o["value"]) for o in act][:8]))
    for k in ("_RegionSmoothness", "_RegionSmoothness1", "_RegionSmoothness2", "_RegionSmoothness3", "_RegionSmoothness4", "_RegionBias") + tuple(COLOR_NEW):
        n = len(by_key.get(k, []))
        if n != 35:
            gm_fail.append(k + " occurrences=" + str(n) + " expected 35 (whitelist only)")
    if len(by_key.get("_RegionMap", [])) != 35:
        gm_fail.append("_RegionMap texture refs=" + str(len(by_key.get("_RegionMap", []))) + " expected 35")
    if len(by_key.get("_ShadowLutTex", [])) != 0:
        gm_fail.append("_ShadowLutTex refs=" + str(len(by_key.get("_ShadowLutTex", []))) + " expected 0 in build state")
    check("switches.global_matrix", "switches", "global switch matrix: ForceOpaque=1:67, RampMode=2:35, FaceSdfMode=1:18; no RampMode=1 / FaceSdf=2 / RampV / LUT active; 35 palette sets",
          gm_fail, detail_ok="ForceOpaque=1:67 (endfield only); RampMode=2:35; FaceSdfMode=1:18; RampMode=1:0; FaceSdfMode=2:0; LUT/RampV inactive; palette keys 35 each",
          data=matrix)
    extra["switches"] = matrix
    extra["counts"]["newKeyOccurrences"] = len(new_occ)

    # ========================================================================= #
    # Delta vs frozen v19 snapshot: only the documented changes per lane
    # ========================================================================= #
    def load_v19(cid):
        return load_json_file(snap_chars / cid / "pet.manifest.json")

    # ---- Endfield delta: only _ForceOpaqueAlpha on 85 overrides
    ed_fail = []
    ed_diff_mats = set()
    ed_diff_count = 0
    for cid in endfield_ids:
        try:
            old = load_v19(cid)
        except Exception as exc:
            ed_fail.append(cid + ": v19 snapshot manifest load failed: " + str(exc))
            continue
        for d in json_diff(old, manifests.get(cid) or {}):
            ed_diff_count += 1
            parts = d["path"].split("/")
            if (len(parts) == 5 and parts[0] == "rendering" and parts[1] == "materialOverrides"
                    and parts[3] == "floats" and parts[4] == "_ForceOpaqueAlpha"):
                ed_diff_mats.add((cid, parts[2]))
            else:
                ed_fail.append(cid + ": unexpected change " + d["path"] + " (" + d["op"] + ", " + str(d.get("before")) + " -> " + str(d.get("after")) + ")")
    ef_override_set = set((c, m) for (c, m) in ov_top if lane_of.get(c) == "endfield")
    if ed_diff_mats != ef_override_set:
        ed_fail.append("_ForceOpaqueAlpha diffs=" + str(len(ed_diff_mats)) + " != endfield overrides=" + str(len(ef_override_set)) + "; missing=" + brief(sorted(ef_override_set - ed_diff_mats)[:10]))
    if ed_diff_count != 85:
        ed_fail.append("endfield diff entries=" + str(ed_diff_count) + " expected 85 (one added flag per override)")
    check("delta.endfield_only_flag", "delta", "Endfield vs v19 snapshot: only floats._ForceOpaqueAlpha added on 85 overrides; no other field changed",
          ed_fail, detail_ok="85/85 overrides only add floats._ForceOpaqueAlpha; 0 other diffs",
          data={"diffCount": ed_diff_count, "changedOverrides": len(ed_diff_mats)})

    # ---- WuWa delta: wuwa_1105 only Glass _BaseColor; other 10 manifests byte-identical
    wud_fail = []
    wu_changed_paths = []
    wu_other_identical = 0
    for cid in sorted(c for c, b in base_chars.items() if b.get("game") == "wuwa"):
        try:
            old = load_v19(cid)
        except Exception as exc:
            wud_fail.append(cid + ": v19 snapshot manifest load failed: " + str(exc))
            continue
        cur = manifests.get(cid)
        if cur is None:
            wud_fail.append(cid + ": manifest missing")
            continue
        diffs = json_diff(old, cur)
        if cid == "wuwa_1105":
            prefix = "rendering/materialOverrides/" + GLASS_MAT + "/colors/_BaseColor"
            allowed = [d for d in diffs if d["path"] == prefix or d["path"].startswith(prefix + "/")]
            others = [d for d in diffs if d not in allowed]
            for d in allowed:
                wu_changed_paths.append(d["path"] + " (" + d["op"] + ": " + str(d.get("before")) + " -> " + str(d.get("after")) + ")")
            if not allowed:
                wud_fail.append("wuwa_1105: no Glass _BaseColor diff vs v19 (only allowed change missing)")
            for d in others:
                wud_fail.append("wuwa_1105: unexpected change " + d["path"] + " (" + d["op"] + ")")
            if cur_manifest[cid]["sha256"] == base_chars[cid].get("manifest_sha256"):
                wud_fail.append("wuwa_1105: manifest sha equals baseline unexpectedly")
        else:
            if diffs:
                wud_fail.append(cid + ": unexpected changes " + brief([d["path"] for d in diffs][:8]))
            if cur_manifest[cid]["sha256"] != base_chars[cid].get("manifest_sha256"):
                wud_fail.append(cid + ": manifest sha256 != baseline")
            else:
                wu_other_identical += 1
    if wu_other_identical != 10:
        wud_fail.append("other WuWa manifests byte-identical=" + str(wu_other_identical) + " expected 10")
    check("delta.wuwa_only_glass", "delta", "WuWa vs v19 snapshot: only wuwa_1105 Glass colors._BaseColor changed (RGB + alpha); 10 other manifests byte-identical",
          wud_fail, detail_ok="wuwa_1105: only Glass _BaseColor elements changed (" + str(len(wu_changed_paths)) + " scalar diffs); other 10 manifests sha256 == baseline",
          data={"wuwa1105Changes": wu_changed_paths, "otherManifestsIdentical": wu_other_identical})

    # ---- ZZZ delta: only whitelist ramp keys / FaceSdf flag / astra glasses group
    WL_FLOAT_DIFF_OK = {"_RampMode", "_RampStrength", "_RampIndiStrength", "_RegionBias",
                        "_RegionSmoothness", "_RegionSmoothness1", "_RegionSmoothness2",
                        "_RegionSmoothness3", "_RegionSmoothness4"}
    zd_fail = []
    zd_diff_count = 0
    zd_changed_mats = set()
    zd_unexpected = []
    for cid in zzz_ids:
        try:
            old = load_v19(cid)
        except Exception as exc:
            zd_fail.append(cid + ": v19 snapshot manifest load failed: " + str(exc))
            continue
        for d in json_diff(old, manifests.get(cid) or {}):
            zd_diff_count += 1
            path = d["path"]
            parts = path.split("/")
            ok = False
            if len(parts) == 5 and parts[0] == "rendering" and parts[1] == "materialOverrides":
                mat = parts[2]
                sec = parts[3]
                key = parts[4]
                if (cid, mat) in wl_set:
                    if (sec == "floats" and key in WL_FLOAT_DIFF_OK) or (sec == "colors" and key in set(COLOR_NEW)) or (sec == "textures" and key == "_RegionMap"):
                        ok = True
                        zd_changed_mats.add((cid, mat))
                elif (cid, mat) in face_set and sec == "floats" and key == "_FaceSdfMode":
                    ok = True
                    zd_changed_mats.add((cid, mat))
            elif cid == "zzz_astra" and path == "rendering/partGroups/1" and d["op"] == "add":
                ok = True
            if not ok:
                zd_fail.append(cid + ": unexpected change " + path + " (" + d["op"] + ")")
                zd_unexpected.append(cid + ":" + path)
    expected_changed = wl_set | face_set
    missing_changed = sorted(expected_changed - zd_changed_mats)
    if missing_changed:
        zd_fail.append("materials with expected changes missing: " + brief([c + "/" + m for c, m in missing_changed][:20]))
    if wl_set & face_set:
        zd_fail.append("whitelist and FaceSdf sets unexpectedly overlap: " + brief(sorted(wl_set & face_set)))
    check("delta.zzz_only_whitelist", "delta", "ZZZ vs v19 snapshot: only 35 whitelist ramp keys / 18 _FaceSdfMode / astra partGroups appended; 19 other palette materials untouched",
          zd_fail, detail_ok="changed materials=53/53 (35 ramp + 18 faceSdf); " + str(zd_diff_count) + " allowed diffs; 0 unexpected",
          data={"diffCount": zd_diff_count, "changedMaterialCount": len(zd_changed_mats), "unexpected": zd_unexpected[:30]})

    audit.note("  Endfield _ForceOpaqueAlpha=1 (67) by character:")
    for cid in endfield_ids:
        mats = [m for c, m in ef_flag1 if c == cid]
        audit.note("    " + cid + " (" + str(len(mats)) + "): " + ", ".join(mats))


    # ========================================================================= #
    # Shader static checks (current vs baseline commit blob)
    # ========================================================================= #
    def run_shader_checks():
        cur = read_text(root / SHADER_REL)
        rc_s, base_out, base_err = git(root, "show", BASELINE_COMMIT + ":" + SHADER_REL)
        if rc_s != 0:
            raise RuntimeError("git show baseline shader failed: " + base_err.strip())
        base = base_out
        bp = parse_properties(base)
        cp = parse_properties(cur)
        bc = parse_cbuffer(base)
        cc = parse_cbuffer(cur)
        bprag = parse_pragmas(base)
        cprag = parse_pragmas(cur)
        base_by = {p["name"]: p for p in bp}
        cur_by = {p["name"]: p for p in cp}
        added = [p["name"] for p in cp if p["name"] not in base_by]
        removed = [p["name"] for p in bp if p["name"] not in cur_by]
        existing_changed = []
        for n, p in base_by.items():
            q = cur_by.get(n)
            if q is None:
                continue
            if (p["attr"], p["label"], p["type"], p["default"]) != (q["attr"], q["label"], q["type"], q["default"]):
                existing_changed.append(n)
        prefix_order_ok = [p["name"] for p in cp[:len(bp)]] == [p["name"] for p in bp]
        pf = []
        if len(added) != 25:
            pf.append("new Properties count=" + str(len(added)) + " expected 25: " + brief(added))
        if set(added) != set(NEW_PROPERTY_NAMES):
            pf.append("new Properties set mismatch: missing=" + brief(sorted(set(NEW_PROPERTY_NAMES) - set(added))) + " unexpected=" + brief(sorted(set(added) - set(NEW_PROPERTY_NAMES))))
        if removed:
            pf.append("removed Properties: " + brief(removed))
        if existing_changed:
            pf.append("existing Properties modified: " + brief(existing_changed))
        if not prefix_order_ok:
            pf.append("existing Properties not kept as an unchanged prefix (order changed)")
        check("shader.properties_added_25", "shader", "Properties: exactly 25 new (13 scalar + 10 color + 2 texture); existing 82 untouched; 0 removed",
              pf, detail_ok=str(len(bp)) + " -> " + str(len(cp)) + " Properties; +25 = 13 half scalar + 10 color4 + 2 textures",
              data={"baselineCount": len(bp), "currentCount": len(cp), "added": added, "removed": removed, "existingChanged": existing_changed})
        extra["counts"]["shaderPropertiesBaseline"] = len(bp)
        extra["counts"]["shaderPropertiesCurrent"] = len(cp)
        extra["counts"]["shaderNewProperties"] = len(added)

        df = []
        for name, exp_attr, exp_type, exp_default in PROPERTY_SPECS:
            p = cur_by.get(name)
            if p is None:
                df.append(name + ": missing")
                continue
            if compact(p["attr"]) != exp_attr:
                df.append(name + ": attr [" + p["attr"] + "] expected [" + exp_attr + "]")
            if compact(p["type"]) != compact(exp_type):
                df.append(name + ": type " + repr(p["type"]) + " expected " + repr(exp_type))
            if compact(p["default"]) != compact(exp_default):
                df.append(name + ": default " + repr(p["default"]) + " expected " + repr(exp_default))
        check("shader.property_defaults_enums", "shader", "25 new Properties types/defaults/enums: _RampMode enum WuWa5Row=1/ZZZ5Region=2; _FaceSdfMode enum Legacy=0/Approx=1/ApproxFlippedX=2; defaults all 0/0.05/0.1/32",
              df, detail_ok="all 25 property attrs/types/defaults match design; ApproxFlippedX=2 + WuWa5Row=1 + ZZZ5Region=2 present",
              data={n: {"attr": cur_by.get(n, {}).get("attr"), "type": cur_by.get(n, {}).get("type"), "default": cur_by.get(n, {}).get("default")} for n, _a, _t, _d in PROPERTY_SPECS})

        base_c = [(x["type"], x["name"]) for x in bc]
        cur_c = [(x["type"], x["name"]) for x in cc]
        base_names = [n for _t, n in base_c]
        cur_names = [n for _t, n in cur_c]
        added_c = [x for x in cc if x["name"] not in set(base_names)]
        removed_c = [x for x in bc if x["name"] not in set(cur_names)]
        cf = []
        if len(added_c) != 23:
            cf.append("new CBUFFER entries=" + str(len(added_c)) + " expected 23")
        if set(x["name"] for x in added_c) != set(CBUF_EXPECTED):
            cf.append("new CBUFFER set mismatch: missing=" + brief(sorted(set(CBUF_EXPECTED) - set(x["name"] for x in added_c))) + " unexpected=" + brief(sorted(set(x["name"] for x in added_c) - set(CBUF_EXPECTED))))
        if removed_c:
            cf.append("removed CBUFFER entries: " + brief([x["name"] for x in removed_c]))
        if cur_c[:len(base_c)] != base_c:
            cf.append("existing CBUFFER entries not kept unchanged as prefix")
        for x in added_c:
            exp = CBUF_EXPECTED.get(x["name"])
            if exp is None:
                cf.append("unexpected CBUFFER entry: " + x["name"] + " (" + x["type"] + ")")
            elif x["type"] != exp:
                cf.append(x["name"] + ": CBUFFER type " + x["type"] + " expected " + exp)
        tc = Counter(x["type"] for x in added_c)
        if dict(tc) != {"half": 13, "half4": 10}:
            cf.append("new CBUFFER type counts=" + brief(dict(tc)) + " expected {'half': 13, 'half4': 10}")
        check("shader.cbuffer_added_23", "shader", "UnityPerMaterial CBUFFER: +23 = 13 half scalars + 10 half4 colors (1:1 with Properties, appended after existing 66 entries)",
              cf, detail_ok="66 -> 89 CBUFFER entries; +23 = 13 half + 10 half4; existing 66 prefix unchanged; every new non-texture Property has a matching CBUFFER field",
              data={"baselineEntries": len(bc), "currentEntries": len(cc), "added": [x["name"] for x in added_c], "typeCounts": dict(tc)})
        extra["counts"]["cbufferBaselineEntries"] = len(bc)
        extra["counts"]["cbufferCurrentEntries"] = len(cc)
        extra["counts"]["cbufferNewEntries"] = len(added_c)

        tf = []
        cbuf_names = set(cur_names)
        i_fwd = cur.find('Name "ForwardLit"')
        i_shadow = cur.find('Name "ShadowCaster"')
        for tex in TEXTURE_NEW:
            if tex in cbuf_names:
                tf.append(tex + " must NOT be in CBUFFER")
            dec = len(re.findall(r"TEXTURE2D\(" + re.escape(tex) + r"\)", cur))
            sam = len(re.findall(r"SAMPLER\(sampler_" + re.escape(tex.lstrip("_")) + r"\)", cur))
            if dec != 1:
                tf.append(tex + ": TEXTURE2D declarations=" + str(dec) + " expected 1 (ForwardLit only)")
            if sam != 1:
                tf.append(tex + ": SAMPLER declarations=" + str(sam) + " expected 1 (ForwardLit only)")
            pos_t = cur.find("TEXTURE2D(" + tex + ")")
            if not (i_fwd >= 0 and i_shadow > i_fwd and i_fwd < pos_t < i_shadow):
                tf.append(tex + ": declaration is not inside the ForwardLit pass")
            if re.search(r"\b" + re.escape(tex) + r"_ST\b", cur):
                tf.append(tex + "_ST must not exist")
        s_code = strip_comments(cur)
        mcb = re.search(r"CBUFFER_START\(UnityPerMaterial\).*?CBUFFER_END", s_code, re.S)
        if not mcb:
            tf.append("CBUFFER block not found")
        else:
            outside = s_code[:mcb.start()] + s_code[mcb.end():]
            loose = []
            for name in SCALAR_NEW + COLOR_NEW:
                pat = re.compile(r"(?:^|[;{}\n])\s*(?:half4?|float4?|float3|float2)\s+(?:[A-Za-z_]\w*\s*,\s*)*" + re.escape(name) + r"\s*(?:,|;|=)")
                if pat.search(outside):
                    loose.append(name)
            if loose:
                tf.append("new non-texture properties declared outside CBUFFER: " + brief(loose))
        check("shader.textures_outside_cbuffer", "shader", "2 new textures (_RegionMap/_ShadowLutTex) are NOT in CBUFFER; each declared once (TEXTURE2D+SAMPLER) only in ForwardLit; no loose uniforms",
              tf, detail_ok="_RegionMap/_ShadowLutTex: 1 TEXTURE2D + 1 SAMPLER each, inside ForwardLit only, not in CBUFFER; 23 non-texture new fields only in CBUFFER",
              data={"forwardLitStart": i_fwd, "shadowCasterStart": i_shadow, "cbufferNewNames": cur_names[-23:]})

        kf = []
        bk = keyword_pragmas(bprag)
        ck = keyword_pragmas(cprag)
        added_kw = sorted((Counter(ck) - Counter(bk)).elements())
        removed_kw = sorted((Counter(bk) - Counter(ck)).elements())
        if added_kw:
            kf.append("new keyword pragmas: " + brief(added_kw))
        if removed_kw:
            kf.append("removed keyword pragmas: " + brief(removed_kw))
        if cprag != bprag:
            kf.append("#pragma lines changed: added=" + brief(sorted((Counter(cprag) - Counter(bprag)).elements())) + " removed=" + brief(sorted((Counter(bprag) - Counter(cprag)).elements())))
        base_st = parse_st_names(strip_comments(base))
        cur_st = parse_st_names(strip_comments(cur))
        if cur_st != base_st:
            kf.append("_ST names changed: baseline=" + brief(base_st) + " current=" + brief(cur_st))
        if any(n.endswith("_ST") for n in NEW_PROPERTY_NAMES):
            kf.append("new _ST property found in new Properties list")
        check("shader.no_new_keyword_or_st", "shader", "no new variant/keyword #pragma (0 new keywords) and no new _ST properties (only _BaseMap_ST)",
              kf, detail_ok="all " + str(len(cprag)) + " #pragma lines identical to baseline; new keyword pragmas=0; _ST set == " + brief(cur_st),
              data={"baselinePragmas": bprag, "currentPragmas": cprag, "baselineKeywords": bk, "currentKeywords": ck, "stNames": cur_st})
        extra["counts"]["newKeywordPragmas"] = len(added_kw)

        code = strip_comments(cur)
        sq = squash(code)
        base_code = strip_comments(base)
        ff = []
        flip_stmt = "if (_FaceSdfMode > 1.5h) sdfUV.x = 1.0 - sdfUV.x;"
        if sq.count(flip_stmt) != 1:
            ff.append("expected exactly 1 flip statement, found " + str(sq.count(flip_stmt)))
        id_special = code.find("if (_SpecialMode >= 3.5 && _SpecialMode < 4.5)")
        id_use = code.find("if (_UseBlendTex > 0.5)", id_special if id_special >= 0 else 0)
        id_flip = code.find(flip_stmt)
        id_branch = code.find("if (_FaceSdfMode > 0.5h)", id_use if id_use >= 0 else 0)
        if not (id_special >= 0 and id_use > id_special and id_flip > id_use and id_branch > id_flip):
            ff.append("ordering check failed: expected SpecialMode==4 block < _UseBlendTex block < flip < _FaceSdfMode>0.5 mode1 branch")
        id_count = len(re.findall(r"\b_FaceSdfMode\b", code))
        if id_count != 4:
            ff.append("_FaceSdfMode occurrences=" + str(id_count) + " expected 4 (Properties, CBUFFER, flip, branch)")
        start_s = "half sdfSmooth = max(0.14, _FaceShadowSmooth);"
        end_s = "faceCol = lerp(faceCol, albedo.rgb * 1.03h, saturate(faceSpec));"
        try:
            i0 = base_code.index(start_s)
            i1 = base_code.index(end_s, i0) + len(end_s)
            bl = [l.strip() for l in base_code[i0:i1].splitlines() if l.strip()]
            cl = [l.strip() for l in code.splitlines() if l.strip()]
            found_legacy = any(cl[k:k + len(bl)] == bl for k in range(max(0, len(cl) - len(bl) + 1)))
            if not found_legacy:
                ff.append("legacy face block (sdfSmooth..faceSpec) is not preserved contiguously in the else branch")
        except ValueError as exc:
            ff.append("legacy face block markers missing: " + str(exc))
        for piece in ("zzzT = 1.0 - (horizDot * 0.5 + 0.5)", "sdfSample.r * 0.9h + 0.1h",
                      "lerp(faceSmooth, zzzSdfLit, saturate(sdfSample.a))"):
            if piece not in sq:
                ff.append("mode1 approx FaceSDF formula missing piece: " + piece)
        check("shader.face_sdf_flippedx_and_legacy", "shader", "ApproxFlippedX=2: single flip statement inside mode-1 path; legacy mode-0 face block unchanged",
              ff, detail_ok="_FaceSdfMode occurs 4x; flip only inside _SpecialMode==4/_UseBlendTex before mode>0.5 branch; 13-line legacy face block matches baseline contiguously",
              data={"flipLine": code[:id_flip].count("\n") + 1 if id_flip >= 0 else None, "faceSdfModeOccurrences": id_count})

        uvf = []
        m_var = re.search(r"struct\s+Varyings\s*\{(.*?)\};", code, re.S)
        if not m_var:
            uvf.append("struct Varyings not found")
        else:
            vb = m_var.group(1)
            if not re.search(r"\bfloat2\s+uv\b", vb):
                uvf.append("Varyings has no float2 uv")
            if not re.search(r"\bfloat2\s+uv0\b", vb):
                uvf.append("Varyings has no float2 uv0")
        if "OUT.uv = TRANSFORM_TEX(IN.uv, _BaseMap);" not in sq:
            uvf.append("vert missing OUT.uv = TRANSFORM_TEX(IN.uv, _BaseMap); (tiled _BaseMap uv)")
        if "OUT.uv0 = IN.uv;" not in sq:
            uvf.append("vert missing OUT.uv0 = IN.uv; (raw uv)")
        if "float2 sdfUV = IN.uv0;" not in sq:
            uvf.append("FaceSDF sdfUV is not initialised from IN.uv0")
        if "SAMPLE_TEXTURE2D_LOD(_RegionMap, sampler_RegionMap, IN.uv0, 0)" not in sq:
            uvf.append("_RegionMap is not sampled with IN.uv0 (raw uv)")
        if "half nb = SAMPLE_TEXTURE2D(_BumpMap, sampler_BumpMap, IN.uv).b;" not in sq:
            uvf.append("mode2 normal-B bias is not sampled from _BumpMap with IN.uv (tiled uv)")
        if re.search(r"_RegionMap,\s*sampler_RegionMap,\s*IN\.uv\s*[,)]", sq):
            uvf.append("_RegionMap sampled with IN.uv (must be IN.uv0)")
        if "sdfUV = IN.uv;" in sq:
            uvf.append("FaceSDF sdfUV initialised/assigned from IN.uv (must be IN.uv0)")
        check("shader.uv_fields", "shader", "Varyings uv/uv0: _RegionMap + FaceSDF use IN.uv0 (raw), _BumpMap normal-B uses IN.uv (after _BaseMap_ST); vert sets both",
              uvf, detail_ok="Varyings has uv+uv0; OUT.uv=TRANSFORM_TEX(IN.uv,_BaseMap), OUT.uv0=IN.uv; RegionMap & sdfUV use IN.uv0; BumpMap mode2 uses IN.uv",
              data={"uv0Uses": [l.strip() for l in code.splitlines() if "IN.uv0" in l][:12]})

        fo = []
        req_fo = [
            "half forceOpaque = (_ForceOpaqueAlpha > 0.5h && _ZWrite > 0.5h && _Cutoff <= 0.001h) ? 1.0h : 0.0h;",
            "if (forceOpaque < 0.5h) clip(albedo.a - _Cutoff);",
            "half opaqueOutAlpha = (forceOpaque > 0.5h) ? 1.0h : albedo.a;",
            "return half4(eyeCol, opaqueOutAlpha);",
            "return half4(ApplySoftFilmicShoulder(faceCol, _FilmicShoulder * 0.7h), opaqueOutAlpha);",
            "return half4(gemColor, opaqueOutAlpha);",
            "half outAlphaFinal = opaqueOutAlpha;",
        ]
        for r_ in req_fo:
            if r_ not in sq:
                fo.append("missing: " + r_)
        for old in ("return half4(eyeCol, albedo.a);", "return half4(gemColor, albedo.a);", "half outAlphaFinal = albedo.a;"):
            if old in sq:
                fo.append("old alpha path still present: " + old)
        if sq.count("opaqueOutAlpha") < 5:
            fo.append("opaqueOutAlpha occurrences=" + str(sq.count("opaqueOutAlpha")) + " expected >=5 (declaration + 3 returns + outAlphaFinal)")
        check("shader.forceopaque_impl", "shader", "P0-2 forward-lit: forceOpaque hard gate (_ForceOpaqueAlpha>0.5 && _ZWrite>0.5 && _Cutoff<=0.001), conditional clip, opaqueOutAlpha on 4 alpha returns + outAlphaFinal",
              fo, detail_ok="hard gate + conditional clip + opaqueOutAlpha on eye/face/gem returns + outAlphaFinal; old albedo.a alpha returns removed",
              data={"opaqueOutAlphaCount": sq.count("opaqueOutAlpha"), "forceOpaqueCount": sq.count("forceOpaque")})

        rb = []
        for s_ in ("if (_RampMode > 1.5h)", "if (_RampMode > 0.5h)",
                   "half3 AnimePick5(float idx, half3 c0, half3 c1, half3 c2, half3 c3, half3 c4)",
                   "if (_ShadowLutStrength > 0.001h)",
                   "SAMPLE_TEXTURE2D_LOD(_ShadowLutTex, sampler_ShadowLutTex",
                   "if (_FaceSdfMode > 0.5h)",
                   "sdfSample.r * 0.9h + 0.1h"):
            if s_ not in sq:
                rb.append("missing: " + s_)
        check("shader.ramp_lut_branches", "shader", "mode branches present: _RampMode 1/2 + AnimePick5, _FaceSdfMode mode1, _ShadowLutStrength 3D LUT sampling (mode0 tail); mode0 legacy ramp formula kept",
              rb, detail_ok="RampMode>1.5 / >0.5, AnimePick5, FaceSdfMode>0.5, ShadowLutStrength>0.001 + _ShadowLutTex sampler present; legacy ramp expressions kept",
              data={})

    try:
        run_shader_checks()
    except Exception as exc:
        audit.add("shader.internal_error", "shader", "shader static checks executed", False, detail=type(exc).__name__ + ": " + str(exc))


    # ========================================================================= #
    # MaterialBinder / CameraFitter / PetCharacterManager static checks
    # ========================================================================= #
    def run_binder_checks():
        binder = read_text(root / BINDER_REL)
        bsq = squash(strip_comments(binder))
        bf = []
        req = [
            'if (m.HasProperty("_ForceOpaqueAlpha") && m.GetFloat("_ForceOpaqueAlpha") > 0.5f)',
            'bool allow = !isGfl2 && !isTransparent && !isEyeBlendOverlay && !fEyeOverlay && !fVeil && !fStocking && fZWrite > 0.5f && fCutoff <= 0.001f;',
            'm.SetFloat("_ForceOpaqueAlpha", 0f);',
            'isTransparent = false;',
            'm.renderQueue = (int)RenderQueue.Geometry;',
        ]
        for r_ in req:
            if r_ not in bsq:
                bf.append("missing: " + r_)
        check("binder.forceopaque_guard", "binder", "MaterialBinder guard: _ForceOpaqueAlpha>0.5 -> allow only if !isGfl2 && !isTransparent && !eye/veil/stocking && fZWrite>0.5 && fCutoff<=0.001; else SetFloat 0; allow sets Geometry",
              bf, detail_ok="guard block present: !isGfl2 + final-state conditions; disallowed -> _ForceOpaqueAlpha=0; allowed -> isTransparent=false + Geometry queue",
              data={"hasIsGfl2": "!isGfl2" in bsq, "setFloatZero": 'm.SetFloat("_ForceOpaqueAlpha", 0f);' in bsq})

        df = []
        for tok, decl, inc in (("diagForceOpaque", "int diagForceOpaque = 0;", "diagForceOpaque++"),
                               ("diagRampMode", "int diagRampMode = 0;", "diagRampMode++"),
                               ("diagFaceSdf", "int diagFaceSdf = 0;", "diagFaceSdf++")):
            if decl not in bsq:
                df.append("missing declaration: " + decl)
            if inc not in bsq:
                df.append("missing increment: " + inc)
        diag_log = "v20={{forceOpaque={diagForceOpaque},rampMode={diagRampMode},faceSdf={diagFaceSdf}}}"
        if diag_log not in bsq:
            df.append("log line missing: " + diag_log)
        check("binder.diag_log_v20", "binder", "MaterialBinder v20 diagnostic counters + log: diagForceOpaque/diagRampMode/diagFaceSdf incremented after guard; log appends v20={forceOpaque=,rampMode=,faceSdf=}",
              df, detail_ok="declarations + increments + log suffix v20={forceOpaque=n,rampMode=n,faceSdf=n} present",
              data={"diagLog": diag_log})

        pf = []
        req2 = [
            'bool isRegionMap = kv.Key == "_RegionMap";',
            'bool isLut = kv.Key == "_RampMap" || isRegionMap || kv.Key == "_ShadowLutTex";',
            'bool allowCompress = !isLut;',
            'LoadTextureCached(fullPath, cache, owner, linear, allowCompress, stripAlphaAndCapAux, isLut, isRegionMap, ref compressedCount, ref cacheHitCount)',
            'bool pointFilter,',
            'tex.filterMode = pointFilter ? FilterMode.Point : FilterMode.Bilinear;',
            '(pointFilter ? "point:" : "")',
            'tex.wrapMode = TextureWrapMode.Clamp;',
            'new Texture2D(2, 2, TextureFormat.RGBA32, !isLut, linear)',
        ]
        for r_ in req2:
            if r_ not in bsq:
                pf.append("missing: " + r_)
        point_lines = [l.strip() for l in binder.splitlines() if "FilterMode.Point" in l]
        if len(point_lines) != 1:
            pf.append("FilterMode.Point lines=" + str(len(point_lines)) + " expected exactly 1 (the pointFilter ternary)")
        if "isLut, isLut," in bsq:
            pf.append("pointFilter argument receives isLut instead of isRegionMap")
        check("binder.regionmap_point_lut_bilinear", "binder", "LUT textures: isLut = _RampMap|_RegionMap|_ShadowLutTex (linear/clamp/no-mip/uncompressed); pass isRegionMap as pointFilter -> FilterMode.Point; _ShadowLutTex stays Bilinear",
              pf, detail_ok="isRegionMap == _RegionMap -> LoadTextureCached(..., isLut, isRegionMap, ...) -> pointFilter ? Point : Bilinear; _ShadowLutTex not isRegionMap -> Bilinear; cache key includes point:",
              data={"filterModePointLines": point_lines})

    def run_camera_checks():
        cf = []
        mgr = ""
        for rel, label in ((CAMERA_REL, "CameraFitter"), (MANAGER_REL, "PetCharacterManager")):
            try:
                txt = read_text(root / rel)
            except Exception as exc:
                cf.append(label + ": read failed: " + str(exc))
                continue
            if label == "PetCharacterManager":
                mgr = txt
            m = re.search(r"string\[\]\s+preferred\s*=\s*\{([^}]*)\}", txt)
            if not m:
                cf.append(label + ": preferred[] array not found")
                continue
            arr = re.findall(r'"([^"]*)"', m.group(1))
            if arr != HEAD_ALIASES:
                cf.append(label + ": preferred=" + brief(arr) + " expected " + brief(HEAD_ALIASES))
        if "StringComparison.OrdinalIgnoreCase" not in mgr:
            cf.append("PetCharacterManager: OrdinalIgnoreCase comparison missing")
        check("camera.head_alias_order_both", "camera", "P0-1: CameraFitter + PetCharacterManager both use exact helper-first list Head_M, Head, Bip001 Head, Bip001Head, Bip001_Head, J_Bip_C_Head (OrdinalIgnoreCase)",
              cf, detail_ok="both preferred[] arrays match the exact 6-name helper-first order; OrdinalIgnoreCase in PetCharacterManager",
              data={"expected": HEAD_ALIASES})

    try:
        run_binder_checks()
    except Exception as exc:
        audit.add("binder.internal_error", "binder", "MaterialBinder static checks executed", False, detail=type(exc).__name__ + ": " + str(exc))
    try:
        run_camera_checks()
    except Exception as exc:
        audit.add("camera.internal_error", "camera", "CameraFitter/PetCharacterManager static checks executed", False, detail=type(exc).__name__ + ": " + str(exc))

    # ========================================================================= #
    # final summary + report
    # ========================================================================= #
    rc_h, head2, _ = git(root, "rev-parse", "HEAD")
    extra["meta"] = {
        "python": sys.version.split()[0],
        "platform": sys.platform,
        "pillow": getattr(Image, "__version__", None) if Image is not None else None,
        "jsonschema": _jsonschema_version(),
        "gitHead": head2.strip(),
        "designDocSha256Actual": design_actual,
        "baselineConfigSha256": baseline.get("configSha256") if isinstance(baseline, dict) else None,
        "baselineTotalHash": baseline.get("manifestTotalHash") if isinstance(baseline, dict) else None,
        "script": str(Path(__file__).resolve()),
    }
    extra["notes"] = audit.notes
    payload = write_report()
    s = payload["summary"]
    print("=" * 100)
    if s["failed"] == 0:
        print("STATIC AUDIT: PASS  (" + str(s["passed"]) + " passed, 0 failed, " + str(s["advisoryFailures"]) + " advisory warning(s))")
    else:
        print("STATIC AUDIT: FAIL  (" + str(s["failed"]) + " failed, " + str(s["passed"]) + " passed, " + str(s["advisoryFailures"]) + " advisory warning(s))")
        print("FAILED CHECKS: " + ", ".join(s["failedIds"]))
    if s["advisoryFailedIds"]:
        print("ADVISORY WARNINGS: " + ", ".join(s["advisoryFailedIds"]))
    print("report: " + str(out_path))
    print("elapsed: " + str(round(time.time() - t0, 2)) + "s")
    print("=" * 100)
    return 0 if payload["ok"] else 1


if __name__ == "__main__":
    sys.exit(main())
