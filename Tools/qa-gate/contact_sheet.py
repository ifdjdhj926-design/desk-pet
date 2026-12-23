#!/usr/bin/env python3
"""把冒烟抓图拼成一张联络表（contact sheet），用棋盘格衬底直观展示 Alpha 透明区域。

用法：
    python Tools/qa-gate/contact_sheet.py --dir UserData/gate-reports --out UserData/gate-reports/phase0-contact-sheet.png
"""

import argparse
import math
from pathlib import Path

from PIL import Image, ImageDraw

CHECKER = 16
BG_LIGHT = (58, 60, 68, 255)
BG_DARK = (40, 42, 48, 255)
LABEL_H = 46


def checkerboard(size, cell=CHECKER) -> Image.Image:
    w, h = size
    board = Image.new("RGBA", size, BG_LIGHT)
    draw = ImageDraw.Draw(board)
    for y in range(0, h, cell):
        for x in range(0, w, cell):
            if ((x // cell) + (y // cell)) % 2 == 0:
                continue
            draw.rectangle([x, y, x + cell - 1, y + cell - 1], fill=BG_DARK)
    return board


def alpha_stats(im: Image.Image) -> dict:
    a = im.getchannel("A")
    w, h = im.size
    px = a.load()
    corners = []
    for cx, cy in ((0, 0), (w - 4, 0), (0, h - 4), (w - 4, h - 4)):
        total = 0
        for y in range(cy, cy + 4):
            for x in range(cx, cx + 4):
                total += px[x, y]
        corners.append(total / 16.0)
    hist = a.histogram()
    total_px = w * h
    return {
        "corner_max": max(corners),
        "clear_ratio": hist[0] / total_px,
        "opaque_ratio": hist[255] / total_px,
    }


def build_grid(img_paths, out_path: Path, cols: int = 3, thumb_w: int = 320):
    imgs = []
    for p in img_paths:
        im = Image.open(p).convert("RGBA")
        stats = alpha_stats(im)
        ratio = thumb_w / im.width
        im = im.resize((thumb_w, int(im.height * ratio)), Image.LANCZOS)
        imgs.append((p.name, im, stats))

    if not imgs:
        raise SystemExit(f"no PNG found in {out_path.parent}")

    cell_w = thumb_w + 16
    cell_h = max(im.height for _, im, _ in imgs) + LABEL_H + 16
    rows = math.ceil(len(imgs) / cols)

    sheet = Image.new("RGBA", (cols * cell_w + 16, rows * cell_h + 16), (24, 26, 32, 255))
    draw = ImageDraw.Draw(sheet)

    for idx, (name, im, stats) in enumerate(imgs):
        x = 16 + (idx % cols) * cell_w
        y = 16 + (idx // cols) * cell_h

        board = checkerboard(im.size)
        board.alpha_composite(im)
        sheet.alpha_composite(board, (x, y))

        draw.text((x, y + im.height + 6), name, fill=(235, 235, 235, 255))
        draw.text(
            (x, y + im.height + 20),
            f"cornerMaxA={stats['corner_max']:.0f}  clear={stats['clear_ratio'] * 100:.1f}%  opaque={stats['opaque_ratio'] * 100:.1f}%",
            fill=(170, 175, 185, 255),
        )

    out_path.parent.mkdir(parents=True, exist_ok=True)
    sheet.convert("RGB").save(out_path)
    print(f"contact sheet -> {out_path}  ({len(imgs)} tiles, {sheet.width}x{sheet.height})")


def main():
    ap = argparse.ArgumentParser()
    ap.add_argument("--dir", default="UserData/gate-reports")
    ap.add_argument("--pattern", default="*.png")
    ap.add_argument("--out", default="UserData/gate-reports/phase0-contact-sheet.png")
    ap.add_argument("--cols", type=int, default=3)
    ap.add_argument("--thumb-width", type=int, default=320)
    args = ap.parse_args()

    d = Path(args.dir)
    paths = sorted(p for p in d.glob(args.pattern) if "contact-sheet" not in p.name)
    build_grid(paths, Path(args.out), cols=args.cols, thumb_w=args.thumb_width)


if __name__ == "__main__":
    main()
