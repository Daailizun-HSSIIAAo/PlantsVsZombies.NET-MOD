using System;
using System.IO;
using Lawn.Modding;
using AddAllFacade = PvZ.Modding.AddAll.AddAll;

namespace OptionalApiDemo
{
	/// <summary>可选 API 调用示例：add_all 只是 optionalDependencies，不是硬依赖。</summary>
	public static class OptionalApiDemoMod
	{
		private static bool sLoaded;
		private static string sLogPath;

		public static void OnModLoaded(ModInfo theInfo)
		{
			if (sLoaded) return;
			sLoaded = true;
			string root = ModLoader.ModsDirectory;
			if (string.IsNullOrEmpty(root)) root = Path.Combine(AppDomain.CurrentDomain.BaseDirectory, "Mods");
			sLogPath = Path.Combine(root, "optional_api_demo", "optional_api_demo_log.txt");
			if (!ModLoader.IsModLoaded("add_all"))
			{
				Log("add_all 未加载：本 MOD 进入无 API 降级模式，功能示例不注册");
				return;
			}
			try
			{
				// 只有确认可选共享 API 的宿主 MOD 已加载后，才调用到直接引用 AddAll 类型的桥接方法，
				// 避免未安装 add_all 时 JIT 解析 OptionalAddAllBridge 引用而抛 FileNotFoundException。
				OptionalAddAllBridge.RegisterDemonstrationContent();
			}
			catch (Exception ex)
			{
				Log("可选 add_all API 绑定失败（已降级，不影响本 MOD 加载）: " + ex.GetType().Name + ": " + ex.Message);
			}
		}

		internal static void Log(string theMessage)
		{
			string line = DateTime.Now.ToString("yyyy-MM-dd HH:mm:ss") + " " + theMessage;
			try { Console.WriteLine("[optional_api_demo] " + theMessage); } catch { }
			try
			{
				if (string.IsNullOrEmpty(sLogPath)) return;
				Directory.CreateDirectory(Path.GetDirectoryName(sLogPath));
				File.AppendAllText(sLogPath, line + "\r\n");
			}
			catch { }
		}
	}

	/// <summary>强类型桥接类：仅在 add_all 已加载时被调用/JIT，未安装时此类型不会被运行时解析。</summary>
	internal static class OptionalAddAllBridge
	{
		public static void RegisterDemonstrationContent()
		{
			if (!AddAllFacade.EnsureApi(2, 2))
			{
				OptionalApiDemoMod.Log("add_all 已加载但版本不足 2.2，跳过示例内容注册");
				return;
			}
			PvZ.Modding.AddAll.ProjectileHandle bolt = AddAllFacade.Content.Projectile("optional_demo.spark")
				.Name("可选联动火花").Visual(1).Damage(16).Chill().Tint(170, 225, 255).Register();
			PvZ.Modding.AddAll.PlantHandle plant = AddAllFacade.Content.Plant("optional_demo.spark_pea")
				.Name("可选联动射手").Visual(0).Cost(100).Health(300).Refresh(750).AlwaysAvailable(true)
				.Attack(150, 1, bolt).Register();
			OptionalApiDemoMod.Log("add_all API 可用（v" + AddAllFacade.Version + "）：已通过可选共享 API 注册子弹 " + bolt.Id + " 与植物 " + plant.Id);
		}
	}
}
