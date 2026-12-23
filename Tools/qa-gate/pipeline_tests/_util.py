"""Shared helpers for DeskPetUnity pipeline unit tests (pure Python; no Unity/Blender needed)."""
from __future__ import annotations

import importlib.util
import json
import struct
import sys
from pathlib import Path

HERE = Path(__file__).resolve().parent
REPO = HERE.parents[2]  # Tools/qa-gate/pipeline_tests -> DeskPetUnity
ASSET_COMPILER = REPO / "Tools" / "asset-compiler"
assert ASSET_COMPILER.is_dir(), f"asset-compiler dir not found from {HERE}: {ASSET_COMPILER}"


def ensure_compiler_paths(*subdirs: str) -> None:
    """Put Tools/asset-compiler[/<subdir>] on sys.path so tests can import real compiler modules."""
    for sub in ("",) + tuple(subdirs):
        p = str(ASSET_COMPILER / sub) if sub else str(ASSET_COMPILER)
        if p not in sys.path:
            sys.path.insert(0, p)


def load_module_from_path(name: str, path: Path):
    """Import a standalone module (e.g. blender_normalize.py) under a unique name."""
    spec = importlib.util.spec_from_file_location(name, path)
    if spec is None or spec.loader is None:
        raise RuntimeError(f"cannot load module {name} from {path}")
    mod = importlib.util.module_from_spec(spec)
    sys.modules[name] = mod
    spec.loader.exec_module(mod)
    return mod


def glb_bytes(gltf: dict, bin_chunk: bytes = b"") -> bytes:
    """Build a minimal valid binary glTF 2.0 container around a JSON dict."""
    payload = json.dumps(gltf, separators=(",", ":")).encode("utf-8")
    payload += b" " * ((4 - len(payload) % 4) % 4)
    chunks = [struct.pack("<I4s", len(payload), b"JSON") + payload]
    if bin_chunk:
        chunk = bin_chunk + b"\x00" * ((4 - len(bin_chunk) % 4) % 4)
        chunks.append(struct.pack("<I4s", len(chunk), b"BIN\x00") + chunk)
    body = b"".join(chunks)
    return struct.pack("<4sII", b"glTF", 2, 12 + len(body)) + body


def write_glb(path: Path, gltf: dict, bin_chunk: bytes = b"") -> Path:
    path = Path(path)
    path.parent.mkdir(parents=True, exist_ok=True)
    path.write_bytes(glb_bytes(gltf, bin_chunk))
    return path
