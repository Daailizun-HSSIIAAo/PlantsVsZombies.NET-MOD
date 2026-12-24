# -*- coding: utf-8 -*-
"""
生成「奇怪坡地」地图背景图（仿原版白天草坪画风）。

思路：
  · 底图使用原版未铺草皮背景 background1unsodded.jpg（同一场景、同一构图）；
  · 从原版白天草坪 background1.jpg 按 9x5 格（每格 64x80 像素）裁出草皮方块，
    按 ModMapSlope 的每格垂直偏移重新摆放成错落的草皮台阶（sod 块）；
  · 每块草皮带有向下垂的土层截面（取自原版泥土）、草叶锯齿边与柔和投影，
    贴合原版「卷草皮铺草坪」的美术语言。

用法（仓库根目录）：
    python tools/gen_weird_slope_bg.py
输出：
    Mods/LocalSamples/WeirdSlopeMap/art/images/weird_slope_bg.png
"""
import os
import random
from PIL import Image, ImageDraw, ImageFilter

ROOT = os.path.dirname(os.path.dirname(os.path.abspath(__file__)))
RES = os.path.join(ROOT, 'DotNETPvZ_DX_PC', 'bin', 'Release', 'netcoreapp3.1', 'Content', 'images', '480x800')
BG_PATH = os.path.join(RES, 'background1.jpg')
UNSODDED_PATH = os.path.join(RES, 'background1unsodded.jpg')
OUT_PATH = os.path.join(ROOT, 'Mods', 'LocalSamples', 'WeirdSlopeMap', 'art', 'images', 'weird_slope_bg.png')

# 与 WeirdSlopeMapMod.SlopeOffsets 保持完全一致（单位：设计像素，正数向下）
COLUMNS, ROWS = 9, 5
SLOPE_OFFSETS = [
    [-28, -6, 16, -4, -30, -8, 14, -2, -24],
    [-2, 20, 40, 18, -4, 18, 40, 22, 0],
    [26, 46, 64, 44, 22, 46, 66, 48, 28],
    [8, 28, 46, 26, 2, 28, 48, 28, 10],
    [-14, 4, 12, 2, -22, 4, 12, 4, -12],
]

# 原版白天草坪 9x5 格在 background1.jpg 中的像素位置与尺寸（屏幕像素 = 设计像素 * 0.8）
X0, Y0, CW, CH = 207, 64, 64, 80
SCALE = 0.8
WALL_H = 26  # 草皮台阶的土层截面高度（像素）


def build_wall_texture(unsodded):
    """取原版泥土做台阶立面：顶部压暗（草皮阴影），向下渐亮，并带少量小石子。"""
    src = unsodded.crop((352, 168, 352 + 160, 168 + 96))
    tex = src.resize((CW, WALL_H * 2), Image.LANCZOS).crop((0, 0, CW, WALL_H))
    wall = Image.new('RGBA', (CW, WALL_H))
    for y in range(WALL_H):
        t = y / float(WALL_H - 1)
        # 顶部 ~45% 亮度，底部 ~78% 亮度
        shade = 0.42 + 0.38 * t
        row = tex.crop((0, y, CW, y + 1)).convert('RGB')
        row = Image.eval(row, lambda v, s=shade: min(255, int(v * s)))
        wall.paste(row.convert('RGBA'), (0, y))
    # 顶部 2px 深色土壤阴影
    shadow = Image.new('RGBA', (CW, 3), (0, 0, 0, 0))
    sd = ImageDraw.Draw(shadow)
    sd.rectangle([0, 0, CW, 1], fill=(22, 12, 4, 150))
    sd.rectangle([0, 2, CW, 2], fill=(22, 12, 4, 70))
    wall.alpha_composite(shadow, (0, 0))
    return wall


def build_tile_mask():
    """略微圆角的草皮块（圆角 2px），让台阶边缘不那么生硬。"""
    mask = Image.new('L', (CW, CH), 255)
    md = ImageDraw.Draw(mask)
    for i in range(2):
        for j in range(2):
            a = 2 - max(i, j)
            md.point((i, j), fill=max(0, 255 - a * 90))
            md.point((CW - 1 - i, j), fill=max(0, 255 - a * 90))
            md.point((i, CH - 1 - j), fill=max(0, 255 - a * 90))
            md.point((CW - 1 - i, CH - 1 - j), fill=max(0, 255 - a * 90))
    return mask


def build_fringe(tile, rng):
    """草叶垂边：从草皮块底边取 5px，按随机锯齿覆盖到土层立面上沿。"""
    fringe = Image.new('RGBA', (CW, 8), (0, 0, 0, 0))
    src = tile.crop((0, CH - 6, CW, CH)).convert('RGBA')
    for x in range(CW):
        depth = rng.choice([2, 3, 3, 4, 5, 6])
        piece = src.crop((x, 0, x + 1, 6)).resize((1, depth))
        piece = Image.eval(piece.convert('RGB'), lambda v: int(v * 0.78)).convert('RGBA')
        fringe.paste(piece, (x, 0))
    return fringe


def render(out_path):
    bg = Image.open(BG_PATH).convert('RGB')
    unsodded = Image.open(UNSODDED_PATH).convert('RGB')
    # 原版 background1.jpg 为 1121x480；unsodded 为 1122x480，统一裁到 1121 宽以匹配原版背景展示矩形。
    W, H = bg.size
    canvas = unsodded.crop((0, 0, W, H)).convert('RGBA')
    wall_tex = build_wall_texture(unsodded)
    tile_mask = build_tile_mask()
    rng = random.Random(20261224)

    cells = []
    for r in range(ROWS):
        for c in range(COLUMNS):
            # 引擎按 (int)(designY * 0.8) 截断取整，这里用同样的向零取整保持逐像素一致
            y = Y0 + r * CH + int(SLOPE_OFFSETS[r][c] * SCALE)
            x = X0 + c * CW
            cells.append((r, c, x, y))

    # 1) 柔和投影：压在每个块的下方与右侧，投到泥土/下层草皮上
    shadow = Image.new('RGBA', (W * 2, H * 2), (0, 0, 0, 0))
    sd = ImageDraw.Draw(shadow)
    for (r, c, x, y) in cells:
        sd.rectangle([x * 2, (y + CH - 4) * 2, (x + CW + 4) * 2, (y + CH + 12) * 2], fill=(22, 12, 4, 120))
    shadow = shadow.filter(ImageFilter.GaussianBlur(7)).resize((W, H), Image.LANCZOS)
    canvas = Image.alpha_composite(canvas, shadow)

    # 2) 逐行由上到下绘制草皮台阶（下层覆盖上层，形成叠瓦式梯田）
    for (r, c, x, y) in cells:
        # 2a. 土层立面（位于草皮块下方）
        wall = wall_tex.copy()
        mask = Image.new('L', (CW, WALL_H), 255)
        wm = ImageDraw.Draw(mask)
        wm.polygon([(0, 0), (CW, 0), (CW - 3, WALL_H - 1), (3, WALL_H - 1)], fill=255)
        canvas.paste(wall, (x, y + CH - 1), mask)

        # 2b. 原版草皮块
        tile = bg.crop((X0 + c * CW, Y0 + r * CH, X0 + (c + 1) * CW, Y0 + (r + 1) * CH)).convert('RGBA')
        canvas.paste(tile, (x, y), tile_mask)

        # 2c. 草叶垂边（盖住草皮块与土层的接缝）
        fringe = build_fringe(tile, rng)
        canvas.alpha_composite(fringe, (x, y + CH - 2))

        # 2d. 顶边受光与侧边压暗，增加草皮块厚度感
        d = ImageDraw.Draw(canvas, 'RGBA')
        d.line([(x + 2, y), (x + CW - 3, y)], fill=(214, 255, 156, 90))
        d.line([(x, y + 1), (x, y + CH - 2)], fill=(0, 28, 0, 90))
        d.line([(x + CW - 1, y + 1), (x + CW - 1, y + CH - 2)], fill=(0, 28, 0, 110))
        d.line([(x + 1, y + CH - 1), (x + CW - 2, y + CH - 1)], fill=(0, 20, 0, 130))

    out = canvas.convert('RGB')
    os.makedirs(os.path.dirname(out_path), exist_ok=True)
    out.save(out_path)
    print('saved', out_path, out.size)


if __name__ == '__main__':
    render(OUT_PATH)
