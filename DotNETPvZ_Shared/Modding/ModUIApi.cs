// Owner-scoped, event-driven overlay widgets and modal dialogs.
// This is deliberately a small UI facade (not a skin/window engine): all
// coordinates are game logical pixels, and all callbacks run on the main thread.
using System;
using System.Collections.Generic;
using System.Reflection;
using Sexy;
using Sexy.TodLib;

namespace Lawn.Modding
{
	public sealed partial class ModButtonSpec
	{
		public int X, Y, Width, Height;
		public string Text;
		public SexyColor? NormalColor, PressedColor;
		public Action OnClick;
		public bool WantsFocus = true;
		/// <summary>可选字体 Id（ModFontRegistry 注册的 owner:local）；空则使用原版默认字体。</summary>
		public string FontId;
	}

	public sealed class ModTextInputSpec
	{
		public int X, Y, Width, Height;
		public string Placeholder, InitialText;
		public Func<string, bool> OnSubmit;
		public bool FocusOnOpen;
		public string FontId;
		public bool Multiline, Password, ReadOnly;
		public int MaxLength;
		public Action<string> OnChanged;
		public SexyColor? BackgroundColor, PlaceholderColor, TextColor, BorderColor, FocusBorderColor;
	}

	/// <summary>A read-only scrollable data page. Selecting a row invokes OnSelect.</summary>
	public sealed class ModListSpec
	{
		public int X, Y, Width, Height;
		public string Title;
		public string[] Items;
		public int RowHeight = 32;
		public int SelectedIndex = -1;
		public Action<int> OnSelect;
		public string FontId;
	}

	public sealed class ModDialogContext
	{
		public int DialogId, X, Y, Width, Height, ScrollOffset;
		public object Graphics;
	}

	public sealed class ModDialogSpec
	{
		public string Title;
		public string[] ButtonLabels;
		public Action<int> OnButton;
		public Action<ModDialogContext> OnDraw;
		public int Width = 480, Height = 320;
		public bool Centered = true;
		public int X, Y;
		public bool CustomChrome, HideDefaultButtons, Scrollable;
		public int ScrollOffset, ContentHeight;
		public SexyColor? BackgroundColor, TitleColor, BorderColor, TextColor, BackdropColor;
		public string IconArtId;
		public Action<ModDialogContext> OnClose;
		/// <summary>CustomChrome 指针回调；e.Consume() 可阻止默认按钮命中。需要大量自绘交互时建议直接使用 ModPanel。</summary>
		public Action<ModDialogContext, ModUIPointerEvent> OnPointerDown, OnPointerMove, OnPointerUp;
	}

	/// <summary>Overlay button/text-input/list facade. The most recently added visible widget is on top.</summary>
	public static partial class ModUIApi
	{
		/// <summary>仅供无头自检覆写场景判定；正常游戏请保持 null。</summary>
		public static bool? TestLevelSceneOverride;

		/// <summary>
		/// 当前是否处于「关卡场景」：存在棋盘且不是禅境花园/智慧树/试玩/开场/水族馆等非关卡模式。
		/// 全局 MOD 绘制（自定义控件、世界绘制回调、UIDraw 订阅）默认仅在关卡场景生效，
		/// 需要跨场景绘制时可显式把对应选项 DrawInNonLevelScenes 设为 true。
		/// </summary>
		public static bool IsLevelScene()
		{
			if (TestLevelSceneOverride.HasValue) return TestLevelSceneOverride.Value;
			try
			{
				LawnApp app = GlobalStaticVars.gSexyAppBase as LawnApp;
				if (app == null || app.mBoard == null) return false;
				if (app.mGameScene == GameScenes.SCENE_MENU) return false;
				GameMode mode = app.mGameMode;
				return mode != GameMode.GAMEMODE_CHALLENGE_ZEN_GARDEN
					&& mode != GameMode.GAMEMODE_TREE_OF_WISDOM
					&& mode != GameMode.GAMEMODE_UPSELL
					&& mode != GameMode.GAMEMODE_INTRO
					&& mode != GameMode.GAMEMODE_CHALLENGE_ZOMBIQUARIUM;
			}
			catch { return false; }
		}

		private sealed class Entry
		{
			public int Handle; public string Owner; public bool Visible = true;
			public ModButtonSpec Button; public ModTextInputSpec Input; public ModListSpec List;
			public string Text; public int ScrollOffset;
			public int Cursor, SelectionAnchor = -1, ViewLine;
		}
		private static readonly object sLock = new object();
		private static readonly List<Entry> sWidgets = new List<Entry>();
		private static int sNextHandle, sFocus, sPressed, sDragList;
		private static bool sCapture;
		private static int sLastDragY;

		private static string CurrentOwner()
		{
			ModOwner o = ModContext.ResolveOwner(Assembly.GetCallingAssembly());
			return o != null ? o.Id : ModContext.CurrentOwnerId;
		}

		private static string RequireOwner()
		{
			string owner = CurrentOwner();
			if (string.IsNullOrEmpty(owner)) throw new InvalidOperationException("A MOD owner context is required.");
			return owner;
		}

		/// <summary>新框架控件取得焦点/原生控件取得焦点时，清除旧 ModUIApi 的焦点、指针捕获并停止旧输入框 IME。</summary>
		internal static void ClearLegacyFocusForFrameworkSwitch()
		{
			bool hadFocus;
			lock (sLock)
			{
				hadFocus = sFocus > 0;
				sFocus = 0; sPressed = 0; sDragList = 0; sCapture = false;
			}
			if (hadFocus) { try { ModTextInputApi.Stop(); } catch { } }
			ClearNativeWidgetFocus();
		}

		/// <summary>MOD 文本/控件获得输入时释放原生 WidgetManager 焦点，避免同一按键/IME 同时进入原生 EditWidget。</summary>
		internal static void ClearNativeWidgetFocus()
		{
			try
			{
				Sexy.SexyAppBase app = Sexy.GlobalStaticVars.gSexyAppBase;
				if (app != null && app.mWidgetManager != null) app.mWidgetManager.SetFocus(null);
			}
			catch { }
		}

		public static int AddButton(ModButtonSpec theSpec)
		{
			if (theSpec == null) throw new ArgumentNullException("theSpec");
			if (theSpec.Width <= 0 || theSpec.Height <= 0) throw new ArgumentException("Button width and height must be positive.", "theSpec");
			string owner = RequireOwner();
			int h;
			lock (sLock)
			{
				h = ++sNextHandle;
				sWidgets.Add(new Entry { Handle = h, Owner = owner, Button = theSpec });
			}
			return h;
		}

		public static int AddTextInput(ModTextInputSpec theSpec)
		{
			if (theSpec == null) throw new ArgumentNullException("theSpec");
			if (theSpec.Width <= 0 || theSpec.Height <= 0) throw new ArgumentException("Input width and height must be positive.", "theSpec");
			string owner = RequireOwner();
			int h;
			lock (sLock)
			{
				h = ++sNextHandle;
				string initial = theSpec.InitialText ?? string.Empty;
				sWidgets.Add(new Entry { Handle = h, Owner = owner, Input = theSpec, Text = initial, Cursor = initial.Length, SelectionAnchor = -1, ViewLine = 0 });
				if (theSpec.FocusOnOpen) { sFocus = h; }
			}
			if (theSpec.FocusOnOpen)
			{
				ModUIFramework.ClearFocus();
				ClearNativeWidgetFocus();
			}
			if (theSpec.FocusOnOpen && !theSpec.ReadOnly) ModTextInputApi.Start();
			return h;
		}

		public static int AddList(ModListSpec theSpec)
		{
			if (theSpec == null) throw new ArgumentNullException("theSpec");
			if (theSpec.Width <= 0 || theSpec.Height <= 0 || theSpec.RowHeight <= 0) throw new ArgumentException("List dimensions must be positive.", "theSpec");
			string owner = RequireOwner();
			int h;
			lock (sLock)
			{
				h = ++sNextHandle;
				sWidgets.Add(new Entry { Handle = h, Owner = owner, List = theSpec });
			}
			return h;
		}

		public static bool RemoveWidget(int handle)
		{
			bool removed = false, stopIme = false;
			lock (sLock)
			{
				for (int i = sWidgets.Count - 1; i >= 0; i--)
				{
					if (sWidgets[i].Handle != handle) continue;
					sWidgets.RemoveAt(i); removed = true; break;
				}
				if (sFocus == handle) { sFocus = 0; stopIme = true; }
				if (sPressed == handle) sPressed = 0;
				if (sDragList == handle) sDragList = 0;
			}
			if (stopIme) ModTextInputApi.Stop();
			return removed;
		}

		/// <summary>原地更新列表项与选中项并重置滚动位置；不重建 widget，不会打断当前触摸/鼠标滑动。</summary>
		public static bool SetListItems(int handle, string[] items, int selectedIndex = -1)
		{
			lock (sLock)
			{
				for (int i = 0; i < sWidgets.Count; i++)
				{
					Entry e = sWidgets[i];
					if (e.Handle != handle || e.List == null) continue;
					e.List.Items = items ?? new string[0];
					e.List.SelectedIndex = selectedIndex;
					e.ScrollOffset = 0;
					return true;
				}
			}
			return false;
		}

		public static bool SetWidgetVisible(int handle, bool visible)
		{
			lock (sLock)
			{
				for (int i = 0; i < sWidgets.Count; i++)
				{
					if (sWidgets[i].Handle != handle) continue;
					sWidgets[i].Visible = visible;
					if (!visible) { if (sPressed == handle) sPressed = 0; if (sFocus == handle) sFocus = 0; if (sDragList == handle) sDragList = 0; }
					return true;
				}
			}
			return false;
		}

		public static void ClearWidgetsByOwner(string ownerId)
		{
			if (string.IsNullOrEmpty(ownerId)) return;
			ModUIFramework.ClearByOwner(ownerId);
			bool stopIme = false;
			lock (sLock)
			{
				for (int i = sWidgets.Count - 1; i >= 0; i--)
				{
					if (sWidgets[i].Owner != ownerId) continue;
					int h = sWidgets[i].Handle;
					sWidgets.RemoveAt(i);
					if (sFocus == h) { sFocus = 0; stopIme = true; }
					if (sPressed == h) sPressed = 0;
					if (sDragList == h) sDragList = 0;
				}
			}
			if (stopIme) ModTextInputApi.Stop();
		}

		private static bool Inside(int x, int y, int w, int h, float px, float py)
		{
			return px >= x && py >= y && px < x + w && py < y + h;
		}

		/// <summary>Called before vanilla widgets receive a touch press. Returns true when consumed.</summary>
		internal static bool HandleTouchBegan(float x, float y)
		{
			// 旧式模态打开期间先由它独占输入，新框架的常驻控件不能绕过确认框。
			if (ModDialogApi.HasOpenDialog && ModDialogApi.HandleTouchBegan(x, y)) { sCapture = true; return true; }
			if (ModUIFramework.HandlePointerDown(x, y, ModUIPointerButton.Left, true))
			{
				// 新框架控件取得焦点时释放旧输入框焦点，避免双焦点同时接收按键/IME。
				bool hadLegacy; lock (sLock) { hadLegacy = sFocus > 0; sFocus = 0; } if (hadLegacy) { try { ModTextInputApi.Stop(); } catch { } }
				ClearNativeWidgetFocus();
				return true;
			}
			if (ModDialogApi.HandleTouchBegan(x, y)) { sCapture = true; return true; }
			Entry hit = null;
			lock (sLock)
			{
				for (int i = sWidgets.Count - 1; i >= 0; i--)
				{
					Entry e = sWidgets[i];
					if (!e.Visible) continue;
					if (e.Button != null && Inside(e.Button.X, e.Button.Y, e.Button.Width, e.Button.Height, x, y)) { hit = e; break; }
					if (e.Input != null && Inside(e.Input.X, e.Input.Y, e.Input.Width, e.Input.Height, x, y)) { hit = e; break; }
					if (e.List != null && Inside(e.List.X, e.List.Y, e.List.Width, e.List.Height, x, y)) { hit = e; break; }
				}
			}
			if (hit == null)
			{
				bool hadFocus;
				lock (sLock) { hadFocus = sFocus > 0; sFocus = 0; sPressed = 0; sDragList = 0; sCapture = false; }
				if (hadFocus) { try { ModTextInputApi.Stop(); } catch { } }
				return false;
			}
			sCapture = true;
			ModUIFramework.ClearFocus();
			ClearNativeWidgetFocus();
			if (hit.Button != null)
			{
				sPressed = hit.Handle;
				if (hit.Button.WantsFocus) sFocus = hit.Handle;
				Action callback = hit.Button.OnClick;
				if (callback != null)
				{
					try
					{
						using (ModContext.Activate(new ModOwner(hit.Owner, hit.Owner, null))) callback();
					}
					catch (Exception ex) { ModDiagnostics.Log("UI", "button callback failed: " + ex.Message); }
				}
				return true;
			}
			if (hit.Input != null)
			{
				sFocus = hit.Handle; sPressed = hit.Handle;
				hit.Cursor = InputIndexAt(hit, (int)x, (int)y); hit.SelectionAnchor = hit.Cursor; EnsureCursorVisible(hit);
				ModTextInputApi.Start();
				return true;
			}
			sDragList = hit.Handle; sPressed = hit.Handle; sLastDragY = (int)y;
			ModListSpec list = hit.List;
			int top = list.Y + (string.IsNullOrEmpty(list.Title) ? 8 : 32);
			int row = ((int)y - top + hit.ScrollOffset) / list.RowHeight;
			if (row >= 0 && list.Items != null && row < list.Items.Length)
			{
				list.SelectedIndex = row;
				Action<int> select = list.OnSelect;
				if (select != null)
				{
					try
					{
						using (ModContext.Activate(new ModOwner(hit.Owner, hit.Owner, null))) select(row);
					}
					catch (Exception ex) { ModDiagnostics.Log("UI", "list callback failed: " + ex.Message); }
				}
			}
			return true;
		}

		internal static bool HandleTouchMoved(float x, float y)
		{
			if (ModUIFramework.HandlePointerMove(x, y)) return true;
			if (ModDialogApi.HandleTouchMoved(x, y)) return true;
			if (sPressed > 0 && sCapture)
			{
				Entry ie = Find(sPressed);
				if (ie != null && ie.Input != null) { ie.Cursor = InputIndexAt(ie, (int)x, (int)y); if (ie.SelectionAnchor < 0) ie.SelectionAnchor = ie.Cursor; EnsureCursorVisible(ie); return true; }
			}
			if (sDragList == 0) return sCapture;
			int delta = (int)y - sLastDragY; sLastDragY = (int)y;
			lock (sLock)
			{
				for (int i = 0; i < sWidgets.Count; i++)
				{
					Entry e = sWidgets[i];
					if (e.Handle != sDragList || e.List == null) continue;
					int rows = e.List.Items != null ? e.List.Items.Length : 0;
					int top = e.List.Y + (string.IsNullOrEmpty(e.List.Title) ? 8 : 32);
					int max = Math.Max(0, rows * e.List.RowHeight - Math.Max(0, e.List.Height - (top - e.List.Y) - 8));
					e.ScrollOffset = Math.Max(0, Math.Min(max, e.ScrollOffset - delta));
					break;
				}
			}
			return true;
		}

		internal static bool HandleTouchEnded(float x, float y)
		{
			if (ModUIFramework.HandlePointerUp(x, y, ModUIPointerButton.Left)) return true;
			if (ModDialogApi.HandleTouchEnded(x, y)) { sCapture = false; return true; }
			bool captured = sCapture; sCapture = false; sPressed = 0; sDragList = 0;
			return captured;
		}

		/// <summary>Keyboard chain hook. Focused text fields consume editing keys only.</summary>
		internal static bool HandleKey(int keyCode)
		{
			if (ModDialogApi.HasOpenDialog) return ModDialogApi.HandleKey(keyCode);
			if (ModUIFramework.HandleKey(keyCode)) { if (ModUIFramework.RetainedFocusedHandle > 0) lock (sLock) sFocus = 0; return true; }
			if (ModDialogApi.HandleKey(keyCode)) return true;
			Entry focused = null;
			lock (sLock) { focused = Find(sFocus); }
			if (focused == null) return false;
			if (focused.Input != null)
			{
				return HandleInputKey(focused, keyCode, false, false);
			}
			if (focused.Button != null && keyCode == 13)
			{
				Action callback = focused.Button.OnClick;
				if (callback != null)
				{
					try
					{
						using (ModContext.Activate(new ModOwner(focused.Owner, focused.Owner, null))) callback();
					}
					catch (Exception ex) { ModDiagnostics.Log("UI", "button callback failed: " + ex.Message); }
				}
				return true;
			}
			return false;
		}

		private static bool CanAppendInput(Entry theEntry, int theCount)
		{
			int max = theEntry.Input != null ? theEntry.Input.MaxLength : 0;
			return max <= 0 || theEntry.Text.Length + theCount <= max;
		}

		private static void NotifyInputChanged(Entry theEntry)
		{
			Action<string> changed = theEntry.Input != null ? theEntry.Input.OnChanged : null;
			if (changed != null)
			{
				try
				{
					using (ModContext.Activate(new ModOwner(theEntry.Owner, theEntry.Owner, null))) changed(theEntry.Text);
				}
				catch (Exception ex) { ModDiagnostics.Log("UI", "input OnChanged failed: " + ex.Message); }
			}
		}

		private static bool HandleInputKey(Entry e, int keyCode, bool ctrl, bool shift)
		{
			ModTextInputSpec p = e.Input; if (p == null) return false; e.Cursor = Math.Max(0, Math.Min(e.Text.Length, e.Cursor)); if (e.SelectionAnchor > e.Text.Length) e.SelectionAnchor = e.Text.Length;
			bool ctrlLetter = ctrl || keyCode == 1 || keyCode == 3 || keyCode == 22 || keyCode == 24; int lower = (keyCode >= 'A' && keyCode <= 'Z') ? keyCode + 32 : keyCode;
			if (ctrlLetter && (lower == 'a' || keyCode == 1)) { e.SelectionAnchor = 0; e.Cursor = e.Text.Length; return true; }
			if (ctrlLetter && (lower == 'c' || keyCode == 3)) { string sel = SelectedText(e); if (sel.Length > 0) ModClipboard.SetText(sel); return true; }
			if (ctrlLetter && (lower == 'x' || keyCode == 24)) { string sel = SelectedText(e); if (sel.Length > 0) { ModClipboard.SetText(sel); if (!p.ReadOnly) { DeleteSelection(e); NotifyInputChanged(e); EnsureCursorVisible(e); } } return true; }
			if (ctrlLetter && (lower == 'v' || keyCode == 22)) { if (!p.ReadOnly) { string clip = ModClipboard.GetText(); if (!string.IsNullOrEmpty(clip)) { InsertTextAtCursor(e, clip.Replace("\r\n", "\n").Replace('\r', '\n')); EnsureCursorVisible(e); } } return true; }
			if (keyCode == 27) { lock (sLock) { if (sFocus == e.Handle) sFocus = 0; } ModTextInputApi.Stop(); return true; }
			if (keyCode == 8)
			{
				if (!p.ReadOnly) { if (HasSelection(e)) DeleteSelection(e); else if (e.Cursor > 0) { e.Text = e.Text.Remove(e.Cursor - 1, 1); e.Cursor--; } NotifyInputChanged(e); EnsureCursorVisible(e); } return true;
			}
			if (keyCode == 46)
			{
				if (!p.ReadOnly) { if (HasSelection(e)) DeleteSelection(e); else if (e.Cursor < e.Text.Length) e.Text = e.Text.Remove(e.Cursor, 1); NotifyInputChanged(e); EnsureCursorVisible(e); } return true;
			}
			if (keyCode == 13)
			{
				if (p.Multiline && !ctrl) { if (!p.ReadOnly) { InsertTextAtCursor(e, "\n"); EnsureCursorVisible(e); } return true; }
				Func<string, bool> submit = p.OnSubmit;
				bool accepted = true;
				if (submit != null)
				{
					try
					{
						using (ModContext.Activate(new ModOwner(e.Owner, e.Owner, null))) accepted = submit(e.Text);
					}
					catch (Exception ex) { ModDiagnostics.Log("UI", "input OnSubmit failed: " + ex.Message); accepted = true; }
				}
				if (accepted) { lock (sLock) { if (sFocus == e.Handle) sFocus = 0; } ModTextInputApi.Stop(); }
				return true;
			}
			if (keyCode == 37 || keyCode == 39 || keyCode == 38 || keyCode == 40 || keyCode == 36 || keyCode == 35)
			{
				int old = e.Cursor; int newPos = old;
				if (keyCode == 37) newPos = ctrl ? PrevWord(e.Text, old) : Math.Max(0, old - 1);
				else if (keyCode == 39) newPos = ctrl ? NextWord(e.Text, old) : Math.Min(e.Text.Length, old + 1);
				else if (keyCode == 36) { if (!p.Multiline) newPos = 0; else { int nl = old == 0 ? -1 : e.Text.LastIndexOf('\n', old - 1); newPos = nl + 1; } }
				else if (keyCode == 35) { if (!p.Multiline) newPos = e.Text.Length; else { int nl = e.Text.IndexOf('\n', old); newPos = nl < 0 ? e.Text.Length : nl; } }
				else if (p.Multiline) { newPos = MoveVertical(e.Text, old, keyCode == 38 ? -1 : 1); }
				if (shift) { if (e.SelectionAnchor < 0) e.SelectionAnchor = old; e.Cursor = newPos; } else { e.Cursor = newPos; e.SelectionAnchor = -1; }
				EnsureCursorVisible(e); return true;
			}
			if (keyCode >= 32 && keyCode <= 126) { if (!p.ReadOnly) { InsertTextAtCursor(e, ((char)keyCode).ToString()); EnsureCursorVisible(e); } return true; }
			return false;
		}
		private static bool HasSelection(Entry e) { return e.SelectionAnchor >= 0 && e.SelectionAnchor != e.Cursor; }
		private static string SelectedText(Entry e) { if (!HasSelection(e)) return string.Empty; int a = Math.Min(e.Cursor, e.SelectionAnchor), b = Math.Max(e.Cursor, e.SelectionAnchor); return e.Text.Substring(a, b - a); }
		private static void DeleteSelection(Entry e) { if (!HasSelection(e)) return; int a = Math.Min(e.Cursor, e.SelectionAnchor), b = Math.Max(e.Cursor, e.SelectionAnchor); e.Text = e.Text.Remove(a, b - a); e.Cursor = a; e.SelectionAnchor = -1; }
		private static void InsertTextAtCursor(Entry e, string add)
		{
			if (e.Input == null || add == null || add.Length == 0) return; if (HasSelection(e)) DeleteSelection(e); if (!e.Input.Multiline) add = add.Replace("\n", string.Empty); if (add.Length == 0) return;
			int max = e.Input.MaxLength; int room = max > 0 ? Math.Max(0, max - e.Text.Length) : add.Length; if (room <= 0) return; if (add.Length > room) add = add.Substring(0, room);
			e.Cursor = Math.Max(0, Math.Min(e.Text.Length, e.Cursor)); e.Text = e.Text.Insert(e.Cursor, add); e.Cursor += add.Length; e.SelectionAnchor = -1; NotifyInputChanged(e);
		}
		private static int PrevWord(string s, int pos) { while (pos > 0 && char.IsWhiteSpace(s[pos - 1])) pos--; while (pos > 0 && !char.IsWhiteSpace(s[pos - 1])) pos--; return pos; }
		private static int NextWord(string s, int pos) { while (pos < s.Length && char.IsWhiteSpace(s[pos])) pos++; while (pos < s.Length && !char.IsWhiteSpace(s[pos])) pos++; return pos; }
		private static int MoveVertical(string s, int pos, int delta)
		{
			string[] lines = s.Split('\n'); int line = 0, col = 0; for (int i = 0; i < pos && i < s.Length; i++) { if (s[i] == '\n') { line++; col = 0; } else col++; }
			int target = Math.Max(0, Math.Min(lines.Length - 1, line + delta)); if (target == line) return pos; int start = 0; for (int i = 0; i < target; i++) start += lines[i].Length + 1; col = Math.Min(col, lines[target].Length); return start + col;
		}
		private static void EnsureCursorVisible(Entry e)
		{
			if (e.Input == null || !e.Input.Multiline) { e.ViewLine = 0; return; } string[] lines = (e.Text ?? string.Empty).Split('\n'); int cursor = Math.Max(0, Math.Min(e.Text.Length, e.Cursor)), line = 0; for (int i = 0; i < cursor; i++) if (e.Text[i] == '\n') line++;
			int lineH = Math.Max(14, ModDrawApi.MeasureTextHeight(e.Input.FontId) + 2), maxLines = Math.Max(1, e.Input.Height / lineH); if (line < e.ViewLine) e.ViewLine = line; if (line >= e.ViewLine + maxLines) e.ViewLine = line - maxLines + 1; e.ViewLine = Math.Max(0, Math.Min(Math.Max(0, lines.Length - maxLines), e.ViewLine));
		}
		private static int InputIndexAt(Entry e, int px, int py)
		{
			ModTextInputSpec p = e.Input; string text = e.Text ?? string.Empty; if (px <= p.X + 4) return p.Multiline ? LineStartForPixel(e, py) : 0;
			string[] lines = p.Multiline ? text.Split('\n') : new[] { text }; int line = 0, baseOffset = 0; int lineH = Math.Max(14, ModDrawApi.MeasureTextHeight(p.FontId) + 2);
			if (p.Multiline) { line = Math.Max(0, Math.Min(lines.Length - 1, (py - p.Y - 3) / lineH)); for (int i = 0; i < line; i++) baseOffset += lines[i].Length + 1; }
			string ln = lines[line]; int col = ln.Length; for (int i = 1; i <= ln.Length; i++) if (p.X + 8 + ModDrawApi.MeasureTextWidth(ln.Substring(0, i), p.FontId) >= px) { col = i; int prevW = ModDrawApi.MeasureTextWidth(ln.Substring(0, i - 1), p.FontId); if (Math.Abs(px - (p.X + 8 + prevW)) < Math.Abs(px - (p.X + 8 + ModDrawApi.MeasureTextWidth(ln.Substring(0, i), p.FontId)))) col = i - 1; break; }
			return baseOffset + col;
		}
		private static int LineStartForPixel(Entry e, int py)
		{
			if (e.Input == null || !e.Input.Multiline) return 0; string[] lines = (e.Text ?? string.Empty).Split('\n'); int lineH = Math.Max(14, ModDrawApi.MeasureTextHeight(e.Input.FontId) + 2), line = Math.Max(0, Math.Min(lines.Length - 1, (py - e.Input.Y - 3) / lineH)), start = 0; for (int i = 0; i < line; i++) start += lines[i].Length + 1; return start;
		}
		/// <summary>宿主可传修饰键：Shift+方向/Home/End 选区，Ctrl+A/C/X/V，Ctrl+左右按词移动；普通 HandleKey 支持控制码。</summary>
		public static bool HandleKeyWithModifiers(int keyCode, bool ctrl, bool shift)
		{
			Entry focused = null; lock (sLock) { focused = sFocus > 0 ? Find(sFocus) : null; }
			if (focused != null && focused.Input != null) return HandleInputKey(focused, keyCode, ctrl, shift);
			if (ctrl || shift) return false; return HandleKey(keyCode);
		}
		/// <summary>供 IME/原生输入桥提交文本（仍遵守 MaxLength / ReadOnly），返回是否接受。</summary>
		public static bool InsertInputText(string text)
		{
			if (string.IsNullOrEmpty(text)) return false;
			Entry focused = null; lock (sLock) { focused = sFocus > 0 ? Find(sFocus) : null; }
			if (focused == null || focused.Input == null) return ModUIFramework.HandleTextInput(text);
			if (focused.Input.ReadOnly) return true;
			string add = text.Replace("\r\n", "\n").Replace('\r', '\n'); InsertTextAtCursor(focused, add); EnsureCursorVisible(focused); return true;
		}

		private static Entry Find(int handle)
		{
			for (int i = 0; i < sWidgets.Count; i++) if (sWidgets[i].Handle == handle) return sWidgets[i];
			return null;
		}

		private static void Label(string text, int x, int y, int w, int h, string fontId = null)
		{
			ModDrawApi.DrawText(text ?? string.Empty, x + w / 2, y + Math.Max(0, (h - ModDrawApi.MeasureTextHeight(fontId)) / 2),
				new SexyColor(255, 255, 255), DrawStringJustification.DS_ALIGN_CENTER, 1f, fontId);
		}

		/// <summary>Draws all visible widgets. Invoked by the engine draw bridge after normal MOD UIDraw callbacks.</summary>
		internal static void DrawAll(object graphics)
		{
			ModUIFramework.Tick();
			Entry[] copy;
			int focus, pressed;
			lock (sLock) { copy = sWidgets.ToArray(); focus = sFocus; pressed = sPressed; }
			for (int i = 0; i < copy.Length; i++)
			{
				Entry e = copy[i];
				if (!e.Visible) continue;
				try
				{
					if (e.Button != null)
					{
						ModButtonSpec b = e.Button;
						SexyColor n = b.NormalColor ?? new SexyColor(92, 86, 68);
						SexyColor c = e.Handle == pressed ? (b.PressedColor ?? new SexyColor(142, 122, 72)) : n;
						ModDrawApi.FillRect(b.X, b.Y, b.Width, b.Height, c);
						ModDrawApi.DrawRect(b.X, b.Y, b.Width, b.Height, new SexyColor(220, 204, 152));
						Label(b.Text, b.X, b.Y, b.Width, b.Height, b.FontId);
					}
					else if (e.Input != null)
					{
						ModTextInputSpec p = e.Input;
						ModDrawApi.FillRect(p.X, p.Y, p.Width, p.Height, p.BackgroundColor ?? new SexyColor(22, 32, 40, 235));
						ModDrawApi.DrawRect(p.X, p.Y, p.Width, p.Height, e.Handle == focus ? (p.FocusBorderColor ?? new SexyColor(255, 218, 92)) : (p.BorderColor ?? new SexyColor(140, 156, 160)));
						string visible = p.Password && !string.IsNullOrEmpty(e.Text) ? new string('*', e.Text.Length) : e.Text; bool focusedNow = e.Handle == focus; bool sel = HasSelection(e); int selA = sel ? Math.Min(e.Cursor, e.SelectionAnchor) : 0, selB = sel ? Math.Max(e.Cursor, e.SelectionAnchor) : 0; SexyColor tc = string.IsNullOrEmpty(visible) ? (p.PlaceholderColor ?? new SexyColor(150, 160, 165)) : (p.TextColor ?? new SexyColor(245, 245, 245));
						if (string.IsNullOrEmpty(visible)) ModDrawApi.DrawText(p.Placeholder ?? string.Empty, p.X + 8, p.Y + Math.Max(2, (p.Height - ModDrawApi.MeasureTextHeight(p.FontId)) / 2), tc, DrawStringJustification.DS_ALIGN_LEFT, 1f, p.FontId);
						else if (p.Multiline)
						{
							int lineH = Math.Max(14, ModDrawApi.MeasureTextHeight(p.FontId) + 2), maxLines = Math.Max(1, p.Height / lineH); string[] lines = visible.Split('\n'); int first = Math.Max(0, Math.Min(Math.Max(0, lines.Length - maxLines), e.ViewLine)); int offset = 0;
							for (int li = 0; li < lines.Length; li++)
							{
								int lineStart = offset, lineLen = lines[li].Length; offset += lineLen + 1; if (li < first || li >= first + maxLines) continue; int ly = p.Y + 3 + (li - first) * lineH; int cursorCol = Math.Max(0, Math.Min(lineLen, e.Cursor - lineStart));
								if (focusedNow && sel && selB > lineStart && selA < lineStart + lineLen) { int a = Math.Max(0, selA - lineStart), b = Math.Min(lineLen, selB - lineStart); int sx = p.X + 8 + ModDrawApi.MeasureTextWidth(lines[li].Substring(0, a), p.FontId), sw = Math.Max(1, ModDrawApi.MeasureTextWidth(lines[li].Substring(a, b - a), p.FontId)); ModDrawApi.FillRect(sx, ly, sw, lineH - 1, p.FocusBorderColor ?? new SexyColor(255, 218, 92, 110)); }
								ModDrawApi.DrawText(lines[li], p.X + 8, ly, tc, DrawStringJustification.DS_ALIGN_LEFT, 1f, p.FontId);
								if (focusedNow && !sel && e.Cursor >= lineStart && e.Cursor <= lineStart + lineLen) { int cx = p.X + 8 + ModDrawApi.MeasureTextWidth(lines[li].Substring(0, cursorCol), p.FontId); ModDrawApi.FillRect(cx, ly + 1, 1, Math.Max(8, lineH - 3), tc); }
							}
						}
						else
						{
							int textX = p.X + 8, ty = p.Y + Math.Max(2, (p.Height - ModDrawApi.MeasureTextHeight(p.FontId)) / 2); if (focusedNow && sel) { int sx = textX + ModDrawApi.MeasureTextWidth(visible.Substring(0, selA), p.FontId), sw = Math.Max(1, ModDrawApi.MeasureTextWidth(visible.Substring(selA, selB - selA), p.FontId)); ModDrawApi.FillRect(sx, p.Y + 4, sw, Math.Max(1, p.Height - 8), p.FocusBorderColor ?? new SexyColor(255, 218, 92, 110)); }
							ModDrawApi.DrawText(visible, textX, ty, tc, DrawStringJustification.DS_ALIGN_LEFT, 1f, p.FontId); if (focusedNow && !sel) { int cx = textX + ModDrawApi.MeasureTextWidth(visible.Substring(0, Math.Max(0, Math.Min(visible.Length, e.Cursor))), p.FontId); ModDrawApi.FillRect(cx, p.Y + 5, 1, Math.Max(8, p.Height - 10), tc); }
						}
					}
					else if (e.List != null)
					{
						ModListSpec l = e.List;
						ModDrawApi.FillRect(l.X, l.Y, l.Width, l.Height, new SexyColor(24, 30, 38, 242));
						ModDrawApi.DrawRect(l.X, l.Y, l.Width, l.Height, new SexyColor(130, 146, 156));
						int top = l.Y + 8;
						if (!string.IsNullOrEmpty(l.Title)) { ModDrawApi.DrawText(l.Title, l.X + 10, top, new SexyColor(255, 224, 120), DrawStringJustification.DS_ALIGN_LEFT, 1f, l.FontId); top += l.RowHeight; }
						ModDrawApi.SetClipRect(l.X + 1, top, l.Width - 2, Math.Max(0, l.Y + l.Height - top - 2));
						int rows = l.Items != null ? l.Items.Length : 0;
						for (int r = 0; r < rows; r++)
						{
							int ry = top + r * l.RowHeight - e.ScrollOffset;
							if (ry + l.RowHeight <= top || ry >= l.Y + l.Height) continue;
							if (r == l.SelectedIndex) ModDrawApi.FillRect(l.X + 3, ry + 1, l.Width - 6, l.RowHeight - 2, new SexyColor(98, 86, 50, 235));
							ModDrawApi.DrawText(l.Items[r] ?? string.Empty, l.X + 10, ry + Math.Max(1, (l.RowHeight - ModDrawApi.MeasureTextHeight(l.FontId)) / 2), new SexyColor(238, 240, 242), DrawStringJustification.DS_ALIGN_LEFT, 1f, l.FontId);
						}
						ModDrawApi.ClearClipRect();
					}
				}
				catch (Exception ex) { ModDiagnostics.Log("UI", "widget draw failed: " + ex.Message); }
			}
			ModUIFramework.DrawAll(graphics);
			// 旧式模态对话框最后绘制，保证遮罩/确认框位于新框架全部面板与 HUD 之上。
			ModDialogApi.DrawAll(graphics);
		}

		internal static int FocusedHandle { get { return sFocus; } }
		internal static int WidgetCount { get { lock (sLock) { return sWidgets.Count; } } }
		internal static string WidgetText(int handle) { lock (sLock) { Entry e = Find(handle); return e != null ? e.Text : null; } }
		public static int GetInputCursor(int handle) { lock (sLock) { Entry e = Find(handle); return e != null && e.Input != null ? e.Cursor : -1; } }
		public static int GetInputSelectionLength(int handle) { lock (sLock) { Entry e = Find(handle); return e != null && e.Input != null ? (HasSelection(e) ? Math.Abs(e.Cursor - e.SelectionAnchor) : 0) : 0; } }
		public static int GetInputViewLine(int handle) { lock (sLock) { Entry e = Find(handle); return e != null && e.Input != null ? e.ViewLine : 0; } }
		/// <summary>当前逻辑坐标下的鼠标位置（由引擎指针事件实时维护），供 MOD 自绘瞄准/拖动交互使用。</summary>
		public static bool TryGetPointerPosition(out int x, out int y) { ModUIFramework.GetPointerPosition(out x, out y); return x > 0 || y > 0; }
		internal static void ResetInputStateForTest() { sCapture = false; sPressed = 0; sDragList = 0; sLastDragY = 0; ModUIFramework.ResetForTest(); }
	}

	/// <summary>Owner-scoped modal dialog facade drawn above overlay widgets.</summary>
	public static class ModDialogApi
	{
		private sealed class Dialog
		{
			public int Handle, OwnerId; public string Owner; public ModDialogSpec Spec;
		}
		private static readonly object sLock = new object();
		private static readonly List<Dialog> sDialogs = new List<Dialog>();
		internal static bool HasOpenDialog { get { lock (sLock) return sDialogs.Count > 0; } }
		private static int sNextHandle;
		private static bool sCapture;

		private static string RequireOwner()
		{
			ModOwner o = ModContext.ResolveOwner(Assembly.GetCallingAssembly());
			string owner = o != null ? o.Id : ModContext.CurrentOwnerId;
			if (string.IsNullOrEmpty(owner)) throw new InvalidOperationException("A MOD owner context is required.");
			return owner;
		}

		private static void Rect(Dialog d, out int x, out int y, out int w, out int h)
		{
			w = Math.Max(80, d.Spec.Width); h = Math.Max(70, d.Spec.Height);
			x = d.Spec.Centered ? Math.Max(0, (ModDrawApi.ScreenWidth - w) / 2) : d.Spec.X;
			y = d.Spec.Centered ? Math.Max(0, (ModDrawApi.ScreenHeight - h) / 2) : d.Spec.Y;
		}

		private static bool ButtonRect(Dialog d, int index, out int x, out int y, out int w, out int h)
		{
			int dx, dy, dw, dh; Rect(d, out dx, out dy, out dw, out dh);
			string[] labels = d.Spec.ButtonLabels ?? new string[0];
			x = y = w = h = 0;
			if (index < 0 || index >= labels.Length) return false;
			int pad = 16, gap = 8, bh = 36;
			int bw = Math.Max(20, (dw - pad * 2 - gap * Math.Max(0, labels.Length - 1)) / Math.Max(1, labels.Length));
			x = dx + pad + index * (bw + gap); y = dy + dh - pad - bh; w = bw; h = bh;
			return true;
		}

		public static int OpenDialog(ModDialogSpec theSpec)
		{
			if (theSpec == null) throw new ArgumentNullException("theSpec");
			if (theSpec.Width <= 0 || theSpec.Height <= 0) throw new ArgumentException("Dialog width and height must be positive.", "theSpec");
			string owner = RequireOwner();
			int h;
			lock (sLock)
			{
				// One facade dialog is active at a time, replacing any previous owner's dialog.
				sDialogs.Clear();
				h = ++sNextHandle; sNextHandle = Math.Max(sNextHandle, 0);
				sDialogs.Add(new Dialog { Handle = h, Owner = owner, OwnerId = owner.GetHashCode(), Spec = theSpec });
			}
			return h;
		}

		public static void CloseDialog(int handle)
		{
			Dialog closed = null; lock (sLock) { for (int i = sDialogs.Count - 1; i >= 0; i--) if (sDialogs[i].Handle == handle) { closed = sDialogs[i]; sDialogs.RemoveAt(i); break; } }
			if (closed != null && closed.Spec.OnClose != null) { try { int dx, dy, dw, dh; Rect(closed, out dx, out dy, out dw, out dh); closed.Spec.OnClose(new ModDialogContext { DialogId = closed.Handle, X = dx, Y = dy, Width = dw, Height = dh, ScrollOffset = closed.Spec.ScrollOffset }); } catch (Exception ex) { ModDiagnostics.Log("UI", "dialog OnClose failed: " + ex.Message); } }
		}

		internal static bool HandleWheel(int theDelta)
		{
			Dialog d; lock (sLock) { d = sDialogs.Count > 0 ? sDialogs[sDialogs.Count - 1] : null; }
			if (d == null) return false; if (!d.Spec.Scrollable) return true;
			int max = Math.Max(0, d.Spec.ContentHeight - Math.Max(1, d.Spec.Height - 96)); d.Spec.ScrollOffset = Math.Max(0, Math.Min(max, d.Spec.ScrollOffset - Math.Sign(theDelta) * 32)); return true;
		}

		public static void CloseAllByOwner(string ownerId)
		{
			if (string.IsNullOrEmpty(ownerId)) return;
			lock (sLock) { for (int i = sDialogs.Count - 1; i >= 0; i--) if (sDialogs[i].Owner == ownerId) sDialogs.RemoveAt(i); }
		}

		internal static bool HandleTouchBegan(float x, float y)
		{
			Dialog d; lock (sLock) { d = sDialogs.Count > 0 ? sDialogs[sDialogs.Count - 1] : null; }
			if (d == null) return false;
			sCapture = true;
			if (d.Spec.OnPointerDown != null)
			{
				int dx, dy, dw, dh; Rect(d, out dx, out dy, out dw, out dh); ModUIPointerEvent ev = new ModUIPointerEvent { X = (int)x, Y = (int)y, Button = ModUIPointerButton.Left };
				try { using (ModContext.Activate(new ModOwner(d.Owner, d.Owner, null))) d.Spec.OnPointerDown(new ModDialogContext { DialogId = d.Handle, X = dx, Y = dy, Width = dw, Height = dh, ScrollOffset = d.Spec.ScrollOffset }, ev); } catch (Exception ex) { ModDiagnostics.Log("UI", "dialog OnPointerDown failed: " + ex.Message); }
				if (ev.Handled) return true;
			}
			string[] labels = d.Spec.ButtonLabels ?? new string[0];
			for (int i = 0; i < labels.Length; i++)
			{
				int bx, by, bw, bh;
				if (!ButtonRect(d, i, out bx, out by, out bw, out bh) || x < bx || y < by || x >= bx + bw || y >= by + bh) continue;
				Action<int> callback = d.Spec.OnButton;
				if (callback != null) { try { using (ModContext.Activate(new ModOwner(d.Owner, d.Owner, null))) callback(i); } catch (Exception ex) { ModDiagnostics.Log("UI", "dialog callback failed: " + ex.Message); } }
				CloseDialog(d.Handle);
				break;
			}
			return true;
		}

		internal static bool HandleTouchMoved(float x, float y)
		{
			Dialog d; lock (sLock) { d = sDialogs.Count > 0 ? sDialogs[sDialogs.Count - 1] : null; }
			if (sCapture && d != null && d.Spec.OnPointerMove != null) { int dx, dy, dw, dh; Rect(d, out dx, out dy, out dw, out dh); try { using (ModContext.Activate(new ModOwner(d.Owner, d.Owner, null))) d.Spec.OnPointerMove(new ModDialogContext { DialogId = d.Handle, X = dx, Y = dy, Width = dw, Height = dh, ScrollOffset = d.Spec.ScrollOffset }, new ModUIPointerEvent { X = (int)x, Y = (int)y, Button = ModUIPointerButton.Left }); } catch (Exception ex) { ModDiagnostics.Log("UI", "dialog OnPointerMove failed: " + ex.Message); } }
			return sCapture;
		}
		internal static bool HandleTouchEnded(float x, float y)
		{
			Dialog d; lock (sLock) { d = sDialogs.Count > 0 ? sDialogs[sDialogs.Count - 1] : null; }
			if (sCapture && d != null && d.Spec.OnPointerUp != null) { int dx, dy, dw, dh; Rect(d, out dx, out dy, out dw, out dh); try { using (ModContext.Activate(new ModOwner(d.Owner, d.Owner, null))) d.Spec.OnPointerUp(new ModDialogContext { DialogId = d.Handle, X = dx, Y = dy, Width = dw, Height = dh, ScrollOffset = d.Spec.ScrollOffset }, new ModUIPointerEvent { X = (int)x, Y = (int)y, Button = ModUIPointerButton.Left }); } catch (Exception ex) { ModDiagnostics.Log("UI", "dialog OnPointerUp failed: " + ex.Message); } }
			bool c = sCapture && d != null; sCapture = false; return c;
		}

		internal static bool HandleKey(int keyCode)
		{
			Dialog d; lock (sLock) { d = sDialogs.Count > 0 ? sDialogs[sDialogs.Count - 1] : null; }
			if (d == null) return false;
			if (keyCode == 27) { CloseDialog(d.Handle); return true; }
			return true; // While a modal dialog is open, gameplay receives no keys.
		}

		internal static void DrawAll(object graphics)
		{
			Dialog d; lock (sLock) { d = sDialogs.Count > 0 ? sDialogs[sDialogs.Count - 1] : null; }
			if (d == null) return;
			try
			{
				int x, y, w, h; Rect(d, out x, out y, out w, out h);
				ModDrawApi.FillRect(0, 0, Math.Max(0, ModDrawApi.ScreenWidth), Math.Max(0, ModDrawApi.ScreenHeight), d.Spec.BackdropColor ?? new SexyColor(0, 0, 0, 120));
				if (!d.Spec.CustomChrome)
				{
					ModUIPaint.RoundedRect(new ModUIRect(x, y, w, h), 5, d.Spec.BackgroundColor ?? new SexyColor(30, 38, 48, 248));
					if (d.Spec.BorderColor.HasValue) ModUIPaint.RoundedOutline(new ModUIRect(x, y, w, h), 5, d.Spec.BorderColor.Value, 2);
					else ModUIPaint.ControlFrame(new ModUIRect(x, y, w, h), 5, ModUIFramework.CurrentTheme, false, 2);
					if (!string.IsNullOrEmpty(d.Spec.IconArtId)) ModDrawApi.DrawImageStretched(d.Spec.IconArtId, x + 14, y + 10, 28, 28);
					ModDrawApi.DrawText(d.Spec.Title ?? string.Empty, x + w / 2, y + 16, d.Spec.TitleColor ?? new SexyColor(255, 224, 120), DrawStringJustification.DS_ALIGN_CENTER);
				}
				int by, bh; buttonPos(out by, out bh, d);
				if (d.Spec.OnDraw != null)
				{
					ModDialogContext context = new ModDialogContext { DialogId = d.Handle, X = d.Spec.CustomChrome ? x : x + 16, Y = d.Spec.CustomChrome ? y : y + 50, Width = d.Spec.CustomChrome ? w : w - 32, Height = d.Spec.CustomChrome ? h : Math.Max(0, by - y - 62), Graphics = graphics, ScrollOffset = d.Spec.ScrollOffset };
					try { using (ModContext.Activate(new ModOwner(d.Owner, d.Owner, null))) d.Spec.OnDraw(context); } catch (Exception ex) { ModDiagnostics.Log("UI", "dialog draw callback failed: " + ex.Message); }
				}
				string[] labels = d.Spec.ButtonLabels ?? new string[0];
				for (int i = 0; i < labels.Length && !d.Spec.HideDefaultButtons; i++)
				{
					int bx, by2, bw, bh2;
					if (!ButtonRect(d, i, out bx, out by2, out bw, out bh2)) continue;
					ModUIPaint.RoundedRect(new ModUIRect(bx, by2, bw, bh2), 4, new SexyColor(104, 92, 62));
					ModUIPaint.ControlFrame(new ModUIRect(bx, by2, bw, bh2), 4, ModUIFramework.CurrentTheme, false);
					ModDrawApi.DrawText(labels[i] ?? string.Empty, bx + bw / 2, by2 + Math.Max(0, (bh2 - ModDrawApi.MeasureTextHeight()) / 2), d.Spec.TextColor ?? new SexyColor(255, 255, 255), DrawStringJustification.DS_ALIGN_CENTER);
				}
			}
			catch (Exception ex) { ModDiagnostics.Log("UI", "dialog draw failed: " + ex.Message); }
		}

		private static void buttonPos(out int by, out int bh, Dialog d)
		{
			int x, y, w, h; Rect(d, out x, out y, out w, out h);
			by = y + h - 16 - 36; bh = 36;
		}

		internal static int OpenDialogCount { get { lock (sLock) { return sDialogs.Count; } } }
	}
}
