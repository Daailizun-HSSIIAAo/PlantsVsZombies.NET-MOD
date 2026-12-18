#if ANDROID
// ============================================================================
// 构建期预补丁桥（Android 专用）。
//
// tools\ModPrepatch（Mono.Cecil）在构建期把补丁型 MOD 的 Harmony 补丁注入 LAWN.dll。
// 注入的 IL 不直接 call 补丁方法：JIT 编译期会按名解析 MOD 程序集，而该解析早于
// MOD 登记（且 MOD dll 不在 APK bundle 内、运行时无 Reflection.Emit），必然失败。
// 因此注入 IL 统一 call 本桥，由桥在运行时（补丁真正执行的时刻）反射解析并调用
// MOD 补丁方法：此时 LoadMods 已完成 MOD 登记，解析走 ModLoader 的回落链。
// ============================================================================
using System;
using System.Collections.Generic;
using System.Reflection;

namespace Lawn.Modding
{
	internal static class PrepatchBridge
	{
		private static readonly Dictionary<string, MethodInfo> sMethodCache = new Dictionary<string, MethodInfo>();

		/// <summary>prefix 入口：返回 false 表示补丁请求跳过原方法。</summary>
		public static bool RunPrefix(string theAssemblyName, string theTypeName, string theMethodName, object[] theArgs)
		{
			MethodInfo method = ResolveMethod(theAssemblyName, theTypeName, theMethodName);
			if (method == null)
			{
				// 补丁缺失（MOD 未推送/被删除）：保持原方法行为
				return true;
			}

			object result = method.Invoke(null, theArgs);
			return result is bool flag ? flag : true;
		}

		/// <summary>postfix 入口：异常隔离，绝不影响原方法返回值与主流程。</summary>
		public static void RunPostfix(string theAssemblyName, string theTypeName, string theMethodName, object[] theArgs)
		{
			try
			{
				MethodInfo method = ResolveMethod(theAssemblyName, theTypeName, theMethodName);
				method?.Invoke(null, theArgs);
			}
			catch
			{
			}
		}

		private static MethodInfo ResolveMethod(string theAssemblyName, string theTypeName, string theMethodName)
		{
			string key = theAssemblyName + "|" + theTypeName + "|" + theMethodName;
			MethodInfo cached;
			if (sMethodCache.TryGetValue(key, out cached))
			{
				return cached;
			}

			Assembly assembly = ModLoader.ResolveAndroidModAssembly(theAssemblyName);
			Type type = assembly?.GetType(theTypeName, false);
			MethodInfo method = type?.GetMethod(theMethodName, BindingFlags.Public | BindingFlags.Static);
			sMethodCache[key] = method;
			return method;
		}

		/// <summary>
		/// 热重载：某 MOD 程序集被新版本替换后清掉旧版本的方法缓存。
		/// 预注入 IL 仍按名调用本桥，下次命中时即解析到新程序集的补丁方法。
		/// </summary>
		public static void InvalidateAssembly(string theAssemblyName)
		{
			if (string.IsNullOrEmpty(theAssemblyName))
			{
				return;
			}
			List<string> remove = new List<string>();
			foreach (KeyValuePair<string, MethodInfo> pair in sMethodCache)
			{
				if (pair.Key.StartsWith(theAssemblyName + "|", StringComparison.Ordinal))
				{
					remove.Add(pair.Key);
				}
			}
			for (int i = 0; i < remove.Count; i++)
			{
				sMethodCache.Remove(remove[i]);
			}
		}
	}
}
#endif
