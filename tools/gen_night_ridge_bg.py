# -*- coding: utf-8 -*-
"""
生成「夜色山脊」地图背景图（9×7 黑夜，坡度沿列先增后减，仿原版夜景草坪画风）。

思路：
  · 底图使用原版夜景背景 background2.jpg，保留房屋、亮灯窗户、月亮、栅栏与街道；
  · 将原版 9×5 草坪区域替换为 background1unsodded.jpg 的夜景调色土地（未铺草皮的地面），
    避免旧 5 行草皮与新 7 行山脊草皮重叠；
  · 从原版夜景草坪裁出草皮方块，按 9×7 行高 64 设计像素（51 背景像素）缩放，
    再按 ModMapSlope 的逐列偏移（0→15→30→45→60→45→30→15→0）重新摆放成山脊台阶；
  · 每块草皮带有向下垂的夜色土层截面、草叶锯齿边、月光高光与柔和投影。

用法（仓库根目录）：
    python tools/gen_night_ridge_bg.py
输出：
    Mods/LocalSamples/WeirdSlopeMap/art/images/night_ridge_bg.png
"""
import os
import random
from PIL import Image, ImageDraw, ImageFilter

ROOT = os.path.dirname(os.path.dirname(os.path.abspath(__file__)))
RES = os.path.join(ROOT, 'DotNETPvZ_DX_PC', 'bin', 'Release', 'netcoreapp3.1', 'Content', 'images', '480x800')
BG_PATH = os.path.join(RES, 'background2.jpg')
UNSODDED_PATH = os.path.join(RES, 'background1unsodded.jpg')
OUT_PATH = os.path.join(ROOT, 'Mods', 'LocalSamples', 'WeirdSlopeMap', 'art', 'images', 'night_ridge_bg.png')

# 与 WeirdSlopeMapMod.NightColumnOffsets 保持完全一致（单位：设计像素，正数向下）
COLUMNS, ROWS = 9, 7
NIGHT_COLUMN_OFFSETS = [0, 15, 30, 45, 60, 45, 30, 15, 0]
# 与 ModMapRegistry 7 行以上自适应行高一致：
# (BOARD_HEIGHT / S - LAWN_YMIN - 10 - maxDownSlope) / 7 = (600 - 80 - 10 - 60) / 7 = 64
ROW_HEIGHT_DESIGN = 64

# 原版草坪在 background1/2.jpg 中的像素位置与尺寸（屏幕像素 = 设计像素 * 0.8）
X0, Y0, CW, CH = 207, 64, 64, 80
SCALE = 0.8
CH7 = int(ROW_HEIGHT_DESIGN * SCALE)  # 44
WALL_H = 20  # 夜色土层截面高度（像素）


def night_tint(src, r_mul=0.38, g_mul=0.40, b_mul=0.62, b_add=8, r_add=4):
    """把白天泥土调成夜景冷紫褐色，贴合 background2.jpg 的月夜光照。"""
    out = Image.new('RGB', src.size)
    sp = src.load()
    dp = out.load()
    w, h = src.size
    for y in range(h):
        for x in range(w):
            r, g, b = sp[x, y]
            dp[x, y] = (
                min(255, int(r * r_mul + r_add)),
                min(255, int(g * g_mul + 2)),
                min(255, int(b * b_mul + b_add)),
            )
    return out


def build_night_ground(unsodded):
    """取原版未铺草皮的泥土/石砖，夜景调色后作为山脊草皮下的地面。"""
    return night_tint(unsodded, 0.34, 0.36, 0.60, 12, 5)


def build_wall_texture(night_ground):
    """夜色土层立面：顶部压暗（草皮阴影），向下渐亮并带冷紫月光。"""
    src = night_ground.crop((352, 168, 352 + 160, 168 + 96))
    tex = src.resize((CW, WALL_H * 2), Image.LANCZOS).crop((0, 0, CW, WALL_H))
    wall = Image.new('RGBA', (CW, WALL_H))
    for y in range(WALL_H):
        t = y / float(WALL_H - 1)
        shade = 0.48 + 0.44 * t
        row = tex.crop((0, y, CW, y + 1)).convert('RGB')
        row = Image.eval(row, lambda v, s=shade: min(255, int(v * s)))
        wall.paste(row.convert('RGBA'), (0, y))
    shadow = Image.new('RGBA', (CW, 3), (0, 0, 0, 0))
    sd = ImageDraw.Draw(shadow)
    sd.rectangle([0, 0, CW, 1], fill=(9, 6, 24, 175))
    sd.rectangle([0, 2, CW, 2], fill=(9, 6, 24, 90))
    wall.alpha_composite(shadow, (0, 0))
    return wall


def build_tile_mask():
    """略微圆角的草皮块（圆角 2px）。"""
    mask = Image.new('L', (CW, CH7), 255)
    md = ImageDraw.Draw(mask)
    for i in range(2):
        for j in range(2):
            a = 2 - max(i, j)
            md.point((i, j), fill=max(0, 255 - a * 90))
            md.point((CW - 1 - i, j), fill=max(0, 255 - a * 90))
            md.point((i, CH7 - 1 - j), fill=max(0, 255 - a * 90))
            md.point((CW - 1 - i, CH7 - 1 - j), fill=max(0, 255 - a * 90))
    return mask


def build_fringe(tile, rng):
    """夜色草叶垂边：从草皮块底边取 5px，按随机锯齿覆盖到土层立面上沿。"""
    fringe = Image.new('RGBA', (CW, 7), (0, 0, 0, 0))
    src = tile.crop((0, CH7 - 5, CW, CH7)).convert('RGBA')
    for x in range(CW):
        depth = rng.choice([2, 3, 3, 4, 4, 5])
        piece = src.crop((x, 0, x + 1, 5)).resize((1, depth))
        piece = Image.eval(piece.convert('RGB'), lambda v: int(v * 0.70)).convert('RGBA')
        fringe.paste(piece, (x, 0))
    return fringe


def render(out_path):
    bg = Image.open(BG_PATH).convert('RGB')
    unsodded = Image.open(UNSODDED_PATH).convert('RGB')
    W, H = bg.size  # 1121 x 480
    night_ground = build_night_ground(unsodded)

    # 1) 用夜景调色的未铺草皮地面覆掉原版 5 行草坪，保留房屋、夜空、月亮与街道
    canvas = bg.copy().convert('RGBA')
    ground_patch = night_ground.crop((X0 - 14, Y0 - 20, X0 + COLUMNS * CW + 14, Y0 + 5 * CH + 10))
    canvas.paste(ground_patch, (X0 - 14, Y0 - 20))
    wall_tex = build_wall_texture(night_ground)
    tile_mask = build_tile_mask()
    rng = random.Random(20261225)

    cells = []
    for r in range(ROWS):
        for c in range(COLUMNS):
            # 与引擎 (int)(designY * 0.8) 截断取整一致
            y = Y0 + int(r * ROW_HEIGHT_DESIGN * SCALE) + int(NIGHT_COLUMN_OFFSETS[c] * SCALE)
            x = X0 + c * CW
            cells.append((r, c, x, y))

    # 2) 柔和投影：压在每个草皮台阶的下方与右侧
    shadow = Image.new('RGBA', (W * 2, H * 2), (0, 0, 0, 0))
    sd = ImageDraw.Draw(shadow)
    for (r, c, x, y) in cells:
        sd.rectangle([x * 2, (y + CH7 - 3) * 2, (x + CW + 4) * 2, (y + CH7 + 10) * 2], fill=(8, 4, 22, 135))
    shadow = shadow.filter(ImageFilter.GaussianBlur(6)).resize((W, H), Image.LANCZOS)
    canvas = Image.alpha_composite(canvas, shadow)

    # 3) 逐行由上到下绘制山脊草皮台阶（下层覆盖上层，形成叠瓦式梯田）
    for (r, c, x, y) in cells:
        # 3a. 夜色土层立面（位于草皮块下方）
        wall = wall_tex.copy()
        mask = Image.new('L', (CW, WALL_H), 255)
        wm = ImageDraw.Draw(mask)
        wm.polygon([(0, 0), (CW, 0), (CW - 3, WALL_H - 1), (3, WALL_H - 1)], fill=255)
        canvas.paste(wall, (x, y + CH7 - 1), mask)

        # 3b. 原版夜景草皮块（源行错开取值，避免 7 行完全重复）
        src_r = (r * 2 + c) % 5
        src_c = c
        tile = bg.crop((X0 + src_c * CW, Y0 + src_r * CH,
                        X0 + (src_c + 1) * CW, Y0 + (src_r + 1) * CH))
        tile = tile.resize((CW, CH7), Image.LANCZOS).convert('RGBA')
        canvas.paste(tile, (x, y), tile_mask)

        # 3c. 草叶垂边（盖住草皮块与土层的接缝）
        fringe = build_fringe(tile, rng)
        canvas.alpha_composite(fringe, (x, y + CH7 - 2))

        # 3d. 顶边月光冷高光与侧边压暗，增加草皮块厚度感
        d = ImageDraw.Draw(canvas, 'RGBA')
        d.line([(x + 2, y), (x + CW - 3, y)], fill=(120, 182, 196, 46))
        d.line([(x, y + 1), (x, y + CH7 - 2)], fill=(4, 10, 26, 85))
        d.line([(x + CW - 1, y + 1), (x + CW - 1, y + CH7 - 2)], fill=(4, 10, 26, 100))
        d.line([(x + 1, y + CH7 - 1), (x + CW - 2, y + CH7 - 1)], fill=(4, 8, 20, 125))

    out = canvas.convert('RGB')
    os.makedirs(os.path.dirname(out_path), exist_ok=True)
    out.save(out_path)
    print('saved', out_path, out.size)


if __name__ == '__main__':
    render(OUT_PATH)
