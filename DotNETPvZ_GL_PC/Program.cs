using System;
using Sexy;
using System.IO;
using System.IO.Compression;
using System.Text;
//using System.Windows.Forms;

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
                ("植物大战僵尸.Net v{0}",Lawn.LawnApp.AppVersionNumber) ;
                game.Run();
#if !DEBUG
            }
            catch (NullReferenceException err)
            {
                WriteErrLog(err);
                //MessageBox.Show(err.ToString(), "错误", MessageBoxButtons.OK, MessageBoxIcon.Error);
            }
            catch (System.IO.FileNotFoundException err)
            {
                WriteErrLog(err);
                //MessageBox.Show(String.Format("请将 {0} 放置于执行目录下", PackFileName), "未找到资源包", MessageBoxButtons.OK, MessageBoxIcon.Error);
            }
            catch (Microsoft.Xna.Framework.Content.ContentLoadException err)
            {
                WriteErrLog(err);
                //MessageBox.Show("错误：未找到内部资源\n" + err.InnerException.Message, "错误", MessageBoxButtons.OK, MessageBoxIcon.Error);
            }
            catch (Exception err)
            {
                WriteErrLog(err);
                //MessageBox.Show(err.ToString(), "错误", MessageBoxButtons.OK, MessageBoxIcon.Error);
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
            sb.AppendLine(result.Success && selfTest && displaySelfTest ? "结果: PASS" : "结果: FAIL");
            try
            {
                File.WriteAllText(Path.Combine(baseDir, "mod_verify_report.txt"), sb.ToString());
            }
            catch { }
            try { Console.Out.Write(sb.ToString()); } catch { }
            Environment.ExitCode = (result.Success && selfTest && displaySelfTest) ? 0 : 2;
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
