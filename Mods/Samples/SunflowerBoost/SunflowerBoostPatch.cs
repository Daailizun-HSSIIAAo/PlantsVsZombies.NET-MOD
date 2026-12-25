using System;
using System.IO;
using Lawn;
using Lawn.Modding;

namespace SunflowerBoost
{
	/// <summary>
	/// 示例 MOD：向日葵阳光产量翻倍。
	/// 使用公开事件 ModLevelEventApi.PlantProducedSun（原版每完成一轮产阳光时触发），在事件里
	/// 为原版向日葵追加 1 枚可收集阳光；不再依赖 Harmony 补丁/反射/构建期预注入，
	/// PC 与 Android 任意构建方式（直接 dotnet build 或完整 mod 管线）行为一致。
	/// </summary>
	public static class SunflowerBoostMod
	{
		private static bool sLoaded;
		private static int sBoostCount;

		public static void OnModLoaded(ModInfo theInfo)
		{
			if (sLoaded) return;
			sLoaded = true;
			ModLevelEventApi.PlantProducedSun += OnPlantProducedSun;
			Console.WriteLine("[sunflower_boost] 已加载：原版向日葵每轮生产额外 +1 阳光（纯事件驱动，无 Harmony 补丁）");
		}

		public static void OnModUnloading(ModInfo theInfo)
		{
			// 事件总线会按程序集自动移除处理器；这里只清理自有计数。
			sLoaded = false;
			sBoostCount = 0;
		}

		private static void OnPlantProducedSun(object theSender, ModPlantProducedSunEventArgs theArgs)
		{
			try
			{
				if (theArgs == null || theArgs.SeedType != (int)SeedType.SEED_SUNFLOWER) return;
				theArgs.BonusSunDrops += 1;
				sBoostCount++;
				Log(string.Format("额外太阳 @({0},{1})，累计第 {2} 次", theArgs.Col, theArgs.Row, sBoostCount));
			}
			catch
			{
				// 事件订阅者内部异常不得影响游戏主循环。
			}
		}

		private static void Log(string line)
		{
			try
			{
				string root = ModLoader.ModsDirectory;
				if (string.IsNullOrEmpty(root)) root = Path.Combine(AppDomain.CurrentDomain.BaseDirectory, "Mods");
				string path = Path.Combine(root, "sunflower_boost", "boost_log.txt");
				Directory.CreateDirectory(Path.GetDirectoryName(path));
				File.AppendAllText(path, DateTime.Now.ToString("yyyy-MM-dd HH:mm:ss") + " " + line + "\r\n");
			}
			catch
			{
			}
		}
	}
}
