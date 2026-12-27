using System;
using System.Collections.Generic;
using System.Text;

namespace Lawn.Modding
{
	internal static class ModLevelSpawnSelfTest
	{
		private const string OwnerA = "spawn_owner_a_selftest";
		private const string OwnerB = "spawn_owner_b_selftest";
		private const string OwnerC = "spawn_owner_c_selftest";
		private const string OwnerD = "spawn_owner_d_selftest";
		private const string LevelOwner = "spawn_level_owner_selftest";
		private const string LevelId = "spawn_level_owner_selftest.custom_stage";
		private const string CtxLevelId = "spawn_owner_a_selftest.custom_ctx";

		private static ModOwner Owner(string id) { return new ModOwner(id, id, typeof(ModLevelSpawnSelfTest).Assembly); }
		private static string Join(int[] v) { return string.Join(",", v ?? new int[0]); }
		private static string Join(string[] v) { return string.Join(",", v ?? new string[0]); }

		internal static bool Run(StringBuilder theReport)
		{
			int passed = 0, failed = 0; string fail = null;
			Action<bool, string> Expect = (ok, name) => { if (ok) passed++; else { failed++; fail = (fail == null ? string.Empty : fail + ", ") + name; } };
			try
			{
				string[] owners = { OwnerA, OwnerB, OwnerC, OwnerD, LevelOwner };
				for (int i = 0; i < owners.Length; i++) { ModLevelSpawnApi.RemoveByOwner(owners[i]); ModLevelRegistry.UnregisterByOwner(owners[i]); }

				string advKey = ModLevelSpawnApi.AdventureLevelKey(5);
				string modeKey = ModLevelSpawnApi.GameModeKey(GameMode.GAMEMODE_CHALLENGE_BEGHOULED);
				bool badKeys = false;
				try { ModLevelSpawnApi.AdventureLevelKey(0); } catch (ArgumentOutOfRangeException) { badKeys = true; }
				try { ModLevelSpawnApi.GameModeKey((GameMode)int.MaxValue); } catch (ArgumentException) { badKeys = true; }
				Expect(advKey == "pvz:adventure:5" && modeKey == "pvz:mode:GAMEMODE_CHALLENGE_BEGHOULED" && badKeys, "level key helpers + invalid keys");

				// ---- ordinary zombie types + elite types independent fields, priorities, owner updates ----
				int[] aInput = { (int)ZombieType.ZOMBIE_PEA_HEAD, (int)ZombieType.ZOMBIE_TRAFFIC_CONE, (int)ZombieType.ZOMBIE_PEA_HEAD };
				ModLevelSpawnRule ruleA;
				using (ModContext.Activate(Owner(OwnerA))) ruleA = ModLevelSpawnApi.SetZombieTypes(LevelId, aInput, 0);
				aInput[0] = (int)ZombieType.ZOMBIE_GARGANTUAR;
				int[] types; string winner;
				bool zA = ModLevelSpawnApi.TryGetEffectiveZombieTypes(LevelId, out types, out winner);
				Expect(zA && winner == OwnerA && Join(types) == Join(new[] { (int)ZombieType.ZOMBIE_PEA_HEAD, (int)ZombieType.ZOMBIE_TRAFFIC_CONE }) && ruleA.ZombieTypes.Length == 2 && ruleA.EliteTypes == null,
					"SetZombieTypes validates/dedupes/clones snapshot; does not set elite field");
				using (ModContext.Activate(Owner(OwnerB))) ModLevelSpawnApi.SetEliteTypes(LevelId, new[] { "elite_b", "ELITE_B", "elite_c" }, 0);
				string[] elites;
				bool eB = ModLevelSpawnApi.TryGetEffectiveEliteTypes(LevelId, out elites, out winner);
				bool zStill = ModLevelSpawnApi.TryGetEffectiveZombieTypes(LevelId, out types, out string zWinner);
				Expect(eB && winner == OwnerB && Join(elites) == "elite_b,elite_c" && zStill && zWinner == OwnerA, "SetEliteTypes normalized and independent from zombie field of other owner");
				using (ModContext.Activate(Owner(OwnerC))) ModLevelSpawnApi.SetZombieTypes(LevelId, new[] { (int)ZombieType.ZOMBIE_POLEVAULTER }, 5);
				ModLevelSpawnApi.TryGetEffectiveZombieTypes(LevelId, out types, out winner);
				Expect(winner == OwnerC && Join(types) == ((int)ZombieType.ZOMBIE_POLEVAULTER).ToString(), "higher priority wins");
				using (ModContext.Activate(Owner(OwnerD))) ModLevelSpawnApi.SetZombieTypes(LevelId, new[] { (int)ZombieType.ZOMBIE_PAIL }, 5);
				ModLevelSpawnApi.TryGetEffectiveZombieTypes(LevelId, out types, out winner);
				Expect(winner == OwnerD && Join(types) == ((int)ZombieType.ZOMBIE_PAIL).ToString(), "equal priority later registration wins");
				using (ModContext.Activate(Owner(OwnerA))) ModLevelSpawnApi.SetZombieTypes(LevelId, new[] { (int)ZombieType.ZOMBIE_FOOTBALL, (int)ZombieType.ZOMBIE_FOOTBALL }, 10);
				ModLevelSpawnApi.TryGetEffectiveZombieTypes(LevelId, out types, out winner);
				Expect(winner == OwnerA && Join(types) == ((int)ZombieType.ZOMBIE_FOOTBALL).ToString(), "owner update replaces its rule and priority can reclaim win");
				ModLevelSpawnApi.TryGetEffectiveEliteTypes(LevelId, out elites, out winner);
				Expect(winner == OwnerB && Join(elites) == "elite_b,elite_c", "zombie priority changes do not affect elite field");
				using (ModContext.Activate(Owner(OwnerD))) ModLevelSpawnApi.ClearZombieTypes(LevelId);
				ModLevelSpawnApi.TryGetEffectiveZombieTypes(LevelId, out types, out winner);
				Expect(winner == OwnerA && Join(types) == ((int)ZombieType.ZOMBIE_FOOTBALL).ToString(), "ClearZombieTypes removes only that owner rule");

				// ---- validation atomic and empty explicit types ----
				bool badZ = false, badE = false;
				using (ModContext.Activate(Owner(OwnerA)))
				{
					try { ModLevelSpawnApi.SetZombieTypes(LevelId, new[] { (int)ZombieType.ZOMBIE_NORMAL, (int)ZombieType.ZOMBIE_INVALID }); } catch (ArgumentException) { badZ = true; }
					try { ModLevelSpawnApi.SetEliteTypes(LevelId, new[] { "ok", " " }, 99); } catch (ArgumentException) { badE = true; }
				}
				ModLevelSpawnApi.TryGetEffectiveZombieTypes(LevelId, out types, out winner);
				ModLevelSpawnApi.TryGetEffectiveEliteTypes(LevelId, out elites, out string eWinner);
				Expect(badZ && badE && winner == OwnerA && Join(types) == ((int)ZombieType.ZOMBIE_FOOTBALL).ToString() && eWinner == OwnerB && Join(elites) == "elite_b,elite_c", "invalid values rejected atomically; previous rules intact");
				using (ModContext.Activate(Owner(OwnerC)))
				{
					ModLevelSpawnApi.SetZombieTypes(LevelId, new int[0], 20);
					ModLevelSpawnApi.SetEliteTypes(LevelId, new string[0], 20);
				}
				ModLevelSpawnApi.TryGetEffectiveZombieTypes(LevelId, out types, out winner);
				ModLevelSpawnApi.TryGetEffectiveEliteTypes(LevelId, out elites, out eWinner);
				Expect(winner == OwnerC && types.Length == 0 && eWinner == OwnerC && elites.Length == 0, "explicit empty arrays are valid authoritative overrides (ban regular/elite)");
				using (ModContext.Activate(Owner(OwnerC))) ModLevelSpawnApi.ClearLevelOverride(LevelId);
				ModLevelSpawnApi.TryGetEffectiveZombieTypes(LevelId, out types, out winner);
				ModLevelSpawnApi.TryGetEffectiveEliteTypes(LevelId, out elites, out eWinner);
				Expect(winner == OwnerA && eWinner == OwnerB, "ClearLevelOverride removes both fields for caller only");

				// ---- context resolution specificity: custom id > adventure/quickplay level key > gamemode key ----
				using (ModContext.Activate(Owner(OwnerA))) ModLevelSpawnApi.SetEliteTypes(advKey, new[] { "elite_adv5" }, 0);
				using (ModContext.Activate(Owner(OwnerB))) ModLevelSpawnApi.SetEliteTypes("pvz:mode:GAMEMODE_ADVENTURE", new[] { "elite_adv_all" }, 0);
				using (ModContext.Activate(Owner(OwnerC))) ModLevelSpawnApi.SetEliteTypes(CtxLevelId, new[] { "elite_custom_exact" }, 0);
				string[] ctxElites; string ctxOwner;
				bool ctxCustom = ModLevelSpawnApi.TryGetEliteTypesForContext((int)GameMode.GAMEMODE_ADVENTURE, 5, CtxLevelId, out ctxElites, out ctxOwner);
				Expect(ctxCustom && ctxOwner == OwnerC && Join(ctxElites) == "elite_custom_exact", "context custom-level key has top specificity");
				using (ModContext.Activate(Owner(OwnerC))) ModLevelSpawnApi.ClearEliteTypes(CtxLevelId);
				ModLevelSpawnApi.TryGetEliteTypesForContext((int)GameMode.GAMEMODE_ADVENTURE, 5, CtxLevelId, out ctxElites, out ctxOwner);
				Expect(ctxOwner == OwnerA && Join(ctxElites) == "elite_adv5", "custom level falls back to adventure/quickplay level key");
				ModLevelSpawnApi.TryGetEliteTypesForContext((int)GameMode.GAMEMODE_QUICKPLAY_1, 5, null, out ctxElites, out ctxOwner);
				Expect(ctxOwner == OwnerA && Join(ctxElites) == "elite_adv5", "quickplay level uses same adventure/quickplay key");
				using (ModContext.Activate(Owner(OwnerC))) ModLevelSpawnApi.SetEliteTypes(modeKey, new[] { "elite_beghouled_mode" }, 0);
				ModLevelSpawnApi.TryGetEliteTypesForContext((int)GameMode.GAMEMODE_CHALLENGE_BEGHOULED, 9, null, out ctxElites, out ctxOwner);
				Expect(ctxOwner == OwnerC && Join(ctxElites) == "elite_beghouled_mode", "non-adventure game mode key fallback");
				using (ModContext.Activate(Owner(OwnerC))) ModLevelSpawnApi.ClearEliteTypes(modeKey);
				using (ModContext.Activate(Owner(OwnerB))) ModLevelSpawnApi.ClearEliteTypes(LevelId);
				using (ModContext.Activate(Owner(OwnerA))) ModLevelSpawnApi.ClearZombieTypes(LevelId);

				// ---- integration with previous custom-level own whitelist: cross-mod spawn override wins, clear restores ----
				using (ModContext.Activate(Owner(LevelOwner)))
				{
					ModLevelRegistry.Register(new ModLevelDefinition { Id = LevelId, Name = "Spawn test level", Category = ModLevelCategory.MiniGame, TemplateGameMode = (int)GameMode.GAMEMODE_CHALLENGE_BEGHOULED, AllowedEliteIds = new[] { "level_own_elite" } });
				}
				bool matched;
				string[] allowed = EliteWavesApi.GetAllowedIdsForContext((int)GameMode.GAMEMODE_CHALLENGE_BEGHOULED, 9, LevelId, out matched);
				Expect(matched && Join(allowed) == "level_own_elite", "without spawn override custom level own whitelist remains effective");
				using (ModContext.Activate(Owner(OwnerB))) ModLevelSpawnApi.SetEliteTypes(LevelId, new[] { "other_mod_elite_x", "other_mod_elite_y" }, 0);
				allowed = EliteWavesApi.GetAllowedIdsForContext((int)GameMode.GAMEMODE_CHALLENGE_BEGHOULED, 9, LevelId, out matched);
				Expect(matched && Join(allowed) == "other_mod_elite_x,other_mod_elite_y", "another MOD can override custom level's own elite whitelist via SetEliteTypes");
				using (ModContext.Activate(Owner(OwnerB))) ModLevelSpawnApi.ClearEliteTypes(LevelId);
				allowed = EliteWavesApi.GetAllowedIdsForContext((int)GameMode.GAMEMODE_CHALLENGE_BEGHOULED, 9, LevelId, out matched);
				Expect(matched && Join(allowed) == "level_own_elite", "clearing cross-mod elite override restores custom level's own whitelist");
				using (ModContext.Activate(Owner(OwnerB))) ModLevelSpawnApi.SetEliteTypes(LevelId, new string[0], 0);
				allowed = EliteWavesApi.GetAllowedIdsForContext((int)GameMode.GAMEMODE_CHALLENGE_BEGHOULED, 9, LevelId, out matched);
				Expect(matched && allowed.Length == 0, "cross-mod empty elite override disables elites even over custom level whitelist");

				// ---- deterministic ordinary plan rewrite ----
				int[] orig = { (int)ZombieType.ZOMBIE_NORMAL, (int)ZombieType.ZOMBIE_PAIL, (int)ZombieType.ZOMBIE_FLAG };
				int[] custom = { (int)ZombieType.ZOMBIE_PEA_HEAD, (int)ZombieType.ZOMBIE_WALLNUT_HEAD };
				int[] out0 = ModLevelSpawnApi.RewriteWavePlan(orig, custom, 0);
				int[] out1 = ModLevelSpawnApi.RewriteWavePlan(orig, custom, 1);
				int[] outEmpty = ModLevelSpawnApi.RewriteWavePlan(orig, new int[0], 3);
				Expect(Join(out0) == Join(new[] { (int)ZombieType.ZOMBIE_PEA_HEAD, (int)ZombieType.ZOMBIE_WALLNUT_HEAD, (int)ZombieType.ZOMBIE_PEA_HEAD })
					&& Join(out1) == Join(new[] { (int)ZombieType.ZOMBIE_WALLNUT_HEAD, (int)ZombieType.ZOMBIE_PEA_HEAD, (int)ZombieType.ZOMBIE_WALLNUT_HEAD })
					&& outEmpty.Length == 0 && orig[0] == (int)ZombieType.ZOMBIE_NORMAL,
					"wave plan rewrite preserves slot count, rotates by wave, empty clears plan, original snapshot untouched");
				string appended;
				ModLevelSpawnApi.TryGetZombieTypesForContext((int)GameMode.GAMEMODE_ADVENTURE, 5, null, out int[] noZombieContext, out appended);
				using (ModContext.Activate(Owner(OwnerA))) ModLevelSpawnApi.SetZombieTypes(advKey, new[] { (int)ZombieType.ZOMBIE_DOOR }, 0);
				bool zCtx = ModLevelSpawnApi.TryGetZombieTypesForContext((int)GameMode.GAMEMODE_ADVENTURE, 5, null, out int[] zCtxTypes, out string zCtxOwner);
				Expect(zCtx && zCtxOwner == OwnerA && Join(zCtxTypes) == ((int)ZombieType.ZOMBIE_DOOR).ToString(), "ordinary zombie types also resolve by adventure level context");

				// ---- exact per-wave spawn list overrides ----
				string exactKey = "spawn_owner_a_selftest.exact_stage";
				int[] exactInput = { (int)ZombieType.ZOMBIE_NORMAL, (int)ZombieType.ZOMBIE_PAIL, (int)ZombieType.ZOMBIE_PAIL };
				ModLevelSpawnRule exactRule;
				using (ModContext.Activate(Owner(OwnerA))) exactRule = ModLevelSpawnApi.SetWaveZombiePlan(exactKey, 0, exactInput, 0);
				exactInput[0] = (int)ZombieType.ZOMBIE_GARGANTUAR;
				int[] exactOut; string exactOwner;
				bool exactOk = ModLevelSpawnApi.TryGetEffectiveWaveZombiePlan(exactKey, 0, out exactOut, out exactOwner);
				Expect(exactOk && exactOwner == OwnerA && Join(exactOut) == Join(new[] { (int)ZombieType.ZOMBIE_NORMAL, (int)ZombieType.ZOMBIE_PAIL, (int)ZombieType.ZOMBIE_PAIL })
					&& exactRule.WaveIndex == 0 && Join(exactRule.WaveZombiePlan) == Join(exactOut) && exactRule.ZombieTypes == null && exactRule.EliteTypes == null,
					"SetWaveZombiePlan keeps exact order/duplicates/count and clones snapshot; other fields null");
				Expect(!ModLevelSpawnApi.TryGetEffectiveWaveZombiePlan(exactKey, 1, out exactOut, out exactOwner), "unset wave has no exact-plan override");
				using (ModContext.Activate(Owner(OwnerB))) ModLevelSpawnApi.SetWaveZombiePlan(exactKey, 0, new[] { (int)ZombieType.ZOMBIE_TRAFFIC_CONE }, 0);
				ModLevelSpawnApi.TryGetEffectiveWaveZombiePlan(exactKey, 0, out exactOut, out exactOwner);
				Expect(exactOwner == OwnerB && Join(exactOut) == ((int)ZombieType.ZOMBIE_TRAFFIC_CONE).ToString(), "exact wave plan equal priority later registration wins");
				using (ModContext.Activate(Owner(OwnerC))) ModLevelSpawnApi.SetWaveZombiePlan(exactKey, 0, new[] { (int)ZombieType.ZOMBIE_PEA_HEAD, (int)ZombieType.ZOMBIE_FOOTBALL }, 5);
				ModLevelSpawnApi.TryGetEffectiveWaveZombiePlan(exactKey, 0, out exactOut, out exactOwner);
				Expect(exactOwner == OwnerC && Join(exactOut) == Join(new[] { (int)ZombieType.ZOMBIE_PEA_HEAD, (int)ZombieType.ZOMBIE_FOOTBALL }), "exact wave plan higher priority wins");
				ModLevelSpawnRule[] multiRules;
				using (ModContext.Activate(Owner(OwnerA))) multiRules = ModLevelSpawnApi.SetWaveZombiePlans(exactKey, new[] { null, new[] { (int)ZombieType.ZOMBIE_NORMAL, (int)ZombieType.ZOMBIE_FLAG }, new int[0] }, 2);
				int[] wave0Plan, wave1Plan, wave2Plan;
				string waveOwner;
				ModLevelSpawnApi.TryGetEffectiveWaveZombiePlan(exactKey, 0, out wave0Plan, out exactOwner);
				ModLevelSpawnApi.TryGetEffectiveWaveZombiePlan(exactKey, 1, out wave1Plan, out waveOwner);
				string wave1Owner = waveOwner;
				ModLevelSpawnApi.TryGetEffectiveWaveZombiePlan(exactKey, 2, out wave2Plan, out waveOwner);
				Expect(multiRules.Length == 2 && exactOwner == OwnerC && Join(wave1Plan) == Join(new[] { (int)ZombieType.ZOMBIE_NORMAL, (int)ZombieType.ZOMBIE_FLAG })
					&& wave1Owner == OwnerA && wave2Plan.Length == 0 && waveOwner == OwnerA,
					"SetWaveZombiePlans replaces owner's old exact waves; null falls back, empty exact plan clears that wave");

				// exact list is more specific than broad SetZombieTypes rewrite regardless of priority
				int[] broadPlan = { (int)ZombieType.ZOMBIE_PEA_HEAD, (int)ZombieType.ZOMBIE_WALLNUT_HEAD };
				int[] exactWin = { (int)ZombieType.ZOMBIE_DOOR, (int)ZombieType.ZOMBIE_DOOR, (int)ZombieType.ZOMBIE_PAIL };
				int[] resolvedExact = ModLevelSpawnApi.ResolveWavePlan(orig, broadPlan, 0, exactWin);
				int[] resolvedBroad = ModLevelSpawnApi.ResolveWavePlan(orig, broadPlan, 0, null);
				int[] resolvedPlain = ModLevelSpawnApi.ResolveWavePlan(orig, null, 0, null);
				resolvedExact[0] = (int)ZombieType.ZOMBIE_BOSS;
				Expect(Join(resolvedExact) == Join(new[] { (int)ZombieType.ZOMBIE_BOSS, (int)ZombieType.ZOMBIE_DOOR, (int)ZombieType.ZOMBIE_PAIL })
					&& Join(resolvedBroad) == Join(new[] { (int)ZombieType.ZOMBIE_PEA_HEAD, (int)ZombieType.ZOMBIE_WALLNUT_HEAD, (int)ZombieType.ZOMBIE_PEA_HEAD })
					&& Join(resolvedPlain) == Join(orig) && exactWin[0] == (int)ZombieType.ZOMBIE_DOOR,
					"exact wave plan beats broad type rotation regardless priority; broad fallback and original fallback preserved; result is copy");

				bool badExact = false;
				using (ModContext.Activate(Owner(OwnerA)))
				{
					try { ModLevelSpawnApi.SetWaveZombiePlan(exactKey, 1, null); } catch (ArgumentOutOfRangeException) { badExact = true; }
					try { ModLevelSpawnApi.SetWaveZombiePlan(exactKey, 1, new int[50]); } catch (ArgumentOutOfRangeException) { badExact = true; }
					try { ModLevelSpawnApi.SetWaveZombiePlan(exactKey, 1, new[] { (int)ZombieType.ZOMBIE_INVALID }); } catch (ArgumentOutOfRangeException) { badExact = true; }
					try { ModLevelSpawnApi.SetWaveZombiePlan(exactKey, 100, new[] { (int)ZombieType.ZOMBIE_NORMAL }); } catch (ArgumentOutOfRangeException) { badExact = true; }
				}
				ModLevelSpawnApi.TryGetEffectiveWaveZombiePlan(exactKey, 1, out wave1Plan, out waveOwner);
				Expect(badExact && Join(wave1Plan) == Join(new[] { (int)ZombieType.ZOMBIE_NORMAL, (int)ZombieType.ZOMBIE_FLAG }) && waveOwner == OwnerA, "invalid exact wave list/null/too many/invalid id/wave index rejected atomically");
				bool clearWave;
				using (ModContext.Activate(Owner(OwnerA))) clearWave = ModLevelSpawnApi.ClearWaveZombiePlan(exactKey, 1);
				Expect(clearWave && !ModLevelSpawnApi.TryGetEffectiveWaveZombiePlan(exactKey, 1, out wave1Plan, out waveOwner), "ClearWaveZombiePlan removes that owner/wave only");
				using (ModContext.Activate(Owner(OwnerD))) ModLevelSpawnApi.SetWaveZombiePlan(exactKey, 3, new[] { (int)ZombieType.ZOMBIE_GARGANTUAR }, 0);
				ModLevelSpawnApi.TryGetEffectiveWaveZombiePlan(exactKey, 3, out int[] wave3, out waveOwner);
				bool dHadWave3 = waveOwner == OwnerD && wave3.Length == 1;
				using (ModContext.Activate(Owner(OwnerD))) ModLevelSpawnApi.ClearLevelOverride(exactKey);
				Expect(dHadWave3 && !ModLevelSpawnApi.TryGetEffectiveWaveZombiePlan(exactKey, 3, out wave3, out waveOwner), "ClearLevelOverride also removes exact wave plans");
				using (ModContext.Activate(Owner(OwnerB))) ModLevelSpawnApi.SetWaveZombiePlan(advKey, 2, new[] { (int)ZombieType.ZOMBIE_DOOR });
				int[] ctxExact; string ctxExactOwner;
				bool exactCtx = ModLevelSpawnApi.TryGetWaveZombiePlanForContext((int)GameMode.GAMEMODE_ADVENTURE, 5, null, 2, out ctxExact, out ctxExactOwner);
				Expect(exactCtx && ctxExactOwner == OwnerB && Join(ctxExact) == ((int)ZombieType.ZOMBIE_DOOR).ToString(), "exact wave plans resolve by adventure level context independently from broad types");

				// ---- original weighted-picker allowed zombie table override ----
				string allowedKey = "spawn_owner_a_selftest.allowed_stage";
				int[] allowedInput = { (int)ZombieType.ZOMBIE_PEA_HEAD, (int)ZombieType.ZOMBIE_TRAFFIC_CONE, (int)ZombieType.ZOMBIE_TRAFFIC_CONE };
				ModLevelSpawnRule allowedRule;
				using (ModContext.Activate(Owner(OwnerA))) allowedRule = ModLevelSpawnApi.SetAllowedZombieTypes(allowedKey, allowedInput, 0);
				allowedInput[0] = (int)ZombieType.ZOMBIE_BOSS;
				int[] allowedOut; string allowedOwner;
				bool allowedOk = ModLevelSpawnApi.TryGetEffectiveAllowedZombieTypes(allowedKey, out allowedOut, out allowedOwner);
				Expect(allowedOk && allowedOwner == OwnerA && Join(allowedOut) == Join(new[] { (int)ZombieType.ZOMBIE_PEA_HEAD, (int)ZombieType.ZOMBIE_TRAFFIC_CONE })
					&& allowedRule.AllowedZombieTypes.Length == 2 && allowedRule.ZombieTypes == null && allowedRule.EliteTypes == null && allowedRule.WaveZombiePlan == null,
					"SetAllowedZombieTypes normalized snapshot independent of other fields");
				bool[] table = ModLevelSpawnApi.BuildAllowedZombieTable(allowedOut);
				Expect(table[(int)ZombieType.ZOMBIE_PEA_HEAD] && table[(int)ZombieType.ZOMBIE_TRAFFIC_CONE] && !table[(int)ZombieType.ZOMBIE_NORMAL] && !table[(int)ZombieType.ZOMBIE_PAIL] && !table[(int)ZombieType.ZOMBIE_FLAG],
					"allowed table bool[100] contains exactly listed types; normal not implicitly allowed");
				using (ModContext.Activate(Owner(OwnerA))) ModLevelSpawnApi.SetZombieTypes(allowedKey, new[] { (int)ZombieType.ZOMBIE_PAIL }, 0);
				ModLevelSpawnApi.TryGetEffectiveAllowedZombieTypes(allowedKey, out allowedOut, out allowedOwner);
				bool allowedStillA = allowedOwner == OwnerA && Join(allowedOut) == Join(new[] { (int)ZombieType.ZOMBIE_PEA_HEAD, (int)ZombieType.ZOMBIE_TRAFFIC_CONE });
				ModLevelSpawnApi.TryGetEffectiveZombieTypes(allowedKey, out int[] broadStill, out string broadOwner);
				Expect(allowedStillA && broadOwner == OwnerA && Join(broadStill) == ((int)ZombieType.ZOMBIE_PAIL).ToString(), "SetZombieTypes broad rewrite and allowed table fields are independent");
				using (ModContext.Activate(Owner(OwnerB))) ModLevelSpawnApi.SetAllowedZombieTypes(allowedKey, new[] { (int)ZombieType.ZOMBIE_FOOTBALL }, 0);
				using (ModContext.Activate(Owner(OwnerC))) ModLevelSpawnApi.SetAllowedZombieTypes(allowedKey, new[] { (int)ZombieType.ZOMBIE_DOOR }, 5);
				ModLevelSpawnApi.TryGetEffectiveAllowedZombieTypes(allowedKey, out allowedOut, out allowedOwner);
				Expect(allowedOwner == OwnerC && Join(allowedOut) == ((int)ZombieType.ZOMBIE_DOOR).ToString(), "allowed table priority and same-priority later registration win");
				bool badAllowed = false;
				using (ModContext.Activate(Owner(OwnerA)))
				{
					try { ModLevelSpawnApi.SetAllowedZombieTypes(allowedKey, new[] { (int)ZombieType.ZOMBIE_TRAFFIC_CONE, (int)ZombieType.ZOMBIE_INVALID }, 99); } catch (ArgumentException) { badAllowed = true; }
					ModLevelSpawnApi.SetAllowedZombieTypes(allowedKey, new int[0], 10);
				}
				ModLevelSpawnApi.TryGetEffectiveAllowedZombieTypes(allowedKey, out allowedOut, out allowedOwner);
				bool[] emptyTable = ModLevelSpawnApi.BuildAllowedZombieTable(allowedOut);
				bool tableAllFalse = true; for (int i = 0; i < emptyTable.Length; i++) if (emptyTable[i]) tableAllFalse = false;
				Expect(badAllowed && allowedOwner == OwnerA && allowedOut.Length == 0 && tableAllFalse, "invalid allowed types rejected atomically; explicit empty allowed table disables all preplanned zombies");
				using (ModContext.Activate(Owner(OwnerA))) ModLevelSpawnApi.ClearAllowedZombieTypes(allowedKey);
				ModLevelSpawnApi.TryGetEffectiveAllowedZombieTypes(allowedKey, out allowedOut, out allowedOwner);
				Expect(allowedOwner == OwnerC && Join(allowedOut) == ((int)ZombieType.ZOMBIE_DOOR).ToString(), "ClearAllowedZombieTypes falls back to lower priority rule");
				using (ModContext.Activate(Owner(OwnerC))) ModLevelSpawnApi.ClearAllowedZombieTypes(allowedKey);
				ModLevelSpawnApi.TryGetEffectiveAllowedZombieTypes(allowedKey, out allowedOut, out allowedOwner);
				Expect(allowedOwner == OwnerB && Join(allowedOut) == ((int)ZombieType.ZOMBIE_FOOTBALL).ToString(), "clearing top allowed tables falls back to next MOD");
				string allowedAdvKey = ModLevelSpawnApi.AdventureLevelKey(9);
				using (ModContext.Activate(Owner(OwnerD))) ModLevelSpawnApi.SetAllowedZombieTypes(allowedAdvKey, new[] { (int)ZombieType.ZOMBIE_DIGGER }, 0);
				bool allowedCtx = ModLevelSpawnApi.TryGetAllowedZombieTypesForContext((int)GameMode.GAMEMODE_ADVENTURE, 9, null, out int[] allowedCtxTypes, out string allowedCtxOwner);
				Expect(allowedCtx && allowedCtxOwner == OwnerD && Join(allowedCtxTypes) == ((int)ZombieType.ZOMBIE_DIGGER).ToString(), "allowed table resolves by adventure/quickplay level context");

				// ---- per-wave zombie points / elite points overrides ----
				string pointsKey = "spawn_owner_a_selftest.points_stage";
				ModLevelSpawnRule pointsRule;
				using (ModContext.Activate(Owner(OwnerA))) pointsRule = ModLevelSpawnApi.SetWavePoints(pointsKey, 0, 12, 3, 0);
				int zp, ep; string pointsOwner;
				bool pOk = ModLevelSpawnApi.TryGetEffectiveWavePoints(pointsKey, 0, out zp, out ep, out pointsOwner);
				Expect(pOk && pointsOwner == OwnerA && zp == 12 && ep == 3 && pointsRule.WaveIndex == 0
					&& pointsRule.WaveZombiePoints == 12 && pointsRule.WaveElitePoints == 3 && pointsRule.WaveZombiePlan == null,
					"SetWavePoints stores exact per-wave zombie and elite points independently");
				Expect(!ModLevelSpawnApi.TryGetEffectiveWavePoints(pointsKey, 1, out zp, out ep, out pointsOwner), "unset wave has no points override");
				using (ModContext.Activate(Owner(OwnerB))) ModLevelSpawnApi.SetWavePoints(pointsKey, 0, -1, 9, 0);
				ModLevelSpawnApi.TryGetEffectiveWavePoints(pointsKey, 0, out zp, out ep, out pointsOwner);
				Expect(pointsOwner == OwnerB && zp == -1 && ep == 9, "equal priority later registration wins and -1 leaves zombie points unoverridden");
				using (ModContext.Activate(Owner(OwnerC))) ModLevelSpawnApi.SetWavePoints(pointsKey, 0, 30, 0, 5);
				ModLevelSpawnApi.TryGetEffectiveWavePoints(pointsKey, 0, out zp, out ep, out pointsOwner);
				Expect(pointsOwner == OwnerC && zp == 30 && ep == 0, "higher priority wins for per-wave points; zero is a valid explicit budget");
				using (ModContext.Activate(Owner(OwnerC))) pointsRule = ModLevelSpawnApi.SetWavePoints(pointsKey, 0, 5, 7, 5);
				ModLevelSpawnApi.TryGetEffectiveWavePoints(pointsKey, 0, out zp, out ep, out pointsOwner);
				Expect(pointsOwner == OwnerC && zp == 5 && ep == 7 && pointsRule.WaveElitePoints == 7, "same owner/wave updates its points rule");
				bool badPoints = false;
				using (ModContext.Activate(Owner(OwnerA)))
				{
					try { ModLevelSpawnApi.SetWavePoints(pointsKey, 0, -1, -1); } catch (ArgumentException) { badPoints = true; }
					try { ModLevelSpawnApi.SetWavePoints(pointsKey, 0, -2, 1); } catch (ArgumentOutOfRangeException) { badPoints = true; }
					try { ModLevelSpawnApi.SetWavePoints(pointsKey, 100, 1, 1); } catch (ArgumentOutOfRangeException) { badPoints = true; }
					try { ModLevelSpawnApi.SetWavePoints(pointsKey, new[] { 1, 2 }, new[] { 1 }); } catch (ArgumentException) { badPoints = true; }
					try { ModLevelSpawnApi.SetWavePoints(pointsKey, new[] { 1, -1 }, new[] { -1, -1 }); } catch (ArgumentException) { badPoints = true; }
				}
				ModLevelSpawnApi.TryGetEffectiveWavePoints(pointsKey, 0, out zp, out ep, out pointsOwner);
				Expect(badPoints && pointsOwner == OwnerC && zp == 5 && ep == 7, "invalid per-wave points rejected atomically");
				using (ModContext.Activate(Owner(OwnerA)))
				{
					ModLevelSpawnRule[] batch = ModLevelSpawnApi.SetWavePoints(pointsKey, new[] { 2, -1, 8 }, new[] { -1, 4, 1 }, 1);
					Expect(batch.Length == 3 && batch[0].WaveZombiePoints == 2 && batch[0].WaveElitePoints == -1
						&& batch[1].WaveZombiePoints == -1 && batch[1].WaveElitePoints == 4 && batch[2].WaveIndex == 2,
						"batch SetWavePoints supports independent -1 components per wave");
				}
				int zp1, ep1;
				ModLevelSpawnApi.TryGetEffectiveWavePoints(pointsKey, 1, out zp1, out ep1, out pointsOwner);
				Expect(pointsOwner == OwnerA && zp1 == -1 && ep1 == 4, "batch wave 1 elite-only override resolves");
				bool clearedPoint = false;
				using (ModContext.Activate(Owner(OwnerA))) clearedPoint = ModLevelSpawnApi.ClearWavePoints(pointsKey, 1);
				Expect(clearedPoint && !ModLevelSpawnApi.TryGetEffectiveWavePoints(pointsKey, 1, out zp1, out ep1, out pointsOwner), "ClearWavePoints(level,wave) removes one wave only");
				using (ModContext.Activate(Owner(OwnerD))) ModLevelSpawnApi.SetWavePoints(pointsKey, 7, 1, 1, 0);
				using (ModContext.Activate(Owner(OwnerD))) ModLevelSpawnApi.ClearLevelOverride(pointsKey);
				Expect(!ModLevelSpawnApi.TryGetEffectiveWavePoints(pointsKey, 7, out zp, out ep, out pointsOwner), "ClearLevelOverride removes per-wave points");
				using (ModContext.Activate(Owner(OwnerD))) ModLevelSpawnApi.SetWavePoints(pointsKey, 8, 3, 2, 0);
				using (ModContext.Activate(Owner(OwnerD))) ModLevelSpawnApi.ClearWavePoints(pointsKey);
				Expect(!ModLevelSpawnApi.TryGetEffectiveWavePoints(pointsKey, 8, out zp, out ep, out pointsOwner), "ClearWavePoints(level) removes all waves of caller only");
				using (ModContext.Activate(Owner(OwnerB))) ModLevelSpawnApi.SetWavePoints(advKey, 3, 10, 2, 0);
				int czp, cep; string cOwner;
				bool pointsCtx = ModLevelSpawnApi.TryGetWavePointsForContext((int)GameMode.GAMEMODE_ADVENTURE, 5, null, 3, out czp, out cep, out cOwner);
				Expect(pointsCtx && cOwner == OwnerB && czp == 10 && cep == 2, "per-wave points resolve by adventure/quickplay level context");

				// ---- per-level wave count override ----
				string countKey = "spawn_owner_a_selftest.wave_count_stage";
				int wc; string wcOwner;
				using (ModContext.Activate(Owner(OwnerA))) pointsRule = ModLevelSpawnApi.SetWaveCount(countKey, 12, 0);
				Expect(ModLevelSpawnApi.TryGetEffectiveWaveCount(countKey, out wc, out wcOwner) && wc == 12 && wcOwner == OwnerA
					&& pointsRule.WaveCount == 12 && pointsRule.WaveIndex == -1 && pointsRule.WaveZombiePoints == -1,
					"SetWaveCount stores per-level wave count snapshot");
				using (ModContext.Activate(Owner(OwnerC))) ModLevelSpawnApi.SetWaveCount(countKey, 0, 5);
				Expect(ModLevelSpawnApi.TryGetEffectiveWaveCount(countKey, out wc, out wcOwner) && wc == 0 && wcOwner == OwnerC, "higher priority wave count wins; zero waves valid");
				using (ModContext.Activate(Owner(OwnerD))) ModLevelSpawnApi.SetWaveCount(advKey, 8, 0);
				bool countCtx = ModLevelSpawnApi.TryGetWaveCountForContext((int)GameMode.GAMEMODE_ADVENTURE, 5, null, out wc, out wcOwner);
				Expect(countCtx && wc == 8 && wcOwner == OwnerD, "wave count resolves by adventure/quickplay level context");
				using (ModContext.Activate(Owner(OwnerD))) ModLevelSpawnApi.ClearLevelOverride(advKey);
				using (ModContext.Activate(Owner(OwnerA))) ModLevelSpawnApi.SetWaveCount(countKey, 4, 0);
				using (ModContext.Activate(Owner(OwnerA))) ModLevelSpawnApi.ClearWaveCount(countKey);
				ModLevelSpawnApi.TryGetEffectiveWaveCount(countKey, out wc, out wcOwner);
				Expect(wcOwner == OwnerC && wc == 0, "ClearWaveCount falls back to lower priority rule");
				using (ModContext.Activate(Owner(OwnerC))) ModLevelSpawnApi.ClearLevelOverride(countKey);
				Expect(!ModLevelSpawnApi.TryGetEffectiveWaveCount(countKey, out wc, out wcOwner), "ClearLevelOverride removes wave count");

				// ---- points formula (relative transforms and wave-linked curves) ----
				Expect(ModLevelSpawnApi.EvaluatePointsFormula("*=4", 3) == 12
					&& ModLevelSpawnApi.EvaluatePointsFormula("x*4", 3) == 12
					&& ModLevelSpawnApi.EvaluatePointsFormula("+=10", 3) == 13
					&& ModLevelSpawnApi.EvaluatePointsFormula("zombiepoint = x*2+1", 3) == 7
					&& ModLevelSpawnApi.EvaluatePointsFormula("x*0.5", 5) == 3
					&& ModLevelSpawnApi.EvaluatePointsFormula("x-100", 5) == 0
					&& ModLevelSpawnApi.EvaluatePointsFormula("x/0", 5) == 0,
					"points formula evaluates shorthands, assignment syntax, rounding, clamp-to-zero and divide-by-zero");
				Expect(ModLevelSpawnApi.EvaluatePointsFormula("x+wave*2+n", 5, 3, 20) == 31
					&& ModLevelSpawnApi.EvaluatePointsFormula("x*(1+t)", 10, 4, 20) == 12
					&& ModLevelSpawnApi.EvaluatePointsFormula("wave1*4", 0, 3, 20) == 16
					&& ModLevelSpawnApi.EvaluatePointsFormula("clamp(x*2,5,9)", 8, 0, 20) == 9
					&& ModLevelSpawnApi.EvaluatePointsFormula("max(10,x*2)+min(3,wave)", 6, 4, 20) == 15,
					"points formula supports wave index, 1-based wave, total waves, progress and math functions");
				bool badFormula = false;
				try { ModLevelSpawnApi.EvaluatePointsFormula("x+", 1); } catch (ArgumentException) { badFormula = true; }
				try { ModLevelSpawnApi.EvaluatePointsFormula("unknown_var*2", 1); } catch (ArgumentException) { badFormula = true; }
				try { ModLevelSpawnApi.EvaluatePointsFormula("foo(1)", 1); } catch (ArgumentException) { badFormula = true; }
				try { ModLevelSpawnApi.EvaluatePointsFormula(new string('x', 300), 1); } catch (ArgumentException) { badFormula = true; }
				Expect(badFormula, "invalid/overlong points formulas are rejected safely");
				string formulaKey = "spawn_owner_a_selftest.formula_stage";
				string zf, ef, fOwner;
				ModLevelSpawnRule formulaRule;
				using (ModContext.Activate(Owner(OwnerA))) formulaRule = ModLevelSpawnApi.SetPointsFormula(formulaKey, "*=4", "+=2", 0);
				Expect(ModLevelSpawnApi.TryGetEffectivePointsFormula(formulaKey, 3, out zf, out ef, out fOwner)
					&& fOwner == OwnerA && zf == "(x*(4))" && ef == "(x+(2))"
					&& formulaRule.ZombiePointsFormula == "(x*(4))" && formulaRule.ElitePointsFormula == "(x+(2))",
					"SetPointsFormula stores normalized level-wide zombie/elite formulas");
				Expect(ModLevelSpawnApi.ApplyWavePointsFormulaForContext((int)GameMode.GAMEMODE_ADVENTURE, 1, formulaKey, 0, 10, 3, false) == 12
					&& ModLevelSpawnApi.ApplyWavePointsFormulaForContext((int)GameMode.GAMEMODE_ADVENTURE, 1, formulaKey, 0, 10, 3, true) == 5,
					"level-wide formula transforms zombie and elite budgets independently");
				using (ModContext.Activate(Owner(OwnerB))) ModLevelSpawnApi.SetPointsFormula(formulaKey, "*=2", null, 0);
				Expect(ModLevelSpawnApi.TryGetEffectivePointsFormula(formulaKey, 3, out zf, out ef, out fOwner)
					&& fOwner == OwnerB && zf == "(x*(2))" && ef == null,
					"equal priority later formula wins per component; null leaves other component untouched");
				using (ModContext.Activate(Owner(OwnerC))) ModLevelSpawnApi.SetWavePointsFormula(formulaKey, 2, "x+wave*3", null, 0);
				Expect(ModLevelSpawnApi.TryGetEffectivePointsFormula(formulaKey, 2, out zf, out ef, out fOwner)
					&& fOwner == OwnerC && zf == "x+wave*3" && ef == null,
					"per-wave formula takes precedence over level-wide formula");
				Expect(ModLevelSpawnApi.ApplyWavePointsFormulaForContext((int)GameMode.GAMEMODE_ADVENTURE, 1, formulaKey, 2, 10, 5, false) == 11
					&& ModLevelSpawnApi.ApplyWavePointsFormulaForContext((int)GameMode.GAMEMODE_ADVENTURE, 1, formulaKey, 1, 10, 5, false) == 10,
					"wave-linked formula applies on its wave while other waves use level-wide formula");
				bool badFormulaReg = false;
				using (ModContext.Activate(Owner(OwnerA)))
				{
					try { ModLevelSpawnApi.SetPointsFormula(formulaKey, null, null); } catch (ArgumentException) { badFormulaReg = true; }
					try { ModLevelSpawnApi.SetPointsFormula(formulaKey, "*=2", "x*("); } catch (ArgumentException) { badFormulaReg = true; }
					try { ModLevelSpawnApi.SetWavePointsFormula(formulaKey, 100, "*=2", null); } catch (ArgumentOutOfRangeException) { badFormulaReg = true; }
				}
				Expect(badFormulaReg && ModLevelSpawnApi.TryGetEffectivePointsFormula(formulaKey, 2, out zf, out ef, out fOwner) && fOwner == OwnerC,
					"invalid formula registration rejected atomically");
				using (ModContext.Activate(Owner(OwnerC))) ModLevelSpawnApi.ClearWavePointsFormula(formulaKey, 2);
				Expect(ModLevelSpawnApi.TryGetEffectivePointsFormula(formulaKey, 2, out zf, out ef, out fOwner)
					&& fOwner == OwnerB && zf == "(x*(2))", "ClearWavePointsFormula falls back to level-wide formula");
				using (ModContext.Activate(Owner(OwnerB))) ModLevelSpawnApi.SetPointsFormula(advKey, "wave*4", null, 0);
				Expect(ModLevelSpawnApi.ApplyWavePointsFormulaForContext((int)GameMode.GAMEMODE_ADVENTURE, 5, null, 3, 10, 7, false) == 12
					&& ModLevelSpawnApi.ApplyWavePointsFormulaForContext((int)GameMode.GAMEMODE_ADVENTURE, 5, null, 0, 10, 7, false) == 0,
					"wave-only zombiePoints formula resolves by adventure level context");
				using (ModContext.Activate(Owner(OwnerD))) ModLevelSpawnApi.SetWavePoints(formulaKey, 4, 10, -1, 0);
				Expect(ModLevelSpawnApi.ApplyWavePointsFormulaForContext((int)GameMode.GAMEMODE_ADVENTURE, 1, formulaKey, 4, 10, 10, false) == 20,
					"formula transforms the supplied base budget; explicit SetWavePoints is applied last in the Board pipeline");
				using (ModContext.Activate(Owner(OwnerA))) ModLevelSpawnApi.ClearPointsFormula(formulaKey);
				using (ModContext.Activate(Owner(OwnerB))) ModLevelSpawnApi.ClearPointsFormula(advKey);
				using (ModContext.Activate(Owner(OwnerB))) ModLevelSpawnApi.ClearPointsFormula(formulaKey);
				using (ModContext.Activate(Owner(OwnerC))) ModLevelSpawnApi.ClearPointsFormula(formulaKey);
				using (ModContext.Activate(Owner(OwnerD))) ModLevelSpawnApi.ClearLevelOverride(formulaKey);
				Expect(!ModLevelSpawnApi.TryGetEffectivePointsFormula(formulaKey, 2, out zf, out ef, out fOwner),
					"ClearPointsFormula / ClearLevelOverride remove formula registrations");

				int removed = 0;
				for (int i = 0; i < owners.Length; i++) removed += ModLevelSpawnApi.RemoveByOwner(owners[i]);
				bool noneLeft = true;
				foreach (ModLevelSpawnRule r in ModLevelSpawnApi.GetRules()) if (Array.IndexOf(owners, r.OwnerId) >= 0) noneLeft = false;
				Expect(removed > 0 && noneLeft, "RemoveByOwner clears all broad zombie/elite/exact wave override entries");
			}
			catch (Exception ex) { failed++; fail = "exception: " + ex.GetType().Name + ": " + ex.Message; }
			finally
			{
				string[] owners = { OwnerA, OwnerB, OwnerC, OwnerD, LevelOwner };
				for (int i = 0; i < owners.Length; i++) { try { ModLevelSpawnApi.RemoveByOwner(owners[i]); } catch { } try { ModLevelRegistry.UnregisterByOwner(owners[i]); } catch { } }
				try { ModLevelRegistry.UnregisterByOwner(LevelOwner); } catch { }
			}
			theReport.AppendLine("关卡出怪/精英类型修改 API 自检: " + (failed == 0 ? "通过" : "失败！") + " (" + passed + " passed, " + failed + " failed)" + (fail != null ? " [" + fail + "]" : "（关卡键 / 允许出怪表bool映射与空表禁用 / 普通类型与精英类型独立覆盖 / 精确每波出怪列表顺序数量与快照 / 精确列表优先于宽类型轮转 / 批量波次设置与清除 / 逐波僵尸点数与精英点数及总波数覆盖与上下文解析 / 点数公式相对变换与波次曲线 / 优先级与同优先级后注册胜出 / 归一化与无效输入原子拒绝 / Clear与Owner清理 / 上下文自定义ID>关号>模式 / 其他MOD覆盖自定义关卡精英白名单并可恢复）"));
			return failed == 0;
		}
	}
}
