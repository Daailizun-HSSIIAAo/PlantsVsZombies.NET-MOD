using System;
using System.Collections.Generic;
using System.IO;
using System.Reflection;
using System.Text;

namespace Lawn.Modding
{
	/// <summary>
	/// MOD 热重启自检：共享契约兼容判定纯函数 + 对当前已加载 MOD 执行真实的全量热重启
	/// （卸载全部非 shared MOD 并按磁盘 enabled/order 重新加载，shared 契约保留实例）。
	/// 放在 --mod-verify 末尾运行，避免影响其它依赖示例 MOD 注册表状态的自检。
	/// </summary>
	internal static class ModHotRestartSelfTest
	{
		internal static bool Run(StringBuilder theReport)
		{
			int passed = 0, failed = 0;
			List<string> fails = new List<string>();
			Action<bool, string> check = delegate(bool ok, string name)
			{
				if (ok) passed++;
				else { failed++; fails.Add(name); }
			};
			try
			{
				// ---- 1) 共享契约兼容判定（不触碰真实磁盘/运行时） ----
				ModInfo loaded = new ModInfo { Id = "shared_x", Version = "1.0.0", ContentHash = "sha256:aa", Shared = true, Enabled = true };
				ModInfo same = new ModInfo { Id = "shared_x", Version = "1.0.0", ContentHash = "sha256:aa", Shared = true, Enabled = true };
				check(ModHotReloader.CheckSharedHotRestartBlocker(loaded, same) == null, "shared unchanged allowed");
				ModInfo disabled = new ModInfo { Id = "shared_x", Version = "1.0.0", ContentHash = "sha256:aa", Shared = true, Enabled = false };
				string disabledBlocker = ModHotReloader.CheckSharedHotRestartBlocker(loaded, disabled) ?? string.Empty;
				check(disabledBlocker.Contains("停用"), "shared disable blocked");
				ModInfo versionChanged = new ModInfo { Id = "shared_x", Version = "1.1.0", ContentHash = "sha256:aa", Shared = true, Enabled = true };
				string versionBlocker = ModHotReloader.CheckSharedHotRestartBlocker(loaded, versionChanged) ?? string.Empty;
				check(versionBlocker.Contains("版本"), "shared version change blocked");
				ModInfo hashChanged = new ModInfo { Id = "shared_x", Version = "1.0.0", ContentHash = "sha256:bb", Shared = true, Enabled = true };
				string hashBlocker = ModHotReloader.CheckSharedHotRestartBlocker(loaded, hashChanged) ?? string.Empty;
				check(hashBlocker.Contains("哈希"), "shared content hash change blocked");
				ModInfo notShared = new ModInfo { Id = "shared_x", Version = "1.0.0", ContentHash = "sha256:aa", Shared = false, Enabled = true };
				string notSharedBlocker = ModHotReloader.CheckSharedHotRestartBlocker(loaded, notShared) ?? string.Empty;
				check(notSharedBlocker.Contains("shared"), "shared flag removal blocked");

				// ---- 2) 真实热重启：全量卸载非 shared MOD 后按磁盘重新加载 ----
				List<ModLoader.LoadedModState> before = ModLoader.SnapshotLoadedStates();
				HashSet<string> beforeNonShared = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
				Dictionary<string, ModLoader.LoadedModState> sharedStates = new Dictionary<string, ModLoader.LoadedModState>(StringComparer.OrdinalIgnoreCase);
				Dictionary<string, ModLoader.LoadedModState> oldNonSharedStates = new Dictionary<string, ModLoader.LoadedModState>(StringComparer.OrdinalIgnoreCase);
				foreach (ModLoader.LoadedModState state in before)
				{
					if (state == null || state.Info == null) continue;
					if (state.Info.Shared) sharedStates[state.Info.Id] = state;
					else { beforeNonShared.Add(state.Info.Id); oldNonSharedStates[state.Info.Id] = state; }
				}
				int beforeActive = ModLoader.LoadedMods.Count;

				ModHotRestartReport report = ModHotReloader.HotRestart(null, null);
				check(report.Performed && !report.RequiresFullRestart && report.Blockers.Count == 0, "hot restart performed without blockers");
				check(report.FailedCount == 0 && report.Errors.Count == 0 && ModLoader.LastLoadErrors.Count == 0, "hot restart reports no failures");
				check(report.UnloadedCount == beforeNonShared.Count, "all non-shared mods unloaded [" + report.UnloadedCount + "/" + beforeNonShared.Count + "]");

				int stillLoaded = 0;
				// IsModLoaded 仅统计有入口程序集的 MOD（无代码数据 MOD 的 Assembly 为 null），这里用加载状态判断全部已加载条目。
				foreach (string id in beforeNonShared) if (ModLoader.GetLoadedState(id) != null) stillLoaded++;
				check(stillLoaded == beforeNonShared.Count, "all non-shared mods reloaded [" + stillLoaded + "/" + beforeNonShared.Count + "]");
				check(ModLoader.LoadedMods.Count == beforeActive, "active mod count preserved [" + ModLoader.LoadedMods.Count + "/" + beforeActive + "]");

				bool sharedKept = true;
				foreach (KeyValuePair<string, ModLoader.LoadedModState> kv in sharedStates)
				{
					ModLoader.LoadedModState now = ModLoader.GetLoadedState(kv.Key);
					if (now == null || !ReferenceEquals(now, kv.Value)) sharedKept = false;
				}
				check(sharedKept, "shared contract states preserved across hot restart");
				check(report.KeptSharedCount == sharedStates.Count, "kept shared count matches [" + report.KeptSharedCount + "/" + sharedStates.Count + "]");

				int freshInstances = 0;
				foreach (string id in beforeNonShared)
				{
					ModLoader.LoadedModState now = ModLoader.GetLoadedState(id);
					ModLoader.LoadedModState old;
					if (now != null && oldNonSharedStates.TryGetValue(id, out old) && !ReferenceEquals(old, now)) freshInstances++;
				}
				check(beforeNonShared.Count == 0 || freshInstances == beforeNonShared.Count, "non-shared mods are fresh instances [" + freshInstances + "/" + beforeNonShared.Count + "]");

				// 再次热重启仍应成功（幂等），确保可以反复应用管理器变更。
				ModHotRestartReport second = ModHotReloader.HotRestart(null, null);
				check(second.Performed && second.Ok && ModLoader.LoadedMods.Count == beforeActive, "second hot restart is idempotent");

				// ---- 3) 磁盘变更热应用：临时 MOD 的 停用→启用→删除 通过热重启按磁盘状态生效 ----
				string modsDir = ModLoader.ModsDirectory;
				if (!string.IsNullOrEmpty(modsDir) && Directory.Exists(modsDir))
				{
					string tempDir = Path.Combine(modsDir, ".hotrestart_selftest");
					try
					{
						if (Directory.Exists(tempDir)) Directory.Delete(tempDir, true);
						Directory.CreateDirectory(Path.Combine(tempDir, "assets", "hotrestart_selftest", "text"));
						File.WriteAllText(Path.Combine(tempDir, "assets", "hotrestart_selftest", "text", "readme.txt"), "selftest");
						File.WriteAllText(Path.Combine(tempDir, "mod.json"), "{ \"id\": \"hotrestart_selftest\", \"name\": \"HotRestart SelfTest\", \"version\": \"1.0.0\", \"enabled\": false }");
						ModHotRestartReport r1 = ModHotReloader.HotRestart(null, null);
						check(r1.Performed && ModLoader.GetLoadedState("hotrestart_selftest") == null && ModLoader.LoadedMods.Count == beforeActive, "disabled new mod stays unloaded after hot restart");
						File.WriteAllText(Path.Combine(tempDir, "mod.json"), "{ \"id\": \"hotrestart_selftest\", \"name\": \"HotRestart SelfTest\", \"version\": \"1.0.0\", \"enabled\": true }");
						ModHotRestartReport r2 = ModHotReloader.HotRestart(null, null);
						check(r2.Performed && r2.Ok && ModLoader.GetLoadedState("hotrestart_selftest") != null && ModLoader.LoadedMods.Count == beforeActive + 1, "enabled new mod loads on hot restart");
					}
					finally
					{
						try { if (Directory.Exists(tempDir)) Directory.Delete(tempDir, true); } catch { }
					}
					ModHotRestartReport r3 = ModHotReloader.HotRestart(null, null);
					check(r3.Performed && r3.Ok && ModLoader.GetLoadedState("hotrestart_selftest") == null && ModLoader.LoadedMods.Count == beforeActive, "removed mod unloads on hot restart");
				}
			}
			catch (Exception ex)
			{
				failed++;
				fails.Add("exception: " + ex.Message);
			}
			theReport.AppendLine("MOD 热重启自检: " + (failed == 0 ? "通过" : "失败！") + " (" + passed + " passed, " + failed + " failed)"
				+ (failed > 0 ? " [" + string.Join(", ", fails.ToArray()) + "]" : "（共享契约拦截/全量卸载/按磁盘重载/实例换新/共享保留/幂等）"));
			return failed == 0;
		}
	}
}
