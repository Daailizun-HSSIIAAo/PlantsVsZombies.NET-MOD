// ============================================================================
// ModNativeDialogApi —— 面向 MOD 的原生 LawnDialog 外观（与 ModDialogApi overlay 并存）
//
// 与 ModDialogApi（纯自绘 overlay，不进入 mDialogMap）不同，这里创建真正的
// LawnDialog + GameButton，并走 LawnApp.AddDialog / DialogManager / SetFocus，
// 因此拥有原版对话框的贴图、按钮、模态与焦点语义。占用 Dialogs 枚举中
// DIALOG_MOD_FIRST..DIALOG_MOD_LAST 的 6 个 MOD 保留槽位，严格 LIFO：
//   * 同一时间最多 6 个原生 MOD 对话框；
//   * 只能关闭当前最上层、且位于模态栈栈顶的 MOD 对话框；
//   * CloseAllByOwner / 热重载只从栈顶连续关闭本 owner 的对话框；
//   * LawnApp.KillDialog 钩子会先自顶向下关闭压在目标之上的原生 MOD 对话框，
//     使 LawnApp.Shutdown 的升序 KillDialog 循环和任意关闭调用都能安全清理；
//   * 存在非 MOD 的原生模态对话框压在上面时，拒绝关闭其下的 MOD 对话框。
//
// 生命周期：所有方法在主线程调用；Open 必须处于 MOD 所有权作用域内（真实 owner），
// 否则抛 InvalidOperationException。无游戏 App（--mod-verify 无头环境）时 Open 返回 0。
// 按钮点击：先关闭本对话框，再调用 OnButton(index)；回调异常被隔离并记录，
// 不会重复触发。ESC / 返回键 / N 直接关闭不触发回调；Enter / Space / Y 等价于 0 号按钮。
// ============================================================================
using System;
using System.Collections.Generic;
using System.Reflection;
using System.Runtime.CompilerServices;
using Sexy;
using Sexy.TodLib;

namespace Lawn.Modding
{
	/// <summary>原生对话框描述。ButtonLabels 可为 null/空（无按钮，仅 ESC/返回关闭）；最多 4 个按钮。</summary>
	public sealed class ModNativeDialogSpec
	{
		public string Title = string.Empty;
		public string Message = string.Empty;
		public string[] ButtonLabels;
		public Action<int> OnButton;
		public int Width = 380;
		public int Height = 180;
		public bool Draggable = true;
		/// <summary>true 时使用 X/Y 逻辑坐标定位原生对话框；false 保持原版居中。</summary>
		public bool CustomPosition;
		public int X, Y;
		/// <summary>可选图标美术 Id，在原生对话框内容左上绘制。</summary>
		public string IconArtId;
		/// <summary>true：Message 使用可滚动的长文本区域（滚轮/PageUp/PageDown），保留原版标题/按钮。</summary>
		public bool Scrollable;
		public string FontId;
	}

	/// <summary>按 Owner 隔离的原生 LawnDialog 外观门面；叠加层 ModDialogApi 的语义保持不变。</summary>
	public static class ModNativeDialogApi
	{
		/// <summary>保留的原生对话框槽位数量（DIALOG_MOD_FIRST..DIALOG_MOD_LAST）。</summary>
		public const int SlotCount = (int)Dialogs.DIALOG_MOD_LAST - (int)Dialogs.DIALOG_MOD_FIRST + 1;

		private sealed class Entry
		{
			public int Handle;
			public int Slot;
			public string OwnerId;
			public ModNativeDialogSpec Spec;
			public ModNativeDialogHost Host;
			public bool Headless;
			public bool ButtonHandled;
		}

		private static readonly object sLock = new object();
		private static readonly List<Entry> sEntries = new List<Entry>();
		private static int sNextHandle;

		/// <summary>当前打开的原生 MOD 对话框数量（含无头测试登记项）。</summary>
		public static int OpenCount
		{
			get { lock (sLock) { return sEntries.Count; } }
		}

		/// <summary>句柄是否仍处于打开状态。</summary>
		public static bool IsOpen(int theHandle)
		{
			if (theHandle <= 0)
			{
				return false;
			}
			lock (sLock) { return FindIndexByHandleLocked(theHandle) >= 0; }
		}

		/// <summary>
		/// 打开一个原生模态对话框，返回正句柄；无可用游戏 App、无空闲槽位或构建失败时返回 0。
		/// 参数错误抛 ArgumentNullException / ArgumentException；缺少有效 MOD 所有权抛 InvalidOperationException。
		/// </summary>
		[MethodImpl(MethodImplOptions.NoInlining)]
		public static int Open(ModNativeDialogSpec theSpec)
		{
			Assembly caller = Assembly.GetCallingAssembly();
			ValidateSpec(theSpec);
			string owner = RequireOwner(caller);
			LawnApp app = GlobalStaticVars.gSexyAppBase as LawnApp;
			if (app == null || app.mWidgetManager == null || app.mWidth <= 0 || app.mHeight <= 0)
			{
				return 0;
			}
			Entry entry;
			lock (sLock)
			{
				int slot = FindFreeSlotLocked();
				if (slot < 0)
				{
					return 0;
				}
				entry = new Entry { Handle = NextHandleLocked(), Slot = slot, OwnerId = owner, Spec = theSpec };
				sEntries.Add(entry);
			}
			ModNativeDialogHost host = null;
			try
			{
				host = new ModNativeDialogHost(app, entry.Slot, theSpec);
				lock (sLock) { entry.Host = host; }
				int width, height;
				ComputeDialogSize(app, theSpec, out width, out height);
				if (theSpec.CustomPosition) host.Resize(theSpec.X, theSpec.Y, width, height); else LawnApp.CenterDialog(host, width, height);
				app.AddDialog((Dialogs)entry.Slot, host);
				// AddDialog 会登记模态对话框；再把它设为键盘焦点控件，与 ModMenu 的做法一致。
				app.mWidgetManager.SetFocus(host);
				return entry.Handle;
			}
			catch (Exception ex)
			{
				ModDiagnostics.Log("UI", "native dialog open failed: " + ex.Message);
				bool killed = false;
				try
				{
					if (host != null && app.GetDialog((Dialogs)entry.Slot) != null)
					{
						killed = app.KillDialog((Dialogs)entry.Slot);
					}
				}
				catch { }
				lock (sLock)
				{
					RemoveEntryLocked(entry);
				}
				try
				{
					if (host != null && !killed && host.mWidgetManager == null)
					{
						host.Dispose();
					}
				}
				catch { }
				return 0;
			}
		}

		/// <summary>
		/// 关闭指定句柄。仅当它是当前最上层（栈顶）的原生 MOD 对话框时成功；
		/// 否则返回 false 且不改变状态。重复关闭/未知句柄返回 false。
		/// </summary>
		public static bool Close(int theHandle)
		{
			if (theHandle <= 0)
			{
				return false;
			}
			Entry entry;
			LawnApp app;
			int slot;
			lock (sLock)
			{
				int index = FindIndexByHandleLocked(theHandle);
				if (index < 0)
				{
					return false;
				}
				entry = sEntries[index];
				// 原生 MOD 对话框之间严格遵守后进先出（LIFO）。
				if (index != sEntries.Count - 1)
				{
					return false;
				}
				if (entry.Headless)
				{
					sEntries.RemoveAt(index);
					return true;
				}
				app = GlobalStaticVars.gSexyAppBase as LawnApp;
				if (app == null || app.mWidgetManager == null || entry.Host == null)
				{
					return false;
				}
				if (!object.ReferenceEquals(app.mWidgetManager.mBaseModalWidget, entry.Host))
				{
					return false;
				}
				slot = entry.Slot;
			}
			bool killed = false;
			try
			{
				killed = app.KillDialog((Dialogs)slot);
			}
			catch (Exception ex)
			{
				ModDiagnostics.Log("UI", "native dialog close failed: " + ex.Message);
			}
			if (!killed)
			{
				// 即使关闭失败，只要映射项已经消失，就绝不能保留失效句柄。
				lock (sLock)
				{
					if (FindIndexByHandleLocked(theHandle) >= 0 && app.GetDialog((Dialogs)slot) == null)
					{
						RemoveEntryLocked(entry);
					}
				}
			}
			return killed;
		}

		/// <summary>
		/// 从栈顶连续关闭属于 ownerId 的原生 MOD 对话框（大小写不敏感），
		/// 遇到其他 owner 或非 MOD 模态即停止。返回实际关闭数量。
		/// </summary>
		public static int CloseAllByOwner(string theOwnerId)
		{
			if (string.IsNullOrEmpty(theOwnerId))
			{
				return 0;
			}
			int closed = 0;
			while (true)
			{
				int handle = 0;
				lock (sLock)
				{
					if (sEntries.Count == 0)
					{
						break;
					}
					Entry top = sEntries[sEntries.Count - 1];
					if (!string.Equals(top.OwnerId, theOwnerId, StringComparison.OrdinalIgnoreCase))
					{
						break;
					}
					handle = top.Handle;
				}
				if (!Close(handle))
				{
					break;
				}
				closed++;
			}
			return closed;
		}

		// ------------------------------------------------------------------
		// 引擎钩子
		// ------------------------------------------------------------------

		/// <summary>
		/// LawnApp.KillDialog 前置钩子。true = 允许继续 base.KillDialog；
		/// false = 拒绝关闭（目标为原生 MOD 对话框但被非 MOD 模态压住，或压在其上的原生 MOD 对话框关闭失败）。
		/// 允许时若目标上方有原生 MOD 对话框，会先自顶向下安全关闭它们（清掉模态栈/焦点/暂停状态）。
		/// </summary>
		internal static bool BeforeKill(LawnApp theApp, Dialogs theDialogId)
		{
			if (theApp == null || theApp.mWidgetManager == null || theApp.mDialogMap == null || theApp.mDialogList == null)
			{
				return true;
			}
			Dialog target;
			if (!theApp.mDialogMap.TryGetValue((int)theDialogId, out target) || target == null)
			{
				return true;
			}
			if (!target.IsModal())
			{
				return true;
			}
			Widget top = theApp.mWidgetManager.mBaseModalWidget;
			while (top != null && !object.ReferenceEquals(top, target))
			{
				Entry topEntry;
				lock (sLock) { topEntry = FindEntryByHostLocked(top); }
				if (topEntry == null)
				{
					// 目标上方存在不受管（原版 / ModMenu）的模态对话框。
					// 仅当目标及其上方所有模态都不受管时，才允许原版关闭流程继续。
					bool targetManaged;
					bool managedAbove;
					lock (sLock)
					{
						targetManaged = FindEntryByHostLocked(target) != null;
						managedAbove = AnyManagedAboveLocked(theApp, target);
					}
					return !targetManaged && !managedAbove;
				}
				if (!Close(topEntry.Handle))
				{
					return false;
				}
				top = theApp.mWidgetManager.mBaseModalWidget;
			}
			return true;
		}

		/// <summary>LawnApp.KillDialog 成功后的清理钩子：无论由谁触发关闭，都释放槽位与登记项。</summary>
		internal static void NotifyKilled(Dialogs theDialogId)
		{
			int slot = (int)theDialogId;
			lock (sLock)
			{
				for (int i = sEntries.Count - 1; i >= 0; i--)
				{
					if (sEntries[i].Slot == slot)
					{
						sEntries.RemoveAt(i);
					}
				}
			}
		}

		/// <summary>对话框按钮按下：先安全关闭自身，再调用回调（每条对话框至多一次）。</summary>
		internal static void RequestButton(ModNativeDialogHost theHost, int theIndex)
		{
			if (theHost == null)
			{
				return;
			}
			Entry entry;
			lock (sLock)
			{
				int index = FindIndexByHostLocked(theHost);
				if (index < 0)
				{
					return;
				}
				entry = sEntries[index];
				if (entry.ButtonHandled)
				{
					return;
				}
				entry.ButtonHandled = true;
			}
			// 先关闭自身，既维持严格 LIFO（处理输入时宿主正位于模态栈顶），
			// 也让回调可以自由打开新对话框。
			bool closed = Close(entry.Handle);
			if (!closed)
			{
				ModDiagnostics.Log("UI", "native dialog button ignored: dialog is not the topmost modal");
				return;
			}
			Action<int> callback = entry.Spec != null ? entry.Spec.OnButton : null;
			if (callback != null)
			{
				try
				{
					callback(theIndex);
				}
				catch (Exception ex)
				{
					ModDiagnostics.Log("UI", "native dialog button callback failed: " + ex.Message);
				}
			}
		}

		/// <summary>ESC / 返回键 / N：直接关闭，不触发按钮回调。</summary>
		internal static void RequestClose(ModNativeDialogHost theHost)
		{
			if (theHost == null)
			{
				return;
			}
			int handle = 0;
			lock (sLock)
			{
				int index = FindIndexByHostLocked(theHost);
				if (index >= 0)
				{
					handle = sEntries[index].Handle;
				}
			}
			if (handle > 0)
			{
				Close(handle);
			}
		}

		// ------------------------------------------------------------------
		// 纯辅助函数（拖拽数学与 LawnDialog.MouseDrag 共用；可在无头环境中测试）
		// ------------------------------------------------------------------

		/// <summary>
		/// 与 Dialog.MouseDrag 的位置/锚点钳制逻辑完全一致（Dialog.cs:319-361），
		/// 但不操作任何控件。LawnDialog 的可选拖拽先用它计算，再调用 Move()。
		/// </summary>
		internal static void ComputeDrag(int theX, int theY, int theWidth, int theHeight, int theManagerWidth, int theManagerHeight, int theDragMouseX, int theDragMouseY, int theTouchX, int theTouchY, out int theNewX, out int theNewY, out int theNewDragMouseX, out int theNewDragMouseY)
		{
			int num = theX + theTouchX - theDragMouseX;
			int num2 = theY + theTouchY - theDragMouseY;
			if (num < -8)
			{
				num = -8;
			}
			else if (num + theWidth > theManagerWidth + 8)
			{
				num = theManagerWidth - theWidth + 8;
			}
			if (num2 < -8)
			{
				num2 = -8;
			}
			else if (num2 + theHeight > theManagerHeight + 8)
			{
				num2 = theManagerHeight - theHeight + 8;
			}
			theNewDragMouseX = theX + theTouchX - num;
			theNewDragMouseY = theY + theTouchY - num2;
			if (theNewDragMouseX < 8)
			{
				theNewDragMouseX = 8;
			}
			else if (theNewDragMouseX > theWidth - 9)
			{
				theNewDragMouseX = theWidth - 9;
			}
			if (theNewDragMouseY < 8)
			{
				theNewDragMouseY = 8;
			}
			else if (theNewDragMouseY > theHeight - 9)
			{
				theNewDragMouseY = theHeight - 9;
			}
			theNewX = num;
			theNewY = num2;
		}

		private static void ValidateSpec(ModNativeDialogSpec theSpec)
		{
			if (theSpec == null)
			{
				throw new ArgumentNullException("theSpec");
			}
			if (theSpec.Width <= 0 || theSpec.Height <= 0)
			{
				throw new ArgumentException("Native dialog width and height must be positive.", "theSpec");
			}
			string[] labels = theSpec.ButtonLabels;
			if (labels != null)
			{
				if (labels.Length > ModNativeDialogHost.MaxButtons)
				{
					throw new ArgumentException("Native dialog supports at most " + ModNativeDialogHost.MaxButtons + " buttons.", "theSpec");
				}
				for (int i = 0; i < labels.Length; i++)
				{
					if (string.IsNullOrWhiteSpace(labels[i]))
					{
						throw new ArgumentException("Native dialog button labels must be non-empty.", "theSpec");
					}
				}
			}
		}

		private static string RequireOwner(Assembly theCallerAssembly)
		{
			ModOwner owner = ModContext.ResolveOwner(theCallerAssembly);
			string id = owner != null ? owner.Id : ModContext.CurrentOwnerId;
			if (string.IsNullOrEmpty(id) || string.Equals(id, "unknown", StringComparison.OrdinalIgnoreCase))
			{
				throw new InvalidOperationException("A MOD owner context is required.");
			}
			return id;
		}

		private static void ComputeDialogSize(LawnApp theApp, ModNativeDialogSpec theSpec, out int theWidth, out int theHeight)
		{
			int maxW = Math.Max(240, theApp.mWidth - 16);
			int maxH = Math.Max(150, theApp.mHeight - 16);
			theWidth = Math.Min(Math.Max(240, theSpec.Width), maxW);
			theHeight = Math.Min(Math.Max(150, theSpec.Height), maxH);
		}

		private static int FindFreeSlotLocked()
		{
			for (int slot = (int)Dialogs.DIALOG_MOD_FIRST; slot <= (int)Dialogs.DIALOG_MOD_LAST; slot++)
			{
				bool used = false;
				for (int i = 0; i < sEntries.Count; i++)
				{
					if (sEntries[i].Slot == slot)
					{
						used = true;
						break;
					}
				}
				if (!used)
				{
					return slot;
				}
			}
			return -1;
		}

		internal static bool HandleWheel(int delta)
		{
			ModNativeDialogHost host = null; lock (sLock) { if (sEntries.Count > 0) host = sEntries[sEntries.Count - 1].Host; }
			if (host == null || host.mSpec == null || !host.mSpec.Scrollable) return false; host.ScrollBy(-Math.Sign(delta) * 36); return true;
		}

		private static int NextHandleLocked()
		{
			sNextHandle++;
			if (sNextHandle <= 0)
			{
				sNextHandle = 1;
			}
			return sNextHandle;
		}

		private static int FindIndexByHandleLocked(int theHandle)
		{
			for (int i = 0; i < sEntries.Count; i++)
			{
				if (sEntries[i].Handle == theHandle)
				{
					return i;
				}
			}
			return -1;
		}

		private static Entry FindEntryByHostLocked(Widget theHost)
		{
			if (theHost == null)
			{
				return null;
			}
			for (int i = 0; i < sEntries.Count; i++)
			{
				if (sEntries[i].Host != null && object.ReferenceEquals(sEntries[i].Host, theHost))
				{
					return sEntries[i];
				}
			}
			return null;
		}

		private static int FindIndexByHostLocked(Widget theHost)
		{
			if (theHost == null)
			{
				return -1;
			}
			for (int i = 0; i < sEntries.Count; i++)
			{
				if (sEntries[i].Host != null && object.ReferenceEquals(sEntries[i].Host, theHost))
				{
					return i;
				}
			}
			return -1;
		}

		private static bool AnyManagedAboveLocked(LawnApp theApp, Dialog theTarget)
		{
			LinkedListNode<Dialog> node = theApp.mDialogList.Find(theTarget);
			if (node == null)
			{
				return false;
			}
			for (node = node.Next; node != null; node = node.Next)
			{
				if (node.Value != null && FindEntryByHostLocked(node.Value) != null)
				{
					return true;
				}
			}
			return false;
		}

		private static void RemoveEntryLocked(Entry theEntry)
		{
			if (theEntry != null)
			{
				sEntries.Remove(theEntry);
			}
		}

		// ------------------------------------------------------------------
		// 无头测试支持（与真实 Open 使用同一套注册表/分配器；不需要 LawnApp）
		// ------------------------------------------------------------------

		[MethodImpl(MethodImplOptions.NoInlining)]
		internal static int ReserveHeadlessForTest(ModNativeDialogSpec theSpec)
		{
			Assembly caller = Assembly.GetCallingAssembly();
			ValidateSpec(theSpec);
			string owner = RequireOwner(caller);
			lock (sLock)
			{
				int slot = FindFreeSlotLocked();
				if (slot < 0)
				{
					return 0;
				}
				Entry entry = new Entry { Handle = NextHandleLocked(), Slot = slot, OwnerId = owner, Spec = theSpec, Headless = true };
				sEntries.Add(entry);
				return entry.Handle;
			}
		}

		internal static int SlotOfHandleForTest(int theHandle)
		{
			lock (sLock)
			{
				int index = FindIndexByHandleLocked(theHandle);
				return index >= 0 ? sEntries[index].Slot : -1;
			}
		}

		internal static void ResetForTest()
		{
			lock (sLock) { sEntries.Clear(); }
		}
	}

	/// <summary>
	/// 内部 LawnDialog 宿主：使用原生边框/美术，最多 4 个 LawnStoneButtons，构建方式与
	/// ModPanelDialog 的按钮相同。非公开：MOD 只能使用 ModNativeDialogApi。
	/// </summary>
	internal sealed class ModNativeDialogHost : LawnDialog
	{
		internal const int ButtonIdBase = 1000;
		internal const int MaxButtons = 4;

		private readonly List<LawnStoneButton> mButtons = new List<LawnStoneButton>();
		internal readonly ModNativeDialogSpec mSpec;
		private readonly List<string> mWrapped = new List<string>();
		private int mScrollOffset;

		internal ModNativeDialogHost(LawnApp theApp, int theDialogId, ModNativeDialogSpec theSpec)
			: base(theApp, null, theDialogId, true, theSpec.Title ?? string.Empty, theSpec.Message ?? string.Empty, string.Empty, 0)
		{
			this.mSpec = theSpec;
			this.mAllowDrag = theSpec.Draggable;
			// 预留 LawnDialog.Draw 为按钮扣除的同一条纵向区域。
			this.mButtonHeight = (int)Constants.InvertAndScale(33f);
			string[] labels = theSpec.ButtonLabels;
			if (labels != null)
			{
				for (int i = 0; i < labels.Length; i++)
				{
					this.mButtons.Add(GameButton.MakeButton(ButtonIdBase + i, this, labels[i]));
				}
			}
		}

		internal void ScrollBy(int delta)
		{
			if (this.mSpec == null || !this.mSpec.Scrollable) return; int max = Math.Max(0, this.mWrapped.Count * 20 - Math.Max(1, this.mHeight - 150)); this.mScrollOffset = Math.Max(0, Math.Min(max, this.mScrollOffset + delta)); this.MarkDirty();
		}

		private void EnsureWrapped()
		{
			this.mWrapped.Clear(); string msg = this.mSpec != null ? (this.mSpec.Message ?? string.Empty) : string.Empty; int maxW = Math.Max(40, this.mWidth - 56);
			foreach (string raw in msg.Replace("\r\n", "\n").Split('\n'))
			{
				if (raw.Length == 0) { this.mWrapped.Add(string.Empty); continue; } int start = 0;
				for (int i = 1; i <= raw.Length; i++) { if (i == raw.Length || ModDrawApi.MeasureTextWidth(raw.Substring(start, i - start + 1), this.mSpec != null ? this.mSpec.FontId : null) > maxW) { this.mWrapped.Add(raw.Substring(start, i - start)); start = i; } }
			}
		}

		public override void Draw(Graphics g)
		{
			bool customText = this.mSpec != null && this.mSpec.Scrollable; string saved = this.mDialogLines;
			if (customText) this.mDialogLines = string.Empty;
			try { base.Draw(g); } finally { if (customText) this.mDialogLines = saved; }
			if (this.mSpec == null) return;
			if (!string.IsNullOrEmpty(this.mSpec.IconArtId)) { try { ModDrawApi.DrawImageStretched(this.mSpec.IconArtId, this.mX + 18, this.mY + 30, 34, 34); } catch { } }
			if (customText)
			{
				this.EnsureWrapped(); int left = this.mX + 24, top = this.mY + 72, width = Math.Max(20, this.mWidth - 48), height = Math.Max(24, this.mHeight - 146); ModDrawApi.SetClipRect(left, top, width, height);
				try
				{
					for (int i = 0; i < this.mWrapped.Count; i++) { int y = top + i * 20 - this.mScrollOffset; if (y + 20 < top || y >= top + height) continue; ModDrawApi.DrawText(this.mWrapped[i], left, y, new SexyColor(32, 28, 22), DrawStringJustification.DS_ALIGN_LEFT, 1f, this.mSpec.FontId); }
					int max = Math.Max(0, this.mWrapped.Count * 20 - height); if (max > 0) { int track = height, thumb = Math.Max(18, track * height / (this.mWrapped.Count * 20)); int ty = top + (track - thumb) * this.mScrollOffset / max; ModDrawApi.FillRect(left + width + 4, top, 4, track, new SexyColor(120, 100, 76)); ModDrawApi.FillRect(left + width + 4, ty, 4, thumb, new SexyColor(196, 158, 98)); }
				}
				finally { ModDrawApi.ClearClipRect(); }
			}
		}

		public override void MouseWheel(int theDelta) { if (this.mSpec != null && this.mSpec.Scrollable) { this.ScrollBy(-Math.Sign(theDelta) * 36); return; } base.MouseWheel(theDelta); }

		public override void Dispose()
		{
			for (int i = 0; i < this.mButtons.Count; i++)
			{
				if (this.mButtons[i] != null)
				{
					this.mButtons[i].Dispose();
				}
			}
			this.mButtons.Clear();
			base.Dispose();
		}

		public override void AddedToManager(WidgetManager theWidgetManager)
		{
			base.AddedToManager(theWidgetManager);
			for (int i = 0; i < this.mButtons.Count; i++)
			{
				this.AddWidget(this.mButtons[i]);
			}
		}

		public override void RemovedFromManager(WidgetManager theWidgetManager)
		{
			for (int i = 0; i < this.mButtons.Count; i++)
			{
				this.RemoveWidget(this.mButtons[i]);
			}
			base.RemovedFromManager(theWidgetManager);
		}

		public override void Resize(int theX, int theY, int theWidth, int theHeight)
		{
			base.Resize(theX, theY, theWidth, theHeight);
			int count = this.mButtons.Count;
			if (count <= 0)
			{
				return;
			}
			int margin = (int)Constants.InvertAndScale(28f);
			int gap = (int)Constants.InvertAndScale(8f);
			int buttonH = (int)Constants.InvertAndScale(33f);
			int available = Math.Max(20, this.mWidth - margin * 2 - gap * (count - 1));
			int buttonW = Math.Max(20, available / count);
			int totalW = buttonW * count + gap * (count - 1);
			int startX = (this.mWidth - totalW) / 2;
			if (startX < margin)
			{
				startX = margin;
			}
			int buttonY = this.mHeight - (int)Constants.InvertAndScale(54f);
			if (buttonY < 0)
			{
				buttonY = 0;
			}
			for (int i = 0; i < count; i++)
			{
				this.mButtons[i].Resize(startX + i * (buttonW + gap), buttonY, buttonW, buttonH);
			}
		}

		public override void ButtonPress(int theId)
		{
			if (this.mApp != null)
			{
				this.mApp.PlaySample(Resources.SOUND_GRAVEBUTTON);
			}
		}

		public override void ButtonDepress(int theId)
		{
			int index = theId - ButtonIdBase;
			if (index < 0 || index >= this.mButtons.Count || index >= MaxButtons)
			{
				return;
			}
			ModNativeDialogApi.RequestButton(this, index);
		}

		public override bool BackButtonPress()
		{
			ModNativeDialogApi.RequestClose(this);
			return true;
		}

		public override void KeyDown(KeyCode theKey)
		{
			int code = (int)theKey;
			if (this.mSpec != null && this.mSpec.Scrollable && (code == 33 || code == 34)) { this.ScrollBy(code == 33 ? -Math.Max(36, this.mHeight - 160) : Math.Max(36, this.mHeight - 160)); return; }
			if (theKey == KeyCode.KEYCODE_ESCAPE || code == 110 || code == 78)
			{
				// ESC / N：直接关闭，不触发 OnButton。
				ModNativeDialogApi.RequestClose(this);
				return;
			}
			if (theKey == KeyCode.KEYCODE_RETURN || theKey == KeyCode.KEYCODE_SPACE || code == 121 || code == 89)
			{
				if (this.mButtons.Count > 0)
				{
					ModNativeDialogApi.RequestButton(this, 0);
				}
				return;
			}
			base.KeyDown(theKey);
		}
	}
}
