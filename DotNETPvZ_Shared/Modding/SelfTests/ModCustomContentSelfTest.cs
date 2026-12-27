using System;
using System.Collections.Generic;
using System.Runtime.Serialization;
using System.Text;
using Lawn;
using Sexy.TodLib;

namespace Lawn.Modding
{
	/// <summary>通用空类型 Empty 哨兵 + 自定义渲染/生命周期回调自检（无窗口，纯托管回调验证）。</summary>
	internal static class ModCustomContentSelfTest
	{
		internal static bool Run(StringBuilder theReport)
		{
			int passed = 0, failed = 0;
			string fail = null;
			Action<bool, string> expect = delegate(bool ok, string name) { if (ok) passed++; else { failed++; if (fail == null) fail = name; } };
			const string owner = "custom_empty_selftest";
			try
			{
				int projId = -1, plantId = -1, zombieId = -1;
				int initCalls = 0, updateCalls = 0, dieCalls = 0, impactCalls = 0, plantHitCalls = 0;
				int plantInit = 0, plantTick = 0, plantDie = 0;
				int zombieSpawn = 0;
				bool zombieCancelled = false;
				using (ModContext.Activate(new ModOwner(owner, "CustomEmptySelfTest", typeof(ModCustomContentSelfTest).Assembly)))
				{
					projId = ModContentRegistry.RegisterProjectile(new ModProjectileDefinition
					{
						Id = "empty_shot", Name = "EmptyShot", VisualType = ModEmptyType.Value, Damage = 10, FromZombie = true,
						InitializeCallback = ctx => initCalls++,
						UpdateCallback = ctx => updateCalls++,
						DieCallback = ctx => dieCalls++,
						ImpactCallback = delegate(ModProjectileContext ctx, ModZombieContext target, ref int dmg) { impactCalls++; dmg += 7; },
						PlantHitCallback = delegate(ModProjectileContext ctx, ModPlantContext plant, ref int dmg) { plantHitCalls++; dmg = 33; }
					});
					plantId = ModContentRegistry.RegisterPlant(new ModPlantDefinition
					{
						Id = "empty_plant", Name = "EmptyPlant", VisualSeedType = ModEmptyType.Value, MaxHealth = 250, Cost = 0,
						InitializeCallback = ctx => plantInit++,
						TickCallback = ctx => plantTick++,
						DieCallback = ctx => plantDie++
					});
					zombieId = ModContentRegistry.RegisterZombieArchetype(new ModZombieArchetypeDefinition
					{
						Id = "empty_zombie", Name = "EmptyZombie", BaseZombieType = ModEmptyType.Value,
						SpawnCallback = ctx => zombieSpawn++,
						TakeDamageCallback = delegate(ModZombieContext ctx, ref int dmg, ref uint flags) { zombieCancelled = true; return true; }
					});
				}
				ModProjectileDefinition pdef = ModContentRegistry.GetProjectileDefinition(projId);
				expect(pdef != null && pdef.VisualType == ModEmptyType.Value && pdef.VisualType == -1, "projectile Empty visual sentinel accepted");
				Board board = (Board)FormatterServices.GetUninitializedObject(typeof(Board));
				board.mPlants = new List<Plant>(); board.mZombies = new List<Zombie>();
				Projectile proj = (Projectile)FormatterServices.GetUninitializedObject(typeof(Projectile));
				proj.mProjectileType = (ProjectileType)projId; proj.mBoard = board; proj.mPosX = 100f; proj.mPosY = 120f; proj.mPosZ = 0f; proj.mRow = 1;
				ModContentRegistry.DispatchProjectileInitialize(proj);
				ModContentRegistry.DispatchProjectileUpdate(proj);
				int dmgZ = 10; ModContentRegistry.DispatchProjectileImpact(proj, null, ref dmgZ);
				Plant targetPlant = (Plant)FormatterServices.GetUninitializedObject(typeof(Plant));
				int dmgP = 10; ModContentRegistry.DispatchProjectilePlantHit(proj, targetPlant, ref dmgP);
				ModContentRegistry.DispatchProjectileDie(proj);
				expect(initCalls == 1 && updateCalls == 1 && dieCalls == 1 && impactCalls == 1 && dmgZ == 17 && plantHitCalls == 1 && dmgP == 33,
					"inline projectile Initialize/Update/Impact/PlantHit/Die callbacks run without Behaviour and can rewrite damage");

				ModPlantDefinition plantDef = ModContentRegistry.GetPlantDefinition(plantId);
				expect(plantDef != null && plantDef.VisualSeedType == -1 && plantDef.DrawCallback == null, "plant Empty visual baseline accepted");
				ModPlantFormDefinition[] forms = ModContentRegistry.GetForms(plantId);
				bool formWired = forms != null && forms.Length == 1 && forms[0] != null && forms[0].InitializeCallback != null && forms[0].TickCallback != null && forms[0].DieCallback != null;
				if (formWired) { forms[0].InitializeCallback(null); forms[0].TickCallback(null); forms[0].DieCallback(null); }
				expect(formWired && plantInit == 1 && plantTick == 1 && plantDie == 1, "plant inline Initialize/Tick/Die callbacks are wired into generated base form without Behaviour");

				ModZombieArchetypeDefinition zdef = ModContentRegistry.GetZombieArchetype(zombieId);
				expect(zdef != null && zdef.BaseZombieType == -1 && ModContentRegistry.GetZombieEffectiveBaseType(zombieId) == -1, "zombie Empty base sentinel accepted and remains queryable");
				Zombie customZ = (Zombie)FormatterServices.GetUninitializedObject(typeof(Zombie));
				customZ.mBoard = board; customZ.mBodyHealth = 200; customZ.mBodyMaxHealth = 200; customZ.mModZombieDefId = zombieId;
				ModContentRegistry.ApplyZombieArchetype(customZ, zombieId);
				ModContentRegistry.TickZombie(customZ);
				int zd = 20; uint zf = 0; bool cancelled = ModContentRegistry.DispatchZombieTakeDamage(customZ, ref zd, ref zf);
				expect(cancelled && zombieCancelled && zombieSpawn == 1, "zombie inline Spawn callback runs and TakeDamage callback can cancel damage");
				int bodyBefore = customZ.mBodyHealth;
				expect(ModZombieDamageApi.Damage(customZ, 15) == 0 && customZ.mBodyHealth == bodyBefore, "archetype cancellation is reflected by the public damage API");
				zdef.TakeDamageCallback = delegate(ModZombieContext ctx, ref int damage, ref uint flags) { damage = 3; return false; };
				customZ.mHasHead = true;
				expect(ModZombieDamageApi.Damage(customZ, 15) == 3 && customZ.mBodyHealth == bodyBefore - 3, "archetype rewritten damage is returned before armor");
				expect(ModEmptyType.IsEmpty(-1) && !ModEmptyType.IsEmpty(0) && ModEmptyType.Value == -1, "ModEmptyType sentinel is explicit -1 and does not change default 0 baselines");
			}
			catch (Exception ex) { failed++; fail = ex.GetType().Name + ": " + ex.Message + " @ " + ex.StackTrace; }
			finally
			{
				try { using (ModContext.Activate(new ModOwner(owner, "CustomEmptySelfTest", typeof(ModCustomContentSelfTest).Assembly))) { ModContentRegistry.UnregisterByOwner(owner); } } catch { }
			}
			theReport.AppendLine("通用空类型与自定义回调自检: " + (failed == 0 ? "通过" : "失败！") + " (" + passed + " passed, " + failed + " failed)" + (fail != null ? " [" + fail + "]" : "（Empty哨兵 -1 / 子弹内联初始化·更新·命中僵尸·命中植物·销毁回调与伤害改写 / 植物内联初始化·Tick·死亡回调 / 僵尸受伤取消回调与占位基础类型）"));
			return failed == 0;
		}
	}
}
