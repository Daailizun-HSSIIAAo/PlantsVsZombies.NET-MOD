using System;
using System.IO;
using System.Runtime.CompilerServices;
using Lawn.Modding;
using PvZ.Modding.AddAll;
using PvZ.Modding.AddAllKit;

[assembly: AddAllRequiresApi(2, 2)]

namespace ContentPackDemo
{
	public static class ContentPackDemoMod
	{
		private static bool sLoaded;
		private static ModLogger sLog;
		public static void OnModLoaded(ModInfo theInfo)
		{
			if (sLoaded) return;
			sLoaded = true;
			sLog = AddAllKit.Log.Create("content_pack_demo");
			string modsRoot = ModLoader.ModsDirectory;
			if (string.IsNullOrEmpty(modsRoot)) modsRoot = Path.Combine(AppDomain.CurrentDomain.BaseDirectory, "Mods");
			string path = Path.Combine(modsRoot, theInfo != null ? theInfo.Id : "content_pack_demo", "content_pack.json");
			ContentPackResult r = AddAllKit.ContentPacks.LoadFromFile(path, false);
			sLog.Info("数据包加载结果: " + r.Summary);
			foreach (string e in r.Errors) sLog.Error("pack: " + e);
			foreach (string w in r.Warnings) sLog.Warn("pack: " + w);
			if (r.Ok)
			{
				VerifyResult vr = AddAllKit.Verify.Check();
				sLog.Info("数据包内容 Verify: " + vr.ToString());
			}
		}
	}
}
