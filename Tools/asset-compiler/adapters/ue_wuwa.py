"""鸣潮（Wuthering Waves, UE4）离线资产适配器（T1.5）。"""

import hashlib
import re
import shutil
from pathlib import Path

TEXTURE_EXTS = ("*.png", "*.tga", "*.jpg", "*.jpeg")


class TextureBasenameCollisionError(RuntimeError):
    """Flat textures/ copy cannot represent two different source files with one basename."""


def _sha256_file(path: Path) -> str:
    digest = hashlib.sha256()
    with path.open("rb") as fh:
        for chunk in iter(lambda: fh.read(1024 * 1024), b""):
            digest.update(chunk)
    return digest.hexdigest()


def _copy_textures(input_dir: Path, tex_out_dir: Path) -> list:
    """把原料目录里的贴图平铺复制到 textures/（输入是单个模型文件时直接跳过）。

    扁平化会把不同子目录的同名文件映射到同一个 textures/<name>，因此 fail closed：
      * 同 basename（Windows 大小写不敏感，按 casefold 分组）且内容 SHA-256 不同 -> 抛
        TextureBasenameCollisionError，列出每个来源的相对路径 + 哈希，绝不先到先得/静默跳过；
      * 内容完全相同的重复文件折叠成一份；
      * 目标目录里已有同名但内容不同的旧文件 -> 用当前源覆盖（仍不静默保留陈旧内容）。
    返回实际写入/已是最新的 unique 贴图文件名列表。
    """
    if not input_dir.is_dir():
        return []

    sources = []
    for ext in TEXTURE_EXTS:
        sources.extend(sorted(input_dir.rglob(ext)))

    # Windows/NTFS (and Unity asset names) treat "A.png" and "a.png" as the same flat slot.
    groups = {}
    for src in sources:
        groups.setdefault(src.name.casefold(), []).append(src)

    collisions = []
    plan = []  # [(src, dst, sha256)]
    for folded in sorted(groups):
        hashed = [(p, _sha256_file(p)) for p in groups[folded]]
        if len({h for _, h in hashed}) > 1:
            detail = ", ".join(
                f"{p.relative_to(input_dir).as_posix()} (sha256={h[:16]}...)" for p, h in hashed
            )
            collisions.append(f"{hashed[0][0].name!r}: {detail}")
            continue
        # Byte-identical duplicates under the same (case-folded) basename collapse to one copy.
        src, digest = hashed[0]
        plan.append((src, tex_out_dir / src.name, digest))
    if collisions:
        raise TextureBasenameCollisionError(
            "flat textures/ copy would lose files with colliding basenames: " + "; ".join(collisions)
        )

    tex_out_dir.mkdir(parents=True, exist_ok=True)
    copied = []
    for src, dst, digest in sorted(plan, key=lambda item: item[1].name):
        if dst.is_file():
            try:
                same_file = dst.resolve() == src.resolve()
            except OSError:
                same_file = False
            if same_file:
                copied.append(dst.name)
                continue
            if _sha256_file(dst) == digest:
                copied.append(dst.name)
                continue
            print(
                f"[textures] replacing stale {dst.name} (source {src.relative_to(input_dir).as_posix()})"
            )
        shutil.copy2(src, dst)
        copied.append(dst.name)
    return copied


def _discover_anims(output_dir: Path) -> list:
    anims_dir = output_dir / "anims"
    if not anims_dir.exists():
        return []
    return [f"anims/{p.name}" for p in sorted(anims_dir.glob("*.glb"))]


def build_manifest(char_id: str, input_dir: Path, output_dir: Path, display_name: str = "") -> dict:
    _copy_textures(input_dir, output_dir / "textures")
    anim_bundles = _discover_anims(output_dir)

    default_idle = "Idle"
    for ab in anim_bundles:
        stem = Path(ab).stem
        if re.search(r"idle|stand|wait|show", stem, re.IGNORECASE):
            default_idle = stem
            break

    return {
        "schemaVersion": "1.0",
        "id": char_id,
        "displayName": display_name or char_id,
        "game": "wuwa",
        "loader": "gltf",
        "entry": {
            "model": "model.glb",
            "animBundles": anim_bundles,
            "texturesDir": "textures/",
            "bundleFile": "",
            "prefabAssetPath": "",
        },
        "transform": {
            "scale": 1.0,
            "yawOffsetDeg": 0.0,
            "fixBindPoseUpAxis": False,
            "eyeForwardFix": False,
        },
        "camera": {
            "targetHeightRatio": 0.70,
            "margin": 1.25,
            "pitchDeg": 0.0,
        },
        "rendering": {
            "shaderProfile": "ue_toon_wuwa",
            "outline": {
                "enabled": True,
                "width": 0.0022,
                "color": [0.16, 0.13, 0.15, 1.0],
            },
            "meshRules": {
            "hidePatterns": [".*_LOD[1-9]$", "ShadowProxy", "OutlineMesh", "Weapon", "Collision"],
                "transparentQueue": ["Eye", "Lash", "Cornea", "Glass"],
                "blendedQueue": ["Blush", "FaceShadow", "Effect"],
                "doubleSided": ["Hair", "Skirt", "Dress", "Ribbon", "Sleeve", "Cloth"],
            },
            "materialOverrides": {},
            "textureSlots": {},
        },
        "animation": {
            "defaultIdle": default_idle,
            "actions": [
                {"id": "idle", "label": "待机", "clip": default_idle, "loop": True, "durationOverrideSec": 0.0}
            ],
            "postFixes": {
                "fingerCurl": {"enabled": True, "curlDeg": 7.5, "staticThresholdDeg": 1.0, "bonePatterns": []},
                "auxArmScale": 1.0,
                "hideBonePatterns": ["Weapon", "Prop_"],
                "scaleZeroBonePatterns": [],
            },
        },
        "expression": {
            "driver": "hybrid",
            "blinkShapes": ["blink", "EyeClose", "Fcl_EYE_Close"],
            "presets": {},
        },
        "physics": {
            "boneNamingPreset": "ue_wuwa",
            "springChains": [
                {"group": "hair", "rootPattern": "(^|_)(Bone_Hair|Hair_)", "stiffness": 0.45, "drag": 0.42, "gravity": 0.15},
                {"group": "ribbon", "rootPattern": "(^|_)(Bone_Ribbon|Ribbon|Tassel)", "stiffness": 0.36, "drag": 0.40, "gravity": 0.22},
            ],
            "xpbdCloth": {
                "enabled": True,
                "meshPatterns": ["Skirt", "Dress", "Coat", "Cloth"],
                "claimBonePatterns": ["(^|_)(Bone_Skirt|Skirt_|Dress_)"],
                "thickness": 0.011,
                "substeps": 4,
            },
            "colliders": {
                "autoGenerate": True,
                "pelvisRadius": 0.075,
                "thighCapsule": True,
                "shoulderCapsules": True,
            },
        },
    }
