// ============================================================================
// ModNativeDialogApi 自检（--mod-verify 调用，不依赖游戏窗口/图形设备）。
// 覆盖：保留槽位枚举与分配 / 严格 LIFO 关闭 / owner 清理 / 参数与所有权校验 /
//       无游戏 App 时安全返回 0 / NotifyKilled 槽位回收 / 原生拖拽边界数学。
// 真实 LawnDialog 的点击、ESC、焦点、模态暂停与热重载清理需在有游戏窗口时验证，
// 本无头自检只验证共享寄存器、纯函数与契约边界。
// ============================================================================
using System;
using System.Collections.Generic;
using System.Text;
using Sexy;

namespace Lawn.Modding
{
	internal static class ModNativeDialogSelfTest
	{
		private const string Owner = "nativendlg_selftest";
		private const string OtherOwner = "nativendlg_other";

		private static bool Rejects<T>(Action theAction) where T : Exception
		{
			try
			{
				theAction();
			}
			catch (T)
			{
				return true;
			}
			catch
			{
				return false;
			}
			return false;
		}

		private static int ReserveAs(string theOwner, ModNativeDialogSpec theSpec)
		{
			using (ModContext.Activate(new ModOwner(theOwner, theOwner, typeof(ModNativeDialogSelfTest).Assembly)))
			{
				return ModNativeDialogApi.ReserveHeadlessForTest(theSpec);
			}
		}

		internal static bool Run(StringBuilder theReport)
		{
			int passed = 0;
			int failed = 0;
			List<string> failedNames = new List<string>();
			string error = null;
			Action<string, bool> check = delegate(string theName, bool theCondition)
			{
				if (theCondition)
				{
					passed++;
				}
				else
				{
					failed++;
					failedNames.Add(theName);
				}
			};
			try
			{
				ModNativeDialogApi.ResetForTest();

				// ---------- 1) 枚举范围与默认值 ----------
				check("empty registry initially", ModNativeDialogApi.OpenCount == 0);
				check("enum reserved segment", (int)Dialogs.DIALOG_MODMENU == 60
					&& (int)Dialogs.DIALOG_MODDETAIL == 61
					&& (int)Dialogs.DIALOG_MODADVENTURE == 62
					&& (int)Dialogs.DIALOG_MOD_FIRST == (int)Dialogs.DIALOG_MODADVENTURE + 1
					&& (int)Dialogs.DIALOG_MOD_LAST == (int)Dialogs.DIALOG_MOD_FIRST + 5
					&& (int)Dialogs.DIALOG_DISPLAYSETTINGS > (int)Dialogs.DIALOG_MOD_LAST
					&& (int)Dialogs.NUM_DIALOGS == (int)Dialogs.DIALOG_DISPLAYSETTINGS + 1);
				check("six slots", ModNativeDialogApi.SlotCount == 6);
				check("button id constants", ModNativeDialogHost.ButtonIdBase == 1000 && ModNativeDialogHost.MaxButtons == 4);
				ModNativeDialogSpec defaults = new ModNativeDialogSpec();
				check("spec defaults", defaults.Width == 380 && defaults.Height == 180 && defaults.Draggable
					&& defaults.ButtonLabels == null && defaults.OnButton == null
					&& defaults.Title == string.Empty && defaults.Message == string.Empty);

				// ---------- 2) spec 参数校验（全部在触碰所有权/App 之前抛出） ----------
				ModNativeDialogSpec valid = new ModNativeDialogSpec { Title = "标题", Message = "正文", ButtonLabels = new[] { "确定", "取消" } };
				check("null spec rejected", Rejects<ArgumentNullException>(delegate { ModNativeDialogApi.Open(null); }));
				check("zero width rejected", Rejects<ArgumentException>(delegate { ModNativeDialogApi.Open(new ModNativeDialogSpec { Width = 0 }); }));
				check("negative height rejected", Rejects<ArgumentException>(delegate { ModNativeDialogApi.Open(new ModNativeDialogSpec { Height = -10 }); }));
				check("five buttons rejected", Rejects<ArgumentException>(delegate { ModNativeDialogApi.Open(new ModNativeDialogSpec { ButtonLabels = new[] { "1", "2", "3", "4", "5" } }); }));
				check("empty button label rejected", Rejects<ArgumentException>(delegate { ModNativeDialogApi.Open(new ModNativeDialogSpec { ButtonLabels = new[] { "OK", "" } }); }));
				check("whitespace button label rejected", Rejects<ArgumentException>(delegate { ModNativeDialogApi.Open(new ModNativeDialogSpec { ButtonLabels = new[] { " " } }); }));
				check("invalid spec does not reserve", ModNativeDialogApi.OpenCount == 0);

				// ---------- 3) 所有权校验 ----------
				using (ModContext.Activate(new ModOwner("unknown", "未知", typeof(ModNativeDialogSelfTest).Assembly)))
				{
					check("unknown owner Open rejected", Rejects<InvalidOperationException>(delegate { ModNativeDialogApi.Open(valid); }));
					check("unknown owner headless reserve rejected", Rejects<InvalidOperationException>(delegate { ModNativeDialogApi.ReserveHeadlessForTest(valid); }));
				}
				check("rejected owner does not reserve", ModNativeDialogApi.OpenCount == 0);

				// ---------- 4) 无游戏 App（--mod-verify 无头环境）安全返回 0 ----------
				bool headless = GlobalStaticVars.gSexyAppBase == null;
				check("verify environment has no game app", headless);
				if (headless)
				{
					using (ModContext.Activate(new ModOwner(Owner, "NativeDialogSelfTest", typeof(ModNativeDialogSelfTest).Assembly)))
					{
						int noAppHandle = ModNativeDialogApi.Open(valid);
						check("no app Open returns 0", noAppHandle == 0);
						check("no app Open reserves nothing", ModNativeDialogApi.OpenCount == 0 && !ModNativeDialogApi.IsOpen(noAppHandle));
					}
				}

				// ---------- 5) 无头槽位分配、严格 LIFO 与 CloseAllByOwner ----------
				int[] handles = new int[6];
				using (ModContext.Activate(new ModOwner(Owner, "NativeDialogSelfTest", typeof(ModNativeDialogSelfTest).Assembly)))
				{
					for (int i = 0; i < handles.Length; i++)
					{
						handles[i] = ModNativeDialogApi.ReserveHeadlessForTest(valid);
						check("slot " + i + " allocated in reserved range", handles[i] > 0
							&& ModNativeDialogApi.SlotOfHandleForTest(handles[i]) == (int)Dialogs.DIALOG_MOD_FIRST + i);
					}
					check("six open handles", ModNativeDialogApi.OpenCount == 6 && ModNativeDialogApi.IsOpen(handles[0]) && ModNativeDialogApi.IsOpen(handles[5]));
					check("handles monotonically increase", handles[5] > handles[4] && handles[4] > handles[3] && handles[3] > handles[2] && handles[2] > handles[1] && handles[1] > handles[0]);
					check("seventh reserve returns 0", ModNativeDialogApi.ReserveHeadlessForTest(valid) == 0 && ModNativeDialogApi.OpenCount == 6);
					check("no-app Open still 0 when full", ModNativeDialogApi.Open(valid) == 0 && ModNativeDialogApi.OpenCount == 6);

					check("non-top Close rejected", !ModNativeDialogApi.Close(handles[2]) && ModNativeDialogApi.IsOpen(handles[2]) && ModNativeDialogApi.OpenCount == 6);
					check("invalid handles rejected", !ModNativeDialogApi.Close(0) && !ModNativeDialogApi.Close(-1) && !ModNativeDialogApi.Close(int.MaxValue));
					check("top Close succeeds", ModNativeDialogApi.Close(handles[5]) && !ModNativeDialogApi.IsOpen(handles[5]) && ModNativeDialogApi.OpenCount == 5);
					check("double Close returns false", !ModNativeDialogApi.Close(handles[5]));

					int reopened = ModNativeDialogApi.ReserveHeadlessForTest(valid);
					check("lowest free slot reused", reopened > handles[5] && ModNativeDialogApi.IsOpen(reopened)
						&& ModNativeDialogApi.SlotOfHandleForTest(reopened) == (int)Dialogs.DIALOG_MOD_LAST && ModNativeDialogApi.OpenCount == 6);
					check("below reopened top still not closable", !ModNativeDialogApi.Close(handles[4]) && ModNativeDialogApi.OpenCount == 6);
					check("Close still rejects non-top after reopen", !ModNativeDialogApi.Close(handles[0]) && ModNativeDialogApi.IsOpen(handles[0]));

					int closed = ModNativeDialogApi.CloseAllByOwner(Owner);
					check("CloseAllByOwner LIFO closes all owned", closed == 6 && ModNativeDialogApi.OpenCount == 0
						&& !ModNativeDialogApi.IsOpen(reopened) && !ModNativeDialogApi.IsOpen(handles[0]) && !ModNativeDialogApi.IsOpen(handles[4]));
					check("CloseAllByOwner empty state returns 0", ModNativeDialogApi.CloseAllByOwner(Owner) == 0 && ModNativeDialogApi.CloseAllByOwner(null) == 0 && ModNativeDialogApi.CloseAllByOwner(string.Empty) == 0);

					// 合法边界：0 按钮与 4 按钮都接受。
					int zeroButton = ModNativeDialogApi.ReserveHeadlessForTest(new ModNativeDialogSpec());
					check("zero buttons accepted", zeroButton > 0 && ModNativeDialogApi.SlotOfHandleForTest(zeroButton) == (int)Dialogs.DIALOG_MOD_FIRST);
					if (zeroButton > 0)
					{
						ModNativeDialogApi.Close(zeroButton);
					}
					int fourButtons = ModNativeDialogApi.ReserveHeadlessForTest(new ModNativeDialogSpec { ButtonLabels = new[] { "1", "2", "3", "4" } });
					check("four buttons accepted", fourButtons > 0);
					if (fourButtons > 0)
					{
						ModNativeDialogApi.Close(fourButtons);
					}
					check("boundary specs closed", ModNativeDialogApi.OpenCount == 0);
				}

				// ---------- 6) 跨 owner：只从栈顶连续关闭本 owner，不破坏别人的对话框 ----------
				int a1 = ReserveAs(Owner, valid);
				int b1 = ReserveAs(OtherOwner, valid);
				int a2 = ReserveAs(Owner, valid);
				check("cross-owner setup", a1 > 0 && b1 > 0 && a2 > 0 && ModNativeDialogApi.OpenCount == 3
					&& ModNativeDialogApi.SlotOfHandleForTest(a1) == (int)Dialogs.DIALOG_MOD_FIRST
					&& ModNativeDialogApi.SlotOfHandleForTest(b1) == (int)Dialogs.DIALOG_MOD_FIRST + 1
					&& ModNativeDialogApi.SlotOfHandleForTest(a2) == (int)Dialogs.DIALOG_MOD_FIRST + 2);
				check("owner close stops at foreign top", ModNativeDialogApi.CloseAllByOwner(Owner) == 1 && ModNativeDialogApi.OpenCount == 2
					&& !ModNativeDialogApi.IsOpen(a2) && ModNativeDialogApi.IsOpen(b1) && ModNativeDialogApi.IsOpen(a1));
				check("cannot close own dialog under foreign one", !ModNativeDialogApi.Close(a1) && ModNativeDialogApi.IsOpen(a1) && ModNativeDialogApi.OpenCount == 2);
				check("other owner closes its top", ModNativeDialogApi.CloseAllByOwner(OtherOwner) == 1 && ModNativeDialogApi.OpenCount == 1
					&& !ModNativeDialogApi.IsOpen(b1) && ModNativeDialogApi.IsOpen(a1));
				check("remaining top closes", ModNativeDialogApi.Close(a1) && ModNativeDialogApi.OpenCount == 0 && !ModNativeDialogApi.IsOpen(a1));

				// owner 匹配大小写不敏感。
				int upper = ReserveAs(Owner, valid);
				check("owner compare is case-insensitive", ModNativeDialogApi.CloseAllByOwner(Owner.ToUpperInvariant()) == 1
					&& !ModNativeDialogApi.IsOpen(upper) && ModNativeDialogApi.OpenCount == 0);

				// ---------- 7) 外部 KillDialog 清理钩子（NotifyKilled 按槽位释放） ----------
				int k1 = ReserveAs(Owner, valid);
				int k2 = ReserveAs(OtherOwner, valid);
				int k2Slot = ModNativeDialogApi.SlotOfHandleForTest(k2);
				check("notify setup", k1 > 0 && k2 > 0 && k2Slot == (int)Dialogs.DIALOG_MOD_FIRST + 1 && ModNativeDialogApi.OpenCount == 2);
				ModNativeDialogApi.NotifyKilled((Dialogs)k2Slot);
				check("NotifyKilled releases slot and handle", !ModNativeDialogApi.IsOpen(k2) && ModNativeDialogApi.IsOpen(k1) && ModNativeDialogApi.OpenCount == 1);
				ModNativeDialogApi.NotifyKilled(Dialogs.DIALOG_MODDETAIL);
				check("NotifyKilled ignores unrelated dialog ids", ModNativeDialogApi.IsOpen(k1) && ModNativeDialogApi.OpenCount == 1);
				int k3 = ReserveAs(OtherOwner, valid);
				check("killed slot can be reused", k3 > 0 && ModNativeDialogApi.SlotOfHandleForTest(k3) == k2Slot && ModNativeDialogApi.OpenCount == 2);
				ModNativeDialogApi.Close(k3);
				check("remaining owned dialog closes", ModNativeDialogApi.Close(k1) && ModNativeDialogApi.OpenCount == 0);

				// ---------- 8) 原生拖拽边界数学（Dialog.MouseDrag :319-361 镜像） ----------
				int nx, ny, ndx, ndy;
				ModNativeDialogApi.ComputeDrag(210, 150, 380, 180, 800, 480, 100, 100, 130, 120, out nx, out ny, out ndx, out ndy);
				check("drag free move", nx == 240 && ny == 170 && ndx == 100 && ndy == 100);
				ModNativeDialogApi.ComputeDrag(210, 150, 380, 180, 800, 480, 100, 100, 100, 100, out nx, out ny, out ndx, out ndy);
				check("drag zero move", nx == 210 && ny == 150 && ndx == 100 && ndy == 100);
				ModNativeDialogApi.ComputeDrag(10, 10, 380, 180, 800, 480, 100, 100, 50, 50, out nx, out ny, out ndx, out ndy);
				check("drag clamps left/top to -8", nx == -8 && ny == -8 && ndx == 68 && ndy == 68);
				ModNativeDialogApi.ComputeDrag(400, 280, 380, 180, 800, 480, 100, 100, 200, 200, out nx, out ny, out ndx, out ndy);
				// 右下钳制到 manager+8 后，新拖拽锚点 = 旧位置+触点-新位置；y 锚点 172 再被 height-9 钳到 171（镜像 Dialog.cs:359-372）。
				check("drag clamps right/bottom to board+8", nx == 428 && ny == 308 && ndx == 172 && ndy == 171);
				ModNativeDialogApi.ComputeDrag(0, 0, 380, 180, 800, 480, 2, 2, 1, 1, out nx, out ny, out ndx, out ndy);
				check("drag anchor clamps low to 8", nx == -1 && ny == -1 && ndx == 8 && ndy == 8);
				ModNativeDialogApi.ComputeDrag(400, 280, 380, 180, 800, 480, 600, 600, 0, 0, out nx, out ny, out ndx, out ndy);
				check("drag anchor clamps high to size-9", nx == -8 && ny == -8 && ndx == 371 && ndy == 171);
			}
			catch (Exception ex)
			{
				failed++;
				error = ex.GetType().Name + ": " + ex.Message;
			}
			finally
			{
				ModNativeDialogApi.ResetForTest();
			}
			bool ok = failed == 0;
			theReport.AppendLine("原生对话框 API 自检: " + (ok ? "通过" : "失败！") + " (" + passed + " passed, " + failed + " failed)"
				+ (error != null ? " [" + error + "]" : (failed > 0 ? " [failed checks: " + string.Join(", ", failedNames.ToArray()) + "]" : "（保留槽位与 LIFO 清理 / 所有者与参数校验 / 无 App 安全降级 / 原生拖拽边界数学）")));
			return ok;
		}
	}
}
