using System;
using System.Collections.Generic;
using Sexy;
using Sexy.TodLib;

namespace Lawn.Modding
{
	public enum ModLayoutKind { Horizontal, Vertical, Grid, Wrap }
	public sealed class ModLayoutSpec
	{
		public ModLayoutKind Kind = ModLayoutKind.Horizontal; public int X, Y, Width = 300, Height = 100, GapX = 8, GapY = 8, Padding = 0, Columns = 2;
		public float WidthPercent, HeightPercent; // >0 时相对所属面板内容区域取百分比尺寸（0..1 或 1..100 自动识别）
	}
	public static class ModUILayout
	{
		public static int Percent(int parent, float value) { if (value <= 0f) return 0; float ratio = value > 1f ? value / 100f : value; return (int)Math.Round(parent * Math.Max(0f, Math.Min(1f, ratio))); }
		public static ModUIRect ResolvePercent(ModUIRect parent, float xPercent, float yPercent, float widthPercent, float heightPercent) { int w = Percent(parent.Width, widthPercent), h = Percent(parent.Height, heightPercent); return new ModUIRect(parent.X + Percent(parent.Width, xPercent), parent.Y + Percent(parent.Height, yPercent), w, h); }
		internal static ModUIRect ResolveParent(ModLayoutSpec spec, ModPanel panel) { ModUIRect p = panel != null ? panel.Rect : new ModUIRect(0, 0, Math.Max(1, ModDrawApi.ScreenWidth), Math.Max(1, ModDrawApi.ScreenHeight)); int w = spec.WidthPercent > 0 ? Percent(p.Width, spec.WidthPercent) : spec.Width; int h = spec.HeightPercent > 0 ? Percent(p.Height, spec.HeightPercent) : spec.Height; return new ModUIRect(p.X + spec.X, p.Y + spec.Y, Math.Max(1, w), Math.Max(1, h)); }
	}
	/// <summary>已注册子控件的有序布局容器：横排/竖排/网格/自动换行，子控件尺寸可填 0 使用自身固定尺寸或填百分比(0..1/1..100)。</summary>
	public sealed class ModLayoutContainer
	{
		public ModPanel Panel; public ModLayoutSpec Spec; public readonly List<WidgetSlot> Items = new List<WidgetSlot>();
		public sealed class WidgetSlot { public ModCustomWidget Widget; public float WidthPercent, HeightPercent; }
		internal ModLayoutContainer(ModPanel p, ModLayoutSpec s) { this.Panel = p; this.Spec = s; this.Arrange(); }
		public ModLayoutContainer Add(ModCustomWidget widget, float widthPercent = 0f, float heightPercent = 0f) { if (widget == null) throw new ArgumentNullException("widget"); this.Items.Add(new WidgetSlot { Widget = widget, WidthPercent = widthPercent, HeightPercent = heightPercent }); this.Arrange(); return this; }
		public ModLayoutContainer Add(ModCustomWidget widget, double widthPercent, double heightPercent = 0) { return this.Add(widget, (float)widthPercent, (float)heightPercent); }
		public ModLayoutContainer Refresh() { this.Arrange(); return this; }
		private int Size(int fixedSize, int percentBase, float percent) { return percent > 0f ? Math.Max(1, ModUILayout.Percent(percentBase, percent)) : Math.Max(1, fixedSize); }
		public void Arrange()
		{
			if (this.Panel == null) return; ModUIRect outer = ModUILayout.ResolveParent(this.Spec, this.Panel); int pad = Math.Max(0, this.Spec.Padding), gapX = Math.Max(0, this.Spec.GapX), gapY = Math.Max(0, this.Spec.GapY);
			int left = outer.X + pad, top = outer.Y + pad, innerW = Math.Max(1, outer.Width - pad * 2), innerH = Math.Max(1, outer.Height - pad * 2);
			if (this.Spec.Kind == ModLayoutKind.Horizontal || this.Spec.Kind == ModLayoutKind.Wrap)
			{
				int x = left, y = top, rowH = 0;
				for (int i = 0; i < this.Items.Count; i++)
				{
					WidgetSlot s = this.Items[i]; int w = this.Size(s.Widget.Rect.Width, innerW, s.WidthPercent), h = this.Size(s.Widget.Rect.Height, innerH, s.HeightPercent);
					if (this.Spec.Kind == ModLayoutKind.Wrap && x > left && x + w > left + innerW) { x = left; y += rowH + gapY; rowH = 0; }
					s.Widget.Rect = new ModUIRect(x, y, w, h); x += w + gapX; rowH = Math.Max(rowH, h);
				}
			}
			else if (this.Spec.Kind == ModLayoutKind.Vertical)
			{
				int y = top;
				for (int i = 0; i < this.Items.Count; i++) { WidgetSlot s = this.Items[i]; int w = this.Size(s.Widget.Rect.Width, innerW, s.WidthPercent), h = this.Size(s.Widget.Rect.Height, innerH, s.HeightPercent); s.Widget.Rect = new ModUIRect(left, y, w, h); y += h + gapY; }
			}
			else
			{
				int cols = Math.Max(1, this.Spec.Columns), cellW = Math.Max(1, (innerW - gapX * (cols - 1)) / cols);
				for (int i = 0; i < this.Items.Count; i++) { WidgetSlot s = this.Items[i]; int col = i % cols, row = i / cols; int h = this.Size(s.Widget.Rect.Height, innerH, s.HeightPercent); s.Widget.Rect = new ModUIRect(left + col * (cellW + gapX), top + row * (h + gapY), cellW, h); }
			}
		}
	}
	public sealed class ModSegmentedSpec { public int X, Y, Width = 240, Height = 32, SelectedIndex; public string[] Items = new string[0]; public string FontId, Tooltip, ClickSound; public Action<int> OnChanged; }
	public sealed class ModSegmentedControl
	{
		public ModCustomWidget Widget; private readonly ModSegmentedSpec mSpec; public int SelectedIndex { get { return this.mSpec.SelectedIndex; } set { int n = Math.Max(0, Math.Min((this.mSpec.Items ?? new string[0]).Length - 1, value)); if (n == this.mSpec.SelectedIndex) return; this.mSpec.SelectedIndex = n; ModUIFramework.Touch(); if (this.mSpec.OnChanged != null) this.mSpec.OnChanged(n); } }
		internal ModSegmentedControl(ModCustomWidget w, ModSegmentedSpec s) { this.Widget = w; this.mSpec = s; }
	}
	public sealed class ModIconListItem { public string Title, Subtitle, IconArtId, RightText; public bool Disabled; public object Data; }
	public sealed class ModIconListSpec
	{
		public int X, Y, Width = 240, Height = 160, RowHeight = 40, SelectedIndex = -1;
		public string Title, FontId, EmptyText = "暂无项目", Tooltip; public bool ShowScrollbar = true;
		public List<ModIconListItem> Items = new List<ModIconListItem>(); public Action<int, ModIconListItem> OnSelect;
	}
	public sealed class ModIconList
	{
		public ModCustomWidget Widget; public ModIconListSpec Spec; public int ScrollOffset { get; internal set; }
		public int VisibleRows { get { return Math.Max(1, this.Spec.Height / Math.Max(1, this.Spec.RowHeight)); } }
		public void ScrollTo(int offset) { int max = Math.Max(0, this.Spec.Items.Count - this.VisibleRows); this.ScrollOffset = Math.Max(0, Math.Min(max, offset)); ModUIFramework.Touch(); }
	}
	public static partial class ModUIWidgets
	{
		public static ModLayoutContainer CreateLayout(int panelHandle, ModLayoutSpec spec)
		{
			if (spec == null) throw new ArgumentNullException("spec"); ModPanel p = ModUIFramework.FindPanel(panelHandle); if (p == null) throw new ArgumentException("Panel is not alive: " + panelHandle); return new ModLayoutContainer(p, spec);
		}
		public static ModCustomWidget AddPercentWidget(int panelHandle, string id, float xPercent, float yPercent, float widthPercent, float heightPercent, Action<ModCustomWidget, ModDrawContext> draw = null)
		{
			ModPanel p = ModUIFramework.FindPanel(panelHandle); if (p == null) throw new ArgumentException("Panel is not alive: " + panelHandle); ModUIRect r = ModUILayout.ResolvePercent(p.Rect, xPercent, yPercent, widthPercent, heightPercent); return ModUIFramework.AddWidget(new ModCustomWidget { Id = id, Rect = r, OnDraw = draw }, panelHandle, null);
		}
		public static ModSegmentedControl AddSegmentedTabs(int panelHandle, ModSegmentedSpec spec)
		{
			if (spec == null) throw new ArgumentNullException("spec"); ModUITheme th = ModUIApi.CurrentTheme; ModCustomWidget w = new ModCustomWidget { Id = "segmented_tabs", Rect = new ModUIRect(spec.X, spec.Y, spec.Width, spec.Height), Focusable = true, Tooltip = spec.Tooltip }; ModSegmentedControl control = new ModSegmentedControl(w, spec);
			w.OnPointerDown = delegate(ModCustomWidget c, ModUIPointerEvent e) { int n = spec.Items != null ? spec.Items.Length : 0; if (n == 0) return; int idx = Math.Max(0, Math.Min(n - 1, (e.X - c.Rect.X) * n / Math.Max(1, c.Rect.Width))); if (!string.IsNullOrEmpty(spec.ClickSound)) { try { ModAudioApi.Play(spec.ClickSound, 1f, 1f); } catch { } } control.SelectedIndex = idx; };
			w.OnKeyDown = delegate(ModCustomWidget c, int key) { if (key != 37 && key != 39) return false; control.SelectedIndex = spec.SelectedIndex + (key == 39 ? 1 : -1); return true; };
			w.OnDraw = delegate(ModCustomWidget c, ModDrawContext d)
			{
				int n = spec.Items != null ? spec.Items.Length : 0; if (n == 0) return; ModUIPaint.RoundedRect(c.Rect, th.CornerRadius, th.SurfacePressed); int tw = Math.Max(1, c.Rect.Width / n), font = ModDrawApi.MeasureTextHeight(spec.FontId ?? th.FontId);
				for (int i = 0; i < n; i++) { ModUIRect r = new ModUIRect(c.Rect.X + i * tw, c.Rect.Y, i == n - 1 ? c.Rect.Width - i * tw : tw, c.Rect.Height); if (i == spec.SelectedIndex) ModUIPaint.RoundedRect(r, th.CornerRadius, th.Accent); string t = spec.Items[i] ?? string.Empty; ModDrawApi.DrawText(t, r.X + r.Width / 2, r.Y + Math.Max(0, (r.Height - font) / 2), i == spec.SelectedIndex ? th.SurfacePressed : (c.Enabled ? th.Text : th.TextDisabled), DrawStringJustification.DS_ALIGN_CENTER, 1f, spec.FontId ?? th.FontId); }
				if (c.IsFocused) ModUIPaint.RoundedOutline(c.Rect, th.CornerRadius, th.BorderHover, 2);
			}; ModUIFramework.AddWidget(w, panelHandle, spec.Tooltip); return control;
		}
		public static ModIconList AddIconList(int panelHandle, ModIconListSpec spec)
		{
			if (spec == null) throw new ArgumentNullException("spec"); ModUITheme th = ModUIApi.CurrentTheme; ModIconList list = new ModIconList { Spec = spec }; int dragStartY = 0, dragStartOffset = 0;
			ModCustomWidget w = new ModCustomWidget { Id = "icon_list", Rect = new ModUIRect(spec.X, spec.Y, spec.Width, spec.Height), Focusable = true, Tooltip = spec.Tooltip }; list.Widget = w;
			w.OnPointerDown = delegate(ModCustomWidget c, ModUIPointerEvent e)
			{
				dragStartY = e.Y; dragStartOffset = list.ScrollOffset; int idx = list.ScrollOffset + (e.Y - c.Rect.Y) / Math.Max(1, spec.RowHeight); if (idx >= 0 && idx < spec.Items.Count && !spec.Items[idx].Disabled) { spec.SelectedIndex = idx; if (spec.OnSelect != null) spec.OnSelect(idx, spec.Items[idx]); ModUIFramework.Touch(); }
			};
			w.OnPointerMove = delegate(ModCustomWidget c, ModUIPointerEvent e) { if (c.IsPressed && Math.Abs(e.Y - dragStartY) > 4) list.ScrollTo(dragStartOffset - (e.Y - dragStartY) / Math.Max(1, spec.RowHeight)); };
			w.OnWheel = delegate(ModCustomWidget c, ModUIPointerEvent e) { list.ScrollTo(list.ScrollOffset - Math.Sign(e.DeltaY)); e.Handled = true; };
			w.OnKeyDown = delegate(ModCustomWidget c, int key) { if (key == 38) list.ScrollTo(list.ScrollOffset - 1); else if (key == 40) list.ScrollTo(list.ScrollOffset + 1); else return false; return true; };
			w.OnDraw = delegate(ModCustomWidget c, ModDrawContext d)
			{
				ModUIPaint.RoundedRect(c.Rect, th.CornerRadius, th.PanelBackground); ModUIPaint.RoundedOutline(c.Rect, th.CornerRadius, c.IsFocused ? th.BorderHover : th.Border); int top = c.Rect.Y; string font = spec.FontId ?? th.FontId; int fh = Math.Max(12, ModDrawApi.MeasureTextHeight(font));
				if (!string.IsNullOrEmpty(spec.Title)) { ModDrawApi.DrawText(spec.Title, c.Rect.X + 8, top + 4, th.PanelTitle, DrawStringJustification.DS_ALIGN_LEFT, 1f, font); top += 24; }
				if (spec.Items.Count == 0) { ModDrawApi.DrawText(spec.EmptyText ?? string.Empty, c.Rect.X + c.Rect.Width / 2, top + 20, th.TextMuted, DrawStringJustification.DS_ALIGN_CENTER, 1f, font); return; }
				int rowH = Math.Max(1, spec.RowHeight), sbW = spec.ShowScrollbar && spec.Items.Count > list.VisibleRows ? 8 : 0; int viewBottom = c.Rect.Bottom - 3;
				if (top < viewBottom && list.ScrollOffset < spec.Items.Count)
				{
					// One clip for the whole viewport; only rows intersecting it are submitted.
					ModDrawApi.SetClipRect(c.Rect.X + 2, top, Math.Max(0, c.Rect.Width - 4 - sbW), viewBottom - top);
					try
					{
						for (int i = list.ScrollOffset; i < spec.Items.Count; i++)
						{
							int ry = top + (i - list.ScrollOffset) * rowH; if (ry >= viewBottom) break;
							ModIconListItem it = spec.Items[i]; ModUIRect rr = new ModUIRect(c.Rect.X + 3, ry + 1, c.Rect.Width - 6 - sbW, rowH - 2);
							if (i == spec.SelectedIndex) ModUIPaint.RoundedRect(rr, th.CornerRadius, th.SurfaceSelected);
							if (!string.IsNullOrEmpty(it.IconArtId)) ModDrawApi.DrawImageStretched(it.IconArtId, rr.X + 6, rr.Y + Math.Max(1, (rr.Height - Math.Min(28, rr.Height - 6)) / 2), Math.Min(28, rr.Height - 6), Math.Min(28, rr.Height - 6));
							int tx = rr.X + (string.IsNullOrEmpty(it.IconArtId) ? 8 : 40); bool sub = !string.IsNullOrEmpty(it.Subtitle);
							ModDrawApi.DrawText(it.Title ?? string.Empty, tx, rr.Y + (sub ? 3 : Math.Max(0, (rr.Height - fh) / 2)), it.Disabled ? th.TextDisabled : th.Text, DrawStringJustification.DS_ALIGN_LEFT, 1f, font);
							if (sub) ModDrawApi.DrawText(it.Subtitle, tx, rr.Y + rr.Height - fh - 3, th.TextMuted, DrawStringJustification.DS_ALIGN_LEFT, 1f, font);
							if (!string.IsNullOrEmpty(it.RightText)) ModDrawApi.DrawText(it.RightText, rr.Right - 6, rr.Y + Math.Max(0, (rr.Height - fh) / 2), th.Accent, DrawStringJustification.DS_ALIGN_RIGHT, 1f, font);
						}
					}
					finally { ModDrawApi.ClearClipRect(); }
				}
				if (sbW > 0) { int trackTop = top + 2, trackH = Math.Max(8, viewBottom - trackTop - 2), max = Math.Max(1, spec.Items.Count - list.VisibleRows), thumbH = Math.Max(14, trackH * list.VisibleRows / spec.Items.Count), thumbY = trackTop + (trackH - thumbH) * list.ScrollOffset / max; ModUIPaint.RoundedRect(new ModUIRect(c.Rect.Right - sbW - 3, trackTop, sbW - 2, trackH), 2, th.SurfacePressed); ModUIPaint.RoundedRect(new ModUIRect(c.Rect.Right - sbW - 3, thumbY, sbW - 2, thumbH), 2, th.Border); }
			}; ModUIFramework.AddWidget(w, panelHandle, spec.Tooltip); return list;
		}
	}
}
