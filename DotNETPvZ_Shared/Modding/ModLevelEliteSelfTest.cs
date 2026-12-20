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
