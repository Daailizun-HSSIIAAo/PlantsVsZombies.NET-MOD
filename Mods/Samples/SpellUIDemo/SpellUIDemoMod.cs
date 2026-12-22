using System;
using Lawn;
using Lawn.Modding;
using Sexy;

namespace SpellUIDemo
{
	public static class SpellUIDemoMod
	{
		private static ModPanel sPanel;
		private static string sLastAim = "-";
		public static void OnModLoaded(ModInfo theInfo)
		{
			ModUIApi.RegisterTheme(new ModUITheme { Id = "spell_blue", Name = "Spell Blue", Accent = new SexyColor(86, 176, 224), PanelBackground = new SexyColor(22, 34, 52, 246), PanelTitle = new SexyColor(150, 226, 255) });
			ModUIApi.SetTheme("spell_ui_demo:spell_blue");
			ModKeyBinding b = ModUIApi.RegisterKeyBinding(new ModKeyBindingSpec { Id = "toggle_spells", KeyCode = 'B', Priority = 20, Description = "法术面板", Callback = delegate { Toggle(); return true; } });
			ModMenuRegistry.RegisterItem("spell_ui_demo.open", "法术面板演示（拖拽/自绘/主题）", Toggle, ModMenuScope.Menu);
		}
		public static void OnModUnloading(ModInfo theInfo) { if (sPanel != null) { sPanel.Close(); sPanel = null; } }
		private static void Toggle()
		{
			if (sPanel != null && ModUIApi.IsPanelAlive(sPanel.Handle)) { sPanel.Visible = !sPanel.Visible; return; }
			sPanel = ModUIApi.AddPanel(new ModPanelSpec { Id = "spells", Title = "法术书 — 拖动火球到场上", X = 60, Y = 40, Width = 360, Height = 190, Modal = true, PauseGame = true, Lifecycle = ModUILifecycle.Persistent, OnDraw = delegate(ModPanel p, ModDrawContext d) { ModDrawApi.DrawText("最近目标: " + sLastAim, p.Rect.X + 16, p.Rect.Y + 150, new SexyColor(180, 220, 235)); } });
			ModUIWidgets.AddButton(sPanel.Handle, new ModButtonSpec { X = 16, Y = 48, Width = 104, Height = 34, Text = "关闭 [Esc]", WantsFocus = true, OnClick = delegate { sPanel.Visible = false; } });
			ModUIWidgets.AddButton(sPanel.Handle, new ModButtonSpec { X = 16, Y = 90, Width = 104, Height = 34, Text = "自动瞄准", Tooltip = "开关示例", Toggle = true });
			ModCustomWidget fire = ModUIApi.AddCustomWidget(sPanel.Handle, new ModCustomWidget
			{
				Id = "fireball", Rect = new ModUIRect(180, 48, 72, 72), Focusable = true, Draggable = true, Data = "fireball", Tooltip = "按住拖到棋盘上释放",
				OnDraw = delegate(ModCustomWidget w, ModDrawContext d)
				{
					ModUIPaint.RoundedRect(w.Rect, 10, w.IsPressed ? new SexyColor(240, 108, 48) : new SexyColor(178, 68, 38));
					ModUIPaint.RoundedOutline(w.Rect, 10, w.IsHovered ? new SexyColor(255, 232, 150) : new SexyColor(236, 154, 90), 2);
					ModUIPaint.Circle(w.Rect.X + 36, w.Rect.Y + 36, 18, new SexyColor(255, 190, 70));
				},
				OnDragEnd = delegate(ModCustomWidget w, ModUIPointerEvent e)
				{
					ModUIWorldPoint hit = ModUIApi.PointerHitTest(e.X, e.Y);
					sLastAim = hit.Valid ? ("行 " + (hit.Row + 1) + " 列 " + (hit.Col + 1)) : "棋盘外";
					// 真实 MOD 在此按 hit.Row/hit.Col 或 hit.X/Y 生成法术效果。
				}
			});
		}
	}
}
