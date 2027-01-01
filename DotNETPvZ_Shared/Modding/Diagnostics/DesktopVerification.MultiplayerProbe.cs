// ============================================================================
// 联机框架双进程 TCP 探针（--mp-probe host|join）：
// 两个独立进程通过内置 tcp 传输直连，各自加载本地 MOD 后注册同一探针模式
// “mp_probe:duel”，完成 握手/大厅/准备/开局/命令/固定 tick 同步/哈希校验/模式结束。
// 用法：
//   LAWN.exe --mp-probe host --port=27999 --out=host.txt
//   LAWN.exe --mp-probe join --port=27999 --out=join.txt
// 输出以键值行给出 RESULT/FINAL_TICK/FINAL_HASH/WINNER 等，供脚本比对两侧一致性。
// ============================================================================
using System;
using System.Collections.Generic;
using System.IO;
using System.Text;
using System.Threading;
using Lawn.Modding;
using Newtonsoft.Json.Linq;

namespace DotNETPvZ
{
    public static partial class Program
    {
        private sealed class ProbeState
        {
            public int Score;
            public int Ticks;
        }

        public static void RunMultiplayerProbe(string[] args)
        {
            string role = "host";
            int port = 27999;
            string outPath = null;
            for (int i = 0; i < args.Length; i++)
            {
                string a = args[i] ?? string.Empty;
                if (a == "host" || a == "join" || a == "examples") role = a;
                else if (a.StartsWith("--port=", StringComparison.Ordinal)) int.TryParse(a.Substring(7), out port);
                else if (a.StartsWith("--out=", StringComparison.Ordinal)) outPath = a.Substring(6);
            }
            List<string> lines = new List<string>();
            Action<string> emit = delegate(string line)
            {
                lines.Add(line);
                try { Console.WriteLine(line); } catch { }
            };
            int exitCode = 2;
            try
            {
                string baseDir = AppDomain.CurrentDomain.BaseDirectory;
                ModLoader.LoadMods(baseDir, null);
                if (role == "examples")
                {
                    exitCode = RunExampleModesProbe(emit);
                }
                else
                using (ModContext.Activate(new ModOwner("mp_probe", "MPProbe", typeof(Program).Assembly)))
                {
                    string err;
                    if (!RegisterProbeMode(emit, out err))
                    {
                        emit("ERROR=register_failed:" + err);
                    }
                    else
                    {
                        MultiplayerSessionConfig cfg = new MultiplayerSessionConfig();
                        cfg.ModeId = ProbeModeId;
                        cfg.TransportId = "tcp";
                        cfg.TickRate = 50;
                        cfg.InputDelayTicks = 2;
                        cfg.HashIntervalTicks = 10;
                        cfg.ReconnectGraceMs = 3000;
                        cfg.PeerTimeoutMs = 10000;
                        cfg.HeartbeatIntervalMs = 500;
                        cfg.Port = port;
                        MultiplayerSession session;
                        if (role == "host")
                        {
                            cfg.DisplayName = "ProbeHost";
                            cfg.SessionSeed = 424242;
                            session = ModMultiplayer.StartHost(cfg, out err);
                        }
                        else
                        {
                            cfg.DisplayName = "ProbeJoin";
                            cfg.Address = "127.0.0.1";
                            cfg.AutoReconnect = false;
                            session = ModMultiplayer.Connect(cfg, out err);
                        }
                        if (session == null)
                        {
                            emit("ERROR=create_session_failed:" + err);
                        }
                        else
                        {
                            emit("ROLE=" + role);
                            emit("PORT=" + session.LocalPort);
                            exitCode = RunProbeSession(role, session, emit);
                        }
                    }
                }
            }
            catch (Exception ex)
            {
                emit("ERROR=exception:" + ex.GetType().Name + ":" + ex.Message);
                exitCode = 2;
            }
            emit("EXIT=" + exitCode);
            try { if (!string.IsNullOrEmpty(outPath)) File.WriteAllLines(outPath, lines.ToArray(), new UTF8Encoding(false)); } catch { }
            Environment.ExitCode = exitCode;
        }

        private const string ProbeModeId = "mp_probe:duel";
        private static readonly object sProbeGate = new object();
        private static readonly Dictionary<string, ProbeState> sProbeStates = new Dictionary<string, ProbeState>(StringComparer.Ordinal);
        private static int sProbeCommandCount;

        private static bool RegisterProbeMode(Action<string> emit, out string theError)
        {
            MultiplayerModeDefinition def = new MultiplayerModeDefinition
            {
                Id = ProbeModeId,
                DisplayName = "TCP 探针决斗",
                Version = "1.0.0",
                MinPlayers = 2,
                MaxPlayers = 2,
                Slots = new MultiplayerSlotDefinition[]
                {
                    new MultiplayerSlotDefinition("p1", "red", "probe_a", "探针 A"),
                    new MultiplayerSlotDefinition("p2", "blue", "probe_b", "探针 B"),
                    new MultiplayerSlotDefinition("spec", "", "", "观战", true)
                },
                Commands = new string[] { "add", "ping" }
            };
            MultiplayerModeCallbacks cb = new MultiplayerModeCallbacks();
            cb.OnSessionStart = delegate(MultiplayerModeContext ctx)
            {
                lock (sProbeGate)
                {
                    sProbeStates.Clear();
                    sProbeCommandCount = 0;
                    MultiplayerParticipant[] parts = ctx.Participants;
                    for (int i = 0; i < parts.Length; i++)
                    {
                        MultiplayerParticipant p = parts[i];
                        if (p == null || p.IsSpectator) continue;
                        sProbeStates[p.PlayerId] = new ProbeState();
                    }
                }
            };
            cb.ValidateCommand = delegate(MultiplayerModeContext ctx, MultiplayerParticipant p, string type, string payload, out string reason)
            {
                reason = null;
                if (type == "ping") return true;
                if (type != "add") { reason = "unknown_command"; return false; }
                JToken token;
                string perr;
                if (!MultiplayerJson.TryParse(payload ?? "{}", 1024, 8, out token, out perr) || !(token is JObject)) { reason = "invalid_payload"; return false; }
                int n = MultiplayerJson.GetInt((JObject)token, "n", 0);
                if (n < 1 || n > 10) { reason = "bad_n"; return false; }
                return true;
            };
            cb.OnCommand = delegate(MultiplayerModeContext ctx, MultiplayerParticipant p, string type, string payload)
            {
                if (p == null || p.IsSpectator) return;
                lock (sProbeGate)
                {
                    ProbeState st;
                    if (!sProbeStates.TryGetValue(p.PlayerId, out st) || st == null) return;
                    if (type == "add")
                    {
                        int n = 1;
                        try { n = MultiplayerJson.GetInt(JObject.Parse(payload ?? "{}"), "n", 1); } catch { n = 1; }
                        st.Score += n;
                        sProbeCommandCount++;
                    }
                    else if (type == "ping")
                    {
                        st.Score += 0;
                        sProbeCommandCount++;
                    }
                }
            };
            cb.OnTick = delegate(MultiplayerModeContext ctx, long tick)
            {
                lock (sProbeGate)
                {
                    MultiplayerParticipant[] parts = ctx.Participants;
                    for (int i = 0; i < parts.Length; i++)
                    {
                        MultiplayerParticipant p = parts[i];
                        if (p == null || p.IsSpectator) continue;
                        ProbeState st;
                        if (sProbeStates.TryGetValue(p.PlayerId, out st) && st != null) st.Ticks = (int)tick;
                    }
                }
                if (ctx.IsHost && tick >= 120)
                {
                    string winner = string.Empty;
                    int best = int.MinValue;
                    bool tie = false;
                    string json = BuildProbeStateJson(ctx, out winner, out best, out tie);
                    string result = tie || string.IsNullOrEmpty(winner)
                        ? "{\"winner\":\"\",\"reason\":\"timeout_draw\"}"
                        : "{\"winner\":\"" + winner + "\",\"reason\":\"tick_limit\"}";
                    ctx.EndMatch(result);
                }
            };
            cb.CaptureState = delegate(MultiplayerModeContext ctx)
            {
                string winner; int best; bool tie;
                return BuildProbeStateJson(ctx, out winner, out best, out tie);
            };
            cb.RestoreState = delegate(MultiplayerModeContext ctx, string json)
            {
                if (string.IsNullOrEmpty(json)) return;
                try
                {
                    JObject root = JObject.Parse(json);
                    JObject players = root["players"] as JObject;
                    if (players == null) return;
                    lock (sProbeGate)
                    {
                        sProbeStates.Clear();
                        foreach (JProperty prop in players.Properties())
                        {
                            JObject po = prop.Value as JObject;
                            if (po == null) continue;
                            ProbeState st = new ProbeState();
                            st.Score = MultiplayerJson.GetInt(po, "score", 0);
                            st.Ticks = MultiplayerJson.GetInt(po, "ticks", 0);
                            sProbeStates[prop.Name] = st;
                        }
                    }
                }
                catch { }
            };
            cb.ComputeStateHash = delegate(MultiplayerModeContext ctx)
            {
                string winner; int best; bool tie;
                return MultiplayerProtocol.Sha256Hex(BuildProbeStateJson(ctx, out winner, out best, out tie));
            };
            return ModMultiplayer.TryRegisterMode(def, cb, out theError);
        }

        private static string BuildProbeStateJson(MultiplayerModeContext ctx, out string theWinner, out int theBest, out bool theTie)
        {
            MultiplayerParticipant[] parts = ctx.Participants;
            List<string> ids = new List<string>();
            for (int i = 0; i < parts.Length; i++)
            {
                if (parts[i] == null || parts[i].IsSpectator) continue;
                ids.Add(parts[i].PlayerId);
            }
            ids.Sort(StringComparer.Ordinal);
            theWinner = string.Empty;
            theBest = int.MinValue;
            theTie = false;
            JObject players = new JObject();
            lock (sProbeGate)
            {
                for (int i = 0; i < ids.Count; i++)
                {
                    ProbeState st;
                    if (!sProbeStates.TryGetValue(ids[i], out st) || st == null) st = new ProbeState();
                    JObject po = new JObject();
                    po["score"] = st.Score;
                    po["ticks"] = st.Ticks;
                    players[ids[i]] = po;
                    if (st.Score > theBest) { theBest = st.Score; theWinner = ids[i]; theTie = false; }
                    else if (st.Score == theBest) theTie = true;
                }
            }
            JObject root = new JObject();
            root["players"] = players;
            root["commands"] = sProbeCommandCount;
            return root.ToString(Newtonsoft.Json.Formatting.None);
        }

        /// <summary>
        /// 示例模式同进程 Loopback 验证：加载已部署的官方联机示例 MOD（mp_pvp_demo / mp_zvz_demo），
        /// 以宿主框架驱动 房主+客户端 直到模式自身 EndMatch 判出胜负，并校验哈希一致与比赛记录可回放。
        /// </summary>
        private static int RunExampleModesProbe(Action<string> emit)
        {
			string[,] modes = new string[,]
			{
				{ "mp_pvp_demo:pvp_plants", "strike", "enemy", "" },
				{ "mp_zvz_demo:zvz_zombies", "rush", "enemy", "" }
				// 合作模式已改为真实 Board 房主权威快照联机（mp_coop_demo:coop_board），
				// 需要真实 Board 与图形进程，由 artifacts/board_probe_coop.py 双进程 GUI 验证。
			};
            int failures = 0;
            for (int m = 0; m < modes.GetLength(0); m++)
            {
				string modeId = modes[m, 0];
				string attack = modes[m, 1];
				string targetKind = modes[m, 2];
				string syncModel = modes[m, 3];
				string tag = modeId.Substring(modeId.IndexOf(':') + 1) + (string.IsNullOrEmpty(syncModel) ? string.Empty : "_auth");
                MultiplayerModeDefinition def = null;
                MultiplayerModeDefinition[] defs = ModMultiplayer.GetRegisteredModes();
                for (int i = 0; i < defs.Length; i++) if (defs[i] != null && defs[i].Id == modeId) def = defs[i];
                if (def == null) { emit("EXAMPLE_" + tag + "=FAIL:mode_not_registered"); failures++; continue; }
                MultiplayerSession host = null, client = null;
                try
                {
                    string channel = "probe_ex_" + tag + "_" + DateTime.UtcNow.Ticks;
                    MultiplayerSessionConfig hc = new MultiplayerSessionConfig();
                    hc.DisplayName = "ExHost"; hc.ModeId = modeId; hc.TransportId = "loopback"; hc.Channel = channel;
					hc.TickRate = 50; hc.SessionSeed = 20260101; hc.InputDelayTicks = 2; hc.HashIntervalTicks = 5;
					hc.ReconnectGraceMs = 3000; hc.PeerTimeoutMs = 10000;
					if (!string.IsNullOrEmpty(syncModel)) hc.SyncModelId = syncModel;
                    MultiplayerSessionConfig cc = new MultiplayerSessionConfig();
                    cc.DisplayName = "ExJoin"; cc.ModeId = modeId; cc.TransportId = "loopback"; cc.Channel = channel;
                    cc.TickRate = 50; cc.SessionSeed = 20260101; cc.InputDelayTicks = 2; cc.HashIntervalTicks = 5;
                    cc.ReconnectGraceMs = 3000; cc.PeerTimeoutMs = 10000;
                    string err;
                    host = ModMultiplayer.StartHost(hc, out err);
                    if (host == null) { emit("EXAMPLE_" + tag + "=FAIL:host:" + err); failures++; continue; }
                    client = ModMultiplayer.Connect(cc, out err);
                    if (client == null) { emit("EXAMPLE_" + tag + "=FAIL:client:" + err); failures++; continue; }
                    int hostDiv = 0, clientDiv = 0, rejected = 0;
                    host.Diverged += delegate(MultiplayerSession s, MultiplayerDivergenceInfo info) { Interlocked.Increment(ref hostDiv); try { emit("  DIVERGED host tick=" + (info != null ? info.Tick : -1) + " expected=" + (info != null ? info.ExpectedHash : string.Empty) + " actual=" + (info != null ? info.ActualHash : string.Empty)); } catch { } };
                    client.Diverged += delegate(MultiplayerSession s, MultiplayerDivergenceInfo info) { Interlocked.Increment(ref clientDiv); try { emit("  DIVERGED client tick=" + (info != null ? info.Tick : -1) + " expected=" + (info != null ? info.ExpectedHash : string.Empty) + " actual=" + (info != null ? info.ActualHash : string.Empty)); } catch { } };
                    host.CommandRejected += delegate(MultiplayerSession s, MultiplayerCommandFeedback fb) { Interlocked.Increment(ref rejected); };
                    client.CommandRejected += delegate(MultiplayerSession s, MultiplayerCommandFeedback fb) { Interlocked.Increment(ref rejected); };
                    long lastBucket = -1;
                    DateTime deadline = DateTime.UtcNow.AddSeconds(75);
                    while (DateTime.UtcNow < deadline)
                    {
                        host.Update(0.02);
                        client.Update(0.02);
                        if (host.State == MultiplayerSessionState.Lobby)
                        {
                            MultiplayerParticipant local = host.LocalParticipant;
                            if (local != null && !local.Ready) host.SetReady(true);
                            string reason;
                            if (host.CanStartMatch(out reason)) host.StartMatch();
                        }
                        if (client.State == MultiplayerSessionState.Lobby)
                        {
                            MultiplayerParticipant local = client.LocalParticipant;
                            if (local != null && !local.Ready) client.SetReady(true);
                        }
                        if (host.State == MultiplayerSessionState.Running && client.State == MultiplayerSessionState.Running)
                        {
                            long bucket = host.CurrentTick / 10;
                            if (bucket != lastBucket)
                            {
								lastBucket = bucket;
								SubmitExampleAttack(host, attack, targetKind);
								SubmitExampleAttack(client, attack, targetKind);
                            }
                        }
                        if (host.State == MultiplayerSessionState.Ended && client.State == MultiplayerSessionState.Ended) break;
                        if (host.State == MultiplayerSessionState.Closed || client.State == MultiplayerSessionState.Closed) break;
                        Thread.Sleep(10);
                    }
                    bool bothEnded = host.State == MultiplayerSessionState.Ended && client.State == MultiplayerSessionState.Ended;
                    MultiplayerMatchResult hr = host.Result, cr = client.Result;
                    bool hashEqual = hr != null && cr != null && !string.IsNullOrEmpty(hr.FinalHash) && hr.FinalHash == cr.FinalHash;
                    bool resultEqual = hr != null && cr != null && hr.ResultJson == cr.ResultJson;
                    bool hasWinner = false;
                    if (hr != null && !string.IsNullOrEmpty(hr.ResultJson))
                    {
                        try { hasWinner = !string.IsNullOrEmpty(MultiplayerJson.GetString(JObject.Parse(hr.ResultJson), "winner", string.Empty)); }
                        catch { hasWinner = false; }
                    }
                    bool replayOk = false;
                    string replayDetail = "no_record";
                    if (host.MatchRecord != null)
                    {
                        MultiplayerReplayReport rep;
                        replayOk = ModMultiplayer.ReplayRecord(host.MatchRecord, out rep) && rep != null && rep.Success;
                        if (rep != null) replayDetail = "replay_ticks=" + rep.ReplayedTicks + " cmds=" + rep.CommandCount + " mismatch=" + rep.FirstMismatchTick + " err=" + (rep.Error ?? string.Empty);
                    }
                    bool ok = bothEnded && hashEqual && resultEqual && hasWinner && replayOk && hostDiv == 0 && clientDiv == 0 && rejected == 0;
                    if (!ok) failures++;
                    emit("EXAMPLE_" + tag + "=" + (ok ? "PASS" : "FAIL"));
					emit("  mode=" + modeId + " tick=" + (hr != null ? hr.FinalTick : -1) + " result=" + (hr != null ? hr.ResultJson : string.Empty));
					emit("  sync_model=" + (host.SyncModel != null ? host.SyncModel.Id : string.Empty) + " / " + (client.SyncModel != null ? client.SyncModel.Id : string.Empty));
                    emit("  hash_host=" + (hr != null ? hr.FinalHash : string.Empty) + " hash_client=" + (cr != null ? cr.FinalHash : string.Empty));
                    emit("  both_ended=" + bothEnded + " hash_equal=" + hashEqual + " result_equal=" + resultEqual + " winner=" + hasWinner + " replay=" + replayOk + " diverged=" + hostDiv + "/" + clientDiv + " rejected=" + rejected);
                    emit("  " + replayDetail);
                }
                catch (Exception ex)
                {
                    failures++;
                    emit("EXAMPLE_" + tag + "=FAIL:exception:" + ex.GetType().Name + ":" + ex.Message);
                }
                finally
                {
                    try { if (client != null) client.Close(); } catch { }
                    try { if (host != null) host.Close(); } catch { }
                }
            }
            emit("EXAMPLES_RESULT=" + (failures == 0 ? "PASS" : "FAIL"));
            return failures == 0 ? 0 : 2;
        }

		private static void SubmitExampleAttack(MultiplayerSession theSession, string theAttackType, string theTargetKind)
		{
			MultiplayerParticipant local = theSession.LocalParticipant;
			if (local == null || local.IsSpectator) return;
			if (theTargetKind == "cell")
			{
				long bucket = theSession.CurrentTick / 10;
				int row = (int)((bucket / 5) % 5);
				int col = (int)((bucket + (local.PlayerId == "p2" ? 4 : 0)) % 9);
				string cellErr;
				theSession.SubmitCommand(theAttackType, "{\"row\":" + row + ",\"col\":" + col + "}", out cellErr);
				return;
			}
			MultiplayerParticipant[] parts = theSession.Participants;
            for (int i = 0; i < parts.Length; i++)
            {
                MultiplayerParticipant p = parts[i];
                if (p == null || p.IsSpectator || p.PlayerId == local.PlayerId) continue;
                if (p.TeamId == local.TeamId) continue;
                string err;
                theSession.SubmitCommand(theAttackType, "{\"targetSlot\":\"" + (p.SlotId ?? string.Empty) + "\"}", out err);
                return;
            }
        }

        private static int RunProbeSession(string role, MultiplayerSession theSession, Action<string> emit)
        {
            bool isHost = role == "host";
            long lastBucket = -1;
            string lastState = null;
            int accepted = 0, rejected = 0, diverged = 0, resynced = 0;
            theSession.StateChanged += delegate(MultiplayerSession s)
            {
                if (s.State.ToString() == lastState) return;
                lastState = s.State.ToString();
                emit("STATE=" + lastState + (string.IsNullOrEmpty(s.LastError) ? string.Empty : " (" + s.LastError + ")"));
            };
            theSession.CommandAccepted += delegate(MultiplayerSession s, MultiplayerCommandFeedback fb) { Interlocked.Increment(ref accepted); };
            theSession.CommandRejected += delegate(MultiplayerSession s, MultiplayerCommandFeedback fb) { Interlocked.Increment(ref rejected); emit("REJECTED=" + fb.TypeId + ":" + fb.Code + ":" + fb.Reason); };
            theSession.Diverged += delegate(MultiplayerSession s, MultiplayerDivergenceInfo info) { Interlocked.Increment(ref diverged); emit("DIVERGED=tick=" + info.Tick + ":expected=" + info.ExpectedHash + ":actual=" + info.ActualHash); };
            theSession.Resynced += delegate(MultiplayerSession s, MultiplayerDivergenceInfo info) { Interlocked.Increment(ref resynced); emit("RESYNCED=tick=" + info.Tick); };
            DateTime deadline = DateTime.UtcNow.AddSeconds(30);
            bool ended = false;
            int exitCode = 2;
            while (DateTime.UtcNow < deadline)
            {
                try { theSession.Update(0.02); }
                catch (Exception ex) { emit("ERROR=update_exception:" + ex.Message); break; }
                MultiplayerSessionState st = theSession.State;
                if (st == MultiplayerSessionState.Lobby)
                {
                    MultiplayerParticipant local = theSession.LocalParticipant;
                    if (local != null && !local.Ready) theSession.SetReady(true);
                    if (theSession.IsHost)
                    {
                        string reason;
                        if (theSession.CanStartMatch(out reason))
                        {
                            string startReason;
                            if (!theSession.StartMatch(out startReason)) emit("START_FAILED=" + startReason);
                        }
                    }
                }
                else if (st == MultiplayerSessionState.Running)
                {
                    long bucket = theSession.CurrentTick / 10;
                    if (bucket != lastBucket && bucket < 8)
                    {
                        lastBucket = bucket;
                        string err;
                        int n = 1 + (int)(bucket % 3);
                        theSession.SubmitCommand("add", "{\"n\":" + n + "}", out err);
                        theSession.SubmitCommand("ping", "{}", out err);
                    }
                }
                else if (st == MultiplayerSessionState.Ended)
                {
                    ended = true;
                    break;
                }
                else if (st == MultiplayerSessionState.Closed)
                {
                    emit("ERROR=closed_before_end:" + theSession.LastError);
                    break;
                }
                Thread.Sleep(20);
            }
            if (ended)
            {
                MultiplayerMatchResult res = theSession.Result;
                MultiplayerParticipant local = theSession.LocalParticipant;
                long localScore = 0;
                if (local != null)
                {
                    lock (sProbeGate)
                    {
                        ProbeState mine;
                        if (sProbeStates.TryGetValue(local.PlayerId, out mine) && mine != null) localScore = mine.Score;
                    }
                }
                emit("RESULT=" + (res != null ? res.ResultJson : string.Empty));
                emit("RESULT_REASON=" + (res != null ? res.Reason : string.Empty));
                emit("FINAL_TICK=" + (res != null ? res.FinalTick : 0));
                emit("FINAL_HASH=" + (res != null ? res.FinalHash : string.Empty));
                emit("SEED_MATCH=" + theSession.Seed);
                emit("SESSION_ID=" + theSession.SessionId);
                emit("LOCAL_PLAYER=" + (local != null ? local.PlayerId : string.Empty));
                emit("LOCAL_SLOT=" + (local != null ? local.SlotId : string.Empty));
                emit("ACCEPTED=" + accepted);
                emit("REJECTED_COUNT=" + rejected);
                emit("DIVERGED_COUNT=" + diverged);
                emit("RESYNCED_COUNT=" + resynced);
                emit("LOCAL_SCORE=" + localScore);
                if (isHost) { DateTime hold = DateTime.UtcNow.AddMilliseconds(700); while (DateTime.UtcNow < hold) { try { theSession.Update(0.02); } catch { } Thread.Sleep(20); } }
                try { theSession.Close(); } catch { }
                exitCode = rejected == 0 && diverged == 0 ? 0 : 2;
            }
            else if (!ended)
            {
                emit("ERROR=timeout_or_closed state=" + theSession.State + " tick=" + theSession.CurrentTick);
                try { theSession.Close(); } catch { }
            }
            return exitCode;
        }
    }
}
