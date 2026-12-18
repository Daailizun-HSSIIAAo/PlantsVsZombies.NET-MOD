// ============================================================================
// 示例 MOD：AutoHooksDemo —— 使用自动生成的全量 Hook（ModDynamicHooks）
//
// 本 MOD 没有任何 Harmony 引用/补丁，也不需要手写 Hook 点；它按方法签名 key
// （见 artifacts\mod_hooks_catalog.json）在运行时注册动态 Prefix/Postfix：
//   * Lawn.Zombie::TakeDamage(System.Int32,System.UInt32) Prefix：伤害 ×2
//   * Lawn.Plant::UpdateProductionPlant() Postfix：每 tick 计数
// Android 安装带 ModHooksGen 注入的 APK 后，本 MOD 可热推送/热重载；
// 未注入的普通构建中注册成功但不会触发（GetActiveHookCount 会显示已注册）。
// ============================================================================
using System;
using System.Collections.Generic;
using Lawn.Modding;

namespace AutoHooksDemo
{
	public static class AutoHooksDemoMod
	{
		private const string KeyTakeDamage = "Lawn.Zombie::TakeDamage(System.Int32,System.UInt32)";
		private const string KeyProduction = "Lawn.Plant::UpdateProductionPlant()";
		private static readonly List<IDisposable> sSubs = new List<IDisposable>();
		private static bool sLoaded;
		private static long sProductionTicks;
		private static int sDamageCalls;

		public static void OnModLoaded(ModInfo theInfo)
		{
			if (sLoaded) return;
			sLoaded = true;
			sSubs.Add(ModDynamicHooks.AddPrefix(KeyTakeDamage, OnDamagePrefix));
			sSubs.Add(ModDynamicHooks.AddPostfix(KeyProduction, OnProductionPostfix));
			Console.WriteLine("[auto_hooks] 已加载：注册动态 Hook " + sSubs.Count + " 个（catalog: " + KeyTakeDamage + " / " + KeyProduction + "）");
		}

		public static void OnModUnloading(ModInfo theInfo)
		{
			if (!sLoaded) return;
			for (int i = 0; i < sSubs.Count; i++)
			{
				try { sSubs[i].Dispose(); } catch { }
			}
			sSubs.Clear();
			sLoaded = false;
			Console.WriteLine("[auto_hooks] 已卸载：动态 Hook 已注销");
		}

		private static void OnDamagePrefix(ModDynamicHookArgs theArgs)
		{
			if (theArgs == null || theArgs.Args == null || theArgs.Args.Length < 1) return;
			sDamageCalls++;
			int damage = Convert.ToInt32(theArgs.Args[0]);
			if (damage > 0)
			{
				theArgs.Args[0] = damage * 2;
				if (sDamageCalls <= 3)
				{
					Console.WriteLine("[auto_hooks] TakeDamage Prefix：伤害 " + damage + " → " + (damage * 2) + " instance=" + (theArgs.Instance != null ? theArgs.Instance.GetType().Name : "null"));
				}
			}
		}

		private static void OnProductionPostfix(ModDynamicHookArgs theArgs)
		{
			sProductionTicks++;
			if (sProductionTicks % 3000 == 0)
			{
				int seed = -1;
				try
				{
					if (theArgs != null && theArgs.Instance != null)
					{
						System.Reflection.FieldInfo f = theArgs.Instance.GetType().GetField("mSeedType", System.Reflection.BindingFlags.Public | System.Reflection.BindingFlags.NonPublic | System.Reflection.BindingFlags.Instance);
						if (f != null) seed = Convert.ToInt32(f.GetValue(theArgs.Instance));
					}
				}
				catch { }
				Console.WriteLine("[auto_hooks] UpdateProductionPlant Postfix：累计 " + sProductionTicks + " 次，最新植物 seedType=" + seed);
			}
		}
	}
}
