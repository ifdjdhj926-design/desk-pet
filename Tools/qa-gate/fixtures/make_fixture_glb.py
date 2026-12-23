#!/usr/bin/env python3
"""生成一个「内嵌贴图 + 自带 baseColorTexture」的最小 GLB 验收样例。

用途：验证 DeskPetMaterialGenerator 是否真的把 glTF 自带的基础材质搬到了 toon 材质上。
这个包**没有任何 manifest 材质覆盖**，所以画面颜色只能来自 GLB 本身。
"""
import io, json, struct, sys
from pathlib import Path
from PIL import Image

def make_png(rgba):
    img = Image.new("RGBA", (2, 2), rgba)
    buf = io.BytesIO()
    img.save(buf, format="PNG")
    return buf.getvalue()

def align4(n):
    return (n + 3) & ~3

def build(out_path: Path, color=(40, 200, 90, 255), factor=(1.0, 1.0, 1.0, 1.0)):
    png = make_png(color)

    pos = struct.pack("<12f", -0.6, 0.2, 0.0,  0.6, 0.2, 0.0,  0.6, 1.4, 0.0,  -0.6, 1.4, 0.0)
    uv  = struct.pack("<8f", 0.0, 0.0,  1.0, 0.0,  1.0, 1.0,  0.0, 1.0)
    idx = struct.pack("<6H", 0, 1, 2, 0, 2, 3)

    off_pos = 0
    off_uv = align4(off_pos + len(pos))
    off_idx = align4(off_uv + len(uv))
    off_png = align4(off_idx + len(idx))

    # 注意顺序：先写数据再补 padding，否则会把数据推到错误偏移
    blob = bytearray()
    blob += pos
    blob += b"\x00" * (off_uv - len(blob)); blob += uv
    blob += b"\x00" * (off_idx - len(blob)); blob += idx
    blob += b"\x00" * (off_idx + len(idx) - len(blob))  # 已对齐
    blob += b"\x00" * (off_png - len(blob)); blob += png
    while len(blob) % 4: blob += b"\x00"

    gltf = {
        "asset": {"version": "2.0", "generator": "deskpet-fixture"},
        "scene": 0,
        "scenes": [{"nodes": [0]}],
        "nodes": [{"mesh": 0, "name": "FixtureQuad"}],
        "meshes": [{"name": "fixture_mesh", "primitives": [
            {"attributes": {"POSITION": 0, "TEXCOORD_0": 1}, "indices": 2, "material": 0}]}],
        "materials": [{
            "name": "fixture_material",
            "pbrMetallicRoughness": {
                "baseColorFactor": list(factor),
                "baseColorTexture": {"index": 0},
                "metallicFactor": 0.0,
                "roughnessFactor": 1.0,
            },
            "alphaMode": "OPAQUE",
            "doubleSided": True,
        }],
        "textures": [{"sampler": 0, "source": 0}],
        "images": [{"bufferView": 3, "mimeType": "image/png"}],
        "samplers": [{"magFilter": 9729, "minFilter": 9729, "wrapS": 10497, "wrapT": 10497}],
        "accessors": [
            {"bufferView": 0, "componentType": 5126, "count": 4, "type": "VEC3",
             "min": [-0.6, 0.2, 0.0], "max": [0.6, 1.4, 0.0]},
            {"bufferView": 1, "componentType": 5126, "count": 4, "type": "VEC2"},
            {"bufferView": 2, "componentType": 5123, "count": 6, "type": "SCALAR"},
        ],
        "bufferViews": [
            {"buffer": 0, "byteOffset": off_pos, "byteLength": len(pos), "target": 34962},
            {"buffer": 0, "byteOffset": off_uv, "byteLength": len(uv), "target": 34962},
            {"buffer": 0, "byteOffset": off_idx, "byteLength": len(idx), "target": 34963},
            {"buffer": 0, "byteOffset": off_png, "byteLength": len(png)},
        ],
        "buffers": [{"byteLength": len(blob)}],
    }

    json_bytes = json.dumps(gltf, separators=(",", ":")).encode("utf-8")
    json_bytes += b" " * (align4(len(json_bytes)) - len(json_bytes))
    bin_bytes = bytes(blob)

    total = 12 + 8 + len(json_bytes) + 8 + len(bin_bytes)
    out = bytearray()
    out += struct.pack("<III", 0x46546C67, 2, total)
    out += struct.pack("<II", len(json_bytes), 0x4E4F534A); out += json_bytes
    out += struct.pack("<II", len(bin_bytes), 0x004E4942); out += bin_bytes
    out_path.write_bytes(out)
    print(f"fixture GLB -> {out_path} ({len(out)} bytes, png {len(png)} bytes)")

if __name__ == "__main__":
    out = Path(sys.argv[1]) if len(sys.argv) > 1 else Path("fixture_tex.glb")
    build(out)