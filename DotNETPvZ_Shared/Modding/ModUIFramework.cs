// Owner-scoped retained UI framework layered on the original ModUIApi facade.
// All coordinates are logical pixels (same coordinate space as ModDrawApi).
using System;
using System.Collections.Generic;
using System.Reflection;
using Microsoft.Xna.Framework;
using Microsoft.Xna.Framework.Graphics;
using Sexy;
using Sexy.TodLib;

namespace Lawn.Modding
{
	public enum ModUILayer { AboveGame = 0, AboveVanillaHUD = 100, AboveDialogs = 200 }
	public enum ModUIAnchor { LeftTop, TopCenter, RightTop, CenterLeft, Center, CenterRight, LeftBottom, BottomCenter, RightBottom, Stretch }
	public enum ModUIState { Normal, Hovered, Pressed, Disabled, Selected }
	public enum ModUIPointerButton { Left, Right, Middle }
	public enum ModUILifecycle { Persistent, Level, Session }
	public enum ModUIVisibility { Always, InGame, Paused, InMenu }

	public struct ModUIRect
	{
		public int X, Y, Width, Height;
		public ModUIRect(int x, int y, int w, int h) { X = x; Y = y; Width = w; Height = h; }
		public int Right { get { return X + Width; } }
		public int Bottom { get { return Y + Height; } }
		public bool Contains(float x, float y) { return x >= X && y >= Y && x < X + Width && y < Y + Height; }
		public bool Contains(ModUIRect r) { return r.X >= X && r.Y >= Y && r.Right <= Right && r.Bottom <= Bottom; }
		public ModUIRect Intersect(ModUIRect r) { int l = Math.Max(X, r.X), t = Math.Max(Y, r.Y), rr = Math.Min(Right, r.Right), b = Math.Min(Bottom, r.Bottom); return rr <= l || b <= t ? new ModUIRect(l, t, 0, 0) : new ModUIRect(l, t, rr - l, b - t); }
	}

	public sealed class ModUIPointerEvent
	{
		public int X, Y; public float DeltaX, DeltaY; public ModUIPointerButton Button; public bool IsTouch, Handled;
		internal ModCustomWidget mWidget;
		public ModCustomWidget Widget { get { return this.mWidget; } }
		public void Consume() { this.Handled = true; }
	}

	/// <summary>Retained custom widget: WM_PAINT OnDraw + pointer/keyboard/drag state machine. Invalid handles are ignored safely.</summary>
	public sealed class ModCustomWidget
	{
		public int Handle { get; internal set; }
		public string Id { get; set; }
		public string Owner { get; internal set; }
		public int PanelHandle { get; internal set; }
		public ModUIRect Rect;
		public int ZOrder;
		/// <summary>true 时该全局浮层（建议 ZOrder 高于 6000）即使存在模态面板也可接收点击，供右键菜单式弹出列表使用。</summary>
		public bool AllowAboveModal;
		/// <summary>是否允许在非关卡场景（主菜单、禅境花园、智慧树等）绘制并命中该全局控件；默认 false。</summary>
		public bool DrawInNonLevelScenes;
		internal ModOwner CachedOwner;
		internal ModDrawContext CachedDrawContext;
		internal int LastClickMs, ClickCount;
		public bool Visible = true, Enabled = true, Selected, Focusable, Draggable, ShowFocusRing = true, ClipToPanel = true;
		public string Tooltip; public int TooltipDelayMs = 500;
		public object Data, Tag;
		/// <summary>悬停/开关切换音效（ModSoundRegistry 的 soundId），空则继承主题。</summary>
		public string HoverSound, ToggleOnSound, ToggleOffSound;
		internal bool IsDead;
		public ModUIState State { get; internal set; }
		public bool IsFocused { get; internal set; }
		public bool IsHovered { get; internal set; }
		public bool IsPressed { get; internal set; }
		public bool IsDragging { get; internal set; }
		public int? StyleRole; // optional caller-defined built-in role marker
		public Action<ModCustomWidget, ModDrawContext> OnDraw;
		public Func<ModCustomWidget, int, int, bool> HitTest;
		public Action<ModCustomWidget, ModUIPointerEvent> OnPointerDown, OnPointerMove, OnPointerUp, OnPointerCancel, OnWheel, OnHoverEnter, OnHoverLeave, OnDragStart, OnDrag, OnDragEnd, OnFocus, OnBlur;
		public Action<ModCustomWidget, ModUIPointerEvent> OnClick, OnDoubleClick, OnLongPress, OnRightClick;
		/// <summary>返回 true 表示按键已被消费。Tab/Enter/Esc 的焦点导航先于该回调。</summary>
		public Func<ModCustomWidget, int, bool> OnKeyDown;
		/// <summary>当前控件获得焦点时接收 IME/软键盘/宿主提交文本；返回 true 表示已消费。</summary>
		internal Func<string, bool> OnTextInput;
		public ModCustomWidget SetRect(int x, int y, int w, int h) { Rect = new ModUIRect(x, y, w, h); ModUIFramework.Touch(); ModUIFramework.InvalidateWidget(this); return this; }
		public ModCustomWidget SetVisible(bool v) { Visible = v; if (!v) ModUIFramework.ReleaseWidget(this, false); return this; }
		public ModCustomWidget TooltipText(string text, int delayMs = 500) { Tooltip = text; TooltipDelayMs = Math.Max(0, delayMs); return this; }
		public ModCustomWidget SetSelected(bool v) { Selected = v; ModUIFramework.InvalidateWidget(this); return this; }
		public ModCustomWidget WithData(object data) { Data = data; ModUIFramework.InvalidateWidget(this); return this; }
		/// <summary>返回控件当前所属面板（全局控件返回 null）。</summary>
		public ModPanel Panel { get { return this.PanelHandle > 0 ? ModUIFramework.FindPanel(this.PanelHandle) : null; } }
		public void Invalidate() { ModUIFramework.InvalidateWidget(this); }
	}

	public sealed class ModPanelSpec
	{
		public string Id, Title;
		public int X, Y, Width = 360, Height = 240;
		public bool Visible = true, Modal, PauseGame, CloseOnEscape = true, CloseOnBack = true, CloseOnOutsideClick, ClipContent = true, Draggable;
		/// <summary>将静态面板整帧缓存到离屏 RenderTarget；自绘内容变化时调用 Invalidate() 使缓存失效。</summary>
		public bool CacheToRenderTarget = true;
		public int ZOrder;
		public ModUILayer Layer = ModUILayer.AboveVanillaHUD;
		public ModUILifecycle Lifecycle = ModUILifecycle.Level;
		/// <summary>声明式场景显隐：Always / InGame（关卡进行中）/ Paused / InMenu（菜单或未开局）。</summary>
		public ModUIVisibility VisibleIn = ModUIVisibility.Always;
		/// <summary>可选动态条件（每帧绘制/命中/布局前求值）；异常视为隐藏。</summary>
		public Func<bool> When;
		public SexyColor? BackgroundColor, BorderColor, TitleColor;
		public string BackgroundArtId, ThemeId, FontId;
		public ModUIAnchor Anchor = ModUIAnchor.LeftTop;
		public int MarginLeft, MarginTop, MarginRight, MarginBottom;
		public Action<ModPanel> OnClose, OnShow, OnHide;
		public Action<ModPanel, ModDrawContext> OnDraw;
		public Action<ModPanel, ModUIPointerEvent> OnPointerDown, OnPointerMove, OnPointerUp;
		public Action<ModPanel, int> OnKeyDown;
	}

	public sealed class ModPanel
	{
		public int Handle { get; internal set; } public string Id; public string Owner; public ModPanelSpec Spec; public ModUIRect Rect; public bool IsOpen { get; internal set; }
		internal ModOwner CachedOwner;
		internal ModDrawContext CachedDrawContext;
		internal int VisibilityEpoch;
		internal bool VisibilityValue;
		internal long VisualVersion;
		internal RenderTarget2D CacheTarget;
		internal bool CacheValid;
		internal long CacheGlobalVersion;
		internal long CachePanelVersion;
		internal int CacheRectX, CacheRectY, CacheRectWidth, CacheRectHeight;
		internal int CachePixelWidth, CachePixelHeight;
		public bool Modal { get { return this.Spec.Modal; } set { this.Spec.Modal = value; } }
		public bool PauseGame { get { return this.Spec.PauseGame; } set { this.Spec.PauseGame = value; } }
		public bool Visible { get { return this.Spec.Visible; } set { this.Spec.Visible = value; ModUIFramework.OnVisibilityChanged(this); } }
		public int ZOrder { get { return this.Spec.ZOrder; } set { this.Spec.ZOrder = value; } }
		public ModUILayer Layer { get { return this.Spec.Layer; } set { this.Spec.Layer = value; } }
		public void Close() { ModUIFramework.ClosePanel(this, true); }
		public void Move(int x, int y) { this.Spec.Anchor = ModUIAnchor.LeftTop; this.Spec.X = x; this.Spec.Y = y; ModUIFramework.Touch(); ModUIFramework.Relayout(); }
		public void Invalidate() { ModUIFramework.InvalidatePanel(this); }
	}

	public sealed class ModUITheme
	{
		public string Id, Name, OwnerId, FontId;
		public SexyColor Backdrop = new SexyColor(0, 0, 0, 120), PanelBackground = new SexyColor(30, 38, 48, 248), PanelTitle = new SexyColor(255, 224, 120);
		public SexyColor Surface = new SexyColor(53, 66, 78, 248), SurfaceHover = new SexyColor(73, 92, 106, 250), SurfacePressed = new SexyColor(38, 49, 58, 250), SurfaceSelected = new SexyColor(58, 112, 108, 250), SurfaceDisabled = new SexyColor(50, 54, 58, 210);
		public SexyColor Border = new SexyColor(171, 159, 122), BorderHover = new SexyColor(238, 213, 145), Accent = new SexyColor(94, 190, 174), Text = new SexyColor(245, 245, 240), TextMuted = new SexyColor(160, 172, 178), TextDisabled = new SexyColor(112, 118, 120), Danger = new SexyColor(225, 92, 82), Shadow = new SexyColor(0, 0, 0, 110);
		/// <summary>控件外框：默认黑灰纵向渐变（上 ControlFrameTop → 下 ControlFrameBottom），不再使用高亮浅色描边；可在自定义主题中覆盖。</summary>
		public SexyColor ControlFrameTop = new SexyColor(96, 100, 106), ControlFrameBottom = new SexyColor(24, 26, 30);
		/// <summary>悬停/聚焦时的控件外框渐变（灰色略提亮，仍为黑灰系，避免刺眼白圈）。</summary>
		public SexyColor ControlFrameHoverTop = new SexyColor(142, 146, 152), ControlFrameHoverBottom = new SexyColor(58, 62, 68);
		public int Padding = 10, Gap = 8, ButtonHeight = 34, CornerRadius = 3;
		public string ButtonNormalArt, ButtonHoverArt, ButtonPressedArt, ButtonDisabledArt, PanelArt;
		public string HoverSound, ToggleSound;
		/// <summary>九宫格 9 张独立切图，顺序 TL,T,TR,L,C,R,BL,B,BR；为空时退回纯色表面。</summary>
		public string[] NineSliceArt;
	}

	public sealed class ModKeyBindingSpec
	{
		public string Id, Description; public int KeyCode, Priority; public bool Enabled = true; public Func<bool> When; public Func<ModKeyBinding, int, bool> Callback;
	}
	public sealed class ModKeyBinding { public int Handle; public string Id, Owner; public ModKeyBindingSpec Spec; public int KeyCode { get { return this.Spec.KeyCode; } set { this.Spec.KeyCode = value; } } }
	public sealed class ModUIWorldPoint { public int X, Y, Row, Col; public bool Valid; public object Board; }

	public sealed partial class ModButtonSpec
	{
		public string IconArtId; public SexyColor? HoverColor, DisabledColor, TextColor, IconTint;
		public bool Disabled, Selected, Toggle, Draggable, ClipToPanel = true, ShowFocusRing = true; public string Tooltip; public string[] NineSliceArt; public int IconSize = 24; public int IconGap = 6; /// <summary>0 居中（兼容默认）、1 靠左、2 靠右。</summary>
		public int TextAlign; public int ZOrder; public string ClickSound, HoverSound, ToggleOnSound, ToggleOffSound;
	}
	public sealed class ModProgressSpec { public int X, Y, Width, Height = 12; public float Value; public string Text, FontId; public SexyColor? FillColor; public bool ShowPercent = true; }
	public sealed class ModSliderSpec { public int X, Y, Width, Height = 28; public float Min, Max = 1f, Value, Step; public Action<float> OnChanged; public string FontId; public string Tooltip; public bool ShowValue = false; }
	public sealed class ModDropdownSpec { public int X, Y, Width, Height = 34; public string[] Items; public int SelectedIndex = -1; public Action<int> OnSelect; public string FontId; public string Tooltip; public bool Disabled; }
	public sealed class ModUISelectableSpec { public int X, Y, Width, Height = 30; public string Text, FontId, Tooltip; public bool Selected, Disabled, Radio; public Action<ModSelectableWidget> OnChanged; public Action OnClick; }
	public sealed class ModSelectableWidget { public ModCustomWidget Widget; public bool Selected { get { return this.Widget.Selected; } set { this.Widget.Selected = value; ModUIFramework.Touch(); } } public string Text { get { return (string)this.Widget.Data; } set { this.Widget.Data = value; ModUIFramework.Touch(); ModUIFramework.InvalidateWidget(this.Widget); } } }
	public sealed class ModUIHudLayout { public ModUIRect Screen, SafeArea, SeedBank, TopMenuButton, ShovelSlot; }

	public sealed class ModDragState
	{
		public ModCustomWidget Source; public int StartX, StartY, X, Y; public float DeltaX, DeltaY; public bool Active; public object Payload { get { return this.Source != null ? this.Source.Data : null; } }
	}

	/// <summary>Drawing helpers for rounded panels, gradients, shadows, nine-slice art and clipping. Logical pixel coordinates.</summary>
	public static class ModUIPaint
	{
		public static void RoundedRect(ModUIRect r, int radius, SexyColor color)
		{
			if (r.Width <= 0 || r.Height <= 0 || color.mAlpha == 0) return;
			radius = Math.Max(0, Math.Min(radius, Math.Min(r.Width, r.Height) / 2));
			if (radius == 0) { ModDrawApi.FillRect(r.X, r.Y, r.Width, r.Height, color); return; }
			// 整块圆角矩形用一张缓存的 alpha 遮罩一次提交；逐行 FillRect 会让每行都单独开始/结束一个 SpriteBatch 批次。
			if (ModRendering.FillRoundedShape(r.X, r.Y, r.Width, r.Height, radius, 0, false, color.Color)) return;
			for (int y = 0; y < r.Height; y++)
			{
				int d = y < radius ? radius - y - 1 : (y >= r.Height - radius ? y - (r.Height - radius) : 0);
				int inset = d > 0 ? radius - (int)Math.Sqrt(Math.Max(0, radius * radius - d * d)) : 0;
				ModDrawApi.FillRect(r.X + inset, r.Y + y, Math.Max(0, r.Width - inset * 2), 1, color);
			}
		}
		public static void RoundedOutline(ModUIRect r, int radius, SexyColor color, int thickness = 1)
		{
			if (r.Width <= 0 || r.Height <= 0) return; thickness = Math.Max(1, thickness); radius = Math.Max(0, Math.Min(radius, Math.Min(r.Width, r.Height) / 2));
			if (ModRendering.FillRoundedShape(r.X, r.Y, r.Width, r.Height, radius, thickness, true, color.Color)) return;
			for (int y = 0; y < r.Height; y++)
			{
				int d = y < radius ? radius - y - 1 : (y >= r.Height - radius ? y - (r.Height - radius) : 0); int inset = d > 0 ? radius - (int)Math.Sqrt(Math.Max(0, radius * radius - d * d)) : 0; int lx = r.X + inset, rx = r.Right - inset;
				if (y < thickness || y >= r.Height - thickness) ModDrawApi.FillRect(lx, r.Y + y, Math.Max(0, rx - lx), 1, color);
				else { ModDrawApi.FillRect(lx, r.Y + y, Math.Min(thickness, Math.Max(0, rx - lx)), 1, color); if (rx - lx > thickness) ModDrawApi.FillRect(rx - thickness, r.Y + y, thickness, 1, color); }
			}
		}
		/// <summary>黑灰纵向渐变圆角描边：用于控件外框/聚焦框（渐变本身不依赖主题，颜色由主题 ControlFrame* 提供）。</summary>
		public static void GradientRoundedOutline(ModUIRect r, int radius, SexyColor top, SexyColor bottom, int thickness = 1)
		{
			if (r.Width <= 0 || r.Height <= 0) return; thickness = Math.Max(1, thickness); radius = Math.Max(0, Math.Min(radius, Math.Min(r.Width, r.Height) / 2));
			for (int y = 0; y < r.Height; y++)
			{
				float t = r.Height <= 1 ? 0f : (float)y / (r.Height - 1);
				SexyColor c = new SexyColor(
					(byte)Math.Round(top.mRed + (bottom.mRed - top.mRed) * t), (byte)Math.Round(top.mGreen + (bottom.mGreen - top.mGreen) * t),
					(byte)Math.Round(top.mBlue + (bottom.mBlue - top.mBlue) * t), (byte)Math.Round(top.mAlpha + (bottom.mAlpha - top.mAlpha) * t));
				int d = y < radius ? radius - y - 1 : (y >= r.Height - radius ? y - (r.Height - radius) : 0);
				int inset = d > 0 ? radius - (int)Math.Sqrt(Math.Max(0, radius * radius - d * d)) : 0;
				int lx = r.X + inset, rx = r.Right - inset;
				if (y < thickness || y >= r.Height - thickness) ModDrawApi.FillRect(lx, r.Y + y, Math.Max(0, rx - lx), 1, c);
				else
				{
					ModDrawApi.FillRect(lx, r.Y + y, Math.Min(thickness, Math.Max(0, rx - lx)), 1, c);
					if (rx - lx > thickness) ModDrawApi.FillRect(rx - thickness, r.Y + y, thickness, 1, c);
				}
			}
		}
		/// <summary>控件统一外框：按主题 ControlFrame* 绘制黑灰渐变框；highlight=true 用于悬停/聚焦的灰色渐变，仍保持低亮度。</summary>
		public static void ControlFrame(ModUIRect r, int radius, ModUITheme th, bool highlight = false, int thickness = 1)
		{
			if (r.Width <= 0 || r.Height <= 0) return;
			SexyColor top = highlight ? (th != null ? th.ControlFrameHoverTop : new SexyColor(142, 146, 152)) : (th != null ? th.ControlFrameTop : new SexyColor(96, 100, 106));
			SexyColor bottom = highlight ? (th != null ? th.ControlFrameHoverBottom : new SexyColor(58, 62, 68)) : (th != null ? th.ControlFrameBottom : new SexyColor(24, 26, 30));
			GradientRoundedOutline(r, radius, top, bottom, thickness);
		}
		public static void GradientRect(ModUIRect r, SexyColor top, SexyColor bottom, bool horizontal = false)
		{
			if (r.Width <= 0 || r.Height <= 0) return;
			// One cached 64px gradient ramp stretched across the rect: a single quad instead of up to 64 FillRects.
			if (ModRendering.DrawGradientRect(r.X, r.Y, r.Width, r.Height, top.Color, bottom.Color, horizontal)) return;
			int bands = Math.Min(64, Math.Max(1, horizontal ? r.Width : r.Height));
			for (int i = 0; i < bands; i++)
			{
				float t = bands <= 1 ? 0f : (float)i / (bands - 1);
				SexyColor c = new SexyColor((byte)(top.mRed + (bottom.mRed - top.mRed) * t), (byte)(top.mGreen + (bottom.mGreen - top.mGreen) * t), (byte)(top.mBlue + (bottom.mBlue - top.mBlue) * t), (byte)(top.mAlpha + (bottom.mAlpha - top.mAlpha) * t));
				if (horizontal) { int x0 = r.X + r.Width * i / bands, x1 = r.X + r.Width * (i + 1) / bands; ModDrawApi.FillRect(x0, r.Y, Math.Max(0, x1 - x0), r.Height, c); }
				else { int y0 = r.Y + r.Height * i / bands, y1 = r.Y + r.Height * (i + 1) / bands; ModDrawApi.FillRect(r.X, y0, r.Width, Math.Max(0, y1 - y0), c); }
			}
		}
		public static void Shadow(ModUIRect r, int spread = 8, byte alpha = 90)
		{
			if (r.Width <= 0 || r.Height <= 0 || alpha == 0) return;
			if (ModRendering.DrawShadowRect(r.X, r.Y, r.Width, r.Height, spread, alpha)) return;
			for (int i = spread; i >= 1; i--) ModDrawApi.FillRect(r.X - i, r.Y - i + spread / 2, r.Width + i * 2, r.Height + i * 2, new SexyColor(0, 0, 0, (byte)(alpha * (spread - i + 1) / (spread * 2))));
		}
		public static void Circle(int cx, int cy, int radius, SexyColor color)
		{
			if (radius < 0 || color.mAlpha == 0) return;
			if (ModRendering.FillCircle(cx, cy, radius, color.Color)) return;
			for (int y = -radius; y <= radius; y++) { int w = (int)Math.Sqrt(Math.Max(0, radius * radius - y * y)); ModDrawApi.FillRect(cx - w, cy + y, w * 2 + 1, 1, color); }
		}
		public static bool PolygonClip(ModUIShapeMask mask) { return ModUIFramework.PushMask(mask); }
		/// <summary>九宫格绘制：九张独立图片按边缘尺寸拉伸拼接（TL,T,TR,L,C,R,BL,B,BR）。</summary>
		public static bool NineSlice(ModUIRect r, string[] art, int cornerW, int cornerH)
		{
			if (art == null || art.Length != 9 || r.Width <= 0 || r.Height <= 0) return false;
			cornerW = Math.Max(0, Math.Min(cornerW, r.Width / 2)); cornerH = Math.Max(0, Math.Min(cornerH, r.Height / 2));
			int[] xs = { r.X, r.X + cornerW, r.Right - cornerW, r.Right }, ys = { r.Y, r.Y + cornerH, r.Bottom - cornerH, r.Bottom };
			bool ok = true;
			ModRendering.BeginOperation();
			try
			{
				for (int row = 0; row < 3; row++) for (int col = 0; col < 3; col++) { int idx = row * 3 + col; if (string.IsNullOrEmpty(art[idx])) continue; int w = xs[col + 1] - xs[col], h = ys[row + 1] - ys[row]; if (w > 0 && h > 0) ok &= ModDrawApi.DrawImageStretched(art[idx], xs[col], ys[row], w, h); }
				return ok;
			}
			finally { ModRendering.EndOperation(); }
		}
	}

	public sealed class ModUIShapeMask { public int Mode; public ModUIRect Rect; public int Cx, Cy, Radius; public int[] Points; }

	public static partial class ModUIApi
	{
		public static ModPanel AddPanel(ModPanelSpec spec) { return ModUIFramework.AddPanel(spec); }
		public static bool RemovePanel(int handle) { return ModUIFramework.RemovePanel(handle); }
		public static ModPanel GetPanel(int handle) { return ModUIFramework.FindPanel(handle); }
		public static ModPanel[] GetPanels() { return ModUIFramework.GetPanels(); }
		public static bool IsWidgetAlive(int widgetHandle) { return ModUIFramework.FindWidget(widgetHandle) != null; }
		public static bool IsPanelAlive(int panelHandle) { return ModUIFramework.FindPanel(panelHandle, false) != null; }
		public static bool RemoveWidgetByHandle(int widgetHandle) { return ModUIFramework.RemoveWidget(widgetHandle); }
		public static int RemoveWidgetsByOwner(string ownerId) { return ModUIFramework.ClearByOwner(ownerId); }
		public static ModCustomWidget AddCustomWidget(ModCustomWidget widget) { return ModUIFramework.AddWidget(widget, 0, null); }
		public static ModCustomWidget AddCustomWidget(int panelHandle, ModCustomWidget widget) { return ModUIFramework.AddWidget(widget, panelHandle, null); }
		public static ModCustomWidget AddCustomWidget(int panelHandle, string id, ModUIRect rect, Action<ModCustomWidget, ModDrawContext> draw) { return ModUIFramework.AddWidget(new ModCustomWidget { Id = id, Rect = rect, OnDraw = draw }, panelHandle, null); }
		public static void RegisterTheme(ModUITheme theme) { ModUIFramework.RegisterTheme(theme); }
		public static bool SetTheme(string themeId) { return ModUIFramework.SetTheme(themeId); }
		public static ModUITheme CurrentTheme { get { return ModUIFramework.CurrentTheme; } }
		public static ModKeyBinding RegisterKeyBinding(ModKeyBindingSpec spec) { return ModUIFramework.RegisterBinding(spec); }
		public static bool UnregisterKeyBinding(string id) { return ModUIFramework.UnregisterBinding(id); }
		public static ModUIWorldPoint PointerHitTest(float logicalX, float logicalY) { return ModUIFramework.PointerHitTest(logicalX, logicalY); }
		public static ModUIHudLayout GetHudLayout() { return ModUIFramework.GetHudLayout(); }
		public static ModUIRect ResolveAnchor(ModUIRect parent, ModUIAnchor anchor, int width, int height, int marginLeft = 0, int marginTop = 0, int marginRight = 0, int marginBottom = 0) { return ModUIFramework.ResolveAnchor(parent, anchor, width, height, marginLeft, marginTop, marginRight, marginBottom); }
		public static ModDragState DragState { get { return ModUIFramework.Drag; } }
		public static void SetTooltip(int widgetHandle, string text, int delayMs = 500) { ModCustomWidget w = ModUIFramework.FindWidget(widgetHandle); if (w != null) w.TooltipText(text, delayMs); }
		public static bool IsGamePausedByUI { get { return ModUIFramework.IsPaused; } }
		public static bool HandleWheel(int delta) { return ModUIFramework.HandleWheel(delta) || ModDialogApi.HandleWheel(delta); }
		public static bool HandlePointerMove(float x, float y) { return ModUIFramework.HandlePointerMove(x, y); }
		public static bool HandlePointerUp(float x, float y, ModUIPointerButton button = ModUIPointerButton.Left) { return ModUIFramework.HandlePointerUp(x, y, button); }
		/// <summary>高级宿主/测试用：直接派发指定按钮的指针事件（触摸桥默认派发 Left）。</summary>
		public static bool HandlePointerDown(float x, float y, ModUIPointerButton button = ModUIPointerButton.Left, bool isTouch = false) { return ModUIFramework.HandlePointerDown(x, y, button, isTouch); }
	}

	/// <summary>Built-in custom widgets implemented with the same public retained widget contract available to MODs.</summary>
	public static partial class ModUIWidgets
	{
		private static SexyColor ColorOr(SexyColor? c, SexyColor fallback) { return c ?? fallback; }
		public static ModCustomWidget AddButton(int panelHandle, ModButtonSpec spec)
		{
			if (spec == null) throw new ArgumentNullException("spec"); if (spec.Width <= 0 || spec.Height <= 0) throw new ArgumentException("Button dimensions must be positive.");
			ModUITheme th = ModUIApi.CurrentTheme;
			ModCustomWidget w = new ModCustomWidget { Id = "button:" + (spec.Text ?? string.Empty), Rect = new ModUIRect(spec.X, spec.Y, spec.Width, spec.Height), Visible = true, Enabled = !spec.Disabled, Focusable = spec.WantsFocus, Draggable = spec.Draggable, Selected = spec.Selected, ClipToPanel = spec.ClipToPanel, ShowFocusRing = spec.ShowFocusRing, Tooltip = spec.Tooltip, ZOrder = spec.ZOrder, Data = spec };
			w.OnClick = delegate(ModCustomWidget cw, ModUIPointerEvent e)
			{
				if (spec.Toggle) cw.Selected = !cw.Selected;
				string sfx = spec.ClickSound; if (spec.Toggle) sfx = cw.Selected ? (spec.ToggleOnSound ?? sfx) : (spec.ToggleOffSound ?? sfx);
				if (!string.IsNullOrEmpty(sfx)) { try { ModAudioApi.Play(sfx, 1f, 1f); } catch { } }
				if (spec.OnClick != null) spec.OnClick();
			};
			w.OnDraw = delegate(ModCustomWidget cw, ModDrawContext d)
			{
				ModButtonSpec b = spec; ModUIState st = cw.State; SexyColor fill = st == ModUIState.Disabled ? ColorOr(spec.DisabledColor, th.SurfaceDisabled) : (st == ModUIState.Pressed ? ColorOr(spec.PressedColor, th.SurfacePressed) : (st == ModUIState.Selected ? th.SurfaceSelected : (st == ModUIState.Hovered ? ColorOr(spec.HoverColor, th.SurfaceHover) : ColorOr(spec.NormalColor, th.Surface))));
				string[] art = spec.NineSliceArt ?? th.NineSliceArt; string single = st == ModUIState.Disabled ? th.ButtonDisabledArt : (st == ModUIState.Pressed ? th.ButtonPressedArt : (st == ModUIState.Hovered ? th.ButtonHoverArt : th.ButtonNormalArt));
				bool painted = false; if (!string.IsNullOrEmpty(single)) painted = ModDrawApi.DrawImageStretched(single, cw.Rect.X, cw.Rect.Y, cw.Rect.Width, cw.Rect.Height);
				if (!painted && art != null) painted = ModUIPaint.NineSlice(cw.Rect, art, Math.Min(12, cw.Rect.Height / 2), Math.Min(12, cw.Rect.Height / 2));
				if (!painted) { ModUIPaint.RoundedRect(cw.Rect, th.CornerRadius, fill); ModUIPaint.ControlFrame(cw.Rect, th.CornerRadius, th, st == ModUIState.Hovered || cw.IsFocused); }
				SexyColor tc = ColorOr(spec.TextColor, st == ModUIState.Disabled ? th.TextDisabled : th.Text);
				int iconW = string.IsNullOrEmpty(spec.IconArtId) ? 0 : spec.IconSize + spec.IconGap; int tw = ModDrawApi.MeasureTextWidth(spec.Text ?? string.Empty, spec.FontId ?? th.FontId); int total = iconW + tw; int start = spec.TextAlign == 1 ? cw.Rect.X + 8 : (spec.TextAlign == 2 ? cw.Rect.Right - total - 8 : cw.Rect.X + Math.Max(4, (cw.Rect.Width - total) / 2)); int ty = cw.Rect.Y + Math.Max(0, (cw.Rect.Height - ModDrawApi.MeasureTextHeight(spec.FontId ?? th.FontId)) / 2);
				if (!string.IsNullOrEmpty(spec.IconArtId)) ModDrawApi.DrawImageStretched(spec.IconArtId, start, cw.Rect.Y + Math.Max(0, (cw.Rect.Height - spec.IconSize) / 2), spec.IconSize, spec.IconSize);
				if (!string.IsNullOrEmpty(spec.Text)) ModDrawApi.DrawText(spec.Text, start + iconW, ty, tc, DrawStringJustification.DS_ALIGN_LEFT, 1f, spec.FontId ?? th.FontId);
			};
			w.OnHoverEnter = delegate(ModCustomWidget c, ModUIPointerEvent e) { if (!c.Enabled) return; string hs = spec.HoverSound ?? th.HoverSound; if (!string.IsNullOrEmpty(hs)) { try { ModAudioApi.Play(hs, 1f, 1f); } catch { } } }; w.OnHoverLeave = delegate(ModCustomWidget c, ModUIPointerEvent e) { };
			return ModUIFramework.AddWidget(w, panelHandle, spec.Tooltip);
		}
		public static ModCustomWidget AddProgress(int panelHandle, ModProgressSpec spec)
		{
			if (spec == null) throw new ArgumentNullException("spec");
			ModUITheme th = ModUIApi.CurrentTheme;
			return ModUIFramework.AddWidget(new ModCustomWidget { Id = "progress", Rect = new ModUIRect(spec.X, spec.Y, spec.Width, spec.Height), Data = spec, OnDraw = delegate(ModCustomWidget w, ModDrawContext d)
			{
				ModProgressSpec p = (ModProgressSpec)w.Data; float v = Math.Max(0, Math.Min(1, p.Value)); ModUIPaint.RoundedRect(w.Rect, p.Height / 2, th.SurfacePressed); if (v > 0) ModUIPaint.RoundedRect(new ModUIRect(w.Rect.X, w.Rect.Y, Math.Max(1, (int)(w.Rect.Width * v)), w.Rect.Height), p.Height / 2, ColorOr(p.FillColor, th.Accent)); ModUIPaint.ControlFrame(w.Rect, p.Height / 2, th, false);
				string txt = p.Text; if (p.ShowPercent) txt = (string.IsNullOrEmpty(txt) ? string.Empty : txt + " ") + (int)Math.Round(v * 100) + "%"; if (!string.IsNullOrEmpty(txt)) ModDrawApi.DrawText(txt, w.Rect.X + w.Rect.Width / 2, w.Rect.Y + Math.Max(0, (w.Rect.Height - ModDrawApi.MeasureTextHeight(p.FontId)) / 2), th.Text, DrawStringJustification.DS_ALIGN_CENTER, 1f, p.FontId ?? th.FontId);
			} }, panelHandle, null);
		}
		public static ModCustomWidget AddSlider(int panelHandle, ModSliderSpec spec)
		{
			if (spec == null) throw new ArgumentNullException("spec");
			ModUITheme th = ModUIApi.CurrentTheme; spec.Max = spec.Max > spec.Min ? spec.Max : spec.Min + 1f;
			ModCustomWidget w = new ModCustomWidget { Id = "slider", Rect = new ModUIRect(spec.X, spec.Y, spec.Width, spec.Height), Data = spec, Focusable = true, Tooltip = spec.Tooltip };
			Action<float, float> setFromX = delegate(float px, float ignore) { float t = Math.Max(0f, Math.Min(1f, (px - w.Rect.X - 8f) / Math.Max(1f, w.Rect.Width - 16f))); float nv = spec.Min + (spec.Max - spec.Min) * t; if (spec.Step > 0) nv = spec.Min + (float)Math.Round((nv - spec.Min) / spec.Step) * spec.Step; nv = Math.Max(spec.Min, Math.Min(spec.Max, nv)); if (Math.Abs(nv - spec.Value) > 0.0001f) { spec.Value = nv; if (spec.OnChanged != null) spec.OnChanged(nv); } };
			w.OnPointerDown = delegate(ModCustomWidget c, ModUIPointerEvent e) { c.Selected = true; setFromX(e.X, e.Y); }; w.OnPointerMove = delegate(ModCustomWidget c, ModUIPointerEvent e) { if (c.IsPressed) setFromX(e.X, e.Y); };
			w.OnKeyDown = delegate(ModCustomWidget c, int key) { float d = spec.Step > 0 ? spec.Step : (spec.Max - spec.Min) / 20f; if (key != 37 && key != 39) return false; spec.Value = Math.Max(spec.Min, Math.Min(spec.Max, spec.Value + (key == 39 ? d : -d))); if (spec.OnChanged != null) spec.OnChanged(spec.Value); return true; };
			w.OnDraw = delegate(ModCustomWidget c, ModDrawContext d)
			{
				ModSliderSpec s = (ModSliderSpec)c.Data; float t = (s.Value - s.Min) / (s.Max - s.Min); int cy = c.Rect.Y + c.Rect.Height / 2; ModUIPaint.RoundedRect(new ModUIRect(c.Rect.X + 8, cy - 3, c.Rect.Width - 16, 6), 3, th.SurfacePressed); int kx = c.Rect.X + 8 + (int)((c.Rect.Width - 16) * t); ModUIPaint.RoundedRect(new ModUIRect(c.Rect.X + 8, cy - 3, Math.Max(0, kx - c.Rect.X - 8), 6), 3, th.Accent); ModUIPaint.Circle(kx, cy, 7, c.IsPressed ? th.ControlFrameHoverTop : th.ControlFrameTop); ModUIPaint.Circle(kx, cy, 4, th.Surface);
				if (s.ShowValue) ModDrawApi.DrawText(s.Value.ToString("0.##"), kx, c.Rect.Y, th.Text, DrawStringJustification.DS_ALIGN_CENTER, 1f, s.FontId ?? th.FontId);
			};
			return ModUIFramework.AddWidget(w, panelHandle, spec.Tooltip);
		}
		public static ModSelectableWidget AddCheckbox(int panelHandle, ModUISelectableSpec spec) { return AddSelectable(panelHandle, spec, false); }
		public static ModSelectableWidget AddRadio(int panelHandle, ModUISelectableSpec spec) { return AddSelectable(panelHandle, spec, true); }
		private static ModSelectableWidget AddSelectable(int panelHandle, ModUISelectableSpec spec, bool radio)
		{
			if (spec == null) throw new ArgumentNullException("spec"); ModUITheme th = ModUIApi.CurrentTheme;
			ModCustomWidget w = new ModCustomWidget { Id = radio ? "radio" : "checkbox", Rect = new ModUIRect(spec.X, spec.Y, spec.Width, spec.Height), Data = spec, Enabled = !spec.Disabled, Selected = spec.Selected, Focusable = true, Tooltip = spec.Tooltip };
			ModSelectableWidget result = new ModSelectableWidget { Widget = w };
			w.OnClick = delegate(ModCustomWidget c, ModUIPointerEvent e) { c.Selected = radio ? true : !c.Selected; if (spec.OnChanged != null) spec.OnChanged(result); if (spec.OnClick != null) spec.OnClick(); };
			w.OnDraw = delegate(ModCustomWidget c, ModDrawContext d)
			{
				ModUISelectableSpec s = (ModUISelectableSpec)c.Data; int box = Math.Min(18, c.Rect.Height - 4); int by = c.Rect.Y + (c.Rect.Height - box) / 2; ModUIRect br = new ModUIRect(c.Rect.X + 3, by, box, box); ModUIPaint.RoundedRect(br, radio ? box / 2 : 3, c.Selected ? th.Accent : th.SurfacePressed); ModUIPaint.ControlFrame(br, radio ? box / 2 : 3, th, c.Enabled && (c.IsHovered || c.IsFocused)); if (!radio && c.Selected) ModUIPaint.RoundedRect(new ModUIRect(br.X + 4, br.Y + 4, box - 8, box - 8), 2, th.Text); if (radio && c.Selected) ModUIPaint.Circle(br.X + box / 2, br.Y + box / 2, Math.Max(2, box / 4), th.Text);
				if (!string.IsNullOrEmpty(s.Text)) ModDrawApi.DrawText(s.Text, br.Right + 7, c.Rect.Y + Math.Max(0, (c.Rect.Height - ModDrawApi.MeasureTextHeight(s.FontId ?? th.FontId)) / 2), c.Enabled ? th.Text : th.TextDisabled, DrawStringJustification.DS_ALIGN_LEFT, 1f, s.FontId ?? th.FontId);
			};
			ModUIFramework.AddWidget(w, panelHandle, spec.Tooltip); return result;
		}
		public static ModCustomWidget AddDropdown(int panelHandle, ModDropdownSpec spec)
		{
			if (spec == null) throw new ArgumentNullException("spec"); ModUITheme th = ModUIApi.CurrentTheme;
			ModCustomWidget w = new ModCustomWidget { Id = "dropdown", Rect = new ModUIRect(spec.X, spec.Y, spec.Width, spec.Height), Data = spec, Enabled = !spec.Disabled, Focusable = true, Tooltip = spec.Tooltip };
			w.OnClick = delegate(ModCustomWidget c, ModUIPointerEvent e) { string[] items = spec.Items ?? new string[0]; if (items.Length == 0) return; spec.SelectedIndex = (spec.SelectedIndex + 1) % items.Length; if (spec.OnSelect != null) spec.OnSelect(spec.SelectedIndex); };
			w.OnKeyDown = delegate(ModCustomWidget c, int key) { string[] items = spec.Items ?? new string[0]; if (items.Length == 0 || (key != 38 && key != 40)) return false; spec.SelectedIndex = spec.SelectedIndex < 0 ? 0 : (spec.SelectedIndex + (key == 40 ? 1 : items.Length - 1)) % items.Length; if (spec.OnSelect != null) spec.OnSelect(spec.SelectedIndex); return true; };
			w.OnDraw = delegate(ModCustomWidget c, ModDrawContext d)
			{
				ModDropdownSpec s = (ModDropdownSpec)c.Data; string[] items = s.Items ?? new string[0]; string txt = s.SelectedIndex >= 0 && s.SelectedIndex < items.Length ? items[s.SelectedIndex] : "(未选择)"; ModUIPaint.RoundedRect(c.Rect, th.CornerRadius, c.IsHovered ? th.SurfaceHover : th.Surface); ModUIPaint.ControlFrame(c.Rect, th.CornerRadius, th, c.IsHovered || c.IsFocused); ModDrawApi.DrawText(txt, c.Rect.X + 8, c.Rect.Y + Math.Max(0, (c.Rect.Height - ModDrawApi.MeasureTextHeight(s.FontId ?? th.FontId)) / 2), c.Enabled ? th.Text : th.TextDisabled, DrawStringJustification.DS_ALIGN_LEFT, 1f, s.FontId ?? th.FontId); ModDrawApi.DrawText(items.Length > 1 ? "v" : "-", c.Rect.Right - 16, c.Rect.Y + 6, th.Accent, DrawStringJustification.DS_ALIGN_CENTER, 1f, s.FontId ?? th.FontId);
			};
			return ModUIFramework.AddWidget(w, panelHandle, spec.Tooltip);
		}
		public static ModCustomWidget AddImageBox(int panelHandle, int x, int y, int w, int h, string artId, string tooltip = null) { return ModUIFramework.AddWidget(new ModCustomWidget { Id = "image:" + artId, Rect = new ModUIRect(x, y, w, h), OnDraw = delegate(ModCustomWidget cw, ModDrawContext d) { ModDrawApi.DrawImageStretched(artId, cw.Rect.X, cw.Rect.Y, cw.Rect.Width, cw.Rect.Height); } }, panelHandle, tooltip); }
	}

	internal static class ModUIFramework
	{
		private sealed class Root { public int Handle; public string Owner; public ModPanel Panel; public ModCustomWidget Widget; public long LayoutSignature; }
		private static readonly object sLock = new object();
		private static readonly List<Root> sRoots = new List<Root>();
		private static readonly List<Root> sPanelScratch = new List<Root>(32);
		private static readonly List<Root> sWidgetScratch = new List<Root>(64);
		private static readonly List<Root> sGlobalScratch = new List<Root>(16);
		private static bool sLayoutDirty = true;
		private static int sLayoutScreenWidth = -1, sLayoutScreenHeight = -1;
		private static long sVisualEpoch;
		private static int sDrawEpoch;
		private const int PanelCachePadding = 16;
		private const int MaxPanelCacheDimension = 4096;
		private const long MaxPanelCachePixels = 8L * 1024L * 1024L;
		private static readonly Dictionary<string, ModKeyBinding> sBindings = new Dictionary<string, ModKeyBinding>(StringComparer.OrdinalIgnoreCase);
		private static readonly Dictionary<string, ModUITheme> sThemes = new Dictionary<string, ModUITheme>(StringComparer.OrdinalIgnoreCase);
		private static readonly List<ModUITween> sTweens = new List<ModUITween>();
		private static ModUITheme sTheme;
		private static int sNextHandle, sFocus, sHover, sPressed, sCaptureKey, sNextBinding; private static bool sCapture; private static int sX, sY, sDownX, sDownY; private static long sHoverSince, sDownSince; private static bool sLongFired; private static string sLastError;
		private static int sPressedPanel;
		// 面板自身（非子控件区域）按下后的拖动状态：记录按下点相对面板左上角的偏移，避免拖动/夹紧后指针漂移。
		private static bool sPanelDragging;
		private static int sPanelDragOffsetX, sPanelDragOffsetY;
		internal static readonly ModDragState Drag = new ModDragState();
		internal static void AddTween(ModUITween t) { if (t != null) { lock (sLock) sTweens.Add(t); InvalidateAllVisuals(); } }
		internal static ModCustomWidget AddWidgetFromModButton(int panelHandle, ModButtonSpec spec) { return ModUIWidgets.AddButton(panelHandle, spec); }
		private static ModCustomWidget sTooltipWidget; private static string sTooltipText; private static long sTooltipReady;
		private static long Now { get { return Environment.TickCount; } }
		private static string Owner() { ModOwner o = ModContext.ResolveOwner(Assembly.GetCallingAssembly()); string id = o != null ? o.Id : ModContext.CurrentOwnerId; if (string.IsNullOrEmpty(id)) throw new InvalidOperationException("A MOD owner context is required."); return id; }
		internal static void Touch() { sLayoutDirty = true; sVisualEpoch++; }
		internal static void InvalidateAllVisuals() { sVisualEpoch++; }
		internal static void InvalidatePanel(ModPanel p) { if (p == null) return; p.VisualVersion++; p.CacheValid = false; }
		internal static void InvalidateWidget(ModCustomWidget w)
		{
			if (w == null) return;
			if (w.PanelHandle > 0) { ModPanel p = FindPanel(w.PanelHandle, false); if (p != null) { InvalidatePanel(p); return; } }
			sVisualEpoch++;
		}
		private static void DisposePanelCache(ModPanel p)
		{
			if (p == null) return;
			p.CacheValid = false;
			if (p.CacheTarget != null) { try { if (!p.CacheTarget.IsDisposed) p.CacheTarget.Dispose(); } catch { } p.CacheTarget = null; }
		}
		internal static ModUITheme CurrentTheme { get { ModUITheme t; lock (sLock) { if (sTheme != null) return sTheme; if (sThemes.TryGetValue("default", out t)) return t; sTheme = new ModUITheme { Id = "default", Name = "Default", OwnerId = "pvz" }; sThemes["default"] = sTheme; return sTheme; } } }
		internal static void RegisterTheme(ModUITheme theme) { if (theme == null) return; lock (sLock) { string id = string.IsNullOrWhiteSpace(theme.Id) ? "theme" + (sThemes.Count + 1) : theme.Id.Trim(); string ownerId = null; try { ownerId = ModContext.CurrentOwnerId; } catch { } if (string.IsNullOrEmpty(ownerId)) { try { ownerId = Owner(); } catch { ownerId = string.Empty; } } if (string.IsNullOrEmpty(ownerId)) ownerId = "unknown"; if (string.IsNullOrEmpty(theme.OwnerId)) theme.OwnerId = ownerId; if (id.IndexOf(':') < 0) id = ownerId + ":" + id; theme.Id = id; sThemes[id] = theme; } Touch(); }
		internal static bool SetTheme(string id) { lock (sLock) { ModUITheme t; if (string.IsNullOrEmpty(id)) { sTheme = null; Touch(); return true; } if (!sThemes.TryGetValue(id, out t) && !sThemes.TryGetValue("pvz:" + id, out t)) return false; sTheme = t; Touch(); return true; } }
		private static ModOwner CallerOwnerMod() { return ModContext.ResolveOwner(Assembly.GetCallingAssembly()); }
		internal static ModPanel AddPanel(ModPanelSpec spec)
		{
			if (spec == null) throw new ArgumentNullException("spec"); if (spec.Width <= 0 || spec.Height <= 0) throw new ArgumentException("Panel dimensions must be positive.");
			ModOwner mo = CallerOwnerMod(); string owner = mo != null ? mo.Id : (ModContext.CurrentOwnerId ?? string.Empty); if (owner.Length == 0) throw new InvalidOperationException("A MOD owner context is required.");
			ModPanel p = new ModPanel { Id = spec.Id ?? string.Empty, Owner = owner, Spec = spec, IsOpen = true };
			p.CachedOwner = new ModOwner(owner, owner, null);
			p.CachedDrawContext = new ModDrawContext(null, null, owner, p);
			lock (sLock) { p.Handle = ++sNextHandle; sRoots.Add(new Root { Handle = p.Handle, Owner = owner, Panel = p }); }
			Touch(); Relayout(); if (spec.Visible && spec.OnShow != null) InvokePanelLifecycle(spec.OnShow, p, "panel OnShow");
			if (!sHasLifecycleHooks)
			{
				// 框架内部生命周期桥属于引擎而非首个打开面板的 MOD；显式引擎 Owner，避免该 MOD 卸载时误清理全局桥。
				using (ModContext.Activate(new ModOwner("pvz", "PvZ Engine", typeof(ModUIFramework).Assembly)))
				{
					ModLevelEventApi.LevelStarted += OnLevelEvent; ModLevelEventApi.LevelLoaded += OnLevelEvent; ModLevelEventApi.LevelWon += OnLevelEvent; ModLevelEventApi.LevelLost += OnLevelEvent;
				}
			}
			sHasLifecycleHooks = true; return p;
		}
		private static bool sHasLifecycleHooks;
		private static void OnLevelEvent(object sender, ModBoardEventArgs e) { NotifyLevelEvent(); }
		internal static void NotifyLevelEvent() { List<ModPanel> close = new List<ModPanel>(); lock (sLock) { for (int i = 0; i < sRoots.Count; i++) { Root r = sRoots[i]; if (r.Panel != null && r.Panel.IsOpen && r.Panel.Spec.Lifecycle == ModUILifecycle.Level) close.Add(r.Panel); } } for (int i = 0; i < close.Count; i++) ClosePanel(close[i], true); }
		private static void InvokePanelLifecycle(Action<ModPanel> callback, ModPanel p, string where) { if (callback == null || p == null) return; try { using (ModContext.Activate(p.CachedOwner ?? new ModOwner(p.Owner, p.Owner, null))) callback(p); } catch (Exception ex) { Log(where, ex); } }
		internal static void OnVisibilityChanged(ModPanel p) { if (p == null) return; if (!p.Spec.Visible) { ReleasePanelWidgets(p, false); InvokePanelLifecycle(p.Spec.OnHide, p, "panel OnHide"); } else { lock (sLock) for (int i = 0; i < sRoots.Count; i++) { Root r = sRoots[i]; if (r.Widget != null && r.Widget.PanelHandle == p.Handle && !r.Widget.IsDead) r.Widget.Visible = true; } InvokePanelLifecycle(p.Spec.OnShow, p, "panel OnShow"); } Touch(); Relayout(); }
		internal static bool RemovePanel(int handle) { ModPanel p = FindPanel(handle, false); if (p == null) return false; ClosePanel(p, true); return true; }
		internal static void ClosePanel(ModPanel p, bool notify)
		{
			if (p != null && sPressedPanel == p.Handle) { sPressedPanel = 0; sPanelDragging = false; }
			if (p == null || !p.IsOpen) return; p.IsOpen = false; p.Spec.Visible = false; ReleasePanelWidgets(p, true); DisposePanelCache(p);
			for (int i = sRoots.Count - 1; i >= 0; i--) if (sRoots[i].Panel == p) sRoots.RemoveAt(i);
			if (notify) InvokePanelLifecycle(p.Spec.OnClose, p, "panel OnClose");
			Touch(); Relayout();
		}
		private static void ReleasePanelWidgets(ModPanel p, bool remove)
		{
			if (p != null && sPressedPanel == p.Handle) { sPressedPanel = 0; sPanelDragging = false; }
			lock (sLock) { for (int i = sRoots.Count - 1; i >= 0; i--) { Root r = sRoots[i]; if (r.Widget == null || r.Widget.PanelHandle != p.Handle) continue; if (sFocus == r.Widget.Handle) { r.Widget.IsFocused = false; sFocus = 0; } if (sHover == r.Widget.Handle) { r.Widget.IsHovered = false; sHover = 0; sHoverSince = 0; sTooltipWidget = null; } if (sPressed == r.Widget.Handle) { r.Widget.IsPressed = false; r.Widget.IsDragging = false; sPressed = 0; sCapture = false; EndDrag(); } r.Widget.Visible = false; if (remove) { r.Widget.IsDead = true; sRoots.RemoveAt(i); } } } if (sCapture) CancelCapture();
		}
		internal static ModPanel FindPanel(int handle, bool visibleOnly = true)
		{
			lock (sLock) { for (int i = 0; i < sRoots.Count; i++) { ModPanel p = sRoots[i].Panel; if (p != null && p.Handle == handle && p.IsOpen && (!visibleOnly || IsPanelVisible(p))) return p; } } return null;
		}
		internal static bool IsPanelVisible(ModPanel p)
		{
			if (p == null || !p.IsOpen || !p.Spec.Visible) return false; ModPanelSpec s = p.Spec;
			if (s.When != null) { try { bool visible; using (ModContext.Activate(p.CachedOwner ?? new ModOwner(p.Owner, p.Owner, null))) visible = s.When(); if (!visible) return false; } catch (Exception ex) { Log("panel When", ex); return false; } }
			if (s.VisibleIn == ModUIVisibility.Always) return true;
			try
			{
				LawnApp app = GlobalStaticVars.gSexyAppBase as LawnApp; if (app == null) return s.VisibleIn == ModUIVisibility.InMenu; Board board = app.mBoard;
				if (s.VisibleIn == ModUIVisibility.InGame) return board != null && app.mGameScene == GameScenes.SCENE_PLAYING;
				if (s.VisibleIn == ModUIVisibility.Paused) return board != null && board.mPaused;
				return board == null || app.mGameScene == GameScenes.SCENE_MENU;
			}
			catch { return false; }
		}
		internal static ModPanel[] GetPanels() { lock (sLock) { List<ModPanel> l = new List<ModPanel>(); foreach (Root r in sRoots.ToArray()) if (r.Panel != null && r.Panel.IsOpen) l.Add(r.Panel); return l.ToArray(); } }
		internal static ModCustomWidget AddWidget(ModCustomWidget w, int panelHandle, string tooltip)
		{
			if (w == null) throw new ArgumentNullException("w"); string owner; lock (sLock) { ModPanel p = panelHandle == 0 ? null : FindPanel(panelHandle); if (panelHandle != 0 && p == null) throw new ArgumentException("Parent panel is not alive: " + panelHandle); owner = p != null ? p.Owner : Owner(); w.Handle = ++sNextHandle; w.Owner = owner; w.PanelHandle = panelHandle; if (tooltip != null) w.Tooltip = tooltip; if (p != null) { w.Rect = new ModUIRect(w.Rect.X + p.Rect.X, w.Rect.Y + p.Rect.Y, w.Rect.Width, w.Rect.Height); } w.CachedOwner = p != null && p.CachedOwner != null ? p.CachedOwner : new ModOwner(owner, owner, null); w.CachedDrawContext = new ModDrawContext(null, null, owner, w); sRoots.Add(new Root { Handle = w.Handle, Owner = owner, Panel = p, Widget = w }); } Touch(); return w;
		}
		internal static bool CanDrawGlobalWidget(ModCustomWidget w) { return w != null && (w.DrawInNonLevelScenes || ModUIApi.IsLevelScene()); }
		internal static ModCustomWidget FindWidget(int handle) { if (handle <= 0) return null; lock (sLock) { foreach (Root r in sRoots.ToArray()) if (r.Widget != null && r.Widget.Handle == handle && r.Widget.Visible && (r.Widget.PanelHandle != 0 || CanDrawGlobalWidget(r.Widget))) return r.Widget; } return null; }
		internal static bool RemoveWidget(int handle) { ModCustomWidget w = null; lock (sLock) { foreach (Root r in sRoots.ToArray()) if (r.Widget != null && r.Widget.Handle == handle) { w = r.Widget; break; } } if (w == null) return false; ReleaseWidget(w, true); return true; }
		internal static void ReleaseWidget(ModCustomWidget w, bool remove) { if (w == null) return; lock (sLock) { if (sFocus == w.Handle) { sFocus = 0; try { ModTextInputApi.Stop(); } catch { } } if (sHover == w.Handle) { sHover = 0; sHoverSince = 0; } if (sPressed == w.Handle) { sPressed = 0; sCapture = false; } if (Drag.Source == w) EndDrag(); w.Visible = false; if (remove) for (int i = sRoots.Count - 1; i >= 0; i--) if (sRoots[i].Widget == w) sRoots.RemoveAt(i); } Touch(); InvalidateWidget(w); }
		internal static int RetainedFocusedHandle { get { return sFocus; } }
		internal static void ClearFocus()
		{
			int handle = sFocus; if (handle <= 0) return; sFocus = 0;
			try { ModTextInputApi.Stop(); } catch { }
			ModCustomWidget w = FindWidgetRaw(handle);
			if (w != null) { w.IsFocused = false; Invoke(w.OnBlur, w, new ModUIPointerEvent { mWidget = w }); }
		}
		internal static bool HandleTextInput(string theText)
		{
			if (string.IsNullOrEmpty(theText)) return false;
			InvalidateAllVisuals();
			ModCustomWidget w = null; lock (sLock) { if (sFocus > 0) w = FindWidgetRaw(sFocus); }
			if (w == null || w.IsDead || !w.Visible || !w.Enabled || w.OnTextInput == null) return false;
			try
			{
				using (ModContext.Activate(new ModOwner(w.Owner, w.Owner, null))) return w.OnTextInput(theText);
			}
			catch (Exception ex) { Log("widget text input", ex); return true; }
		}
		internal static int ClearByOwner(string ownerId)
		{
			if (string.IsNullOrEmpty(ownerId)) return 0;
			int n = 0; List<ModPanel> panels = new List<ModPanel>(); List<string> themeIds = new List<string>();
			bool ownedFocus = false, ownedHover = false, ownedPressed = false, ownedDrag = false;
			lock (sLock)
			{
				if (Drag.Source != null && string.Equals(Drag.Source.Owner, ownerId, StringComparison.OrdinalIgnoreCase)) ownedDrag = true;
				for (int i = 0; i < sRoots.Count; i++) if (sRoots[i].Widget != null && string.Equals(sRoots[i].Owner, ownerId, StringComparison.OrdinalIgnoreCase)) n++;
				for (int i = sRoots.Count - 1; i >= 0; i--)
				{
					Root r = sRoots[i]; if (!string.Equals(r.Owner, ownerId, StringComparison.OrdinalIgnoreCase)) continue;
					if (r.Widget != null)
					{
						if (sFocus == r.Widget.Handle) { ownedFocus = true; r.Widget.IsFocused = false; }
						if (sHover == r.Widget.Handle) { ownedHover = true; r.Widget.IsHovered = false; }
						if (sPressed == r.Widget.Handle) { ownedPressed = true; r.Widget.IsPressed = false; r.Widget.IsDragging = false; }
						if (ReferenceEquals(Drag.Source, r.Widget)) ownedDrag = true;
					}
					if (r.Panel == null) { if (r.Widget != null) r.Widget.IsDead = true; sRoots.RemoveAt(i); }
					else if (r.Panel.IsOpen) panels.Add(r.Panel);
				}
				List<string> badK = new List<string>(); foreach (KeyValuePair<string, ModKeyBinding> kv in sBindings) if (string.Equals(kv.Value.Owner, ownerId, StringComparison.OrdinalIgnoreCase)) badK.Add(kv.Key); foreach (string k in badK) { sBindings.Remove(k); n++; }
				foreach (KeyValuePair<string, ModUITheme> kv in sThemes) if (string.Equals(kv.Value.OwnerId, ownerId, StringComparison.OrdinalIgnoreCase)) themeIds.Add(kv.Key); foreach (string k in themeIds) { if (sTheme == sThemes[k]) sTheme = null; sThemes.Remove(k); n++; }
				for (int i = sTweens.Count - 1; i >= 0; i--) if (string.Equals(sTweens[i].Owner, ownerId, StringComparison.OrdinalIgnoreCase)) { sTweens[i].Cancel(); sTweens.RemoveAt(i); }
			}
			foreach (ModPanel p in panels) ClosePanel(p, true);
			// 只复位确实属于该 Owner 的全局输入状态，不能因清理 A 而打断 B 正在拖拽/悬停/聚焦的控件。
			if (ownedPressed) CancelCapture();
			if (ownedDrag) EndDrag();
			if (ownedHover) { sHover = 0; sHoverSince = 0; sTooltipWidget = null; sTooltipText = null; }
			if (ownedFocus) sFocus = 0;
			return n;
		}
		private static long LayoutSignature(ModPanelSpec sp)
		{
			unchecked
			{
				long h = (int)sp.Anchor;
				h = h * 397 ^ sp.X; h = h * 397 ^ sp.Y; h = h * 397 ^ sp.Width; h = h * 397 ^ sp.Height;
				h = h * 397 ^ sp.MarginLeft; h = h * 397 ^ sp.MarginTop; h = h * 397 ^ sp.MarginRight; h = h * 397 ^ sp.MarginBottom;
				return h;
			}
		}

		private static void EnsureLayout()
		{
			int w = ModDrawApi.ScreenWidth, h = ModDrawApi.ScreenHeight;
			bool need = sLayoutDirty || w != sLayoutScreenWidth || h != sLayoutScreenHeight;
			if (!need)
			{
				lock (sLock)
				{
					for (int i = 0; i < sRoots.Count; i++)
					{
						Root r = sRoots[i];
						if (r.Panel != null && r.Panel.IsOpen && r.LayoutSignature != LayoutSignature(r.Panel.Spec)) { need = true; break; }
					}
				}
			}
			if (need) Relayout();
		}

		internal static void Relayout()
		{
			int screenW = ModDrawApi.ScreenWidth, screenH = ModDrawApi.ScreenHeight;
			lock (sLock)
			{
				ModUIRect screen = new ModUIRect(0, 0, screenW, screenH);
				for (int i = 0; i < sRoots.Count; i++)
				{
					Root r = sRoots[i]; if (r.Panel == null || !r.Panel.IsOpen) continue; ModPanelSpec sp = r.Panel.Spec; ModUIRect old = r.Panel.Rect;
					r.LayoutSignature = LayoutSignature(sp);
					ModUIRect nr = sp.Anchor == ModUIAnchor.LeftTop ? new ModUIRect(sp.X + sp.MarginLeft, sp.Y + sp.MarginTop, sp.Width, sp.Height) : ResolveAnchor(screen, sp.Anchor, sp.Width, sp.Height, sp.X + sp.MarginLeft, sp.Y + sp.MarginTop, sp.MarginRight, sp.MarginBottom);
					r.Panel.Rect = nr; if (old.Width > 0 && old.Height > 0 && (old.X != nr.X || old.Y != nr.Y))
					{
						int dx = nr.X - old.X, dy = nr.Y - old.Y;
						for (int j = 0; j < sRoots.Count; j++) { Root cr = sRoots[j]; if (cr.Widget != null && cr.Widget.PanelHandle == r.Panel.Handle) cr.Widget.Rect = new ModUIRect(cr.Widget.Rect.X + dx, cr.Widget.Rect.Y + dy, cr.Widget.Rect.Width, cr.Widget.Rect.Height); }
						for (int j = 0; j < sRoots.Count; j++) { Root cr = sRoots[j]; if (cr.Widget != null && cr.Widget.PanelHandle == r.Panel.Handle && Drag.Source == cr.Widget) { Drag.StartX += dx; Drag.StartY += dy; } }
					}
				}
				sLayoutDirty = false;
				sLayoutScreenWidth = screenW; sLayoutScreenHeight = screenH;
				sVisualEpoch++;
			}
			RecomputePaused();
		}
		internal static ModUIRect ResolveAnchor(ModUIRect parent, ModUIAnchor anchor, int w, int h, int ml, int mt, int mr, int mb)
		{
			if (anchor == ModUIAnchor.Stretch) return new ModUIRect(parent.X + ml, parent.Y + mt, Math.Max(0, parent.Width - ml - mr), Math.Max(0, parent.Height - mt - mb));
			int x, y; bool cx = anchor == ModUIAnchor.TopCenter || anchor == ModUIAnchor.Center || anchor == ModUIAnchor.BottomCenter, rx = anchor == ModUIAnchor.RightTop || anchor == ModUIAnchor.CenterRight || anchor == ModUIAnchor.RightBottom;
			bool cy = anchor == ModUIAnchor.CenterLeft || anchor == ModUIAnchor.Center || anchor == ModUIAnchor.CenterRight, by = anchor == ModUIAnchor.LeftBottom || anchor == ModUIAnchor.BottomCenter || anchor == ModUIAnchor.RightBottom;
			x = rx ? parent.Right - mr - w : (cx ? parent.X + (parent.Width - w) / 2 + ml - mr : parent.X + ml); y = by ? parent.Bottom - mb - h : (cy ? parent.Y + (parent.Height - h) / 2 + mt - mb : parent.Y + mt); return new ModUIRect(x, y, w, h);
		}
		internal static bool PushMask(ModUIShapeMask mask) { if (mask == null) return false; int x = 0, y = 0, w = Math.Max(0, ModDrawApi.ScreenWidth), h = Math.Max(0, ModDrawApi.ScreenHeight); if (mask.Mode == 0) { x = mask.Rect.X; y = mask.Rect.Y; w = mask.Rect.Width; h = mask.Rect.Height; } else if (mask.Mode == 1) { x = mask.Cx - mask.Radius; y = mask.Cy - mask.Radius; w = mask.Radius * 2; h = mask.Radius * 2; } ModDrawApi.SetClipRect(x, y, w, h); return true; }
		internal static bool IsPaused; private static void RecomputePaused() { bool v = false; foreach (Root r in sRoots.ToArray()) if (r.Panel != null && IsPanelVisible(r.Panel) && r.Panel.Spec.PauseGame) { v = true; break; } IsPaused = v; }
		private sealed class Hit { public Root Root; public ModPanel Panel; public ModCustomWidget Widget; public bool OnPanelChrome; }
		private static bool IsInModalClosure(Root hitRoot)
		{
			// Topmost visible modal panel blocks every lower layer. Its own widgets remain active.
			ModPanel modal = null; int best = int.MinValue; foreach (Root r in sRoots.ToArray()) { if (r.Panel == null || !IsPanelVisible(r.Panel) || !r.Panel.Spec.Modal) continue; int score = (int)r.Panel.Spec.Layer * 100000 + r.Panel.Spec.ZOrder; if (score >= best) { best = score; modal = r.Panel; } }
			if (modal == null) return false;
			if (hitRoot.Widget != null && hitRoot.Widget.AllowAboveModal) return false;
			if (hitRoot.Panel == modal && hitRoot.Panel != null) return false;
			if (hitRoot.Widget != null && hitRoot.Widget.PanelHandle == modal.Handle) return false;
			return true;
		}
		private static Hit HitTest(int x, int y)
		{
			// Iterate highest z first; panel widgets live above their own chrome but below a higher panel.
			List<Root> all = new List<Root>(); lock (sLock) { foreach (Root r in sRoots.ToArray()) { if (r.Panel != null) { if (IsPanelVisible(r.Panel)) all.Add(r); } else if (r.Widget != null && r.Widget.Visible && (r.Widget.PanelHandle != 0 || CanDrawGlobalWidget(r.Widget))) all.Add(r); } }
			all.Sort(delegate(Root a, Root b) { int sa = a.Widget != null ? a.Widget.ZOrder * 10000 + (int)ModUILayer.AboveVanillaHUD * 1000 + 500 + a.Widget.Handle % 500 : (int)a.Panel.Spec.Layer * 1000 + a.Panel.Spec.ZOrder * 10000 + a.Panel.Handle % 100; int sb = b.Widget != null ? b.Widget.ZOrder * 10000 + (int)ModUILayer.AboveVanillaHUD * 1000 + 500 + b.Widget.Handle % 500 : (int)b.Panel.Spec.Layer * 1000 + b.Panel.Spec.ZOrder * 10000 + b.Panel.Handle % 100; return sb.CompareTo(sa); });
			foreach (Root r in all) if (r.Panel == null && IsInModalClosure(r)) return new Hit { Root = r, OnPanelChrome = true };
			// 允许高于模态面板的全局浮层（右键式弹出列表）先于面板/面板内控件命中。
			foreach (Root r in all)
			{
				if (r.Panel != null || r.Widget == null || !r.Widget.AllowAboveModal || !r.Widget.Visible || !r.Widget.Enabled || !CanDrawGlobalWidget(r.Widget)) continue;
				ModCustomWidget gw = r.Widget; bool gh = gw.HitTest != null ? gw.HitTest(gw, x, y) : gw.Rect.Contains(x, y);
				if (gh) return new Hit { Root = r, Widget = gw };
			}
			foreach (Root r in all)
			{
				if (r.Panel == null || r.Widget != null) continue;
				// Widgets inside the highest hit panel.
				ModPanel p = r.Panel; ModUIRect clip = p.Rect; if (!clip.Contains(x, y)) continue;
				int bestW = int.MinValue; Hit found = null; List<Root> ws = new List<Root>(); lock (sLock) { foreach (Root cr in sRoots.ToArray()) if (cr.Widget != null && cr.Widget.Visible && cr.Widget.PanelHandle == p.Handle) ws.Add(cr); }
				ws.Sort(delegate(Root a, Root b) { int c = b.Widget.ZOrder.CompareTo(a.Widget.ZOrder); return c != 0 ? c : b.Widget.Handle.CompareTo(a.Widget.Handle); });
				foreach (Root cr in ws) { ModCustomWidget w = cr.Widget; bool h = w.HitTest != null ? w.HitTest(w, x, y) : w.Rect.Contains(x, y); if (h && (!w.ClipToPanel || (x >= p.Rect.X && y >= p.Rect.Y && x < p.Rect.Right && y < p.Rect.Bottom))) { found = new Hit { Root = cr, Panel = p, Widget = w, OnPanelChrome = false }; break; } }
				if (found != null) return found;
				// Panel chrome is hit only inside its bounds. Modal consumes outside too.
				return new Hit { Root = r, Panel = p, Widget = null, OnPanelChrome = true };
			}
			foreach (Root r in all) { if (r.Widget == null || r.Panel != null || r.Widget.PanelHandle != 0 || !r.Widget.Visible || !CanDrawGlobalWidget(r.Widget)) continue; ModCustomWidget w = r.Widget; bool h = w.HitTest != null ? w.HitTest(w, x, y) : w.Rect.Contains(x, y); if (h) return new Hit { Root = r, Widget = w }; }
			return null;
		}
		internal static bool HandlePointerDown(float fx, float fy, ModUIPointerButton button, bool isTouch)
		{
			int x = (int)Math.Round(fx), y = (int)Math.Round(fy); sX = x; sY = y;
			InvalidateAllVisuals();
			// CloseOnOutsideClick：点击落在启用该策略的可见面板之外时先关闭它并消费本次按下。
			ModPanel outside = null; int outsideScore = int.MinValue;
			lock (sLock) { foreach (Root rr in sRoots.ToArray()) if (rr.Panel != null && IsPanelVisible(rr.Panel) && rr.Panel.Spec.CloseOnOutsideClick && !rr.Panel.Rect.Contains(x, y)) { int sc = (int)rr.Panel.Spec.Layer * 100000 + rr.Panel.Spec.ZOrder; if (sc >= outsideScore) { outsideScore = sc; outside = rr.Panel; } } }
			if (outside != null) { ClosePanel(outside, true); return true; }
			Hit hit = HitTest(x, y);
			if (hit == null || hit.Widget == null)
			{
				if (hit == null) return TopModal() != null;
				ModPanel hitPanel = hit.Root != null ? hit.Root.Panel : null;
				sPressedPanel = hitPanel != null ? hitPanel.Handle : 0;
				sPanelDragging = false;
				if (hitPanel != null && hitPanel.Spec != null)
				{
					// 只有空白面板本体（标题栏、边框、控件间隙）进入拖动；按钮/列表等子控件仍优先接收指针。
					if (button == ModUIPointerButton.Left && hitPanel.Spec.Draggable)
					{
						sPanelDragging = true;
						sPanelDragOffsetX = x - hitPanel.Rect.X;
						sPanelDragOffsetY = y - hitPanel.Rect.Y;
					}
					if (hitPanel.Spec.OnPointerDown != null)
					{
						try { using (ModContext.Activate(new ModOwner(hitPanel.Owner, hitPanel.Owner, null))) hitPanel.Spec.OnPointerDown(hitPanel, new ModUIPointerEvent { X = x, Y = y, Button = button, IsTouch = isTouch }); } catch (Exception ex) { Log("panel pointer", ex); }
					}
					if (!hitPanel.IsOpen || FindPanel(hitPanel.Handle, false) == null) { sPressedPanel = 0; sPanelDragging = false; }
				}
				return true;
			}
			sPressedPanel = 0;
			ModCustomWidget w = hit.Widget; ModUIPanelEnsureLayout(hit.Panel); if (!w.Enabled) return true; sCapture = true; sCaptureKey = w.Handle; sPressed = w.Handle; w.IsPressed = true; sDownX = x; sDownY = y; sDownSince = Now; sLongFired = false;
			if (sFocus > 0 && sFocus != w.Handle) { ModCustomWidget old = FindWidgetRaw(sFocus); if (old != null) { old.IsFocused = false; Invoke(old.OnBlur, old, new ModUIPointerEvent { mWidget = old }); } }
			if (w.IsDead || FindWidgetRaw(w.Handle) == null) { EndDrag(); sPressed = 0; sCapture = false; sCaptureKey = 0; sPressedPanel = 0; return true; }
			// 单一焦点：新框架控件获焦时先清旧 ModUIApi 焦点/输入捕获并停 IME，再赋新焦点。
			ModUIApi.ClearLegacyFocusForFrameworkSwitch();
			sFocus = w.Focusable ? w.Handle : 0; w.IsFocused = w.Focusable;
			ModUIPointerEvent e = new ModUIPointerEvent { X = x, Y = y, Button = button, IsTouch = isTouch, mWidget = w };
			if (button == ModUIPointerButton.Right) { Invoke(w.OnRightClick, w, e); ModUIPointerEvent up = new ModUIPointerEvent { X = x, Y = y, Button = button, IsTouch = isTouch, mWidget = w }; w.IsPressed = false; sPressed = 0; sCapture = false; Invoke(w.OnPointerUp, w, up); return true; }
			Invoke(w.OnPointerDown, w, e); if (w.IsDead || FindWidgetRaw(w.Handle) == null) { EndDrag(); sPressed = 0; sCapture = false; sCaptureKey = 0; return true; }
			if (sCaptureKey == w.Handle && w.Draggable) { Drag.Source = w; Drag.StartX = Drag.X = x; Drag.StartY = Drag.Y = y; }
			return true;
		}
		private static void ModUIPanelEnsureLayout(ModPanel p) { if (p == null) return; if (p.Rect.Width == 0 && p.Rect.Height == 0) Relayout(); }
		internal static bool HandlePointerMove(float fx, float fy)
		{
			int x = (int)Math.Round(fx), y = (int)Math.Round(fy); int dx = x - sX, dy = y - sY; sX = x; sY = y;
			if (sCapture)
			{
				InvalidateAllVisuals();
				ModCustomWidget w = sPressed <= 0 ? null : FindWidgetRaw(sPressed);
				if (w == null) { CancelCapture(); return true; }
				ModUIPointerEvent e = new ModUIPointerEvent { X = x, Y = y, DeltaX = dx, DeltaY = dy, Button = ModUIPointerButton.Left, mWidget = w };
				Invoke(w.OnPointerMove, w, e); if (sPressed != w.Handle) return true;
				if (w.Draggable && !w.IsDragging && (Math.Abs(x - sDownX) >= 4 || Math.Abs(y - sDownY) >= 4)) { w.IsDragging = true; Drag.Active = true; Invoke(w.OnDragStart, w, e); }
				if (Drag.Source == w) { Drag.X = x; Drag.Y = y; Drag.DeltaX = x - sDownX; Drag.DeltaY = y - sDownY; if (Drag.Active) Invoke(w.OnDrag, w, e); }
				return true;
			}
			if (sPressedPanel > 0)
			{
				InvalidateAllVisuals();
				ModPanel pressedPanel = FindPanel(sPressedPanel, false);
				if (pressedPanel == null) { sPressedPanel = 0; sPanelDragging = false; return true; }
				if (sPanelDragging && pressedPanel.Spec.Draggable)
				{
					int nx = x - sPanelDragOffsetX, ny = y - sPanelDragOffsetY;
					int sw = ModDrawApi.ScreenWidth, sh = ModDrawApi.ScreenHeight;
					nx = Math.Max(0, nx); ny = Math.Max(0, ny);
					if (sw > 0) nx = Math.Min(Math.Max(0, sw - pressedPanel.Rect.Width), nx);
					if (sh > 0) ny = Math.Min(Math.Max(0, sh - pressedPanel.Rect.Height), ny);
					if (nx != pressedPanel.Rect.X || ny != pressedPanel.Rect.Y) pressedPanel.Move(nx - pressedPanel.Spec.MarginLeft, ny - pressedPanel.Spec.MarginTop);
				}
				if (pressedPanel != null && pressedPanel.Spec.OnPointerMove != null) { try { using (ModContext.Activate(new ModOwner(pressedPanel.Owner, pressedPanel.Owner, null))) pressedPanel.Spec.OnPointerMove(pressedPanel, new ModUIPointerEvent { X = x, Y = y, DeltaX = dx, DeltaY = dy }); } catch (Exception ex) { Log("panel pointer move", ex); } }
				return true;
			}
			Hit hit = HitTest(x, y); ModCustomWidget next = hit != null && hit.Widget != null ? hit.Widget : null; if (next != null && !next.Enabled && next.OnHoverEnter == null) { }
			if ((next != null ? next.Handle : 0) != sHover)
			{
				InvalidateAllVisuals();
				ModUIPointerEvent ev = new ModUIPointerEvent { X = x, Y = y, Button = ModUIPointerButton.Left, mWidget = next };
				if (sHover > 0) { ModCustomWidget old = FindWidgetRaw(sHover); if (old != null) { old.IsHovered = false; Invoke(old.OnHoverLeave, old, ev); } }
				// OnHoverLeave 可能关闭面板/移除原命中的 next；回调后按存活句柄重新确认，不能给已死控件写入悬停状态。
				if (next != null && (next.IsDead || FindWidgetRaw(next.Handle) == null)) { next = null; ev.mWidget = null; }
				sHover = next != null ? next.Handle : 0; sHoverSince = Now; sTooltipWidget = next; sTooltipText = next != null ? next.Tooltip : null; sTooltipReady = Now + (next != null ? Math.Max(0, next.TooltipDelayMs) : 0); if (next != null) { next.IsHovered = true; Invoke(next.OnHoverEnter, next, ev); }
				if (next != null && (next.IsDead || FindWidgetRaw(next.Handle) == null)) { next.IsHovered = false; if (sHover == next.Handle) sHover = 0; if (ReferenceEquals(sTooltipWidget, next)) { sTooltipWidget = null; sTooltipText = null; } }
			}
			return false; // hover movement is observed, not consumed, so native HUD remains interactive
		}
		internal static bool HandlePointerUp(float fx, float fy, ModUIPointerButton button)
		{
			int x = (int)Math.Round(fx), y = (int)Math.Round(fy); sX = x; sY = y;
			InvalidateAllVisuals();
			if (!sCapture)
			{
				if (sPressedPanel > 0)
				{
					ModPanel pressedPanel = FindPanel(sPressedPanel, false); sPressedPanel = 0; sPanelDragging = false;
					if (pressedPanel != null && pressedPanel.Spec.OnPointerUp != null) { try { using (ModContext.Activate(new ModOwner(pressedPanel.Owner, pressedPanel.Owner, null))) pressedPanel.Spec.OnPointerUp(pressedPanel, new ModUIPointerEvent { X = x, Y = y, Button = button }); } catch (Exception ex) { Log("panel pointer up", ex); } return true; }
				}
				Hit h = HitTest(x, y); return h != null;
			}
			ModCustomWidget w = sPressed > 0 ? FindWidgetRaw(sPressed) : null; sCapture = false; bool wasDrag = w != null && w.IsDragging; if (w != null) { w.IsPressed = false; w.IsDragging = false; }
			ModUIPointerEvent e = new ModUIPointerEvent { X = x, Y = y, Button = button, mWidget = w }; if (w != null) { Invoke(w.OnPointerUp, w, e); if (w.IsDead || FindWidgetRaw(w.Handle) == null) { EndDrag(); sPressed = 0; sCaptureKey = 0; return true; } if (wasDrag) { Invoke(w.OnDragEnd, w, e); EndDrag(); if (w.IsDead || FindWidgetRaw(w.Handle) == null) { sPressed = 0; sCaptureKey = 0; return true; } } else if (w.Enabled && w.Rect.Contains(x, y)) { long now = Now; if (now - w.LastClickMs <= 350 && Math.Abs(x - sDownX) <= 8 && Math.Abs(y - sDownY) <= 8) { w.ClickCount++; Invoke(w.OnDoubleClick, w, e); if (w.IsDead || FindWidgetRaw(w.Handle) == null) { sPressed = 0; sCaptureKey = 0; return true; } } else { w.ClickCount = 1; } w.LastClickMs = (int)now; Invoke(w.OnClick, w, e); } else { EndDrag(); } }
			else EndDrag(); sPressed = 0; sCaptureKey = 0; return true;
		}
		internal static bool HandlePointerDown(float fx, float fy) { return HandlePointerDown(fx, fy, ModUIPointerButton.Left, false); }
		internal static bool HandlePointerMoveMove(float fx, float fy) { return HandlePointerMove(fx, fy); }
		internal static bool HandlePointerUp(float fx, float fy) { return HandlePointerUp(fx, fy, ModUIPointerButton.Left); }
		internal static bool HandleWheel(int delta)
		{
			InvalidateAllVisuals();
			ModCustomWidget w = sHover > 0 ? FindWidgetRaw(sHover) : null; if (w == null) return false; ModUIPointerEvent e = new ModUIPointerEvent { X = sX, Y = sY, DeltaY = delta, mWidget = w }; Invoke(w.OnWheel, w, e); return e.Handled;
		}
		internal static void GetPointerPosition(out int x, out int y) { x = sX; y = sY; }
		private static void CancelCapture() { ModCustomWidget w = sPressed > 0 ? FindWidgetRaw(sPressed) : null; sCapture = false; sPressed = 0; sCaptureKey = 0; if (w == null) { EndDrag(); return; } w.IsPressed = false; w.IsDragging = false; ModUIPointerEvent e = new ModUIPointerEvent { X = sX, Y = sY, mWidget = w }; Invoke(w.OnPointerCancel, w, e); if (Drag.Source == w) { Invoke(w.OnDragEnd, w, e); EndDrag(); } }
		private static void EndDrag() { Drag.Active = false; Drag.Source = null; Drag.DeltaX = Drag.DeltaY = 0; }
		private static ModCustomWidget FindWidgetRaw(int handle) { lock (sLock) { foreach (Root r in sRoots.ToArray()) if (r.Widget != null && r.Widget.Handle == handle) return r.Widget; } return null; }
		internal static bool HandleKey(int keyCode)
		{
			InvalidateAllVisuals();
			// Global MOD key bindings, highest priority first, only when no pointer drag is active.
			ModKeyBinding[] bs; lock (sLock) { List<ModKeyBinding> l = new List<ModKeyBinding>(sBindings.Values); l.Sort(delegate(ModKeyBinding a, ModKeyBinding b) { return b.Spec.Priority.CompareTo(a.Spec.Priority); }); bs = l.ToArray(); }
			foreach (ModKeyBinding b in bs) if (b.Spec.Enabled && b.Spec.KeyCode == keyCode) { bool when = true; try { using (ModContext.Activate(new ModOwner(b.Owner, b.Owner, null))) when = b.Spec.When == null || b.Spec.When(); } catch (Exception ex) { Log("binding When", ex); when = false; } if (when && b.Spec.Callback != null) { try { bool handled; using (ModContext.Activate(new ModOwner(b.Owner, b.Owner, null))) handled = b.Spec.Callback(b, keyCode); if (handled) return true; } catch (Exception ex) { Log("binding callback", ex); return true; } } }
			if (Drag.Active) { if (keyCode == 27) { CancelCapture(); return true; } return true; }
			ModCustomWidget focus = sFocus > 0 ? FindWidgetRaw(sFocus) : null; if (focus != null && !focus.Visible) { sFocus = 0; focus = null; }
			if (keyCode == 9) { CycleFocus(null); return true; } // Tab; reverse handled by -16? key codes are platform virtual keys.
			if (keyCode == 27)
			{
				if (focus != null && focus.Focusable) { if (focus.OnKeyDown != null) { bool h = false; try { h = focus.OnKeyDown(focus, keyCode); } catch (Exception ex) { Log("widget key", ex); } if (h) return true; } bool blur = true; sFocus = 0; focus.IsFocused = false; Invoke(focus.OnBlur, focus, new ModUIPointerEvent { mWidget = focus }); if (blur) return true; }
				ModPanel top = TopModal(); if (top == null) top = TopVisiblePanel();
				if (top != null && top.Modal && (top.Spec.CloseOnEscape || top.Spec.CloseOnBack)) { ClosePanel(top, true); return true; }
			}
			if (focus != null)
			{
				if (keyCode == 13 && focus.OnClick != null) { Invoke(focus.OnClick, focus, new ModUIPointerEvent { X = focus.Rect.X + focus.Rect.Width / 2, Y = focus.Rect.Y + focus.Rect.Height / 2, Button = ModUIPointerButton.Left, mWidget = focus }); return true; }
				if (focus.OnKeyDown != null) { try { if (focus.OnKeyDown(focus, keyCode)) return true; } catch (Exception ex) { Log("widget key", ex); } }
			}
			foreach (Root r in sRoots.ToArray()) if (r.Panel != null && IsPanelVisible(r.Panel) && r.Panel.Spec.Modal && r.Panel.Spec.OnKeyDown != null) { try { using (ModContext.Activate(new ModOwner(r.Panel.Owner, r.Panel.Owner, null))) r.Panel.Spec.OnKeyDown(r.Panel, keyCode); } catch (Exception ex) { Log("panel key", ex); } return true; }
			return TopModal() != null; // modal blocks all gameplay keys
		}
		private static void CycleFocus(object unused)
		{
			List<ModCustomWidget> list = new List<ModCustomWidget>(); lock (sLock) { foreach (Root r in sRoots.ToArray()) if (r.Widget != null && r.Widget.Visible && r.Widget.Enabled && r.Widget.Focusable && (r.Widget.PanelHandle != 0 || CanDrawGlobalWidget(r.Widget)) && !IsInModalClosure(r)) list.Add(r.Widget); }
			if (list.Count == 0) return; list.Sort(delegate(ModCustomWidget a, ModCustomWidget b) { int c = a.PanelHandle.CompareTo(b.PanelHandle); return c != 0 ? c : a.Handle.CompareTo(b.Handle); }); int idx = list.FindIndex(delegate(ModCustomWidget x) { return x.Handle == sFocus; }); ModCustomWidget next = list[(idx + 1) % list.Count]; if (sFocus > 0 && sFocus != next.Handle) { ModCustomWidget old = FindWidgetRaw(sFocus); if (old != null) { old.IsFocused = false; Invoke(old.OnBlur, old, new ModUIPointerEvent { mWidget = old }); } } ModUIApi.ClearLegacyFocusForFrameworkSwitch(); sFocus = next.Handle; next.IsFocused = true; Invoke(next.OnFocus, next, new ModUIPointerEvent { mWidget = next });
		}
		private static ModPanel TopModal() { ModPanel best = null; int score = int.MinValue; lock (sLock) { foreach (Root r in sRoots.ToArray()) if (r.Panel != null && IsPanelVisible(r.Panel) && r.Panel.Spec.Modal) { int s = (int)r.Panel.Spec.Layer * 100000 + r.Panel.Spec.ZOrder; if (s >= score) { score = s; best = r.Panel; } } } return best; }
		private static ModPanel TopVisiblePanel() { ModPanel best = null; int score = int.MinValue; lock (sLock) { foreach (Root r in sRoots.ToArray()) if (r.Panel != null && IsPanelVisible(r.Panel)) { int s = (int)r.Panel.Spec.Layer * 100000 + r.Panel.Spec.ZOrder; if (s >= score) { score = s; best = r.Panel; } } } return best; }
		internal static ModKeyBinding RegisterBinding(ModKeyBindingSpec spec) { if (spec == null) throw new ArgumentNullException("spec"); string owner = Owner(); string id = string.IsNullOrWhiteSpace(spec.Id) ? "binding" + (sNextBinding + 1) : spec.Id.Trim(); if (id.IndexOf(':') < 0) id = owner + ":" + id; ModKeyBinding b = new ModKeyBinding { Handle = ++sNextBinding, Id = id, Owner = owner, Spec = spec }; lock (sLock) sBindings[id] = b; return b; }
		internal static bool UnregisterBinding(string id) { string key = id ?? string.Empty; if (!string.IsNullOrEmpty(key) && key.IndexOf(':') < 0 && !string.IsNullOrEmpty(ModContext.CurrentOwnerId)) key = ModContext.CurrentOwnerId + ":" + key; lock (sLock) return sBindings.Remove(key); }
		internal static ModUIWorldPoint PointerHitTest(float x, float y)
		{
			ModUIWorldPoint p = new ModUIWorldPoint { X = (int)x, Y = (int)y, Row = -1, Col = -1 }; try
			{
				LawnApp app = GlobalStaticVars.gSexyAppBase as LawnApp; Board b = app != null ? app.mBoard : null; if (b == null) return p; p.Board = b; p.Col = ModNativeWorldApi.PixelToGridX(b, (int)x, (int)y); p.Row = ModNativeWorldApi.PixelToGridY(b, (int)x, (int)y); p.Valid = p.Row >= 0 && p.Row < ModNativeWorldApi.GetGridRows(b) && p.Col >= 0 && p.Col < ModNativeWorldApi.GetGridColumns(b);
			}
			catch { } return p;
		}
		internal static ModUIHudLayout GetHudLayout()
		{
			int w = Math.Max(0, ModDrawApi.ScreenWidth), h = Math.Max(0, ModDrawApi.ScreenHeight); ModUIHudLayout l = new ModUIHudLayout(); l.Screen = new ModUIRect(0, 0, w, h); int inset = Math.Max(4, Math.Min(12, Math.Min(w, h) / 80)); l.SafeArea = new ModUIRect(inset, inset, Math.Max(0, w - inset * 2), Math.Max(0, h - inset * 2)); int seedW = Math.Min(w, Math.Max(120, w * 3 / 4)); l.SeedBank = new ModUIRect(inset, 0, Math.Max(0, seedW - inset), Math.Min(96, Math.Max(44, h / 7))); int bh = Math.Min(56, Math.Max(28, h / 12)); l.TopMenuButton = new ModUIRect(Math.Max(0, w - bh - 12), 12, bh, bh); l.ShovelSlot = new ModUIRect(Math.Max(0, w - bh - 18), 20 + bh, Math.Max(36, bh), Math.Max(36, bh)); return l;
		}
		internal static void Tick()
		{
			ModUITween[] tweens; lock (sLock) { tweens = sTweens.ToArray(); }
			long now = Now;
			bool visualChanged = false;
			foreach (ModUITween t in tweens)
			{
				if (t == null || t.IsDone || t.Cancelled) continue;
				float p = t.DurationMs <= 0 ? 1f : Math.Max(0f, Math.Min(1f, (now - t.StartMs) / (float)t.DurationMs));
					try { using (ModContext.Activate(new ModOwner(t.Owner, t.Owner, null))) t.OnValue(t.ValueAt(now)); visualChanged = true; } catch (Exception ex) { Log("tween value", ex); t.Cancel(); continue; }
					if (p >= 1f && !t.Cancelled) { t.IsDone = true; if (t.OnComplete != null) { try { using (ModContext.Activate(new ModOwner(t.Owner, t.Owner, null))) t.OnComplete(); } catch (Exception ex) { Log("tween complete", ex); } } }
			}
			if (visualChanged) InvalidateAllVisuals();
			lock (sLock) sTweens.RemoveAll(delegate(ModUITween t) { return t == null || t.IsDone; });
			if (sPressed > 0 && !sLongFired && Drag.Source == null) { ModCustomWidget w = FindWidgetRaw(sPressed); if (w != null && Now - sDownSince >= 650) { sLongFired = true; Invoke(w.OnLongPress, w, new ModUIPointerEvent { X = sX, Y = sY, mWidget = w }); } }
		}
		internal static void DrawAll(object graphics)
		{
			Graphics g = graphics as Graphics; if (g == null) return; ModUITheme th = CurrentTheme; EnsureLayout();
			sDrawEpoch++; if (sDrawEpoch == 0) sDrawEpoch = 1;
			// Theme default dialog widgets (old facade) are drawn before panels by ModUIApi.DrawAll.
			sPanelScratch.Clear(); lock (sLock) { for (int i = 0; i < sRoots.Count; i++) { Root r = sRoots[i]; if (r.Panel != null && r.Panel.IsOpen) sPanelScratch.Add(r); } }
			sPanelScratch.Sort(delegate(Root a, Root b) { int c = ((int)a.Panel.Spec.Layer).CompareTo((int)b.Panel.Spec.Layer); if (c != 0) return c; c = a.Panel.Spec.ZOrder.CompareTo(b.Panel.Spec.ZOrder); return c != 0 ? c : a.Panel.Handle.CompareTo(b.Panel.Handle); });
			bool hasModal = false; for (int i = 0; i < sPanelScratch.Count; i++) { ModPanel mp = sPanelScratch[i].Panel; if (IsPanelVisibleForDraw(mp) && mp.Spec.Modal) hasModal = true; }
			if (hasModal) ModDrawApi.FillRect(0, 0, Math.Max(0, ModDrawApi.ScreenWidth), Math.Max(0, ModDrawApi.ScreenHeight), th.Backdrop);
			for (int pi = 0; pi < sPanelScratch.Count; pi++)
			{
				ModPanel p = sPanelScratch[pi].Panel; if (!p.IsOpen || !p.Spec.Visible || !IsPanelVisibleForDraw(p)) continue;
				ModDrawContext dc = p.CachedDrawContext ?? new ModDrawContext(g, null, p.Owner, p);
				dc.mGraphics = g; dc.mBoard = null; dc.mOwnerId = p.Owner; dc.Entity = p;
				ModUIRect cacheRect; int pixelW, pixelH; float scaleX, scaleY;
				bool cacheable = CanCachePanel(p, g, out cacheRect, out pixelW, out pixelH, out scaleX, out scaleY);
				if (cacheable && IsPanelCacheValid(p, cacheRect, pixelW, pixelH))
				{
					PanelCacheHits++;
					ModRendering.DrawCachedTarget(p.CacheTarget, cacheRect.X, cacheRect.Y, cacheRect.Width, cacheRect.Height);
					continue;
				}
				IDisposable scope = null;
				try
				{
					if (ModContext.Current == null || !ReferenceEquals(ModContext.Current, p.CachedOwner)) scope = ModContext.Activate(p.CachedOwner ?? new ModOwner(p.Owner, p.Owner, null));
					if (cacheable && ModRendering.IsCollecting)
					{
						List<ModRendering.DrawCommand> captured = null;
						ModRendering.BeginCapture();
						try { DrawPanelContent(p, g, th, dc); }
						finally { captured = ModRendering.EndCapture(); }
						RenderTarget2D target = EnsurePanelTarget(p, g, pixelW, pixelH);
						bool rendered = false;
						if (target != null && captured != null && captured.Count > 0)
						{
							Matrix post = Matrix.CreateTranslation(-cacheRect.X, -cacheRect.Y, 0f) * Matrix.CreateScale(scaleX, scaleY, 1f);
							rendered = ModRendering.RenderCaptureToTarget(captured, target, post);
						}
						if (rendered)
						{
							p.CacheValid = true;
							p.CacheGlobalVersion = sVisualEpoch;
							p.CachePanelVersion = p.VisualVersion;
							p.CacheRectX = cacheRect.X; p.CacheRectY = cacheRect.Y; p.CacheRectWidth = cacheRect.Width; p.CacheRectHeight = cacheRect.Height;
							p.CachePixelWidth = pixelW; p.CachePixelHeight = pixelH;
							PanelCacheRenders++;
							ModRendering.DrawCachedTarget(target, cacheRect.X, cacheRect.Y, cacheRect.Width, cacheRect.Height);
						}
						else
						{
							if (target == null || captured == null || captured.Count == 0) ModRendering.AppendCapturedToFrame(captured);
							else { ModRendering.AppendCapturedToFrame(captured); p.CacheValid = false; }
						}
					}
					else DrawPanelContent(p, g, th, dc);
				}
				catch (Exception ex) { Log("panel draw", ex); }
				finally { if (scope != null) { try { scope.Dispose(); } catch { } } }
			}
			// Global custom widgets (PanelHandle 0) render above non-dialog panels, below tooltip/drag ghost.
			sGlobalScratch.Clear(); lock (sLock) { for (int i = 0; i < sRoots.Count; i++) { Root r = sRoots[i]; if (r.Widget != null && r.Widget.PanelHandle == 0 && r.Widget.Visible && CanDrawGlobalWidget(r.Widget)) sGlobalScratch.Add(r); } }
			sGlobalScratch.Sort(delegate(Root a, Root b) { int c = a.Widget.ZOrder.CompareTo(b.Widget.ZOrder); return c != 0 ? c : a.Widget.Handle.CompareTo(b.Widget.Handle); });
			for (int i = 0; i < sGlobalScratch.Count; i++) DrawWidget(sGlobalScratch[i].Widget, g, th);
			DrawTransient(g, th);
		}
		internal static int PanelCacheHits, PanelCacheRenders;
		private static void DrawPanelContent(ModPanel p, Graphics g, ModUITheme th, ModDrawContext dc)
		{
			if (p.Spec.BackgroundArtId == "themed") { } bool art = false; if (!string.IsNullOrEmpty(p.Spec.BackgroundArtId)) art = ModDrawApi.DrawImageStretched(p.Spec.BackgroundArtId, p.Rect.X, p.Rect.Y, p.Rect.Width, p.Rect.Height);
			if (!art && th.NineSliceArt != null) art = ModUIPaint.NineSlice(p.Rect, th.NineSliceArt, 12, 12);
			if (!art) { ModUIPaint.Shadow(p.Rect, 5, 65); SexyColor bg = p.Spec.BackgroundColor ?? th.PanelBackground; ModUIPaint.RoundedRect(p.Rect, th.CornerRadius + 2, bg); if (p.Spec.BorderColor.HasValue) ModUIPaint.RoundedOutline(p.Rect, th.CornerRadius + 2, p.Spec.BorderColor.Value, 2); else ModUIPaint.ControlFrame(p.Rect, th.CornerRadius + 2, th, false, 2); }
			if (!string.IsNullOrEmpty(p.Spec.Title)) ModDrawApi.DrawText(p.Spec.Title, p.Rect.X + p.Rect.Width / 2, p.Rect.Y + 12, p.Spec.TitleColor ?? th.PanelTitle, DrawStringJustification.DS_ALIGN_CENTER, 1f, p.Spec.FontId ?? th.FontId);
			if (p.Spec.OnDraw != null) p.Spec.OnDraw(p, dc);
			bool clipped = false;
			try
			{
				if (p.Spec.ClipContent) { ModDrawApi.SetClipRect(p.Rect.X + 1, p.Rect.Y + 1, Math.Max(0, p.Rect.Width - 2), Math.Max(0, p.Rect.Height - 2)); clipped = true; }
				sWidgetScratch.Clear(); lock (sLock) { for (int i = 0; i < sRoots.Count; i++) { Root r = sRoots[i]; if (r.Widget != null && r.Widget.Visible && r.Widget.PanelHandle == p.Handle) sWidgetScratch.Add(r); } }
				sWidgetScratch.Sort(delegate(Root a, Root b) { int c = a.Widget.ZOrder.CompareTo(b.Widget.ZOrder); return c != 0 ? c : a.Widget.Handle.CompareTo(b.Widget.Handle); });
				for (int wi = 0; wi < sWidgetScratch.Count; wi++) DrawWidget(sWidgetScratch[wi].Widget, g, th);
			}
			finally { if (clipped) { try { ModDrawApi.ClearClipRect(); } catch { } } }
		}
		private static bool CanCachePanel(ModPanel p, Graphics g, out ModUIRect cacheRect, out int pixelW, out int pixelH, out float scaleX, out float scaleY)
		{
			cacheRect = default(ModUIRect); pixelW = pixelH = 0; scaleX = scaleY = 1f;
			if (p == null || g == null || !p.Spec.CacheToRenderTarget || !p.Spec.ClipContent || !ModRendering.IsCollecting && !ModRendering.IsCapturing) return false;
			if (p.Rect.Width <= 0 || p.Rect.Height <= 0) return false;
			ScreenScales scales = GlobalStaticVars.gSexyAppBase != null ? GlobalStaticVars.gSexyAppBase.mScreenScales : null;
			if (scales != null) { scaleX = scales.mScaleX > 0.01f ? scales.mScaleX : 1f; scaleY = scales.mScaleY > 0.01f ? scales.mScaleY : 1f; }
			cacheRect = new ModUIRect(p.Rect.X - PanelCachePadding, p.Rect.Y - PanelCachePadding, p.Rect.Width + PanelCachePadding * 2, p.Rect.Height + PanelCachePadding * 2);
			long pw = (long)Math.Ceiling(cacheRect.Width * scaleX), ph = (long)Math.Ceiling(cacheRect.Height * scaleY);
			if (pw <= 0 || ph <= 0 || pw > MaxPanelCacheDimension || ph > MaxPanelCacheDimension || pw * ph > MaxPanelCachePixels) return false;
			pixelW = (int)pw; pixelH = (int)ph;
			return true;
		}
		private static bool IsPanelCacheValid(ModPanel p, ModUIRect r, int pixelW, int pixelH)
		{
			return p.CacheValid && p.CacheTarget != null && !p.CacheTarget.IsDisposed && p.CacheTarget.Width == pixelW && p.CacheTarget.Height == pixelH
				&& p.CacheGlobalVersion == sVisualEpoch && p.CachePanelVersion == p.VisualVersion
				&& p.CacheRectX == r.X && p.CacheRectY == r.Y && p.CacheRectWidth == r.Width && p.CacheRectHeight == r.Height;
		}
		private static RenderTarget2D EnsurePanelTarget(ModPanel p, Graphics g, int pixelW, int pixelH)
		{
			GraphicsDevice d = g != null ? g.GraphicsDevice : null;
			if (d == null || d.IsDisposed) { DisposePanelCache(p); return null; }
			if (p.CacheTarget != null && !p.CacheTarget.IsDisposed && p.CacheTarget.Width == pixelW && p.CacheTarget.Height == pixelH && p.CacheTarget.GraphicsDevice == d) return p.CacheTarget;
			DisposePanelCache(p);
			try
			{
				p.CacheTarget = new RenderTarget2D(d, pixelW, pixelH, false, SurfaceFormat.Color, DepthFormat.None, 0, RenderTargetUsage.DiscardContents);
				return p.CacheTarget;
			}
			catch (Exception ex) { Log("panel cache target", ex); p.CacheTarget = null; return null; }
		}
		private static bool IsPanelVisibleForDraw(ModPanel p)
		{
			if (p == null) return false;
			if (p.VisibilityEpoch == sDrawEpoch) return p.VisibilityValue;
			bool v = IsPanelVisible(p);
			p.VisibilityEpoch = sDrawEpoch; p.VisibilityValue = v;
			return v;
		}
		private static void DrawWidget(ModCustomWidget w, Graphics g, ModUITheme th)
		{
			if (!w.Visible || w.IsDead) return; w.State = !w.Enabled ? ModUIState.Disabled : (w.IsPressed ? ModUIState.Pressed : (w.Selected ? ModUIState.Selected : (w.IsHovered || w.IsFocused ? ModUIState.Hovered : ModUIState.Normal)));
			IDisposable scope = null;
			ModDrawApi.PushTransform();
			try
			{
				if (w.OnDraw != null)
				{
					if (ModContext.Current == null || !ReferenceEquals(ModContext.Current, w.CachedOwner)) scope = ModContext.Activate(w.CachedOwner ?? new ModOwner(w.Owner, w.Owner, null));
					ModDrawContext dc = w.CachedDrawContext ?? new ModDrawContext(g, null, w.Owner, w);
					dc.mGraphics = g; dc.mBoard = null; dc.mOwnerId = w.Owner; dc.Entity = w;
					w.OnDraw(w, dc);
				}
			}
			catch (Exception ex) { Log("widget draw", ex); }
			finally
			{
				if (scope != null) { try { scope.Dispose(); } catch { } }
				ModDrawApi.PopTransform();
			}
			if (w.IsFocused && w.ShowFocusRing)
			{
				ModUIRect r = new ModUIRect(w.Rect.X - 3, w.Rect.Y - 3, w.Rect.Width + 6, w.Rect.Height + 6);
				ModUIPaint.ControlFrame(r, th.CornerRadius + 2, th, true, 2);
			}
			if (Drag.Active && Drag.Source != null && Drag.Source != w && Drag.Source.Rect.Intersect(w.Rect).Width > 0) ModUIPaint.RoundedOutline(new ModUIRect(w.Rect.X - 1, w.Rect.Y - 1, w.Rect.Width + 2, w.Rect.Height + 2), th.CornerRadius + 1, th.Accent, 2);
		}
		private static void DrawTransient(Graphics g, ModUITheme th)
		{
			if (Drag.Active && Drag.Source != null)
			{
				ModCustomWidget s = Drag.Source; int gw = Math.Max(20, s.Rect.Width / 2), gh = Math.Max(20, s.Rect.Height / 2); ModDrawContext dc = s.CachedDrawContext ?? new ModDrawContext(g, null, s.Owner, s); dc.mGraphics = g; dc.mBoard = null; dc.mOwnerId = s.Owner; dc.Entity = s; ModUIPaint.RoundedRect(new ModUIRect(Drag.X - gw / 2 + 8, Drag.Y - gh / 2 + 10, gw, gh), th.CornerRadius, new SexyColor(30, 36, 42, 160)); if (s.OnDraw != null) { ModUIRect saved = s.Rect; try { s.Rect = new ModUIRect(Drag.X - gw / 2, Drag.Y - gh / 2, gw, gh); s.OnDraw(s, dc); } catch { } finally { s.Rect = saved; } } ModUIPaint.ControlFrame(s.Rect, 1, th, true);
			}
			ModCustomWidget tw = sHover > 0 ? FindWidgetRaw(sHover) : null; if (tw != null && !string.IsNullOrEmpty(tw.Tooltip) && sTooltipWidget == tw && sTooltipText == tw.Tooltip && Now >= sTooltipReady)
			{
				string text = tw.Tooltip; int maxW = Math.Max(60, Math.Min(260, ModDrawApi.ScreenWidth - 16)); int pad = 7, lineH = Math.Max(16, ModDrawApi.MeasureTextHeight(th.FontId) + 2); int lines = 1, w = pad * 2; foreach (string part in text.Split('\n')) { lines++; }
				int twidth = Math.Min(maxW, Math.Max(60, text.Length * 8 + pad * 2)), theight = Math.Max(1, text.Split('\n').Length) * lineH + pad * 2; int tx = sX + 14, ty = sY + 18; if (tx + twidth > ModDrawApi.ScreenWidth - 4) tx = Math.Max(4, sX - twidth - 8); if (ty + theight > ModDrawApi.ScreenHeight - 4) ty = Math.Max(4, sY - theight - 8); ModUIRect tr = new ModUIRect(tx, ty, twidth, theight); ModUIPaint.Shadow(tr, 3, 65); ModUIPaint.RoundedRect(tr, th.CornerRadius, new SexyColor(18, 23, 30, 246)); ModUIPaint.ControlFrame(tr, th.CornerRadius, th, false); string[] parts = text.Split('\n'); for (int i = 0; i < parts.Length; i++) ModDrawApi.DrawText(parts[i], tx + pad, ty + pad + i * lineH, th.Text, DrawStringJustification.DS_ALIGN_LEFT, 1f, th.FontId);
			}
		}
		internal static void ResetForTest()
		{
			lock (sLock)
			{
				foreach (Root r in sRoots.ToArray()) { if (r.Widget != null) r.Widget.IsDead = true; if (r.Panel != null) DisposePanelCache(r.Panel); } sRoots.Clear(); sBindings.Clear(); foreach (ModUITween t in sTweens) t.Cancel(); sTweens.Clear(); sFocus = sHover = sPressed = sCaptureKey = 0; sCapture = false; sPressedPanel = 0; sPanelDragging = false; EndDrag(); IsPaused = false;
				List<string> stale = new List<string>(); foreach (KeyValuePair<string, ModUITheme> kv in sThemes) if (string.Equals(kv.Value.OwnerId, "ui_selftest", StringComparison.OrdinalIgnoreCase)) stale.Add(kv.Key);
				foreach (string k in stale) { if (sTheme == sThemes[k]) sTheme = null; sThemes.Remove(k); }
			}
			sLayoutDirty = true;
			PanelCacheHits = 0; PanelCacheRenders = 0;
		}
		private static void Invoke(Action<ModCustomWidget, ModUIPointerEvent> callback, ModCustomWidget w, ModUIPointerEvent e)
		{
			if (callback == null) return;
			try
			{
				// 控件创建/挂到面板时记录了真实 Owner；所有指针、点击、悬停、拖拽回调期间恢复该作用域。
				using (ModContext.Activate(w != null && w.CachedOwner != null ? w.CachedOwner : new ModOwner(w != null ? w.Owner : null, w != null ? w.Owner : null, null))) callback(w, e);
			}
			catch (Exception ex) { Log("widget callback", ex); }
		}
		private static void Log(string where, Exception ex) { sLastError = where + ": " + ex.Message; try { ModDiagnostics.Log("UI", sLastError); } catch { } }
		private static void Log(string where, string msg) { sLastError = where + ": " + msg; try { ModDiagnostics.Log("UI", sLastError); } catch { } }
	}
}
