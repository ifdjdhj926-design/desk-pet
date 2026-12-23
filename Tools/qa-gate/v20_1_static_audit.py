#!/usr/bin/env python3
# -*- coding: utf-8 -*-
"""Engine v20.1 Lead-side static audit.

Verifies: 215/215 Draft 2020-12 schema; fixed 7-game metadata; non-GFL2 metadata-only cleanup;
GFL2/fixture zero-byte delta vs baseline; config.json SHA256; offline single-file UI;
thumbnails; slim tray/menu API surface; build_meta/StreamingAssets packaged UI; no commit.
Read-only on production data (writes only temp/v20_1_work/static_audit_v20_1.json).
"""
from __future__ import annotations
import hashlib, json, re, sys, subprocess
from pathlib import Path
from collections import Counter, defaultdict
import jsonschema
from jsonschema import Draft202012Validator
from PIL import Image

REPO = Path(__file__).resolve().parents[2]
WD = REPO / "temp" / "v20_1_work"
CONFIG_BASELINE_SHA = "a5755917c1201e2868e791177ffb1775af2badb80ab915ee4d5598453a19f6ea"
BASELINE_CONTENT_HASH = "12432aae567c9d93fe6456830a49384e8d8e148b01a82694b2a939f7501f68df"
EXPECTED_VISIBLE = {"gfl2": 153, "wuwa": 16, "zzz": 16, "endfield": 13, "snowbreak": 6, "scsp": 6, "gakumas": 1}
EXPECTED_TOTAL = {"gfl2": 155, "wuwa": 16, "zzz": 16, "endfield": 13, "snowbreak": 7, "scsp": 6, "gakumas": 1, "fixture": 1}
GAME_ORDER = ["gfl2", "wuwa", "zzz", "endfield", "snowbreak", "scsp", "gakumas"]


def sha256(path: Path) -> str:
    h = hashlib.sha256()
    with open(path, "rb") as f:
        for b in iter(lambda: f.read(1 << 20), b""):
            h.update(b)
    return h.hexdigest()


def git(*args: str) -> str:
    try:
        return subprocess.check_output(["git", *args], cwd=REPO, stderr=subprocess.STDOUT).decode("utf-8", "replace").strip()
    except Exception as e:
        return "<git failed: %s>" % e


def main() -> int:
    checks = []
    details = {}
    def check(name, ok, detail):
        checks.append({"name": name, "ok": bool(ok), "detail": detail})
        return bool(ok)

    root = REPO / "UserData" / "Characters"
    schema_path = REPO / "Tools/asset-compiler/schema/pet_manifest.schema.json"
    schema = json.loads(schema_path.read_text(encoding="utf-8"))
    Draft202012Validator.check_schema(schema)
    validator = Draft202012Validator(schema)
    mans = sorted(root.glob("*/pet.manifest.json"))
    by_game = Counter()
    by_game_visible = Counter()
    hidden = []
    bad = []
    for p in mans:
        m = json.loads(p.read_text(encoding="utf-8"))
        errs = sorted(validator.iter_errors(m), key=lambda e: list(e.path))
        if errs:
            bad.append({"id": p.parent.name, "errors": [e.message for e in errs[:5]]})
        g = m.get("game", "?")
        by_game[g] += 1
        if m.get("hidden"):
            hidden.append(p.parent.name)
        else:
            by_game_visible[g] += 1
    details["schema"] = {"path": str(schema_path.relative_to(REPO)), "sha256": sha256(schema_path),
                          "draft": schema.get("$schema"), "total": len(mans), "pass": len(mans) - len(bad),
                          "fail": len(bad), "failures": bad,
                          "gameEnum": schema["properties"]["game"]["enum"]}
    check("schema-215", len(mans) == 215 and not bad, "Draft 2020-12: %d/%d PASS" % (len(mans) - len(bad), len(mans)))
    check("schema-game-enum", "scsp" in schema["properties"]["game"]["enum"] and "gakumas" in schema["properties"]["game"]["enum"],
          "enum=%s" % details["schema"]["gameEnum"])
    check("schema-searchAliases", "searchAliases" in schema.get("properties", {}), "optional top-level searchAliases property present")

    details["distribution"] = {"total": dict(by_game), "visible": dict(by_game_visible), "hidden": hidden}
    check("manifest-totals", dict(by_game) == EXPECTED_TOTAL, "byGame=%s" % dict(by_game))
    check("visible-game-counts", dict(by_game_visible) == EXPECTED_VISIBLE, "visible=%s" % dict(by_game_visible))
    check("hidden-4", sorted(hidden) == sorted(["clukay", "clukay_tb", "fixture_tex", "sample_snowbreak"]), "hidden=%s" % hidden)

    # Grouping expectation (mirrors engine): GFL2 by displayName prefix before ·; representative excludes dorm.
    chars = []
    for g in GAME_ORDER:
        bucket = defaultdict(list)
        for p in mans:
            m = json.loads(p.read_text(encoding="utf-8"))
            if m.get("hidden") or m.get("game") != g:
                continue
            if g == "gfl2" and "·" in m["displayName"]:
                cname = m["displayName"].split("·", 1)[0].strip()
            else:
                cname = m["displayName"].strip()
            bucket[cname].append(m["id"])
        for cname, ids in bucket.items():
            chars.append({"game": g, "name": cname, "skins": ids, "multi": len(ids) > 1})
    clukay = [c for c in chars if c["game"] == "gfl2" and c["name"] == "可露凯"]
    details["roster"] = {"characters": len(chars), "skins": sum(len(c["skins"]) for c in chars),
                          "multiSkinCharacters": sum(1 for c in chars if c["multi"]),
                          "clukaySkins": clukay[0]["skins"] if clukay else []}
    check("roster-117-211", len(chars) == 117 and sum(len(c["skins"]) for c in chars) == 211,
          "117 chars / 211 skins (computed from manifests)")
    check("clukay-7-skins", bool(clukay) and len(clukay[0]["skins"]) == 7,
          "clukay skins=%s" % (clukay[0]["skins"] if clukay else []))

    # Name cleanup + aliases
    name_map = json.loads((WD / "name_map.json").read_text(encoding="utf-8")) if (WD / "name_map.json").exists() else {}
    baseline_m = json.loads((WD / "baseline_manifests.json").read_text(encoding="utf-8")) if (WD / "baseline_manifests.json").exists() else {}
    name_errors = []
    alias_errors = []
    for p in mans:
        m = json.loads(p.read_text(encoding="utf-8"))
        cid = p.parent.name
        if m.get("hidden") or m.get("game") == "gfl2":
            continue
        if name_map.get(cid) and m.get("displayName") != name_map[cid]:
            name_errors.append("%s: %s != %s" % (cid, m.get("displayName"), name_map[cid]))
        bad_pat = re.compile(r"（绝区零）|绝区零|终末地|Gold Pilot|Batch 1|·\s*Endfield|·\s*[A-Za-z][A-Za-z' ]+$")
        if bad_pat.search(m.get("displayName", "")):
            name_errors.append("%s: residual engineering suffix: %s" % (cid, m.get("displayName")))
        aliases = m.get("searchAliases")
        if not isinstance(aliases, list) or len(aliases) < 2:
            alias_errors.append("%s: missing searchAliases" % cid)
            continue
        if cid in baseline_m and baseline_m[cid].get("displayName") not in aliases:
            alias_errors.append("%s: original displayName not preserved" % cid)
    details["names"] = {"checkedNonGfl2": sum(1 for p in mans if p.parent.name in name_map), "nameErrors": name_errors, "aliasErrors": alias_errors}
    check("clean-non-gfl2-displayNames", not name_errors, "%d canonical names, errors=%s" % (len(name_map), name_errors[:5]))
    check("searchAliases-preserve-originals", not alias_errors, "58 visible non-GFL2 manifests; errors=%s" % alias_errors[:5])
    examples = {}
    for cid, terms in {"snowbreak_acacia": ["Acacia", "安卡希雅"], "snowbreak_haru": ["Haru", "晴"], "zzz_evelyn": ["evelyn", "伊芙琳"], "zzz_qingyi": ["qingyi", "青衣"], "zzz_alice": ["Alice", "爱丽丝"], "zzz_lucy": ["Lucy", "露西"], "zzz_yuzuha": ["Yuzuha", "柚叶"], "gakumas_hski": ["Hski", "花海咲季"]}.items():
        p = root / cid / "pet.manifest.json"
        m = json.loads(p.read_text(encoding="utf-8"))
        blob = (m.get("displayName", "") + " " + " ".join(m.get("searchAliases", [])) + " " + cid).lower()
        examples[cid] = {"ok": all(t.lower() in blob for t in terms), "terms": terms}
    details["examples"] = examples
    check("search-examples", all(v["ok"] for v in examples.values()), json.dumps(examples, ensure_ascii=False))

    # Frozen GFL2 + metadata-only diff vs baseline snapshot
    base_hashes = json.loads((WD / "baseline_character_hashes.json").read_text(encoding="utf-8")) if (WD / "baseline_character_hashes.json").exists() else {}
    current = {}
    for p in sorted(root.rglob("*")):
        if p.is_file():
            current[str(p.relative_to(REPO)).replace("\\", "/")] = sha256(p)
    changed = sorted(k for k in set(base_hashes) | set(current) if base_hashes.get(k) != current.get(k))
    gfl2_changed = [k for k in changed if "/gfl2_" in k or "/clukay" in k]
    non_manifest_changed = [k for k in changed if not k.endswith("/pet.manifest.json")]
    non_target_manifest_changed = [k for k in changed if k.endswith("/pet.manifest.json") and Path(k).parent.name not in name_map]
    details["frozen"] = {"baselineFiles": len(base_hashes), "currentFiles": len(current), "changedFiles": len(changed),
                          "gfl2Changed": gfl2_changed, "nonManifestChanged": non_manifest_changed,
                          "nonTargetManifestChanged": non_target_manifest_changed}
    check("gfl2-zero-byte-delta", bool(base_hashes) and not gfl2_changed, "gfl2/clukay changed=%d of %d files" % (len(gfl2_changed), sum(1 for k in base_hashes if "/gfl2_" in k or "/clukay" in k)))
    check("non-gfl2-metadata-only", bool(base_hashes) and not non_manifest_changed and len(changed) == 58 and not non_target_manifest_changed,
          "changed=%d (all 58 non-GFL2 manifests); non-manifest changed=%d; other manifests changed=%d" % (len(changed), len(non_manifest_changed), len(non_target_manifest_changed)))

    cfg = REPO / "UserData/config.json"
    cfg_sha = sha256(cfg)
    details["config"] = {"sha256": cfg_sha, "baseline": CONFIG_BASELINE_SHA}
    check("config-json-sha256", cfg_sha == CONFIG_BASELINE_SHA, cfg_sha)

    # Offline UI
    html_path = REPO / "UnityProject/Assets/StreamingAssets/ui/roster_ui.html"
    html = html_path.read_text(encoding="utf-8") if html_path.exists() else ""
    urls = re.findall(r"https?://[^\s\"'<>]+", html, re.I)
    required_selectors = ["searchInput", "searchClear", "nav-all", "nav-favorites", "nav-recent", "cardGrid", "drawer", "drawerSkins", "partGroups", "scaleSlider", "toggleEye", "toggleTop", "togglePause", "rescanBtn", "activeChip", "toast", "loadingOverlay"]
    missing_selectors = [s for s in required_selectors if s not in html]
    forbidden_assets = [x for x in ["<script src=", "<link ", "@import", "url(http", "url('http", 'url("http'] if x.lower() in html.lower()]
    details["ui"] = {"exists": html_path.exists(), "bytes": len(html.encode("utf-8")), "sha256": sha256(html_path) if html_path.exists() else "",
                      "externalUrls": urls[:10], "missingSelectors": missing_selectors, "forbiddenAssets": forbidden_assets,
                      "hasApiRoster": "/api/roster" in html}
    check("roster-ui-offline-singlefile", html_path.exists() and not urls and not forbidden_assets and not missing_selectors and "/api/roster" in html,
          "bytes=%d externalUrls=%d forbiddenAssets=%d missingSelectors=%s" % (len(html.encode("utf-8")), len(urls), len(forbidden_assets), missing_selectors))

    # Thumbnails
    thumbs_dir = REPO / "UserData/Cache/thumbs"
    thumbs = sorted(thumbs_dir.glob("*.png")) if thumbs_dir.exists() else []
    visible_ids = []
    for p in mans:
        m = json.loads(p.read_text(encoding="utf-8"))
        if not m.get("hidden"):
            visible_ids.append(m["id"])
    bad_thumbs = []
    dims = Counter()
    for p in thumbs:
        try:
            with Image.open(p) as im:
                dims[im.size] += 1
                if im.size != (256, 256) or im.mode != "RGBA":
                    bad_thumbs.append({"id": p.stem, "size": im.size, "mode": im.mode})
        except Exception as e:
            bad_thumbs.append({"id": p.stem, "error": str(e)})
    covered = {p.stem for p in thumbs}
    missing_thumbs = [cid for cid in visible_ids if cid not in covered]
    per_game_cov = {}
    for g in GAME_ORDER:
        ids = []
        for p in mans:
            m = json.loads(p.read_text(encoding="utf-8"))
            if not m.get("hidden") and m.get("game") == g:
                ids.append(m["id"])
        per_game_cov[g] = "%d/%d" % (sum(1 for i in ids if i in covered), len(ids))
    details["thumbs"] = {"present": len(thumbs), "visible": len(visible_ids), "missing": missing_thumbs,
                          "dims": {"%sx%s" % k: v for k, v in dims.items()}, "bad": bad_thumbs, "perGame": per_game_cov}
    check("thumbs-256-rgba", bool(thumbs) and not bad_thumbs, "present=%d/%d dims=%s bad=%d" % (len(thumbs), len(visible_ids), dict(dims), len(bad_thumbs)))
    check("thumbs-7-game-coverage", all("/" not in v or not v.startswith("0/") for v in per_game_cov.values()), "coverage=%s" % per_game_cov)

    # Source wiring checks
    tray = (REPO / "UnityProject/Assets/_PetCore/Platform/Win32/TrayIconController.cs").read_text(encoding="utf-8")
    ctrl = (REPO / "UnityProject/Assets/_PetCore/Automation/ControlServer.cs").read_text(encoding="utf-8")
    roster_src = (REPO / "UnityProject/Assets/_PetCore/Automation/RosterService.cs").read_text(encoding="utf-8")
    tray_tokens = ["打开角色与皮肤库", "最近使用", "按游戏切换", "视线跟随", "窗口大小", "暂停", "窗口置顶", "重新扫描角色", "退出"]
    tray_missing = [t for t in tray_tokens if t not in tray]
    tray_old = [t for t in ["IdActionBase", "IdExpressionBase", "IdPartBase", "IdToggleWeapon", "BuildActionItems", "BuildExpressionItems"] if t in tray]
    check("tray-slim-menu", not tray_missing and not tray_old, "missing=%s oldWaterfallTokens=%s" % (tray_missing, tray_old))
    route_tokens = ["/ui", "/api/roster", "/api/thumb/", "/api/activate", "/api/favorite", "/api/part", "/api/state", "/api/rescan"]
    routes_missing = [t for t in route_tokens if ('"' + t + '"') not in ctrl and t not in ctrl]
    check("api-routes", not routes_missing and "FindFreePort" in ctrl and "(auto loopback port)" in ctrl,
          "missing=%s; autoPort=%s" % (routes_missing, "FindFreePort" in ctrl))
    check("roster-service-semantics", all(t in roster_src for t in ["NormalizeGame", "searchAliases", "RecentLimit = 10", "SetFavorite", "ui_prefs.json"]) and "SetPartOption" in ctrl,
          "aggregation/aliases/prefs/part hooks present")

    # Build metadata & packaged UI
    build_meta_path = REPO / "Builds/build_meta.json"
    build_meta = json.loads(build_meta_path.read_text(encoding="utf-8")) if build_meta_path.exists() else {}
    packaged_ui = REPO / "Builds/DeskPet_Data/StreamingAssets/ui/roster_ui.html"
    dll = REPO / "Builds/DeskPet_Data/Managed/Assembly-CSharp.dll"
    details["build"] = {"meta": build_meta, "exeSha256": sha256(REPO / "Builds/DeskPet.exe") if (REPO / "Builds/DeskPet.exe").exists() else "",
                        "packagedUiExists": packaged_ui.exists(), "packagedUiMatchesSource": packaged_ui.exists() and html_path.exists() and sha256(packaged_ui) == sha256(html_path),
                        "assemblySha256": sha256(dll) if dll.exists() else ""}
    check("build-new-contentHash", bool(build_meta) and build_meta.get("contentHash") not in (None, "", BASELINE_CONTENT_HASH),
          "contentHash=%s (baseline=%s)" % (build_meta.get("contentHash"), BASELINE_CONTENT_HASH))
    check("packaged-ui-matches-source", details["build"]["packagedUiMatchesSource"],
          "packaged=%s matchesSource=%s" % (packaged_ui.exists(), details["build"]["packagedUiMatchesSource"]))

    # git/commit boundary
    head = git("rev-parse", "--short", "HEAD")
    status = git("status", "--short")
    status_lines = [l for l in status.splitlines() if l.strip()]
    gfl2_status = [l for l in status_lines if "UserData/Characters/gfl2_" in l or "UserData/Characters/clukay" in l]
    cfg_status = [l for l in status_lines if l.endswith("UserData/config.json")]
    details["git"] = {"head": head, "status": status_lines, "gfl2Status": gfl2_status, "configStatus": cfg_status}
    check("head-not-committed", head == "5fd1cfe", "HEAD=%s (baseline 5fd1cfe)" % head)
    check("git-no-gfl2-no-config", not gfl2_status and not cfg_status, "gfl2/status=%d config/status=%d" % (len(gfl2_status), len(cfg_status)))

    ok = all(c["ok"] for c in checks)
    result = {"generatedAt": __import__("datetime").datetime.now().astimezone().isoformat(timespec="seconds"), "repo": str(REPO),
              "ok": ok, "passed": sum(1 for c in checks if c["ok"]), "failed": sum(1 for c in checks if not c["ok"]),
              "checks": checks, "details": details}
    WD.mkdir(parents=True, exist_ok=True)
    out = WD / "static_audit_v20_1.json"
    out.write_text(json.dumps(result, ensure_ascii=False, indent=2), encoding="utf-8")
    print("Draft2020-12 validator=%s jsonschema=%s" % (schema.get("$schema"), jsonschema.__version__))
    print("schema_sha256=%s" % details["schema"]["sha256"])
    print("TOTAL=%d PASS=%d FAIL=%d" % (details["schema"]["total"], details["schema"]["pass"], details["schema"]["fail"]))
    print("by_game=%s" % json.dumps(details["distribution"]["total"], ensure_ascii=False))
    print("visible=%s hidden=%s" % (json.dumps(details["distribution"]["visible"], ensure_ascii=False), details["distribution"]["hidden"]))
    print("roster: %d chars / %d skins; clukay=%s" % (details["roster"]["characters"], details["roster"]["skins"], details["roster"]["clukaySkins"]))
    print("thumbs: %d/%d; coverage=%s" % (len(thumbs), len(visible_ids), per_game_cov))
    print("build contentHash=%s packagedUi=%s" % (build_meta.get("contentHash"), details["build"]["packagedUiMatchesSource"]))
    print("=== CHECKS %d passed / %d failed ===" % (result["passed"], result["failed"]))
    for c in checks:
        print("[%s] %s :: %s" % ("PASS" if c["ok"] else "FAIL", c["name"], c["detail"]))
    print("saved=%s" % out)
    return 0 if ok else 1


if __name__ == "__main__":
    sys.exit(main())
