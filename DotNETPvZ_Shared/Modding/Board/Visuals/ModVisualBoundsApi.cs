// ============================================================================
// 实体视觉边界 API：优先按重动画可见轨道的实际贴图计算屏幕包围盒；没有可用重动画时按各类型的回退方式估算（原版图集贴图、碰撞矩形、自定义金币/物品的矩形或占位格位等）。
// 坐标系与 ModNativeWorldApi.DesignToScreenX/Y、GetCellBounds、ModDrawApi 指针一致（800x480 逻辑虚拟屏）。
// 用于法术选择圈、命中判定、UI 提示等“按图像边界而不是对象坐标”的场景。
// ============================================================================
using System;
using Lawn;
using Sexy;
using Sexy.TodLib;

namespace Lawn.Modding
{
	/// <summary>逻辑虚拟屏坐标（800x480）下的轴对齐包围盒。</summary>
	public struct ModVisualBounds
	{
		public float X, Y, Width, Height;
		public bool IsValid;
		public float Right { get { return this.X + this.Width; } }
		public float Bottom { get { return this.Y + this.Height; } }
		public float CenterX { get { return this.X + this.Width * 0.5f; } }
		public float CenterY { get { return this.Y + this.Height * 0.5f; } }
		/// <summary>外接圆半径（半对角线长度）。</summary>
		public float Radius { get { return 0.5f * (float)Math.Sqrt((double)(this.Width * this.Width + this.Height * this.Height)); } }
		public bool Contains(float theX, float theY) { return this.IsValid && theX >= this.X && theX <= this.Right && theY >= this.Y && theY <= this.Bottom; }
		/// <summary>点到包围盒的最近距离（在盒内为 0）。</summary>
		public float DistanceTo(float theX, float theY)
		{
			if (!this.IsValid) return float.MaxValue;
			float dx = theX < this.X ? this.X - theX : (theX > this.Right ? theX - this.Right : 0f);
			float dy = theY < this.Y ? this.Y - theY : (theY > this.Bottom ? theY - this.Bottom : 0f);
			return (float)Math.Sqrt((double)(dx * dx + dy * dy));
		}
		public ModVisualBounds Inflate(float thePad) { this.X -= thePad; this.Y -= thePad; this.Width += thePad * 2f; this.Height += thePad * 2f; return this; }
		public static ModVisualBounds FromLTRB(float theLeft, float theTop, float theRight, float theBottom)
		{
			ModVisualBounds b = default(ModVisualBounds);
			if (theRight < theLeft) { float t = theLeft; theLeft = theRight; theRight = t; }
			if (theBottom < theTop) { float t2 = theTop; theTop = theBottom; theBottom = t2; }
			b.X = theLeft; b.Y = theTop; b.Width = theRight - theLeft; b.Height = theBottom - theTop; b.IsValid = true;
			return b;
		}
	}

	public static class ModVisualBoundsApi
	{
		private static float Scale { get { try { float s = Constants.S; return s > 0f ? s : 0.8f; } catch { return 0.8f; } } }
		private static float BoardOffsetX(Board b) { try { return b != null ? (float)b.mX : 0f; } catch { return 0f; } }
		private static float BoardOffsetY(Board b) { try { return b != null ? (float)b.mY : 0f; } catch { return 0f; } }

		// ================= 公开入口：视图/句柄 =================
		public static ModVisualBounds GetPlantBounds(ModPlantView theView) { return theView.IsValid ? GetPlantBounds(theView.mPlant) : default(ModVisualBounds); }
		public static ModVisualBounds GetZombieBounds(ModZombieView theView) { return theView.IsValid ? GetZombieBounds(theView.mZombie) : default(ModVisualBounds); }
		public static ModVisualBounds GetProjectileBounds(ModProjectileView theView) { return theView.IsValid ? GetProjectileBounds(theView.mProjectile) : default(ModVisualBounds); }
		public static ModVisualBounds GetCoinBounds(ModCoin theCoin)
		{
			ModVisualBounds b = default(ModVisualBounds);
			if (theCoin == null || theCoin.IsDead) return b;
			b = DesignRectToScreen(theCoin.mBoard, theCoin.X, theCoin.Y, Math.Max(1, theCoin.Width), Math.Max(1, theCoin.Height));
			return b;
		}
		public static ModVisualBounds GetGridItemBounds(ModGridItem theItem)
		{
			ModVisualBounds b = default(ModVisualBounds);
			if (theItem == null || theItem.IsDead) return b;
			return DesignRectToScreen(theItem.mBoard, theItem.X, theItem.Y, Math.Max(1, theItem.Width), Math.Max(1, theItem.Height));
		}
		public static ModVisualBounds GetNativeCoinBounds(ModNativeCoinHandle theHandle)
		{
			ModVisualBounds b = default(ModVisualBounds);
			if (theHandle == null || !theHandle.IsValid) return b;
			Coin c = theHandle.mCoin;
			float w = Math.Max(1, c.mWidth), h = Math.Max(1, c.mHeight);
			float scale = 1f; try { scale = c.mScale > 0f ? c.mScale : 1f; } catch { }
			// 原版金币/阳光以 (mPosX, mPosY) 为中心绘制。
			return DesignRectToScreen(c.mBoard, c.mPosX - w * scale * 0.5f, c.mPosY - h * scale * 0.5f, w * scale, h * scale);
		}
		public static ModVisualBounds GetNativeGridItemBounds(ModNativeGridItemHandle theHandle)
		{
			ModVisualBounds b = default(ModVisualBounds);
			if (theHandle == null || !theHandle.IsValid) return b;
			return GetGridItemBounds(theHandle.mItem);
		}
		public static ModVisualBounds GetNativeMowerBounds(ModNativeMowerHandle theHandle)
		{
			ModVisualBounds b = default(ModVisualBounds);
			if (theHandle == null || !theHandle.IsValid) return b;
			LawnMower m = theHandle.mMower;
			TRect r = new TRect((int)m.mPosX, (int)m.mPosY, 50, 80);
			return DesignRectToScreen(m.mBoard, r.mX, r.mY, r.mWidth, r.mHeight);
		}

		/// <summary>按实体对象类型分发（Plant/Zombie/Projectile/Coin/GridItem/LawnMower/ModCoin/ModGridItem/句柄）。</summary>
		public static ModVisualBounds GetEntityBounds(object theBoard, object theEntity)
		{
			ModVisualBounds b = default(ModVisualBounds);
			if (theEntity == null) return b;
			try
			{
				if (theEntity is Plant) return GetPlantBounds((Plant)theEntity);
				if (theEntity is Zombie) return GetZombieBounds((Zombie)theEntity);
				if (theEntity is Projectile) return GetProjectileBounds((Projectile)theEntity);
				if (theEntity is Coin) return GetNativeCoinBounds(new ModNativeCoinHandle { mCoin = (Coin)theEntity });
				if (theEntity is GridItem) return GetGridItemBounds((GridItem)theEntity);
				if (theEntity is LawnMower) return GetNativeMowerBounds(new ModNativeMowerHandle { mMower = (LawnMower)theEntity });
				if (theEntity is ModCoin) return GetCoinBounds((ModCoin)theEntity);
				if (theEntity is ModGridItem) return GetGridItemBounds((ModGridItem)theEntity);
				if (theEntity is ModNativeCoinHandle) return GetNativeCoinBounds((ModNativeCoinHandle)theEntity);
				if (theEntity is ModNativeGridItemHandle) return GetNativeGridItemBounds((ModNativeGridItemHandle)theEntity);
				if (theEntity is ModNativeMowerHandle) return GetNativeMowerBounds((ModNativeMowerHandle)theEntity);
			}
			catch { }
			return b;
		}

		// ================= out 参数重载 =================
		public static bool TryGetPlantBounds(ModPlantView theView, out float x, out float y, out float w, out float h) { ModVisualBounds b = GetPlantBounds(theView); x = b.X; y = b.Y; w = b.Width; h = b.Height; return b.IsValid; }
		public static bool TryGetZombieBounds(ModZombieView theView, out float x, out float y, out float w, out float h) { ModVisualBounds b = GetZombieBounds(theView); x = b.X; y = b.Y; w = b.Width; h = b.Height; return b.IsValid; }
		public static bool TryGetProjectileBounds(ModProjectileView theView, out float x, out float y, out float w, out float h) { ModVisualBounds b = GetProjectileBounds(theView); x = b.X; y = b.Y; w = b.Width; h = b.Height; return b.IsValid; }
		public static bool TryGetCoinBounds(ModCoin theCoin, out float x, out float y, out float w, out float h) { ModVisualBounds b = GetCoinBounds(theCoin); x = b.X; y = b.Y; w = b.Width; h = b.Height; return b.IsValid; }
		public static bool TryGetGridItemBounds(ModGridItem theItem, out float x, out float y, out float w, out float h) { ModVisualBounds b = GetGridItemBounds(theItem); x = b.X; y = b.Y; w = b.Width; h = b.Height; return b.IsValid; }
		public static bool TryGetNativeCoinBounds(ModNativeCoinHandle theHandle, out float x, out float y, out float w, out float h) { ModVisualBounds b = GetNativeCoinBounds(theHandle); x = b.X; y = b.Y; w = b.Width; h = b.Height; return b.IsValid; }
		public static bool TryGetNativeGridItemBounds(ModNativeGridItemHandle theHandle, out float x, out float y, out float w, out float h) { ModVisualBounds b = GetNativeGridItemBounds(theHandle); x = b.X; y = b.Y; w = b.Width; h = b.Height; return b.IsValid; }
		public static bool TryGetNativeMowerBounds(ModNativeMowerHandle theHandle, out float x, out float y, out float w, out float h) { ModVisualBounds b = GetNativeMowerBounds(theHandle); x = b.X; y = b.Y; w = b.Width; h = b.Height; return b.IsValid; }
		public static bool TryGetEntityBounds(object theBoard, object theEntity, out float x, out float y, out float w, out float h) { ModVisualBounds b = GetEntityBounds(theBoard, theEntity); x = b.X; y = b.Y; w = b.Width; h = b.Height; return b.IsValid; }
		/// <summary>
		/// 取僵尸「当前动画」的脚底位置（逻辑虚拟屏 800x480 坐标）：只按身体重动画可见轨道的实际贴图包围盒计算，
		/// 取包围盒水平中心 CenterX 与底部 Bottom 作为双脚落点（落点不取自实体坐标或 mZombieRect；绘制平移锚点仍使用 mX/mY，两者都为 0 而 mPosX/mPosY 非零时回退到 mPosX/mPosY）。
		/// 不因 mDead 直接拒绝：若死亡瞬间身体重动画仍可取得也能返回；已无重动画/无有效可见轨道时返回 false。
		/// </summary>
		public static bool TryGetZombieAnimationFoot(object theZombie, out float theScreenX, out float theScreenY)
		{
			theScreenX = 0f; theScreenY = 0f;
			Zombie z = theZombie as Zombie;
			if (z == null) return false;
			Board board = null; try { board = z.mBoard; } catch { }
			float s = Scale;
			int anchorX = z.mX, anchorY = z.mY;
			if (anchorX == 0 && anchorY == 0 && (z.mPosX != 0f || z.mPosY != 0f)) { anchorX = (int)z.mPosX; anchorY = (int)z.mPosY; }
			float transX = BoardOffsetX(board) + (float)(int)((float)anchorX * s);
			float transY = BoardOffsetY(board) + (float)(int)((float)anchorY * s);
			float minX = float.MaxValue, minY = float.MaxValue, maxX = float.MinValue, maxY = float.MinValue;
			Reanimation reanim = TryGetBodyReanim(z);
			if (reanim == null || reanim.mDead) return false;
			if (!AccumulateReanimBounds(reanim, transX, transY, ref minX, ref minY, ref maxX, ref maxY)) return false;
			if (!(maxX > minX) || !(maxY > minY)) return false;
			theScreenX = (minX + maxX) * 0.5f; theScreenY = maxY;
			return true;
		}
		/// <summary>实体动画脚底位置（目前支持僵尸与植物；植物取自身重动画可见轨道底部中心）。逻辑虚拟屏坐标。</summary>
		public static bool TryGetEntityAnimationFoot(object theBoard, object theEntity, out float theScreenX, out float theScreenY)
		{
			theScreenX = 0f; theScreenY = 0f;
			if (theEntity is Zombie) return TryGetZombieAnimationFoot(theEntity, out theScreenX, out theScreenY);
			Plant p = theEntity as Plant;
			if (p == null) return false;
			Board board = null; try { board = p.mBoard; } catch { }
			float s = Scale;
			float transX = BoardOffsetX(board) + (float)(int)((float)p.mX * s);
			float transY = BoardOffsetY(board) + (float)(int)((float)p.mY * s);
			float minX = float.MaxValue, minY = float.MaxValue, maxX = float.MinValue, maxY = float.MinValue;
			Reanimation reanim = TryGetBodyReanim(p);
			if (reanim == null || reanim.mDead) return false;
			if (!AccumulateReanimBounds(reanim, transX, transY, ref minX, ref minY, ref maxX, ref maxY)) return false;
			if (!(maxX > minX) || !(maxY > minY)) return false;
			theScreenX = (minX + maxX) * 0.5f; theScreenY = maxY;
			return true;
		}

		/// <summary>僵尸当前动画身体包围盒的正中心（逻辑虚拟屏800x480坐标），只按重动画实际可见贴图轨道计算，不取对象坐标。</summary>
		public static bool TryGetZombieAnimationCenter(object theZombie, out float theScreenX, out float theScreenY)
		{
			theScreenX = 0f; theScreenY = 0f;
			Zombie z = theZombie as Zombie;
			if (z == null) return false;
			Board board = null; try { board = z.mBoard; } catch { }
			float s = Scale;
			int anchorX = z.mX, anchorY = z.mY;
			if (anchorX == 0 && anchorY == 0 && (z.mPosX != 0f || z.mPosY != 0f)) { anchorX = (int)z.mPosX; anchorY = (int)z.mPosY; }
			float transX = BoardOffsetX(board) + (float)(int)((float)anchorX * s);
			float transY = BoardOffsetY(board) + (float)(int)((float)anchorY * s);
			float minX = float.MaxValue, minY = float.MaxValue, maxX = float.MinValue, maxY = float.MinValue;
			Reanimation reanim = TryGetBodyReanim(z);
			if (reanim == null || reanim.mDead) return false;
			if (!AccumulateReanimBounds(reanim, transX, transY, ref minX, ref minY, ref maxX, ref maxY)) return false;
			if (!(maxX > minX) || !(maxY > minY)) return false;
			theScreenX = (minX + maxX) * 0.5f; theScreenY = (minY + maxY) * 0.5f;
			return true;
		}

		/// <summary>法术施法位置统一入口：僵尸当前动画脚底（包围盒底边中心），返回设计像素坐标。无有效重动画返回false，由调用方决定兜底。</summary>
		public static bool TryGetZombieAnimationFootDesign(object theZombie, out float theDesignX, out float theDesignY)
		{
			theDesignX = 0f; theDesignY = 0f;
			float sx, sy;
			if (!TryGetZombieAnimationFoot(theZombie, out sx, out sy)) return false;
			Board board = null; try { board = ((Zombie)theZombie).mBoard; } catch { }
			if (board == null) return false;
			theDesignX = ModNativeWorldApi.ScreenToDesignX(board, sx);
			theDesignY = ModNativeWorldApi.ScreenToDesignY(board, sy);
			return !float.IsNaN(theDesignX) && !float.IsNaN(theDesignY) && !float.IsInfinity(theDesignX) && !float.IsInfinity(theDesignY);
		}

		/// <summary>范围判定统一入口：僵尸当前动画身体正中心，返回设计像素坐标。无有效重动画/边界返回false。</summary>
		public static bool TryGetZombieAnimationCenterDesign(object theZombie, out float theDesignX, out float theDesignY)
		{
			theDesignX = 0f; theDesignY = 0f;
			float sx, sy;
			if (!TryGetZombieAnimationCenter(theZombie, out sx, out sy)) return false;
			Board board = null; try { board = ((Zombie)theZombie).mBoard; } catch { }
			if (board == null) return false;
			theDesignX = ModNativeWorldApi.ScreenToDesignX(board, sx);
			theDesignY = ModNativeWorldApi.ScreenToDesignY(board, sy);
			return !float.IsNaN(theDesignX) && !float.IsNaN(theDesignY) && !float.IsInfinity(theDesignX) && !float.IsInfinity(theDesignY);
		}

		// ================= 只读查询（供法术/UI 模块使用；原版实体类型为 internal，故仅程序集内可见） =================
		internal static bool TryGetPlantBounds(Plant thePlant, out float x, out float y, out float w, out float h) { ModVisualBounds b = GetPlantBounds(thePlant); x = b.X; y = b.Y; w = b.Width; h = b.Height; return b.IsValid; }
		internal static bool TryGetZombieBounds(Zombie theZombie, out float x, out float y, out float w, out float h) { ModVisualBounds b = GetZombieBounds(theZombie); x = b.X; y = b.Y; w = b.Width; h = b.Height; return b.IsValid; }
		internal static bool TryGetProjectileBounds(Projectile theProjectile, out float x, out float y, out float w, out float h) { ModVisualBounds b = GetProjectileBounds(theProjectile); x = b.X; y = b.Y; w = b.Width; h = b.Height; return b.IsValid; }
		internal static bool TryGetCoinBounds(Coin theCoin, out float x, out float y, out float w, out float h) { ModVisualBounds b = GetNativeCoinBounds(new ModNativeCoinHandle { mCoin = theCoin }); x = b.X; y = b.Y; w = b.Width; h = b.Height; return b.IsValid; }
		internal static bool TryGetGridItemBounds(GridItem theItem, out float x, out float y, out float w, out float h) { ModVisualBounds b = GetGridItemBounds(theItem); x = b.X; y = b.Y; w = b.Width; h = b.Height; return b.IsValid; }

		// ================= 具体实现 =================
		private static ModVisualBounds DesignRectToScreen(Board theBoard, float theX, float theY, float theW, float theH)
		{
			float s = Scale;
			ModVisualBounds b = default(ModVisualBounds);
			b.X = BoardOffsetX(theBoard) + theX * s;
			b.Y = BoardOffsetY(theBoard) + theY * s;
			b.Width = Math.Max(0f, theW * s);
			b.Height = Math.Max(0f, theH * s);
			b.IsValid = b.Width > 0f && b.Height > 0f;
			return b;
		}

		private static ModVisualBounds Build(float minX, float minY, float maxX, float maxY, bool any)
		{
			if (!any) return default(ModVisualBounds);
			return ModVisualBounds.FromLTRB(minX, minY, maxX, maxY);
		}

		private static Reanimation TryGetBodyReanim(Plant thePlant)
		{
			try
			{
				if (thePlant == null || thePlant.mApp == null || thePlant.mBodyReanimID == null) return null;
				return thePlant.mApp.ReanimationTryToGet(thePlant.mBodyReanimID);
			}
			catch { return null; }
		}
		private static Reanimation TryGetBodyReanim(Zombie theZombie)
		{
			try
			{
				if (theZombie == null || theZombie.mApp == null) return null;
				if (theZombie.mBodyReanimID != null) return theZombie.mApp.ReanimationTryToGet(theZombie.mBodyReanimID);
				return null;
			}
			catch { return null; }
		}

		/// <summary>
		/// 按 Reanimation.DrawTrack 的同一套矩阵累加所有可见轨道贴图的四角包围盒。
		/// theTransX/Y 对应绘制时 Graphics.mTransX/Y（棋盘偏移 + 对象锚点 * S）。
		/// </summary>
		internal static bool AccumulateReanimBounds(Reanimation theReanim, float theTransX, float theTransY, ref float minX, ref float minY, ref float maxX, ref float maxY)
		{
			if (theReanim == null || theReanim.mDead) return false;
			ReanimatorDefinition def = theReanim.mDefinition;
			if (def == null || def.mTracks == null || theReanim.mTrackInstances == null) return false;
			int trackCount = Math.Min((int)def.mTrackCount, Math.Min(def.mTracks.Length, theReanim.mTrackInstances.Length));
			if (trackCount <= 0) return false;
			Microsoft.Xna.Framework.Matrix o = theReanim.mOverlayMatrix.mMatrix;
			bool any = false;
			for (int i = 0; i < trackCount; i++)
			{
				ReanimatorTrackInstance inst = theReanim.mTrackInstances[i];
				if (inst == null) continue;
				if (inst.mRenderGroup == -1) continue; // 隐藏轨道
				if (inst.mTrackColor.mAlpha == 0) continue;
				if (!inst.mIgnoreColorOverride && theReanim.mColorOverride.mAlpha == 0) continue;
				ReanimatorTransform tf = null;
				try
				{
					theReanim.GetCurrentTransform(i, out tf, true);
					if (tf == null || tf.mFrame < 0f || tf.mAlpha <= 0f) continue;
					Image image = tf.mImage;
					ReanimAtlasImage atlasImg = null;
					if (def.mReanimAtlas != null && image != null)
					{
						atlasImg = def.mReanimAtlas.GetEncodedReanimAtlas(image);
						if (atlasImg != null) image = atlasImg.mOriginalImage;
						if (inst.mImageOverride != null) atlasImg = null;
					}
					float w, h, cx, cy;
					bool isText = false;
					if (image != null)
					{
						if (atlasImg == null && inst.mImageOverride != null) image = inst.mImageOverride;
						w = (float)image.GetCelWidth(); h = (float)image.GetCelHeight();
						if (w <= 0f || h <= 0f) continue;
						cx = w * 0.5f; cy = h * 0.5f;
					}
					else if (tf.mFont != null && !string.IsNullOrEmpty(tf.mText))
					{
						int tw = tf.mFont.StringWidth(tf.mText);
						w = Math.Max(1f, (float)tw); h = Math.Max(1f, (float)tf.mFont.mHeight);
						cx = -w * 0.5f; cy = (float)tf.mFont.mAscent; isText = true;
					}
					else
					{
						continue; // 空轨道或 fullscreen 填充轨
					}
					float n7 = tf.mSkewXCos * tf.mScaleX, n8 = -tf.mSkewXSin * tf.mScaleX;
					float n9 = tf.mSkewYSin * tf.mScaleY, n10 = tf.mSkewYCos * tf.mScaleY;
					float n11 = n7 * cx + n9 * cy + tf.mTransX, n12 = n8 * cx + n10 * cy + tf.mTransY;
					float m11 = n7 * o.M11 + n8 * o.M21, m12 = n7 * o.M12 + n8 * o.M22;
					float m21 = n9 * o.M11 + n10 * o.M21, m22 = n9 * o.M12 + n10 * o.M22;
					float m41 = n11 * o.M11 + n12 * o.M21 + o.M41 + theTransX + inst.mShakeX - 0.5f;
					float m42 = n11 * o.M12 + n12 * o.M22 + o.M42 + theTransY + inst.mShakeY - 0.5f;
					// 贴图路径：PrimitiveBatch 以 (cx, cy) 为中心，顶点局部坐标 [0..w]x[0..h] → p' = M*(p - c) + m4。
					float x0 = isText ? 0f : 0f, x1 = w;
					float y0 = isText ? 0f : 0f, y1 = h;
					for (int cxi = 0; cxi < 2; cxi++)
					{
						float px = cxi == 0 ? x0 : x1;
						float lx = isText ? px : px - cx;
						for (int cyi = 0; cyi < 2; cyi++)
						{
							float py = cyi == 0 ? y0 : y1;
							float ly = isText ? py : py - cy;
							float sx = m11 * lx + m21 * ly + m41;
							float sy = m12 * lx + m22 * ly + m42;
							if (sx < minX) minX = sx; if (sx > maxX) maxX = sx;
							if (sy < minY) minY = sy; if (sy > maxY) maxY = sy;
							any = true;
						}
					}
				}
				catch { }
				finally
				{
					if (tf != null) { try { tf.PrepareForReuse(); } catch { } }
				}
			}
			return any;
		}

		private static ModVisualBounds GetPlantBounds(Plant thePlant)
		{
			ModVisualBounds none = default(ModVisualBounds);
			if (thePlant == null || thePlant.mDead) return none;
			Board board = null; try { board = thePlant.mBoard; } catch { }
			float s = Scale;
			float transX = BoardOffsetX(board) + (float)(int)((float)thePlant.mX * s);
			float transY = BoardOffsetY(board) + (float)(int)((float)thePlant.mY * s);
			float minX = float.MaxValue, minY = float.MaxValue, maxX = float.MinValue, maxY = float.MinValue;
			bool any = false;
			Reanimation reanim = TryGetBodyReanim(thePlant);
			if (reanim != null) any = AccumulateReanimBounds(reanim, transX, transY, ref minX, ref minY, ref maxX, ref maxY);
			if (!any)
			{
				// 无重动画（图集贴图植物/自定义植物）：按 Plant.Draw 的贴图位置回退；再失败则按格位/锚点。
				Image img = null;
				try { img = Plant.GetImage(thePlant.mSeedType); } catch { }
				if (img != null && !thePlant.mSquished)
				{
					float num = thePlant.mShakeOffsetX;
					float num2 = thePlant.mShakeOffsetY;
					try { num2 += Plant.PlantDrawHeightOffset(board, thePlant, thePlant.mSeedType, thePlant.mPlantCol, thePlant.mRow); } catch { }
					if (Plant.IsFlying(thePlant.mSeedType)) num2 += 30f;
					float w = img.GetCelWidth(), h = img.GetCelHeight();
					if (w > 0f && h > 0f)
					{
						minX = transX + num; minY = transY + num2; maxX = minX + w; maxY = minY + h; any = true;
					}
				}
				if (!any)
				{
					int cx, cy, cw, ch;
					if (board != null && ModNativeWorldApi.GetCellBounds(board, thePlant.mRow, thePlant.mPlantCol, out cx, out cy, out cw, out ch) && cw > 0 && ch > 0)
					{
						minX = cx; minY = cy; maxX = cx + cw; maxY = cy + ch; any = true;
					}
					else
					{
						float ax = BoardOffsetX(board) + thePlant.mX * s, ay = BoardOffsetY(board) + thePlant.mY * s;
						minX = ax - 32f * s; minY = ay - 48f * s; maxX = ax + 32f * s; maxY = ay + 48f * s; any = true;
					}
				}
			}
			return Build(minX, minY, maxX, maxY, any);
		}

		private static ModVisualBounds GetZombieBounds(Zombie theZombie)
		{
			if (theZombie == null || theZombie.mDead) return default(ModVisualBounds);
			Board board = null; try { board = theZombie.mBoard; } catch { }
			float s = Scale;
			// 渲染时 GameObject.BeginDraw 使用 mX/mY；未同步（如刚生成/测试）时退回 mPos。
			int anchorX = theZombie.mX, anchorY = theZombie.mY;
			if (anchorX == 0 && anchorY == 0 && (theZombie.mPosX != 0f || theZombie.mPosY != 0f)) { anchorX = (int)theZombie.mPosX; anchorY = (int)theZombie.mPosY; }
			float transX = BoardOffsetX(board) + (float)(int)((float)anchorX * s);
			float transY = BoardOffsetY(board) + (float)(int)((float)anchorY * s);
			float minX = float.MaxValue, minY = float.MaxValue, maxX = float.MinValue, maxY = float.MinValue;
			bool any = false;
			Reanimation reanim = TryGetBodyReanim(theZombie);
			if (reanim != null) any = AccumulateReanimBounds(reanim, transX, transY, ref minX, ref minY, ref maxX, ref maxY);
			if (!any)
			{
				TRect r = theZombie.mZombieRect;
				if (r.mWidth <= 0 || r.mHeight <= 0) r = new TRect(36, 0, 42, 115);
				float scale = 1f; try { scale = theZombie.mScaleZombie > 0f ? theZombie.mScaleZombie : 1f; } catch { }
				float dx = theZombie.mPosX + r.mX * scale, dy = theZombie.mPosY + r.mY * scale;
				minX = BoardOffsetX(board) + dx * s; minY = BoardOffsetY(board) + dy * s;
				maxX = minX + r.mWidth * scale * s; maxY = minY + r.mHeight * scale * s; any = true;
			}
			return Build(minX, minY, maxX, maxY, any);
		}

		private static ModVisualBounds GetProjectileBounds(Projectile theProjectile)
		{
			if (theProjectile == null || theProjectile.mDead) return default(ModVisualBounds);
			Board board = null; try { board = theProjectile.mBoard; } catch { }
			float s = Scale;
			TRect r;
			try { r = theProjectile.GetProjectileRect(); } catch { r = new TRect(theProjectile.mX, theProjectile.mY, Math.Max(1, theProjectile.mWidth), Math.Max(1, theProjectile.mHeight)); }
			if (r.mWidth <= 0 || r.mHeight <= 0) r = new TRect(theProjectile.mX, theProjectile.mY, 40, 40);
			float x = BoardOffsetX(board) + r.mX * s, y = BoardOffsetY(board) + r.mY * s;
			float w = r.mWidth * s, h = r.mHeight * s;
			return Build(x, y, x + w, y + h, true);
		}

		private static ModVisualBounds GetGridItemBounds(GridItem theItem)
		{
			if (theItem == null || theItem.mDead) return default(ModVisualBounds);
			Board board = null; try { board = theItem.mBoard; } catch { }
			int cx, cy, cw, ch;
			if (board != null && ModNativeWorldApi.GetCellBounds(board, theItem.mGridY, theItem.mGridX, out cx, out cy, out cw, out ch) && cw > 0 && ch > 0)
			{
				int y = cy, h = ch;
				// 墓碑/梯子/坑洞等通常高于单元格：向上扩展半个格高以覆盖视觉主体。
				return ModVisualBounds.FromLTRB(cx, y - ch * 0.5f, cx + cw, y + h);
			}
			return DesignRectToScreen(board, theItem.mPosX - 40f, theItem.mPosY - 55f, 80f, 90f);
		}
	}
}
