// ============================================================================
// PvZ.NET MOD 热重载器
//
// 能力与边界：
//   PC（DX/GL）：真正的补丁型热重载。旧版本退役后卸载旧程序集、撤销 Harmony 补丁、
//     清理注册/事件/Hook；新版本先阶段化预检/加载到全新 ALC，成功后才退役旧版并提交；
//     新版本提交失败时回滚新版副作用并恢复旧版运行。
//   Android：不支持运行时生成 IL，补丁 IL 由构建期 ModPrepatch 注入；热替换保持
//     类型/方法名不变即可更新逻辑。
//
// 文件监听（A-10）：
//   * 以加载目录作为稳定身份追踪旧实例，mod.json 改 Id 不再找不到旧版；
//   * 目录级 Deleted/Renamed（整个 MOD 目录被删除/移走/改名）会安全卸载旧版并级联清理下游；
//   * 新清单/程序集需在两次观测间保持字节/签名稳定后才尝试换代；截断保存、文件占用等
//     瞬时失败保留旧版并退避重试，不把不可达旧实例留在内存里；
//   * 依赖其它 MOD 的已加载实例在 provider 成功换代后传播重载，provider 卸载时级联卸载。
// ============================================================================
using System;
using System.Collections.Generic;
using System.IO;
using System.Reflection;
using System.Text;
using System.Threading;

namespace Lawn.Modding
{
	public static partial class ModHotReloader
	{
		private sealed class PendingChange
		{
			public string Key;
			public string Directory;
			public string HintId;
			public bool Removal;
			public bool Manual;
			public DateTime DueUtc;
			public DateTime StableSinceUtc;
			public string LastSignature;
			public int Attempts;
		}

		private static readonly object sLock = new object();
		private static readonly Dictionary<string, PendingChange> sPendingChanges = new Dictionary<string, PendingChange>(StringComparer.OrdinalIgnoreCase);
		private static readonly object sReloadLock = new object();

		private static FileSystemWatcher sWatcher;
		private static string sBaseDirectory;
		private static bool sUpdateSubscribed;
		private static int sReloadCount;
		private static int sSuccessCount;
		private static string sLastMessage = "";
		private const int MaxReloadRetries = 30;

		/// <summary>热重载处理的累计次数（自动/手动，包含目录移除等卸载处理以及失败的尝试）。</summary>
		public static int ReloadCount { get { return sReloadCount; } }
		/// <summary>成功完成的处理次数（成功换代，以及成功卸载旧版、清单已禁用无需加载等情况）。</summary>
		public static int SuccessCount { get { return sSuccessCount; } }
		/// <summary>最近一次热重载或卸载处理的结果摘要。</summary>
		public static string LastMessage { get { return sLastMessage; } }

		private static string NormalizeDirectory(string theDirectory)
		{
			if (string.IsNullOrEmpty(theDirectory)) return string.Empty;
			try { return Path.GetFullPath(theDirectory).TrimEnd(Path.DirectorySeparatorChar, Path.AltDirectorySeparatorChar); }
			catch { return theDirectory.TrimEnd(Path.DirectorySeparatorChar, Path.AltDirectorySeparatorChar); }
		}

		private static void WriteLog(string theLine)
		{
			AppendLog(theLine);
			try { Console.WriteLine(theLine); } catch { }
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
					using (ModContext.Activate(new ModOwner("pvz", "PvZ Engine", typeof(ModHotReloader).Assembly)))
						ModEvents.UpdateFrame += OnUpdateFrame;
				}
				if (sWatcher != null) return;
				try
				{
					string modsDirectory = Path.Combine(theBaseDirectory, "Mods");
					if (!Directory.Exists(modsDirectory)) return;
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
					if (sender != null && sWatcher != null && !object.ReferenceEquals(sender, sWatcher)) return;
					if (sWatcher != null) { try { sWatcher.EnableRaisingEvents = false; sWatcher.Dispose(); } catch { } sWatcher = null; }
				}
				if (!string.IsNullOrEmpty(baseDir)) StartWatching(baseDir);
			}
			catch (Exception ex) { AppendLog("[ModHotReload] 重建监听器失败（可手动重载）: " + ex.Message); }
		}

		private static string PendingKey(string theDirectory, string theId)
		{
			if (!string.IsNullOrEmpty(theDirectory)) return "dir:" + NormalizeDirectory(theDirectory).ToLowerInvariant();
			return "id:" + (theId ?? string.Empty).ToLowerInvariant();
		}

		private static void Enqueue(string theDirectory, string theHintId, bool theRemoval, bool theManual)
		{
			string key = PendingKey(theDirectory, theHintId);
			DateTime now = DateTime.UtcNow;
			lock (sLock)
			{
				// 之后发生的文件事件必须能在当前这次重载完成后继续保留。
				PendingChange p = new PendingChange { Key = key };
				sPendingChanges[key] = p;
				p.Directory = theDirectory;
				p.HintId = theHintId;
				p.Removal = theRemoval;
				p.Manual = theManual;
				p.LastSignature = null;
				p.StableSinceUtc = now;
				p.Attempts = 0;
				p.DueUtc = theManual ? DateTime.MinValue : (theRemoval ? now : now.AddMilliseconds(100));
			}
		}

		private static void RemovePending(PendingChange p)
		{
			if (p == null) return;
			lock (sLock)
			{
				PendingChange current;
				if (sPendingChanges.TryGetValue(p.Key, out current) && object.ReferenceEquals(current, p)) sPendingChanges.Remove(p.Key);
			}
		}

		private static ModLoader.LoadedModState FindLoadedStateForPathOrAncestor(string thePath)
		{
			string normalized = NormalizeDirectory(thePath);
			if (normalized.Length == 0) return null;
			foreach (ModLoader.LoadedModState st in ModLoader.SnapshotLoadedStates())
			{
				if (st == null || string.IsNullOrEmpty(st.Directory)) continue;
				string dir = NormalizeDirectory(st.Directory);
				if (string.Equals(normalized, dir, StringComparison.OrdinalIgnoreCase)
					|| normalized.StartsWith(dir + Path.DirectorySeparatorChar, StringComparison.OrdinalIgnoreCase))
					return st;
			}
			return null;
		}

		private static void OnFileRenamed(object sender, RenamedEventArgs e)
		{
			try
			{
				if (DateTime.UtcNow.Ticks < Interlocked.Read(ref sSuppressWatcherUntilTicks)) return;
				if (e == null) return;
				string oldFull = e.OldFullPath;
				string newFull = e.FullPath;
				if (!string.IsNullOrEmpty(oldFull))
				{
					ModLoader.LoadedModState oldState = ModLoader.GetLoadedStateByDirectory(oldFull);
					if (oldState != null)
					{
						// 目录改名/移走：旧目录身份对应实例必须退役，新目录若含清单再走安装/换代流程。
						Enqueue(oldState.Directory, oldState.Info != null ? oldState.Info.Id : null, true, false);
					}
					else
					{
						string oldParent = Path.GetDirectoryName(oldFull);
						ModLoader.LoadedModState parentState = ModLoader.GetLoadedStateByDirectory(oldParent);
						if (parentState != null && Directory.Exists(oldParent))
						{
							string oldName = Path.GetFileName(oldFull);
							string newName = Path.GetFileName(newFull);
							if (IsWatchedFileName(oldName) || IsWatchedFileName(newName))
								Enqueue(parentState.Directory, parentState.Info != null ? parentState.Info.Id : null, false, false);
						}
					}
				}
				if (!string.IsNullOrEmpty(newFull))
				{
					if (Directory.Exists(newFull))
					{
						if (File.Exists(Path.Combine(newFull, "mod.json")))
						{
							ModLoader.LoadedModState existing = ModLoader.GetLoadedStateByDirectory(newFull);
							string hint = existing != null && existing.Info != null ? existing.Info.Id : ResolveModId(newFull);
							if (!string.IsNullOrEmpty(hint)) Enqueue(newFull, hint, false, false);
						}
					}
					else
					{
						OnFileChanged(sender, new FileSystemEventArgs(WatcherChangeTypes.Created, Path.GetDirectoryName(newFull), Path.GetFileName(newFull)));
					}
				}
			}
			catch { }
		}

		private static bool IsWatchedFileName(string fileName)
		{
			return !string.IsNullOrEmpty(fileName)
				&& (fileName.Equals("mod.json", StringComparison.OrdinalIgnoreCase) || fileName.EndsWith(".dll", StringComparison.OrdinalIgnoreCase))
				&& !fileName.Equals("Lib.Harmony.dll", StringComparison.OrdinalIgnoreCase);
		}

		private static void OnFileChanged(object sender, FileSystemEventArgs e)
		{
			try
			{
				if (DateTime.UtcNow.Ticks < Interlocked.Read(ref sSuppressWatcherUntilTicks)) return;
				if (e == null) return;
				string fullPath = e.FullPath;
				if (string.IsNullOrEmpty(fullPath)) return;

				if (!Directory.Exists(fullPath) && !File.Exists(fullPath))
				{
					// 路径已不存在：优先识别“已加载的整个 MOD 目录被删除/移走”（目录级 Deleted 事件可能只带目录路径）。
					ModLoader.LoadedModState direct = ModLoader.GetLoadedStateByDirectory(fullPath);
					if (direct != null)
					{
						Enqueue(direct.Directory, direct.Info != null ? direct.Info.Id : null, true, false);
						return;
					}
					ModLoader.LoadedModState ancestor = FindLoadedStateForPathOrAncestor(fullPath);
					if (ancestor != null && !Directory.Exists(ancestor.Directory))
					{
						Enqueue(ancestor.Directory, ancestor.Info != null ? ancestor.Info.Id : null, true, false);
						return;
					}
					string parent = Path.GetDirectoryName(fullPath);
					if (!string.IsNullOrEmpty(parent) && Directory.Exists(parent))
					{
						ModLoader.LoadedModState parentState = ModLoader.GetLoadedStateByDirectory(parent);
						if (parentState != null && IsWatchedFileName(Path.GetFileName(fullPath)))
						{
							Enqueue(parentState.Directory, parentState.Info != null ? parentState.Info.Id : null, false, false);
						}
					}
					return;
				}

				if (Directory.Exists(fullPath))
				{
					if (!File.Exists(Path.Combine(fullPath, "mod.json")))
					{
						// 目录刚创建/正在复制：已有已加载实例时等待稳定后再判断，新目录等待后续文件事件。
						ModLoader.LoadedModState existing = ModLoader.GetLoadedStateByDirectory(fullPath);
						if (existing != null && existing.Info != null) Enqueue(fullPath, existing.Info.Id, false, false);
						return;
					}
					ModLoader.LoadedModState loaded = ModLoader.GetLoadedStateByDirectory(fullPath);
					string hint = loaded != null && loaded.Info != null ? loaded.Info.Id : ResolveModId(fullPath);
					if (string.IsNullOrEmpty(hint)) return;
					if (loaded != null && loaded.Info != null && loaded.Info.Shared)
					{
						try { if (ModLoader.ParseManifestForReload(fullPath).Enabled) return; } catch { return; }
					}
					Enqueue(fullPath, hint, false, false);
					return;
				}

				string fileName = Path.GetFileName(fullPath);
				if (!IsWatchedFileName(fileName)) return;
				string modDir = Path.GetDirectoryName(fullPath);
				if (string.IsNullOrEmpty(modDir)) return;
				ModLoader.LoadedModState state = ModLoader.GetLoadedStateByDirectory(modDir);
				string modId = state != null && state.Info != null ? state.Info.Id : ResolveModId(modDir);
				if (string.IsNullOrEmpty(modId)) return;
				if (state != null && state.Info != null && state.Info.Shared)
				{
					try { if (ModLoader.ParseManifestForReload(modDir).Enabled) return; } catch { return; }
				}
				Enqueue(modDir, modId, false, false);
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
					if (!string.IsNullOrEmpty(info.Id)) return info.Id;
				}
			}
			catch
			{
				// 清单可能正写到一半，退回到目录名
			}
			return Path.GetFileName(theModDirectory);
		}

		private static byte[] ReadAllBytesShared(string thePath)
		{
			using (FileStream fs = new FileStream(thePath, FileMode.Open, FileAccess.Read, FileShare.Read))
			using (MemoryStream ms = new MemoryStream())
			{
				fs.CopyTo(ms);
				return ms.ToArray();
			}
		}

		private static uint HashBytes(byte[] theBytes)
		{
			uint hash = 2166136261u;
			if (theBytes != null) for (int i = 0; i < theBytes.Length; i++) { hash ^= theBytes[i]; hash *= 16777619u; }
			return hash;
		}

		/// <summary>读取清单与顶层 DLL 的内容/长度/时间签名：文件被占用、截断或仍在写入时无法读取或不稳定。</summary>
		private static bool TryComputeDirectorySignature(string theDirectory, out string theSignature, out string theError)
		{
			theSignature = null; theError = null;
			try
			{
				if (!Directory.Exists(theDirectory)) { theError = "目录不存在"; return false; }
				string manifest = Path.Combine(theDirectory, "mod.json");
				if (!File.Exists(manifest)) { theError = "mod.json 不存在"; return false; }
				byte[] mb = ReadAllBytesShared(manifest);
				StringBuilder sb = new StringBuilder();
				sb.Append("m:").Append(mb.Length).Append(':').Append(HashBytes(mb).ToString("X8")).Append(';');
				string[] dlls = Directory.GetFiles(theDirectory, "*.dll");
				Array.Sort(dlls, StringComparer.OrdinalIgnoreCase);
				for (int i = 0; i < dlls.Length; i++)
				{
					FileInfo fi = new FileInfo(dlls[i]);
					byte[] db = ReadAllBytesShared(dlls[i]);
					sb.Append(Path.GetFileName(dlls[i]).ToLowerInvariant()).Append(':').Append(fi.Length).Append(':').Append(fi.LastWriteTimeUtc.Ticks).Append(':').Append(HashBytes(db).ToString("X8")).Append(';');
				}
				theSignature = sb.ToString();
				return true;
			}
			catch (Exception ex) { theError = ex.Message; return false; }
		}

		/// <summary>游戏主线程每逻辑帧检查待重载队列：等待文件稳定后执行；失败退避重试。</summary>
		private static void OnUpdateFrame(object sender, ModFrameEventArgs theArgs)
		{
			DateTime now = DateTime.UtcNow;
			List<PendingChange> ready = null;
			lock (sLock)
			{
				foreach (PendingChange p in sPendingChanges.Values)
				{
					if (p.DueUtc <= now)
					{
						if (ready == null) ready = new List<PendingChange>();
						ready.Add(p);
					}
				}
			}
			if (ready == null) return;
			for (int i = 0; i < ready.Count; i++)
			{
				PendingChange p = ready[i];
				try
				{
					// 同一 key 可能在处理期间被新事件替换。
					bool stillPending;
					lock (sLock) { PendingChange cur; stillPending = sPendingChanges.TryGetValue(p.Key, out cur) && object.ReferenceEquals(cur, p); }
					if (!stillPending) continue;

					if (!p.Removal && !p.Manual && !string.IsNullOrEmpty(p.Directory) && !Directory.Exists(p.Directory))
					{
						ModLoader.LoadedModState old = ModLoader.GetLoadedStateByDirectory(p.Directory);
						if (old != null) p.Removal = true;
						else if (!string.IsNullOrEmpty(p.HintId) && ModLoader.GetLoadedState(p.HintId) != null) p.Removal = true;
						else { RemovePending(p); continue; }
					}

					if (p.Removal)
					{
						string reason = "MOD 目录已被删除、移走或改名";
						ModLoader.LoadedModState old = !string.IsNullOrEmpty(p.Directory) ? ModLoader.GetLoadedStateByDirectory(p.Directory) : null;
						if (old == null && string.IsNullOrEmpty(p.Directory) && !string.IsNullOrEmpty(p.HintId)) old = ModLoader.GetLoadedState(p.HintId);
						// 目录改名后同 Id 可能已在新目录重新加载；旧目录的延迟移除绝不能卸载新目录实例。
						if (old != null && !string.IsNullOrEmpty(p.Directory) && !string.IsNullOrEmpty(old.Directory)
							&& !string.Equals(NormalizeDirectory(old.Directory), NormalizeDirectory(p.Directory), StringComparison.OrdinalIgnoreCase))
							old = null;
						lock (sReloadLock)
						{
							sReloadCount++;
							if (old != null) RemoveLoadedStateInternal(old, reason, WriteLog);
						}
						RemovePending(p);
						continue;
					}

					if (!p.Manual && !string.IsNullOrEmpty(p.Directory))
					{
						string sig, sigError;
						if (!TryComputeDirectorySignature(p.Directory, out sig, out sigError))
						{
							// 文件被独占/截断：保持旧版运行，稍后重试。
							lock (sLock)
							{
								if (sPendingChanges.TryGetValue(p.Key, out PendingChange cur) && object.ReferenceEquals(cur, p))
								{
									p.LastSignature = null;
									p.StableSinceUtc = DateTime.UtcNow;
									p.DueUtc = DateTime.UtcNow.AddMilliseconds(120);
								}
							}
							continue;
						}
						DateTime stableNow = DateTime.UtcNow;
						if (!string.Equals(p.LastSignature, sig, StringComparison.Ordinal))
						{
							lock (sLock)
							{
								if (sPendingChanges.TryGetValue(p.Key, out PendingChange cur) && object.ReferenceEquals(cur, p))
								{
									p.LastSignature = sig;
									p.StableSinceUtc = stableNow;
									p.DueUtc = stableNow.AddMilliseconds(150);
								}
							}
							continue;
						}
						if ((stableNow - p.StableSinceUtc).TotalMilliseconds < 120.0)
						{
							lock (sLock)
							{
								if (sPendingChanges.TryGetValue(p.Key, out PendingChange cur) && object.ReferenceEquals(cur, p))
									p.DueUtc = p.StableSinceUtc.AddMilliseconds(120);
							}
							continue;
						}
					}

					bool ok;
					lock (sReloadLock)
					{
						ok = ReloadModInternal(p.HintId, p.Directory, WriteLog, new HashSet<string>(StringComparer.OrdinalIgnoreCase), true);
					}
					if (ok || p.Manual)
					{
						RemovePending(p);
						continue;
					}
					lock (sLock)
					{
						if (sPendingChanges.TryGetValue(p.Key, out PendingChange cur) && object.ReferenceEquals(cur, p))
						{
							p.Attempts++;
							if (p.Attempts >= MaxReloadRetries)
							{
								AppendLog("[ModHotReload] 多次退避重试仍失败，停止自动重试（旧版保留，等待后续文件事件）: " + (p.HintId ?? p.Directory));
								sPendingChanges.Remove(p.Key);
							}
							else
							{
								int shift = Math.Min(3, p.Attempts - 1);
								int delay = Math.Min(2000, 250 * (1 << shift));
								p.LastSignature = null;
								p.StableSinceUtc = DateTime.UtcNow;
								p.DueUtc = DateTime.UtcNow.AddMilliseconds(delay);
							}
						}
					}
				}
				catch
				{
				}
			}
		}

		/// <summary>手动请求重载（排队到下一个逻辑帧执行）。</summary>
		public static void RequestReload(string theModId)
		{
			if (string.IsNullOrEmpty(theModId)) return;
			ModLoader.LoadedModState state = ModLoader.GetLoadedState(theModId);
			string dir = state != null ? state.Directory : FindModDirectory(theModId);
			Enqueue(dir, theModId, false, true);
		}

		/// <summary>按依赖顺序重载所有当前已加载的可重载（非共享）MOD；单个失败会被隔离，不阻断无关 MOD，但其下游依赖会被跳过。</summary>
		public static int ReloadAllLoadedMods()
		{
			lock (sReloadLock)
			{
				int success = 0;
				var ids = new List<string>();
				foreach (var state in ModLoader.SnapshotLoadedStates())
					if (state?.Info != null && !state.Info.Shared) ids.Add(state.Info.Id);
				var visited = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
				var failed = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
				foreach (string id in DependencyOrder(ids, key => ModLoader.GetLoadedState(key)?.Info?.Dependencies))
				{
					var state = ModLoader.GetLoadedState(id);
					if (state == null || state.Info.Dependencies?.Exists(failed.Contains) == true)
					{
						failed.Add(id);
						continue;
					}
					try
					{
						if (ReloadModInternal(id, null, WriteLog, visited, false, false)) { success++; continue; }
					}
					catch (Exception ex) { WriteLog("[ModHotReload] " + id + ": " + ex.Message); }
					failed.Add(id);
				}
				return success;
			}
		}

		/// <summary>热重载单个 MOD（必须由游戏主线程调用；自动监听路径已保证在 UpdateFrame 内）。</summary>
		public static bool ReloadMod(string theModId)
		{
			if (string.IsNullOrEmpty(theModId)) return false;
			lock (sReloadLock)
			{
				return ReloadModInternal(theModId, null, WriteLog, new HashSet<string>(StringComparer.OrdinalIgnoreCase), false);
			}
		}

		/// <summary>移除已加载实例并对齐下游依赖链（目录删除/禁用/改名/显式卸载共用）。</summary>
		private static bool RemoveLoadedStateInternal(ModLoader.LoadedModState old, string theReason, Action<string> theLog)
		{
			if (old == null) return true;
			string oldId = old.Info != null ? old.Info.Id : "<unknown>";
			theLog("[ModHotReload] 卸载 MOD " + oldId + " (" + theReason + ")");
			ModLoader.UnloadState(old, theReason, theLog, true);
			int cascaded = ModLoader.UnloadDependentsOf(oldId, theReason, theLog);
			sSuccessCount++;
			sLastMessage = oldId + " 已卸载: " + theReason + (cascaded > 0 ? "（级联卸载下游 " + cascaded + " 个）" : string.Empty);
			theLog("[ModHotReload] " + sLastMessage);
			try { ModEvents.RaiseModReloaded(old.Info ?? new ModInfo { Id = oldId }, true, null); } catch { }
			return true;
		}

		private static bool ReloadModInternal(string theModId, string theDirectoryHint, Action<string> theLog, HashSet<string> theVisited, bool theFromWatcher, bool propagate = true)
		{
			ModLoader.LoadedModState old = null;
			string dir = theDirectoryHint;
			if (!string.IsNullOrEmpty(dir)) old = ModLoader.GetLoadedStateByDirectory(dir);
			// 仅按 Id 的手动重载可回退按 Id 查找；目录级事件必须按目录身份匹配，避免新目录/重复 Id 误接管旧实例。
			if (old == null && string.IsNullOrEmpty(theDirectoryHint) && !string.IsNullOrEmpty(theModId)) old = ModLoader.GetLoadedState(theModId);
			string oldId = old != null && old.Info != null ? old.Info.Id : theModId;
			if (old != null && !theVisited.Add(old.Info.Id)) return true;

			if (string.IsNullOrEmpty(dir)) dir = old != null ? old.Directory : FindModDirectory(theModId);
			sReloadCount++;
			theLog("[ModHotReload] === 开始热重载 " + (oldId ?? "<unknown>") + (dir != null ? " (" + dir + ")" : "") + " ===");

			if (old != null && old.Info != null && old.Info.Shared)
			{
				bool sharedDisabled = false;
				try { sharedDisabled = !string.IsNullOrEmpty(old.Directory) && Directory.Exists(old.Directory) && !ModLoader.ParseManifestForReload(old.Directory).Enabled; } catch { }
				if (!sharedDisabled)
				{
					Fail(oldId, old.Info, "shared MOD 不支持热重载，需完整重启", theLog);
					return false;
				}
			}

			if (string.IsNullOrEmpty(dir) || !Directory.Exists(dir))
			{
				if (old != null) return RemoveLoadedStateInternal(old, "MOD 目录已删除或不存在", theLog);
				Fail(theModId, null, "找不到 MOD 目录: " + (dir ?? theModId), theLog);
				return false;
			}

			string manifestPath = Path.Combine(dir, "mod.json");
			if (!File.Exists(manifestPath))
			{
				if (old != null) { Fail(oldId, old.Info, "MOD 目录缺少 mod.json，保留旧版等待恢复", theLog); return false; }
				theLog("[ModHotReload] MOD 目录缺少 mod.json，跳过: " + dir);
				return true;
			}

			ModInfo preview;
			try
			{
				preview = ModLoader.ParseManifestForReload(dir);
				if (string.IsNullOrEmpty(preview.Id)) preview.Id = Path.GetFileName(dir);
			}
			catch (Exception previewError)
			{
				// 写入半途的临时清单可能暂时不可解析：拒绝本次换代并保留旧版，下次/退避重试。
				Fail(oldId, old != null ? old.Info : null, "新版清单解析失败，保留旧版: " + previewError.Message, theLog);
				return false;
			}

			ModLoader.LoadedModState occupied = ModLoader.GetLoadedState(preview.Id);
			if (occupied != null && !ReferenceEquals(occupied, old))
			{
				Fail(preview.Id, preview, "MOD id 已由另一目录加载: " + occupied.Directory, theLog);
				return false;
			}
			if (!preview.Enabled)
			{
				if (old != null)
				{
					return RemoveLoadedStateInternal(old, "清单已禁用该 MOD", theLog);
				}
				sSuccessCount++;
				sLastMessage = preview.Id + " 已在清单中禁用（未加载）";
				theLog("[ModHotReload] MOD 已在清单中禁用: " + preview.Id);
				try { ModEvents.RaiseModReloaded(preview, true, null); } catch { }
				return true;
			}

			// 硬依赖预检在退役旧版之前：新增/改名的依赖未成功加载时保留旧版。
			if (preview.Dependencies != null)
			{
				var downstream = new HashSet<string>(ModLoader.GetHardDependents(oldId, true), StringComparer.OrdinalIgnoreCase);
				foreach (string dep in preview.Dependencies)
				{
					if (string.IsNullOrEmpty(dep)) continue;
					if (string.Equals(dep, preview.Id, StringComparison.OrdinalIgnoreCase) ||
						string.Equals(dep, oldId, StringComparison.OrdinalIgnoreCase) || downstream.Contains(dep))
					{
						Fail(oldId, old != null ? old.Info : preview, "依赖循环或依赖即将卸载的 MOD: " + dep, theLog);
						return false;
					}
					if (ModLoader.GetLoadedState(dep) == null)
					{
						Fail(oldId, old != null ? old.Info : preview, "新版清单缺少或未成功加载硬依赖 MOD: " + dep + "；保留旧版", theLog);
						return false;
					}
				}
			}



			// 阶段一：加载新程序集到独立 ALC 并预检；失败完全不影响仍在运行的旧版。
			ModLoader.StagedMod staged;
			string stageError;
			if (!ModLoader.TryStageMod(preview, dir, out staged, out stageError, theLog))
			{
				Fail(oldId, old != null ? old.Info : preview, "新版程序集预检/加载失败，保留旧版: " + stageError, theLog);
				return false;
			}

			bool replacing = old != null && string.Equals(oldId, preview.Id, StringComparison.OrdinalIgnoreCase);
			Action restoreData = old == null ? null : ModSavePersistence.CaptureOwnerData(oldId);
			var reloadBoard = Sexy.GlobalStaticVars.gLawnApp?.mBoard;
			Action restoreWorld = old == null ? null : ModWorldRuntime.CaptureForRollback(reloadBoard, oldId);
			// 退役旧版的活动副作用（保留旧 ALC/程序集与状态对象，提交失败可回滚恢复）。
			if (old != null)
			{
				try
				{
					using (ModContext.Push(oldId, old.Info.Name, old.Assembly))
					{
						ModEvents.RaiseModUnloading(old.Info);
						ModLoader.InvokeUnloadingEntry(old.Assembly, old.Info, theLog);
						ModLoader.CleanupOwnerRuntime(oldId, old.Assembly, theLog, true);
					}
				}
				catch (Exception ex) { theLog("[ModHotReload] 退役旧版清理异常（继续换代）: " + ex.Message); }
#if !ANDROID
				try { if (old.Harmony != null) old.Harmony.UnpatchAll(old.Harmony.Id); } catch (Exception ex) { theLog("[ModHotReload] 撤销旧补丁出错（继续）: " + ex.Message); }
#endif
			}

			if (replacing) restoreData();
			// 阶段二：提交新版（应用补丁/入口/注册）。失败回滚新版并恢复旧版。
			ModLoadResult result = new ModLoadResult();
			ModLoader.LoadedModState newState;
			bool ok = ModLoader.CommitStagedMod(staged, result, theLog, out newState);
			string error = null;
			if (!ok)
			{
				error = result.Errors.Count > 0 ? string.Join("; ", result.Errors.ToArray()) : (result.FailedCount > 0 ? "新版本加载失败" : "新版本提交失败");
				if (old != null)
				{
					restoreData();
					bool restored = ModLoader.ReactivateState(old, theLog);
					if (restored && ReferenceEquals(reloadBoard, Sexy.GlobalStaticVars.gLawnApp?.mBoard)) restoreWorld?.Invoke();
					restoreData();
					if (restored) error += "；已恢复旧版 v" + old.Info.Version;
					else
					{
						ModLoader.UnloadState(old, error, theLog, false);
						ModLoader.UnloadDependentsOf(oldId, error, theLog);
						error += "；旧版恢复失败，已卸载该 MOD 及其依赖方";
					}
				}
				sLastMessage = (old != null ? oldInfoLabel(old) : preview.Id + " v" + preview.Version) + " 重载失败: " + error;
				theLog("[ModHotReload] 热重载失败: " + oldId + " - " + error);
				try { ModEvents.RaiseModReloaded(old != null ? old.Info : preview, false, error); } catch { }
				return false;
			}

			// 提交成功：卸载旧 ALC、清理旧 Id 状态/元数据、刷新清单，再传播下游依赖重载。
			string oldMetaId = old != null ? oldId : null;
			if (old != null) ModWorldRuntime.FinishOwnerChange(reloadBoard, oldId, replacing);
			if (old != null) ModLoader.FinalizeReplacedState(old, preview.Id, theLog);
			ModLoader.ReplaceLoadedModInfo(oldMetaId, preview);
			sSuccessCount++;
			sLastMessage = preview.Id + " v" + preview.Version + " 重载成功";
			theLog("[ModHotReload] 热重载成功: " + preview.Id + " v" + preview.Version);
			try { ModEvents.RaiseModReloaded(preview, true, null); } catch { }

			if (old != null && !string.Equals(oldId, preview.Id, StringComparison.OrdinalIgnoreCase))
			{
				ModSavePersistence.PurgeOwner(oldId);
				int cascaded = ModLoader.UnloadDependentsOf(oldId, "MOD Id 已从 " + oldId + " 变更为 " + preview.Id, theLog);
				if (cascaded > 0) theLog("[ModHotReload] 旧 Id " + oldId + " 的下游依赖已级联卸载 " + cascaded + " 个");
			}

			if (!propagate) return true;
			var affected = ModLoader.GetHardDependents(preview.Id, true);
			var failed = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
			foreach (string id in DependencyOrder(affected, key => ModLoader.GetLoadedState(key)?.Info?.Dependencies))
			{
				var state = ModLoader.GetLoadedState(id);
				if (state == null) continue;
				if (state.Info.Dependencies?.Exists(dep => failed.Contains(dep)) == true ||
					!ReloadModInternal(id, null, theLog, theVisited, theFromWatcher, false))
				{
					failed.Add(id);
					theLog("[ModHotReload] 下游未完成重载: " + id);
				}
			}
			// 根节点已提交，避免文件监听器重复替换整个依赖树。
			if (failed.Count != 0) sLastMessage = preview.Id + " 已重载，下游未完成: " + string.Join(", ", failed);
			return true;
		}

		internal static List<string> DependencyOrder(List<string> ids, Func<string, List<string>> dependencies)
		{
			var pending = new HashSet<string>(ids, StringComparer.OrdinalIgnoreCase);
			var order = new List<string>();
			while (pending.Count > 0)
			{
				int before = pending.Count;
				foreach (string id in ids)
				{
					if (!pending.Contains(id)) continue;
					var deps = dependencies(id);
					if (deps != null && deps.Exists(pending.Contains)) continue;
					pending.Remove(id);
					order.Add(id);
				}
				if (before == pending.Count) throw new InvalidOperationException("热重载依赖存在循环");
			}
			return order;
		}

		private static string oldInfoLabel(ModLoader.LoadedModState old)
		{
			return old.Info.Id + " v" + old.Info.Version;
		}

		private static void Fail(string theModId, ModInfo theInfo, string theError, Action<string> theLog)
		{
			sLastMessage = theModId + " " + theError;
			if (theLog != null) theLog("[ModHotReload][错误] " + theModId + ": " + theError);
			else AppendLog("[ModHotReload][错误] " + theModId + ": " + theError);
			try { ModEvents.RaiseModReloaded(theInfo ?? new ModInfo { Id = theModId }, false, theError); } catch { }
		}

		private static string FindModDirectory(string theModId)
		{
			string baseDir = sBaseDirectory ?? AppDomain.CurrentDomain.BaseDirectory;
			string modsDir = Path.Combine(baseDir, "Mods");
			if (!Directory.Exists(modsDir)) return null;
			foreach (string dir in Directory.GetDirectories(modsDir))
			{
				try
				{
					string manifest = Path.Combine(dir, "mod.json");
					if (!File.Exists(manifest)) continue;
					ModInfo info = ModLoader.ParseManifestForReload(dir);
					if (string.Equals(info.Id, theModId, StringComparison.OrdinalIgnoreCase) || string.Equals(Path.GetFileName(dir), theModId, StringComparison.OrdinalIgnoreCase))
						return dir;
				}
				catch { }
			}
			return null;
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
			catch { }
		}
	}
}
