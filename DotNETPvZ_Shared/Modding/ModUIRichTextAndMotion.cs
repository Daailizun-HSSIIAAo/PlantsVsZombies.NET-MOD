using System;
using System.Collections.Generic;
using System.Globalization;
using System.Runtime.InteropServices;
using Sexy;
using Sexy.TodLib;

namespace Lawn.Modding
{
	/// <summary>文本剪贴板：桌面 Windows 尝试系统剪贴板，Android/不可用时退回进程内文本缓冲。</summary>
	public static class ModClipboard
	{
		private static string sFallback = string.Empty;
		public static string GetText()
		{
#if !ANDROID
			try { if (OperatingSystemIsWindows()) { if (OpenClipboard(IntPtr.Zero)) { try { IntPtr h = GetClipboardData(13); if (h != IntPtr.Zero) { IntPtr p = GlobalLock(h); if (p != IntPtr.Zero) { try { string s = Marshal.PtrToStringUni(p); if (s != null) { sFallback = s; return s; } } finally { GlobalUnlock(h); } } } } finally { CloseClipboard(); } } } }
			catch { }
#endif
			return sFallback;
		}
		public static void SetText(string text)
		{
			text = text ?? string.Empty; sFallback = text;
#if !ANDROID
			try
			{
				if (OperatingSystemIsWindows() && OpenClipboard(IntPtr.Zero))
				{
					try
					{
						EmptyClipboard(); int bytes = (text.Length + 1) * 2; IntPtr mem = GlobalAlloc(0x0002, (UIntPtr)bytes);
						if (mem != IntPtr.Zero)
						{
							IntPtr ptr = GlobalLock(mem);
							if (ptr != IntPtr.Zero) { try { Marshal.Copy(text.ToCharArray(), 0, ptr, text.Length); Marshal.WriteInt16(ptr, text.Length * 2, 0); } finally { GlobalUnlock(mem); } if (SetClipboardData(13, mem) == IntPtr.Zero) GlobalFree(mem); }
							else GlobalFree(mem);
						}
					}
					finally { CloseClipboard(); }
				}
			}
			catch { }
#endif
		}
#if !ANDROID
		private static bool OperatingSystemIsWindows() { return Environment.OSVersion.Platform == PlatformID.Win32NT; }
		[DllImport("user32.dll", SetLastError = true)] private static extern bool OpenClipboard(IntPtr hWndNewOwner);
		[DllImport("user32.dll")] private static extern bool CloseClipboard();
		[DllImport("user32.dll")] private static extern bool EmptyClipboard();
		[DllImport("user32.dll")] private static extern IntPtr GetClipboardData(uint uFormat);
		[DllImport("user32.dll")] private static extern IntPtr SetClipboardData(uint uFormat, IntPtr hMem);
		[DllImport("kernel32.dll")] private static extern IntPtr GlobalAlloc(uint uFlags, UIntPtr dwBytes);
		[DllImport("kernel32.dll")] private static extern IntPtr GlobalLock(IntPtr hMem);
		[DllImport("kernel32.dll")] private static extern bool GlobalUnlock(IntPtr hMem);
		[DllImport("kernel32.dll")] private static extern IntPtr GlobalFree(IntPtr hMem);
#endif
	}

	public sealed class ModRichTextSpan
	{
		public string Text, IconArtId; public SexyColor Color; public int Width, Height; public bool IsIcon;
	}

	/// <summary>轻量富文本：支持 [color=#RRGGBB]...[/color]、[c=#RRGGBB]...[/c]、[icon=artId:宽:高]，换行与自动换行。</summary>
	public static class ModRichText
	{
		public static List<ModRichTextSpan> Parse(string markup, SexyColor defaultColor)
		{
			List<ModRichTextSpan> spans = new List<ModRichTextSpan>(); Stack<SexyColor> colors = new Stack<SexyColor>(); colors.Push(defaultColor);
			string s = markup ?? string.Empty; int i = 0, textStart = 0;
			Action flush = delegate { if (i > textStart) spans.Add(new ModRichTextSpan { Text = s.Substring(textStart, i - textStart), Color = colors.Peek() }); };
			while (i < s.Length)
			{
				int open = s.IndexOf('[', i); if (open < 0) break; int close = s.IndexOf(']', open + 1); if (close < 0) break;
				if (open > textStart) { i = open; flush(); }
				string tag = s.Substring(open + 1, close - open - 1).Trim(); SexyColor col;
				if (tag.StartsWith("color=", StringComparison.OrdinalIgnoreCase) || tag.StartsWith("c=", StringComparison.OrdinalIgnoreCase))
				{
					string val = tag.Substring(tag.IndexOf('=') + 1).TrimStart('#'); if (ParseColor(val, out col)) { colors.Push(col); i = textStart = close + 1; continue; }
				}
				else if (tag.Equals("/color", StringComparison.OrdinalIgnoreCase) || tag.Equals("/c", StringComparison.OrdinalIgnoreCase)) { if (colors.Count > 1) colors.Pop(); i = textStart = close + 1; continue; }
				else if (tag.StartsWith("icon=", StringComparison.OrdinalIgnoreCase))
				{
					string[] p = tag.Substring(5).Split(':'); int w = 18, h = 18; if (p.Length > 1) int.TryParse(p[1], out w); if (p.Length > 2) int.TryParse(p[2], out h);
					if (!string.IsNullOrWhiteSpace(p[0])) spans.Add(new ModRichTextSpan { IsIcon = true, IconArtId = p[0].Trim(), Width = Math.Max(1, w), Height = Math.Max(1, h), Color = colors.Peek() });
					i = textStart = close + 1; continue;
				}
				i = close + 1; // unknown tag rendered literally
			}
			if (i == 0 && textStart == 0) spans.Add(new ModRichTextSpan { Text = s, Color = defaultColor }); else { i = s.Length; flush(); }
			return spans;
		}
		private static bool ParseColor(string hex, out SexyColor c)
		{
			c = new SexyColor(255, 255, 255, 255); if (hex.Length == 8) { byte a = 255; int v; return int.TryParse(hex, NumberStyles.HexNumber, CultureInfo.InvariantCulture, out v) && TryArgb(v, out c); }
			if (hex.Length == 6) { int v; if (int.TryParse(hex, NumberStyles.HexNumber, CultureInfo.InvariantCulture, out v)) { c = new SexyColor((v >> 16) & 255, (v >> 8) & 255, v & 255, 255); return true; } }
			return false;
		}
		private static bool TryArgb(int v, out SexyColor c) { c = new SexyColor((v >> 16) & 255, (v >> 8) & 255, v & 255, (v >> 24) & 255); return true; }
		private sealed class TextRun { public int X, Y, Width; public string Text; public SexyColor Color; }
		private sealed class IconRun { public int X, Y, Width, Height; public string ArtId; }
		private sealed class RichLayout { public readonly List<TextRun> Texts = new List<TextRun>(); public readonly List<IconRun> Icons = new List<IconRun>(); public int Height; }
		private struct LayoutKey : IEquatable<LayoutKey>
		{
			public string Markup, FontId; public uint Color; public int MaxWidth, LineHeight, Align, FontVersion;
			public bool Equals(LayoutKey o) { return this.Color == o.Color && this.MaxWidth == o.MaxWidth && this.LineHeight == o.LineHeight && this.Align == o.Align && this.FontVersion == o.FontVersion && string.Equals(this.Markup, o.Markup, StringComparison.Ordinal) && string.Equals(this.FontId, o.FontId, StringComparison.Ordinal); }
			public override bool Equals(object obj) { return obj is LayoutKey && this.Equals((LayoutKey)obj); }
			public override int GetHashCode() { unchecked { int h = this.Markup != null ? this.Markup.GetHashCode() : 0; h = (h * 397) ^ (this.FontId != null ? this.FontId.GetHashCode() : 0); h = (h * 397) ^ (int)this.Color; h = (h * 397) ^ this.MaxWidth; h = (h * 397) ^ this.LineHeight; h = (h * 397) ^ this.Align; h = (h * 397) ^ this.FontVersion; return h; } }
		}
		private static readonly Dictionary<LayoutKey, RichLayout> sLayouts = new Dictionary<LayoutKey, RichLayout>();
		private const int MaxLayouts = 256;

		private static int MeasureWidth(string text, string fontId) { return string.IsNullOrEmpty(text) ? 0 : ModDrawApi.MeasureTextWidth(text, fontId); }

		private static RichLayout BuildLayout(string markup, int maxWidth, SexyColor defaultColor, string fontId, int lineHeight, DrawStringJustification align)
		{
			RichLayout layout = new RichLayout();
			List<ModRichTextSpan> spans = Parse(markup, defaultColor);
			int fontH = Math.Max(12, ModDrawApi.MeasureTextHeight(fontId));
			int lh = lineHeight > 0 ? lineHeight : fontH + 2;
			int curX = 0, curY = 0, maxW = Math.Max(16, maxWidth);
			int textYOffset = Math.Max(0, (lh - fontH) / 2);
			Action<int, int, int, string, SexyColor> addRun = delegate(int rx, int ry, int rw, string txt, SexyColor col)
			{
				if (string.IsNullOrEmpty(txt)) return;
				int dx = align == DrawStringJustification.DS_ALIGN_CENTER ? (maxWidth - rw) / 2 : (align == DrawStringJustification.DS_ALIGN_RIGHT ? maxWidth - rw : 0);
				layout.Texts.Add(new TextRun { X = rx + dx, Y = ry + textYOffset, Width = rw, Text = txt, Color = col });
			};
			for (int si = 0; si < spans.Count; si++)
			{
				ModRichTextSpan sp = spans[si];
				if (sp.IsIcon)
				{
					if (curX > 0 && curX + sp.Width > maxW) { curX = 0; curY += lh; }
					layout.Icons.Add(new IconRun { X = curX, Y = curY + Math.Max(0, (lh - sp.Height) / 2), Width = sp.Width, Height = sp.Height, ArtId = sp.IconArtId });
					curX += sp.Width + 2; continue;
				}
				string[] hard = (sp.Text ?? string.Empty).Split('\n');
				for (int h = 0; h < hard.Length; h++)
				{
					if (h > 0) { curX = 0; curY += lh; }
					string line = hard[h]; int segStart = 0;
					while (segStart < line.Length)
					{
						int remaining = line.Length - segStart;
						string rest = line.Substring(segStart);
						int restW = MeasureWidth(rest, fontId);
						if (curX + restW <= maxW)
						{
							addRun(curX, curY, restW, rest, sp.Color);
							curX += restW; break;
						}
						// Binary-search the longest prefix that fits instead of measuring every
						// shrinking suffix (the old path did one Substring+Measure per character).
						int lo = 1, hi = remaining - 1, best = 0;
						while (lo <= hi)
						{
							int mid = lo + (hi - lo) / 2;
							int w = MeasureWidth(line.Substring(segStart, mid), fontId);
							if (curX + w <= maxW) { best = mid; lo = mid + 1; }
							else hi = mid - 1;
						}
						if (best == 0) best = 1;
						string part = line.Substring(segStart, best);
						int pw = MeasureWidth(part, fontId);
						addRun(curX, curY, pw, part, sp.Color);
						segStart += best;
						curX = 0;
						if (segStart < line.Length) curY += lh;
					}
				}
			}
			layout.Height = curY + lh;
			return layout;
		}

		/// <summary>按最大宽度换行并绘制，返回占用高度。解析与换行布局按文本/宽度/字体/颜色缓存，只有输入变化时才重算。</summary>
		public static int Draw(string markup, int x, int y, int maxWidth, SexyColor defaultColor, string fontId = null, int lineHeight = 0, DrawStringJustification align = DrawStringJustification.DS_ALIGN_LEFT)
		{
			if (string.IsNullOrEmpty(markup)) return 0;
			LayoutKey key = new LayoutKey { Markup = markup, FontId = fontId, Color = defaultColor.Color.PackedValue, MaxWidth = maxWidth, LineHeight = lineHeight, Align = (int)align, FontVersion = ModFontRegistry.CacheVersion * 397 ^ Lawn.ResourcePacks.ResourcePackManager.Generation };
			RichLayout layout;
			if (!sLayouts.TryGetValue(key, out layout))
			{
				layout = BuildLayout(markup, maxWidth, defaultColor, fontId, lineHeight, align);
				if (sLayouts.Count >= MaxLayouts) sLayouts.Clear();
				sLayouts[key] = layout;
			}
			for (int i = 0; i < layout.Texts.Count; i++) { TextRun run = layout.Texts[i]; ModDrawApi.DrawText(run.Text, x + run.X, y + run.Y, run.Color, DrawStringJustification.DS_ALIGN_LEFT, 1f, fontId); }
			for (int i = 0; i < layout.Icons.Count; i++) { IconRun run = layout.Icons[i]; ModDrawApi.DrawImageStretched(run.ArtId, x + run.X, y + run.Y, run.Width, run.Height); }
			return layout.Height;
		}
	}

	public sealed class ModUIKeyframe { public int TimeMs; public float Value; public ModUIEase Ease = ModUIEase.Linear; }
	public sealed class ModUITimelineTrack
	{
		public string Id; public float DefaultValue; public readonly List<ModUIKeyframe> Keyframes = new List<ModUIKeyframe>();
		public float Evaluate(int timeMs)
		{
			if (Keyframes.Count == 0) return this.DefaultValue; if (timeMs <= Keyframes[0].TimeMs) return Keyframes[0].Value; if (timeMs >= Keyframes[Keyframes.Count - 1].TimeMs) return Keyframes[Keyframes.Count - 1].Value;
			for (int i = 0; i < Keyframes.Count - 1; i++)
			{
				ModUIKeyframe a = Keyframes[i], b = Keyframes[i + 1]; if (timeMs < a.TimeMs || timeMs > b.TimeMs) continue; float t = b.TimeMs <= a.TimeMs ? 1f : (float)(timeMs - a.TimeMs) / (b.TimeMs - a.TimeMs); return a.Value + (b.Value - a.Value) * ModUIEaseUtil.Evaluate(a.Ease, t);
			}
			return this.DefaultValue;
		}
	}
	/// <summary>多轨道关键帧时间轴：每轨独立缓动，时间点有序；可配合 ModUIApi.Animate 或逐帧 Tick(nowMs)。</summary>
	public sealed class ModUITimeline
	{
		public int DurationMs { get; private set; }
		private readonly Dictionary<string, ModUITimelineTrack> mTracks = new Dictionary<string, ModUITimelineTrack>(StringComparer.OrdinalIgnoreCase);
		public ModUITimeline AddTrack(string id, float defaultValue = 0f, params ModUIKeyframe[] keys)
		{
			if (string.IsNullOrWhiteSpace(id)) throw new ArgumentException("Track id is required."); ModUITimelineTrack t = new ModUITimelineTrack { Id = id, DefaultValue = defaultValue }; if (keys != null) foreach (ModUIKeyframe k in keys) if (k != null) { t.Keyframes.Add(k); if (k.TimeMs > this.DurationMs) this.DurationMs = k.TimeMs; } t.Keyframes.Sort(delegate(ModUIKeyframe a, ModUIKeyframe b) { return a.TimeMs.CompareTo(b.TimeMs); }); mTracks[id] = t; return this;
		}
		public ModUITimelineTrack Track(string id) { ModUITimelineTrack t; return mTracks.TryGetValue(id ?? string.Empty, out t) ? t : null; }
		public IList<string> TrackIds { get { return new List<string>(mTracks.Keys); } }
		public float Evaluate(string trackId, int timeMs) { ModUITimelineTrack t = Track(trackId); return t != null ? t.Evaluate(timeMs) : 0f; }
		public void Sample(int timeMs, Action<string, float> onValue) { if (onValue == null) return; foreach (KeyValuePair<string, ModUITimelineTrack> kv in mTracks) { try { onValue(kv.Key, kv.Value.Evaluate(timeMs)); } catch (Exception ex) { ModDiagnostics.Log("UI", "timeline sample failed: " + ex.Message); } } }
	}

	/// <summary>精确扫描线任意多边形：填充/描边/按多边形逐像素裁剪绘制。坐标为逻辑像素。</summary>
	public static class ModUIPolygon
	{
		public static bool Contains(int[] pts, float x, float y)
		{
			if (pts == null || pts.Length < 6 || (pts.Length & 1) != 0) return false; bool inside = false; int n = pts.Length / 2;
			for (int i = 0, j = n - 1; i < n; j = i++)
			{
				int xi = pts[i * 2], yi = pts[i * 2 + 1], xj = pts[j * 2], yj = pts[j * 2 + 1]; bool intersect = ((yi > y) != (yj > y)) && (x < (float)(xj - xi) * (y - yi) / (float)(yj - yi) + xi); if (intersect) inside = !inside;
			}
			return inside;
		}
		internal static List<float> Spans(int[] pts, int y, int minX, int maxX)
		{
			List<float> xs = new List<float>(); if (pts == null || pts.Length < 6) return xs; int n = pts.Length / 2; float fy = y + 0.5f;
			for (int i = 0, j = n - 1; i < n; j = i++)
			{
				int xi = pts[i * 2], yi = pts[i * 2 + 1], xj = pts[j * 2], yj = pts[j * 2 + 1]; if ((yi <= fy && yj > fy) || (yj <= fy && yi > fy)) xs.Add(xi + (fy - yi) * (xj - xi) / (float)(yj - yi));
			}
			xs.Sort(); if ((xs.Count & 1) != 0) xs.RemoveAt(xs.Count - 1);
			for (int k = 0; k < xs.Count; k++) { xs[k] = Math.Max(minX, Math.Min(maxX, xs[k])); }
			return xs;
		}
		public static void Fill(int[] pts, SexyColor color, ModUIRect? clip = null)
		{
			if (pts == null || pts.Length < 6 || (pts.Length & 1) != 0) return; int minY = int.MaxValue, maxY = int.MinValue, minX = int.MaxValue, maxX = int.MinValue;
			for (int i = 0; i < pts.Length; i += 2) { minX = Math.Min(minX, pts[i]); maxX = Math.Max(maxX, pts[i]); minY = Math.Min(minY, pts[i + 1]); maxY = Math.Max(maxY, pts[i + 1]); }
			if (clip.HasValue) { minX = Math.Max(minX, clip.Value.X); maxX = Math.Min(maxX, clip.Value.Right - 1); minY = Math.Max(minY, clip.Value.Y); maxY = Math.Min(maxY, clip.Value.Bottom - 1); }
			for (int y = minY; y <= maxY; y++) { List<float> xs = Spans(pts, y, minX, maxX + 1); for (int k = 0; k + 1 < xs.Count; k += 2) { int x0 = (int)Math.Ceiling(xs[k]), x1 = (int)Math.Ceiling(xs[k + 1]); if (x1 > x0) ModDrawApi.FillRect(x0, y, x1 - x0, 1, color); } }
		}
		public static void Outline(int[] pts, SexyColor color, int thickness = 1, bool closed = true)
		{
			if (pts == null || pts.Length < 4 || (pts.Length & 1) != 0) return; int n = pts.Length / 2; for (int i = 0; i < n - (closed ? 0 : 1); i++) { int j = (i + 1) % n; ModDrawApi.DrawLine(pts[i * 2], pts[i * 2 + 1], pts[j * 2], pts[j * 2 + 1], Math.Max(1, thickness), color); }
		}
		/// <summary>精确按多边形像素裁剪绘制回调（每扫描线段重绘一次回调，回调内用 draw.DrawArt/ModDrawApi，不叠加透明）。</summary>
		public static void ClipDraw(int[] pts, Action draw, ModUIRect? clip = null)
		{
			if (draw == null || pts == null || pts.Length < 6 || (pts.Length & 1) != 0) return; int minY = int.MaxValue, maxY = int.MinValue, minX = int.MaxValue, maxX = int.MinValue;
			for (int i = 0; i < pts.Length; i += 2) { minX = Math.Min(minX, pts[i]); maxX = Math.Max(maxX, pts[i]); minY = Math.Min(minY, pts[i + 1]); maxY = Math.Max(maxY, pts[i + 1]); }
			if (clip.HasValue) { minX = Math.Max(minX, clip.Value.X); maxX = Math.Min(maxX, clip.Value.Right - 1); minY = Math.Max(minY, clip.Value.Y); maxY = Math.Min(maxY, clip.Value.Bottom - 1); }
			for (int y = minY; y <= maxY; y++) { List<float> xs = Spans(pts, y, minX, maxX + 1); for (int k = 0; k + 1 < xs.Count; k += 2) { int x0 = (int)Math.Ceiling(xs[k]), x1 = (int)Math.Ceiling(xs[k + 1]); if (x1 <= x0) continue; ModDrawApi.SetClipRect(x0, y, x1 - x0, 1); try { draw(); } finally { ModDrawApi.ClearClipRect(); } } }
		}
	}
}
