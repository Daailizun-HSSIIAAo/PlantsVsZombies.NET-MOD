// ============================================================================
// 示例 MOD：HotHooksDemo（方案 A —— 构建期固定 Hook 点 + 运行时注册委托）
//
// 与 SunflowerBoost/ZombieDamageLog 不同：本 MOD 不引用 Lib.Harmony、没有任何
// [HarmonyPatch] 类，因此不需要 tools\ModPrepatch 为它单独注入任何 IL。
// 它只使用游戏本体已预留的通用 Hook 点（ModHooks.AddPrefix / AddPostfix）。
//
// 能力演示：
//   * Zombie.TakeDamage Prefix：把僵尸受到的伤害乘以 config.json 的 damageMultiplier（默认 2）；
//     纯运行时委托修改，PC/Android 同一份 dll，可热重载、可热替换逻辑。
//   * Board.AddCoin / Board.AddPlant / Board.AddProjectile Postfix：观察结果实体（统计）。
//   * Board.UpdateGameObjects Postfix：每 tick 更新后计数。
// 日志镜像到 logcat（tag DOTNET: [hot_hooks]），可用 modMenu 菜单输出统计。
// ============================================================================
using System;
using System.Collections.Generic;
using System.IO;
using Lawn.Modding;

namespace HotHooksDemo
{
	public static class HotHooksDemoMod
	{
		private static readonly List<IDisposable> sSubscriptions = new List<IDisposable>();
		private static bool sLoaded;
		private static int sDamageMultiplier = 2;
		private static int sDamageCalls;
		private static int sDamageModified;
		private static int sPlants;
		private static int sCoins;
		private static int sPlantCoins;
		private static int sProjectiles;
		private static long sTicks;
		private static bool sLoggedDamage;

		public static void OnModLoaded(ModInfo theInfo)
		{
			if (sLoaded)
			{
				return;
			}
			sLoaded = true;
			LoadConfig(theInfo);
			sSubscriptions.Add(ModHooks.AddPrefix<ModTakeDamageArgs>(ModHookNames.ZombieTakeDamage, OnDamagePrefix));
			sSubscriptions.Add(ModHooks.AddPostfix<ModAddPlantArgs>(ModHookNames.AddPlant, OnPlantPostfix));
			sSubscriptions.Add(ModHooks.AddPostfix<ModAddCoinArgs>(ModHookNames.AddCoin, OnCoinPostfix));
			sSubscriptions.Add(ModHooks.AddPostfix<ModAddProjectileArgs>(ModHookNames.AddProjectile, OnProjectilePostfix));
			sSubscriptions.Add(ModHooks.AddPostfix<ModUpdateGameObjectsArgs>(ModHookNames.UpdateGameObjects, OnUpdatePostfix));
			ModMenuRegistry.RegisterItem("hot_hooks_demo.status", "输出 Hook 注册统计", delegate
			{
				WriteLog("统计：僵尸受伤=" + sDamageCalls + " 改伤=" + sDamageModified + " 种植=" + sPlants
					+ " 金币/阳光=" + sCoins + "（其中植物产出=" + sPlantCoins + "） 子弹=" + sProjectiles + " tick=" + sTicks);
				string[] names = ModHooks.GetSupportedHooks();
				for (int i = 0; i < names.Length; i++)
				{
					WriteLog("Hook " + names[i] + " prefix=" + ModHooks.GetHandlerCount(names[i], true) + " postfix=" + ModHooks.GetHandlerCount(names[i], false));
				}
			});
			WriteLog("已加载（方案 A 纯 Hook 委托，无补丁 IL）：damageMultiplier=" + sDamageMultiplier);
		}

		/// <summary>可选清理入口：主动 Dispose 订阅句柄（不实现也会被游戏侧按程序集自动移除）。</summary>
		public static void OnModUnloading(ModInfo theInfo)
		{
			if (!sLoaded)
			{
				return;
			}
			for (int i = 0; i < sSubscriptions.Count; i++)
			{
				try
				{
					sSubscriptions[i].Dispose();
				}
				catch
				{
				}
			}
			sSubscriptions.Clear();
			sLoaded = false;
			WriteLog("已卸载：Hook 订阅已全部注销");
		}

		private static void LoadConfig(ModInfo theInfo)
		{
			try
			{
				string root = ModLoader.ModsDirectory;
				if (string.IsNullOrEmpty(root))
				{
					root = Path.Combine(AppDomain.CurrentDomain.BaseDirectory, "Mods");
				}
				string path = Path.Combine(Path.Combine(root, theInfo != null ? theInfo.Id : "hot_hooks_demo"), "config.json");
				if (!File.Exists(path))
				{
					return;
				}
				string text = File.ReadAllText(path);
				int key = text.IndexOf("\"damageMultiplier\"", StringComparison.OrdinalIgnoreCase);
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
				while (i < text.Length && (char.IsDigit(text[i]) || text[i] == '-' || text[i] == '.'))
				{
					i++;
				}
				double value;
				if (double.TryParse(text.Substring(start, i - start), System.Globalization.NumberStyles.Float, System.Globalization.CultureInfo.InvariantCulture, out value))
				{
					sDamageMultiplier = Math.Max(0, Math.Min(100, (int)Math.Round(value)));
				}
			}
			catch
			{
				// 配置损坏时用默认值 2
			}
		}

		private static void OnDamagePrefix(ModTakeDamageArgs theArgs)
		{
			sDamageCalls++;
			if (theArgs.Damage > 0 && sDamageMultiplier != 1)
			{
				theArgs.Damage = theArgs.Damage * sDamageMultiplier;
				sDamageModified++;
				if (!sLoggedDamage)
				{
					sLoggedDamage = true;
					WriteLog("TakeDamage Prefix 生效：僵尸类型=" + theArgs.ZombieType + "，伤害 ×" + sDamageMultiplier + " → " + theArgs.Damage);
				}
			}
		}

		private static void OnPlantPostfix(ModAddPlantArgs theArgs)
		{
			sPlants++;
			WriteLog("AddPlant Postfix：seedType=" + theArgs.SeedType + " grid=(" + theArgs.GridX + "," + theArgs.GridY + ") plant=" + (theArgs.Plant != null ? theArgs.Plant.GetType().Name : "null"));
		}

		private static void OnCoinPostfix(ModAddCoinArgs theArgs)
		{
			sCoins++;
			// CoinMotion.COIN_MOTION_FROM_PLANT = 2（向日葵等植物产出）
			if (theArgs.CoinMotion == 2)
			{
				sPlantCoins++;
				if (sPlantCoins <= 3)
				{
					WriteLog("AddCoin Postfix：植物产出阳光 coin=" + (theArgs.Coin != null ? theArgs.Coin.GetType().Name : "null") + " coinType=" + theArgs.CoinType + " 累计=" + sPlantCoins);
				}
			}
		}

		private static void OnProjectilePostfix(ModAddProjectileArgs theArgs)
		{
			sProjectiles++;
			if (sProjectiles <= 3)
			{
				WriteLog("AddProjectile Postfix：type=" + theArgs.ProjectileType + " row=" + theArgs.Row + " projectile=" + (theArgs.Projectile != null ? theArgs.Projectile.GetType().Name : "null"));
			}
		}

		private static void OnUpdatePostfix(ModUpdateGameObjectsArgs theArgs)
		{
			sTicks++;
			if (sTicks % 3000 == 0)
			{
				WriteLog("UpdateGameObjects Postfix：累计 " + sTicks + " tick（level=" + theArgs.Level + "）");
			}
		}

		private static void WriteLog(string theLine)
		{
			try
			{
				Console.WriteLine("[hot_hooks] " + theLine);
			}
			catch
			{
			}
		}
	}
}
