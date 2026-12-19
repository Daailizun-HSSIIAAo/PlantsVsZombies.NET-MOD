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
	public sealed class ModButtonSpec
	{
		public int X, Y, Width, Height;
		public string Text;
		public SexyColor? NormalColor, PressedColor;
		public Action OnClick;
		public bool WantsFocus;
	}

	public sealed class ModTextInputSpec
	{
		public int X, Y, Width, Height;
		public string Placeholder, InitialText;
		public Func<string, bool> OnSubmit;
		public bool FocusOnOpen;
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
	}

	public sealed class ModDialogContext
	{
		public int DialogId, X, Y, Width, Height;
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
	}

	/// <summary>Overlay button/text-input/list facade. The most recently added visible widget is on top.</summary>
	public static class ModUIApi
	{
		private sealed class Entry
		{
			public int Handle; public string Owner; public bool Visible = true;
			public ModButtonSpec Button; public ModTextInputSpec Input; public ModListSpec List;
			public string Text; public int ScrollOffset;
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
				sWidgets.Add(new Entry { Handle = h, Owner = owner, Input = theSpec, Text = theSpec.InitialText ?? string.Empty });
				if (theSpec.FocusOnOpen) { sFocus = h; }
			}
			if (theSpec.FocusOnOpen) ModTextInputApi.Start();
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
			if (hit == null) return false;
			sCapture = true;
			if (hit.Button != null)
			{
				sPressed = hit.Handle;
				if (hit.Button.WantsFocus) sFocus = hit.Handle;
				Action callback = hit.Button.OnClick;
				if (callback != null) { try { callback(); } catch (Exception ex) { ModDiagnostics.Log("UI", "button callback failed: " + ex.Message); } }
				return true;
			}
			if (hit.Input != null)
			{
				sFocus = hit.Handle; sPressed = hit.Handle;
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
				if (select != null) { try { select(row); } catch (Exception ex) { ModDiagnostics.Log("UI", "list callback failed: " + ex.Message); } }
			}
			return true;
		}

		internal static bool HandleTouchMoved(float x, float y)
		{
			if (ModDialogApi.HandleTouchMoved(x, y)) return true;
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
			if (ModDialogApi.HandleTouchEnded(x, y)) { sCapture = false; return true; }
			bool captured = sCapture; sCapture = false; sPressed = 0; sDragList = 0;
			return captured;
		}

		/// <summary>Keyboard chain hook. Focused text fields consume editing keys only.</summary>
		internal static bool HandleKey(int keyCode)
		{
			if (ModDialogApi.HandleKey(keyCode)) return true;
			Entry focused = null;
			lock (sLock) { focused = Find(sFocus); }
			if (focused == null) return false;
			if (focused.Input != null)
			{
				if (keyCode == 8)
				{
					if (focused.Text.Length > 0) focused.Text = focused.Text.Substring(0, focused.Text.Length - 1);
					return true;
				}
				if (keyCode == 13)
				{
					Func<string, bool> submit = focused.Input.OnSubmit;
					bool accepted = submit != null ? submit(focused.Text) : true;
					if (accepted)
					{
						lock (sLock) { if (sFocus == focused.Handle) sFocus = 0; }
						ModTextInputApi.Stop();
					}
					return true;
				}
				if (keyCode == 27)
				{
					lock (sLock) { if (sFocus == focused.Handle) sFocus = 0; }
					ModTextInputApi.Stop(); return true;
				}
				if (keyCode >= 32 && keyCode <= 126) { focused.Text += (char)keyCode; return true; }
				return false;
			}
			if (focused.Button != null && keyCode == 13)
			{
				Action callback = focused.Button.OnClick;
				if (callback != null) { try { callback(); } catch (Exception ex) { ModDiagnostics.Log("UI", "button callback failed: " + ex.Message); } }
				return true;
			}
			return false;
		}

		private static Entry Find(int handle)
		{
			for (int i = 0; i < sWidgets.Count; i++) if (sWidgets[i].Handle == handle) return sWidgets[i];
			return null;
		}

		private static void Label(string text, int x, int y, int w, int h)
		{
			ModDrawApi.DrawText(text ?? string.Empty, x + w / 2, y + Math.Max(0, (h - ModDrawApi.MeasureTextHeight()) / 2),
				new SexyColor(255, 255, 255), DrawStringJustification.DS_ALIGN_CENTER);
		}

		/// <summary>Draws all visible widgets. Invoked by the engine draw bridge after normal MOD UIDraw callbacks.</summary>
		internal static void DrawAll(object graphics)
		{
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
						Label(b.Text, b.X, b.Y, b.Width, b.Height);
					}
					else if (e.Input != null)
					{
						ModTextInputSpec p = e.Input;
						ModDrawApi.FillRect(p.X, p.Y, p.Width, p.Height, new SexyColor(22, 32, 40, 235));
						ModDrawApi.DrawRect(p.X, p.Y, p.Width, p.Height, e.Handle == focus ? new SexyColor(255, 218, 92) : new SexyColor(140, 156, 160));
						string shown = string.IsNullOrEmpty(e.Text) ? (p.Placeholder ?? string.Empty) : e.Text + (e.Handle == focus ? "_" : string.Empty);
						ModDrawApi.DrawText(shown, p.X + 8, p.Y + Math.Max(2, (p.Height - ModDrawApi.MeasureTextHeight()) / 2),
							string.IsNullOrEmpty(e.Text) ? new SexyColor(150, 160, 165) : new SexyColor(245, 245, 245));
					}
					else if (e.List != null)
					{
						ModListSpec l = e.List;
						ModDrawApi.FillRect(l.X, l.Y, l.Width, l.Height, new SexyColor(24, 30, 38, 242));
						ModDrawApi.DrawRect(l.X, l.Y, l.Width, l.Height, new SexyColor(130, 146, 156));
						int top = l.Y + 8;
						if (!string.IsNullOrEmpty(l.Title)) { ModDrawApi.DrawText(l.Title, l.X + 10, top, new SexyColor(255, 224, 120)); top += 24; }
						ModDrawApi.SetClipRect(l.X + 1, top, l.Width - 2, Math.Max(0, l.Y + l.Height - top - 2));
						int rows = l.Items != null ? l.Items.Length : 0;
						for (int r = 0; r < rows; r++)
						{
							int ry = top + r * l.RowHeight - e.ScrollOffset;
							if (ry + l.RowHeight <= top || ry >= l.Y + l.Height) continue;
							if (r == l.SelectedIndex) ModDrawApi.FillRect(l.X + 3, ry + 1, l.Width - 6, l.RowHeight - 2, new SexyColor(98, 86, 50, 235));
							ModDrawApi.DrawText(l.Items[r] ?? string.Empty, l.X + 10, ry + Math.Max(1, (l.RowHeight - ModDrawApi.MeasureTextHeight()) / 2), new SexyColor(238, 240, 242));
						}
						ModDrawApi.ClearClipRect();
					}
				}
				catch (Exception ex) { ModDiagnostics.Log("UI", "widget draw failed: " + ex.Message); }
			}
			ModDialogApi.DrawAll(graphics);
		}

		internal static int FocusedHandle { get { return sFocus; } }
		internal static int WidgetCount { get { lock (sLock) { return sWidgets.Count; } } }
		internal static string WidgetText(int handle) { lock (sLock) { Entry e = Find(handle); return e != null ? e.Text : null; } }
		internal static void ResetInputStateForTest() { sCapture = false; sPressed = 0; sDragList = 0; sLastDragY = 0; }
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
			x = d.Spec.Centered ? Math.Max(0, (ModDrawApi.ScreenWidth - w) / 2) : 0;
			y = d.Spec.Centered ? Math.Max(0, (ModDrawApi.ScreenHeight - h) / 2) : 0;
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
			lock (sLock) { for (int i = sDialogs.Count - 1; i >= 0; i--) if (sDialogs[i].Handle == handle) sDialogs.RemoveAt(i); }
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
			string[] labels = d.Spec.ButtonLabels ?? new string[0];
			for (int i = 0; i < labels.Length; i++)
			{
				int bx, by, bw, bh;
				if (!ButtonRect(d, i, out bx, out by, out bw, out bh) || x < bx || y < by || x >= bx + bw || y >= by + bh) continue;
				Action<int> callback = d.Spec.OnButton;
				if (callback != null) { try { callback(i); } catch (Exception ex) { ModDiagnostics.Log("UI", "dialog callback failed: " + ex.Message); } }
				CloseDialog(d.Handle);
				break;
			}
			return true;
		}

		internal static bool HandleTouchMoved(float x, float y) { return sCapture; }
		internal static bool HandleTouchEnded(float x, float y) { bool c = sCapture && sDialogs.Count > 0; sCapture = false; return c; }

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
				ModDrawApi.FillRect(0, 0, Math.Max(0, ModDrawApi.ScreenWidth), Math.Max(0, ModDrawApi.ScreenHeight), new SexyColor(0, 0, 0, 120));
				ModDrawApi.FillRect(x, y, w, h, new SexyColor(30, 38, 48, 248));
				ModDrawApi.DrawOutlineRect(x, y, w, h, new SexyColor(220, 200, 140), 2);
				ModDrawApi.DrawText(d.Spec.Title ?? string.Empty, x + w / 2, y + 16, new SexyColor(255, 224, 120), DrawStringJustification.DS_ALIGN_CENTER);
				int by, bh; buttonPos(out by, out bh, d);
				if (d.Spec.OnDraw != null)
				{
					ModDialogContext context = new ModDialogContext { DialogId = d.Handle, X = x + 16, Y = y + 50, Width = w - 32, Height = Math.Max(0, by - y - 62), Graphics = graphics };
					try { d.Spec.OnDraw(context); } catch (Exception ex) { ModDiagnostics.Log("UI", "dialog draw callback failed: " + ex.Message); }
				}
				string[] labels = d.Spec.ButtonLabels ?? new string[0];
				for (int i = 0; i < labels.Length; i++)
				{
					int bx, by2, bw, bh2;
					if (!ButtonRect(d, i, out bx, out by2, out bw, out bh2)) continue;
					ModDrawApi.FillRect(bx, by2, bw, bh2, new SexyColor(104, 92, 62));
					ModDrawApi.DrawRect(bx, by2, bw, bh2, new SexyColor(224, 208, 156));
					ModDrawApi.DrawText(labels[i] ?? string.Empty, bx + bw / 2, by2 + Math.Max(0, (bh2 - ModDrawApi.MeasureTextHeight()) / 2), new SexyColor(255, 255, 255), DrawStringJustification.DS_ALIGN_CENTER);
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
