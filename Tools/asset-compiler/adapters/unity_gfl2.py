"""少女前线 2：追放（GFL2, Unity）离线资产适配器（T1.5）。"""

import re
import shutil
from pathlib import Path


def _copy_textures(input_dir: Path, tex_out_dir: Path) -> list:
    """把原料目录里的贴图平铺复制到 textures/（输入是单个模型文件时直接跳过）。"""
    if not input_dir.is_dir():
        return []
    tex_out_dir.mkdir(parents=True, exist_ok=True)
    copied = []
    for ext in ("*.png", "*.tga", "*.jpg", "*.jpeg"):
        for src in sorted(input_dir.rglob(ext)):
            dst = tex_out_dir / src.name
            if not dst.exists():
                shutil.copy2(src, dst)
            copied.append(src.name)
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
        if re.search(r"idle|stand|dorm|wait", stem, re.IGNORECASE):
            default_idle = stem
            break

    return {
        "schemaVersion": "1.0",
        "id": char_id,
        "displayName": display_name or char_id,
        "game": "gfl2",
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
            "yawOffsetDeg": 180.0 if char_id in ("clukay", "clukay_tb") else 0.0,
            "fixBindPoseUpAxis": False,
            "eyeForwardFix": False,
        },
        "camera": {
            "targetHeightRatio": 0.70,
            "margin": 1.25,
            "pitchDeg": 0.0,
        },
        "rendering": {
            "shaderProfile": "unity_toon_gfl2",
            "outline": {
                "enabled": True,
                "width": 0.0018,
                "color": [0.18, 0.14, 0.16, 1.0],
            },
            "meshRules": {
            "hidePatterns": [".*_LOD[1-9]$", "ShadowProxy", "Collider", "Weapon", "Gun", "Rifle"],
                "transparentQueue": ["Eye", "Eyelash", "Brow", "Glass", "(?:^|_)Lens(?:_|$)"],
                "blendedQueue": ["Blush", "EyeHighlight", "Shadow"],
                "doubleSided": ["Hair", "Skirt", "Dress", "Ribbon", "Tie", "Cape"],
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
                "fingerCurl": {"enabled": True, "curlDeg": 8.0, "staticThresholdDeg": 1.0, "bonePatterns": []},
                "auxArmScale": 1.0,
                "hideBonePatterns": ["Weapon", "Gun", "Prop"],
                "scaleZeroBonePatterns": [],
            },
        },
        "expression": {
            "driver": "hybrid",
            "blinkShapes": ["blink", "EyeClose", "Fcl_EYE_Close", "eye_close"],
            "presets": {},
        },
        "physics": {
            "boneNamingPreset": "unity_gfl2",
            "springChains": [
                {"group": "hair", "rootPattern": "(^|_)(Hair|hair|Bip001.*Hair)", "stiffness": 0.45, "drag": 0.42, "gravity": 0.15},
                {"group": "ribbon", "rootPattern": "(^|_)(Ribbon|Strap|Tie|Scarf)", "stiffness": 0.35, "drag": 0.40, "gravity": 0.20},
            ],
            "xpbdCloth": {
                "enabled": True,
                "meshPatterns": ["Skirt", "Dress", "Coat", "Cloth"],
                "claimBonePatterns": ["(^|_)(Skirt|Dress)|^(Lf|Rt)_cloth_Jnt[0-9]+$"],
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
