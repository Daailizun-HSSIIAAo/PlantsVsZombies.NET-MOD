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
					watcher.NotifyFilter = NotifyFilters.LastWrite | NotifyFilters.Size | NotifyFilters.FileName | NotifyFilters.DirectoryName | NotifyFilters.CreationTime;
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
			AppendLog("[ModHotReload] 文件监听错误，重建监听器: " + (e != null && e.GetException() != null ? e.GetException().Message : "unknown"));
			try
			{
				string baseDir;
				lock (sLock)
				{
					baseDir = sBaseDirectory;
					// 仅处理当前 watcher 的错误，旧实例 Dispose 后残留回调不再重复重建。
					if (sender != null && sWatcher != null && !object.ReferenceEquals(sender, sWatcher)) return;
					if (sWatcher != null) { try { sWatcher.EnableRaisingEvents = false; sWatcher.Dispose(); } catch { } sWatcher = null; }
				}
				// 缓冲溢出等错误后系统不再可靠投递后续事件，立即重建；已有 pending 保留按去抖继续。
				if (!string.IsNullOrEmpty(baseDir)) StartWatching(baseDir);
			}
			catch (Exception ex) { AppendLog("[ModHotReload] 重建监听器失败（可手动重载）: " + ex.Message); }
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
				// 目录整体复制/移入通常不再逐文件触发内部 .dll 事件；对新出现的 MOD 目录直接解析清单并排队（热安装/目录改名）。
				if (Directory.Exists(fullPath))
				{
					if (!File.Exists(Path.Combine(fullPath, "mod.json"))) return;
					string dirModId = ResolveModId(fullPath);
					if (!string.IsNullOrEmpty(dirModId))
					{
						ModLoader.LoadedModState dirShared = ModLoader.GetLoadedState(dirModId);
						if (dirShared == null || dirShared.Info == null || !dirShared.Info.Shared)
						{
							lock (sLock) { sPendingChanges[dirModId] = DateTime.UtcNow; }
						}
					}
					return;
				}
				string fileName = Path.GetFileName(fullPath);
				// 已加载 MOD 的整个目录被删除/移走：清除尚未触发的重载排队，避免去抖结束后对不存在目录反复失败。
				if (e != null && e.ChangeType == WatcherChangeTypes.Deleted && !Directory.Exists(fullPath) && !fileName.Equals("mod.json", StringComparison.OrdinalIgnoreCase) && !fileName.EndsWith(".dll", StringComparison.OrdinalIgnoreCase))
				{
					string removedId = ResolveModId(fullPath);
					ModLoader.LoadedModState removedState = !string.IsNullOrEmpty(removedId) ? ModLoader.GetLoadedState(removedId) : null;
					string normalizedRemoved = Path.GetFullPath(fullPath).TrimEnd(Path.DirectorySeparatorChar, Path.AltDirectorySeparatorChar);
					string normalizedState = removedState != null && !string.IsNullOrEmpty(removedState.Directory) ? Path.GetFullPath(removedState.Directory).TrimEnd(Path.DirectorySeparatorChar, Path.AltDirectorySeparatorChar) : null;
					if (normalizedState != null && string.Equals(normalizedRemoved, normalizedState, StringComparison.OrdinalIgnoreCase))
					{
						lock (sLock) { sPendingChanges.Remove(removedId); }
						AppendLog("[ModHotReload] MOD 目录已移除，已取消待处理重载（需禁用/卸载该 MOD）: " + removedId);
					}
					return;
				}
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
				ModLoader.LoadedModState sharedState = ModLoader.GetLoadedState(modId);
				if (sharedState != null && sharedState.Info != null && sharedState.Info.Shared) return;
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
				if (states[i] != null && states[i].Info != null && states[i].Info.Shared) continue;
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
				if (old != null && old.Info != null && old.Info.Shared)
				{
					// shared 常驻 Default ALC 不能换代；但清单明确禁用时允许走只卸载/撤销授权路径，不能把 shared 永久锁死。
					bool sharedDisabled = false;
					try { sharedDisabled = !string.IsNullOrEmpty(modDir) && Directory.Exists(modDir) && !ModLoader.ParseManifestForReload(modDir).Enabled; } catch { }
					if (!sharedDisabled)
					{
						AppendLog("[ModHotReload] 拒绝热重载 shared MOD（需完整重启）: " + theModId);
						Fail(theModId, old.Info, "shared MOD 不支持热重载，请重启游戏");
						return false;
					}
				}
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

				// 新版清单/硬依赖预检在任何旧版拆卸之前完成：坏 JSON 或缺失依赖不能先把仍在工作的旧版拆掉。
				try
				{
					string previewManifest = Path.Combine(modDir, "mod.json");
					if (File.Exists(previewManifest))
					{
						ModInfo preview = ModLoader.ParseManifestForReload(modDir);
						if (preview != null && preview.Enabled && preview.Dependencies != null)
						{
							foreach (string dep in preview.Dependencies)
							{
								if (string.IsNullOrEmpty(dep)) continue;
								if (ModLoader.GetLoadedState(dep) == null)
								{
									Fail(theModId, old != null ? old.Info : null, "新版清单缺少或未成功加载硬依赖 MOD: " + dep + "；保留旧版");
									return false;
								}
							}
						}
						if (preview != null && preview.Enabled)
						{
							// 入口程序集存在性/托管元数据合法性也在拆旧前预检；缺失或半写 DLL 时旧版继续工作，等待下一次文件事件。
							string entryPath = null;
							if (!string.IsNullOrEmpty(preview.Assembly) && !Path.IsPathRooted(preview.Assembly)) entryPath = Path.Combine(modDir, preview.Assembly);
							else if (string.IsNullOrEmpty(preview.Assembly)) entryPath = Array.Find(Directory.GetFiles(modDir, "*.dll"), f => !Path.GetFileName(f).Equals("Lib.Harmony.dll", StringComparison.OrdinalIgnoreCase) && !Path.GetFileName(f).StartsWith("0_", StringComparison.Ordinal));
							if (string.IsNullOrEmpty(entryPath) || !File.Exists(entryPath)) { Fail(theModId, old != null ? old.Info : null, "新版入口程序集不存在，保留旧版: " + (entryPath ?? "<none>")); return false; }
							try { System.Reflection.AssemblyName.GetAssemblyName(entryPath); }
							catch (Exception badImage) { Fail(theModId, old != null ? old.Info : null, "新版入口程序集不是有效托管程序集，保留旧版: " + badImage.Message); return false; }
						}
					}
				}
				catch (Exception previewError)
				{
					// 写入半途的临时清单可能暂时不可解析：拒绝本次换代并保留旧版，下次文件事件再重试。
					Fail(theModId, old != null ? old.Info : null, "新版清单预检失败，保留旧版: " + previewError.Message);
					return false;
				}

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
						ModMapRegistry.UnregisterByOwner(old.Info.Id);
						ModSeedPacketStyleRegistry.UnregisterByOwner(old.Info.Id);
						ModWaveApi.ClearWavePlansByOwner(old.Info.Id);
						ModVanillaObjectApi.UnregisterByOwner(old.Info.Id);
						ModOwnedRuntimeSettings.UnregisterByOwner(old.Info.Id);
						ModStatusEvents.RemoveByOwner(old.Info.Id);
						ModZombieDamageApi.RemoveHandlersByOwner(old.Info.Id);
						ModPlantDamageApi.RemoveHandlersByOwner(old.Info.Id);
						ModLevelRegistry.UnregisterByOwner(old.Info.Id);
						ModStatusRegistry.UnregisterStatusesByOwner(old.Info.Id);
						ModSpawnApi.RemoveHandlersByOwner(old.Info.Id);
						ModAlmanacRegistry.UnregisterByOwner(old.Info.Id);
						EliteWavesApi.RemoveByOwner(old.Info.Id);
						ModArmorRegistry.RemoveArmorsByOwner(old.Info.Id);
						ModGridApi.ClearGridAttributesByOwner(old.Info.Id);
						ModGridItemApi.ClearGridItemsByOwner(old.Info.Id);
						ModCoinApi.ClearCoinsByOwner(old.Info.Id);
						ModSavePersistence.PurgeOwner(old.Info.Id);
						ModServiceRegistry.RemoveByOwner(old.Info.Id);
					}
					ModEvents.RemoveHandlersFromAssembly(old.Assembly);
					ModArmorEvents.RemoveHandlersFromAssembly(old.Assembly);
					ModMenuRegistry.RemoveItemsByOwner(old.Info.Id);
					ModMenuRegistry.RemovePagesByOwner(old.Info.Id);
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
						ModLoader.InvalidateSharedProvider(info.Id);
						RemoveLoadedModInfo(info.Id);
						logLine("[ModHotReload] MOD 已在清单中禁用，已卸载: " + info.Id);
						ok = true;
					}
					else
					{
						// 热安装/热重载与启动路径一致：硬依赖必须当前已成功加载，不能只相信磁盘上存在清单。
						if (info.Dependencies != null)
						{
							foreach (string dep in info.Dependencies)
							{
								if (string.IsNullOrEmpty(dep)) continue;
								if (ModLoader.GetLoadedState(dep) == null)
									throw new InvalidOperationException("缺少或未成功加载硬依赖 MOD: " + dep);
							}
						}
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
