using System;
using Microsoft.Xna.Framework;
using Sexy;

namespace Lawn.Modding
{
	public sealed partial class ModSeedPacketCanvas
	{
		/// <summary>在卡片相对坐标绘制抗锯齿圆角实心矩形；radius 为逻辑圆角半径，自动夹到宽高的一半。</summary>
		public void FillRoundedRect(float x, float y, float w, float h, float radius, Color theColor)
		{
			this.FillRoundedShape(x, y, w, h, radius, theColor, theColor, false);
		}

		/// <summary>在卡片相对坐标绘制抗锯齿圆角纵向渐变背景（top → bottom 按行线性插值）。</summary>
		public void FillRoundedGradient(float x, float y, float w, float h, float radius, Color top, Color bottom)
		{
			this.FillRoundedShape(x, y, w, h, radius, top, bottom, true);
		}

		/// <summary>在卡片相对坐标绘制抗锯齿圆角内描边；圆角半径与 FillRoundedRect/FillRoundedGradient 一致。</summary>
		public void DrawRoundedRect(float x, float y, float w, float h, float radius, Color theColor, int theThickness = 1)
		{
			if (this.mGraphics == null || theColor.A == 0 || !IsFiniteShape(x, y, w, h, radius)) return;
			int originX = this.FloatPixelX(x), originY = this.FloatPixelY(y);
			int shapeW = Math.Max(1, Math.Abs(this.FloatPixelX(x + w) - originX));
			int shapeH = Math.Max(1, Math.Abs(this.FloatPixelY(y + h) - originY));
			int x0 = Math.Max(originX, this.PixelX(0)), y0 = Math.Max(originY, this.PixelY(0));
			int x1 = Math.Min(originX + shapeW, this.PixelX(this.mWidth)), y1 = Math.Min(originY + shapeH, this.PixelY(this.mHeight));
			if (x1 <= x0 || y1 <= y0) return;
			float radiusPx = Math.Max(0f, Math.Min(radius * Math.Min(Math.Abs(this.mScaleX), Math.Abs(this.mScaleY)), Math.Min(shapeW, shapeH) * 0.5f));
			float thicknessPx = Math.Max(1f, theThickness * (Math.Abs(this.mScaleX) + Math.Abs(this.mScaleY)) * 0.5f);
			int rr = Tinted(theColor.R, this.mTint), rg = Tinted(theColor.G, this.mTint), rb = Tinted(theColor.B, this.mTint);
			WithCanvasColor(delegate(Graphics g)
			{
				for (int py = y0; py < y1; py++)
				{
					float ly = py - originY + 0.5f;
					for (int px = x0; px < x1; px++)
					{
						float lx = px - originX + 0.5f;
						float distance = RoundedDistance(lx, ly, shapeW, shapeH, radiusPx);
						float outer = Clamp01(0.5f - distance);
						float inner = Clamp01(0.5f - (distance + thicknessPx));
						int alpha = (int)Math.Round(theColor.A * (outer - inner));
						if (alpha <= 0) continue;
						g.SetColor(new Color((byte)rr, (byte)rg, (byte)rb, (byte)Math.Min(255, alpha)));
						g.FillRect(px, py, 1, 1);
					}
				}
			});
		}

		/// <summary>
		/// 一步绘制仿原版卡面的带框圆角渐变背景：
		/// 1) 先铺满抗锯齿圆角渐变；2) 在指定内缩处画深色外框（描边向内侧生长，外沿保留底色）；
		/// 3) 在外框内侧再留出 gap 间隙，画一圈更细的圆角内高光框（不与外框粘连）。
		/// </summary>
		/// <param name="x">卡片相对左上角 X。</param>
		/// <param name="y">卡片相对左上角 Y。</param>
		/// <param name="w">卡片逻辑宽度。</param>
		/// <param name="h">卡片逻辑高度。</param>
		/// <param name="radius">最外层渐变的逻辑圆角半径。</param>
		/// <param name="top">渐变顶部颜色。</param>
		/// <param name="bottom">渐变底部颜色。</param>
		/// <param name="frameColor">外框颜色；一般用深色描边。</param>
		/// <param name="frameInset">外框路径从外沿向内缩进的距离（逻辑像素），大于 0 时外框不压住最外沿底色。</param>
		/// <param name="frameThickness">外框线宽（逻辑像素）。</param>
		/// <param name="innerHighlight">内圈高光颜色；传 null 则不绘制内圈。</param>
		/// <param name="innerHighlightThickness">内圈高光线宽（逻辑像素）。</param>
		/// <param name="innerHighlightGap">内圈外沿距外框内沿的间隙（逻辑像素）；默认 0，白色内框紧贴深色外框内侧。</param>
		public void FillFramedRoundedGradient(
			float x, float y, float w, float h, float radius,
			Color top, Color bottom,
			Color frameColor, float frameInset = 1.25f, int frameThickness = 2,
			Color? innerHighlight = null, int innerHighlightThickness = 1, float innerHighlightGap = 0f)
		{
			if (!IsFiniteShape(x, y, w, h, radius) || float.IsNaN(frameInset) || float.IsInfinity(frameInset)) return;
			float effectiveRadius = Math.Min(radius, Math.Min(w, h) * 0.5f);
			this.FillRoundedGradient(x, y, w, h, effectiveRadius, top, bottom);
			if (frameColor.A == 0 || frameThickness <= 0 || frameInset < 0f) return;
			float frameW = w - frameInset * 2f, frameH = h - frameInset * 2f;
			if (frameW <= 0f || frameH <= 0f) return;
			float frameRadius = Math.Max(0f, effectiveRadius - frameInset);
			this.DrawRoundedRect(x + frameInset, y + frameInset, frameW, frameH, frameRadius, frameColor, frameThickness);
			if (!innerHighlight.HasValue || innerHighlight.Value.A == 0 || innerHighlightThickness <= 0 || innerHighlightGap < 0f) return;
			float innerInset = frameInset + frameThickness + innerHighlightGap;
			float innerW = w - innerInset * 2f, innerH = h - innerInset * 2f;
			if (innerW <= 0f || innerH <= 0f) return;
			float innerRadius = Math.Max(0f, effectiveRadius - innerInset);
			this.DrawRoundedRect(x + innerInset, y + innerInset, innerW, innerH, innerRadius, innerHighlight.Value, innerHighlightThickness);
		}

		private int FloatPixelX(float logicalX) { return this.mX + (int)Math.Round(logicalX * (double)this.mScaleX); }
		private int FloatPixelY(float logicalY) { return this.mY + (int)Math.Round(logicalY * (double)this.mScaleY); }

		private static bool IsFiniteShape(float x, float y, float w, float h, float radius)
		{
			float total = x + y + w + h;
			return w > 0f && h > 0f && radius >= 0f && !float.IsNaN(total) && !float.IsInfinity(total) && !float.IsNaN(radius) && !float.IsInfinity(radius);
		}

		private static float Clamp01(float value) { return value <= 0f ? 0f : (value >= 1f ? 1f : value); }

		// 圆角矩形有符号距离：内部为负、边界为 0、外部为正，单位为物理像素。
		private static float RoundedDistance(float px, float py, float width, float height, float radius)
		{
			float hx = width * 0.5f, hy = height * 0.5f;
			float qx = Math.Abs(px - hx) - (hx - radius), qy = Math.Abs(py - hy) - (hy - radius);
			float ox = Math.Max(qx, 0f), oy = Math.Max(qy, 0f);
			return (float)Math.Sqrt(ox * ox + oy * oy) + Math.Min(Math.Max(qx, qy), 0f) - radius;
		}

		private void WithCanvasColor(Action<Graphics> draw)
		{
			Graphics g = this.mGraphics;
			Color oldColor = g.GetColor();
			bool oldColorize = g.GetColorizeImages();
			Graphics.DrawMode oldMode = g.GetDrawMode();
			try
			{
				g.SetDrawMode(Graphics.DrawMode.DRAWMODE_NORMAL);
				g.SetColorizeImages(true);
				draw(g);
			}
			finally
			{
				g.SetDrawMode(oldMode);
				g.SetColor(oldColor, false);
				g.SetColorizeImages(oldColorize);
			}
		}

		private void FillRoundedShape(float x, float y, float w, float h, float radius, Color top, Color bottom, bool gradient)
		{
			if (this.mGraphics == null || (top.A == 0 && (!gradient || bottom.A == 0)) || !IsFiniteShape(x, y, w, h, radius)) return;
			int originX = this.FloatPixelX(x), originY = this.FloatPixelY(y);
			int shapeW = Math.Max(1, Math.Abs(this.FloatPixelX(x + w) - originX));
			int shapeH = Math.Max(1, Math.Abs(this.FloatPixelY(y + h) - originY));
			int x0 = Math.Max(originX, this.PixelX(0)), y0 = Math.Max(originY, this.PixelY(0));
			int x1 = Math.Min(originX + shapeW, this.PixelX(this.mWidth)), y1 = Math.Min(originY + shapeH, this.PixelY(this.mHeight));
			if (x1 <= x0 || y1 <= y0) return;
			float radiusPx = Math.Max(0f, Math.Min(radius * Math.Min(Math.Abs(this.mScaleX), Math.Abs(this.mScaleY)), Math.Min(shapeW, shapeH) * 0.5f));
			WithCanvasColor(delegate(Graphics g)
			{
				for (int py = y0; py < y1; py++)
				{
					float ly = py - originY + 0.5f;
					float t = gradient ? Clamp01(ly / shapeH) : 0f;
					Color row = gradient
						? new Color((byte)Math.Round(top.R + (bottom.R - top.R) * t), (byte)Math.Round(top.G + (bottom.G - top.G) * t), (byte)Math.Round(top.B + (bottom.B - top.B) * t), (byte)Math.Round(top.A + (bottom.A - top.A) * t))
						: top;
					if (row.A == 0) continue;
					int rr = Tinted(row.R, this.mTint), rg = Tinted(row.G, this.mTint), rb = Tinted(row.B, this.mTint);
					int runStart = -1;
					for (int px = x0; px <= x1; px++)
					{
						float cover = 0f;
						if (px < x1) cover = Clamp01(0.5f - RoundedDistance(px - originX + 0.5f, ly, shapeW, shapeH, radiusPx));
						if (cover >= 0.995f) { if (runStart < 0) runStart = px; continue; }
						if (runStart >= 0)
						{
							g.SetColor(new Color((byte)rr, (byte)rg, (byte)rb, row.A));
							g.FillRect(runStart, py, px - runStart, 1);
							runStart = -1;
						}
						if (cover > 0.003f)
						{
							int alpha = (int)Math.Round(row.A * cover);
							if (alpha > 0) { g.SetColor(new Color((byte)rr, (byte)rg, (byte)rb, (byte)Math.Min(255, alpha))); g.FillRect(px, py, 1, 1); }
						}
					}
				}
			});
		}
	}
}
