using System;
using Microsoft.Xna.Framework;

namespace Sexy
{
	/// <summary>
	/// 统一缩放核心：把固定逻辑画布 (默认 800x480) 映射到实际后缓冲/窗口尺寸。
	/// 所有绘制矩阵、输入逆映射和裁剪都读取同一组 ScaleX/ScaleY/Translation 值。
	/// </summary>
	public class ScreenScales
	{
		public const int DefaultVirtualWidth = 800;
		public const int DefaultVirtualHeight = 480;

		public ScreenScales()
		{
		}

		public void Init(int screenWidth, int screenHeight, int virtualWidth, int virtualHeight)
		{
			this.Init(screenWidth, screenHeight, virtualWidth, virtualHeight, DisplayScaleMode.Fit);
		}

		public void Init(int screenWidth, int screenHeight, int virtualWidth, int virtualHeight, DisplayScaleMode theMode)
		{
			if (!Enum.IsDefined(typeof(DisplayScaleMode), theMode))
			{
				theMode = DisplayScaleMode.Fit;
			}
			int sw = Math.Max(1, screenWidth);
			int sh = Math.Max(1, screenHeight);
			int vw = Math.Max(1, virtualWidth);
			int vh = Math.Max(1, virtualHeight);

			float sx;
			float sy;
			float tx;
			float ty;
			DisplayScaleMode resolvedMode = theMode;

			switch (theMode)
			{
				case DisplayScaleMode.Stretch:
					sx = (float)sw / (float)vw;
					sy = (float)sh / (float)vh;
					tx = 0f;
					ty = 0f;
					break;
				case DisplayScaleMode.Crop:
					sx = Math.Max((float)sw / (float)vw, (float)sh / (float)vh);
					sy = sx;
					tx = ((float)sw - (float)vw * sx) * 0.5f;
					ty = ((float)sh - (float)vh * sy) * 0.5f;
					break;
				case DisplayScaleMode.Integer:
				{
					float fitScale = Math.Min((float)sw / (float)vw, (float)sh / (float)vh);
					float integerScale = (float)Math.Floor(fitScale);
					if (integerScale >= 1f)
					{
						sx = integerScale;
						sy = integerScale;
						tx = ((float)sw - (float)vw * sx) * 0.5f;
						ty = ((float)sh - (float)vh * sy) * 0.5f;
						break;
					}
					// 窗口小于一倍逻辑画布时整数缩放退化为适应窗口（避免画面被裁到不可用）。
					resolvedMode = DisplayScaleMode.Fit;
					goto case DisplayScaleMode.Fit;
				}
				case DisplayScaleMode.Fit:
				default:
				{
					// 保持原版 Fit 的整数像素取整方式，避免修改旧行为。
					int W;
					int H;
					if ((long)sh * (long)vw >= (long)sw * (long)vh)
					{
						W = sw;
						H = (int)((long)vh * (long)sw / (long)vw);
						tx = 0f;
						ty = (float)((sh - H) / 2);
						sx = (float)W / (float)vw;
						sy = sx;
					}
					else
					{
						W = (int)((long)vw * (long)sh / (long)vh);
						H = sh;
						tx = (float)((sw - W) / 2);
						ty = 0f;
						sx = (float)H / (float)vh;
						sy = sx;
					}
					break;
				}
			}

			this.mScreenWidth = sw;
			this.mScreenHeight = sh;
			this.mVirtualWidth = vw;
			this.mVirtualHeight = vh;
			this.mScaleX = sx;
			this.mScaleY = sy;
			this.mScaleFactor = Math.Min(sx, sy);
			this.mTransX = tx;
			this.mTransY = ty;
			this.mScaleMode = resolvedMode;
			this.Version++;
		}

		/// <summary>旧版显式平移重载：保持等比缩放并直接使用给定设备像素平移。</summary>
		public void Init(int screenWidth, int screenHeight, int virtualWidth, int virtualHeight, int transX, int transY)
		{
			int sw = Math.Max(1, screenWidth);
			int sh = Math.Max(1, screenHeight);
			int vw = Math.Max(1, virtualWidth);
			int vh = Math.Max(1, virtualHeight);
			float factor = MathHelper.Min((float)sh / (float)vh, (float)sw / (float)vw);
			this.mScreenWidth = sw;
			this.mScreenHeight = sh;
			this.mVirtualWidth = vw;
			this.mVirtualHeight = vh;
			this.mScaleFactor = factor;
			this.mScaleX = factor;
			this.mScaleY = factor;
			this.mTransX = transX;
			this.mTransY = transY;
			this.mScaleMode = DisplayScaleMode.Fit;
			this.Version++;
		}

		public int ScreenWidth
		{
			get { return this.mScreenWidth; }
		}

		public int ScreenHeight
		{
			get { return this.mScreenHeight; }
		}

		public int VirtualWidth
		{
			get { return this.mVirtualWidth; }
		}

		public int VirtualHeight
		{
			get { return this.mVirtualHeight; }
		}

		public DisplayScaleMode ScaleMode
		{
			get { return this.mScaleMode; }
		}

		/// <summary>每次缩放/尺寸/策略更新递增；用于让 PrimitiveBatch 在同尺寸切换策略时刷新正交矩阵。</summary>
		public int Version { get; private set; }

		public float ScaleX
		{
			get { return this.mScaleX; }
		}

		public float ScaleY
		{
			get { return this.mScaleY; }
		}

		public float TranslationX
		{
			get { return this.mTransX; }
		}

		public float TranslationY
		{
			get { return this.mTransY; }
		}

		public float ScaleRatioMin
		{
			get { return this.mScaleFactor; }
		}

		public float mTransX;
		public float mTransY;
		public float mScaleFactor = 1.0f;
		public float mScaleX = 1.0f;
		public float mScaleY = 1.0f;

		private int mScreenWidth = DefaultVirtualWidth;
		private int mScreenHeight = DefaultVirtualHeight;
		private int mVirtualWidth = DefaultVirtualWidth;
		private int mVirtualHeight = DefaultVirtualHeight;
		private DisplayScaleMode mScaleMode = DisplayScaleMode.Fit;

		public float inverseMapTouchX(float x)
		{
			float sx = this.mScaleX;
			if (sx <= 0.00001f)
			{
				return x - this.mTransX;
			}
			return (x - this.mTransX) / sx;
		}

		public float inverseMapTouchY(float y)
		{
			float sy = this.mScaleY;
			if (sy <= 0.00001f)
			{
				return y - this.mTransY;
			}
			return (y - this.mTransY) / sy;
		}

		public void Scale(ref TRect inRect)
		{
			int x = inRect.mX;
			int y = inRect.mY;
			int w = inRect.mWidth;
			int h = inRect.mHeight;
			inRect.mX = (int)(this.mScaleX * x + this.mTransX);
			inRect.mY = (int)(this.mScaleY * y + this.mTransY);
			inRect.mWidth = (int)(this.mScaleX * w);
			inRect.mHeight = (int)(this.mScaleY * h);
		}

		public TRect Scale(TRect inRect)
		{
			this.Scale(ref inRect);
			return inRect;
		}

		public Matrix ScaleMatrix
		{
			get
			{
				return Matrix.CreateScale(this.mScaleX, this.mScaleY, 1.0f);
			}
		}

		public Matrix IdentityMatrix
		{
			get
			{
				return Matrix.Identity;
			}
		}

		public Matrix TranslationMatrix
		{
			get
			{
				return Matrix.CreateTranslation(this.mTransX, this.mTransY, 0.0f);
			}
		}
	}
}
