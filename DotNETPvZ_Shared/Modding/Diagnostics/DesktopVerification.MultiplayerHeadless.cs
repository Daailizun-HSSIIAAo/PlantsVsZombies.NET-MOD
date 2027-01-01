// ============================================================================
// 联机无头主机 / 无头客户端（--mp-headless-host / --mp-headless-client，MP-21）：
// 不创建 Game 窗口、不初始化图形/音频，只加载 MOD 并通过公开联机 SDK（ModMultiplayer）
// 驱动任意已注册模式；供自动化回归（tools/mp_headless.ps1）与独立无头主机打包使用。
//
// 主机：监听 TCP → Lobby 自动 Ready/CanStartMatch 时 StartMatch → Running 驱动 tick →
//       直到 Ended（保留短暂收尾窗口让客户端收到 MatchEnded）/ Closed / 超时。
// 客户端：连接主机 → Lobby 自动 Ready → 等待房主 StartMatch → Running 按 --auto 提交
//         模式已声明的命令（始终走 SubmitCommand，受 ValidateCommand 与宿主限流约束）→ Ended。
//
// 输出：UTF-8 键值行（同时 Console.WriteLine 并落盘到 --out，脚本以文件为准）：
//   ROLE/MODE/PORT/STATE/RESULT/FINAL_TICK/FINAL_HASH/SEED_MATCH/LOCAL_PLAYER/LOCAL_SLOT/
//   PARTICIPANTS/ACCEPTED/REJECTED_COUNT/DIVERGED_COUNT/EXIT 等。
// 退出码：0=正常 Ended 且无分歧/拒绝/错误；2=超时、失败、Closed 或出现拒绝/分歧。
// ============================================================================
using System;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using System.Text;
using System.Threading;
using Lawn.Modding;
using Newtonsoft.Json.Linq;

namespace DotNETPvZ
{
    public static partial class Program
    {
        private const string HeadlessDefaultModeId = "mp_pvp_demo:pvp_plants";
        private const int HeadlessDefaultPort = 27015;
        private const int HeadlessDefaultTimeoutSeconds = 120;
        private const long HeadlessDefaultSeed = 20260101;

        private sealed class HeadlessOptions
        {
            public bool IsHost;
            public string ModeId = HeadlessDefaultModeId;
            public int Port = HeadlessDefaultPort;
            public string OutPath;
            public string DisplayName;
            public int TimeoutSeconds = HeadlessDefaultTimeoutSeconds;
            public long Seed = HeadlessDefaultSeed;
            public bool PreferredSlotGiven;
            public string PreferredSlot = "spec";
            public bool JoinAsPlayer;
            public string SyncModel = string.Empty;
            public string Address = "127.0.0.1";
            public string Auto = "none";
            public int AutoInterval = 10;
        }

        private sealed class HeadlessAutoPlan
        {
            public string Kind = "none";
            public string CommandType = string.Empty;
        }

        private sealed class HeadlessStats
        {
            public int Accepted;
            public int Rejected;
            public int SubmitFailed;
            public int Diverged;
            public int Resynced;
            public long PauseUntilTick;
            public bool NoEnemyLogged;
            public bool SpectatorLogged;
        }

        /// <summary>
        /// 无头主机/客户端统一入口：由 DX/GL Program.cs 在创建 Game 之前调用。
        /// 参数：--mp-headless-host | --mp-headless-client --mode= --port= --out= --name=
        ///       --timeout= --seed= --preferred-slot= [--join-as-player] --sync-model=
        /// 客户端额外：--address= --auto=none|ping|cell:&lt;cmd&gt;|enemy:&lt;cmd&gt; --auto-interval=&lt;ticks&gt;
        /// </summary>
        public static void RunMultiplayerHeadless(string[] args)
        {
            bool isHost = Array.Exists(args, a => a == "--mp-headless-host");
            List<string> lines = new List<string>();
            Action<string> emit = delegate(string line)
            {
                lines.Add(line);
                try { Console.WriteLine(line); } catch { }
            };
            int exitCode = 2;
            string outPath = null;
            HeadlessOptions opts = null;
            try
            {
                opts = ParseHeadlessOptions(args, isHost);
                outPath = opts.OutPath;
                emit("ROLE=" + (opts.IsHost ? "HOST" : "CLIENT"));
                emit("MODE=" + opts.ModeId);
                if (!opts.IsHost)
                {
                    emit("ADDRESS=" + opts.Address);
                    emit("PORT=" + opts.Port);
                    emit("AUTO=" + (string.IsNullOrEmpty(opts.Auto) ? "none" : opts.Auto));
                    emit("AUTO_INTERVAL=" + opts.AutoInterval);
                }
                else
                {
                    emit("PREFERRED_SLOT=" + (opts.JoinAsPlayer ? string.Empty : (opts.PreferredSlot ?? string.Empty)));
                }

                string baseDir = AppDomain.CurrentDomain.BaseDirectory;
                ModLoader.LoadMods(baseDir, null);

                MultiplayerModeDefinition modeDef = FindHeadlessMode(opts.ModeId);
                string configError = null;
                if (modeDef == null) configError = "mode_not_registered:" + opts.ModeId;
                else if (!string.IsNullOrEmpty(opts.SyncModel))
                {
                    bool syncRegistered = false;
                    string[] syncIds = ModMultiplayer.GetSyncModelIds();
                    for (int i = 0; i < syncIds.Length; i++)
                        if (string.Equals(syncIds[i], opts.SyncModel, StringComparison.OrdinalIgnoreCase)) { syncRegistered = true; break; }
                    if (!syncRegistered) configError = "sync_model_not_registered:" + opts.SyncModel;
                    else if (!modeDef.SupportsSyncModel(opts.SyncModel)) configError = "sync_model_not_supported:" + opts.SyncModel + ":mode=" + modeDef.Id;
                }

                if (configError != null)
                {
                    emit("ERROR=" + configError);
                    exitCode = 2;
                }
                else if (opts.IsHost)
                {
                    exitCode = RunHeadlessHost(opts, emit);
                }
                else
                {
                    exitCode = RunHeadlessClient(opts, modeDef, emit);
                }
            }
            catch (Exception ex)
            {
                emit("ERROR=exception:" + ex.GetType().Name + ":" + ex.Message);
                exitCode = 2;
            }
            emit("EXIT=" + exitCode);
            WriteHeadlessOutput(outPath, lines);
            Environment.ExitCode = exitCode;
        }

        // ================= 参数解析 =================

        private static HeadlessOptions ParseHeadlessOptions(string[] args, bool isHost)
        {
            HeadlessOptions o = new HeadlessOptions();
            o.IsHost = isHost;
            o.DisplayName = isHost ? "HeadlessHost" : "HeadlessClient";
            Dictionary<string, string> kv = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
            bool joinAsPlayer = false;
            for (int i = 0; i < args.Length; i++)
            {
                string a = args[i] ?? string.Empty;
                if (string.Equals(a, "--join-as-player", StringComparison.OrdinalIgnoreCase)) { joinAsPlayer = true; continue; }
                if (!a.StartsWith("--", StringComparison.Ordinal)) continue;
                string body = a.Substring(2);
                int eq = body.IndexOf('=');
                string key;
                string val;
                if (eq >= 0) { key = body.Substring(0, eq); val = body.Substring(eq + 1); }
                else
                {
                    key = body;
                    val = null;
                    // 兼容 `--key value` 写法（仅当下一参数不是另一个 --flag）
                    if (i + 1 < args.Length && args[i + 1] != null && !args[i + 1].StartsWith("--", StringComparison.Ordinal))
                    {
                        val = args[i + 1];
                        i++;
                    }
                }
                if (key.Length == 0) continue;
                kv[key] = val ?? string.Empty;
            }

            string v;
            if (kv.TryGetValue("join-as-player", out v)) joinAsPlayer = ParseHeadlessBool(v, true);
            if (kv.TryGetValue("mode", out v) && !string.IsNullOrWhiteSpace(v)) o.ModeId = v.Trim();
            if (kv.TryGetValue("port", out v))
            {
                int p;
                if (int.TryParse(v, NumberStyles.Integer, CultureInfo.InvariantCulture, out p) && p >= 0 && p <= 65535) o.Port = p;
            }
            if (kv.TryGetValue("out", out v) && !string.IsNullOrWhiteSpace(v)) o.OutPath = v.Trim();
            if (kv.TryGetValue("name", out v) && !string.IsNullOrWhiteSpace(v)) o.DisplayName = v.Trim();
            if (kv.TryGetValue("timeout", out v))
            {
                int t;
                if (int.TryParse(v, NumberStyles.Integer, CultureInfo.InvariantCulture, out t) && t > 0) o.TimeoutSeconds = Math.Min(t, 3600);
            }
            if (kv.TryGetValue("seed", out v))
            {
                long s;
                if (long.TryParse(v, NumberStyles.Integer, CultureInfo.InvariantCulture, out s)) o.Seed = s;
            }
            if (kv.TryGetValue("preferred-slot", out v)) { o.PreferredSlotGiven = true; o.PreferredSlot = (v ?? string.Empty).Trim(); }
            if (kv.TryGetValue("sync-model", out v)) o.SyncModel = (v ?? string.Empty).Trim();
            if (kv.TryGetValue("address", out v) && !string.IsNullOrWhiteSpace(v)) o.Address = v.Trim();
            if (kv.TryGetValue("auto", out v) && !string.IsNullOrWhiteSpace(v)) o.Auto = v.Trim();
            if (kv.TryGetValue("auto-interval", out v))
            {
                int iv;
                if (int.TryParse(v, NumberStyles.Integer, CultureInfo.InvariantCulture, out iv) && iv > 0) o.AutoInterval = Math.Min(iv, 100000);
            }

            if (joinAsPlayer) o.JoinAsPlayer = true;
            if (!isHost && !o.PreferredSlotGiven) o.PreferredSlot = string.Empty;
            return o;
        }

        private static bool ParseHeadlessBool(string theValue, bool theDefault)
        {
            if (string.IsNullOrEmpty(theValue)) return theDefault;
            switch (theValue.Trim().ToLowerInvariant())
            {
                case "1": case "true": case "yes": case "on": return true;
                case "0": case "false": case "no": case "off": return false;
                default: return theDefault;
            }
        }

        private static MultiplayerModeDefinition FindHeadlessMode(string theModeId)
        {
            MultiplayerModeDefinition[] defs = ModMultiplayer.GetRegisteredModes();
            for (int i = 0; i < defs.Length; i++)
                if (defs[i] != null && string.Equals(defs[i].Id, theModeId, StringComparison.OrdinalIgnoreCase)) return defs[i];
            return null;
        }

        private static MultiplayerSessionConfig BuildHeadlessConfig(HeadlessOptions opts)
        {
            MultiplayerSessionConfig cfg = new MultiplayerSessionConfig();
            cfg.DisplayName = opts.DisplayName;
            cfg.ModeId = opts.ModeId;
            cfg.TransportId = "tcp";
            cfg.Address = opts.Address;
            cfg.Port = opts.Port;
            cfg.TickRate = 50;
            cfg.InputDelayTicks = 2;
            cfg.HashIntervalTicks = 10;
            cfg.ReconnectGraceMs = 3000;
            cfg.PeerTimeoutMs = 10000;
            cfg.HeartbeatIntervalMs = 500;
            cfg.ConnectTimeoutMs = 4000;
            cfg.AutoReconnect = false;
            if (!string.IsNullOrEmpty(opts.SyncModel)) cfg.SyncModelId = opts.SyncModel;
            return cfg;
        }

        // ================= 无头主机 =================

        private static int RunHeadlessHost(HeadlessOptions opts, Action<string> emit)
        {
            int exitCode = 2;
            using (ModContext.Activate(new ModOwner("mp_headless", "MPHeadless", typeof(Program).Assembly)))
            {
                MultiplayerSessionConfig cfg = BuildHeadlessConfig(opts);
                cfg.SessionSeed = opts.Seed;
                cfg.PreferredSlot = opts.JoinAsPlayer ? string.Empty : (opts.PreferredSlot ?? string.Empty);
                string err;
                MultiplayerSession session = ModMultiplayer.StartHost(cfg, out err);
                if (session == null)
                {
                    emit("ERROR=start_host_failed:" + (err ?? string.Empty));
                    return 2;
                }
                try
                {
                    emit("PORT=" + session.LocalPort);
                    HeadlessStats stats = new HeadlessStats();
                    HookHeadlessSession(session, stats, opts.AutoInterval, emit);

                    DateTime deadline = DateTime.UtcNow.AddSeconds(opts.TimeoutSeconds);
                    bool ended = false, timedOut = false, closedEarly = false, updateFailed = false;
                    bool hostReadyAttempted = false;
                    DateTime holdUntil = DateTime.MinValue;
                    bool holding = false;
                    while (DateTime.UtcNow < deadline)
                    {
                        try { session.Update(0.02); }
                        catch (Exception ex)
                        {
                            emit("ERROR=update_exception:" + ex.GetType().Name + ":" + ex.Message);
                            updateFailed = true;
                            break;
                        }
                        MultiplayerSessionState st = session.State;
                        if (st == MultiplayerSessionState.Lobby)
                        {
                            // 房主自身无需 Ready（CanStartMatch 只要求非房主参与者 Ready）；调用仅为与客户端流程对齐，
                            // 宿主对房主会返回 false（不视为错误）。
                            if (!hostReadyAttempted)
                            {
                                hostReadyAttempted = true;
                                session.SetReady(true);
                            }
                            string reason;
                            if (session.CanStartMatch(out reason))
                            {
                                if (!session.StartMatch(out reason)) emit("START_FAILED=" + (reason ?? string.Empty));
                            }
                        }
                        else if (st == MultiplayerSessionState.Ended)
                        {
                            ended = true;
                            if (!holding) { holding = true; holdUntil = DateTime.UtcNow.AddMilliseconds(1000); }
                            else if (DateTime.UtcNow >= holdUntil) break;
                        }
                        else if (st == MultiplayerSessionState.Closed)
                        {
                            ended = false;
                            closedEarly = true;
                            break;
                        }
                        Thread.Sleep(20);
                    }
                    if (!ended && !closedEarly && !updateFailed && session.State == MultiplayerSessionState.Ended) ended = true;
                    if (!ended && !closedEarly && !updateFailed) timedOut = session.State != MultiplayerSessionState.Ended;
                    if (ended && session.State == MultiplayerSessionState.Closed) ended = false;

                    if (timedOut) emit("ERROR=timeout state=" + session.State + " tick=" + session.CurrentTick);
                    else if (closedEarly) emit("ERROR=closed_before_end:" + (session.LastError ?? string.Empty));
                    else if (!ended && !updateFailed) emit("ERROR=not_ended state=" + session.State + " tick=" + session.CurrentTick);
                    else if (updateFailed) emit("ERROR=update_failed state=" + session.State + " tick=" + session.CurrentTick);

                    EmitHeadlessReport(session, stats, emit);

                    string lastError = session.LastError ?? string.Empty;
                    if (ended && !string.IsNullOrEmpty(lastError)) emit("ERROR=last_error:" + lastError);
                    bool clean = ended && !timedOut && !closedEarly && !updateFailed && string.IsNullOrEmpty(lastError)
                        && stats.Diverged == 0 && stats.Resynced == 0 && stats.Rejected == 0 && stats.SubmitFailed == 0;
                    exitCode = clean ? 0 : 2;
                    try { session.Close(); } catch { }
                }
                finally
                {
                    try { if (session != null && session.State != MultiplayerSessionState.Closed) session.Close(); } catch { }
                }
            }
            return exitCode;
        }

        // ================= 无头客户端 =================

        private static int RunHeadlessClient(HeadlessOptions opts, MultiplayerModeDefinition modeDef, Action<string> emit)
        {
            int exitCode = 2;
            HeadlessAutoPlan plan;
            string planError = BuildHeadlessAutoPlan(opts.Auto, modeDef, out plan);
            if (planError != null)
            {
                emit("ERROR=" + planError);
                return 2;
            }
            emit("AUTO_COMMAND=" + (plan.Kind == "none" ? "none" : plan.CommandType));
            emit("AUTO_KIND=" + plan.Kind);

            using (ModContext.Activate(new ModOwner("mp_headless", "MPHeadless", typeof(Program).Assembly)))
            {
                MultiplayerSessionConfig cfg = BuildHeadlessConfig(opts);
                // 客户端不设置种子：由房主在 StartMatch 时下发（session.Seed 收到后用于 SEED_MATCH 比对）。
                cfg.PreferredSlot = opts.JoinAsPlayer ? string.Empty : (opts.PreferredSlot ?? string.Empty);

                string err = null;
                MultiplayerSession session = null;
                DateTime connectDeadline = DateTime.UtcNow.AddSeconds(Math.Min(opts.TimeoutSeconds, 15));
                while (session == null && DateTime.UtcNow < connectDeadline)
                {
                    session = ModMultiplayer.Connect(cfg, out err);
                    if (session == null) Thread.Sleep(300);
                }
                if (session == null)
                {
                    emit("ERROR=connect_failed:" + (err ?? string.Empty));
                    return 2;
                }
                try
                {
                    HeadlessStats stats = new HeadlessStats();
                    HookHeadlessSession(session, stats, opts.AutoInterval, emit);

                    DateTime deadline = DateTime.UtcNow.AddSeconds(opts.TimeoutSeconds);
                    bool ended = false, timedOut = false, closedEarly = false, updateFailed = false;
                    bool readyRequested = false;
                    DateTime lastReadySent = DateTime.MinValue;
                    long lastBucket = -1;
                    while (DateTime.UtcNow < deadline)
                    {
                        try { session.Update(0.02); }
                        catch (Exception ex)
                        {
                            emit("ERROR=update_exception:" + ex.GetType().Name + ":" + ex.Message);
                            updateFailed = true;
                            break;
                        }
                        MultiplayerSessionState st = session.State;
                        if (st == MultiplayerSessionState.Lobby)
                        {
                            MultiplayerParticipant local = session.LocalParticipant;
                            if (local != null && !local.Ready)
                            {
                                // 首次立即发送；未收到广播时按 500ms 重试，避免刷屏也避免单次丢包卡死。
                                DateTime now = DateTime.UtcNow;
                                if (!readyRequested || (now - lastReadySent).TotalMilliseconds >= 500)
                                {
                                    readyRequested = true;
                                    lastReadySent = now;
                                    if (!session.SetReady(true)) emit("READY_SEND_FAILED=" + (session.LastError ?? string.Empty));
                                }
                            }
                        }
                        else if (st == MultiplayerSessionState.Running && plan.Kind != "none")
                        {
                            TrySubmitHeadlessAuto(session, plan, opts, stats, ref lastBucket, emit);
                        }
                        else if (st == MultiplayerSessionState.Ended)
                        {
                            ended = true;
                            break;
                        }
                        else if (st == MultiplayerSessionState.Closed)
                        {
                            closedEarly = true;
                            break;
                        }
                        Thread.Sleep(20);
                    }
                    if (!ended && !closedEarly && !updateFailed && session.State == MultiplayerSessionState.Ended) ended = true;
                    if (!ended && !closedEarly && !updateFailed) timedOut = session.State != MultiplayerSessionState.Ended;

                    if (timedOut) emit("ERROR=timeout state=" + session.State + " tick=" + session.CurrentTick);
                    else if (closedEarly) emit("ERROR=closed_before_end:" + (session.LastError ?? string.Empty));
                    else if (!ended && !updateFailed) emit("ERROR=not_ended state=" + session.State + " tick=" + session.CurrentTick);

                    EmitHeadlessReport(session, stats, emit);

                    string lastError = session.LastError ?? string.Empty;
                    if (ended && !string.IsNullOrEmpty(lastError)) emit("ERROR=last_error:" + lastError);
                    bool clean = ended && !timedOut && !closedEarly && !updateFailed && string.IsNullOrEmpty(lastError)
                        && stats.Diverged == 0 && stats.Resynced == 0 && stats.Rejected == 0 && stats.SubmitFailed == 0;
                    exitCode = clean ? 0 : 2;
                    try { session.Close(); } catch { }
                }
                finally
                {
                    try { if (session != null && session.State != MultiplayerSessionState.Closed) session.Close(); } catch { }
                }
            }
            return exitCode;
        }

        private static string BuildHeadlessAutoPlan(string theAuto, MultiplayerModeDefinition theModeDef, out HeadlessAutoPlan thePlan)
        {
            thePlan = new HeadlessAutoPlan();
            string a = (theAuto ?? string.Empty).Trim();
            if (a.Length == 0 || string.Equals(a, "none", StringComparison.OrdinalIgnoreCase))
            {
                thePlan.Kind = "none";
                return null;
            }
            if (string.Equals(a, "ping", StringComparison.OrdinalIgnoreCase))
            {
                thePlan.Kind = "ping";
                thePlan.CommandType = "ping";
            }
            else if (a.StartsWith("cell:", StringComparison.OrdinalIgnoreCase))
            {
                thePlan.Kind = "cell";
                thePlan.CommandType = a.Substring(5).Trim();
            }
            else if (a.StartsWith("enemy:", StringComparison.OrdinalIgnoreCase))
            {
                thePlan.Kind = "enemy";
                thePlan.CommandType = a.Substring(6).Trim();
            }
            else
            {
                return "invalid_auto:" + a + " (支持 none|ping|cell:<command>|enemy:<command>)";
            }
            if (thePlan.CommandType.Length == 0) return "invalid_auto:" + a;
            if (theModeDef != null && !theModeDef.DeclaresCommand(thePlan.CommandType))
                return "auto_command_not_declared:" + thePlan.CommandType + ":mode=" + theModeDef.Id;
            return null;
        }

        private static void TrySubmitHeadlessAuto(MultiplayerSession theSession, HeadlessAutoPlan thePlan, HeadlessOptions opts, HeadlessStats stats, ref long theLastBucket, Action<string> emit)
        {
            long tick = theSession.CurrentTick;
            int interval = Math.Max(1, opts.AutoInterval);
            long bucket = tick / interval;
            if (bucket <= theLastBucket) return;
            if (tick < stats.PauseUntilTick) return;
            theLastBucket = bucket;

            MultiplayerParticipant local = theSession.LocalParticipant;
            if (local == null) return;
            if (local.IsSpectator)
            {
                if (!stats.SpectatorLogged)
                {
                    stats.SpectatorLogged = true;
                    stats.SubmitFailed++;
                    emit("AUTO_SKIP=local_is_spectator:slot=" + (local.SlotId ?? string.Empty));
                }
                return;
            }

            string type = thePlan.CommandType;
            string payload;
            if (thePlan.Kind == "ping")
            {
                payload = "{}";
            }
            else if (thePlan.Kind == "cell")
            {
                // 确定性格位：row 0..4、col 0..8；bucket 随 tick 增长，保证不越界且各端一致派生。
                int row = (int)((bucket / 5) % 5);
                int col = (int)(bucket % 9);
                JObject cell = new JObject();
                cell["row"] = row;
                cell["col"] = col;
                payload = cell.ToString(Newtonsoft.Json.Formatting.None);
            }
            else
            {
                MultiplayerParticipant target = FindHeadlessEnemy(theSession, local);
                if (target == null)
                {
                    if (!stats.NoEnemyLogged)
                    {
                        stats.NoEnemyLogged = true;
                        emit("AUTO_SKIP=no_enemy:tick=" + tick);
                    }
                    return;
                }
                JObject strike = new JObject();
                strike["targetSlot"] = target.SlotId ?? string.Empty;
                payload = strike.ToString(Newtonsoft.Json.Formatting.None);
            }

            string err;
            long seq = theSession.SubmitCommand(type, payload, out err);
            if (seq <= 0)
            {
                stats.SubmitFailed++;
                emit("SUBMIT_FAILED=" + type + ":tick=" + tick + ":" + (err ?? string.Empty));
            }
            else
            {
                emit("SUBMITTED=" + type + ":seq=" + seq + ":tick=" + tick + ":" + payload);
            }
        }

        private static MultiplayerParticipant FindHeadlessEnemy(MultiplayerSession theSession, MultiplayerParticipant theLocal)
        {
            MultiplayerParticipant[] parts = theSession.Participants;
            string myTeam = theLocal.TeamId ?? string.Empty;
            for (int i = 0; i < parts.Length; i++)
            {
                MultiplayerParticipant p = parts[i];
                if (p == null || p.IsSpectator || !p.Active) continue;
                if (p.PlayerId == theLocal.PlayerId) continue;
                if (string.Equals(p.TeamId ?? string.Empty, myTeam, StringComparison.Ordinal)) continue;
                return p;
            }
            return null;
        }

        // ================= 公共：事件、报告、输出 =================

        private static void HookHeadlessSession(MultiplayerSession theSession, HeadlessStats stats, int theAutoInterval, Action<string> emit)
        {
            theSession.StateChanged += delegate(MultiplayerSession s)
            {
                string err = s.LastError ?? string.Empty;
                emit("STATE_CHANGE=" + s.State + (err.Length > 0 ? " error=" + err : string.Empty));
            };
            theSession.CommandAccepted += delegate(MultiplayerSession s, MultiplayerCommandFeedback fb)
            {
                stats.Accepted++;
                emit("COMMAND_ACCEPTED=" + (fb.TypeId ?? string.Empty) + ":" + fb.ClientSeq + ":tick=" + fb.ScheduledTick);
            };
            theSession.CommandRejected += delegate(MultiplayerSession s, MultiplayerCommandFeedback fb)
            {
                stats.Rejected++;
                emit("COMMAND_REJECTED=" + (fb.TypeId ?? string.Empty) + ":" + fb.ClientSeq + ":" + fb.Code + ":" + (fb.Reason ?? string.Empty));
                // 会话级限流（rate_limited / queue_full）或规则拒绝后暂停后续提交，避免持续刷请求。
                int interval = Math.Max(1, theAutoInterval);
                int multiplier = (fb.Code == MultiplayerCommandRejectCode.RateLimited || fb.Code == MultiplayerCommandRejectCode.QueueFull) ? 2 : 1;
                long pauseUntil = s.CurrentTick + (long)interval * multiplier;
                if (pauseUntil > stats.PauseUntilTick) stats.PauseUntilTick = pauseUntil;
            };
            theSession.Diverged += delegate(MultiplayerSession s, MultiplayerDivergenceInfo info)
            {
                stats.Diverged++;
                emit("DIVERGED=tick=" + info.Tick + ":expected=" + (info.ExpectedHash ?? string.Empty) + ":actual=" + (info.ActualHash ?? string.Empty) + ":" + (info.Detail ?? string.Empty));
            };
            theSession.Resynced += delegate(MultiplayerSession s, MultiplayerDivergenceInfo info)
            {
                stats.Resynced++;
                emit("RESYNCED=tick=" + info.Tick);
            };
        }

        private static void EmitHeadlessReport(MultiplayerSession theSession, HeadlessStats stats, Action<string> emit)
        {
            MultiplayerMatchResult res = theSession.Result;
            MultiplayerParticipant local = theSession.LocalParticipant;
            emit("STATE=" + theSession.State);
            emit("RESULT=" + (res != null ? (res.ResultJson ?? "{}") : string.Empty));
            emit("RESULT_REASON=" + (res != null ? (res.Reason ?? string.Empty) : string.Empty));
            emit("FINAL_TICK=" + (res != null ? res.FinalTick : theSession.CurrentTick));
            emit("FINAL_HASH=" + (res != null ? (res.FinalHash ?? string.Empty) : string.Empty));
            emit("SEED_MATCH=" + theSession.Seed);
            emit("LOCAL_PLAYER=" + (local != null ? (local.PlayerId ?? string.Empty) : string.Empty));
            emit("LOCAL_SLOT=" + (local != null ? (local.SlotId ?? string.Empty) : string.Empty));
            emit("PARTICIPANTS=" + FormatHeadlessParticipants(theSession.Participants));
            emit("ACCEPTED=" + stats.Accepted);
            emit("REJECTED_COUNT=" + stats.Rejected);
            emit("SUBMIT_FAILED_COUNT=" + stats.SubmitFailed);
            emit("DIVERGED_COUNT=" + stats.Diverged);
            emit("RESYNCED_COUNT=" + stats.Resynced);
            emit("ENVELOPES_SENT=" + theSession.EnvelopesSent);
            emit("ENVELOPES_RECEIVED=" + theSession.EnvelopesReceived);
            emit("ISOLATED_EXCEPTIONS=" + ModMultiplayer.IsolatedExceptionCount);
            emit("SYNC_MODEL=" + (theSession.SyncModel != null ? theSession.SyncModel.Id : string.Empty));
            emit("CURRENT_TICK=" + theSession.CurrentTick);
            string lastError = theSession.LastError ?? string.Empty;
            if (!string.IsNullOrEmpty(lastError)) emit("LAST_ERROR=" + lastError);
        }

        private static string FormatHeadlessParticipants(MultiplayerParticipant[] theParticipants)
        {
            if (theParticipants == null || theParticipants.Length == 0) return string.Empty;
            StringBuilder sb = new StringBuilder();
            for (int i = 0; i < theParticipants.Length; i++)
            {
                MultiplayerParticipant p = theParticipants[i];
                if (p == null) continue;
                if (sb.Length > 0) sb.Append(';');
                sb.Append(p.PlayerId ?? string.Empty);
                sb.Append(":slot=").Append(p.SlotId ?? string.Empty);
                sb.Append(",team=").Append(p.TeamId ?? string.Empty);
                sb.Append(",spec=").Append(p.IsSpectator ? "1" : "0");
                sb.Append(",host=").Append(p.IsHost ? "1" : "0");
                sb.Append(",connected=").Append(p.Connected ? "1" : "0");
                sb.Append(",ready=").Append(p.Ready ? "1" : "0");
            }
            return sb.ToString();
        }

        private static void WriteHeadlessOutput(string outPath, List<string> lines)
        {
            if (string.IsNullOrEmpty(outPath)) return;
            try
            {
                string full = Path.GetFullPath(outPath);
                string dir = Path.GetDirectoryName(full);
                if (!string.IsNullOrEmpty(dir)) Directory.CreateDirectory(dir);
                File.WriteAllLines(full, lines.ToArray(), new UTF8Encoding(false));
            }
            catch (Exception ex)
            {
                try { Console.Error.WriteLine("写入 --out 失败: " + ex.Message); } catch { }
            }
        }
    }
}
