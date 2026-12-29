// 帧缓冲式 MOD 渲染器。公开的 MOD 绘制调用会追加轻量级命令，
// 并在 UIDraw 阶段结束时统一提交。仅当裁剪/矩阵/混合状态发生变化时才重启
// SpriteBatch；纹理仍由同一个已开启的批次绘制。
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
		internal enum CommandKind { Quad, Text, Glyph }

		private sealed class RenderState
		{
			public bool Additive;
			public bool HasClip;
			public Rectangle Clip;
			public Matrix Matrix = Matrix.Identity;
			public RenderState Clone() { return (RenderState)MemberwiseClone(); }
		}

		// 局部、可复用的几何数据。捕获过程从不保留 MOD 委托或输入数组。
		internal readonly struct GlyphPart
		{
			internal readonly Vector2 Position, Origin, Scale;
			internal readonly float Angle;

			internal GlyphPart(float x, float y, float a, float b, int width)
			{
				if (width == 0)
				{
					Position = new Vector2(x, y);
					Origin = Vector2.Zero;
					Scale = new Vector2(a, b);
					Angle = 0;
					return;
				}
				float dx = a - x, dy = b - y;
				float length = (float)Math.Sqrt(dx * dx + dy * dy);
				if (length < 0.001f)
				{
					Position = new Vector2(x - width / 2f, y - width / 2f);
					Origin = Vector2.Zero;
					Scale = new Vector2(width, width);
					Angle = 0;
					return;
				}
				Position = new Vector2(x, y);
				Origin = new Vector2(0, 0.5f);
				Scale = new Vector2(length, width);
				Angle = (float)Math.Atan2(dy, dx);
			}
		}

		// 一组线条与填充只占用一个队列槽位和一份渲染状态快照。
		// 提交时保持其原有顺序，并使用相同的混合、裁剪与 SpriteBatch 状态。
		internal static void DrawGlyph(GlyphPart[] glyph, int x, int y, Color tint)
		{
			if (tint.A == 0 || sDepth > 4) return;
			GraphicsDevice device = Device;
			if (device == null || device.IsDisposed) return;
			EnsureResources(device);
			BeginOperation();
			try
			{
				DrawCommand command = NewCommand(tint);
				command.Kind = CommandKind.Glyph;
				command.Texture = sWhite;
				command.Position = new Vector2(x, y);
				command.Glyph = glyph;
				sCommands.Add(command);
			}
			finally { EndOperation(); }
		}

		internal struct DrawCommand
		{
			public CommandKind Kind;
			internal GlyphPart[] Glyph;
			public Texture2D Texture;
			public Vector2 Position;
			public Rectangle Source;
			public bool HasSource;
			public Color Tint;
			public float Rotation;
			public Vector2 Origin;
			public Vector2 Scale;
			public SpriteEffects Effects;
			// 文本命令在入队时完成解析（本地化、对齐、选定字体并记录缩放）；字形缩放由绘制时的字体管线执行。
			public Font TextFont;
			public string Text;
			public int TextX, TextY;
			public float TextScale;
			// 入队时的状态快照；状态完全相同的连续命令共用一个批次。
			public bool Additive;
			public bool HasClip;
			public Rectangle Clip;
			public Matrix Matrix;
		}

		private static readonly RenderState sInitial = new RenderState();
		private static Stack<RenderState> sStack = new Stack<RenderState>();
		private static RenderState sState = sInitial;
		private static List<DrawCommand> sCommands = new List<DrawCommand>(256);
		private static bool sCollecting;
		private static bool sFlushing;
		private static int sOperationDepth;
		private static int sDepth;
		private sealed class CaptureState { public List<DrawCommand> Commands; public RenderState State; public Stack<RenderState> Stack; public int OperationDepth; }
		private static CaptureState sCapture;
		private static bool sCapturing;

		private static SpriteBatch sBatch;
		private static Texture2D sWhite;
		private static Texture2D sGlow;
		private static Texture2D[] sFogTextures;
		private static readonly RasterizerState sRasterScissor = new RasterizerState { CullMode = CullMode.None, ScissorTestEnable = true };

		private static int sFlushBatchBegins, sFlushCommandCount;
		internal static int LastFrameBatchCount { get; private set; }
		internal static int LastFrameCommandCount { get; private set; }
		internal static int PendingCommandCount { get { return sCommands.Count; } }
		internal static bool IsCollecting { get { return sCollecting; } }
		internal static bool IsCapturing { get { return sCapturing; } }

		// ---- 有界的逐项缓存 -------------------------------------------------------------
		private static readonly List<Texture2D> sRetiredTextures = new List<Texture2D>();
		private static readonly List<Texture2D> sCacheTextures = new List<Texture2D>();
		private static long sCacheClock;
		private const int MaxTexturesPerCache = 96;
		private const int MaxCornerRadius = 128;
		private const int MaxCircleRadius = 128;
		private const int MaxShadowSpread = 64;
		private const int MaxMeasureEntries = 4096;

		private struct TextureCacheValue { public Texture2D Texture; public long Stamp; }

		private struct CornerMaskKey : IEquatable<CornerMaskKey>
		{
			public int Radius, Thickness;
			public bool Outline;
			public bool Equals(CornerMaskKey o) { return this.Radius == o.Radius && this.Thickness == o.Thickness && this.Outline == o.Outline; }
			public override bool Equals(object obj) { return obj is CornerMaskKey && this.Equals((CornerMaskKey)obj); }
			public override int GetHashCode() { unchecked { int h = this.Radius; h = (h * 397) ^ this.Thickness; h = (h * 397) ^ (this.Outline ? 1 : 0); return h; } }
		}
		private static readonly Dictionary<CornerMaskKey, TextureCacheValue> sCornerMasks = new Dictionary<CornerMaskKey, TextureCacheValue>();

		private struct GradientKey : IEquatable<GradientKey>
		{
			public Color Top, Bottom;
			public bool Horizontal;
			public bool Equals(GradientKey o) { return this.Horizontal == o.Horizontal && this.Top.PackedValue == o.Top.PackedValue && this.Bottom.PackedValue == o.Bottom.PackedValue; }
			public override bool Equals(object obj) { return obj is GradientKey && this.Equals((GradientKey)obj); }
			public override int GetHashCode() { unchecked { int h = (int)this.Top.PackedValue; h = (h * 397) ^ (int)this.Bottom.PackedValue; h = (h * 397) ^ (this.Horizontal ? 1 : 0); return h; } }
		}
		private static readonly Dictionary<GradientKey, TextureCacheValue> sGradients = new Dictionary<GradientKey, TextureCacheValue>();
		private static readonly Dictionary<int, TextureCacheValue> sCircleMasks = new Dictionary<int, TextureCacheValue>();
		private struct ShadowKey : IEquatable<ShadowKey>
		{
			public int Spread; public byte Alpha;
			public bool Equals(ShadowKey o) { return this.Spread == o.Spread && this.Alpha == o.Alpha; }
			public override bool Equals(object obj) { return obj is ShadowKey && this.Equals((ShadowKey)obj); }
			public override int GetHashCode() { return (this.Spread * 397) ^ this.Alpha; }
		}
		private static readonly Dictionary<ShadowKey, TextureCacheValue> sShadows = new Dictionary<ShadowKey, TextureCacheValue>();

		// ---- 粒子图像租约（保持到本帧命令列表提交完毕） ---------------------------------
		private sealed class ParticleDrawInfo
		{
			public Texture2D Texture;
			public Rectangle Source;
			public bool HasSource;
			public float SourceWidth, SourceHeight;
			public Image LeasedImage;
		}
		private static readonly Dictionary<ModParticleEffectDefinition, ParticleDrawInfo> sParticleDrawCache = new Dictionary<ModParticleEffectDefinition, ParticleDrawInfo>();

		// 已解析的 MOD 美术帧（带 Owner 限定的 id + 帧序号 -> 纹理/源矩形）。
		private struct ArtKey : IEquatable<ArtKey>
		{
			public string Id; public int Frame;
			public bool Equals(ArtKey o) { return this.Frame == o.Frame && string.Equals(this.Id, o.Id, StringComparison.OrdinalIgnoreCase); }
			public override bool Equals(object obj) { return obj is ArtKey && this.Equals((ArtKey)obj); }
			public override int GetHashCode() { unchecked { return ((this.Id != null ? StringComparer.OrdinalIgnoreCase.GetHashCode(this.Id) : 0) * 397) ^ this.Frame; } }
		}
		private sealed class ArtDrawInfo { public Texture2D Texture; public Rectangle Source; public int Width, Height; }
		private static readonly Dictionary<ArtKey, ArtDrawInfo> sArtFrames = new Dictionary<ArtKey, ArtDrawInfo>();
		private static int sArtCacheVersion = -1;
		private const int MaxArtFrameEntries = 512;

		// ---- 文本测量缓存 ----------------------------------------------------------------
		private struct MeasureKey : IEquatable<MeasureKey>
		{
			public string FontKey, Text; public float Scale;
			public bool Equals(MeasureKey o) { return this.Scale == o.Scale && string.Equals(this.FontKey, o.FontKey, StringComparison.Ordinal) && string.Equals(this.Text, o.Text, StringComparison.Ordinal); }
			public override bool Equals(object obj) { return obj is MeasureKey && this.Equals((MeasureKey)obj); }
			public override int GetHashCode() { unchecked { int h = this.FontKey != null ? this.FontKey.GetHashCode() : 0; h = (h * 397) ^ this.Scale.GetHashCode(); h = (h * 397) ^ (this.Text != null ? this.Text.GetHashCode() : 0); return h; } }
		}
		private static readonly Dictionary<MeasureKey, int> sMeasureWidths = new Dictionary<MeasureKey, int>(256);
		private static readonly Dictionary<string, int> sMeasureHeights = new Dictionary<string, int>(16);
		private static int sMeasureFontVersion = int.MinValue;
		private static bool sShapeMaskFailedLogged;

		internal static void ResetFrame()
		{
			if (sCapture != null) { sCommands = sCapture.Commands; sStack = sCapture.Stack; sOperationDepth = sCapture.OperationDepth; sCapture = null; sCapturing = false; }
			sStack.Clear();
			sState = sInitial;
			sDepth = 0;
			sOperationDepth = 0;
			sCommands.Clear();
			ReleaseParticleLeases();
			DisposeRetiredTextures();
		}

		/// <summary>开始为一个 UIDraw 阶段收集 MOD 绘制命令。</summary>
		internal static void BeginFrame()
		{
			ResetFrame();
			sCollecting = true;
			LastFrameBatchCount = 0;
			LastFrameCommandCount = 0;
		}

		/// <summary>提交所有已排队的命令，并恢复外层引擎状态。</summary>
		internal static void EndFrame()
		{
			try
			{
				FlushCommands();
				LastFrameBatchCount = sFlushBatchBegins;
				LastFrameCommandCount = sFlushCommandCount;
			}
			finally
			{
				sCollecting = false;
				sStack.Clear();
				sState = sInitial;
				sDepth = 0;
				sOperationDepth = 0;
				sCommands.Clear();
				ReleaseParticleLeases();
				DisposeRetiredTextures();
			}
		}

		internal static void BeginOperation() { sOperationDepth++; }
		internal static void EndOperation()
		{
			if (sOperationDepth > 0) sOperationDepth--;
			if (sOperationDepth == 0 && !sCollecting) FlushCommands();
		}

		/// <summary>将后续 MOD 绘制调用重定向到新的命令列表（用于把面板渲染到缓存的 RenderTarget）。</summary>
		internal static List<DrawCommand> BeginCapture()
		{
			if (sCapture != null) return null;
			sCapture = new CaptureState { Commands = sCommands, State = sState, Stack = sStack, OperationDepth = sOperationDepth };
			sCommands = new List<DrawCommand>(128);
			sState = sInitial;
			sStack = new Stack<RenderState>();
			sOperationDepth = 0;
			sCapturing = true;
			return sCommands;
		}

		internal static List<DrawCommand> EndCapture()
		{
			List<DrawCommand> captured = sCommands;
			if (sCapture == null) return null;
			sCommands = sCapture.Commands;
			sState = sCapture.State;
			sStack = sCapture.Stack;
			sOperationDepth = sCapture.OperationDepth;
			sCapture = null;
			sCapturing = false;
			return captured;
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
				DisposeCachedTextures();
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
			if (sFogTextures == null || sFogTextures.Length != 4 || sFogTextures[0] == null || sFogTextures[0].GraphicsDevice != d)
			{
				if (sFogTextures != null) for (int i = 0; i < sFogTextures.Length; i++) { try { if (sFogTextures[i] != null && !sFogTextures[i].IsDisposed) sFogTextures[i].Dispose(); } catch { } }
				sFogTextures = new Texture2D[4];
				for (int variant = 0; variant < sFogTextures.Length; variant++) sFogTextures[variant] = CreateFogTexture(d, variant);
			}
		}

		// 程序化体积雾贴图：低频 fBm 噪声经域扭曲与椭圆软遮罩，生成边缘完全透明、无硬轮廓的絮状 alpha。
		// 纹素使用预乘白 (a,a,a,a)，实际颜色/浓度由绘制时的 tint 决定；四种变体避免成片重复感。
		private static Texture2D CreateFogTexture(GraphicsDevice d, int variant)
		{
			const int w = 192, h = 96;
			Texture2D tex = new Texture2D(d, w, h, false, SurfaceFormat.Color);
			Color[] pixels = new Color[w * h];
			for (int y = 0; y < h; y++)
			for (int x = 0; x < w; x++)
			{
				float u = (x + 0.5f) / w * 2f - 1f, v = (y + 0.5f) / h * 2f - 1f;
				int seed = 173 + variant * 131;
				// 域扭曲让团块边界呈不规则卷曲，而不是同心圆。
				float wx = (FogNoise(u * 1.7f + variant * 3.1f, v * 2.2f + 5.3f, seed) - 0.5f) * 0.9f;
				float wy = (FogNoise(u * 1.9f + 9.7f, v * 1.8f + variant * 1.9f, seed + 17) - 0.5f) * 0.9f;
				float n = FogFbm(u * 2.15f + wx + variant * 1.37f, v * 4.2f + wy + 2.4f, seed + 41);
				float wisp = FogFbm(u * 4.6f - wy * 1.7f, v * 8.5f + wx * 1.3f, seed + 79);
				// 提高阈值对比：低密度处完全留空、高密度处形成团絮，避免整张纹理只是均匀模糊的椭圆。
				float billow = Smooth01((n * 0.68f + wisp * 0.32f - 0.405f) / 0.23f);
				float dist = (float)Math.Sqrt(u * u + v * v);
				float window = Smooth01((1f - dist) / 0.72f);
				window = window * window;
				float alpha = Math.Max(0f, Math.Min(0.98f, window * (0.035f + billow * 0.965f) * (0.55f + wisp * 0.62f)));
				pixels[y * w + x] = new Color(alpha, alpha, alpha, alpha);
			}
			tex.SetData(pixels);
			return tex;
		}
		private static float Smooth01(float t) { t = t <= 0f ? 0f : (t >= 1f ? 1f : t); return t * t * (3f - 2f * t); }
		private static float FogHash(int x, int y, int seed)
		{
			unchecked
			{
				uint h = (uint)(x * 374761393 + y * 668265263 + seed * 1446641);
				h = (h ^ (h >> 13)) * 1274126177u;
				return ((h ^ (h >> 16)) & 0x7FFFFFFF) / (float)0x7FFFFFFF;
			}
		}
		private static float FogNoise(float x, float y, int seed)
		{
			int xi = (int)Math.Floor(x), yi = (int)Math.Floor(y);
			float tx = x - xi, ty = y - yi;
			tx = tx * tx * (3f - 2f * tx); ty = ty * ty * (3f - 2f * ty);
			float a = FogHash(xi, yi, seed), b = FogHash(xi + 1, yi, seed), c = FogHash(xi, yi + 1, seed), d = FogHash(xi + 1, yi + 1, seed);
			return (a + (b - a) * tx) * (1f - ty) + (c + (d - c) * tx) * ty;
		}
		private static float FogFbm(float x, float y, int seed)
		{
			float sum = 0f, amp = 0.54f, norm = 0f;
			for (int o = 0; o < 4; o++)
			{
				sum += FogNoise(x, y, seed + o * 53) * amp; norm += amp;
				x = x * 2.03f + 7.1f; y = y * 2.03f - 3.7f; amp *= 0.5f;
			}
			return sum / norm;
		}

		private static void DisposeCachedTextures()
		{
			for (int i = 0; i < sCacheTextures.Count; i++) { try { if (sCacheTextures[i] != null && !sCacheTextures[i].IsDisposed) sCacheTextures[i].Dispose(); } catch { } }
			sCacheTextures.Clear();
			sCornerMasks.Clear(); sGradients.Clear(); sCircleMasks.Clear(); sShadows.Clear();
			for (int i = 0; i < sRetiredTextures.Count; i++) { try { if (sRetiredTextures[i] != null && !sRetiredTextures[i].IsDisposed) sRetiredTextures[i].Dispose(); } catch { } }
			sRetiredTextures.Clear();
		}

		private static void RetireTexture(Texture2D tex)
		{
			if (tex == null) return;
			// 被淘汰的纹理要保留到待处理的命令列表提交完毕之后再释放。
			sRetiredTextures.Add(tex);
		}

		private static void DisposeRetiredTextures()
		{
			for (int i = 0; i < sRetiredTextures.Count; i++) { try { if (sRetiredTextures[i] != null && !sRetiredTextures[i].IsDisposed) sRetiredTextures[i].Dispose(); } catch { } }
			sRetiredTextures.Clear();
		}

		private static void EvictOldest<TKey>(Dictionary<TKey, TextureCacheValue> cache, int limit)
		{
			if (cache.Count < limit) return;
			TKey oldestKey = default(TKey); Texture2D oldestTex = null; long oldest = long.MaxValue;
			foreach (KeyValuePair<TKey, TextureCacheValue> kv in cache)
			{
				if (kv.Value.Stamp < oldest) { oldest = kv.Value.Stamp; oldestKey = kv.Key; oldestTex = kv.Value.Texture; }
			}
			if (oldestTex != null)
			{
				cache.Remove(oldestKey);
				sCacheTextures.Remove(oldestTex);
				RetireTexture(oldestTex);
			}
		}

		private static bool TryGetCached<TKey>(Dictionary<TKey, TextureCacheValue> cache, TKey key, out Texture2D texture)
		{
			TextureCacheValue v;
			if (cache.TryGetValue(key, out v) && v.Texture != null && !v.Texture.IsDisposed)
			{
				v.Stamp = ++sCacheClock; cache[key] = v; texture = v.Texture; return true;
			}
			texture = null; return false;
		}

		private static void AddCached<TKey>(Dictionary<TKey, TextureCacheValue> cache, TKey key, Texture2D texture)
		{
			cache[key] = new TextureCacheValue { Texture = texture, Stamp = ++sCacheClock };
			sCacheTextures.Add(texture);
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

		private static DrawCommand NewCommand(Color tint)
		{
			DrawCommand c = new DrawCommand();
			c.Tint = tint;
			c.Additive = sState.Additive;
			c.HasClip = sState.HasClip;
			c.Clip = sState.Clip;
			c.Matrix = sState.Matrix;
			return c;
		}

		private static void EnqueueQuad(Texture2D tex, Vector2 position, Rectangle? src, Color tint, float rotation, Vector2 origin, Vector2 scale, SpriteEffects effects)
		{
			if (tex == null || tex.IsDisposed || sDepth > 4) return;
			DrawCommand c = NewCommand(tint);
			c.Kind = CommandKind.Quad; c.Texture = tex; c.Position = position; c.HasSource = src.HasValue;
			if (src.HasValue) c.Source = src.Value;
			c.Rotation = rotation; c.Origin = origin; c.Scale = scale; c.Effects = effects;
			sCommands.Add(c);
		}

		private static void EnqueueText(Font font, string text, int x, int y, Color tint, float scale)
		{
			if (font == null || string.IsNullOrEmpty(text) || tint.A == 0) return;
			DrawCommand c = NewCommand(tint);
			c.Kind = CommandKind.Text; c.TextFont = font; c.Text = text; c.TextX = x; c.TextY = y; c.TextScale = scale;
			sCommands.Add(c);
		}

		/// <summary>立即在当前外层批次位置提交所有已排队命令（用于棋盘各渲染阶段之间）。</summary>
		internal static void FlushPending() { FlushCommands(); }

		private static void FlushCommands()
		{
			if (sFlushing) return;
			if (sCommands.Count == 0) { sFlushBatchBegins = 0; sFlushCommandCount = 0; if (!sCollecting) { ReleaseParticleLeases(); DisposeRetiredTextures(); } return; }
			sFlushing = true;
			Graphics g = GlobalStaticVars.g;
			bool resumeOuter = false;
			GraphicsDevice d = Device;
			if (d == null || d.IsDisposed) { sCommands.Clear(); sFlushing = false; if (!sCollecting) { ReleaseParticleLeases(); DisposeRetiredTextures(); } return; }
			EnsureResources(d);
			// 先记录原生设备状态，再结束外层批次。EndOuterBatch 只会关闭原生
			// PrimitiveBatch/SpriteBatch，既不会结算延迟的硬件裁剪，也不会重新打开
			// SpriteBatch（外层批次仍处于活动状态时重新打开会抛出异常）。
			RasterizerState oldRaster = d.RasterizerState;
			BlendState oldBlend = d.BlendState;
			Rectangle oldScissor = d.ScissorRectangle;
			// Graphics 会在整个 DrawGame 期间保持外层 SpriteBatch 开启。这里先结束它一次，
			// 提交所有已排队的 MOD 批次，然后重新开启，使后续原版绘制
			//（以及最终的 EndFrame）仍遵循原有的图层叠放约定。
			if (g != null && (Graphics.IsSpriteBatchBegan || Graphics.HasPrimitiveBatchBegun))
			{
				try { g.EndOuterBatch(); resumeOuter = true; } catch { resumeOuter = false; }
			}
			try
			{
				int drawn;
				sFlushBatchBegins = SubmitCommands(d, sCommands, ScreenMatrix, out drawn);
				sFlushCommandCount = drawn;
			}
			catch (Exception ex) { Log("frame flush failed: " + ex.Message); }
			finally
			{
				try
				{
					d.ScissorRectangle = oldScissor;
					d.RasterizerState = oldRaster;
					d.BlendState = oldBlend;
				}
				catch { }
				if (resumeOuter)
				{
					try { g.BeginFrame(); d.BlendState = oldBlend; } catch { }
				}
				sCommands.Clear();
				sFlushing = false;
				if (!sCollecting) { ReleaseParticleLeases(); DisposeRetiredTextures(); }
			}
		}

		private static int SubmitCommands(GraphicsDevice d, List<DrawCommand> commands, Matrix postMatrix, out int drawn)
		{
			int batches = 0; drawn = 0;
			bool batchOpen = false;
			try
			{
				int i = 0;
				while (i < commands.Count)
				{
					int end = i + 1;
					var span = System.Runtime.InteropServices.CollectionsMarshal.AsSpan(commands);
					while (end < span.Length && SameGroup(in span[i], in span[end])) end++;
					if (batchOpen) { sBatch.End(); batchOpen = false; }
					BeginGroup(d, commands[i], postMatrix);
					batchOpen = true; batches++;
					for (int k = i; k < end; k++)
					{
						DrawCommand c = commands[k];
						try
						{
							if (c.Kind == CommandKind.Glyph)
							{
								foreach (ref readonly var part in c.Glyph.AsSpan())
									sBatch.Draw(c.Texture, c.Position + part.Position, null, c.Tint, part.Angle,
										part.Origin, part.Scale, SpriteEffects.None, 0f);
								drawn += c.Glyph.Length;
								continue;
							}
							if (c.Kind == CommandKind.Text) c.TextFont.DrawStringToBatch(sBatch, c.TextX, c.TextY, c.Text, c.Tint, c.TextScale);
							else if (c.HasSource) sBatch.Draw(c.Texture, c.Position, c.Source, c.Tint, c.Rotation, c.Origin, c.Scale, c.Effects, 0f);
							else sBatch.Draw(c.Texture, c.Position, (Rectangle?)null, c.Tint, c.Rotation, c.Origin, c.Scale, c.Effects, 0f);
							drawn++;
						}
						catch (Exception ex) { Log("primitive draw failed: " + ex.Message); }
					}
					i = end;
				}
			}
			catch (Exception ex) { Log("batch submit failed: " + ex.Message); }
			finally { if (batchOpen) { try { sBatch.End(); } catch { } } }
			return batches;
		}

		/// <summary>将捕获的面板命令列表渲染到离屏 RenderTarget，不干扰外层引擎批次。</summary>
		internal static bool RenderCaptureToTarget(List<DrawCommand> commands, RenderTarget2D target, Matrix postMatrix)
		{
			if (commands == null || commands.Count == 0 || target == null || target.IsDisposed || sFlushing) return false;
			GraphicsDevice d = Device;
			if (d == null || d.IsDisposed) return false;
			EnsureResources(d);
			RasterizerState oldRaster = d.RasterizerState;
			BlendState oldBlend = d.BlendState;
			Rectangle oldScissor = d.ScissorRectangle;
			Viewport oldViewport = d.Viewport;
			RenderTargetBinding[] oldBindings = d.GetRenderTargets();
			RenderTarget2D oldTarget = oldBindings != null && oldBindings.Length > 0 ? oldBindings[0].RenderTarget as RenderTarget2D : null;
			bool ok = false;
			try
			{
				d.SetRenderTarget(target);
				d.Clear(Color.Transparent);
				int drawn;
				SubmitCommands(d, commands, postMatrix, out drawn);
				ok = drawn > 0;
			}
			catch (Exception ex) { Log("panel cache render failed: " + ex.Message); }
			finally
			{
				try
				{
					d.SetRenderTarget(oldTarget);
					d.Viewport = oldViewport;
					d.ScissorRectangle = oldScissor;
					d.RasterizerState = oldRaster;
					d.BlendState = oldBlend;
				}
				catch { }
			}
			return ok;
		}

		internal static void AppendCapturedToFrame(List<DrawCommand> commands)
		{
			if (commands != null && commands.Count > 0) sCommands.AddRange(commands);
		}

		internal static void DrawCachedTarget(RenderTarget2D target, float x, float y, float w, float h)
		{
			if (target == null || target.IsDisposed || w <= 0f || h <= 0f) return;
			BeginOperation();
			try
			{
				EnqueueQuad(target, new Vector2(x, y), null, Color.White, 0f, Vector2.Zero,
					new Vector2(w / target.Width, h / target.Height), SpriteEffects.None);
			}
			finally { EndOperation(); }
		}

		private static bool SameGroup(in DrawCommand a, in DrawCommand b)
		{
			if (a.Additive != b.Additive || a.HasClip != b.HasClip || !a.Matrix.Equals(b.Matrix)) return false;
			return !a.HasClip || a.Clip.Equals(b.Clip);
		}

		private static void BeginGroup(GraphicsDevice d, DrawCommand c, Matrix postMatrix)
		{
			Matrix total = c.Matrix * postMatrix;
			Viewport vp = d.Viewport;
			Rectangle r;
			if (c.HasClip)
			{
				Vector2 a = Vector2.Transform(new Vector2(c.Clip.Left, c.Clip.Top), total);
				Vector2 b = Vector2.Transform(new Vector2(c.Clip.Right, c.Clip.Top), total);
				Vector2 cc = Vector2.Transform(new Vector2(c.Clip.Left, c.Clip.Bottom), total);
				Vector2 e = Vector2.Transform(new Vector2(c.Clip.Right, c.Clip.Bottom), total);
				int minX = (int)Math.Floor(Math.Min(Math.Min(a.X, b.X), Math.Min(cc.X, e.X)));
				int maxX = (int)Math.Ceiling(Math.Max(Math.Max(a.X, b.X), Math.Max(cc.X, e.X)));
				int minY = (int)Math.Floor(Math.Min(Math.Min(a.Y, b.Y), Math.Min(cc.Y, e.Y)));
				int maxY = (int)Math.Ceiling(Math.Max(Math.Max(a.Y, b.Y), Math.Max(cc.Y, e.Y)));
				minX = Math.Max(vp.X, minX); minY = Math.Max(vp.Y, minY);
				maxX = Math.Min(vp.X + vp.Width, maxX); maxY = Math.Min(vp.Y + vp.Height, maxY);
				r = new Rectangle(minX, minY, Math.Max(0, maxX - minX), Math.Max(0, maxY - minY));
				if (r.Width == 0 || r.Height == 0) r = new Rectangle(vp.X, vp.Y, 0, 0);
			}
			else r = new Rectangle(vp.X, vp.Y, vp.Width, vp.Height);
			d.ScissorRectangle = r;
			d.RasterizerState = sRasterScissor;
			sBatch.Begin(SpriteSortMode.Deferred, c.Additive ? BlendState.Additive : BlendState.AlphaBlend,
				SamplerState.LinearClamp, null, sRasterScissor, null, total);
		}

		private static void Log(string msg) { ModDiagnostics.Log("Draw", msg); }

		// ---- 基础图元 -----------------------------------------------------------------
		private static void FillRectCore(float x, float y, float w, float h, Color tint)
		{
			if (w <= 0 || h <= 0 || tint.A == 0) return;
			EnqueueQuad(sWhite, new Vector2(x, y), null, tint, 0f, Vector2.Zero, new Vector2(w, h), SpriteEffects.None);
		}

		internal static void FillRect(float x, float y, float w, float h, Color tint)
		{
			if (w <= 0 || h <= 0 || tint.A == 0 || sDepth > 4) return;
			GraphicsDevice d = Device;
			if (d == null || d.IsDisposed) return;
			EnsureResources(d);
			BeginOperation();
			try { FillRectCore(x, y, w, h, tint); }
			finally { EndOperation(); }
		}

		internal static void DrawOutlineRect(float x, float y, float w, float h, Color tint, int thickness = 1)
		{
			if (thickness < 1) thickness = 1;
			if (w <= 0 || h <= 0 || tint.A == 0) return;
			GraphicsDevice d = Device;
			if (d == null || d.IsDisposed) return;
			EnsureResources(d);
			BeginOperation();
			try
			{
				FillRectCore(x, y, w + thickness, thickness, tint);
				FillRectCore(x, y + h, w + thickness, thickness, tint);
				FillRectCore(x, y + thickness, thickness, Math.Max(0, h - thickness), tint);
				FillRectCore(x + w, y + thickness, thickness, Math.Max(0, h - thickness), tint);
			}
			finally { EndOperation(); }
		}

		internal static void DrawThickLine(float x1, float y1, float x2, float y2, int width, Color tint)
		{
			if (width <= 0) return;
			float dx = x2 - x1, dy = y2 - y1;
			float length = (float)Math.Sqrt(dx * dx + dy * dy);
			GraphicsDevice d = Device;
			if (d == null || d.IsDisposed) return;
			EnsureResources(d);
			BeginOperation();
			try
			{
				if (length < 0.001f) { FillRectCore(x1 - width / 2f, y1 - width / 2f, width, width, tint); return; }
				EnqueueQuad(sWhite, new Vector2(x1, y1), null, tint, (float)Math.Atan2(dy, dx),
					new Vector2(0f, 0.5f), new Vector2(length, width), SpriteEffects.None);
			}
			finally { EndOperation(); }
		}

		// ---- 圆角瓦片与柔和纹理 -------------------------------------------------------
		private static Texture2D GetCornerMask(GraphicsDevice d, CornerMaskKey key)
		{
			Texture2D cached;
			if (TryGetCached(sCornerMasks, key, out cached)) return cached;
			int r = key.Radius;
			int w = r, h = r;
			Color[] pixels = new Color[w * h];
			const int Samples = 4;
			float t = key.Thickness;
			for (int y = 0; y < h; y++)
			for (int x = 0; x < w; x++)
			{
				int covered = 0;
				for (int sy = 0; sy < Samples; sy++)
				for (int sx = 0; sx < Samples; sx++)
				{
					float px = x + (sx + 0.5f) / Samples, py = y + (sy + 0.5f) / Samples;
					float dx = px - r, dy = py - r;
					float d2 = dx * dx + dy * dy;
					bool outer = d2 <= (float)r * r + 0.001f;
					if (!outer) continue;
					if (key.Outline)
					{
						float innerRadius = r - t;
						bool inner = innerRadius > 0f && px >= t && py >= t && d2 <= innerRadius * innerRadius + 0.001f;
						if (inner) continue;
					}
					covered++;
				}
				byte a = (byte)(covered * 255 / (Samples * Samples));
				pixels[y * w + x] = new Color(a, a, a, a);
			}
			Texture2D texture = null;
			try
			{
				texture = new Texture2D(d, w, h, false, SurfaceFormat.Color);
				texture.SetData(pixels);
				EvictOldest(sCornerMasks, MaxTexturesPerCache);
				AddCached(sCornerMasks, key, texture);
				return texture;
			}
			catch (Exception ex)
			{
				if (texture != null) { try { texture.Dispose(); } catch { } }
				if (!sShapeMaskFailedLogged) { sShapeMaskFailedLogged = true; Log("rounded corner mask unavailable: " + ex.Message); }
				return null;
			}
		}

		private static void EnqueueCornerTile(Texture2D corner, float x, float y, int r, SpriteEffects fx, Color tint)
		{
			EnqueueQuad(corner, new Vector2(x, y), new Rectangle(0, 0, r, r), tint, 0f, Vector2.Zero, Vector2.One, fx);
		}

		/// <summary>用缓存的圆角半径大小瓦片和纯色边缘四边形绘制圆角矩形/圆角描边。仅在半径过大或纹理创建失败时返回 false，调用方可退回逐行扫描线绘制。</summary>
		internal static bool FillRoundedShape(int x, int y, int w, int h, int radius, int thickness, bool outline, Color tint)
		{
			if (w <= 0 || h <= 0) return true;
			if (tint.A == 0) return true;
			int r = Math.Max(0, Math.Min(radius, Math.Min(w, h) / 2));
			if (outline && thickness * 2 >= Math.Min(w, h)) { outline = false; thickness = 0; }
			if (r == 0)
			{
				if (!outline) { FillRect(x, y, w, h, tint); return true; }
				int rt = Math.Max(1, Math.Min(thickness, Math.Min(w, h) / 2));
				GraphicsDevice d0 = Device;
				if (d0 == null || d0.IsDisposed) return true;
				EnsureResources(d0);
				BeginOperation();
				try
				{
					FillRectCore(x, y, w, rt, tint); FillRectCore(x, y + h - rt, w, rt, tint);
					if (h > 2 * rt) { FillRectCore(x, y + rt, rt, h - 2 * rt, tint); FillRectCore(x + w - rt, y + rt, rt, h - 2 * rt, tint); }
				}
				finally { EndOperation(); }
				return true;
			}
			if (r > MaxCornerRadius) return false;
			GraphicsDevice d = Device;
			if (d == null || d.IsDisposed) return true;
			EnsureResources(d);
			int t = outline ? Math.Max(1, Math.Min(thickness, r)) : 0;
			CornerMaskKey key = new CornerMaskKey { Radius = r, Thickness = t, Outline = outline };
			Texture2D corner = GetCornerMask(d, key);
			if (corner == null) return false;
			BeginOperation();
			try
			{
				SpriteEffects fxH = SpriteEffects.FlipHorizontally, fxV = SpriteEffects.FlipVertically;
				if (!outline)
				{
					if (h > 2 * r) FillRectCore(x, y + r, w, h - 2 * r, tint);
					int topW = w - 2 * r;
					if (topW > 0) { FillRectCore(x + r, y, topW, r, tint); FillRectCore(x + r, y + h - r, topW, r, tint); }
					EnqueueCornerTile(corner, x, y, r, SpriteEffects.None, tint);
					EnqueueCornerTile(corner, x + w - r, y, r, fxH, tint);
					EnqueueCornerTile(corner, x, y + h - r, r, fxV, tint);
					EnqueueCornerTile(corner, x + w - r, y + h - r, r, fxH | fxV, tint);
				}
				else
				{
					int barT = Math.Max(1, Math.Min(thickness, Math.Min(w, h) / 2));
					int topW = w - 2 * r;
					if (topW > 0) { FillRectCore(x + r, y, topW, barT, tint); FillRectCore(x + r, y + h - barT, topW, barT, tint); }
					if (h > 2 * r) { FillRectCore(x, y + r, barT, h - 2 * r, tint); FillRectCore(x + w - barT, y + r, barT, h - 2 * r, tint); }
					EnqueueCornerTile(corner, x, y, r, SpriteEffects.None, tint);
					EnqueueCornerTile(corner, x + w - r, y, r, fxH, tint);
					EnqueueCornerTile(corner, x, y + h - r, r, fxV, tint);
					EnqueueCornerTile(corner, x + w - r, y + h - r, r, fxH | fxV, tint);
				}
				return true;
			}
			finally { EndOperation(); }
		}

		internal static bool DrawGradientRect(int x, int y, int w, int h, Color top, Color bottom, bool horizontal)
		{
			if (w <= 0 || h <= 0) return true;
			GraphicsDevice d = Device;
			if (d == null || d.IsDisposed) return true;
			EnsureResources(d);
			GradientKey key = new GradientKey { Top = top, Bottom = bottom, Horizontal = horizontal };
			Texture2D tex;
			if (!TryGetCached(sGradients, key, out tex))
			{
				const int N = 64;
				try
				{
					Color[] pixels = new Color[N];
					for (int i = 0; i < N; i++)
					{
						float t = (float)i / (N - 1);
						pixels[i] = Color.Lerp(top, bottom, t);
					}
					tex = horizontal ? new Texture2D(d, N, 1, false, SurfaceFormat.Color) : new Texture2D(d, 1, N, false, SurfaceFormat.Color);
					tex.SetData(pixels);
					EvictOldest(sGradients, MaxTexturesPerCache);
					AddCached(sGradients, key, tex);
				}
				catch (Exception ex) { Log("gradient texture unavailable: " + ex.Message); return false; }
			}
			BeginOperation();
			try
			{
				// 缓存的渐变纹理是 Nx1（水平）或 1xN（垂直），并非 1x1：
				// 缩放系数必须把它的纹素尺寸映射到目标矩形的尺寸。
				float sx = (float)w / tex.Width, sy = (float)h / tex.Height;
				EnqueueQuad(tex, new Vector2(x, y), null, Color.White, 0f, Vector2.Zero, new Vector2(sx, sy), SpriteEffects.None);
			}
			finally { EndOperation(); }
			return true;
		}

		private static Texture2D GetShadowTexture(GraphicsDevice d, ShadowKey key)
		{
			Texture2D cached;
			if (TryGetCached(sShadows, key, out cached)) return cached;
			int s = Math.Max(1, key.Spread);
			int size = 2 * s + 2;
			Color[] pixels = new Color[size * size];
			float centerAlpha = Math.Min(255f, key.Alpha * (s + 1) / 4f);
			for (int y = 0; y < size; y++)
			for (int x = 0; x < size; x++)
			{
				float px = x + 0.5f, py = y + 0.5f;
				float dx = Math.Max(0f, Math.Max(s - px, px - (s + 2)));
				float dy = Math.Max(0f, Math.Max(s - py, py - (s + 2)));
				float dist = Math.Max(dx, dy);
				float falloff = Math.Max(0f, 1f - dist / s);
				byte a = (byte)Math.Max(0, Math.Min(255, centerAlpha * falloff));
				// 预乘 alpha 的灰度遮罩（RGB=A=a）；实际投影/光晕颜色由 DrawShadowRect 的 tint 决定。
				// 直接在纹理里写死颜色会破坏可配置性（历史 bug：tint 默认白色时这里变成灰白泛光）。
				pixels[y * size + x] = new Color(a, a, a, a);
			}
			Texture2D texture = null;
			try
			{
				texture = new Texture2D(d, size, size, false, SurfaceFormat.Color);
				texture.SetData(pixels);
				EvictOldest(sShadows, MaxTexturesPerCache);
				AddCached(sShadows, key, texture);
				return texture;
			}
			catch (Exception ex) { if (texture != null) { try { texture.Dispose(); } catch { } } Log("shadow texture unavailable: " + ex.Message); return null; }
		}

		internal static bool DrawShadowRect(int x, int y, int w, int h, int spread, byte alpha, Color color)
		{
			if (w <= 0 || h <= 0 || alpha == 0) return true;
			if (spread <= 0 || spread > MaxShadowSpread) return false;
			GraphicsDevice d = Device;
			if (d == null || d.IsDisposed) return true;
			EnsureResources(d);
			Texture2D tex = GetShadowTexture(d, new ShadowKey { Spread = spread, Alpha = alpha });
			if (tex == null) return false;
			int ox = x - spread, oy = y - spread + spread / 2, ow = w + spread * 2, oh = h + spread * 2;
			int[] dxs = { ox, ox + spread, ox + spread + w, ox + ow };
			int[] dys = { oy, oy + spread, oy + spread + h, oy + oh };
			int[] sxs = { 0, spread, spread + 2, spread * 2 + 2 };
			int[] sys = { 0, spread, spread + 2, spread * 2 + 2 };
			BeginOperation();
			try
			{
				for (int row = 0; row < 3; row++)
				for (int col = 0; col < 3; col++)
				{
					int dw = dxs[col + 1] - dxs[col], dh = dys[row + 1] - dys[row];
					int sw = sxs[col + 1] - sxs[col], sh = sys[row + 1] - sys[row];
					if (dw <= 0 || dh <= 0 || sw <= 0 || sh <= 0) continue;
					EnqueueQuad(tex, new Vector2(dxs[col], dys[row]), new Rectangle(sxs[col], sys[row], sw, sh), new Color(color.R, color.G, color.B, (byte)255),
						0f, Vector2.Zero, new Vector2((float)dw / sw, (float)dh / sh), SpriteEffects.None);
				}
			}
			finally { EndOperation(); }
			return true;
		}

		private static Texture2D GetCircleTexture(GraphicsDevice d, int radius)
		{
			Texture2D cached;
			if (TryGetCached(sCircleMasks, radius, out cached)) return cached;
			int size = radius * 2 + 1;
			Color[] pixels = new Color[size * size];
			const int Samples = 4;
			float diskRadius = radius + 0.25f;
			float center = size * 0.5f;
			for (int y = 0; y < size; y++)
			for (int x = 0; x < size; x++)
			{
				int covered = 0;
				for (int sy = 0; sy < Samples; sy++)
				for (int sx = 0; sx < Samples; sx++)
				{
					float px = x + (sx + 0.5f) / Samples - center;
					float py = y + (sy + 0.5f) / Samples - center;
					if (px * px + py * py <= diskRadius * diskRadius) covered++;
				}
				byte a = (byte)(covered * 255 / (Samples * Samples));
				pixels[y * size + x] = new Color(a, a, a, a);
			}
			Texture2D texture = null;
			try
			{
				texture = new Texture2D(d, size, size, false, SurfaceFormat.Color);
				texture.SetData(pixels);
				EvictOldest(sCircleMasks, 48);
				AddCached(sCircleMasks, radius, texture);
				return texture;
			}
			catch (Exception ex) { if (texture != null) { try { texture.Dispose(); } catch { } } Log("circle texture unavailable: " + ex.Message); return null; }
		}

		internal static bool FillCircle(int cx, int cy, int radius, Color tint)
		{
			if (radius < 0) return true;
			if (radius == 0) { FillRect(cx, cy, 1, 1, tint); return true; }
			if (radius > MaxCircleRadius) return false;
			if (tint.A == 0) return true;
			GraphicsDevice d = Device;
			if (d == null || d.IsDisposed) return true;
			EnsureResources(d);
			Texture2D tex = GetCircleTexture(d, radius);
			if (tex == null) return false;
			BeginOperation();
			try { EnqueueQuad(tex, new Vector2(cx - radius, cy - radius), null, tint, 0f, Vector2.Zero, Vector2.One, SpriteEffects.None); }
			finally { EndOperation(); }
			return true;
		}

		// ---- 美术 ---------------------------------------------------------------------
		private static bool TryResolveArtDraw(string artId, int frameIndex, out ArtDrawInfo info)
		{
			info = null;
			if (string.IsNullOrEmpty(artId)) return false;
			int version = ModArtRegistry.CacheVersion * 397 ^ Lawn.ResourcePacks.ResourcePackManager.Generation;
			if (sArtCacheVersion != version) { sArtFrames.Clear(); sArtCacheVersion = version; }
			string raw = artId.Trim();
			string ownerId = ModContext.CurrentOwnerId ?? "unknown";
			string qualified = raw.IndexOf(':') >= 0 ? raw : ownerId + ":" + raw;
			ArtKey key = new ArtKey { Id = qualified, Frame = frameIndex };
			if (sArtFrames.TryGetValue(key, out info) && info != null && info.Texture != null && !info.Texture.IsDisposed) return true;
			info = null;
			Image img;
			try { img = ModArtRegistry.ResolveImage(artId, frameIndex); }
			catch (Exception ex) { Log("draw failed for " + artId + ": " + ex.Message); return false; }
			if (img == null || img.Texture == null) return false;
			Rectangle src = new Rectangle(img.mS, img.mT, img.mWidth, img.mHeight);
			if (src.Width <= 0 || src.Height <= 0) src = new Rectangle(0, 0, img.Texture.Width, img.Texture.Height);
			info = new ArtDrawInfo { Texture = img.Texture, Source = src, Width = img.mWidth > 0 ? img.mWidth : src.Width, Height = img.mHeight > 0 ? img.mHeight : src.Height };
			if (sArtFrames.Count >= MaxArtFrameEntries) sArtFrames.Clear();
			sArtFrames[key] = info;
			return true;
		}

		internal static bool DrawArt(string artId, int x, int y, SexyColor tint, float rotation, bool mirrorX, bool mirrorY, int frameIndex, int stretchedWidth = 0, int stretchedHeight = 0, bool stretched = false)
		{
			ArtDrawInfo art;
			if (!TryResolveArtDraw(artId, frameIndex, out art)) return false;
			Rectangle src = art.Source;
			Texture2D tex = art.Texture;
			Color color = tint.Color;
			SpriteEffects fx = SpriteEffects.None;
			if (mirrorX) fx |= SpriteEffects.FlipHorizontally;
			if (mirrorY) fx |= SpriteEffects.FlipVertically;
			if (!stretched) stretchedWidth = art.Width;
			if (!stretched) stretchedHeight = art.Height;
			if (stretchedWidth <= 0 || stretchedHeight <= 0) return false;
			GraphicsDevice d = Device;
			if (d == null || d.IsDisposed) return false;
			EnsureResources(d);
			BeginOperation();
			try
			{
				if (rotation == 0f && fx == SpriteEffects.None)
				{
					EnqueueQuad(tex, new Vector2(x, y), src, color, 0f, Vector2.Zero,
						new Vector2((float)stretchedWidth / src.Width, (float)stretchedHeight / src.Height), fx);
				}
				else
				{
					EnqueueQuad(tex, new Vector2(x, y), src, color, rotation, Vector2.Zero,
						stretched ? new Vector2((float)stretchedWidth / src.Width, (float)stretchedHeight / src.Height) : Vector2.One, fx);
				}
				return true;
			}
			catch (Exception ex) { Log("draw failed for " + artId + ": " + ex.Message); return false; }
			finally { EndOperation(); }
		}

		internal static bool IsArt(string artId) { return ModArtRegistry.GetArtById(artId) != null; }

		/// <summary>将原版图集/粒子图像（例如 IMAGE_ALMANAC_CLAY_TABLET）拉伸绘制到逻辑矩形。</summary>
		internal static bool DrawAtlasImageStretched(string imageId, int x, int y, int width, int height, SexyColor tint)
		{
			if (string.IsNullOrEmpty(imageId) || width <= 0 || height <= 0) return false;
			// 与防具/粒子解析同一双来源链：资源包 > MOD 注册图 > AtlasResources 静态字段 > mResourceManager。
			// 部分原版常驻图集（如雷暴雨幕 IMAGE_RAIN）只在 AtlasResources，不在 mResourceManager 命名资源表，因此不能只走 AcquireParticleImage。
			Image img = ModArtRegistry.AcquireImageForOwner(imageId, "pvz");
			if (img == null || img.Texture == null) return false;
			try
			{
				GraphicsDevice d = Device;
				if (d == null || d.IsDisposed) return false;
				EnsureResources(d);
				BeginOperation();
				try
				{
					Rectangle src = new Rectangle(img.mS, img.mT, img.mWidth, img.mHeight);
					if (src.Width <= 0 || src.Height <= 0) src = new Rectangle(0, 0, img.Texture.Width, img.Texture.Height);
					EnqueueQuad(img.Texture, new Vector2(x, y), src, tint.Color, 0f, Vector2.Zero,
						new Vector2((float)width / src.Width, (float)height / src.Height), SpriteEffects.None);
					return true;
				}
				finally { EndOperation(); }
			}
			catch (Exception ex) { Log("atlas image draw failed for " + imageId + ": " + ex.Message); return false; }
			finally { ModArtRegistry.ReleaseParticleImage(img); }
		}

		/// <summary>绘制一张程序化软雾团（中心旋转、非圆形噪声边缘）。tint 为预乘 alpha 颜色；不创建常驻 GPU 状态，仅缓存四张静态噪声贴图。</summary>
		internal static bool DrawSoftFog(float cx, float cy, float width, float height, float rotation, Color tint, int variant)
		{
			if (width <= 0f || height <= 0f || tint.A == 0 || float.IsNaN(cx) || float.IsNaN(cy) || float.IsNaN(width) || float.IsNaN(height) || float.IsNaN(rotation)) return false;
			GraphicsDevice d = Device;
			if (d == null || d.IsDisposed) return false;
			EnsureResources(d);
			Texture2D tex = sFogTextures[((variant % sFogTextures.Length) + sFogTextures.Length) % sFogTextures.Length];
			if (tex == null || tex.IsDisposed) return false;
			BeginOperation();
			try
			{
				EnqueueQuad(tex, new Vector2(cx, cy), null, tint, rotation, new Vector2(tex.Width * 0.5f, tex.Height * 0.5f), new Vector2(width / tex.Width, height / tex.Height), SpriteEffects.None);
				return true;
			}
			catch (Exception ex) { Log("soft fog draw failed: " + ex.Message); return false; }
			finally { EndOperation(); }
		}

		// ---- 粒子 ---------------------------------------------------------------------
		private static void ReleaseParticleLeases()
		{
			if (sParticleDrawCache.Count == 0) return;
			foreach (KeyValuePair<ModParticleEffectDefinition, ParticleDrawInfo> kv in sParticleDrawCache)
			{
				ParticleDrawInfo info = kv.Value;
				if (info != null && info.LeasedImage != null) { try { ModArtRegistry.ReleaseParticleImage(info.LeasedImage); } catch { } info.LeasedImage = null; }
			}
			sParticleDrawCache.Clear();
		}

		private static ParticleDrawInfo ResolveParticleDraw(ModParticleEffectDefinition def)
		{
			ParticleDrawInfo info;
			if (sParticleDrawCache.TryGetValue(def, out info)) return info;
			info = new ParticleDrawInfo();
			try
			{
				if (string.IsNullOrEmpty(def.ImageId))
				{
					info.Texture = sGlow; info.HasSource = false; info.SourceWidth = info.SourceHeight = 64f;
				}
				else
				{
					Image img = ModArtRegistry.ResolveImage(def.ImageId, def.FrameIndex);
					if (img == null) { img = ModArtRegistry.AcquireParticleImage(def.ImageId); if (img != null) info.LeasedImage = img; }
					if (img != null && img.Texture != null)
					{
						info.Texture = img.Texture;
						Rectangle src = new Rectangle(img.mS, img.mT, img.mWidth, img.mHeight);
						if (src.Width <= 0 || src.Height <= 0) src = new Rectangle(0, 0, img.Texture.Width, img.Texture.Height);
						info.HasSource = true; info.Source = src; info.SourceWidth = src.Width; info.SourceHeight = src.Height;
					}
				}
			}
			catch (Exception ex) { Log("effect resolve failed: " + ex.Message); }
			sParticleDrawCache[def] = info;
			return info;
		}

		// 绘制单个已完成模拟的 MOD 粒子。tint 为预乘 alpha 的 Color。
		internal static void DrawEffectParticle(ModParticleEffectDefinition def, float cx, float cy, float size, float rotation, Color tint)
		{
			if (def == null || size <= 0f || sDepth > 4) return;
			GraphicsDevice d = Device;
			if (d == null || d.IsDisposed) return;
			EnsureResources(d);
			ParticleDrawInfo info = ResolveParticleDraw(def);
			if (info == null || info.Texture == null) return;
			EnsureMutableState();
			bool previousAdditive = sState.Additive;
			sState.Additive = def.Additive;
			BeginOperation();
			try
			{
				if (!info.HasSource)
				{
					EnqueueQuad(info.Texture, new Vector2(cx, cy), null, tint, rotation, new Vector2(32f, 32f), new Vector2(size / 64f), SpriteEffects.None);
				}
				else
				{
					EnqueueQuad(info.Texture, new Vector2(cx, cy), info.Source, tint, rotation,
						new Vector2(info.SourceWidth / 2f, info.SourceHeight / 2f),
						new Vector2(size / info.SourceWidth, size / info.SourceHeight), SpriteEffects.None);
				}
			}
			finally
			{
				sState.Additive = previousAdditive;
				EndOperation();
			}
		}

		// ---- 状态 ---------------------------------------------------------------------
		private static void EnsureMutableState()
		{
			if (sState == sInitial) sState = sInitial.Clone();
		}

		internal static void SetAdditiveBlend(bool enabled)
		{
			EnsureMutableState();
			sState.Additive = enabled;
		}

		internal static void SetClipRect(int x, int y, int w, int h)
		{
			EnsureMutableState();
			// 空裁剪区域是“什么都不画”，不能视为无裁剪而放行全部图元。
			if (w <= 0 || h <= 0) { sState.HasClip = true; sState.Clip = Rectangle.Empty; return; }
			sState.HasClip = true;
			sState.Clip = new Rectangle(x, y, w, h);
		}

		internal static void ClearClipRect()
		{
			EnsureMutableState();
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
			else sState = sInitial.Clone();
		}

		internal static void Translate(float dx, float dy)
		{
			EnsureMutableState();
			// 新操作按调用顺序逐层应用（先平移，再围绕平移后的原点缩放），
			// 因此按照 MonoGame 的行向量约定左乘到现有矩阵上。
			sState.Matrix = Matrix.CreateTranslation(dx, dy, 0f) * sState.Matrix;
		}

		internal static void Scale(float sx, float sy)
		{
			EnsureMutableState();
			sState.Matrix = Matrix.CreateScale(sx, sy, 1f) * sState.Matrix;
		}

		internal static void Rotate(float radians)
		{
			EnsureMutableState();
			sState.Matrix = Matrix.CreateRotationZ(radians) * sState.Matrix;
		}

		// ---- 文本辅助：复用引擎的字体管线，确保本地化保持有效 ---------------------------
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

		private static void EnsureMeasureCaches()
		{
			int version = ModFontRegistry.CacheVersion * 397 ^ Lawn.ResourcePacks.ResourcePackManager.Generation;
			if (sMeasureFontVersion == version && sMeasureWidths != null) return;
			sMeasureFontVersion = version;
			sMeasureWidths.Clear();
			sMeasureHeights.Clear();
		}

		private static int MeasureFontWidth(Font font, string text, float scale, string fontKey)
		{
			if (font == null || string.IsNullOrEmpty(text)) return 0;
			EnsureMeasureCaches();
			MeasureKey key = new MeasureKey { FontKey = fontKey ?? "\0default", Text = text, Scale = scale };
			int cached;
			if (sMeasureWidths.TryGetValue(key, out cached)) return cached;
			int value = 0;
			float oldSx = font.mScaleX, oldSy = font.mScaleY;
			try
			{
				font.mScaleX = scale; font.mScaleY = scale;
				value = font.StringWidth(text);
			}
			catch { value = 0; }
			finally { font.mScaleX = oldSx; font.mScaleY = oldSy; }
			if (sMeasureWidths.Count >= MaxMeasureEntries) sMeasureWidths.Clear();
			sMeasureWidths[key] = value;
			return value;
		}

		internal static void DrawText(string text, int x, int y, SexyColor color, DrawStringJustification justification, string fontId, float scale)
		{
			Graphics g = GlobalStaticVars.g;
			if (g == null || text == null) return;
			Font font = ResolveFont(fontId);
			if (font == null) { Log("font not registered: " + fontId); return; }
			EnsureMutableState();
			BeginOperation();
			Lawn.Loc_Font previousLocalizeFont = Lawn.Loc_Font.kArial;
			bool switchedLocalizeFont = false;
			try
			{
				if (GlobalStaticVars.mGlobalContent != null)
				{
					previousLocalizeFont = GlobalStaticVars.mGlobalContent.GetLocalizeFontId();
					if (previousLocalizeFont != Lawn.Loc_Font.kArial)
					{
						GlobalStaticVars.mGlobalContent.SetLocalizeFont(Lawn.Loc_Font.kArial);
						switchedLocalizeFont = true;
					}
				}
				string translated = TodStringFile.TodStringTranslate(text);
				int width = MeasureFontWidth(font, translated, scale, fontId);
				int drawX = x;
				if (justification == DrawStringJustification.DS_ALIGN_RIGHT || justification == DrawStringJustification.DS_ALIGN_RIGHT_VERTICAL_MIDDLE) drawX -= width;
				else if (justification == DrawStringJustification.DS_ALIGN_CENTER || justification == DrawStringJustification.DS_ALIGN_CENTER_VERTICAL_MIDDLE) drawX -= width / 2;
				EnqueueText(font, translated, drawX, y, color.Color, scale);
			}
			catch (Exception ex) { Log("text draw failed: " + ex.Message); }
			finally
			{
				if (switchedLocalizeFont) { try { GlobalStaticVars.mGlobalContent.SetLocalizeFont(previousLocalizeFont); } catch { } }
				EndOperation();
			}
		}

		internal static void DrawTextOutlined(string text, int x, int y, SexyColor color, DrawStringJustification justification, string fontId)
		{
			if (text == null) return;
			BeginOperation();
			try
			{
				SexyColor outline = new SexyColor(0, 0, 0, 255);
				DrawText(text, x - 1, y - 1, outline, justification, fontId, 1f);
				DrawText(text, x + 1, y - 1, outline, justification, fontId, 1f);
				DrawText(text, x - 1, y + 1, outline, justification, fontId, 1f);
				DrawText(text, x + 1, y + 1, outline, justification, fontId, 1f);
				DrawText(text, x, y, color, justification, fontId, 1f);
			}
			finally { EndOperation(); }
		}

		internal static int MeasureTextWidth(string text, string fontId)
		{
			if (text == null) return 0;
			Font f = ResolveFont(fontId);
			if (f == null) return 0;
			try { return MeasureFontWidth(f, text, 1f, fontId); } catch { return 0; }
		}

		internal static int MeasureTextHeight(string fontId)
		{
			EnsureMeasureCaches();
			string key = fontId ?? "\0default";
			int cached;
			if (sMeasureHeights.TryGetValue(key, out cached)) return cached;
			Font f = ResolveFont(fontId);
			int value = 0;
			if (f != null) { try { value = f.GetHeight(); } catch { value = 0; } }
			if (sMeasureHeights.Count >= 256) sMeasureHeights.Clear();
			sMeasureHeights[key] = value;
			return value;
		}
	}
}
