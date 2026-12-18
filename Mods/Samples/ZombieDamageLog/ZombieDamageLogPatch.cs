using System;
using System.IO;
using System.Reflection;
using HarmonyLib;

namespace ZombieDamageLog
{
    /// <summary>
    /// 示例 MOD 2：僵尸伤害日志。
    ///
    /// 目标：Lawn.Zombie.TakeDamage(int theDamage, uint theDamageFlags)
    /// 形式：HarmonyPrefix —— 在原方法执行前记录每次受击。
    ///
    /// 示范要点：
    ///   - 通过参数名 (theDamage / theDamageFlags) 绑定原方法参数；
    ///   - __instance 用 object 接收 internal 类型的僵尸实例；
    ///   - 反射读取 mZombieType 字段标注僵尸种类。
    /// 日志输出：执行目录 Mods\zombie_damage_log\damagelog.txt
    /// </summary>
    [HarmonyPatch]
    public static class ZombieDamageLogPatch
    {
        private static FieldInfo sZombieTypeField;
        private static string sLogPath;
        private static int sHitCount;
        private static long sTotalDamage;

        static MethodBase TargetMethod()
        {
            try
            {
                Type zombieType = Type.GetType("Lawn.Zombie, LAWN", true);
                sZombieTypeField = zombieType.GetField(
                    "mZombieType",
                    BindingFlags.Public | BindingFlags.Instance | BindingFlags.FlattenHierarchy);

                MethodInfo method = zombieType.GetMethod("TakeDamage", new[] { typeof(int), typeof(uint) });
                if (method == null)
                {
                    throw new MissingMemberException("未找到 Lawn.Zombie::TakeDamage(int, uint)");
                }
                return method;
            }
            catch (Exception ex)
            {
                throw new InvalidOperationException("ZombieDamageLog 目标解析失败: " + ex, ex);
            }
        }

        [HarmonyPrefix]
        public static void Prefix(object __instance, int theDamage, uint theDamageFlags)
        {
            try
            {
                sHitCount++;
                sTotalDamage += theDamage;

                string zombieTypeName = "?";
                if (sZombieTypeField != null)
                {
                    object value = sZombieTypeField.GetValue(__instance);
                    if (value != null)
                    {
                        zombieTypeName = value.ToString();
                    }
                }

                Append(string.Format("{0}  僵尸={1,-28} 伤害={2,-4} flags=0x{3:X8}  累计 {4} 次 / {5} 点",
                    DateTime.Now.ToString("yyyy-MM-dd HH:mm:ss.fff"),
                    zombieTypeName,
                    theDamage,
                    theDamageFlags,
                    sHitCount,
                    sTotalDamage));
            }
            catch
            {
                // MOD 内部异常绝不允许影响游戏主循环
            }
        }

        private static void Append(string line)
        {
            try
            {
                if (sLogPath == null)
                {
                    sLogPath = Path.Combine(AppDomain.CurrentDomain.BaseDirectory, "Mods", "zombie_damage_log", "damagelog.txt");
                }
                Directory.CreateDirectory(Path.GetDirectoryName(sLogPath));
                File.AppendAllText(sLogPath, line + "\r\n");
            }
            catch
            {
            }
        }
    }
}