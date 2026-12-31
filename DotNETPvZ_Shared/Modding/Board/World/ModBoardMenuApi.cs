// ============================================================================
// Board 内 MOD 功能菜单（入口位于原释放法术按钮位置）。
//
// * 入口按钮由宿主绘制并放在钱袋/释放法术按钮锚点；点击后弹出垂直菜单。
// * 菜单项由 MOD 注册，支持 Action / Toggle / Choice / Slider / Submenu / Custom 形式；
//   菜单最多显示 3 个 34px 行高，超出可滚轮/拖动滚动。
// * 点击带面板的项，在菜单右侧弹出二级配置面板；面板可用 ModBoardMenuPanel 的链式辅助
//   方法快速添加按钮/开关/下拉/滑块，也可直接用 Panel.Handle 添加任意 MOD UI 控件。
// * 注册项按 Owner 隔离、自动 HMR 清理；菜单/入口由宿主持有，不随某个 MOD 卸载而消失。
// ============================================================================
using System;
using System.Collections.Generic;
using System.Linq;
using System.Reflection;
using System.Runtime.CompilerServices;
using Lawn;
using Sexy;
using Sexy.TodLib;

namespace Lawn.Modding
{
	public enum ModBoardMenuEntryKind
	{
		Action = 0,
		Toggle = 1,
		Choice = 2,
		Slider = 3,
		Submenu = 4,
		Custom = 5
	}

	public enum ModBoardMenuTone
	{
		Normal = 0,
		Accent = 1,
		Danger = 2
	}

	/// <summary>自定义菜单行绘制上下文（传给 CustomDraw）。Rect 为绝对逻辑坐标，模组可自行绘制整行内容。</summary>
	public struct ModBoardMenuRowContext
	{
		public ModBoardMenuEntry Entry;
		public ModUIRect Rect;
		public bool Hovered;
		public bool Enabled;
		public int Index;
	}

	/// <summary>一个 Board 功能菜单项。直接 new 后交给 ModBoardMenuApi.Register，或使用 RegisterAction/Toggle/Choice/Slider/Panel 工厂。</summary>
	public sealed class ModBoardMenuEntry
	{
		public string Id;
		public string Text = string.Empty;
		public string Glyph = string.Empty;
		public string IconArtId = string.Empty;
		public string Tooltip = string.Empty;
		/// <summary>Action/Custom 的静态右侧文本；Toggle/Choice/Slider 默认从状态生成，也可用 GetTrailingText 覆盖。</summary>
		public string TrailingText = string.Empty;
		public ModBoardMenuEntryKind Kind = ModBoardMenuEntryKind.Action;
		public ModBoardMenuTone Tone = ModBoardMenuTone.Normal;
		/// <summary>同一菜单内排序，小者在前；同 Order 按注册顺序。</summary>
		public int Order;
		/// <summary>静态禁用；动态禁用请用 IsEnabled。</summary>
		public bool Enabled = true;
		/// <summary>Action 项点击后是否关闭菜单（默认 true）。</summary>
		public bool CloseMenuOnInvoke = true;
		public Func<bool> IsVisible;
		public Func<bool> IsEnabled;
		public Func<string> GetText;
		public Func<string> GetTrailingText;
		public Func<string> GetTooltip;
		/// <summary>无二级面板的 Action 点击回调；带 BuildPanel 时由二级面板负责操作。</summary>
		public Action OnInvoke;
		/// <summary>Toggle 当前状态（字段）；也可用 GetChecked 提供动态值。</summary>
		public bool Checked;
		public Func<bool> GetChecked;
		public Action<bool> OnToggled;
		/// <summary>Choice 选项；空则不能配置。</summary>
		public string[] Choices;
		/// <summary>Choice 当前索引；也可用 GetChoiceIndex 提供动态值。</summary>
		public int ChoiceIndex;
		public Func<int> GetChoiceIndex;
		public Action<int> OnChoiceChanged;
		/// <summary>Slider 当前值/范围；也可用 GetValue 提供动态值。</summary>
		public float Value, Min, Max = 1f, Step;
		public Func<float> GetValue;
		public Action<float> OnValueChanged;
		/// <summary>二级配置面板构建回调；非空时点击打开右侧面板，而不是执行 OnInvoke。</summary>
		public Action<ModBoardMenuPanel> BuildPanel;
		public int PanelWidth = 320;
		/// <summary>0=按类型取默认高度（Toggle/Choice/Slider 约 132，Submenu/Custom 约 200）。</summary>
		public int PanelHeight;
		/// <summary>自定义行绘制；设置后宿主只画行背景/分隔线与滚动条，内容由 MOD 自绘。回调在条目 Owner 作用域下执行。</summary>
		public Action<ModDrawContext, ModBoardMenuRowContext> CustomDraw;
		public string OwnerId { get; internal set; }
		public string OwnerName { get; internal set; }
		internal int Sequence;

		internal ModBoardMenuEntry CloneForRegistration()
		{
			ModBoardMenuEntry e = (ModBoardMenuEntry)this.MemberwiseClone();
			if (this.Choices != null) e.Choices = (string[])this.Choices.Clone();
			e.OwnerId = null; e.OwnerName = null; e.Sequence = 0;
			return e;
		}
	}

	/// <summary>
	/// 二级配置面板构建辅助。内容坐标以 Panel 内左上角为原点（与 ModUIApi/ModUIWidgets 的
	/// panel-relative 坐标一致）；Add* 方法按从上到下的顺序自动排版。
	/// 面板底部 40px 预留给宿主添加的“关闭”按钮。
	/// </summary>
	public sealed class ModBoardMenuPanel
	{
		private const int InnerPad = 12;
		private const int FooterHeight = 42;
		private const int ControlGap = 8;
		internal ModBoardMenuPanel(ModPanel thePanel, ModBoardMenuEntry theEntry)
		{
			this.Panel = thePanel;
			this.Entry = theEntry;
			this.NextY = string.IsNullOrEmpty(thePanel != null && thePanel.Spec != null ? thePanel.Spec.Title : string.Empty) ? 10 : 42;
		}
		public ModPanel Panel { get; private set; }
		public ModBoardMenuEntry Entry { get; private set; }
		public int Width { get { return this.Panel != null ? this.Panel.Rect.Width : 0; } }
		public int Height { get { return this.Panel != null ? this.Panel.Rect.Height : 0; } }
		public int ContentLeft { get { return InnerPad; } }
		public int ContentWidth { get { return Math.Max(40, this.Width - InnerPad * 2); } }
		public int ContentTop { get { return string.IsNullOrEmpty(this.Panel != null && this.Panel.Spec != null ? this.Panel.Spec.Title : string.Empty) ? 10 : 42; } }
		public int ContentBottom { get { return Math.Max(this.ContentTop, this.Height - FooterHeight); } }
		/// <summary>下一个 Add* 控件的相对 Y 坐标；Mod 可在 Add* 之间直接修改以自定义排版。</summary>
		public int NextY { get; set; }

		public void Close() { ModBoardMenuRuntime.CloseSecondary(); }

		private int TakeY(int theHeight)
		{
			int y = this.NextY;
			this.NextY = y + Math.Max(1, theHeight) + ControlGap;
			return y;
		}

		/// <summary>添加一个标准主题按钮；返回 Widget 可继续改 Selected/Data 等。</summary>
		public ModCustomWidget AddButton(string theText, Action theOnClick, int theHeight = 34, int theWidth = 0, string theTooltip = null)
		{
			if (this.Panel == null) return null;
			int h = Math.Max(20, theHeight), w = theWidth > 0 ? theWidth : this.ContentWidth;
			int y = this.TakeY(h);
			return ModUIWidgets.AddButton(this.Panel.Handle, new ModButtonSpec
			{
				Text = theText ?? string.Empty, X = this.ContentLeft, Y = y, Width = w, Height = h,
				OnClick = theOnClick, Tooltip = theTooltip, WantsFocus = true, TextAlign = 1
			});
		}

		/// <summary>添加一个复选框式开关。</summary>
		public ModCustomWidget AddToggle(string theText, bool theValue, Action<bool> theOnChanged = null, int theHeight = 32, string theTooltip = null)
		{
			if (this.Panel == null) return null;
			int y = this.TakeY(theHeight);
			ModSelectableWidget sw = ModUIWidgets.AddCheckbox(this.Panel.Handle, new ModUISelectableSpec
			{
				X = this.ContentLeft, Y = y, Width = this.ContentWidth, Height = theHeight, Text = theText ?? string.Empty,
				Selected = theValue, OnChanged = delegate(ModSelectableWidget w) { if (theOnChanged != null) theOnChanged(w.Selected); },
				Tooltip = theTooltip
			});
			return sw != null ? sw.Widget : null;
		}

		/// <summary>添加一个点击循环的下拉选择器（ModUIWidgets.AddDropdown 的标准交互）。</summary>
		public ModCustomWidget AddChoice(string theLabel, string[] theOptions, int theSelectedIndex, Action<int> theOnChanged = null, int theHeight = 34, string theTooltip = null)
		{
			if (this.Panel == null) return null;
			int y = this.TakeY(theHeight);
			return ModUIWidgets.AddDropdown(this.Panel.Handle, new ModDropdownSpec
			{
				X = this.ContentLeft, Y = y, Width = this.ContentWidth, Height = theHeight,
				Items = theOptions ?? new string[0], SelectedIndex = theSelectedIndex,
				OnSelect = theOnChanged, Tooltip = theTooltip
			});
		}

		public ModCustomWidget AddSlider(string theLabel, float theMin, float theMax, float theValue, float theStep, Action<float> theOnChanged = null, int theHeight = 34, string theTooltip = null)
		{
			if (this.Panel == null) return null;
			int y = this.TakeY(theHeight);
			return ModUIWidgets.AddSlider(this.Panel.Handle, new ModSliderSpec
			{
				X = this.ContentLeft, Y = y, Width = this.ContentWidth, Height = theHeight,
				Min = theMin, Max = theMax > theMin ? theMax : theMin + 1f, Value = theValue,
				Step = Math.Max(0f, theStep), OnChanged = theOnChanged, ShowValue = true, Tooltip = theTooltip
			});
		}

		/// <summary>添加一行只读说明文字。</summary>
		public ModCustomWidget AddText(string theText, int theHeight = 24)
		{
			if (this.Panel == null) return null;
			int y = this.TakeY(theHeight);
			ModCustomWidget w = new ModCustomWidget
			{
				Id = "board_menu_text", Rect = new ModUIRect(this.ContentLeft, y, this.ContentWidth, theHeight), Focusable = false,
				OnDraw = delegate(ModCustomWidget cw, ModDrawContext d)
				{
					ModUITheme th = ModUIApi.CurrentTheme;
					int ty = cw.Rect.Y + Math.Max(0, (cw.Rect.Height - ModDrawApi.MeasureTextHeight(th.FontId)) / 2);
					ModDrawApi.DrawText(theText ?? string.Empty, cw.Rect.X, ty, th.TextMuted, DrawStringJustification.DS_ALIGN_LEFT, 1f, th.FontId);
				}
			};
			return ModUIApi.AddCustomWidget(this.Panel.Handle, w);
		}

		/// <summary>添加一个自绘自定义控件并推进布局游标。</summary>
		public ModCustomWidget AddCustom(int theWidth, int theHeight, Action<ModCustomWidget, ModDrawContext> theDraw, string theId = null)
		{
			if (this.Panel == null || theDraw == null) return null;
			int w = theWidth > 0 ? theWidth : this.ContentWidth;
			int y = this.TakeY(theHeight);
			return ModUIApi.AddCustomWidget(this.Panel.Handle, new ModCustomWidget
			{
				Id = string.IsNullOrEmpty(theId) ? "board_menu_custom" : theId,
				Rect = new ModUIRect(this.ContentLeft, y, w, Math.Max(1, theHeight)), OnDraw = theDraw, Focusable = false
			});
		}
	}

	public static class ModBoardMenuApi
	{
		private static readonly object sLock = new object();
		private static readonly List<ModBoardMenuEntry> sEntries = new List<ModBoardMenuEntry>();
		private static int sNextSequence;

		private static string OwnerIdOf(Assembly theCaller)
		{
			try
			{
				ModOwner o = ModContext.ResolveOwner(theCaller);
				return o != null && !string.IsNullOrEmpty(o.Id) ? o.Id : "unknown";
			}
			catch { return "unknown"; }
		}
		private static string OwnerNameOf(Assembly theCaller)
		{
			try
			{
				ModOwner o = ModContext.ResolveOwner(theCaller);
				return o != null && !string.IsNullOrEmpty(o.Name) ? o.Name : OwnerIdOf(theCaller);
			}
			catch { return "unknown"; }
		}

		/// <summary>注册一个菜单项（同 Owner 同 Id 覆盖；不同 Owner 抢同一 Id 抛 InvalidOperationException）。</summary>
		[MethodImpl(MethodImplOptions.NoInlining)]
		public static ModBoardMenuEntry Register(ModBoardMenuEntry theEntry)
		{
			return RegisterCore(theEntry, OwnerIdOf(Assembly.GetCallingAssembly()), OwnerNameOf(Assembly.GetCallingAssembly()));
		}

		private static ModBoardMenuEntry RegisterCore(ModBoardMenuEntry theEntry, string theOwnerId, string theOwnerName)
		{
			if (theEntry == null) throw new ArgumentNullException("theEntry");
			string id = (theEntry.Id ?? string.Empty).Trim();
			if (id.Length == 0) throw new ArgumentException("ModBoardMenuEntry.Id is required.");
			if (id.Length > 128) throw new ArgumentException("ModBoardMenuEntry.Id is too long.");
			ModBoardMenuEntry e = theEntry.CloneForRegistration();
			e.Id = id; e.OwnerId = theOwnerId; e.OwnerName = theOwnerName;
			if (string.IsNullOrEmpty(e.Text)) e.Text = id;
			if (e.Max <= e.Min) e.Max = e.Min + 1f;
			lock (sLock)
			{
				ModBoardMenuEntry old = sEntries.FirstOrDefault(x => x != null && string.Equals(x.Id, id, StringComparison.OrdinalIgnoreCase));
				if (old != null && !string.Equals(old.OwnerId, theOwnerId, StringComparison.OrdinalIgnoreCase))
					throw new InvalidOperationException("board menu entry id collision: " + id + " (owner " + theOwnerId + " / existing " + old.OwnerId + ")");
				if (old != null) sEntries.Remove(old);
				e.Sequence = ++sNextSequence;
				sEntries.Add(e);
			}
			ModBoardMenuRuntime.NotifyEntriesChanged();
			return e;
		}

		[MethodImpl(MethodImplOptions.NoInlining)]
		public static ModBoardMenuEntry RegisterAction(string theId, string theText, Action theOnClick, string theGlyph = null, int theOrder = 0)
		{
			Assembly caller = Assembly.GetCallingAssembly();
			ModBoardMenuEntry e = new ModBoardMenuEntry { Id = theId, Text = theText, Kind = ModBoardMenuEntryKind.Action, Glyph = theGlyph ?? string.Empty, Order = theOrder, OnInvoke = theOnClick };
			return RegisterCore(e, OwnerIdOf(caller), OwnerNameOf(caller));
		}

		[MethodImpl(MethodImplOptions.NoInlining)]
		public static ModBoardMenuEntry RegisterPanel(string theId, string theText, Action<ModBoardMenuPanel> theBuildPanel, int thePanelWidth = 320, int thePanelHeight = 200, string theGlyph = null, int theOrder = 0)
		{
			Assembly caller = Assembly.GetCallingAssembly();
			if (theBuildPanel == null) throw new ArgumentNullException("theBuildPanel");
			ModBoardMenuEntry e = new ModBoardMenuEntry
			{
				Id = theId, Text = theText, Kind = ModBoardMenuEntryKind.Submenu, Glyph = theGlyph ?? string.Empty, Order = theOrder,
				BuildPanel = theBuildPanel, PanelWidth = Math.Max(200, thePanelWidth), PanelHeight = Math.Max(100, thePanelHeight)
			};
			return RegisterCore(e, OwnerIdOf(caller), OwnerNameOf(caller));
		}

		[MethodImpl(MethodImplOptions.NoInlining)]
		public static ModBoardMenuEntry RegisterToggle(string theId, string theText, bool theInitialValue, Action<bool> theOnChanged = null, string theGlyph = null, int theOrder = 0)
		{
			Assembly caller = Assembly.GetCallingAssembly();
			ModBoardMenuEntry e = new ModBoardMenuEntry
			{
				Id = theId, Text = theText, Kind = ModBoardMenuEntryKind.Toggle, Glyph = theGlyph ?? string.Empty, Order = theOrder,
				Checked = theInitialValue, OnToggled = theOnChanged, PanelWidth = 320, PanelHeight = 132
			};
			return RegisterCore(e, OwnerIdOf(caller), OwnerNameOf(caller));
		}

		[MethodImpl(MethodImplOptions.NoInlining)]
		public static ModBoardMenuEntry RegisterChoice(string theId, string theText, string[] theChoices, int theInitialIndex, Action<int> theOnChanged = null, string theGlyph = null, int theOrder = 0)
		{
			Assembly caller = Assembly.GetCallingAssembly();
			if (theChoices == null || theChoices.Length == 0) throw new ArgumentException("choices are required.", "theChoices");
			ModBoardMenuEntry e = new ModBoardMenuEntry
			{
				Id = theId, Text = theText, Kind = ModBoardMenuEntryKind.Choice, Glyph = theGlyph ?? string.Empty, Order = theOrder,
				Choices = (string[])theChoices.Clone(), ChoiceIndex = Math.Max(0, Math.Min(theChoices.Length - 1, theInitialIndex)),
				OnChoiceChanged = theOnChanged, PanelWidth = 320, PanelHeight = 132
			};
			return RegisterCore(e, OwnerIdOf(caller), OwnerNameOf(caller));
		}

		[MethodImpl(MethodImplOptions.NoInlining)]
		public static ModBoardMenuEntry RegisterSlider(string theId, string theText, float theMin, float theMax, float theInitialValue, float theStep, Action<float> theOnChanged = null, string theGlyph = null, int theOrder = 0)
		{
			Assembly caller = Assembly.GetCallingAssembly();
			float max = theMax > theMin ? theMax : theMin + 1f;
			ModBoardMenuEntry e = new ModBoardMenuEntry
			{
				Id = theId, Text = theText, Kind = ModBoardMenuEntryKind.Slider, Glyph = theGlyph ?? string.Empty, Order = theOrder,
				Min = theMin, Max = max, Step = Math.Max(0f, theStep), Value = Math.Max(theMin, Math.Min(max, theInitialValue)),
				OnValueChanged = theOnChanged, PanelWidth = 320, PanelHeight = 132
			};
			return RegisterCore(e, OwnerIdOf(caller), OwnerNameOf(caller));
		}

		public static bool Unregister(string theId, string theOwnerId = null)
		{
			if (string.IsNullOrWhiteSpace(theId)) return false;
			string id = theId.Trim();
			bool removed = false;
			lock (sLock)
			{
				for (int i = sEntries.Count - 1; i >= 0; i--)
				{
					ModBoardMenuEntry e = sEntries[i];
					if (e == null || !string.Equals(e.Id, id, StringComparison.OrdinalIgnoreCase)) continue;
					if (theOwnerId != null && !string.Equals(e.OwnerId, theOwnerId, StringComparison.OrdinalIgnoreCase)) continue;
					sEntries.RemoveAt(i); removed = true;
				}
			}
			if (removed) ModBoardMenuRuntime.NotifyEntriesChanged();
			return removed;
		}

		public static int RemoveByOwner(string theOwnerId)
		{
			if (string.IsNullOrEmpty(theOwnerId)) return 0;
			int removed;
			lock (sLock)
			{
				removed = sEntries.RemoveAll(e => e != null && string.Equals(e.OwnerId, theOwnerId, StringComparison.OrdinalIgnoreCase));
			}
			if (removed > 0) ModBoardMenuRuntime.NotifyEntriesChanged();
			return removed;
		}

		public static ModBoardMenuEntry[] GetEntries()
		{
			lock (sLock) return sEntries.Where(e => e != null).OrderBy(e => e.Order).ThenBy(e => e.Sequence).ToArray();
		}

		public static ModBoardMenuEntry GetEntry(string theId)
		{
			if (string.IsNullOrWhiteSpace(theId)) return null;
			string id = theId.Trim();
			lock (sLock) return sEntries.FirstOrDefault(e => e != null && string.Equals(e.Id, id, StringComparison.OrdinalIgnoreCase));
		}

		internal static ModBoardMenuEntry[] SnapshotEntriesForRuntime()
		{
			lock (sLock) return sEntries.Where(e => e != null).OrderBy(e => e.Order).ThenBy(e => e.Sequence).ToArray();
		}

		/// <summary>当前是否已打开功能菜单（含二级配置面板打开时仍为 true）。</summary>
		public static bool IsOpen { get { return ModBoardMenuRuntime.IsOpen; } }
		/// <summary>入口按钮当前是否可显示/命中（受关卡场景、原版界面、模态 MOD 面板与条目可见性约束）。</summary>
		public static bool IsTriggerVisible { get { return ModBoardMenuRuntime.IsTriggerShown; } }
		/// <summary>打开菜单。theBoard 为空时使用当前棋盘并按场景门控；显式传棋盘用于测试/特殊调用。</summary>
		[MethodImpl(MethodImplOptions.NoInlining)]
		public static bool Open(object theBoard = null) { return ModBoardMenuRuntime.OpenMenu(theBoard); }
		public static void Close() { ModBoardMenuRuntime.CloseMenu(); }
		public static void CloseSecondaryPanel() { ModBoardMenuRuntime.CloseSecondary(); }
		public static ModUIRect GetTriggerRect(object theBoard = null) { return ModBoardMenuRuntime.ComputeAnchorRect(theBoard); }
		public static ModUIRect GetListRect() { return ModBoardMenuRuntime.GetListRect(); }
		public static ModUIRect GetSecondaryRect() { return ModBoardMenuRuntime.GetSecondaryRect(); }
	}
}
