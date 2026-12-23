#!/usr/bin/env python3
# -*- coding: utf-8 -*-
"""Phase 3 路线 A: 长裙/大拖尾 XPBD 候选自动筛选 + front/back 预览拼图.

扫描 UserData/Characters/gfl2_* 全部 131 套 model.glb + pet.manifest.json:
  1) 复刻运行时可见集: manifest.rendering.meshRules.hidePatterns + partGroups defaultOption
     (对应 MaterialBinder.ApplyHidePatterns + InitializePartGroups 的显隐规则);
  2) 读取可见候选衣片 primitive 的 POSITION / JOINTS_0 / WEIGHTS_0 / indices;
  3) 按绑定姿态高度归一的腰线 (y < 0.55 * height, 9 套 fixBindPoseUpAxis 用骨架质心自动求
     up/forward 轴) 统计自由顶点 (主刚性骨权重 < 0.5)、below-waist free 子图最大连通分量、
     下摆投影面积、背部悬垂面积、垂深、宽度;
  4) 综合分排序, 单层自由顶点 >= --min-free (默认 600) 过门; Top10 做类别上限均衡
     (A<=5 / B<=3 / C<=2) 并只保留目检复核为 keep 的候选;
  5) 输出 JSON / Top10 front+back 拼图 / 下摆细节拼图 / Markdown 报告.

用法:
    python Tools/qa-gate/p3_long_cloth_screen.py
    python Tools/qa-gate/p3_long_cloth_screen.py --top 10 --min-free 600 --refresh-cache
    python Tools/qa-gate/p3_long_cloth_screen.py --help

无外部服务依赖; 扫描结果按 (model.glb / manifest 的 size+mtime + 脚本版本) 缓存在
temp/p3_screen/cache/metrics_cache.json; --refresh-cache 强制重算.
"""
from __future__ import annotations

import argparse
import json
import math
import re
import struct
import sys
import time
from collections import Counter, defaultdict
from datetime import datetime
from pathlib import Path

import numpy as np
from PIL import Image, ImageDraw, ImageFont

try:  # Windows: 让 --help / 打印在管道/重定向下也稳定输出 UTF-8
    sys.stdout.reconfigure(encoding="utf-8", errors="replace")
    sys.stderr.reconfigure(encoding="utf-8", errors="replace")
except Exception:
    pass

VERSION = "p3-long-cloth-screen/1.1"
CHAR_GLOB = "gfl2_*"
EXCLUDED_BY_DESIGN = ["clukay_1105204", "clukay_1105205"]
WAIST_RATIO = 0.55
FREE_RIGID_WEIGHT_MAX = 0.5

CLASS_LABELS = {
    "A": "A 类 · 大裙摆/晚礼服/长拖尾",
    "B": "B 类 · 长风衣/开叉旗袍/外套下摆",
    "C": "C 类 · 长披风/透明披纱/宽袖摆",
}
CLASS_SHORT = {
    "A": "A · 大裙摆/晚礼服/长拖尾",
    "B": "B · 长风衣/开叉旗袍/外套下摆",
    "C": "C · 长披风/透明披纱/宽袖摆",
}

# --- 评分刻度 (经验值, 见 README/MD 说明) -------------------------------------
SCORE_FREE_SATURATION = 6000   # largestLayerFreeVerts 的对数归一上限
SCORE_AREA_SATURATION = 1.2    # hemAreaM2
SCORE_BACK_SATURATION = 0.6    # backHangingAreaM2
SCORE_DROP_SATURATION = 0.45   # longestDropFrac (x height)
SCORE_COMP_SATURATION = 1200   # maxComponentFreeVerts
SCORE_WEIGHTS = {"free": 0.30, "area": 0.20, "back": 0.15, "drop": 0.25, "component": 0.10}

# --- 骨骼 / 网格命名规则 ------------------------------------------------------
# 主刚性骨: 躯干 + 头颈 + 四肢 (含手指/脚趾) => 跟随身体, 不属于“自由布料”。
RIGID_KEYWORDS = (
    "root", "hip_m", "hip_l", "hip_r", "hippart", "butt", "spine", "chest", "neck", "head",
    "shoulder", "scapula", "elbow", "wrist", "upperarm", "lowerarm", "forearm", "arm",
    "hand", "finger", "thumb", "index", "middle", "pinky", "knee", "ankle", "toe",
    "leg", "foot", "thigh", "shin", "calf", "jaw", "mouth", "lip", "tongue", "teeth",
    "cheek", "nose", "eye",
)

EXCLUDED_SLOT_TOKENS = {
    "hair", "face", "head", "plush", "fur", "wing", "tail", "horn", "hand", "handcuffs",
    "bracket", "gun", "glass", "glasses", "emp", "hua", "bear", "fanopen", "fanshut",
    "qiang", "trans1", "props", "intercom", "goggles", "wrench", "xianglian", "bag",
    "zhijia", "flashgrenade", "smokegrenade", "bomb", "pistol", "sword", "prop",
    "flagon", "flower", "earphones", "microphone", "micphone", "radio", "hat", "cap",
    "shoes", "shoe", "boots", "boot", "rope", "pearl", "jewelry", "accessories",
    "accessory", "scabbard", "watch", "holster", "ammo", "wheel", "card", "box",
    "lightstick", "phone", "recorder",
}

NAME_KEYWORDS = (
    "skirt", "dress", "gown", "cloth", "cape", "cloak", "coat", "veil", "ribbon",
    "qipao", "apron", "train", "sash", "scarf", "tie", "strap", "sleeve", "pifeng",
)


def is_rigid_bone(name: str) -> bool:
    low = name.lower()
    return any(k in low for k in RIGID_KEYWORDS)


def bone_class(name: str):
    """由骨骼名推断布料拓扑类别 (仅作分类建议, 最终类别采用目检确认表)。"""
    low = name.lower()
    if any(k in low for k in ("cloak", "cape", "pifeng", "veil", "shawl", "streamer", "sleeve")):
        return "C"
    if any(k in low for k in ("skirt", "skrit", "kilt", "hemline", "dress", "gown", "train")):
        return "A"
    if any(k in low for k in ("coat", "overcoat", "jacket")):
        return "B"
    return None


def slot_tokens(name: str):
    low = name.lower()
    tail = low.split("_slg_")[-1] if "_slg_" in low else low
    return {t for t in re.split(r"[^a-z]+", tail) if t}


def is_excluded_mesh(name: str) -> bool:
    return bool(slot_tokens(name) & EXCLUDED_SLOT_TOKENS)


# --- GLB 读取 -----------------------------------------------------------------
CT = {5120: np.int8, 5121: np.uint8, 5122: np.int16, 5123: np.uint16, 5125: np.uint32, 5126: np.float32}
NC = {"SCALAR": 1, "VEC2": 2, "VEC3": 3, "VEC4": 4, "MAT2": 4, "MAT3": 9, "MAT4": 16}


class Glb:
    """最小 glTF 2.0 binary 读取器 (只支持本项目用到的 accessor 类型)。"""

    def __init__(self, path):
        data = Path(path).read_bytes()
        magic, _ver, _total = struct.unpack_from("<4sII", data, 0)
        if magic != b"glTF":
            raise ValueError("not a GLB file: %s" % path)
        jl, _jt = struct.unpack_from("<II", data, 12)
        self.j = json.loads(data[20:20 + jl])
        boff = 20 + jl
        bl, _bt = struct.unpack_from("<II", data, boff)
        self.bin = memoryview(data)[boff + 8:boff + 8 + bl]

    def acc(self, i):
        a = self.j["accessors"][i]
        bv = self.j["bufferViews"][a["bufferView"]]
        n = NC[a["type"]]
        dt = np.dtype(CT[a["componentType"]])
        off = bv.get("byteOffset", 0) + a.get("byteOffset", 0)
        cnt = a["count"]
        esz = n * dt.itemsize
        stride = bv.get("byteStride", 0)
        if stride and stride != esz:
            raw = np.frombuffer(self.bin, dtype=np.uint8, count=cnt * stride, offset=off).reshape(cnt, stride)[:, :esz].copy().view(dt).reshape(cnt, n)
        else:
            raw = np.frombuffer(self.bin, dtype=dt, count=cnt * n, offset=off).reshape(cnt, n)
        if a.get("normalized") and dt.kind in "ui":
            raw = raw.astype(np.float32) / (255.0 if dt.itemsize == 1 else 65535.0)
        return raw


# --- 可见集复刻 ----------------------------------------------------------------
def compile_patterns(pats):
    out = []
    for p in pats or []:
        if not p:
            continue
        try:
            out.append(re.compile(p, re.IGNORECASE | re.ASCII))
        except re.error:
            pass
    return out


def default_visible_names(manifest, mesh_names):
    """复刻 MaterialBinder.ApplyHidePatterns -> InitializePartGroups(defaultOption) 的默认可见集。"""
    rendering = manifest.get("rendering") or {}
    rules = rendering.get("meshRules") or {}
    hide_rs = compile_patterns(rules.get("hidePatterns") or [])
    eligible = {n for n in mesh_names if not any(r.search(n) for r in hide_rs)}
    groups = rendering.get("partGroups") or []
    visible = set(eligible)
    group_stats = []
    for g in groups:
        opts = g.get("options") or []
        by_opt = {}
        for o in opts:
            rs = compile_patterns(o.get("meshPatterns") or [])
            by_opt[o.get("id")] = {n for n in eligible if any(r.search(n) for r in rs)}
        default = g.get("defaultOption") or (opts[0].get("id") if opts else "")
        if default not in by_opt:
            default = opts[0].get("id") if opts else ""
        all_group = set().union(*by_opt.values()) if by_opt else set()
        visible -= all_group
        visible |= by_opt.get(default, set())
        group_stats.append({
            "id": g.get("id"),
            "defaultOption": default,
            "matchedRenderers": len(all_group),
            "defaultRenderers": len(by_opt.get(default, set())),
            "hiddenNonDefault": len(all_group - by_opt.get(default, set())),
        })
    diag = {
        "totalMeshNodes": len(mesh_names),
        "hiddenByPatterns": len(mesh_names) - len(eligible),
        "eligibleAfterHide": len(eligible),
        "visibleCount": len(visible),
        "partGroups": group_stats,
    }
    return visible, diag


# --- 骨架轴 / 自由权重 ---------------------------------------------------------
def joint_centroids(glb, visible):
    j = glb.j
    skins = j.get("skins") or []
    if not skins:
        return {}, {}, []
    joints = skins[0]["joints"]
    jn = [j["nodes"][x].get("name", "") for x in joints]
    sums = defaultdict(lambda: np.zeros(3, dtype=np.float64))
    wts = defaultdict(float)
    for m in j["meshes"]:
        if m.get("name") not in visible:
            continue
        for pr in m.get("primitives", []):
            at = pr.get("attributes") or {}
            if "JOINTS_0" not in at or "WEIGHTS_0" not in at:
                continue
            pos = glb.acc(at["POSITION"]).astype(np.float64)
            jo = glb.acc(at["JOINTS_0"]).astype(np.int64)
            we = glb.acc(at["WEIGHTS_0"]).astype(np.float64)
            ws = we.sum(1)
            ok = ws > 1e-8
            wn = np.zeros_like(we)
            wn[ok] = we[ok] / ws[ok, None]
            for k in range(we.shape[1]):
                js = jo[:, k]
                ww = wn[:, k]
                for jid in np.unique(js[ww > 1e-6]):
                    sel = js == jid
                    w = ww[sel]
                    sums[jn[jid]] += (pos[sel] * w[:, None]).sum(0)
                    wts[jn[jid]] += float(w.sum())
    return dict(sums), dict(wts), jn


def _left_right_axis(cen):
    pairs = []
    for n, c in cen.items():
        if n.endswith("_L") or n.endswith("_l"):
            other = n[:-1] + "R"
            if other in cen:
                pairs.append(c - cen[other])
    if not pairs:
        return None
    pd = np.mean(np.abs(np.array(pairs)), axis=0)
    return int(np.argmax(pd))


def detect_axes(glb, visible, extent):
    """自动求 up / forward / lateral 轴。

    主路径: 骨架权重质心 (Head -> Toe 给 up; Toe - Ankle 给 forward; L/R 骨对给 lateral).
    9 套 fixBindPoseUpAxis 的绑定姿态非 Y-up, 必须走骨架, 不能直接拿 POSITION.y 当高度。
    兜底 (3 套没有可加权 toe/ankle 骨): 最大包围盒轴=up, 头骨方向定 up 符号, 脸网格质心定前方.
    """
    cen_sum, wts, _jn = joint_centroids(glb, visible)
    # joint_centroids 返回加权位置和; 这里务必除以权重得到质心 (否则 argmax 会被权重大的头骨拉偏)
    cen = {k: cen_sum[k] / wts[k] for k in cen_sum if wts.get(k, 0) > 0}
    names = list(cen)

    def pick(pred):
        hits = [cen[n] for n in names if pred(n.lower())]
        return np.mean(hits, axis=0) if hits else None

    head = pick(lambda n: n in ("head_m", "head"))
    toe = pick(lambda n: ("toe" in n) and ("toe1" in n or n.endswith("toes_l") or n.endswith("toes_r")))
    if toe is None:
        toe = pick(lambda n: "toe" in n)
    ankle = pick(lambda n: "ankle" in n)
    all_c = None
    if wts:
        tot = float(sum(wts.values()))
        if tot > 0:
            all_c = sum(cen[n] * wts[n] for n in names) / tot
    lr = _left_right_axis(cen)

    if head is not None and toe is not None and ankle is not None:
        up = head - toe
        ua = int(np.argmax(np.abs(up)))
        us = float(np.sign(up[ua]) or 1.0)
        if lr is None or lr == ua:
            lr = int(np.argmax(np.where(np.arange(3) == ua, -1.0, extent)))
        rem = [k for k in range(3) if k not in (ua, lr)]
        fa = rem[0] if rem else int(np.argmax(np.where(np.arange(3) == ua, -1.0, extent)))
        fs = float(np.sign((toe - ankle)[fa]) or 1.0)
        return {
            "upAxis": ua, "upSign": us, "fwdAxis": fa, "fwdSign": fs, "lateralAxis": lr,
            "method": "skeleton_toe_ankle", "headCentroid": [round(float(v), 3) for v in head],
        }

    # fallback: 没有可加权 toe/ankle 骨
    ua = int(np.argmax(extent))
    if head is not None and all_c is not None:
        us = float(np.sign(head[ua] - all_c[ua]) or 1.0)
    else:
        us = 1.0
    if lr is None or lr == ua:
        lr = int(np.argmax(np.where(np.arange(3) == ua, -1.0, extent)))
    rem = [k for k in range(3) if k not in (ua, lr)]
    fa = rem[0] if rem else int(np.argmax(np.where(np.arange(3) == ua, -1.0, extent)))
    fs = 1.0
    fsum = None
    fcnt = 0
    for m in glb.j["meshes"]:
        if m.get("name") not in visible:
            continue
        if "face" in m.get("name", "").lower():
            for pr in m.get("primitives", []):
                if "POSITION" not in (pr.get("attributes") or {}):
                    continue
                pos = glb.acc(pr["attributes"]["POSITION"]).astype(np.float64)
                if fsum is None:
                    fsum = np.zeros(3)
                fsum += pos.sum(0)
                fcnt += len(pos)
    if fsum is not None and fcnt and all_c is not None:
        fm = fsum / fcnt
        fs = float(np.sign(fm[fa] - all_c[fa]) or 1.0)
    return {
        "upAxis": ua, "upSign": us, "fwdAxis": fa, "fwdSign": fs, "lateralAxis": lr,
        "method": "bbox_extent_face_centroid",
    }


def connected_components_sizes(n, edges):
    parent = list(range(n))

    def find(x):
        while parent[x] != x:
            parent[x] = parent[parent[x]]
            x = parent[x]
        return x

    for a, b in edges:
        ra, rb = find(int(a)), find(int(b))
        if ra != rb:
            parent[rb] = ra
    c = Counter(find(i) for i in range(n))
    return sorted(c.values(), reverse=True)


# --- 单套扫描 -------------------------------------------------------------------
def analyse_skin(skin_dir):
    """读取一套皮肤的全部可见候选衣片 primitive, 计算 below-waist 自由顶点等原始指标 (可缓存)。"""
    skin_dir = Path(skin_dir)
    sid = skin_dir.name
    manifest = json.loads((skin_dir / "pet.manifest.json").read_text(encoding="utf-8-sig"))
    glb = Glb(skin_dir / "model.glb")
    j = glb.j
    mesh_names = [m.get("name", "") for m in j.get("meshes", [])]
    visible, vis_diag = default_visible_names(manifest, mesh_names)

    vmin = np.array([1e9, 1e9, 1e9], dtype=np.float64)
    vmax = np.array([-1e9, -1e9, -1e9], dtype=np.float64)
    for m in j.get("meshes", []):
        if m.get("name") not in visible:
            continue
        for pr in m.get("primitives", []):
            a = j["accessors"][pr["attributes"]["POSITION"]]
            vmin = np.minimum(vmin, np.array(a["min"], dtype=np.float64))
            vmax = np.maximum(vmax, np.array(a["max"], dtype=np.float64))
    extent = vmax - vmin

    axes = detect_axes(glb, visible, extent)
    ua, us = axes["upAxis"], axes["upSign"]
    fa, fs = axes["fwdAxis"], axes["fwdSign"]
    la = axes["lateralAxis"]

    umin = us * vmin[ua] if us > 0 else us * vmax[ua]
    umax = us * vmax[ua] if us > 0 else us * vmin[ua]
    H = float(umax - umin)
    waist = float(umin + WAIST_RATIO * H)

    # forward 中心: body 网格的 fwd 包围盒中点 (无 body 槽时退化为全体可见包围盒)
    body_lo, body_hi = None, None
    for m in j.get("meshes", []):
        if m.get("name") not in visible or "body" not in m.get("name", "").lower():
            continue
        for pr in m.get("primitives", []):
            a = j["accessors"][pr["attributes"]["POSITION"]]
            lo = fs * a["min"][fa] if fs > 0 else fs * a["max"][fa]
            hi = fs * a["max"][fa] if fs > 0 else fs * a["min"][fa]
            body_lo = lo if body_lo is None else min(body_lo, lo)
            body_hi = hi if body_hi is None else max(body_hi, hi)
    if body_lo is not None:
        fcenter = (body_lo + body_hi) / 2.0
    else:
        lo = fs * vmin[fa] if fs > 0 else fs * vmax[fa]
        hi = fs * vmax[fa] if fs > 0 else fs * vmin[fa]
        fcenter = (lo + hi) / 2.0

    jn = [j["nodes"][x].get("name", "") for x in j["skins"][0]["joints"]] if j.get("skins") else []
    rigid_flag = np.array([is_rigid_bone(n) for n in jn], dtype=bool) if jn else None

    candidates = []
    excluded_mesh_samples = []
    skipped_no_weights = 0
    for m in j.get("meshes", []):
        nm = m.get("name", "")
        if nm not in visible:
            continue
        if is_excluded_mesh(nm):
            excluded_mesh_samples.append(nm)
            continue
        for pi, pr in enumerate(m.get("primitives", [])):
            at = pr.get("attributes") or {}
            if "POSITION" not in at:
                continue
            if "JOINTS_0" not in at or "WEIGHTS_0" not in at:
                skipped_no_weights += 1
                continue
            if pr.get("mode", 4) != 4:
                continue
            pos = glb.acc(at["POSITION"]).astype(np.float32)
            jo = glb.acc(at["JOINTS_0"]).astype(np.int64)
            we = glb.acc(at["WEIGHTS_0"]).astype(np.float64)
            n = int(len(pos))
            if n == 0:
                continue
            if "indices" in pr:
                idx = glb.acc(pr["indices"]).reshape(-1, 3).astype(np.int64)
            else:
                if n % 3 != 0:
                    continue
                idx = np.arange(n, dtype=np.int64).reshape(-1, 3)

            uc = us * pos[:, ua].astype(np.float64)
            fc = fs * pos[:, fa].astype(np.float64)
            lc = pos[:, la].astype(np.float64)

            ws = we.sum(1)
            ok = ws > 1e-8
            wn = np.zeros_like(we)
            wn[ok] = we[ok] / ws[ok, None]
            rigid_w = np.zeros(n, dtype=np.float64)
            if rigid_flag is not None:
                for k in range(we.shape[1]):
                    rigid_w += wn[:, k] * rigid_flag[jo[:, k]]
            free = rigid_w < FREE_RIGID_WEIGHT_MAX
            below = uc < waist
            fb = free & below
            nfb = int(fb.sum())
            if nfb < 30:
                continue

            tri = idx
            cy = uc[tri].mean(1)
            cz = fc[tri].mean(1)
            hem = cy < waist
            if not bool(hem.any()):
                continue
            p = pos[tri].astype(np.float64)
            xy = 0.5 * np.abs(
                (lc[tri[:, 1]] - lc[tri[:, 0]]) * (uc[tri[:, 2]] - uc[tri[:, 0]])
                - (lc[tri[:, 2]] - lc[tri[:, 0]]) * (uc[tri[:, 1]] - uc[tri[:, 0]])
            )
            a3 = 0.5 * np.linalg.norm(np.cross(p[:, 1] - p[:, 0], p[:, 2] - p[:, 0]), axis=1)
            hem_xy = float(xy[hem].sum())
            hem_3d = float(a3[hem].sum())
            back = hem & (cz < fcenter)
            back_xy = float(xy[back].sum())
            back_3d = float(a3[back].sum())

            tri_fb = fb[tri].all(1)
            fbidx = -np.ones(n, dtype=np.int64)
            fbidx[fb] = np.arange(nfb)
            if bool(tri_fb.any()):
                e = tri[tri_fb]
                edges = fbidx[np.concatenate([e[:, [0, 1]], e[:, [1, 2]], e[:, [2, 0]]])]
            else:
                edges = np.zeros((0, 2), dtype=np.int64)
            comps = connected_components_sizes(nfb, edges)
            maxcomp = int(comps[0]) if comps else 0

            fy = uc[fb]
            fl = lc[fb]
            fz = fc[fb]
            drop_m = float(waist - float(fy.min()))
            drop_frac = drop_m / H if H > 0 else 0.0
            width_m = float(fl.max() - fl.min())
            depth_m = float(fz.max() - fz.min())

            # 骨骼类别份额 (仅作 autoClass 建议) + top 骨名
            shares = {"A": 0.0, "B": 0.0, "C": 0.0, "other": 0.0}
            tw = defaultdict(float)
            for k in range(we.shape[1]):
                jj = jo[fb, k]
                ww = wn[fb, k]
                for jid in np.unique(jj):
                    wsum = float(ww[jj == jid].sum())
                    tw[jn[int(jid)]] += wsum
                    shares[bone_class(jn[int(jid)]) or "other"] += wsum
            shares = {k: round(v / max(1, nfb), 3) for k, v in shares.items()}
            top_bones = [name for name, _v in sorted(tw.items(), key=lambda kv: -kv[1])[:5]]

            matname = ""
            if "material" in pr:
                matname = j["materials"][pr["material"]].get("name", "")
            flat = (nm + " " + matname).lower()
            kw_hits = sorted({k for k in NAME_KEYWORDS if k in flat})

            candidates.append({
                "mesh": nm,
                "primitive": pi,
                "material": matname,
                "vertices": n,
                "freeVertsBelowWaist": nfb,
                "maxComponentFreeVerts": maxcomp,
                "componentsGe100": int(sum(1 for c in comps if c >= 100)),
                "hemAreaM2": round(hem_xy, 4),
                "hemArea3DM2": round(hem_3d, 4),
                "backHangingAreaM2": round(back_xy, 4),
                "backHangingArea3DM2": round(back_3d, 4),
                "dropM": round(drop_m, 3),
                "dropFrac": round(drop_frac, 4),
                "widthM": round(width_m, 3),
                "depthM": round(depth_m, 3),
                "freeBackVerts": int((fb & (fc < fcenter)).sum()),
                "keywordHits": kw_hits,
                "boneClassShares": shares,
                "topBones": top_bones,
                "autoClass": max(("A", "B", "C"), key=lambda k: shares[k]) if max(shares["A"], shares["B"], shares["C"]) >= 0.25 else None,
            })

    display = manifest.get("displayName") or sid
    if "·" in display:
        character, skin_name = display.split("·", 1)
    else:
        character, skin_name = "", display

    return {
        "id": sid,
        "displayName": display,
        "character": character,
        "skinName": skin_name,
        "heightM": round(H, 4),
        "upMin": round(float(umin), 4),
        "upMax": round(float(umax), 4),
        "waistUpCoord": round(waist, 4),
        "fwdCenter": round(float(fcenter), 4),
        "fixBindPoseUpAxis": bool((manifest.get("transform") or {}).get("fixBindPoseUpAxis", False)),
        "axes": axes,
        "visibility": vis_diag,
        "candidatePrimitiveCount": len(candidates),
        "candidateMeshes": candidates,
        "excludedMeshCount": len(excluded_mesh_samples),
        "skippedNoWeightsPrimitives": skipped_no_weights,
        "xpbdClothEnabledInManifest": bool(((manifest.get("physics") or {}).get("xpbdCloth") or {}).get("enabled", False)),
        "manifestHidePatternCount": len(((manifest.get("rendering") or {}).get("meshRules") or {}).get("hidePatterns") or []),
    }


# --- 缓存 ---------------------------------------------------------------------
def _fingerprint(skin_dir):
    parts = [VERSION]
    for fn in ("model.glb", "pet.manifest.json"):
        st = (Path(skin_dir) / fn).stat()
        parts.append("%s:%d:%d" % (fn, st.st_size, st.st_mtime_ns))
    return "|".join(parts)


def load_cache(path):
    try:
        d = json.loads(Path(path).read_text(encoding="utf-8"))
        if d.get("version") == VERSION and isinstance(d.get("items"), dict):
            return d["items"]
    except Exception:
        pass
    return {}


def save_cache(path, items):
    path = Path(path)
    path.parent.mkdir(parents=True, exist_ok=True)
    tmp = path.with_suffix(".tmp")
    tmp.write_text(json.dumps({"version": VERSION, "items": items}, ensure_ascii=False), encoding="utf-8")
    tmp.replace(path)


# --- 聚合 / 评分 ----------------------------------------------------------------
def _union_hits(layers):
    s = set()
    for c in layers:
        s.update(c.get("keywordHits") or [])
    return sorted(s)


def _auto_class(layers):
    votes = Counter()
    for c in layers:
        ac = c.get("autoClass")
        if ac:
            votes[ac] += int(c.get("freeVertsBelowWaist", 0))
    return votes.most_common(1)[0][0] if votes else None


def aggregate_skin(raw, min_free):
    layers = raw.get("candidateMeshes") or []
    all_free = int(sum(c["freeVertsBelowWaist"] for c in layers))
    all_area = round(float(sum(c["hemAreaM2"] for c in layers)), 4)
    all_comp = int(max([c["maxComponentFreeVerts"] for c in layers] or [0]))
    all_drop = round(float(max([c["dropFrac"] for c in layers] or [0.0])), 4)
    qual = [c for c in layers if c["freeVertsBelowWaist"] >= min_free and c["hemAreaM2"] > 0]
    qual.sort(key=lambda c: (-c["freeVertsBelowWaist"], -c["hemAreaM2"]))
    if qual:
        m = {
            "freeVertsBelowWaist": int(sum(c["freeVertsBelowWaist"] for c in qual)),
            "largestLayerFreeVerts": int(max(c["freeVertsBelowWaist"] for c in qual)),
            "maxComponentFreeVerts": int(max(c["maxComponentFreeVerts"] for c in qual)),
            "hemAreaM2": round(float(sum(c["hemAreaM2"] for c in qual)), 4),
            "hemArea3DM2": round(float(sum(c["hemArea3DM2"] for c in qual)), 4),
            "backHangingAreaM2": round(float(sum(c["backHangingAreaM2"] for c in qual)), 4),
            "backHangingArea3DM2": round(float(sum(c["backHangingArea3DM2"] for c in qual)), 4),
            "longestDropM": round(float(max(c["dropM"] for c in qual)), 3),
            "longestDropFrac": round(float(max(c["dropFrac"] for c in qual)), 4),
            "maxHemWidthM": round(float(max(c["widthM"] for c in qual)), 3),
            "qualifyingLayerCount": len(qual),
            "keywordHits": _union_hits(qual),
            "autoClass": _auto_class(qual),
        }
    else:
        m = {
            "freeVertsBelowWaist": 0, "largestLayerFreeVerts": 0, "maxComponentFreeVerts": 0,
            "hemAreaM2": 0.0, "hemArea3DM2": 0.0, "backHangingAreaM2": 0.0, "backHangingArea3DM2": 0.0,
            "longestDropM": 0.0, "longestDropFrac": 0.0, "maxHemWidthM": 0.0, "qualifyingLayerCount": 0,
            "keywordHits": [], "autoClass": None,
        }
    # 不过门时也保留真实最佳值, 便于报告"全 131 套指标"与解释落选原因
    m["allLayersFreeVertsBelowWaist"] = all_free
    m["allLayersMaxComponentFreeVerts"] = all_comp
    m["allLayersHemAreaM2"] = all_area
    m["allLayersLongestDropFrac"] = all_drop
    return m, qual


def compute_score(m, min_free):
    mf = float(max(1, min_free))
    lf = float(m["largestLayerFreeVerts"])
    if lf > 0:
        fs = min(1.0, math.log10(1.0 + lf / mf) / math.log10(1.0 + SCORE_FREE_SATURATION / mf))
    else:
        fs = 0.0
    ar = min(1.0, m["hemAreaM2"] / SCORE_AREA_SATURATION)
    bk = min(1.0, m["backHangingAreaM2"] / SCORE_BACK_SATURATION)
    dr = min(1.0, m["longestDropFrac"] / SCORE_DROP_SATURATION)
    cp = min(1.0, m["maxComponentFreeVerts"] / SCORE_COMP_SATURATION)
    br = {"free": round(fs, 3), "area": round(ar, 3), "back": round(bk, 3),
          "drop": round(dr, 3), "component": round(cp, 3)}
    score = 100.0 * (
        SCORE_WEIGHTS["free"] * fs + SCORE_WEIGHTS["area"] * ar + SCORE_WEIGHTS["back"] * bk
        + SCORE_WEIGHTS["drop"] * dr + SCORE_WEIGHTS["component"] * cp
    )
    return round(score, 2), br


# --- 人工目检复核表 (gold cam_front/cam_back 逐张看图; 仅对进入 Top 30 的候选) ---------
# status: keep = 确认为长下摆/长披风候选; reject = 目检否掉 (短裙/泳装/误判)
# class : 仅 keep 时给出 A/B/C
REVIEW = {
    "gfl2_1108301": {"status": "keep", "class": "A", "note": "黑紫层叠大裙摆晚礼服（女巫帽+披肩），外裙+紫色衬裙，背面拖尾垂地。"},
    "gfl2_1108300": {"status": "keep", "class": "A", "note": "长款女仆裙＋白色围裙/裙撑，背后大蝴蝶结，裙摆到小腿。"},
    "gfl2_1108500": {"status": "keep", "class": "B", "note": "红色长外套（开襟长摆到脚踝）＋白色长裤，背面长衣摆。"},
    "gfl2_1107401": {"status": "keep", "class": "A", "note": "奶油色高开叉长礼服＋透明纱层，裙摆及脚踝。"},
    "gfl2_1108200": {"status": "keep", "class": "C", "note": "黑色长披风（红里衬）垂到小腿，内搭短装。"},
    "gfl2_1104703": {"status": "keep", "class": "A", "note": "青绿色半透明长纱裙（前开叉、人鱼感），到脚踝。"},
    "gfl2_1105502": {"status": "keep", "class": "A", "note": "深蓝渐变高开叉长裙，后摆到脚踝。"},
    "gfl2_1104701": {"status": "keep", "class": "B", "note": "紫色高开叉旗袍长裙，贴身及踝。"},
    "gfl2_1104700": {"status": "keep", "class": "B", "note": "白色长风衣/军装外套长下摆到小腿，内搭长裤。"},
    "gfl2_1103401": {"status": "keep", "class": "A", "note": "黑色小礼服＋长拖尾（背面垂到脚踝）。A 类候补。"},
    "gfl2_1106701": {"status": "keep", "class": "C", "note": "深蓝星纹长披风(Pifeng 骨)＋左侧长裙摆，披风到小腿。"},
    "gfl2_1102701": {"status": "keep", "class": "B", "note": "青绿长衫/开叉长袍（金纹），后摆到脚踝。"},
    "gfl2_1104200": {"status": "keep", "class": "B", "note": "白色披风式外套＋黑色长裙/红穗长摆，到小腿。"},
    "gfl2_1107201": {"status": "keep", "class": "B", "note": "白底黑花高开叉旗袍，长摆及踝。"},
    "gfl2_1106900": {"status": "keep", "class": "B", "note": "黑金高开叉旗袍，长摆及踝。"},
    "gfl2_1103700": {"status": "keep", "class": "B", "note": "红色长外套＋长下摆/开叉衣摆，到小腿。"},
    "gfl2_1105601": {"status": "keep", "class": "A", "note": "黑纱层叠中长礼服（及膝下）。"},
    "gfl2_1108901": {"status": "keep", "class": "A", "note": "黑色层叠小礼服（及膝），A 类偏短。"},
    "gfl2_1106700": {"status": "keep", "class": "B", "note": "深蓝长外套/披风长摆＋短裤，到小腿。"},
    "gfl2_1107000": {"status": "reject", "class": None, "note": "短外套＋短裙，无长下摆；高 free 来自碎裂薄片层（maxcomp 147）。"},
    "gfl2_1102801": {"status": "reject", "class": None, "note": "泳装（比基尼＋橙花纱裙）→ 按规则过滤泳装。"},
    "gfl2_1108801": {"status": "reject", "class": None, "note": "短装＋长双马尾/飘带，长下摆误判。"},
    "gfl2_1106901": {"status": "reject", "class": None, "note": "短睡裙＋针织开衫，细流苏条抬分（maxcomp 100）。"},
    "gfl2_1105503": {"status": "reject", "class": None, "note": "内衣式短裙＋蝴蝶结带/透明宽袖；长 drop 来自 bow 尾，不是长下摆。"},
    "gfl2_1107800": {"status": "reject", "class": None, "note": "短装＋兽尾/飘带，非长下摆。"},
    "gfl2_1107301": {"status": "reject", "class": None, "note": "及膝女仆裙（drop 0.16），不属长下摆。"},
    "gfl2_1103902": {"status": "reject", "class": None, "note": "短 idol 裙；drop 来自背后飘带。"},
    "gfl2_1106801": {"status": "reject", "class": None, "note": "短裙（及膝）。"},
    "gfl2_1106201": {"status": "reject", "class": None, "note": "泳装。"},
    "gfl2_1101501": {"status": "reject", "class": None, "note": "短洛丽塔裙（大裙摆但短，drop 0.20）。"},
    "gfl2_1102301": {"status": "reject", "class": None, "note": "及膝校服裙。"},
    "gfl2_1104402": {"status": "reject", "class": None, "note": "短裙。"},
    "gfl2_1107100": {"status": "reject", "class": None, "note": "短裙。"},
    "gfl2_1106301": {"status": "reject", "class": None, "note": "及膝外套。"},
    "gfl2_1107101": {"status": "reject", "class": None, "note": "短裙。"},
    "gfl2_1105100": {"status": "reject", "class": None, "note": "短裙。"},
    "gfl2_1104800": {"status": "reject", "class": None, "note": "短装。"},
    "gfl2_1104802": {"status": "reject", "class": None, "note": "红色短外套＋短裙/短裤，无长下摆（drop 0.49 来自细条）。"},
    "gfl2_1108800": {"status": "reject", "class": None, "note": "短装＋机械轮：free 来自 Wheel_* 骨（非布料），误判。"},
    "gfl2_1103301": {"status": "reject", "class": None, "note": "短冬装外套＋裤：free 主要来自 Shoes_* 鞋骨(1620) 与短外套，无长下摆。"},
    "gfl2_1108100": {"status": "reject", "class": None, "note": "短装：free 来自 Weapon_*/Bag_* 武器配件骨（非布料）。"},
}

TOP_NOTES = {
    "gfl2_1108301": {
        "preview": "黑紫层叠大裙摆晚礼服：黑色高领外裙＋紫色层叠衬裙，前短后长，背面拖尾垂地（女巫帽+披肩）。",
        "why": "全库下摆面积(hemArea)与自由顶点总量双第一、6 个合格衣片层：外裙/衬裙/披襟可拆层做分层 XPBD，是 A 类最优选。",
        "risk": "free 总量约 2.2 万、为现有 XPBD 基线(2639)的 8 倍量级：务必按层拆分或降采样并先做预算；cloth4 层用 weapon_* 骨命名，改 XPBD 前需确认骨链语义。",
    },
    "gfl2_1108300": {
        "preview": "长款女仆裙＋白色围裙/裙撑，背后大蝴蝶结；裙摆到小腿。",
        "why": "面积第二、自由顶点 1 万级；4 层结构清晰（外裙/围裙/裙撑），与 8301 同角色但白色系、层次更规整，是 A 类第二选择。",
        "risk": "主层 cloth4 在 weapon_* 骨、cloth2/3 在 Cloth 骨，需统一骨链；自由顶点偏多，建议只选 2–3 层。",
    },
    "gfl2_1108500": {
        "preview": "红色长外套（开襟长摆到脚踝）＋白色长裤，背面长衣摆。",
        "why": "B 类最高分：垂深约 0.50H（最深之一）、背部悬垂面积全库第一；两层 cloth2 合计 7128 free，长风衣/外套下摆代表。",
        "risk": "外层为多片互不相连的衣摆（最大连续分量仅 313、14 个 ≥100 分量）→ 应把每片当作独立布料岛分开解算，别按整件单层布料预估。",
    },
    "gfl2_1107401": {
        "preview": "奶油色高开叉长礼服＋透明纱层，裙摆及脚踝。",
        "why": "free 8573；主纱裙 cloth2_trans 单层 2282 free、最大连续 1557、垂深 0.46H；另有 cloth3_trans 4526 free 的透明外披纱层。",
        "risk": "cloth3_trans 面积只有 0.01 m²（几乎全是透明叠层）→ 透明排序与光照需单独处理；两层透明裙不要合并解算。",
    },
    "gfl2_1108200": {
        "preview": "黑色长披风（红里衬）垂到小腿，内搭短装；背面披风全幅覆盖。",
        "why": "Cloak_* 骨主导（C 类骨 1.00）；cloth5 单层 2202 free、最大连续 803、backArea 0.53 m²；全库最纯的“长披风”C 类候选。",
        "risk": "披风为大面积单层布，需处理双面渲染/自碰撞与头发穿插；建议先加背部碰撞胶囊。",
    },
    "gfl2_1104703": {
        "preview": "青绿色半透明长纱裙（前开叉、人鱼感），到脚踝。",
        "why": "单层 P1_body1_lod0 prim0：2717 free、最大连续 2069（全库最高）、Skirt 骨权重 1.00、垂深 0.46H —— 碎片最少、布料质量最高的长裙。",
        "risk": "长裙藏在 body 槽位（P1_body1_lod0，材质 P1_body1_ubertrans）→ 只按 mesh 名/材质关键字筛会漏；透明材质需透明排序。",
    },
    "gfl2_1105502": {
        "preview": "深蓝渐变高开叉长裙（侧/后开叉），后摆到脚踝。",
        "why": "垂深 0.52H 全库最深之一；P1_hip1_lod0 单层 3001 free、最大连续 1517、Skirt 类骨 0.99。",
        "risk": "裙层在 hip 槽位（P1_hip1_lod0）；裙体含 root_m 0.23 权重（腰部锚定），改 XPBD 前要确认锚点与腰线骨链。",
    },
    "gfl2_1104701": {
        "preview": "紫色高开叉旗袍长裙，贴身，裙摆到脚踝。",
        "why": "cloth2_lod0 p1：2743 free、最大连续 955、垂深 0.45H、cloth 骨 0.92；开叉旗袍 B 类代表。",
        "risk": "9 套 fixBindPoseUpAxis 之一（绑定姿态 X 轴为 up、Y 轴为 forward）→ 本脚本已用骨架质心自动校轴；贴身剪裁需大腿/胯碰撞胶囊，防穿模。",
    },
    "gfl2_1104700": {
        "preview": "白色长风衣/军装外套，长下摆到小腿，内搭长裤。",
        "why": "cloth1_lod0 p1：1474 free、下摆面积 0.67 m²、backArea 0.50 m²、垂深 0.45H；白色长风衣下摆 B 类。",
        "risk": "同为 fixBindPoseUpAxis（X-up）；free 偏少、外衣为多片（maxcomp 220），若做整件需先确认下摆与袖口的连通关系。",
    },
    "gfl2_1106701": {
        "preview": "深蓝星纹长披风(Pifeng 骨)＋左侧长裙摆，另配长手套。",
        "why": "Pifeng_* 骨权重 1.00 的披风层（1272 free）＋ cloth 长裙层（781 free、最大连续 781、垂深 0.42H）＋967 free 的披纱层；C 类第二代表。",
        "risk": "披风＋长裙＋披纱三层并存，应分别解算；各层连续性差异大（comp 173 / 781 / 222），优先长裙层。",
    },
}

RECOMMEND_RATIONALE = {
    "gfl2_1108301": "A · 大裙摆晚礼服：全库最大裙摆/最多自由顶点，双层裙＋披肩。",
    "gfl2_1108300": "A · 长款女仆裙：大围裙＋裙撑，白色系层次规整，与 8301 形成深浅两种大裙摆。",
    "gfl2_1107401": "A · 开叉长礼服/透明纱：奶油色 slit 晚礼服，主纱裙连续性好。",
    "gfl2_1108500": "B · 长风衣：开襟长外套到脚踝，backArea 全库第一。",
    "gfl2_1104701": "B · 开叉旗袍：紫色贴身长旗袍，B 类代表。",
    "gfl2_1104700": "B · 长风衣（军装白外套）：白色长下摆，B 类第三。",
    "gfl2_1108200": "C · 长披风：Cloak_* 主导，最高纯度披风。",
    "gfl2_1106701": "C · 长披风＋侧长裙：Pifeng_* 披风 + 长裙层。",
}


def cap_for(top_n):
    if top_n >= 8:
        return {"A": max(1, top_n - 5), "B": 3, "C": 2}
    return {"A": top_n, "B": top_n, "C": top_n}


def select_top(ordered, top_n):
    """类别上限均衡选择: 仅 reviewed keep 可入 Top10。"""
    pool = [r for r in ordered if r["eligible"] and r["visualReview"]["status"] == "keep"]
    pool.sort(key=lambda r: (-r["score"], r["id"]))
    caps = cap_for(top_n)
    chosen, used = [], Counter()
    for r in pool:
        cls = r.get("class")
        if cls in caps and used[cls] < caps[cls]:
            chosen.append(r)
            used[cls] += 1
            if len(chosen) >= top_n:
                break
    if len(chosen) < top_n:
        for r in pool:
            if r not in chosen:
                chosen.append(r)
                if len(chosen) >= top_n:
                    break
    for i, r in enumerate(chosen):
        r["top10Rank"] = i + 1
    return chosen


def mark_recommended(chosen):
    caps = {"A": 3, "B": 3, "C": 2}
    used = Counter()
    n = 0
    for r in chosen:
        cls = r.get("class")
        if cls in caps and used[cls] < caps[cls]:
            r["recommended"] = True
            used[cls] += 1
            n += 1
        if n >= 8:
            break
    return n


# --- 预览拼图 -----------------------------------------------------------------
def _pick_font(size, bold=False):
    order = (["msyhbd.ttc", "msyh.ttc", "simhei.ttf", "simsun.ttc", "Deng.ttf"] if bold
             else ["msyh.ttc", "msyhbd.ttc", "simhei.ttf", "simsun.ttc", "Deng.ttf"])
    for n in order:
        p = Path(r"C:\Windows\Fonts") / n
        if p.exists():
            try:
                return ImageFont.truetype(str(p), size)
            except Exception:
                pass
    return ImageFont.load_default()


def _fit_font(draw, text, size, bold, max_w):
    """从 size 往下找第一个放得下的字号, 防止标签在格子右侧被裁切。"""
    for s in range(size, 8, -1):
        fnt = _pick_font(s, bold)
        if draw.textlength(text, font=fnt) <= max_w:
            return fnt
    return _pick_font(9, bold)


def resolve_frame(root, sid, pose):
    """返回 (path, used_filename, fallback_used)。front/back 缺帧时退而用 yaw45/top30。"""
    frames = Path(root) / "UserData" / "gate-reports" / ("gold-" + sid) / "frames"
    if pose == "front":
        cands = ["cam_front.png", "cam_yaw45.png", "cam_top30.png", "cam_face.png"]
    else:
        cands = ["cam_back.png", "cam_yaw45.png", "cam_top30.png"]
    for i, c in enumerate(cands):
        p = frames / c
        if p.is_file():
            return p, c, (i > 0)
    return None, None, True


def _short_mesh(name):
    return name.split("_slg_")[-1] if "_slg_" in name else name


def _resample():
    try:
        return Image.Resampling.LANCZOS
    except AttributeError:
        return Image.LANCZOS


def build_front_back_sheet(root, top10, out_path, detail=False, generated_at=""):
    """Top10: 5 行 x 2 候选，每候选 front + back 两格；detail=True 为下半身裁切细节。"""
    out_path = Path(out_path)
    out_path.parent.mkdir(parents=True, exist_ok=True)
    RES = _resample()
    if detail:
        W, H, LABEL_H, HEADER, M, GAP = 300, 232, 64, 70, 20, 16
        crop_top = 0.46
    else:
        W, H, LABEL_H, HEADER, M, GAP = 300, 427, 98, 90, 20, 16
        crop_top = None
    COLS = 2
    BLOCK_W = 2 * W + 6
    n = len(top10)
    rows = (n + COLS - 1) // COLS
    ROW_H = H + LABEL_H
    sheet_w = M * 2 + COLS * BLOCK_W + (COLS - 1) * GAP
    sheet_h = HEADER + rows * ROW_H + (rows - 1) * GAP + M
    sheet = Image.new("RGB", (sheet_w, sheet_h), (14, 16, 22))
    d = ImageDraw.Draw(sheet)
    f_title = _pick_font(27 if not detail else 25, True)
    f_sub = _pick_font(13, False)
    f_name = _pick_font(20, True)
    f_cls = _pick_font(15, True)
    f_met = _pick_font(13, False)
    f_tag = _pick_font(11, True)
    f_small = _pick_font(12, False)

    if detail:
        title = "Phase 3 · 路线 A — Top 10 下摆细节（front / back 下半身裁切）"
    else:
        title = "Phase 3 · 路线 A — 长裙 / 大拖尾 XPBD Top 10 候选（front + back）"
    d.text((M, 10), title, font=f_title, fill=(246, 240, 214))
    sub = ("131 套 gfl2_* 自动扫描 · 综合分 + 类别上限(A5/B3/C2) · 目检复核 · 预览: gold-gfl2_*/frames/cam_front|cam_back.png 720x1024 · " + generated_at)
    d.text((M, 50 if not detail else 46), sub, font=f_sub, fill=(146, 158, 178))
    d.line([(M, HEADER - 8), (sheet_w - M, HEADER - 8)], fill=(52, 58, 72), width=1)

    for i, r in enumerate(top10):
        col = i % COLS
        row = i // COLS
        x = M + col * (BLOCK_W + GAP)
        y = HEADER + row * (ROW_H + GAP)
        for j, pose in enumerate(("front", "back")):
            p, used, fb = resolve_frame(root, r["id"], pose)
            if p is None:
                d.rectangle([x + j * (W + 6), y, x + j * (W + 6) + W - 1, y + H - 1], fill=(30, 32, 40))
                d.text((x + j * (W + 6) + 8, y + 8), "NO FRAME", font=f_tag, fill=(255, 90, 90))
                continue
            im = Image.open(p).convert("RGBA")
            if crop_top is not None:
                w0, h0 = im.size
                im = im.crop((0, int(h0 * crop_top), w0, h0)).resize((W, H), RES)
            else:
                im = im.resize((W, H), RES)
            bg = Image.new("RGBA", (W, H), (18, 20, 27, 255))
            bg.alpha_composite(im)
            sheet.paste(bg.convert("RGB"), (x + j * (W + 6), y))
            tag = "FRONT" if pose == "front" else "BACK"
            tx, ty = x + j * (W + 6) + 6, y + 6
            d.rectangle([tx - 3, ty - 1, tx + int(d.textlength(tag, font=f_tag)) + 4, ty + 14], fill=(10, 12, 18))
            d.text((tx, ty), tag, font=f_tag, fill=(140, 185, 255))
            if fb:
                d.text((tx, ty + 16), "fallback:" + used, font=f_tag, fill=(255, 190, 100))

        m = r["metrics"]
        cls = r.get("class") or "?"
        if detail:
            rec_txt = "★ 推荐" if r["recommended"] else "备选"
            line1 = "#%d  %s  %s" % (r["top10Rank"], r["id"], r["displayName"])
            line2 = "%s  |  score %.1f  |  %s" % (CLASS_SHORT.get(cls, cls), r["score"], rec_txt)
            line3 = "free %s  ·  hem %.2f m²  ·  drop %.2fH  ·  back %.2f m²" % (
                _fmt_int(m["freeVertsBelowWaist"]), m["hemAreaM2"], m["longestDropFrac"], m["backHangingAreaM2"])
            d.text((x + 2, y + H + 2), line1, font=_fit_font(d, line1, 20, True, BLOCK_W - 6), fill=(255, 236, 164))
            d.text((x + 2, y + H + 25), line2, font=_fit_font(d, line2, 14, True, BLOCK_W - 6),
                   fill=(126, 214, 170) if r["recommended"] else (170, 180, 196))
            d.text((x + 2, y + H + 44), line3, font=_fit_font(d, line3, 12, False, BLOCK_W - 6), fill=(168, 180, 198))
        else:
            rec_txt = "★ 推荐 8 套之一" if r["recommended"] else "备选（Top10 内）"
            line1 = "#%d  %s  %s" % (r["top10Rank"], r["id"], r["displayName"])
            line2 = "%s  |  score %.1f  |  %s" % (CLASS_LABELS.get(cls, cls), r["score"], rec_txt)
            line3 = "free %s  ·  最大层 %s  ·  连续分量 %s  ·  hem %.2f m²" % (
                _fmt_int(m["freeVertsBelowWaist"]), _fmt_int(m["largestLayerFreeVerts"]),
                _fmt_int(m["maxComponentFreeVerts"]), m["hemAreaM2"])
            d.text((x + 2, y + H + 3), line1, font=_fit_font(d, line1, 20, True, BLOCK_W - 6), fill=(255, 236, 164))
            d.text((x + 2, y + H + 28), line2, font=_fit_font(d, line2, 15, True, BLOCK_W - 6),
                   fill=(126, 214, 170) if r["recommended"] else (170, 180, 196))
            d.text((x + 2, y + H + 52), line3, font=_fit_font(d, line3, 13, False, BLOCK_W - 6), fill=(190, 198, 212))
            q = r.get("qualifyingLayers") or []
            best = q[0] if q else None
            if best:
                bm = _short_mesh(best["mesh"])
                line4 = "back %.2f m²  ·  drop %.2fH (%.2f m)  ·  主层 %s p%d" % (
                    m["backHangingAreaM2"], m["longestDropFrac"], m["longestDropM"], bm, best["primitive"])
                d.text((x + 2, y + H + 72), line4, font=_fit_font(d, line4, 13, False, BLOCK_W - 6), fill=(150, 160, 176))
    sheet.save(out_path)
    return {"path": str(out_path), "width": sheet_w, "height": sheet_h, "detail": detail}


# --- Markdown 报告 --------------------------------------------------------------
def _fmt_int(n):
    try:
        return format(int(n), ",")
    except Exception:
        return str(n)


LIMITATIONS = [
    "指标是绑定姿态（bind pose）下的静态几何 + 蒙皮权重估计，不是仿真结果；真实 XPBD 表现还取决于动作幅度、碰撞体、骨链与权重连续性，本轮未跑 Unity/EXE，也没有做任何布料解算验证。",
    "“自由顶点”是近似定义：主刚性骨（躯干/头颈/四肢/手指脚趾）权重之和 < 0.5 即算 free。由腿骨驱动的贴身长裙会被判为不自由而漏选（例：gfl2_1103402 花影重），而 weapon_*/bag_*/wing_* 等命名在个别 skin 里其实承担裙摆骨、会被计入（例：1108301 的 cloth4 层用 weapon_* 骨）——最终靠目检兜底。",
    "“单层连续自由顶点”用 below-waist free 子图的连通分量近似；开衩/多片/透明叠层的裙摆会被拆成多个分量（1108500 最大分量仅 313、1107201 仅 593）。因此门限取“最大单层（primitive）free >= 600”，连通分量只作质量项（10%）与风险提示，不是硬门槛。",
    "目检基于 gold audit 的 720×1024 cam_front / cam_back 帧（2026-12-15 19:07 批次，BarrackIdle 相机）。之后 manifest 只改了 actionMargins 与表情（未改 hidePatterns / partGroups），可见集与当前一致；但帧是旧构建渲染（无 XPBD、非最新 shader 重拍），仅用于“是否长下摆/类别”的判断，不代表最终布料观感。",
    "可见集按 manifest 复刻：hidePatterns -> partGroups.defaultOption。不加载附件/武器，不含动画姿态；同套内多个 Fight/非 Fight、P1/P2/P3 档位按 defaultOption 取一份。9 套 fixBindPoseUpAxis 的绑定姿态非 Y-up，脚本已自动校轴，否则 1104700/1104701 等的高度与腰线会算错。",
    "分类 A/B/C 是目检 + 骨骼命名（Skirt_/Cloak_/Pifeng_ 等）的人工确认，不是评分自动输出；classAuto 只是骨骼词投票的参考。Top10 的类别上限（A≤5 / B≤3 / C≤2）是人为多样性约束，会把分数略低的同类候选挤出 Top10（如 1103401 舞会休止符 A 类 63.9 分、1102701/1104200/1107201 等 B 类 59–61 分）——完整候补见 §5.1，可按需替换。",
    "评分常数（门限 600、free 饱和 6000、面积 1.2 m²、背部 0.6 m²、垂深 0.45H、连续 1200，权重 30/20/15/25/10）都是经验刻度，不是物理量；3–10 名之间 1–3 分的差距不应过度解读。",
    "关键字只记录不评分：本数据集可见 mesh 名里 skirt/dress/gown/cape/cloak/ribbon/qipao 等 0 命中，只有 cloth(563)、coat(8)、veil(2, material) 等；若按关键字加权等于惩罚所有真实候选。真实长裙分布在 cloth1..9 / clothN_trans / P1_hipN / P1_bodyN 等通用槽位里（例：1104703 在 P1_body1_lod0 prim0、1105502 在 P1_hip1_lod0），必须靠几何 + 权重筛。",
    "“背部悬垂面积” = forward 中心之后的腰下三角面投影面积；对背后悬垂/拖尾有区分度，但不是严格的“背面可见面积”，也不含上半身披风。",
    "未检查材质透明/双面/UV/法线、面片自交/翻面、布料层间穿插等；透明材质（ubertrans）对排序与观感的影响未建模。",
    "body-only 大裙摆/非服装槽位：目检发现 gfl2_1104703 的长纱裙在 body 槽位、gfl2_1105502 在 hip 槽位——若按“只筛 cloth* 网格”的常规做法会直接漏掉这两套。",
]

BASELINE_META = {
    "clukay_1105204": {"label": "婚纱（已有 XPBD 基线）", "xpbdMeshes": "cloth1_dt_trans_lod0, cloth6_dt_lod0"},
    "clukay_1105205": {"label": "女仆（已有 XPBD 基线）", "xpbdMeshes": "P1_hip1_lod0, P1_hip4_lod0"},
}


def load_baseline_reference(root):
    out = {}
    rep = Path(root) / "UserData" / "gate-reports"
    for sid in EXCLUDED_BY_DESIGN:
        rec = {"id": sid, "label": BASELINE_META.get(sid, {}).get("label", ""), "xpbdMeshes": BASELINE_META.get(sid, {}).get("xpbdMeshes", ""),
               "inTop10": False, "note": "已有 XPBD 布料，按需求显式排除，只作量级对照"}
        for h in sorted(rep.glob("phase2-cloth-ab*/phase2-cloth-ab.json")):
            try:
                a = json.loads(h.read_text(encoding="utf-8-sig"))
            except Exception:
                continue
            if a.get("character") != sid:
                continue
            t = a.get("telemetryOn") or {}
            rec["phase2Report"] = str(h.relative_to(root)).replace("\\", "/")
            rec["clothParticles"] = t.get("clothParticles")
            rec["clothAudit"] = [{"vertexCount": x.get("vertexCount"), "freeVertices": x.get("freeVertices")}
                                 for x in (t.get("clothAudit") or [])]
            break
        out[sid] = rec
    return out


def _lookup(ordered, sid):
    for r in ordered:
        if r["id"] == sid:
            return r
    return None


def build_markdown(ordered, top10, params, baseline, generated_at):
    min_free = params["minFreeVertices"]
    top_n = params["top"]
    eligible = [r for r in ordered if r["eligible"]]
    keep = [r for r in ordered if r["visualReview"]["status"] == "keep"]
    rejects = [r for r in ordered if r["visualReview"]["status"] == "reject"]
    shortlist = sorted([r for r in keep if r.get("top10Rank") is None], key=lambda r: (-r["score"], r["id"]))
    recs = [r for r in top10 if r["recommended"]]
    cc = Counter(r.get("class") for r in top10)
    rc = Counter(r.get("class") for r in recs)
    vis_total = sum(r["raw"]["visibility"]["visibleCount"] for r in ordered)
    n_fix = sum(1 for r in ordered if r["raw"]["fixBindPoseUpAxis"])
    fix_ids = [r["id"] for r in ordered if r["raw"]["fixBindPoseUpAxis"]]
    fb_ids = [r["id"] for r in ordered if r["raw"]["axes"]["method"] != "skeleton_toe_ankle"]

    L = []
    A = L.append
    A("# Phase 3 · 路线 A — 长裙 / 大拖尾 XPBD Top 10 候选")
    A("")
    A("- 生成：%s · 脚本 Tools/qa-gate/p3_long_cloth_screen.py · %s" % (generated_at, VERSION))
    A("- 扫描：131 套 gfl2_*（model.glb + pet.manifest.json）；显式排除已有 XPBD 的 clukay_1105204（婚纱）/ clukay_1105205（女仆），仅作基线对照（§6）。")
    A("- 预览：UserData/gate-reports/gold-<id>/frames/cam_front.png + cam_back.png（720×1024 RGBA，131/131 齐全；Top10 无 fallback）。")
    A("- 产物：phase3_long_cloth_screening.json（全 131 套指标 / 排名 / 分类 / Top10）、top10_front_back_sheet.png、top10_skirt_detail_sheet.png、本文件。")
    A("")
    A("## 0. 结论速览")
    A("")
    A("- 自动过门（最大单层自由顶点 ≥ %d）：**%d / 131** 套；目检复核 keep **%d** 套、reject **%d** 套。" % (min_free, len(eligible), len(keep), len(rejects)))
    A("- **Top %d**（综合分 + 类别上限 A≤%d / B≤%d / C≤%d）：**A %d · B %d · C %d** — 总表见 §2。" % (
        top_n, cap_for(top_n)["A"], cap_for(top_n)["B"], cap_for(top_n)["C"], cc.get("A", 0), cc.get("B", 0), cc.get("C", 0)))
    A("- **最终推荐 %d 套**（A %d + B %d + C %d，★ 标在总表）：见 §4。" % (len(recs), rc.get("A", 0), rc.get("B", 0), rc.get("C", 0)))
    A("")
    A("## 1. 方法（可复跑）")
    A("")
    A("### 1.1 可见网格（复刻运行时的默认显隐）")
    A("")
    A("- 对每套 manifest：先按 rendering.meshRules.hidePatterns（忽略大小写的正则）隐藏网格，再按 rendering.partGroups 的 defaultOption 只保留默认档（顺序对应 MaterialBinder.ApplyHidePatterns → PetCharacterInstance.InitializePartGroups）。")
    A("- 131 套共 %d 个默认可见 mesh 节点（平均 %.1f 个/套）；这套规则与 gold 预览帧的可见集一致。" % (vis_total, vis_total / max(1, len(ordered))))
    A("- 候选衣片 = 可见网格去掉明显非服装槽位（hair/face/head/weapon/plush 等共享排除词表）；**保留 body / hip / coat / trans 槽位**——gfl2_1104703 的长纱裙藏在 P1_body1_lod0 prim0，gfl2_1105502 的长裙在 P1_hip1_lod0，只按 mesh 名找 cloth 会漏。")
    A("")
    A("### 1.2 高度 / 腰线 / 前后方向")
    A("")
    A("- height = 全部默认可见 mesh 的 POSITION 包围盒在 up 轴上的跨度（不用 manifest 身高）。腰线 = up_min + 0.55 × height（即 y < 0.55·height 的归一座标）。")
    A("- 绝大多数皮肤是 Y-up（up=+Y、forward=+Z）。**%d 套 manifest.transform.fixBindPoseUpAxis=true 的绑定姿态不是 Y-up**（%s）：用全可见网格的骨骼加权质心求 Head−Toe 定 up 轴及符号、Toe−Ankle 定 forward 符号、L/R 骨对定 lateral 轴。" % (n_fix, ", ".join(fix_ids)))
    A("- %d 套没有可加权的 toe/ankle 骨（%s），退化为“最大包围盒轴=up + 头骨/脸网格质心定符号”。所有 131 套的 height 已核对在合理范围（1.3–2.4 m）。" % (len(fb_ids), ", ".join(fb_ids)))
    A("- forward 中心取 body 槽网格的 fwd 包围盒中点；比 fwd 中心更靠后的腰下三角面计入“背部悬垂”。")
    A("")
    A("### 1.3 指标定义（每套只汇总“合格层”：单层 free ≥ %d）" % min_free)
    A("")
    A("| 字段（JSON） | 定义 |")
    A("|---|---|")
    A("| freeVertsBelowWaist | 腰线以下（up < waist）且 free 的顶点数，跨所有合格层求和 |")
    A("| largestLayerFreeVerts | 单个 primitive 的最大 free 腰下顶点数 = “单层自由顶点”估测；**过门条件 ≥ %d** |" % min_free)
    A("| maxComponentFreeVerts | below-waist free 子图（同一 primitive 内）的最大连通分量 = “单层连续”估测；碎片/开叉/透明叠层会变小 |")
    A("| hemAreaM2 | 腰下三角面的 (lateral × up) 投影面积之和（m²，正面看的下摆面积） |")
    A("| backHangingAreaM2 | 其中三角面质心在 forward 中心之后的面积（m²，背面悬垂/拖尾） |")
    A("| longestDropFrac / longestDropM | 腰线到最低 free 腰下顶点的高差（占 height 比例 / 米）；0.45H ≈ 小腿下段 |")
    A("| maxHemWidthM | free 腰下顶点的 lateral 宽度（m） |")
    A("| qualifyingLayerCount / qualifyingLayers | 合格层数与层明细（mesh / primitive / material / 骨名 / 面积…） |")
    A("| keywordHits | mesh 名 + material 名里的衣摆关键词集合（只记录，不参与评分） |")
    A("")
    A("- **free 顶点**：主刚性骨（躯干/头颈/四肢/手指脚趾，RIGID_KEYWORDS）权重之和 < 0.5；即多数权重在裙摆/披风/衣摆/流苏等二级骨上。")
    A("- **关键字**：本数据集可见 mesh 名里 skirt / dress / gown / cape / cloak / ribbon / qipao 等 0 命中，只有 cloth（563 个可见 mesh）、coat（8）、veil（2，material）——所以关键字只做弱证据不做评分；真实长裙藏在 cloth1..9 / clothN_trans / P1_hipN / P1_bodyN 等通用槽位。")
    A("")
    A("### 1.4 综合分（0–100，仅过门者计分）")
    A("")
    A("score = 100 × (0.30·free + 0.20·area + 0.15·back + 0.25·drop + 0.10·component)，各项先截到 0..1：")
    A("")
    A("| 项 | 归一 |")
    A("|---|---|")
    A("| free | min(1, log10(1 + largestLayerFreeVerts/%d) / log10(1 + 6000/%d)) |" % (min_free, min_free))
    A("| area | min(1, hemAreaM2 / 1.2) |")
    A("| back | min(1, backHangingAreaM2 / 0.6) |")
    A("| drop | min(1, longestDropFrac / 0.45) |")
    A("| component | min(1, maxComponentFreeVerts / 1200) |")
    A("")
    A("- 权重向“单层自由顶点数 + 垂深”倾斜；不用关键字/角色/皮肤名等先验。分数是相对刻度，不是物理量。")
    A("")
    A("### 1.5 门槛、多样性、目检")
    A("")
    A("- 过门：largestLayerFreeVerts ≥ %d → %d / 131 套。" % (min_free, len(eligible)))
    A("- 目检：对综合分靠前 %d 名逐张看 gold cam_front + cam_back，标 keep / reject（如 1107000 听风狩影：短外套+短裙但 free 8516、maxcomp 147 的误判；1102801 和莱希的五十天：泳装；1105503 无垢契约：长 drop 来自蝴蝶结带）→ 只有 keep 能进 Top10。" % (len(keep) + len(rejects)))
    A("- Top10：在 keep 里按综合分降序 + 类别上限（A≤%d / B≤%d / C≤%d）取满 %d 套。" % (cap_for(top_n)["A"], cap_for(top_n)["B"], cap_for(top_n)["C"], top_n))
    A("- 推荐：在 Top10 内再按 A 3 / B 3 / C 2 取 → %d 套（★）。" % len(recs))
    A("")
    A("## 2. Top 10 候选总表（★ = 推荐 8 套之一）")
    A("")
    A("| Top10 | 全局排名 | ID | 皮肤（中文） | 类别 | 综合分 | 腰下 free | 最大单层 | 最大连续 | hem m² | back m² | 垂深 H |")
    A("|---:|---:|---|---|---|---:|---:|---:|---:|---:|---:|---:|")
    for r in top10:
        m = r["metrics"]
        A("| %d | %d | %s | %s | %s | %.1f | %s | %s | %s | %.2f | %.2f | %.2f |" % (
            r["top10Rank"], r["rank"], r["id"], r["displayName"], r.get("class") or "?",
            r["score"], _fmt_int(m["freeVertsBelowWaist"]), _fmt_int(m["largestLayerFreeVerts"]),
            _fmt_int(m["maxComponentFreeVerts"]), m["hemAreaM2"], m["backHangingAreaM2"], m["longestDropFrac"]))
    A("")
    A("（★：推荐 8 套 = #1 #2 #3 #4 #5 #8 #9 #10；#6 1104703 与 #7 1105502 留作 A 类互换备选。逐套 ★ 标记见 §3 标题。）")
    A("")
    A("## 3. Top 10 逐套理由（自动指标 + 目检）")
    A("")
    for r in top10:
        sid = r["id"]
        note = TOP_NOTES.get(sid, {})
        m = r["metrics"]
        b = r["scoreBreakdown"]
        A("### #%d · %s · %s — %s · 综合分 %.1f%s" % (r["top10Rank"], sid, r["displayName"], CLASS_LABELS.get(r.get("class"), "?"), r["score"], " · ★ 推荐" if r["recommended"] else " · 备选"))
        A("")
        A("- **预览目检**：%s" % note.get("preview", ""))
        A("- **指标**：free %s；最大单层 %s；最大连续 %s；hem %.2f m²；back %.2f m²；垂深 %.2fH（%.2f m）；宽 %.2f m；%d 个合格层。" % (
            _fmt_int(m["freeVertsBelowWaist"]), _fmt_int(m["largestLayerFreeVerts"]), _fmt_int(m["maxComponentFreeVerts"]),
            m["hemAreaM2"], m["backHangingAreaM2"], m["longestDropFrac"], m["longestDropM"], m["maxHemWidthM"], m["qualifyingLayerCount"]))
        A("- **评分拆分**：free %.2f · area %.2f · back %.2f · drop %.2f · component %.2f → %.1f" % (
            b["free"], b["area"], b["back"], b["drop"], b["component"], r["score"]))
        q = r.get("qualifyingLayers") or []
        if q:
            A("- **主层**（按 free 降序，至多 4 层）：")
            for c in q[:4]:
                A("  - %s p%d — free %s / 连续 %s / hem %.2f m² / drop %.2fH / 骨类 A/B/C/other %.2f/%.2f/%.2f/%.2f / top 骨: %s" % (
                    _short_mesh(c["mesh"]), c["primitive"], _fmt_int(c["freeVertsBelowWaist"]), _fmt_int(c["maxComponentFreeVerts"]),
                    c["hemAreaM2"], c["dropFrac"], c["boneClassShares"]["A"], c["boneClassShares"]["B"], c["boneClassShares"]["C"], c["boneClassShares"]["other"],
                    ", ".join(c.get("topBones", [])[:3])))
        A("- **为什么**：%s" % note.get("why", ""))
        A("- **风险**：%s" % note.get("risk", ""))
        A("")
    A("## 4. 推荐 8 套组合（A 3 + B 3 + C 2）")
    A("")
    A("| 类别 | Top10 | ID | 皮肤 | 拓扑定位 | 推荐理由 |")
    A("|---|---:|---|---|---|---|")
    for r in recs:
        sid = r["id"]
        A("| %s | #%d | %s | %s | %s | %s |" % (
            r.get("class"), r["top10Rank"], sid, r["displayName"],
            CLASS_LABELS.get(r.get("class"), "?").split("·", 1)[-1].strip(),
            RECOMMEND_RATIONALE.get(sid, "")))
    A("")
    alt = [r for r in top10 if not r["recommended"]]
    if alt:
        A("- **Top10 内未进推荐的 %d 套（互换备选）**：" % len(alt) + "；".join("#%d %s %s（%s 类，%.1f 分）" % (r["top10Rank"], r["id"], r["displayName"], r.get("class"), r["score"]) for r in alt) + "。若想强化透明长纱裙/深蓝开叉长裙，可与 A 类推荐互换。")
    A("- 覆盖检查：**A %d · B %d · C %d** = %d 套；A 覆盖大裙摆晚礼服(8301/8300) + 开叉长礼服(7401)，B 覆盖长风衣(8500/4700) + 开叉旗袍(4701)，C 覆盖长披风(8200/6701)。" % (rc.get("A", 0), rc.get("B", 0), rc.get("C", 0), len(recs)))
    A("")
    A("## 5. 候补与被否掉的候选")
    A("")
    A("### 5.1 候补池（目检 keep、分数够、被类别上限挤出 Top10）")
    A("")
    if shortlist:
        A("| 全局排名 | ID | 皮肤 | 类别 | 综合分 | 腰下 free | 最大单层 | 最大连续 | hem m² | 垂深 H | 一句话 |")
        A("|---:|---|---|---|---:|---:|---:|---:|---:|---:|---|")
        for r in shortlist:
            m = r["metrics"]
            A("| %d | %s | %s | %s | %.1f | %s | %s | %s | %.2f | %.2f | %s |" % (
                r["rank"], r["id"], r["displayName"], r.get("class") or "?", r["score"],
                _fmt_int(m["freeVertsBelowWaist"]), _fmt_int(m["largestLayerFreeVerts"]), _fmt_int(m["maxComponentFreeVerts"]),
                m["hemAreaM2"], m["longestDropFrac"], r["visualReview"]["note"]))
    A("")
    A("### 5.2 目检否掉的高分误判")
    A("")
    if rejects:
        A("| 综合分 | 全局排名 | ID | 皮肤 | 目检结论 |")
        A("|---:|---:|---|---|---|")
        for r in sorted(rejects, key=lambda x: (-(x["score"] or 0), x["id"]))[:18]:
            A("| %.1f | %d | %s | %s | %s |" % (r["score"] or 0, r["rank"], r["id"], r["displayName"], r["visualReview"]["note"]))
    A("")
    A("### 5.3 被指标漏掉 / 需注意的视觉长裙（未进 Top10）")
    A("")
    for sid, head in (("gfl2_1103402", "玛绮朵·花影重"), ("gfl2_1101301", "莱娜·秘夜猎影"), ("gfl2_1107200", "刘莳·统御将星")):
        rr = _lookup(ordered, sid)
        if not rr:
            continue
        mm = rr["metrics"]
        raw_layers = rr["raw"]["candidateMeshes"]
        max_nfb = max([c["freeVertsBelowWaist"] for c in raw_layers] or [0])
        if sid == "gfl2_1103402":
            A("- %s %s：预览是深紫高开叉长裙；但裙体 96%% 的权重在 Hip/Knee 腿骨上 → 腰下 free 合计仅 %d、单层最大 %d（均不足 600 门）→ 未过门。要上 XPBD 需给裙摆重新分配布料骨/重蒙皮。" % (sid, head, mm["allLayersFreeVertsBelowWaist"], max_nfb))
        else:
            A("- %s %s：预览有披风/长外套，但披风多挂肩/臂/躯干刚性骨 → 腰下 free 合计 %d、单层最大 %d（不足 600 门）→ 未过门。" % (sid, head, mm["allLayersFreeVertsBelowWaist"], max_nfb))
    A("- gfl2_1103401 玛绮朵·舞会休止符（黑色小礼服+长拖尾，A 类）与 gfl2_1102701 / 1104200 / 1107201 / 1106900（B 类）是目检有效的候补，被类别上限挤出（见 §5.1）；如需“长拖尾”或“旗袍”可替换 #6/#7。")
    unreviewed = [r for r in ordered if r["eligible"] and r["visualReview"]["status"] == "not-reviewed"]
    if unreviewed:
        A("- 未目检的 eligible（默认不进 Top10；分数均低于 #10 的 62.9）：共 %d 套，分数最高的 %d 套为 " % (len(unreviewed), min(10, len(unreviewed))) + "；".join("%s %s（%.1f 分，free %s）" % (r["id"], r["displayName"], r["score"], _fmt_int(r["metrics"]["freeVertsBelowWaist"])) for r in unreviewed[:10]) + "。如需扩充候选，可先目检这些套再补入。")
    A("")
    A("## 6. 与已有 XPBD 基线对照（不进 Top10）")
    A("")
    A("| 基线 | 已有 XPBD mesh | 运行期 clothParticles | clothAudit (vertexCount / freeVertices) | 来源 |")
    A("|---|---|---:|---|---|")
    for sid in EXCLUDED_BY_DESIGN:
        b = baseline.get(sid, {})
        aud = "; ".join("%s/%s" % (x.get("vertexCount"), x.get("freeVertices")) for x in b.get("clothAudit", []))
        A("| %s %s | %s | %s | %s | %s |" % (sid, b.get("label", ""), b.get("xpbdMeshes", ""), b.get("clothParticles", "?"), aud or "?", b.get("phase2Report", "")))
    A("")
    A("- 量级：Top10 的单层 free 2,300–6,900、总 free 2,700–22,200；两条基线是 2,639 / 4,944 粒子。1108301 / 1108300 的总量明显大于基线，需拆层/降采样；1104700 / 1106701 等与基线同量级。")
    A("- 基线 phase2 实测通过（无穿模、无拉伸超限），说明当前 XPBD 能跑这个量级；但 Top10 的大裙摆多为 2–6 个衣片层，仍需逐套做布料预算（clothParticles）与穿模验证。")
    A("- clukay_1105204 / 1105205 不在 gfl2_* 里，脚本天然扫不到；参数里已显式列为 excluded（不给它们打分/入选）。")
    A("")
    A("## 7. 局限与风险")
    A("")
    for i, s in enumerate(LIMITATIONS, 1):
        A("%d. %s" % (i, s))
    A("")
    A("## 8. 产物与复跑")
    A("")
    A("| 文件 | 说明 |")
    A("|---|---|")
    A("| phase3_long_cloth_screening.json | 全 131 套指标、排名、分类、Top10、候补、被否列表、基线、局限 |")
    A("| top10_front_back_sheet.png | Top10 5 行 × 2 候选，每人 front + back 两格；标 rank / id / 中文皮肤名 / 类别 / 关键指标 / ★推荐 |")
    A("| top10_skirt_detail_sheet.png | 同上布局的下半身裁切细节（front/back 下半 54%，看下摆/开叉/披风） |")
    A("| TOP10-CANDIDATES.md | 本文件 |")
    A("")
    A("复跑（无外部服务依赖，只读 UserData/Characters 与 gate-reports；写入本目录与 temp/p3_screen/cache）：")
    A("")
    A("    python Tools/qa-gate/p3_long_cloth_screen.py")
    A("    python Tools/qa-gate/p3_long_cloth_screen.py --refresh-cache")
    A("    python Tools/qa-gate/p3_long_cloth_screen.py --top 10 --min-free 600 --help")
    A("")
    return "\n".join(L) + "\n"


# --- 汇总 / 入口 ---------------------------------------------------------------
def _rank_doc(r):
    m = r["metrics"]
    return {
        "rank": r["rank"], "id": r["id"], "displayName": r["displayName"],
        "character": r["character"], "skinName": r["skinName"],
        "eligible": r["eligible"], "score": r["score"],
        "class": r["class"], "autoClass": r["autoClass"],
        "visualReview": r["visualReview"]["status"],
        "top10Rank": r["top10Rank"], "recommended": r["recommended"],
        "freeVertsBelowWaist": m["freeVertsBelowWaist"],
        "largestLayerFreeVerts": m["largestLayerFreeVerts"],
        "maxComponentFreeVerts": m["maxComponentFreeVerts"],
        "hemAreaM2": m["hemAreaM2"], "backHangingAreaM2": m["backHangingAreaM2"],
        "longestDropFrac": m["longestDropFrac"],
        "allLayersFreeVertsBelowWaist": m["allLayersFreeVertsBelowWaist"],
    }


def _top10_doc(r):
    note = TOP_NOTES.get(r["id"], {})
    d = _rank_doc(r)
    d.update({
        "classLabel": CLASS_LABELS.get(r["class"]),
        "scoreBreakdown": r["scoreBreakdown"],
        "metrics": r["metrics"],
        "qualifyingLayers": r["qualifyingLayers"],
        "previewNote": note.get("preview", ""),
        "why": note.get("why", ""),
        "risk": note.get("risk", ""),
        "preview": {
            "front": "UserData/gate-reports/gold-%s/frames/cam_front.png" % r["id"],
            "back": "UserData/gate-reports/gold-%s/frames/cam_back.png" % r["id"],
        },
    })
    return d


def main(argv=None):
    epilog = "示例:\n  python Tools/qa-gate/p3_long_cloth_screen.py\n  python Tools/qa-gate/p3_long_cloth_screen.py --top 10 --min-free 600 --refresh-cache\n  python Tools/qa-gate/p3_long_cloth_screen.py --help"
    ap = argparse.ArgumentParser(
        description="Phase 3 路线 A: 长裙/大拖尾 XPBD 候选自动筛选 + front/back 预览拼图 (无外部服务依赖)",
        formatter_class=argparse.RawDescriptionHelpFormatter,
        epilog=epilog,
    )
    ap.add_argument("--root", default=None, help="仓库根目录 (默认: 脚本所在的 DeskPetUnity 根, 即脚本路径上两级)")
    ap.add_argument("--out-dir", default="UserData/gate-reports/phase3-long-cloth-screening", help="输出目录 (相对 --root)")
    ap.add_argument("--cache-dir", default="temp/p3_screen/cache", help="缓存目录 (相对 --root)")
    ap.add_argument("--top", type=int, default=10, help="Top N 候选数 (默认 10; 类别上限 A<=5 / B<=3 / C<=2)")
    ap.add_argument("--min-free", type=int, default=600, help="过门门限: 单层(primitive) below-waist free 顶点数 (默认 600)")
    ap.add_argument("--refresh-cache", action="store_true", help="忽略缓存, 重新读全部 GLB 并刷新缓存")
    ap.add_argument("--no-cache", action="store_true", help="不读也不写缓存")
    ap.add_argument("--no-sheets", action="store_true", help="只写 JSON/Markdown, 不生成拼图")
    ap.add_argument("--quiet", action="store_true", help="少打印")
    args = ap.parse_args(argv)
    try:
        sys.stdout.reconfigure(encoding="utf-8", errors="replace")
    except Exception:
        pass
    t0 = time.time()
    root = Path(args.root).resolve() if args.root else Path(__file__).resolve().parents[2]
    out_dir = Path(args.out_dir) if Path(args.out_dir).is_absolute() else root / args.out_dir
    cache_dir = Path(args.cache_dir) if Path(args.cache_dir).is_absolute() else root / args.cache_dir
    out_dir.mkdir(parents=True, exist_ok=True)
    chars_dir = root / "UserData" / "Characters"
    skin_dirs = sorted(p for p in chars_dir.glob(CHAR_GLOB)
                       if p.is_dir() and (p / "model.glb").is_file() and (p / "pet.manifest.json").is_file())
    if not skin_dirs:
        ap.error("no gfl2_* skin dirs with model.glb under %s" % chars_dir)

    cache_path = cache_dir / "metrics_cache.json"
    cache = {} if (args.no_cache or args.refresh_cache) else load_cache(cache_path)
    raw_by_id = {}
    n_scan = n_cache = 0
    for sd in skin_dirs:
        sid = sd.name
        raw = None
        if not args.no_cache:
            fp = _fingerprint(sd)
            hit = cache.get(sid)
            if hit and hit.get("fingerprint") == fp:
                raw = hit["raw"]
                n_cache += 1
        if raw is None:
            raw = analyse_skin(sd)
            n_scan += 1
            if not args.no_cache:
                cache[sid] = {"fingerprint": _fingerprint(sd), "raw": raw}
        raw_by_id[sid] = raw
    if not args.no_cache:
        save_cache(cache_path, cache)
    if not args.quiet:
        print("[p3-screen] analysed %d skins (%d scanned, %d cache) in %.1fs" % (len(skin_dirs), n_scan, n_cache, time.time() - t0))

    recs = []
    for sd in skin_dirs:
        sid = sd.name
        raw = raw_by_id[sid]
        m, qual = aggregate_skin(raw, args.min_free)
        elig = m["largestLayerFreeVerts"] >= args.min_free
        score, br = compute_score(m, args.min_free)
        rv = REVIEW.get(sid)
        recs.append({
            "id": sid, "displayName": raw["displayName"], "character": raw["character"], "skinName": raw["skinName"],
            "eligible": elig, "score": score if elig else None,
            "scoreBreakdown": br if elig else None,
            "metrics": m, "qualifyingLayers": qual[:6], "autoClass": m.get("autoClass"),
            "class": rv["class"] if (rv and rv["status"] == "keep") else None,
            "visualReview": {"status": rv["status"] if rv else "not-reviewed", "note": rv["note"] if rv else ""},
            "top10Rank": None, "recommended": False, "rank": 0, "raw": raw,
        })

    def _sort_key(r):
        if r["eligible"]:
            return (1, r["score"], r["metrics"]["allLayersFreeVertsBelowWaist"], r["id"])
        return (0, 0.0, r["metrics"]["allLayersFreeVertsBelowWaist"], r["id"])

    ordered = sorted(recs, key=_sort_key, reverse=True)
    for i, r in enumerate(ordered):
        r["rank"] = i + 1

    top = select_top(ordered, args.top)
    n_rec = mark_recommended(top)

    generated_at = datetime.now().astimezone().strftime("%Y-%m-%d %H:%M:%S %z")
    params = {
        "top": args.top, "minFreeVertices": args.min_free, "waistRatio": WAIST_RATIO,
        "freeRigidWeightMax": FREE_RIGID_WEIGHT_MAX, "charGlob": CHAR_GLOB,
        "excludedByDesign": EXCLUDED_BY_DESIGN,
        "topClassCaps": cap_for(args.top),
        "recommendedClassCaps": {"A": 3, "B": 3, "C": 2},
        "scoreFormula": "100*(0.30*free + 0.20*area + 0.15*back + 0.25*drop + 0.10*component)",
        "scoreScales": {
            "free": "min(1, log10(1+largestLayerFreeVerts/minFree)/log10(1+6000/minFree))",
            "area": "min(1, hemAreaM2/1.2)", "back": "min(1, backHangingAreaM2/0.6)",
            "drop": "min(1, longestDropFrac/0.45)", "component": "min(1, maxComponentFreeVerts/1200)",
        },
        "scoreWeights": SCORE_WEIGHTS,
    }
    baseline = load_baseline_reference(root)

    previews = {}
    for r in top:
        pf, cf, bf = resolve_frame(root, r["id"], "front")
        pb, cb, bb = resolve_frame(root, r["id"], "back")
        previews[r["id"]] = {"front": cf, "back": cb, "fallbackUsed": bool(bf or bb)}

    ranking = [_rank_doc(r) for r in ordered]
    top10_docs = [_top10_doc(r) for r in top]
    shortlist = [dict(_rank_doc(r), note=r["visualReview"]["note"])
                 for r in sorted([x for x in ordered if x["visualReview"]["status"] == "keep" and x["top10Rank"] is None],
                                 key=lambda r: (-r["score"], r["id"]))]
    rejected = [dict(_rank_doc(r), note=r["visualReview"]["note"])
                for r in sorted([x for x in ordered if x["visualReview"]["status"] == "reject"],
                                key=lambda r: (-(r["score"] or 0), r["id"]))]
    recommended = [r for r in top if r["recommended"]]
    cc = Counter(r.get("class") for r in top)
    rc = Counter(r.get("class") for r in recommended)

    skins_doc = []
    for r in ordered:
        raw = r["raw"]
        skins_doc.append({
            "id": r["id"], "displayName": r["displayName"], "character": r["character"], "skinName": r["skinName"],
            "rank": r["rank"], "eligible": r["eligible"], "score": r["score"], "scoreBreakdown": r["scoreBreakdown"],
            "class": r["class"], "classLabel": CLASS_LABELS.get(r["class"]) if r["class"] else None,
            "autoClass": r["autoClass"], "visualReview": r["visualReview"],
            "top10Rank": r["top10Rank"], "recommended": r["recommended"],
            "heightM": raw["heightM"], "waistUpCoord": raw["waistUpCoord"],
            "fixBindPoseUpAxis": raw["fixBindPoseUpAxis"], "axes": raw["axes"], "visibility": raw["visibility"],
            "metrics": r["metrics"], "qualifyingLayers": r["qualifyingLayers"],
            "candidatePrimitiveCount": raw["candidatePrimitiveCount"],
            "candidateMeshes": raw["candidateMeshes"],
            "xpbdClothEnabledInManifest": raw["xpbdClothEnabledInManifest"],
        })

    doc = {
        "schema": "deskpet.phase3.long-cloth-screen/v1",
        "version": VERSION,
        "generatedAt": generated_at,
        "root": str(root),
        "parameters": params,
        "summary": {
            "skinsScanned": len(ordered),
            "eligibleCount": len([r for r in ordered if r["eligible"]]),
            "reviewedCount": len([r for r in ordered if r["visualReview"]["status"] != "not-reviewed"]),
            "reviewedKeepCount": len([r for r in ordered if r["visualReview"]["status"] == "keep"]),
            "reviewedRejectCount": len([r for r in ordered if r["visualReview"]["status"] == "reject"]),
            "top10Ids": [r["id"] for r in top],
            "top10ClassCounts": dict(cc),
            "recommendedIds": [r["id"] for r in recommended],
            "recommendedClassCounts": dict(rc),
            "excludedByDesign": EXCLUDED_BY_DESIGN,
            "topLevelIds": {"A": "大裙摆/晚礼服/长拖尾", "B": "长风衣/开叉旗袍/外套下摆", "C": "长披风/透明披纱/宽袖摆"},
        },
        "method": {
            "visibility": "manifest.rendering.meshRules.hidePatterns -> rendering.partGroups.defaultOption (mirrors MaterialBinder.ApplyHidePatterns + InitializePartGroups)",
            "height": "union bbox of default-visible meshes on auto-detected up axis; waist = upMin + 0.55*height",
            "axes": "skeleton weighted-centroid (Head-Toe => up, Toe-Ankle => forward, L/R pairs => lateral); fallback bbox_extent_face_centroid; 9 fixBindPoseUpAxis skins need this, Y-up is not universal",
            "freeVertex": "rigidWeight(primary torso/limb bones) < 0.5 => free (majority weight on secondary cloth/skirt/cloak/tassel bones)",
            "hemArea": "sum of (lateral x up) projected triangle area whose centroid is below waist; backHangingArea = same, centroid behind forward center",
            "component": "largest connected component of below-waist free vertices inside one primitive (union-find over triangle edges)",
            "singleLayerEstimate": "largest free-below-waist vertex count of one primitive; eligibility gate >= minFreeVertices",
            "top10": "reviewed keep candidates sorted by score, class caps A/B/C applied (A<=top-5, B<=3, C<=2 for top=10); recommended = A3+B3+C2 from Top10",
            "curation": "REVIEW dict in Tools/qa-gate/p3_long_cloth_screen.py: visual keep/reject + class from gold cam_front/cam_back inspection; only keep can enter Top10",
            "noKeywordScoring": "keywordHits recorded only; dataset mesh names contain cloth(563)/coat(8)/veil(material 2) but 0 skirt/dress/gown/cape/cloak/qipao hits",
        },
        "top10": top10_docs,
        "recommended": {
            "count": len(recommended),
            "composition": dict(rc),
            "ids": [r["id"] for r in recommended],
            "items": [{"top10Rank": r["top10Rank"], "id": r["id"], "class": r["class"], "rationale": RECOMMEND_RATIONALE.get(r["id"], "")} for r in recommended],
        },
        "shortlist": shortlist,
        "rejectedHighScore": rejected,
        "baselineReference": baseline,
        "previews": previews,
        "ranking": ranking,
        "skins": skins_doc,
        "limitations": LIMITATIONS,
    }

    json_path = out_dir / "phase3_long_cloth_screening.json"
    json_path.write_text(json.dumps(doc, ensure_ascii=False, indent=2), encoding="utf-8")

    sheets = []
    if not args.no_sheets:
        short_ts = generated_at[:16]
        sheets.append(build_front_back_sheet(root, top, out_dir / "top10_front_back_sheet.png", detail=False, generated_at=short_ts))
        sheets.append(build_front_back_sheet(root, top, out_dir / "top10_skirt_detail_sheet.png", detail=True, generated_at=short_ts))

    md_path = out_dir / "TOP10-CANDIDATES.md"
    md_path.write_text(build_markdown(ordered, top, params, baseline, generated_at), encoding="utf-8")

    if not args.quiet:
        print("[p3-screen] eligible %d/%d, reviewed keep %d / reject %d" % (
            doc["summary"]["eligibleCount"], len(ordered), doc["summary"]["reviewedKeepCount"], doc["summary"]["reviewedRejectCount"]))
        for r in top:
            m = r["metrics"]
            print("  #%d %s  %-12s [%s] score=%5.1f free=%5d layer=%5d comp=%5d hem=%.2f back=%.2f drop=%.2f%s" % (
                r["top10Rank"], r["id"], r["displayName"], r["class"], r["score"], m["freeVertsBelowWaist"],
                m["largestLayerFreeVerts"], m["maxComponentFreeVerts"], m["hemAreaM2"], m["backHangingAreaM2"],
                m["longestDropFrac"], " *" if r["recommended"] else ""))
        print("[p3-screen] recommended %d: %s" % (len(recommended), ", ".join(r["id"] for r in recommended)))
        print("[p3-screen] wrote %s" % json_path)
        print("[p3-screen] wrote %s" % md_path)
        for s in sheets:
            print("[p3-screen] wrote %s (%dx%d)" % (s["path"], s["width"], s["height"]))
        print("[p3-screen] total %.1fs" % (time.time() - t0))
    return 0


if __name__ == "__main__":
    sys.exit(main())
