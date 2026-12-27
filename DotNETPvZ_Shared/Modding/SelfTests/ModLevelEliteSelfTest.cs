using System;
using System.Collections.Generic;
using System.Reflection;
using System.Text;
using System.Threading;

namespace Lawn.Modding
{
	internal static class ModLevelEliteSelfTest
	{
		private const string LevelOwner = "level_elite_owner_selftest";
		private const string EliteOwner = "elite_owner_selftest";
		private const string OtherOwner = "other_level_owner_selftest";
		private const string LevelId = "level_elite_owner_selftest.test_level";

		private static ModOwner Owner(string id) { return new ModOwner(id, id, typeof(ModLevelEliteSelfTest).Assembly); }
		private static string Join(string[] ids) { return string.Join(",", ids ?? new string[0]); }

		internal static bool Run(StringBuilder theReport)
		{
			int passed = 0, failed = 0; string fail = null;
			Action<bool, string> Expect = (ok, name) => { if (ok) passed++; else { failed++; fail = (fail == null ? string.Empty : fail + ", ") + name; } };
			try
			{
				EliteWavesApi.RemoveByOwner(LevelOwner); EliteWavesApi.RemoveByOwner(EliteOwner); EliteWavesApi.RemoveByOwner(OtherOwner);
				ModLevelRegistry.UnregisterByOwner(LevelOwner); ModLevelRegistry.UnregisterByOwner(OtherOwner);

				string[] initialInput = { "elite_level_a", "elite_level_b", "ELITE_LEVEL_A" };
				ModLevelDefinition def;
				using (ModContext.Activate(Owner(LevelOwner)))
				{
					def = ModLevelRegistry.Register(new ModLevelDefinition { Id = LevelId, Name = "Level elite test", Category = ModLevelCategory.MiniGame, TemplateGameMode = 0, AllowedEliteIds = initialInput });
				}
				string[] ids;
				bool declared = ModLevelRegistry.TryGetAllowedEliteIdsForLevel(LevelId, out ids);
				Expect(declared && ids.Length == 2 && ids[0] == "elite_level_a" && ids[1] == "elite_level_b" && def.OwnerId == LevelOwner && def.AllowedEliteIds.Length == 2,
					"level definition own AllowedEliteIds normalized (case-insensitive dedupe)");
				initialInput[0] = "mutated_input"; ids[0] = "mutated_read";
				string[] again; ModLevelRegistry.TryGetAllowedEliteIdsForLevel(LevelId, out again);
				Expect(again[0] == "elite_level_a" && again[1] == "elite_level_b", "registration/read clones isolate allowed elite list");

				using (ModContext.Activate(Owner(EliteOwner)))
				{
					EliteWavesApi.RegisterRule("self_rule", new[] { "elite_own_only" }, customLevelIds: new[] { LevelId });
					EliteWavesApi.RegisterRule("other_rule", new[] { "elite_other_level_only" }, customLevelIds: new[] { "elite_owner_selftest.some_other_level" });
					EliteWavesApi.RegisterDefaultAllowed("elite_default_only");
				}
				bool matched;
				string[] context = EliteWavesApi.GetAllowedIdsForContext((int)GameMode.GAMEMODE_ADVENTURE, 5, LevelId, out matched);
				Expect(matched && Join(context) == "elite_level_a,elite_level_b", "level own allowlist overrides elite self rule and default pool (replace not union)");

				// 即使精英自己的规则只声明在别的关卡，关卡白名单仍可主动允许它；同时未列入白名单的精英/默认项不会混入。
				using (ModContext.Activate(Owner(LevelOwner)))
				{
					ModLevelRegistry.RegisterAllowedElites(LevelId, "elite_other_level_only", "elite_level_a");
				}
				context = EliteWavesApi.GetAllowedIdsForContext((int)GameMode.GAMEMODE_ADVENTURE, 5, LevelId, out matched);
				Expect(matched && Join(context) == "elite_other_level_only,elite_level_a", "level may whitelist elite whose own rule targets another level; excludes elite_own_only/default");

				bool foreignDenied = false; string[] before;
				ModLevelRegistry.TryGetAllowedEliteIdsForLevel(LevelId, out before);
				using (ModContext.Activate(Owner(OtherOwner)))
				{
					try { ModLevelRegistry.RegisterAllowedElites(LevelId, "elite_hijack"); } catch (InvalidOperationException) { foreignDenied = true; }
				}
				string[] afterForeign; ModLevelRegistry.TryGetAllowedEliteIdsForLevel(LevelId, out afterForeign);
				Expect(foreignDenied && Join(afterForeign) == Join(before), "foreign owner cannot overwrite level allowlist");

				bool badRejected = false;
				using (ModContext.Activate(Owner(LevelOwner)))
				{
					try { ModLevelRegistry.RegisterAllowedElites(LevelId, "ok", " "); } catch (ArgumentException) { badRejected = true; }
				}
				ModLevelRegistry.TryGetAllowedEliteIdsForLevel(LevelId, out afterForeign);
				Expect(badRejected && Join(afterForeign) == Join(before), "empty elite id rejected atomically; existing list unchanged");

				using (ModContext.Activate(Owner(LevelOwner)))
				{
					ModLevelRegistry.RegisterAllowedElites(LevelId);
				}
				bool emptyDeclared = ModLevelRegistry.TryGetAllowedEliteIdsForLevel(LevelId, out ids);
				context = EliteWavesApi.GetAllowedIdsForContext((int)GameMode.GAMEMODE_ADVENTURE, 5, LevelId, out matched);
				Expect(emptyDeclared && ids.Length == 0 && matched && context.Length == 0, "explicit empty allowlist is authoritative (ban all elites, overrides rules/default)");

				using (ModContext.Activate(Owner(LevelOwner)))
				{
					Expect(ModLevelRegistry.ClearAllowedElites(LevelId), "ClearAllowedElites succeeds for owner");
				}
				bool clearDeclared = ModLevelRegistry.TryGetAllowedEliteIdsForLevel(LevelId, out ids);
				context = EliteWavesApi.GetAllowedIdsForContext((int)GameMode.GAMEMODE_ADVENTURE, 5, LevelId, out matched);
				Expect(!clearDeclared && matched && Join(context) == "elite_own_only", "cleared level override restores elite self rule resolution");

				// 同 Id 重新 Register：新定义缺少 AllowedEliteIds（null）时清除旧覆盖；传入数组按快照保存。
				using (ModContext.Activate(Owner(LevelOwner)))
				{
					ModLevelRegistry.RegisterAllowedElites(LevelId, "elite_before_replace");
					string[] replacementIds = { "elite_after_replace" };
					ModLevelRegistry.Register(new ModLevelDefinition { Id = LevelId, Name = "Level elite test replaced", Category = ModLevelCategory.MiniGame, TemplateGameMode = 0, AllowedEliteIds = replacementIds });
					replacementIds[0] = "mutated_after_register";
				}
				context = EliteWavesApi.GetAllowedIdsForContext((int)GameMode.GAMEMODE_ADVENTURE, 5, LevelId, out matched);
				Expect(matched && Join(context) == "elite_after_replace", "re-register replaces allowlist snapshot");
				using (ModContext.Activate(Owner(LevelOwner)))
				{
					ModLevelRegistry.Register(new ModLevelDefinition { Id = LevelId, Name = "Level elite test fallback", Category = ModLevelCategory.MiniGame, TemplateGameMode = 0 });
				}
				bool declaredAfterNull = ModLevelRegistry.TryGetAllowedEliteIdsForLevel(LevelId, out ids);
				context = EliteWavesApi.GetAllowedIdsForContext((int)GameMode.GAMEMODE_ADVENTURE, 5, LevelId, out matched);
				Expect(!declaredAfterNull && matched && Join(context) == "elite_own_only", "re-register with null AllowedEliteIds clears override and restores fallback");

				int removed = ModLevelRegistry.UnregisterByOwner(LevelOwner);
				bool declaredAfterRemove = ModLevelRegistry.TryGetAllowedEliteIdsForLevel(LevelId, out ids);
				context = EliteWavesApi.GetAllowedIdsForContext((int)GameMode.GAMEMODE_ADVENTURE, 5, LevelId, out matched);
				Expect(removed == 1 && !declaredAfterRemove && matched && Join(context) == "elite_own_only", "owner unregister removes level allowlist; ordinary rules apply again");

				// ModWaveApi 非实战僵尸（预览 -2 / UI -3）识别 API：调试刷怪 -1 与正常波次 0 不算非实战
				Zombie cutZ = (Zombie)System.Runtime.Serialization.FormatterServices.GetUninitializedObject(typeof(Zombie)); cutZ.mFromWave = -2;
				Zombie uiZ = (Zombie)System.Runtime.Serialization.FormatterServices.GetUninitializedObject(typeof(Zombie)); uiZ.mFromWave = -3;
				Zombie dbgZ = (Zombie)System.Runtime.Serialization.FormatterServices.GetUninitializedObject(typeof(Zombie)); dbgZ.mFromWave = -1;
				Zombie normalZ = (Zombie)System.Runtime.Serialization.FormatterServices.GetUninitializedObject(typeof(Zombie)); normalZ.mFromWave = 0;
				Expect(ModWaveApi.IsNonGameplayZombie(cutZ) && ModWaveApi.IsCutscenePreviewZombie(cutZ) && !ModWaveApi.IsUiDisplayZombie(cutZ)
					&& ModWaveApi.IsNonGameplayZombie(uiZ) && ModWaveApi.IsUiDisplayZombie(uiZ) && !ModWaveApi.IsCutscenePreviewZombie(uiZ)
					&& !ModWaveApi.IsNonGameplayZombie(dbgZ) && !ModWaveApi.IsNonGameplayZombie(normalZ)
					&& !ModWaveApi.IsNonGameplayZombie(null) && !ModWaveApi.IsNonGameplayZombie(new object())
					&& ModWaveApi.GetZombieFromWave(cutZ) == -2 && ModWaveApi.GetZombieFromWave(dbgZ) == -1
					&& ModWaveApi.GetZombieFromWave("not zombie") == int.MinValue
					&& new ModZombieEventArgs { Zombie = cutZ }.IsNonGameplayZombie && !new ModZombieEventArgs { Zombie = dbgZ }.IsNonGameplayZombie,
					"ModWaveApi non-gameplay zombie predicates (preview -2 / UI -3 true, debug -1 / normal 0 / null false)");

				// 生成僵尸精英化三态策略：枚举值稳定，默认 MayBeElite，事件参数默认 MayBeElite 且可携带策略
				Zombie policyZ = (Zombie)System.Runtime.Serialization.FormatterServices.GetUninitializedObject(typeof(Zombie));
				policyZ.mModElitePolicy = ModZombieElitePolicy.MustBeElite;
				ModZombieSpawningEventArgs spawnArgs = new ModZombieSpawningEventArgs();
				spawnArgs.ElitePolicy = ModZombieElitePolicy.MustNotBeElite;
				Expect((int)ModZombieElitePolicy.MayBeElite == 0 && (int)ModZombieElitePolicy.MustBeElite == 1 && (int)ModZombieElitePolicy.MustNotBeElite == 2
					&& new ModZombieSpawningEventArgs().ElitePolicy == ModZombieElitePolicy.MayBeElite
					&& new ModZombieEventArgs().ElitePolicy == ModZombieElitePolicy.MayBeElite
					&& spawnArgs.ElitePolicy == ModZombieElitePolicy.MustNotBeElite
					&& policyZ.mModElitePolicy == ModZombieElitePolicy.MustBeElite,
					"ModZombieElitePolicy tri-state enum and spawn event/zombie policy propagation defaults");
				// OnSpawning 钩子可读取并改写策略，且修改会回传给 Board.AddZombieInRow
				ModZombieElitePolicy raisedPolicy = ModZombieElitePolicy.MayBeElite;
				int raisedType = -1, raisedRow = -1, raisedFromWave = -1;
				IDisposable policySub = ModSpawnApi.OnSpawning(delegate(ModZombieSpawningEventArgs a)
				{
					raisedPolicy = a.ElitePolicy;
					a.ElitePolicy = ModZombieElitePolicy.MustNotBeElite;
					a.Row = 3;
					a.ZombieType = (int)ZombieType.ZOMBIE_IMP;
				});
				bool cancelled = false;
				try
				{
					ZombieType pType = ZombieType.ZOMBIE_NORMAL;
					int pRow = 1, pFromWave = 7;
					ModZombieElitePolicy pPolicy = ModZombieElitePolicy.MustBeElite;
					cancelled = ModSpawnApi.RaiseBeforeSpawning(null, ref pType, ref pRow, ref pFromWave, ref pPolicy);
					raisedType = (int)pType; raisedRow = pRow; raisedFromWave = pFromWave;
					raisedPolicy = pPolicy;
				}
				finally { if (policySub != null) policySub.Dispose(); }
				Expect(!cancelled && raisedType == (int)ZombieType.ZOMBIE_IMP && raisedRow == 3 && raisedFromWave == 7
					&& raisedPolicy == ModZombieElitePolicy.MustNotBeElite,
					"ModSpawnApi.RaiseBeforeSpawning passes initial ElitePolicy to OnSpawning and applies handler edits back");
			}
			catch (Exception ex) { failed++; fail = "exception: " + ex.GetType().Name + ": " + ex.Message; }
			finally
			{
				try { ModLevelRegistry.UnregisterByOwner(LevelOwner); } catch { }
				try { ModLevelRegistry.UnregisterByOwner(OtherOwner); } catch { }
				try { EliteWavesApi.RemoveByOwner(LevelOwner); } catch { }
				try { EliteWavesApi.RemoveByOwner(EliteOwner); } catch { }
				try { EliteWavesApi.RemoveByOwner(OtherOwner); } catch { }
			}
			theReport.AppendLine("自定义关卡精英白名单优先级自检: " + (failed == 0 ? "通过" : "失败！") + " (" + passed + " passed, " + failed + " failed)" + (fail != null ? " [" + fail + "]" : "（关卡 AllowedEliteIds 归一化与快照隔离 / 关卡优先替换精英自身规则与默认池 / 可允许自身规则未覆盖的精英 / 跨Owner修改拒绝 / 空Id原子拒绝 / 显式空列表禁精英 / Clear恢复 / 重注册替换或清除 / owner注销清理）"));
			return failed == 0;
		}
	}
}
