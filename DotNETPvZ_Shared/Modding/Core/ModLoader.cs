// ============================================================================
// PvZ.NET MOD 系统 —— P0：ModLoader
//
// 职责：
//   1. 扫描 <游戏目录>/Mods/ 下各子目录的 mod.json 清单（目录名可以不同于 mod.json 的 id）；
//   2. 用独立 AssemblyLoadContext 加载 MOD 程序集（隔离依赖，Lib.Harmony 共享游戏侧实例）；
//   3. PC 上通过 Harmony 运行时注入（Mixin 式）应用补丁；Android 不支持运行时生成 IL，
//      补丁 IL 由构建期 tools\ModPrepatch 预注入，这里只做补丁发现与报告：
//      - mod.json 未指定 patchClasses 时，扫描程序集内所有 [HarmonyPatch] 类；
//      - 指定时，仅应用/报告列出的补丁类；
//   4. 每个 MOD 独立 try/catch：单个 MOD 失败不影响无关 MOD 与游戏启动（硬依赖它的下游会按依赖规则拒载或级联卸载）；
//   5. 输出 mods_log.txt（清单、补丁明细、错误）。
//
// mod.json 格式：
//   {
//     "id": "sunflower_boost",          // 必填，唯一标识
//     "name": "Sunflower Boost",        // 显示名（可选）
//     "version": "0.1.0",               // 版本（可选）
//     "author": "作者名",                // 作者（可选，MOD 菜单详情页展示）
//     "description": "具体描述…",        // 描述（可选，MOD 菜单详情页展示）
//     "dependencies": ["mod_id"],       // 必选依赖的 MOD id（可选；也接受 { "mod": "..." } 或 { "id": "..." } 对象）。依赖必须存在、启用且已成功加载，否则本 MOD 拒载；提供方卸载时下游级联卸载
//     "optionalDependencies": ["id"],   // 可选依赖的 MOD id（可选；格式同上）。存在且启用时仅作为优先加载的排序偏好，并允许解析其共享 API；缺失/禁用/加载失败不阻止本 MOD 加载
//     "interactions": [                 // 联动 MOD（可选；字符串或 {mod, desc} 对象）
//       { "mod": "other_mod", "desc": "联动说明" }
//     ],
//     "assembly": "SunflowerBoost.dll", // 入口程序集（可选；必须是 MOD 目录内的相对路径，默认取目录内第一个不以 Lib.Harmony.dll 或 0_ 开头的 dll）
//     "order": 10,                      // 加载顺序，小者优先（可选，默认 0）
//     "enabled": true,                  // 是否启用（可选，默认 true）
//     "patchClasses": ["NS.MyPatch"],   // 仅应用指定补丁类（可选，默认全部扫描）
//     "shared": true,                   // 是否作为共享契约程序集加载到默认上下文，仅向声明依赖它的 MOD 提供同一 Assembly 实例（可选，默认 false）
//     "exportedLibraries": ["MagicLib"] // 仅向显式声明硬依赖本 MOD 的依赖方共享的辅助程序集名（可选）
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
		/// <summary>该 MOD 实际所在目录（供外置 MOD 读取自身随附的 JSON/art 等数据文件；Android 上 Assembly.Location 为空时尤其重要）。</summary>
		public string Directory;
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
		internal List<string> ExportedLibraries;
		/// <summary>清单结构版本（mod.json "schemaVersion"，缺省 1）。</summary>
		public int SchemaVersion = 1;
		/// <summary>MOD 需要的宿主 MOD API 版本 "major.minor"（mod.json "apiVersion"，可选；缺省视为兼容）。</summary>
		public string ApiVersion;
		/// <summary>打包工具声明的包内容哈希 "sha256:&lt;hex&gt;"（mod.json "contentHash"，可选；声明后加载器会校验）。</summary>
		public string ContentHash;
		/// <summary>声明式内容的默认语言/区域（mod.json "locale"，可选，例如 "zh-CN"）。</summary>
		public string Locale;
		/// <summary>声明式内容索引路径（mod.json "content"，可选；缺省为 content.json）。</summary>
		public string ContentFile;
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
		/// <summary>PC 运行时每个已加载 MOD 对应一个 Harmony 实例，用于热重载/卸载时按 MOD 撤销补丁（Android 使用构建期预补丁，不在此登记）。</summary>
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

		private static string NormalizeDirectory(string theDirectory)
		{
			if (string.IsNullOrEmpty(theDirectory)) return string.Empty;
			try { return Path.GetFullPath(theDirectory).TrimEnd(Path.DirectorySeparatorChar, Path.AltDirectorySeparatorChar); }
			catch { return theDirectory.TrimEnd(Path.DirectorySeparatorChar, Path.AltDirectorySeparatorChar); }
		}

		/// <summary>按加载目录（稳定身份，不随 mod.json Id 变更）查找已加载实例。</summary>
		internal static LoadedModState GetLoadedStateByDirectory(string theDirectory)
		{
			string normalized = NormalizeDirectory(theDirectory);
			if (normalized.Length == 0) return null;
			lock (sStateLock)
			{
				foreach (LoadedModState st in sLoadedStates.Values)
				{
					if (st != null && string.Equals(NormalizeDirectory(st.Directory), normalized, StringComparison.OrdinalIgnoreCase))
						return st;
				}
			}
			return null;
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
		/// <summary>当前线程正在执行 OnModLoaded 入口的 MOD id（供 ModMenuRegistry / ModConfigRegistry 归属识别）。</summary>
		[ThreadStatic]
		private static string tCurrentLoadingModId;
		internal static string CurrentLoadingModId
		{
			get { return tCurrentLoadingModId; }
			set { tCurrentLoadingModId = value; }
		}

		/// <summary>当前成功加载的 MOD 清单（只读接口；直接反映加载列表，热重载替换的条目会更新到末尾）。</summary>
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

		/// <summary>按 mod.json 的 id 解析 MOD 实际目录（兼容本地化/别名目录，如 Mods/魔法版 → magic_edition）。外置 MOD 应优先用 OnModLoaded 传入的 ModInfo.Directory，本方法作为回退。</summary>
		public static string GetModDirectory(string theModId)
		{
			return ModResourceGuard.ResolveModDirectory(theModId);
		}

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

			internal void BindLibraries(List<string> dependencies)
			{
				if (dependencies == null) return;
				foreach (string id in dependencies)
				{
					LoadedModState provider = GetLoadedState(id);
					if (provider?.Info?.ExportedLibraries == null || provider.Context == null) continue;
					// 只解析提供方程序集实际直接引用的程序集，绝不任意加载目录中的文件。
					foreach (AssemblyName reference in provider.Assembly.GetReferencedAssemblies())
					{
						if (!provider.Info.ExportedLibraries.Exists(n => string.Equals(n, reference.Name, StringComparison.OrdinalIgnoreCase))) continue;
						Assembly impl = provider.Context.LoadFromAssemblyName(reference);
						if (AssemblyLoadContext.GetLoadContext(impl) != provider.Context)
							throw new FileLoadException("Export is not owned by " + id + ": " + reference.Name);
						if (mShared.TryGetValue(reference.Name, out var existing) && existing != impl)
							throw new FileLoadException("Ambiguous exported library: " + reference.Name);
						mShared[reference.Name] = impl;
					}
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
			if (!reserved && simpleName != null && mShared.TryGetValue(simpleName, out var exported))
			{
				if (!CompatibleReference(theName, exported.GetName())) throw new FileLoadException("Incompatible export: " + theName.FullName);
				return exported;
			}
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

		private static bool CompatibleReference(AssemblyName requested, AssemblyName actual)
		{
			if (!string.Equals(requested.Name, actual.Name, StringComparison.OrdinalIgnoreCase)) return false;
			if (requested.Version != null && (actual.Version == null || actual.Version < requested.Version)) return false;
			byte[] wanted = requested.GetPublicKeyToken(), offered = actual.GetPublicKeyToken();
			if (wanted == null || wanted.Length == 0) return true;
			return offered != null && wanted.AsSpan().SequenceEqual(offered);
		}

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
					if (!CompatibleReference(theRequested, a.GetName())) continue;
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
		/// <summary>最近一次 LoadMods 的失败条目（"id: 原因"），供 MOD 管理器显示加载错误。</summary>
		public static IReadOnlyList<string> LastLoadErrors { get; private set; } = new List<string>();

		public static ModLoadResult LoadMods(string baseDirectory, TextWriter log)
		{
			return LoadMods(baseDirectory, log, false);
		}

		/// <summary>
		/// 扫描并加载所有 MOD；thePreserveLoadedSharedMods=true 用于热重启：
		/// 已加载且仍启用的 shared 契约 MOD 保留原实例（默认 ALC 无法热替换），只加载其余 MOD。
		/// </summary>
		internal static ModLoadResult LoadMods(string baseDirectory, TextWriter log, bool thePreserveLoadedSharedMods)
		{
			ModLoadResult result = new ModLoadResult();
			int keptSharedCount = 0;
			LastLoadErrors = new List<string>();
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

					if (thePreserveLoadedSharedMods && mod.Shared)
					{
						LoadedModState keptShared = GetLoadedState(mod.Id);
						if (keptShared != null && keptShared.Info != null && keptShared.Info.Shared)
						{
							keptSharedCount++;
							logLine("[ModLoader] 热重启保留已加载共享契约 MOD: " + mod.Id + " v" + mod.Version);
							continue;
						}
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

					string missingDependency;
					if (!AllHardDependenciesLoaded(mod, out missingDependency))
					{
						result.FailedCount++;
						result.Errors.Add(mod.Id + ": 前置依赖未成功加载: " + missingDependency);
						logLine("[ModLoader][错误] MOD " + mod.Id + " 前置依赖未成功加载，拒绝在残缺环境中加载: " + missingDependency);
						continue;
					}
					try
					{
						if (LoadOneMod(mod, modDir, result, logLine))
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
				if (keptSharedCount > 0)
				{
					logLine("[ModLoader] 热重启保留共享契约 " + keptSharedCount + " 个（当前生效共 " + sLoadedMods.Count + " 个）");
				}
			}
			catch (Exception ex4)
			{
				// 兜底：MOD 系统任何异常都不允许影响游戏启动
				result.Errors.Add("ModLoader 顶层异常: " + ex4.Message);
				logLine("[ModLoader][致命错误] " + ex4);
			}
			finally
			{
				try { LastLoadErrors = new List<string>(result.Errors); } catch { }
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
		internal sealed class StagedMod
		{
			public ModInfo Info;
			public string Directory;
			public string AssemblyPath;
			public Assembly Assembly;
			public AssemblyLoadContext Context;
			public bool Consumed;
		}

		/// <summary>
		/// 阶段一：只读解析清单，并把非共享的新程序集加载到全新隔离 ALC，完成 API 与补丁类预检，不修改任何全局注册或旧版状态；
		/// shared 程序集按设计直接加载到默认上下文。失败时卸载新 ALC，旧版本保持原样继续工作。
		/// </summary>
		internal static bool TryStageMod(ModInfo theMod, string theModDir, out StagedMod staged, out string theError, Action<string> theLog)
		{
			staged = null; theError = null;
			ModAssemblyLoadContext context = null;
			try
			{
				if (theMod == null) throw new ArgumentNullException("theMod");
				if (string.IsNullOrWhiteSpace(theMod.Id) || theMod.Id == "." || theMod.Id == ".." || theMod.Id.IndexOf('/') >= 0 || theMod.Id.IndexOf('\\') >= 0 || theMod.Id.IndexOf('\0') >= 0 || theMod.Id.IndexOf(':') >= 0)
					throw new InvalidDataException("MOD id 含非法路径字符或穿越段: " + theMod.Id);
				// 清单声明 contentHash 时校验目录内容未被篡改（与打包工具同一算法，mod.json 仅按规范化清单参与）。
				if (!string.IsNullOrEmpty(theMod.ContentHash))
				{
					JObject rawManifest;
					try { rawManifest = JObject.Parse(File.ReadAllText(Path.Combine(theModDir, "mod.json"))); }
					catch (Exception manifestEx)
					{
						throw new InvalidDataException("contentHash 校验无法读取 mod.json: " + manifestEx.Message);
					}
					List<string> hashErrors;
					string actualHash = ModContentHasher.ComputeDirectoryHash(theModDir, rawManifest, out hashErrors);
					if (hashErrors != null && hashErrors.Count > 0)
						throw new InvalidDataException("contentHash 校验失败（文件扫描错误）: " + string.Join("; ", hashErrors.ToArray()));
					if (!string.Equals(actualHash, theMod.ContentHash.Trim(), StringComparison.OrdinalIgnoreCase))
						throw new InvalidDataException("contentHash 不匹配：清单声明 " + theMod.ContentHash + "，目录实际为 " + actualHash + "（包内容被修改或篡改）");
				}
				string assemblyPath = null;
				bool assemblyDeclared = !string.IsNullOrEmpty(theMod.Assembly);
				if (assemblyDeclared)
				{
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
				if ((assemblyPath == null || !File.Exists(assemblyPath)) && !assemblyDeclared && IsCodeLessMod(theMod, theModDir))
				{
					if (theMod.Shared) throw new InvalidDataException("shared MOD 必须提供入口程序集(.dll): " + theMod.Id);
					if (theLog != null) theLog("[ModLoader] 加载无代码 MOD（数据/资源）: " + theMod.Id + " v" + theMod.Version + "（不创建程序集上下文）");
					staged = new StagedMod { Info = theMod, Directory = theModDir, AssemblyPath = null, Assembly = null, Context = null };
					return true;
				}
				if (assemblyPath == null || !File.Exists(assemblyPath))
					throw new FileNotFoundException("MOD 目录内未找到入口程序集(.dll): " + theModDir);
				if (theLog != null) theLog("[ModLoader] 加载 MOD: " + theMod.Id + " v" + theMod.Version + " (" + Path.GetFileName(assemblyPath) + ")");

				Assembly assembly;
				if (theMod.Shared)
				{
					context = null;
					assembly = AssemblyLoadContext.Default.LoadFromAssemblyPath(assemblyPath);
				}
				else
				{
					List<string> allowedShared = new List<string>();
					lock (sSharedLock)
					{
						if (theMod.Dependencies != null) foreach (string depId in theMod.Dependencies)
						{
							List<string> names;
							if (sSharedAssemblyNames.TryGetValue(depId, out names)) allowedShared.AddRange(names);
						}
						if (theMod.OptionalDependencies != null) foreach (string depId in theMod.OptionalDependencies)
						{
							List<string> names;
							if (sSharedAssemblyNames.TryGetValue(depId, out names)) allowedShared.AddRange(names);
						}
					}
					context = new ModAssemblyLoadContext(theMod.Id, theModDir, allowedShared);
					((ModAssemblyLoadContext)context).BindLibraries(theMod.Dependencies);
					using (FileStream assemblyStream = File.OpenRead(assemblyPath))
					{
						assembly = context.LoadFromStream(assemblyStream);
					}
				}
				CheckDeclaredApiRequirements(assembly, theMod, theLog);
				if (theMod.PatchClasses != null && theMod.PatchClasses.Count > 0)
				{
					foreach (string className in theMod.PatchClasses)
					{
						if (assembly.GetType(className, false) == null)
							throw new TypeLoadException("mod.json 指定的补丁类不存在: " + className);
					}
				}
				staged = new StagedMod { Info = theMod, Directory = theModDir, AssemblyPath = assemblyPath, Assembly = assembly, Context = context };
				return true;
			}
			catch (Exception ex)
			{
				if (context != null) { try { context.Unload(); } catch { } }
				theError = ex.Message;
				if (theLog != null) theLog("[ModLoader][错误] MOD " + (theMod != null ? theMod.Id : "<null>") + " 预加载失败（未改动旧版/全局状态）: " + ex);
				return false;
			}
		}

		/// <summary>判断目录是否为“无代码 MOD”（纯数据/纯资源）：无入口程序集（显式 assembly 或目录内非 Harmony 的 dll），且声明 content 或存在 content.json / assets 目录。</summary>
		internal static bool IsCodeLessMod(ModInfo theMod, string theModDir)
		{
			if (theMod == null || string.IsNullOrEmpty(theModDir)) return false;
			if (!string.IsNullOrEmpty(theMod.Assembly)) return false;
			try
			{
				if (Directory.Exists(theModDir))
				{
					foreach (string f in Directory.GetFiles(theModDir, "*.dll"))
					{
						string name = Path.GetFileName(f);
						if (name.Equals("Lib.Harmony.dll", StringComparison.OrdinalIgnoreCase) || name.StartsWith("0_", StringComparison.Ordinal)) continue;
						return false;
					}
				}
			}
			catch { }
			if (!string.IsNullOrEmpty(theMod.ContentFile)) return true;
			if (File.Exists(Path.Combine(theModDir, ModManifestSchema.DefaultContentFile))) return true;
			return Directory.Exists(Path.Combine(theModDir, "assets"));
		}

		internal static void DisposeStagedMod(StagedMod staged, Action<string> theLog)
		{
			if (staged == null || staged.Consumed) return;
			staged.Consumed = true;
			try { if (staged.Context != null) staged.Context.Unload(); } catch (Exception ex) { if (theLog != null) theLog("[ModLoader] 卸载未提交的新 ALC 失败（忽略）: " + ex.Message); }
		}

		/// <summary>
		/// 阶段二：把已预检的新程序集提交为活动版本（应用 Harmony 补丁 → 发现报告 → 调用入口）。
		/// 任一步失败都会回滚本版本补丁/注册/事件/共享映射/ALC，不写入 sLoadedStates。
		/// </summary>
		internal static bool CommitStagedMod(StagedMod staged, ModLoadResult theResult, Action<string> theLog, out LoadedModState newState)
		{
			newState = null;
			ModInfo theMod = staged.Info;
			Assembly assembly = staged.Assembly;
			Harmony harmony = null;
			int failedBeforeAll = theResult.FailedCount, errorsBeforeAll = theResult.Errors.Count;
			try
			{
				if (assembly != null && theMod.Shared)
				{
					lock (sSharedLock)
					{
						sSharedAssemblyNames[theMod.Id] = new List<string> { assembly.GetName().Name };
						sSharedProviderAssemblies[theMod.Id] = new List<Assembly> { assembly };
					}
				}
				List<string> patchers = new List<string>();
				if (assembly == null)
				{
					theLog("[ModLoader]   MOD " + theMod.Id + " 为无代码 MOD（数据/资源），跳过程序集与补丁加载");
				}
				else
				{
#if ANDROID
				EnsureAndroidResolveHook();
				sAndroidModAssemblies[assembly.GetName().Name] = assembly;
				patchers = DiscoverPatchMethods(assembly, theMod.PatchClasses);
				foreach (string patcher in patchers)
				{
					theResult.AppliedPatches.Add(theMod.Id + " | " + patcher + " [构建期预补丁]");
					theLog("[ModLoader]   [补丁] " + patcher + " (构建期预补丁)");
				}
				theLog("[ModLoader]   MOD " + theMod.Id + " 补丁 " + patchers.Count + " 个（构建期 Cecil 预补丁；运行时 Harmony 跳过）");
#else
				harmony = new Harmony("pvzmod." + theMod.Id);
				sLoadedHarmonies[theMod.Id] = harmony;
				if (theMod.PatchClasses != null && theMod.PatchClasses.Count > 0)
				{
					foreach (string className in theMod.PatchClasses)
					{
						Type type = assembly.GetType(className, false);
						if (type == null) throw new TypeLoadException("mod.json 指定的补丁类不存在: " + className);
						harmony.CreateClassProcessor(type).Patch();
					}
				}
				else
				{
					harmony.PatchAll(assembly);
				}
				patchers = DiscoverPatchMethods(assembly, theMod.PatchClasses);
				foreach (string patcher in patchers)
				{
					theResult.AppliedPatches.Add(theMod.Id + " | " + patcher);
					theLog("[ModLoader]   [补丁] " + patcher);
				}
				theLog("[ModLoader]   MOD " + theMod.Id + " 应用补丁 " + patchers.Count + " 个");
				TryRecordRuntimePatches(theMod, harmony, theResult, theLog);
#endif
				}
				int errorsBeforeEntry = theResult.Errors.Count, failedBeforeEntry = theResult.FailedCount;
				CurrentLoadingModId = theMod.Id;
				try
				{
					using (ModContext.Push(theMod.Id, theMod.Name, assembly))
					{
						if (assembly != null) InvokeEntryIfPresent(assembly, theMod, theResult, theLog);
						// 声明式内容（content.json）：代码 MOD 与无代码数据/资源 MOD 共用同一宿主数据层，入口先注册 C# 内容，再叠加 JSON。
						if (!ModDataContentLoader.ApplyForMod(theMod, staged.Directory, theLog))
						{
							theResult.FailedCount++;
							theResult.Errors.Add(theMod.Id + ": content.json 校验/应用失败（已回滚，详见 mods_log.txt）");
						}
					}
				}
				finally { CurrentLoadingModId = null; }
				if (theResult.Errors.Count > errorsBeforeEntry || theResult.FailedCount > failedBeforeEntry)
				{
					throw new InvalidOperationException("入口 OnModLoaded 执行失败，已回滚: " + (theResult.Errors.Count > 0 ? theResult.Errors[theResult.Errors.Count - 1] : "unknown"));
				}

				LoadedModState state = new LoadedModState();
				state.Info = theMod;
				state.Directory = staged.Directory;
				state.Assembly = assembly;
				state.Context = staged.Context;
#if !ANDROID
				state.Harmony = harmony;
#endif
				staged.Consumed = true;
				lock (sStateLock) { sLoadedStates[theMod.Id] = state; }
				newState = state;
				// 提交后才启用该 MOD 根目录 assets/ 下的内置原版资源覆盖；入口异常/回滚不会留下半激活资源。
				try { Lawn.ResourcePacks.ResourcePackManager.RefreshModResourcePacks(); } catch { }
				return true;
			}
			catch (Exception ex)
			{
				// 只有尚未记账的失败（补丁/报告阶段异常）在这里补记一次；入口异常已由 InvokeEntryIfPresent 记账。
				if (!(theResult.Errors.Count > errorsBeforeAll && theResult.FailedCount > failedBeforeAll))
				{
					theResult.FailedCount++;
					theResult.Errors.Add(theMod.Id + ": " + ex.Message);
				}
				if (theLog != null) theLog("[ModLoader][错误] MOD " + theMod.Id + " 提交失败，回滚新版补丁/注册/共享映射: " + ex.Message);
				RollbackStagedCommit(staged, harmony, theLog);
				return false;
			}
		}

		private static void RollbackStagedCommit(StagedMod staged, Harmony harmony, Action<string> theLog)
		{
			if (staged == null) return;
			string ownerId = staged.Info != null ? staged.Info.Id : null;
			Assembly assembly = staged.Assembly;
			try { if (!string.IsNullOrEmpty(ownerId)) CleanupOwnerRuntime(ownerId, assembly, theLog); } catch { }
#if !ANDROID
			try { if (harmony != null) harmony.UnpatchAll(harmony.Id); } catch { }
			if (!string.IsNullOrEmpty(ownerId))
			{
				Harmony current;
				if (sLoadedHarmonies.TryGetValue(ownerId, out current) && ReferenceEquals(current, harmony)) sLoadedHarmonies.Remove(ownerId);
			}
#endif
			try { if (!string.IsNullOrEmpty(ownerId)) InvalidateSharedProvider(ownerId); } catch { }
#if ANDROID
			try
			{
				if (assembly != null)
				{
					string simpleName = assembly.GetName().Name;
					Assembly mapped;
					if (sAndroidModAssemblies.TryGetValue(simpleName, out mapped) && ReferenceEquals(mapped, assembly)) sAndroidModAssemblies.Remove(simpleName);
					PrepatchBridge.InvalidateAssembly(simpleName);
				}
			}
			catch { }
#endif
			if (!staged.Consumed)
			{
				staged.Consumed = true;
				try { if (staged.Context != null) staged.Context.Unload(); } catch { }
			}
		}

		/// <summary>完整加载单个 MOD（阶段化 + 事务提交）；失败已计入 result.FailedCount/Errors 并完成回滚。</summary>
		internal static bool LoadOneMod(ModInfo theMod, string theModDir, ModLoadResult theResult, Action<string> theLog)
		{
			StagedMod staged;
			string error;
			if (!TryStageMod(theMod, theModDir, out staged, out error, theLog))
			{
				theResult.FailedCount++;
				theResult.Errors.Add((theMod != null ? theMod.Id : "<null>") + ": " + error);
				return false;
			}
			LoadedModState state;
			if (!CommitStagedMod(staged, theResult, theLog, out state))
			{
				return false;
			}
			return true;
		}

		/// <summary>检查 MOD 的全部硬依赖当前均已成功加载（运行期失败/禁用/热卸载后下游不得继续加载）。</summary>
		internal static bool AllHardDependenciesLoaded(ModInfo theMod, out string theMissing)
		{
			theMissing = null;
			if (theMod == null || theMod.Dependencies == null) return true;
			List<string> missing = new List<string>();
			foreach (string dep in theMod.Dependencies)
			{
				if (string.IsNullOrEmpty(dep)) continue;
				if (string.Equals(dep, theMod.Id, StringComparison.OrdinalIgnoreCase)) continue;
				if (!IsModLoaded(dep)) missing.Add(dep);
			}
			if (missing.Count == 0) return true;
			theMissing = string.Join(", ", missing.ToArray());
			return false;
		}

		/// <summary>返回当前已加载、硬依赖指定 provider 的下游 MOD Id（可含传递闭包），不含 provider 自身。</summary>
		internal static List<string> GetHardDependents(string theProviderId, bool theTransitive)
		{
			List<string> result = new List<string>();
			if (string.IsNullOrEmpty(theProviderId)) return result;
			List<LoadedModState> states = SnapshotLoadedStates();
			HashSet<string> targets = new HashSet<string>(StringComparer.OrdinalIgnoreCase) { theProviderId };
			bool changed = true;
			while (changed)
			{
				changed = false;
				foreach (LoadedModState st in states)
				{
					if (st == null || st.Info == null || string.IsNullOrEmpty(st.Info.Id) || st.Info.Dependencies == null) continue;
					if (targets.Contains(st.Info.Id)) continue;
					bool depends = false;
					foreach (string dep in st.Info.Dependencies)
						if (!string.IsNullOrEmpty(dep) && (theTransitive ? targets.Contains(dep) : string.Equals(dep, theProviderId, StringComparison.OrdinalIgnoreCase))) { depends = true; break; }
					if (!depends) continue;
					targets.Add(st.Info.Id);
					if (!result.Contains(st.Info.Id)) result.Add(st.Info.Id);
					changed = true;
				}
				if (!theTransitive) break;
			}
			return result;
		}

		private static void RunCleanupStep(Action<string> theLog, string theOwnerId, string theStep, Action theAction)
		{
			try { theAction(); }
			catch (Exception ex) { if (theLog != null) theLog("[ModCleanup] " + theOwnerId + " " + theStep + " 失败（忽略）: " + ex.Message); }
		}

		/// <summary>按真实 Owner 清理全部引擎代持注册/事件/Hook/UI/资源与运行时设置（包含随包辅助 DLL / 共享工具包回调）。</summary>
		internal static void CleanupOwnerRuntime(string theOwnerId, Assembly theAssembly, Action<string> theLog, bool preserveData = false)
		{
			if (string.IsNullOrEmpty(theOwnerId)) return;
			RunCleanupStep(theLog, theOwnerId, "棋盘功能菜单", delegate { ModBoardMenuApi.RemoveByOwner(theOwnerId); });
			RunCleanupStep(theLog, theOwnerId, "旧版 UI 控件", delegate { ModUIApi.ClearWidgetsByOwner(theOwnerId); });
			RunCleanupStep(theLog, theOwnerId, "旧版对话框", delegate { ModDialogApi.CloseAllByOwner(theOwnerId); });
			RunCleanupStep(theLog, theOwnerId, "原生对话框", delegate { ModNativeDialogApi.CloseAllByOwner(theOwnerId); });
			RunCleanupStep(theLog, theOwnerId, "重动画", delegate { ModReanimRegistry.RemoveReanimsByOwner(theOwnerId); });
			RunCleanupStep(theLog, theOwnerId, "字体", delegate { ModFontRegistry.RemoveFontsByOwner(theOwnerId); });
			RunCleanupStep(theLog, theOwnerId, "出怪覆盖", delegate { ModLevelSpawnApi.RemoveByOwner(theOwnerId); });
			RunCleanupStep(theLog, theOwnerId, "水路出怪规则", delegate { ModPoolSpawnApi.RemoveByOwner(theOwnerId); });
			RunCleanupStep(theLog, theOwnerId, "属性行出怪规则", delegate { ModGridSpawnApi.RemoveByOwner(theOwnerId); });
			RunCleanupStep(theLog, theOwnerId, "原生粒子", delegate { ModParticleRegistry.RemoveParticlesByOwner(theOwnerId); });
			RunCleanupStep(theLog, theOwnerId, "美术", delegate { ModArtRegistry.RemoveArtsByOwner(theOwnerId); });
			RunCleanupStep(theLog, theOwnerId, "地图", delegate { ModMapRegistry.UnregisterByOwner(theOwnerId); });
			RunCleanupStep(theLog, theOwnerId, "种子包样式", delegate { ModSeedPacketStyleRegistry.UnregisterByOwner(theOwnerId); });
			RunCleanupStep(theLog, theOwnerId, "卡槽数值", delegate { ModSeedPacketStatsRegistry.UnregisterByOwner(theOwnerId); });
			RunCleanupStep(theLog, theOwnerId, "植物属性", delegate { ModPlantStatsRegistry.UnregisterByOwner(theOwnerId); });
			RunCleanupStep(theLog, theOwnerId, "僵尸属性", delegate { ModZombieStatsRegistry.UnregisterByOwner(theOwnerId); });
			RunCleanupStep(theLog, theOwnerId, "僵尸魅惑强化", delegate { ModZombieCharmRegistry.UnregisterByOwner(theOwnerId); });
			RunCleanupStep(theLog, theOwnerId, "僵尸掉阳光", delegate { ModZombieSunDropRegistry.UnregisterByOwner(theOwnerId); });
			RunCleanupStep(theLog, theOwnerId, "三叶草增强", delegate { ModBloverRegistry.UnregisterByOwner(theOwnerId); });
			RunCleanupStep(theLog, theOwnerId, "阳光数值", delegate { ModSunValueRegistry.UnregisterByOwner(theOwnerId); });
			RunCleanupStep(theLog, theOwnerId, "报纸暴怒无敌", delegate { ModNewspaperRageRegistry.UnregisterByOwner(theOwnerId); });
			RunCleanupStep(theLog, theOwnerId, "僵尸穿甲", delegate { ModZombiePierceRegistry.UnregisterByOwner(theOwnerId); });
			RunCleanupStep(theLog, theOwnerId, "植物交互", delegate { ModPlantInteractionRegistry.UnregisterByOwner(theOwnerId); });
			RunCleanupStep(theLog, theOwnerId, "植物变身", delegate { ModPlantTransformRegistry.UnregisterByOwner(theOwnerId); });
			RunCleanupStep(theLog, theOwnerId, "巨人砸击改造", delegate { ModGargantuarSmashRegistry.UnregisterByOwner(theOwnerId); });
			RunCleanupStep(theLog, theOwnerId, "磁力菇选目标", delegate { ModMagnetTargetRegistry.UnregisterByOwner(theOwnerId); });
			RunCleanupStep(theLog, theOwnerId, "大嘴花吞噬", delegate { ModChomperRegistry.UnregisterByOwner(theOwnerId); });
			RunCleanupStep(theLog, theOwnerId, "阳光菇成长产量", delegate { ModSunShroomRegistry.UnregisterByOwner(theOwnerId); });
			RunCleanupStep(theLog, theOwnerId, "火爆辣椒冰爆", delegate { ModJalapenoRegistry.UnregisterByOwner(theOwnerId); });
			RunCleanupStep(theLog, theOwnerId, "玉米投手黄油冰冻", delegate { ModKernelPultRegistry.UnregisterByOwner(theOwnerId); });
			RunCleanupStep(theLog, theOwnerId, "防具优先判定", delegate { ModArmorPriorityRegistry.UnregisterByOwner(theOwnerId); });
			RunCleanupStep(theLog, theOwnerId, "坟墓模式", delegate { ModGraveModeRegistry.UnregisterByOwner(theOwnerId); });
			RunCleanupStep(theLog, theOwnerId, "锤僵尸模式", delegate { ModWhackAZombieRegistry.UnregisterByOwner(theOwnerId); });
			RunCleanupStep(theLog, theOwnerId, "出怪时序", delegate { ModSpawnTimingRegistry.UnregisterByOwner(theOwnerId); });
			RunCleanupStep(theLog, theOwnerId, "土豆地雷出土爆炸", delegate { ModPotatoMineRegistry.UnregisterByOwner(theOwnerId); });
			RunCleanupStep(theLog, theOwnerId, "胆小菇躲藏无视", delegate { ModScaredyShroomRegistry.UnregisterByOwner(theOwnerId); });
			RunCleanupStep(theLog, theOwnerId, "植物攻距", delegate { ModPlantAttackRangeRegistry.UnregisterByOwner(theOwnerId); });
			RunCleanupStep(theLog, theOwnerId, "火炬树桩转换", delegate { ModTorchwoodConversionRegistry.UnregisterByOwner(theOwnerId); });
			RunCleanupStep(theLog, theOwnerId, "子弹调优", delegate { ModProjectileTuningRegistry.UnregisterByOwner(theOwnerId); });
			RunCleanupStep(theLog, theOwnerId, "波次计划", delegate { ModWaveApi.ClearWavePlansByOwner(theOwnerId); });
			RunCleanupStep(theLog, theOwnerId, "原版对象覆盖", delegate { ModVanillaObjectApi.UnregisterByOwner(theOwnerId); });
			RunCleanupStep(theLog, theOwnerId, "运行时设置", delegate { ModOwnedRuntimeSettings.UnregisterByOwner(theOwnerId); });
			RunCleanupStep(theLog, theOwnerId, "状态事件", delegate { ModStatusEvents.RemoveByOwner(theOwnerId); });
			RunCleanupStep(theLog, theOwnerId, "伤害事件", delegate { ModZombieDamageApi.RemoveHandlersByOwner(theOwnerId); ModPlantDamageApi.RemoveHandlersByOwner(theOwnerId); });
			RunCleanupStep(theLog, theOwnerId, "精英规则", delegate { EliteWavesApi.RemoveByOwner(theOwnerId); });
			RunCleanupStep(theLog, theOwnerId, "菜单项/子页", delegate { ModMenuRegistry.RemoveItemsByOwner(theOwnerId); ModMenuRegistry.RemovePagesByOwner(theOwnerId); ModOptionsMenuApi.RemoveButtonsByOwner(theOwnerId); });
			RunCleanupStep(theLog, theOwnerId, "防具", delegate { ModArmorRegistry.RemoveArmorsByOwner(theOwnerId); });
			RunCleanupStep(theLog, theOwnerId, "世界扩展", delegate { ModGridApi.ClearGridAttributesByOwner(theOwnerId); ModGridItemApi.ClearGridItemsByOwner(theOwnerId); ModCoinApi.ClearCoinsByOwner(theOwnerId); ModWorldRenderOrderApi.ClearByOwner(theOwnerId); });
			if (!preserveData) RunCleanupStep(theLog, theOwnerId, "场景实例", delegate { ModWorldRuntime.FinishOwnerChange(Sexy.GlobalStaticVars.gLawnApp?.mBoard, theOwnerId, false); });
			RunCleanupStep(theLog, theOwnerId, "轻量特效", delegate { ModEffects.RemoveByOwner(theOwnerId); });
			RunCleanupStep(theLog, theOwnerId, "音效", delegate { ModSoundRegistry.RemoveSoundsByOwner(theOwnerId); });
			RunCleanupStep(theLog, theOwnerId, "音乐", delegate { ModMusicApi.UnloadAllByOwner(theOwnerId); });
			RunCleanupStep(theLog, theOwnerId, "事件", delegate { ModEvents.RemoveHandlersByOwner(theOwnerId); if (theAssembly != null) ModEvents.RemoveHandlersFromAssembly(theAssembly); });
			RunCleanupStep(theLog, theOwnerId, "局内事件/流程/特性", delegate {
				ModLevelEventApi.RemoveByOwner(theOwnerId);
				ModLevelFlowApi.RemoveByOwner(theOwnerId);
				ModLevelTraitsApi.RemoveByOwner(theOwnerId);
				ModLevelFeatureApi.RemoveByOwner(theOwnerId);
				if (theAssembly != null)
				{
					ModLevelEventApi.RemoveHandlersFromAssembly(theAssembly);
					ModLevelFlowApi.RemoveHandlersFromAssembly(theAssembly);
					ModLevelTraitsApi.RemoveHandlersFromAssembly(theAssembly);
					ModLevelFeatureApi.RemoveHandlersFromAssembly(theAssembly);
				}
			});
			RunCleanupStep(theLog, theOwnerId, "防具事件", delegate { ModArmorEvents.RemoveHandlersByOwner(theOwnerId); if (theAssembly != null) ModArmorEvents.RemoveHandlersFromAssembly(theAssembly); });
			RunCleanupStep(theLog, theOwnerId, "通用 Hook", delegate { ModHooks.RemoveHandlersByOwner(theOwnerId); if (theAssembly != null) ModHooks.RemoveHandlersFromAssembly(theAssembly); });
			RunCleanupStep(theLog, theOwnerId, "动态 Hook", delegate { ModDynamicHooks.RemoveHandlersByOwner(theOwnerId); if (theAssembly != null) ModDynamicHooks.RemoveHandlersFromAssembly(theAssembly); });
			RunCleanupStep(theLog, theOwnerId, "存档事件", delegate { ModSaveEvents.RemoveHandlersByOwner(theOwnerId); if (theAssembly != null) ModSaveEvents.RemoveHandlersFromAssembly(theAssembly); });
			RunCleanupStep(theLog, theOwnerId, "档案事件", delegate { ModProfileEvents.RemoveHandlersByOwner(theOwnerId); if (theAssembly != null) ModProfileEvents.RemoveHandlersFromAssembly(theAssembly); });
			RunCleanupStep(theLog, theOwnerId, "声明式内容", delegate { ModDataContentLoader.UnloadForMod(theOwnerId); });
			RunCleanupStep(theLog, theOwnerId, "内容定义", delegate { ModContentRegistry.UnregisterByOwner(theOwnerId); });
			RunCleanupStep(theLog, theOwnerId, "配置", delegate { ModConfigRegistry.RemoveByOwner(theOwnerId); });
			RunCleanupStep(theLog, theOwnerId, "关卡", delegate { ModLevelRegistry.UnregisterByOwner(theOwnerId); });
			RunCleanupStep(theLog, theOwnerId, "状态定义", delegate { ModStatusRegistry.UnregisterStatusesByOwner(theOwnerId); });
			RunCleanupStep(theLog, theOwnerId, "生成回调", delegate { ModSpawnApi.RemoveHandlersByOwner(theOwnerId); });
			RunCleanupStep(theLog, theOwnerId, "图鉴", delegate { ModAlmanacRegistry.UnregisterByOwner(theOwnerId); });
			RunCleanupStep(theLog, theOwnerId, "奖励注册/提交", delegate { ModAwardRegistry.ClearByOwner(theOwnerId); });
			RunCleanupStep(theLog, theOwnerId, "解锁规则", delegate { ModAwardUnlockApi.ClearByOwner(theOwnerId); });
			// 模拟服务：清理注册表与运行时；preserveData=true（热重载）时先刷新快照以便重新注册后恢复。
			RunCleanupStep(theLog, theOwnerId, "模拟服务", delegate { ModSimulationRuntime.CleanupOwner(theOwnerId, preserveData); });
			if (!preserveData) RunCleanupStep(theLog, theOwnerId, "存档内存", delegate { ModSavePersistence.PurgeOwner(theOwnerId); });
			RunCleanupStep(theLog, theOwnerId, "联机模式/传输/同步模型/会话", delegate { MultiplayerRegistry.RemoveByOwner(theOwnerId); });
			RunCleanupStep(theLog, theOwnerId, "服务", delegate { ModServiceRegistry.RemoveByOwner(theOwnerId); });
			RunCleanupStep(theLog, theOwnerId, "清理回调", delegate { ModCleanupRegistry.RunOwnerCleanup(theOwnerId, theLog); });
		}

		internal static void InvokeUnloadingEntry(Assembly theAssembly, ModInfo theMod, Action<string> theLog)
		{
			if (theAssembly == null) return;
			try
			{
				foreach (Type type in theAssembly.GetTypes())
				{
					MethodInfo entry = type.GetMethod("OnModUnloading", BindingFlags.Public | BindingFlags.Static, null, new Type[] { typeof(ModInfo) }, null);
					if (entry == null) continue;
					try
					{
						entry.Invoke(null, new object[] { theMod });
						if (theLog != null) theLog("[ModHotReload] 旧版本清理入口 OnModUnloading 已调用 (" + type.FullName + ")");
					}
					catch (Exception ex)
					{
						if (theLog != null) theLog("[ModHotReload] OnModUnloading 异常（隔离）: " + ex.Message);
					}
				}
			}
			catch { }
		}

		/// <summary>安全卸载一个已加载状态：卸载事件/入口 → 全 Owner 清理 → 撤销补丁 → 移除状态 → 卸载 ALC。</summary>
		internal static void UnloadState(LoadedModState theState, string theReason, Action<string> theLog, bool theNotifyEvents)
		{
			if (theState == null) return;
			string ownerId = theState.Info != null ? theState.Info.Id : null;
			if (string.IsNullOrEmpty(ownerId)) return;
			try
			{
				using (ModContext.Push(ownerId, theState.Info.Name, theState.Assembly))
				{
					if (theNotifyEvents) { try { ModEvents.RaiseModUnloading(theState.Info); } catch { } }
					InvokeUnloadingEntry(theState.Assembly, theState.Info, theLog);
					CleanupOwnerRuntime(ownerId, theState.Assembly, theLog);
				}
			}
			catch (Exception ex) { if (theLog != null) theLog("[ModCleanup] " + ownerId + " 卸载阶段异常（忽略）: " + ex.Message); }
#if !ANDROID
			try { if (theState.Harmony != null) theState.Harmony.UnpatchAll(theState.Harmony.Id); } catch { }
			lock (sStateLock)
			{
				Harmony loaded;
				if (sLoadedHarmonies.TryGetValue(ownerId, out loaded) && ReferenceEquals(loaded, theState.Harmony)) sLoadedHarmonies.Remove(ownerId);
			}
#endif
			lock (sStateLock)
			{
				LoadedModState current;
				if (sLoadedStates.TryGetValue(ownerId, out current) && ReferenceEquals(current, theState)) sLoadedStates.Remove(ownerId);
			}
			// 无论正常卸载、热重载替换还是依赖级联卸载，立即撤销该 MOD 内置资源覆盖并恢复下一优先级/原版资源。
			try { Lawn.ResourcePacks.ResourcePackManager.RefreshModResourcePacks(); } catch { }
#if ANDROID
			try
			{
				if (theState.Assembly != null)
				{
					string simpleName = theState.Assembly.GetName().Name;
					Assembly mapped;
					if (sAndroidModAssemblies.TryGetValue(simpleName, out mapped) && ReferenceEquals(mapped, theState.Assembly)) sAndroidModAssemblies.Remove(simpleName);
					PrepatchBridge.InvalidateAssembly(simpleName);
				}
			}
			catch { }
#endif
			try { InvalidateSharedProvider(ownerId); } catch { }
			try { if (theState.Context != null) theState.Context.Unload(); }
			catch (Exception ex) { if (theLog != null) theLog("[ModLoader] 卸载旧程序集上下文失败（忽略）: " + ex.Message); }
			RemoveLoadedModInfo(ownerId);
		}

		/// <summary>级联卸载依赖指定 provider 的已加载下游 MOD，并把根因通过 ModReloaded(false) 广播/记录。</summary>
		internal static int UnloadDependentsOf(string theProviderId, string theReason, Action<string> theLog)
		{
			List<string> dependents = GetHardDependents(theProviderId, true);
			int count = 0;
			for (int i = 0; i < dependents.Count; i++)
			{
				LoadedModState depState = GetLoadedState(dependents[i]);
				if (depState == null) continue;
				string reason = "前置 MOD " + theProviderId + " 失效: " + theReason;
				if (theLog != null) theLog("[ModLoader] 依赖失效级联卸载下游 MOD " + dependents[i] + " -> " + reason);
				UnloadState(depState, reason, theLog, true);
				try { ModEvents.RaiseModReloaded(depState.Info ?? new ModInfo { Id = dependents[i] }, false, reason); } catch { }
				count++;
			}
			return count;
		}

		/// <summary>热重载成功后刷新 ModInfo（LoadedMods 快照与内部状态保持一致）。</summary>
		internal static void ReplaceLoadedModInfo(ModInfo theNewInfo)
		{
			ReplaceLoadedModInfo(theNewInfo != null ? theNewInfo.Id : null, theNewInfo);
		}

		/// <summary>版本换代刷新清单：旧 Id 与新 Id 不同时移除旧条目，同 Id 时替换；不留下幽灵元数据。</summary>
		internal static void ReplaceLoadedModInfo(string theOldId, ModInfo theNewInfo)
		{
			if (theNewInfo == null) return;
			lock (sStateLock)
			{
				if (!string.IsNullOrEmpty(theOldId) && !string.Equals(theOldId, theNewInfo.Id, StringComparison.OrdinalIgnoreCase))
				{
					sLoadedMods.RemoveAll(m => m != null && string.Equals(m.Id, theOldId, StringComparison.OrdinalIgnoreCase));
				}
				for (int i = sLoadedMods.Count - 1; i >= 0; i--)
				{
					if (sLoadedMods[i] != null && string.Equals(sLoadedMods[i].Id, theNewInfo.Id, StringComparison.OrdinalIgnoreCase))
					{
						sLoadedMods.RemoveAt(i);
					}
				}
				sLoadedMods.Add(theNewInfo);
			}
		}

		/// <summary>热重载新版提交失败后恢复旧版：保留旧 ALC/程序集，重新应用旧补丁并重跑入口重建清理掉的注册。</summary>
		internal static bool ReactivateState(LoadedModState theOldState, Action<string> theLog)
		{
			if (theOldState == null || theOldState.Info == null) return false;
			string ownerId = theOldState.Info.Id;
			if (theOldState.Assembly == null)
			{
				// 无代码 MOD（数据/资源）：重新应用 content.json 并恢复状态登记。
				bool dataRestored = ModDataContentLoader.ApplyForMod(theOldState.Info, theOldState.Directory, theLog);
				if (dataRestored) lock (sStateLock) { sLoadedStates[ownerId] = theOldState; }
				try { Lawn.ResourcePacks.ResourcePackManager.RefreshModResourcePacks(); } catch { }
				if (theLog != null) theLog(dataRestored ? "[ModHotReload] 已回滚并恢复旧版无代码 MOD " + ownerId + " v" + theOldState.Info.Version : "[ModHotReload][错误] 回滚旧版无代码 MOD " + ownerId + " 失败");
				return dataRestored;
			}
			try
			{
#if ANDROID
				EnsureAndroidResolveHook();
				sAndroidModAssemblies[theOldState.Assembly.GetName().Name] = theOldState.Assembly;
#else
				Harmony harmony = new Harmony("pvzmod." + ownerId);
				theOldState.Harmony = harmony;
				lock (sStateLock) { sLoadedHarmonies[ownerId] = harmony; }
				if (theOldState.Info.PatchClasses != null && theOldState.Info.PatchClasses.Count > 0)
				{
					foreach (string className in theOldState.Info.PatchClasses)
					{
						Type type = theOldState.Assembly.GetType(className, false);
						if (type == null) throw new TypeLoadException("旧版补丁类不存在: " + className);
						harmony.CreateClassProcessor(type).Patch();
					}
				}
				else
				{
					harmony.PatchAll(theOldState.Assembly);
				}
#endif
				if (theOldState.Info.Shared)
				{
					lock (sSharedLock)
					{
						sSharedAssemblyNames[ownerId] = new List<string> { theOldState.Assembly.GetName().Name };
						sSharedProviderAssemblies[ownerId] = new List<Assembly> { theOldState.Assembly };
					}
				}
				ModLoadResult entryResult = new ModLoadResult();
				CurrentLoadingModId = ownerId;
				using (ModContext.Push(ownerId, theOldState.Info.Name, theOldState.Assembly))
				{
					try { InvokeEntryIfPresent(theOldState.Assembly, theOldState.Info, entryResult, theLog); }
					finally { CurrentLoadingModId = null; }
				}
				if (entryResult.FailedCount == 0) lock (sStateLock) { sLoadedStates[ownerId] = theOldState; }
				try { Lawn.ResourcePacks.ResourcePackManager.RefreshModResourcePacks(); } catch { }
				if (theLog != null)
				{
					if (entryResult.FailedCount == 0) theLog("[ModHotReload] 已回滚并恢复旧版 MOD " + ownerId + " v" + theOldState.Info.Version);
					else theLog("[ModHotReload][警告] 旧版 " + ownerId + " 重新激活时入口仍有异常（将卸载旧版）: " + string.Join("; ", entryResult.Errors.ToArray()));
				}
				return entryResult.FailedCount == 0;
			}
			catch (Exception ex)
			{
				if (theLog != null) theLog("[ModHotReload][错误] 回滚旧版 " + ownerId + " 失败: " + ex);
				return false;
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

		/// <summary>注销旧版本 MOD 的运行时状态并请求卸载其程序集（热重载/禁用/删除用）。</summary>
		internal static void UnregisterState(LoadedModState theState, Action<string> theLog)
		{
			UnloadState(theState, "MOD 已卸载或禁用", theLog, true);
		}

		/// <summary>热重载新版提交成功后的旧版收尾：移除旧 Id 状态映射（若改名）、卸载旧 ALC/共享提供者。</summary>
		internal static void FinalizeReplacedState(LoadedModState theOldState, string theNewId, Action<string> theLog)
		{
			if (theOldState == null) return;
			string oldId = theOldState.Info != null ? theOldState.Info.Id : null;
			if (!string.IsNullOrEmpty(oldId) && !string.Equals(oldId, theNewId, StringComparison.OrdinalIgnoreCase))
			{
				lock (sStateLock)
				{
					LoadedModState current;
					if (sLoadedStates.TryGetValue(oldId, out current) && ReferenceEquals(current, theOldState)) sLoadedStates.Remove(oldId);
					Harmony oldHarmony;
					if (sLoadedHarmonies.TryGetValue(oldId, out oldHarmony) && ReferenceEquals(oldHarmony, theOldState.Harmony)) sLoadedHarmonies.Remove(oldId);
				}
				try { InvalidateSharedProvider(oldId); } catch { }
			}
			try { if (theOldState.Context != null) theOldState.Context.Unload(); }
			catch (Exception ex) { if (theLog != null) theLog("[ModHotReload] 卸载旧版 ALC 失败（忽略）: " + ex.Message); }
#if ANDROID
			try
			{
				if (theOldState.Assembly != null)
				{
					string simpleName = theOldState.Assembly.GetName().Name;
					PrepatchBridge.InvalidateAssembly(simpleName);
					Assembly mapped;
					if (sAndroidModAssemblies.TryGetValue(simpleName, out mapped) && ReferenceEquals(mapped, theOldState.Assembly))
					{
						// 同一简单名的新版已在 Commit 阶段登记；只有未被替换时才清除旧映射。
						sAndroidModAssemblies.Remove(simpleName);
					}
				}
			}
			catch { }
#endif
		}

		/// <summary>
		/// 入口约定（对应下方 InvokeEntryIfPresent）：程序集内每个声明了
		/// <c>public static void OnModLoaded(Lawn.Modding.ModInfo)</c> 的类型（不限于 public 类型，通常为入口类型）都会各被调用一次，
		/// 供不打补丁的事件型 MOD 订阅 ModEvents / 注册菜单项。
		/// 单个入口方法抛出的异常会被捕获并记为加载失败，不影响其它类型入口方法的调用；但提交阶段会因此回滚整个 MOD（不会保留该 MOD 的半加载状态），其它 MOD 不受影响。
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
			string manifestText = File.ReadAllText(thePath);
			if (manifestText.Length > ModManifestSchema.MaxManifestBytes)
				throw new InvalidDataException("mod.json 超过大小上限 " + ModManifestSchema.MaxManifestBytes + " 字节");
			JObject root = JObject.Parse(manifestText);
			string manifestDepthError;
			if (!ModManifestSchema.CheckJsonDepth(root, ModManifestSchema.MaxJsonDepth, out manifestDepthError))
				throw new InvalidDataException("mod.json " + manifestDepthError);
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
			if (string.IsNullOrEmpty(info.Assembly)) info.Assembly = (string)root["entry"];
			// ---- 清单扩展字段（A-01）：缺省保持原有行为 ----
			JToken schemaVersionToken = root["schemaVersion"];
			if (schemaVersionToken != null && schemaVersionToken.Type != JTokenType.Null)
			{
				int schemaVersion = schemaVersionToken.Value<int>();
				if (schemaVersion < 1 || schemaVersion > ModManifestSchema.CurrentSchemaVersion)
					throw new InvalidDataException("不支持的清单 schemaVersion: " + schemaVersion + "（宿主支持 1.." + ModManifestSchema.CurrentSchemaVersion + "）");
				info.SchemaVersion = schemaVersion;
			}
			string apiVersion = (string)root["apiVersion"];
			if (!string.IsNullOrEmpty(apiVersion))
			{
				string apiError, apiWarning;
				if (!ModApiVersionPolicy.Check(apiVersion, out apiError, out apiWarning))
					throw new InvalidDataException(apiError);
				info.ApiVersion = apiVersion.Trim();
			}
			string contentHash = (string)root["contentHash"];
			if (!string.IsNullOrEmpty(contentHash))
			{
				if (!ModContentHasher.IsHashFormat(contentHash))
					throw new InvalidDataException("contentHash 格式非法（需要 sha256:<64位十六进制>）: " + contentHash);
				info.ContentHash = contentHash.Trim();
			}
			string locale = (string)root["locale"];
			if (!string.IsNullOrEmpty(locale))
			{
				if (!ModPackageValidator.IsValidLocale(locale))
					throw new InvalidDataException("locale 格式非法（例如 zh-CN）: " + locale);
				info.Locale = locale.Trim();
			}
			string contentFile = (string)root["content"];
			if (!string.IsNullOrEmpty(contentFile))
			{
				string normalizedContent = contentFile.Replace('\\', '/').Trim();
				if (!ModPackageValidator.IsSafeRelativePath(normalizedContent))
					throw new InvalidDataException("content 必须是 MOD 目录内的安全相对路径: " + contentFile);
				info.ContentFile = normalizedContent;
			}
			info.Directory = Path.GetDirectoryName(thePath);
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
			// 只有显式声明依赖的 MOD 才能共享辅助程序集。
			// 让该程序集的生命周期保留在提供方的可回收上下文中。
			if (root["exportedLibraries"] is JArray exports)
			{
				foreach (JToken item in exports)
				{
					string name = item.Type == JTokenType.String ? ((string)item).Trim() : "";
					if (name.Length == 0 || name.IndexOfAny(new[] { '/', '\\', ':', ',' }) >= 0)
						throw new InvalidDataException("Invalid exported library name.");
					(info.ExportedLibraries ??= new List<string>()).Add(name);
				}
			}
			else if (string.Equals(info.Id, "magic_edition", StringComparison.OrdinalIgnoreCase)
				&& string.Equals(info.Assembly, "MagicEdition.dll", StringComparison.OrdinalIgnoreCase))
			{
				// 原版 MagicEdition 发行版附带的旧清单：未声明 exportedLibraries，需要兼容其导出的 MagicLib。
				info.ExportedLibraries = new List<string> { "MagicLib" };
			}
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
