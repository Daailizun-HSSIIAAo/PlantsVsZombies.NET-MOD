// Small, self-contained immediate renderer used by the public MOD draw facade.
// Each operation owns its SpriteBatch.Begin/End pair so a MOD can never leave the
// vanilla Graphics primitive batch half-open. All state is reset at UIDraw frame end.
using System;
using System.Collections.Generic;
using Microsoft.Xna.Framework;
using Microsoft.Xna.Framework.Graphics;
using Sexy;
using Sexy.TodLib;

namespace Lawn.Modding
{
	internal static class ModRendering
	{
		private sealed class RenderState
		{
			public bool Additive;
			public bool HasClip;
			public Rectangle Clip;
			public Matrix Matrix = Matrix.Identity;
			public RenderState Clone() { return (RenderState)MemberwiseClone(); }
		}

		private static readonly RenderState sInitial = new RenderState();
		private static readonly Stack<RenderState> sStack = new Stack<RenderState>();
		private static RenderState sState = sInitial;
		private static SpriteBatch sBatch;
		private static Texture2D sWhite;
		private static Texture2D sGlow;
		private static int sDepth;
		// 圆角矩形/描边的白色 alpha 遮罩缓存：同一几何形状只生成一次纹理，绘制时用颜色染色并一次提交。
		// 没有这层缓存时 ModUIPaint 每个圆角面板/按钮都要逐行 FillRect，而每次 FillRect 都是一次独立的 SpriteBatch 批次。
		private static readonly Dictionary<ShapeMaskKey, Texture2D> sShapeMasks = new Dictionary<ShapeMaskKey, Texture2D>();
		private static GraphicsDevice sShapeMaskDevice;
		private const int MaxCachedShapeMasks = 192;
		private const int MaxShapeMaskDimension = 2048;
		private const long MaxShapeMaskPixels = 4L * 1024L * 1024L;

		private struct ShapeMaskKey : IEquatable<ShapeMaskKey>
		{
			public int Width, Height, Radius, Thickness;
			public bool Outline;
			public bool Equals(ShapeMaskKey o) { return this.Width == o.Width && this.Height == o.Height && this.Radius == o.Radius && this.Thickness == o.Thickness && this.Outline == o.Outline; }
			public override bool Equals(object obj) { return obj is ShapeMaskKey && this.Equals((ShapeMaskKey)obj); }
			public override int GetHashCode()
			{
				unchecked
				{
					int h = this.Width;
					h = (h * 397) ^ this.Height;
					h = (h * 397) ^ this.Radius;
					h = (h * 397) ^ this.Thickness;
					h = (h * 397) ^ (this.Outline ? 1 : 0);
					return h;
				}
			}
		}

		internal static void ResetFrame()
		{
			sStack.Clear();
			sState = sInitial;
			sDepth = 0;
		}

		private static GraphicsDevice Device
		{
			get
			{
				Graphics g = GlobalStaticVars.g;
				return g != null ? g.GraphicsDevice : null;
			}
		}

		private static void EnsureResources(GraphicsDevice d)
		{
			if (sBatch == null || sBatch.GraphicsDevice != d) sBatch = new SpriteBatch(d);
			if (sShapeMaskDevice != d)
			{
				foreach (KeyValuePair<ShapeMaskKey, Texture2D> kv in sShapeMasks) { try { if (kv.Value != null && !kv.Value.IsDisposed) kv.Value.Dispose(); } catch { } }
				sShapeMasks.Clear();
				sShapeMaskDevice = d;
			}
			if (sWhite == null || sWhite.GraphicsDevice != d)
			{
				sWhite = new Texture2D(d, 1, 1, false, SurfaceFormat.Color);
				sWhite.SetData(new Color[] { Color.White });
			}
			if (sGlow == null || sGlow.GraphicsDevice != d)
			{
				sGlow = new Texture2D(d, 64, 64, false, SurfaceFormat.Color);
				Color[] glow = new Color[64 * 64];
				for (int y = 0; y < 64; y++)
				for (int x = 0; x < 64; x++)
				{
					float dx = (x + 0.5f) / 64f * 2f - 1f;
					float dy = (y + 0.5f) / 64f * 2f - 1f;
					float f = 1f - (float)Math.Sqrt(dx * dx + dy * dy);
					f = f <= 0f ? 0f : f * f;
					glow[y * 64 + x] = new Color(f, f, f, f);
				}
				sGlow.SetData(glow);
			}
		}

		private static Matrix ScreenMatrix
		{
			get
			{
				SexyAppBase app = GlobalStaticVars.gSexyAppBase;
				if (app == null || app.mScreenScales == null) return Matrix.Identity;
				return app.mScreenScales.ScaleMatrix * app.mScreenScales.TranslationMatrix;
			}
		}

		private static bool EnterDevice(out SpriteBatch batch, out GraphicsDevice d, out RasterizerState oldRaster, out BlendState oldBlend, out Rectangle oldScissor)
		{
			batch = null; d = Device; oldRaster = null; oldBlend = null; oldScissor = Rectangle.Empty;
			if (d == null || d.IsDisposed) return false;
			EnsureResources(d);
			batch = sBatch;
			oldRaster = d.RasterizerState;
			oldBlend = d.BlendState;
			oldScissor = d.ScissorRectangle;
			RasterizerState raster = new RasterizerState { CullMode = CullMode.None, ScissorTestEnable = true };
			Matrix total = sState.Matrix * ScreenMatrix;
			Viewport vp = d.Viewport;
			if (sState.HasClip)
			{
				Vector2 a = Vector2.Transform(new Vector2(sState.Clip.Left, sState.Clip.Top), total);
				Vector2 b = Vector2.Transform(new Vector2(sState.Clip.Right, sState.Clip.Top), total);
				Vector2 c = Vector2.Transform(new Vector2(sState.Clip.Left, sState.Clip.Bottom), total);
				Vector2 e = Vector2.Transform(new Vector2(sState.Clip.Right, sState.Clip.Bottom), total);
				int minX = (int)Math.Floor(Math.Min(Math.Min(a.X, b.X), Math.Min(c.X, e.X)));
				int maxX = (int)Math.Ceiling(Math.Max(Math.Max(a.X, b.X), Math.Max(c.X, e.X)));
				int minY = (int)Math.Floor(Math.Min(Math.Min(a.Y, b.Y), Math.Min(c.Y, e.Y)));
				int maxY = (int)Math.Ceiling(Math.Max(Math.Max(a.Y, b.Y), Math.Max(c.Y, e.Y)));
				minX = Math.Max(vp.X, minX); minY = Math.Max(vp.Y, minY);
				maxX = Math.Min(vp.X + vp.Width, maxX); maxY = Math.Min(vp.Y + vp.Height, maxY);
				Rectangle r = new Rectangle(minX, minY, Math.Max(0, maxX - minX), Math.Max(0, maxY - minY));
				if (r.Width == 0 || r.Height == 0)
				{
					r = new Rectangle(vp.X, vp.Y, 0, 0);
				}
				d.ScissorRectangle = r;
			}
			else
			{
				d.ScissorRectangle = new Rectangle(vp.X, vp.Y, vp.Width, vp.Height);
			}
			batch.Begin(SpriteSortMode.Deferred, sState.Additive ? BlendState.Additive : BlendState.AlphaBlend,
				SamplerState.LinearClamp, null, raster, null, total);
			return true;
		}

		private static void LeaveDevice(SpriteBatch batch, GraphicsDevice d, RasterizerState oldRaster, BlendState oldBlend, Rectangle oldScissor)
		{
			try { batch.End(); }
			finally
			{
				try
				{
					d.ScissorRectangle = oldScissor;
					d.RasterizerState = oldRaster;
					d.BlendState = oldBlend;
				}
				catch { }
			}
		}

		private static void DrawCore(Texture2D tex, Vector2 position, Rectangle? src, Color tint, float rotation, Vector2 origin, Vector2 scale, SpriteEffects effects)
		{
			if (tex == null || tex.IsDisposed || sDepth > 4) return;
			// Graphics keeps its SpriteBatch open for the whole DrawGame. Flush that
			// pending batch before using our isolated batch, then reopen it so queued
			// vanilla drawing stays behind our overlay (never draw underneath it).
			Graphics g = GlobalStaticVars.g;
			bool resumeOuter = false;
			if (g != null && Graphics.IsSpriteBatchBegan)
			{
				g.EndFrame();
				resumeOuter = true;
			}
			try
			{
				GraphicsDevice d;
				RasterizerState oldR; BlendState oldB; Rectangle oldS; SpriteBatch batch;
				if (!EnterDevice(out batch, out d, out oldR, out oldB, out oldS)) return;
				try { batch.Draw(tex, position, src, tint, rotation, origin, scale, effects, 0f); }
				finally { LeaveDevice(batch, d, oldR, oldB, oldS); }
			}
			finally
			{
				if (resumeOuter)
				{
					try { g.BeginFrame(); }
					catch { }
				}
			}
		}

		internal static void FillRect(float x, float y, float w, float h, Color tint)
		{
			if (w <= 0 || h <= 0) return;
			GraphicsDevice d = Device;
			if (d == null || d.IsDisposed) return;
			EnsureResources(d);
			sDepth++;
			try { DrawCore(sWhite, new Vector2(x, y), null, tint, 0f, Vector2.Zero, new Vector2(w, h), SpriteEffects.None); }
			finally { sDepth--; }
		}

		internal static void DrawOutlineRect(float x, float y, float w, float h, Color tint, int thickness = 1)
		{
			if (thickness < 1) thickness = 1;
			if (w <= 0 || h <= 0) return;
			FillRect(x, y, w + thickness, thickness, tint);
			FillRect(x, y + h, w + thickness, thickness, tint);
			FillRect(x, y + thickness, thickness, Math.Max(0, h - thickness), tint);
			FillRect(x + w, y + thickness, thickness, Math.Max(0, h - thickness), tint);
		}

		internal static void DrawThickLine(float x1, float y1, float x2, float y2, int width, Color tint)
		{
			if (width <= 0) return;
			float dx = x2 - x1, dy = y2 - y1;
			float length = (float)Math.Sqrt(dx * dx + dy * dy);
			if (length < 0.001f)
			{
				FillRect(x1 - width / 2f, y1 - width / 2f, width, width, tint);
				return;
			}
			GraphicsDevice d = Device;
			if (d == null || d.IsDisposed) return;
			EnsureResources(d);
			sDepth++;
			try
			{
				DrawCore(sWhite, new Vector2(x1, y1), null, tint, (float)Math.Atan2(dy, dx),
					new Vector2(0f, 0.5f), new Vector2(length, width), SpriteEffects.None);
			}
			finally { sDepth--; }
		}

		/// <summary>缓存或生成圆角矩形（实心）或圆角描边的白色遮罩；返回 null 表示尺寸不适合缓存。</summary>
		private static Texture2D GetShapeMask(GraphicsDevice d, ShapeMaskKey key)
		{
			Texture2D cached;
			if (sShapeMasks.TryGetValue(key, out cached) && cached != null && !cached.IsDisposed) return cached;
			if (sShapeMasks.Count >= MaxCachedShapeMasks)
			{
				// 简单容量保护：形状缓存只用于省去重复逐行绘制，清空后仍可正常工作。
				foreach (KeyValuePair<ShapeMaskKey, Texture2D> kv in sShapeMasks) { try { if (kv.Value != null && !kv.Value.IsDisposed) kv.Value.Dispose(); } catch { } }
				sShapeMasks.Clear();
			}
			int w = key.Width, h = key.Height, r = Math.Max(0, Math.Min(key.Radius, Math.Min(w, h) / 2));
			Color[] pixels = new Color[w * h];
			for (int y = 0; y < h; y++)
			{
				int dy = y < r ? r - y - 1 : (y >= h - r ? y - (h - r) : 0);
				int inset = dy > 0 ? r - (int)Math.Sqrt(Math.Max(0, r * r - dy * dy)) : 0;
				int left = inset, right = w - inset;
				if (right <= left) continue;
				int row = y * w;
				if (!key.Outline)
				{
					for (int x = left; x < right; x++) pixels[row + x] = Color.White;
				}
				else
				{
					int t = key.Thickness;
					if (y < t || y >= h - t)
					{
						for (int x = left; x < right; x++) pixels[row + x] = Color.White;
					}
					else
					{
						int tw = Math.Min(t, right - left);
						for (int x = left; x < left + tw; x++) pixels[row + x] = Color.White;
						if (right - left > t) for (int x = right - t; x < right; x++) pixels[row + x] = Color.White;
					}
				}
			}
			Texture2D texture = null;
			try
			{
				texture = new Texture2D(d, w, h, false, SurfaceFormat.Color);
				texture.SetData(pixels);
				sShapeMasks[key] = texture;
				return texture;
			}
			catch (Exception ex)
			{
				if (texture != null) { try { texture.Dispose(); } catch { } }
				// 失败时不缓存，交给调用方回退逐行绘制；日志只记录一次避免刷屏。
				if (!sShapeMaskFailedLogged) { sShapeMaskFailedLogged = true; Log("rounded mask unavailable: " + ex.Message); }
				return null;
			}
		}
		private static bool sShapeMaskFailedLogged;

		/// <summary>用一张缓存遮罩纹理一次绘制整个圆角矩形/描边。返回 false 时调用方回退旧的逐行路径。</summary>
		internal static bool FillRoundedShape(int x, int y, int w, int h, int radius, int thickness, bool outline, Color tint)
		{
			if (w <= 0 || h <= 0) return true;
			if (tint.A == 0) return true;
			if (w > MaxShapeMaskDimension || h > MaxShapeMaskDimension || (long)w * h > MaxShapeMaskPixels) return false;
			GraphicsDevice d = Device;
			if (d == null || d.IsDisposed) return true;
			EnsureResources(d);
			ShapeMaskKey key = new ShapeMaskKey { Width = w, Height = h, Radius = Math.Max(0, Math.Min(radius, Math.Min(w, h) / 2)), Thickness = thickness, Outline = outline };
			Texture2D mask = GetShapeMask(d, key);
			if (mask == null) return false;
			sDepth++;
			try { DrawCore(mask, new Vector2(x, y), null, tint, 0f, Vector2.Zero, Vector2.One, SpriteEffects.None); }
			finally { sDepth--; }
			return true;
		}

		internal static bool DrawArt(string artId, int x, int y, SexyColor tint, float rotation, bool mirrorX, bool mirrorY, int frameIndex, int stretchedWidth = 0, int stretchedHeight = 0, bool stretched = false)
		{
			Image img;
			try { img = ModArtRegistry.ResolveImage(artId, frameIndex); }
			catch (Exception ex) { Log("draw failed for " + artId + ": " + ex.Message); return false; }
			if (img == null || img.Texture == null) return false;
			Rectangle src = new Rectangle(img.mS, img.mT, img.mWidth, img.mHeight);
			if (src.Width <= 0 || src.Height <= 0) src = new Rectangle(0, 0, img.Texture.Width, img.Texture.Height);
			Texture2D tex = img.Texture;
			Color color = tint.Color;
			SpriteEffects fx = SpriteEffects.None;
			if (mirrorX) fx |= SpriteEffects.FlipHorizontally;
			if (mirrorY) fx |= SpriteEffects.FlipVertically;
			if (!stretched) stretchedWidth = img.mWidth;
			if (!stretched) stretchedHeight = img.mHeight;
			if (stretchedWidth <= 0 || stretchedHeight <= 0) return false;
			GraphicsDevice d = Device;
			if (d == null || d.IsDisposed) return false;
			EnsureResources(d);
			sDepth++;
			try
			{
				if (rotation == 0f && fx == SpriteEffects.None)
				{
					DrawCore(tex, new Vector2(x, y), src, color, 0f, Vector2.Zero,
						new Vector2((float)stretchedWidth / src.Width, (float)stretchedHeight / src.Height), fx);
				}
				else
				{
					// Rotation/mirroring keeps the frame's natural pixel size. Stretched rotated
					// drawing is intentionally expressed through DrawImageStretched + transform.
					DrawCore(tex, new Vector2(x, y), src, color, rotation, Vector2.Zero,
						stretched ? new Vector2((float)stretchedWidth / src.Width, (float)stretchedHeight / src.Height) : Vector2.One, fx);
				}
				return true;
			}
			catch (Exception ex) { Log("draw failed for " + artId + ": " + ex.Message); return false; }
			finally { sDepth--; }
		}

		internal static bool IsArt(string artId)
		{
			return ModArtRegistry.GetArtById(artId) != null;
		}

		// Draws one already-simulated MOD particle. Tint is premultiplied Color.
		internal static void DrawEffectParticle(ModParticleEffectDefinition def, float cx, float cy, float size, float rotation, Color tint)
		{
			if (def == null || size <= 0f || sDepth > 4) return;
			GraphicsDevice d = Device;
			if (d == null || d.IsDisposed) return;
			EnsureResources(d);
			RenderState saved = sState;
			sState = saved.Clone();
			sState.Additive = def.Additive;
			sDepth++;
			Image owned = null;
			Image vanilla = null;
			try
			{
				if (string.IsNullOrEmpty(def.ImageId))
				{
					DrawCore(sGlow, new Vector2(cx, cy), null, tint, rotation, new Vector2(32f, 32f), new Vector2(size / 64f), SpriteEffects.None);
					return;
				}
				owned = ModArtRegistry.ResolveImage(def.ImageId, def.FrameIndex);
				Image img = owned;
				if (img == null)
				{
					vanilla = ModArtRegistry.AcquireParticleImage(def.ImageId);
					img = vanilla;
				}
				if (img == null || img.Texture == null) return;
				Rectangle src = new Rectangle(img.mS, img.mT, img.mWidth, img.mHeight);
				if (src.Width <= 0 || src.Height <= 0) src = new Rectangle(0, 0, img.Texture.Width, img.Texture.Height);
				DrawCore(img.Texture, new Vector2(cx, cy), src, tint, rotation,
					new Vector2(src.Width / 2f, src.Height / 2f), new Vector2(size / src.Width, size / src.Height), SpriteEffects.None);
			}
			catch (Exception ex) { Log("effect draw failed: " + ex.Message); }
			finally
			{
				if (vanilla != null) ModArtRegistry.ReleaseParticleImage(vanilla);
				sState = saved;
				sDepth--;
			}
		}

		private static void Log(string msg)
		{
			ModDiagnostics.Log("Draw", msg);
		}

		internal static void SetAdditiveBlend(bool enabled)
		{
			if (sState == sInitial) sState = sInitial.Clone();
			sState.Additive = enabled;
		}

		internal static void SetClipRect(int x, int y, int w, int h)
		{
			if (sState == sInitial) sState = sInitial.Clone();
			// 空裁剪区域是“什么都不画”，不能视为无裁剪而放行全部图元。
			if (w <= 0 || h <= 0) { sState.HasClip = true; sState.Clip = Rectangle.Empty; return; }
			sState.HasClip = true;
			sState.Clip = new Rectangle(x, y, w, h);
		}

		internal static void ClearClipRect()
		{
			if (sState == sInitial) sState = sInitial.Clone();
			sState.HasClip = false;
			sState.Clip = Rectangle.Empty;
		}

		internal static void PushTransform()
		{
			sStack.Push(sState.Clone());
		}

		internal static void PopTransform()
		{
			if (sStack.Count > 0) sState = sStack.Pop();
			else { sState = sInitial.Clone(); }
		}

		internal static void Translate(float dx, float dy)
		{
			if (sState == sInitial) sState = sInitial.Clone();
			// New operations are applied in the caller's order (translate, then scale
			// about the translated origin), so prepend in MonoGame's row-vector convention.
			sState.Matrix = Matrix.CreateTranslation(dx, dy, 0f) * sState.Matrix;
		}

		internal static void Scale(float sx, float sy)
		{
			if (sState == sInitial) sState = sInitial.Clone();
			sState.Matrix = Matrix.CreateScale(sx, sy, 1f) * sState.Matrix;
		}

		internal static void Rotate(float radians)
		{
			if (sState == sInitial) sState = sInitial.Clone();
			sState.Matrix = Matrix.CreateRotationZ(radians) * sState.Matrix;
		}

		// ---- text helpers: reuse the engine's font pipeline so localization stays intact ----
		private static readonly string[] sFontIds = new string[]
		{
			"FONT_HOUSEOFTERROR16", "FONT_CONTINUUMBOLD14", "FONT_CONTINUUMBOLD14OUTLINE",
			"FONT_DWARVENTODCRAFT12", "FONT_DWARVENTODCRAFT15", "FONT_DWARVENTODCRAFT18",
			"FONT_PICO129", "FONT_BRIANNETOD12", "FONT_BRIANNETOD16"
		};

		public static string[] GetRegisteredFontIds()
		{
			ModFontDefinition[] custom = ModFontRegistry.GetFontDefinitions();
			if (custom == null || custom.Length == 0) return (string[])sFontIds.Clone();
			List<string> list = new List<string>(sFontIds);
			for (int i = 0; i < custom.Length; i++) if (custom[i] != null && !string.IsNullOrEmpty(custom[i].NamespacedId)) list.Add(custom[i].NamespacedId);
			return list.ToArray();
		}

		internal static Font ResolveFont(string fontId)
		{
			if (GlobalStaticVars.g == null || GlobalStaticVars.gSexyAppBase == null) return null;
			if (!string.IsNullOrEmpty(fontId))
			{
				Font packFont;
				if (Lawn.ResourcePacks.ResourcePackManager.TryGetFont("pvz:font/" + fontId, out packFont) && packFont != null) return packFont;
			}
			Font modFont = ModFontRegistry.ResolveFont(fontId);
			if (modFont != null) return modFont;
			if (string.IsNullOrEmpty(fontId)) return Resources.FONT_CONTINUUMBOLD14OUTLINE ?? Resources.FONT_CONTINUUMBOLD14;
			try { return GlobalStaticVars.gSexyAppBase.mResourceManager.GetFontThrow(fontId); }
			catch { return null; }
		}

		internal static void DrawText(string text, int x, int y, SexyColor color, DrawStringJustification justification, string fontId, float scale)
		{
			Graphics g = GlobalStaticVars.g;
			if (g == null || text == null) return;
			Font font = ResolveFont(fontId);
			if (font == null) { Log("font not registered: " + fontId); return; }
			Lawn.Loc_Font previousLocalizeFont = Lawn.Loc_Font.kArial;
			bool switchedLocalizeFont = false;
			int oldTransX = g.mTransX, oldTransY = g.mTransY;
			TRect oldClipRect = g.mClipRect;
			bool pushedTransform = false;
			GraphicsDevice device = g.GraphicsDevice;
			RasterizerState oldRaster = null;
			BlendState oldBlend = null;
			Rectangle oldScissor = Rectangle.Empty;
			try
			{
				if (device != null && !device.IsDisposed)
				{
					oldRaster = device.RasterizerState;
					oldBlend = device.BlendState;
					oldScissor = device.ScissorRectangle;
				}
			}
			catch { }
			try
			{
				if (GlobalStaticVars.mGlobalContent != null)
				{
					previousLocalizeFont = GlobalStaticVars.mGlobalContent.GetLocalizeFontId();
					GlobalStaticVars.mGlobalContent.SetLocalizeFont(Lawn.Loc_Font.kArial);
					switchedLocalizeFont = true;
				}
				// UI-06：文本不再绕过 MOD 裁剪栈与复合变换。把逻辑裁剪框映射到文本后端的原生 scissor 区域，
				// 并把当前逻辑矩阵压入 Graphics 变换栈；TodCommon 的 g.mTransX/Y 偏移在本次绘制内清零，
				// 与图元批处理保持完全相同的坐标系。异常/结束后可靠恢复原生状态。
				int baseX = oldClipRect.mX, baseY = oldClipRect.mY, baseW = oldClipRect.mWidth, baseH = oldClipRect.mHeight;
				if (baseW <= 0 || baseH <= 0)
				{
					baseX = 0; baseY = 0; baseW = Math.Max(1, ModDrawApi.ScreenWidth); baseH = Math.Max(1, ModDrawApi.ScreenHeight);
				}
				int clipLeft = baseX, clipTop = baseY, clipRight = baseX + baseW, clipBottom = baseY + baseH;
				if (sState.HasClip)
				{
					Rectangle c = sState.Clip;
					if (c.Width <= 0 || c.Height <= 0)
					{
						clipLeft = clipTop = clipRight = clipBottom = 0;
					}
					else
					{
						Vector2 p0 = Vector2.Transform(new Vector2(c.Left, c.Top), sState.Matrix);
						Vector2 p1 = Vector2.Transform(new Vector2(c.Right, c.Top), sState.Matrix);
						Vector2 p2 = Vector2.Transform(new Vector2(c.Left, c.Bottom), sState.Matrix);
						Vector2 p3 = Vector2.Transform(new Vector2(c.Right, c.Bottom), sState.Matrix);
						int minX = (int)Math.Floor(Math.Min(Math.Min(p0.X, p1.X), Math.Min(p2.X, p3.X)));
						int maxX = (int)Math.Ceiling(Math.Max(Math.Max(p0.X, p1.X), Math.Max(p2.X, p3.X)));
						int minY = (int)Math.Floor(Math.Min(Math.Min(p0.Y, p1.Y), Math.Min(p2.Y, p3.Y)));
						int maxY = (int)Math.Ceiling(Math.Max(Math.Max(p0.Y, p1.Y), Math.Max(p2.Y, p3.Y)));
						clipLeft = Math.Max(clipLeft, minX); clipTop = Math.Max(clipTop, minY);
						clipRight = Math.Min(clipRight, maxX); clipBottom = Math.Min(clipBottom, maxY);
					}
				}
				if (clipRight <= clipLeft || clipBottom <= clipTop) g.mClipRect = new TRect(0, 0, 0, 0);
				else g.mClipRect = new TRect(clipLeft, clipTop, clipRight - clipLeft, clipBottom - clipTop);
				g.mTransX = 0; g.mTransY = 0;
				if (!sState.Matrix.Equals(Matrix.Identity))
				{
					SexyTransform2D st = new SexyTransform2D(sState.Matrix);
					// concatenate=false：文本后端与 ModRendering 图元一样只使用 MOD 逻辑矩阵，不叠加引擎内部暂时变换。
					g.pushTransform(ref st, false);
					pushedTransform = true;
				}
				TodCommon.TodDrawString(g, text, x, y, font, color, justification, scale);
			}
			catch (Exception ex) { Log("text draw failed: " + ex.Message); }
			finally
			{
				try
				{
					if (pushedTransform) g.popTransform();
					g.mClipRect = oldClipRect;
					g.mTransX = oldTransX; g.mTransY = oldTransY;
				}
				catch { }
				try
				{
					if (device != null && !device.IsDisposed)
					{
						device.ScissorRectangle = oldScissor;
						device.RasterizerState = oldRaster;
						device.BlendState = oldBlend;
					}
				}
				catch { }
				// 渲染单个 MOD 文本的临时本地化字体切换不得泄漏为全局永久状态，异常路径也恢复先前 Loc_Font。
				if (switchedLocalizeFont) { try { GlobalStaticVars.mGlobalContent.SetLocalizeFont(previousLocalizeFont); } catch { } }
			}
		}

		internal static void DrawTextOutlined(string text, int x, int y, SexyColor color, DrawStringJustification justification, string fontId)
		{
			if (text == null) return;
			SexyColor outline = new SexyColor(0, 0, 0, 255);
			DrawText(text, x - 1, y - 1, outline, justification, fontId, 1f);
			DrawText(text, x + 1, y - 1, outline, justification, fontId, 1f);
			DrawText(text, x - 1, y + 1, outline, justification, fontId, 1f);
			DrawText(text, x + 1, y + 1, outline, justification, fontId, 1f);
			DrawText(text, x, y, color, justification, fontId, 1f);
		}

		internal static int MeasureTextWidth(string text, string fontId)
		{
			if (text == null) return 0;
			Font f = ResolveFont(fontId);
			if (f == null) return 0;
			try { return f.StringWidth(text); } catch { return 0; }
		}

		internal static int MeasureTextHeight(string fontId)
		{
			Font f = ResolveFont(fontId);
			if (f == null) return 0;
			try { return f.GetHeight(); } catch { return 0; }
		}
	}
}
