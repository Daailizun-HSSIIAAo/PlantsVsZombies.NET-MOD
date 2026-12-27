using System;
using Sexy;
using System.IO;
using System.IO.Compression;
using System.Text;
using System.Windows.Forms;

namespace DotNETPvZ
{
    public static class Program
    {
        [STAThread]
        static void Main(string[] args)
        {
            const string PackFileName = "Assets.zip";
#if !DEBUG
            try
            {
#endif
                string baseDir = AppDomain.CurrentDomain.BaseDirectory;

                // MOD 系统自检模式：只加载并应用补丁、输出报告，不启动游戏窗口
                if (Array.Exists(args, a => a == "--mod-verify"))
                {
                    RunModVerification(baseDir);
                    return;
                }

                var game = new Main();
#if !DEBUG
                //MessageBox.Show(AppDomain.CurrentDomain.BaseDirectory, "Info", MessageBoxButtons.OK, MessageBoxIcon.Information);
                ZipFile.ExtractToDirectory(PackFileName, AppDomain.CurrentDomain.BaseDirectory, true);
#endif
            // 加载 MOD（单个 MOD 失败不会阻塞游戏启动，明细见执行目录 mods_log.txt）
            Lawn.Modding.ModLoader.LoadMods(baseDir, null);
            game.Window.Title = String.Format
            ("植物大战僵尸MOD版 v{0}", Lawn.LawnApp.AppVersionNumber);
            game.Run();
#if !DEBUG
            }
            catch (NullReferenceException err)
            {
                WriteErrLog(err);
                MessageBox.Show(err.ToString(), "错误", MessageBoxButtons.OK, MessageBoxIcon.Error);
            }
            catch (System.IO.FileNotFoundException)
            {
                WriteErrLog(new System.IO.FileNotFoundException("资源包未找到: " + PackFileName + " (工作目录: " + Environment.CurrentDirectory + ")"));
                MessageBox.Show(String.Format("请将 {0} 放置于执行目录下", PackFileName), "未找到资源包", MessageBoxButtons.OK, MessageBoxIcon.Error);
            }
            catch (Microsoft.Xna.Framework.Content.ContentLoadException err)
            {
                WriteErrLog(err);
                MessageBox.Show("错误：未找到内部资源\n" + ((err.InnerException == null) ? err.Message : err.InnerException.Message), "错误", MessageBoxButtons.OK, MessageBoxIcon.Error);
            }
            catch (Exception err)
            {
                WriteErrLog(err);
                MessageBox.Show(err.ToString(), "错误", MessageBoxButtons.OK, MessageBoxIcon.Error);
            }
#endif
        }

        /// <summary>
        /// --mod-verify：加载全部 MOD 并应用 Harmony 补丁，输出报告后退出（不启动游戏窗口）。
        /// 退出码：0 = 全部成功；2 = 有 MOD 加载失败。
        /// </summary>
        static void RunModVerification(string baseDir)
        {
            StringBuilder sb = new StringBuilder();
            sb.AppendLine("=== PvZ.NET MOD 系统 P0 自检 ===");
            sb.AppendLine("时间: " + DateTime.Now.ToString("yyyy-MM-dd HH:mm:ss"));
            sb.AppendLine("游戏目录: " + baseDir);
            // 核心状态 API 的精确伤害/纯色断言必须在加载 MOD 前运行：示例 MOD 会合法地注册
            // 受伤倍率 Hook、给原版植物追加形态着色，不能反过来污染引擎自身的基线自检。
            bool modPlantStatusSelfTest = Lawn.Modding.ModPlantStatusSelfTest.Run(sb);
            bool modArmorSelfTest = Lawn.Modding.ModArmorSelfTest.Run(sb);
            bool modMapSelfTest = Lawn.Modding.ModMapSelfTest.Run(sb);
            bool modSeedPacketStyleSelfTest = Lawn.Modding.ModSeedPacketStyleSelfTest.Run(sb);
            bool modCustomContentSelfTest = Lawn.Modding.ModCustomContentSelfTest.Run(sb);
            bool displaySelfTest = Sexy.DisplaySelfTest.Run(sb);
            Lawn.Modding.ModLoadResult result = Lawn.Modding.ModLoader.LoadMods(baseDir, null);
            sb.AppendLine(string.Format("MOD 加载: 成功 {0} 个, 失败 {1} 个", result.LoadedCount, result.FailedCount));
            int patchCount = 0;
            foreach (string entry in result.AppliedPatches)
            {
                if (entry != null && entry.IndexOf("运行时确认", StringComparison.Ordinal) < 0)
                {
                    patchCount++;
                }
            }
            sb.AppendLine("已应用补丁 (" + patchCount + " 个):");
            foreach (string patch in result.AppliedPatches)
            {
                sb.AppendLine("  [PATCH] " + patch);
            }
            foreach (string error in result.Errors)
            {
                sb.AppendLine("  [ERROR] " + error);
            }
            bool selfTest = RunHarmonySelfTest();
            sb.AppendLine("Harmony 运行时自检: " + (selfTest ? "通过（补丁钩子实际执行）" : "失败！" + (sSelfTestError ?? string.Empty)));
            bool eventIsolation = RunEventIsolationSelfTest(sb);
            bool hooksSelfTest = RunHooksSelfTest(sb);
            bool dynamicHooksSelfTest = RunDynamicHooksSelfTest(sb);
            bool hotReload = RunHotReloadSelfTest(sb);
	            bool modSaveSelfTest = Lawn.Modding.ModSaveSelfTest.Run(sb);
	            bool modRuntimeSaveSelfTest = Lawn.Modding.ModRuntimeSaveSelfTest.Run(sb);
	            bool hostEventSelfTest = Lawn.Modding.ModHostEventSelfTest.Run(sb);
            bool modServiceSelfTest = Lawn.Modding.ModServiceSelfTest.Run(sb);
            bool modPlantFormSelfTest = Lawn.Modding.ModPlantFormSelfTest.Run(sb);
            bool modUiContentSelfTest = Lawn.Modding.ModUiContentSelfTest.Run(sb);
            bool modAwardSelfTest = Lawn.Modding.ModAwardSelfTest.Run(sb);
            bool modNamespaceSelfTest = Lawn.Modding.ModNamespaceSelfTest.Run(sb);
            bool modArtAudioSelfTest = Lawn.Modding.ModArtAudioSelfTest.Run(sb);
            bool modReanimSelfTest = Lawn.Modding.ModReanimSelfTest.Run(sb);
            bool modAnimTrackSelfTest = Lawn.Modding.ModAnimTrackSelfTest.Run(sb);
            bool modReanimXnbSelfTest = Lawn.Modding.ModReanimXnbSelfTest.Run(sb);
            bool modLegacyReanimSelfTest = Lawn.Modding.ModLegacyReanimSelfTest.Run(sb);
            bool modLevelEliteSelfTest = Lawn.Modding.ModLevelEliteSelfTest.Run(sb);
            bool modLevelSpawnSelfTest = Lawn.Modding.ModLevelSpawnSelfTest.Run(sb);
            bool modPoolSpawnSelfTest = Lawn.Modding.ModPoolSpawnSelfTest.Run(sb);
            bool modGridSpawnSelfTest = Lawn.Modding.ModGridSpawnSelfTest.Run(sb);
            bool modAlmanacVisibilitySelfTest = Lawn.Modding.ModAlmanacVisibilitySelfTest.Run(sb);
            bool modEntityAnimationSelfTest = Lawn.Modding.ModEntityAnimationSelfTest.Run(sb);
            bool modProjectileLobSelfTest = Lawn.Modding.ModProjectileLobSelfTest.Run(sb);
            bool modProjectileTrajectorySelfTest = Lawn.Modding.ModProjectileTrajectorySelfTest.Run(sb);
            bool modLevelPointMultiplierSelfTest = Lawn.Modding.ModLevelPointMultiplierSelfTest.Run(sb);
            bool modLevelFlowSelfTest = Lawn.Modding.ModLevelFlowSelfTest.Run(sb);
            bool modFontSelfTest = Lawn.Modding.ModFontSelfTest.Run(sb);
            bool modSoundLoopSelfTest = Lawn.Modding.ModSoundLoopSelfTest.Run(sb);
            bool resourcePackSelfTest = Lawn.ResourcePacks.ResourcePackSelfTest.Run(sb);
	        bool modNativeDialogSelfTest = Lawn.Modding.ModNativeDialogSelfTest.Run(sb);
	        bool modWorldExtensionSelfTest = Lawn.Modding.ModWorldExtensionSelfTest.Run(sb);
	        bool modUISelfTest = Lawn.Modding.ModUISelfTest.Run(sb);
	        sb.AppendLine(result.Success && selfTest && eventIsolation && hooksSelfTest && dynamicHooksSelfTest && hotReload && modSaveSelfTest && modRuntimeSaveSelfTest && hostEventSelfTest && modServiceSelfTest && modPlantFormSelfTest && modUiContentSelfTest && modAwardSelfTest && modNamespaceSelfTest && modPlantStatusSelfTest && modArmorSelfTest && modMapSelfTest && modSeedPacketStyleSelfTest && modCustomContentSelfTest && modArtAudioSelfTest && modReanimSelfTest && modAnimTrackSelfTest && modReanimXnbSelfTest && modLegacyReanimSelfTest && modLevelEliteSelfTest && modLevelSpawnSelfTest && modPoolSpawnSelfTest && modGridSpawnSelfTest && modAlmanacVisibilitySelfTest && modEntityAnimationSelfTest && modProjectileLobSelfTest && modProjectileTrajectorySelfTest && modLevelPointMultiplierSelfTest && modLevelFlowSelfTest && modFontSelfTest && modSoundLoopSelfTest && resourcePackSelfTest && modNativeDialogSelfTest && modWorldExtensionSelfTest && modUISelfTest && displaySelfTest ? "结果: PASS" : "结果: FAIL");
            try
            {
                File.WriteAllText(Path.Combine(baseDir, "mod_verify_report.txt"), sb.ToString());
            }
            catch { }
            try { Console.Out.Write(sb.ToString()); } catch { }
	        Environment.ExitCode = (result.Success && selfTest && eventIsolation && hooksSelfTest && dynamicHooksSelfTest && hotReload && modSaveSelfTest && modRuntimeSaveSelfTest && hostEventSelfTest && modServiceSelfTest && modPlantFormSelfTest && modUiContentSelfTest && modAwardSelfTest && modNamespaceSelfTest && modPlantStatusSelfTest && modArmorSelfTest && modMapSelfTest && modSeedPacketStyleSelfTest && modCustomContentSelfTest && modArtAudioSelfTest && modReanimSelfTest && modAnimTrackSelfTest && modReanimXnbSelfTest && modLegacyReanimSelfTest && modLevelEliteSelfTest && modLevelSpawnSelfTest && modPoolSpawnSelfTest && modGridSpawnSelfTest && modAlmanacVisibilitySelfTest && modEntityAnimationSelfTest && modProjectileLobSelfTest && modProjectileTrajectorySelfTest && modLevelPointMultiplierSelfTest && modLevelFlowSelfTest && modFontSelfTest && modSoundLoopSelfTest && resourcePackSelfTest && modNativeDialogSelfTest && modWorldExtensionSelfTest && modUISelfTest && displaySelfTest) ? 0 : 2;
        }

        /// <summary>自动全量 Hook 运行时桥自检（仅当 LAWN 已由 tools\ModHooksGen 注入时执行）。</summary>
        static bool RunDynamicHooksSelfTest(StringBuilder sb)
        {
            bool injected = false;
            try
            {
                foreach (object attr in typeof(Lawn.Modding.ModDynamicHooks).Assembly.GetCustomAttributes(typeof(System.Reflection.AssemblyMetadataAttribute), false))
                {
                    System.Reflection.AssemblyMetadataAttribute meta = attr as System.Reflection.AssemblyMetadataAttribute;
                    if (meta != null && meta.Key == "PvZHooksGen")
                    {
                        injected = true;
                        break;
                    }
                }
            }
            catch
            {
            }
            if (!injected)
            {
                sb.AppendLine("自动全量 Hook(动态桥) 自检: 跳过（当前 LAWN.dll 未运行 ModHooksGen；Android 管线会自动注入）");
                return true;
            }
            const string key = "Sexy.Common::_wtof(System.String)";
            bool pass = true;
            IDisposable sub = null;
            try
            {
                sub = Lawn.Modding.ModDynamicHooks.AddPrefix(key, delegate(Lawn.Modding.ModDynamicHookArgs a)
                {
                    a.Canceled = true;
                });
                double canceled = CallWtofPatched();
                sub.Dispose();
                sub = null;
                sub = Lawn.Modding.ModDynamicHooks.AddPostfix(key, delegate(Lawn.Modding.ModDynamicHookArgs a)
                {
                    a.Result = 42.5;
                });
                double replaced = CallWtofPatched();
                sub.Dispose();
                sub = null;
                double original = CallWtofPatched();
                sDynamicDetail = canceled + "/" + replaced + "/" + original;
                pass = canceled == 0.0 && replaced == 42.5 && original == 1.0
                    && Lawn.Modding.ModDynamicHooks.GetHandlerCount(key, true) == 0
                    && Lawn.Modding.ModDynamicHooks.GetHandlerCount(key, false) == 0;
            }
            catch (Exception ex)
            {
                pass = false;
                sb.AppendLine("  dynamic hook selftest exception: " + ex.Message);
            }
            finally
            {
                if (sub != null) sub.Dispose();
            }
            sb.AppendLine("自动全量 Hook(动态桥) 自检: " + (pass ? "通过（注入 IL 实际执行：Prefix 取消返回 default、Postfix 改写返回值、Dispose 后恢复）" : "失败！") + (pass ? "" : " [detail canceled/replaced/original=" + sDynamicDetail + ", hasAny=" + Lawn.Modding.ModDynamicHooks.HasAny + "]"));
            return pass;
        }

        static string sDynamicDetail = "";

        /// <summary>通用 Hook 注册表自检：Prefix 改参、异常隔离、Postfix 观察结果、Canceled 取消、Dispose 注销。</summary>
        static bool RunHooksSelfTest(StringBuilder sb)
        {
            int before = Lawn.Modding.ModHooks.IsolatedExceptionCount;
            int postfixSeen = -1;
            bool pass = true;
            IDisposable subModify = null;
            IDisposable subBad = null;
            IDisposable subPostfix = null;
            IDisposable subCancel = null;
            try
            {
                subModify = Lawn.Modding.ModHooks.AddPrefix<Lawn.Modding.ModTakeDamageArgs>(Lawn.Modding.ModHookNames.ZombieTakeDamage, delegate(Lawn.Modding.ModTakeDamageArgs a)
                {
                    a.Damage += 5;
                });
                subBad = Lawn.Modding.ModHooks.AddPrefix<Lawn.Modding.ModTakeDamageArgs>(Lawn.Modding.ModHookNames.ZombieTakeDamage, delegate
                {
                    throw new InvalidOperationException("selftest hook boom");
                });
                subPostfix = Lawn.Modding.ModHooks.AddPostfix<Lawn.Modding.ModTakeDamageArgs>(Lawn.Modding.ModHookNames.ZombieTakeDamage, delegate(Lawn.Modding.ModTakeDamageArgs a)
                {
                    postfixSeen = a.Damage;
                });
                Lawn.Modding.ModTakeDamageArgs args = new Lawn.Modding.ModTakeDamageArgs();
                args.HookName = Lawn.Modding.ModHookNames.ZombieTakeDamage;
                args.Damage = 10;
                Lawn.Modding.ModHooks.RunTakeDamagePrefix(args);
                Lawn.Modding.ModHooks.RunTakeDamagePostfix(args);
                // 其它已加载示例 MOD（HotHooksDemo）可能也注册了该点的 Prefix：只断言至少叠加了 +5、结果一致、异常被隔离。
                pass = args.Damage >= 15 && postfixSeen == args.Damage && !args.Canceled
                    && Lawn.Modding.ModHooks.IsolatedExceptionCount == before + 1;
            }
            catch (Exception ex)
            {
                pass = false;
                sb.AppendLine("  hook selftest exception: " + ex.Message);
            }
            finally
            {
                if (subModify != null) subModify.Dispose();
                if (subBad != null) subBad.Dispose();
                if (subPostfix != null) subPostfix.Dispose();
            }
            try
            {
                subCancel = Lawn.Modding.ModHooks.AddPrefix<Lawn.Modding.ModTakeDamageArgs>(Lawn.Modding.ModHookNames.ZombieTakeDamage, delegate(Lawn.Modding.ModTakeDamageArgs a)
                {
                    a.Canceled = true;
                });
                Lawn.Modding.ModTakeDamageArgs canceledArgs = new Lawn.Modding.ModTakeDamageArgs();
                canceledArgs.Damage = 7;
                Lawn.Modding.ModHooks.RunTakeDamagePrefix(canceledArgs);
                pass = pass && canceledArgs.Canceled;
                subCancel.Dispose();
                subCancel = null;
                // Dispose 后此处理器不应再运行：再派发一次应不再被置 Canceled（除非其它示例 MOD 取消）。
                Lawn.Modding.ModTakeDamageArgs afterDispose = new Lawn.Modding.ModTakeDamageArgs();
                afterDispose.Damage = 7;
                Lawn.Modding.ModHooks.RunTakeDamagePrefix(afterDispose);
                pass = pass && !afterDispose.Canceled;
            }
            catch
            {
                pass = false;
            }
            finally
            {
                if (subCancel != null) subCancel.Dispose();
            }
            sb.AppendLine("通用 Hook(方案A) 自检: " + (pass ? "通过（Prefix 改参/取消、Postfix 观察、异常隔离、Dispose 注销）" : "失败！"));
            return pass;
        }

        /// <summary>事件隔离自检：抛异常的订阅者被隔离，后续订阅者仍收到事件，游戏侧不抛出。</summary>
        static bool RunEventIsolationSelfTest(StringBuilder sb)
        {
            int seen = 0;
            int before = Lawn.Modding.ModEvents.IsolatedExceptionCount;
            EventHandler<Lawn.Modding.ModFrameEventArgs> bad = delegate { throw new InvalidOperationException("selftest subscriber boom"); };
            EventHandler<Lawn.Modding.ModFrameEventArgs> good = delegate { seen++; };
            Lawn.Modding.ModEvents.UpdateFrame += bad;
            Lawn.Modding.ModEvents.UpdateFrame += good;
            try
            {
                Lawn.Modding.ModEvents.RaiseUpdateFrame(12345);
            }
            catch
            {
                seen = -1;
            }
            finally
            {
                Lawn.Modding.ModEvents.UpdateFrame -= bad;
                Lawn.Modding.ModEvents.UpdateFrame -= good;
            }
            bool pass = seen == 1 && Lawn.Modding.ModEvents.IsolatedExceptionCount == before + 1;
            sb.AppendLine("事件异常隔离自检: " + (pass ? "通过（异常订阅者被隔离，后续订阅者正常收到）" : "失败！seen=" + seen));
            return pass;
        }

        /// <summary>热重载自检：对已加载的每个 MOD 执行一次完整的卸载 + 新版本重新加载（含 Harmony 重新打补丁）。</summary>
        static bool RunHotReloadSelfTest(StringBuilder sb)
        {
            try
            {
                // shared 程序集常驻 Default ALC、设计上不可热重载，自检只统计可重载的隔离 ALC MOD。
                int loaded = 0;
                foreach (Lawn.Modding.ModLoader.LoadedModState state in Lawn.Modding.ModLoader.SnapshotLoadedStates())
                    if (state != null && state.Info != null && !state.Info.Shared) loaded++;
                int ok = Lawn.Modding.ModHotReloader.ReloadAllLoadedMods();
                bool pass = loaded > 0 && ok == loaded;
                sb.AppendLine("热重载自检: " + (pass ? "通过" : "失败") + "（成功 " + ok + "/" + loaded + "）" + Lawn.Modding.ModHotReloader.LastMessage);
                return pass;
            }
            catch (Exception ex)
            {
                sb.AppendLine("热重载自检: 失败！" + ex.Message);
                return false;
            }
        }

        /// <summary>
        /// Harmony 运行时自检：对本程序集内无害静态方法注入 prefix，调用后确认钩子实际触发，
        /// 证明"加载 → 补丁 → 执行"链路在当前运行时可用。
        /// </summary>
        static string sSelfTestError;

        static bool RunHarmonySelfTest()
        {
            sSelfTestError = null;
            try
            {
                HarmonyLib.Harmony harmony = new HarmonyLib.Harmony("pvzmod.selftest");
                System.Reflection.MethodInfo target = typeof(Sexy.Common).GetMethod("_wtof", new[] { typeof(string) });
                harmony.CreateClassProcessor(typeof(PvzSelfTestPatch)).Patch();

                bool registered = false;
                var info = HarmonyLib.Harmony.GetPatchInfo(target);
                if (info != null && info.Owners != null)
                {
                    foreach (string owner in info.Owners)
                    {
                        if (owner != null && owner.IndexOf("selftest", StringComparison.OrdinalIgnoreCase) >= 0)
                        {
                            registered = true;
                            break;
                        }
                    }
                }

                PvzSelfTestPatch.Fired = false;
                double valueDirect = CallWtofPatched();
                object valueReflect = target.Invoke(null, new object[] { "1" });
                bool fired = PvzSelfTestPatch.Fired;
                try { harmony.UnpatchAll("pvzmod.selftest"); }
                catch (Exception ex) { sSelfTestError = "UnpatchAll 异常: " + ex.Message; }
                if (!registered)
                {
                    sSelfTestError = "补丁未注册（CreateClassProcessor 未生效）";
                }
                else if (!fired)
                {
                    sSelfTestError = "补丁已注册但 prefix 未触发";
                }
                return fired
                    && Math.Abs(valueDirect - 1.0) < 1e-9
                    && Math.Abs(Convert.ToDouble(valueReflect) - 1.0) < 1e-9;
            }
            catch (Exception ex)
            {
                sSelfTestError = ex.ToString();
                return false;
            }
        }

        /// <summary>
        /// 以 NoInlining 方式调用被测方法：本方法在打补丁之后才被 JIT 编译，
        /// 避免"调用方在补丁前已编译并内联旧方法体"导致钩子被绕过。
        /// </summary>
        [System.Runtime.CompilerServices.MethodImpl(System.Runtime.CompilerServices.MethodImplOptions.NoInlining)]
        static double CallWtofPatched()
        {
            return Sexy.Common._wtof("1");
        }

        static void WriteErrLog(Exception err)
        {
            try
            {
                System.IO.File.WriteAllText(
                    System.IO.Path.Combine(AppDomain.CurrentDomain.BaseDirectory, "pvz_error.log"),
                    DateTime.Now + "\r\n" + err.ToString());
            }
            catch { }
        }
    }

    /// <summary>Harmony 运行时自检补丁类：对 Sexy.Common._wtof(string) 注入 prefix。</summary>
    [HarmonyLib.HarmonyPatch]
    public static class PvzSelfTestPatch
    {
        public static bool Fired;

            static System.Reflection.MethodBase TargetMethod()
            {
                return typeof(Sexy.Common).GetMethod("_wtof", new[] { typeof(string) });
            }

            [HarmonyLib.HarmonyPrefix]
            public static void Prefix()
            {
                Fired = true;
            }
        }
}
