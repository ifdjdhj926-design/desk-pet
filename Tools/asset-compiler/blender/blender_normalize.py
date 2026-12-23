"""Headless Blender 4.x 角色网格/动画归一化脚本（T1.5）。

用法：
  blender --background --python Tools/asset-compiler/blender/blender_normalize.py -- \
    --input /path/to/raw_char_dir --output /path/to/UserData/Characters/<id> --target-height 1.60
"""

import argparse
import json
import re
import struct
import sys
from pathlib import Path

try:
    import bpy
    from mathutils import Vector
except ImportError:
    bpy = None
    Vector = None

STRIP_NAME_RE = re.compile(r"(LOD[1-9]|ShadowProxy|Collision|UCX_|UBX_|HitBox|Collider)", re.IGNORECASE)


def script_argv() -> list:
    """取 Blender 分隔符 `--` 之后的脚本参数。

    - Blender 调用：`blender --background --python blender_normalize.py -- --input ...`，
      sys.argv[0] 是 blender 可执行文件，脚本参数在 `--` 之后；
    - 直接用 `python blender_normalize.py --help` 冒烟时没有 `--`，此时把 sys.argv[1:]
      交给 argparse（否则 --help 会被吞掉、永远看不到 usage）。
    """
    argv = list(sys.argv)
    if "--" in argv:
        return argv[argv.index("--") + 1 :]
    if argv and Path(argv[0]).suffix.lower() == ".py":
        return argv[1:]
    return []


def parse_args(argv=None):
    ap = argparse.ArgumentParser(description="Blender headless character normalizer")
    ap.add_argument("--input", required=True)
    ap.add_argument("--output", required=True)
    ap.add_argument("--target-height", type=float, default=1.60)
    return ap.parse_args(script_argv() if argv is None else argv)


def clear_scene():
    bpy.ops.wm.read_factory_settings(use_empty=True)


def import_model(path: Path):
    ext = path.suffix.lower()
    if ext in (".glb", ".gltf"):
        bpy.ops.import_scene.gltf(filepath=str(path))
    elif ext == ".fbx":
        bpy.ops.import_scene.fbx(filepath=str(path), automatic_bone_orientation=False)
    else:
        raise ValueError(f"Unsupported model extension: {ext}")


def strip_unwanted_meshes():
    to_remove = [obj for obj in bpy.data.objects if obj.type == "MESH" and STRIP_NAME_RE.search(obj.name)]
    for obj in to_remove:
        bpy.data.objects.remove(obj, do_unlink=True)


def normalize_scale_and_ground(target_height: float):
    meshes = [o for o in bpy.data.objects if o.type == "MESH"]
    if not meshes:
        return
    min_z = float("inf")
    max_z = float("-inf")
    for obj in meshes:
        for corner in obj.bound_box:
            w = obj.matrix_world @ Vector(corner)
            if w.z < min_z:
                min_z = w.z
            if w.z > max_z:
                max_z = w.z

    height = max_z - min_z
    if height < 1e-4:
        return

    scale_factor = target_height / height
    roots = [o for o in bpy.data.objects if o.parent is None]
    for r in roots:
        r.scale = (r.scale.x * scale_factor, r.scale.y * scale_factor, r.scale.z * scale_factor)
        r.location.z -= min_z * scale_factor


def find_primary_model(input_dir: Path) -> Path:
    if input_dir.is_file():
        return input_dir
    for ext in ("*.glb", "*.gltf", "*.fbx"):
        candidates = sorted(
            p for p in input_dir.glob(ext) if not re.search(r"anim|motion", p.stem, re.IGNORECASE)
        )
        if candidates:
            return candidates[0]
    for ext in ("*.glb", "*.gltf", "*.fbx"):
        candidates = sorted(input_dir.rglob(ext))
        if candidates:
            return candidates[0]
    raise FileNotFoundError(f"No .glb/.gltf/.fbx model found in {input_dir}")


GLB_MAGIC = b"glTF"
GLB_CHUNK_JSON = b"JSON"
GLB_CHUNK_HEADER = struct.Struct("<I4s")


class ExportVerificationError(RuntimeError):
    """导出后的 model.glb 与导出前场景快照不一致（morph / skin / anim 被静默丢失）。"""


def read_glb_json(path: Path) -> dict:
    """读取 GLB 2.0 的 JSON chunk（不依赖 bpy / 第三方库）。"""
    data = Path(path).read_bytes()
    if len(data) < 20:
        raise ExportVerificationError(f"not a valid GLB (only {len(data)} bytes): {path}")
    magic, version, declared = struct.unpack_from("<4sII", data, 0)
    if magic != GLB_MAGIC:
        raise ExportVerificationError(f"not a GLB file (bad magic {magic!r}): {path}")
    if version != 2:
        raise ExportVerificationError(f"unsupported GLB container version {version}: {path}")
    if declared > len(data):
        raise ExportVerificationError(
            f"truncated GLB: header declares {declared} bytes but file has {len(data)}: {path}")
    offset = 12
    while offset + GLB_CHUNK_HEADER.size <= len(data):
        chunk_len, chunk_type = GLB_CHUNK_HEADER.unpack_from(data, offset)
        start = offset + GLB_CHUNK_HEADER.size
        end = start + chunk_len
        if end > len(data):
            raise ExportVerificationError(
                f"truncated GLB chunk at offset {offset} (needs {chunk_len} bytes): {path}")
        if chunk_type == GLB_CHUNK_JSON:
            try:
                return json.loads(data[start:end].decode("utf-8"))
            except (UnicodeDecodeError, json.JSONDecodeError) as exc:
                raise ExportVerificationError(f"invalid GLB JSON chunk: {path}: {exc}") from exc
        offset = end
    raise ExportVerificationError(f"GLB has no JSON chunk: {path}")


def snapshot_export_expectations() -> dict:
    """导出前快照：当前场景必须被完整写进 model.glb 的 morph / skin / anim 计数。

    返回纯 dict（不引用 bpy 对象），供 assert_export_preserved() 在无 bpy 的测试里复用：
      morph     = {meshCount, keyCount, meshes:[{object, keys:[非-Basis 形态键名]}]}
      skin      = {skinnedMeshCount, armatureCount, jointCount}
      animation = {actionCount, actions:[action 名]}
    """
    mesh_objs = [o for o in bpy.data.objects if o.type == "MESH"]
    morph_meshes = []
    seen_mesh_data = set()
    for obj in mesh_objs:
        # Morph targets live on the mesh datablock; the glTF exporter writes one glTF mesh per
        # datablock even when several objects instance it (linked duplicates). Count it once.
        data = obj.data
        mesh_key = data.as_pointer() if hasattr(data, "as_pointer") else id(data)
        if mesh_key in seen_mesh_data:
            continue
        seen_mesh_data.add(mesh_key)
        shape_keys = getattr(data, "shape_keys", None)
        key_blocks = list(getattr(shape_keys, "key_blocks", []) or [])
        # key_blocks[0] is the Basis/reference shape; all remaining blocks are morph targets.
        keys = [kb.name for kb in key_blocks[1:]]
        if keys:
            morph_meshes.append({"object": obj.name, "keys": keys})

    used_armatures = {}
    skinned_meshes = []
    for obj in mesh_objs:
        arm_mods = [m for m in getattr(obj, "modifiers", [])
                    if m.type == "ARMATURE" and m.object is not None and m.object.type == "ARMATURE"]
        if not arm_mods:
            continue
        skinned_meshes.append(obj.name)
        for mod in arm_mods:
            used_armatures[mod.object.name] = len(mod.object.data.bones)

    actions = sorted(a.name for a in bpy.data.actions)
    return {
        "morph": {"meshCount": len(morph_meshes),
                  "keyCount": sum(len(m["keys"]) for m in morph_meshes),
                  "meshes": morph_meshes},
        "skin": {"skinnedMeshCount": len(skinned_meshes),
                 "armatureCount": len(used_armatures),
                 "jointCount": sum(used_armatures.values())},
        "animation": {"actionCount": len(actions), "actions": actions},
    }


def assert_export_preserved(model_out: Path, expected: dict) -> dict:
    """导出后硬校验：morph / skin / animation 计数必须与导出前快照完全一致。

    任何丢失（包括多 primitive mesh 只有部分 primitive 带 target）、改名或空动画都会
    抛 ExportVerificationError，而不是只打印 warning。返回 {"expected": .., "actual": ..}。
    """
    from collections import Counter

    gltf = read_glb_json(model_out)
    exp_morph = expected.get("morph") or {}
    exp_skin = expected.get("skin") or {}
    exp_anim = expected.get("animation") or {}
    problems = []

    # ---- morph targets: every primitive of a mesh must carry the same non-zero target count
    actual_morph_meshes = []
    actual_names = []
    names_complete = True
    for mesh in gltf.get("meshes") or []:
        prims = mesh.get("primitives") or []
        tcounts = [len(p.get("targets") or []) for p in prims]
        bearing = [c for c in tcounts if c > 0]
        if not bearing:
            continue
        mname = mesh.get("name") or "<unnamed>"
        if len(bearing) != len(tcounts) or len(set(bearing)) != 1:
            problems.append(
                f"morph targets uneven across primitives of mesh {mname!r}: per-primitive target counts "
                f"{tcounts} (a morph target was dropped from at least one primitive)")
            continue
        actual_morph_meshes.append({"name": mname, "targetCount": bearing[0], "primitiveCount": len(prims)})
        target_names = (mesh.get("extras") or {}).get("targetNames")
        if isinstance(target_names, list):
            actual_names.extend(str(n) for n in target_names)
        else:
            names_complete = False
    actual_key_count = sum(m["targetCount"] for m in actual_morph_meshes)
    if len(actual_morph_meshes) != int(exp_morph.get("meshCount", 0)):
        problems.append(f"morph meshes: expected {exp_morph.get('meshCount', 0)}, got {len(actual_morph_meshes)}")
    if actual_key_count != int(exp_morph.get("keyCount", 0)):
        problems.append(f"morph targets: expected {exp_morph.get('keyCount', 0)}, got {actual_key_count}")
    if exp_morph.get("keyCount", 0) > 0:
        if not names_complete:
            problems.append("morph targets exported without mesh.extras.targetNames (morph names lost)")
        else:
            exp_names = [k for m in exp_morph.get("meshes", []) for k in m.get("keys", [])]
            if Counter(actual_names) != Counter(exp_names):
                missing = sorted((Counter(exp_names) - Counter(actual_names)).elements())
                extra = sorted((Counter(actual_names) - Counter(exp_names)).elements())
                problems.append(f"morph target names differ: missing={missing[:20]} unexpected={extra[:20]}")

    # ---- skin / joints
    skins = gltf.get("skins") or []
    nodes = gltf.get("nodes") or []
    actual_skinned = [n for n in nodes if "skin" in n and "mesh" in n]
    actual_joints = sum(len(s.get("joints") or []) for s in skins)
    if len(skins) != int(exp_skin.get("armatureCount", 0)):
        problems.append(f"skins: expected {exp_skin.get('armatureCount', 0)}, got {len(skins)}")
    if len(actual_skinned) != int(exp_skin.get("skinnedMeshCount", 0)):
        problems.append(f"skinned mesh nodes: expected {exp_skin.get('skinnedMeshCount', 0)}, got {len(actual_skinned)}")
    if actual_joints != int(exp_skin.get("jointCount", 0)):
        problems.append(f"skin joints: expected {exp_skin.get('jointCount', 0)}, got {actual_joints}")
    for si, skin in enumerate(skins):
        if not (skin.get("joints") or []):
            problems.append(f"skin #{si} has no joints")

    # ---- animations
    animations = gltf.get("animations") or []
    if len(animations) != int(exp_anim.get("actionCount", 0)):
        problems.append(f"animations: expected {exp_anim.get('actionCount', 0)}, got {len(animations)}")
    for anim in animations:
        if not (anim.get("channels") or []):
            problems.append(f"animation {anim.get('name')!r} has no channels")

    actual = {
        "morph": {"meshCount": len(actual_morph_meshes), "keyCount": actual_key_count,
                  "namesComplete": names_complete, "names": actual_names},
        "skin": {"armatureCount": len(skins), "skinnedMeshCount": len(actual_skinned),
                 "jointCount": actual_joints},
        "animation": {"count": len(animations), "names": [a.get("name") for a in animations]},
    }
    if problems:
        raise ExportVerificationError(
            "post-export verification failed for %s:\n  - %s" % (Path(model_out), "\n  - ".join(problems)))
    return {"expected": expected, "actual": actual}


def export_model(model_out: Path) -> None:
    """导出 GLB（完整 skin + morph + animation 载荷）；关键字不兼容时 fail closed。

    Blender 各版本 glTF 导出器关键字有增删（如 export_morph 在部分 4.x 改名）。旧实现在
    TypeError 时回退到只带 filepath/export_format/export_yup 的最小参数集，等于静默丢掉
    全部 skin / morph target / animation —— 去掉了这个回退。关键字不兼容直接报错：请修复或
    升级当前 Blender 的导出器，绝不允许导出降级后的 model.glb。run() 在导出后还会调用
    assert_export_preserved() 对照导出前快照做硬校验。
    """
    bpy.ops.export_scene.gltf(
        filepath=str(model_out),
        export_format="GLB",
        export_yup=True,
        export_skins=True,
        export_morph=True,
        export_animations=True,
    )


def run(args) -> None:
    input_dir = Path(args.input).resolve()
    out_dir = Path(args.output).resolve()
    if not input_dir.exists():
        raise FileNotFoundError(f"input not found: {input_dir}")
    if args.target_height <= 0:
        raise ValueError(f"--target-height must be positive: {args.target_height}")
    out_dir.mkdir(parents=True, exist_ok=True)

    primary = find_primary_model(input_dir)
    print(f"[blender_normalize] import: {primary}")
    clear_scene()
    import_model(primary)

    meshes = [o for o in bpy.data.objects if o.type == "MESH"]
    if not meshes:
        raise RuntimeError(f"no MESH imported from {primary}")

    strip_unwanted_meshes()
    normalize_scale_and_ground(args.target_height)

    # Snapshot BEFORE export: these counts are the hard contract asserted on model.glb.
    expected = snapshot_export_expectations()
    model_out = out_dir / "model.glb"
    export_model(model_out)
    if not model_out.is_file() or model_out.stat().st_size == 0:
        raise RuntimeError(f"export produced no file: {model_out}")

    try:
        audit = assert_export_preserved(model_out, expected)
    except Exception:
        # Fail closed: never leave an unverified / partially exported GLB where cli.py and the
        # adapters could pick it up as a valid model.
        try:
            model_out.unlink()
        except OSError:
            pass
        raise
    actual = audit["actual"]
    kept = [o for o in bpy.data.objects if o.type == "MESH"]
    print(
        f"[blender_normalize] Exported {len(kept)} mesh(es) -> {model_out} "
        f"({model_out.stat().st_size // 1024} KB); verified morphs={actual['morph']['keyCount']}/"
        f"{expected['morph']['keyCount']} on {actual['morph']['meshCount']} mesh(es), "
        f"skins={actual['skin']['armatureCount']} joints={actual['skin']['jointCount']}, "
        f"animations={actual['animation']['count']}"
    )


def main() -> int:
    # 先解析参数：无 bpy 的普通 Python 下 `--help` 也能正常打印 usage 并以 0 退出
    args = parse_args()
    if bpy is None:
        print(
            "[blender_normalize] ERROR: 必须在 Blender 内运行 "
            "(blender --background --python blender_normalize.py -- --input ... --output ...)",
            file=sys.stderr,
        )
        return 2
    try:
        run(args)
    except Exception as exc:
        print(f"[blender_normalize] ERROR: {type(exc).__name__}: {exc}", file=sys.stderr)
        return 1
    return 0


if __name__ == "__main__":
    # 配合 cli.py 的 --python-exit-code 1，让 Blender 的非零退出码能传回父进程
    raise SystemExit(main())
