// 官方轻量弹出菜单（右键菜单风格，不是全屏列表面板）。
using System;
using System.Collections.Generic;
using Sexy;
using Sexy.TodLib;

namespace Lawn.Modding
{
	public enum ModPopupMenuItemKind { Normal, Checkbox, Radio, Separator, Header }
	/// <summary>弹窗背景图片的适配方式：拉伸铺满 / 等比完整显示 / 原始尺寸居中 / 原始尺寸平铺。</summary>
	public enum ModPopupBackgroundImageMode { Stretch, Fit, Center, Tile }

	public sealed class ModPopupMenuItem
	{
		public string Id = string.Empty;
		public string Text = string.Empty;
		public string Shortcut = string.Empty;
		public ModPopupMenuItemKind Kind = ModPopupMenuItemKind.Normal;
		public bool Checked;
		public bool Disabled;
		/// <summary>true 时点击该项后不自动关闭菜单（筛选多选/排序开关常用）；仅对非普通项（如复选框/单选项）生效，Kind 为 Normal 的项即使设为 true 也会关闭菜单。</summary>
		public bool KeepOpen;
		public Action<ModPopupMenuItem> OnInvoke;
	}

	/// <summary>弹出菜单的可选视觉样式（所有颜色/圆角/投影均为独立字段，可按 Spec 自由覆盖，不影响其他弹窗）。</summary>
	public sealed class ModPopupMenuStyle
	{
		/// <summary>面板背景（含 Alpha）。</summary>
		public SexyColor Background = new SexyColor(38, 26, 24, 250);
		/// <summary>可选背景图（ModArtRegistry 注册的 Art Id 或可用资源逻辑 Id）；为空只用 Background 纯色/透明。</summary>
		public string BackgroundImageArtId = string.Empty;
		/// <summary>背景图帧序号（图集序列帧从 0 开始）。</summary>
		public int BackgroundImageFrame = 0;
		/// <summary>背景图适配方式，默认拉伸铺满面板矩形。</summary>
		public ModPopupBackgroundImageMode BackgroundImageMode = ModPopupBackgroundImageMode.Stretch;
		/// <summary>背景图颜色/透明度调制；默认不透明白色保持原图。</summary>
		public SexyColor BackgroundImageTint = new SexyColor(255, 255, 255, 255);
		/// <summary>显式圆角描边颜色；为 null 时沿用当前 MOD UI 主题的黑灰渐变 ControlFrame。</summary>
		public SexyColor? BorderColor;
		public int BorderThickness = 2;
		public int CornerRadius = 8;
		/// <summary>面板外圈柔和投影/光晕：扩散半径（逻辑像素）；0 关闭。</summary>
		public int ShadowSpread = 4;
		/// <summary>投影/光晕不透明度：0 关闭，255 最浓；实际浓度还受扩散曲线影响。</summary>
		public byte ShadowOpacity = 90;
		/// <summary>投影/光晕 RGB 颜色（透明度由 ShadowOpacity 决定）；默认黑色即普通阴影，可设暖色/紫色/白色做辉光。</summary>
		public SexyColor ShadowColor = new SexyColor(0, 0, 0);
		public int ShadowOffsetX = 0;
		public int ShadowOffsetY = 0;
		public SexyColor TitleColor = new SexyColor(255, 225, 132, 255);
		public SexyColor HeaderColor = new SexyColor(184, 160, 132, 255);
		public SexyColor DividerColor = new SexyColor(170, 130, 88, 150);
		public SexyColor HoverBackground = new SexyColor(98, 70, 112, 245);
		public SexyColor TextColor = new SexyColor(248, 236, 214, 255);
		public SexyColor CheckedTextColor = new SexyColor(255, 228, 146, 255);
		public SexyColor DisabledTextColor = new SexyColor(122, 110, 98, 220);
		public SexyColor CheckboxBackground = new SexyColor(44, 32, 32, 230);
		public SexyColor CheckboxCheckedBackground = new SexyColor(118, 82, 190, 250);
		public SexyColor CheckboxCheckColor = new SexyColor(255, 236, 160, 255);
	}

	/// <summary>右键菜单式弹出列表：锚定在指定屏幕逻辑坐标并自动夹紧到屏幕内；属于非模态弹出层（并非全屏列表面板）。可通过 Style 自定义背景、边框、文字与投影光晕。</summary>
	public sealed class ModPopupMenuSpec
	{
		public string Id = string.Empty;
		public string Title = string.Empty;
		public int X, Y;
		public int Width = 196;
		public int MinWidth = 150;
		public int ItemHeight = 30;
		public int Padding = 8;
		public string FontId;
		public bool CloseOnOutsideClick = true;
		public ModPopupMenuStyle Style = new ModPopupMenuStyle();
		public List<ModPopupMenuItem> Items = new List<ModPopupMenuItem>();
		public Action OnClosed;
	}

	public sealed class ModPopupMenuHandle
	{
		internal ModPopupMenuSpec Spec;
		internal ModUIRect RectValue;
		internal List<ModUIRect> ItemRects = new List<ModUIRect>();
		public int WidgetHandle;
		public ModUIRect Rect { get { return this.RectValue; } }
		public bool IsOpen { get { return this.WidgetHandle != 0 && ModUIApi.IsWidgetAlive(this.WidgetHandle); } }
		public ModUIRect GetItemRect(int index) { return index >= 0 && index < this.ItemRects.Count ? this.ItemRects[index] : default(ModUIRect); }
		public bool IsItemChecked(int index) { return this.Spec != null && this.Spec.Items != null && index >= 0 && index < this.Spec.Items.Count && this.Spec.Items[index] != null && this.Spec.Items[index].Checked; }
		public string GetItemText(int index) { return this.Spec != null && this.Spec.Items != null && index >= 0 && index < this.Spec.Items.Count && this.Spec.Items[index] != null ? this.Spec.Items[index].Text : string.Empty; }
		public void Close() { ModUIApi.ClosePopupMenu(this); }
	}

	public static partial class ModUIApi
	{
		private sealed class PopupState
		{
			public ModPopupMenuSpec Spec;
			public ModPopupMenuHandle Handle;
			public ModCustomWidget Widget;
			public int HoverIndex = -1;
			public int ScreenW, ScreenH;
			public int Pad = 8;
		}
		private static PopupState sPopup;
		private static readonly object sPopupGate = new object();

		private static void PopupText(string text, int x, int y, SexyColor color, DrawStringJustification align, string fontId)
		{
			ModDrawApi.DrawText(text ?? string.Empty, x, y, color, align, 1f, fontId);
		}
		private static int PopupTextH(string fontId) { try { int h = ModDrawApi.MeasureTextHeight(fontId); return h > 0 ? h : 18; } catch { return 18; } }
		private static void DrawPopupBackgroundImage(ModPopupMenuStyle style, ModUIRect r)
		{
			string artId = style.BackgroundImageArtId != null ? style.BackgroundImageArtId.Trim() : string.Empty;
			if (artId.Length == 0) return;
			ModPopupBackgroundImageMode mode = style.BackgroundImageMode;
			if (mode == ModPopupBackgroundImageMode.Stretch)
			{
				ModDrawApi.DrawImageStretched(artId, r.X, r.Y, r.Width, r.Height, style.BackgroundImageTint, style.BackgroundImageFrame);
				return;
			}
			// Fit / Center / Tile 需要知道背景图原始帧尺寸。
			int artW = 0, artH = 0;
			try
			{
				ModArtDefinition def;
				if (ModArtRegistry.TryGetArtById(artId, out def) && def != null)
				{
					if (def.FrameWidth > 0 && def.FrameHeight > 0) { artW = def.FrameWidth; artH = def.FrameHeight; }
					else { Image img = ModArtRegistry.ResolveImage(artId, style.BackgroundImageFrame); if (img != null) { artW = img.mWidth; artH = img.mHeight; } }
				}
			}
			catch { }
			if (artW <= 0 || artH <= 0)
			{
				ModDrawApi.DrawImageStretched(artId, r.X, r.Y, r.Width, r.Height, style.BackgroundImageTint, style.BackgroundImageFrame);
				return;
			}
			if (mode == ModPopupBackgroundImageMode.Tile)
			{
				ModDrawApi.SetClipRect(r.X, r.Y, r.Width, r.Height);
				try
				{
					for (int y = r.Y; y < r.Bottom; y += artH)
						for (int x = r.X; x < r.Right; x += artW)
							ModDrawApi.DrawImageTinted(artId, x, y, style.BackgroundImageTint, style.BackgroundImageFrame);
				}
				finally { ModDrawApi.ClearClipRect(); }
				return;
			}
			int dw = artW, dh = artH;
			if (mode == ModPopupBackgroundImageMode.Fit)
			{
				float scale = Math.Min((float)r.Width / artW, (float)r.Height / artH);
				dw = Math.Max(1, (int)Math.Round(artW * scale));
				dh = Math.Max(1, (int)Math.Round(artH * scale));
			}
			int dx = r.X + (r.Width - dw) / 2;
			int dy = r.Y + (r.Height - dh) / 2;
			if (mode == ModPopupBackgroundImageMode.Center)
			{
				ModDrawApi.SetClipRect(r.X, r.Y, r.Width, r.Height);
				try { ModDrawApi.DrawImageTinted(artId, dx, dy, style.BackgroundImageTint, style.BackgroundImageFrame); }
				finally { ModDrawApi.ClearClipRect(); }
			}
			else ModDrawApi.DrawImageStretched(artId, dx, dy, dw, dh, style.BackgroundImageTint, style.BackgroundImageFrame);
		}
		private static void PopupLayout(PopupState st)
		{
			ModPopupMenuSpec spec = st.Spec;
			int screenW = Math.Max(320, ModDrawApi.ScreenWidth), screenH = Math.Max(240, ModDrawApi.ScreenHeight);
			st.ScreenW = screenW; st.ScreenH = screenH;
			int textW = 0;
			foreach (ModPopupMenuItem item in spec.Items) if (item != null && item.Kind != ModPopupMenuItemKind.Separator && item.Text != null)
			{
				int tw = ModDrawApi.MeasureTextWidth(item.Text, spec.FontId);
				if (tw <= 0) tw = item.Text.Length * 15;
				if (!string.IsNullOrEmpty(item.Shortcut)) tw += ModDrawApi.MeasureTextWidth(item.Shortcut, spec.FontId) + 18;
				if (tw > textW) textW = tw;
			}
			int width = Math.Max(Math.Max(spec.MinWidth, spec.Width), textW + 62);
			width = Math.Min(width, screenW - 8);
			int headerH = string.IsNullOrEmpty(spec.Title) ? 0 : 26;
			int height = spec.Padding * 2 + headerH;
			foreach (ModPopupMenuItem item in spec.Items) height += item == null ? 0 : (item.Kind == ModPopupMenuItemKind.Separator ? 11 : item.Kind == ModPopupMenuItemKind.Header ? 24 : Math.Max(22, spec.ItemHeight));
			height = Math.Min(height, screenH - 8);
			int x = Math.Max(4, Math.Min(screenW - width - 4, spec.X));
			int y = Math.Max(4, Math.Min(screenH - height - 4, spec.Y));
			st.Handle.RectValue = new ModUIRect(x, y, width, height);
			st.Handle.ItemRects.Clear();
			int cy = y + spec.Padding + headerH;
			foreach (ModPopupMenuItem item in spec.Items)
			{
				if (item == null) { st.Handle.ItemRects.Add(default(ModUIRect)); continue; }
				if (item.Kind == ModPopupMenuItemKind.Separator) { st.Handle.ItemRects.Add(new ModUIRect(x + spec.Padding, cy + 5, width - spec.Padding * 2, 1)); cy += 11; continue; }
				if (item.Kind == ModPopupMenuItemKind.Header) { st.Handle.ItemRects.Add(new ModUIRect(x + spec.Padding, cy, width - spec.Padding * 2, 24)); cy += 24; continue; }
				int ih = Math.Max(22, spec.ItemHeight);
				st.Handle.ItemRects.Add(new ModUIRect(x + spec.Padding, cy, width - spec.Padding * 2, ih)); cy += ih;
			}
		}
		private static void PopupDraw(ModCustomWidget w, ModDrawContext d)
		{
			PopupState st = w != null ? w.Tag as PopupState : null; if (st == null || st.Spec == null) return;
			ModPopupMenuSpec spec = st.Spec; ModUIRect r = st.Handle.RectValue;
			ModPopupMenuStyle style = spec.Style ?? new ModPopupMenuStyle();
			int shadowSpread = Math.Max(0, style.ShadowSpread);
			if (shadowSpread > 0 && style.ShadowOpacity > 0)
			{
				ModUIRect shadowRect = new ModUIRect(r.X + style.ShadowOffsetX, r.Y + style.ShadowOffsetY, r.Width, r.Height);
				ModUIPaint.Shadow(shadowRect, shadowSpread, style.ShadowOpacity, style.ShadowColor);
			}
			int radius = Math.Max(0, Math.Min(style.CornerRadius, Math.Min(r.Width, r.Height) / 2));
			if (style.Background.mAlpha > 0) ModUIPaint.RoundedRect(r, radius, style.Background);
			DrawPopupBackgroundImage(style, r);
			if (style.BorderColor.HasValue)
			{
				if (style.BorderThickness > 0) ModUIPaint.RoundedOutline(r, radius, style.BorderColor.Value, style.BorderThickness);
			}
			else
			{
				ModUIPaint.ControlFrame(r, radius, ModUIFramework.CurrentTheme, false, Math.Max(1, style.BorderThickness));
			}
			int innerX = r.X + spec.Padding;
			int cy = r.Y + spec.Padding;
			if (!string.IsNullOrEmpty(spec.Title))
			{
				PopupText(spec.Title, innerX + 2, cy + 4, style.TitleColor, DrawStringJustification.DS_ALIGN_LEFT, spec.FontId);
				ModDrawApi.DrawLine(innerX, cy + 24, r.Right - spec.Padding, cy + 24, 1, style.DividerColor);
				cy += 26;
			}
			for (int i = 0; i < spec.Items.Count; i++)
			{
				ModPopupMenuItem item = spec.Items[i]; if (item == null) continue;
				ModUIRect ir = st.Handle.ItemRects[i];
				if (item.Kind == ModPopupMenuItemKind.Separator) { ModDrawApi.DrawLine(ir.X, ir.Y, ir.Right, ir.Y, 1, style.DividerColor); continue; }
				if (item.Kind == ModPopupMenuItemKind.Header) { PopupText(item.Text, ir.X + 2, ir.Y + 3, style.HeaderColor, DrawStringJustification.DS_ALIGN_LEFT, spec.FontId); continue; }
				bool hov = i == st.HoverIndex && !item.Disabled;
				if (hov) ModUIPaint.RoundedRect(ir, Math.Min(5, radius), style.HoverBackground);
				SexyColor fg = item.Disabled ? style.DisabledTextColor : (item.Checked ? style.CheckedTextColor : style.TextColor);
				int tx = ir.X + 8;
				if (item.Kind == ModPopupMenuItemKind.Checkbox)
				{
					ModUIRect box = new ModUIRect(ir.X + 6, ir.Y + (ir.Height - 15) / 2, 15, 15);
					ModUIPaint.RoundedRect(box, 3, item.Checked ? style.CheckboxCheckedBackground : style.CheckboxBackground);
					ModUIPaint.ControlFrame(box, 3, ModUIFramework.CurrentTheme, item.Checked, 1);
					if (item.Checked) PopupText("✓", box.X + box.Width / 2, box.Y - 2, style.CheckboxCheckColor, DrawStringJustification.DS_ALIGN_CENTER, spec.FontId);
					tx = ir.X + 30;
				}
				else if (item.Kind == ModPopupMenuItemKind.Radio)
				{
					int cx = ir.X + 14, cyR = ir.Y + ir.Height / 2;
					ModUIPaint.Circle(cx, cyR, 7, item.Checked ? new SexyColor(255, 225, 132) : new SexyColor(160, 132, 104));
					ModUIPaint.Circle(cx, cyR, 6, new SexyColor(44, 32, 32, 240));
					if (item.Checked) ModUIPaint.Circle(cx, cyR, 4, new SexyColor(255, 228, 146));
					tx = ir.X + 30;
				}
				int textY = ir.Y + Math.Max(2, (ir.Height - (PopupTextH(spec.FontId) <= 0 ? 18 : PopupTextH(spec.FontId))) / 2);
				PopupText(item.Text, tx, textY, fg, DrawStringJustification.DS_ALIGN_LEFT, spec.FontId);
				if (!string.IsNullOrEmpty(item.Shortcut)) PopupText(item.Shortcut, ir.Right - 8, textY, new SexyColor(196, 174, 146, 230), DrawStringJustification.DS_ALIGN_RIGHT, spec.FontId);
			}
		}
		private static int PopupItemAt(PopupState st, int x, int y)
		{
			for (int i = 0; i < st.Handle.ItemRects.Count; i++)
			{
				ModPopupMenuItem item = i < st.Spec.Items.Count ? st.Spec.Items[i] : null;
				if (item == null || item.Kind == ModPopupMenuItemKind.Separator || item.Kind == ModPopupMenuItemKind.Header) continue;
				if (st.Handle.ItemRects[i].Contains(x, y)) return i;
			}
			return -1;
		}
		private static void PopupClick(PopupState st, int x, int y)
		{
			ModPopupMenuSpec spec = st.Spec; ModUIRect r = st.Handle.RectValue;
			if (!r.Contains(x, y)) { if (spec.CloseOnOutsideClick) CloseActivePopupMenu(); return; }
			int idx = PopupItemAt(st, x, y); if (idx < 0) return;
			ModPopupMenuItem item = spec.Items[idx]; if (item == null || item.Disabled) return;
			if (item.Kind == ModPopupMenuItemKind.Checkbox) item.Checked = !item.Checked;
			else if (item.Kind == ModPopupMenuItemKind.Radio) { for (int i = 0; i < spec.Items.Count; i++) if (spec.Items[i] != null && spec.Items[i].Kind == ModPopupMenuItemKind.Radio) spec.Items[i].Checked = ReferenceEquals(spec.Items[i], item); }
			try { if (item.OnInvoke != null) item.OnInvoke(item); } catch (Exception ex) { try { ModDiagnostics.Log("PopupMenu", ex.Message); } catch { } }
			bool keep = item.KeepOpen && item.Kind != ModPopupMenuItemKind.Normal;
			if (!keep) { CloseActivePopupMenu(); return; }
			if (st.Widget != null) { st.Widget.Invalidate(); ModUIFramework.Touch(); }
		}
		/// <summary>打开锚定弹出列表（同一时刻只保留一个）。坐标为屏幕逻辑像素；自动夹紧到屏幕内。</summary>
		public static ModPopupMenuHandle OpenPopupMenu(ModPopupMenuSpec spec)
		{
			if (spec == null) return null;
			CloseActivePopupMenu();
			PopupState st = new PopupState { Spec = spec, HoverIndex = -1 };
			ModPopupMenuHandle handle = new ModPopupMenuHandle { Spec = spec }; st.Handle = handle;
			PopupLayout(st);
			ModUIRect r = handle.RectValue;
			ModCustomWidget w = new ModCustomWidget
			{
				Id = string.IsNullOrEmpty(spec.Id) ? "mod_popup_menu" : "mod_popup_menu:" + spec.Id, Rect = new ModUIRect(0, 0, st.ScreenW, st.ScreenH), ZOrder = 6100,
				Visible = true, Enabled = true, Focusable = true, ClipToPanel = false, AllowAboveModal = true, DrawInNonLevelScenes = true, Tag = st, OnDraw = PopupDraw
			};
			w.OnPointerMove = delegate(ModCustomWidget cw, ModUIPointerEvent e)
			{
				int hi = PopupItemAt(st, e.X, e.Y);
				if (hi != st.HoverIndex) { st.HoverIndex = hi; cw.Invalidate(); }
			};
			w.OnClick = delegate(ModCustomWidget cw, ModUIPointerEvent e) { PopupClick(st, e.X, e.Y); };
			w.OnRightClick = delegate(ModCustomWidget cw, ModUIPointerEvent e) { if (spec.CloseOnOutsideClick) CloseActivePopupMenu(); };
			ModCustomWidget added = AddCustomWidget(w);
			handle.WidgetHandle = added != null ? added.Handle : 0; st.Widget = added;
			lock (sPopupGate) sPopup = st;
			return handle;
		}
		public static bool CloseActivePopupMenu()
		{
			PopupState st; lock (sPopupGate) { st = sPopup; sPopup = null; }
			if (st == null) return false;
			try { if (st.Handle != null) st.Handle.WidgetHandle = 0; } catch { }
			try { if (st.Widget != null && ModUIFramework.FindWidget(st.Widget.Handle) != null) ModUIFramework.RemoveWidget(st.Widget.Handle); } catch { }
			try { if (st.Spec != null && st.Spec.OnClosed != null) st.Spec.OnClosed(); } catch { }
			return true;
		}
		public static void ClosePopupMenu(ModPopupMenuHandle handle) { if (handle != null) CloseActivePopupMenu(); }
		public static ModPopupMenuHandle GetActivePopupMenu() { lock (sPopupGate) return sPopup != null ? sPopup.Handle : null; }
		public static bool IsPopupMenuOpen { get { ModPopupMenuHandle h = GetActivePopupMenu(); return h != null && h.IsOpen; } }
		public static void ClosePopupMenus() { CloseActivePopupMenu(); }
	}
}
