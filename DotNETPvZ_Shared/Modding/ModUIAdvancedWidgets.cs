using System;
using System.Collections.Generic;
using Sexy;
using Sexy.TodLib;

namespace Lawn.Modding
{
	public sealed class ModUIViewport
	{
		public ModUIRect Rect; public int ScrollOffset, ContentHeight;
		public float Progress { get { return this.ContentHeight <= this.Rect.Height ? 0f : Math.Min(1f, (float)this.ScrollOffset / Math.Max(1, this.ContentHeight - this.Rect.Height)); } }
	}
	public sealed class ModScrollSpec
	{
		public int X, Y, Width = 240, Height = 160, ContentHeight, ScrollOffset, Step = 28;
		public string FontId, Tooltip;
		/// <summary>在此回调内绘制内容；使用 viewport.ScrollOffset 定位行，Widget 会把绘制裁剪到视口并绘制滚动条。</summary>
		public Action<ModUIViewport, ModDrawContext> OnContentDraw;
		public Action<int> OnScroll;
	}
	public sealed class ModCollapsibleSpec
	{
		public int X, Y, Width = 220, HeaderHeight = 30;
		public string Title, Tooltip, FontId; public bool Expanded = true;
		public Action<bool> OnToggle;
	}
	public sealed class ModCollapsibleGroup
	{
		public ModCustomWidget Header; public bool Expanded { get { return ((ModCollapsibleSpec)this.Header.Data).Expanded; } set { if (this.Header.Data != null) ((ModCollapsibleSpec)this.Header.Data).Expanded = value; } }
	}

	public static partial class ModUIWidgets
	{
		/// <summary>可滚动自绘区域：滚轮、触屏/鼠标拖动内容或滚动条滚动；裁剪到视口并带滚动条/空状态。</summary>
		public static ModCustomWidget AddScrollArea(int panelHandle, ModScrollSpec spec)
		{
			if (spec == null) throw new ArgumentNullException("spec"); if (spec.Width <= 0 || spec.Height <= 0) throw new ArgumentException("Scroll area dimensions must be positive.");
			ModUITheme th = ModUIApi.CurrentTheme; spec.ContentHeight = Math.Max(spec.Height, spec.ContentHeight);
			ModCustomWidget w = new ModCustomWidget { Id = "scroll_area", Rect = new ModUIRect(spec.X, spec.Y, spec.Width, spec.Height), Data = spec, Tooltip = spec.Tooltip, Focusable = true };
			int dragStart = 0, dragOffset = 0, dragX = 0, dragY = 0; bool draggingBar = false;
			Action<int> setOffset = delegate(int value) { int max = Math.Max(0, spec.ContentHeight - spec.Height); int old = spec.ScrollOffset; spec.ScrollOffset = Math.Max(0, Math.Min(max, value)); if (old != spec.ScrollOffset && spec.OnScroll != null) spec.OnScroll(spec.ScrollOffset); };
			w.OnWheel = delegate(ModCustomWidget c, ModUIPointerEvent e) { setOffset(spec.ScrollOffset - Math.Sign(e.DeltaY) * spec.Step); e.Handled = true; };
			w.OnPointerDown = delegate(ModCustomWidget c, ModUIPointerEvent e) { dragStart = spec.ScrollOffset; dragX = e.X; dragY = e.Y; draggingBar = e.X >= c.Rect.Right - 12; };
			w.OnPointerMove = delegate(ModCustomWidget c, ModUIPointerEvent e) { int max = Math.Max(0, spec.ContentHeight - c.Rect.Height); if (max <= 0) return; if (draggingBar) { int track = Math.Max(1, c.Rect.Height - 8); int thumb = Math.Max(16, track * c.Rect.Height / spec.ContentHeight); setOffset((int)((e.Y - c.Rect.Y - thumb / 2f) / Math.Max(1, track - thumb) * max)); } else setOffset(dragStart - ((e.Y - dragY) * Math.Max(1, spec.ContentHeight) / Math.Max(1, c.Rect.Height))); };
			w.OnKeyDown = delegate(ModCustomWidget c, int key) { if (key == 40 || key == 34) setOffset(spec.ScrollOffset + (key == 34 ? spec.Height - spec.Step : spec.Step)); else if (key == 38 || key == 33) setOffset(spec.ScrollOffset - (key == 33 ? spec.Height - spec.Step : spec.Step)); else return false; return true; };
			w.OnDraw = delegate(ModCustomWidget c, ModDrawContext d)
			{
				ModUIPaint.RoundedRect(c.Rect, th.CornerRadius, new SexyColor(18, 25, 34, 240)); ModUIPaint.RoundedOutline(c.Rect, th.CornerRadius, c.IsFocused ? th.BorderHover : th.Border);
				int vw = Math.Max(0, c.Rect.Width - 14), vh = c.Rect.Height - 4; ModUIViewport vp = new ModUIViewport { Rect = new ModUIRect(c.Rect.X + 3, c.Rect.Y + 2, vw, vh), ScrollOffset = spec.ScrollOffset, ContentHeight = spec.ContentHeight };
				ModDrawApi.SetClipRect(c.Rect.X + 2, c.Rect.Y + 2, Math.Max(0, vw + 1), Math.Max(0, vh)); try { if (spec.OnContentDraw != null) spec.OnContentDraw(vp, d); } catch (Exception ex) { ModDiagnostics.Log("UI", "scroll draw failed: " + ex.Message); } finally { ModDrawApi.ClearClipRect(); }
				if (spec.ContentHeight > c.Rect.Height)
				{
					int track = Math.Max(0, c.Rect.Height - 8), thumb = Math.Max(16, track * c.Rect.Height / spec.ContentHeight), max = Math.Max(1, spec.ContentHeight - c.Rect.Height); int ty = c.Rect.Y + 4 + (track - thumb) * spec.ScrollOffset / max;
					ModUIPaint.RoundedRect(new ModUIRect(c.Rect.Right - 9, c.Rect.Y + 4, 6, track), 3, th.SurfacePressed); ModUIPaint.RoundedRect(new ModUIRect(c.Rect.Right - 9, ty, 6, thumb), 3, draggingBar || c.IsHovered ? th.Accent : th.Border);
				}
			};
			return ModUIFramework.AddWidget(w, panelHandle, spec.Tooltip);
		}

		/// <summary>可折叠分组头（点击/Enter 切换展开；开发者可按 Expanded 显隐子控件）。</summary>
		public static ModCollapsibleGroup AddCollapsible(int panelHandle, ModCollapsibleSpec spec)
		{
			if (spec == null) throw new ArgumentNullException("spec"); ModUITheme th = ModUIApi.CurrentTheme;
			ModCustomWidget w = new ModCustomWidget { Id = "collapsible:" + (spec.Title ?? string.Empty), Rect = new ModUIRect(spec.X, spec.Y, spec.Width, spec.HeaderHeight), Data = spec, Focusable = true, Tooltip = spec.Tooltip };
			w.OnClick = delegate(ModCustomWidget c, ModUIPointerEvent e) { ModCollapsibleSpec s = (ModCollapsibleSpec)c.Data; s.Expanded = !s.Expanded; if (s.OnToggle != null) s.OnToggle(s.Expanded); ModUIFramework.Touch(); };
			w.OnDraw = delegate(ModCustomWidget c, ModDrawContext d)
			{
				ModCollapsibleSpec s = (ModCollapsibleSpec)c.Data; ModUIPaint.RoundedRect(c.Rect, th.CornerRadius, c.IsHovered ? th.SurfaceHover : th.Surface); ModUIPaint.RoundedOutline(c.Rect, th.CornerRadius, c.IsFocused ? th.BorderHover : th.Border);
				ModDrawApi.DrawText(s.Expanded ? "v" : ">", c.Rect.X + 9, c.Rect.Y + Math.Max(0, (c.Rect.Height - ModDrawApi.MeasureTextHeight(s.FontId ?? th.FontId)) / 2), th.Accent, DrawStringJustification.DS_ALIGN_LEFT, 1f, s.FontId ?? th.FontId);
				ModDrawApi.DrawText(s.Title ?? string.Empty, c.Rect.X + 28, c.Rect.Y + Math.Max(0, (c.Rect.Height - ModDrawApi.MeasureTextHeight(s.FontId ?? th.FontId)) / 2), th.Text, DrawStringJustification.DS_ALIGN_LEFT, 1f, s.FontId ?? th.FontId);
			};
			ModUIFramework.AddWidget(w, panelHandle, spec.Tooltip); return new ModCollapsibleGroup { Header = w };
		}
	}
}
