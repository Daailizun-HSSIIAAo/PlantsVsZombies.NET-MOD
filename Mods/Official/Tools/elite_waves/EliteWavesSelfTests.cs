using System;
using System.Collections.Generic;
using Lawn;
using Lawn.Modding;

namespace EliteWaves
{
	/// <summary>纯算法/配置自检（固定随机序列，不依赖棋盘，不注册内容）。</summary>
	internal static class EliteWavesSelfTests
	{
		private static int sPassed;
		private static int sFailed;

		public static void RunAll()
		{
			sPassed = 0;
			sFailed = 0;
			Test("budget0/empty plan produce no selection", delegate
			{
				EliteWavesPoolEntry a = Entry(1, 0, 2);
				EliteWavesWavePlan p1 = EliteWavesSystem1.PlanWave(new List<EliteWavesPoolEntry> { a }, new int[] { 0, 0 }, 0, false, Seq(0.0));
				EliteWavesWavePlan p2 = EliteWavesSystem1.PlanWave(new List<EliteWavesPoolEntry> { a }, new int[0], 10, false, Seq(0.0));
				EliteWavesWavePlan p3 = EliteWavesSystem1.PlanWave(new List<EliteWavesPoolEntry>(), new int[] { 0 }, 10, false, Seq(0.0));
				return p1.Selected.Count == 0 && p2.Selected.Count == 0 && p3.Selected.Count == 0;
			});
			Test("pool base must exist in wave plan", delegate
			{
				EliteWavesPoolEntry pail = Entry(10, (int)ZombieType.ZOMBIE_PAIL, 1);
				EliteWavesWavePlan p = EliteWavesSystem1.PlanWave(new List<EliteWavesPoolEntry> { pail }, new int[] { 0, 0, 0 }, 99, false, Seq(0.0));
				return p.Selected.Count == 0 && p.Spent == 0 && p.Remaining == 99;
			});
			Test("normal selection respects points and base count cap", delegate
			{
				EliteWavesPoolEntry a = Entry(1, 0, 2);
				EliteWavesPoolEntry b = Entry(2, 0, 3);
				List<EliteWavesPoolEntry> pool = new List<EliteWavesPoolEntry> { a, b };
				EliteWavesWavePlan p = EliteWavesSystem1.PlanWave(pool, new int[] { 0, 0, 0 }, 4, false, Seq(0.0));
				EliteWavesWavePlan q = EliteWavesSystem1.PlanWave(pool, new int[] { 0, 0, 0 }, 5, false, Seq(0.0));
				return p.Selected.Count == 2 && p.Spent == 4 && p.Remaining == 0 && !p.Overdraw
					&& q.Selected.Count == 2 && q.Spent == 4 && q.Remaining == 1 && !q.Overdraw
					&& p.Pending[0].Count == 2;
			});
			Test("system1 weighted selection skips non-matching or over-budget entries", delegate
			{
				EliteWavesPoolEntry a = Entry(1, 0, 2);
				EliteWavesPoolEntry b = Entry(2, 4, 1);
				EliteWavesWavePlan p = EliteWavesSystem1.PlanWave(new List<EliteWavesPoolEntry> { a, b }, new int[] { 0, 0 }, 2, false, Seq(0.9, 0.1));
				return p.Selected.Count == 1 && p.Selected[0].ArchetypeId == 1 && p.Spent == 2 && p.Remaining == 0;
			});
			Test("system1 weighted pick uses registered ZombieWeight directly (not divided by elite points)", delegate
			{
				// 权重3000与1000，总4000；roll=0.8(3200)应选id2。若错误按/ElitePoints则id1权重3000/id2权重500，会选到id1。
				List<EliteWavesPoolEntry> pool = new List<EliteWavesPoolEntry> { Entry(1, 0, 1, 3000), Entry(2, 0, 2, 1000) };
				EliteWavesWavePlan p = EliteWavesSystem1.PlanWave(pool, new int[] { 0, 0, 0 }, 4, false, Seq(0.8));
				return p.Selected.Count == 2 && p.Selected[0].ArchetypeId == 2 && p.Selected[1].ArchetypeId == 2 && p.Spent == 4 && p.Remaining == 0 && !p.Overdraw;
			});
			Test("system1 ignores zero or negative weight entries", delegate
			{
				List<EliteWavesPoolEntry> pool = new List<EliteWavesPoolEntry> { Entry(1, 0, 1, 0), Entry(2, 0, 1, -5), Entry(3, 0, 1, 1000) };
				EliteWavesWavePlan p = EliteWavesSystem1.PlanWave(pool, new int[] { 0, 0 }, 2, false, Seq(0.0));
				return p.Selected.Count == 2 && p.Selected[0].ArchetypeId == 3 && p.Selected[1].ArchetypeId == 3;
			});
			Test("unlimited overdraw selects once, stops immediately and does not deduct remaining", delegate
			{
				EliteWavesPoolEntry a = Entry(1, 0, 5);
				EliteWavesWavePlan p = EliteWavesSystem1.PlanWave(new List<EliteWavesPoolEntry> { a }, new int[] { 0, 0, 0, 0 }, 1, true, Seq(0.0));
				EliteWavesWavePlan q = EliteWavesSystem1.PlanWave(new List<EliteWavesPoolEntry> { a }, new int[] { 0, 0, 0, 0 }, 1, false, Seq(0.0));
				return p.Selected.Count == 1 && p.Spent == 5 && p.Remaining == 1 && p.Overdraw && p.Pending[0].Count == 1
					&& q.Selected.Count == 0 && q.Spent == 0 && q.Remaining == 1 && !q.Overdraw;
			});
			Test("zero-point elites are free and repeat up to base plan count", delegate
			{
				EliteWavesPoolEntry z = Entry(1, 0, 0);
				EliteWavesWavePlan p = EliteWavesSystem1.PlanWave(new List<EliteWavesPoolEntry> { z }, new int[] { 0, 0 }, 0, false, Seq(0.0));
				return p.Selected.Count == 2 && p.Spent == 0 && p.Remaining == 0 && p.Pending[0].Count == 2;
			});
			Test("row balancing fills each lowest row evenly", delegate
			{
				EliteWavesPoolEntry a = Entry(1, 0, 1);
				EliteWavesWavePlan p = EliteWavesSystem1.PlanWave(new List<EliteWavesPoolEntry> { a }, new int[] { 0, 0, 0, 0, 0 }, 5, false, Seq(0.0));
				int[] rows = new int[5];
				for (int r = 0; r < 5; r++)
				{
					EliteWavesPoolEntry e;
					if (!EliteWavesSystem1.TryTakeForRow(p.Pending, 0, r, rows, out e)) return false;
					rows[r] += e.ElitePoints;
				}
				return rows[0] == 1 && rows[1] == 1 && rows[2] == 1 && rows[3] == 1 && rows[4] == 1 && p.Pending.Count == 0;
			});
			Test("row balancing defers when only non-lowest rows spawn and discards leftovers", delegate
			{
				EliteWavesPoolEntry a = Entry(1, 0, 2);
				EliteWavesWavePlan p = EliteWavesSystem1.PlanWave(new List<EliteWavesPoolEntry> { a }, new int[] { 0, 0, 0, 0 }, 4, false, Seq(0.0));
				int[] rows = new int[5];
				bool first = EliteWavesSystem1.TryTakeForRow(p.Pending, 0, 0, rows, out EliteWavesPoolEntry e1);
				if (first) rows[0] += e1.ElitePoints;
				bool second = EliteWavesSystem1.TryTakeForRow(p.Pending, 0, 0, rows, out EliteWavesPoolEntry e2);
				bool third = EliteWavesSystem1.TryTakeForRow(p.Pending, 0, 0, rows, out EliteWavesPoolEntry e3);
				int count, points;
				EliteWavesSystem1.CountPending(p.Pending, out count, out points);
				return first && !second && !third && rows[0] == 2 && count == 1 && points == 2;
			});
			Test("row balancing allows tied lowest rows", delegate
			{
				int[] rows = new int[] { 3, 1, 1, 4, 2 };
				return EliteWavesSystem1.IsLowestRow(rows, 1) && EliteWavesSystem1.IsLowestRow(rows, 2)
					&& !EliteWavesSystem1.IsLowestRow(rows, 0) && !EliteWavesSystem1.IsLowestRow(rows, 3)
					&& !EliteWavesSystem1.IsLowestRow(rows, -1) && !EliteWavesSystem1.IsLowestRow(rows, 5);
			});
			Test("system1 row eligibility filter skips to an eligible queued elite and preserves skipped entries", delegate
			{
				EliteWavesWavePlan p = new EliteWavesWavePlan();
				EliteWavesPoolEntry first = Entry(1, 0, 1);
				EliteWavesPoolEntry second = Entry(2, 0, 1);
				p.Pending[0] = new Queue<EliteWavesPoolEntry>(new[] { first, second });
				int[] rows = new int[5];
				Func<EliteWavesPoolEntry, bool> onlySecond = delegate(EliteWavesPoolEntry e) { return e.ArchetypeId == 2; };
				EliteWavesPoolEntry picked;
				bool tookSecond = EliteWavesSystem1.TryTakeForRow(p.Pending, 0, 0, rows, out picked, onlySecond);
				if (tookSecond) rows[0] += picked.ElitePoints;
				EliteWavesPoolEntry noMore;
				bool noEligible = EliteWavesSystem1.TryTakeForRow(p.Pending, 0, 1, rows, out noMore, onlySecond);
				EliteWavesPoolEntry remaining;
				bool tookFirst = EliteWavesSystem1.TryTakeForRow(p.Pending, 0, 1, rows, out remaining, null);
				return tookSecond && picked.ArchetypeId == 2 && !noEligible && noMore == null && tookFirst && remaining.ArchetypeId == 1 && p.Pending.Count == 0;
			});
			Test("filtered queue consumes repeated references one slot at a time", delegate
			{
				var plan = new EliteWavesWavePlan();
				var entry = Entry(1, 0, 3);
				var other = Entry(2, 0, 1);
				plan.Pending[0] = new Queue<EliteWavesPoolEntry>(new[] { entry, other, entry, entry, other, entry, entry });
				int[] rows = new int[5];
				for (int i = 0; i < rows.Length; i++)
					if (!EliteWavesSystem1.TryTakeForRow(plan.Pending, 0, i, rows, out var picked, e => e == entry)
						|| picked != entry || plan.Pending[0].Count != 6 - i) return false;
				return plan.Pending[0].Dequeue() == other && plan.Pending[0].Dequeue() == other;
			});
			Test("sixth row and lowest eligible row ignore unusable lanes, old saves resize safely", delegate
			{
				var oldRows = new Newtonsoft.Json.Linq.JArray(0, 1, 2, 3, 4);
				int[] rows = EliteWavesMod.RestoreRowPoints(6, oldRows);
				if (rows.Length != 6 || rows[4] != 4 || rows[5] != 0 || EliteWavesMod.RestoreRowPoints(3, oldRows)[2] != 2) return false;
				rows[5] = 2;
				var plan = new EliteWavesWavePlan();
				var entry = Entry(1, 0, 1);
				plan.Pending[0] = new Queue<EliteWavesPoolEntry>(new[] { entry });
				return !EliteWavesSystem1.TryTakeForRow(plan.Pending, 0, 5, rows, out _, null, (e, r) => r >= 1)
					&& EliteWavesSystem1.TryTakeForRow(plan.Pending, 0, 5, rows, out var picked, null, (e, r) => r >= 3)
					&& picked == entry && plan.Pending.Count == 0;
			});
			Test("post-spawn handlers and elite conversion share one budget", delegate
			{
				var ctx = new EliteWavesPostSpawnContext { SystemKind = 1, RemainingBudget = 5 };
				int first = -1, second = -1;
				int spent = EliteWavesPostSpawnHooks.InvokeSnapshot(ctx, new Func<object, int>[] {
					c => { first = ctx.RemainingBudget; return 4; }, c => { second = ctx.RemainingBudget; return 3; } });
				if (first != 5 || second != 1 || spent != 5 || ctx.RemainingBudget != 0) return false;
				var plan = new EliteWavesWavePlan();
				var entry = Entry(1, 0, 2);
				if (plan.CanAfford(entry, second) || !plan.CanAfford(entry, 2)) return false;
				plan.Unlimited = true;
				return plan.CanAfford(entry, 0);
			});
			Test("post-spawn zombie-point spending is isolated from elite budget and ignored by system2", delegate
			{
				var ctx = new EliteWavesPostSpawnContext { SystemKind = 1, RemainingBudget = 5, RemainingZombieBudget = 10 };
				int firstZ = -1, secondZ = -1;
				int spent = EliteWavesPostSpawnHooks.InvokeSnapshot(ctx, new Func<object, int>[] {
					c => { firstZ = ctx.RemainingZombieBudget; ctx.ZombiePointsSpent = 7; return 0; },
					c => { secondZ = ctx.RemainingZombieBudget; ctx.ZombiePointsSpent = 6; return 2; } });
				if (firstZ != 10 || secondZ != 3 || spent != 2 || ctx.RemainingBudget != 3 || ctx.RemainingZombieBudget != 0 || ctx.ZombiePointsSpent != 10) return false;
				var ctx2 = new EliteWavesPostSpawnContext { SystemKind = 2, RemainingBudget = 5, RemainingZombieBudget = 10 };
				EliteWavesPostSpawnHooks.InvokeSnapshot(ctx2, new Func<object, int>[] { c => { ctx2.ZombiePointsSpent = 7; return 2; } });
				return ctx2.RemainingBudget == 5 && ctx2.RemainingZombieBudget == 10 && ctx2.ZombiePointsSpent == 0;
			});
			Test("system2 chance threshold is exactly 1/N", delegate
			{
				return EliteWavesSystem2.RollElite(5, Seq(0.0)) && EliteWavesSystem2.RollElite(5, Seq(0.199999))
					&& !EliteWavesSystem2.RollElite(5, Seq(0.2)) && !EliteWavesSystem2.RollElite(5, Seq(0.999999))
					&& !EliteWavesSystem2.RollElite(0, Seq(0.0));
			});
			Test("system2 weighted pick uses 1/points weights", delegate
			{
				List<EliteWavesPoolEntry> pool = new List<EliteWavesPoolEntry> { Entry(1, 0, 1), Entry(2, 0, 2), Entry(4, 0, 4) };
				EliteWavesPoolEntry a = EliteWavesSystem2.PickWeighted(pool, Seq(0.0));
				EliteWavesPoolEntry b = EliteWavesSystem2.PickWeighted(pool, Seq(0.6));
				EliteWavesPoolEntry c = EliteWavesSystem2.PickWeighted(pool, Seq(0.9));
				return a.ArchetypeId == 1 && b.ArchetypeId == 2 && c.ArchetypeId == 4;
			});
			Test("system2 weighted pick uses registered fixed weight / elite points", delegate
			{
				// 权重：3000/1=3000, 1000/2=500, 2000/4=500；总4000，边界3000与3500。
				List<EliteWavesPoolEntry> pool = new List<EliteWavesPoolEntry> { Entry(1, 0, 1, 3000), Entry(2, 0, 2, 1000), Entry(4, 0, 4, 2000) };
				EliteWavesPoolEntry a = EliteWavesSystem2.PickWeighted(pool, Seq(0.70));
				EliteWavesPoolEntry b = EliteWavesSystem2.PickWeighted(pool, Seq(0.80));
				EliteWavesPoolEntry c = EliteWavesSystem2.PickWeighted(pool, Seq(0.95));
				return a.ArchetypeId == 1 && b.ArchetypeId == 2 && c.ArchetypeId == 4;
			});
			Test("system2 zero-point weight is 1", delegate
			{
				List<EliteWavesPoolEntry> pool = new List<EliteWavesPoolEntry> { Entry(0, 0, 0), Entry(1, 0, 1) };
				EliteWavesPoolEntry first = EliteWavesSystem2.PickWeighted(pool, Seq(0.3));
				EliteWavesPoolEntry second = EliteWavesSystem2.PickWeighted(pool, Seq(0.6));
				return first.ArchetypeId == 0 && second.ArchetypeId == 1;
			});
			Test("system2 requires matching base and only rolls when candidates exist", delegate
			{
				List<EliteWavesPoolEntry> pool = new List<EliteWavesPoolEntry> { Entry(1, 0, 1) };
				EliteWavesPoolEntry hit;
				bool matched = EliteWavesSystem2.TryPickForType(pool, 0, 5, Seq(0.1, 0.0), out hit);
				EliteWavesPoolEntry miss;
				bool wrongBase = EliteWavesSystem2.TryPickForType(pool, 4, 5, Seq(0.0, 0.0), out miss);
				bool lowChance = EliteWavesSystem2.TryPickForType(pool, 0, 5, Seq(0.8, 0.0), out miss);
				return matched && hit.ArchetypeId == 1 && !wrongBase && !lowChance;
			});
			Test("system2 row eligibility filter is applied before rolling and before consuming random numbers", delegate
			{
				List<EliteWavesPoolEntry> pool = new List<EliteWavesPoolEntry> { Entry(1, 0, 1), Entry(2, 0, 1) };
				EliteWavesPoolEntry chosen;
				bool picked = EliteWavesSystem2.TryPickForType(pool, 0, 1, Seq(0.0), out chosen, delegate(EliteWavesPoolEntry e) { return e.ArchetypeId == 2; });
				EliteWavesPoolEntry none;
				bool rejected = EliteWavesSystem2.TryPickForType(pool, 0, 1, Seq(0.0), out none, delegate(EliteWavesPoolEntry e) { return false; });
				return picked && chosen.ArchetypeId == 2 && !rejected && none == null;
			});
			Test("system2 forced elite pick ignores 1/N chance and still respects base/eligibility", delegate
			{
				List<EliteWavesPoolEntry> pool = new List<EliteWavesPoolEntry> { Entry(1, 0, 1), Entry(2, 0, 2), Entry(3, 4, 1) };
				EliteWavesPoolEntry forced;
				bool picked = EliteWavesSystem2.TryPickForTypeForced(pool, 0, Seq(0.999999), out forced,
					delegate(EliteWavesPoolEntry e) { return e.ArchetypeId == 2; }, 0);
				EliteWavesPoolEntry wrong;
				bool wrongBase = EliteWavesSystem2.TryPickForTypeForced(pool, 9, Seq(0.0), out wrong, null, 0);
				EliteWavesPoolEntry rejected;
				bool noneEligible = EliteWavesSystem2.TryPickForTypeForced(pool, 0, Seq(0.0), out rejected,
					delegate(EliteWavesPoolEntry e) { return false; }, 0);
				return picked && forced != null && forced.ArchetypeId == 2 && !wrongBase && wrong == null && !noneEligible && rejected == null;
			});
			Test("config matcher supports adventure/gamemode/custom AND and union", delegate
			{
				string json = "{\"defaultAllowed\":[\"d\"],\"rules\":[{\"adventure\":[1,2],\"allowed\":[\"a\",\"b\"]},{\"gamemode\":[\"GAMEMODE_SCARY_POTTER_1\"],\"allowed\":[\"b\",\"c\"]},{\"customLevelId\":\"my.level\",\"allowed\":[\"x\"]},{\"adventure\":[1],\"gamemode\":[\"GAMEMODE_ADVENTURE\"],\"allowed\":[\"both\"]}]}";
				EliteWavesConfig cfg = EliteWavesConfig.Parse(json, out string err);
				if (cfg == null) return false;
				string[] a = cfg.MatchAllowedIds((int)GameMode.GAMEMODE_ADVENTURE, 1, "my.level");
				string[] b = cfg.MatchAllowedIds((int)GameMode.GAMEMODE_ADVENTURE, 3, null);
				string[] c = cfg.MatchAllowedIds((int)GameMode.GAMEMODE_SCARY_POTTER_1, 0, null);
				string[] d = cfg.MatchAllowedIds((int)GameMode.GAMEMODE_QUICKPLAY_10, 2, null);
				return a.Length == 4 && a[0] == "a" && a[1] == "b" && a[2] == "x" && a[3] == "both"
					&& b.Length == 1 && b[0] == "d" && c.Length == 2 && c[0] == "b" && c[1] == "c"
					&& d.Length == 2 && d[0] == "a" && d[1] == "b";
			});
			Test("invalid config is rejected as a whole", delegate
			{
				EliteWavesConfig c1 = EliteWavesConfig.Parse("{\"unknown\":1}", out string e1);
				EliteWavesConfig c2 = EliteWavesConfig.Parse("{\"rules\":[{\"gamemode\":[\"NO_SUCH_MODE\"],\"allowed\":[]}]}", out string e2);
				EliteWavesConfig c3 = EliteWavesConfig.Parse("{\"rules\":[{\"adventure\":[0],\"allowed\":[]}]}", out string e3);
				EliteWavesConfig c4 = EliteWavesConfig.Parse("{\"rules\":[{\"allowed\":[]}]}", out string e4);
				EliteWavesConfig c5 = EliteWavesConfig.Parse("{\"defaultAllowed\":\"x\"}", out string e5);
				return c1 == null && c2 == null && c3 == null && c4 == null && c5 == null && e1 != null && e2 != null && e3 != null && e4 != null && e5 != null;
			});
			Test("effective system: IZ disabled, wave-less uses system2", delegate
			{
				return EliteWavesMod.ResolveEffectiveSystem((int)GameMode.GAMEMODE_PUZZLE_I_ZOMBIE_1, 20, 0) == EliteWavesEffective.Disabled
					&& EliteWavesMod.ResolveEffectiveSystem((int)GameMode.GAMEMODE_PUZZLE_I_ZOMBIE_ENDLESS, 20, 0) == EliteWavesEffective.Disabled
					&& EliteWavesMod.ResolveEffectiveSystem((int)GameMode.GAMEMODE_SCARY_POTTER_1, 0, 0) == EliteWavesEffective.System2
					&& EliteWavesMod.ResolveEffectiveSystem((int)GameMode.GAMEMODE_ADVENTURE, 8, 0) == EliteWavesEffective.System1
					&& EliteWavesMod.ResolveEffectiveSystem((int)GameMode.GAMEMODE_ADVENTURE, 8, 1) == EliteWavesEffective.System2;
			});
			Test("code API registers contextual rules, defaults and cleans up by owner", delegate
			{
				EliteWaveSpawnRule rule = EliteWavesApi.RegisterRule("selftest.rule", new[] { "alpha", "beta", "alpha" },
					adventure: new[] { 1, 2 }, customLevelIds: new[] { "my.level" });
				EliteWavesApi.RegisterAllowed("gamma", gameModes: new[] { "GAMEMODE_CHALLENGE_BEGHOULED" });
				EliteWavesApi.RegisterDefaultAllowed("fallback_a", "fallback_b");
				bool matched;
				string[] a = EliteWavesApi.GetAllowedIdsForContext((int)GameMode.GAMEMODE_ADVENTURE, 1, "my.level", out matched);
				string[] b = EliteWavesApi.GetAllowedIdsForContext((int)GameMode.GAMEMODE_CHALLENGE_BEGHOULED, 9, null, out bool matchedB);
				string[] c = EliteWavesApi.GetAllowedIdsForContext((int)GameMode.GAMEMODE_ADVENTURE, 3, "other.level", out bool matchedC);
				string[] defaults = EliteWavesApi.GetDefaultAllowedIds();
				bool threw = false;
				try { EliteWavesApi.RegisterAllowed("bad_no_filter"); }
				catch (ArgumentException) { threw = true; }
				int removed = EliteWavesApi.RemoveByOwner(rule.OwnerId);
				string[] after = EliteWavesApi.GetDefaultAllowedIds();
				bool ruleGone = true;
				foreach (EliteWaveSpawnRule remaining in EliteWavesApi.GetRules())
					if (remaining.OwnerId == rule.OwnerId) ruleGone = false;
				return matched && a.Length == 2 && a[0] == "alpha" && a[1] == "beta"
					&& matchedB && b.Length == 1 && b[0] == "gamma"
					&& !matchedC && c.Length == 0
					&& Array.IndexOf(defaults, "fallback_a") >= 0 && Array.IndexOf(defaults, "fallback_b") >= 0
					&& threw && removed == 4 && Array.IndexOf(after, "fallback_a") < 0 && Array.IndexOf(after, "fallback_b") < 0 && ruleGone;
			});
			Test("custom-parent elites never consume vanilla base slots sharing the same base ZombieType (system1)", delegate
			{
				// 模拟 elite.snow_pea.door：ParentArchetypeId=new.snow_pea(id=101)，底模 BaseZombieType=0，ElitePoints=1
				EliteWavesPoolEntry childElite = Entry(11, 0, 1);
				childElite.BaseArchetypeId = 101;
				EliteWavesPoolEntry vanillaElite = Entry(12, 0, 1);
				List<EliteWavesPoolEntry> pool = new List<EliteWavesPoolEntry> { childElite, vanillaElite };
				// 只有原版普通僵尸槽位（键 0）时：子精英绝不可入选
				EliteWavesWavePlan onlyVanilla = EliteWavesSystem1.PlanWave(new List<EliteWavesPoolEntry> { childElite }, new int[] { 0, 0, 0 }, 99, false, Seq(0.0));
				// 混合槽位：普通槽键 0 两只，自定义 new.snow_pea 槽键 -101 两只
				EliteWavesWavePlan mixed = EliteWavesSystem1.PlanWave(pool, new int[] { 0, -101, 0, -101 }, 99, false, Seq(0.0, 0.5, 0.0, 0.5));
				bool separated = mixed.Pending.ContainsKey(0) && mixed.Pending.ContainsKey(-101)
					&& mixed.Pending[0].Count == 2 && mixed.Pending[-101].Count == 2;
				EliteWavesPoolEntry takenVanilla, takenCustom;
				bool tv = EliteWavesSystem1.TryTakeForRow(mixed.Pending, 0, 0, new int[5], out takenVanilla);
				bool tc = EliteWavesSystem1.TryTakeForRow(mixed.Pending, -101, 0, new int[5], out takenCustom);
				return onlyVanilla.Selected.Count == 0 && onlyVanilla.Spent == 0 && separated && tv && tc
					&& takenVanilla.ArchetypeId == 12 && takenCustom.ArchetypeId == 11;
			});
			Test("system2 matches elites by custom root archetype identity, not just body ZombieType", delegate
			{
				EliteWavesPoolEntry childElite = Entry(11, 0, 1);
				childElite.BaseArchetypeId = 101;
				EliteWavesPoolEntry vanillaElite = Entry(12, 0, 1);
				List<EliteWavesPoolEntry> pool = new List<EliteWavesPoolEntry> { childElite, vanillaElite };
				EliteWavesPoolEntry onVanilla, onCustom;
				bool hitVanilla = EliteWavesSystem2.TryPickForType(pool, 0, 1, Seq(0.0), out onVanilla, 0);
				bool hitCustom = EliteWavesSystem2.TryPickForType(pool, 0, 1, Seq(0.0), out onCustom, 101);
				bool vanillaToCustomOnly = EliteWavesSystem2.CandidatesForBase(pool, 0, 0).TrueForAll(e => e.BaseArchetypeId == 0)
					&& EliteWavesSystem2.CandidatesForBase(pool, 0, 101).TrueForAll(e => e.BaseArchetypeId == 101);
				return hitVanilla && onVanilla.ArchetypeId == 12 && hitCustom && onCustom.ArchetypeId == 11 && vanillaToCustomOnly;
			});
			Test("cutscene preview (-2) and UI (-3) zombies use ModWaveApi and skip post-spawn hooks only", delegate
			{
				Type zt = typeof(ModContentRegistry).Assembly.GetType("Lawn.Zombie", false);
				if (zt == null) return false;
				var fld = zt.GetField("mFromWave", System.Reflection.BindingFlags.Public | System.Reflection.BindingFlags.Instance);
				if (fld == null) return false;
				object cut = System.Runtime.Serialization.FormatterServices.GetUninitializedObject(zt); fld.SetValue(cut, -2);
				object ui = System.Runtime.Serialization.FormatterServices.GetUninitializedObject(zt); fld.SetValue(ui, -3);
				object real = System.Runtime.Serialization.FormatterServices.GetUninitializedObject(zt); fld.SetValue(real, 0);
				object debugZ = System.Runtime.Serialization.FormatterServices.GetUninitializedObject(zt); fld.SetValue(debugZ, -1);
				// 预览/UI 僵尸属于非实战（不跑 PostSpawnHooks），但不跳过精英转化（转化在 OnZombieAdded 预览分支执行）
				return ModWaveApi.IsNonGameplayZombie(cut) && ModWaveApi.IsNonGameplayZombie(ui)
					&& !ModWaveApi.IsNonGameplayZombie(real) && !ModWaveApi.IsNonGameplayZombie(debugZ)
					&& !EliteWavesMod.ShouldRunPostSpawnHooks(cut) && !EliteWavesMod.ShouldRunPostSpawnHooks(ui)
					&& EliteWavesMod.ShouldRunPostSpawnHooks(real) && EliteWavesMod.ShouldRunPostSpawnHooks(debugZ);
			});
			EliteWavesLog.Info("算法自检结果: " + (sFailed == 0 ? "PASS" : "FAIL") + " (" + sPassed + " passed, " + sFailed + " failed)");
		}

		private static void Test(string theName, Func<bool> theTest)
		{
			try
			{
				if (theTest())
				{
					sPassed++;
				}
				else
				{
					sFailed++;
					EliteWavesLog.Error("算法自检失败: " + theName);
				}
			}
			catch (Exception ex)
			{
				sFailed++;
				EliteWavesLog.Error("算法自检异常: " + theName + " -> " + ex.Message);
			}
		}

		private static EliteWavesPoolEntry Entry(int id, int baseType, int points)
		{
			return Entry(id, baseType, points, 1000);
		}

		private static EliteWavesPoolEntry Entry(int id, int baseType, int points, int weight)
		{
			EliteWavesPoolEntry e = new EliteWavesPoolEntry();
			e.Id = "test." + id;
			e.ArchetypeId = id;
			e.BaseZombieType = baseType;
			e.ElitePoints = points;
			e.Weight = weight;
			return e;
		}

		private static Func<double> Seq(params double[] theValues)
		{
			int index = 0;
			return delegate
			{
				if (theValues.Length == 0) return 0.0;
				double v = theValues[index % theValues.Length];
				index++;
				return v;
			};
		}
	}
}
