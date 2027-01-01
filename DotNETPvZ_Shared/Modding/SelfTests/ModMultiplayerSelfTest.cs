// ============================================================================
// 联机框架自检（--mod-verify 内置）：
// 协议/信封/帧编解码与限界、内容指纹、匹配状态/实体关系/确定性 RNG、同步模型、
// 模式注册命名空间与清理、Loopback 完整对局（握手/大厅/槽位/加载/命令校验与拒绝/固定 tick/哈希一致/
// 暂停恢复/表现事件/分歧冻结与重同步/快照防篡改/断线重连/宽限过期/房主拒绝码/结束后关闭）与回放校验、
// 观战者命令拒绝、限流、模式结束与结果、TCP 传输（原始帧 + 会话端到端）、棋盘子 MOD 状态快照往返、异常隔离。
// ============================================================================
using System;
using System.Collections.Generic;
using System.Reflection;
using System.Runtime.CompilerServices;
using System.Text;
using System.Threading;
using System.Threading.Tasks;
using Newtonsoft.Json.Linq;

namespace Lawn.Modding
{
	internal static class ModMultiplayerSelfTest
	{
		private const string Owner = "mp_self";
		private const string OtherOwner = "mp_other";
		private const string DuelModeId = "mp_self:duel";
		private const string ArenaModeId = "mp_self:arena";
		private const string ThrowModeId = "mp_self:thrower";
		private const string AuthModeId = "mp_self:auth";
		private static int sSabotageClientTicks;
		private static int sEndScore;
		private static int sChannelCounter;
		private static int sAuthHostTickCalls;
		private static int sAuthClientTickCalls;
		private static int sAuthClientCommandCalls;
		private static int sAuthClientRestoreCalls;

		private sealed class TestSyncModel : IMultiplayerSyncModel
		{
			private readonly string mId;
			public TestSyncModel(string theId = "mp_self:custom_sync") { this.mId = theId; }
			public string Id { get { return this.mId; } }
			public bool RequiresDeterministicSimulation { get { return true; } }
			public bool SupportsSnapshotResync { get { return false; } }
			public bool SupportsReconnect { get { return false; } }
			public long ScheduleTick(long theCurrentTick, int theInputDelayTicks) { return theCurrentTick + 1; }
			public bool ShouldHashTick(long theTick, int theHashIntervalTicks) { return true; }
		}

		private sealed class TestTransport : IMultiplayerTransport
		{
			private readonly string mId;
			public TestTransport(string theId) { this.mId = theId; }
			public string Id { get { return this.mId; } }
			public Task<IMultiplayerListener> ListenAsync(MultiplayerEndpointOptions theOptions, CancellationToken theCt) { throw new NotSupportedException(); }
			public Task<IMultiplayerConnection> ConnectAsync(MultiplayerEndpointOptions theOptions, CancellationToken theCt) { throw new NotSupportedException(); }
		}

		internal static bool Run(StringBuilder theReport)
		{
			int passed = 0, failed = 0;
			List<string> fails = new List<string>();
			Action<bool, string> check = delegate(bool ok, string name)
			{
				if (ok) passed++;
				else { failed++; fails.Add(name); }
			};
			int baselineListeners = LoopbackTransport.ActiveListenerCount;
			int baselineModes = MultiplayerRegistry.GetModeDefinitions().Length;
			string err;
			try
			{
				// ---------- 1) 协议/状态/同步模型纯函数 ----------
				RunProtocolUnitChecks(check);
				RunContentStampChecks(check);
				RunMatchStateChecks(check);
				RunSyncModelChecks(check);

				// ---------- 2) 注册表 / 命名空间 / 校验（在 owner 作用域内） ----------
				Assembly asm = typeof(ModMultiplayerSelfTest).Assembly;
				using (ModContext.Activate(new ModOwner(Owner, "MPSelfTest", asm)))
				{
					check(ModMultiplayer.TryRegisterMode(DefineDuel(), CreateDuelCallbacks(), out err), "register duel mode [" + err + "]");
					check(ModMultiplayer.TryRegisterMode(DefineArena(), CreateDuelCallbacks(), out err), "register arena mode [" + err + "]");
					MultiplayerModeCallbacks thrower = new MultiplayerModeCallbacks();
					thrower.OnTick = delegate(MultiplayerModeContext ctx, long tick) { throw new InvalidOperationException("selftest mode tick boom"); };
					check(ModMultiplayer.TryRegisterMode(DefineThrower(), thrower, out err), "register thrower mode [" + err + "]");
					check(ModMultiplayer.TryRegisterMode(DefineAuthMode(), CreateAuthCallbacks(), out err), "register authoritative mode [" + err + "]");
					ModMultiplayer.RegisterSyncModel(new TestSyncModel());
					check(MultiplayerSyncModels.Resolve("mp_self:custom_sync") != null, "custom sync model registered");
					check(Array.IndexOf(ModMultiplayer.GetSyncModelIds(), "mp_self:custom_sync") >= 0, "sync model id listed");
					check(Array.IndexOf(ModMultiplayer.GetTransportIds(), "loopback") >= 0 && Array.IndexOf(ModMultiplayer.GetTransportIds(), "tcp") >= 0, "builtin transports listed");
					check(ModMultiplayer.IsAvailable && ModMultiplayer.ProtocolId == "pvz-mp/1", "sdk facade available");

					MultiplayerModeDefinition wrongNs = DefineDuel();
					wrongNs.Id = "mp_other:duel_copy";
					check(!ModMultiplayer.TryRegisterMode(wrongNs, CreateDuelCallbacks(), out err) && err.Contains("命名空间"), "mode namespace enforced");
					using (ModContext.Activate(new ModOwner(OtherOwner, "Other", asm)))
					{
						MultiplayerModeDefinition dup = DefineDuel();
						check(!ModMultiplayer.TryRegisterMode(dup, CreateDuelCallbacks(), out err), "other owner cannot register mp_self mode id");
						check(MultiplayerTransports.Register(OtherOwner, new TestTransport("mp_other:test_tp"), out err), "other owner transport registered [" + err + "]");
						check(!MultiplayerTransports.Register(OtherOwner, new TestTransport("mp_self:steal_tp"), out err), "transport namespace enforced");
						check(!MultiplayerTransports.Register(OtherOwner, new TestTransport("tcp"), out err), "builtin transport override rejected");
						check(MultiplayerTransports.Register(OtherOwner, new TestTransport("mp_other:second_tp"), out err), "second valid other-owner transport accepted");
						check(!MultiplayerSyncModels.Register(OtherOwner, new TestSyncModel(), out err), "sync model namespace enforced");
						using (ModContext.Activate(new ModOwner(Owner, "MPSelfTest", asm)))
						{
							check(ModMultiplayer.TryRegisterMode(DefineDuel(), CreateDuelCallbacks(), out err), "same owner re-register overwrites mode");
						}
					}
					MultiplayerModeDefinition badDef = DefineDuel();
					badDef.Id = "no_colon";
					check(!badDef.Validate(out err), "mode id namespace validated");
					badDef = new MultiplayerModeDefinition { Id = "mp_self:bad", MinPlayers = 2, MaxPlayers = 2, Slots = new MultiplayerSlotDefinition[] { new MultiplayerSlotDefinition("p1", "t", "f") } };
					check(!badDef.Validate(out err) && err.Contains("槽位"), "mode slot count validated");
					MultiplayerModeDefinition badCmds = DefineDuel();
					badCmds.Commands = new string[] { "a", "a" };
					check(!badCmds.Validate(out err) && err.Contains("重复"), "duplicate command declarations rejected");
				}

				// ---------- 3) 线级握手拒绝（原始 Loopback 连接） ----------
				RunRawWireRejectChecks(check);

				// ---------- 4) Loopback 完整对局主流程 ----------
				RunMainDuelFlow(check);

				// ---------- 5) 观战者命令拒绝 ----------
				RunSpectatorFlow(check);

				// ---------- 5b) HostAuthoritative：房主独占模拟、客户端仅应用权威快照 ----------
				RunAuthoritativeFlow(check);

				// ---------- 6) 限流 / 载荷上限 / 暂停中命令拒绝 ----------
				RunRateLimitFlow(check);

				// ---------- 7) 模式 EndMatch + 结果 + 回放校验 + 结束后断开 ----------
				RunEndAndReplayFlow(check);

				// ---------- 8) 断线宽限过期 ----------
				RunGraceExpiryFlow(check);

				// ---------- 9) 模式回调异常隔离 ----------
				RunModeExceptionFlow(check);

				// ---------- 10) TCP 传输与会话端到端 ----------
				RunTcpFlow(check);

				// ---------- 11) 棋盘子 MOD 状态捕获/恢复 ----------
				RunBoardStateRoundtrip(check);

				// ---------- 12) Owner 清理（模式/传输/同步模型/会话/监听器） ----------
				int sessionsBefore = 0;
				MultiplayerSession[] activeBefore = ModMultiplayer.GetActiveSessions();
				for (int i = 0; i < activeBefore.Length; i++) if (activeBefore[i] != null && activeBefore[i].OwnerId == Owner) sessionsBefore++;
				ModLoader.CleanupOwnerRuntime(Owner, null, null);
				ModLoader.CleanupOwnerRuntime(OtherOwner, null, null);
				MultiplayerModeEntry entry;
				check(!MultiplayerRegistry.TryGetMode(DuelModeId, out entry), "cleanup removes duel mode");
				check(!MultiplayerRegistry.TryGetMode(ArenaModeId, out entry), "cleanup removes arena mode");
				check(MultiplayerSyncModels.Resolve("mp_self:custom_sync") == null, "cleanup removes custom sync model");
				check(Array.IndexOf(MultiplayerTransports.GetIds(), "mp_other:test_tp") < 0, "cleanup removes other owner transport");
				int leftoverSessions = 0;
				MultiplayerSession[] activeAfter = ModMultiplayer.GetActiveSessions();
				for (int i = 0; i < activeAfter.Length; i++) if (activeAfter[i] != null && activeAfter[i].OwnerId == Owner) leftoverSessions++;
				check(leftoverSessions == 0, "cleanup closes owned sessions [" + leftoverSessions + "]");
				check(LoopbackTransport.ActiveListenerCount == baselineListeners, "cleanup releases loopback listeners [" + LoopbackTransport.ActiveListenerCount + "/" + baselineListeners + "]");
				check(MultiplayerRegistry.GetModeDefinitions().Length <= baselineModes, "cleanup restores mode registry size");
				check(sessionsBefore >= 0, "cleanup sanity");
			}
			catch (Exception ex)
			{
				failed++;
				fails.Add("exception: " + ex.GetType().Name + ": " + ex.Message);
			}
			theReport.AppendLine("联机自检: " + (failed == 0 ? "通过" : "失败！") + " (" + passed + " passed, " + failed + " failed)"
				+ (fails.Count > 0 ? " [" + string.Join("; ", fails.ToArray()) + "]" : string.Empty));
			return failed == 0;
		}

		// =====================================================================
		// 1) 纯函数检查
		// =====================================================================
		private static void RunProtocolUnitChecks(Action<bool, string> check)
		{
			MultiplayerEnvelope env = new MultiplayerEnvelope(MultiplayerMessageTypes.Hello, new JObject { { "a", 1 }, { "s", "中文" } }, 7);
			byte[] bytes = env.ToBytes();
			MultiplayerEnvelope parsed;
			string err;
			bool ok = MultiplayerEnvelope.TryFromBytes(bytes, out parsed, out err);
			check(ok && parsed.Seq == 7 && parsed.Type == MultiplayerMessageTypes.Hello && MultiplayerJson.GetInt(parsed.Body, "a") == 1 && MultiplayerJson.GetString(parsed.Body, "s") == "中文", "envelope roundtrip [" + err + "]");
			check(MultiplayerMessageTypes.IsKnown("hello") && MultiplayerMessageTypes.IsKnown("tick_batch") && !MultiplayerMessageTypes.IsKnown("nope") && !MultiplayerMessageTypes.IsKnown(null), "known message types");

			JToken token;
			check(!MultiplayerEnvelope.TryFromJson("{\"v\":1,\"type\":\"nope\",\"seq\":1,\"body\":{}}", out parsed, out err) && err.Contains("unknown_type"), "unknown envelope type rejected");
			check(!MultiplayerEnvelope.TryFromJson("{\"v\":2,\"type\":\"hello\",\"seq\":1,\"body\":{}}", out parsed, out err) && err.Contains("envelope_version"), "envelope version rejected");
			check(!MultiplayerEnvelope.TryFromJson("{\"v\":1,\"type\":\"hello\",\"seq\":1}", out parsed, out err) && err.Contains("missing_body"), "missing body rejected");
			check(!MultiplayerEnvelope.TryFromJson("{\"v\":1,\"type\":\"hello\",\"seq\":1,\"body\":{}} tail", out parsed, out err), "trailing content rejected");
			check(!MultiplayerEnvelope.TryFromJson("[1,2,3]", out parsed, out err) && err.Contains("not_object"), "non-object envelope rejected");

			string deep = "{\"v\":1,\"type\":\"hello\",\"seq\":1,\"body\":{\"a\":" + new string('[', 40) + new string(']', 40) + "}}";
			check(!MultiplayerEnvelope.TryFromJson(deep, out parsed, out err), "deep json rejected");

			byte[] badUtf8 = new byte[] { 0x7b, 0xff, 0xfe, 0x7d };
			check(!MultiplayerJson.TryParseBytes(badUtf8, 1024, 8, out token, out err) && err == "invalid_utf8", "invalid utf8 rejected");
			string oversize = "{\"v\":1,\"type\":\"hello\",\"seq\":1,\"body\":{\"x\":\"" + new string('a', MultiplayerProtocol.MaxPayloadBytes + 16) + "\"}}";
			check(!MultiplayerEnvelope.TryFromJson(oversize, out parsed, out err) && err.StartsWith("too_large"), "oversize payload rejected");

			byte[] payload = Encoding.UTF8.GetBytes("frame-payload");
			byte[] frame = MultiplayerProtocol.EncodeFrame(payload);
			using (System.IO.MemoryStream ms = new System.IO.MemoryStream())
			{
				ms.Write(frame, 0, frame.Length);
				ms.Position = 0;
				byte[] read = MultiplayerProtocol.ReadFrame(ms, 1024, out err);
				check(read != null && read.Length == payload.Length, "frame read back");
				byte[] eof = MultiplayerProtocol.ReadFrame(ms, 1024, out err);
				check(eof == null && err == "eof", "frame eof reported");
			}
			using (System.IO.MemoryStream ms = new System.IO.MemoryStream())
			{
				ms.Write(new byte[] { 0, 0, 0x10, 0x00 }, 0, 4);
				ms.Position = 0;
				byte[] over = MultiplayerProtocol.ReadFrame(ms, 1024, out err);
				check(over == null && err != null && err.StartsWith("invalid_length"), "frame length limit enforced [" + (over == null ? "null" : over.Length.ToString()) + "/" + (err ?? "null") + "]");
			}
			check(MultiplayerProtocol.Sha256Hex("abc") == "ba7816bf8f01cfea414140de5dae2223b00361a396177a9cb410ff61f20015ad", "sha256 helper");
			check(MultiplayerProtocol.Truncate("abcdef", 5).Length <= 5, "truncate helper");
		}

		private static void RunContentStampChecks(Action<bool, string> check)
		{
			MultiplayerContentStamp a = MultiplayerContentStamp.Capture(DuelModeId, "1.0.0");
			MultiplayerContentStamp b = MultiplayerContentStamp.Capture(DuelModeId, "1.0.0");
			MultiplayerContentStamp c = MultiplayerContentStamp.Capture(DuelModeId, "2.0.0");
			string detail = string.Empty;
			check(a.ComputeDigest() == b.ComputeDigest() && MultiplayerContentStamp.Compare(a, b, out detail), "content stamp equal [" + detail + "]");
			check(!MultiplayerContentStamp.Compare(a, c, out detail) && detail.Contains("模式版本"), "content stamp mode version mismatch");
			MultiplayerContentStamp d = MultiplayerContentStamp.Capture(DuelModeId, "1.0.0");
			d.ModsDigest = "tampered";
			check(!MultiplayerContentStamp.Compare(a, d, out detail) && detail.Contains("MOD"), "content stamp mods mismatch");
			MultiplayerContentStamp e = MultiplayerContentStamp.Capture("other:mode", "1.0.0");
			check(!MultiplayerContentStamp.Compare(a, e, out detail) && detail.Contains("模式"), "content stamp mode id mismatch");
			check(MultiplayerContentStamp.FromJObject(a.ToJObject()).ComputeDigest() == a.ComputeDigest(), "content stamp json roundtrip");
		}

		private static void RunMatchStateChecks(Action<bool, string> check)
		{
			MultiplayerRng rng = new MultiplayerRng(42);
			ulong v1 = rng.NextUInt64();
			int n1 = rng.NextInt(100);
			string stateHex = rng.GetStateHex();
			ulong v2 = rng.NextUInt64();
			MultiplayerRng clone = new MultiplayerRng(999);
			bool restored = clone.RestoreStateHex(stateHex);
			check(restored && clone.NextUInt64() == v2, "rng state hex restore");
			MultiplayerRng freshA = new MultiplayerRng(42);
			MultiplayerRng freshB = new MultiplayerRng(42);
			check(freshA.NextInt(100) == freshB.NextInt(100) && freshA.NextUInt64() == freshB.NextUInt64() && freshA.NextUInt64() != 0, "rng deterministic first draws");

			Dictionary<string, MultiplayerParticipant> parts = new Dictionary<string, MultiplayerParticipant>();
			parts["p1"] = new MultiplayerParticipant { PlayerId = "p1", TeamId = "red", FactionId = "a", Active = true };
			parts["p2"] = new MultiplayerParticipant { PlayerId = "p2", TeamId = "blue", FactionId = "b", Active = true };
			Func<string, MultiplayerParticipant> lookup = delegate(string id) { MultiplayerParticipant p; return id != null && parts.TryGetValue(id, out p) ? p : null; };
			MultiplayerEntityStore store = new MultiplayerEntityStore(lookup);
			MultiplayerEntity e1 = store.Spawn("p1", "unit", 1, 2, 10, "d1");
			MultiplayerEntity e2 = store.Spawn("p2", "unit", 3, 4, 10, "d2");
			MultiplayerEntity e3 = store.Spawn("p1", "unit", 5, 6, 10, null);
			check(e1 != null && e2 != null && e3 != null && e1.Id != e2.Id && e1.TeamId == "red" && e2.FactionId == "b", "entity spawn inherits participant team/faction");
			check(store.AreEnemies(e1, e2) && !store.AreEnemies(e1, e3), "default team relation");
			check(!store.CanTarget(e1.Id, e3.Id) && store.CanTarget(e1.Id, e2.Id), "can target respects relations");
			store.SetFactionRelation("a", "b", MultiplayerTeamRelation.Friendly);
			check(!store.AreEnemies(e1, e2) && store.GetRelation(e1, e2) == MultiplayerTeamRelation.Friendly, "explicit faction relation override");
			store.SetTeamRelation("red", "blue", MultiplayerTeamRelation.Hostile);
			check(store.GetRelation(e1, e2) == MultiplayerTeamRelation.Friendly, "faction override precedence over team override");
			store.ClearCustomRelations();
			check(store.AreEnemies(e1, e2), "custom relations cleared");
			MultiplayerEntity neutral = store.Spawn("p1", "neutral", 0, 0, 5, null, "solo", "");
			check(neutral.FactionId == "solo" && neutral.TeamId == "" && store.AreEnemies(e1, neutral), "explicit faction override on spawn");
			check(e2.Damage(4) == 4 && e2.Hp == 6 && e2.Heal(2) == 2 && e2.Hp == 8, "entity damage/heal");
			e2.Kill();
			check(!e2.IsAlive && !store.CanTarget(e1.Id, e2.Id), "dead entity cannot be targeted");

			MultiplayerMatchState ms1 = new MultiplayerMatchState(lookup);
			ms1.Reset(77);
			ms1.Players.Get("p1").SetInt("score", 5);
			ms1.Players.Get("p2").SetString("name", "x");
			ms1.Entities.Spawn("p1", "kind", 3, 4, 10, "d", "f", "t");
			ms1.Rng.NextUInt64();
			MultiplayerMatchState ms2 = new MultiplayerMatchState(lookup);
			ms2.Reset(77);
			ms2.Players.Get("p1").SetInt("score", 1);
			ms2.Rng.NextUInt64();
			string applyErr;
			bool applied = ms2.Apply(ms1.ToJObject(), out applyErr);
			check(applied && ms2.CanonicalString() == ms1.CanonicalString(), "match state snapshot roundtrip canonical [" + applyErr + "]");
			check(ms1.Players.Get("p1").TrySpend("score", 4) && ms1.Players.Get("p1").GetInt("score") == 1 && !ms1.Players.Get("p1").TrySpend("score", 10), "player state spend");
			ms1.Players.Get("p1").SetInt("zeroed", 0);
			check(!ms1.Players.Get("p1").HasKey("zeroed"), "zero numeric not stored");

			MultiplayerSnapshot snap = new MultiplayerSnapshot();
			snap.Tick = 5; snap.Seed = 9; snap.State = "running"; snap.MatchState = new JObject(); snap.ModeState = "x"; snap.Hash = "abc";
			MultiplayerSnapshot sp2;
			string serr;
			check(MultiplayerSnapshot.TryParse(snap.ToJson(), out sp2, out serr) && sp2.Tick == 5 && sp2.Seed == 9 && sp2.Hash == "abc" && sp2.ModeState == "x", "snapshot json roundtrip");
			snap.Version = 99;
			check(!MultiplayerSnapshot.TryParse(snap.ToJson(), out sp2, out serr), "snapshot version rejected");
			check(!MultiplayerSnapshot.TryParse("{\"v\":1,\"tick\":1,\"seed\":1,\"state\":\"running\"}", out sp2, out serr) && serr.Contains("match_state"), "snapshot missing matchState rejected");
		}

		private static void RunSyncModelChecks(Action<bool, string> check)
		{
			IMultiplayerSyncModel sync = MultiplayerSyncModels.Resolve(MultiplayerSyncModels.HostOrderedReplicated);
			check(sync != null && sync.Id == MultiplayerSyncModels.HostOrderedReplicated, "builtin sync model resolved");
			check(sync.ScheduleTick(10, 2) == 12 && sync.ScheduleTick(10, 0) == 11 && sync.ScheduleTick(10, 999) >= 11, "sync model schedules future ticks");
			check(sync.ShouldHashTick(10, 10) && !sync.ShouldHashTick(11, 10) && !sync.ShouldHashTick(0, 10), "sync model hash interval");
			check(sync.RequiresDeterministicSimulation && sync.SupportsSnapshotResync && sync.SupportsReconnect, "sync model capabilities");
			IMultiplayerSyncModel auth = MultiplayerSyncModels.Resolve(MultiplayerSyncModels.HostAuthoritative);
			check(auth != null && auth.Id == MultiplayerSyncModels.HostAuthoritative && !auth.RequiresDeterministicSimulation
				&& auth.SupportsSnapshotResync && auth.SupportsReconnect, "host authoritative sync model resolved");
			check(auth.ScheduleTick(10, 2) == 12 && auth.ScheduleTick(10, 0) == 11, "host authoritative schedules future ticks");
			string[] syncIds = MultiplayerSyncModels.GetIds();
			check(Array.IndexOf(syncIds, MultiplayerSyncModels.HostAuthoritative) >= 0 && Array.IndexOf(syncIds, MultiplayerSyncModels.HostOrderedReplicated) >= 0, "builtin sync model ids listed");
			check(MultiplayerSyncModels.Resolve("missing:model") == null, "unknown sync model returns null");
			check(MultiplayerTransports.Resolve("loopback") != null && MultiplayerTransports.Resolve("tcp") != null && MultiplayerTransports.Resolve("missing") == null, "transport resolution");
		}

		// =====================================================================
		// 模式定义与回调
		// =====================================================================
		private static MultiplayerModeDefinition DefineDuel()
		{
			MultiplayerModeDefinition def = new MultiplayerModeDefinition();
			def.Id = DuelModeId;
			def.DisplayName = "联机自检对决";
			def.Version = "1.0.0";
			def.MinPlayers = 2;
			def.MaxPlayers = 2;
			def.Slots = new MultiplayerSlotDefinition[]
			{
				new MultiplayerSlotDefinition("p1", "red", "a", "红方"),
				new MultiplayerSlotDefinition("p2", "blue", "b", "蓝方"),
				new MultiplayerSlotDefinition("spec", "spec", "spec", "观战", true)
			};
			def.Commands = new string[] { "add", "forbid", "ping" };
			def.SupportedSyncModels = new string[] { MultiplayerSyncModels.HostOrderedReplicated };
			def.RequiresDeterministicSimulation = true;
			return def;
		}

		private static MultiplayerModeDefinition DefineArena()
		{
			MultiplayerModeDefinition def = new MultiplayerModeDefinition();
			def.Id = ArenaModeId;
			def.DisplayName = "联机自检单人+观战";
			def.Version = "1.0.0";
			def.MinPlayers = 1;
			def.MaxPlayers = 1;
			def.Slots = new MultiplayerSlotDefinition[]
			{
				new MultiplayerSlotDefinition("p1", "red", "a", "主机"),
				new MultiplayerSlotDefinition("spec", "spec", "spec", "观战", true)
			};
			def.Commands = new string[] { "add" };
			def.SupportedSyncModels = new string[] { MultiplayerSyncModels.HostOrderedReplicated };
			def.RequiresDeterministicSimulation = true;
			return def;
		}

		private static MultiplayerModeDefinition DefineThrower()
		{
			MultiplayerModeDefinition def = new MultiplayerModeDefinition();
			def.Id = ThrowModeId;
			def.DisplayName = "回调异常模式";
			def.Version = "1.0.0";
			def.MinPlayers = 1;
			def.MaxPlayers = 1;
			def.Slots = new MultiplayerSlotDefinition[] { new MultiplayerSlotDefinition("p1", "red", "a", "主机") };
			def.Commands = new string[0];
			def.SupportedSyncModels = new string[] { MultiplayerSyncModels.HostOrderedReplicated };
			def.RequiresDeterministicSimulation = true;
			return def;
		}

		private static MultiplayerModeDefinition DefineAuthMode()
		{
			MultiplayerModeDefinition def = new MultiplayerModeDefinition();
			def.Id = AuthModeId;
			def.DisplayName = "房主权威快照模式";
			def.Version = "1.0.0";
			def.MinPlayers = 2;
			def.MaxPlayers = 2;
			def.Slots = new MultiplayerSlotDefinition[]
			{
				new MultiplayerSlotDefinition("p1", "red", "a", "红方"),
				new MultiplayerSlotDefinition("p2", "blue", "b", "蓝方"),
				new MultiplayerSlotDefinition("spec", "spec", "spec", "观战", true)
			};
			def.Commands = new string[] { "add", "ping" };
			def.SupportedSyncModels = new string[] { MultiplayerSyncModels.HostOrderedReplicated, MultiplayerSyncModels.HostAuthoritative };
			def.RequiresDeterministicSimulation = false;
			return def;
		}

		private static MultiplayerModeCallbacks CreateAuthCallbacks()
		{
			MultiplayerModeCallbacks cb = new MultiplayerModeCallbacks();
			cb.OnSessionStart = delegate(MultiplayerModeContext ctx)
			{
				MultiplayerParticipant[] ps = ctx.Participants;
				for (int i = 0; i < ps.Length; i++)
				{
					if (ps[i] == null || ps[i].IsSpectator || !ps[i].Active) continue;
					ctx.GetPlayer(ps[i].PlayerId).SetInt("score", 0);
				}
			};
			cb.ValidateCommand = delegate(MultiplayerModeContext ctx, MultiplayerParticipant p, string type, string payload, out string reason)
			{
				reason = null;
				if (p == null || p.IsSpectator) { reason = "spectator"; return false; }
				if (type == "ping") return true;
				if (type != "add") { reason = "unknown_command"; return false; }
				JObject o;
				try { o = JObject.Parse(payload ?? "{}"); } catch { reason = "bad_payload"; return false; }
				int n = MultiplayerJson.GetInt(o, "n", -1);
				if (n <= 0 || n > 10) { reason = "n_out_of_range"; return false; }
				return true;
			};
			cb.OnCommand = delegate(MultiplayerModeContext ctx, MultiplayerParticipant p, string type, string payload)
			{
				if (!ctx.IsHost) { Interlocked.Increment(ref sAuthClientCommandCalls); return; }
				if (p == null || p.IsSpectator || type != "add") return;
				int n = 0;
				try { n = MultiplayerJson.GetInt(JObject.Parse(payload ?? "{}"), "n", 0); } catch { n = 0; }
				ctx.GetPlayer(p.PlayerId).AddInt("score", n);
			};
			cb.OnTick = delegate(MultiplayerModeContext ctx, long tick)
			{
				if (!ctx.IsHost) { Interlocked.Increment(ref sAuthClientTickCalls); return; }
				Interlocked.Increment(ref sAuthHostTickCalls);
				if (tick < 20) return;
				MultiplayerParticipant[] ps = ctx.Participants;
				string bestId = string.Empty;
				long best = long.MinValue;
				for (int i = 0; i < ps.Length; i++)
				{
					MultiplayerParticipant p = ps[i];
					if (p == null || p.IsSpectator) continue;
					long score = ctx.GetPlayer(p.PlayerId).GetLong("score", 0);
					if (score > best) { best = score; bestId = p.PlayerId; }
				}
				if (!string.IsNullOrEmpty(bestId)) ctx.EndMatch("{\"winner\":\"" + bestId + "\",\"reason\":\"score\"}");
				else ctx.EndMatch("{\"winner\":\"\",\"reason\":\"draw\"}");
			};
			cb.CaptureState = delegate(MultiplayerModeContext ctx)
			{
				StringBuilder sb = new StringBuilder();
				string[] ids = ctx.Players.PlayerIds;
				for (int i = 0; i < ids.Length; i++) sb.Append(ids[i]).Append('=').Append(ctx.Players.Get(ids[i]).GetLong("score", 0)).Append(';');
				return sb.ToString();
			};
			cb.RestoreState = delegate(MultiplayerModeContext ctx, string state)
			{
				if (!ctx.IsHost) Interlocked.Increment(ref sAuthClientRestoreCalls);
				if (string.IsNullOrEmpty(state)) return;
				string[] parts = state.Split(new char[] { ';' }, StringSplitOptions.RemoveEmptyEntries);
				for (int i = 0; i < parts.Length; i++)
				{
					int eq = parts[i].IndexOf('=');
					if (eq <= 0) continue;
					long score;
					if (long.TryParse(parts[i].Substring(eq + 1), out score)) ctx.GetPlayer(parts[i].Substring(0, eq)).SetLong("score", score);
				}
			};
			cb.ComputeStateHash = delegate(MultiplayerModeContext ctx)
			{
				StringBuilder sb = new StringBuilder();
				string[] ids = ctx.Players.PlayerIds;
				for (int i = 0; i < ids.Length; i++) sb.Append(ids[i]).Append(':').Append(ctx.Players.Get(ids[i]).GetLong("score", 0)).Append(',');
				return sb.ToString();
			};
			return cb;
		}

		private static MultiplayerModeCallbacks CreateDuelCallbacks()
		{
			MultiplayerModeCallbacks cb = new MultiplayerModeCallbacks();
			cb.OnSessionStart = delegate(MultiplayerModeContext ctx)
			{
				MultiplayerParticipant[] ps = ctx.Participants;
				for (int i = 0; i < ps.Length; i++)
				{
					if (ps[i] == null || ps[i].IsSpectator || !ps[i].Active) continue;
					ctx.GetPlayer(ps[i].PlayerId).SetInt("score", 0);
				}
			};
			cb.ValidateCommand = delegate(MultiplayerModeContext ctx, MultiplayerParticipant p, string type, string payload, out string reason)
			{
				reason = null;
				if (p == null) { reason = "no_participant"; return false; }
				if (type == "forbid") { reason = "forbid_by_mode"; return false; }
				if (type == "add")
				{
					JObject o;
					try { o = JObject.Parse(payload); } catch { reason = "bad_payload"; return false; }
					int n = MultiplayerJson.GetInt(o, "n", -1);
					if (n <= 0 || n > 100) { reason = "n_out_of_range"; return false; }
				}
				return true;
			};
			cb.OnCommand = delegate(MultiplayerModeContext ctx, MultiplayerParticipant p, string type, string payload)
			{
				if (p == null) return;
				if (type == "add")
				{
					int n = 0;
					try { n = MultiplayerJson.GetInt(JObject.Parse(payload), "n", 0); } catch { n = 0; }
					MultiplayerPlayerState st = ctx.GetPlayer(p.PlayerId);
					st.AddInt("score", n);
					st.AddInt("cmds", 1);
					int roll = ctx.Rng.NextInt(1000);
					st.AddInt("rng", roll);
					if ((roll & 1) == 0)
					{
						MultiplayerEntity e = ctx.Entities.Spawn(p.PlayerId, "unit", roll, ctx.Rng.NextInt(5), 10);
						if (e != null) e.Data = "v1";
					}
				}
				else if (type == "ping")
				{
					if (ctx.IsHost) ctx.SendEvent("mode.ping", payload);
				}
			};
			cb.OnTick = delegate(MultiplayerModeContext ctx, long tick)
			{
				if (!ctx.IsHost && sSabotageClientTicks > 0)
				{
					sSabotageClientTicks--;
					MultiplayerParticipant lp = ctx.LocalPlayer;
					if (lp != null) ctx.GetPlayer(lp.PlayerId).AddInt("score", 999);
				}
				string[] ids = ctx.Players.PlayerIds;
				for (int i = 0; i < ids.Length; i++)
				{
					MultiplayerPlayerState st = ctx.Players.Get(ids[i]);
					st.AddInt("ticks", 1);
					st.AddInt("rng", ctx.Rng.NextInt(100));
				}
				if (sEndScore > 0)
				{
					string winner = null;
					for (int i = 0; i < ids.Length; i++)
					{
						if (ctx.Players.Get(ids[i]).GetLong("score", 0) >= sEndScore) { winner = ids[i]; break; }
					}
					if (winner != null) ctx.EndMatch("{\"winner\":\"" + winner + "\"}");
				}
			};
			cb.CaptureState = delegate(MultiplayerModeContext ctx)
			{
				StringBuilder sb = new StringBuilder();
				string[] ids = ctx.Players.PlayerIds;
				for (int i = 0; i < ids.Length; i++) sb.Append(ids[i]).Append('=').Append(ctx.Players.Get(ids[i]).GetLong("score", 0)).Append(';');
				return sb.ToString();
			};
			cb.RestoreState = delegate(MultiplayerModeContext ctx, string state)
			{
				if (string.IsNullOrEmpty(state)) return;
				string[] parts = state.Split(new char[] { ';' }, StringSplitOptions.RemoveEmptyEntries);
				for (int i = 0; i < parts.Length; i++)
				{
					int eq = parts[i].IndexOf('=');
					if (eq <= 0) continue;
					string pid = parts[i].Substring(0, eq);
					long score;
					if (long.TryParse(parts[i].Substring(eq + 1), out score)) ctx.GetPlayer(pid).SetLong("score", score);
				}
			};
			cb.ComputeStateHash = delegate(MultiplayerModeContext ctx)
			{
				StringBuilder sb = new StringBuilder();
				string[] ids = ctx.Players.PlayerIds;
				for (int i = 0; i < ids.Length; i++) sb.Append(ids[i]).Append(':').Append(ctx.Players.Get(ids[i]).GetLong("score", 0)).Append(',');
				return sb.ToString();
			};
			cb.OnEphemeralEvent = delegate(MultiplayerModeContext ctx, string type, string payload) { };
			return cb;
		}

		// =====================================================================
		// 配置/通用辅助
		// =====================================================================
		private static string NextChannel()
		{
			sChannelCounter++;
			return "mp_selftest_" + sChannelCounter + "_" + Guid.NewGuid().ToString("N").Substring(0, 8);
		}

		private static MultiplayerSessionConfig NewHostConfig(string theModeId, string theChannel, int theTickRate, int theHashInterval, int theCommandsPerSecond, int theMaxPayload)
		{
			MultiplayerSessionConfig cfg = new MultiplayerSessionConfig();
			cfg.DisplayName = "Host";
			cfg.ModeId = theModeId;
			cfg.TransportId = "loopback";
			cfg.Channel = theChannel;
			cfg.SyncModelId = MultiplayerSyncModels.HostOrderedReplicated;
			cfg.TickRate = theTickRate;
			cfg.InputDelayTicks = 2;
			cfg.HashIntervalTicks = theHashInterval;
			cfg.SessionSeed = 12345;
			cfg.ReconnectGraceMs = 4000;
			cfg.PeerTimeoutMs = 20000;
			cfg.HeartbeatIntervalMs = 5000;
			cfg.ConnectTimeoutMs = 3000;
			cfg.MaxCommandPayloadBytes = theMaxPayload;
			cfg.CommandsPerSecond = theCommandsPerSecond;
			cfg.MaxCommandsPerBatch = MultiplayerProtocol.MaxCommandsPerBatch;
			return cfg;
		}

		private static MultiplayerSessionConfig NewClientConfig(string theModeId, string theChannel)
		{
			MultiplayerSessionConfig cfg = new MultiplayerSessionConfig();
			cfg.DisplayName = "Guest";
			cfg.ModeId = theModeId;
			cfg.TransportId = "loopback";
			cfg.Channel = theChannel;
			cfg.SyncModelId = MultiplayerSyncModels.HostOrderedReplicated;
			cfg.TickRate = 50;
			cfg.InputDelayTicks = 2;
			cfg.HashIntervalTicks = 10;
			cfg.ReconnectGraceMs = 4000;
			cfg.PeerTimeoutMs = 20000;
			cfg.HeartbeatIntervalMs = 5000;
			cfg.ConnectTimeoutMs = 3000;
			cfg.MaxCommandPayloadBytes = 512;
			cfg.CommandsPerSecond = 1000;
			return cfg;
		}

		private static void PumpZero(params MultiplayerSession[] theSessions)
		{
			for (int i = 0; i < theSessions.Length; i++) if (theSessions[i] != null) theSessions[i].Update(0.0);
		}

		private static bool WaitZero(Func<bool> theCondition, int theMaxIterations, int theSleepMs, params MultiplayerSession[] theSessions)
		{
			for (int i = 0; i < theMaxIterations; i++)
			{
				PumpZero(theSessions);
				if (theCondition()) return true;
				if (theSleepMs > 0) Thread.Sleep(theSleepMs);
			}
			return theCondition();
		}

		private static void StepTicks(MultiplayerSession theHost, MultiplayerSession theClient, int theTicks)
		{
			double dt = 1.0 / Math.Max(1, theHost.TickRate);
			for (int i = 0; i < theTicks; i++)
			{
				theHost.Update(dt);
				if (theClient != null) theClient.Update(dt);
			}
		}

		private static void SafeClose(MultiplayerSession theSession)
		{
			if (theSession == null) return;
			try { theSession.Dispose(); } catch { }
		}

		/// <summary>创建一个已进入 Running 的 Loopback 双人对局（主机 + 1 客户端）。</summary>
		private static bool CreateRunningPair(Action<bool, string> check, string thePrefix, MultiplayerSessionConfig theHostCfg, MultiplayerSessionConfig theClientCfg, out MultiplayerSession theHost, out MultiplayerSession theClient)
		{
			theHost = null;
			theClient = null;
			string err;
			MultiplayerSession h = ModMultiplayer.StartHost(theHostCfg, out err);
			theHost = h;
			check(h != null, thePrefix + " host started [" + err + "]");
			if (h == null) return false;
			MultiplayerSession c = ModMultiplayer.Connect(theClientCfg, out err);
			theClient = c;
			check(c != null, thePrefix + " client connected [" + err + "]");
			if (c == null) return false;
			bool joined = WaitZero(delegate { return c.State == MultiplayerSessionState.Lobby; }, 100, 1, h, c);
			check(joined, thePrefix + " client joined lobby [" + c.State + "/" + c.LastError + "]");
			if (!joined) return false;
			c.SetReady(true);
			bool ready = WaitZero(delegate { string r; return h.CanStartMatch(out r); }, 100, 1, h, c);
			check(ready, thePrefix + " both ready");
			if (!ready) return false;
			bool started = h.StartMatch();
			check(started, thePrefix + " start match [" + h.LastError + "]");
			if (!started) return false;
			bool running = WaitZero(delegate { return h.State == MultiplayerSessionState.Running && c.State == MultiplayerSessionState.Running; }, 150, 1, h, c);
			check(running, thePrefix + " both running [" + h.State + "/" + c.State + "]");
			return running;
		}

		// =====================================================================
		// 2) 线级握手拒绝
		// =====================================================================
		private static JObject RawHelloBody(string theProtocol, string theModeId, string theModeVersion, string theModsDigestOverride, string theReconnectToken)
		{
			JObject stamp = MultiplayerContentStamp.Capture(DuelModeId, "1.0.0").ToJObject();
			if (theModsDigestOverride != null) stamp["modsDigest"] = theModsDigestOverride;
			JObject body = new JObject();
			body["protocol"] = theProtocol ?? MultiplayerProtocol.ProtocolId;
			body["gameVersion"] = MultiplayerProtocol.GameVersion;
			body["modeId"] = theModeId ?? DuelModeId;
			body["modeVersion"] = theModeVersion ?? "1.0.0";
			body["name"] = "Raw";
			body["preferredSlot"] = string.Empty;
			body["stamp"] = stamp;
			body["reconnectToken"] = theReconnectToken ?? string.Empty;
			return body;
		}

		private static string RawSendAndReadReject(MultiplayerSession theHost, string theChannel, byte[] theBytes)
		{
			IMultiplayerTransport lb = MultiplayerTransports.Resolve("loopback");
			IMultiplayerConnection c = lb.ConnectAsync(new MultiplayerEndpointOptions { Channel = theChannel }, CancellationToken.None).GetAwaiter().GetResult();
			try
			{
				if (!c.Send(theBytes)) return "<send_failed>";
				for (int i = 0; i < 120; i++)
				{
					theHost.Update(0.0);
					byte[] payload;
					while (c.TryReceive(out payload))
					{
						MultiplayerEnvelope env;
						string perr;
						if (MultiplayerEnvelope.TryFromBytes(payload, out env, out perr) && env.Type == MultiplayerMessageTypes.Reject)
							return MultiplayerJson.GetString(env.Body, "code", string.Empty);
					}
					if (!c.IsOpen) break;
					Thread.Sleep(1);
				}
			}
			finally { try { c.Close(MultiplayerDisconnectReason.LocalClosed, "raw_done"); } catch { } }
			return null;
		}

		private static string RawHelloReject(MultiplayerSession theHost, string theChannel, JObject theHelloBody)
		{
			return RawSendAndReadReject(theHost, theChannel, new MultiplayerEnvelope(MultiplayerMessageTypes.Hello, theHelloBody, 1).ToBytes());
		}

		private static void RunRawWireRejectChecks(Action<bool, string> check)
		{
			string channel = NextChannel();
			MultiplayerSession host = null;
			try
			{
				using (ModContext.Activate(new ModOwner(Owner, "MPSelfTest", typeof(ModMultiplayerSelfTest).Assembly)))
				{
					host = ModMultiplayer.StartHost(NewHostConfig(DuelModeId, channel, 50, 10, 1000, 512), out string err);
					check(host != null && host.State == MultiplayerSessionState.Lobby, "raw host lobby [" + err + "]");
				}
				if (host == null) return;
				check(RawHelloReject(host, channel, RawHelloBody("pvz-mp/0", null, null, null, null)) == MultiplayerRejectCodes.ProtocolMismatch, "wire protocol mismatch rejected");
				check(RawHelloReject(host, channel, RawHelloBody(null, "other:mode", null, null, null)) == MultiplayerRejectCodes.ModeNotFound, "wire mode not found rejected");
				check(RawHelloReject(host, channel, RawHelloBody(null, null, "9.9.9", null, null)) == MultiplayerRejectCodes.ModeVersionMismatch, "wire mode version mismatch rejected");
				check(RawHelloReject(host, channel, RawHelloBody(null, null, null, "deadbeef", null)) == MultiplayerRejectCodes.ContentMismatch, "wire content mismatch rejected");
				check(RawHelloReject(host, channel, RawHelloBody(null, null, null, null, "bogus_token")) == MultiplayerRejectCodes.InvalidReconnect, "wire invalid reconnect rejected");
				check(RawSendAndReadReject(host, channel, Encoding.UTF8.GetBytes("this is not json")) == MultiplayerRejectCodes.ProtocolError, "malformed envelope rejected");
				check(host.Participants.Length == 1, "rejected raw clients never join roster");
				// 未握手直接发命令 → 拒绝 bad_request
				IMultiplayerTransport lb = MultiplayerTransports.Resolve("loopback");
				IMultiplayerConnection c = lb.ConnectAsync(new MultiplayerEndpointOptions { Channel = channel }, CancellationToken.None).GetAwaiter().GetResult();
				try
				{
					c.Send(new MultiplayerEnvelope(MultiplayerMessageTypes.Command, new JObject { { "seq", 1 }, { "type", "add" }, { "payload", "{}" } }, 1).ToBytes());
					string code = null;
					for (int i = 0; i < 120 && code == null; i++)
					{
						host.Update(0.0);
						byte[] payload;
						while (c.TryReceive(out payload))
						{
							MultiplayerEnvelope env; string perr;
							if (MultiplayerEnvelope.TryFromBytes(payload, out env, out perr) && env.Type == MultiplayerMessageTypes.Reject) code = MultiplayerJson.GetString(env.Body, "code", null);
						}
						if (code == null) Thread.Sleep(1);
					}
					check(code == MultiplayerRejectCodes.BadRequest, "unauthenticated command rejected bad_request [" + code + "]");
				}
				finally { try { c.Close(MultiplayerDisconnectReason.LocalClosed, "done"); } catch { } }
			}
			finally { SafeClose(host); }
		}

		// =====================================================================
		// 3) Loopback 完整对局主流程
		// =====================================================================
		private static void RunMainDuelFlow(Action<bool, string> check)
		{
			string channel = NextChannel();
			MultiplayerSession host = null, client = null, late = null;
			try
			{
				using (ModContext.Activate(new ModOwner(Owner, "MPSelfTest", typeof(ModMultiplayerSelfTest).Assembly)))
				{
					MultiplayerSessionConfig hc = NewHostConfig(DuelModeId, channel, 50, 10, 1000, 512);
					MultiplayerSessionConfig cc = NewClientConfig(DuelModeId, channel);
					cc.AutoReconnect = true;
					host = ModMultiplayer.StartHost(hc, out string err);
					check(host != null && host.State == MultiplayerSessionState.Lobby, "main host started [" + err + "]");
					if (host == null) return;
					check(host.LocalPort > 0 && (host.LocalEndpoint ?? string.Empty).StartsWith("loopback:"), "loopback endpoint exposed");
					check(host.Participants.Length == 1 && host.LocalParticipant != null && host.LocalParticipant.IsHost && host.LocalParticipant.SlotId == "p1", "host participant in p1");
					MultiplayerParticipant hostSelf = host.FindParticipantInternal(host.LocalPlayerId);
					MultiplayerCommandFeedback lobbyFb = host.HostProcessCommand(hostSelf, null, 1, "add", "{\"n\":1}");
					check(!lobbyFb.Accepted && lobbyFb.Code == MultiplayerCommandRejectCode.SessionNotRunning, "command in lobby rejected session_not_running [" + lobbyFb.Code + "]");

					client = ModMultiplayer.Connect(cc, out err);
					check(client != null, "main client connected [" + err + "]");
					if (client == null) return;

					int clientAccepted = 0, clientRejected = 0, clientDiverged = 0, clientResynced = 0, clientDisconnected = 0, clientEnded = 0, clientClosed = 0, clientEvents = 0;
					MultiplayerCommandFeedback lastReject = null;
					MultiplayerDisconnectReason closeReason = MultiplayerDisconnectReason.None;
					string lastEventType = null;
					client.CommandAccepted += delegate(MultiplayerSession s, MultiplayerCommandFeedback fb) { clientAccepted++; };
					client.CommandRejected += delegate(MultiplayerSession s, MultiplayerCommandFeedback fb) { clientRejected++; lastReject = fb; };
					client.Diverged += delegate(MultiplayerSession s, MultiplayerDivergenceInfo info) { clientDiverged++; };
					client.Resynced += delegate(MultiplayerSession s, MultiplayerDivergenceInfo info) { clientResynced++; };
					client.Disconnected += delegate(MultiplayerSession s, MultiplayerDisconnectReason r, string d) { clientDisconnected++; };
					client.Ended += delegate(MultiplayerSession s, MultiplayerMatchResult r) { clientEnded++; };
					client.Closed += delegate(MultiplayerSession s, MultiplayerDisconnectReason r, string d) { clientClosed++; closeReason = r; };
					client.EphemeralEvent += delegate(MultiplayerSession s, string t, string p) { clientEvents++; lastEventType = t; };

					bool joined = WaitZero(delegate { return client.State == MultiplayerSessionState.Lobby; }, 100, 1, host, client);
					check(joined, "main client handshake to lobby [" + client.State + "/" + client.LastError + "]");
					check(host.Participants.Length == 2 && client.Participants.Length == 2, "both sides see 2 participants");
					check(client.LocalPlayerId != null && client.LocalPlayerId != host.LocalPlayerId, "distinct player ids");
					check(client.LocalParticipant != null && client.LocalParticipant.IsLocal && !client.LocalParticipant.IsHost, "client local participant flags");
					check(client.LocalParticipant.SlotId == "p2" && client.LocalParticipant.TeamId == "blue" && !client.LocalParticipant.IsSpectator, "auto slot p2/blue");
					check(client.MatchRecord == null, "no record before start");
					if (client.LocalPlayerId == null || client.LocalParticipant == null)
					{
						check(false, "main duel aborted: client local participant missing");
						return;
					}

					// 槽位管理
					string clientPid = client.LocalPlayerId;
					check(host.HostMoveParticipant(clientPid, "spec"), "host moves client to spectator slot");
					WaitZero(delegate { return client.LocalParticipant != null && client.LocalParticipant.SlotId == "spec"; }, 50, 1, host, client);
					check(client.LocalParticipant.IsSpectator, "client became spectator");
					string reason;
					check(!host.CanStartMatch(out reason), "cannot start with only spectator client");
					check(!host.HostMoveParticipant(clientPid, "p1"), "move onto occupied slot rejected");
					check(host.HostMoveParticipant(clientPid, "p2"), "host moves client back to p2");
					WaitZero(delegate { return client.LocalParticipant != null && client.LocalParticipant.SlotId == "p2" && !client.LocalParticipant.IsSpectator; }, 50, 1, host, client);
					check(!client.LocalParticipant.IsSpectator, "client no longer spectator");
					client.RequestSlot("p1");
					PumpZero(host, client); PumpZero(host, client);
					check(client.LocalParticipant.SlotId == "p2", "request occupied slot ignored on client view");

					// 准备与开局
					check(client.SetReady(true), "client SetReady sent");
					bool ready = WaitZero(delegate { string r; return host.CanStartMatch(out r); }, 100, 1, host, client);
					check(ready, "CanStartMatch after ready");
					bool startCall = host.StartMatch();
					check(startCall, "host StartMatch accepted [" + host.LastError + "]");
					bool started = WaitZero(delegate { return host.State == MultiplayerSessionState.Running && client.State == MultiplayerSessionState.Running; }, 150, 1, host, client);
					check(started, "both sides entered Running [" + host.State + "/" + client.State + "]");
					check(host.Seed == 12345 && client.Seed == 12345 && host.SessionId == client.SessionId, "seed and session id delivered");
					check(host.CurrentTick == 0 && client.CurrentTick == 0, "initial tick zero");
					check(client.MatchRecord != null && host.MatchRecord != null, "match records created on start");

					// 迟到者拒绝 already_started
					MultiplayerSessionConfig lc = NewClientConfig(DuelModeId, channel);
					lc.DisplayName = "Late";
					late = ModMultiplayer.Connect(lc, out err);
					check(late != null, "late client connected");
					if (late != null)
					{
						bool rejected = WaitZero(delegate { return late.State == MultiplayerSessionState.Closed; }, 120, 1, host, client, late);
						check(rejected && late.LastRejectCode == MultiplayerRejectCodes.AlreadyStarted, "late join rejected already_started [" + late.LastRejectCode + "/" + late.State + "]");
					}

					// 提交命令：主机本地 + 客户端（已接受 / 模式校验拒绝）
					string cmdErr;
					long hs1 = host.SubmitCommand("add", "{\"n\":5}", out cmdErr);
					check(hs1 > 0, "host local command accepted [" + cmdErr + "]");
					long cs1 = client.SubmitCommand("add", "{\"n\":7}", out cmdErr);
					check(cs1 == 1, "client command #1 accepted locally [" + cmdErr + "]");
					PumpZero(host, client);
					PumpZero(host, client);
					check(clientAccepted == 1, "client received CommandAccepted #1 [" + clientAccepted + "]");
					long cs2 = client.SubmitCommand("add", "{\"n\":3}", out cmdErr);
					check(cs2 == 2, "client command #2 accepted locally");
					PumpZero(host, client);
					PumpZero(host, client);
					check(clientAccepted == 2, "client received CommandAccepted #2 [" + clientAccepted + "]");
					long cs3 = client.SubmitCommand("forbid", "{}", out cmdErr);
					check(cs3 == 3, "client forbid command sent locally");
					PumpZero(host, client);
					PumpZero(host, client);
					check(clientRejected == 1 && lastReject != null && !lastReject.Accepted && lastReject.Code == MultiplayerCommandRejectCode.NotAllowed && (lastReject.Reason ?? string.Empty).Contains("forbid_by_mode"), "validator rejection propagated to client [" + (lastReject != null ? lastReject.Code + ":" + lastReject.Reason : "null") + "]");
					long pingSeq = host.SubmitCommand("ping", "{\"hi\":1}", out cmdErr);
					check(pingSeq > 0, "host ping command accepted");

					// 房主命令校验（内部入口直接验证）
					MultiplayerParticipant guest = host.FindParticipantInternal(clientPid);
					MultiplayerCommandFeedback fb = host.HostProcessCommand(guest, null, 500, "nope", "{}");
					check(!fb.Accepted && fb.Code == MultiplayerCommandRejectCode.UnknownCommand, "host rejects unknown command [" + fb.Code + "]");
					string bigPayload = "{\"x\":\"" + new string('a', 600) + "\"}";
					fb = host.HostProcessCommand(guest, null, 501, "add", bigPayload);
					check(!fb.Accepted && fb.Code == MultiplayerCommandRejectCode.PayloadTooLarge, "host rejects oversize payload [" + fb.Code + "]");
					fb = host.HostProcessCommand(guest, null, 502, "add", "{bad");
					check(!fb.Accepted && fb.Code == MultiplayerCommandRejectCode.InvalidPayload, "host rejects invalid payload json [" + fb.Code + "]");
					fb = host.HostProcessCommand(guest, null, 503, "forbid", "{}");
					check(!fb.Accepted && fb.Code == MultiplayerCommandRejectCode.NotAllowed, "host validator rejects forbid [" + fb.Code + "]");
					fb = host.HostProcessCommand(guest, null, 504, "add", "{\"n\":1}");
					check(fb.Accepted && fb.GlobalSeq > 0 && fb.ScheduledTick >= 2, "host accepts direct guest command [" + fb.Code + "]");
					fb = host.HostProcessCommand(guest, null, 504, "add", "{\"n\":1}");
					check(!fb.Accepted && fb.Code == MultiplayerCommandRejectCode.StaleSequence, "host rejects duplicate sequence [" + fb.Code + "]");

					// 固定 tick 推进与状态一致
					StepTicks(host, client, 12);
					check(host.CurrentTick == 12 && client.CurrentTick == 12, "ticks advanced in lockstep [" + host.CurrentTick + "/" + client.CurrentTick + "]");
					check(host.ComputeStateHashInternal() == client.ComputeStateHashInternal(), "state hashes equal after 12 ticks");
					check(host.MatchState.Players.Get(host.LocalPlayerId).GetLong("score") == 5, "host score=5 got " + host.MatchState.Players.Get(host.LocalPlayerId).GetLong("score"));
					check(host.MatchState.Players.Get(clientPid).GetLong("score") == 11, "guest score=11 got " + host.MatchState.Players.Get(clientPid).GetLong("score"));
					check(client.MatchState.Players.Get(clientPid).GetLong("score") == 11, "client guest score=11");
					check(clientEvents >= 1 && lastEventType == "mode.ping", "ephemeral event delivered to client [" + clientEvents + "/" + lastEventType + "]");
					check(host.MatchRecord.Commands.Count >= 5 && host.MatchRecord.Hashes.Count >= 1, "record collected commands/hashes");

					// 暂停/恢复 + 事件异常隔离
					int isolatedBefore = ModMultiplayer.IsolatedExceptionCount;
					Action<MultiplayerSession> throwing = delegate(MultiplayerSession s) { throw new InvalidOperationException("selftest state handler boom"); };
					host.StateChanged += throwing;
					bool pauseOk = host.RequestPause();
					WaitZero(delegate { return host.State == MultiplayerSessionState.Paused && client.State == MultiplayerSessionState.Paused; }, 60, 1, host, client);
					host.StateChanged -= throwing;
					check(pauseOk && host.State == MultiplayerSessionState.Paused && client.State == MultiplayerSessionState.Paused, "pause propagated [" + host.State + "/" + client.State + "]");
					check(ModMultiplayer.IsolatedExceptionCount > isolatedBefore, "throwing event handler isolated");
					long pausedTick = host.CurrentTick;
					StepTicks(host, client, 2);
					check(host.CurrentTick == pausedTick && client.CurrentTick == pausedTick, "no ticks while paused");
					check(host.SubmitCommand("add", "{\"n\":1}", out cmdErr) == 0, "host submit rejected while paused");
					check(client.SubmitCommand("add", "{\"n\":1}", out cmdErr) == 0, "client submit rejected while paused");
					check(host.RequestResume(), "resume requested");
					WaitZero(delegate { return host.State == MultiplayerSessionState.Running && client.State == MultiplayerSessionState.Running; }, 60, 1, host, client);
					StepTicks(host, client, 2);
					check(host.CurrentTick == pausedTick + 2 && client.CurrentTick == pausedTick + 2, "ticks resume after unpause [" + host.CurrentTick + "/" + client.CurrentTick + "]");

					// 分歧检测（客户端哈希不一致）→ Frozen → 请求重同步 → 恢复
					int divBefore = clientDiverged;
					sSabotageClientTicks = 1;
					for (int i = 0; i < 15 && client.State == MultiplayerSessionState.Running; i++)
					{
						host.Update(1.0 / 50.0);
						client.Update(1.0 / 50.0);
						if (clientDiverged > divBefore) break;
					}
					check(client.State == MultiplayerSessionState.Frozen && clientDiverged == divBefore + 1, "client froze on hash mismatch [" + client.State + ", div=" + clientDiverged + "]");
					int resyncBefore = clientResynced;
					bool recovered = WaitZero(delegate { return client.State == MultiplayerSessionState.Running && clientResynced == resyncBefore + 1; }, 300, 2, host, client);
					check(recovered, "client recovered via resync [" + client.State + "/" + clientResynced + "/" + client.LastError + "]");
					check(host.CurrentTick == client.CurrentTick, "ticks realigned after resync [" + host.CurrentTick + "/" + client.CurrentTick + "]");
					check(host.ComputeStateHashInternal() == client.ComputeStateHashInternal(), "hashes equal after resync");
					check(client.MatchState.Players.Get(clientPid).GetLong("score") == host.MatchState.Players.Get(clientPid).GetLong("score"), "client state restored from host snapshot");
					StepTicks(host, client, 4);
					check(host.CurrentTick == client.CurrentTick && host.ComputeStateHashInternal() == client.ComputeStateHashInternal(), "lockstep continues after resync");

					// 快照导出/应用/防篡改
					string goodSnap = host.ExportSnapshotJson();
					check(!string.IsNullOrEmpty(goodSnap) && goodSnap.Contains("\"hash\""), "host exported snapshot");
					host.TestSnapshotHook = delegate(MultiplayerSnapshot s) { s.Tick = s.Tick + 1; };
					string badSnap = host.HostBuildSnapshot(out string dummyHash);
					host.TestSnapshotHook = null;
					string snapErr;
					check(!client.ApplySnapshotText(badSnap, out snapErr) && snapErr == "snapshot_hash_mismatch", "tampered snapshot rejected [" + snapErr + "]");
					check(client.ApplySnapshotText(goodSnap, out snapErr), "good snapshot reapplied [" + snapErr + "]");
					check(host.CurrentTick == client.CurrentTick && host.ComputeStateHashInternal() == client.ComputeStateHashInternal(), "state after snapshot reapply consistent");

					// 比赛记录与回放
					MultiplayerMatchRecord rec = host.MatchRecord;
					check(rec != null && rec.Commands.Count >= 5 && rec.Hashes.Count >= 2, "record populated cmds=" + (rec != null ? rec.Commands.Count : -1));
					MultiplayerReplayReport report;
					bool replayOk = ModMultiplayer.ReplayRecord(rec, out report);
					check(replayOk && report.Success && report.FirstMismatchTick == -1, "replay succeeds [" + report.Error + "]");
					check(rec != null && rec.Hashes.Count > 0 && report.ActualFinalHash == rec.Hashes[rec.Hashes.Count - 1].Hash, "replay final hash matches last recorded hash");
					MultiplayerMatchRecord copy;
					string copyErr;
					check(MultiplayerMatchRecord.TryParse(rec.ToJson(), out copy, out copyErr) && copy.Commands.Count == rec.Commands.Count, "record json roundtrip [" + copyErr + "]");
					int tampered = -1;
					for (int i = 0; copy != null && i < copy.Commands.Count; i++)
					{
						if (copy.Commands[i].TypeId == "add" && copy.Commands[i].PayloadJson != "{\"n\":90}") { copy.Commands[i].PayloadJson = "{\"n\":90}"; tampered = i; break; }
					}
					MultiplayerReplayReport badReport;
					bool badReplay = ModMultiplayer.ReplayRecord(copy, out badReport);
					check(tampered >= 0 && !badReplay && !badReport.Success && badReport.FirstMismatchTick > 0 && (badReport.Error ?? string.Empty).Contains("hash_mismatch"), "tampered replay detects mismatch [idx=" + tampered + " tick=" + badReport.FirstMismatchTick + " err=" + badReport.Error + "]");

					// 断线重连（AutoReconnect + 重连令牌 + 快照恢复）
					int discBefore = clientDisconnected;
					string pidBefore = client.LocalPlayerId;
					client.TestDropConnection();
					bool hostSawDrop = WaitZero(delegate { MultiplayerParticipant p = host.FindParticipantInternal(pidBefore); return p != null && !p.Connected; }, 80, 2, host);
					check(hostSawDrop, "host marks participant disconnected in grace window");
					bool back = WaitZero(delegate { MultiplayerParticipant p = host.FindParticipantInternal(pidBefore); return client.State == MultiplayerSessionState.Running && clientDisconnected == discBefore + 1 && p != null && p.Connected && p.Active; }, 600, 3, host, client);
					check(back, "client reconnected into running match [" + client.State + "/" + clientDisconnected + "/" + client.LastError + "]");
					check(client.LocalPlayerId == pidBefore && client.LastRejectCode == string.Empty, "reconnect keeps player id and clears reject");
					check(host.CurrentTick == client.CurrentTick, "tick aligned after reconnect [" + host.CurrentTick + "/" + client.CurrentTick + "]");
					check(host.ComputeStateHashInternal() == client.ComputeStateHashInternal(), "hash equal after reconnect");
					StepTicks(host, client, 3);
					check(host.CurrentTick == client.CurrentTick && host.ComputeStateHashInternal() == client.ComputeStateHashInternal(), "ticks continue after reconnect");

					// 正常离开与关闭
					client.Leave();
					PumpZero(host, client);
					check(client.State == MultiplayerSessionState.Closed && clientClosed >= 1 && closeReason == MultiplayerDisconnectReason.LocalClosed, "client closed after leave [" + client.State + "/" + closeReason + "]");
					host.Close();
					check(host.State == MultiplayerSessionState.Closed, "host closed");
				}
			}
			finally
			{
				SafeClose(late);
				SafeClose(client);
				SafeClose(host);
				sSabotageClientTicks = 0;
			}
		}

		// =====================================================================
		// 4) 观战者命令拒绝
		// =====================================================================
		// =====================================================================
		// 5b) HostAuthoritative：房主独占执行 OnCommand/OnTick，客户端只应用快照
		// =====================================================================
		private static void RunAuthoritativeFlow(Action<bool, string> check)
		{
			sAuthHostTickCalls = sAuthClientTickCalls = sAuthClientCommandCalls = sAuthClientRestoreCalls = 0;
			string channel = NextChannel();
			MultiplayerSession host = null, client = null;
			try
			{
				using (ModContext.Activate(new ModOwner(Owner, "MPSelfTest", typeof(ModMultiplayerSelfTest).Assembly)))
				{
					MultiplayerSessionConfig hc = NewHostConfig(AuthModeId, channel, 50, 5, 1000, 512);
					hc.SyncModelId = MultiplayerSyncModels.HostAuthoritative;
					MultiplayerSessionConfig cc = NewClientConfig(AuthModeId, channel); // 默认 host_ordered，验证 start_match 协商覆盖
					string err;
					host = ModMultiplayer.StartHost(hc, out err);
					check(host != null && host.SyncModel != null && host.SyncModel.Id == MultiplayerSyncModels.HostAuthoritative, "auth host started [" + err + "]");
					if (host == null) return;
					client = ModMultiplayer.Connect(cc, out err);
					check(client != null, "auth client connected [" + err + "]");
					if (client == null) return;
					int rejected = 0, diverged = 0;
					host.CommandRejected += delegate(MultiplayerSession s, MultiplayerCommandFeedback fb) { Interlocked.Increment(ref rejected); };
					client.CommandRejected += delegate(MultiplayerSession s, MultiplayerCommandFeedback fb) { Interlocked.Increment(ref rejected); };
					host.Diverged += delegate(MultiplayerSession s, MultiplayerDivergenceInfo info) { Interlocked.Increment(ref diverged); };
					client.Diverged += delegate(MultiplayerSession s, MultiplayerDivergenceInfo info) { Interlocked.Increment(ref diverged); };

					WaitZero(delegate { return client.State == MultiplayerSessionState.Lobby; }, 100, 2, host, client);
					check(client.State == MultiplayerSessionState.Lobby, "auth client reached lobby [" + client.State + "/" + client.LastError + "]");
					client.SetReady(true);
					bool ready = WaitZero(delegate { string r; return host.CanStartMatch(out r); }, 100, 2, host, client);
					check(ready, "auth CanStartMatch after ready");
					check(host.StartMatch(), "auth host StartMatch [" + host.LastError + "]");
					bool running = WaitZero(delegate { return host.State == MultiplayerSessionState.Running && client.State == MultiplayerSessionState.Running; }, 150, 2, host, client);
					check(running, "auth both sides entered Running [" + host.State + "/" + client.State + "]");
					check(client.SyncModel != null && client.SyncModel.Id == MultiplayerSyncModels.HostAuthoritative, "auth sync model negotiated from start_match");

					string submitErr;
					host.SubmitCommand("add", "{\"n\":3}", out submitErr);
					client.SubmitCommand("add", "{\"n\":4}", out submitErr);

					bool ended = false;
					for (int i = 0; i < 200; i++)
					{
						host.Update(0.02);
						client.Update(0.02);
						if (host.State == MultiplayerSessionState.Ended && client.State == MultiplayerSessionState.Ended) { ended = true; break; }
						Thread.Sleep(4);
					}
					check(ended, "auth match ended both sides [" + host.State + "/" + client.State + "]");
					MultiplayerMatchResult hr = host.Result, cr = client.Result;
					check(hr != null && cr != null && !string.IsNullOrEmpty(hr.ResultJson) && hr.ResultJson == cr.ResultJson, "auth result equal [" + (hr != null ? hr.ResultJson : "null") + "]");
					check(hr != null && cr != null && hr.FinalHash == cr.FinalHash && !string.IsNullOrEmpty(hr.FinalHash), "auth final hash equal");
					long hostP1 = host.MatchState.Players.Get(host.LocalPlayerId).GetLong("score", 0);
					long hostP2 = host.MatchState.Players.Get(client.LocalPlayerId).GetLong("score", 0);
					long clientP1 = client.MatchState.Players.Get(host.LocalPlayerId).GetLong("score", 0);
					long clientP2 = client.MatchState.Players.Get(client.LocalPlayerId).GetLong("score", 0);
					check(hostP1 == 3 && hostP2 == 4 && clientP1 == 3 && clientP2 == 4, "auth host-only commands reflected by snapshot [" + hostP1 + "/" + hostP2 + " vs " + clientP1 + "/" + clientP2 + "]");
					check(sAuthHostTickCalls >= 20 && sAuthClientTickCalls == 0, "auth OnTick only executed on host [" + sAuthHostTickCalls + "/" + sAuthClientTickCalls + "]");
					check(sAuthClientCommandCalls == 0, "auth OnCommand not executed on client [" + sAuthClientCommandCalls + "]");
					check(sAuthClientRestoreCalls > 0, "auth client applied snapshots via RestoreState [" + sAuthClientRestoreCalls + "]");
					check(rejected == 0 && diverged == 0, "auth no rejected/diverged [" + rejected + "/" + diverged + "]");
					if (host.MatchRecord != null)
					{
						MultiplayerReplayReport rep;
						bool replayOk = ModMultiplayer.ReplayRecord(host.MatchRecord, out rep) && rep != null && rep.Success;
						check(replayOk, "auth match record replay [" + (rep != null ? rep.Error ?? string.Empty : "null") + "]");
					}
				}
			}
			finally { SafeClose(client); SafeClose(host); }
		}

		private static void RunSpectatorFlow(Action<bool, string> check)
		{
			string channel = NextChannel();
			MultiplayerSession host = null, client = null;
			try
			{
				using (ModContext.Activate(new ModOwner(Owner, "MPSelfTest", typeof(ModMultiplayerSelfTest).Assembly)))
				{
					MultiplayerSessionConfig hc = NewHostConfig(ArenaModeId, channel, 50, 10, 1000, 512);
					hc.PreferredSlot = "p1";
					MultiplayerSessionConfig cc = NewClientConfig(ArenaModeId, channel);
					cc.PreferredSlot = "spec";
					host = ModMultiplayer.StartHost(hc, out string err);
					check(host != null, "arena host started [" + err + "]");
					if (host == null) return;
					client = ModMultiplayer.Connect(cc, out err);
					check(client != null, "arena spectator connected [" + err + "]");
					if (client == null) return;
					MultiplayerCommandFeedback lastReject = null;
					client.CommandRejected += delegate(MultiplayerSession s, MultiplayerCommandFeedback fb) { lastReject = fb; };
					bool joined = WaitZero(delegate { return client.State == MultiplayerSessionState.Lobby; }, 100, 1, host, client);
					check(joined, "spectator joined lobby");
					check(client.LocalParticipant != null && client.LocalParticipant.IsSpectator && client.LocalParticipant.SlotId == "spec", "preferred spectator slot honored");
					string reason;
					check(host.CanStartMatch(out reason), "host alone meets MinPlayers=1 [" + reason + "]");
					check(host.StartMatch(), "arena start match [" + host.LastError + "]");
					bool running = WaitZero(delegate { return host.State == MultiplayerSessionState.Running && client.State == MultiplayerSessionState.Running; }, 150, 1, host, client);
					check(running, "arena both running [" + host.State + "/" + client.State + "]");
					string cmdErr;
					long seq = client.SubmitCommand("add", "{\"n\":1}", out cmdErr);
					check(seq == 1, "spectator command sent to host [" + cmdErr + "]");
					PumpZero(host, client);
					PumpZero(host, client);
					check(lastReject != null && !lastReject.Accepted && lastReject.Code == MultiplayerCommandRejectCode.Spectator, "spectator command rejected [" + (lastReject != null ? lastReject.Code.ToString() : "null") + "]");
					StepTicks(host, client, 3);
					check(host.CurrentTick == 3 && client.CurrentTick == 3 && host.ComputeStateHashInternal() == client.ComputeStateHashInternal(), "spectator stays in sync");
					client.Leave();
					PumpZero(host, client);
					host.Close();
				}
			}
			finally { SafeClose(client); SafeClose(host); }
		}

		// =====================================================================
		// 5) 限流 / 载荷上限 / 暂停中拒绝
		// =====================================================================
		private static void RunRateLimitFlow(Action<bool, string> check)
		{
			string channel = NextChannel();
			MultiplayerSession host = null, client = null;
			try
			{
				using (ModContext.Activate(new ModOwner(Owner, "MPSelfTest", typeof(ModMultiplayerSelfTest).Assembly)))
				{
					MultiplayerSessionConfig hc = NewHostConfig(DuelModeId, channel, 50, 10, 3, 64);
					MultiplayerSessionConfig cc = NewClientConfig(DuelModeId, channel);
					cc.MaxCommandPayloadBytes = 64;
					cc.CommandsPerSecond = 3;
					if (!CreateRunningPair(check, "rate", hc, cc, out host, out client)) return;
					MultiplayerParticipant guest = host.FindParticipantInternal(client.LocalPlayerId);
					check(guest != null, "rate guest found");
					bool firstThree = true;
					for (int i = 1; i <= 3; i++)
					{
						MultiplayerCommandFeedback fb = host.HostProcessCommand(guest, null, i, "add", "{\"n\":1}");
						if (!fb.Accepted) firstThree = false;
					}
					check(firstThree, "first 3 commands within bucket accepted");
					MultiplayerCommandFeedback fb4 = host.HostProcessCommand(guest, null, 4, "add", "{\"n\":1}");
					MultiplayerCommandFeedback fb5 = host.HostProcessCommand(guest, null, 5, "add", "{\"n\":1}");
					check(!fb4.Accepted && fb4.Code == MultiplayerCommandRejectCode.RateLimited && !fb5.Accepted && fb5.Code == MultiplayerCommandRejectCode.RateLimited, "burst beyond rate rejected [" + fb4.Code + "/" + fb5.Code + "]");
					string padPayload = "{\"n\":1,\"pad\":\"" + new string('b', 80) + "\"}";
					MultiplayerCommandFeedback fbBig = host.HostProcessCommand(guest, null, 6, "add", padPayload);
					check(!fbBig.Accepted && fbBig.Code == MultiplayerCommandRejectCode.PayloadTooLarge, "payload over configured max rejected [" + fbBig.Code + "]");
					check(host.RequestPause(), "rate session paused");
					PumpZero(host, client);
					MultiplayerCommandFeedback fbPaused = host.HostProcessCommand(guest, null, 7, "add", "{\"n\":1}");
					check(!fbPaused.Accepted && fbPaused.Code == MultiplayerCommandRejectCode.Paused, "command rejected while paused [" + fbPaused.Code + "]");
					client.Leave();
					PumpZero(host, client);
					host.Close();
				}
			}
			finally { SafeClose(client); SafeClose(host); }
		}

		// =====================================================================
		// 6) 模式 EndMatch + 结果 + 回放校验 + 结束后断开
		// =====================================================================
		private static void RunEndAndReplayFlow(Action<bool, string> check)
		{
			string channel = NextChannel();
			MultiplayerSession host = null, client = null;
			int oldEndScore = sEndScore;
			try
			{
				sEndScore = 20;
				using (ModContext.Activate(new ModOwner(Owner, "MPSelfTest", typeof(ModMultiplayerSelfTest).Assembly)))
				{
					MultiplayerSessionConfig hc = NewHostConfig(DuelModeId, channel, 50, 10, 1000, 512);
					MultiplayerSessionConfig cc = NewClientConfig(DuelModeId, channel);
					if (!CreateRunningPair(check, "end", hc, cc, out host, out client)) return;
					int clientEnded = 0;
					MultiplayerCommandFeedback lastReject = null;
					int closedCount = 0;
					MultiplayerDisconnectReason closedReason = MultiplayerDisconnectReason.None;
					client.Ended += delegate(MultiplayerSession s, MultiplayerMatchResult r) { clientEnded++; };
					client.CommandRejected += delegate(MultiplayerSession s, MultiplayerCommandFeedback fb) { lastReject = fb; };
					client.Closed += delegate(MultiplayerSession s, MultiplayerDisconnectReason r, string d) { closedCount++; closedReason = r; };
					string err;
					long hs = host.SubmitCommand("add", "{\"n\":5}", out err);
					long cs = client.SubmitCommand("add", "{\"n\":8}", out err);
					PumpZero(host, client);
					PumpZero(host, client);
					check(hs > 0 && cs > 0 && lastReject == null, "end flow pre-commands accepted");
					long hs2 = host.SubmitCommand("add", "{\"n\":15}", out err);
					check(hs2 > 0, "end flow finishing command accepted");
					bool ended = false;
					for (int i = 0; i < 12 && !ended; i++)
					{
						host.Update(1.0 / 50.0);
						client.Update(1.0 / 50.0);
						if (host.State == MultiplayerSessionState.Ended && client.State == MultiplayerSessionState.Ended) ended = true;
					}
					if (host.State == MultiplayerSessionState.Ended && client.State != MultiplayerSessionState.Ended)
						WaitZero(delegate { return client.State == MultiplayerSessionState.Ended; }, 60, 1, client);
					ended = host.State == MultiplayerSessionState.Ended && client.State == MultiplayerSessionState.Ended;
					check(ended, "mode EndMatch ended both sides [" + host.State + "/" + client.State + "]");
					check(host.Result != null && host.Result.Reason == "mode_end" && (host.Result.ResultJson ?? string.Empty).Contains("\"winner\":\"p1\""), "host result from mode [" + (host.Result != null ? host.Result.ResultJson + "/" + host.Result.Reason : "null") + "]");
					check(client.Result != null && client.Result.ResultJson == (host.Result != null ? host.Result.ResultJson : null), "client received result");
					check(host.Result != null && host.Result.FinalHash == client.ComputeStateHashInternal(), "client state hash matches host final hash");
					check(clientEnded >= 1, "client Ended event fired");
					check(host.MatchRecord != null && host.MatchRecord.Result != null && host.MatchRecord.Result.Reason == "mode_end", "record stores result");
					MultiplayerReplayReport report;
					bool replayOk = ModMultiplayer.ReplayRecord(host.MatchRecord, out report);
					check(replayOk && report.Success && report.ComputedResultJson == "{\"winner\":\"p1\"}" && report.ExpectedResultJson == report.ComputedResultJson, "replay reproduces mode result [" + report.Error + "/" + report.ComputedResultJson + "]");
					check(report.ExpectedFinalHash == report.ActualFinalHash && !string.IsNullOrEmpty(report.ActualFinalHash), "replay reproduces final hash");
					// 结束后房主关闭：客户端收到 SessionEnded
					host.Close();
					WaitZero(delegate { return client.State == MultiplayerSessionState.Closed; }, 120, 1, client);
					check(client.State == MultiplayerSessionState.Closed && closedReason == MultiplayerDisconnectReason.SessionEnded, "client closed with SessionEnded after host close [" + client.State + "/" + closedReason + "]");
				}
			}
			finally
			{
				SafeClose(client);
				SafeClose(host);
				sEndScore = oldEndScore;
			}
		}

		// =====================================================================
		// 7) 断线宽限过期
		// =====================================================================
		private static void RunGraceExpiryFlow(Action<bool, string> check)
		{
			string channel = NextChannel();
			MultiplayerSession host = null, client = null;
			try
			{
				using (ModContext.Activate(new ModOwner(Owner, "MPSelfTest", typeof(ModMultiplayerSelfTest).Assembly)))
				{
					MultiplayerSessionConfig hc = NewHostConfig(DuelModeId, channel, 50, 10, 1000, 512);
					hc.ReconnectGraceMs = 120;
					MultiplayerSessionConfig cc = NewClientConfig(DuelModeId, channel);
					cc.AutoReconnect = false;
					cc.ReconnectGraceMs = 120;
					if (!CreateRunningPair(check, "grace", hc, cc, out host, out client)) return;
					int disc = 0;
					client.Disconnected += delegate(MultiplayerSession s, MultiplayerDisconnectReason r, string d) { disc++; };
					string pid = client.LocalPlayerId;
					client.TestDropConnection();
					client.Update(0.0);
					check(client.State == MultiplayerSessionState.Closed && disc == 1, "non-reconnect client closes on drop [" + client.State + "/" + disc + "]");
					WaitZero(delegate { MultiplayerParticipant p = host.FindParticipantInternal(pid); return p != null && !p.Connected; }, 40, 2, host);
					MultiplayerParticipant gp = host.FindParticipantInternal(pid);
					check(gp != null && !gp.Connected && gp.Active, "host keeps slot in grace window");
					Thread.Sleep(170);
					host.Update(0.0);
					gp = host.FindParticipantInternal(pid);
					check(gp != null && !gp.Active && !gp.Connected, "participant expired after grace timeout");
					host.Update(1.0 / 50.0);
					check(host.State == MultiplayerSessionState.Running && host.CurrentTick == 1, "host keeps running after grace expiry");
					host.Close();
				}
			}
			finally { SafeClose(client); SafeClose(host); }
		}

		// =====================================================================
		// 8) 模式回调异常隔离（单人模式，主机独自开局）
		// =====================================================================
		private static void RunModeExceptionFlow(Action<bool, string> check)
		{
			string channel = NextChannel();
			MultiplayerSession host = null;
			try
			{
				using (ModContext.Activate(new ModOwner(Owner, "MPSelfTest", typeof(ModMultiplayerSelfTest).Assembly)))
				{
					host = ModMultiplayer.StartHost(NewHostConfig(ThrowModeId, channel, 50, 10, 1000, 512), out string err);
					check(host != null, "thrower host started [" + err + "]");
					if (host == null) return;
					check(host.StartMatch(), "thrower solo match started [" + host.LastError + "]");
					WaitZero(delegate { return host.State == MultiplayerSessionState.Running; }, 20, 1, host);
					check(host.State == MultiplayerSessionState.Running, "solo host running immediately");
					check(host.CurrentTick == 0, "solo tick initial");
					host.Update(1.0 / 50.0);
					host.Update(1.0 / 50.0);
					check(host.State == MultiplayerSessionState.Running && host.CurrentTick == 2, "host keeps ticking despite mode OnTick exception [" + host.State + "/" + host.CurrentTick + "]");
					check((host.LastError ?? string.Empty).Contains("OnTick"), "mode exception recorded [" + host.LastError + "]");
					host.Close();
				}
			}
			finally { SafeClose(host); }
		}

		// =====================================================================
		// 9) TCP 传输（原始帧 + 会话端到端）
		// =====================================================================
		private static void RunTcpFlow(Action<bool, string> check)
		{
			// ---- 原始帧 ----
			IMultiplayerListener listener = null;
			IMultiplayerConnection c = null, s = null;
			try
			{
				IMultiplayerTransport tcp = MultiplayerTransports.Resolve("tcp");
				listener = tcp.ListenAsync(new MultiplayerEndpointOptions { Address = "127.0.0.1", Port = 0, ConnectTimeoutMs = 3000 }, CancellationToken.None).GetAwaiter().GetResult();
				check(listener != null && listener.Port > 0, "tcp listener bound port");
				Task<IMultiplayerConnection> acceptTask = listener.AcceptAsync(CancellationToken.None);
				c = tcp.ConnectAsync(new MultiplayerEndpointOptions { Address = "127.0.0.1", Port = listener.Port, ConnectTimeoutMs = 3000 }, CancellationToken.None).GetAwaiter().GetResult();
				s = acceptTask.GetAwaiter().GetResult();
				check(c != null && s != null && c.IsOpen && s.IsOpen, "tcp connected and accepted");
				byte[] msg = Encoding.UTF8.GetBytes("tcp-frame-selftest-中文");
				check(c.Send(msg), "tcp client send");
				byte[] got = null;
				for (int i = 0; i < 1500 && got == null; i++) { byte[] tmp; if (s.TryReceive(out tmp)) got = tmp; else Thread.Sleep(1); }
				check(got != null && got.Length == msg.Length, "tcp server received framed message");
				byte[] big = new byte[40000];
				new Random(7).NextBytes(big);
				check(s.Send(big), "tcp send 40KB frame");
				byte[] gotBig = null;
				for (int i = 0; i < 3000 && gotBig == null; i++) { byte[] tmp; if (c.TryReceive(out tmp)) gotBig = tmp; else Thread.Sleep(1); }
				bool same = gotBig != null && gotBig.Length == big.Length;
				if (same) { for (int i = 0; i < big.Length; i++) { if (big[i] != gotBig[i]) { same = false; break; } } }
				check(same, "tcp large frame payload intact");
			}
			finally
			{
				if (c != null) { try { c.Close(MultiplayerDisconnectReason.LocalClosed, "done"); } catch { } }
				if (s != null) { try { s.Close(MultiplayerDisconnectReason.LocalClosed, "done"); } catch { } }
				if (listener != null) { try { listener.Close(); } catch { } }
			}

			// ---- 会话端到端 ----
			MultiplayerSession host = null, client = null;
			try
			{
				using (ModContext.Activate(new ModOwner(Owner, "MPSelfTest", typeof(ModMultiplayerSelfTest).Assembly)))
				{
					string err;
					MultiplayerSessionConfig hc = NewHostConfig(DuelModeId, NextChannel(), 50, 10, 1000, 512);
					hc.TransportId = "tcp";
					hc.Address = "127.0.0.1";
					hc.Port = 0;
					host = ModMultiplayer.StartHost(hc, out err);
					check(host != null && host.LocalPort > 0, "tcp session host listening [" + err + "]");
					if (host == null) return;
					MultiplayerSessionConfig cc = NewClientConfig(DuelModeId, NextChannel());
					cc.TransportId = "tcp";
					cc.Address = "127.0.0.1";
					cc.Port = host.LocalPort;
					client = ModMultiplayer.Connect(cc, out err);
					check(client != null, "tcp session client connected [" + err + "]");
					if (client == null) return;
					int accepted = 0;
					client.CommandAccepted += delegate(MultiplayerSession se, MultiplayerCommandFeedback fb) { accepted++; };
					bool joined = WaitZero(delegate { return client.State == MultiplayerSessionState.Lobby && host.Participants.Length == 2; }, 800, 3, host, client);
					check(joined, "tcp session handshake over real sockets [" + client.State + "/" + client.LastError + "]");
					if (!joined) return;
					client.SetReady(true);
					bool ready = WaitZero(delegate { string r; return host.CanStartMatch(out r); }, 500, 3, host, client);
					check(ready, "tcp both ready");
					if (!ready) return;
					check(host.StartMatch(), "tcp match start [" + host.LastError + "]");
					bool running = WaitZero(delegate { return host.State == MultiplayerSessionState.Running && client.State == MultiplayerSessionState.Running; }, 600, 3, host, client);
					check(running, "tcp both running [" + host.State + "/" + client.State + "]");
					if (!running) return;
					string cmdErr;
					check(host.SubmitCommand("add", "{\"n\":5}", out cmdErr) > 0, "tcp host command accepted");
					check(client.SubmitCommand("add", "{\"n\":7}", out cmdErr) == 1, "tcp client command sent");
					WaitZero(delegate { return accepted == 1; }, 500, 3, host, client);
					check(accepted == 1, "tcp client received CommandAccepted");
					double dt = 1.0 / host.TickRate;
					for (int i = 0; i < 8; i++)
					{
						host.Update(dt);
						Thread.Sleep(4);
						client.Update(dt);
						Thread.Sleep(2);
					}
					WaitZero(delegate { return client.CurrentTick >= host.CurrentTick; }, 200, 3, host, client);
					check(host.CurrentTick == 8 && client.CurrentTick == 8, "tcp ticks in lockstep [" + host.CurrentTick + "/" + client.CurrentTick + "]");
					check(host.ComputeStateHashInternal() == client.ComputeStateHashInternal(), "tcp state hash equal");
					check(host.MatchState.Players.Get(host.LocalPlayerId).GetLong("score") == 5 && host.MatchState.Players.Get(client.LocalPlayerId).GetLong("score") == 7, "tcp commands applied both sides");
					client.Leave();
					Thread.Sleep(20);
					host.Update(0.0);
					host.Close();
					check(client.State == MultiplayerSessionState.Closed && host.State == MultiplayerSessionState.Closed, "tcp sessions closed");
				}
			}
			finally { SafeClose(client); SafeClose(host); }
		}

		// =====================================================================
		// 10) 棋盘子 MOD 状态捕获/恢复
		// =====================================================================
		private static Board NewHeadlessBoard()
		{
			Board b = (Board)RuntimeHelpers.GetUninitializedObject(typeof(Board));
			b.mModData = new Dictionary<string, Dictionary<string, string>>(StringComparer.Ordinal);
			b.mPlants = new List<Plant>();
			b.mZombies = new List<Zombie>();
			b.mProjectiles = new List<Projectile>();
			b.mCoins = new List<Coin>();
			b.mLawnMowers = new List<LawnMower>();
			b.mGridItems = new List<GridItem>();
			return b;
		}

		private static void RunBoardStateRoundtrip(Action<bool, string> check)
		{
			Board src = NewHeadlessBoard();
			src.mModData["mp_selftest_board"] = new Dictionary<string, string>(StringComparer.Ordinal) { { "k", "v" }, { "n", "42" } };
			string b64 = ModMultiplayer.CaptureBoardModState(src);
			check(!string.IsNullOrEmpty(b64), "capture board mod state returns base64");
			if (string.IsNullOrEmpty(b64)) return;
			Board dst = NewHeadlessBoard();
			string err;
			bool restored = ModMultiplayer.RestoreBoardModState(dst, b64, out err);
			check(restored, "restore board mod state [" + err + "]");
			Dictionary<string, string> kv = null;
			bool has = dst.mModData != null && dst.mModData.TryGetValue("mp_selftest_board", out kv) && kv != null && kv.Count >= 2 && kv["k"] == "v" && kv["n"] == "42";
			check(has, "restored board mod data values");
			check(ModMultiplayer.CaptureBoardModState(null) == null, "capture rejects non-board");
			string badErr;
			check(!ModMultiplayer.RestoreBoardModState(dst, "!!!not-base64!!!", out badErr), "restore rejects invalid base64");
		}
	}
}
