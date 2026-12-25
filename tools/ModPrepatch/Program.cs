// ============================================================================
// ModPrepatch：构建期补丁型 MOD 预补丁器（Android 专用路径）。
//
// 背景：.NET for Android 运行时不支持 Reflection.Emit，Harmony 的运行时方法体
// 重写后端（PatchFunctions.UpdateWrapper）抛 NotImplementedException。补丁型
// MOD 因此改由本工具在**构建期**用 Mono.Cecil 把补丁 IL 直接注入游戏程序集
// （LAWN.dll），APK 打包的即为已补丁程序集；运行时 ModLoader 跳过 Harmony 阶段。
//
// 用法：
//   ModPrepatch <gameLawnDll> <modsDir> [--in-place]
//     gameLawnDll : Android 构建输出的 LAWN.dll（bin 或 obj 副本）
//     modsDir     : MOD 根目录（每个子目录一个 MOD：mod.json + dll）
//     --in-place  : 直接覆写 gameLawnDll；缺省写 <gameLawnDll>.patched
//
// 支持的 Harmony 语义子集（与示例 MOD 一致）：
//   * [HarmonyPatch] 静态补丁类 + static MethodBase TargetMethod()；
//   * [HarmonyPrefix] / [HarmonyPostfix] 静态方法；
//   * 参数绑定：__instance（object 或声明类型）、原方法参数按名绑定；
//   * postfix 的 __result（byref 或按值）；
//   * prefix 返回 bool 时 false 跳过原方法体（返回默认值）。
// 不支持（报错而非静默）：__state、transpiler、finalizer、TargetMethod 缺省。
// ============================================================================
using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Reflection;
using System.Text;
using System.Threading;
using Mono.Cecil;
using Mono.Cecil.Cil;
using Newtonsoft.Json.Linq;

namespace ModPrepatch
{
    internal static class Program
    {
        private static int Main(string[] args)
        {
            string gameDll = null;
            string modsDir = null;
            bool inPlace = false;
            List<string> depsDirs = new List<string>();
            for (int i = 0; i < args.Length; i++)
            {
                if (args[i] == "--in-place")
                {
                    inPlace = true;
                }
                else if (args[i] == "--deps" && i + 1 < args.Length)
                {
                    depsDirs = args[++i].Split(';').Where(d => !string.IsNullOrWhiteSpace(d)).ToList();
                }
                else if (gameDll == null)
                {
                    gameDll = args[i];
                }
                else if (modsDir == null)
                {
                    modsDir = args[i];
                }
            }
            if (gameDll == null || modsDir == null || !File.Exists(gameDll) || !Directory.Exists(modsDir))
            {
                Console.Error.WriteLine("用法: ModPrepatch <gameLawnDll> <modsDir> [--in-place]");
                return 2;
            }

            List<ModEntry> mods = ReadMods(modsDir);
            if (mods.Count == 0)
            {
                Console.WriteLine("[ModPrepatch] MOD 目录为空，无需预补丁: " + modsDir);
                return 0;
            }

            // 宿主先加载游戏程序集：补丁类 TargetMethod() 里的 Type.GetType("..., LAWN") 需要它
            // 游戏程序集的依赖（MonoGame.Framework 等）不在构建输出目录（Android 打包进 blob），
            // 由 --deps 传入 NuGet 包 lib 目录等回落根
            string gameDir = Path.GetDirectoryName(Path.GetFullPath(gameDll));
            // Cecil 懒读 + Assembly.LoadFrom 都会持有源文件句柄：--in-place 覆写前先复制到临时文件，
            // 反射加载与 Cecil 读取都走临时副本，写回时才碰原路径
            // 固定临时名（同名游戏 dll 复用同一路径，下次运行覆写）：Assembly.LoadFrom 会持有
            // 该句柄至进程结束，删除不可靠，索性不删
            string readPath = gameDll;
            if (inPlace)
            {
                readPath = Path.Combine(Path.GetTempPath(), "ModPrepatch_" + Path.GetFileName(gameDll) + ".tmp.dll");
                File.Copy(gameDll, readPath, true);
            }
            List<string> roots = new List<string>();
            roots.Add(gameDir);
            roots.AddRange(depsDirs);
            AppDomain.CurrentDomain.AssemblyResolve += delegate(object sender, ResolveEventArgs e)
            {
                string simpleName = new AssemblyName(e.Name).Name;
                foreach (string root in roots)
                {
                    string candidate = Path.Combine(root, simpleName + ".dll");
                    if (File.Exists(candidate))
                    {
                        return Assembly.LoadFrom(candidate);
                    }
                }
                return null;
            };
            Assembly gameAsm = Assembly.LoadFrom(readPath);

            // Cecil 保存阶段也需要解析游戏/MOD 程序集的引用（常量类型、签名等）
            DefaultAssemblyResolver resolver = new DefaultAssemblyResolver();
            foreach (string root in roots)
            {
                resolver.AddSearchDirectory(root);
            }
            ReaderParameters readParams = new ReaderParameters { AssemblyResolver = resolver };
            ModuleDefinition module = ModuleDefinition.ReadModule(readPath, readParams);
            // 幂等保护：已带预补丁标记的程序集拒绝二次注入（增量构建可能保留旧补丁产物）
            if (HasPrepatchMarker(module))
            {
                Console.WriteLine("[ModPrepatch] " + gameDll + " 已含预补丁标记，跳过（如需重打请先清理构建输出）");
                module.Dispose();
                return 0;
            }
            int applied = 0;
            int failed = 0;
            foreach (ModEntry mod in mods)
            {
                try
                {
                    applied += PatchMod(module, gameAsm, mod, Console.Out, readParams);
                }
                catch (Exception ex)
                {
                    failed++;
                    Console.WriteLine("[ModPrepatch][错误] MOD " + mod.Id + " 预补丁失败: " + ex.Message);
                    Console.WriteLine(ex);
                }
            }

            string outPath = inPlace ? gameDll : gameDll + ".patched";
            // 事务性产物：任一 MOD 预补丁失败都不写出半应用程序集、不打幂等标记，避免后续构建把损坏产物当已完成。
            if (applied > 0 && failed == 0)
            {
                AddPrepatchMarker(module);
                // 构建产物刚落盘时 Defender/索引服务可能瞬时持有句柄：重试写
                IOException last = null;
                for (int attempt = 0; attempt < 6; attempt++)
                {
                    try
                    {
                        module.Write(outPath);
                        last = null;
                        break;
                    }
                    catch (IOException ex)
                    {
                        last = ex;
                        Thread.Sleep(2000);
                    }
                }
                if (last != null)
                {
                    throw last;
                }
            }
            if (!(applied > 0 && failed == 0) && !inPlace && File.Exists(outPath))
            {
                try { File.Delete(outPath); Console.WriteLine("[ModPrepatch] 已删除上次遗留的输出产物，避免失败结果被误用: " + outPath); } catch { }
            }
            module.Dispose();
            bool wroteOutput = applied > 0 && failed == 0;
            Console.WriteLine("[ModPrepatch] 完成：应用补丁 " + applied + " 个，失败 MOD " + failed + " 个；输出 " + (wroteOutput ? outPath : "(有失败或无可应用补丁，未写出)"));
            return failed == 0 ? 0 : 1;
        }

        private const string MarkerTypeName = "Lawn.Modding.PrepatchMarkerAttribute";
        private const string MarkerMetadataKey = "PvZPrepatchMarker";

        private static bool HasPrepatchMarker(ModuleDefinition module)
        {
            // 幂等检测：兼容旧版自定义标记属性，以及新版标准 AssemblyMetadata 标记。
            foreach (CustomAttribute ca in module.Assembly.CustomAttributes)
            {
                if (ca.AttributeType.FullName == MarkerTypeName)
                {
                    return true;
                }
                if (ca.AttributeType.FullName == "System.Reflection.AssemblyMetadataAttribute"
                    && ca.ConstructorArguments.Count == 2
                    && (ca.ConstructorArguments[0].Value as string) == MarkerMetadataKey)
                {
                    return true;
                }
            }
            return false;
        }

        private static void AddPrepatchMarker(ModuleDefinition module)
        {
            // 使用 BCL 标准的 AssemblyMetadataAttribute 做幂等标记，而不是自定义属性：
            // 自定义属性类型可能被 Android 链接器裁剪掉构造函数，Mono 在
            // mono_assembly_load_friends 枚举程序集自定义属性时会因找不到 .ctor 直接 abort。
            MethodReference ctor = module.ImportReference(
                typeof(System.Reflection.AssemblyMetadataAttribute).GetConstructor(new System.Type[] { typeof(string), typeof(string) }));
            CustomAttribute attr = new CustomAttribute(ctor);
            attr.ConstructorArguments.Add(new CustomAttributeArgument(module.TypeSystem.String, MarkerMetadataKey));
            attr.ConstructorArguments.Add(new CustomAttributeArgument(module.TypeSystem.String, "1"));
            module.Assembly.CustomAttributes.Add(attr);
        }

        // ------------------------------------------------------------------
        // MOD 清单
        // ------------------------------------------------------------------
        private sealed class ModEntry
        {
            public string Id;
            public string DllPath;
            public List<string> PatchClasses;
        }

        private static List<ModEntry> ReadMods(string modsDir)
        {
            List<ModEntry> result = new List<ModEntry>();
            foreach (string dir in Directory.GetDirectories(modsDir))
            {
                string manifest = Path.Combine(dir, "mod.json");
                if (!File.Exists(manifest))
                {
                    continue;
                }
                JObject json = JObject.Parse(File.ReadAllText(manifest));
                bool enabled = json["enabled"] == null || (bool)json["enabled"];
                if (!enabled)
                {
                    continue;
                }
                string id = (string)json["id"] ?? Path.GetFileName(dir);
                string assemblyName = (string)json["assembly"];
                string dllPath = null;
                if (assemblyName != null)
                {
                    dllPath = Path.Combine(dir, assemblyName);
                }
                if (dllPath == null || !File.Exists(dllPath))
                {
                    dllPath = Directory.GetFiles(dir, "*.dll")
                        .FirstOrDefault(f => !Path.GetFileName(f).Equals("Lib.Harmony.dll", StringComparison.OrdinalIgnoreCase));
                }
                if (dllPath == null || !File.Exists(dllPath))
                {
                    Console.WriteLine("[ModPrepatch][警告] MOD " + id + " 无入口 dll，跳过");
                    continue;
                }
                ModEntry entry = new ModEntry();
                entry.Id = id;
                entry.DllPath = dllPath;
                JToken pc = json["patchClasses"];
                entry.PatchClasses = pc == null ? null : pc.Select(t => (string)t).ToList();
                result.Add(entry);
            }
            result.Sort((a, b) => string.CompareOrdinal(a.Id, b.Id));
            return result;
        }

        // ------------------------------------------------------------------
        // 单个 MOD 预补丁
        // ------------------------------------------------------------------
        private static int PatchMod(ModuleDefinition module, Assembly gameAsm, ModEntry mod, TextWriter log, ReaderParameters readParams)
        {
            Assembly modAsm = Assembly.LoadFrom(mod.DllPath);
            ModuleDefinition modModule = ModuleDefinition.ReadModule(mod.DllPath, readParams);
            int applied = 0;
            int patchTypeCount = 0;
            bool dumped = Environment.GetEnvironmentVariable("MODPREPATCH_DUMP") == "1";
            if (dumped)
            {
                foreach (TypeDefinition td in modModule.GetTypes())
                {
                    foreach (CustomAttribute ca in td.CustomAttributes)
                    {
                        log.WriteLine("[dump] " + td.FullName + " -> " + ca.AttributeType.FullName + " / " + ca.AttributeType.Name);
                    }
                }
            }

            foreach (TypeDefinition patchType in modModule.GetTypes())
            {
                if (!HasAttribute(patchType, "HarmonyPatchAttribute"))
                {
                    continue;
                }
                patchTypeCount++;
                if (mod.PatchClasses != null && mod.PatchClasses.Count > 0
                    && !mod.PatchClasses.Contains(patchType.FullName))
                {
                    log.WriteLine("[ModPrepatch]   跳过白名单外补丁类: " + patchType.FullName);
                    continue;
                }

                Type modType = modAsm.GetType(patchType.FullName, false);
                if (modType == null)
                {
                    // Cecil 嵌套类型 FullName 使用 '/', 反射 Assembly.GetType 使用 '+'。
                    modType = modAsm.GetType(patchType.FullName.Replace('/', '+'), false);
                }
                if (modType == null)
                {
                    throw new TypeLoadException("补丁类在反射上下文不可见: " + patchType.FullName);
                }

                MethodInfo target = ResolveTarget(modType);
                MethodDefinition targetMd = FindTargetInModule(module, target);

                foreach (MethodDefinition patchMethod in patchType.Methods)
                {
                    string kind = PatchKindOf(patchMethod);
                    if (kind == null)
                    {
                        continue;
                    }
                    if (kind == "finalizer" || kind == "transpiler")
                    {
                        throw new NotSupportedException("预补丁器不支持 " + kind + " 语义（" + patchType.FullName + "::" + patchMethod.Name + "）");
                    }
                    if (!patchMethod.IsStatic)
                    {
                        throw new NotSupportedException("预补丁器不支持实例补丁方法: " + patchType.FullName + "::" + patchMethod.Name);
                    }
                    MethodInfo patchMi = null;
                    try
                    {
                        patchMi = modType.GetMethod(patchMethod.Name, BindingFlags.Public | BindingFlags.NonPublic | BindingFlags.Static | BindingFlags.Instance | BindingFlags.FlattenHierarchy, null, patchMethod.Parameters.Select(p => CecilToType(p.ParameterType)).ToArray(), null);
                    }
                    catch
                    {
                        // 复杂嵌套/泛型参数类型转换失败时按名称+参数数回退匹配，避免误拒合法补丁。
                        patchMi = modType.GetMethods(BindingFlags.Public | BindingFlags.NonPublic | BindingFlags.Static | BindingFlags.Instance | BindingFlags.FlattenHierarchy)
                            .FirstOrDefault(m => m.Name == patchMethod.Name && m.GetParameters().Length == patchMethod.Parameters.Count);
                    }
                    if (patchMi == null)
                    {
                        throw new MissingMethodException("补丁方法反射不可见: " + patchType.FullName + "::" + patchMethod.Name);
                    }

                    if (!InjectPatch(module, targetMd, target, kind, patchMethod, patchMi, mod.Id, log))
                    {
                        log.WriteLine("[ModPrepatch]   跳过不支持的预补丁目标: " + patchType.FullName + "::" + patchMethod.Name + " -> " + Describe(targetMd));
                        continue;
                    }
                    applied++;
                    log.WriteLine("[ModPrepatch]   [补丁] " + mod.Id + " | " + patchType.FullName + "::" + patchMethod.Name + " [" + kind + "] -> " + Describe(targetMd));
                }
            }

            modModule.Dispose();
            log.WriteLine("[ModPrepatch] MOD " + mod.Id + ": 补丁类 " + patchTypeCount + " 个");
            if (applied > 0)
            {
                log.WriteLine("[ModPrepatch] MOD " + mod.Id + " 预补丁应用 " + applied + " 个");
            }
            return applied;
        }

        /// <summary>元数据中属性名可能带或不带 Attribute 后缀（C# 编译期省略），两者都匹配。</summary>
        private static bool HasAttribute(TypeDefinition type, string attributeSimpleName)
        {
            string bare = attributeSimpleName.EndsWith("Attribute", StringComparison.Ordinal)
                ? attributeSimpleName.Substring(0, attributeSimpleName.Length - "Attribute".Length)
                : attributeSimpleName;
            return type.CustomAttributes.Any(ca =>
                ca.AttributeType.Name == bare
                || ca.AttributeType.Name == attributeSimpleName
                || (ca.AttributeType.FullName != null
                    && (ca.AttributeType.FullName.EndsWith("." + bare, StringComparison.Ordinal)
                        || ca.AttributeType.FullName.EndsWith("." + attributeSimpleName, StringComparison.Ordinal))));
        }

        private static string PatchKindOf(MethodDefinition method)
        {
            foreach (CustomAttribute ca in method.CustomAttributes)
            {
                string n = ca.AttributeType.Name;
                if (n == "HarmonyPrefix" || n == "HarmonyPrefixAttribute") return "prefix";
                if (n == "HarmonyPostfix" || n == "HarmonyPostfixAttribute") return "postfix";
                if (n == "HarmonyFinalizer" || n == "HarmonyFinalizerAttribute") return "finalizer";
                if (n == "HarmonyTranspiler" || n == "HarmonyTranspilerAttribute") return "transpiler";
            }
            return null;
        }

        private static MethodInfo ResolveTarget(Type patchType)
        {
            MethodInfo tm = patchType.GetMethod("TargetMethod", BindingFlags.Static | BindingFlags.Public | BindingFlags.NonPublic);
            if (tm == null)
            {
                throw new InvalidOperationException("补丁类缺少 static MethodBase TargetMethod()（预补丁器仅支持该约定）: " + patchType.FullName);
            }
            object result = tm.Invoke(null, Array.Empty<object>());
            MethodInfo mi = result as MethodInfo;
            if (mi == null)
            {
                throw new InvalidOperationException("TargetMethod 必须返回 MethodInfo: " + patchType.FullName);
            }
            return mi;
        }

        private static MethodDefinition FindTargetInModule(ModuleDefinition module, MethodInfo target)
        {
            if (target == null) throw new ArgumentNullException("target");
            // 首选元数据令牌身份：嵌套/闭合泛型类型的反射字符串格式与 Cecil 不一致，但同一模块内令牌一致。
            try
            {
                if (target.Module != null && module.Mvid == target.Module.ModuleVersionId)
                {
                    IMetadataTokenProvider token = module.LookupToken(target.MetadataToken);
                    MethodDefinition byToken = token as MethodDefinition;
                    if (byToken != null && byToken.Name == target.Name) return byToken;
                }
            }
            catch
            {
                // 非同一模块或令牌不可解析时回退名称匹配。
            }
            // 回退：把反射类型规范化为 Cecil FullName（嵌套 '/'、闭合泛型 <arg,...>、泛型参数 !n / !!n）。
            MethodInfo defTarget = target.IsGenericMethod ? target.GetGenericMethodDefinition() : target;
            Type declType = defTarget.DeclaringType;
            if (declType != null && declType.IsGenericType && !declType.IsGenericTypeDefinition) declType = declType.GetGenericTypeDefinition();
            string typeFullName = declType != null ? ReflectionTypeToCecilName(declType) : string.Empty;
            TypeDefinition td = module.GetTypes().FirstOrDefault(t => t.FullName == typeFullName);
            if (td == null)
            {
                throw new MissingMemberException("游戏程序集中未找到目标类型: " + typeFullName);
            }
            string[] paramNames = defTarget.GetParameters().Select(p => ReflectionTypeToCecilName(p.ParameterType)).ToArray();
            MethodDefinition md = td.Methods.FirstOrDefault(m =>
                m.Name == defTarget.Name
                && m.Parameters.Count == paramNames.Length
                && m.Parameters.Select(p => p.ParameterType.FullName).SequenceEqual(paramNames));
            if (md == null)
            {
                throw new MissingMemberException("游戏程序集中未找到目标方法: " + Describe(target));
            }
            return md;
        }

        /// <summary>把反射 Type 规范化为与 Mono.Cecil TypeReference.FullName 一致的名称。</summary>
        private static string ReflectionTypeToCecilName(Type type)
        {
            if (type == null) return string.Empty;
            if (type.IsByRef) return ReflectionTypeToCecilName(type.GetElementType()) + "&";
            if (type.IsPointer) return ReflectionTypeToCecilName(type.GetElementType()) + "*";
            if (type.IsArray)
            {
                int rank = type.GetArrayRank();
                return ReflectionTypeToCecilName(type.GetElementType()) + "[" + new string(',', Math.Max(0, rank - 1)) + "]";
            }
            if (type.IsGenericParameter)
            {
                return (type.DeclaringMethod != null ? "!!" : "!") + type.GenericParameterPosition;
            }
            if (type.IsGenericType)
            {
                Type def = type.IsGenericTypeDefinition ? type : type.GetGenericTypeDefinition();
                string defName = (def.FullName ?? def.Name).Replace('+', '/');
                Type[] args = type.GetGenericArguments();
                if (args.Length == 0) return defName;
                return defName + "<" + string.Join(",", args.Select(ReflectionTypeToCecilName).ToArray()) + ">";
            }
            return (type.FullName ?? type.Name).Replace('+', '/');
        }

        private static Type CecilToType(TypeReference reference)
        {
            ByReferenceType byRef = reference as ByReferenceType;
            if (byRef != null)
            {
                return CecilToType(byRef.ElementType).MakeByRefType();
            }
            ArrayType arrayType = reference as ArrayType;
            if (arrayType != null)
            {
                Type elem = CecilToType(arrayType.ElementType);
                if (arrayType.Rank <= 1) return elem.MakeArrayType();
                return elem.MakeArrayType(arrayType.Rank);
            }
            GenericInstanceType git = reference as GenericInstanceType;
            if (git != null)
            {
                Type def = CecilToType(git.ElementType);
                return def.MakeGenericType(git.GenericArguments.Select(CecilToType).ToArray());
            }
            switch (reference.FullName)
            {
                case "System.Boolean": return typeof(bool);
                case "System.Byte": return typeof(byte);
                case "System.SByte": return typeof(sbyte);
                case "System.Int16": return typeof(short);
                case "System.UInt16": return typeof(ushort);
                case "System.Int32": return typeof(int);
                case "System.UInt32": return typeof(uint);
                case "System.Int64": return typeof(long);
                case "System.UInt64": return typeof(ulong);
                case "System.Single": return typeof(float);
                case "System.Double": return typeof(double);
                case "System.String": return typeof(string);
                case "System.Object": return typeof(object);
                case "System.Char": return typeof(char);
                case "System.Void": return typeof(void);
            }
            string an = reference.Scope is AssemblyNameReference anr ? anr.Name : "LAWN";
            Assembly target = AppDomain.CurrentDomain.GetAssemblies().FirstOrDefault(a => a.GetName().Name == an);
            if (target == null)
            {
                target = Assembly.Load(an);
            }
            string reflectedName = reference.FullName.Replace('/', '+');
            return target.GetType(reflectedName, false) ?? Type.GetType(reflectedName, false) ?? throw new TypeLoadException("类型不可解析: " + reference.FullName);
        }

        // ------------------------------------------------------------------
        // IL 注入
        // ------------------------------------------------------------------
        // 注入的 IL 一律经 Lawn.Modding.PrepatchBridge 反射调用补丁方法：
        // 若直接 call 补丁方法，JIT 编译期就会按名解析 MOD 程序集（早于 MOD 登记），
        // 而 .NET for Android 无 Reflection.Emit、MOD dll 也不在 bundle 内，必然失败。
        private static bool IsByRefLikeOrTypedReference(TypeReference t, HashSet<string> visited)
        {
            if (t == null) return false;
            if (t is ByReferenceType || t is PointerType || t is FunctionPointerType || t is PinnedType || t is SentinelType) return true;
            if (t.MetadataType == MetadataType.TypedByReference || t.MetadataType == MetadataType.Void) return true;
            if (t is RequiredModifierType) return IsByRefLikeOrTypedReference(((RequiredModifierType)t).ElementType, visited);
            if (t is OptionalModifierType) return IsByRefLikeOrTypedReference(((OptionalModifierType)t).ElementType, visited);
            if (t is ArrayType) return IsByRefLikeOrTypedReference(((ArrayType)t).ElementType, visited);
            if (t is GenericInstanceType)
            {
                GenericInstanceType git = (GenericInstanceType)t;
                if (IsByRefLikeOrTypedReference(git.ElementType, visited)) return true;
                foreach (TypeReference arg in git.GenericArguments) if (IsByRefLikeOrTypedReference(arg, visited)) return true;
                return false;
            }
            if (t is GenericParameter)
            {
                GenericParameter gp = (GenericParameter)t;
                if (gp.HasCustomAttributes)
                {
                    foreach (CustomAttribute ca in gp.CustomAttributes)
                    {
                        string attrName = ca.AttributeType.FullName;
                        if (attrName == "System.Runtime.CompilerServices.IsByRefLikeAttribute" || attrName == "System.Runtime.CompilerServices.AllowsRefStructAttribute") return true;
                    }
                }
                if (gp.Constraints != null)
                {
                    foreach (GenericParameterConstraint c in gp.Constraints)
                    {
                        if (c == null || !c.HasCustomAttributes) continue;
                        foreach (CustomAttribute ca in c.CustomAttributes)
                        {
                            string attrName = ca.AttributeType.FullName;
                            if (attrName == "System.Runtime.CompilerServices.IsByRefLikeAttribute" || attrName == "System.Runtime.CompilerServices.AllowsRefStructAttribute") return true;
                        }
                    }
                }
                return false;
            }
            string name = t.FullName;
            if (name == "System.TypedReference" || name == "System.ArgIterator" || name == "System.RuntimeArgumentHandle"
                || name == "System.RuntimeFieldHandle" || name == "System.RuntimeMethodHandle" || name == "System.RuntimeTypeHandle") return true;
            try
            {
                TypeDefinition resolved = t.Resolve();
                if (resolved != null)
                {
                    if (!visited.Add(resolved.FullName)) return false;
                    if (resolved.FullName == "System.TypedReference" || resolved.FullName == "System.ArgIterator") return true;
                    if (resolved.HasCustomAttributes)
                    {
                        foreach (CustomAttribute ca in resolved.CustomAttributes)
                        {
                            if (ca.AttributeType.FullName == "System.Runtime.CompilerServices.IsByRefLikeAttribute") return true;
                        }
                    }
                }
            }
            catch { }
            return false;
        }

        private static bool IsUnsafeSignatureType(TypeReference t)
        {
            return IsByRefLikeOrTypedReference(t, new HashSet<string>(StringComparer.Ordinal));
        }

        private static bool NeedsBox(TypeReference t)
        {
            if (t == null) return false;
            if (t is GenericParameter) return true;
            if (t is RequiredModifierType) return NeedsBox(((RequiredModifierType)t).ElementType);
            if (t is OptionalModifierType) return NeedsBox(((OptionalModifierType)t).ElementType);
            return t.IsValueType;
        }

        private static bool InjectPatch(ModuleDefinition module, MethodDefinition targetMd, MethodInfo target,
            string kind, MethodDefinition patchMethod, MethodInfo patchMi, string modId, TextWriter log)
        {
            if (targetMd.Body == null)
            {
                throw new InvalidOperationException("目标方法无方法体: " + Describe(targetMd));
            }
            // 含 try/catch/finally/filter 的方法：prefix 只插在方法入口（指令表索引 0，
            // 即所有异常处理区之前），Cecil 的 EH 边界是 Instruction 引用而非索引，
            // 原 TryStart 保持不变，因此可安全注入；postfix 需逐 ret 插入，可能落在保护区内，
            // 仍保守跳过以避免破坏 leave/try 边界。
            if (targetMd.Body.HasExceptionHandlers && kind != "prefix")
            {
                return false;
            }
            // 非泛型 ref struct / TypedReference / byref / 指针等无法装箱进桥 object[]，保守跳过而不是生成不可验证 IL。
            if (targetMd.ReturnType.FullName != "System.Void" && IsUnsafeSignatureType(targetMd.ReturnType)) return false;
            foreach (ParameterDefinition tp in targetMd.Parameters)
            {
                if (IsUnsafeSignatureType(tp.ParameterType)) return false;
            }
            // 值类型实例方法的 this 是托管指针，无法直接装箱进桥 object[]。
            if (!targetMd.IsStatic && targetMd.DeclaringType != null && targetMd.DeclaringType.IsValueType) return false;

            TypeDefinition bridgeType = module.GetType("Lawn.Modding.PrepatchBridge");
            if (bridgeType == null)
            {
                throw new InvalidOperationException("游戏程序集缺少 Lawn.Modding.PrepatchBridge（Android 构建才含此类）");
            }

            ParameterDefinition[] targetParams = targetMd.Parameters.ToArray();
            bool isInstance = !targetMd.IsStatic;
            string modAsmName = patchMethod.DeclaringType.Module.Assembly.Name.Name;

            if (kind == "prefix")
            {
                InjectPrefix(module, bridgeType, targetMd, patchMethod, modAsmName, targetParams, isInstance);
            }
            else
            {
                InjectPostfix(module, bridgeType, targetMd, patchMethod, modAsmName, targetParams, isInstance);
            }
            return true;
        }

        /// <summary>栈布局：ldstr asm, ldstr type, ldstr method, newarr object[已填参]；末尾为桥接调用指令。</summary>
        private static void EmitBridgeCall(ModuleDefinition module, TypeDefinition bridgeType, string kind,
            string modAsmName, MethodDefinition patchMethod, ILProcessor processor, List<Instruction> into,
            ParameterDefinition[] targetParams, bool isInstance, MethodDefinition targetMd,
            Func<ParameterDefinition, Instruction> resultLocalLoader)
        {
            MethodDefinition bridgeMi = kind == "prefix"
                ? bridgeType.Methods.FirstOrDefault(m => m.Name == "RunPrefix")
                : bridgeType.Methods.FirstOrDefault(m => m.Name == "RunPostfix");
            if (bridgeMi == null)
            {
                throw new InvalidOperationException("PrepatchBridge 缺少 " + kind + " 入口方法");
            }

            into.Add(processor.Create(OpCodes.Ldstr, modAsmName));
            into.Add(processor.Create(OpCodes.Ldstr, patchMethod.DeclaringType.FullName));
            into.Add(processor.Create(OpCodes.Ldstr, patchMethod.Name));
            into.Add(processor.Create(OpCodes.Ldc_I4, patchMethod.Parameters.Count));
            into.Add(processor.Create(OpCodes.Newarr, module.TypeSystem.Object));
            for (int i = 0; i < patchMethod.Parameters.Count; i++)
            {
                ParameterDefinition p = patchMethod.Parameters[i];
                into.Add(processor.Create(OpCodes.Dup));
                into.Add(processor.Create(OpCodes.Ldc_I4, i));
                if (p.Name == "__result" && resultLocalLoader != null)
                {
                    into.Add(resultLocalLoader(p));
                    TypeReference boxType = targetMd.ReturnType;
                    if (NeedsBox(boxType))
                    {
                        into.Add(processor.Create(OpCodes.Box, boxType));
                    }
                }
                else
                {
                    LoadPatchArgument(processor, into, p, targetParams, isInstance, targetMd, module);
                    TypeReference sourceType = GetPatchArgumentSourceType(p, targetParams, isInstance, targetMd);
                    if (sourceType != null && NeedsBox(sourceType))
                    {
                        into.Add(processor.Create(OpCodes.Box, sourceType));
                    }
                }
                into.Add(processor.Create(OpCodes.Stelem_Ref));
            }
            into.Add(processor.Create(OpCodes.Call, bridgeMi));
        }

        private static TypeReference GetPatchArgumentSourceType(ParameterDefinition p,
            ParameterDefinition[] targetParams, bool isInstance, MethodDefinition targetMd)
        {
            if (p.Name == "__instance")
            {
                return targetMd.DeclaringType;
            }
            int index = Array.FindIndex(targetParams, tp => tp.Name == p.Name);
            if (index < 0)
            {
                return null;
            }
            // targetParams 只含显式参数（无 this）：数组下标不随实例偏移
            return targetParams[index].ParameterType;
        }

        private static void InjectPrefix(ModuleDefinition module, TypeDefinition bridgeType, MethodDefinition targetMd,
            MethodDefinition patchMethod, string modAsmName, ParameterDefinition[] targetParams, bool isInstance)
        {
            ILProcessor processor = targetMd.Body.GetILProcessor();
            List<Instruction> prologue = new List<Instruction>();

            EmitBridgeCall(module, bridgeType, "prefix", modAsmName, patchMethod, processor, prologue,
                targetParams, isInstance, targetMd, null);

            // 桥接恒返回 bool：false = 跳过原方法（补丁显式 return false 的 Harmony 语义）
            VariableDefinition skip = new VariableDefinition(module.TypeSystem.Boolean);
            targetMd.Body.Variables.Add(skip);
            Instruction first = targetMd.Body.Instructions.FirstOrDefault();
            if (first == null)
            {
                throw new InvalidOperationException("目标方法体为空: " + Describe(targetMd));
            }
            Instruction store = processor.Create(OpCodes.Stloc, skip);
            Instruction load = processor.Create(OpCodes.Ldloc, skip);
            Instruction branch = processor.Create(OpCodes.Brtrue, first);
            List<Instruction> defaultRet = CreateDefaultReturn(processor, targetMd);
            Instruction ret = processor.Create(OpCodes.Ret);
            prologue.Add(store);
            prologue.Add(load);
            prologue.Add(branch);
            if (targetMd.ReturnType.FullName == "System.Void")
            {
                prologue.Add(defaultRet[0]);
            }
            else
            {
                prologue.AddRange(defaultRet);
                prologue.Add(ret);
            }
            for (int i = prologue.Count - 1; i >= 0; i--)
            {
                targetMd.Body.Instructions.Insert(0, prologue[i]);
            }
            ValidateExceptionHandlers(targetMd, prologue.Count);
            FixShortBranchOffsets(targetMd);
        }

        /// <summary>校验入口 prologue 没有侵入任何异常处理区，且所有 EH 边界仍有效且顺序正确。</summary>
        private static void ValidateExceptionHandlers(MethodDefinition targetMd, int prologueLength)
        {
            Mono.Cecil.Cil.MethodBody body = targetMd.Body;
            if (!body.HasExceptionHandlers) return;
            Dictionary<Instruction, int> order = new Dictionary<Instruction, int>();
            for (int i = 0; i < body.Instructions.Count; i++) order[body.Instructions[i]] = i;
            foreach (ExceptionHandler eh in body.ExceptionHandlers)
            {
                if (eh.TryStart == null || !order.ContainsKey(eh.TryStart))
                {
                    throw new InvalidOperationException("异常处理区 TryStart 无效: " + Describe(targetMd));
                }
                int tryStart = order[eh.TryStart];
                int tryEnd = eh.TryEnd != null && order.ContainsKey(eh.TryEnd) ? order[eh.TryEnd] : body.Instructions.Count;
                int handlerStart = eh.HandlerStart != null && order.ContainsKey(eh.HandlerStart) ? order[eh.HandlerStart] : body.Instructions.Count;
                int handlerEnd = eh.HandlerEnd != null && order.ContainsKey(eh.HandlerEnd) ? order[eh.HandlerEnd] : body.Instructions.Count;
                int filterStart = eh.FilterStart != null && order.ContainsKey(eh.FilterStart) ? order[eh.FilterStart] : body.Instructions.Count;
                if (tryStart < prologueLength || handlerStart < prologueLength || filterStart < prologueLength)
                {
                    throw new InvalidOperationException("入口 prologue 侵入异常处理区: " + Describe(targetMd));
                }
                if (tryStart >= tryEnd || handlerStart >= handlerEnd || (eh.FilterStart != null && filterStart >= tryStart))
                {
                    throw new InvalidOperationException("异常处理区边界顺序非法: " + Describe(targetMd));
                }
            }
        }

        private static void InjectPostfix(ModuleDefinition module, TypeDefinition bridgeType, MethodDefinition targetMd,
            MethodDefinition patchMethod, string modAsmName, ParameterDefinition[] targetParams, bool isInstance)
        {
            ILProcessor processor = targetMd.Body.GetILProcessor();
            VariableDefinition resultLocal = null;
            foreach (ParameterDefinition p in patchMethod.Parameters)
            {
                if (p.Name != "__result")
                {
                    continue;
                }
                if (p.ParameterType is ByReferenceType)
                {
                    throw new NotSupportedException("预补丁器不支持 __result 引用回写语义: " + Describe(targetMd));
                }
                if (targetMd.ReturnType.FullName == "System.Void")
                {
                    throw new InvalidOperationException("postfix 请求 __result 但目标方法无返回值: " + Describe(targetMd));
                }
                resultLocal = new VariableDefinition(targetMd.ReturnType);
                targetMd.Body.Variables.Add(resultLocal);
                break;
            }

            List<Instruction> rets = targetMd.Body.Instructions.Where(i => i.OpCode == OpCodes.Ret).ToList();
            if (rets.Count == 0)
            {
                throw new InvalidOperationException("目标方法体无 ret: " + Describe(targetMd));
            }

            foreach (Instruction ret in rets)
            {
                List<Instruction> suffix = new List<Instruction>();
                if (resultLocal != null)
                {
                    // ret 处栈顶即返回值：先存入局部，供 __result（只读副本）使用，调用后再压回
                    suffix.Insert(0, processor.Create(OpCodes.Stloc, resultLocal));
                }
                EmitBridgeCall(module, bridgeType, "postfix", modAsmName, patchMethod, processor, suffix,
                    targetParams, isInstance, targetMd,
                    p => p.Name == "__result" ? (Instruction)processor.Create(OpCodes.Ldloc, resultLocal) : null);
                if (resultLocal != null)
                {
                    suffix.Add(processor.Create(OpCodes.Ldloc, resultLocal));
                }
                int index = targetMd.Body.Instructions.IndexOf(ret);
                for (int i = suffix.Count - 1; i >= 0; i--)
                {
                    targetMd.Body.Instructions.Insert(index, suffix[i]);
                }
                // 后缀插在 ret 之前：原本跳到该 ret 的分支会越过 suffix 块直达 ret，
                // 必须把这些分支的目标改指向 suffix 首指令，保证 postfix 全路径执行。
                Instruction suffixFirst = targetMd.Body.Instructions[index];
                foreach (Instruction flow in targetMd.Body.Instructions)
                {
                    if (flow.Operand as Instruction == ret)
                    {
                        flow.Operand = suffixFirst;
                    }
                    else
                    {
                        // switch 的跳转表是 Instruction[]：其中指向 ret 的分支同样必须改到 postfix 首指令。
                        Instruction[] table = flow.Operand as Instruction[];
                        if (table != null) for (int ti = 0; ti < table.Length; ti++) if (table[ti] == ret) table[ti] = suffixFirst;
                    }
                }
            }
            FixShortBranchOffsets(targetMd);
        }

        /// <summary>短分支（1 字节偏移，br.s 族）在插入 IL 后相对距离可能超过 127；
        /// Cecil 写出时会静默截断偏移，使跳转落进指令流中间（Android 实机 NRE 的根因）。
        /// 这里把目标方法内所有短分支无条件提升为长分支：加宽后距离必然容纳，且无需偏移推算。
        /// 代价仅为被补丁方法每处短分支多 3 字节。</summary>
        private static void FixShortBranchOffsets(MethodDefinition targetMd)
        {
            foreach (Instruction instruction in targetMd.Body.Instructions)
            {
                int value = instruction.OpCode.Value;
                int longValue;
                if (value >= 0x2B && value <= 0x37)
                {
                    longValue = value + 13; // br.s..blt.un.s -> br..blt.un
                }
                else if (value == 0xDE)
                {
                    longValue = 0xDD; // leave.s -> leave
                }
                else
                {
                    continue;
                }
                if (!(instruction.Operand is Instruction))
                {
                    continue;
                }
                OpCode longOpCode;
                if (LookupOpCodeByValue(longValue, out longOpCode))
                {
                    instruction.OpCode = longOpCode;
                }
            }
        }

        private static readonly Dictionary<int, OpCode> sOpCodeByValue = BuildOpCodeByValue();

        private static Dictionary<int, OpCode> BuildOpCodeByValue()
        {
            Dictionary<int, OpCode> result = new Dictionary<int, OpCode>();
            foreach (System.Reflection.FieldInfo field in typeof(OpCodes).GetFields(System.Reflection.BindingFlags.Public | System.Reflection.BindingFlags.Static))
            {
                object raw = field.GetValue(null);
                if (raw is OpCode opCode && !result.ContainsKey(opCode.Value))
                {
                    result[opCode.Value] = opCode;
                }
            }
            return result;
        }

        private static bool LookupOpCodeByValue(int value, out OpCode opCode)
        {
            return sOpCodeByValue.TryGetValue(value, out opCode);
        }

        private static void LoadPatchArgument(ILProcessor processor, List<Instruction> into, ParameterDefinition p,
            ParameterDefinition[] targetParams, bool isInstance, MethodDefinition targetMd, ModuleDefinition module)
        {
            if (p.Name == "__instance")
            {
                if (!isInstance)
                {
                    throw new InvalidOperationException("目标为静态方法但补丁请求 __instance: " + Describe(targetMd));
                }
                Instruction ld = processor.Create(OpCodes.Ldarg_0);
                into.Add(ld);
                return;
            }
            if (p.Name == "__state" || p.Name == "__original")
            {
                throw new NotSupportedException("预补丁器不支持 " + p.Name + " 语义: " + Describe(targetMd));
            }
            int index = Array.FindIndex(targetParams, tp => tp.Name == p.Name);
            if (index < 0)
            {
                throw new InvalidOperationException("补丁参数无法绑定原方法参数: " + p.Name + " in " + Describe(targetMd));
            }
            int argIndex = isInstance ? index + 1 : index;
            into.Add(processor.Create(OpCodes.Ldarg, argIndex));
        }

        private static List<Instruction> CreateDefaultReturn(ILProcessor processor, MethodDefinition targetMd)
        {
            TypeReference returnType = targetMd.ReturnType;
            if (returnType.FullName == "System.Void")
            {
                return new List<Instruction> { processor.Create(OpCodes.Ret) };
            }
            switch (returnType.FullName)
            {
                case "System.Boolean":
                case "System.Byte":
                case "System.SByte":
                case "System.Int16":
                case "System.Int32":
                case "System.Char":
                case "System.UInt16":
                case "System.UInt32":
                    return new List<Instruction> { processor.Create(OpCodes.Ldc_I4_0) };
                case "System.Int64":
                case "System.UInt64":
                    Instruction i8 = processor.Create(OpCodes.Ldc_I8);
                    i8.Operand = 0L;
                    return new List<Instruction> { i8 };
                case "System.Single":
                    Instruction r4 = processor.Create(OpCodes.Ldc_R4);
                    r4.Operand = 0f;
                    return new List<Instruction> { r4 };
                case "System.Double":
                    Instruction r8 = processor.Create(OpCodes.Ldc_R8);
                    r8.Operand = 0.0;
                    return new List<Instruction> { r8 };
                default:
                    if (returnType.IsValueType || returnType is GenericParameter)
                    {
                        // 局部变量显式 initobj 零初始化（覆盖泛型参数/结构体默认值）
                        VariableDefinition zero = new VariableDefinition(returnType);
                        targetMd.Body.Variables.Add(zero);
                        return new List<Instruction>
                        {
                            processor.Create(OpCodes.Ldloca, zero),
                            processor.Create(OpCodes.Initobj, returnType),
                            processor.Create(OpCodes.Ldloc, zero)
                        };
                    }
                    return new List<Instruction> { processor.Create(OpCodes.Ldnull) };
            }
        }

        private static string Describe(MethodDefinition md)
        {
            return md.DeclaringType.FullName + "::" + md.Name + "(" + string.Join(", ", md.Parameters.Select(p => p.ParameterType.FullName)) + ")";
        }

        private static string Describe(MethodInfo mi)
        {
            return mi.DeclaringType.FullName + "::" + mi.Name + "(" + string.Join(", ", mi.GetParameters().Select(p => p.ParameterType.FullName)) + ")";
        }
    }
}
