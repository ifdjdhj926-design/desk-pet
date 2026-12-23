#!/usr/bin/env python3
"""DeskPetUnity 离线资产编译器 CLI（T1.5）。

支持游戏预设：snowbreak / wuwa / gfl2 / zzz / endfield。
流程：
  1. 可选调用 Blender headless（blender_normalize.py）将原始 FBX/GLB 归一化为 model.glb
  2. 复制贴图与动画 GLB，通过对应游戏适配器生成 pet.manifest.json
  3. 静态校验生成的 pet.manifest.json（schemaVersion / id / loader / entry）

用法：
  python Tools/asset-compiler/cli.py --game gfl2 --id klukai --input D:/raw/klukai --output UserData/Characters/klukai
  python Tools/asset-compiler/cli.py --game wuwa --id cartethyia --input D:/raw/cart --output UserData/Characters/cartethyia --skip-blender
"""

import argparse
import json
import re
import shutil
import subprocess
import sys
from pathlib import Path

SCRIPT_DIR = Path(__file__).resolve().parent
sys.path.insert(0, str(SCRIPT_DIR))

from adapters import ue_snowbreak, ue_wuwa, unity_gfl2  # noqa: E402

ADAPTERS = {
    "snowbreak": ue_snowbreak.build_manifest,
    "wuwa": ue_wuwa.build_manifest,
    "endfield": ue_wuwa.build_manifest,
    "gfl2": unity_gfl2.build_manifest,
    "zzz": unity_gfl2.build_manifest,
}

GAMES = ("wuwa", "snowbreak", "gfl2", "zzz", "endfield")
# 必须与 UnitProject PetManifest.cs 的 loader switch 及 pet_manifest.schema.json 一致；
# 写成 "assetbundle" 会被运行时判为 no_loader。
LOADERS = ("gltf", "vrm", "bundle", "mmd")
ID_RE = re.compile(r"^[A-Za-z0-9][A-Za-z0-9_.-]*$")
BLENDER_TIMEOUT_SEC = 600.0


def validate_manifest(m: dict) -> list:
    """静态校验，对齐 schema/pet_manifest.schema.json 与 C# PetManifest 解析器。"""
    errors = []
    if m.get("schemaVersion") != "1.0":
        errors.append("schemaVersion must be '1.0'")
    cid = m.get("id") or ""
    if not cid:
        errors.append("id is required")
    elif not ID_RE.match(cid):
        errors.append(f"id '{cid}' must match {ID_RE.pattern}")
    if not m.get("displayName"):
        errors.append("displayName is required")
    if m.get("game") not in GAMES:
        errors.append(f"unsupported game: {m.get('game')} (expected one of {GAMES})")
    loader = m.get("loader")
    if loader not in LOADERS:
        errors.append(f"unsupported loader: {loader} (expected one of {LOADERS})")
    entry = m.get("entry") or {}
    if loader == "gltf":
        model = entry.get("model") or ""
        if not model:
            errors.append("entry.model is required for gltf loader")
        elif Path(model).is_absolute() or ".." in Path(model).parts:
            errors.append(f"entry.model must be a relative path inside the character dir: {model}")
        elif not model.lower().endswith((".glb", ".gltf")):
            errors.append(f"entry.model must end with .glb/.gltf: {model}")
    for bundle in entry.get("animBundles") or []:
        if Path(bundle).is_absolute() or ".." in Path(bundle).parts:
            errors.append(f"entry.animBundles entries must be relative paths: {bundle}")
    return errors


def copy_direct_glb(input_dir: Path, output_dir: Path):
    """--skip-blender 时直接复制已有 model.glb 与 anims/*.glb。

    返回是否成功产出 model.glb：.fbx 输入必须走 Blender 归一化分支，
    旧实现会静默复制 0 个文件，产出「manifest 指向不存在的 model.glb」的坏角色包。
    """
    if input_dir.is_file():
        if input_dir.suffix.lower() not in (".glb", ".gltf"):
            print(
                f"[ERROR] --skip-blender 只接受 .glb/.gltf（当前 {input_dir.suffix or '<无扩展名>'}）；"
                ".fbx 请去掉 --skip-blender 交给 Blender 归一化"
            )
            return False
        shutil.copy2(input_dir, output_dir / "model.glb")
    else:
        glbs = sorted(input_dir.glob("*.glb"))
        if not glbs:
            glbs = sorted(p for p in input_dir.rglob("*.glb") if "anims" not in p.parts)
        if not glbs:
            print(f"[ERROR] --skip-blender 在 {input_dir} 下找不到 .glb")
            return False
        print(f"[cli] model source: {glbs[0]}")
        shutil.copy2(glbs[0], output_dir / "model.glb")

    copy_anims(input_dir, output_dir)
    return True


def copy_anims(input_dir: Path, output_dir: Path) -> list:
    """把 input/anims/*.glb 复制到 output/anims/，返回相对路径列表。

    Blender 分支只产出 model.glb，动作 glb 必须由这里另行搬运；否则
    adapter 的 _discover_anims() 永远为空 → animBundles=[] → 角色只能静态 T-pose。
    """
    raw_anims = input_dir / "anims" if input_dir.is_dir() else None
    if raw_anims is None or not raw_anims.is_dir():
        return []
    dst_anims = output_dir / "anims"
    dst_anims.mkdir(parents=True, exist_ok=True)
    copied = []
    for p in sorted(raw_anims.glob("*.glb")):
        shutil.copy2(p, dst_anims / p.name)
        copied.append(f"anims/{p.name}")
    if copied:
        print(f"[cli] copied {len(copied)} anim bundle(s) -> {dst_anims}")
    return copied


def run_blender(blender: str, input_path: Path, output_dir: Path, target_height: float, timeout_sec: float):
    """headless Blender 归一化。返回 (exit_code, error_message)。

    三个必须点：
      1. 找不到 Blender 时返回错误码，不让 FileNotFoundError 冒泡成 traceback；
      2. 传 `--python-exit-code 1`：Blender 默认即使 --python 脚本抛异常也返回 0，
         cli 会把归一化失败误判为成功，继续生成坏 manifest；
      3. 加超时，避免 Blender 卡死时门禁永久挂起。
    """
    blender_script = SCRIPT_DIR / "blender" / "blender_normalize.py"
    if not blender_script.is_file():
        return 2, f"blender_normalize.py not found: {blender_script}"

    exe = blender
    if not Path(exe).is_file():
        resolved = shutil.which(exe)
        if not resolved:
            return 2, f"Blender executable not found: {blender}（可用 --blender 指定完整路径）"
        exe = resolved

    cmd = [
        exe,
        "--background",
        "--python",
        str(blender_script),
        "--python-exit-code",
        "1",
        "--",
        "--input",
        str(input_path),
        "--output",
        str(output_dir),
        "--target-height",
        str(target_height),
    ]
    print(f"[cli] Running Blender: {' '.join(cmd)}")
    try:
        res = subprocess.run(cmd, check=False, timeout=timeout_sec)
    except subprocess.TimeoutExpired:
        return 1, f"Blender timed out after {timeout_sec:.0f}s"
    except OSError as exc:
        return 2, f"Failed to launch Blender: {exc}"
    if res.returncode != 0:
        return res.returncode, f"Blender exited with code {res.returncode}（详见上方 Blender 日志）"
    return 0, ""


def normalize_argv(argv: list) -> list:
    """兼容 docs/01 §5.7 的旧用法 `cli.py build --game ...`。

    REVIEW-RESULT.md 已把 CLI 改成无子命令的扁平形式；这里吞掉可选的 `build`
    首参，使新老两种写法都能跑通（否则照 docs/01 敲命令会报 unrecognized arguments）。
    """
    if argv and argv[0] == "build":
        return argv[1:]
    return argv


def main(argv=None) -> int:
    raw_argv = list(sys.argv[1:] if argv is None else argv)
    ap = argparse.ArgumentParser(description="DeskPetUnity Offline Asset Compiler (T1.5)")
    ap.add_argument("--game", required=True, choices=sorted(ADAPTERS.keys()))
    ap.add_argument("--id", default="", help="角色唯一 ID（英文/下划线）；省略时取 --output 目录名")
    ap.add_argument("--display-name", default="", help="角色显示名称")
    ap.add_argument("--input", required=True, help="原始解包角色目录或模型文件")
    ap.add_argument("--output", required=True, help="输出角色包目录（如 UserData/Characters/<id>）")
    ap.add_argument("--blender", default="blender", help="Blender 可执行文件路径")
    ap.add_argument("--target-height", type=float, default=1.60)
    ap.add_argument("--blender-timeout", type=float, default=BLENDER_TIMEOUT_SEC, help="Blender 超时秒数")
    ap.add_argument("--skip-blender", action="store_true", help="跳过 Blender，仅复制现成 GLB 并生成 manifest")
    args = ap.parse_args(normalize_argv(raw_argv))

    if not args.id:
        # 旧用法（docs/01 §5.7 / docs/02）不带 --id：回落到 --output 目录名并按契约清洗
        args.id = re.sub(r"[^A-Za-z0-9_.-]", "_", Path(args.output).name)
        print(f"[cli] --id 未指定，使用输出目录名: {args.id}")
    if not ID_RE.match(args.id):
        print(f"[ERROR] --id '{args.id}' 非法：必须匹配 {ID_RE.pattern}（manifest 契约要求）")
        return 2
    if len(args.id) > 128:
        print("[ERROR] --id 长度不能超过 128")
        return 2
    if args.target_height <= 0:
        print("[ERROR] --target-height must be positive")
        return 2
    if args.blender_timeout <= 0:
        print("[ERROR] --blender-timeout must be positive")
        return 2

    input_path = Path(args.input).resolve()
    output_dir = Path(args.output).resolve()
    if not input_path.exists():
        print(f"[ERROR] Input path not found: {input_path}")
        return 2

    output_dir.mkdir(parents=True, exist_ok=True)

    if args.skip_blender:
        if not copy_direct_glb(input_path, output_dir):
            return 2
    else:
        code, message = run_blender(
            args.blender, input_path, output_dir, args.target_height, args.blender_timeout
        )
        if code != 0:
            print(f"[ERROR] Blender normalization failed: {message}")
            return code if code in (1, 2) else 1
        copy_anims(input_path, output_dir)

    model_path = output_dir / "model.glb"
    if not model_path.is_file():
        print(f"[ERROR] model.glb was not produced under {output_dir}; 角色包不完整，拒绝写 manifest")
        return 1

    builder = ADAPTERS[args.game]
    manifest = builder(args.id, input_path, output_dir, display_name=args.display_name)
    manifest["game"] = args.game

    errors = validate_manifest(manifest)
    if errors:
        print("[ERROR] Generated manifest failed validation: " + "; ".join(errors))
        return 1

    mf_path = output_dir / "pet.manifest.json"
    mf_path.write_text(json.dumps(manifest, indent=2, ensure_ascii=False), encoding="utf-8")

    anims = manifest.get("entry", {}).get("animBundles") or []
    tex_dir = output_dir / "textures"
    tex_count = len(list(tex_dir.glob("*"))) if tex_dir.is_dir() else 0
    print(
        f"[cli] Compiled '{args.id}' ({args.game}) -> {mf_path}\n"
        f"       model={model_path.name} ({model_path.stat().st_size // 1024} KB) "
        f"anims={len(anims)} textures={tex_count}"
    )
    if not anims:
        print("[cli] WARN: 没有发现 anims/*.glb，角色将回落到静态 T-pose（动画缺失）")
    if tex_count == 0:
        print("[cli] WARN: textures/ 为空，材质贴图将使用 GLB 内嵌贴图或默认值")
    return 0


if __name__ == "__main__":
    raise SystemExit(main())
