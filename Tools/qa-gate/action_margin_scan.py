#!/usr/bin/env python3
# -*- coding: utf-8 -*-
"""P1 actionMargins auto scan：按 720x1024 基础机位（margin=1.25）对全部动作抽帧，
量测 alpha>=8 的四边留白；越界（<24px）的动作按两档给出 actionMargins 建议：
  - 横向越界（仅 left/right 不足，top/bottom 正常）→ 1.45
  - 极限大位移（top/bottom 或左右多边同时越界）→ 1.85
结果写入 UserData/gate-reports/action-margin-scan/<character>.json，并可由
`clukay_skins.py` 打包读取（Tools/asset-compiler/action_margins.json）。
"""
import argparse, io, json, sys, time
from pathlib import Path
from PIL import Image
import numpy as np

# P2-B 云端裁断（2026-12-15）：自动试探阶梯三档 1.45 → 1.85 → 2.15（硬上限 2.2）。
# gfl2_gold_batch.py 按此阶梯对仍越界的 clip 逐级放大；>2.15 仍越界（垂直根位移类）→ 回退 1.85 并记日志。
MARGIN_LADDER = (1.45, 1.85, 2.15)
MARGIN_HARD_CAP = 2.2

ROOT = Path(__file__).resolve().parents[2]
sys.path.insert(0, str(Path(__file__).resolve().parent))
import gold_skin_audit as ga


def next_margin_tier(current):
    """给定当前已应用的 margin，返回阶梯下一档；已到 2.15 仍越界 → None（交调用方回退 1.85 并记日志）。"""
    for v in MARGIN_LADDER:
        if v > float(current) + 1e-6:
            return v
    return None


def margin_of(data, thr=8):
    im = Image.open(io.BytesIO(data)).convert('RGBA')
    a = np.asarray(im)[..., 3]
    ys, xs = np.where(a >= thr)
    if len(xs) == 0:
        return None
    H, W = a.shape
    return {'left': int(xs.min()), 'right': int(W - 1 - xs.max()), 'top': int(ys.min()), 'bottom': int(H - 1 - ys.max())}


def main():
    ap = argparse.ArgumentParser(description='P1 actionMargins two-tier auto scan')
    ap.add_argument('--character', required=True)
    ap.add_argument('--exe', default=str(ROOT / 'Builds' / 'DeskPet.exe'))
    ap.add_argument('--userdata', default=str(ROOT / 'UserData'))
    ap.add_argument('--out-dir', default=str(ROOT / 'UserData' / 'gate-reports' / 'action-margin-scan'))
    ap.add_argument('--times', default='0.3,0.9,1.5,2.1,3.0')
    ap.add_argument('--width', type=int, default=720)
    ap.add_argument('--height', type=int, default=1024)
    ap.add_argument('--settle-steps', type=int, default=18)
    ap.add_argument('--threshold', type=int, default=24)
    ap.add_argument('--clips', default='', help='逗号分隔，仅扫这些 clip（默认 manifest 全部）')
    ap.add_argument('--m-horizontal', type=float, default=1.45)
    ap.add_argument('--m-extreme', type=float, default=1.85)
    ap.add_argument('--out-file', default='', help='可选：覆盖输出 JSON 路径（避免 --clips 子集扫覆盖全量 JSON）')
    ap.add_argument('--no-write', action='store_true', help='仅打印结果，不落盘覆盖 JSON')
    args = ap.parse_args()

    userdata = Path(args.userdata); char_dir = userdata / 'Characters' / args.character
    manifest = json.loads((char_dir / 'pet.manifest.json').read_text('utf-8'))
    clips = [a['clip'] for a in manifest.get('animation', {}).get('actions', [])]
    if args.clips:
        clips = [c.strip() for c in args.clips.split(',') if c.strip()]
    times = [float(x) for x in args.times.split(',') if x.strip()]
    out_dir = Path(args.out_dir); out_dir.mkdir(parents=True, exist_ok=True)
    out_p = Path(args.out_file) if args.out_file else (out_dir / f'{args.character}.json')
    out_p.parent.mkdir(parents=True, exist_ok=True)

    port = ga.free_port(); url = f'http://127.0.0.1:{port}'
    proc = ga.launch_exe(Path(args.exe), port, userdata)
    rows = []
    try:
        if not ga.wait_ready(url, proc=proc): raise RuntimeError('not ready')
        r = ga.http_post_json(f'{url}/character/load', {'id': args.character, 'forceReload': True}, timeout=65.0)
        if not r.get('ok'): raise RuntimeError(str(r))
        time.sleep(1.5)
        ga.http_post_json(f'{url}/camera/set', {'preset': 'front', 'yawDeg': 0.0, 'pitchDeg': 0.0, 'distance': -1.0})
        time.sleep(0.25)
        for clip in clips:
            ga.http_post_json(f'{url}/anim/play', {'clip': clip, 'loop': True})
            time.sleep(0.2)
            for t in times:
                ga.http_post_json(f'{url}/physics/control', {'frozen': True, 'steps': 0, 'dt': 1.0/60.0})
                ga.http_post_json(f'{url}/anim/seek', {'timeSec': t})
                ga.http_post_json(f'{url}/physics/control', {'frozen': True, 'steps': args.settle_steps, 'dt': 1.0/60.0})
                time.sleep(0.12)
                data = ga.http_get(url + f'/capture.png?width={args.width}&height={args.height}')
                m = margin_of(data)
                if m is None: continue
                m.update(clip=clip, t=t); rows.append(m)
            ga.http_post_json(f'{url}/physics/control', {'frozen': False, 'steps': 0, 'dt': 1.0/60.0})
    finally:
        if proc.poll() is None:
            proc.terminate()
            try: proc.wait(timeout=5)
            except Exception: proc.kill()

    # aggregate
    by = {}
    for r in rows: by.setdefault(r['clip'], []).append(r)
    rec = {}; detail = {}; clean = []
    th = args.threshold
    for clip in clips:
        rs = by.get(clip, [])
        if not rs: continue
        worst = {'left': min(x['left'] for x in rs), 'right': min(x['right'] for x in rs),
                 'top': min(x['top'] for x in rs), 'bottom': min(x['bottom'] for x in rs)}
        clipped = min(worst.values()) < th
        detail[clip] = {'worst': worst, 'samples': len(rs)}
        if not clipped:
            clean.append(clip); continue
        horizontal_only = worst['left'] < th or worst['right'] < th
        vertical = worst['top'] < th or worst['bottom'] < th
        m = args.m_extreme if vertical else args.m_horizontal
        rec[clip] = m
    # 当使用 --clips 子集重扫且写入默认全量路径时，合并保留未重扫 clip 的旧记录，防止局部复测冲掉全量 actionMargins
    merged_margins = dict(rec)
    merged_worst = dict(detail)
    merged_clean = list(clean)
    if args.clips and not args.out_file and out_p.exists():
        try:
            prev = json.loads(out_p.read_text('utf-8-sig'))
            scanned_set = set(clips)
            prev_margins = {k: v for k, v in (prev.get('margins') or {}).items() if k not in scanned_set}
            prev_margins.update(rec)
            merged_margins = prev_margins
            prev_worst = {k: v for k, v in (prev.get('worst') or {}).items() if k not in scanned_set}
            prev_worst.update(detail)
            merged_worst = prev_worst
            prev_clean = [c for c in (prev.get('clean') or []) if c not in scanned_set]
            merged_clean = prev_clean + [c for c in clean if c not in prev_clean]
        except Exception:
            pass
    payload = {'schemaVersion': '1.0', 'characterId': args.character, 'times': times,
               'threshold': th, 'margins': merged_margins, 'lastClipped': sorted(rec.keys()),
               'clean': merged_clean, 'worst': merged_worst,
               'suggested': 'horizontal=' + str(args.m_horizontal) + ', extreme=' + str(args.m_extreme)}
    if not args.no_write:
        out_p.write_text(json.dumps(payload, ensure_ascii=False, indent=1), 'utf-8')
    print(f'[action-margin-scan] {args.character}: clips={len(clips)} rows={len(rows)} clipped={len(rec)} clean={len(clean)} -> {out_p}')
    for k, v in rec.items(): print(f'   {k:16s} -> {v}  worst={detail[k]["worst"]}')
    return 0


if __name__ == '__main__':
    raise SystemExit(main())