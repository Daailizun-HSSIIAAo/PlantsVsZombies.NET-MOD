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
			// 含 try/catch 的目标方法可能在保护区外（方法入口）调用本桥，
			// 因此解析阶段也必须异常隔离，绝不能让反射异常逃逸出原方法。
			try
			{
				MethodInfo method = ResolveMethod(theAssemblyName, theTypeName, theMethodName, theArgs);
				if (method == null)
				{
					// 补丁缺失（MOD 未推送/被删除）：保持原方法行为
					return true;
				}
				object result = method.Invoke(null, theArgs);
				return result is bool flag ? flag : true;
			}
			catch (Exception ex) { ModDiagnostics.Log("PrepatchBridge.Prefix", ex.GetType().Name + ": " + ex.Message); return true; }
		}

		/// <summary>postfix 入口：异常隔离，绝不影响原方法返回值与主流程。</summary>
		public static void RunPostfix(string theAssemblyName, string theTypeName, string theMethodName, object[] theArgs)
		{
			try
			{
				MethodInfo method = ResolveMethod(theAssemblyName, theTypeName, theMethodName, theArgs);
				method?.Invoke(null, theArgs);
			}
			catch (Exception ex) { ModDiagnostics.Log("PrepatchBridge.Postfix", ex.GetType().Name + ": " + ex.Message); }
		}

		private static MethodInfo ResolveMethod(string theAssemblyName, string theTypeName, string theMethodName, object[] theArgs)
		{
			object[] args = theArgs ?? new object[0];
			string key = theAssemblyName + "|" + theTypeName + "|" + theMethodName + "/" + args.Length + ":" + string.Join(",", Array.ConvertAll(args, a => a != null ? a.GetType().FullName : "<null>"));
			MethodInfo cached;
			if (sMethodCache.TryGetValue(key, out cached))
			{
				return cached;
			}

			Assembly assembly = ModLoader.ResolveAndroidModAssembly(theAssemblyName);
			// Cecil 的嵌套类型名是 Outer/Inner，反射要求 Outer+Inner；先尝试规范反射名，再兼容旧缓存/原始写法。
			Type type = null;
			if (assembly != null)
			{
				type = ResolveCecilTypeName(assembly, theTypeName);
				if (type == null && theTypeName != null) type = assembly.GetType(theTypeName, false);
			}
			MethodInfo method = null;
			if (type != null)
			{
				// 与构建期反射范围对齐：非 public 的静态补丁也解析；实例补丁不能靠 null 目标调用，明确跳过而非误调用。
				foreach (MethodInfo candidate in type.GetMethods(BindingFlags.Public | BindingFlags.NonPublic | BindingFlags.Static))
				{
					if (!string.Equals(candidate.Name, theMethodName, StringComparison.Ordinal)) continue;
					ParameterInfo[] ps = candidate.GetParameters();
					if (ps.Length != args.Length) continue;
					bool compatible = true;
					for (int i = 0; i < ps.Length; i++)
					{
						Type pt = ps[i].ParameterType;
						if (args[i] == null) { if (pt.IsValueType && Nullable.GetUnderlyingType(pt) == null) { compatible = false; break; } }
						else if (!pt.IsInstanceOfType(args[i])) { compatible = false; break; }
					}
					if (compatible) { method = candidate; break; }
				}
			}
			// 仅缓存成功解析的方法；解析失败不写永久 null，后补装/重新启用的补丁下次调用可自动生效。
			if (method != null) sMethodCache[key] = method;
			return method;
		}

		// 将 Cecil FullName（Outer/Inner、泛型参数用尖括号）转换为反射可解析的 RuntimeType；失败返回 null 交由兼容回退。
		private static Type ResolveCecilTypeName(Assembly assembly, string name)
		{
			if (string.IsNullOrEmpty(name)) return null;
			name = name.Trim();
			int bracket = name.IndexOf('<');
			if (bracket >= 0)
			{
				if (!name.EndsWith(">", StringComparison.Ordinal)) return null;
				string defName = name.Substring(0, bracket).Replace('/', '+');
				string inner = name.Substring(bracket + 1, name.Length - bracket - 2);
				List<string> parts = new List<string>(); int depth = 0, start = 0;
				for (int i = 0; i < inner.Length; i++)
				{
					char c = inner[i]; if (c == '<' || c == '[') depth++; else if (c == '>' || c == ']') depth--; else if (c == ',' && depth == 0) { parts.Add(inner.Substring(start, i - start).Trim()); start = i + 1; }
				}
				parts.Add(inner.Substring(start).Trim());
				Type def = assembly.GetType(defName, false) ?? Type.GetType(defName, false); if (def == null) return null;
				Type[] args = new Type[parts.Count];
				for (int i = 0; i < args.Length; i++) { args[i] = ResolveCecilTypeName(assembly, parts[i]); if (args[i] == null) return null; }
				try { return def.MakeGenericType(args); } catch { return null; }
			}
			string scalar = name.Replace('/', '+');
			Type found = Type.GetType(scalar, false); if (found == null) found = assembly.GetType(scalar, false);
			if (found == null && !scalar.Contains(".")) { try { found = Type.GetType("System." + scalar, false); } catch { } }
			return found;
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
