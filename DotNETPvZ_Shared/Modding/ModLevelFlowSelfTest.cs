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
