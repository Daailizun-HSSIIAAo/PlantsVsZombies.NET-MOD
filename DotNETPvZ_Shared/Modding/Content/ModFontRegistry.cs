using System;
using System.Collections.Generic;
using System.IO;
using System.Runtime.InteropServices;
using Microsoft.Xna.Framework;
using Microsoft.Xna.Framework.Content;
using Microsoft.Xna.Framework.Graphics;
using Sexy;
using StbTrueTypeSharp;

namespace Lawn.Modding
{
	public enum ModFontKind
	{
		TrueType = 0,
		SpriteFontXnb = 1
	}

	/// <summary>MOD 字体定义：路线A=预编译 SpriteFont XNB，路线B=运行时 TrueType/OpenType (TTF/OTF) 栅格化。</summary>
	public sealed class ModFontDefinition
	{
		public string OwnerId = string.Empty;
		public bool IsActive { get; internal set; }
		public string Id = string.Empty;
		public string NamespacedId = string.Empty;
		public string Name = string.Empty;
		public ModFontKind Kind;
		/// <summary>相对 Mods/&lt;owner&gt;/art/fonts/ 的路径。</summary>
		public string Path = string.Empty;
		/// <summary>TrueType 路线像素高度；SpriteFont XNB 忽略。</summary>
		public float SizePx = 32f;
	}

	/// <summary>字体注册表（owner 隔离 + 懒加载 + 卸载释放）。供 ModDrawApi.DrawText/MeasureText 与 ModReanimFrame.FontId 共用。</summary>
	public static class ModFontRegistry
	{
		private const int MaxFontFileBytes = 32 * 1024 * 1024;
		private const string FontFolder = "art/fonts/";

		private sealed class Entry
		{
			internal ModFontDefinition Def;
			internal string FullPath;
			internal IModFontRenderer Renderer;
			internal Font Wrapper;
			internal bool Attempted;
		}

		private static readonly object sLock = new object();
		private static readonly Dictionary<string, Entry> sEntries = new Dictionary<string, Entry>(StringComparer.OrdinalIgnoreCase);
		private static int sCacheVersion;
		internal static int CacheVersion { get { return sCacheVersion; } }
		private static string Owner { get { string o = ModContext.CurrentOwnerId; return string.IsNullOrEmpty(o) ? "unknown" : o; } }

		private static void Log(string msg) { ModDiagnostics.Log("Font", msg); }

		private static string Key(string theId)
		{
			if (string.IsNullOrEmpty(theId)) return string.Empty;
			theId = theId.Trim();
			return theId.IndexOf(':') >= 0 ? theId : Owner + ":" + theId;
		}

		private static bool NormalizeId(string theInput, out string theOwner, out string theLocal)
		{
			theOwner = Owner; theLocal = (theInput ?? string.Empty).Trim();
			int colon = theLocal.IndexOf(':');
			if (colon > 0)
			{
				theOwner = theLocal.Substring(0, colon).Trim();
				theLocal = theLocal.Substring(colon + 1).Trim();
			}
			if (theOwner.Length == 0 || theOwner == "." || theOwner == ".." || theOwner.IndexOfAny(new[] { '/', '\\' }) >= 0) return false;
			if (theLocal.Length == 0 || theLocal.IndexOf(':') >= 0 || theLocal.StartsWith(".", StringComparison.Ordinal)) return false;
			return true;
		}

		private static void ValidateHeader(string theFullPath, ModFontKind theKind)
		{
			if (!File.Exists(theFullPath)) throw new ArgumentException("Font file not found");
			FileInfo fi = new FileInfo(theFullPath);
			if (fi.Length <= 0 || fi.Length > MaxFontFileBytes) throw new ArgumentException("Font file is empty or exceeds 32MB: " + fi.Length);
			byte[] head = new byte[4];
			using (FileStream fs = File.OpenRead(theFullPath)) { if (fs.Read(head, 0, 4) != 4) throw new ArgumentException("Font file is too short"); }
			if (theKind == ModFontKind.SpriteFontXnb)
			{
				if (head[0] != (byte)'X' || head[1] != (byte)'N' || head[2] != (byte)'B') throw new ArgumentException("Font XNB magic is invalid (expected XNB)");
				return;
			}
			bool ok = (head[0] == 0x00 && head[1] == 0x01 && head[2] == 0x00 && head[3] == 0x00)
				|| (head[0] == (byte)'t' && head[1] == (byte)'r' && head[2] == (byte)'u' && head[3] == (byte)'e')
				|| (head[0] == (byte)'O' && head[1] == (byte)'T' && head[2] == (byte)'T' && head[3] == (byte)'O')
				|| (head[0] == (byte)'t' && head[1] == (byte)'y' && head[2] == (byte)'p' && head[3] == (byte)'1');
			if (!ok) throw new ArgumentException("Unsupported font file: expected TTF/OTF sfnt header");
		}

		private static ModFontDefinition RegisterFile(string theKindOrPath, string theFileName, string theFontId, float theSizePx, ModFontKind theKind, bool theDryRun)
		{
			if (string.IsNullOrWhiteSpace(theFileName)) throw new ArgumentException("Font file path is required");
			string owner;
			string rawId = string.IsNullOrEmpty(theFontId) ? System.IO.Path.GetFileNameWithoutExtension(theFileName) : theFontId;
			string local;
			if (!NormalizeId(rawId, out owner, out local)) throw new ArgumentException("Font Id must be a valid owner:local or local name");
			if (theKind == ModFontKind.TrueType && (float.IsNaN(theSizePx) || float.IsInfinity(theSizePx) || theSizePx < 6f || theSizePx > 256f)) throw new ArgumentException("Font SizePx must be finite and in [6,256]");
			string normalized = theFileName.Trim().Replace('\\', '/');
			string full = ModResourceGuard.ResolveInside(owner, "fonts", normalized);
			string ext = System.IO.Path.GetExtension(normalized).ToLowerInvariant();
			if (theKind == ModFontKind.SpriteFontXnb && ext != ".xnb") throw new ArgumentException("SpriteFont route requires .xnb");
			if (theKind == ModFontKind.TrueType && ext != ".ttf" && ext != ".otf") throw new ArgumentException("TrueType route requires .ttf or .otf");
			ValidateHeader(full, theKind);
			ModFontDefinition def = new ModFontDefinition
			{
				OwnerId = owner, Id = local, NamespacedId = owner + ":" + local, Name = local, Kind = theKind,
				Path = normalized, SizePx = theSizePx, IsActive = !theDryRun
			};
			if (theDryRun) return def;
			lock (sLock)
			{
				Entry old;
				if (sEntries.TryGetValue(def.NamespacedId, out old)) { RemoveEntryLocked(old); }
				Entry entry = new Entry { Def = def, FullPath = full };
				sEntries[def.NamespacedId] = entry;
				sCacheVersion++;
			}
			Log("registered font " + def.NamespacedId + " kind=" + theKind + " file=" + normalized + (theKind == ModFontKind.TrueType ? " size=" + theSizePx : string.Empty));
			return def;
		}

		/// <summary>注册已编译 SpriteFont .xnb（相对 Mods/&lt;owner&gt;/art/fonts/）。</summary>
		public static ModFontDefinition RegisterFontFromXnb(string theFileName, string theFontId = null, bool dryRun = false)
		{
			return RegisterFile(null, theFileName, theFontId, 0f, ModFontKind.SpriteFontXnb, dryRun);
		}

		/// <summary>注册 TTF/OTF 并在绘制时用 StbTrueType 动态栅格化（默认 32px；相对 Mods/&lt;owner&gt;/art/fonts/）。</summary>
		public static ModFontDefinition RegisterFontFromTrueType(string theFileName, string theFontId = null, float sizePx = 32f, bool dryRun = false)
		{
			return RegisterFile(null, theFileName, theFontId, sizePx, ModFontKind.TrueType, dryRun);
		}

		/// <summary>扫描 Mods/&lt;owner&gt;/art/fonts/ 顶层 *.xnb / *.ttf / *.otf；TTF/OTF 使用 theTrueTypeSize 像素高度。</summary>
		public static ModFontDefinition[] LoadFontFiles(bool dryRun = false, float theTrueTypeSize = 32f)
		{
			string owner = Owner;
			string folder;
			try { folder = System.IO.Path.GetDirectoryName(ModResourceGuard.ResolveInside(owner, "fonts", "probe.ttf")); }
			catch (Exception ex) { throw new ArgumentException("Font: invalid current MOD owner: " + ex.Message, ex); }
			if (!Directory.Exists(folder)) return new ModFontDefinition[0];
			string[] files;
			try { files = Directory.GetFiles(folder, "*", SearchOption.TopDirectoryOnly); }
			catch (Exception ex) { throw new ArgumentException("Font: cannot enumerate art/fonts: " + ex.Message, ex); }
			Array.Sort(files, StringComparer.OrdinalIgnoreCase);
			List<ModFontDefinition> result = new List<ModFontDefinition>();
			for (int i = 0; i < files.Length; i++)
			{
				string name = System.IO.Path.GetFileName(files[i]);
				string ext = System.IO.Path.GetExtension(name).ToLowerInvariant();
				if (ext == ".xnb") result.Add(RegisterFile(null, name, null, 0f, ModFontKind.SpriteFontXnb, dryRun));
				else if (ext == ".ttf" || ext == ".otf") result.Add(RegisterFile(null, name, null, theTrueTypeSize, ModFontKind.TrueType, dryRun));
			}
			return result.ToArray();
		}

		public static ModFontDefinition GetFontDefinition(string theFontId)
		{
			ModFontDefinition def; return TryGetFontDefinition(theFontId, out def) ? def : null;
		}

		public static bool TryGetFontDefinition(string theFontId, out ModFontDefinition theDef)
		{
			theDef = null;
			string key = Key(theFontId);
			if (key.Length == 0) return false;
			lock (sLock)
			{
				Entry e;
				if (!sEntries.TryGetValue(key, out e) || e == null) return false;
				theDef = e.Def; return true;
			}
		}

		public static ModFontDefinition[] GetFontDefinitions()
		{
			lock (sLock)
			{
				List<ModFontDefinition> list = new List<ModFontDefinition>();
				foreach (Entry e in sEntries.Values) if (e != null && e.Def != null && e.Def.IsActive) list.Add(e.Def);
				return list.ToArray();
			}
		}

		private static void RemoveEntryLocked(Entry theEntry)
		{
			if (theEntry == null) return;
			sCacheVersion++;
			if (theEntry.Def != null) theEntry.Def.IsActive = false;
			IModFontRenderer r = theEntry.Renderer;
			theEntry.Renderer = null; theEntry.Wrapper = null;
			if (r != null) { try { r.Dispose(); } catch (Exception ex) { Log("dispose failed: " + ex.Message); } }
		}

		public static bool UnregisterFont(string theFontId)
		{
			string key = Key(theFontId);
			if (key.Length == 0) return false;
			lock (sLock)
			{
				Entry e;
				if (!sEntries.TryGetValue(key, out e)) return false;
				sEntries.Remove(key); RemoveEntryLocked(e); return true;
			}
		}

		public static void RemoveFontsByOwner(string theOwnerId)
		{
			if (string.IsNullOrEmpty(theOwnerId)) return;
			lock (sLock)
			{
				List<string> keys = new List<string>();
				foreach (KeyValuePair<string, Entry> kv in sEntries) if (kv.Value != null && kv.Value.Def != null && string.Equals(kv.Value.Def.OwnerId, theOwnerId, StringComparison.OrdinalIgnoreCase)) keys.Add(kv.Key);
				for (int i = 0; i < keys.Count; i++) { Entry e = sEntries[keys[i]]; sEntries.Remove(keys[i]); RemoveEntryLocked(e); }
			}
		}

		internal static Font ResolveFont(string theFontId)
		{
			string key = Key(theFontId);
			if (key.Length == 0) return null;
			// 资源包可覆盖 MOD 字体：逻辑 Id = <owner>:font/<localId>
			Font packFont;
			if (Lawn.ResourcePacks.ResourcePackManager.TryGetFont(key.Replace(":", ":font/"), out packFont) && packFont != null) return packFont;
			Entry entry;
			lock (sLock)
			{
				if (!sEntries.TryGetValue(key, out entry) || entry == null) return null;
				if (!entry.Attempted)
				{
					entry.Attempted = true;
					try
					{
						if (entry.Def.Kind == ModFontKind.SpriteFontXnb)
						{
							ContentManager cm = new ContentManager(SexyAppBase.XnaGame.Services);
							cm.RootDirectory = System.IO.Path.GetDirectoryName(entry.FullPath);
							SpriteFont sf = cm.Load<SpriteFont>(System.IO.Path.GetFileNameWithoutExtension(entry.FullPath));
							entry.Renderer = new ModSpriteFontRenderer(sf, cm, entry.Def);
						}
						else
						{
							entry.Renderer = new ModTrueTypeRenderer(File.ReadAllBytes(entry.FullPath), entry.Def.SizePx, entry.Def);
						}
						Log("loaded font " + entry.Def.NamespacedId + " kind=" + entry.Def.Kind);
					}
					catch (Exception ex)
					{
						entry.Renderer = null;
						Log("failed to load font " + entry.Def.NamespacedId + " (" + entry.Def.Path + "): " + ex.Message);
						return null;
					}
				}
				if (entry.Renderer == null) return null;
				if (entry.Wrapper == null)
				{
					entry.Wrapper = new Sexy.Font();
					entry.Wrapper.mModRenderer = entry.Renderer;
					// 原版 Sexy.Font.mAscent 为负的上升高度（见 ResourceManager 读取 <Ascent> 时取负）；按钮/对话框用 GetAscent() 参与居中，必须保持同一符号语义。
					entry.Wrapper.mAscent = -entry.Renderer.GetAscent(1f);
				}
				return entry.Wrapper;
			}
		}

		/// <summary>资源包字体工厂：TTF/OTF 字节走动态栅格化；XNB 从已落盘的缓存路径加载 SpriteFont。</summary>
		internal static Font CreatePackFont(string theLogicalId, ModFontKind theKind, byte[] theBytes, string theXnbPath, float theSizePx)
		{
			try
			{
				ModFontDefinition def = new ModFontDefinition { OwnerId = "resourcepack", Id = theLogicalId, NamespacedId = theLogicalId, Name = theLogicalId, Kind = theKind, SizePx = theSizePx, IsActive = true };
				IModFontRenderer renderer;
				if (theKind == ModFontKind.SpriteFontXnb)
				{
					ContentManager cm = new ContentManager(SexyAppBase.XnaGame.Services);
					cm.RootDirectory = System.IO.Path.GetDirectoryName(theXnbPath);
					SpriteFont sf = cm.Load<SpriteFont>(System.IO.Path.GetFileNameWithoutExtension(theXnbPath));
					renderer = new ModSpriteFontRenderer(sf, cm, def);
				}
				else
				{
					renderer = new ModTrueTypeRenderer(theBytes, theSizePx, def);
				}
				Font wrapper = new Sexy.Font();
				wrapper.mModRenderer = renderer;
				// 与原始 SpriteFont 包装字体一致：mAscent 存负的 ascend，GetAscent() 返回负值供 GameButton/LawnDialog 定位；TTF 内部基线仍用 renderer.mAscent 正值。
				wrapper.mAscent = -renderer.GetAscent(1f);
				sCacheVersion++;
				return wrapper;
			}
			catch (Exception ex) { Log("pack font load failed " + theLogicalId + ": " + ex.Message); return null; }
		}

		private sealed class ModSpriteFontRenderer : IModFontRenderer
		{
			private readonly SpriteFont mSpriteFont;
			private readonly ContentManager mManager;
			private readonly ModFontDefinition mDef;
			private bool mDisposed;

			internal ModSpriteFontRenderer(SpriteFont theSpriteFont, ContentManager theManager, ModFontDefinition theDef)
			{
				this.mSpriteFont = theSpriteFont; this.mManager = theManager; this.mDef = theDef;
			}

			public Vector2 MeasureString(string theText, float theScaleX, float theScaleY)
			{
				if (this.mDisposed || this.mSpriteFont == null || string.IsNullOrEmpty(theText)) return Vector2.Zero;
				try { Vector2 v = this.mSpriteFont.MeasureString(theText); return new Vector2(v.X * theScaleX, v.Y * theScaleY); }
				catch { return Vector2.Zero; }
			}

			public void DrawString(Graphics g, int theX, int theY, string theText, Color theColor, float theScaleX, float theScaleY)
			{
				if (this.mDisposed || g == null || this.mSpriteFont == null || string.IsNullOrEmpty(theText) || theColor.A == 0) return;
				bool clipped = false;
				try
				{
					g.EndDrawImageTransformed();
					g.HardwareClip();
					clipped = true;
					this.DrawString(Graphics.spriteBatch, theX, theY, theText, theColor, theScaleX, theScaleY);
				}
				catch (Exception ex) { ModDiagnostics.Log("Font", "SpriteFont draw failed: " + ex.Message); }
				finally { if (clipped) { try { g.EndHardwareClip(); } catch { } } }
			}

			public void DrawString(SpriteBatch batch, int theX, int theY, string theText, Color theColor, float theScaleX, float theScaleY)
			{
				if (this.mDisposed || batch == null || this.mSpriteFont == null || string.IsNullOrEmpty(theText) || theColor.A == 0) return;
				batch.DrawString(this.mSpriteFont, theText, new Vector2(theX, theY), theColor, 0f, Vector2.Zero, new Vector2(theScaleX, theScaleY), SpriteEffects.None, 0f);
			}

			public float GetLineHeight(float theScaleY) { return this.mSpriteFont != null ? this.mSpriteFont.LineSpacing * theScaleY : 0f; }
			public int GetAscent(float theScaleY) { return this.mSpriteFont != null ? (int)Math.Ceiling((double)(this.mSpriteFont.LineSpacing * theScaleY)) : 0; }
			public void Dispose()
			{
				if (this.mDisposed) return;
				this.mDisposed = true;
				try { if (this.mManager != null) this.mManager.Dispose(); } catch { }
			}
		}

		private sealed class ModTrueTypeRenderer : IModFontRenderer
		{
			private const int AtlasSize = 1024;
			private const int MaxAtlasPages = 8;
			private sealed class Page { internal Texture2D Texture; internal int PenX, PenY, RowHeight; }
			private sealed class Glyph
			{
				internal int Code;
				internal bool MetricsReady, BitmapAttempted, BitmapReady;
				internal bool IsWhitespace;
				internal float Advance;
				internal int XOff, YOff, W, H;
				internal Page Page;
				internal Rectangle Src;
			}
			private sealed class LayoutGlyph { internal Glyph Glyph; internal float X; internal int Line; }
			private sealed class TextLayout { internal LayoutGlyph[] Glyphs; internal float MaxWidth; internal int Lines; }
			private const int MaxLayoutEntries = 512;

			private readonly ModFontDefinition mDef;
			private readonly StbTrueTypeSharp.StbTrueType.stbtt_fontinfo mFont;
			private readonly float mScale;
			private readonly float mAscent;
			private readonly float mLineHeight;
			private readonly Dictionary<int, Glyph> mGlyphs = new Dictionary<int, Glyph>();
			private readonly Dictionary<string, TextLayout> mLayouts = new Dictionary<string, TextLayout>(StringComparer.Ordinal);
			private readonly List<Page> mPages = new List<Page>();
			private bool mDisposed;
			private bool mAtlasFullLogged;

			internal unsafe ModTrueTypeRenderer(byte[] theTtf, float theSizePx, ModFontDefinition theDef)
			{
				this.mDef = theDef;
				this.mFont = StbTrueType.CreateFont(theTtf, 0);
				if (this.mFont == null) throw new ArgumentException("StbTrueType failed to parse the font");
				this.mScale = StbTrueType.stbtt_ScaleForPixelHeight(this.mFont, theSizePx);
				int ascent, descent, lineGap;
				StbTrueType.stbtt_GetFontVMetrics(this.mFont, &ascent, &descent, &lineGap);
				this.mAscent = Math.Max(1f, ascent * this.mScale);
				this.mLineHeight = Math.Max(1f, (ascent - descent + Math.Max(0, lineGap)) * this.mScale);
			}

			private unsafe void EnsureMetrics(Glyph theGlyph)
			{
				if (theGlyph.MetricsReady) return;
				int adv, lsb;
				StbTrueType.stbtt_GetCodepointHMetrics(this.mFont, theGlyph.Code, &adv, &lsb);
				theGlyph.Advance = adv * this.mScale;
				theGlyph.IsWhitespace = theGlyph.Code == ' ' || theGlyph.Code == '\t' || char.IsWhiteSpace((char)theGlyph.Code);
				theGlyph.MetricsReady = true;
			}

			private unsafe float Kerning(int thePrev, int theCode)
			{
				if (thePrev == 0 || theCode == 0) return 0f;
				try { return StbTrueType.stbtt_GetCodepointKernAdvance(this.mFont, thePrev, theCode) * this.mScale; }
				catch { return 0f; }
			}

			private Glyph GetGlyph(int theCode)
			{
				Glyph glyph;
				if (!this.mGlyphs.TryGetValue(theCode, out glyph))
				{
					glyph = new Glyph { Code = theCode };
					this.mGlyphs[theCode] = glyph;
				}
				this.EnsureMetrics(glyph);
				return glyph;
			}

			private TextLayout GetLayout(string theText)
			{
				TextLayout cached;
				if (this.mLayouts.TryGetValue(theText, out cached)) return cached;
				List<LayoutGlyph> glyphs = new List<LayoutGlyph>(theText.Length);
				float penX = 0f, maxX = 0f;
				int line = 0, prev = 0;
				for (int i = 0; i < theText.Length; i++)
				{
					char c = theText[i];
					if (c == '\r') continue;
					if (c == '\n')
					{
						if (penX > maxX) maxX = penX;
						penX = 0f; line++; prev = 0; continue;
					}
					Glyph glyph = this.GetGlyph(c);
					float kern = this.Kerning(prev, c);
					if (kern != 0f) penX += kern;
					glyphs.Add(new LayoutGlyph { Glyph = glyph, X = penX, Line = line });
					penX += glyph.Advance;
					prev = c;
				}
				if (penX > maxX) maxX = penX;
				TextLayout layout = new TextLayout { Glyphs = glyphs.ToArray(), MaxWidth = maxX, Lines = line + 1 };
				if (this.mLayouts.Count >= MaxLayoutEntries) this.mLayouts.Clear();
				this.mLayouts[theText] = layout;
				return layout;
			}

			private unsafe bool TryRasterize(Glyph theGlyph)
			{
				if (theGlyph.BitmapAttempted) return theGlyph.BitmapReady;
				theGlyph.BitmapAttempted = true;
				if (this.mDisposed || theGlyph.IsWhitespace) return false;
				int w = 0, h = 0, xoff = 0, yoff = 0;
				byte* bmp = null;
				try
				{
					bmp = StbTrueType.stbtt_GetCodepointBitmap(this.mFont, 0f, this.mScale, theGlyph.Code, &w, &h, &xoff, &yoff);
					if (bmp == null || w <= 0 || h <= 0) return false;
					if (w > AtlasSize - 2 || h > AtlasSize - 2) return false;
					byte[] alpha = new byte[w * h];
					Marshal.Copy((IntPtr)bmp, alpha, 0, alpha.Length);
					Color[] pixels = new Color[w * h];
					for (int i = 0; i < alpha.Length; i++) { byte a = alpha[i]; pixels[i] = new Color(a, a, a, a); }
					Page page = this.AllocateRect(w, h, out theGlyph.Src);
					if (page == null) return false;
					page.Texture.SetData(0, theGlyph.Src, pixels, 0, pixels.Length);
					theGlyph.Page = page; theGlyph.XOff = xoff; theGlyph.YOff = yoff; theGlyph.W = w; theGlyph.H = h; theGlyph.BitmapReady = true;
					return true;
				}
				catch (Exception ex)
				{
					if (!this.mAtlasFullLogged) { this.mAtlasFullLogged = true; ModDiagnostics.Log("Font", "glyph raster failed for " + this.mDef.NamespacedId + ": " + ex.Message); }
					return false;
				}
				finally
				{
					if (bmp != null) { try { StbTrueType.stbtt_FreeBitmap(bmp, null); } catch { } }
				}
			}

			private Page AllocateRect(int w, int h, out Rectangle theRect)
			{
				theRect = default(Rectangle);
				for (int i = 0; i < this.mPages.Count; i++)
				{
					Page p = this.mPages[i];
					if (p.PenX + w + 1 > AtlasSize) { p.PenX = 0; p.PenY += p.RowHeight + 1; p.RowHeight = 0; }
					if (p.PenY + h + 1 > AtlasSize) continue;
					theRect = new Rectangle(p.PenX, p.PenY, w, h);
					p.PenX += w + 1; if (h > p.RowHeight) p.RowHeight = h;
					return p;
				}
				if (this.mPages.Count >= MaxAtlasPages)
				{
					if (!this.mAtlasFullLogged) { this.mAtlasFullLogged = true; ModDiagnostics.Log("Font", "atlas pages exhausted for " + this.mDef.NamespacedId); }
					return null;
				}
				GraphicsDevice device = GlobalStaticVars.g != null ? GlobalStaticVars.g.GraphicsDevice : null;
				if (device == null) return null;
				Page np = new Page { Texture = new Texture2D(device, AtlasSize, AtlasSize, false, SurfaceFormat.Color) };
				this.mPages.Add(np);
				if (np.PenX + w + 1 > AtlasSize) { np.PenX = 0; np.PenY += np.RowHeight + 1; np.RowHeight = 0; }
				if (np.PenY + h + 1 > AtlasSize) return null;
				theRect = new Rectangle(np.PenX, np.PenY, w, h);
				np.PenX += w + 1; np.RowHeight = h;
				return np;
			}

			public Vector2 MeasureString(string theText, float theScaleX, float theScaleY)
			{
				if (this.mDisposed || string.IsNullOrEmpty(theText)) return Vector2.Zero;
				TextLayout layout = this.GetLayout(theText);
				return new Vector2(layout.MaxWidth * theScaleX, this.mLineHeight * theScaleY * layout.Lines);
			}

			public void DrawString(Graphics g, int theX, int theY, string theText, Color theColor, float theScaleX, float theScaleY)
			{
				if (this.mDisposed || g == null || string.IsNullOrEmpty(theText) || theColor.A == 0) return;
				bool clipped = false;
				try
				{
					g.EndDrawImageTransformed();
					// 与原版 Font.DrawString 的本地化绘制路径一致：启用硬件裁剪，避免界面外/被遮挡文本（如主菜单右侧隐藏分类标签）泄漏绘制。
					g.HardwareClip();
					clipped = true;
					this.DrawString(Graphics.spriteBatch, theX, theY, theText, theColor, theScaleX, theScaleY);
				}
				catch (Exception ex)
				{
					if (!this.mAtlasFullLogged) { this.mAtlasFullLogged = true; ModDiagnostics.Log("Font", "draw failed for " + this.mDef.NamespacedId + ": " + ex.Message); }
				}
				finally { if (clipped) { try { g.EndHardwareClip(); } catch { } } }
			}

			public void DrawString(SpriteBatch batch, int theX, int theY, string theText, Color theColor, float theScaleX, float theScaleY)
			{
				if (this.mDisposed || batch == null || string.IsNullOrEmpty(theText) || theColor.A == 0) return;
				try
				{
					TextLayout layout = this.GetLayout(theText);
					float baseline = (float)theY + this.mAscent * theScaleY;
					LayoutGlyph[] glyphs = layout.Glyphs;
					for (int i = 0; i < glyphs.Length; i++)
					{
						LayoutGlyph entry = glyphs[i];
						Glyph glyph = entry.Glyph;
						if (this.TryRasterize(glyph) && glyph.Page != null && glyph.Page.Texture != null)
						{
							Vector2 pos = new Vector2(theX + entry.X * theScaleX + glyph.XOff * theScaleX, baseline + entry.Line * this.mLineHeight * theScaleY + glyph.YOff * theScaleY);
							batch.Draw(glyph.Page.Texture, pos, glyph.Src, theColor, 0f, Vector2.Zero, new Vector2(theScaleX, theScaleY), SpriteEffects.None, 0f);
						}
					}
				}
				catch (Exception ex)
				{
					if (!this.mAtlasFullLogged) { this.mAtlasFullLogged = true; ModDiagnostics.Log("Font", "draw failed for " + this.mDef.NamespacedId + ": " + ex.Message); }
				}
			}

			public float GetLineHeight(float theScaleY) { return this.mLineHeight * theScaleY; }
			public int GetAscent(float theScaleY) { return (int)Math.Ceiling((double)(this.mAscent * theScaleY)); }

			public void Dispose()
			{
				if (this.mDisposed) return;
				this.mDisposed = true;
				for (int i = 0; i < this.mPages.Count; i++) { try { this.mPages[i].Texture.Dispose(); } catch { } }
				this.mPages.Clear(); this.mGlyphs.Clear(); this.mLayouts.Clear();
				try { this.mFont.Dispose(); } catch { }
			}
		}
	}
}
