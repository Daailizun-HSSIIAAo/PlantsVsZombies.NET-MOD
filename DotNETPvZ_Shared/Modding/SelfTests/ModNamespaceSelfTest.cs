using System;
using System.Collections.Generic;
using System.Runtime.Serialization;
using System.Text;
using Lawn;

namespace Lawn.Modding
{
	internal static class ModNamespaceSelfTest
	{
		private sealed class HierarchyTestBrain : ModZombieBehaviour { }

		internal static bool Run(StringBuilder theReport)
		{
			int passed = 0, failed = 0; string error = null;
			try
			{
				ModPlantDefinition pa = new ModPlantDefinition { Id = "shared.plant", Name = "A 植物" };
				ModPlantDefinition pb = new ModPlantDefinition { Id = "shared.plant", Name = "B 植物" };
				ModProjectileDefinition ja = new ModProjectileDefinition { Id = "shared.bolt", Name = "A 弹" };
				ModProjectileDefinition jb = new ModProjectileDefinition { Id = "shared.bolt", Name = "B 弹" };
				ModZombieArchetypeDefinition za = new ModZombieArchetypeDefinition { Id = "shared.zombie", Name = "A 僵尸" };
				ModZombieArchetypeDefinition zb = new ModZombieArchetypeDefinition { Id = "shared.zombie", Name = "B 僵尸" };
				int pA, pB, jA, jB, zA, zB;
				using (ModContext.Activate(new ModOwner("ns_a", "NS A", typeof(ModNamespaceSelfTest).Assembly)))
				{
					pA = ModContentRegistry.RegisterPlant(pa); jA = ModContentRegistry.RegisterProjectile(ja); zA = ModContentRegistry.RegisterZombieArchetype(za);
				}
				using (ModContext.Activate(new ModOwner("ns_b", "NS B", typeof(ModNamespaceSelfTest).Assembly)))
				{
					pB = ModContentRegistry.RegisterPlant(pb); jB = ModContentRegistry.RegisterProjectile(jb); zB = ModContentRegistry.RegisterZombieArchetype(zb);
				}
				int unused;
				bool sameLocalIsolated = pA != pB && jA != jB && zA != zB && pa.NamespacedId == "ns_a:shared.plant" && pb.NamespacedId == "ns_b:shared.plant" && ja.NamespacedId == "ns_a:shared.bolt" && jb.NamespacedId == "ns_b:shared.bolt" && za.NamespacedId == "ns_a:shared.zombie" && zb.NamespacedId == "ns_b:shared.zombie" && ModContentRegistry.TryGetPlantSeedTypeById("ns_a:shared.plant", out unused) && !ModContentRegistry.TryGetPlantSeedTypeById("shared.plant", out unused);
				if (sameLocalIsolated) passed++; else failed++;
				// 命名空间化附加形态 + 多 Owner 形态池合并
				const int additiveSeed = 190020;
				ModPlantFormDefinition fa = new ModPlantFormDefinition { Id = "base", Name = "A 主" };
				ModPlantFormDefinition fb = new ModPlantFormDefinition { Id = "frost", Name = "B 冰" };
				ModPlantFormDefinition fc = new ModPlantFormDefinition { Id = "branch", Name = "B 分支" };
				using (ModContext.Activate(new ModOwner("ns_a", "NS A", typeof(ModNamespaceSelfTest).Assembly)))
				{
					ModContentRegistry.RegisterPlantForms(additiveSeed, fa);
					ModContentRegistry.RegisterPlantFormPool(additiveSeed, new ModPlantFormPoolDefinition { LoadoutForms = new[] { 0 }, ClickGroups = new[] { new[] { 0 } } });
				}
				using (ModContext.Activate(new ModOwner("ns_b", "NS B", typeof(ModNamespaceSelfTest).Assembly)))
				{
					ModContentRegistry.RegisterPlantForms(additiveSeed, fb, fc);
					ModContentRegistry.RegisterPlantFormPool(additiveSeed, new ModPlantFormPoolDefinition { LoadoutForms = new[] { 1 }, ClickGroups = new[] { new[] { 1, 2 } } });
				}
				ModPlantFormDefinition[] merged = ModContentRegistry.GetPlantForms(additiveSeed);
				ModPlantFormPoolDefinition mergedPool = ModContentRegistry.GetPlantFormPool(additiveSeed);
				bool additiveOk = merged.Length == 3 && fa.NamespacedId == "ns_a:base" && fb.NamespacedId == "ns_b:frost" && fc.NamespacedId == "ns_b:branch" && mergedPool != null && mergedPool.LoadoutForms.Length == 2 && mergedPool.ClickGroups.Length == 2 && mergedPool.SeedBankChildren.Count == 0;
				if (additiveOk) passed++; else failed++;
				using (ModContext.Activate(new ModOwner("ns_a", "NS A", typeof(ModNamespaceSelfTest).Assembly)))
				{
					ModContentRegistry.RegisterPlantForms(additiveSeed, new ModPlantFormDefinition { Id = "base", Name = "A 主改" });
				}
				merged = ModContentRegistry.GetPlantForms(additiveSeed);
				if (merged.Length == 3 && merged[0].Name == "A 主改" && merged[1].Name == "B 冰" && merged[2].Name == "B 分支") passed++; else failed++;
				Board board = (Board)FormatterServices.GetUninitializedObject(typeof(Board));
				board.mPlants = new List<Plant>(); board.mProjectiles = new List<Projectile>(); board.mZombies = new List<Zombie>();
        board.mModWaveArchetypes = new int[100, GameConstants.ZOMBIE_WAVE_SLOT_CAPACITY];
				board.mModWaveArchetypes[0, 0] = zA;
				board.mModWaveArchetypes[3, 2] = zB;
				ModWaveApi.SaveCustomPlanToBoard(board);
				ModWaveApi.RestoreCustomPlanFromBoard(board);
				if (board.mModWaveArchetypes[0, 0] == zA && board.mModWaveArchetypes[3, 2] == zB) passed++; else failed++;
				ModContentRegistry.UnregisterByOwner("ns_b");
				merged = ModContentRegistry.GetPlantForms(additiveSeed);
				if (merged.Length == 1 && merged[0].Id == "base") passed++; else failed++;
				// 存档命名空间表重映射：模拟加载顺序变化后旧数字标号全部指向新分配数字
				ModPlantFormDefinition[] newForms = ModContentRegistry.GetPlantForms(pA);
				ModSaveLoadedData data = new ModSaveLoadedData();
				data.ContentItems.Add(new SavedContentId { Kind = 0, TypeId = 125, NamespacedId = pa.NamespacedId });
				data.ContentItems.Add(new SavedContentId { Kind = 3, TypeId = 125, SubId = 4, NamespacedId = newForms[0].NamespacedId });
				data.ContentItems.Add(new SavedContentId { Kind = 1, TypeId = 250, NamespacedId = ja.NamespacedId });
				data.ContentItems.Add(new SavedContentId { Kind = 2, TypeId = 77, NamespacedId = za.NamespacedId });
				data.SysItems.Add(new SavedSysInt { EntityId = 101, FieldIndex = 0, Value = 77 });
				data.SysItems.Add(new SavedSysInt { EntityId = 101, FieldIndex = 3, Value = 250 });
				data.SysItems.Add(new SavedSysInt { EntityId = 101, FieldIndex = 4, Value = 4 });
				Plant plant = (Plant)FormatterServices.GetUninitializedObject(typeof(Plant)); plant.ModSaveId = 101; plant.mSeedType = (SeedType)125; plant.mModFormIndex = 4; board.mPlants.Add(plant);
				Projectile proj = (Projectile)FormatterServices.GetUninitializedObject(typeof(Projectile)); proj.mProjectileType = (ProjectileType)250; board.mProjectiles.Add(proj);
				Zombie zombie = (Zombie)FormatterServices.GetUninitializedObject(typeof(Zombie)); zombie.mModZombieDefId = 77; zombie.mModProjectileType = 250; board.mZombies.Add(zombie);
				ModSavePersistence.RemapLoadedContent(board, data);
				bool remapOk = (int)plant.mSeedType == pA && plant.mModFormIndex == 0 && (int)proj.mProjectileType == jA && zombie.mModZombieDefId == zA && zombie.mModProjectileType == jA && data.SysItems[0].Value == zA && data.SysItems[1].Value == jA && data.SysItems[2].Value == 0;
				if (remapOk) passed++; else failed++;
				// 自定义僵尸原型父级层级：根原型 → 子精英 → 孙精英，最终基础类型沿父链继承
				var missing = new ModSaveLoadedData();
				missing.ContentItems.Add(new SavedContentId { Kind = 0, TypeId = pA, NamespacedId = pa.NamespacedId });
				missing.ContentItems.Add(new SavedContentId { Kind = 3, TypeId = pA, SubId = 4, NamespacedId = "ns_a:removed" });
				missing.SysItems.Add(new SavedSysInt { EntityId = 101, FieldIndex = 4, Value = 4 });
				plant.mModFormIndex = 0;
				ModSavePersistence.RemapLoadedContent(board, missing);
				if (missing.SysItems[0].Value == 0 && plant.mModFormIndex == 0) passed++; else failed++;
				HierarchyTestBrain rootBrain = new HierarchyTestBrain();
				int rootId, eliteId, lordId;
				using (ModContext.Activate(new ModOwner("ns_parent", "NS Parent", typeof(ModNamespaceSelfTest).Assembly)))
				{
					rootId = ModContentRegistry.RegisterZombieArchetype(new ModZombieArchetypeDefinition { Id = "nova_zombie", BaseZombieType = (int)ZombieType.ZOMBIE_PAIL, ElitePoints = 0, Behaviour = rootBrain });
					eliteId = ModContentRegistry.RegisterZombieArchetype(new ModZombieArchetypeDefinition { Id = "nova_elite", ParentArchetypeId = "nova_zombie", BaseZombieType = 0, ElitePoints = 3 });
					lordId = ModContentRegistry.RegisterZombieArchetype(new ModZombieArchetypeDefinition { Id = "nova_lord", ParentArchetypeId = "ns_parent:nova_elite", BaseZombieType = 0, ElitePoints = 6 });
				}
				int[] rootChildren = ModContentRegistry.GetZombieChildArchetypeIds(rootId);
				int[] eliteChildren = ModContentRegistry.GetZombieChildArchetypeIds(eliteId);
				ModZombieArchetypeDefinition eliteDef = ModContentRegistry.GetZombieArchetype(eliteId);
				bool hierarchyOk = ModContentRegistry.GetZombieParentArchetypeId(eliteId) == rootId && ModContentRegistry.GetZombieParentArchetypeId(lordId) == eliteId
					&& ModContentRegistry.GetZombieEffectiveBaseType(rootId) == (int)ZombieType.ZOMBIE_PAIL
					&& ModContentRegistry.GetZombieEffectiveBaseType(eliteId) == (int)ZombieType.ZOMBIE_PAIL
					&& ModContentRegistry.GetZombieEffectiveBaseType(lordId) == (int)ZombieType.ZOMBIE_PAIL
					&& rootChildren.Length == 1 && rootChildren[0] == eliteId && eliteChildren.Length == 1 && eliteChildren[0] == lordId
					&& ModContentRegistry.IsZombieArchetypeDescendantOf(lordId, rootId) && ModContentRegistry.IsZombieArchetypeDescendantOf(lordId, eliteId)
					&& !ModContentRegistry.IsZombieArchetypeDescendantOf(rootId, lordId) && !ModContentRegistry.IsZombieArchetypeDescendantOf(rootId, rootId);
				if (hierarchyOk) passed++; else failed++;
				if (object.ReferenceEquals(ModContentRegistry.ResolveZombieBehaviour(eliteDef), rootBrain) && object.ReferenceEquals(ModContentRegistry.ResolveZombieBehaviour(ModContentRegistry.GetZombieArchetype(lordId)), rootBrain)) passed++; else failed++;
				bool cycleRejected = false;
				using (ModContext.Activate(new ModOwner("ns_cycle", "NS Cycle", typeof(ModNamespaceSelfTest).Assembly)))
				{
					ModContentRegistry.RegisterZombieArchetype(new ModZombieArchetypeDefinition { Id = "cycle_a", ParentArchetypeId = "cycle_b" });
					try { ModContentRegistry.RegisterZombieArchetype(new ModZombieArchetypeDefinition { Id = "cycle_b", ParentArchetypeId = "cycle_a" }); }
					catch (InvalidOperationException) { cycleRejected = true; }
					int unusedCycle;
					if (ModContentRegistry.GetZombieParentArchetypeId(ModContentRegistry.GetZombieArchetypeId("ns_cycle:cycle_a")) == -1 && !ModContentRegistry.TryGetZombieArchetypeId("ns_cycle:cycle_b", out unusedCycle)) { if (cycleRejected) passed++; else failed++; }
					else failed++;
				}
			}
			catch (Exception ex) { failed++; error = ex.ToString(); }
			bool ok = failed == 0;
			theReport.AppendLine("命名空间内容/附加形态/读档标号重映射自检: " + (ok ? "通过" : "失败！") + " (" + passed + " passed, " + failed + " failed)" + (error != null ? " [" + error + "]" : "（多 MOD 同名类隔离 / 附加形态与多形态池合并 / 存档数字↔命名空间重映射）"));
			return ok;
		}
	}
}
