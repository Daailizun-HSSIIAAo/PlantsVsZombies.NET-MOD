using System;
using System.Collections.Generic;
using System.Linq;
using System.Runtime.CompilerServices;
using System.Text;
using Lawn;
using Sexy;

namespace Lawn.Modding
{
	internal static class ModBoardMenuSelfTest
	{
		private const string Owner = "board_menu_selftest";

		private static void Click(float x, float y) { ModUIApi.HandlePointerMove(x, y); ModUIApi.HandlePointerDown(x, y); ModUIApi.HandlePointerUp(x, y); }

		public static bool Run(StringBuilder theReport)
		{
			int passed = 0, failed = 0;
			int checkIndex = 0;
			Action<bool> expect = ok => { checkIndex++; if (ok) passed++; else { failed++; theReport.AppendLine("[board_menu] FAIL check#" + checkIndex); } };
			bool? prevScene = ModUIApi.TestLevelSceneOverride;
			try
			{
				ModBoardMenuRuntime.ResetForTest();
				ModBoardMenuRuntime.TestBoardOverride = new object();
				ModBoardMenuRuntime.TestPlayableOverride = true;
				ModBoardMenuRuntime.TestAnchorOverride = new ModUIRect(110, 420, 88, 34);
				ModUIApi.TestLevelSceneOverride = true;

				int actionCalls = 0, subButtonCalls = 0, choiceValue = -1, customDraws = 0;
				float sliderValue = -1f;
				bool toggleValue = true, subPanelBuilt = false;
				ModBoardMenuEntry action, toggle, choice, slider, submenu, custom;
				using (ModContext.Activate(new ModOwner(Owner, "BoardMenuSelfTest", typeof(ModBoardMenuSelfTest).Assembly)))
				{
					action = ModBoardMenuApi.RegisterAction("selftest_action", "执行动作", delegate { actionCalls++; }, "A", 0);
					toggle = ModBoardMenuApi.RegisterToggle("selftest_toggle", "开关", true, delegate(bool v) { toggleValue = v; }, "T", 1);
					choice = ModBoardMenuApi.RegisterChoice("selftest_choice", "选择", new[] { "甲", "乙", "丙" }, 1, delegate(int i) { choiceValue = i; }, "C", 2);
					slider = ModBoardMenuApi.RegisterSlider("selftest_slider", "滑块", 0f, 10f, 3f, 1f, delegate(float v) { sliderValue = v; }, "S", 3);
					submenu = ModBoardMenuApi.RegisterPanel("selftest_sub", "配置", delegate(ModBoardMenuPanel p)
					{
						subPanelBuilt = true;
						p.AddButton("面板按钮", delegate { subButtonCalls++; });
						p.AddToggle("面板开关", false);
					}, 300, 180, "P", 4);
					custom = ModBoardMenuApi.Register(new ModBoardMenuEntry
					{
						Id = "selftest_custom", Text = "自定义按钮", Kind = ModBoardMenuEntryKind.Custom, Order = 5, Glyph = "X",
						CustomDraw = delegate(ModDrawContext dc, ModBoardMenuRowContext rc) { customDraws++; }
					});
				}
				ModBoardMenuEntry[] all = ModBoardMenuApi.GetEntries();
				ModBoardMenuEntry[] own = all.Where(e => e != null && e.OwnerId == Owner).ToArray();
				expect(own.Length == 6 && own[0].Id == "selftest_action" && own[5].Id == "selftest_custom" && action.OwnerId == Owner && action.Kind == ModBoardMenuEntryKind.Action);

				bool opened = ModBoardMenuApi.Open();
				ModUIRect listRect = ModBoardMenuApi.GetListRect();
				ModPanel listPanel = ModUIApi.GetPanels().FirstOrDefault(p => p != null && p.Id == "board_menu_list");
				expect(opened && listPanel != null && listRect.Height == ModBoardMenuRuntime.MaxVisibleRows * ModBoardMenuRuntime.RowHeight + 8 && listRect.Width == 236 && ModBoardMenuApi.IsOpen);

				// 滚轮 + 拖动滑动：6 项时可视高度 3 行，内容高度 6 行。
				ModUIApi.HandlePointerMove(listRect.X + 40, listRect.Y + 20);
				bool wheelHandled = ModUIApi.HandleWheel(-1);
				int afterWheel = ModBoardMenuRuntime.ScrollOffsetForTest;
				ModUIApi.HandlePointerMove(listRect.X + 40, listRect.Y + 70);
				ModUIApi.HandlePointerDown(listRect.X + 40, listRect.Y + 70);
				ModUIApi.HandlePointerMove(listRect.X + 40, listRect.Y + 35);
				ModUIApi.HandlePointerUp(listRect.X + 40, listRect.Y + 35);
				int afterDrag = ModBoardMenuRuntime.ScrollOffsetForTest;
				expect(wheelHandled && afterWheel == ModBoardMenuRuntime.RowHeight && afterDrag > afterWheel && customDraws == 0);

				ModBoardMenuApi.Close();
				expect(!ModBoardMenuApi.IsOpen && ModBoardMenuApi.GetListRect().Width == 0);

				// Action：点击后关闭菜单并调用 OnInvoke。
				expect(ModBoardMenuApi.Open());
				listRect = ModBoardMenuApi.GetListRect();
				Click(listRect.X + 80, listRect.Y + 4 + 17);
				expect(actionCalls == 1 && !ModBoardMenuApi.IsOpen);

				// Toggle：点击打开右侧关联面板，并由复选框修改状态。
				expect(ModBoardMenuApi.Open());
				listRect = ModBoardMenuApi.GetListRect();
				Click(listRect.X + 80, listRect.Y + 4 + 34 + 17);
				ModUIRect secRect = ModBoardMenuApi.GetSecondaryRect();
				ModPanel secPanel = ModUIApi.GetPanels().FirstOrDefault(p => p != null && p.Id == "board_menu_panel");
				bool rightOfList = secRect.Width > 0 && secRect.X >= listRect.Right + 4 && secRect.X + secRect.Width <= 800;
				expect(ModBoardMenuApi.IsOpen && secPanel != null && secPanel.Owner == Owner && secPanel.Spec.Title == "开关" && rightOfList);
				if (secPanel != null)
				{
					Click(secPanel.Rect.X + 24, secPanel.Rect.Y + 42 + 16);
				}
				expect(toggleValue == false && toggle.Checked == false);

				// 点击二级面板外部只关二级，列表保留。
				Click(790, 10);
				expect(ModBoardMenuApi.IsOpen && ModBoardMenuApi.GetSecondaryRect().Width == 0);

				// Choice：右侧面板下拉点击循环。
				listRect = ModBoardMenuApi.GetListRect();
				Click(listRect.X + 80, listRect.Y + 4 + 2 * 34 + 17);
				secPanel = ModUIApi.GetPanels().FirstOrDefault(p => p != null && p.Id == "board_menu_panel");
				expect(secPanel != null && secPanel.Spec.Title == "选择");
				if (secPanel != null) Click(secPanel.Rect.X + 100, secPanel.Rect.Y + 42 + 17);
				expect(choiceValue == 2 && choice.ChoiceIndex == 2);
				ModBoardMenuApi.CloseSecondaryPanel();
				expect(ModBoardMenuApi.IsOpen);

				// 向下滚动 2 行后，第 4/5 个条目进入 3 行视口。
				ModUIApi.HandlePointerMove(listRect.X + 40, listRect.Y + 20);
				ModUIApi.HandleWheel(-1);
				ModUIApi.HandleWheel(-1);
				int scroll2 = ModBoardMenuRuntime.ScrollOffsetForTest;
				int row3Y = listRect.Y + 4 - scroll2 + 3 * ModBoardMenuRuntime.RowHeight + 17;

				// Slider：右侧面板拖动/点击写入值。
				Click(listRect.X + 80, row3Y);
				secPanel = ModUIApi.GetPanels().FirstOrDefault(p => p != null && p.Id == "board_menu_panel");
				expect(secPanel != null && secPanel.Spec.Title == "滑块");
				if (secPanel != null)
				{
					int sx = secPanel.Rect.X + 12, sw = secPanel.Rect.Width - 24, sy = secPanel.Rect.Y + 42;
					ModUIApi.HandlePointerMove(sx + sw - 8, sy + 17);
					ModUIApi.HandlePointerDown(sx + sw - 8, sy + 17);
					ModUIApi.HandlePointerUp(sx + sw - 8, sy + 17);
				}
				expect(sliderValue >= 9.9f && Math.Abs(slider.Value - 10f) < 0.01f);
				ModBoardMenuApi.CloseSecondaryPanel();

				// Submenu：右侧面板由 BuildPanel 构建，按钮可点击。
				int row4Y = listRect.Y + 4 - scroll2 + 4 * ModBoardMenuRuntime.RowHeight + 17;
				Click(listRect.X + 80, row4Y);
				secPanel = ModUIApi.GetPanels().FirstOrDefault(p => p != null && p.Id == "board_menu_panel");
				expect(ModBoardMenuApi.IsOpen && subPanelBuilt && secPanel != null && secPanel.Spec.Title == "配置" && secPanel.Rect.Width == 300);
				if (secPanel != null) Click(secPanel.Rect.X + 80, secPanel.Rect.Y + 42 + 17);
				expect(subButtonCalls == 1);
				ModBoardMenuApi.Close();
				expect(!ModBoardMenuApi.IsOpen);

				// 单条目时高度只占 1 行。
				ModBoardMenuApi.RemoveByOwner(Owner);
				expect(ModBoardMenuApi.GetEntries().All(e => e == null || e.OwnerId != Owner));
				using (ModContext.Activate(new ModOwner(Owner, "BoardMenuSelfTest", typeof(ModBoardMenuSelfTest).Assembly)))
					ModBoardMenuApi.RegisterAction("selftest_single", "唯一按钮", delegate { }, null, 0);
				ModBoardMenuRuntime.TestAnchorOverride = new ModUIRect(110, 420, 88, 34);
				expect(ModBoardMenuApi.Open() && ModBoardMenuApi.GetListRect().Height == ModBoardMenuRuntime.RowHeight + 8);
				ModBoardMenuApi.Close();

				// 清理与 Owner 级删除。
				expect(ModBoardMenuApi.RemoveByOwner(Owner) == 1 && ModBoardMenuApi.GetEntries().All(e => e == null || e.OwnerId != Owner) && !ModBoardMenuApi.IsOpen);
			}
			catch (Exception ex)
			{
				failed++;
				theReport.AppendLine("[board_menu] exception: " + ex.Message);
			}
			finally
			{
				try { ModBoardMenuApi.RemoveByOwner(Owner); } catch { }
				try { ModBoardMenuRuntime.ResetForTest(); } catch { }
				ModUIApi.TestLevelSceneOverride = prevScene;
			}
			theReport.AppendLine("Board 内功能菜单 API 自检: " + (failed == 0 ? "通过" : "失败") + " (" + passed + " passed, " + failed + " failed)（菜单项/多种按钮形式 / 3 行高度上限与滚轮拖动 / 二级右侧面板 / 动作与内外关闭 / Owner 清理）");
			return failed == 0;
		}
	}
}
