using System;
using System.IO;
using System.Reflection;
using HarmonyLib;

namespace PrepatchProbe
{
    /// <summary>
    /// 验证 MOD（探针）：给 Lawn.Modding.ModLoader.LoadMods 打 postfix。
    ///
    /// 目的：证明补丁 IL 在运行时真实执行（而非仅构建期写入）。
    ///   - PC：Harmony 运行时补丁路径；
    ///   - Android：构建期 tools\ModPrepatch（Cecil）预补丁路径。
    /// 两条路径下本 postfix 都应在启动加载 MOD 后触发，输出到 logcat/控制台
    /// 与 Mods\prepatch_probe\probe_log.txt。
    ///
    /// 目标为 public 静态方法（string, TextWriter) → (ModLoadResult)，
    /// postfix 无参数，语义最简单，适合做链路探针。
    /// </summary>
    [HarmonyPatch]
    public static class PrepatchProbePatch
    {
        private static string sLogPath;

        static MethodBase TargetMethod()
        {
            Type loaderType = Type.GetType("Lawn.Modding.ModLoader, LAWN", true);
            MethodInfo method = loaderType.GetMethod("LoadMods", new[] { typeof(string), typeof(TextWriter) });
            if (method == null)
            {
                throw new MissingMemberException("未找到 Lawn.Modding.ModLoader::LoadMods(string, TextWriter)");
            }
            return method;
        }

        [HarmonyPostfix]
        public static void Postfix()
        {
            try
            {
                string line = DateTime.Now.ToString("yyyy-MM-dd HH:mm:ss.fff") + "  PREPATCH-PROBE: LoadMods 已返回，补丁 IL 执行成功";
                Console.WriteLine(line);
                if (sLogPath == null)
                {
                    sLogPath = Path.Combine(AppDomain.CurrentDomain.BaseDirectory, "Mods", "prepatch_probe", "probe_log.txt");
                }
                Directory.CreateDirectory(Path.GetDirectoryName(sLogPath));
                File.AppendAllText(sLogPath, line + "\r\n");
            }
            catch
            {
                // 探针异常绝不允许影响游戏主循环
            }
        }
    }
}