// 关卡流程 API 自检（P0 事件拆分 / P1 波次时间线 / P2 关卡特性包 / 自定义关卡特性）。
// 仅在 --mod-verify 中运行，不依赖真实游戏窗口与资源。
using System;
using System.Collections.Generic;
using System.Reflection;
using System.Runtime.Serialization;
using System.Text;

namespace Lawn.Modding
{
	internal static class ModLevelFlowSelfTest
	{
		private const string Owner = "level_flow_selftest";
		private const string Owner2 = "level_flow_selftest_2";
		private const string LevelId = "level_flow_selftest.stage";
		private const string OtherLevelId = "level_flow_selftest.other";

		private static ModOwner Own(string id) { return new ModOwner(id, id, typeof(ModLevelFlowSelfTest).Assembly); }

		private static Board MakeBoard()
		{
			Board board = (Board)FormatterServices.GetUninitializedObject(typeof(Board));
			board.mApp = (LawnApp)FormatterServices.GetUninitializedObject(typeof(LawnApp));
			board.mApp.mGameMode = GameMode.GAMEMODE_ADVENTURE;
			board.mLevel = 3;
			return board;
		}

		private static void CheckBoardCallbacks(Action<bool, string> expect)
		{
			Board board = MakeBoard();
			board.mApp.mGameScene = GameScenes.SCENE_PLAYING;
			board.mApp.mBoard = board;
			board.mApp.mMuteSoundsForCutscene = true;
			board.mZombies = new List<Zombie>(10);
			board.mCoins = new List<Coin>();
			// Challenge 静态初始化会创建 GridItem，依赖 gSexyAppBase。
			var previousApp = Sexy.GlobalStaticVars.gSexyAppBase;
			try
			{
				if (previousApp == null) Sexy.GlobalStaticVars.gSexyAppBase = board.mApp;
				board.mChallenge = (Challenge)System.Runtime.CompilerServices.RuntimeHelpers.GetUninitializedObject(typeof(Challenge));
			}
			finally { Sexy.GlobalStaticVars.gSexyAppBase = previousApp; }
			board.mApp.mGameMode = GameMode.GAMEMODE_CHALLENGE_LAST_STAND;
			var intro = (CutScene)System.Runtime.CompilerServices.RuntimeHelpers.GetUninitializedObject(typeof(CutScene));
			intro.mBoard = board;
			intro.mApp = board.mApp;
			int previews = 0, shots = 0;
			using (ModSpawnApi.OnSpawning(e => { previews++; e.Cancel(); }))
				intro.PlaceAZombie(ZombieType.ZOMBIE_NORMAL, 0, 0);
			Plant star = (Plant)System.Runtime.CompilerServices.RuntimeHelpers.GetUninitializedObject(typeof(Plant));
			star.mBoard = board;
			star.mApp = board.mApp;
			using (ModHooks.AddPrefix<ModAddProjectileArgs>(ModHookNames.AddProjectile, a => { shots++; a.Canceled = true; }))
				star.StarFruitFire();
			expect(previews == 1 && shots == 5 && board.mZombies.Count == 0, "canceled preview and five starfruit shots");

			expect(board.TryBeginLevelAward() && !board.TryBeginLevelAward() &&
				board.mApp.mBoardResult != BoardResult.BOARDRESULT_WON, "intermediate stage locks award without ending the level");
			board.mLevelAwardSpawned = false;
			board.mChallenge.mSurvivalStage = 4;
			expect(board.TryBeginLevelAward() && board.mApp.mBoardResult == BoardResult.BOARDRESULT_WON,
				"final stage reports victory");
			using (ModHooks.AddPrefix<ModAddCoinArgs>(ModHookNames.AddCoin, a => a.Canceled = true))
				expect(!board.DropLevelAward(0, 0, CoinType.COIN_TROPHY, CoinMotion.COIN_MOTION_COIN)
					&& board.mLevelComplete && board.mCoins.Count == 0, "canceled final reward cannot block completion");

			board.mLevelComplete = board.mLevelAwardSpawned = false;
			board.mCurrentWave = 2;
			var first = (Zombie)System.Runtime.CompilerServices.RuntimeHelpers.GetUninitializedObject(typeof(Zombie));
			var second = (Zombie)System.Runtime.CompilerServices.RuntimeHelpers.GetUninitializedObject(typeof(Zombie));
			first.mFromWave = 0;
			second.mFromWave = 1;
			var cleared = new List<int>();
			using (ModLevelFlowApi.OnEveryWave(LevelId, ModWavePhase.Cleared, c => cleared.Add(c.Wave)))
			{
				board.mZombies.Add(first);
				board.mModLastSpawnedWave = 0;
				board.UpdateModFlow();
				board.mZombies.Add(second);
				board.mModLastSpawnedWave = 1;
				board.UpdateModFlow();
				second.mMindControlled = true;
				board.UpdateModFlow();
				board.SavePendingWaves();
				board.RestorePendingWaves();
				first.mZombiePhase = ZombiePhase.PHASE_ZOMBIE_DYING;
				board.UpdateModFlow();
				board.UpdateModFlow();
				expect(string.Join(",", cleared) == "1,0", "overlap and load clear each wave once, ignoring friendly/dying zombies");
				board.ResetPendingWaves();
				board.mModLastSpawnedWave = 0;
				board.UpdateModFlow();
				expect(string.Join(",", cleared) == "1,0,0", "empty first wave of the next stage");
			}
		}

		private static void CheckEventSnapshots(Board board, Action<bool, string> expect)
		{
			const ModLevelEventKind updated = ModLevelEventKind.ZombieUpdated;
			var outer = (Zombie)System.Runtime.CompilerServices.RuntimeHelpers.GetUninitializedObject(typeof(Zombie));
			var inner = (Zombie)System.Runtime.CompilerServices.RuntimeHelpers.GetUninitializedObject(typeof(Zombie));
			outer.mBoard = inner.mBoard = board;
			outer.mRow = 1;
			inner.mRow = 2;
			var calls = new List<string>();
			ModLevelFlowContext nested = null;
			ModZombieEventArgs retained = null;
			IDisposable old = null;
			bool ownersCorrect = true;
			using (ModContext.Activate(Own(Owner)))
			{
				using (ModLevelEventApi.On(LevelId, updated, c =>
				{
					calls.Add("first" + c.IntB);
					if (c.Target != outer) return;
					old.Dispose();
					using (ModContext.Activate(Own(Owner2)))
						ModLevelEventApi.ZombieUpdated += (s, e) =>
						{
							ownersCorrect &= ModContext.Current?.Id == Owner2;
							calls.Add("typed" + e.Row);
							if (e.Zombie == inner) retained = e;
						};
					using (ModLevelEventApi.On(updated, n => calls.Add("new" + n.IntB)))
						nested = ModLevelEventApi.RaiseZombie(board, inner, updated);
				}))
				{
					old = ModLevelEventApi.On(updated, c => calls.Add("old" + c.IntB));
					var current = ModLevelEventApi.RaiseZombie(board, outer, updated);
					expect(string.Join(",", calls) == "first1,first2,new2,typed2,old1,typed1",
						"reentry sees new subscriptions, outer dispatch retains original order and reads current typed slot");
					expect(nested != null && nested.Target == inner && current != null && current.Target == outer &&
						retained != null && retained.Zombie == inner && retained.Row == 2,
						"nested contexts and typed args remain distinct after returning");
					expect(ownersCorrect && ModContext.Current?.Id == Owner, "typed subscriber owner scope restored");
					calls.Clear();
					int removed = ModLevelEventApi.RemoveByOwner(Owner2);
					ModLevelEventApi.RaiseZombie(board, inner, updated);
					expect(removed == 1 && string.Join(",", calls) == "first2", "typed unload and Dispose invalidate only their subscriptions");
				}

				int seen = 0;
				var onlyFeature = new ModLevelFeatureCallbacks("event_only");
				onlyFeature.Event = c => { if (c.Kind == updated && c.Target == outer) seen++; };
				using (ModLevelFeatureApi.Register(LevelId, onlyFeature))
					ModLevelEventApi.RaiseZombie(board, outer, updated);
				ModLevelEventApi.RaiseZombie(board, outer, updated);
				expect(seen == 1 && calls.Count == 1, "feature alone receives entity update until disposed");
			}
		}

		internal static bool Run(StringBuilder theReport)
		{
			int passed = 0, failed = 0;
			List<string> fails = new List<string>();
			Action<bool, string> Expect = (ok, name) => { if (ok) passed++; else { failed++; fails.Add(name); } };
			string oldLevelId = ModLevelRegistry.CurrentLevelId;
			try
			{
				ModLevelEventApi.RemoveByOwner(Owner);
				ModLevelEventApi.RemoveByOwner(Owner2);
				ModLevelFlowApi.RemoveByOwner(Owner);
				ModLevelFlowApi.RemoveByOwner(Owner2);
				ModLevelTraitsApi.RemoveByOwner(Owner);
				ModLevelTraitsApi.RemoveByOwner(Owner2);
				ModLevelFeatureApi.RemoveByOwner(Owner);
				ModLevelFeatureApi.RemoveByOwner(Owner2);
				ModLevelRegistry.CurrentLevelId = LevelId;

				using (ModContext.Activate(Own(Owner))) CheckBoardCallbacks(Expect);
				Board board = MakeBoard();
				Expect(ModLevelSpawnApi.GetLevelKeyForBoard(board) == LevelId, "board level key resolves custom id");

				// ---- 1. ModEvents 仅全局事件；局内事件全部在 ModLevelEventApi ----
				string[] globalEvents = { "UpdateFrame", "KeyPressed", "UIDraw", "ModsLoaded", "ModUnloading", "ModReloaded" };
				string[] actualEvents = Array.ConvertAll(typeof(ModEvents).GetEvents(BindingFlags.Public | BindingFlags.Static), e => e.Name);
				Array.Sort(globalEvents); Array.Sort(actualEvents);
				Expect(string.Join(",", globalEvents) == string.Join(",", actualEvents)
					&& typeof(ModEvents).GetEvent("ZombieDied") == null
					&& typeof(ModEvents).GetEvent("SunChanged") == null,
					"ModEvents contains only global events");

				// ---- 2. ModLevelEventApi：levelKey 过滤、优先级、异常隔离、强类型桥接、取消语义 ----
				List<string> order = new List<string>();
				int otherSeen = 0;
				int strongSeen = 0;
				IDisposable subA = null, subB = null, subBad = null, subOther = null, subStrong = null, subCancel = null;
				int beforeIsolated = ModLevelEventApi.IsolatedExceptionCount;
				using (ModContext.Activate(Own(Owner)))
				{
					subA = ModLevelEventApi.On(LevelId, ModLevelEventKind.ZombieDied, c => order.Add("low"), 1);
					subBad = ModLevelEventApi.On(LevelId, ModLevelEventKind.ZombieDied, c => { throw new InvalidOperationException("selftest"); }, 50);
					subOther = ModLevelEventApi.On(OtherLevelId, ModLevelEventKind.ZombieDied, c => otherSeen++);
				}
				using (ModContext.Activate(Own(Owner2)))
				{
					subB = ModLevelEventApi.On(LevelId, ModLevelEventKind.ZombieDied, c => order.Add("high"), 10);
				}
				EventHandler<ModZombieEventArgs> strongHandler = delegate { strongSeen++; };
				using (ModContext.Activate(Own(Owner))) ModLevelEventApi.ZombieDied += strongHandler;
				ModLevelFlowContext ctx = new ModLevelFlowContext();
				ctx.Board = board; ctx.LevelKey = LevelId; ctx.Level = board.mLevel;
				ctx.Kind = ModLevelEventKind.ZombieDied;
				ModLevelEventApi.Dispatch(ctx);
				Expect(order.Count == 2 && order[0] == "high" && order[1] == "low" && otherSeen == 0
					&& strongSeen == 1 && ModLevelEventApi.IsolatedExceptionCount == beforeIsolated + 1,
					"level event priority / levelKey filter / exception isolation / strong bridge");
				subA.Dispose(); subB.Dispose(); subBad.Dispose(); subOther.Dispose();
				using (ModContext.Activate(Own(Owner))) ModLevelEventApi.ZombieDied -= strongHandler;

				ModLevelFlowContext dmg = new ModLevelFlowContext();
				dmg.Board = board; dmg.LevelKey = LevelId; dmg.Kind = ModLevelEventKind.ZombieDamaged;
				dmg.IntA = 10;
				using (ModContext.Activate(Own(Owner)))
				{
					subCancel = ModLevelEventApi.On(LevelId, ModLevelEventKind.ZombieDamaged, c =>
					{
						c.IntA = c.IntA * 2;
						c.Canceled = true;
					});
				}
				Expect(ModLevelEventApi.IsCancellable(ModLevelEventKind.ZombieDamaged)
					&& !ModLevelEventApi.IsCancellable(ModLevelEventKind.ZombieDied),
					"cancellable event classification");
				ModLevelEventApi.Dispatch(dmg);
				Expect(dmg.IntA == 20 && dmg.Canceled, "cancellable event modifies payload and cancels");
				subCancel.Dispose();
				using (ModContext.Activate(Own(Owner)))
					ModLevelEventApi.On(LevelId, ModLevelEventKind.ZombieAdded, c => { });
				Expect(ModLevelEventApi.RemoveByOwner(Owner) == 1,
					"owner cleanup removes level event subscriptions");
				var ordered = ModHotReloader.DependencyOrder(new List<string> { "D", "B", "C" },
					id => id == "D" ? new List<string> { "B", "C" } : new List<string> { "A" });
				Expect(ordered.Count == 3 && ordered[2] == "D", "diamond reload waits for both providers");
				var settled = MakeBoard();
				settled.mLevelAwardSpawned = true;
				settled.WinModLevel();
				Expect(!settled.mLevelComplete && settled.ModSettled, "second outcome cannot complete the board");
				using (ModContext.Activate(Own(Owner)))
				using (ModLevelTraitsApi.SetTraits(LevelId, new ModLevelTraits { VanillaWinLose = false }))
					Expect(!board.AllowVanillaWin, "custom rules suppress vanilla awards");

				int isolatedCalls = 0;
				EventHandler<ModZombieDamagedEventArgs> first = (s, e) => { throw new InvalidOperationException("test"); };
				EventHandler<ModZombieDamagedEventArgs> next = (s, e) => isolatedCalls++;
				using (ModContext.Activate(Own(Owner))) ModLevelEventApi.ZombieDamaged += first + next;
				try { ModLevelEventApi.RaiseZombieDamaged(board, null, 1, 0); }
				finally { ModLevelEventApi.ZombieDamaged -= first + next; }
				Expect(isolatedCalls == 1, "multicast handlers isolated individually");
				Plant producer = (Plant)FormatterServices.GetUninitializedObject(typeof(Plant));
				producer.mRow = 4;
				Expect(ModLevelEventApi.RaisePlantProducedSun(board, producer) == 0, "row is not a sun bonus");
				int damageRow = -1;
				using (ModContext.Activate(Own(Owner)))
				{
					ModLevelEventApi.PlantProducedSun += (sender, e) => e.BonusSunDrops = e.Row == 4 ? 2 : 0;
					ModLevelEventApi.ZombieDamaged += (sender, e) => damageRow = e.Row;
				}
				Zombie target = (Zombie)FormatterServices.GetUninitializedObject(typeof(Zombie));
				target.mRow = 3;
				ModLevelEventApi.RaiseZombieDamaged(board, target, 10, 16u);
				Expect(damageRow == 3 && ModLevelEventApi.RaisePlantProducedSun(board, producer) == 2, "typed event payloads");
				Expect(ModLevelEventApi.RemoveByOwner(Owner) == 2 && ModLevelEventApi.RaisePlantProducedSun(board, producer) == 0, "typed event unload");
				CheckEventSnapshots(board, Expect);
				Expect(ModVanillaObjectApi.MarkInitializedOnce(producer) && !ModVanillaObjectApi.MarkInitializedOnce(producer), "initialize once");
				Expect(ModVanillaObjectApi.MarkInitializedOnce(producer, 2) && !ModVanillaObjectApi.MarkInitializedOnce(producer, 2), "registration change reinitializes once");
				ModContentRegistry.ClearEntityRuntimeForReuse(producer);
				Expect(ModVanillaObjectApi.MarkInitializedOnce(producer), "pooled entity reinitializes");
				ModLevelEventApi.Dispatch(new ModLevelFlowContext { Board = board, Kind = ModLevelEventKind.PlantDied });
				Expect(ModLevelTraitsApi.ConditionsMet("kill:1,time:90", board, false)
					&& !ModLevelTraitsApi.ConditionsMet("kill:2", board, false)
					&& !ModLevelTraitsApi.ConditionsMet("kill:oops", board, true)
					&& !ModLevelTraitsApi.ConditionsMet("unknown:1", board, false), "custom condition validation and loss alternatives");

				// ---- 3. ModLevelFlowApi：波次 + 阶段 + 优先级 ----
				List<string> waveOrder = new List<string>();
				IDisposable w1 = null, w2 = null, w3 = null, w4 = null;
				using (ModContext.Activate(Own(Owner)))
				{
					w1 = ModLevelFlowApi.OnWave(LevelId, 3, ModWavePhase.BeforeSpawn, c => waveOrder.Add("w3-low"), 1);
					w2 = ModLevelFlowApi.OnWave(LevelId, 3, ModWavePhase.BeforeSpawn, c => waveOrder.Add("w3-high"), 9);
					w3 = ModLevelFlowApi.OnEveryWave(LevelId, ModWavePhase.AfterSpawn, c => waveOrder.Add("after-" + c.Wave));
					w4 = ModLevelFlowApi.OnWave(OtherLevelId, 3, ModWavePhase.BeforeSpawn, c => waveOrder.Add("other"));
				}
				ModLevelFlowApi.FireWavePhase(board, 2, ModWavePhase.BeforeSpawn);
				ModLevelFlowApi.FireWavePhase(board, 3, ModWavePhase.BeforeSpawn);
				ModLevelFlowApi.FireWavePhase(board, 3, ModWavePhase.AfterSpawn);
				Expect(waveOrder.Count == 3 && waveOrder[0] == "w3-high" && waveOrder[1] == "w3-low"
					&& waveOrder[2] == "after-3" && !waveOrder.Contains("other"),
					"wave timeline filters wave/phase/level and respects priority");
				w1.Dispose(); w2.Dispose(); w3.Dispose(); w4.Dispose();
				Expect(ModLevelFlowApi.RemoveByOwner(Owner) >= 0, "flow owner cleanup");

				// ---- 4. ModLevelTraitsApi：按 levelKey 合并、优先级覆盖、默认空值 ----
				IDisposable t1 = null, t2 = null, t3 = null;
				using (ModContext.Activate(Own(Owner)))
				{
					t1 = ModLevelTraitsApi.SetTraits(LevelId, new ModLevelTraits { AllowNaturalSun = false, GameSpeed = 2f, StartingSun = 500 });
				}
				using (ModContext.Activate(Own(Owner2)))
				{
					t2 = ModLevelTraitsApi.SetTraits(LevelId, new ModLevelTraits { AllowNaturalSun = true, AllowShovel = false }, 5);
					t3 = ModLevelTraitsApi.SetTraits(OtherLevelId, new ModLevelTraits { GameSpeed = 0.5f });
				}
				ModLevelTraits eff = ModLevelTraitsApi.GetEffectiveTraits(board);
				Expect(eff.AllowNaturalSun == true && eff.GameSpeed == 2f && eff.AllowShovel == false
					&& eff.StartingSun == 500 && eff.AllowLawnMowers == null,
					"traits merge by priority with untouched fields left null");
				t1.Dispose(); t2.Dispose(); t3.Dispose();
				Expect(ModLevelTraitsApi.GetEffectiveTraits(board).GameSpeed == null, "traits Dispose restores baseline");

				// ---- 5. ModLevelFeatureApi：生命周期、MouseDown 拦截、CheckWin/CheckLose ----
				int startCount = 0, endCount = 0, tickCount = 0, eventCount = 0, drawCount = 0, moveCount = 0, upCount = 0;
				bool consumed = false;
				ModLevelFeatureCallbacks feature = new ModLevelFeatureCallbacks("selftest_feature", 1);
				feature.Start = c => startCount++;
				feature.End = c => endCount++;
				feature.Tick = c => tickCount++;
				feature.Render = c => drawCount++;
				feature.Move = c => moveCount++;
				feature.Up = (c, x, y) => { upCount++; return true; };
				feature.Event = c => eventCount++;
				feature.Down = (c, x, y, clicks, hit) => { consumed = (x == 7 && y == 9); return consumed; };
				feature.Win = c => false;
				feature.Lose = c => false;
				IDisposable fSub = null;
				using (ModContext.Activate(Own(Owner))) fSub = ModLevelFeatureApi.Register(LevelId, feature);
				ModLevelFeatureApi.StartLevel(board);
				ModLevelFeatureApi.Update(board);
				ModLevelFeatureApi.Draw(board);
				ModLevelFeatureApi.MouseMove(board, 1, 2);
				ModLevelFeatureApi.MouseUp(board, 1, 2);
				ModLevelFlowContext evCtx = new ModLevelFlowContext();
				evCtx.Board = board; evCtx.LevelKey = LevelId; evCtx.Kind = ModLevelEventKind.PlantAdded;
				ModLevelFeatureApi.OnEvent(evCtx);
				bool hit = ModLevelFeatureApi.MouseDown(board, 7, 9, 1, null);
				bool miss = ModLevelFeatureApi.MouseDown(board, 8, 9, 1, null);
				Expect(startCount == 1 && endCount == 0 && tickCount == 1 && drawCount == 1
					&& moveCount == 1 && upCount == 1 && eventCount == 1 && hit && !miss,
					"custom level feature hooks and MouseDown interception");
				fSub.Dispose();
				Expect(ModLevelFeatureApi.RemoveByOwner(Owner) >= 0, "feature owner cleanup");
			}
			catch (Exception ex)
			{
				failed++;
				fails.Add("exception: " + ex.GetType().Name + ": " + ex.Message);
			}
			finally
			{
				ModLevelRegistry.CurrentLevelId = oldLevelId;
				ModLevelEventApi.RemoveByOwner(Owner);
				ModLevelEventApi.RemoveByOwner(Owner2);
				ModLevelFlowApi.RemoveByOwner(Owner);
				ModLevelFlowApi.RemoveByOwner(Owner2);
				ModLevelTraitsApi.RemoveByOwner(Owner);
				ModLevelTraitsApi.RemoveByOwner(Owner2);
				ModLevelFeatureApi.RemoveByOwner(Owner);
				ModLevelFeatureApi.RemoveByOwner(Owner2);
			}
			string summary = "关卡流程 API 自检: " + (failed == 0 ? "通过" : "失败")
				+ "（" + passed + "/" + (passed + failed) + "）"
				+ (fails.Count > 0 ? " [" + string.Join(", ", fails.ToArray()) + "]" : "");
			if (theReport != null) theReport.AppendLine(summary);
			return failed == 0;
		}
	}
}
