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
			try
			{
				if (GlobalStaticVars.mGlobalContent != null)
				{
					previousLocalizeFont = GlobalStaticVars.mGlobalContent.GetLocalizeFontId();
					GlobalStaticVars.mGlobalContent.SetLocalizeFont(Lawn.Loc_Font.kArial);
					switchedLocalizeFont = true;
				}
				TodCommon.TodDrawString(g, text, x, y, font, color, justification, scale);
			}
			catch (Exception ex) { Log("text draw failed: " + ex.Message); }
			finally
			{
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
