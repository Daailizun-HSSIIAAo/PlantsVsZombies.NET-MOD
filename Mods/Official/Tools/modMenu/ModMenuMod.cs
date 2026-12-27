// ============================================================================
// modMenu —— 官方外置 MOD：MOD 菜单项注册与控制面板桥接
//
// 交互（已适配手机）：
//   * 通过宿主 ModOptionsMenuApi 在原版选项/暂停菜单里注册「MOD 菜单」石头按钮，点击即可打开；
//     未安装本 MOD 时宿主不会出现任何 MOD 菜单入口；
//   * 面板本体是游戏侧原版风格对话框（LawnDialog 底板 + LawnStoneButton 按钮），
//     支持触屏/鼠标直接点击各项，无需 F9；
//   * 桌面端仍保留 F9 作为可选快捷键（仅发出打开请求，不参与面板绘制）。
//
// 本 MOD 负责注册自己的原版选项入口与官方菜单项（热重载已修改的 MOD），其它 MOD 通过游戏侧
// Lawn.Modding.ModMenuRegistry.RegisterItem 注册自己的菜单项。
// ============================================================================
using System;
using Lawn;
using Lawn.Modding;
using Sexy;

namespace modMenu
{
	public static class ModMenuMod
	{
		private static bool sSubscribed;

		public static void OnModLoaded(ModInfo theInfo)
		{
			if (sSubscribed)
			{
				return;
			}
			sSubscribed = true;
			ModMenuRegistry.CloseHandler = OnCloseMenu;
			ModMenuRegistry.OpenHandler = OnOpenMenu;
			ModMenuRegistry.OpenDetailHandler = OnOpenDetail;
			ModEvents.KeyPressed += OnKeyPressed;
			ModOptionsMenuApi.RegisterButton("modmenu.open", "MOD 菜单", OnOptionsModMenuButton, ModOptionsButtonScope.All, 100);
			ModMenuRegistry.RegisterItem("modmenu.reload_changed", "热重载所有 MOD", delegate
			{
				int ok = ModHotReloader.ReloadAllLoadedMods();
				Console.WriteLine("[modMenu] 热重载完成：" + ok + "/" + ModLoader.LoadedMods.Count + " 成功");
			});
			Console.WriteLine("[modMenu] 已加载：已注册原版选项菜单「MOD 菜单」按钮，点击即可打开面板");
		}

		public static void OnModUnloading(ModInfo theInfo)
		{
			// 只在桥接槽仍指向本 MOD 回调时清空，避免误清后来接管的其他实现。
			if (object.Equals(ModMenuRegistry.OpenHandler, (Action)OnOpenMenu)) ModMenuRegistry.OpenHandler = null;
			if (object.Equals(ModMenuRegistry.CloseHandler, (Action)OnCloseMenu)) ModMenuRegistry.CloseHandler = null;
			if (object.Equals(ModMenuRegistry.OpenDetailHandler, (Action<string>)OnOpenDetail)) ModMenuRegistry.OpenDetailHandler = null;
			ModEvents.KeyPressed -= OnKeyPressed;
			ModOptionsMenuApi.UnregisterButton("modmenu.open");
			sSubscribed = false;
		}

		private static void OnOptionsModMenuButton()
		{
			LawnApp app = GetApp();
			if (app == null) return;
			app.KillNewOptionsDialog();
			app.DoModMenu();
		}

		private static void OnKeyPressed(object theSender, ModKeyEventArgs theArgs)
		{
			if (theArgs.KeyCode == (int)KeyCode.KEYCODE_F9)
			{
				ModMenuRegistry.RequestOpen();
				theArgs.Handled = true;
			}
		}

		private static LawnApp GetApp()
		{
			return GlobalStaticVars.gSexyAppBase as LawnApp;
		}

		private static void OnOpenMenu()
		{
			LawnApp app = GetApp();
			if (app == null || app.GetDialog(Dialogs.DIALOG_MODMENU) != null) return;
			app.FinishModelessDialogs();
			ModMenuDialog dialog = new ModMenuDialog(app);
			int width = (int)Constants.InvertAndScale(500f);
			int height = dialog.GetPreferredHeight(width);
			LawnApp.CenterDialog(dialog, width, height);
			app.AddDialog(Dialogs.DIALOG_MODMENU, dialog);
			app.mWidgetManager.SetFocus(dialog);
			ModMenuRegistry.IsOpen = true;
		}

		private static void OnCloseMenu()
		{
			ModMenuRegistry.IsOpen = false;
			ModMenuRegistry.ClearOpenRequest();
			// 让正在进行的 IME 搜索输入随面板关闭一起结束（原 ModPanelDialog 没有 IME 钩子时这里是无害的）。
			Lawn.Modding.ModTextInputApi.Stop();
		}

		private static void OnOpenDetail(string theModId)
		{
			LawnApp app = GetApp();
			if (app == null || app.GetDialog(Dialogs.DIALOG_MODDETAIL) != null) return;
			ModInfo mod = null;
			foreach (ModInfo candidate in ModLoader.LoadedMods)
			{
				if (string.Equals(candidate.Id, theModId, StringComparison.OrdinalIgnoreCase)) { mod = candidate; break; }
			}
			if (mod == null) return;
			ModDetailDialog dialog = new ModDetailDialog(app, mod);
			int width = (int)Constants.InvertAndScale(500f);
			int height = dialog.GetPreferredHeight(width);
			LawnApp.CenterDialog(dialog, width, height);
			app.AddDialog(Dialogs.DIALOG_MODDETAIL, dialog);
			app.mWidgetManager.SetFocus(dialog);
		}
	}
}
