using System;
using System.Runtime.CompilerServices;
using Lawn.Modding;
using PvZ.Modding.AddAll;

[assembly: AddAllRequiresApi(2, 1)]

namespace ExtraLevels
{
	public static class ExtraLevelsMod
	{
		private static bool sLoaded;
		public static void OnModLoaded(ModInfo theInfo)
		{
			if (sLoaded) return;
			sLoaded = true;
			// 原版选关入口直接启用翻页（每页 6 张）：不再只能横向滚动长列表。
			AddAll.Levels.SetPageSize(ModLevelCategory.MiniGame, 6);
			AddAll.Levels.SetPageSize(ModLevelCategory.IZombie, 6);
			AddAll.Levels.SetPageSize(ModLevelCategory.Vasebreaker, 6);

			// ---------- 新增迷你游戏 ----------
			Register("extra_levels.mini_sunrush", "阳光洪流", ModLevelCategory.MiniGame, 16, delegate(object board)
			{
				ModDebugApi.SetSun(board, 2000);
				ModContentRegistry.PlacePlant(board, 1, 1, 1);
				ModContentRegistry.PlacePlant(board, 0, 2, 1);
				ModContentRegistry.PlacePlant(board, 0, 2, 3);
			});
			Register("extra_levels.mini_peafest", "豌豆狂欢夜", ModLevelCategory.MiniGame, 17, delegate(object board)
			{
				ModDebugApi.SetSun(board, 1500);
				ModContentRegistry.PlacePlant(board, 0, 2, 1);
				ModContentRegistry.PlacePlant(board, 0, 2, 2);
				ModContentRegistry.PlacePlant(board, 0, 2, 3);
				ModContentRegistry.PlacePlant(board, 0, 1, 1);
			});
			Register("extra_levels.mini_twin_sun", "双生花园", ModLevelCategory.MiniGame, 18, delegate(object board)
			{
				ModDebugApi.SetSun(board, 800);
				ModContentRegistry.PlacePlant(board, 1, 0, 1);
				ModContentRegistry.PlacePlant(board, 1, 1, 1);
				ModContentRegistry.PlacePlant(board, 0, 2, 2);
			});

			// ---------- 新增我是僵尸关卡 ----------
			Register("extra_levels.iz_extra_1", "我是僵尸：额外挑战A", ModLevelCategory.IZombie, 60, delegate(object board)
			{
				ModDebugApi.SetSun(board, 500);
				ModContentRegistry.PlacePlant(board, 0, 2, 3);
				ModContentRegistry.PlacePlant(board, 0, 2, 5);
			});
			Register("extra_levels.iz_extra_2", "我是僵尸：额外挑战B", ModLevelCategory.IZombie, 61, delegate(object board)
			{
				ModDebugApi.SetSun(board, 650);
				ModContentRegistry.PlacePlant(board, 0, 2, 2);
				ModContentRegistry.PlacePlant(board, 0, 2, 4);
				ModContentRegistry.PlacePlant(board, 0, 2, 6);
			});

			// ---------- 新增砸罐子关卡 ----------
			Register("extra_levels.vase_extra_1", "砸罐子：额外挑战A", ModLevelCategory.Vasebreaker, 50, delegate(object board)
			{
				ModDebugApi.SetSun(board, 100);
				ModContentRegistry.PlacePlant(board, 0, 2, 2);
			});
			Register("extra_levels.vase_extra_2", "砸罐子：额外挑战B", ModLevelCategory.Vasebreaker, 51, delegate(object board)
			{
				ModDebugApi.SetSun(board, 150);
				ModContentRegistry.PlacePlant(board, 0, 2, 3);
			});

			// ---------- 新增冒险模式关卡（可设置通关奖励植物） ----------
			// 冒险模板必须使用普通白天关卡（1/2/3/4/6/7/8/9 等）；Quickplay5 等是墙果保龄球特殊玩法，
			// 没有普通选卡/种植流程，在其上 OnReady 添加普通植物会导致通关后点击冒险入口崩溃。
			RegisterAdventure("extra_levels.adv_snow_trial", "冒险新篇：寒冰试炼", 1, 5, delegate(object board)
			{
				ModDebugApi.SetSun(board, 300);
				ModContentRegistry.PlacePlant(board, 0, 2, 1);
				ModContentRegistry.PlacePlant(board, 0, 1, 1);
			});
			RegisterAdventure("extra_levels.adv_repeater_trial", "冒险新篇：连发试炼", 2, 7, delegate(object board)
			{
				ModDebugApi.SetSun(board, 350);
				ModContentRegistry.PlacePlant(board, 0, 2, 1);
				ModContentRegistry.PlacePlant(board, 0, 2, 2);
				ModContentRegistry.PlacePlant(board, 1, 2, 4);
			});
			AddAll.Levels.EnableAdventureEntry = true;
			// 自定义入口：不挂在原版四类选关页/翻页里，而是在本 MOD 的菜单功能项直接提供入口（可自定义标签、作用域、需作弊模式与 OnActivate）。
			AddAll.Levels.RegisterCustomEntry("extra_levels.entry_sun", "自定义入口：直接进入阳光洪流", "extra_levels.mini_sunrush", "不走原版选关卡片的自定义起点", ModMenuScope.Menu, false);
			ModMenuRegistry.RegisterItem("extra_levels.launch_adv_snow", "进入自定义冒险：寒冰试炼", delegate { AddAll.Levels.Launch("extra_levels.adv_snow_trial"); });
			ModMenuRegistry.RegisterItem("extra_levels.launch_adv_repeater", "进入自定义冒险：连发试炼", delegate { AddAll.Levels.Launch("extra_levels.adv_repeater_trial"); });
			Console.WriteLine("[extra_levels] 已注册自定义关卡 9 个（迷你游戏3 / 我是僵尸2 / 砸罐子2 / 冒险模式2），三类原版入口已启用每页6张翻页；冒险入口在主线通关后依次进入");
		}

		private static void Register(string id, string name, ModLevelCategory category, int templateMode, Action<object> onReady)
		{
			ModLevelDefinition def = new ModLevelDefinition();
			def.Id = id; def.Name = name; def.Category = category; def.TemplateGameMode = templateMode; def.OnReady = onReady;
			AddAll.Levels.Register(def);
		}

		private static void RegisterAdventure(string id, string name, int adventureTemplateLevel, int rewardPlantSeedType, Action<object> onReady)
		{
			ModLevelDefinition def = new ModLevelDefinition();
			def.Id = id; def.Name = name; def.Category = ModLevelCategory.Adventure; def.AdventureTemplateLevel = adventureTemplateLevel;
			def.RewardPlantSeedType = rewardPlantSeedType; def.OnReady = onReady;
			AddAll.Levels.Register(def);
		}
	}
}
