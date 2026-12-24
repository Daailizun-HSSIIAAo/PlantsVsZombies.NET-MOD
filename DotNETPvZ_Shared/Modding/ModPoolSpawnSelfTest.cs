using System;
using System.Text;

namespace Lawn.Modding
{
	internal static class ModPoolSpawnSelfTest
	{
		private const string OwnerA = "pool_spawn_owner_a_selftest";
		private const string OwnerB = "pool_spawn_owner_b_selftest";
		private static ModOwner Owner(string id) { return new ModOwner(id, id, typeof(ModPoolSpawnSelfTest).Assembly); }

		internal static bool Run(StringBuilder theReport)
		{
			int passed = 0, failed = 0; string fail = null;
			Action<bool, string> Expect = (ok, name) => { if (ok) passed++; else { failed++; fail = (fail == null ? string.Empty : fail + ", ") + name; } };
			try
			{
				ModPoolSpawnApi.RemoveByOwner(OwnerA); ModPoolSpawnApi.RemoveByOwner(OwnerB);
				ModContentRegistry.UnregisterByOwner(OwnerA); ModContentRegistry.UnregisterByOwner(OwnerB);

				// ---- 默认完全保持原版能力表 ----
				Expect(ModPoolSpawnApi.CanVanillaZombieSpawnInPool(ZombieType.ZOMBIE_NORMAL)
					&& ModPoolSpawnApi.CanVanillaZombieSpawnInPool(ZombieType.ZOMBIE_PEA_HEAD)
					&& !ModPoolSpawnApi.CanVanillaZombieSpawnInPool(ZombieType.ZOMBIE_SQUASH_HEAD)
					&& !ModPoolSpawnApi.CanVanillaZombieSpawnInPool(ZombieType.ZOMBIE_DOOR)
					&& !ModPoolSpawnApi.IsVanillaZombiePoolOnly(ZombieType.ZOMBIE_NORMAL)
					&& ModPoolSpawnApi.IsVanillaZombiePoolOnly(ZombieType.ZOMBIE_SNORKEL)
					&& ModPoolSpawnApi.IsVanillaZombiePoolOnly(ZombieType.ZOMBIE_DOLPHIN_RIDER),
					"default vanilla pool-capable and pool-only rules unchanged");

				// ---- 原版 ZombieType：开放水路、优先级、显式禁止与恢复 ----
				ModPoolSpawnRule rule;
				using (ModContext.Activate(Owner(OwnerA))) rule = ModPoolSpawnApi.AllowVanillaZombieInPool(ZombieType.ZOMBIE_SQUASH_HEAD, priority: 2);
				Expect(rule != null && !rule.IsArchetype && rule.VanillaZombieType == ZombieType.ZOMBIE_SQUASH_HEAD && rule.AllowInPool && !rule.PoolOnly && rule.OwnerId == OwnerA
					&& ModPoolSpawnApi.CanVanillaZombieSpawnInPool(ZombieType.ZOMBIE_SQUASH_HEAD)
					&& Zombie.ZombieTypeCanGoInPool(ZombieType.ZOMBIE_SQUASH_HEAD)
					&& !ModPoolSpawnApi.IsVanillaZombiePoolOnly(ZombieType.ZOMBIE_SQUASH_HEAD),
					"vanilla type allowed in pool and runtime capability updated");
				using (ModContext.Activate(Owner(OwnerB))) ModPoolSpawnApi.SetVanillaZombiePoolSupport(ZombieType.ZOMBIE_SQUASH_HEAD, false, false, priority: 1);
				Expect(ModPoolSpawnApi.CanVanillaZombieSpawnInPool(ZombieType.ZOMBIE_SQUASH_HEAD), "higher priority vanilla allow rule wins");
				using (ModContext.Activate(Owner(OwnerB))) ModPoolSpawnApi.SetVanillaZombiePoolSupport(ZombieType.ZOMBIE_SQUASH_HEAD, false, false, priority: 5);
				Expect(!ModPoolSpawnApi.CanVanillaZombieSpawnInPool(ZombieType.ZOMBIE_SQUASH_HEAD) && !Zombie.ZombieTypeCanGoInPool(ZombieType.ZOMBIE_SQUASH_HEAD),
					"higher priority vanilla deny rule removes intrinsic/other allow");
				ModPoolSpawnApi.RemoveByOwner(OwnerB);
				Expect(ModPoolSpawnApi.CanVanillaZombieSpawnInPool(ZombieType.ZOMBIE_SQUASH_HEAD), "removing overriding owner restores lower rule");
				using (ModContext.Activate(Owner(OwnerA))) ModPoolSpawnApi.SetVanillaZombiePoolSupport(ZombieType.ZOMBIE_NORMAL, true, poolOnly: true, priority: 0);
				Expect(ModPoolSpawnApi.IsVanillaZombiePoolOnly(ZombieType.ZOMBIE_NORMAL) && Board.IsZombieTypePoolOnly(ZombieType.ZOMBIE_NORMAL) && ModPoolSpawnApi.CanVanillaZombieSpawnInPool(ZombieType.ZOMBIE_NORMAL),
					"vanilla poolOnly rule reflected in row selection helper");
				using (ModContext.Activate(Owner(OwnerA))) ModPoolSpawnApi.ClearVanillaRule(ZombieType.ZOMBIE_NORMAL);
				Expect(!ModPoolSpawnApi.IsVanillaZombiePoolOnly(ZombieType.ZOMBIE_NORMAL) && ModPoolSpawnApi.CanVanillaZombieSpawnInPool(ZombieType.ZOMBIE_NORMAL), "clearing vanilla rule restores intrinsic normal zombie behavior");
				using (ModContext.Activate(Owner(OwnerA))) ModPoolSpawnApi.ClearVanillaRule(ZombieType.ZOMBIE_SQUASH_HEAD);
				Expect(!ModPoolSpawnApi.CanVanillaZombieSpawnInPool(ZombieType.ZOMBIE_SQUASH_HEAD), "clearing last vanilla rule restores intrinsic restriction");

				bool badFlags = false, badType = false, badArchetype = false;
				using (ModContext.Activate(Owner(OwnerA)))
				{
					try { ModPoolSpawnApi.SetVanillaZombiePoolSupport(ZombieType.ZOMBIE_PAIL, false, poolOnly: true); } catch (ArgumentException) { badFlags = true; }
					try { ModPoolSpawnApi.SetVanillaZombiePoolSupport((ZombieType)999, true); } catch (ArgumentOutOfRangeException) { badType = true; }
					try { ModPoolSpawnApi.SetArchetypePoolSupport("not_registered_water_unit", true); } catch (ArgumentException) { badArchetype = true; }
				}
				Expect(badFlags && badType && badArchetype && ModPoolSpawnApi.CanVanillaZombieSpawnInPool(ZombieType.ZOMBIE_PAIL), "invalid pool rules rejected without side effects");

				// ---- MOD 自定义僵尸、精英子原型继承、独立覆盖与跨 MOD 清理 ----
				int baseId = -1, childId = -1;
				using (ModContext.Activate(Owner(OwnerA)))
				{
					baseId = ModContentRegistry.RegisterZombieArchetype(new ModZombieArchetypeDefinition
					{
						Id = "water_base", Name = "Water Base", BaseZombieType = (int)ZombieType.ZOMBIE_SQUASH_HEAD,
						ElitePoints = 0, ZombiePoints = 1, ZombieWeight = 1000, AlmanacVisibility = ModAlmanacVisibility.Hide
					});
					childId = ModContentRegistry.RegisterZombieArchetype(new ModZombieArchetypeDefinition
					{
						Id = "water_base_elite", Name = "Water Base Elite", BaseZombieType = (int)ZombieType.ZOMBIE_SQUASH_HEAD,
						ParentArchetypeId = "water_base", ElitePoints = 1, ZombiePoints = 0, ZombieWeight = 1000, AlmanacVisibility = ModAlmanacVisibility.Hide
					});
				}
				ModZombieArchetypeDefinition baseDef = ModContentRegistry.GetZombieArchetype(baseId);
				ModZombieArchetypeDefinition childDef = ModContentRegistry.GetZombieArchetype(childId);
				Expect(baseDef != null && baseDef.IsActive && childDef != null && childDef.IsActive && childDef.ParentNamespacedId == OwnerA + ":water_base",
					"selftest base and elite archetype registered with parent link");
				Expect(!ModPoolSpawnApi.CanSpawnInPool(ZombieType.ZOMBIE_SQUASH_HEAD, baseId) && !ModPoolSpawnApi.CanSpawnInPool(ZombieType.ZOMBIE_SQUASH_HEAD, childId),
					"custom archetype defaults to host base type restriction");
				using (ModContext.Activate(Owner(OwnerA))) ModPoolSpawnApi.AllowArchetypeInPool("water_base");
				Expect(ModPoolSpawnApi.CanSpawnInPool(ZombieType.ZOMBIE_SQUASH_HEAD, baseId) && ModPoolSpawnApi.CanSpawnInPool(ZombieType.ZOMBIE_SQUASH_HEAD, childId) && !ModPoolSpawnApi.IsPoolOnly(ZombieType.ZOMBIE_SQUASH_HEAD, baseId),
					"custom archetype allowed in pool; elite child inherits parent rule");
				ModPoolSpawnRule childRule;
				bool childHas = ModPoolSpawnApi.TryGetEffectiveArchetypeRule(childId, out childRule);
				Expect(childHas && childRule.ArchetypeId == OwnerA + ":water_base" && childRule.AllowInPool && !childRule.PoolOnly, "effective inherited rule reports ancestor target");
				using (ModContext.Activate(Owner(OwnerA))) ModPoolSpawnApi.SetArchetypePoolSupport("water_base_elite", true, poolOnly: true, priority: 0);
				Expect(ModPoolSpawnApi.IsPoolOnly(ZombieType.ZOMBIE_SQUASH_HEAD, childId) && !ModPoolSpawnApi.IsPoolOnly(ZombieType.ZOMBIE_SQUASH_HEAD, baseId), "elite direct poolOnly overrides parent without affecting base");
				using (ModContext.Activate(Owner(OwnerA))) ModPoolSpawnApi.ClearArchetypeRule("water_base_elite");
				Expect(ModPoolSpawnApi.CanSpawnInPool(ZombieType.ZOMBIE_SQUASH_HEAD, childId) && !ModPoolSpawnApi.IsPoolOnly(ZombieType.ZOMBIE_SQUASH_HEAD, childId), "clearing elite direct rule falls back to parent rule");
				using (ModContext.Activate(Owner(OwnerB))) ModPoolSpawnApi.SetArchetypePoolSupport(baseDef.NamespacedId, false, false, priority: 10);
				Expect(!ModPoolSpawnApi.CanSpawnInPool(ZombieType.ZOMBIE_SQUASH_HEAD, baseId) && !ModPoolSpawnApi.CanSpawnInPool(ZombieType.ZOMBIE_SQUASH_HEAD, childId), "another MOD can override archetype rule with higher priority; child inherits result");
				ModPoolSpawnApi.RemoveByOwner(OwnerA);
				Expect(!ModPoolSpawnApi.CanSpawnInPool(ZombieType.ZOMBIE_SQUASH_HEAD, childId), "removing base owner rules keeps overriding MOD rule");
				ModPoolSpawnApi.RemoveByOwner(OwnerB);
				Expect(!ModPoolSpawnApi.CanSpawnInPool(ZombieType.ZOMBIE_SQUASH_HEAD, childId), "removing all rules restores host base type restriction");
				using (ModContext.Activate(Owner(OwnerA))) ModPoolSpawnApi.SetArchetypePoolSupport(childId, true, false, priority: 0);
				ModPoolSpawnRule[] rules = ModPoolSpawnApi.GetRules();
				Expect(rules.Length == 1 && rules[0].IsArchetype && rules[0].ArchetypeId == childDef.NamespacedId && rules[0].AllowInPool, "numeric archetype rule stored by stable namespaced id and snapshot returned");
				using (ModContext.Activate(Owner(OwnerB))) ModPoolSpawnApi.SetVanillaZombiePoolSupport(ZombieType.ZOMBIE_DOOR, true, priority: 0);
				int removedA = ModPoolSpawnApi.RemoveByOwner(OwnerA);
				Expect(removedA == 1 && !ModPoolSpawnApi.CanSpawnInPool(ZombieType.ZOMBIE_SQUASH_HEAD, childId) && ModPoolSpawnApi.CanVanillaZombieSpawnInPool(ZombieType.ZOMBIE_DOOR),
					"RemoveByOwner removes only that MOD rules");
			}
			catch (Exception ex) { failed++; fail = "exception: " + ex.GetType().Name + ": " + ex.Message; }
			finally
			{
				try { ModPoolSpawnApi.RemoveByOwner(OwnerA); ModPoolSpawnApi.RemoveByOwner(OwnerB); } catch { }
				try { ModContentRegistry.UnregisterByOwner(OwnerA); ModContentRegistry.UnregisterByOwner(OwnerB); } catch { }
			}
			theReport.AppendLine("水路出怪支持 API 自检: " + (failed == 0 ? "通过" : "失败！") + " (" + passed + " passed, " + failed + " failed)" + (fail != null ? " [" + fail + "]" : "（默认原版能力表 / 原版类型开放・禁止・仅水路 / 优先级与清理恢复 / 自定义原型开放 / 精英父链继承与独立覆盖 / 数字Id稳定映射）"));
			return failed == 0;
		}
	}
}
