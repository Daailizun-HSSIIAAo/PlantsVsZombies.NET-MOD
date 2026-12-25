// ============================================================================
// 官方外置 MOD「精英与多形态」（id: elite_forms）
//
// 纯事件 + 游戏侧 ModContentRegistry 公共 API，不引用任何游戏 internal 类型。
//   1. 精英怪注册：调用 ModContentRegistry.RegisterZombieArchetype 注册带「精英点数」
//      的僵尸原型（基于原版僵尸 + 生命/速度修正 + 可选远程子弹）。出现机制暂不固定，
//      当前可通过 MOD 菜单手动召唤用于测试与展示；后续可按 ElitePoints 设计点数编排。
//   2. 植物多形态：注册新植物「百变星卉」并为其登记 4 个形态：
//        · 暖阳形态：每 1500 tick 产 50 阳光（原版向日葵为 2500 tick）
//        · 连珠形态：每 90 tick 三连发星辉连弹（24 伤害 ×3）
//        · 霜华形态：每 150 tick 发射霜月冰弹（45 伤害并冰冻减速），切换消耗 25 阳光
//        · 磐石形态：2000 生命壁垒，切换消耗 50 阳光
//      长按场上的百变星卉即可循环切换形态，冷却与阳光消耗由形态定义驱动。
// ============================================================================
using System;
using System.IO;
using System.Runtime.CompilerServices;
using Lawn.Modding;
using PvZ.Modding.AddAll;

[assembly: AddAllRequiresApi(2, 1)]

namespace EliteForms
{
	public static class EliteFormsMod
	{
		private static bool sLoaded;
		private static string sLogPath;
		private static int sEliteSporeId = -1;
		private static int sEliteRunnerId = -1;
		private static int sEliteSummonerId = -1;
		private static int sSummonMinionId = -1;
		private static int sVersatileSeed = -1;
		private static object sCurrentBoard;


		public static void OnModLoaded(ModInfo theInfo)
		{
			if (sLoaded) return;
			sLoaded = true;
			string modsRoot = ModLoader.ModsDirectory;
			if (string.IsNullOrEmpty(modsRoot)) modsRoot = Path.Combine(AppDomain.CurrentDomain.BaseDirectory, "Mods");
			sLogPath = Path.Combine(modsRoot, theInfo != null ? theInfo.Id : "elite_forms", "elite_forms_log.txt");

			// ---------- 精英怪专属子弹 ----------
			ModProjectileDefinition barrage = new ModProjectileDefinition();
			barrage.Id = "elite_forms.spore_barrage";
			barrage.Name = "精英孢子弹";
			barrage.VisualType = 7;
			barrage.Damage = 40;
			barrage.FromZombie = true;
			barrage.TintR = 235;
			barrage.TintG = 130;
			barrage.TintB = 255;
			int barrageType = ModContentRegistry.RegisterProjectile(barrage);

			// ---------- 精英怪：孢子统领（3 点） ----------
			ModZombieArchetypeDefinition spore = new ModZombieArchetypeDefinition();
			spore.Id = "elite_forms.elite_spore_lord";
			spore.Name = "精英·孢子统领";
			spore.BaseZombieType = 0; // ZOMBIE_NORMAL
			spore.ElitePoints = 3;
			spore.HealthScale = 2.5f;
			spore.BonusHealth = 200;
			spore.SpeedScale = 1.12f;
			spore.ProjectileType = barrageType;
			spore.ShootInterval = 180;
			spore.Behaviour = new PeriodicProjectileBehaviour(barrageType, 180, -10, 18);
			spore.TintR = 255;
			spore.TintG = 190;
			spore.TintB = 120;
			spore.Description = "3 点精英：厚血、略快，每 3 秒发射 40 伤害精英孢子弹";
			sEliteSporeId = ModContentRegistry.RegisterZombieArchetype(spore);

			// ---------- 精英怪：疾行铁桶（2 点） ----------
			ModZombieArchetypeDefinition runner = new ModZombieArchetypeDefinition();
			runner.Id = "elite_forms.elite_runner_bucket";
			runner.Name = "精英·疾行铁桶";
			runner.BaseZombieType = 4; // ZOMBIE_PAIL
			runner.ElitePoints = 2;
			runner.HealthScale = 1.8f;
			runner.SpeedScale = 1.55f;
			runner.TintR = 255;
			runner.TintG = 160;
			runner.TintB = 140;
			runner.Description = "2 点精英：铁桶底子，生命 ×1.8、速度 ×1.55";
			sEliteRunnerId = ModContentRegistry.RegisterZombieArchetype(runner);

			// ---------- 精英怪：唤尸者（4 点，行为类驱动：周期在自身当前位置召唤仆从） ----------
			ModZombieArchetypeDefinition minion = new ModZombieArchetypeDefinition();
			minion.Id = "elite_forms.summoned_spore_minion";
			minion.Name = "被召唤的孢子仆从";
			minion.BaseZombieType = 0; // ZOMBIE_NORMAL
			minion.ElitePoints = 0;
			minion.HealthScale = 0.6f; // 约 162 生命
			minion.SpeedScale = 0.9f;
			minion.TintR = 190; minion.TintG = 150; minion.TintB = 255;
			minion.Description = "唤尸者召唤出的紫色仆从（不计精英点数，受同时存活上限约束）";
			sSummonMinionId = ModContentRegistry.RegisterZombieArchetype(minion);

			ModZombieArchetypeDefinition summoner = new ModZombieArchetypeDefinition();
			summoner.Id = "elite_forms.elite_summoner";
			summoner.Name = "精英·唤尸者";
			summoner.BaseZombieType = 0;
			summoner.ElitePoints = 4;
			summoner.HealthScale = 3.2f;
			summoner.BonusHealth = 150; // 270*3.2+150 = 1014
			summoner.SpeedScale = 0.78f;
			summoner.TintR = 205; summoner.TintG = 150; summoner.TintB = 255;
			summoner.Behaviour = new PeriodicSummonBehaviour(sSummonMinionId, 240, 3, 120, WriteLog);
			summoner.Description = "4 点精英：每 240 tick 在自身当前位置召唤一只紫色孢子仆从（同时最多 3 只）；单次受伤封顶 120；死亡触发 OnDeath 日志";
			sEliteSummonerId = ModContentRegistry.RegisterZombieArchetype(summoner);

			// ---------- 多形态植物专属子弹 ----------
			ModProjectileDefinition starBurst = new ModProjectileDefinition();
			starBurst.Id = "elite_forms.star_burst";
			starBurst.Name = "星辉连弹";
			starBurst.VisualType = 7;
			starBurst.Damage = 24;
			starBurst.FromZombie = false;
			starBurst.TintR = 255;
			starBurst.TintG = 230;
			starBurst.TintB = 100;
			int starBurstType = ModContentRegistry.RegisterProjectile(starBurst);

			ModProjectileDefinition frostMoon = new ModProjectileDefinition();
			frostMoon.Id = "elite_forms.frost_moon";
			frostMoon.Name = "霜月冰弹";
			frostMoon.VisualType = 7;
			frostMoon.Damage = 45;
			frostMoon.FromZombie = false;
			frostMoon.Chill = true;
			frostMoon.TintR = 150;
			frostMoon.TintG = 222;
			frostMoon.TintB = 255;
			int frostMoonType = ModContentRegistry.RegisterProjectile(frostMoon);

			// ---------- 多形态植物：百变星卉 ----------
			ModPlantDefinition versatile = new ModPlantDefinition();
			versatile.Id = "elite_forms.versatile_bloom";
			versatile.Name = "百变星卉";
			versatile.VisualSeedType = 7; // 双发射手系美术（带头部动画）
			versatile.Cost = 150;
			versatile.RefreshTime = 600;
			versatile.MaxHealth = 300;
			versatile.AlwaysAvailable = true;
			sVersatileSeed = ModContentRegistry.RegisterPlant(versatile);

			ModPlantFormDefinition sunForm = new ModPlantFormDefinition();
			sunForm.Name = "暖阳形态";
			sunForm.Mechanic = "阳光生产：每 1500 tick 产 50 阳光";
			sunForm.SunProduction = 50;
			sunForm.SunInterval = 1500;
			sunForm.AttackInterval = 0;
			sunForm.ProjectileType = -1;
			sunForm.MaxHealth = 300;
			sunForm.SwitchCooldown = 0;
			sunForm.SwitchSunCost = 0;
			sunForm.TintR = 255; sunForm.TintG = 238; sunForm.TintB = 150;

			ModPlantFormDefinition rapidForm = new ModPlantFormDefinition();
			rapidForm.Name = "连珠形态";
			rapidForm.Mechanic = "高速三连射：每 90 tick 发射 3 枚 24 伤害星辉连弹";
			rapidForm.SunProduction = 0;
			rapidForm.AttackInterval = 90;
			rapidForm.ShotsPerAttack = 3;
			rapidForm.ProjectileType = starBurstType;
			rapidForm.MaxHealth = 300;
			rapidForm.SwitchCooldown = 300; // 5 秒后再可切换
			rapidForm.SwitchSunCost = 0;
			rapidForm.TintR = 150; rapidForm.TintG = 255; rapidForm.TintB = 160;

			ModPlantFormDefinition frostForm = new ModPlantFormDefinition();
			frostForm.Name = "霜华形态";
			frostForm.Mechanic = "冰霜减速弹：每 150 tick 发射 45 伤害并冰冻减速，切换消耗 25 阳光";
			frostForm.SunProduction = 0;
			frostForm.AttackInterval = 150;
			frostForm.ShotsPerAttack = 1;
			frostForm.ProjectileType = frostMoonType;
			frostForm.MaxHealth = 450;
			frostForm.SwitchCooldown = 450;
			frostForm.SwitchSunCost = 25;
			frostForm.TintR = 150; frostForm.TintG = 222; frostForm.TintB = 255;

			ModPlantFormDefinition wallForm = new ModPlantFormDefinition();
			wallForm.Name = "磐石形态";
			wallForm.Mechanic = "磐石壁垒：2000 生命，切换消耗 50 阳光、冷却 600 tick";
			wallForm.SunProduction = 0;
			wallForm.AttackInterval = 0;
			wallForm.ProjectileType = -1;
			wallForm.MaxHealth = 2000;
			wallForm.SwitchCooldown = 600;
			wallForm.SwitchSunCost = 50;
			wallForm.TintR = 220; wallForm.TintG = 200; wallForm.TintB = 190;

			sunForm.Behaviour = new AutoPlantFormBehaviour(sunForm);
			rapidForm.Behaviour = new AutoPlantFormBehaviour(rapidForm);
			frostForm.Behaviour = new AutoPlantFormBehaviour(frostForm);
			wallForm.Behaviour = new AutoPlantFormBehaviour(wallForm);
			ModContentRegistry.RegisterPlantForms(sVersatileSeed, sunForm, rapidForm, frostForm, wallForm);

			// ---------- 原版植物多形态示例：原版豌豆射手（SeedType 0）也可注册多形态 ----------
			// 每个形态用持久着色 + 不同子弹/弹道视觉区分，长按原版豌豆射手即可在三种形态间循环切换。
			ModPlantFormDefinition peaStandard = new ModPlantFormDefinition();
			peaStandard.Name = "青翠形态";
			peaStandard.Mechanic = "原版单发豌豆：每 150 tick 一枚普通豌豆，青绿色着色";
			peaStandard.AttackInterval = 150;
			peaStandard.ShotsPerAttack = 1;
			peaStandard.ProjectileType = 0; // 原版 PROJECTILE_PEA
			peaStandard.MaxHealth = 300;
			peaStandard.TintR = 165; peaStandard.TintG = 255; peaStandard.TintB = 175;

			ModPlantFormDefinition peaRapid = new ModPlantFormDefinition();
			peaRapid.Name = "炎阳连珠形态";
			peaRapid.Mechanic = "高速双发星辉连弹：每 90 tick 两枚金色星星子弹（24×2），金色着色";
			peaRapid.AttackInterval = 90;
			peaRapid.ShotsPerAttack = 2;
			peaRapid.ProjectileType = starBurstType;
			peaRapid.MaxHealth = 300;
			peaRapid.SwitchCooldown = 200; // 2 秒切换冷却
			peaRapid.TintR = 255; peaRapid.TintG = 210; peaRapid.TintB = 90;

			ModPlantFormDefinition peaFrost = new ModPlantFormDefinition();
			peaFrost.Name = "霜月射手形态";
			peaFrost.Mechanic = "冰霜减速弹：每 150 tick 一枚霜月冰弹（45 伤害并冰冻），切换消耗 25 阳光，冰蓝色着色";
			peaFrost.AttackInterval = 150;
			peaFrost.ShotsPerAttack = 1;
			peaFrost.ProjectileType = frostMoonType;
			peaFrost.MaxHealth = 350;
			peaFrost.SwitchCooldown = 300;
			peaFrost.SwitchSunCost = 25;
			peaFrost.TintR = 120; peaFrost.TintG = 215; peaFrost.TintB = 255;

			peaStandard.Behaviour = new AutoPlantFormBehaviour(peaStandard);
			peaRapid.Behaviour = new AutoPlantFormBehaviour(peaRapid);
			peaFrost.Behaviour = new AutoPlantFormBehaviour(peaFrost);
			ModContentRegistry.RegisterPlantForms(0, peaStandard, peaRapid, peaFrost);

			// MOD 配置（可在「MOD 菜单」的 elite_forms 专属页切换并持久化）。
			ModConfigItem peaFormsItem = ModConfigRegistry.RegisterToggle("elite_forms.vanilla_pea_forms", "原版豌豆多形态", true, delegate(bool value)
			{
				ModContentRegistry.SetPlantFormsEnabled(0, value);
				WriteLog("配置变更：原版豌豆射手多形态=" + (value ? "开" : "关"));
			});
			ModContentRegistry.SetPlantFormsEnabled(0, peaFormsItem.BoolValue);
			ModConfigItem tintItem = ModConfigRegistry.RegisterToggle("elite_forms.form_tint", "形态着色高亮", true, delegate(bool value)
			{
				ModContentRegistry.SetFormTintEnabled(value);
				WriteLog("配置变更：形态着色高亮=" + (value ? "开" : "关"));
			});
			ModContentRegistry.SetFormTintEnabled(tintItem.BoolValue);

			ModLevelEventApi.LevelStarted += OnLevelStarted;
			ModLevelEventApi.LevelWon += OnLevelEnded;
			ModLevelEventApi.LevelLost += OnLevelEnded;
			ModLevelEventApi.PlantFormChanged += OnFormChanged;

			ModMenuRegistry.RegisterItem("elite_forms.spawn_spore", "召唤3点精英孢子怪", delegate
			{
				SpawnElite(sEliteSporeId, 2, "精英·孢子统领");
			}, ModMenuScope.InGame);
			ModMenuRegistry.RegisterItem("elite_forms.spawn_runner", "召唤2点精英铁桶怪", delegate
			{
				SpawnElite(sEliteRunnerId, 3, "精英·疾行铁桶");
			}, ModMenuScope.InGame);
			ModMenuRegistry.RegisterItem("elite_forms.spawn_summoner", "召唤4点唤尸者(会召唤)", delegate
			{
				SpawnElite(sEliteSummonerId, 2, "精英·唤尸者");
			}, ModMenuScope.InGame);
			ModMenuRegistry.RegisterItem("elite_forms.registry", "查看注册表并切换形态", delegate
			{
				ModZombieArchetypeDefinition[] all = ModContentRegistry.GetZombieArchetypes();
				for (int i = 0; i < all.Length; i++)
				{
					WriteLog("已注册僵尸原型：" + all[i].Name + " (" + all[i].Id + ") 精英点数=" + all[i].ElitePoints + " 基础类型=" + all[i].BaseZombieType + " 行为类=" + (all[i].Behaviour != null ? all[i].Behaviour.GetType().Name : "无") + " 说明=" + all[i].Description);
				}
				WriteLog("多形态植物：百变星卉 seedId=" + sVersatileSeed + " 形态数=4（暖阳/连珠/霜华/磐石）；原版豌豆射手 seedId=0 也已注册 3 形态（青翠/炎阳连珠/霜月射手），长按植物切换");
				if (sCurrentBoard != null)
				{
					int switched = ModContentRegistry.CycleFormPlants(sCurrentBoard);
					WriteLog("已切换形态的植物株数=" + switched + "（满冷却/阳光不足时会跳过）");
				}
			}, ModMenuScope.InGame);
			ModMenuRegistry.RegisterItem("elite_forms.test_plants", "测试:种植并切换形态", delegate
			{
				if (sCurrentBoard == null)
				{
					WriteLog("测试种植失败：当前不在关卡中");
					return;
				}
				object p1 = ModContentRegistry.PlacePlant(sCurrentBoard, 100, 2, 1); // 棱彩射手 row2 col1
				object p2 = ModContentRegistry.PlacePlant(sCurrentBoard, 101, 1, 1); // 金辉阳光花 row1 col1
				object p3 = ModContentRegistry.PlacePlant(sCurrentBoard, sVersatileSeed, 2, 2); // 百变星卉 row2 col2（与首只孢子投手同排）
				object p4 = ModContentRegistry.PlacePlant(sCurrentBoard, 0, 2, 3); // 原版豌豆射手 row2 col3（多形态示例）
				int switched = ModContentRegistry.CycleFormPlants(sCurrentBoard);
				WriteLog("测试种植：棱彩射手=" + (p1 != null) + " 金辉阳光花=" + (p2 != null) + " 百变星卉=" + (p3 != null) + " 原版豌豆射手=" + (p4 != null) + "；已立即切换形态株数=" + switched);
			}, ModMenuScope.InGame);
			WriteLog("已加载：精英怪 3 种（2 点疾行铁桶/3 点孢子统领/4 点唤尸者行为类）+ 仆从原型；多形态植物：百变星卉 4 形态 + 原版豌豆射手 3 形态");
		}

		private static void OnLevelStarted(object sender, ModBoardEventArgs e)
		{
			sCurrentBoard = e.Board;
		}

		private static void OnLevelEnded(object sender, ModBoardEventArgs e)
		{
			sCurrentBoard = null;
		}

		private static void SpawnElite(int theArchetypeId, int theRow, string theName)
		{
			if (sCurrentBoard == null)
			{
				WriteLog("召唤失败：当前不在关卡中");
				return;
			}
			object zombie = ModContentRegistry.SpawnZombie(sCurrentBoard, theRow, theArchetypeId);
			WriteLog("已召唤 " + theName + " row=" + theRow + "：" + (zombie != null ? "成功" : "失败"));
		}

		private static void OnFormChanged(object sender, ModPlantFormChangedEventArgs e)
		{
			WriteLog("形态切换：seedId=" + e.SeedType + " " + e.OldFormIndex + " -> " + e.NewFormIndex + "「" + e.FormName + "」" + e.Mechanic);
		}

		private static void WriteLog(string theLine)
		{
			try
			{
				if (sLogPath != null)
				{
					Directory.CreateDirectory(Path.GetDirectoryName(sLogPath));
					File.AppendAllText(sLogPath, DateTime.Now.ToString("yyyy-MM-dd HH:mm:ss") + " " + theLine + "\r\n");
				}
			}
			catch { }
			try { Console.WriteLine("[elite_forms] " + theLine); } catch { }
		}
	}
}
