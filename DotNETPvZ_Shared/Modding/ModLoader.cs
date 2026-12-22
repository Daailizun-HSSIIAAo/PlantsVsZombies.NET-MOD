// ============================================================================
// PvZ.NET MOD 系统 —— P0：ModLoader
//
// 职责：
//   1. 扫描 <游戏目录>/Mods/<modId>/mod.json 清单；
//   2. 用独立 AssemblyLoadContext 加载 MOD 程序集（隔离依赖，Lib.Harmony 共享游戏侧实例）；
//   3. 通过 Harmony 运行时注入（Mixin 式）应用补丁：
//      - mod.json 未指定 patchClasses 时，扫描程序集内所有 [HarmonyPatch] 类；
//      - 指定时，仅应用列出的补丁类；
//   4. 每个 MOD 独立 try/catch：单个 MOD 失败不影响其他 MOD 与游戏启动；
//   5. 输出 mods_log.txt（清单、补丁明细、错误）。
//
// mod.json 格式：
//   {
//     "id": "sunflower_boost",          // 必填，唯一标识
//     "name": "Sunflower Boost",        // 显示名（可选）
//     "version": "0.1.0",               // 版本（可选）
//     "author": "作者名",                // 作者（可选，MOD 菜单详情页展示）
//     "description": "具体描述…",        // 描述（可选，MOD 菜单详情页展示）
//     "dependencies": ["mod_id"],       // 依赖的 MOD id（可选；未加载时在详情页标红提示）
//     "interactions": [                 // 联动 MOD（可选；字符串或 {mod, desc} 对象）
//       { "mod": "other_mod", "desc": "联动说明" }
//     ],
//     "assembly": "SunflowerBoost.dll", // 入口程序集（可选，默认取目录内第一个非 Harmony dll）
//     "order": 10,                      // 加载顺序，小者优先（可选，默认 0）
//     "enabled": true,                  // 是否启用（可选，默认 true）
//     "patchClasses": ["NS.MyPatch"]    // 仅应用指定补丁类（可选，默认全部扫描）
//   }
//
// 注意：MOD 目录内不要放置 Lib.Harmony.dll —— Harmony 必须全局唯一实例，
//       否则 MOD 补丁与游戏侧 Harmony 互相不可见。ALC 解析器会自动把
//       Lib.Harmony 回落到游戏默认上下文加载。
// ============================================================================
using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Reflection;
using System.Runtime.Loader;
using System.Text;
using HarmonyLib;
using Newtonsoft.Json.Linq;

namespace Lawn.Modding
{
	public class ModInfo
	{
		public string Id;
		public string Name;
		public string Version;
		/// <summary>作者（mod.json "author"，可选）。</summary>
		public string Author;
		/// <summary>具体描述（mod.json "description"，可选）。</summary>
		public string Description;
		public string Assembly;
		public int Order;
		public bool Enabled = true;
		public List<string> PatchClasses;
		/// <summary>依赖的 MOD id 列表（mod.json "dependencies"，可选）。</summary>
		public List<string> Dependencies;
		/// <summary>可选依赖的 MOD id 列表（mod.json "optionalDependencies"，可选）：存在且启用时优先加载并允许解析其共享 API 程序集；缺失/禁用/加载失败不影响本 MOD 加载。</summary>
		public List<string> OptionalDependencies;
		/// <summary>联动 MOD 列表（mod.json "interactions"，可选）。</summary>
		public List<ModLinkInfo> Interactions;
		/// <summary>共享契约程序集（true 时加载到默认上下文，仅向声明依赖它的 MOD 提供同一 Assembly 实例）。</summary>
		public bool Shared;
	}

	/// <summary>一条联动（interaction）MOD 关系：目标 mod id + 可选说明。</summary>
	public class ModLinkInfo
	{
		public string ModId;
		public string Description;
	}

	public class ModLoadResult
	{
		public readonly List<string> Errors = new List<string>();
		public readonly List<string> AppliedPatches = new List<string>();
		public int LoadedCount;
		public int FailedCount;

		public bool Success
		{
			get
			{
				return this.FailedCount == 0 && this.Errors.Count == 0;
			}
		}
	}

	public static class ModLoader
	{
		/// <summary>每个已加载 MOD 对应一个 Harmony 实例（便于将来按 MOD 卸载补丁）。</summary>
		private static readonly Dictionary<string, Harmony> sLoadedHarmonies = new Dictionary<string, Harmony>();

		/// <summary>已加载 MOD 的运行时状态（热重载用）：上下文、程序集、Harmony 实例。</summary>
		internal sealed class LoadedModState
		{
			public ModInfo Info;
			public string Directory;
			public Assembly Assembly;
			public AssemblyLoadContext Context;
			public Harmony Harmony;
		}

		private static readonly Dictionary<string, LoadedModState> sLoadedStates = new Dictionary<string, LoadedModState>(StringComparer.OrdinalIgnoreCase);
		private static readonly object sStateLock = new object();

		internal static LoadedModState GetLoadedState(string theModId)
		{
			lock (sStateLock)
			{
				LoadedModState state;
				return sLoadedStates.TryGetValue(theModId, out state) ? state : null;
			}
		}

		internal static List<LoadedModState> SnapshotLoadedStates()
		{
			lock (sStateLock)
			{
				return new List<LoadedModState>(sLoadedStates.Values);
			}
		}
#if ANDROID
		/// <summary>Android：MOD 简单名 → 隔离 ALC 实例（供默认上下文的解析钩子回落）。</summary>
		private static readonly Dictionary<string, Assembly> sAndroidModAssemblies = new Dictionary<string, Assembly>();
		private static bool sAndroidResolveHookInstalled;
		private static string sAndroidModsBaseDirectory;

		/// <summary>
		/// Android：宿主在首次调用 LoadMods 之前配置 MOD 根目录并安装解析钩子。
		/// 必须早于 LoadMods：预补丁 IL 对 MOD 程序集的按名引用会在 LoadMods 的 JIT 编译期解析，
		/// 早于 LoadMods 体内任何托管代码（含钩子安装点）。
		/// </summary>
		public static void ConfigureAndroidModLoading(string theModsBaseDirectory)
		{
			sAndroidModsBaseDirectory = theModsBaseDirectory;
			EnsureAndroidResolveHook();
		}

		/// <summary>
		/// Android：构建期预补丁后的 LAWN（默认上下文）在 IL 中按名引用 MOD 程序集，
		/// 而 MOD 实际由隔离 ALC 加载；默认上下文按名解析时会失败，需此钩子回落。
		/// </summary>
		private static void EnsureAndroidResolveHook()
		{
			if (sAndroidResolveHookInstalled)
			{
				return;
			}
			sAndroidResolveHookInstalled = true;
			AppDomain.CurrentDomain.AssemblyResolve += delegate(object sender, ResolveEventArgs e)
			{
				string simpleName = new AssemblyName(e.Name).Name;
				return ResolveAndroidModAssembly(simpleName);
			};
		}

		/// <summary>
		/// Android：按简单名解析 MOD 程序集：先查已登记实例，再在 MOD 根目录各子目录
		/// 探测 dll 并以隔离 ALC 加载登记。供解析钩子与 PrepatchBridge 共用。
		/// </summary>
		internal static Assembly ResolveAndroidModAssembly(string theSimpleName)
		{
			Assembly found;
			if (sAndroidModAssemblies.TryGetValue(theSimpleName, out found))
			{
				return found;
			}
			if (sAndroidModsBaseDirectory == null || !Directory.Exists(sAndroidModsBaseDirectory))
			{
				return null;
			}
			foreach (string modDirectory in Directory.GetDirectories(sAndroidModsBaseDirectory))
			{
				string candidate = Path.Combine(modDirectory, theSimpleName + ".dll");
				if (!File.Exists(candidate))
				{
					continue;
				}
				try
				{
					ModAssemblyLoadContext context = new ModAssemblyLoadContext(theSimpleName, modDirectory);
					Assembly loaded = context.LoadFromAssemblyPath(candidate);
					sAndroidModAssemblies[theSimpleName] = loaded;
					return loaded;
				}
				catch
				{
				}
			}
			return null;
		}
#endif

		/// <summary>成功加载的 MOD 清单（加载顺序）；供 MOD（如 modMenu）展示。</summary>
		private static readonly List<ModInfo> sLoadedMods = new List<ModInfo>();
		/// <summary>当前正在执行 OnModLoaded 入口的 MOD id（供 ModMenuRegistry / ModConfigRegistry 归属识别）。</summary>
		internal static string CurrentLoadingModId;

		/// <summary>成功加载的 MOD 清单快照（只读）。</summary>
		public static IReadOnlyList<ModInfo> LoadedMods
		{
			get
			{
				return sLoadedMods;
			}
		}

		/// <summary>判断指定 MOD id 当前是否已成功加载（用于可选依赖/可选 API 探测）。</summary>
		public static bool IsModLoaded(string theModId)
		{
			if (string.IsNullOrEmpty(theModId)) return false;
			lock (sStateLock)
			{
				LoadedModState state;
				return sLoadedStates.TryGetValue(theModId, out state) && state != null && state.Assembly != null;
			}
		}

		/// <summary>获取已成功加载 MOD 的入口程序集（共享 API MOD 即默认上下文中的唯一实例）；未加载/已卸载返回 false。</summary>
		public static bool TryGetLoadedModAssembly(string theModId, out Assembly theAssembly)
		{
			theAssembly = null;
			if (string.IsNullOrEmpty(theModId)) return false;
			lock (sStateLock)
			{
				LoadedModState state;
				if (!sLoadedStates.TryGetValue(theModId, out state) || state == null || state.Assembly == null) return false;
				theAssembly = state.Assembly;
				return true;
			}
		}

		/// <summary>MOD 根目录（相对游戏执行目录）。</summary>
		public const string ModsFolderName = "Mods";

		/// <summary>最近一次 LoadMods 使用的 MOD 根目录绝对路径（Android 为应用外部文件目录）。</summary>
		public static string ModsDirectory { get; private set; }

		/// <summary>加载日志文件名（相对游戏执行目录）。</summary>
		public const string LogFileName = "mods_log.txt";

		// ------------------------------------------------------------------
		// MOD 专用 AssemblyLoadContext：
		//   先在 MOD 目录内探测程序集；找不到则返回 null，
		//   由运行时回落到默认上下文（游戏依赖，如 Lib.Harmony、LAWN 本体）。
		// ------------------------------------------------------------------
		internal class ModAssemblyLoadContext : AssemblyLoadContext
		{
			private readonly string mModDirectory;
			private readonly HashSet<string> mAllowedShared = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
			private readonly Dictionary<string, Assembly> mShared = new Dictionary<string, Assembly>(StringComparer.OrdinalIgnoreCase);

			public ModAssemblyLoadContext(string theModId, string theModDirectory, List<string> theAllowedSharedNames = null)
#if ANDROID
				: base("PvZMod." + theModId, false)
#else
				// PC 端使用可回收上下文：热重载卸载旧程序集后 GC 可回收内存。
				: base("PvZMod." + theModId, true)
#endif
			{
				this.mModDirectory = theModDirectory;
				if (theAllowedSharedNames != null)
				{
					foreach (string n in theAllowedSharedNames) this.mAllowedShared.Add(n);
				}
			}

		protected override Assembly Load(AssemblyName theName)
		{
			string simpleName = theName != null ? theName.Name : null;
			// 保留运行时/共享契约程序集绝不允许 MOD 私带副本；已声明允许的共享依赖只走引擎注册的精确程序集。
			bool reserved = !string.IsNullOrEmpty(simpleName) && (string.Equals(simpleName, "Lib.Harmony", StringComparison.OrdinalIgnoreCase)
				|| string.Equals(simpleName, "0Harmony", StringComparison.OrdinalIgnoreCase)
				|| string.Equals(simpleName, "LAWN", StringComparison.OrdinalIgnoreCase)
				|| string.Equals(simpleName, "DotNETPvZ_Shared", StringComparison.OrdinalIgnoreCase));
			if (reserved && !this.mAllowedShared.Contains(simpleName)) return null;
			if (this.mAllowedShared.Contains(theName.Name))
			{
				if (!ModLoader.TryGetSharedAssembly(theName, out Assembly shared))
					throw new FileLoadException("共享契约不兼容或提供者未加载: " + theName.FullName);
				return shared;
				}
				try
				{
				if (reserved) return null;
				string text = Path.Combine(this.mModDirectory, theName.Name + ".dll");
				if (File.Exists(text))
				{
					// 从内存加载私有辅助依赖，避免 LoadFromAssemblyPath 长期映射并锁定 DLL 文件导致无法更新/覆盖。
					byte[] bytes = File.ReadAllBytes(text);
					using (MemoryStream ms = new MemoryStream(bytes, false)) return base.LoadFromStream(ms);
				}
				}
				catch
				{
				}
				return null; // 回落到默认上下文
			}
		}

		private static readonly Dictionary<string, List<string>> sSharedAssemblyNames = new Dictionary<string, List<string>>(StringComparer.OrdinalIgnoreCase);
		private static readonly Dictionary<string, List<Assembly>> sSharedProviderAssemblies = new Dictionary<string, List<Assembly>>(StringComparer.OrdinalIgnoreCase);
		internal static void InvalidateSharedProvider(string theModId)
		{
			if (string.IsNullOrEmpty(theModId)) return;
			lock (sSharedLock) { sSharedAssemblyNames.Remove(theModId); sSharedProviderAssemblies.Remove(theModId); }
		}
		private static readonly object sSharedLock = new object();

		internal static bool TryGetSharedAssembly(AssemblyName theRequested, out Assembly theAssembly)
		{
			theAssembly = null;
			if (theRequested == null || string.IsNullOrEmpty(theRequested.Name)) return false;
			lock (sSharedLock)
			{
				foreach (List<Assembly> registered in sSharedProviderAssemblies.Values)
				foreach (Assembly a in registered)
				{
					if (a == null) continue;
					AssemblyName actual = a.GetName();
					if (!string.Equals(actual.Name, theRequested.Name, StringComparison.OrdinalIgnoreCase)) continue;
					byte[] wantedToken = theRequested.GetPublicKeyToken();
					byte[] actualToken = actual.GetPublicKeyToken();
					if (wantedToken != null && wantedToken.Length > 0)
					{
						if (actualToken == null || actualToken.Length != wantedToken.Length) continue;
						bool sameToken = true;
						for (int ti = 0; ti < wantedToken.Length; ti++) if (wantedToken[ti] != actualToken[ti]) { sameToken = false; break; }
						if (!sameToken) continue;
					}
					if (theRequested.Version != null && (actual.Version == null || actual.Version < theRequested.Version)) continue;
					theAssembly = a;
					return true;
				}
			}
			return false;
		}

		/// <summary>
		/// 扫描并加载所有 MOD。任何单个 MOD 的失败都被隔离，不会抛出。
		/// </summary>
		/// <param name="baseDirectory">游戏执行目录（AppDomain.CurrentDomain.BaseDirectory）。</param>
		/// <param name="log">可选的实时日志输出（控制台等）；传 null 则只写 mods_log.txt。</param>
		public static ModLoadResult LoadMods(string baseDirectory, TextWriter log)
		{
			ModLoadResult result = new ModLoadResult();
			List<string> logLines = new List<string>();
			// 统一持久诊断与加载日志到同一次 LoadMods 指定的游戏目录，自定义 baseDirectory 时不再分裂到进程默认目录。
			try { if (!string.IsNullOrEmpty(baseDirectory)) ModDiagnostics.LogDirectoryOverride = baseDirectory; } catch { }
			DateTime start = DateTime.Now;

			Action<string> logLine = delegate(string line)
			{
				logLines.Add(line);
				if (log != null)
				{
					try
					{
						log.WriteLine(line);
					}
					catch
					{
					}
				}
			};

			ModDiagnostics.BeginLoad();
			try
			{
				string modsDirectory = Path.Combine(baseDirectory, "Mods");
				ModsDirectory = modsDirectory;
				try { Lawn.ResourcePacks.ResourcePackManager.Reload(); } catch { }
				logLine("[ModLoader] === PvZ.NET MOD 加载开始 " + start.ToString("yyyy-MM-dd HH:mm:ss") + " ===");

				if (!Directory.Exists(modsDirectory))
				{
					logLine("[ModLoader] 未找到 MOD 目录: " + modsDirectory + "（跳过）");
					WriteLog(baseDirectory, logLines);
					return result;
				}

				// 1. 收集清单
				List<ModInfo> mods = new List<ModInfo>();
				string[] modDirs = Directory.GetDirectories(modsDirectory);
				Array.Sort(modDirs, StringComparer.OrdinalIgnoreCase);
				foreach (string modDir in modDirs)
				{
					string manifestPath = Path.Combine(modDir, "mod.json");
					if (!File.Exists(manifestPath))
					{
						continue;
					}
					string dirName = Path.GetFileName(modDir);
					try
					{
						ModInfo info = ParseManifest(manifestPath, dirName);
						mods.Add(info);
					}
					catch (Exception ex2)
					{
						result.FailedCount++;
						result.Errors.Add(dirName + ": mod.json 解析失败 - " + ex2.Message);
						logLine("[ModLoader][错误] " + dirName + ": mod.json 解析失败: " + ex2);
					}
				}

				if (mods.Count == 0)
				{
					logLine("[ModLoader] MOD 目录存在但没有任何含 mod.json 的子目录（跳过）");
					WriteLog(baseDirectory, logLines);
					return result;
				}

				// 2. 重复 Id 在进入拓扑前全部拒载，绝不让禁用副本/顺序影响真正启用副本；缺失依赖或循环依赖另行标记。
				List<ModInfo> uniqueMods = new List<ModInfo>();
				foreach (var idGroup in mods.GroupBy(m => (m.Id ?? string.Empty).Trim(), StringComparer.OrdinalIgnoreCase))
				{
					if (idGroup.Key.Length > 0 && idGroup.Count() > 1)
					{
						foreach (ModInfo duplicate in idGroup)
						{
							result.FailedCount++;
							result.Errors.Add((duplicate.Id ?? idGroup.Key) + ": MOD id 重复，已拒载全部重复项");
							logLine("[ModLoader][错误] MOD id 重复，拒载: " + duplicate.Id + " (" + duplicate.Name + ")");
						}
						continue;
					}
					uniqueMods.AddRange(idGroup);
				}
				mods = ResolveLoadOrder(uniqueMods.OrderBy(m => m.Order).ThenBy(m => m.Id, StringComparer.OrdinalIgnoreCase).ToList(), result, logLine);
				HashSet<string> seenIds = new HashSet<string>(StringComparer.OrdinalIgnoreCase);

				foreach (ModInfo mod in mods)
				{
					if (seenIds.Contains(mod.Id))
					{
						result.FailedCount++;
						result.Errors.Add(mod.Id + ": MOD id 重复");
						logLine("[ModLoader][错误] MOD id 重复: " + mod.Id);
						continue;
					}
					seenIds.Add(mod.Id);

					if (!mod.Enabled)
					{
						logLine("[ModLoader] 跳过已禁用 MOD: " + mod.Id + " v" + mod.Version);
						continue;
					}

					string modDir = Path.Combine(modsDirectory, mod.Id);
					// 清单目录名可能与 id 不同：按 id 找不到时回退到来源目录
					if (!Directory.Exists(modDir))
					{
						modDir = Directory.GetDirectories(modsDirectory)
							.FirstOrDefault(d => File.Exists(Path.Combine(d, "mod.json")) && ManifestIdEquals(d, mod.Id));
						if (modDir == null)
						{
							result.FailedCount++;
							result.Errors.Add(mod.Id + ": 找不到 MOD 目录");
							logLine("[ModLoader][错误] " + mod.Id + ": 找不到 MOD 目录");
							continue;
						}
					}

					try
					{
						int errorsBeforeLoad = result.Errors.Count, failedBeforeLoad = result.FailedCount;
						LoadOneMod(mod, modDir, result, logLine);
						if (result.Errors.Count == errorsBeforeLoad && result.FailedCount == failedBeforeLoad)
						{
							result.LoadedCount++;
							sLoadedMods.Add(mod);
						}
					}
					catch (Exception ex3)
					{
						result.FailedCount++;
						result.Errors.Add(mod.Id + ": " + ex3.Message);
						logLine("[ModLoader][错误] MOD " + mod.Id + " 加载失败: " + ex3);
					}
				}

				// 汇总只统计真实补丁条目（"运行时确认"行是归因记录，不计入补丁数）
				int patchCount = 0;
				foreach (string entry in result.AppliedPatches)
				{
					if (entry != null && entry.IndexOf("运行时确认", StringComparison.Ordinal) < 0)
					{
						patchCount++;
					}
				}
				logLine(string.Format("[ModLoader] 汇总: 成功 {0} 个, 失败 {1} 个, 应用补丁 {2} 个",
					new object[]
					{
						result.LoadedCount,
						result.FailedCount,
						patchCount
					}));
			}
			catch (Exception ex4)
			{
				// 兜底：MOD 系统任何异常都不允许影响游戏启动
				result.Errors.Add("ModLoader 顶层异常: " + ex4.Message);
				logLine("[ModLoader][致命错误] " + ex4);
			}
			finally
			{
				WriteLog(baseDirectory, logLines);
				ModDiagnostics.EndLoad();
				// 事件总线通知：所有路径（含早退/顶层异常）都会经过 finally
				ModEvents.RaiseModsLoaded(sLoadedMods);
				try
				{
					ModHotReloader.StartWatching(baseDirectory);
				}
				catch
				{
				}
			}
			return result;
		}

		// ------------------------------------------------------------------
		internal static void LoadOneMod(ModInfo theMod, string theModDir, ModLoadResult theResult, Action<string> theLog)
		{
			if (string.IsNullOrWhiteSpace(theMod.Id) || theMod.Id == "." || theMod.Id == ".." || theMod.Id.IndexOf('/') >= 0 || theMod.Id.IndexOf('\\') >= 0 || theMod.Id.IndexOf('\0') >= 0 || theMod.Id.IndexOf(':') >= 0)
				throw new InvalidDataException("MOD id 含非法路径字符或穿越段: " + theMod.Id);
			// 定位入口程序集
			string assemblyPath = null;
			if (!string.IsNullOrEmpty(theMod.Assembly))
			{
				// 入口 DLL 必须严格位于自身 MOD 目录内：拒绝绝对路径、盘符、.. 穿越到其他目录或共享依赖。
				string rootFull = Path.GetFullPath(theModDir).TrimEnd(Path.DirectorySeparatorChar, Path.AltDirectorySeparatorChar) + Path.DirectorySeparatorChar;
				if (Path.IsPathRooted(theMod.Assembly) || theMod.Assembly.IndexOf('\0') >= 0) throw new InvalidDataException("MOD assembly 必须是所属目录内的相对路径");
				string candidate = Path.GetFullPath(Path.Combine(theModDir, theMod.Assembly));
				if (!candidate.StartsWith(rootFull, StringComparison.OrdinalIgnoreCase)) throw new InvalidDataException("MOD assembly 越出所属 MOD 目录: " + theMod.Assembly);
				assemblyPath = candidate;
			}
			else
			{
				assemblyPath = Directory.GetFiles(theModDir, "*.dll")
					.FirstOrDefault(f => !Path.GetFileName(f).Equals("Lib.Harmony.dll", StringComparison.OrdinalIgnoreCase)
						&& !Path.GetFileName(f).StartsWith("0_", StringComparison.Ordinal));
			}
			if (assemblyPath == null || !File.Exists(assemblyPath))
			{
				throw new FileNotFoundException("MOD 目录内未找到入口程序集(.dll): " + theModDir);
			}

			theLog("[ModLoader] 加载 MOD: " + theMod.Id + " v" + theMod.Version + " (" + Path.GetFileName(assemblyPath) + ")");

			// 独立上下文加载，实现依赖隔离
			ModAssemblyLoadContext context;
			Assembly assembly;
			if (theMod.Shared)
			{
				// 共享契约（官方 API）：唯一实例进入默认 ALC，依赖方通过同一 Assembly 引用其公共类型。
				context = null;
				assembly = AssemblyLoadContext.Default.LoadFromAssemblyPath(assemblyPath);
				lock (sSharedAssemblyNames)
				{
					sSharedAssemblyNames[theMod.Id] = new List<string> { assembly.GetName().Name };
					sSharedProviderAssemblies[theMod.Id] = new List<Assembly> { assembly };
				}
			}
			else
			{
				List<string> allowedShared = new List<string>();
				if (theMod.Dependencies != null)
				{
					lock (sSharedAssemblyNames)
					{
						foreach (string depId in theMod.Dependencies)
						{
							List<string> names;
							if (sSharedAssemblyNames.TryGetValue(depId, out names)) allowedShared.AddRange(names);
						}
					}
				}
				if (theMod.OptionalDependencies != null)
				{
					lock (sSharedAssemblyNames)
					{
						foreach (string depId in theMod.OptionalDependencies)
						{
							List<string> names;
							if (sSharedAssemblyNames.TryGetValue(depId, out names)) allowedShared.AddRange(names);
						}
					}
				}
				context = new ModAssemblyLoadContext(theMod.Id, theModDir, allowedShared);
				// 从内存流加载：不长期锁定 dll 文件，MOD 作者可在游戏运行时直接覆盖 dll 触发热重载。
				using (FileStream assemblyStream = File.OpenRead(assemblyPath))
				{
					assembly = context.LoadFromStream(assemblyStream);
				}
			}
#if ANDROID
			EnsureAndroidResolveHook();
			sAndroidModAssemblies[assembly.GetName().Name] = assembly;
#endif

			// 共享 API 版本预检：在任何补丁应用/入口调用前解析依赖方程序集声明的 [AddAllRequiresApi]。
			CheckDeclaredApiRequirements(assembly, theMod, theLog);

			List<string> patchers;
#if ANDROID
			// Android：.NET for Android 运行时不支持 Reflection.Emit，Harmony 运行时补丁不可用
			// （PatchFunctions.UpdateWrapper 抛 NotImplementedException）。补丁型 MOD 改由
			// 构建期 tools\ModPrepatch（Mono.Cecil）把补丁 IL 注入 LAWN.dll；
			// 这里只做发现与报告，跳过运行时 Harmony 阶段。
			patchers = DiscoverPatchMethods(assembly, theMod.PatchClasses);
			foreach (string patcher in patchers)
			{
				theResult.AppliedPatches.Add(theMod.Id + " | " + patcher + " [构建期预补丁]");
				theLog("[ModLoader]   [补丁] " + patcher + " (构建期预补丁)");
			}
			theLog("[ModLoader]   MOD " + theMod.Id + " 补丁 " + patchers.Count + " 个（构建期 Cecil 预补丁；运行时 Harmony 跳过）");
#else
			Harmony harmony = new Harmony("pvzmod." + theMod.Id);
			sLoadedHarmonies[theMod.Id] = harmony;

			try
			{
				if (theMod.PatchClasses != null && theMod.PatchClasses.Count > 0)
				{
					// 白名单模式：只应用清单列出的补丁类
					foreach (string className in theMod.PatchClasses)
					{
						Type type = assembly.GetType(className, false);
						if (type == null)
						{
							throw new TypeLoadException("mod.json 指定的补丁类不存在: " + className);
						}
						harmony.CreateClassProcessor(type).Patch();
					}
				}
				else
				{
					// 扫描模式：应用程序集内全部 [HarmonyPatch] 类
					harmony.PatchAll(assembly);
				}
			}
			catch (Exception patchError)
			{
				// PatchAll 中途失败时撤销已成功应用的前缀补丁；否则失败 MOD 会在未登记状态下继续影响原版方法。
				try { harmony.UnpatchAll(harmony.Id); } catch { }
				try { sLoadedHarmonies.Remove(theMod.Id); } catch { }
				try { InvalidateSharedProvider(theMod.Id); } catch { }
				theLog("[ModLoader][错误] MOD " + theMod.Id + " 补丁应用失败，已撤销本 MOD 已应用补丁: " + patchError.Message);
				throw;
			}

			try
			{
				// 报告 1：从 MOD 程序集独立发现补丁方法（不依赖 Harmony 内部结构）
				patchers = DiscoverPatchMethods(assembly, theMod.PatchClasses);
				foreach (string patcher in patchers)
				{
					theResult.AppliedPatches.Add(theMod.Id + " | " + patcher);
					theLog("[ModLoader]   [补丁] " + patcher);
				}
				theLog("[ModLoader]   MOD " + theMod.Id + " 应用补丁 " + patchers.Count + " 个");

				// 报告 2：运行时归属确认（best-effort，按 Harmony id 过滤被补丁方法）
				TryRecordRuntimePatches(theMod, harmony, theResult, theLog);
			}
			catch (Exception reportError)
			{
				// 报告/反射枚举失败也属于补丁阶段失败：同样撤销已应用补丁，不能带着半登记状态返回。
				try { harmony.UnpatchAll(harmony.Id); } catch { }
				try { sLoadedHarmonies.Remove(theMod.Id); } catch { }
				try { InvalidateSharedProvider(theMod.Id); } catch { }
				theLog("[ModLoader][错误] MOD " + theMod.Id + " 补丁报告阶段失败，已撤销补丁: " + reportError.Message);
				throw;
			}
#endif

			// 入口约定：事件型 MOD（不打补丁）通过 OnModLoaded 入口订阅 ModEvents
			int errorsBeforeEntry = theResult.Errors.Count, failedBeforeEntry = theResult.FailedCount;
			CurrentLoadingModId = theMod.Id;
			using (ModContext.Push(theMod.Id, theMod.Name, assembly))
			{
				try
				{
					InvokeEntryIfPresent(assembly, theMod, theResult, theLog);
				}
				finally
				{
					CurrentLoadingModId = null;
				}
			}
			// 入口异常属于加载失败：事务回滚本 MOD 已应用的补丁/注册/Harmony/ALC，不写入已加载状态。
			if (theResult.Errors.Count > errorsBeforeEntry || theResult.FailedCount > failedBeforeEntry)
			{
				try { ModCleanupRegistry.RunOwnerCleanup(theMod.Id, theLog); } catch { }
				try { ModEvents.RemoveHandlersFromAssembly(assembly); } catch { }
				try { ModArmorEvents.RemoveHandlersFromAssembly(assembly); } catch { }
				try { ModVanillaObjectApi.UnregisterByOwner(theMod.Id); } catch { }
				try { ModOwnedRuntimeSettings.UnregisterByOwner(theMod.Id); } catch { }
				try { InvalidateSharedProvider(theMod.Id); } catch { }
				try { ModStatusEvents.RemoveByOwner(theMod.Id); } catch { }
				try { ModZombieDamageApi.RemoveHandlersByOwner(theMod.Id); ModPlantDamageApi.RemoveHandlersByOwner(theMod.Id); } catch { }
				try { EliteWavesApi.RemoveByOwner(theMod.Id); } catch { }
				try { ModMenuRegistry.RemoveItemsByOwner(theMod.Id); ModMenuRegistry.RemovePagesByOwner(theMod.Id); } catch { }
				try { ModWaveApi.ClearWavePlansByOwner(theMod.Id); } catch { }
#if !ANDROID
				try { if (harmony != null) harmony.UnpatchAll(harmony.Id); } catch { }
#endif
				try { if (context != null) context.Unload(); } catch { }
				return;
			}

			// 记录运行时状态供热重载使用
			LoadedModState state = new LoadedModState();
			state.Info = theMod;
			state.Directory = theModDir;
			state.Assembly = assembly;
			state.Context = context;
#if !ANDROID
			state.Harmony = harmony;
#endif
			lock (sStateLock)
			{
				sLoadedStates[theMod.Id] = state;
			}
		}

		/// <summary>热重载成功后刷新 ModInfo（LoadedMods 快照与内部状态保持一致）。</summary>
		internal static void ReplaceLoadedModInfo(ModInfo theNewInfo)
		{
			lock (sStateLock)
			{
				for (int i = sLoadedMods.Count - 1; i >= 0; i--)
				{
					if (string.Equals(sLoadedMods[i].Id, theNewInfo.Id, StringComparison.OrdinalIgnoreCase))
					{
						sLoadedMods.RemoveAt(i);
					}
				}
				sLoadedMods.Add(theNewInfo);
			}
		}

		internal static void RemoveLoadedModInfo(string theModId)
		{
			lock (sStateLock)
			{
				sLoadedMods.RemoveAll(m => string.Equals(m.Id, theModId, StringComparison.OrdinalIgnoreCase));
			}
		}

		/// <summary>解析单个 MOD 目录的清单（热重载用）。</summary>
		internal static ModInfo ParseManifestForReload(string theModDirectory)
		{
			return ParseManifest(Path.Combine(theModDirectory, "mod.json"), Path.GetFileName(theModDirectory));
		}

		/// <summary>注销旧版本 MOD 的运行时状态并请求卸载其程序集（热重载用）。</summary>
		internal static void UnregisterState(LoadedModState theState, Action<string> theLog)
		{
			if (theState == null)
			{
				return;
			}
			string oldOwnerId = theState.Info != null ? theState.Info.Id : null;
			if (!string.IsNullOrEmpty(oldOwnerId))
			{
				try { ModUIApi.ClearWidgetsByOwner(oldOwnerId); }
				catch (Exception ex) { if (theLog != null) theLog("[ModCleanup] 清理旧版 UI 控件失败（忽略）: " + ex.Message); }
				try { ModDialogApi.CloseAllByOwner(oldOwnerId); }
				catch (Exception ex) { if (theLog != null) theLog("[ModCleanup] 关闭旧版 UI 对话框失败（忽略）: " + ex.Message); }
				try { ModNativeDialogApi.CloseAllByOwner(oldOwnerId); }
				catch (Exception ex) { if (theLog != null) theLog("[ModCleanup] 关闭原生对话框失败（忽略）: " + ex.Message); }
				try { ModReanimRegistry.RemoveReanimsByOwner(oldOwnerId); }
				catch (Exception ex) { if (theLog != null) theLog("[ModCleanup] 释放旧版重动画失败（忽略）: " + ex.Message); }
			try { ModFontRegistry.RemoveFontsByOwner(oldOwnerId); }
			catch (Exception ex) { if (theLog != null) theLog("[ModCleanup] 释放旧版字体失败（忽略）: " + ex.Message); }
			try { ModLevelSpawnApi.RemoveByOwner(oldOwnerId); }
			catch (Exception ex) { if (theLog != null) theLog("[ModCleanup] 清理旧版关卡出怪/精英类型覆盖失败（忽略）: " + ex.Message); }
				try { ModParticleRegistry.RemoveParticlesByOwner(oldOwnerId); }
				catch (Exception ex) { if (theLog != null) theLog("[ModCleanup] 释放旧版原生粒子失败（忽略）: " + ex.Message); }
				try { ModArtRegistry.RemoveArtsByOwner(oldOwnerId); }
				catch (Exception ex) { if (theLog != null) theLog("[ModCleanup] 释放旧版美术失败（忽略）: " + ex.Message); }
				try { ModMapRegistry.UnregisterByOwner(oldOwnerId); }
				catch (Exception ex) { if (theLog != null) theLog("[ModCleanup] 注销旧版地图失败（忽略）: " + ex.Message); }
				try { ModSeedPacketStyleRegistry.UnregisterByOwner(oldOwnerId); }
				catch (Exception ex) { if (theLog != null) theLog("[ModCleanup] 注销旧版种子包样式失败（忽略）: " + ex.Message); }
				try { ModWaveApi.ClearWavePlansByOwner(oldOwnerId); } catch { }
				try { ModVanillaObjectApi.UnregisterByOwner(oldOwnerId); } catch { }
				try { ModOwnedRuntimeSettings.UnregisterByOwner(oldOwnerId); } catch { }
				try { ModStatusEvents.RemoveByOwner(oldOwnerId); } catch { }
				try { ModZombieDamageApi.RemoveHandlersByOwner(oldOwnerId); ModPlantDamageApi.RemoveHandlersByOwner(oldOwnerId); } catch { }
				try { EliteWavesApi.RemoveByOwner(oldOwnerId); } catch { }
				try { ModMenuRegistry.RemoveItemsByOwner(oldOwnerId); ModMenuRegistry.RemovePagesByOwner(oldOwnerId); } catch { }
				try { ModArmorRegistry.RemoveArmorsByOwner(oldOwnerId); }
				catch (Exception ex) { if (theLog != null) theLog("[ModCleanup] 停用旧版防具定义失败（忽略）: " + ex.Message); }
				try { ModGridApi.ClearGridAttributesByOwner(oldOwnerId); ModGridItemApi.ClearGridItemsByOwner(oldOwnerId); ModCoinApi.ClearCoinsByOwner(oldOwnerId); }
				catch (Exception ex) { if (theLog != null) theLog("[ModCleanup] 清理旧版世界扩展定义失败（忽略）: " + ex.Message); }
				try { ModEffects.RemoveByOwner(oldOwnerId); }
				catch (Exception ex) { if (theLog != null) theLog("[ModCleanup] 清理旧版特效失败（忽略）: " + ex.Message); }
				try { ModSoundRegistry.RemoveSoundsByOwner(oldOwnerId); }
				catch (Exception ex) { if (theLog != null) theLog("[ModCleanup] 释放旧版音效失败（忽略）: " + ex.Message); }
				try { ModMusicApi.UnloadAllByOwner(oldOwnerId); }
				catch (Exception ex) { if (theLog != null) theLog("[ModCleanup] 释放旧版音乐失败（忽略）: " + ex.Message); }
			}
			lock (sStateLock)
			{
				LoadedModState current;
				if (sLoadedStates.TryGetValue(theState.Info.Id, out current) && ReferenceEquals(current, theState))
				{
					sLoadedStates.Remove(theState.Info.Id);
				}
			}
			Harmony loadedHarmony;
			if (sLoadedHarmonies.TryGetValue(theState.Info.Id, out loadedHarmony) && ReferenceEquals(loadedHarmony, theState.Harmony))
			{
				sLoadedHarmonies.Remove(theState.Info.Id);
			}
#if ANDROID
			string simpleName = theState.Assembly.GetName().Name;
			Assembly mapped;
			if (sAndroidModAssemblies.TryGetValue(simpleName, out mapped) && ReferenceEquals(mapped, theState.Assembly))
			{
				sAndroidModAssemblies.Remove(simpleName);
			}
			PrepatchBridge.InvalidateAssembly(simpleName);
#endif
			try
			{
				if (theState.Context != null) theState.Context.Unload();
			}
			catch (Exception ex)
			{
				if (theLog != null)
				{
					theLog("[ModHotReload] 卸载旧程序集上下文失败（忽略）: " + ex.Message);
				}
			}
		}

		/// <summary>
		/// 入口约定：程序集内任意 public 类型上的
		/// <c>public static void OnModLoaded(Lawn.Modding.ModInfo)</c> 会被调用一次，
		/// 供不打补丁的事件型 MOD 订阅 ModEvents / 注册菜单项。
		/// 入口异常被隔离，不影响该 MOD 其余部分与其它 MOD。
		/// </summary>
		/// <summary>读取依赖方程序集级 [AddAllRequiresApi(major, minor)] 并在加载前与已加载共享 API 版本比对。</summary>
		private static void CheckDeclaredApiRequirements(Assembly theAssembly, ModInfo theMod, Action<string> theLog)
		{
			if (theAssembly == null) return;
			foreach (CustomAttributeData cad in theAssembly.GetCustomAttributesData())
			{
				Type at = cad.AttributeType;
				if (at == null || at.FullName != "PvZ.Modding.AddAll.AddAllRequiresApiAttribute") continue;
				if (cad.ConstructorArguments.Count < 2) continue;
				int reqMajor = Convert.ToInt32(cad.ConstructorArguments[0].Value);
				int reqMinor = Convert.ToInt32(cad.ConstructorArguments[1].Value);
				Assembly api = null;
				foreach (List<Assembly> registered in sSharedProviderAssemblies.Values)
				foreach (Assembly a in registered)
				{
					if (a != null && string.Equals(a.GetName().Name, "AddAllMod", StringComparison.OrdinalIgnoreCase)) { api = a; break; }
				}
                if (api == null)
                {
                    throw new InvalidOperationException("MOD " + theMod.Id + " 需要共享 API add_all >= " + reqMajor + "." + reqMinor + "，但 add_all 尚未加载；请声明 dependencies: [\"add_all\"] 并确认 add_all 可正常加载");
                }
				Type apiType = api.GetType("PvZ.Modding.AddAll.AddAllApi", false);
				if (apiType == null) throw new InvalidOperationException("MOD " + theMod.Id + " 需要 add_all API，但已加载的 AddAllMod 缺少 AddAllApi");
				FieldInfo majorField = apiType.GetField("VersionMajor", BindingFlags.Public | BindingFlags.Static);
				FieldInfo minorField = apiType.GetField("VersionMinor", BindingFlags.Public | BindingFlags.Static);
				int curMajor = majorField != null ? Convert.ToInt32(majorField.GetValue(null)) : 0;
				int curMinor = minorField != null ? Convert.ToInt32(minorField.GetValue(null)) : 0;
				if (reqMajor > curMajor || (reqMajor == curMajor && reqMinor > curMinor))
				{
					throw new InvalidOperationException("MOD " + theMod.Id + " 要求 add_all API >= " + reqMajor + "." + reqMinor + "，当前安装版本为 " + curMajor + "." + curMinor + "；请更新 add_all");
				}
				theLog("[ModLoader]   API 依赖预检通过: " + theMod.Id + " 需要 add_all >= " + reqMajor + "." + reqMinor + "，当前 " + curMajor + "." + curMinor);
			}
		}

		private static void InvokeEntryIfPresent(Assembly theAssembly, ModInfo theMod, ModLoadResult theResult, Action<string> theLog)
		{
			BindingFlags flags = BindingFlags.Public | BindingFlags.Static;
			foreach (Type type in theAssembly.GetTypes())
			{
				MethodInfo entry = null;
				try
				{
					entry = type.GetMethod("OnModLoaded", flags, null, new Type[] { typeof(ModInfo) }, null);
				}
				catch
				{
					continue;
				}
				if (entry == null)
				{
					continue;
				}
				try
				{
					entry.Invoke(null, new object[] { theMod });
					theLog("[ModLoader]   MOD " + theMod.Id + " 入口 OnModLoaded 已调用 (" + type.FullName + ")");
				}
				catch (Exception ex)
				{
					theResult.FailedCount++;
					theResult.Errors.Add(theMod.Id + ": OnModLoaded 入口异常 - " + ex.Message);
					theLog("[ModLoader][错误] MOD " + theMod.Id + " 入口 OnModLoaded 异常: " + ex);
				}
			}
		}

		/// <summary>发现程序集内 [HarmonyPatch] 类中的补丁方法，生成 "类型::方法 [种类]" 描述。</summary>
		private static List<string> DiscoverPatchMethods(Assembly theAssembly, List<string> theWhitelist)
		{
			List<string> result = new List<string>();
			BindingFlags flags = BindingFlags.Public | BindingFlags.NonPublic | BindingFlags.Instance | BindingFlags.Static | BindingFlags.DeclaredOnly;
			foreach (Type type in theAssembly.GetTypes())
			{
				bool hasPatchAttribute = false;
				foreach (object attribute in type.GetCustomAttributes(true))
				{
					string attrName = attribute.GetType().Name;
					if (attrName == "HarmonyPatch" || attrName == "HarmonyPatchAttribute")
					{
						hasPatchAttribute = true;
						break;
					}
				}
				if (!hasPatchAttribute)
				{
					continue;
				}
				if (theWhitelist != null && theWhitelist.Count > 0 && !theWhitelist.Contains(type.FullName))
				{
					continue;
				}
				foreach (MethodInfo method in type.GetMethods(flags))
				{
					string kind = PatchKindOf(method);
					if (kind != null)
					{
						result.Add(type.FullName + "::" + method.Name + " [" + kind + "]");
					}
				}
			}
			return result;
		}

		private static string PatchKindOf(MethodInfo theMethod)
		{
			foreach (object attribute in theMethod.GetCustomAttributes(true))
			{
				string name = attribute.GetType().Name;
				if (name == "HarmonyPrefix" || name == "HarmonyPrefixAttribute") return "prefix";
				if (name == "HarmonyPostfix" || name == "HarmonyPostfixAttribute") return "postfix";
				if (name == "HarmonyTranspiler" || name == "HarmonyTranspilerAttribute") return "transpiler";
				if (name == "HarmonyFinalizer" || name == "HarmonyFinalizerAttribute") return "finalizer";
			}
			return null;
		}

		/// <summary>
		/// 通过 GetPatchedMethods/GetPatchInfo 按 Harmony id 归属确认实际被补丁的方法。
		/// 该 fork 的归属信息格式未知，失败时静默降级（不影响补丁本身）。
		/// </summary>
		private static void TryRecordRuntimePatches(ModInfo theMod, Harmony theHarmony, ModLoadResult theResult, Action<string> theLog)
		{
			try
			{
				string harmonyId = "pvzmod." + theMod.Id;
				System.Collections.IEnumerable patched = theHarmony.GetPatchedMethods();
				foreach (object item in patched)
				{
					MethodBase method = item as MethodBase;
					if (method == null)
					{
						continue;
					}
					var info = Harmony.GetPatchInfo(method);
					if (info == null || info.Owners == null)
					{
						continue;
					}
					bool mine = false;
					foreach (string owner in info.Owners)
					{
						if (owner != null && owner.IndexOf(harmonyId, StringComparison.OrdinalIgnoreCase) >= 0)
						{
							mine = true;
							break;
						}
					}
					if (!mine)
					{
						continue;
					}
					string target = (method.DeclaringType != null ? method.DeclaringType.FullName : "?") + "::" + method.Name;
					string text = theMod.Id + " | 运行时确认: " + target;
					if (!theResult.AppliedPatches.Contains(text))
					{
						theResult.AppliedPatches.Add(text);
						theLog("[ModLoader]   [运行时确认] 已补丁 " + target);
					}
				}
			}
			catch (Exception ex)
			{
				theLog("[ModLoader] 运行时补丁归属枚举失败（不影响加载）: " + ex.Message);
			}
		}

		private static bool ManifestIdEquals(string theDir, string theId)
		{
			try
			{
				ModInfo info = ParseManifest(Path.Combine(theDir, "mod.json"), Path.GetFileName(theDir));
				return string.Equals(info.Id, theId, StringComparison.OrdinalIgnoreCase);
			}
			catch
			{
				return false;
			}
		}

		private static ModInfo ParseManifest(string thePath, string theFallbackId)
		{
			JObject root = JObject.Parse(File.ReadAllText(thePath));
			ModInfo info = new ModInfo();
			info.Id = (string)root["id"];
			if (string.IsNullOrEmpty(info.Id))
			{
				info.Id = theFallbackId;
			}
			info.Name = (string)root["name"] ?? info.Id;
			info.Version = (string)root["version"] ?? "0.0.0";
			info.Author = (string)root["author"];
			info.Description = (string)root["description"];
			info.Assembly = (string)root["assembly"];
			JToken order = root["order"];
			info.Order = (order != null) ? order.Value<int>() : 0;
			JToken enabled = root["enabled"];
			info.Enabled = (enabled == null) || enabled.Value<bool>();
			JToken patchClasses = root["patchClasses"];
			if (patchClasses != null)
			{
				info.PatchClasses = patchClasses.ToObject<List<string>>();
			}
			info.Dependencies = ParseDependencyIds(root["dependencies"]);
			info.OptionalDependencies = ParseDependencyIds(root["optionalDependencies"]);
			if (info.OptionalDependencies != null && info.Dependencies != null)
			{
				// 同一目标同时写在必选与可选里时，必选优先，避免产生重复边/歧义。
				info.OptionalDependencies.RemoveAll(dep => info.Dependencies.Any(hard => string.Equals(hard, dep, StringComparison.OrdinalIgnoreCase)));
				if (info.OptionalDependencies.Count == 0) info.OptionalDependencies = null;
			}
			info.Interactions = ParseInteractions(root["interactions"] ?? root["linkedMods"]);
			JToken shared = root["shared"];
			info.Shared = shared != null && shared.Value<bool>();
			return info;
		}

		/// <summary>按 dependencies 拓扑排序；缺失/禁用依赖或循环依赖标记失败并从加载队列隔离。</summary>
		private static List<ModInfo> ResolveLoadOrder(List<ModInfo> theMods, ModLoadResult theResult, Action<string> theLog)
		{
			List<ModInfo> ordered = new List<ModInfo>();
			List<ModInfo> pending = new List<ModInfo>();
			Dictionary<string, ModInfo> byId = new Dictionary<string, ModInfo>(StringComparer.OrdinalIgnoreCase);
			foreach (ModInfo m in theMods)
			{
				if (string.IsNullOrEmpty(m.Id) || byId.ContainsKey(m.Id)) { ordered.Add(m); continue; }
				byId[m.Id] = m;
				if (m.Enabled) pending.Add(m); else ordered.Add(m);
			}
			HashSet<string> done = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
			// 缺失或被禁用的依赖：直接失败，不让依赖方以残缺状态加载。
			for (int i = pending.Count - 1; i >= 0; i--)
			{
				ModInfo m = pending[i];
				if (m.Dependencies == null) continue;
				foreach (string dep in m.Dependencies)
				{
					ModInfo target;
					if (string.IsNullOrEmpty(dep) || !byId.TryGetValue(dep, out target) || !target.Enabled)
					{
						theResult.FailedCount++;
						theResult.Errors.Add(m.Id + ": 缺少或禁用了依赖 MOD " + dep);
						theLog("[ModLoader][错误] MOD " + m.Id + " 缺少或禁用了依赖 MOD: " + dep);
						pending.RemoveAt(i);
						break;
					}
				}
			}
			while (pending.Count > 0)
			{
				ModInfo next = null;
				ModInfo fallbackReady = null;
				foreach (ModInfo m in pending)
				{
					bool ready = true;
					if (m.Dependencies != null)
					{
						foreach (string dep in m.Dependencies)
						{
							if (!done.Contains(dep)) { ready = false; break; }
						}
					}
					if (!ready) continue;
					if (fallbackReady == null) fallbackReady = m;
					// 可选依赖只作为排序偏好：存在且此时仍在待加载队列中的可选依赖先加载；
					// 缺失/禁用/已因硬依赖失败被移除的不阻塞；可选循环会退化回 fallbackReady。
					bool optionalPending = false;
					if (m.OptionalDependencies != null)
					{
						foreach (string optDep in m.OptionalDependencies)
						{
							if (done.Contains(optDep)) continue;
							ModInfo target;
							if (byId.TryGetValue(optDep, out target) && target != null && target.Enabled && pending.Contains(target))
							{
								optionalPending = true;
								break;
							}
						}
					}
					if (!optionalPending) { next = m; break; }
				}
				if (next == null) next = fallbackReady;
				if (next == null)
				{
					foreach (ModInfo m in pending)
					{
						theResult.FailedCount++;
						theResult.Errors.Add(m.Id + ": 依赖循环或前置依赖加载失败");
						theLog("[ModLoader][错误] MOD " + m.Id + " 依赖循环或前置依赖加载失败");
					}
					break;
				}
				ordered.Add(next);
				pending.Remove(next);
				done.Add(next.Id);
			}
			return ordered;
		}

		/// <summary>解析 "dependencies"：字符串数组，或 {mod/id} 对象数组。</summary>
		private static List<string> ParseDependencyIds(JToken theToken)
		{
			if (theToken == null || theToken.Type != JTokenType.Array)
			{
				return null;
			}
			List<string> result = new List<string>();
			foreach (JToken item in theToken)
			{
				string id = item.Type == JTokenType.Object ? ((string)item["mod"] ?? (string)item["id"]) : (string)item;
				if (!string.IsNullOrEmpty(id))
				{
					result.Add(id);
				}
			}
			return result.Count > 0 ? result : null;
		}

		/// <summary>解析 "interactions"：字符串数组或 {mod/id, desc/description} 对象数组。</summary>
		private static List<ModLinkInfo> ParseInteractions(JToken theToken)
		{
			if (theToken == null || theToken.Type != JTokenType.Array)
			{
				return null;
			}
			List<ModLinkInfo> result = new List<ModLinkInfo>();
			foreach (JToken item in theToken)
			{
				if (item.Type == JTokenType.Object)
				{
					string modId = (string)item["mod"] ?? (string)item["id"];
					if (string.IsNullOrEmpty(modId))
					{
						continue;
					}
					string desc = (string)item["desc"] ?? (string)item["description"];
					result.Add(new ModLinkInfo { ModId = modId, Description = desc });
				}
				else
				{
					string plain = (string)item;
					if (!string.IsNullOrEmpty(plain))
					{
						result.Add(new ModLinkInfo { ModId = plain });
					}
				}
			}
			return result.Count > 0 ? result : null;
		}

		private static void WriteLog(string theBaseDirectory, List<string> theLines)
		{
			try
			{
				StringBuilder sb = new StringBuilder();
				foreach (string line in theLines)
				{
					sb.Append(line).Append("\r\n");
				}
			// 整段日志构建完成后交给诊断锁一次性写盘，避免并发 Log 追加被本次 WriteAllText 覆盖。
			ModDiagnostics.WriteLoadLog(Path.Combine(theBaseDirectory, "mods_log.txt"), sb.ToString());
			}
			catch
			{
				// 日志写不进去也不影响任何功能
			}
		}
	}
}
