using System;
using System.IO;
using Lawn.Modding;

namespace GraphServiceDemo
{
	/// <summary>
	/// 非 Magic 内容包消费共享 BehaviorGraph 服务的示例：
	/// * 只引用 LAWN，不引用 MagicLib；
	/// * magic_edition 作为 optionalDependencies；未安装时正常加载但入口隐藏；
	/// * 通过 ModBehaviorGraphApi 校验并执行一段 EffectGraph JSON；
	/// * 通过 Board 功能菜单 API 注册一个可点击入口。
	/// </summary>
	public static class GraphServiceDemoMod
	{
		private const string Owner = "graph_service_demo";
		private const string EntryId = "graph_service_demo:add_sun_via_graph";
		private const string SampleGraph = "[{\"op\":\"add_sun\",\"amount\":\"50\"}]";
		private static string sLogPath;

		public static void OnModLoaded(ModInfo theInfo)
		{
			string dir = null;
			try { dir = ModLoader.GetModDirectory(Owner); } catch { }
			if (string.IsNullOrEmpty(dir)) dir = Path.Combine(AppDomain.CurrentDomain.BaseDirectory, "Mods", Owner);
			sLogPath = Path.Combine(dir, "graph_service_demo_log.txt");
			bool available = ModBehaviorGraphApi.IsAvailable;
			Log("behavior graph service available=" + available);
			if (available)
			{
				string[] errors;
				bool valid = ModBehaviorGraphApi.Validate(SampleGraph, out errors);
				Log("sample graph validate=" + valid + (errors != null && errors.Length > 0 ? " errors=" + string.Join("; ", errors) : string.Empty));
			}
			try
			{
				using (ModContext.Activate(new ModOwner(Owner, "BehaviorGraph Service Demo", typeof(GraphServiceDemoMod).Assembly)))
				{
					ModBoardMenuEntry entry = ModBoardMenuApi.RegisterAction(EntryId, "行为图：+50 阳光", RunAddSun, "G", 10);
					if (entry != null)
					{
						entry.Tooltip = "通过宿主共享服务执行 EffectGraph JSON（需要 magic_edition）";
						entry.IsVisible = delegate { return ModBehaviorGraphApi.IsAvailable && ModSceneQuery.CurrentBoard() != null; };
						Log("board menu entry registered");
					}
				}
			}
			catch (Exception ex) { Log("register board menu entry failed: " + ex.Message); }
		}

		public static void OnModUnloading(ModInfo theInfo)
		{
			try { ModBoardMenuApi.Unregister(EntryId, Owner); } catch { }
		}

		private static void RunAddSun()
		{
			string error;
			bool ok = ModBehaviorGraphApi.TryRunBoard(ModSceneQuery.CurrentBoard(), SampleGraph, null, out error);
			Log("run add_sun ok=" + ok + (string.IsNullOrEmpty(error) ? string.Empty : " error=" + error));
		}

		private static void Log(string theMessage)
		{
			try { Console.WriteLine("[graph_service_demo] " + theMessage); } catch { }
			try
			{
				if (string.IsNullOrEmpty(sLogPath)) return;
				Directory.CreateDirectory(Path.GetDirectoryName(sLogPath));
				File.AppendAllText(sLogPath, DateTime.Now.ToString("yyyy-MM-dd HH:mm:ss") + " " + theMessage + Environment.NewLine);
			}
			catch { }
		}
	}
}
