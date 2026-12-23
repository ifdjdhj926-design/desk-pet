#!/usr/bin/env python3
# -*- coding: utf-8 -*-
"""一键修复 P2-B 阶段因 postpass 覆盖导致 camera.actionMargins 回退的 11 套皮肤。

原理：
  P2-B 批量脚本在 11 套存在单 clip 越界(>2.15)回退 1.85 的皮肤上，将完整的三档阶梯结果
  记录在了 UserData/gate-reports/p2b_summary.json -> skins[<skin>].margins，
  但随后无条件调用 gfl2_gold_postpass.py --scan-dir 用局部 --clips 复测 JSON 覆写了
  pet.manifest.json 的 camera.actionMargins（导致其余已升级 clip 丢失或降级）。

用法：
  # 先预览差异（不改文件）
  python Tools/asset-compiler/repair_p2b_margins.py --dry-run

  # 实际写回 11 套皮肤的 pet.manifest.json 与 action-margin-scan/<skin>.json
  python Tools/asset-compiler/repair_p2b_margins.py
"""
from __future__ import annotations

import argparse
import json
from pathlib import Path


ROOT = Path(__file__).resolve().parents[2]


def main() -> int:
    ap = argparse.ArgumentParser(description="Repair clobbered camera.actionMargins from p2b_summary.json")
    ap.add_argument("--userdata", default=str(ROOT / "UserData"), help="UserData 目录")
    ap.add_argument("--summary", default="", help="p2b_summary.json 路径（默认 UserData/gate-reports/p2b_summary.json）")
    ap.add_argument("--only-unresolved", action="store_true", default=True,
                    help="默认仅修复存在 margin unresolved 的皮肤（传 --all-mismatched 可检查全部 131 套）")
    ap.add_argument("--all-mismatched", action="store_true", help="检查并修复所有 manifest 与 summary 不一致的皮肤")
    ap.add_argument("--dry-run", action="store_true", help="仅打印差异，不修改任何文件")
    args = ap.parse_args()

    userdata = Path(args.userdata).resolve()
    summary_p = Path(args.summary).resolve() if args.summary else (userdata / "gate-reports" / "p2b_summary.json")
    if not summary_p.is_file():
        print(f"[repair_p2b_margins] ERROR: summary not found: {summary_p}")
        return 1

    summary = json.loads(summary_p.read_text(encoding="utf-8-sig"))
    skins = summary.get("skins") or {}
    scan_dir = userdata / "gate-reports" / "action-margin-scan"

    repaired = 0
    checked = 0
    for skin_name, rec in sorted(skins.items()):
        expected = rec.get("margins") or {}
        if not expected:
            continue
        issues = rec.get("issues") or []
        is_unresolved = any("margin unresolved" in str(x) for x in issues)
        if not args.all_mismatched and not is_unresolved:
            continue

        mf_path = userdata / "Characters" / skin_name / "pet.manifest.json"
        if not mf_path.is_file():
            print(f"[repair_p2b_margins] SKIP missing manifest: {mf_path}")
            continue

        checked += 1
        mf = json.loads(mf_path.read_text(encoding="utf-8-sig"))
        actual = (mf.get("camera") or {}).get("actionMargins") or {}
        if actual == expected:
            continue

        repaired += 1
        print(f"[repair_p2b_margins] {skin_name}:")
        print(f"  before: {actual}")
        print(f"  after : {expected}")
        if not args.dry_run:
            mf.setdefault("camera", {})["actionMargins"] = dict(expected)
            mf_path.write_text(json.dumps(mf, ensure_ascii=False, indent=2) + "\n", encoding="utf-8")
            sp = scan_dir / f"{skin_name}.json"
            if sp.is_file():
                try:
                    sc = json.loads(sp.read_text(encoding="utf-8-sig"))
                    sc["finalMargins"] = dict(expected)
                    sc["margins"] = dict(expected)
                    sp.write_text(json.dumps(sc, ensure_ascii=False, indent=1), encoding="utf-8")
                except Exception as exc:
                    print(f"  [WARN] failed to sync scan JSON {sp}: {exc}")

    mode = "DRY-RUN" if args.dry_run else "APPLIED"
    print(f"[repair_p2b_margins] {mode}: checked={checked}, repaired={repaired}")
    return 0


if __name__ == "__main__":
    raise SystemExit(main())
