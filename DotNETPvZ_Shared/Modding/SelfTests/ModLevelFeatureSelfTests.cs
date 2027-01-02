// ============================================================================
// MOD 关卡/出怪特性 API 自检合集（原 3 个独立自检文件合并）。
// 各测试类保持原类名与命名空间，测试项与断言内容不变。
// ============================================================================

using System;
using System.Collections.Generic;
using System.Text;
using Lawn;

// ============================================================================
// 源文件：ModGraveModeSelfTest.cs
// ============================================================================
namespace Lawn.Modding
{
	/// <summary>
	/// ModGraveModeRegistry headless 自检：注册校验 / 归属归一化 / 默认开关 / MasterEnabled 总开关 /
	/// 优先级与同优后注册胜 / 同实例换 Id / 注销与 owner 清理 /
	/// 长墓缝 IsGrowEnabled、钻墓缝 IsRiseEnabled 的命中 / 关闭语义。
	/// 注意：本注册表与 其它 MOD 等共享，故不断言注册表为空、
	/// 仲裁用例用高于其它 owner 的优先级确保本自检胜出；清理断言只检查本 owner 的条目。
	/// 真实缝行为（小波右5列长墓、旗波钻墓类型与泳池/植物僵尸关卡例外）由局内行为覆盖
	/// （headless 不演练完整 Board 波次流程）。
	/// </summary>
	internal static class ModGraveModeSelfTest
	{
		private const string Owner = "grave_mode_selftest";

		private static bool Throws<T>(Action theAction) where T : Exception
		{
			try { theAction(); return false; }
			catch (T) { return true; }
			catch { return false; }
		}

		internal static bool Run(StringBuilder theReport)
		{
			int passed = 0, failed = 0;
			List<string> fails = new List<string>();
			Action<bool, string> Expect = delegate(bool ok, string name)
			{
				if (ok) passed++;
				else { failed++; fails.Add(name); }
			};

			try
			{
				bool savedMaster = ModGraveModeRegistry.MasterEnabled;
				try
				{
					using (ModContext.Activate(new ModOwner(Owner, "GraveModeSelfTest", typeof(ModGraveModeSelfTest).Assembly)))
					{
						// ---- 1) 注册校验 ----
						Expect(Throws<ArgumentNullException>(delegate { ModGraveModeRegistry.Register(null); }), "GM01 null override rejected");
						Expect(Throws<ArgumentException>(delegate { ModGraveModeRegistry.Register(new ModGraveModeOverride()); }), "GM02 empty Id rejected");
						Expect(Throws<ArgumentException>(delegate { ModGraveModeRegistry.Register(new ModGraveModeOverride { Id = ":local" }); }), "GM03 leading-colon Id rejected");
						Expect(Throws<ArgumentException>(delegate { ModGraveModeRegistry.Register(new ModGraveModeOverride { Id = "owner:" }); }), "GM04 trailing-colon Id rejected");
						Expect(Throws<ArgumentException>(delegate { ModGraveModeRegistry.Register(new ModGraveModeOverride { Id = "other_owner:local" }); }), "GM05 other-owner Id rejected");
						Expect(Throws<ArgumentException>(delegate { ModGraveModeRegistry.Register(new ModGraveModeOverride { Id = "a:b:c" }); }), "GM06 double-colon Id rejected");

						// ---- 2) 注册归一化 + 默认开关 ----
						ModGraveModeOverride def = ModGraveModeRegistry.Register(new ModGraveModeOverride
						{
							Id = "basic",
							Priority = 100
						});
						Expect(def.IsActive && def.OwnerId == Owner && def.Id == Owner + ":basic" && def.Name == "basic", "GM10 register normalizes id/owner/name, marks active");
						Expect(ModGraveModeRegistry.HasAny, "GM11 HasAny true after register");
						Expect(def.Enabled && def.GrowGraves && def.RiseGraves, "GM12 all three switches default true");
						Expect(ReferenceEquals(ModGraveModeRegistry.GetOverride("basic"), def), "GM13 GetOverride local name");
						Expect(ReferenceEquals(ModGraveModeRegistry.GetOverride(Owner + ":basic"), def), "GM14 GetOverride full id");
						Expect(ModGraveModeRegistry.GetOverride("nonexistent_xyz") == null, "GM15 missing id returns null");
						Expect(ReferenceEquals(ModGraveModeRegistry.GetEffectiveOverride(), def), "GM16 GetEffectiveOverride returns single entry");

						// ---- 3) 查询端：长墓缝 / 钻墓缝 ----
						Expect(ModGraveModeRegistry.IsGrowEnabled(), "GM20 IsGrowEnabled true with default switches");
						Expect(ModGraveModeRegistry.IsRiseEnabled(), "GM21 IsRiseEnabled true with default switches");

						// ---- 4) MasterEnabled 总开关 ----
						ModGraveModeRegistry.MasterEnabled = false;
						Expect(!ModGraveModeRegistry.IsGrowEnabled() && !ModGraveModeRegistry.IsRiseEnabled(), "GM22 MasterEnabled false -> both seams off");
						ModGraveModeRegistry.MasterEnabled = true;
						Expect(ModGraveModeRegistry.IsGrowEnabled() && ModGraveModeRegistry.IsRiseEnabled(), "GM23 MasterEnabled restored -> both seams on");

						// ---- 5) 优先级仲裁（使用更高优先级确保本自检胜出）+ 开关关闭语义 ----
						ModGraveModeRegistry.Register(new ModGraveModeOverride { Id = "low", Priority = 50 });
						ModGraveModeOverride high = ModGraveModeRegistry.Register(new ModGraveModeOverride { Id = "high", Priority = 200, GrowGraves = false });
						Expect(ReferenceEquals(ModGraveModeRegistry.GetEffectiveOverride(), high), "GM30 higher priority wins");
						Expect(!ModGraveModeRegistry.IsGrowEnabled(), "GM31 winner grow switch false -> IsGrowEnabled false");
						Expect(ModGraveModeRegistry.IsRiseEnabled(), "GM32 winner rise switch default true -> still on");
						ModGraveModeOverride high2 = ModGraveModeRegistry.Register(new ModGraveModeOverride { Id = "high2", Priority = 200, RiseGraves = false });
						Expect(ReferenceEquals(ModGraveModeRegistry.GetEffectiveOverride(), high2), "GM33 same priority later registration wins");
						Expect(ModGraveModeRegistry.IsGrowEnabled(), "GM34 winner grow default true -> still on");
						Expect(!ModGraveModeRegistry.IsRiseEnabled(), "GM35 winner rise switch false -> IsRiseEnabled false");
						ModGraveModeOverride off = ModGraveModeRegistry.Register(new ModGraveModeOverride { Id = "off", Priority = 300, Enabled = false });
						Expect(!ModGraveModeRegistry.IsGrowEnabled() && !ModGraveModeRegistry.IsRiseEnabled(), "GM36 winner Enabled false -> both seams off");

						// ---- 6) 同实例换 Id（旧键移除） ----
						ModGraveModeOverride reId = new ModGraveModeOverride { Id = "reid_a", Priority = 10 };
						ModGraveModeRegistry.Register(reId);
						reId.Id = "reid_b";
						ModGraveModeRegistry.Register(reId);
						Expect(ModGraveModeRegistry.GetOverride("reid_a") == null && ReferenceEquals(ModGraveModeRegistry.GetOverride("reid_b"), reId), "GM40 same instance re-Id removes old key");

						// ---- 7) 注销与 owner 清理 ----
						Expect(ModGraveModeRegistry.Unregister("low"), "GM50 Unregister by local id");
						Expect(!ModGraveModeRegistry.Unregister("low"), "GM51 Unregister missing id returns false");
						Expect(ModGraveModeRegistry.GetOverride("high2") != null, "GM52 other overrides untouched");
						int removed = ModGraveModeRegistry.UnregisterByOwner(Owner);
						Expect(removed >= 5, "GM53 UnregisterByOwner removes all owner entries");
						int leftForOwner = 0;
						foreach (ModGraveModeOverride d in ModGraveModeRegistry.GetOverrides()) if (d.OwnerId == Owner) leftForOwner++;
						Expect(leftForOwner == 0, "GM54 no owner entries left after cleanup");
					}
				}
				finally
				{
					ModGraveModeRegistry.MasterEnabled = savedMaster;
				}
			}
			catch (Exception ex)
			{
				failed++;
				fails.Add("exception: " + ex);
			}
			finally
			{
				try { ModGraveModeRegistry.UnregisterByOwner(Owner); } catch { }
			}

			theReport.AppendLine("坟墓模式 API 自检: " + (failed == 0 ? "通过" : "失败！") + " (" + passed + " passed, " + failed + " failed)" + (fails.Count == 0 ? string.Empty : " [failed: " + string.Join(", ", fails) + "]"));
			return failed == 0;
		}
	}
}

// ============================================================================
// 源文件：ModWhackAZombieSelfTest.cs
// ============================================================================
namespace Lawn.Modding
{
	/// <summary>
	/// ModWhackAZombieRegistry headless 自检：注册校验 / 归属归一化 / 默认值 /
	/// ResolveMinRiseGraves 与 ResolveOpeningWaitTicks 解析语义（默认 / 自定义 / 零值 / 关闭）/
	/// 优先级与同优后注册胜 / 同实例换 Id / 注销与 owner 清理。
	/// 注意：本注册表与 其它 MOD 等共享，故不断言注册表为空、
	/// 仲裁用例用高于其它 owner 的优先级确保本自检胜出；清理断言只检查本 owner 的条目。
	/// 真实缝行为（锤僵尸关开局等待、每钻墓事件墓碑下限）由局内行为覆盖
	/// （headless 不演练完整 Challenge 波次流程）。
	/// </summary>
	internal static class ModWhackAZombieSelfTest
	{
		private const string Owner = "whack_a_zombie_selftest";

		private static bool Throws<T>(Action theAction) where T : Exception
		{
			try { theAction(); return false; }
			catch (T) { return true; }
			catch { return false; }
		}

		internal static bool Run(StringBuilder theReport)
		{
			int passed = 0, failed = 0;
			List<string> fails = new List<string>();
			Action<bool, string> Expect = delegate(bool ok, string name)
			{
				if (ok) passed++;
				else { failed++; fails.Add(name); }
			};

			try
			{
				using (ModContext.Activate(new ModOwner(Owner, "WhackAZombieSelfTest", typeof(ModWhackAZombieSelfTest).Assembly)))
				{
					// 注册校验
					Expect(Throws<ArgumentNullException>(delegate { ModWhackAZombieRegistry.Register(null); }), "WA01 null override rejected");
					Expect(Throws<ArgumentException>(delegate { ModWhackAZombieRegistry.Register(new ModWhackAZombieOverride()); }), "WA02 empty Id rejected");
					Expect(Throws<ArgumentException>(delegate { ModWhackAZombieRegistry.Register(new ModWhackAZombieOverride { Id = ":local" }); }), "WA03 leading-colon Id rejected");
					Expect(Throws<ArgumentException>(delegate { ModWhackAZombieRegistry.Register(new ModWhackAZombieOverride { Id = "owner:" }); }), "WA04 trailing-colon Id rejected");
					Expect(Throws<ArgumentException>(delegate { ModWhackAZombieRegistry.Register(new ModWhackAZombieOverride { Id = "other_owner:local" }); }), "WA05 other-owner Id rejected");
					Expect(Throws<ArgumentException>(delegate { ModWhackAZombieRegistry.Register(new ModWhackAZombieOverride { Id = "a:b:c" }); }), "WA06 double-colon Id rejected");
					Expect(Throws<ArgumentException>(delegate { ModWhackAZombieRegistry.Register(new ModWhackAZombieOverride { Id = "neg", MinRiseGraves = -1 }); }), "WA07 negative MinRiseGraves rejected");

					// 基础注册与归一化
					ModWhackAZombieOverride def = ModWhackAZombieRegistry.Register(new ModWhackAZombieOverride
					{
						Id = "basic",
						Priority = 0
					});
					Expect(def.Id == Owner + ":basic", "WA10 Id normalized to owner:local");
					Expect(def.IsActive && def.OwnerId == Owner && def.Name == "basic", "WA11 IsActive / OwnerId / Name fallback");
					Expect(ModWhackAZombieRegistry.HasAny, "WA12 HasAny true after register");
					Expect(ReferenceEquals(ModWhackAZombieRegistry.GetEffectiveOverride(), def), "WA13 GetEffectiveOverride returns single entry");
					Expect(ReferenceEquals(ModWhackAZombieRegistry.GetOverride("basic"), def), "WA14 GetOverride local name");
					Expect(ReferenceEquals(ModWhackAZombieRegistry.GetOverride(Owner + ":basic"), def), "WA15 GetOverride full id");
					Expect(ModWhackAZombieRegistry.GetOverride("nonexistent_xyz") == null, "WA16 missing id returns null");

					// 解析语义：95 默认 / 自定义 / 零值 / 关闭
					Expect(ModWhackAZombieRegistry.ResolveMinRiseGraves() == 2 && ModWhackAZombieRegistry.ResolveOpeningWaitTicks() == 2000, "WA20 default resolve = 95 values (2 / 2000)");
					ModWhackAZombieOverride custom = ModWhackAZombieRegistry.Register(new ModWhackAZombieOverride { Id = "custom", Priority = 10, MinRiseGraves = 3, OpeningWaitTicks = 1500 });
					Expect(ReferenceEquals(ModWhackAZombieRegistry.GetEffectiveOverride(), custom) && ModWhackAZombieRegistry.ResolveMinRiseGraves() == 3 && ModWhackAZombieRegistry.ResolveOpeningWaitTicks() == 1500, "WA21 custom values resolve");
					ModWhackAZombieRegistry.Register(new ModWhackAZombieOverride { Id = "zero", Priority = 100, MinRiseGraves = 0, OpeningWaitTicks = 0 });
					Expect(ModWhackAZombieRegistry.ResolveMinRiseGraves() == 0 && ModWhackAZombieRegistry.ResolveOpeningWaitTicks() == -1, "WA22 explicit zeros -> engine defaults (0 / -1)");
					ModWhackAZombieOverride off = ModWhackAZombieRegistry.Register(new ModWhackAZombieOverride { Id = "off", Priority = 300, Enabled = false });
					Expect(ReferenceEquals(ModWhackAZombieRegistry.GetEffectiveOverride(), off) && ModWhackAZombieRegistry.ResolveMinRiseGraves() == 0 && ModWhackAZombieRegistry.ResolveOpeningWaitTicks() == -1, "WA23 winner Enabled false -> vanilla (0 / -1)");

					// 优先级仲裁
					ModWhackAZombieRegistry.Register(new ModWhackAZombieOverride { Id = "low", Priority = 400, MinRiseGraves = 9, OpeningWaitTicks = 5000 });
					ModWhackAZombieOverride high = ModWhackAZombieRegistry.Register(new ModWhackAZombieOverride { Id = "high", Priority = 500, MinRiseGraves = 5, OpeningWaitTicks = 2500 });
					Expect(ReferenceEquals(ModWhackAZombieRegistry.GetEffectiveOverride(), high) && ModWhackAZombieRegistry.ResolveMinRiseGraves() == 5 && ModWhackAZombieRegistry.ResolveOpeningWaitTicks() == 2500, "WA30 higher priority wins");
					ModWhackAZombieOverride high2 = ModWhackAZombieRegistry.Register(new ModWhackAZombieOverride { Id = "high2", Priority = 500, MinRiseGraves = 7 });
					Expect(ReferenceEquals(ModWhackAZombieRegistry.GetEffectiveOverride(), high2) && ModWhackAZombieRegistry.ResolveMinRiseGraves() == 7 && ModWhackAZombieRegistry.ResolveOpeningWaitTicks() == 2000, "WA31 same priority later registration wins");
					ModWhackAZombieOverride off2 = ModWhackAZombieRegistry.Register(new ModWhackAZombieOverride { Id = "off2", Priority = 600, Enabled = false });
					Expect(ReferenceEquals(ModWhackAZombieRegistry.GetEffectiveOverride(), off2) && ModWhackAZombieRegistry.ResolveMinRiseGraves() == 0, "WA32 winner Enabled false -> seams off");

					// 同实例换 Id
					ModWhackAZombieOverride reId = new ModWhackAZombieOverride { Id = "reid_a", Priority = 10 };
					ModWhackAZombieRegistry.Register(reId);
					reId.Id = "reid_b";
					ModWhackAZombieRegistry.Register(reId);
					Expect(ModWhackAZombieRegistry.GetOverride("reid_a") == null && ReferenceEquals(ModWhackAZombieRegistry.GetOverride("reid_b"), reId), "WA40 same instance re-Id removes old key");

					// 注销与 owner 清理（本 owner 共 9 条：basic/custom/zero/off/low/high/high2/off2/reid_b，low 已注销余 8 条）
					Expect(ModWhackAZombieRegistry.Unregister("low"), "WA50 Unregister by local id");
					Expect(!ModWhackAZombieRegistry.Unregister("low"), "WA51 Unregister missing id returns false");
					Expect(ModWhackAZombieRegistry.GetOverride("high2") != null, "WA52 other overrides untouched");
					int removed = ModWhackAZombieRegistry.UnregisterByOwner(Owner);
					Expect(removed == 8, "WA53 UnregisterByOwner removes all 8 owner entries");
					int leftForOwner = 0;
					foreach (ModWhackAZombieOverride d in ModWhackAZombieRegistry.GetOverrides()) if (d.OwnerId == Owner) leftForOwner++;
					Expect(leftForOwner == 0, "WA54 GetOverrides has no owner entries left");
				}
			}
			catch (Exception ex)
			{
				failed++;
				fails.Add("unexpected exception: " + ex);
			}
			finally
			{
				try { ModWhackAZombieRegistry.UnregisterByOwner(Owner); } catch { }
			}

			theReport.AppendLine("锤僵尸模式 API 自检: " + (failed == 0 ? "通过" : "失败！") + " (" + passed + " passed, " + failed + " failed)" + (fails.Count == 0 ? string.Empty : " [failed: " + string.Join(", ", fails) + "]"));
			return failed == 0;
		}
	}
}

// ============================================================================
// 源文件：ModSpawnTimingSelfTest.cs
// ============================================================================
namespace Lawn.Modding
{
	/// <summary>
	/// ModSpawnTimingRegistry headless 自检：注册校验 / 归属归一化 / 默认值 /
	/// ResolveOpeningDelayTicks、IsAllWavesAllowedEnabled 与 IsUnlimitedBudgetEnabled 解析语义
	/// （默认 / 自定义 / 零值 / 关闭）/ 优先级与同优后注册胜 / 同实例换 Id / 注销与 owner 清理。
	/// 注意：本注册表与 其它 MOD 等共享，故不断言注册表为空、
	/// 仲裁用例用高于其它 owner 的优先级确保本自检胜出；清理断言只检查本 owner 的条目。
	/// 真实缝行为（开局延迟、波次门槛豁免、超支终止）由局内行为覆盖
	/// （headless 不演练完整 Board.PickZombieWaves 流程）。
	/// </summary>
	internal static class ModSpawnTimingSelfTest
	{
		private const string Owner = "spawn_timing_selftest";

		private static bool Throws<T>(Action theAction) where T : Exception
		{
			try { theAction(); return false; }
			catch (T) { return true; }
			catch { return false; }
		}

		internal static bool Run(StringBuilder theReport)
		{
			int passed = 0, failed = 0;
			List<string> fails = new List<string>();
			Action<bool, string> Expect = delegate(bool ok, string name)
			{
				if (ok) passed++;
				else { failed++; fails.Add(name); }
			};

			try
			{
				using (ModContext.Activate(new ModOwner(Owner, "SpawnTimingSelfTest", typeof(ModSpawnTimingSelfTest).Assembly)))
				{
					// 注册校验
					Expect(Throws<ArgumentNullException>(delegate { ModSpawnTimingRegistry.Register(null); }), "ST01 null override rejected");
					Expect(Throws<ArgumentException>(delegate { ModSpawnTimingRegistry.Register(new ModSpawnTimingOverride()); }), "ST02 empty Id rejected");
					Expect(Throws<ArgumentException>(delegate { ModSpawnTimingRegistry.Register(new ModSpawnTimingOverride { Id = ":local" }); }), "ST03 leading-colon Id rejected");
					Expect(Throws<ArgumentException>(delegate { ModSpawnTimingRegistry.Register(new ModSpawnTimingOverride { Id = "owner:" }); }), "ST04 trailing-colon Id rejected");
					Expect(Throws<ArgumentException>(delegate { ModSpawnTimingRegistry.Register(new ModSpawnTimingOverride { Id = "other_owner:local" }); }), "ST05 other-owner Id rejected");
					Expect(Throws<ArgumentException>(delegate { ModSpawnTimingRegistry.Register(new ModSpawnTimingOverride { Id = "a:b:c" }); }), "ST06 double-colon Id rejected");
					Expect(Throws<ArgumentException>(delegate { ModSpawnTimingRegistry.Register(new ModSpawnTimingOverride { Id = "neg", OpeningDelayTicks = -1 }); }), "ST07 negative OpeningDelayTicks rejected");

					// 基础注册与归一化
					ModSpawnTimingOverride def = ModSpawnTimingRegistry.Register(new ModSpawnTimingOverride
					{
						Id = "basic",
						Priority = 0
					});
					Expect(def.Id == Owner + ":basic", "ST10 Id normalized to owner:local");
					Expect(def.IsActive && def.OwnerId == Owner && def.Name == "basic", "ST11 IsActive / OwnerId / Name fallback");
					Expect(ModSpawnTimingRegistry.HasAny, "ST12 HasAny true after register");
					Expect(ReferenceEquals(ModSpawnTimingRegistry.GetEffectiveOverride(), def), "ST13 GetEffectiveOverride returns single entry");
					Expect(ReferenceEquals(ModSpawnTimingRegistry.GetOverride("basic"), def), "ST14 GetOverride local name");
					Expect(ReferenceEquals(ModSpawnTimingRegistry.GetOverride(Owner + ":basic"), def), "ST15 GetOverride full id");
					Expect(ModSpawnTimingRegistry.GetOverride("nonexistent_xyz") == null, "ST16 missing id returns null");

					// 解析语义：95 默认 / 自定义 / 零值 / 关闭
					Expect(ModSpawnTimingRegistry.ResolveOpeningDelayTicks() == 200 && ModSpawnTimingRegistry.IsAllWavesAllowedEnabled() && ModSpawnTimingRegistry.IsUnlimitedBudgetEnabled(), "ST20 default resolve = 95 values (200 / true / true)");
					ModSpawnTimingOverride custom = ModSpawnTimingRegistry.Register(new ModSpawnTimingOverride { Id = "custom", Priority = 10, OpeningDelayTicks = 500, AllowAllWavesFromStart = false, UnlimitedBudget = true });
					Expect(ReferenceEquals(ModSpawnTimingRegistry.GetEffectiveOverride(), custom) && ModSpawnTimingRegistry.ResolveOpeningDelayTicks() == 500 && !ModSpawnTimingRegistry.IsAllWavesAllowedEnabled() && ModSpawnTimingRegistry.IsUnlimitedBudgetEnabled(), "ST21 custom values resolve");
					ModSpawnTimingRegistry.Register(new ModSpawnTimingOverride { Id = "zero", Priority = 100, OpeningDelayTicks = 0, AllowAllWavesFromStart = false, UnlimitedBudget = false });
					Expect(ModSpawnTimingRegistry.ResolveOpeningDelayTicks() == -1 && !ModSpawnTimingRegistry.IsAllWavesAllowedEnabled() && !ModSpawnTimingRegistry.IsUnlimitedBudgetEnabled(), "ST22 explicit zeros -> engine defaults (-1 / false / false)");
					ModSpawnTimingOverride off = ModSpawnTimingRegistry.Register(new ModSpawnTimingOverride { Id = "off", Priority = 300, Enabled = false });
					Expect(ReferenceEquals(ModSpawnTimingRegistry.GetEffectiveOverride(), off) && ModSpawnTimingRegistry.ResolveOpeningDelayTicks() == -1 && !ModSpawnTimingRegistry.IsAllWavesAllowedEnabled() && !ModSpawnTimingRegistry.IsUnlimitedBudgetEnabled(), "ST23 winner Enabled false -> vanilla (-1 / false / false)");

					// 优先级仲裁
					ModSpawnTimingRegistry.Register(new ModSpawnTimingOverride { Id = "low", Priority = 400, OpeningDelayTicks = 9000, AllowAllWavesFromStart = false, UnlimitedBudget = false });
					ModSpawnTimingOverride high = ModSpawnTimingRegistry.Register(new ModSpawnTimingOverride { Id = "high", Priority = 500, OpeningDelayTicks = 100 });
					Expect(ReferenceEquals(ModSpawnTimingRegistry.GetEffectiveOverride(), high) && ModSpawnTimingRegistry.ResolveOpeningDelayTicks() == 100 && ModSpawnTimingRegistry.IsAllWavesAllowedEnabled() && ModSpawnTimingRegistry.IsUnlimitedBudgetEnabled(), "ST30 higher priority wins");
					ModSpawnTimingOverride high2 = ModSpawnTimingRegistry.Register(new ModSpawnTimingOverride { Id = "high2", Priority = 500, OpeningDelayTicks = 300 });
					Expect(ReferenceEquals(ModSpawnTimingRegistry.GetEffectiveOverride(), high2) && ModSpawnTimingRegistry.ResolveOpeningDelayTicks() == 300 && ModSpawnTimingRegistry.IsAllWavesAllowedEnabled() && ModSpawnTimingRegistry.IsUnlimitedBudgetEnabled(), "ST31 same priority later registration wins");
					ModSpawnTimingOverride off2 = ModSpawnTimingRegistry.Register(new ModSpawnTimingOverride { Id = "off2", Priority = 600, Enabled = false });
					Expect(ReferenceEquals(ModSpawnTimingRegistry.GetEffectiveOverride(), off2) && ModSpawnTimingRegistry.ResolveOpeningDelayTicks() == -1, "ST32 winner Enabled false -> seams off");

					// 同实例换 Id
					ModSpawnTimingOverride reId = new ModSpawnTimingOverride { Id = "reid_a", Priority = 10 };
					ModSpawnTimingRegistry.Register(reId);
					reId.Id = "reid_b";
					ModSpawnTimingRegistry.Register(reId);
					Expect(ModSpawnTimingRegistry.GetOverride("reid_a") == null && ReferenceEquals(ModSpawnTimingRegistry.GetOverride("reid_b"), reId), "ST40 same instance re-Id removes old key");

					// 注销与 owner 清理（本 owner 共 9 条：basic/custom/zero/off/low/high/high2/off2/reid_b，low 已注销余 8 条）
					Expect(ModSpawnTimingRegistry.Unregister("low"), "ST50 Unregister by local id");
					Expect(!ModSpawnTimingRegistry.Unregister("low"), "ST51 Unregister missing id returns false");
					Expect(ModSpawnTimingRegistry.GetOverride("high2") != null, "ST52 other overrides untouched");
					int removed = ModSpawnTimingRegistry.UnregisterByOwner(Owner);
					Expect(removed == 8, "ST53 UnregisterByOwner removes all 8 owner entries");
					int leftForOwner = 0;
					foreach (ModSpawnTimingOverride d in ModSpawnTimingRegistry.GetOverrides()) if (d.OwnerId == Owner) leftForOwner++;
					Expect(leftForOwner == 0, "ST54 GetOverrides has no owner entries left");
				}
			}
			catch (Exception ex)
			{
				failed++;
				fails.Add("unexpected exception: " + ex);
			}
			finally
			{
				try { ModSpawnTimingRegistry.UnregisterByOwner(Owner); } catch { }
			}

			theReport.AppendLine("出怪时序 API 自检: " + (failed == 0 ? "通过" : "失败！") + " (" + passed + " passed, " + failed + " failed)" + (fails.Count == 0 ? string.Empty : " [failed: " + string.Join(", ", fails) + "]"));
			return failed == 0;
		}
	}
}
