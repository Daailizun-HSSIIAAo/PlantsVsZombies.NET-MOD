using System;
using System.Collections.Generic;
using Sexy;

namespace Lawn.Modding
{
	/// <summary>链式面板构造器；Build 优先使用当前有效的 Owner，缺失时回退到构造时捕获的 Owner 作用域内注册，支持在菜单子页/键位回调中直接使用。</summary>
	public sealed class ModPanelBuilder
	{
		private readonly ModPanelSpec mSpec = new ModPanelSpec();
		private readonly string mCreatorOwnerId;
		internal ModPanelBuilder(string id, string title, int x, int y, int w, int h)
		{
			mSpec.Id = id; mSpec.Title = title; mSpec.X = x; mSpec.Y = y; mSpec.Width = w; mSpec.Height = h;
			// 创建时捕获调用方 Owner；即使 Build 在异步/无环境作用域回调中执行也归回真实 MOD。
			mCreatorOwnerId = ModContext.ResolveSubscriberOwner();
		}
		public ModPanelBuilder Modal(bool v = true) { mSpec.Modal = v; return this; }
		public ModPanelBuilder PauseGame(bool v = true) { mSpec.PauseGame = v; return this; }
		public ModPanelBuilder Layer(ModUILayer v) { mSpec.Layer = v; return this; }
		public ModPanelBuilder ZOrder(int v) { mSpec.ZOrder = v; return this; }
		public ModPanelBuilder Lifecycle(ModUILifecycle v) { mSpec.Lifecycle = v; return this; }
		public ModPanelBuilder Anchor(ModUIAnchor v) { mSpec.Anchor = v; return this; }
		public ModPanelBuilder Margin(int left, int top, int right = 0, int bottom = 0) { mSpec.MarginLeft = left; mSpec.MarginTop = top; mSpec.MarginRight = right; mSpec.MarginBottom = bottom; return this; }
		public ModPanelBuilder CloseOnEscape(bool v = true) { mSpec.CloseOnEscape = v; return this; }
		public ModPanelBuilder Visible(bool v = true) { mSpec.Visible = v; return this; }
		public ModPanelBuilder Draggable(bool v = true) { mSpec.Draggable = v; return this; }
		public ModPanelBuilder ClipContent(bool v = true) { mSpec.ClipContent = v; return this; }
		public ModPanelBuilder Background(SexyColor v) { mSpec.BackgroundColor = v; return this; }
		public ModPanelBuilder Border(SexyColor v) { mSpec.BorderColor = v; return this; }
		public ModPanelBuilder TitleColor(SexyColor v) { mSpec.TitleColor = v; return this; }
		public ModPanelBuilder BackgroundArt(string artId) { mSpec.BackgroundArtId = artId; return this; }
		public ModPanelBuilder Font(string fontId) { mSpec.FontId = fontId; return this; }
		public ModPanelBuilder OnDraw(Action<ModPanel, ModDrawContext> cb) { mSpec.OnDraw = cb; return this; }
		public ModPanelBuilder OnClose(Action<ModPanel> cb) { mSpec.OnClose = cb; return this; }
		public ModPanelBuilder OnShow(Action<ModPanel> cb) { mSpec.OnShow = cb; return this; }
		public ModPanel Build()
		{
			ModPanel built = null;
			string owner = ModContext.CurrentOwnerId;
			if (string.IsNullOrEmpty(owner) || string.Equals(owner, "unknown", StringComparison.OrdinalIgnoreCase)) owner = mCreatorOwnerId;
			if (string.IsNullOrEmpty(owner) || string.Equals(owner, "unknown", StringComparison.OrdinalIgnoreCase)) owner = ModContext.ResolveSubscriberOwner();
			ModUIApi.RunInOwnerScope(owner, delegate { built = ModUIFramework.AddPanel(mSpec); });
			return built;
		}
	}

	/// <summary>链式按钮构造器；AddTo 返回 ModCustomWidget 以便后续绑定拖拽/动画/主题状态。</summary>
	public sealed class ModButtonBuilder
	{
		private readonly ModButtonSpec mSpec;
		internal ModButtonBuilder(string text, int x, int y, int w, int h) { mSpec = new ModButtonSpec { Text = text, X = x, Y = y, Width = w, Height = h }; }
		public ModButtonBuilder At(int x, int y) { mSpec.X = x; mSpec.Y = y; return this; }
		public ModButtonBuilder Size(int w, int h) { mSpec.Width = w; mSpec.Height = h; return this; }
		public ModButtonBuilder Icon(string artId, int size = 24, int gap = 6) { mSpec.IconArtId = artId; mSpec.IconSize = size; mSpec.IconGap = gap; return this; }
		public ModButtonBuilder Tooltip(string text) { mSpec.Tooltip = text; return this; }
		public ModButtonBuilder NineSlice(string[] art) { mSpec.NineSliceArt = art; return this; }
		public ModButtonBuilder Disabled(bool v = true) { mSpec.Disabled = v; return this; }
		public ModButtonBuilder Toggle(bool v = true) { mSpec.Toggle = v; return this; }
		public ModButtonBuilder Selected(bool v = true) { mSpec.Selected = v; return this; }
		public ModButtonBuilder Draggable(bool v = true) { mSpec.Draggable = v; return this; }
		public ModButtonBuilder ClickSound(string soundId) { mSpec.ClickSound = soundId; return this; }
		public ModButtonBuilder OnClick(Action v) { mSpec.OnClick = v; return this; }
		public ModButtonBuilder Colors(SexyColor? normal = null, SexyColor? hover = null, SexyColor? pressed = null) { mSpec.NormalColor = normal; mSpec.HoverColor = hover; mSpec.PressedColor = pressed; return this; }
		public ModButtonBuilder TextColor(SexyColor v) { mSpec.TextColor = v; return this; }
		public ModButtonBuilder WantsFocus(bool v = true) { mSpec.WantsFocus = v; return this; }
		public ModCustomWidget AddTo(int panelHandle) { return ModUIFramework.AddWidgetFromModButton(panelHandle, mSpec); }
	}

	public class ModUITween
	{
		public string Owner { get; internal set; }
		public long StartMs { get; internal set; }
		public long DurationMs { get; internal set; }
		public float From, To;
		public ModUIEase Ease;
		public Action<float> OnValue;
		public Action OnComplete;
		public bool IsDone { get; internal set; }
		public bool Cancelled { get; internal set; }
		/// <summary>纯函数：在指定毫秒求值（可不注册动画器直接用于 OnDraw 过渡）。</summary>
		public float ValueAt(long nowMs) { float raw = DurationMs <= 0 ? 1f : Math.Max(0f, Math.Min(1f, (nowMs - StartMs) / (float)DurationMs)); return From + (To - From) * ModUIEaseUtil.Evaluate(Ease, raw); }
		public void Cancel() { Cancelled = true; IsDone = true; }
	}

	public enum ModUIEase { Linear, InQuad, OutQuad, InOutQuad, OutCubic, InOutCubic, OutBack }
	public static class ModUIEaseUtil
	{
		public static float Evaluate(ModUIEase ease, float t)
		{
			t = Math.Max(0f, Math.Min(1f, t));
			switch (ease)
			{
				case ModUIEase.InQuad: return t * t;
				case ModUIEase.OutQuad: return 1f - (1f - t) * (1f - t);
				case ModUIEase.InOutQuad: return t < 0.5f ? 2f * t * t : 1f - (float)Math.Pow(-2f * t + 2f, 2) / 2f;
				case ModUIEase.OutCubic: return 1f - (float)Math.Pow(1f - t, 3);
				case ModUIEase.InOutCubic: return t < 0.5f ? 4f * t * t * t : 1f - (float)Math.Pow(-2f * t + 2f, 3) / 2f;
				case ModUIEase.OutBack: { const float c1 = 1.70158f, c3 = c1 + 1f; return 1f + c3 * (float)Math.Pow(t - 1f, 3) + c1 * (float)Math.Pow(t - 1f, 2); }
				default: return t;
			}
		}
	}

	public static partial class ModUIApi
	{
		public static ModPanelBuilder Panel(string id, string title, int x, int y, int width, int height) { return new ModPanelBuilder(id, title, x, y, width, height); }
		public static ModButtonBuilder Button(string text, int x, int y, int width, int height) { return new ModButtonBuilder(text, x, y, width, height); }
		/// <summary>注册逐帧补间：OnValue(插值) 在每次 UI 绘制前推进；返回对象可 Cancel，owner 清理自动取消。</summary>
		public static ModUITween Animate(float from, float to, int durationMs, Action<float> onValue, ModUIEase ease = ModUIEase.OutQuad, Action onComplete = null)
		{
			if (onValue == null) throw new ArgumentNullException("onValue");
			// 补间可能在事件/指针回调/随包辅助 DLL/共享工具包中创建：按真实调用方/闭包归属捕获 Owner，避免热重载漏清旧动画。
			string tweenOwner = ModContext.ResolveSubscriberOwner();
			ModUITween t = new ModUITween { Owner = tweenOwner ?? string.Empty, StartMs = Environment.TickCount, DurationMs = Math.Max(0, durationMs), From = from, To = to, OnValue = onValue, OnComplete = onComplete, Ease = ease };
			ModUIFramework.AddTween(t); return t;
		}
	}
}
