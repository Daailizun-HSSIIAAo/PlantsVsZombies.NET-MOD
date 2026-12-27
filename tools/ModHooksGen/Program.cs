// ============================================================================
// ModHooksGen：构建期自动全量 Hook 注入器（Mono.Cecil）
//
// 用法：ModHooksGen <LAWN.dll> [--in-place] [--catalog <path>] [--dry-run]
//
// 扫描程序集内所有「安全可注入」的方法，在每个方法入口注入自动 Prefix 调用、
// 每个正常 ret 前注入自动 Postfix 调用，IL 只调用游戏侧 ModDynamicHooks 桥：
//   HasAny (static bool) → HookGate[id & 0xFFFF] (bool[] 桶门，无调用短路) →
//   IsEnabled(id) → RunPrefix(id, instance, object[]) / RunPostfix(id, instance, object[], result)。
// 方法参数/返回值按签名装箱/拆箱，Prefix 可修改 object[] 并回写参数。
//
// 排除：构造器、泛型类型/泛型方法、接口/抽象/PInvoke、值类型实例方法、
//       byref/out/指针/函数指针/修饰符类型、含异常处理区的方法（避免破坏 try 边界）、
//       编译器生成类型/方法。注入后对修改过的方法把所有短分支提升为长分支，
//       并把原本指向 ret 的分支重定向到 Postfix 块首指令。
//
// 输出 catalog JSON：{ "version":1, "assembly":"LAWN", "count":N, "methods":[
//   { "id":int, "key":"Lawn.Type::Method(Param1,Param2)", "return":"System.Void" }, ... ] }
// 运行时 MOD 用 key 调用 ModDynamicHooks.AddPrefix/AddPostfix。
// ============================================================================
using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Reflection;
using System.Text;
using Mono.Cecil;
using Mono.Cecil.Cil;

namespace ModHooksGen
{
	internal static class Program
	{
		private const string MarkerKey = "PvZHooksGen";
		private const string BridgeTypeName = "Lawn.Modding.ModDynamicHooks";

		internal sealed class HookInfo
		{
			public int Id;
			public string Key;
			public string ReturnType;
			public string DeclaringType;
			public string MethodName;
		}

		private static int Main(string[] args)
		{
			string dllPath = null;
			string catalogPath = null;
			string deps = null;
			bool inPlace = false;
			bool dryRun = false;
			for (int i = 0; i < args.Length; i++)
			{
				if (args[i] == "--in-place") inPlace = true;
				else if (args[i] == "--dry-run") dryRun = true;
				else if (args[i] == "--catalog" && i + 1 < args.Length) catalogPath = args[++i];
				else if (args[i] == "--deps" && i + 1 < args.Length) deps = args[++i];
				else if (!args[i].StartsWith("--") && dllPath == null) dllPath = args[i];
			}
			if (dllPath == null)
			{
				Console.Error.WriteLine("用法: ModHooksGen <LAWN.dll> [--in-place] [--catalog <path>] [--dry-run]");
				return 2;
			}
			try
			{
				Run(Path.GetFullPath(dllPath), inPlace, catalogPath, dryRun, deps);
				return 0;
			}
			catch (Exception ex)
			{
				Console.Error.WriteLine("[ModHooksGen][错误] " + ex);
				return 1;
			}
		}

		private static void Run(string dllPath, bool inPlace, string catalogPath, bool dryRun, string deps)
		{
			DefaultAssemblyResolver resolver = new DefaultAssemblyResolver();
			resolver.AddSearchDirectory(Path.GetDirectoryName(dllPath));
			if (!string.IsNullOrEmpty(deps))
			{
				foreach (string dir in deps.Split(new char[] { ';' }, StringSplitOptions.RemoveEmptyEntries))
				{
					if (Directory.Exists(dir))
					{
						resolver.AddSearchDirectory(dir);
					}
				}
			}
			ReaderParameters rp = new ReaderParameters();
			rp.ReadWrite = false;
			rp.InMemory = true;
			rp.AssemblyResolver = resolver;
			ModuleDefinition module = ModuleDefinition.ReadModule(dllPath, rp);
			try
			{
				if (HasMarker(module))
				{
					Console.WriteLine("[ModHooksGen] 已包含 PvZHooksGen 标记，跳过: " + dllPath);
					return;
				}
				TypeDefinition bridge = module.Types.FirstOrDefault(t => t.FullName == BridgeTypeName);
				if (bridge == null)
				{
					throw new InvalidOperationException("未找到运行时桥类型 " + BridgeTypeName + "（LAWN 需包含 ModDynamicHooks）");
				}
				MethodReference mHasAny = null;
				MethodReference mIsEnabled = MakeMethodRef(module, bridge, "IsEnabled", module.TypeSystem.Boolean, module.TypeSystem.Int32);
				MethodReference mRunPrefix = MakeRunPrefixRef(module, bridge);
				MethodReference mRunPostfix = MakeRunPostfixRef(module, bridge);
				FieldReference fHasAny = new FieldReference("HasAny", module.TypeSystem.Boolean, bridge);
				FieldReference fHookGate = new FieldReference("HookGate", new ArrayType(module.TypeSystem.Boolean), bridge);

				List<HookInfo> hooks = new List<HookInfo>();
				HashSet<int> usedIds = new HashSet<int>();
				Dictionary<string, int> skip = new Dictionary<string, int>();
				int totalMethods = 0;
				int modified = 0;
				foreach (TypeDefinition type in GetAllTypes(module))
				{
					foreach (MethodDefinition method in type.Methods)
					{
						totalMethods++;
						string reason = SkipReason(module, type, method);
						if (reason != null)
						{
							Increment(skip, reason);
							continue;
						}
						string key = BuildKey(method);
						int id = ComputeId(key);
						if (usedIds.Contains(id))
						{
							Increment(skip, "hashCollision");
							continue;
						}
						HookInfo info = new HookInfo();
						info.Id = id;
						info.Key = key;
						info.ReturnType = method.ReturnType.FullName;
						info.DeclaringType = method.DeclaringType.FullName;
						info.MethodName = method.Name;
						hooks.Add(info);
						usedIds.Add(id);
						if (!dryRun)
						{
							InjectMethod(module, method, id, type.IsValueType, mIsEnabled, mRunPrefix, mRunPostfix, fHasAny, fHookGate);
							modified++;
						}
					}
				}
				Console.WriteLine("[ModHooksGen] 程序集: " + dllPath);
				Console.WriteLine("[ModHooksGen] 扫描方法 " + totalMethods + " 个，符合条件 " + hooks.Count + " 个，" + (dryRun ? "dry-run 未注入" : "已注入 " + modified + " 个") + "；跳过: " + string.Join(", ", skip.OrderByDescending(p => p.Value).Select(p => p.Key + "=" + p.Value)));
				if (catalogPath != null)
				{
					string fullCatalog = Path.GetFullPath(catalogPath);
					Directory.CreateDirectory(Path.GetDirectoryName(fullCatalog));
					WriteCatalog(fullCatalog, module.Assembly.Name.Name, hooks);
					Console.WriteLine("[ModHooksGen] Hook 目录已写入: " + fullCatalog + " (" + hooks.Count + " 条)");
				}
				if (!dryRun)
				{
					AddMarker(module);
					string output = inPlace ? dllPath : dllPath + ".hooked";
					module.Write(output);
					Console.WriteLine("[ModHooksGen] 输出: " + output);
				}
			}
			finally
			{
				module.Dispose();
			}
		}

		private static IEnumerable<TypeDefinition> GetAllTypes(ModuleDefinition module)
		{
			Stack<TypeDefinition> stack = new Stack<TypeDefinition>(module.Types.Reverse());
			while (stack.Count > 0)
			{
				TypeDefinition t = stack.Pop();
				yield return t;
				for (int i = t.NestedTypes.Count - 1; i >= 0; i--)
				{
					stack.Push(t.NestedTypes[i]);
				}
			}
		}

		private static void Increment(Dictionary<string, int> map, string key)
		{
			int c;
			map.TryGetValue(key, out c);
			map[key] = c + 1;
		}

		private static bool HasAttribute(Mono.Cecil.ICustomAttributeProvider provider, string fullName)
		{
			if (!provider.HasCustomAttributes) return false;
			foreach (CustomAttribute ca in provider.CustomAttributes)
			{
				if (ca.AttributeType.FullName == fullName) return true;
			}
			return false;
		}

		private static bool IsCompilerGenerated(Mono.Cecil.ICustomAttributeProvider provider)
		{
			return HasAttribute(provider, "System.Runtime.CompilerServices.CompilerGeneratedAttribute");
		}

		private static string SkipReason(ModuleDefinition module, TypeDefinition type, MethodDefinition method)
		{
			if (type.IsInterface) return "interface";
			if (type.IsValueType) return "valueType";
			if (type.FullName.StartsWith("Lawn.Modding.", StringComparison.Ordinal)) return "moddingInfrastructure";
			if (type.HasGenericParameters) return "genericType";
			if (type.Name.StartsWith("<") || type.Name.Contains("<")) return "generatedType";
			if (IsCompilerGenerated(type)) return "compilerGenerated";
			// UnsafeAccessor stubs are implemented by the runtime and can report HasBody with no IL.
			if (!method.HasBody || method.RVA == 0 || method.Body.Instructions.Count == 0) return "noBody";
			if (method.IsConstructor) return "constructor";
			if (method.IsAbstract) return "abstract";
			if (method.IsPInvokeImpl || method.IsInternalCall || method.IsRuntime) return "native";
			if (method.HasGenericParameters) return "genericMethod";
			if (method.Name.StartsWith("<") || method.Name.Contains("<")) return "generatedMethod";
			if (IsCompilerGenerated(method)) return "compilerGenerated";
			if (HasAttribute(method, "System.Runtime.CompilerServices.AsyncStateMachineAttribute")
				|| HasAttribute(method, "System.Runtime.CompilerServices.IteratorStateMachineAttribute")) return "stateMachine";
			try
			{
				if (!IsSimpleType(method.ReturnType, true)) return "unsupportedReturn";
				foreach (ParameterDefinition p in method.Parameters)
				{
					if (!IsSimpleType(p.ParameterType)) return "unsupportedParam";
				}
				if (method.Body.HasExceptionHandlers) return "hasExceptionHandlers";
				foreach (Instruction ins in method.Body.Instructions)
				{
					if (ins.OpCode == OpCodes.Jmp || ins.OpCode == OpCodes.Localloc) return "unsupportedIL";
				}
			}
			catch
			{
				return "typeResolutionFailed";
			}
			return null;
		}

		private static bool IsSimpleType(TypeReference t, bool allowVoid = false)
		{
			if (t == null) return false;
			if (t.MetadataType == MetadataType.Void) return allowVoid;
			if (t is ByReferenceType || t is PointerType || t is FunctionPointerType || t is GenericParameter
				|| t is RequiredModifierType || t is OptionalModifierType || t is PinnedType || t is SentinelType
				|| t is GenericInstanceType) return false;
			if (t is ArrayType) return IsSimpleType(((ArrayType)t).ElementType, false);
			// TypedReference 不能装进 object[]/泛型调用桥；ref struct（Span/ReadOnlySpan 等）也不能被 object[] 装箱。
			if (t.MetadataType == MetadataType.TypedByReference) return false;
			string fullName = t.FullName;
			if (fullName == "System.TypedReference" || fullName == "System.ArgIterator" || fullName == "System.RuntimeArgumentHandle"
				|| fullName == "System.RuntimeFieldHandle" || fullName == "System.RuntimeMethodHandle" || fullName == "System.RuntimeTypeHandle") return false;
			// 触发值类型判定（外部类型解析失败则保守跳过该方法）
			bool unused = t.IsValueType;
			if (t.IsValueType)
			{
				TypeDefinition resolved = t.Resolve();
				if (resolved != null && HasAttribute(resolved, "System.Runtime.CompilerServices.IsByRefLikeAttribute")) return false;
			}
			return true;
		}

		private static string BuildKey(MethodDefinition m)
		{
			StringBuilder sb = new StringBuilder();
			sb.Append(m.DeclaringType.FullName).Append("::").Append(m.Name).Append('(');
			for (int i = 0; i < m.Parameters.Count; i++)
			{
				if (i > 0) sb.Append(',');
				sb.Append(m.Parameters[i].ParameterType.FullName);
			}
			sb.Append(')');
			return sb.ToString();
		}

		private static int ComputeId(string key)
		{
			uint hash = 2166136261u;
			foreach (byte b in Encoding.UTF8.GetBytes(key))
			{
				hash ^= b;
				hash *= 16777619u;
			}
			return unchecked((int)hash);
		}

		private static MethodReference MakeMethodRef(ModuleDefinition module, TypeDefinition bridge, string name, TypeReference returnType, params TypeReference[] parameters)
		{
			MethodReference r = new MethodReference(name, returnType, bridge);
			r.HasThis = false;
			r.ExplicitThis = false;
			r.CallingConvention = MethodCallingConvention.Default;
			foreach (TypeReference p in parameters) r.Parameters.Add(new ParameterDefinition(p));
			return r;
		}

		private static MethodReference MakeRunPrefixRef(ModuleDefinition module, TypeDefinition bridge)
		{
			return MakeMethodRef(module, bridge, "RunPrefix", module.TypeSystem.Boolean, module.TypeSystem.Int32, module.TypeSystem.Object, new ArrayType(module.TypeSystem.Object));
		}

		private static MethodReference MakeRunPostfixRef(ModuleDefinition module, TypeDefinition bridge)
		{
			return MakeMethodRef(module, bridge, "RunPostfix", module.TypeSystem.Object, module.TypeSystem.Int32, module.TypeSystem.Object, new ArrayType(module.TypeSystem.Object), module.TypeSystem.Object);
		}

		private static void InjectMethod(ModuleDefinition module, MethodDefinition method, int hookId, bool declaringIsValueType,
			MethodReference mIsEnabled, MethodReference mRunPrefix, MethodReference mRunPostfix, FieldReference fHasAny, FieldReference fHookGate)
		{
			Mono.Cecil.Cil.MethodBody body = method.Body;
			ILProcessor proc = body.GetILProcessor();
			List<Instruction> originalRets = body.Instructions.Where(i => i.OpCode == OpCodes.Ret).ToList();
			bool isStatic = method.IsStatic;
			bool returnsVoid = method.ReturnType.MetadataType == MetadataType.Void;
			bool returnIsValue = !returnsVoid && method.ReturnType.IsValueType;
			Instruction firstOriginal = body.Instructions[0];

			VariableDefinition prefixArgsLocal = new VariableDefinition(new ArrayType(module.TypeSystem.Object));
			VariableDefinition continueLocal = new VariableDefinition(module.TypeSystem.Boolean);
			body.Variables.Add(prefixArgsLocal);
			body.Variables.Add(continueLocal);
			VariableDefinition defaultLocal = null;
			if (!returnsVoid && returnIsValue)
			{
				defaultLocal = new VariableDefinition(method.ReturnType);
				body.Variables.Add(defaultLocal);
			}
			VariableDefinition resultLocal = null;
			if (!returnsVoid)
			{
				resultLocal = new VariableDefinition(method.ReturnType);
				body.Variables.Add(resultLocal);
			}

			// ---------- Prefix ----------
			Instruction entryNop = proc.Create(OpCodes.Nop);
			Instruction applyNop = proc.Create(OpCodes.Nop);
			List<Instruction> pre = new List<Instruction>();
			pre.Add(proc.Create(OpCodes.Ldsfld, fHasAny));
			pre.Add(proc.Create(OpCodes.Brfalse, entryNop));
			EmitGateCheck(proc, hookId, fHookGate, entryNop, pre);
			pre.Add(proc.Create(OpCodes.Ldc_I4, hookId));
			pre.Add(proc.Create(OpCodes.Call, mIsEnabled));
			pre.Add(proc.Create(OpCodes.Brfalse, entryNop));
			EmitBuildArgsArray(module, proc, method, pre);
			pre.Add(proc.Create(OpCodes.Stloc, prefixArgsLocal));
			pre.Add(proc.Create(OpCodes.Ldc_I4, hookId));
			if (isStatic) pre.Add(proc.Create(OpCodes.Ldnull)); else pre.Add(proc.Create(OpCodes.Ldarg_0));
			pre.Add(proc.Create(OpCodes.Ldloc, prefixArgsLocal));
			pre.Add(proc.Create(OpCodes.Call, mRunPrefix));
			pre.Add(proc.Create(OpCodes.Stloc, continueLocal));
			pre.Add(proc.Create(OpCodes.Ldloc, continueLocal));
			pre.Add(proc.Create(OpCodes.Brtrue, applyNop));
			// canceled：返回 default(T)
			if (returnsVoid)
			{
				pre.Add(proc.Create(OpCodes.Ret));
			}
			else if (returnIsValue)
			{
				pre.Add(proc.Create(OpCodes.Ldloca, defaultLocal));
				pre.Add(proc.Create(OpCodes.Initobj, method.ReturnType));
				pre.Add(proc.Create(OpCodes.Ldloc, defaultLocal));
				pre.Add(proc.Create(OpCodes.Ret));
			}
			else
			{
				pre.Add(proc.Create(OpCodes.Ldnull));
				pre.Add(proc.Create(OpCodes.Ret));
			}
			pre.Add(applyNop);
			// 回写 Prefix 修改后的参数
			for (int i = 0; i < method.Parameters.Count; i++)
			{
				ParameterDefinition p = method.Parameters[i];
				pre.Add(proc.Create(OpCodes.Ldloc, prefixArgsLocal));
				pre.Add(proc.Create(OpCodes.Ldc_I4, i));
				pre.Add(proc.Create(OpCodes.Ldelem_Ref));
				if (p.ParameterType.IsValueType)
				{
					pre.Add(proc.Create(OpCodes.Unbox_Any, p.ParameterType));
				}
				else
				{
					pre.Add(proc.Create(OpCodes.Castclass, p.ParameterType));
				}
				// 显式给出 IL 参数槽索引：实例方法参数 0 是 this，声明参数从 1 开始。
				pre.Add(proc.Create(OpCodes.Starg, p.Index + (isStatic ? 0 : 1)));
			}
			pre.Add(entryNop);
			for (int i = pre.Count - 1; i >= 0; i--)
			{
				body.Instructions.Insert(0, pre[i]);
			}

			// ---------- Postfix（每个原始 ret 前） ----------
			foreach (Instruction ret in originalRets)
			{
				List<Instruction> post = new List<Instruction>();
				Instruction skipNop = proc.Create(OpCodes.Nop);
				if (!returnsVoid)
				{
					post.Add(proc.Create(OpCodes.Stloc, resultLocal));
				}
				post.Add(proc.Create(OpCodes.Ldsfld, fHasAny));
				post.Add(proc.Create(OpCodes.Brfalse, skipNop));
				EmitGateCheck(proc, hookId, fHookGate, skipNop, post);
				post.Add(proc.Create(OpCodes.Ldc_I4, hookId));
				post.Add(proc.Create(OpCodes.Call, mIsEnabled));
				post.Add(proc.Create(OpCodes.Brfalse, skipNop));
				post.Add(proc.Create(OpCodes.Ldc_I4, hookId));
				if (isStatic) post.Add(proc.Create(OpCodes.Ldnull)); else post.Add(proc.Create(OpCodes.Ldarg_0));
				EmitBuildArgsArray(module, proc, method, post);
				if (returnsVoid)
				{
					post.Add(proc.Create(OpCodes.Ldnull));
					post.Add(proc.Create(OpCodes.Call, mRunPostfix));
					post.Add(proc.Create(OpCodes.Pop));
				}
				else
				{
					post.Add(proc.Create(OpCodes.Ldloc, resultLocal));
					if (returnIsValue) post.Add(proc.Create(OpCodes.Box, method.ReturnType));
					post.Add(proc.Create(OpCodes.Call, mRunPostfix));
					if (returnIsValue) post.Add(proc.Create(OpCodes.Unbox_Any, method.ReturnType));
					else post.Add(proc.Create(OpCodes.Castclass, method.ReturnType));
					post.Add(proc.Create(OpCodes.Stloc, resultLocal));
				}
				post.Add(skipNop);
				if (!returnsVoid)
				{
					post.Add(proc.Create(OpCodes.Ldloc, resultLocal));
				}
				post.Add(proc.Create(OpCodes.Ret));
				Instruction suffixFirst = post[0];
				int index = body.Instructions.IndexOf(ret);
				for (int k = post.Count - 1; k >= 0; k--)
				{
					body.Instructions.Insert(index, post[k]);
				}
				foreach (Instruction flow in body.Instructions)
				{
					if (ReferenceEquals(flow.Operand, ret))
					{
						flow.Operand = suffixFirst;
					}
					else
					{
						// switch 的后继目标是 Instruction[]，逐项重定向返回分支，避免绕过 postfix。
						Instruction[] table = flow.Operand as Instruction[];
						if (table != null) for (int ti = 0; ti < table.Length; ti++) if (ReferenceEquals(table[ti], ret)) table[ti] = suffixFirst;
					}
				}
			}
			PromoteShortBranches(body);
		}

		// 桶门检查（无调用）：ldsfld HookGate; ldc.i4 id; conv.u2; ldelem.u1; brfalse skip。
		// 与 ModDynamicHooks.HookGate 的注册置位（id & 0xFFFF）保持一致；单调表，假阳性由后续 IsEnabled 精确兜底。
		private static void EmitGateCheck(ILProcessor proc, int hookId, FieldReference fHookGate, Instruction skip, List<Instruction> into)
		{
			into.Add(proc.Create(OpCodes.Ldsfld, fHookGate));
			into.Add(proc.Create(OpCodes.Ldc_I4, hookId));
			into.Add(proc.Create(OpCodes.Conv_U2));
			into.Add(proc.Create(OpCodes.Ldelem_U1));
			into.Add(proc.Create(OpCodes.Brfalse, skip));
		}

		private static void EmitBuildArgsArray(ModuleDefinition module, ILProcessor proc, MethodDefinition method, List<Instruction> into)
		{
			int count = method.Parameters.Count;
			into.Add(proc.Create(OpCodes.Ldc_I4, count));
			into.Add(proc.Create(OpCodes.Newarr, module.TypeSystem.Object));
			bool isStatic = method.IsStatic;
			for (int i = 0; i < count; i++)
			{
				ParameterDefinition p = method.Parameters[i];
				into.Add(proc.Create(OpCodes.Dup));
				into.Add(proc.Create(OpCodes.Ldc_I4, i));
				int ilIndex = i + (isStatic ? 0 : 1);
				if (ilIndex == 0) into.Add(proc.Create(OpCodes.Ldarg_0));
				else if (ilIndex == 1) into.Add(proc.Create(OpCodes.Ldarg_1));
				else if (ilIndex == 2) into.Add(proc.Create(OpCodes.Ldarg_2));
				else if (ilIndex == 3) into.Add(proc.Create(OpCodes.Ldarg_3));
				else into.Add(proc.Create(OpCodes.Ldarg, ilIndex));
				if (p.ParameterType.IsValueType)
				{
					into.Add(proc.Create(OpCodes.Box, p.ParameterType));
				}
				into.Add(proc.Create(OpCodes.Stelem_Ref));
			}
		}

		private static readonly Dictionary<int, OpCode> sOpCodesByValue = BuildOpCodeMap();

		private static Dictionary<int, OpCode> BuildOpCodeMap()
		{
			Dictionary<int, OpCode> map = new Dictionary<int, OpCode>();
			foreach (FieldInfo field in typeof(OpCodes).GetFields(BindingFlags.Public | BindingFlags.Static))
			{
				object raw = field.GetValue(null);
				if (raw is OpCode)
				{
					OpCode op = (OpCode)raw;
					if (!map.ContainsKey(op.Value)) map[op.Value] = op;
				}
			}
			return map;
		}

		private static void PromoteShortBranches(Mono.Cecil.Cil.MethodBody body)
		{
			foreach (Instruction ins in body.Instructions)
			{
				int value = ins.OpCode.Value;
				int longValue;
				// br.s(0x2B) .. blt.un.s(0x37) 全部提升为长形式（0x38..0x44）。
				if (value >= 0x2B && value <= 0x37) longValue = value + 13;
				else if (value == 0xDE) longValue = 0xDD;
				else continue;
				if (!(ins.Operand is Instruction)) continue;
				OpCode longOp;
				if (sOpCodesByValue.TryGetValue(longValue, out longOp))
				{
					ins.OpCode = longOp;
				}
			}
		}

		private static bool HasMarker(ModuleDefinition module)
		{
			foreach (CustomAttribute ca in module.Assembly.CustomAttributes)
			{
				if (ca.AttributeType.FullName == "System.Reflection.AssemblyMetadataAttribute"
					&& ca.ConstructorArguments.Count == 2
					&& (ca.ConstructorArguments[0].Value as string) == MarkerKey)
				{
					return true;
				}
			}
			return false;
		}

		private static void AddMarker(ModuleDefinition module)
		{
			MethodReference ctor = module.ImportReference(typeof(System.Reflection.AssemblyMetadataAttribute).GetConstructor(new Type[] { typeof(string), typeof(string) }));
			CustomAttribute attr = new CustomAttribute(ctor);
			attr.ConstructorArguments.Add(new CustomAttributeArgument(module.TypeSystem.String, MarkerKey));
			attr.ConstructorArguments.Add(new CustomAttributeArgument(module.TypeSystem.String, "1"));
			module.Assembly.CustomAttributes.Add(attr);
		}

		private static void WriteCatalog(string path, string assemblyName, List<HookInfo> hooks)
		{
			StringBuilder sb = new StringBuilder();
			sb.Append("{\n  \"version\": 1,\n  \"assembly\": \"").Append(JsonEscape(assemblyName)).Append("\",\n  \"count\": ").Append(hooks.Count).Append(",\n  \"methods\": [\n");
			for (int i = 0; i < hooks.Count; i++)
			{
				HookInfo h = hooks[i];
				sb.Append("    { \"id\": ").Append(h.Id).Append(", \"key\": \"").Append(JsonEscape(h.Key)).Append("\", \"return\": \"").Append(JsonEscape(h.ReturnType)).Append("\" }");
				if (i < hooks.Count - 1) sb.Append(',');
				sb.Append('\n');
			}
			sb.Append("  ]\n}\n");
			File.WriteAllText(path, sb.ToString(), new UTF8Encoding(false));
		}

		private static string JsonEscape(string s)
		{
			if (s == null) return "";
			return s.Replace("\\", "\\\\").Replace("\"", "\\\"").Replace("\n", "\\n").Replace("\r", "\\r").Replace("\t", "\\t");
		}
	}
}
