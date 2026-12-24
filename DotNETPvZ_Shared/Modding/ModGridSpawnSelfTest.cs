using System;
using System.Collections.Generic;
using System.Runtime.Serialization;
using System.Text;

namespace Lawn.Modding
{
	internal static class ModGridSpawnSelfTest
	{
		private const string OwnerA = "grid_spawn_owner_a_selftest";
		private const string OwnerB = "grid_spawn_owner_b_selftest";
		private static ModOwner Owner(string id) { return new ModOwner(id, id, typeof(ModGridSpawnSelfTest).Assembly); }

		private static Board CreateBoard()
		{
			Board board = (Board)FormatterServices.GetUninitializedObject(typeof(Board));
			board.mApp = (LawnApp)FormatterServices.GetUninitializedObject(typeof(LawnApp));
			board.mPlantRow = new PlantRowType[Sexy.Constants.MAX_GRIDSIZEY];
			for (int i = 0; i < board.mPlantRow.Length; i++) board.mPlantRow[i] = PlantRowType.PLANTROW_NORMAL;
			board.mModGridCellAttributes = new Dictionary<int, int[,]>();
			board.mModGridRowAttributes = new Dictionary<int, int[]>();
			board.mModGridItems = new List<ModGridItem>();
			board.mModCoins = new List<ModCoin>();
			board.mCurrentWave = 10;
			return board;
		}

		internal static bool Run(StringBuilder theReport)
		{
			int passed = 0, failed = 0; string fail = null;
			Action<bool, string> Expect = (ok, name) => { if (ok) passed++; else { failed++; fail = (fail == null ? string.Empty : fail + ", ") + name; } };
			int oldCols = Sexy.Constants.GRIDSIZEX, oldRows = Sexy.Constants.MAX_GRIDSIZEY;
			try
			{
				// 无头自检未走分辨率初始化；临时提供原版 9×6 棋盘维度供 Board.RowCanHaveZombieType 使用。
				Sexy.Constants.GRIDSIZEX = 9; Sexy.Constants.MAX_GRIDSIZEY = 6;
				ModGridSpawnApi.RemoveByOwner(OwnerA); ModGridSpawnApi.RemoveByOwner(OwnerB);
				ModGridApi.ClearGridAttributesByOwner(OwnerA); ModGridApi.ClearGridAttributesByOwner(OwnerB);
				ModContentRegistry.UnregisterByOwner(OwnerA); ModContentRegistry.UnregisterByOwner(OwnerB);
				Board board = CreateBoard();
				using (ModContext.Activate(Owner(OwnerA)))
				{

				ModGridAttributeDefinition lavaAllowDef = new ModGridAttributeDefinition { Id = "lava_allow", Name = "炎地(默认允许)", DefaultValue = 0, MinValue = 0, MaxValue = 3 };
				ModGridAttributeDefinition lavaDenyDef = new ModGridAttributeDefinition { Id = "lava_deny", Name = "炎地(默认禁止)", DefaultValue = 0, MinValue = 0, MaxValue = 3, DefaultZombieSpawnAllowed = false };
				string lavaAllow = null, lavaDeny = null;
				using (ModContext.Activate(Owner(OwnerA)))
				{
					lavaAllow = ModGridApi.RegisterGridAttribute(lavaAllowDef);
					lavaDeny = ModGridApi.RegisterGridAttribute(lavaDenyDef);
				}
				Expect(lavaAllow == OwnerA + ":lava_allow" && lavaDeny == OwnerA + ":lava_deny" && lavaAllowDef.DefaultZombieSpawnAllowed && lavaDenyDef.DefaultZombieSpawnAllowed == false,
					"grid attribute definition defaults: existing semantics default allow; opt-in default deny flag stored");
				Expect(ModGridApi.SetRow(board, "lava_allow", 2, 1) && ModGridApi.GetRow(board, lavaAllow, 2) == 1, "row attribute value fixture written");
				Expect(ModGridSpawnApi.IsVanillaZombieAllowed("lava_allow", 1, ZombieType.ZOMBIE_NORMAL) && ModGridSpawnApi.IsVanillaZombieAllowed("lava_allow", 1, ZombieType.ZOMBIE_SQUASH_HEAD)
					&& board.RowCanHaveZombieType(2, ZombieType.ZOMBIE_NORMAL) && board.RowCanHaveZombieType(1, ZombieType.ZOMBIE_NORMAL),
					"default-allow attribute does not restrict any zombie");

				// ---- 默认允许属性：支持显式禁止特定原版僵尸，未命中行/值保持默认允许 ----
				ModGridZombieRule denyNormal = ModGridSpawnApi.DenyVanillaZombie("lava_allow", ZombieType.ZOMBIE_NORMAL, theAttributeValue: 1);
				Expect(denyNormal != null && !denyNormal.Allowed && denyNormal.AttributeId == lavaAllow && denyNormal.AttributeValue == 1 && denyNormal.VanillaZombieType == ZombieType.ZOMBIE_NORMAL
					&& !ModGridSpawnApi.IsVanillaZombieAllowed("lava_allow", 1, ZombieType.ZOMBIE_NORMAL)
					&& ModGridSpawnApi.IsVanillaZombieAllowed("lava_allow", 1, ZombieType.ZOMBIE_SQUASH_HEAD)
					&& !board.RowCanHaveZombieType(2, ZombieType.ZOMBIE_NORMAL) && board.RowCanHaveZombieType(1, ZombieType.ZOMBIE_NORMAL)
					&& board.RowCanHaveZombieType(2, ZombieType.ZOMBIE_SQUASH_HEAD),
					"default-allow attribute can deny a specific vanilla zombie on matching value row only");
				// value-specific deny 仅对值 1 生效；同属性行值改为 2 时回到默认允许。
				ModGridApi.SetRow(board, "lava_allow", 2, 2);
				Expect(board.RowCanHaveZombieType(2, ZombieType.ZOMBIE_NORMAL), "attribute rule with value does not apply to a different row attribute value");

				// ---- 优先级/同优先级/通配规则 ----
				ModGridApi.SetRow(board, "lava_allow", 2, 1);
				ModGridSpawnApi.AllowVanillaZombie("lava_allow", ZombieType.ZOMBIE_NORMAL, theAttributeValue: 1, priority: 10);
				Expect(board.RowCanHaveZombieType(2, ZombieType.ZOMBIE_NORMAL), "higher priority allow rule overrides default-allow deny rule");
				ModGridSpawnApi.DenyVanillaZombie("lava_allow", ZombieType.ZOMBIE_NORMAL, theAttributeValue: 1, priority: 10);
				Expect(!board.RowCanHaveZombieType(2, ZombieType.ZOMBIE_NORMAL), "equal priority later deny rule wins");
				ModGridSpawnApi.AllowVanillaZombie("lava_allow", ZombieType.ZOMBIE_NORMAL, theAttributeValue: 0, priority: 20);
				Expect(board.RowCanHaveZombieType(2, ZombieType.ZOMBIE_NORMAL) && ModGridSpawnApi.IsVanillaZombieAllowed("lava_allow", 3, ZombieType.ZOMBIE_NORMAL),
					"higher priority wildcard rule applies to every nonzero value");
				ModGridSpawnApi.RemoveByOwner(OwnerA);

				// ---- 默认禁止属性：默认全部禁止，必须显式注册允许类型 ----
				Expect(!lavaDenyDef.DefaultZombieSpawnAllowed && !ModGridSpawnApi.IsVanillaZombieAllowed("lava_deny", 1, ZombieType.ZOMBIE_NORMAL)
					&& !ModGridSpawnApi.IsVanillaZombieAllowed("lava_deny", 1, ZombieType.ZOMBIE_SQUASH_HEAD),
					"default-deny attribute rejects all zombies without registration (even intrinsic pool-capable normal)");
				for (int r = 0; r < Sexy.Constants.MAX_GRIDSIZEY; r++) ModGridApi.SetRow(board, "lava_deny", r, 1);
				Expect(!board.RowCanHaveZombieType(2, ZombieType.ZOMBIE_NORMAL) && !ModGridSpawnApi.HasAnySpawnRow(board, ZombieType.ZOMBIE_NORMAL, 0) && !ModGridSpawnApi.HasAnySpawnRow(board, ZombieType.ZOMBIE_DOOR, 0),
					"default-deny attribute rows deny all natural spawn rows before any registration");
				ModGridSpawnApi.AllowVanillaZombie("lava_deny", ZombieType.ZOMBIE_NORMAL, theAttributeValue: 1);
				Expect(ModGridSpawnApi.IsVanillaZombieAllowed("lava_deny", 1, ZombieType.ZOMBIE_NORMAL) && board.RowCanHaveZombieType(2, ZombieType.ZOMBIE_NORMAL)
					&& ModGridSpawnApi.HasAnySpawnRow(board, ZombieType.ZOMBIE_NORMAL, 0)
					&& !ModGridSpawnApi.IsVanillaZombieAllowed("lava_deny", 1, ZombieType.ZOMBIE_DOOR)
					&& !board.RowCanHaveZombieType(2, ZombieType.ZOMBIE_DOOR)
					&& !ModGridSpawnApi.HasAnySpawnRow(board, ZombieType.ZOMBIE_DOOR, 0)
					&& !ModGridSpawnApi.IsVanillaZombieAllowed("lava_deny", 2, ZombieType.ZOMBIE_NORMAL),
					"explicit registration allows only that zombie on matching default-deny attribute value");

				// 默认禁止行上的值 0（清除）不携带属性，恢复普通原版行；值 2 未被注册仍禁止。
				ModGridApi.SetRow(board, "lava_deny", 0, 0);
				ModGridApi.SetRow(board, "lava_deny", 1, 2);
				Expect(board.RowCanHaveZombieType(0, ZombieType.ZOMBIE_DOOR) && !board.RowCanHaveZombieType(1, ZombieType.ZOMBIE_NORMAL) && !board.RowCanHaveZombieType(1, ZombieType.ZOMBIE_DOOR)
					&& board.RowCanHaveZombieType(2, ZombieType.ZOMBIE_NORMAL),
					"value 0 clears restriction while unmatched nonzero value stays default-deny");

				// ---- 多属性 AND + 单格覆盖/多值同时满足 ----
				ModGridApi.SetRow(board, "lava_deny", 1, 0);
				ModGridApi.SetRow(board, "lava_allow", 2, 1);
				ModGridSpawnApi.DenyVanillaZombie("lava_allow", ZombieType.ZOMBIE_NORMAL, theAttributeValue: 1, priority: 5);
				ModGridApi.SetRow(board, "lava_deny", 2, 1);
				ModGridSpawnApi.AllowVanillaZombie("lava_deny", ZombieType.ZOMBIE_SQUASH_HEAD, theAttributeValue: 1);
				Expect(!board.RowCanHaveZombieType(2, ZombieType.ZOMBIE_NORMAL) && board.RowCanHaveZombieType(2, ZombieType.ZOMBIE_SQUASH_HEAD),
					"multiple attributes on same row combine with AND (normal denied by allow-attribute, squash lacks deny)");
				ModGridSpawnApi.SetVanillaZombieRule("lava_allow", ZombieType.ZOMBIE_NORMAL, true, theAttributeValue: 1, priority: 10);
				Expect(board.RowCanHaveZombieType(2, ZombieType.ZOMBIE_NORMAL), "all attributes must allow; allowing in both restores spawn");
				ModGridApi.SetCell(board, "lava_deny", 0, 2, 2);
				Expect(!board.RowCanHaveZombieType(2, ZombieType.ZOMBIE_NORMAL) && !board.RowCanHaveZombieType(2, ZombieType.ZOMBIE_DOOR),
					"mixed nonzero values in one row require satisfying every present value; one disallowed override value blocks");
				ModGridApi.ClearCell(board, "lava_deny", 0, 2);
				Expect(board.RowCanHaveZombieType(2, ZombieType.ZOMBIE_NORMAL), "clearing overriding cell restores row value policy");
				ModGridApi.SetCell(board, "lava_allow", 0, 3, 1);
				ModGridSpawnApi.DenyVanillaZombie("lava_allow", ZombieType.ZOMBIE_NORMAL, theAttributeValue: 0, priority: 30);
				ModGridApi.SetRow(board, "lava_allow", 3, 1);
				ModGridApi.SetCell(board, "lava_allow", 0, 3, 0);
				Expect(!board.RowCanHaveZombieType(2, ZombieType.ZOMBIE_NORMAL) && !board.RowCanHaveZombieType(3, ZombieType.ZOMBIE_NORMAL),
					"wildcard deny applies to all cells carrying the attribute across rows");
				ModGridSpawnApi.RemoveByOwner(OwnerA);

				// ---- 自定义僵尸原型与精英子原型：继承、独立规则、宿主基础类型回退 ----
				int baseId = -1, childId = -1;
				using (ModContext.Activate(Owner(OwnerA)))
				{
					baseId = ModContentRegistry.RegisterZombieArchetype(new ModZombieArchetypeDefinition
					{
						Id = "lava_walker", Name = "炎地行者", BaseZombieType = (int)ZombieType.ZOMBIE_SQUASH_HEAD,
						ElitePoints = 0, ZombiePoints = 1, ZombieWeight = 1000, AlmanacVisibility = ModAlmanacVisibility.Hide
					});
					childId = ModContentRegistry.RegisterZombieArchetype(new ModZombieArchetypeDefinition
					{
						Id = "lava_walker_elite", Name = "炎地行者精英", BaseZombieType = (int)ZombieType.ZOMBIE_SQUASH_HEAD,
						ParentArchetypeId = "lava_walker", ElitePoints = 1, ZombiePoints = 0, ZombieWeight = 1000, AlmanacVisibility = ModAlmanacVisibility.Hide
					});
				}
				ModZombieArchetypeDefinition baseDef = ModContentRegistry.GetZombieArchetype(baseId);
				ModZombieArchetypeDefinition childDef = ModContentRegistry.GetZombieArchetype(childId);
				Expect(baseDef != null && baseDef.IsActive && childDef != null && childDef.IsActive && childDef.ParentNamespacedId == OwnerA + ":lava_walker", "custom and elite archetype fixtures registered");
				// 此时 board row2 仍同时带 lava_allow 与 lava_deny（normal 在 lava_allow 被 wildcard deny）；清理属性后为默认禁止测试做准备。
				ModGridApi.ClearBoardStorage(board);
				for (int r = 0; r < Sexy.Constants.MAX_GRIDSIZEY; r++) ModGridApi.SetRow(board, "lava_deny", r, 1);
				Expect(!ModGridSpawnApi.IsArchetypeAllowed("lava_deny", 1, baseId) && !ModGridSpawnApi.IsArchetypeAllowed("lava_deny", 1, childId)
					&& !board.RowCanHaveZombieType(2, ZombieType.ZOMBIE_SQUASH_HEAD, baseId) && !ModGridSpawnApi.HasAnySpawnRow(board, ZombieType.ZOMBIE_SQUASH_HEAD, baseId),
					"custom/elite archetypes default-denied on default-deny attribute rows");
				using (ModContext.Activate(Owner(OwnerA))) ModGridSpawnApi.AllowArchetype("lava_deny", "lava_walker", theAttributeValue: 1);
				Expect(ModGridSpawnApi.IsArchetypeAllowed("lava_deny", 1, baseId) && ModGridSpawnApi.IsArchetypeAllowed("lava_deny", 1, childId)
					&& board.RowCanHaveZombieType(2, ZombieType.ZOMBIE_SQUASH_HEAD, baseId) && board.RowCanHaveZombieType(2, ZombieType.ZOMBIE_SQUASH_HEAD, childId)
					&& ModGridSpawnApi.HasAnySpawnRow(board, ZombieType.ZOMBIE_SQUASH_HEAD, childId)
					&& !board.RowCanHaveZombieType(2, ZombieType.ZOMBIE_SQUASH_HEAD, 0) && !ModGridSpawnApi.IsVanillaZombieAllowed("lava_deny", 1, ZombieType.ZOMBIE_SQUASH_HEAD),
					"registering custom archetype allows it on attribute rows; elite child inherits; host base vanilla remains denied");
				ModGridSpawnApi.DenyArchetype("lava_deny", "lava_walker_elite", theAttributeValue: 1, priority: 5);
				Expect(!ModGridSpawnApi.IsArchetypeAllowed("lava_deny", 1, childId) && ModGridSpawnApi.IsArchetypeAllowed("lava_deny", 1, baseId)
					&& !board.RowCanHaveZombieType(2, ZombieType.ZOMBIE_SQUASH_HEAD, childId) && board.RowCanHaveZombieType(2, ZombieType.ZOMBIE_SQUASH_HEAD, baseId),
					"elite direct deny overrides inherited allow without affecting base archetype");
				using (ModContext.Activate(Owner(OwnerA))) ModGridSpawnApi.ClearArchetypeRule("lava_deny", "lava_walker_elite", 1);
				Expect(ModGridSpawnApi.IsArchetypeAllowed("lava_deny", 1, childId), "clearing elite direct rule restores parent inheritance");
				using (ModContext.Activate(Owner(OwnerB))) ModGridSpawnApi.DenyArchetype(lavaDeny, baseDef.NamespacedId, theAttributeValue: 1, priority: 10);
				Expect(!ModGridSpawnApi.IsArchetypeAllowed("lava_deny", 1, childId) && !board.RowCanHaveZombieType(2, ZombieType.ZOMBIE_SQUASH_HEAD, childId),
					"higher priority cross-MOD deny on parent applies to inherited elite child");
				ModGridSpawnApi.RemoveByOwner(OwnerA);
				Expect(!ModGridSpawnApi.IsArchetypeAllowed("lava_deny", 1, childId), "removing base owner rules keeps other MOD higher priority deny");
				ModGridSpawnApi.RemoveByOwner(OwnerB);
				using (ModContext.Activate(Owner(OwnerA))) ModGridSpawnApi.AllowArchetype("lava_deny", childId, theAttributeValue: 1);
				Expect(ModGridSpawnApi.IsArchetypeAllowed("lava_deny", 1, childId) && !ModGridSpawnApi.IsArchetypeAllowed("lava_deny", 2, childId),
					"numeric archetype ID rule works for matching value only");
				ModGridZombieRule[] rules = ModGridSpawnApi.GetRules();
				Expect(rules.Length == 1 && rules[0].IsArchetype && rules[0].ArchetypeId == childDef.NamespacedId && rules[0].Allowed && rules[0].OwnerId == OwnerA,
					"GetRules returns normalized snapshot of registered archetype rules");

				bool badAttribute = false, badValue = false, badFlags = false, badArch = false;
				using (ModContext.Activate(Owner(OwnerA)))
				{
					try { ModGridSpawnApi.AllowVanillaZombie("missing_attr", ZombieType.ZOMBIE_NORMAL); } catch (ArgumentException) { badAttribute = true; }
					try { ModGridSpawnApi.AllowVanillaZombie("lava_deny", ZombieType.ZOMBIE_NORMAL, theAttributeValue: 9); } catch (ArgumentOutOfRangeException) { badValue = true; }
					try { ModGridSpawnApi.SetVanillaZombieRule("lava_deny", (ZombieType)999, true); } catch (ArgumentOutOfRangeException) { badFlags = true; }
					try { ModGridSpawnApi.AllowArchetype("lava_deny", "missing_archetype"); } catch (ArgumentException) { badArch = true; }
				}
				Expect(badAttribute && badValue && badFlags && badArch && ModGridSpawnApi.GetRules().Length == 1, "invalid attribute/value/type/archetype rejected without altering existing rules");
				ModGridSpawnApi.RemoveByOwner(OwnerA);
				Expect(ModGridSpawnApi.GetRules().Length == 0, "RemoveByOwner clears attribute spawn rules");
				}
			}
			catch (Exception ex) { failed++; fail = (fail == null ? string.Empty : fail + ", ") + "exception: " + ex.GetType().Name + ": " + ex.Message; }
			finally
			{
				try { Sexy.Constants.GRIDSIZEX = oldCols; Sexy.Constants.MAX_GRIDSIZEY = oldRows; } catch { }
				try { ModGridSpawnApi.RemoveByOwner(OwnerA); ModGridSpawnApi.RemoveByOwner(OwnerB); } catch { }
				try { ModGridApi.ClearGridAttributesByOwner(OwnerA); ModGridApi.ClearGridAttributesByOwner(OwnerB); } catch { }
				try { ModContentRegistry.UnregisterByOwner(OwnerA); ModContentRegistry.UnregisterByOwner(OwnerB); } catch { }
			}
			theReport.AppendLine("自定义格子属性出怪自检: " + (failed == 0 ? "通过" : "失败！") + " (" + passed + " passed, " + failed + " failed)" + (fail != null ? " [" + fail + "]" : "（属性默认允许·默认禁止 / 显式允许·禁止原版僵尸 / 属性值指定与通配·优先级 / 多属性AND·单格覆盖·多值必须全允许 / 自定义与精英父链继承·独立覆盖·跨MOD优先级 / 清理与无效输入）"));
			return failed == 0;
		}
	}
}
