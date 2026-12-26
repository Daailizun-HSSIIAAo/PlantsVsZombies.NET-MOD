# -*- coding: utf-8 -*-
"""
生成「夜色山脊」地图背景图（9×7 黑夜，坡度沿列先增后减，仿原版夜景连续草坪）。

设计要点（与引擎落点一致）：
  · 引擎把植物、僵尸、小推车锚定在 GridToPixelY = (行 * 行高 + LAWN_YMIN + 列偏移) 设计像素，
    植物影子固定在锚点下方 +51 设计像素；原版草坪是一整片连续草地，只有淡格纹，
    因此这里把 7 行草皮连成一条连续坡地；
  · 坡度按列左边界偏移线性插值（ModMapSlopeRuntime.GetContinuousOffset），
    所以每列的草皮带须按「左端 off[c] → 右端 off[c+1]」做垂直错切（shear），
    使草皮上下沿构成连续折线；若画成每列水平台阶，僵尸/小推车沿连续坡面移动时
    会在每列内逐渐沉入草皮、到列边界再弹出，看起来像上下飘动；
  · 行高 64 设计像素 = 51 背景像素（SCALE=0.8），逐行采样原版夜景草皮并缩放到 51px，
    影子落在 +41 背景像素处，仍在草皮上。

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
CH7 = int(ROW_HEIGHT_DESIGN * SCALE)  # 51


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
    """取原版未铺草皮的泥土/石砖，夜景调色后作为坡地四周的地面。"""
    return night_tint(unsodded, 0.34, 0.36, 0.60, 12, 5)


def col_top_y(c, at_right=False):
    """第 c 列左/右边界的草皮顶 Y（背景像素）：与 GetContinuousOffset 一致。"""
    off = NIGHT_COLUMN_OFFSETS[min(c + (1 if at_right else 0), COLUMNS - 1)]
    return Y0 + off * SCALE


def render(out_path):
    bg = Image.open(BG_PATH).convert('RGB')
    unsodded = Image.open(UNSODDED_PATH).convert('RGB')
    W, H = bg.size  # 1121 x 480
    night_ground = build_night_ground(unsodded)

    # 1) 用夜景调色的未铺草皮地面覆掉原版 5 行草坪，保留房屋、夜空、月亮与街道
    canvas = bg.copy().convert('RGBA')
    ground_patch = night_ground.crop((X0 - 14, Y0 - 20, X0 + COLUMNS * CW + 14, Y0 + 5 * CH + 10))
    canvas.paste(ground_patch, (X0 - 14, Y0 - 20))

    # 2) 为每列准备一条 7 行连续的夜景草皮带：每格采样原版夜景草皮缩放到 51px，
    #    行与行之间无缝衔接（无土墙、无硬边框，和原版连续草坪一致）。
    strips = []
    for c in range(COLUMNS):
        strip = Image.new('RGB', (CW, ROWS * CH7))
        for r in range(ROWS):
            src_r = (r * 2 + c) % 5
            # 裁掉原版每行自带的亮边/接缝，只取草皮内部纹理，保证 7 行连成一片
            tile = bg.crop((X0 + c * CW, Y0 + src_r * CH + 8,
                            X0 + (c + 1) * CW, Y0 + (src_r + 1) * CH - 6))
            tile = tile.resize((CW, CH7), Image.LANCZOS)
            # 原版式淡格纹：按 (行+列) 奇偶轻微明暗交替，不使用硬边框
            shade = 0.94 if (r + c) % 2 == 0 else 1.03
            tile = Image.eval(tile, lambda v, s=shade: min(255, int(v * s)))
            strip.paste(tile, (0, r * CH7))
        strips.append(strip)

    # 3) 柔和投影：沿整片坡地底沿，让草皮有起伏厚度但不割裂格子
    shadow = Image.new('RGBA', (W * 2, H * 2), (0, 0, 0, 0))
    sd = ImageDraw.Draw(shadow)
    for c in range(COLUMNS):
        x = X0 + c * CW
        yl = col_top_y(c)
        yr = col_top_y(c, True)
        sd.polygon([(x * 2, (yl + ROWS * CH7 - 2) * 2),
                    ((x + CW) * 2, (yr + ROWS * CH7 - 2) * 2),
                    ((x + CW + 2) * 2, (yr + ROWS * CH7 + 7) * 2),
                    ((x - 2) * 2, (yl + ROWS * CH7 + 7) * 2)], fill=(6, 4, 18, 120))
    shadow = shadow.filter(ImageFilter.GaussianBlur(5)).resize((W, H), Image.LANCZOS)
    canvas = Image.alpha_composite(canvas, shadow)

    # 4) 逐列铺连续坡地草皮带：按左端 off[c] → 右端 off[c+1] 做垂直错切，
    #    与引擎 GetContinuousOffset 的列左边界线性插值完全一致，
    #    僵尸/小推车沿坡移动时始终贴地，不会再沉入草皮或上下弹出。
    for c in range(COLUMNS):
        strip = strips[c]
        off_l = col_top_y(c) - Y0
        off_r = col_top_y(c, True) - Y0
        slope = (off_r - off_l) / float(CW)
        dest_h = ROWS * CH7 + int(max(off_l, off_r)) + 2
        affine = (1, 0, 0, -slope, 1, -off_l)
        sheared = strip.transform((CW, dest_h), Image.AFFINE, affine, resample=Image.BILINEAR)
        mask = Image.new('L', strip.size, 255).transform((CW, dest_h), Image.AFFINE, affine, resample=Image.NEAREST)
        canvas.paste(sheared, (X0 + c * CW, Y0), mask)

    # 5) 极淡的坡地落影线：只在列分界给 1px 软压暗，保留原版连续草坪观感
    d = ImageDraw.Draw(canvas, 'RGBA')
    for c in range(1, COLUMNS):
        x = X0 + c * CW
        y = col_top_y(c)
        d.line([(x - 1, y + 2), (x - 1, y + ROWS * CH7 - 2)], fill=(3, 12, 10, 42))
    # 草皮上沿与下沿随坡度连续延伸的柔和实线阴影（不画点状描边）
    for c in range(COLUMNS):
        x = X0 + c * CW
        yl = col_top_y(c)
        yr = col_top_y(c, True)
        d.line([(x + 1, yl), (x + CW - 2, yr)], fill=(42, 78, 70, 70))
        d.line([(x + 1, yl + ROWS * CH7 - 1), (x + CW - 2, yr + ROWS * CH7 - 1)],
               fill=(9, 20, 16, 80))

    out = canvas.convert('RGB')
    os.makedirs(os.path.dirname(out_path), exist_ok=True)
    out.save(out_path)
    print('saved', out_path, out.size)


if __name__ == '__main__':
    render(OUT_PATH)
