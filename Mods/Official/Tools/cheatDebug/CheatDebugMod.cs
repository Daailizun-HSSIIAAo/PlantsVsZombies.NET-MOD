// ============================================================================
// 官方外置调试/作弊 MOD（id: cheat_debug）
// 所有策略与菜单/配置均在本 MOD 程序集内；通过通用 ModDebugApi 操作游戏状态。
// 除「开启作弊模式」本身外，其余功能注册时要求已勾选原版作弊模式。
// ============================================================================
using System;
using Lawn.Modding;

namespace CheatDebug
{
	public static class CheatDebugMod
	{
		private static bool sLoaded;
		private static bool sInfiniteCoins;
		private static bool sInfiniteSun;
		private static bool sBackgroundRun;
		private static bool sAutoCollect;
		private static int sSpeedMultiplier = 1;
		private static readonly int[] sSpeedValues = new int[] { 1, 2, 4, 8, 20 };

		public static void OnModLoaded(ModInfo theInfo)
		{
			if (sLoaded) return;
			sLoaded = true;
			ModConfigItem coins = ModConfigRegistry.RegisterToggle("cheat_debug.infinite_coins", "无限金币(保持99999)", false, delegate(bool on)
			{
				sInfiniteCoins = on;
				if (on) ModDebugApi.SetCoins(99999);
				Console.WriteLine("[cheat_debug] 无限金币=" + (on ? "开" : "关"));
			}, true);
			sInfiniteCoins = coins.BoolValue;
			ModConfigItem sun = ModConfigRegistry.RegisterToggle("cheat_debug.infinite_sun", "无限阳光(关卡内保持9990)", false, delegate(bool on)
			{
				sInfiniteSun = on;
				if (on && ModDebugApi.CurrentBoard != null) ModDebugApi.SetSun(ModDebugApi.CurrentBoard, 9990);
				Console.WriteLine("[cheat_debug] 无限阳光=" + (on ? "开" : "关"));
			}, true);
			sInfiniteSun = sun.BoolValue;
			ModConfigItem background = ModConfigRegistry.RegisterToggle("cheat_debug.background_run", "后台运行(失焦继续，手动暂停仍有效)", false, delegate(bool on)
			{
				sBackgroundRun = on;
				ModDebugApi.SetPreventPause(on && ModDebugApi.IsCheatModeEnabled());
				Console.WriteLine("[cheat_debug] 后台运行=" + (on ? "开" : "关"));
			}, true);
			sBackgroundRun = background.BoolValue;
			ModConfigItem collect = ModConfigRegistry.RegisterToggle("cheat_debug.auto_collect", "自动收集(阳光/金币)", false, delegate(bool on)
			{
				sAutoCollect = on;
				Console.WriteLine("[cheat_debug] 自动收集=" + (on ? "开" : "关"));
			}, true);
			sAutoCollect = collect.BoolValue;
			ModConfigItem speed = ModConfigRegistry.RegisterChoice("cheat_debug.speed", "关卡加速(逻辑倍速)", new string[] { "1x", "2x", "4x", "8x", "20x" }, 0, delegate(int idx)
			{
				sSpeedMultiplier = sSpeedValues[Math.Max(0, Math.Min(sSpeedValues.Length - 1, idx))];
				ModDebugApi.SpeedMultiplier = ModDebugApi.IsCheatModeEnabled() ? sSpeedMultiplier : 1;
				Console.WriteLine("[cheat_debug] 关卡加速=" + sSpeedMultiplier + "x");
			}, true);
			sSpeedMultiplier = sSpeedValues[Math.Max(0, Math.Min(sSpeedValues.Length - 1, speed.IntValue))];
			ModDebugApi.SetPreventPause(sBackgroundRun && ModDebugApi.IsCheatModeEnabled());
			ModDebugApi.SpeedMultiplier = ModDebugApi.IsCheatModeEnabled() ? sSpeedMultiplier : 1;

			ModMenuRegistry.RegisterItem("cheat_debug.enable_mode", "开启作弊模式(等同原版选项)", delegate
			{
				ModDebugApi.SetCheatMode(true);
				Console.WriteLine("[cheat_debug] 已开启原版作弊模式");
			}, ModMenuScope.Menu, false);
			ModMenuRegistry.RegisterItem("cheat_debug.win_level", "一键通关当前关卡", delegate
			{
				object board = ModDebugApi.CurrentBoard;
				bool ok = board != null && ModDebugApi.WinLevel(board);
				Console.WriteLine("[cheat_debug] 一键通关：" + (ok ? "已标记完成，等待原版结算" : "当前无进行中的关卡"));
			}, ModMenuScope.InGame, true);
			ModMenuRegistry.RegisterItem("cheat_debug.clear_zombies", "清空全场僵尸", delegate
			{
				object board = ModDebugApi.CurrentBoard;
				int n = board != null ? ModDebugApi.KillAllZombies(board) : 0;
				Console.WriteLine("[cheat_debug] 清空僵尸：" + n + " 只");
			}, ModMenuScope.InGame, true);
			ModMenuRegistry.RegisterItem("cheat_debug.max_coins", "金币拉满(99999)", delegate
			{
				ModDebugApi.SetCoins(99999);
				Console.WriteLine("[cheat_debug] 金币已设为99999");
			}, ModMenuScope.Menu, true);
			ModMenuRegistry.RegisterItem("cheat_debug.unlock_shop", "解锁全部商店物品与模式", delegate
			{
				int n = ModDebugApi.UnlockAllShopItems();
				Console.WriteLine("[cheat_debug] 已解锁商店购买项=" + n + "、小游戏与解谜入口");
			}, ModMenuScope.Menu, true);
			ModMenuRegistry.RegisterItem("cheat_debug.adventure_complete", "一键通关冒险模式(获得银向日葵)", delegate
			{
				bool ok = ModDebugApi.CompleteAdventureMode();
				Console.WriteLine("[cheat_debug] 一键通关冒险模式：" + (ok ? "已设置首通(银向日葵阶段)并解锁模式入口" : "失败"));
			}, ModMenuScope.Menu, true);
			ModMenuRegistry.RegisterItem("cheat_debug.all_minigames", "一键通过全部小游戏模式", delegate
			{
				int n = ModDebugApi.CompleteAllMiniGames();
				Console.WriteLine("[cheat_debug] 一键通过小游戏模式：已标记 " + n + " 项挑战记录");
			}, ModMenuScope.Menu, true);
			ModEvents.UpdateFrame += OnUpdateFrame;
			ModLevelEventApi.LevelStarted += OnLevelStarted;
			Console.WriteLine("[cheat_debug] 已加载：含冒险首通/全小游戏/一键通关/清怪/金币/解锁商店；配置含无限金币/阳光/后台运行/自动收集/关卡加速（均需先勾选作弊模式）");
		}

		private static void OnLevelStarted(object theSender, ModBoardEventArgs theArgs)
		{
			if (sInfiniteSun && ModDebugApi.IsCheatModeEnabled() && theArgs != null && theArgs.Board != null)
			{
				ModDebugApi.SetSun(theArgs.Board, 9990);
			}
		}

		/// <summary>禁用/热重载/卸载时自动清理进程级调试策略，不能依赖 UpdateFrame 再复位。</summary>
		public static void OnModUnloading(ModInfo theInfo)
		{
			ModDebugApi.SetPreventPause(false);
			ModDebugApi.SpeedMultiplier = 1;
			sBackgroundRun = false;
			sSpeedMultiplier = 1;
			sInfiniteCoins = false;
			sInfiniteSun = false;
			sAutoCollect = false;
			sLoaded = false;
		}

		private static void OnUpdateFrame(object theSender, ModFrameEventArgs theArgs)
		{
			if (!ModDebugApi.IsCheatModeEnabled())
			{
				ModDebugApi.SetPreventPause(false);
				ModDebugApi.SpeedMultiplier = 1;
				return;
			}
			ModDebugApi.SetPreventPause(sBackgroundRun);
			ModDebugApi.SpeedMultiplier = sSpeedMultiplier;
			if (sInfiniteCoins && ModDebugApi.GetCoins() != 99999) ModDebugApi.SetCoins(99999);
			if (sInfiniteSun)
			{
				object board = ModDebugApi.CurrentBoard;
				if (board != null && ModDebugApi.GetSun(board) < 9990) ModDebugApi.SetSun(board, 9990);
			}
			if (sAutoCollect)
			{
				object board = ModDebugApi.CurrentBoard;
				if (board != null) ModDebugApi.CollectAllCoins(board);
			}
		}
	}
}
