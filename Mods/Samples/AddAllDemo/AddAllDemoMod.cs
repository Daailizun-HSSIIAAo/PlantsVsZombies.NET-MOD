// ============================================================================
// 外置内容示例 MOD「新增全集演示」（id: add_all_demo，依赖官方 add_all 开发者 API）
//
// 纯事件驱动 + 游戏侧公开 API，不包含任何 Harmony 补丁（PC 直接运行，Android 热推送即可）。
//
// 已实现的新增能力：
//   1. 卡槽数扩充 —— 通过 OnModLoaded 设置 ModLayoutConfig.ExtraSeedSlots（默认 +3，
//      可在 MOD 目录 config.json 中配置 "extraSeedSlots": 0~6），游戏侧真实扩容
//      SeedBank 卡槽数组、布局行距、选卡上限与每关种子栏数量；三端同一实现。
//   2. 真新增植物（ModContentRegistry.RegisterPlant）：棱彩射手、金辉阳光花，拥有独立
//      SeedType 数值、费用、冷却、生命与行为，直接出现在选卡界面并可种下生效。
//   3. 真新增子弹（ModContentRegistry.RegisterProjectile）：植物阵营「棱彩弹」与僵尸阵营
//      「腐蚀孢子」，后者由新增僵尸原型「孢子投手僵尸」发射并真实削减植物生命。
//   4. 事件驱动的「对局统计/图鉴记录」—— 订阅植物/僵尸/子弹/金币/关卡事件，
//      记录每关新增内容的使用情况，结算时写入 add_all_log.txt，并注册 MOD 菜单项。
//
// 与 ModEvents 的协作：
//   LevelStarted / PlantAdded / PlantDied / PlantUpdated / ZombieAdded / ZombieDamaged /
//   ZombieDied / ProjectileAdded / ProjectileHit / CoinAdded / LevelWon / LevelLost。
//
// 说明：新增可玩植物/僵尸/子弹/图鉴条目与选卡翻页需要引擎内容枚举与美术资源扩展，
// 本 MOD 预留 config.json 与 ModContentRegistry 风格的数据表，详见 Mods/README.md。
// ============================================================================
using System;
using System.Collections.Generic;
using System.IO;
using System.Text;
using Lawn.Modding;
using PvZ.Modding.AddAll;
using PvZ.Modding.AddAllKit;

[assembly: AddAllRequiresApi(2, 1)]

namespace AddAllDemo
{
	public static class AddAllDemoMod
	{
		private static bool sLoaded;
		private static int sExtraSeedSlots = 3;

		private static int sLevel;
		private static int sPlantsPlanted;
		private static int sPlantsDied;
		private static int sZombiesSpawned;
		private static int sZombiesKilled;
		private static int sZombieHits;
		private static int sProjectilesFired;
		private static int sProjectileHits;
		private static int sCoinsAdded;
		private static int sArchetypeSporeThrower = -1;
		private static int sProjectilePrismBolt = -1;
		private static int sProjectileSpore = -1;
		private static int sPlantPrismShooter;
		private static int sPlantGoldenBloom;
		private static object sCurrentBoard;
		private static IDisposable sTickHook;
		private static int sSpawnCounter;
		private static int sSpawnedThisLevel;
		private static bool sAutoSpawn = true;
		private static long sPlantTicks;
		private static long sLastPlantTickReport;
		private static readonly Dictionary<int, int> sPlantTypes = new Dictionary<int, int>();

		private static ModLogger sLogger;
		private static ModStorage sDemoState;

		public static void OnModLoaded(ModInfo theInfo)
		{
			if (sLoaded)
			{
				return;
			}
			sLoaded = true;
			sLogger = AddAllKit.Log.Create("add_all_demo");
			sDemoState = AddAllKit.Storage.Open("demo_state");
			int launches = sDemoState.GetInt("launches", 0) + 1;
			sDemoState.SetInt("launches", launches);
			AddAllKit.Lifecycle.OnUnload(delegate
			{
				ModLayoutConfig.ExtraSeedSlots = 0;
				if (sLogger != null) sLogger.Info("Lifecycle.OnUnload：已恢复布局配置");
			});
			string modsRoot = ModLoader.ModsDirectory;
			if (string.IsNullOrEmpty(modsRoot)) modsRoot = Path.Combine(AppDomain.CurrentDomain.BaseDirectory, "Mods");
			LoadConfig(Path.Combine(modsRoot, sLogger.OwnerId, "config.json"));

			// MOD 配置：工具包 BindToggle/BindChoice 自动读初值、注册首页回调并持久化。
			BoolBinding autoBinding = AddAllKit.Config.BindToggle("add_all.auto_spawn_spore", "自动生成孢子僵尸", true, delegate(bool value)
			{
				sAutoSpawn = value;
				WriteLog("配置变更：自动生成孢子僵尸=" + (value ? "开" : "关"));
			});
			sAutoSpawn = autoBinding.Value;
			int slotChoiceCount = Math.Max(31, sExtraSeedSlots + 1);
			string[] slotOptions = new string[slotChoiceCount];
			for (int si = 0; si < slotOptions.Length; si++) slotOptions[si] = si.ToString();
			ChoiceBinding slotsBinding = AddAllKit.Config.BindChoice("add_all.extra_seed_slots", "额外卡槽数(可无上限配置)",
				slotOptions, sExtraSeedSlots, delegate(int value)
			{
				sExtraSeedSlots = value;
				ModLayoutConfig.ExtraSeedSlots = value;
				if (sCurrentBoard != null) ModContentRegistry.ResizeSeedBankForLayout(sCurrentBoard);
				WriteLog("配置变更：额外卡槽数=" + value + "（即时应用到当前棋盘并重排分页）");
			});
			sExtraSeedSlots = slotsBinding.Index;

			// 关键：在棋盘创建前声明额外卡槽数（游戏侧读取后真实扩容）。
			ModLayoutConfig.ExtraSeedSlots = sExtraSeedSlots;

			ModEvents.ModsLoaded += OnModsLoaded;
			ModLevelEventApi.LevelStarted += OnLevelStarted;
			ModLevelEventApi.LevelWon += OnLevelWon;
			ModLevelEventApi.LevelLost += OnLevelLost;
			ModLevelEventApi.PlantAdded += OnPlantAdded;
			ModLevelEventApi.PlantDied += OnPlantDied;
			ModLevelEventApi.PlantUpdated += OnPlantUpdated;
			ModLevelEventApi.ZombieAdded += OnZombieAdded;
			ModLevelEventApi.ZombieDamaged += OnZombieDamaged;
			ModLevelEventApi.ZombieDied += OnZombieDied;
			ModLevelEventApi.ProjectileAdded += OnProjectileAdded;
			ModLevelEventApi.ProjectileHit += OnProjectileHit;
			ModLevelEventApi.CoinAdded += OnCoinAdded;
			RegisterNewContent();
			sTickHook = ModHooks.AddPostfix<ModUpdateGameObjectsArgs>(ModHookNames.UpdateGameObjects, OnGameTick);

			ModMenuRegistry.RegisterItem("add_all.status", "输出本关统计到日志", delegate
			{
				WriteSummary("手动输出");
			}, ModMenuScope.InGame);
			ModMenuRegistry.RegisterItem("add_all.spawn_spore", "召唤孢子投手僵尸(测试)", delegate
			{
				if (sArchetypeSporeThrower < 0 || sCurrentBoard == null)
				{
					WriteLog("召唤失败：当前不在关卡中");
					return;
				}
				object z = ModContentRegistry.SpawnZombie(sCurrentBoard, 2, sArchetypeSporeThrower);
				WriteLog("已召唤孢子投手僵尸：" + (z != null ? "成功" : "失败"));
			}, ModMenuScope.InGame);
			WriteLog("已加载：额外卡槽 +" + sExtraSeedSlots + "（ModLayoutConfig.ExtraSeedSlots=" + ModLayoutConfig.ExtraSeedSlots + "，加载次数=" + launches + "，存储=" + sDemoState.FilePath + (sDemoState.LastError != null ? " 错误=" + sDemoState.LastError : "") + "）");
		}

		/// <summary>向游戏侧内容注册表登记本 MOD 真新增的植物、子弹与僵尸原型。</summary>
		private static void RegisterNewContent()
		{
			// ---- 高层入口：字符串 Id 互引 + 类型化句柄 + 行为配方（代码量对照旧版手写 new/逐字段/子类）----
			ProjectileHandle prism = AddAll.Content.Projectile("add_all.prism_bolt").Name("棱彩弹").Visual(7).Damage(45).Tint(110, 255, 210).Register();
			sProjectilePrismBolt = prism.Value;
			ProjectileHandle spore = AddAll.Content.Projectile("add_all.corrode_spore").Name("腐蚀孢子").Visual(7).Damage(32).FromZombie().Tint(170, 245, 90).Register();
			sProjectileSpore = spore.Value;

			PlantHandle shooter = AddAll.Content.Plant("add_all.prism_shooter").Name("棱彩射手").Visual(7).Cost(225).Refresh(750).Health(300)
				.Attack(120, 1, prism)
				.Behaviour(AddAllKit.Behaviors.PeriodicFire(120, ctx => ctx.HasZombieInRow(), prism))
				.Register();
			sPlantPrismShooter = shooter.Value;
			PlantHandle bloom = AddAll.Content.Plant("add_all.golden_bloom").Name("金辉阳光花").Visual(1).Cost(75).Refresh(500).Health(300)
				.Sun(50, 1800)
				.Behaviour(AddAllKit.Behaviors.SunProducer(50, 1800))
				.Register();
			sPlantGoldenBloom = bloom.Value;
			ZombieHandle thrower = AddAll.Content.Zombie("add_all.spore_thrower").Name("孢子投手僵尸").Base(0).ElitePoints(0).BonusHealth(60).Speed(0.9f)
				.Throws(spore, 240).Description("每 4 秒向本行植物投掷一枚腐蚀孢子")
				.Behaviour(AddAllKit.Behaviors.PeriodicProjectile(240, ctx => ctx.HasPlantToLeft(), spore.Value, -10, 18))
				.Register();
			sArchetypeSporeThrower = thrower.Value;
			WriteLog("新增内容注册完成：植物 seed=" + sPlantPrismShooter + "(棱彩射手) / " + sPlantGoldenBloom + "(金辉阳光花)；子弹 type=" + sProjectilePrismBolt + "(棱彩弹) / " + sProjectileSpore + "(腐蚀孢子)；僵尸原型=" + sArchetypeSporeThrower);
			// 自带诊断：校验本 MOD 自有内容定义/引用；结果输出到日志。
			VerifyResult vr = AddAllKit.Verify.Check();
			WriteLog("AddAllKit.Verify: " + vr.Summary + (vr.Ok ? string.Empty : " " + vr.ToString()));
		}

		private static void OnGameTick(ModUpdateGameObjectsArgs theArgs)
		{
			if (theArgs == null || !sAutoSpawn || sArchetypeSporeThrower < 0 || sCurrentBoard == null)
			{
				return;
			}
			if (sSpawnedThisLevel >= 2)
			{
				return;
			}
			sSpawnCounter++;
			int delay = sSpawnedThisLevel == 0 ? 780 : 1200;
			if (sSpawnCounter >= delay)
			{
				sSpawnCounter = 0;
				int row = sSpawnedThisLevel == 0 ? 2 : 4;
				object z = ModContentRegistry.SpawnZombie(sCurrentBoard, row, sArchetypeSporeThrower);
				if (z != null)
				{
					sSpawnedThisLevel++;
					WriteLog("自动生成新僵尸原型：孢子投手僵尸 row=" + row + "（本关第 " + sSpawnedThisLevel + " 只）");
				}
			}
		}

		public static void OnModUnloading(ModInfo theInfo)
		{
			// 热重载清理：恢复布局配置为 0，旧事件处理器由游戏侧自动移除。
			if (sLoaded)
			{
				ModLayoutConfig.ExtraSeedSlots = 0;
				if (sTickHook != null)
				{
					sTickHook.Dispose();
					sTickHook = null;
				}
				sCurrentBoard = null;
				sSpawnedThisLevel = 0;
				sSpawnCounter = 0;
				sLoaded = false;
				WriteLog("卸载：已恢复 ExtraSeedSlots=0");
			}
		}

		private static void LoadConfig(string thePath)
		{
			try
			{
				if (!File.Exists(thePath))
				{
					return;
				}
				string text = File.ReadAllText(thePath);
				// 极简解析，避免额外依赖：查找 "extraSeedSlots" : 数字
				int key = text.IndexOf("\"extraSeedSlots\"", StringComparison.OrdinalIgnoreCase);
				if (key < 0)
				{
					return;
				}
				int colon = text.IndexOf(':', key);
				if (colon < 0)
				{
					return;
				}
				int i = colon + 1;
				while (i < text.Length && char.IsWhiteSpace(text[i]))
				{
					i++;
				}
				int start = i;
				while (i < text.Length && (char.IsDigit(text[i]) || text[i] == '-'))
				{
					i++;
				}
				int value;
				if (int.TryParse(text.Substring(start, i - start), out value))
				{
					sExtraSeedSlots = Math.Max(0, value);
				}
			}
			catch
			{
				// 配置损坏时使用默认值
			}
		}

		private static void OnModsLoaded(object sender, ModsLoadedEventArgs e)
		{
			WriteLog("ModsLoaded：已加载 " + (e.Mods != null ? e.Mods.Count : 0) + " 个 MOD；额外卡槽 +" + ModLayoutConfig.ExtraSeedSlots);
		}

		private static void OnLevelStarted(object sender, ModBoardEventArgs e)
		{
			sLevel = e.Level;
			sPlantsPlanted = 0;
			sPlantsDied = 0;
			sZombiesSpawned = 0;
			sZombiesKilled = 0;
			sZombieHits = 0;
			sProjectilesFired = 0;
			sProjectileHits = 0;
			sCoinsAdded = 0;
			sPlantTicks = 0;
			sLastPlantTickReport = 0;
			sPlantTypes.Clear();
			sCurrentBoard = e.Board;
			sSpawnCounter = 0;
			sSpawnedThisLevel = 0;
			WriteLog("关卡开始 level=" + sLevel + "，本关卡槽数=" + QueryNumPackets(e.Board) + "（含额外 +" + ModLayoutConfig.ExtraSeedSlots + "）");
		}

		private static void OnLevelWon(object sender, ModBoardEventArgs e)
		{
			sCurrentBoard = null;
			WriteSummary("关卡胜利");
		}

		private static void OnLevelLost(object sender, ModBoardEventArgs e)
		{
			sCurrentBoard = null;
			WriteSummary("关卡失败");
		}

		private static void OnPlantAdded(object sender, ModPlantEventArgs e)
		{
			sPlantsPlanted++;
			int count;
			sPlantTypes.TryGetValue(e.SeedType, out count);
			sPlantTypes[e.SeedType] = count + 1;
			WriteLog("PlantAdded seedType=" + e.SeedType + " row=" + e.Row + " col=" + e.Col + "（本关累计 " + sPlantsPlanted + " 株）");
		}

		private static void OnPlantDied(object sender, ModPlantEventArgs e)
		{
			sPlantsDied++;
			WriteLog("PlantDied seedType=" + e.SeedType + " row=" + e.Row + " col=" + e.Col);
		}

		private static void OnPlantUpdated(object sender, ModPlantEventArgs e)
		{
			sPlantTicks++;
			if (sPlantTicks - sLastPlantTickReport >= 5000)
			{
				sLastPlantTickReport = sPlantTicks;
				WriteLog("植物更新事件累计 " + sPlantTicks + " 次（level=" + sLevel + "）");
			}
		}

		private static void OnZombieAdded(object sender, ModZombieEventArgs e)
		{
			sZombiesSpawned++;
			if (sZombiesSpawned <= 5)
			{
				WriteLog("ZombieAdded zombieType=" + e.ZombieType + " row=" + e.Row + "（本关累计 " + sZombiesSpawned + " 只）");
			}
		}

		private static void OnZombieDamaged(object sender, ModZombieDamagedEventArgs e)
		{
			sZombieHits++;
		}

		private static void OnZombieDied(object sender, ModZombieEventArgs e)
		{
			sZombiesKilled++;
			if (sZombiesKilled <= 5)
			{
				WriteLog("ZombieDied zombieType=" + e.ZombieType + " row=" + e.Row + "（本关累计 " + sZombiesKilled + " 只）");
			}
		}

		private static void OnProjectileAdded(object sender, ModProjectileEventArgs e)
		{
			sProjectilesFired++;
			if (e.ProjectileType >= 200)
			{
				WriteLog("新子弹发射 projectileType=" + e.ProjectileType + " row=" + e.Row);
			}
			if (sProjectilesFired <= 3)
			{
				WriteLog("ProjectileAdded projectileType=" + e.ProjectileType + " row=" + e.Row);
			}
		}

		private static void OnProjectileHit(object sender, ModProjectileEventArgs e)
		{
			sProjectileHits++;
			if (e.ProjectileType >= 200)
			{
				WriteLog("新子弹命中 projectileType=" + e.ProjectileType + " row=" + e.Row);
			}
			if (sProjectileHits <= 3)
			{
				WriteLog("ProjectileHit projectileType=" + e.ProjectileType + " row=" + e.Row);
			}
		}

		private static void OnCoinAdded(object sender, ModCoinEventArgs e)
		{
			sCoinsAdded++;
			if (sCoinsAdded <= 3 || sCoinsAdded % 10 == 0)
			{
				WriteLog("CoinAdded coinType=" + e.CoinType + " coinMotion=" + e.CoinMotion + "（本关累计 " + sCoinsAdded + "）");
			}
		}

		private static int QueryNumPackets(object theBoard)
		{
			return theBoard != null ? AddAll.Scene.CardSlots(theBoard) : -1;
		}

		private static void WriteSummary(string theReason)
		{
			WriteLog("=== " + theReason + " level=" + sLevel + " ==="
				+ " 植物种植=" + sPlantsPlanted + " 植物死亡=" + sPlantsDied + " 植物更新tick=" + sPlantTicks
				+ " 僵尸生成=" + sZombiesSpawned + " 僵尸受伤=" + sZombieHits + " 僵尸死亡=" + sZombiesKilled
				+ " 子弹发射=" + sProjectilesFired + " 子弹命中=" + sProjectileHits + " 金币/阳光=" + sCoinsAdded);
		}

		private static void WriteLog(string theLine)
		{
			if (sLogger != null) sLogger.Info(theLine);
			else { try { Console.WriteLine("[add_all] " + theLine); } catch { } }
		}
	}
}
