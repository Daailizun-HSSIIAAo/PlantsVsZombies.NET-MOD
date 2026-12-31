// ============================================================================
// ModRng / ModScheduler / ModState 引擎侧自检（--mod-verify 调用）。
// 使用未初始化棋盘对象 + 真实 MOD 存档段往返，不依赖游戏窗口或完整原版存档。
// 所有自检使用独立 owner，结束时统一清理注册表/运行时/保留键，不留下常驻注册。
// ============================================================================
using System;
using System.Collections.Generic;
using System.Globalization;
using System.Runtime.Serialization;
using System.Text;
using Sexy;

namespace Lawn.Modding
{
	internal sealed class ModSimulationTestState
	{
		public int Value;
	}

	internal static class ModSimulationSelfTest
	{
		private const string OwnerRngA = "sim_rng_a";
		private const string OwnerRngB = "sim_rng_b";
		private const string OwnerSchedA = "sim_sched_a";
		private const string OwnerSchedB = "sim_sched_b";
		private const string OwnerStateA = "sim_state_a";
		private const string OwnerStateB = "sim_state_b";
		private const string OwnerStateMig = "sim_state_mig";

		private static readonly string[] sOwners = new string[] { OwnerRngA, OwnerRngB, OwnerSchedA, OwnerSchedB, OwnerStateA, OwnerStateB, OwnerStateMig };

		internal static bool Run(StringBuilder theReport)
		{
			int passed = 0, failed = 0;
			List<string> errors = new List<string>();
			List<Board> boards = new List<Board>();
			Action<string, bool> check = delegate(string name, bool cond)
			{
				if (cond) passed++;
				else { failed++; errors.Add(name); ModSimulationRuntime.Log("自检失败: " + name); }
			};
			Func<Board> newBoard = delegate
			{
				Board b = NewBoard();
				boards.Add(b);
				return b;
			};
			try
			{
				// ============================================================
				// 1) ModRng：确定性、跨棋盘/流/owner 隔离、范围、状态存取
				// ============================================================
				Board r1 = newBoard(); r1.mBoardRandSeed = 123456;
				Board r2 = newBoard(); r2.mBoardRandSeed = 123456;
				Board r3 = newBoard(); r3.mBoardRandSeed = 654321;
				int[] seq1 = new int[8];
				int[] seq2 = new int[8];
				int[] other1 = new int[4];
				int[] other2 = new int[4];
				int[] seedOther = new int[8];
				using (As(OwnerRngA))
				{
					for (int i = 0; i < seq1.Length; i++) seq1[i] = ModRng.NextInt(r1, "loot", 1000000);
					for (int i = 0; i < seq2.Length; i++) seq2[i] = ModRng.NextInt(r2, "loot", 1000000); // 第二块棋盘并行同种子
					for (int i = 0; i < other1.Length; i++) other1[i] = ModRng.NextInt(r1, "other", 1000000); // 在 r1 上画不同流
					for (int i = 0; i < other2.Length; i++) other2[i] = ModRng.NextInt(r3, "other", 1000000); // r3 不同种子，不应相同
					for (int i = 0; i < seedOther.Length; i++) seedOther[i] = ModRng.NextInt(r3, "loot", 1000000);
				}
				check("RNG 同种子/owner/stream 跨棋盘序列一致", SameInts(seq1, seq2));
				check("RNG 不同棋盘种子序列不同", !SameInts(seq1, seedOther));
				check("RNG 不同 stream 独立且序列不同", !SameInts(Slice(seq1, other1.Length), other1) && !SameInts(other1, other2));
				// 从 r1 的 "other" 继续画应与 r2 上 fresh 的 "other"（同种子、未受 "loot" 影响）一致。
				int[] otherFresh = new int[4];
				using (As(OwnerRngA))
				{
					for (int i = 0; i < otherFresh.Length; i++) otherFresh[i] = ModRng.NextInt(r2, "other", 1000000);
				}
				check("RNG 抽取一个流不扰动另一个流", SameInts(other1, otherFresh));

				Board rOwner = newBoard(); rOwner.mBoardRandSeed = 123456;
				int[] ownerB = new int[8];
				using (As(OwnerRngB))
				{
					for (int i = 0; i < ownerB.Length; i++) ownerB[i] = ModRng.NextInt(rOwner, "loot", 1000000);
				}
				check("RNG owner 隔离（同棋盘同 stream 不同 owner 序列不同）", !SameInts(seq1, ownerB));

				Board rRange = newBoard(); rRange.mBoardRandSeed = 98765;
				using (As(OwnerRngA))
				{
					bool bounded = true, floatsOk = true, floatRangeOk = true, intRangeOk = true, wideRangeOk = true;
					for (int i = 0; i < 300; i++)
					{
						int v = ModRng.NextInt(rRange, "range", 7);
						if (v < 0 || v >= 7) bounded = false;
						int v2 = ModRng.NextInt(rRange, "range", -5, 5);
						if (v2 < -5 || v2 >= 5) intRangeOk = false;
						int wide = ModRng.NextInt(rRange, "range", -2000000000, 2000000000);
						if (wide < -2000000000 || wide >= 2000000000) wideRangeOk = false;
						float f = ModRng.NextFloat(rRange, "range");
						if (!(f >= 0f && f < 1f)) floatsOk = false;
						float f2 = ModRng.NextFloat(rRange, "range", -2.5f, 3.5f);
						if (!(f2 >= -2.5f && f2 < 3.5f)) floatRangeOk = false;
					}
					check("RNG NextInt 上下界（含超 int 范围宽度区间）", bounded && intRangeOk && wideRangeOk);
					check("RNG NextFloat 上下界", floatsOk && floatRangeOk);
					check("RNG 非法上界安全返回 0/min", ModRng.NextInt(rRange, "range", 0) == 0 && ModRng.NextInt(rRange, "range", 5, 5) == 5 && ModRng.NextInt(rRange, "range", 8, 3) == 8);
					check("RNG 非法棋盘安全返回", ModRng.NextInt(null, "range", 10) == 0 && ModRng.GetState(null, "range") == null && !ModRng.SetState(null, "range", "r1:0000000000000001") && !ModRng.Chance(null, "range", 0.5f));

					// Chance 0/1 短路且不推进流；0.5 能产生两种结果。
					string beforeChance = ModRng.GetState(rRange, "chance");
					bool alwaysFalse = true, alwaysTrue = true;
					for (int i = 0; i < 20; i++)
					{
						if (ModRng.Chance(rRange, "chance", 0f)) alwaysFalse = false;
						if (!ModRng.Chance(rRange, "chance", 1f)) alwaysTrue = false;
					}
					string afterChance = ModRng.GetState(rRange, "chance");
					bool sawTrue = false, sawFalse = false;
					for (int i = 0; i < 200; i++)
					{
						if (ModRng.Chance(rRange, "chance", 0.5f)) sawTrue = true; else sawFalse = true;
						if (ModRng.NextBool(rRange, "chance", 0.5f)) sawTrue = true; else sawFalse = true;
					}
					check("RNG Chance 0/1 恒假/恒真且不推进流", alwaysFalse && alwaysTrue && beforeChance == afterChance);
					check("RNG Chance/NextBool 0.5 产生两种结果", sawTrue && sawFalse);
				}

				// Shuffle：同种子同结果、仍是同一多重集合。
				Board rShuf1 = newBoard(); rShuf1.mBoardRandSeed = 555;
				Board rShuf2 = newBoard(); rShuf2.mBoardRandSeed = 555;
				List<int> list1 = new List<int>(); List<int> list2 = new List<int>();
				for (int i = 0; i < 12; i++) { list1.Add(i); list2.Add(i); }
				using (As(OwnerRngA))
				{
					ModRng.Shuffle(rShuf1, "shuffle", list1);
					ModRng.Shuffle(rShuf2, "shuffle", list2);
				}
				bool permutation = list1.Count == 12;
				bool[] seen = new bool[12];
				for (int i = 0; i < list1.Count; i++)
				{
					if (list1[i] < 0 || list1[i] >= 12 || seen[list1[i]]) { permutation = false; break; }
					seen[list1[i]] = true;
				}
				check("RNG Shuffle 确定性且保持元素集合", permutation && SameInts(list1.ToArray(), list2.ToArray()) && !SameInts(list1.ToArray(), new int[] { 0, 1, 2, 3, 4, 5, 6, 7, 8, 9, 10, 11 }));

				// 状态序列化/恢复/移除/重置。
				Board rState = newBoard(); rState.mBoardRandSeed = 2026;
				using (As(OwnerRngA))
				{
					check("RNG 未使用流无状态", ModRng.GetState(rState, "save") == null && !ModRng.HasStream(rState, "save"));
					for (int i = 0; i < 7; i++) ModRng.NextInt(rState, "save", 1000);
					string savedState = ModRng.GetState(rState, "save");
					int[] expected = new int[5];
					for (int i = 0; i < expected.Length; i++) expected[i] = ModRng.NextInt(rState, "save", 1000);
					bool setOk = ModRng.SetState(rState, "save", savedState);
					int[] actual = new int[5];
					for (int i = 0; i < actual.Length; i++) actual[i] = ModRng.NextInt(rState, "save", 1000);
					check("RNG GetState/SetState 精确恢复后续序列", savedState != null && setOk && SameInts(expected, actual));
					check("RNG SetState 非法状态安全失败", !ModRng.SetState(rState, "save", "bad-state") && ModRng.GetState(rState, "save") != null);
					check("RNG RemoveStream/ResetStream 回到初始种子", ModRng.RemoveStream(rState, "save") && !ModRng.HasStream(rState, "save") && ModRng.GetState(rState, "save") == null);
					int firstAfterReset = ModRng.NextInt(rState, "save", 1000);
					ModRng.ResetStream(rState, "save");
					int firstAfterReset2 = ModRng.NextInt(rState, "save", 1000);
					check("RNG ResetStream 后重新从派生种子开始", firstAfterReset == firstAfterReset2);
				}

				// 热重载保留流状态；彻底卸载清除流与快照并回到初始派生种子。
				Board rHot = newBoard(); rHot.mBoardRandSeed = 778899;
				string hotState;
				int[] hotExpected = new int[5];
				using (As(OwnerRngA))
				{
					for (int i = 0; i < 3; i++) ModRng.NextInt(rHot, "hot", 100000);
					hotState = ModRng.GetState(rHot, "hot");
					Board rHotRef = newBoard(); rHotRef.mBoardRandSeed = 778899;
					ModRng.SetState(rHotRef, "hot", hotState);
					for (int i = 0; i < hotExpected.Length; i++) hotExpected[i] = ModRng.NextInt(rHotRef, "hot", 100000);
				}
				ModLoader.CleanupOwnerRuntime(OwnerRngA, null, null, true);
				string hotStateAfter;
				int[] hotActual = new int[5];
				using (As(OwnerRngA))
				{
					hotStateAfter = ModRng.GetState(rHot, "hot");
					for (int i = 0; i < hotActual.Length; i++) hotActual[i] = ModRng.NextInt(rHot, "hot", 100000);
				}
				check("RNG 热重载保留流状态并继续序列", hotStateAfter == hotState && SameInts(hotExpected, hotActual));
				ModLoader.CleanupOwnerRuntime(OwnerRngA, null, null, false);
				string rawAfterUnload;
				int firstAfterUnload, firstOnFresh;
				using (As(OwnerRngA))
				{
					rawAfterUnload = ModSaveApi.GetBoardData(rHot, OwnerRngA, "$sim$rng$hot");
					firstAfterUnload = ModRng.NextInt(rHot, "hot", 100000);
					Board rFresh = newBoard(); rFresh.mBoardRandSeed = 778899;
					firstOnFresh = ModRng.NextInt(rFresh, "hot", 100000);
				}
				check("RNG 彻底卸载清除流/快照并按种子重新开始", rawAfterUnload == null && firstAfterUnload == firstOnFresh);

				// 2) RNG 随真实 MOD 存档段往返：存档后源棋盘继续抽取，读档棋盘从存档点继续。
				Board rSaveSrc = newBoard(); rSaveSrc.mBoardRandSeed = 424242;
				Board rSaveDst = newBoard();
				int[] rngExpected;
				using (As(OwnerRngA))
				{
					for (int i = 0; i < 6; i++) ModRng.NextInt(rSaveSrc, "persist", 100000);
					ModSimulationRuntime.OnBoardSaving(rSaveSrc); // 存档钩子写入 RNG 快照
					rngExpected = new int[5];
					for (int i = 0; i < rngExpected.Length; i++) rngExpected[i] = ModRng.NextInt(rSaveSrc, "persist", 100000); // 存档后源棋盘继续前进
				}
				bool rngRoundtrip = RoundtripSectionAlreadySaved(rSaveSrc, rSaveDst);
				int[] rngActual;
				string rngRawAfterLoad;
				using (As(OwnerRngA))
				{
					rngActual = new int[5];
					for (int i = 0; i < rngActual.Length; i++) rngActual[i] = ModRng.NextInt(rSaveDst, "persist", 100000);
					rngRawAfterLoad = ModSaveApi.GetBoardData(rSaveDst, OwnerRngA, "$sim$rng$persist");
				}
				check("RNG 随存档段恢复并延续序列（读档消费快照）", rngRoundtrip && SameInts(rngExpected, rngActual) && rngRawAfterLoad == null);

				// ============================================================
				// 3) ModScheduler：匿名 After/Every、取消、异常隔离、owner 隔离
				// ============================================================
				Board s1 = newBoard();
				int anonAfter = 0, anonEvery = 0, anonBad = 0, anonAfter2 = 0;
				int hEvery, hBad;
				using (As(OwnerSchedA))
				{
					ModScheduler.After(s1, 3, delegate { anonAfter++; });
					hEvery = ModScheduler.Every(s1, 2, delegate { anonEvery++; });
					hBad = ModScheduler.Every(s1, 2, delegate { anonBad++; throw new InvalidOperationException("sim scheduler boom"); });
					ModScheduler.After(s1, 2, delegate { anonAfter2++; });
				}
				Tick(s1, 1);
				check("Scheduler 首次触发前不执行", anonAfter == 0 && anonEvery == 0 && anonBad == 0 && anonAfter2 == 0);
				Tick(s1, 1);
				check("Scheduler After(2)/Every(2) 精确触发且异常隔离", anonAfter == 0 && anonEvery == 1 && anonBad == 1 && anonAfter2 == 1);
				Tick(s1, 1);
				check("Scheduler After(3) 在第三个 tick 触发", anonAfter == 1 && anonEvery == 1);
				Tick(s1, 1);
				check("Scheduler Every 周期触发", anonEvery == 2 && anonBad == 2);
				bool cancelEvery, cancelBad;
				using (As(OwnerSchedA))
				{
					cancelEvery = ModScheduler.Cancel(s1, hEvery);
					cancelBad = ModScheduler.Cancel(s1, hBad);
				}
				Tick(s1, 6);
				check("Scheduler Cancel 后不再触发", cancelEvery && cancelBad && anonEvery == 2 && anonBad == 2 && anonAfter == 1 && anonAfter2 == 1);

				Board s2 = newBoard();
				int ownerATask = 0;
				int hOwnerA;
				using (As(OwnerSchedA)) hOwnerA = ModScheduler.After(s2, 2, delegate { ownerATask++; });
				bool ownerBCancel;
				using (As(OwnerSchedB)) ownerBCancel = ModScheduler.Cancel(s2, hOwnerA);
				Tick(s2, 2);
				check("Scheduler 匿名任务 owner 隔离（他人不能取消）", !ownerBCancel && ownerATask == 1);

				// 4) 具名任务：owner 隔离、重复注册保留剩余 ticks、周期重定义、取消、RemoveByOwner
				Board s3 = newBoard();
				int onceA = 0, onceA2 = 0, repA = 0, repA2 = 0, repB = 0;
				using (As(OwnerSchedA))
				{
					ModScheduler.After(s3, "once", 3, delegate { onceA++; });
					ModScheduler.Every(s3, "rep", 2, delegate { repA++; });
				}
				using (As(OwnerSchedB)) ModScheduler.Every(s3, "rep", 2, delegate { repB++; });
				bool hasBefore, bHasOnce;
				int remOnceBefore, remRepBefore;
				using (As(OwnerSchedA))
				{
					hasBefore = ModScheduler.HasTask(s3, "once") && ModScheduler.HasTask(s3, "rep");
					remOnceBefore = ModScheduler.GetRemainingTicks(s3, "once");
					remRepBefore = ModScheduler.GetRemainingTicks(s3, "rep");
				}
				using (As(OwnerSchedB)) bHasOnce = ModScheduler.HasTask(s3, "once");
				check("Scheduler 具名任务存在/剩余 ticks/owner 隔离", hasBefore && !bHasOnce && remOnceBefore == 3 && remRepBefore == 2);
				Tick(s3, 2);
				check("Scheduler 具名任务触发（同 ID 不同 owner 各自独立）", onceA == 0 && repA == 1 && repB == 1);
				bool rebindOnce, rebindRep;
				using (As(OwnerSchedA))
				{
					rebindOnce = ModScheduler.After(s3, "once", 9, delegate { onceA2++; });
					rebindRep = ModScheduler.Every(s3, "rep", 5, delegate { repA2++; });
					check("Scheduler 重复注册保留剩余 ticks", rebindOnce && rebindRep && ModScheduler.GetRemainingTicks(s3, "once") == 1 && ModScheduler.GetRemainingTicks(s3, "rep") == 2);
				}
				Tick(s3, 1);
				bool onceGone, onceNoMore;
				using (As(OwnerSchedA))
				{
					onceGone = !ModScheduler.HasTask(s3, "once") && ModScheduler.GetRemainingTicks(s3, "once") == -1;
				}
				onceNoMore = onceA == 0;
				check("Scheduler 具名一次性任务重新绑定回调并消费后移除", onceA2 == 1 && onceGone && onceNoMore);
				Tick(s3, 1);
				check("Scheduler 周期任务重新绑定后按新周期触发", repA == 1 && repA2 == 1 && repB == 2);
				Tick(s3, 5);
				check("Scheduler 周期任务持续触发（A 周期 5 / B 周期 2）", repA2 == 2 && repB == 4);
				bool cancelA;
				using (As(OwnerSchedA)) cancelA = ModScheduler.Cancel(s3, "rep");
				bool bStill;
				using (As(OwnerSchedB)) bStill = ModScheduler.HasTask(s3, "rep");
				Tick(s3, 3);
				check("Scheduler Cancel 具名任务只影响自己的 owner", cancelA && bStill && repA2 == 2 && repB == 6);
				using (As(OwnerSchedB)) ModScheduler.Cancel(s3, "rep");

				// RemoveByOwner：A 的匿名/具名任务全清，B 保留。
				int rmAnonA = 0, rmAnonB = 0, rmNamedA = 0;
				using (As(OwnerSchedA))
				{
					ModScheduler.After(s3, 2, delegate { rmAnonA++; });
					ModScheduler.After(s3, "rm_named", 2, delegate { rmNamedA++; });
				}
				using (As(OwnerSchedB)) ModScheduler.After(s3, 2, delegate { rmAnonB++; });
				int removedA;
				using (As(OwnerSchedA)) removedA = ModScheduler.RemoveByOwner(s3);
				Tick(s3, 3);
				bool rmARemaining;
				using (As(OwnerSchedA)) rmARemaining = ModScheduler.HasTask(s3, "rm_named");
				using (As(OwnerSchedB)) ModScheduler.RemoveByOwner(s3);
				check("Scheduler RemoveByOwner 清理自己的任务且不影响他人", removedA == 2 && !rmARemaining && rmAnonA == 0 && rmNamedA == 0 && rmAnonB == 1);

				// 5) Scheduler 存档恢复：挂起、重新注册后从剩余 ticks 继续、匿名不持久化。
				Board sSaveSrc = newBoard();
				int pAnon = 0, pOnce = 0, pRep = 0;
				using (As(OwnerSchedA))
				{
					ModScheduler.After(sSaveSrc, "persist_once", 5, delegate { pOnce++; });
					ModScheduler.Every(sSaveSrc, "persist_rep", 3, delegate { pRep++; });
					ModScheduler.After(sSaveSrc, 2, delegate { pAnon++; });
				}
				Tick(sSaveSrc, 2);
				check("Scheduler 存档前进度正确", pAnon == 1 && pOnce == 0 && pRep == 0);
				int srcOnceRem, srcRepRem;
				using (As(OwnerSchedA))
				{
					srcOnceRem = ModScheduler.GetRemainingTicks(sSaveSrc, "persist_once");
					srcRepRem = ModScheduler.GetRemainingTicks(sSaveSrc, "persist_rep");
				}
				ModSimulationRuntime.OnBoardSaving(sSaveSrc);
				Board sSaveDst = newBoard();
				bool schedRoundtrip = RoundtripSectionAlreadySaved(sSaveSrc, sSaveDst);
				check("Scheduler 存档段写入并读档成功", schedRoundtrip && srcOnceRem == 3 && srcRepRem == 1);
				bool suspendedHas;
				int suspendedOnce, suspendedRep;
				using (As(OwnerSchedA))
				{
					suspendedHas = ModScheduler.HasTask(sSaveDst, "persist_once") && ModScheduler.HasTask(sSaveDst, "persist_rep");
					suspendedOnce = ModScheduler.GetRemainingTicks(sSaveDst, "persist_once");
					suspendedRep = ModScheduler.GetRemainingTicks(sSaveDst, "persist_rep");
				}
				Tick(sSaveDst, 2);
				int suspendedOnceAfter, suspendedRepAfter;
				using (As(OwnerSchedA))
				{
					suspendedOnceAfter = ModScheduler.GetRemainingTicks(sSaveDst, "persist_once");
					suspendedRepAfter = ModScheduler.GetRemainingTicks(sSaveDst, "persist_rep");
				}
				check("Scheduler 读档后任务挂起且剩余 ticks 不变", suspendedHas && suspendedOnce == 3 && suspendedRep == 1 && suspendedOnceAfter == 3 && suspendedRepAfter == 1 && pOnce == 0 && pRep == 0);
				bool rebindOnce2, rebindRep2;
				using (As(OwnerSchedA))
				{
					rebindOnce2 = ModScheduler.After(sSaveDst, "persist_once", 99, delegate { pOnce++; });
					rebindRep2 = ModScheduler.Every(sSaveDst, "persist_rep", 3, delegate { pRep++; });
					check("Scheduler 读档后重新注册沿用剩余 ticks", rebindOnce2 && rebindRep2 && ModScheduler.GetRemainingTicks(sSaveDst, "persist_once") == 3 && ModScheduler.GetRemainingTicks(sSaveDst, "persist_rep") == 1);
				}
				Tick(sSaveDst, 3);
				check("Scheduler 读档后一次性任务从剩余 ticks 触发", pOnce == 1 && pRep == 1);
				Tick(sSaveDst, 3);
				check("Scheduler 读档后周期任务按周期继续", pRep == 2);
				bool bNoPersistAnon;
				using (As(OwnerSchedB)) bNoPersistAnon = !ModScheduler.HasTask(sSaveDst, "persist_once");
				check("Scheduler 匿名任务不跨存档、读档回调不误触发", bNoPersistAnon && pAnon == 1);

				// 6) Scheduler owner 清理：普通卸载 + 热重载保留剩余进度。
				Board sClean = newBoard();
				int cleanFired = 0;
				using (As(OwnerSchedA)) ModScheduler.After(sClean, "clean_me", 2, delegate { cleanFired++; });
				ModLoader.CleanupOwnerRuntime(OwnerSchedA, null, null, false);
				bool cleanTaskGone;
				using (As(OwnerSchedA))
				{
					cleanTaskGone = !ModScheduler.HasTask(sClean, "clean_me");
				}
				Tick(sClean, 3);
				check("Scheduler 卸载清理任务", cleanTaskGone && cleanFired == 0);

				Board sHot = newBoard();
				int hotFiredOld = 0, hotFiredNew = 0;
				using (As(OwnerSchedA)) ModScheduler.Every(sHot, "hot_task", 3, delegate { hotFiredOld++; });
				Tick(sHot, 1); // 剩余 2
				ModLoader.CleanupOwnerRuntime(OwnerSchedA, null, null, true); // 热重载：刷新快照并丢弃运行时
				int hotRemBefore, hotRemAfter;
				bool hotHas;
				using (As(OwnerSchedA))
				{
					hotHas = ModScheduler.HasTask(sHot, "hot_task");
					hotRemBefore = ModScheduler.GetRemainingTicks(sHot, "hot_task");
				}
				Tick(sHot, 2);
				using (As(OwnerSchedA)) hotRemAfter = ModScheduler.GetRemainingTicks(sHot, "hot_task");
				check("Scheduler 热重载后任务挂起并保留剩余 ticks", hotHas && hotRemBefore == 2 && hotRemAfter == 2 && hotFiredOld == 0);
				using (As(OwnerSchedA))
				{
					ModScheduler.Every(sHot, "hot_task", 3, delegate { hotFiredNew++; });
					check("Scheduler 热重载后重新注册沿用剩余 ticks", ModScheduler.GetRemainingTicks(sHot, "hot_task") == 2);
				}
				Tick(sHot, 2);
				check("Scheduler 热重载后新回调按剩余 ticks 触发", hotFiredOld == 0 && hotFiredNew == 1);

				// ============================================================
				// 7) ModState：注册/默认值/每棋盘独立/owner 隔离/未注册安全失败/类型校验
				// ============================================================
				Board b1 = newBoard();
				Board b2 = newBoard();
				using (As(OwnerStateA))
				{
					ModState.Register<ModSimulationTestState>("counter", delegate { return new ModSimulationTestState { Value = 5 }; }, SaveIntState, RestoreIntState, 1);
					check("State 注册成功", ModState.IsRegistered("counter"));
				}
				using (As(OwnerStateB))
				{
					ModState.Register<ModSimulationTestState>("counter", delegate { return new ModSimulationTestState { Value = 100 }; }, SaveIntState, RestoreIntState, 1);
					check("State 不同 owner 可注册同名 key", ModState.IsRegistered("counter"));
				}
				using (As(OwnerStateA))
				{
					bool unregisteredSafe = ModState.Get<int>(b1, "no_such_state") == 0
						&& !ModState.TryGet<int>(b1, "no_such_state", out int dummy)
						&& !ModState.Set<int>(b1, "no_such_state", 1)
						&& !ModState.Remove(b1, "no_such_state")
						&& !ModState.Reset(b1, "no_such_state");
					check("State 未注册 key 读取/写入安全失败", unregisteredSafe);
					check("State 每棋盘默认实例独立", ModState.Get<ModSimulationTestState>(b1, "counter").Value == 5 && ModState.Get<ModSimulationTestState>(b2, "counter").Value == 5 && !object.ReferenceEquals(ModState.Get<ModSimulationTestState>(b1, "counter"), ModState.Get<ModSimulationTestState>(b2, "counter")));
					check("State Set/Get/TryGet", ModState.Set(b1, "counter", new ModSimulationTestState { Value = 10 }) && ModState.Get<ModSimulationTestState>(b1, "counter").Value == 10 && ModState.TryGet<ModSimulationTestState>(b1, "counter", out ModSimulationTestState got) && got.Value == 10);
					check("State 棋盘实例互不影响", ModState.Set(b2, "counter", new ModSimulationTestState { Value = 20 }) && ModState.Get<ModSimulationTestState>(b1, "counter").Value == 10 && ModState.Get<ModSimulationTestState>(b2, "counter").Value == 20);
					check("State 类型不匹配安全失败", ModState.Get<string>(b1, "counter") == null && !ModState.TryGet<string>(b1, "counter", out string wrong) && !ModState.Set<string>(b1, "counter", "x") && ModState.Get<ModSimulationTestState>(b1, "counter").Value == 10);
					check("State Reset 回到默认实例", ModState.Reset(b1, "counter") && ModState.Get<ModSimulationTestState>(b1, "counter").Value == 5);
					check("State Remove 移除实例且下次重建默认", ModState.Set(b1, "counter", new ModSimulationTestState { Value = 31 }) && ModState.Remove(b1, "counter") && !ModState.Remove(b1, "counter") && ModState.Get<ModSimulationTestState>(b1, "counter").Value == 5);
				}
				using (As(OwnerStateB))
				{
					check("State owner 隔离（B 同 key 独立）", ModState.Get<ModSimulationTestState>(b1, "counter").Value == 100 && ModState.Set(b1, "counter", new ModSimulationTestState { Value = 200 }) && ModState.Get<ModSimulationTestState>(b1, "counter").Value == 200);
				}
				using (As(OwnerStateA))
				{
					check("State owner 隔离（A 不受 B 写入影响）", ModState.Get<ModSimulationTestState>(b1, "counter").Value == 5 && ModState.Set(b1, "counter", new ModSimulationTestState { Value = 55 }) && ModState.Get<ModSimulationTestState>(b1, "counter").Value == 55);
				}

				// 8) State 随存档段往返 + 保留键语义。
				Board stateSrc = newBoard();
				using (As(OwnerStateA)) ModState.Set(stateSrc, "counter", new ModSimulationTestState { Value = 33 });
				using (As(OwnerStateB)) ModState.Set(stateSrc, "counter", new ModSimulationTestState { Value = 44 });
				Board stateDst = newBoard();
				bool stateRoundtrip = RoundtripSection(stateSrc, stateDst);
				bool stateRestoredA, stateRestoredB;
				using (As(OwnerStateA)) stateRestoredA = ModState.Get<ModSimulationTestState>(stateDst, "counter").Value == 33;
				using (As(OwnerStateB)) stateRestoredB = ModState.Get<ModSimulationTestState>(stateDst, "counter").Value == 44;
				check("State 随存档段往返（owner 独立）", stateRoundtrip && stateRestoredA && stateRestoredB);
				string hiddenRaw;
				string hiddenRawB;
				string[] keysAfterLoad;
				using (As(OwnerStateA))
				{
					hiddenRaw = ModSaveApi.GetBoardData(stateDst, "$sim$state$counter"); // 读档后保留键应已被消费
					hiddenRawB = ModSaveApi.GetBoardData(stateDst, OwnerStateB, "$sim$state$counter");
					keysAfterLoad = ModSaveApi.GetMyBoardKeys(stateDst);
					ModSaveApi.SetBoardData(stateDst, "$sim$state$counter", "hack");
					keysAfterLoad = ModSaveApi.GetBoardKeys(stateDst, OwnerStateA);
				}
				check("State 读档消费保留快照且 ModSaveApi 隐藏/拒绝保留键", hiddenRaw == null && hiddenRawB == null && Array.IndexOf(keysAfterLoad, "$sim$state$counter") < 0 && ModSaveApi.GetBoardData(stateDst, "$sim$state$counter") == null);

				// 9) 版本迁移：v1 快照 → 注册 v2 + migrate；以及无 migrate/恢复异常/保存异常/创建异常隔离。
				Board migSrc = newBoard();
				IDisposable migV1 = null;
				using (As(OwnerStateMig))
				{
					migV1 = ModState.Register<ModSimulationTestState>("versioned", delegate { return new ModSimulationTestState { Value = 7 }; }, SaveIntState, RestoreIntState, 1);
					ModState.Set(migSrc, "versioned", new ModSimulationTestState { Value = 41 });
					ModSimulationRuntime.OnBoardSaving(migSrc); // 写入 v1 快照
					migV1.Dispose(); // 注销保留存档快照
					check("State 注销保留已保存快照", !ModState.IsRegistered("versioned") && ModSaveApi.GetBoardData(migSrc, OwnerStateMig, "$sim$state$versioned") != null);
				}
				Sexy.Buffer migBuf = new Sexy.Buffer();
				bool migWrote = ModSavePersistence.WriteSection(migBuf, migSrc);
				migBuf.SeekFront();
				ModSaveLoadedData migLoaded = ModSavePersistence.ReadSection(migBuf);
				Board migDst = newBoard();
				using (As(OwnerStateMig))
				{
					ModState.Register<ModSimulationTestState>("versioned", delegate { return new ModSimulationTestState { Value = 7 }; }, SaveIntState, RestoreIntState, 2, delegate(int oldVersion, string payload)
					{
						if (oldVersion != 1) return null;
						return (int.Parse(payload, CultureInfo.InvariantCulture) + 1).ToString(CultureInfo.InvariantCulture);
					});
					// 重新注册扫描到存活的 migSrc 快照，立即迁移恢复。
					check("State 重新注册时按 migrate 恢复存活棋盘", ModState.Get<ModSimulationTestState>(migSrc, "versioned").Value == 42);
				}
				ModSavePersistence.ApplyLoaded(migDst, migLoaded);
				ModSimulationRuntime.OnBoardLoaded(migDst);
				using (As(OwnerStateMig))
				{
					check("State 读档时版本不匹配调用 migrate", migWrote && migLoaded.HadSection && ModState.Get<ModSimulationTestState>(migDst, "versioned").Value == 42);
				}

				// 无 migrate：回退 create() 默认实例；恢复异常：回退默认实例；create 异常：Get 安全返回 default、Set 仍可用。
				Board fallback = newBoard();
				fallback.mModData[OwnerStateMig] = new Dictionary<string, string>(StringComparer.Ordinal);
				fallback.mModData[OwnerStateMig]["$sim$state$badver"] = "1;1;99";
				fallback.mModData[OwnerStateMig]["$sim$state$badrestore"] = "1;1;xyz";
				using (As(OwnerStateMig))
				{
					ModState.Register<ModSimulationTestState>("badver", delegate { return new ModSimulationTestState { Value = 7 }; }, SaveIntState, RestoreIntState, 2);
					ModState.Register<ModSimulationTestState>("badrestore", delegate { return new ModSimulationTestState { Value = 8 }; }, SaveIntState, delegate(ModSimulationTestState s, string p) { throw new InvalidOperationException("sim restore boom"); }, 1);
					ModState.Register<ModSimulationTestState>("badcreate", delegate { throw new InvalidOperationException("sim create boom"); }, SaveIntState, RestoreIntState, 1);
					ModSimulationRuntime.OnBoardLoaded(fallback);
					check("State 版本不匹配无 migrate 回退默认实例", ModState.Get<ModSimulationTestState>(fallback, "badver").Value == 7);
					check("State restore 异常隔离并回退默认实例", ModState.Get<ModSimulationTestState>(fallback, "badrestore").Value == 8);
					check("State create 异常隔离（Get 失败、Set 可用）", ModState.Get<ModSimulationTestState>(fallback, "badcreate") == null && !ModState.TryGet<ModSimulationTestState>(fallback, "badcreate", out ModSimulationTestState c) && ModState.Set(fallback, "badcreate", new ModSimulationTestState { Value = 3 }) && ModState.Get<ModSimulationTestState>(fallback, "badcreate").Value == 3);
					ModState.Register<ModSimulationTestState>("badsave", delegate { return new ModSimulationTestState { Value = 7 }; }, delegate(ModSimulationTestState s) { throw new InvalidOperationException("sim save boom"); }, RestoreIntState, 1);
					ModState.Register<ModSimulationTestState>("goodsave", delegate { return new ModSimulationTestState { Value = 7 }; }, SaveIntState, RestoreIntState, 1);
					ModState.Set(fallback, "badsave", new ModSimulationTestState { Value = 8 });
					ModState.Set(fallback, "goodsave", new ModSimulationTestState { Value = 9 });
					bool saveThrew = false;
					try { ModSimulationRuntime.OnBoardSaving(fallback); }
					catch { saveThrew = true; }
					check("State save 异常隔离且不阻断其他状态保存", !saveThrew && ModSaveApi.GetBoardData(fallback, OwnerStateMig, "$sim$state$badsave") == null && ModSaveApi.GetBoardData(fallback, OwnerStateMig, "$sim$state$goodsave") == "1;1;9");
				}

				// 10) State owner 卸载清理 + 热重载重新注册恢复。
				ModLoader.CleanupOwnerRuntime(OwnerStateA, null, null, false); // 彻底卸载：注册表/内存槽/存活棋盘保留键一并清理
				bool aUnregistered, bStillRegistered, bStillValue;
				int aAfterUnload;
				using (As(OwnerStateA))
				{
					aUnregistered = !ModState.IsRegistered("counter");
					ModState.Register<ModSimulationTestState>("counter", delegate { return new ModSimulationTestState { Value = 5 }; }, SaveIntState, RestoreIntState, 1);
					aAfterUnload = ModState.Get<ModSimulationTestState>(b1, "counter").Value;
				}
				using (As(OwnerStateB))
				{
					bStillRegistered = ModState.IsRegistered("counter");
					bStillValue = ModState.Get<ModSimulationTestState>(b1, "counter").Value == 200;
				}
				check("State owner 卸载清理注册表/内存槽且不影响其他 owner；存档数据(文件)语义不受影响", aUnregistered && bStillRegistered && bStillValue && aAfterUnload == 5);

				using (As(OwnerStateA)) ModState.Set(b1, "counter", new ModSimulationTestState { Value = 88 });
				ModLoader.CleanupOwnerRuntime(OwnerStateA, null, null, true); // 热重载：先刷新快照再清内存
				bool hotUnregistered, hotRawKept, hotRestored;
				using (As(OwnerStateA))
				{
					hotUnregistered = !ModState.IsRegistered("counter");
					hotRawKept = ModSaveApi.GetBoardData(b1, OwnerStateA, "$sim$state$counter") != null;
					ModState.Register<ModSimulationTestState>("counter", delegate { return new ModSimulationTestState { Value = 5 }; }, SaveIntState, RestoreIntState, 1);
					hotRestored = ModState.Get<ModSimulationTestState>(b1, "counter").Value == 88;
				}
				check("State 热重载后重新注册自动恢复最新值", hotUnregistered && hotRawKept && hotRestored);

				// Unregister（含注册句柄 Dispose）在注销前把活动实例刷新为最新快照，重新注册恢复最新值。
				bool unregisterOk, afterReRegister;
				int latestValue;
				using (As(OwnerStateA))
				{
					ModState.Set(b1, "counter", new ModSimulationTestState { Value = 99 });
					unregisterOk = ModState.Unregister("counter") && !ModState.IsRegistered("counter");
					ModState.Register<ModSimulationTestState>("counter", delegate { return new ModSimulationTestState { Value = 5 }; }, SaveIntState, RestoreIntState, 1);
					latestValue = ModState.Get<ModSimulationTestState>(b1, "counter").Value;
					afterReRegister = latestValue == 99;
				}
				check("State Unregister 刷新最新快照且重新注册恢复最新值", unregisterOk && afterReRegister);
			}
			catch (Exception ex)
			{
				failed++;
				errors.Add("exception: " + ex.Message + "\n" + ex.StackTrace);
				ModSimulationRuntime.Log("模拟服务自检异常: " + ex);
			}
			finally
			{
				// 自检不留下常驻注册/任务/流：直接清理本自检使用的 owner，并重置棋盘运行时。
				for (int i = 0; i < sOwners.Length; i++)
				{
					try { ModSimulationRuntime.CleanupOwner(sOwners[i], false); } catch { }
				}
				for (int i = 0; i < boards.Count; i++)
				{
					try { ModSimulationRuntime.ResetBoard(boards[i]); } catch { }
				}
			}
			bool ok = failed == 0;
			theReport.AppendLine("MOD 模拟服务 API 自检: " + (ok ? "通过" : "失败！") + " (" + passed + " passed, " + failed + " failed)" + (ok ? "（RNG 确定性/流隔离/状态存取/存档延续 / Scheduler After-Every-Cancel-RemoveByOwner/异常隔离/存档挂起与重注册/热重载 / State 注册-存取-默认值-每棋盘独立-owner 隔离-存档往返-版本迁移-异常回退-卸载与热重载恢复 / 保留键隐藏）" : " [" + string.Join("; ", errors.ToArray()) + "]"));
			return ok;
		}

		private static IDisposable As(string theOwner)
		{
			return ModContext.Activate(new ModOwner(theOwner, theOwner, typeof(ModSimulationSelfTest).Assembly));
		}

		private static string SaveIntState(ModSimulationTestState theState)
		{
			return theState.Value.ToString(CultureInfo.InvariantCulture);
		}

		private static void RestoreIntState(ModSimulationTestState theState, string thePayload)
		{
			theState.Value = int.Parse(thePayload, CultureInfo.InvariantCulture);
		}

		private static void Tick(Board theBoard, int theCount)
		{
			for (int i = 0; i < theCount; i++) ModSimulationRuntime.TickBoard(theBoard);
		}

		private static bool SameInts(int[] theA, int[] theB)
		{
			if (theA == null || theB == null || theA.Length != theB.Length) return false;
			for (int i = 0; i < theA.Length; i++) if (theA[i] != theB[i]) return false;
			return true;
		}

		private static int[] Slice(int[] theValues, int theCount)
		{
			int[] result = new int[theCount];
			for (int i = 0; i < theCount && i < theValues.Length; i++) result[i] = theValues[i];
			return result;
		}

		/// <summary>把源棋盘的 mModData（调用前已由 OnBoardSaving 写好模拟快照）经真实 MOD 存档段往返到新棋盘并执行读档钩子。</summary>
		private static bool RoundtripSection(Board theSource, Board theTarget)
		{
			ModSimulationRuntime.OnBoardSaving(theSource);
			Sexy.Buffer buffer = new Sexy.Buffer();
			bool wrote = ModSavePersistence.WriteSection(buffer, theSource);
			buffer.SeekFront();
			ModSaveLoadedData loaded = ModSavePersistence.ReadSection(buffer);
			ModSavePersistence.ApplyLoaded(theTarget, loaded);
			ModSimulationRuntime.OnBoardLoaded(theTarget);
			return wrote && loaded.HadSection;
		}

		/// <summary>同 RoundtripSection，但调用方已在写段前调用 OnBoardSaving。</summary>
		private static bool RoundtripSectionAlreadySaved(Board theSource, Board theTarget)
		{
			Sexy.Buffer buffer = new Sexy.Buffer();
			bool wrote = ModSavePersistence.WriteSection(buffer, theSource);
			buffer.SeekFront();
			ModSaveLoadedData loaded = ModSavePersistence.ReadSection(buffer);
			ModSavePersistence.ApplyLoaded(theTarget, loaded);
			ModSimulationRuntime.OnBoardLoaded(theTarget);
			return wrote && loaded.HadSection;
		}

		private static Board NewBoard()
		{
			Board board = (Board)FormatterServices.GetUninitializedObject(typeof(Board));
			board.mModData = new Dictionary<string, Dictionary<string, string>>(StringComparer.Ordinal);
			board.mPlants = new List<Plant>();
			board.mZombies = new List<Zombie>();
			board.mProjectiles = new List<Projectile>();
			board.mCoins = new List<Coin>();
			board.mLawnMowers = new List<LawnMower>();
			board.mGridItems = new List<GridItem>();
			return board;
		}
	}
}
