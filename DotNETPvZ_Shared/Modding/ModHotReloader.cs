// ============================================================================
// PvZ.NET MOD 热重载器
//
// 能力与边界：
//   PC（DX/GL）：真正的补丁型热重载。卸载旧版本 = Harmony.UnpatchAll(id)
//     + 移除旧程序集的事件/菜单订阅 + 可回收 ALC Unload；随后用新版本 dll
//     重新加载并重新应用 Harmony 补丁。覆盖 dll 或 mod.json 后无需重启游戏。
//   Android：不支持运行时生成 IL（无 Reflection.Emit），补丁 IL 由构建期
//     ModPrepatch 注入；注入的桥接调用按「程序集名｜类型名｜方法名」在运行时
//     解析。因此：只要热替换的新版本保持补丁类型/方法名不变（修改方法体、
//     常量、逻辑），桥接缓存失效后会解析到新版本程序集的方法，实现补丁逻辑
//     热更新；新增/改名补丁目标仍需重新构建 APK。事件型 MOD 两端均可完整热重载。
//
// 触发方式：
//   1. 自动：FileSystemWatcher 监听 Mods 目录下 *.dll / mod.json 的变更，
//      去抖后在游戏主线程（ModEvents.UpdateFrame）执行重载；
//   2. 手动：调用 ModHotReloader.ReloadMod("mod_id")，或 modMenu 面板中的
//      「热重载已修改 MOD」菜单项（Android 无文件监控时也可用）。
//
// MOD 侧约定（可选）：
//   public static void OnModUnloading(Lawn.Modding.ModInfo info) —— 卸载前清理入口；
//   即便不实现，事件处理器与菜单项也会由游戏侧按程序集自动移除。
// ============================================================================
using System;
using System.Collections.Generic;
using System.IO;
using System.Reflection;
using System.Threading;

namespace Lawn.Modding
{
	public static class ModHotReloader
	{
		private static readonly object sLock = new object();
		private static readonly Dictionary<string, DateTime> sPendingChanges = new Dictionary<string, DateTime>(StringComparer.OrdinalIgnoreCase);
		private static readonly object sReloadLock = new object();

		private static FileSystemWatcher sWatcher;
		private static string sBaseDirectory;
		private static bool sUpdateSubscribed;
		private static int sReloadCount;
		private static int sSuccessCount;
		private static string sLastMessage = "";

		/// <summary>已执行的（自动/手动）热重载次数。</summary>
		public static int ReloadCount
		{
			get { return sReloadCount; }
		}

		/// <summary>成功的热重载次数。</summary>
		public static int SuccessCount
		{
			get { return sSuccessCount; }
		}

		/// <summary>最近一次热重载的结果摘要。</summary>
		public static string LastMessage
		{
			get { return sLastMessage; }
		}

		/// <summary>开始监听 MOD 目录变更（幂等）。由 ModLoader.LoadMods 在加载完成后调用。</summary>
		public static void StartWatching(string theBaseDirectory)
		{
			lock (sLock)
			{
				sBaseDirectory = theBaseDirectory;
				if (!sUpdateSubscribed)
				{
					sUpdateSubscribed = true;
					ModEvents.UpdateFrame += OnUpdateFrame;
				}
				if (sWatcher != null)
				{
					return;
				}
				try
				{
					string modsDirectory = Path.Combine(theBaseDirectory, "Mods");
					if (!Directory.Exists(modsDirectory))
					{
						return;
					}
					FileSystemWatcher watcher = new FileSystemWatcher(modsDirectory);
					watcher.IncludeSubdirectories = true;
					watcher.NotifyFilter = NotifyFilters.LastWrite | NotifyFilters.Size | NotifyFilters.FileName | NotifyFilters.CreationTime;
					watcher.Changed += OnFileChanged;
					watcher.Created += OnFileChanged;
					watcher.Deleted += OnFileChanged;
					watcher.Renamed += OnFileRenamed;
					watcher.Error += OnWatcherError;
					watcher.EnableRaisingEvents = true;
					sWatcher = watcher;
					AppendLog("[ModHotReload] 已启用 MOD 目录热重载监听: " + modsDirectory);
				}
				catch (Exception ex)
				{
					AppendLog("[ModHotReload] 启用文件监听失败（仍可手动重载）: " + ex.Message);
				}
			}
		}

		private static void OnWatcherError(object sender, ErrorEventArgs e)
		{
			AppendLog("[ModHotReload] 文件监听错误（忽略，仍可手动重载）: " + (e != null && e.GetException() != null ? e.GetException().Message : "unknown"));
		}

		private static void OnFileRenamed(object sender, RenamedEventArgs e)
		{
			OnFileChanged(sender, e);
		}

		private static void OnFileChanged(object sender, FileSystemEventArgs e)
		{
			try
			{
				string fullPath = e != null ? e.FullPath : null;
				if (string.IsNullOrEmpty(fullPath))
				{
					return;
				}
				string fileName = Path.GetFileName(fullPath);
				if (!fileName.Equals("mod.json", StringComparison.OrdinalIgnoreCase) && !fileName.EndsWith(".dll", StringComparison.OrdinalIgnoreCase))
				{
					return;
				}
				if (fileName.Equals("Lib.Harmony.dll", StringComparison.OrdinalIgnoreCase))
				{
					return;
				}
				string modDir = Path.GetDirectoryName(fullPath);
				string modId = ResolveModId(modDir);
				if (string.IsNullOrEmpty(modId))
				{
					return;
				}
				lock (sLock)
				{
					sPendingChanges[modId] = DateTime.UtcNow;
				}
			}
			catch
			{
				// 文件系统事件回调里的异常绝不能冒泡到监听线程之外
			}
		}

		private static string ResolveModId(string theModDirectory)
		{
			try
			{
				string manifest = Path.Combine(theModDirectory, "mod.json");
				if (File.Exists(manifest))
				{
					ModInfo info = ModLoader.ParseManifestForReload(theModDirectory);
					if (!string.IsNullOrEmpty(info.Id))
					{
						return info.Id;
					}
				}
			}
			catch
			{
				// 清单可能正写到一半，退回到目录名
			}
			return Path.GetFileName(theModDirectory);
		}

		/// <summary>游戏主线程每逻辑帧检查待重载队列，去抖 500ms 后执行。</summary>
		private static void OnUpdateFrame(object sender, ModFrameEventArgs theArgs)
		{
			List<string> ready = null;
			DateTime now = DateTime.UtcNow;
			lock (sLock)
			{
				if (sPendingChanges.Count == 0)
				{
					return;
				}
				foreach (KeyValuePair<string, DateTime> pair in sPendingChanges)
				{
					if ((now - pair.Value).TotalMilliseconds >= 500.0)
					{
						if (ready == null)
						{
							ready = new List<string>();
						}
						ready.Add(pair.Key);
					}
				}
				if (ready != null)
				{
					for (int i = 0; i < ready.Count; i++)
					{
						sPendingChanges.Remove(ready[i]);
					}
				}
			}
			if (ready == null)
			{
				return;
			}
			for (int i = 0; i < ready.Count; i++)
			{
				try
				{
					ReloadMod(ready[i]);
				}
				catch
				{
				}
			}
		}

		/// <summary>手动请求重载（排队到下一个逻辑帧执行）。</summary>
		public static void RequestReload(string theModId)
		{
			if (string.IsNullOrEmpty(theModId))
			{
				return;
			}
			lock (sLock)
			{
				sPendingChanges[theModId] = DateTime.MinValue;
			}
		}

		/// <summary>重载所有当前已加载的 MOD（每个独立隔离，单个失败不影响其他）。</summary>
		public static int ReloadAllLoadedMods()
		{
			int success = 0;
			List<ModLoader.LoadedModState> states = ModLoader.SnapshotLoadedStates();
			for (int i = 0; i < states.Count; i++)
			{
				try
				{
					if (ReloadMod(states[i].Info.Id))
					{
						success++;
					}
				}
				catch
				{
				}
			}
			return success;
		}

		/// <summary>
		/// 热重载单个 MOD（必须由游戏主线程调用；自动监听路径已保证在 UpdateFrame 内）。
		/// 旧版本：触发 ModUnloading → 调用可选 OnModUnloading 入口 → 撤销 Harmony 补丁
		/// → 自动移除旧程序集的事件/菜单订阅 → 注销状态并 Unload。
		/// 新版本：重新读取 mod.json → 从内存流加载 dll（不锁定文件）→ 重新应用补丁 → 调用 OnModLoaded。
		/// </summary>
		public static bool ReloadMod(string theModId)
		{
			if (string.IsNullOrEmpty(theModId))
			{
				return false;
			}
			lock (sReloadLock)
			{
				sReloadCount++;
				ModLoader.LoadedModState old = ModLoader.GetLoadedState(theModId);
				string modDir = old != null ? old.Directory : FindModDirectory(theModId);
				if (string.IsNullOrEmpty(modDir) || !Directory.Exists(modDir))
				{
					Fail(theModId, old != null ? old.Info : null, "找不到 MOD 目录: " + theModId);
					return false;
				}
				Action<string> logLine = delegate(string line)
				{
					AppendLog(line);
					try
					{
						Console.WriteLine(line);
					}
					catch
					{
					}
				};
				logLine("[ModHotReload] === 开始热重载 " + theModId + " ===");

				// ---------- 1. 卸载旧版本 ----------
				if (old != null)
				{
					using (ModContext.Push(old.Info.Id, old.Info.Name, old.Assembly))
					{
						ModEvents.RaiseModUnloading(old.Info);
						InvokeUnloadingEntry(old.Assembly, old.Info, logLine);
						ModCleanupRegistry.RunOwnerCleanup(old.Info.Id, logLine);
						ModContentRegistry.UnregisterByOwner(old.Info.Id);
						ModConfigRegistry.RemoveByOwner(old.Info.Id);
						ModLevelRegistry.UnregisterByOwner(old.Info.Id);
						ModStatusRegistry.UnregisterStatusesByOwner(old.Info.Id);
						ModSpawnApi.RemoveHandlersByOwner(old.Info.Id);
						ModAlmanacRegistry.UnregisterByOwner(old.Info.Id);
						EliteWavesApi.RemoveByOwner(old.Info.Id);
						ModArmorRegistry.RemoveArmorsByOwner(old.Info.Id);
						ModSavePersistence.PurgeOwner(old.Info.Id);
						ModServiceRegistry.RemoveByOwner(old.Info.Id);
					}
					ModEvents.RemoveHandlersFromAssembly(old.Assembly);
					ModArmorEvents.RemoveHandlersFromAssembly(old.Assembly);
					ModMenuRegistry.RemoveItemsByOwner(old.Info.Id);
					ModHooks.RemoveHandlersFromAssembly(old.Assembly);
					ModDynamicHooks.RemoveHandlersFromAssembly(old.Assembly);
					ModMenuRegistry.RemoveItemsFromAssembly(old.Assembly);
#if !ANDROID
					try
					{
						if (old.Harmony != null)
						{
							old.Harmony.UnpatchAll(old.Harmony.Id);
							logLine("[ModHotReload] 已撤销旧版本 Harmony 补丁: " + old.Harmony.Id);
						}
					}
					catch (Exception ex)
					{
						logLine("[ModHotReload] 撤销旧补丁出错（继续）: " + ex.Message);
					}
#endif
					ModLoader.UnregisterState(old, logLine);
				}

				// ---------- 2. 加载新版本 ----------
				ModLoadResult result = new ModLoadResult();
				ModInfo newInfo = old != null ? old.Info : null;
				bool ok = false;
				string error = null;
				try
				{
					ModInfo info = ModLoader.ParseManifestForReload(modDir);
					if (string.IsNullOrEmpty(info.Id))
					{
						info.Id = Path.GetFileName(modDir);
					}
					newInfo = info;
					if (!info.Enabled)
					{
						// 清单被改为禁用：只卸载，不重新加载
						RemoveLoadedModInfo(info.Id);
						logLine("[ModHotReload] MOD 已在清单中禁用，已卸载: " + info.Id);
						ok = true;
					}
					else
					{
						ModLoader.LoadOneMod(info, modDir, result, logLine);
						if (result.FailedCount > 0 || result.Errors.Count > 0)
						{
							error = string.Join("; ", result.Errors.ToArray());
						}
						ModLoader.ReplaceLoadedModInfo(info);
						ok = result.FailedCount == 0;
					}
				}
				catch (Exception ex)
				{
					error = ex.Message;
					logLine("[ModHotReload][错误] " + theModId + " 新版本加载失败: " + ex);
				}

				// ---------- 3. 回收 ----------
				GC.Collect();
				GC.WaitForPendingFinalizers();
				GC.Collect();

				if (ok)
				{
					sSuccessCount++;
					logLine("[ModHotReload] 热重载成功: " + theModId + (newInfo != null ? " v" + newInfo.Version : ""));
				}
				else
				{
					logLine("[ModHotReload] 热重载失败: " + theModId + " - " + error);
				}
				sLastMessage = (newInfo != null ? newInfo.Id + " v" + newInfo.Version : theModId) + (ok ? " 重载成功" : " 重载失败: " + error);
				ModEvents.RaiseModReloaded(newInfo ?? new ModInfo { Id = theModId }, ok, error);
				return ok;
			}
		}

		private static void Fail(string theModId, ModInfo theInfo, string theError)
		{
			sLastMessage = theModId + " " + theError;
			AppendLog("[ModHotReload][错误] " + theModId + ": " + theError);
			try
			{
				ModEvents.RaiseModReloaded(theInfo ?? new ModInfo { Id = theModId }, false, theError);
			}
			catch
			{
			}
		}

		private static void InvokeUnloadingEntry(Assembly theAssembly, ModInfo theMod, Action<string> theLog)
		{
			if (theAssembly == null)
			{
				return;
			}
			try
			{
				foreach (Type type in theAssembly.GetTypes())
				{
					MethodInfo entry = type.GetMethod("OnModUnloading", BindingFlags.Public | BindingFlags.Static, null, new Type[] { typeof(ModInfo) }, null);
					if (entry == null)
					{
						continue;
					}
					try
					{
						entry.Invoke(null, new object[] { theMod });
						theLog("[ModHotReload] 旧版本清理入口 OnModUnloading 已调用 (" + type.FullName + ")");
					}
					catch (Exception ex)
					{
						theLog("[ModHotReload] OnModUnloading 异常（隔离）: " + ex.Message);
					}
				}
			}
			catch
			{
			}
		}

		private static string FindModDirectory(string theModId)
		{
			string baseDir = sBaseDirectory ?? AppDomain.CurrentDomain.BaseDirectory;
			string modsDir = Path.Combine(baseDir, "Mods");
			if (!Directory.Exists(modsDir))
			{
				return null;
			}
			foreach (string dir in Directory.GetDirectories(modsDir))
			{
				try
				{
					string manifest = Path.Combine(dir, "mod.json");
					if (!File.Exists(manifest))
					{
						continue;
					}
					ModInfo info = ModLoader.ParseManifestForReload(dir);
					if (string.Equals(info.Id, theModId, StringComparison.OrdinalIgnoreCase) || string.Equals(Path.GetFileName(dir), theModId, StringComparison.OrdinalIgnoreCase))
					{
						return dir;
					}
				}
				catch
				{
				}
			}
			return null;
		}

		private static void RemoveLoadedModInfo(string theModId)
		{
			// 用 ReplaceLoadedModInfo 的反向操作：传入同 Id 的空信息不合适，这里直接靠空禁用没有条目；
			// LoadedMods 只增不减的旧条目通过 ModLoader 的内部辅助替换为空。
			ModLoader.RemoveLoadedModInfo(theModId);
		}

		private static void AppendLog(string theLine)
		{
			try
			{
				string baseDir = sBaseDirectory ?? AppDomain.CurrentDomain.BaseDirectory;
				lock (sLock)
				{
					File.AppendAllText(Path.Combine(baseDir, ModLoader.LogFileName),
						DateTime.Now.ToString("yyyy-MM-dd HH:mm:ss") + " " + theLine + "\r\n");
				}
			}
			catch
			{
			}
		}
	}
}
