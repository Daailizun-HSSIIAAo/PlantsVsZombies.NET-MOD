using System;
using Sexy;
using System.IO;
using System.IO.Compression;
using System.Runtime.CompilerServices;
using Microsoft.Xna.Framework.Audio;

namespace DotNETPvZ
{
    public static partial class Program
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

                // 模组打包/校验/初始化命令行（不启动游戏窗口）：--mod-pack / --mod-validate / --mod-init
                int? modCliExit;
                try
                {
                    modCliExit = Lawn.Modding.ModPackageCli.TryRun(args, Console.Out);
                }
                catch (Exception modCliErr)
                {
                    try { Console.Error.WriteLine("MOD 命令行执行失败: " + modCliErr); } catch { }
                    WriteErrLog(modCliErr);
                    Environment.ExitCode = 2;
                    return;
                }
                if (modCliExit.HasValue)
                {
                    Environment.ExitCode = modCliExit.Value;
                    return;
                }

                // MOD 系统自检模式：只加载并应用补丁、输出报告，不启动游戏窗口
                if (Array.Exists(args, a => a == "--mod-verify"))
                {
                    Environment.ExitCode = 2;
                    try
                    {
                        RunModVerification(baseDir);
                    }
                    finally
                    {
                        // Audio tests can open OpenAL even though no Game owns the device.
                        try { ShutdownVerificationAudio(null); }
                        catch
                        {
                            Environment.ExitCode = 2;
                            throw;
                        }
                    }
                    return;
                }

                // 联机双进程 TCP 探针（不启动游戏窗口）：--mp-probe host|join --port=... --out=...
                if (Array.Exists(args, a => a == "--mp-probe"))
                {
                    RunMultiplayerProbe(args);
                    return;
                }

                // 联机无头专用主机 / 无头客户端（不启动游戏窗口、不初始化图形/音频）：--mp-headless-host / --mp-headless-client
                if (Array.Exists(args, a => a == "--mp-headless-host" || a == "--mp-headless-client"))
                {
                    RunMultiplayerHeadless(args);
                    return;
                }

                using var game = new Main();
#if !DEBUG
                //MessageBox.Show(AppDomain.CurrentDomain.BaseDirectory, "Info", MessageBoxButtons.OK, MessageBoxIcon.Information);
                string archive = Path.Combine(baseDir, PackFileName);
                ZipFile.ExtractToDirectory(File.Exists(archive) ? archive : PackFileName, baseDir, true);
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

        // MonoGame DesktopGL 3.8.0 exposes no public headless shutdown. Use the same
        // internal hook as Game.Dispose. It is a no-op if no controller was created.
        [UnsafeAccessor(UnsafeAccessorKind.StaticMethod, Name = "PlatformShutdown")]
        private static extern void ShutdownVerificationAudio(SoundEffect declaringType);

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
