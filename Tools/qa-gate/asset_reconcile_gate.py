#!/usr/bin/env python3
"""
DeskPetUnity 原包 vs 导出资产对账门禁（Manifest Diff Audit Gate）

用途：
  在资产进入 Unity 之前，逐项核对某角色/皮肤在原游戏包中的全量扫描清单（raw_inventory.json）
  与实际导出绑定报告（export_report.json）+ 显式排除说明（exclusions.json）。

核心红线：
  1. 6 大必审类别（meshes / materials / textures / animations / blendshapes / vfx）中，
     原包里的每一项必须要么在 export_report 中「已导出且已绑定 (bound=true)」，
     要么在 exclusions 中携带合法 reason_code 与说明。任何无理由消失的资产立即红牌阻断（退出码 1）。
  2. 不允许出现「已导出落盘但未绑定 (bound=false)」的孤儿资产。
  3. 若存在未命中骨骼哈希回退 joint 0 的记录（unmatchedBoneHashes > 0），默认红牌拦截。
"""

import argparse
import json
import sys
from pathlib import Path

REQUIRED_CATEGORIES = (
    "meshes",
    "materials",
    "textures",
    "animations",
    "blendshapes",
    "vfx",
)

ALLOWED_EXCLUSION_REASONS = {
    "lod_lower": "低精度 LOD 网格（LOD1/LOD2 等）",
    "collider_or_shadow_proxy": "碰撞体、阴影代理或纯逻辑占位网格",
    "camera_or_cinematic_track": "镜头轨、过场专用道具或指挥官手部轨道",
    "audio_voice_excluded": "语音/音频资产（按工作流规范不提取）",
    "duplicate_variant": "同槽位重复变体（已保留最高品质版本）",
    "debug_or_placeholder": "引擎调试/占位/空资源",
    "unneeded_sub_clip": "非桌宠动作池所需的子片段或过渡片段",
    "runtime_generated": "由运行时 Shader 或程序动态替代",
}


def _load_json(path: Path) -> dict:
    return json.loads(path.read_text(encoding="utf-8"))


def _normalize_id(item) -> str:
    if isinstance(item, str):
        return item.strip()
    if isinstance(item, dict):
        return str(item.get("id") or item.get("name") or "").strip()
    return ""


def reconcile(raw_inv: dict, export_rep: dict, exclusions: dict, allow_bone_fallback: bool = False, allow_empty_raw: bool = False) -> dict:
    errors = []
    warnings = []
    per_category = {}

    raw_cats = raw_inv.get("assets", raw_inv)
    exp_cats = export_rep.get("assets", export_rep)
    exc_cats = exclusions.get("exclusions", exclusions) if exclusions else {}

    for cat in REQUIRED_CATEGORIES:
        raw_items = raw_cats.get(cat, [])
        exp_items = exp_cats.get(cat, [])
        exc_items = exc_cats.get(cat, [])

        raw_map = {}
        for it in raw_items:
            iid = _normalize_id(it)
            if iid:
                raw_map[iid] = it

        exp_map = {}
        unbound = []
        for it in exp_items:
            iid = _normalize_id(it)
            if not iid:
                continue
            bound = True if isinstance(it, str) else bool(it.get("bound", True))
            exp_map[iid] = it
            if not bound:
                unbound.append(iid)

        exc_map = {}
        invalid_reasons = []
        for it in exc_items:
            if not isinstance(it, dict):
                errors.append(f"[{cat}] exclusion entry must be an object with id/reason_code: {it!r}")
                continue
            iid = _normalize_id(it)
            code = str(it.get("reason_code", "")).strip()
            note = str(it.get("note", "")).strip()
            if not iid:
                errors.append(f"[{cat}] exclusion entry missing id/name")
                continue
            if code not in ALLOWED_EXCLUSION_REASONS:
                invalid_reasons.append({"id": iid, "reason_code": code})
                continue
            if not note:
                warnings.append(f"[{cat}] exclusion '{iid}' ({code}) has empty note")
            exc_map[iid] = {"reason_code": code, "note": note}

        missing = []
        dual_listed = []
        for iid in sorted(raw_map.keys()):
            in_exp = iid in exp_map
            in_exc = iid in exc_map
            if not in_exp and not in_exc:
                missing.append(iid)
            elif in_exp and in_exc:
                dual_listed.append(iid)

        extra_exports = sorted(iid for iid in exp_map.keys() if iid not in raw_map)

        if missing:
            errors.append(f"[{cat}] {len(missing)} unaccounted raw asset(s) dropped silently: {missing[:10]}")
        if unbound:
            errors.append(f"[{cat}] {len(unbound)} exported asset(s) not bound (orphan): {unbound[:10]}")
        if invalid_reasons:
            errors.append(f"[{cat}] invalid exclusion reason_code(s): {invalid_reasons[:5]}")
        if dual_listed:
            warnings.append(f"[{cat}] {len(dual_listed)} asset(s) listed in both export and exclusions: {dual_listed[:5]}")
        if extra_exports:
            warnings.append(f"[{cat}] {len(extra_exports)} exported asset(s) not present in raw_inventory (synthetic/shared?): {extra_exports[:5]}")

        per_category[cat] = {
            "raw": len(raw_map),
            "exported": len(exp_map),
            "excluded": len(exc_map),
            "missing": missing,
            "unbound": unbound,
            "extra": extra_exports,
        }

    # Guard against vacuous PASS when wrong skin_token causes empty raw scan (P2-B 68/131 bug)
    if not allow_empty_raw:
        if per_category['meshes']['raw'] == 0:
            errors.append('[meshes] raw_inventory has 0 meshes (vacuous scan: verify skin_token/bundle index)')
        if per_category['materials']['raw'] == 0:
            errors.append('[materials] raw_inventory has 0 materials (vacuous scan: verify skin_token/bundle index)')

    # Optional skinning bone-hash integrity check
    bone_stats = export_rep.get("skinningIntegrity", {})
    unmatched_bones = int(bone_stats.get("unmatchedBoneHashes", 0))
    if unmatched_bones > 0:
        msg = f"[skinning] {unmatched_bones} bone hash(es) failed to match skeleton and fell back to joint 0"
        if allow_bone_fallback:
            warnings.append(msg)
        else:
            errors.append(msg)

    ok = len(errors) == 0
    return {
        "ok": ok,
        "game": raw_inv.get("game", export_rep.get("game", "")),
        "characterId": raw_inv.get("characterId", export_rep.get("characterId", "")),
        "skinId": raw_inv.get("skinId", export_rep.get("skinId", "")),
        "summary": per_category,
        "errors": errors,
        "warnings": warnings,
    }


def main() -> int:
    ap = argparse.ArgumentParser(description="DeskPetUnity Source-vs-Export Asset Reconciliation Gate")
    ap.add_argument("--raw-inventory", required=True, help="Path to raw_inventory.json scanned from game bundles")
    ap.add_argument("--export-report", required=True, help="Path to export_report.json generated by extractor/compiler")
    ap.add_argument("--exclusions", default="", help="Optional path to exclusions.json with explicit reason_code per skipped asset")
    ap.add_argument("--out", default="", help="Optional output path for reconcile_report.json")
    ap.add_argument("--allow-bone-fallback", action="store_true", help="Downgrade unmatched bone hashes from error to warning")
    ap.add_argument("--allow-empty-raw", action="store_true", help="Allow 0 raw meshes/materials (for synthetic/non-bundle characters only)")
    args = ap.parse_args()

    raw_inv = _load_json(Path(args.raw_inventory))
    export_rep = _load_json(Path(args.export_report))
    exclusions = _load_json(Path(args.exclusions)) if args.exclusions and Path(args.exclusions).exists() else {}

    report = reconcile(raw_inv, export_rep, exclusions, allow_bone_fallback=args.allow_bone_fallback, allow_empty_raw=args.allow_empty_raw)

    if args.out:
        out_path = Path(args.out)
        out_path.parent.mkdir(parents=True, exist_ok=True)
        out_path.write_text(json.dumps(report, ensure_ascii=False, indent=2) + "\n", encoding="utf-8")

    status = "PASS" if report["ok"] else "FAIL"
    print(f"[asset_reconcile_gate] {status} | game={report['game']} char={report['characterId']} skin={report['skinId']}")
    for cat in REQUIRED_CATEGORIES:
        s = report["summary"][cat]
        print(f"  - {cat:11s}: raw={s['raw']:3d}  exported={s['exported']:3d}  excluded={s['excluded']:3d}  missing={len(s['missing']):2d}  unbound={len(s['unbound']):2d}")
    for w in report["warnings"]:
        print(f"  [WARN] {w}")
    for e in report["errors"]:
        print(f"  [ERR]  {e}")

    return 0 if report["ok"] else 1


if __name__ == "__main__":
    sys.exit(main())
