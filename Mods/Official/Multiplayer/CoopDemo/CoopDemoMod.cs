// ============================================================================
// 联机合作（真实 Board / 原版关卡）：mp_coop_demo:coop_board
// * 2-4 名玩家共同操作同一局真实《植物大战僵尸》关卡，不是 HUD 抽象棋盘。
// * 房主在真实 Board 上正常游玩（原生阳光/卡槽/植物/僵尸/波次/小推车/胜负）；
//   主线程周期抓取 Board 原生快照，由 HostAuthoritative 同步模型下发给所有客户端。
// * 客户端同样处于真实 Board（原版关卡）中，但原生模拟被冻结；收到快照后载入
//   真实 Board 状态用于显示。客户端点击真实卡槽/草坪/金币会被翻译为语义命令：
//   plant {bank,seed,row,col} / shovel {row,col} / collect {i,type,x,y}，
//   房主校验后应用到真实 Board。
// * 开局约定：所有玩家先进入同一关卡并等待开场结束；房主在 MOD 菜单点击
//   “开始对局”，随后客户端真实 Board 被房主的初始快照接管。
// * 已知边界（MVP）：房主权威快照流，无断线重连/中途加入；关卡结束即结束会话；
//   客户端本地鼠标指针与选卡高亮仅本地表现；不包含玉米加农炮等特殊语义操作。
// ============================================================================
using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.IO;
using System.Threading;
using Newtonsoft.Json.Linq;
using Lawn.Modding;

namespace MpCoopDemo
{
	public static class CoopDemoMod
	{
		public const string ModId = "mp_coop_demo";
		public const string ModeId = "mp_coop_demo:coop_board";
		public const string ModeVersion = "2.0.0";
		public const int DefaultPort = 27017;
		public const string HostAuthoritativeSyncModelId = "host_authoritative";

		private const int TickRate = 20;
		private const int CaptureIntervalMs = 25;

		private static bool sLoaded;
		private static readonly object sGate = new object();
		private static volatile MultiplayerSession sSession;
		private static Thread sPump;
		private static volatile bool sPumping;
		private static volatile bool sStartRequested;
		private static volatile string sPendingEndResult;
		private static volatile string sHostSnapshot = string.Empty;
		private static volatile int sHostSnapshotRaw;
		private static long sLastCaptureMs;
		private static volatile string sClientSnapshot = string.Empty;
		private static long sClientSnapshotTick = -1;
		private static long sAppliedClientTick = -1;
		private static volatile string sHashState = string.Empty;
		private static volatile string sLastError = string.Empty;
		private static volatile string sLastEvent = string.Empty;
		private static long sLastTick;
		private static int sCaptureCount;
		private static int sApplyCount;
		private static int sApplyFailCount;
		private static int sRejectedCommands;
		private static int sAppliedCommands;
		private static string sMirrorBoardKey = string.Empty;

		private sealed class HostCommand
		{
			public string Type;
			public string ParticipantId;
			public string Payload;
			public long Tick;
		}

		private sealed class PendingCommand
		{
			public string Type;
			public string Payload;
		}

		private static readonly object sHostCommandGate = new object();
		private static readonly Queue<HostCommand> sHostCommands = new Queue<HostCommand>();
		private static readonly object sPendingCommandGate = new object();
		private static readonly Queue<PendingCommand> sPendingCommands = new Queue<PendingCommand>();
		private static Action<string, string> sClientActionHandler;
		private static EventHandler<ModFrameEventArgs> sUpdateFrameHandler;

		private static readonly object sLogGate = new object();
		private static void Log(string theText)
		{
			try { Console.WriteLine(theText); } catch { }
			try
			{
				lock (sLogGate)
				{
					File.AppendAllText(Path.Combine(AppDomain.CurrentDomain.BaseDirectory, "mp_coop_board.log"), DateTime.Now.ToString("HH:mm:ss.fff") + " " + (theText ?? string.Empty) + Environment.NewLine);
				}
			}
			catch { }
		}
		public static void OnModLoaded(ModInfo theInfo)
		{
			if (sLoaded) return;
			sLoaded = true;
			try
			{
				ModMultiplayer.RegisterMode(DefineMode(), CreateCallbacks());
				ModMenuRegistry.RegisterItem(ModId + ".host", "联机合作：创建房间（真实 Board，TCP " + DefaultPort + "，2-4 人）", HostSession, ModMenuScope.Menu);
				ModMenuRegistry.RegisterItem(ModId + ".join", "联机合作：加入房间（真实 Board，127.0.0.1:" + DefaultPort + "）", JoinSession, ModMenuScope.Menu);
				ModMenuRegistry.RegisterItem(ModId + ".start", "联机合作：开始对局（真实 Board，2-4 人）", StartMatchNow, ModMenuScope.Menu);
				ModMenuRegistry.RegisterItem(ModId + ".leave", "联机合作：离开/关闭当前联机会话", LeaveSession, ModMenuScope.Menu);
				ModMenuRegistry.RegisterItem(ModId + ".end", "联机合作：房主结束当前对局", EndMatchNow, ModMenuScope.Menu);
				sClientActionHandler = OnClientAction;
				ModBoardCoopRuntime.ClientAction += sClientActionHandler;
				sUpdateFrameHandler = OnUpdateFrame;
				ModEvents.UpdateFrame += sUpdateFrameHandler;
				Log("[mp_coop_demo] 已注册真实 Board 联机模式 " + ModeId + "（HostAuthoritative 原生 Board 快照，2-4 人）");
			}
			catch (Exception ex)
			{
				sLoaded = false;
				Log("[mp_coop_demo] 初始化失败: " + ex.Message);
			}
		}

		public static void OnModUnloading(ModInfo theInfo)
		{
			try { if (sUpdateFrameHandler != null) ModEvents.UpdateFrame -= sUpdateFrameHandler; } catch { }
			sUpdateFrameHandler = null;
			try { if (sClientActionHandler != null) ModBoardCoopRuntime.ClientAction -= sClientActionHandler; } catch { }
			sClientActionHandler = null;
			try { ModMenuRegistry.UnregisterItem(ModId + ".leave"); } catch { }
			try { ModMenuRegistry.UnregisterItem(ModId + ".end"); } catch { }
			try { ModMenuRegistry.UnregisterItem(ModId + ".start"); } catch { }
			try { ModMenuRegistry.UnregisterItem(ModId + ".join"); } catch { }
			try { ModMenuRegistry.UnregisterItem(ModId + ".host"); } catch { }
			StopSession();
			sLoaded = false;
		}

		// ---------------------------------------------------------------------
		// 模式定义与回调（回调都可能运行在会话 pump 线程，绝不能触碰 Board）
		// ---------------------------------------------------------------------
		private static MultiplayerModeDefinition DefineMode()
		{
			return new MultiplayerModeDefinition
			{
				Id = ModeId,
				DisplayName = "合作关卡（真实 Board，2-4 人）",
				Version = ModeVersion,
				Description = "2-4 名玩家共同操作同一局真实 PvZ 关卡：房主运行原版 Board 并同步完整原生棋盘快照；客户端显示同一真实 Board，并通过语义命令（种植/铲除/收金币）参与。",
				MinPlayers = 2,
				MaxPlayers = 4,
				Slots = new MultiplayerSlotDefinition[]
				{
					new MultiplayerSlotDefinition("p1", "plants", "plants_a", "植物玩家 1"),
					new MultiplayerSlotDefinition("p2", "plants", "plants_b", "植物玩家 2"),
					new MultiplayerSlotDefinition("p3", "plants", "plants_c", "植物玩家 3"),
					new MultiplayerSlotDefinition("p4", "plants", "plants_d", "植物玩家 4"),
					new MultiplayerSlotDefinition("spec", "", "", "观战者", true)
				},
				Commands = new string[] { "plant", "shovel", "collect", "ping" },
				RequiresDeterministicSimulation = false,
				SupportedSyncModels = new string[] { HostAuthoritativeSyncModelId }
			};
		}

		private static MultiplayerModeCallbacks CreateCallbacks()
		{
			MultiplayerModeCallbacks cb = new MultiplayerModeCallbacks();
			cb.OnSessionStart = OnSessionStart;
			cb.OnTick = OnTick;
			cb.OnCommand = OnCommand;
			cb.ValidateCommand = ValidateCommand;
			cb.CaptureState = CaptureState;
			cb.RestoreState = RestoreState;
			cb.ComputeStateHash = ComputeStateHash;
			cb.OnEphemeralEvent = delegate(MultiplayerModeContext ctx, string type, string payload)
			{
				try { sLastEvent = type + " " + payload; } catch { }
			};
			cb.OnMatchEnded = delegate(MultiplayerModeContext ctx, MultiplayerMatchResult result)
			{
				Log("[mp_coop_demo] 对局结束: " + (result != null ? result.ResultJson : "(null)"));
			};
			return cb;
		}

		private static void OnSessionStart(MultiplayerModeContext ctx)
		{
			// 仅设置两端一致的 MatchState（slot 文本），真实棋盘状态全部在原生 Board 快照中。
			MultiplayerParticipant[] parts = ctx.Participants;
			for (int i = 0; i < parts.Length; i++)
			{
				MultiplayerParticipant p = parts[i];
				if (p == null) continue;
				MultiplayerPlayerState st = ctx.GetPlayer(p.PlayerId);
				st.SetString("slot", p.SlotId ?? string.Empty);
			}
			lock (sHostCommandGate) sHostCommands.Clear();
			sPendingEndResult = null;
			sHashState = sHostSnapshot ?? string.Empty;
			Log("[mp_coop_demo] 会话开始：本地=" + (ctx.IsHost ? "房主" : "客户端") + " 玩家数=" + parts.Length + " 初始快照字节=" + sHostSnapshotRaw);
		}

		private static bool ValidateCommand(MultiplayerModeContext ctx, MultiplayerParticipant p, string type, string payload, out string reason)
		{
			reason = null;
			if (p == null || p.IsSpectator) { reason = "spectator_no_command"; return false; }
			if (type == "ping") return true;
			JObject obj;
			try { obj = JObject.Parse(payload ?? "{}"); }
			catch { reason = "invalid_json"; return false; }
			if (type == "plant")
			{
				if (!InRange(obj, "bank", 0, 15) || !InRange(obj, "seed", 0, 1023) || !InRange(obj, "row", 0, 5) || !InRange(obj, "col", 0, 8)) { reason = "plant_args"; return false; }
				return true;
			}
			if (type == "shovel")
			{
				if (!InRange(obj, "row", 0, 5) || !InRange(obj, "col", 0, 8)) { reason = "shovel_args"; return false; }
				return true;
			}
			if (type == "collect")
			{
				if (!InRange(obj, "i", -1, 100000) || !InRange(obj, "type", 0, 1000)) { reason = "collect_args"; return false; }
				return true;
			}
			reason = "unknown_command";
			return false;
		}

		private static bool InRange(JObject obj, string key, int min, int max)
		{
			JToken t = obj != null ? obj[key] : null;
			if (t == null || (t.Type != JTokenType.Integer && t.Type != JTokenType.Float)) return false;
			int v;
			try { v = t.Value<int>(); } catch { return false; }
			return v >= min && v <= max;
		}

		private static int IntOf(JObject obj, string key, int def)
		{
			JToken t = obj != null ? obj[key] : null;
			if (t == null) return def;
			try { return t.Value<int>(); } catch { return def; }
		}

		private static void OnCommand(MultiplayerModeContext ctx, MultiplayerParticipant p, string type, string payload)
		{
			// pump 线程：只入队，由主线程在下一逻辑帧应用到真实 Board（HostAuthoritative 的 OnCommand 在房主执行）。
			if (ctx == null || !ctx.IsHost) return;
			JObject obj;
			try { obj = JObject.Parse(payload ?? "{}"); } catch { return; }
			HostCommand cmd = new HostCommand();
			cmd.Type = type;
			cmd.ParticipantId = p != null ? p.PlayerId : "?";
			cmd.Payload = payload ?? "{}";
			cmd.Tick = ctx.Tick;
			lock (sHostCommandGate) sHostCommands.Enqueue(cmd);
		}

		private static void OnTick(MultiplayerModeContext ctx, long tick)
		{
			sLastTick = tick;
		}

		// ---------------------------------------------------------------------
		// 快照回调（pump 线程）：返回主线程预先抓好的真实 Board 原生快照
		// ---------------------------------------------------------------------
		private static string CaptureState(MultiplayerModeContext ctx)
		{
			string s = sHostSnapshot ?? string.Empty;
			sHashState = s;
			return s;
		}

		private static void RestoreState(MultiplayerModeContext ctx, string theState)
		{
			// 客户端：只缓存最新快照与 tick，主线程 UpdateFrame 再应用到真实 Board。
			sClientSnapshot = theState ?? string.Empty;
			sClientSnapshotTick = ctx != null ? ctx.Tick : -1;
			sHashState = theState ?? string.Empty;
		}

		private static string ComputeStateHash(MultiplayerModeContext ctx)
		{
			return MultiplayerProtocol.Sha256Hex(sHashState ?? string.Empty);
		}

		// ---------------------------------------------------------------------
		// 菜单与会话生命周期
		// ---------------------------------------------------------------------
		private static void HostSession()
		{
			StopSession();
			MultiplayerSessionConfig cfg = new MultiplayerSessionConfig();
			cfg.DisplayName = "植物玩家-房主";
			cfg.ModeId = ModeId;
			cfg.SyncModelId = HostAuthoritativeSyncModelId;
			cfg.TransportId = "tcp";
			cfg.Port = DefaultPort;
			cfg.TickRate = TickRate;
			cfg.InputDelayTicks = 2;
			cfg.HashIntervalTicks = 10;
			cfg.MaxCommandPayloadBytes = 1024;
			string err;
			MultiplayerSession s = ModMultiplayer.StartHost(cfg, out err);
			if (s == null) { Log("[mp_coop_demo] 创建房间失败: " + err); return; }
			Log("[mp_coop_demo] 房间已创建，TCP 端口 " + s.LocalPort + "，等待队友加入（请先让所有人进入同一真实关卡）");
			StartPump(s);
		}

		private static void JoinSession()
		{
			StopSession();
			MultiplayerSessionConfig cfg = new MultiplayerSessionConfig();
			cfg.DisplayName = "植物玩家-队友";
			cfg.ModeId = ModeId;
			cfg.SyncModelId = HostAuthoritativeSyncModelId;
			cfg.TransportId = "tcp";
			cfg.Address = "127.0.0.1";
			cfg.Port = DefaultPort;
			cfg.MaxCommandPayloadBytes = 1024;
			cfg.AutoReconnect = false;
			string err;
			MultiplayerSession s = ModMultiplayer.Connect(cfg, out err);
			if (s == null) { Log("[mp_coop_demo] 加入房间失败: " + err); return; }
			object board = null;
			try { board = ModSceneQuery.CurrentBoard(); } catch { }
			if (board == null) Log("[mp_coop_demo] 警告：加入时尚未进入关卡；请在房主开始前进入真实关卡，否则无法显示房主棋盘");
			Log("[mp_coop_demo] 正在连接 127.0.0.1:" + DefaultPort + " ...");
			StartPump(s);
		}

		private static void LeaveSession()
		{
			StopSession();
			sPendingEndResult = null;
			Log("[mp_coop_demo] 已离开联机会话");
		}

		private static void EndMatchNow()
		{
			MultiplayerSession s = sSession;
			if (s == null) { Log("[mp_coop_demo] 结束对局失败：当前没有联机会话"); return; }
			if (!s.IsHost) { Log("[mp_coop_demo] 只有房主可以结束对局"); return; }
			if (s.State != MultiplayerSessionState.Running) { Log("[mp_coop_demo] 结束对局失败：当前对局未在进行中"); return; }
			sPendingEndResult = "{\"winner\":\"aborted\",\"reason\":\"host_end\"}";
			Log("[mp_coop_demo] 房主请求结束当前联机对局");
		}

		private static void StartMatchNow()
		{
			MultiplayerSession s = sSession;
			if (s == null) { Log("[mp_coop_demo] 开始对局失败：当前没有联机会话"); return; }
			if (!s.IsHost) { Log("[mp_coop_demo] 只有房主可以开始对局"); return; }
			object board = null;
			try { board = ModSceneQuery.CurrentBoard(); } catch { }
			string reason;
			if (!ModBoardCoopRuntime.CanStartHost(board, out reason))
			{
				Log("[mp_coop_demo] 开始对局失败：" + reason);
				return;
			}
			int raw;
			string capErr;
			string snap = ModBoardCoopRuntime.CaptureSnapshot(board, out raw, out capErr);
			if (string.IsNullOrEmpty(snap))
			{
				Log("[mp_coop_demo] 开始对局失败：无法抓取房主真实棋盘快照: " + capErr);
				return;
			}
			sHostSnapshot = snap;
			sHostSnapshotRaw = raw;
			sCaptureCount = 0;
			sStartRequested = true;
			Log("[mp_coop_demo] 已抓取房主真实棋盘初始快照：" + raw + " 字节（base64 " + snap.Length + "），请求开始；当前棋盘 " + ModBoardCoopRuntime.DescribeBoard(board));
		}

		private static void StartPump(MultiplayerSession theSession)
		{
			lock (sGate)
			{
				sSession = theSession;
				sPumping = true;
				sStartRequested = false;
				sPendingEndResult = null;
				sHostSnapshot = string.Empty;
				sClientSnapshot = string.Empty;
				sClientSnapshotTick = -1;
				sAppliedClientTick = -1;
				sHostSnapshotRaw = 0;
				sCaptureCount = 0; sApplyCount = 0; sApplyFailCount = 0; sRejectedCommands = 0; sAppliedCommands = 0;
				sLastError = string.Empty;
				sLastEvent = string.Empty;
				sLastTick = 0;
				sMirrorBoardKey = string.Empty;
				lock (sHostCommandGate) sHostCommands.Clear();
				lock (sPendingCommandGate) sPendingCommands.Clear();
				sPump = new Thread(delegate() { PumpLoop(theSession); });
				sPump.IsBackground = true;
				sPump.Name = "mp_coop_board_pump";
				sPump.Start();
			}
			theSession.StateChanged += delegate(MultiplayerSession ss)
			{
				Log("[mp_coop_demo] 状态 -> " + ss.State + (string.IsNullOrEmpty(ss.LastError) ? string.Empty : " (" + ss.LastError + ")"));
			};
			theSession.CommandRejected += delegate(MultiplayerSession ss, MultiplayerCommandFeedback fb)
			{
				Log("[mp_coop_demo] 命令被拒绝 " + fb.TypeId + " #" + fb.ClientSeq + ": " + fb.Code + " " + fb.Reason);
			};
			theSession.Diverged += delegate(MultiplayerSession ss, MultiplayerDivergenceInfo info)
			{
				Log("[mp_coop_demo] 检测到分歧 tick=" + (info != null ? info.Tick : -1) + " -> 请求重同步");
			};
			theSession.Ended += delegate(MultiplayerSession ss, MultiplayerMatchResult result)
			{
				Log("[mp_coop_demo] 对局结束 tick=" + (result != null ? result.FinalTick : 0) + " 结果=" + (result != null ? result.ResultJson : "(null)") + " 哈希=" + (result != null ? result.FinalHash : string.Empty));
			};
			theSession.Closed += delegate(MultiplayerSession ss, MultiplayerDisconnectReason reason, string detail)
			{
				Log("[mp_coop_demo] 会话关闭: " + reason + " " + detail);
			};
			theSession.Disconnected += delegate(MultiplayerSession ss, MultiplayerDisconnectReason reason, string detail)
			{
				Log("[mp_coop_demo] 连接断开: " + reason + " " + detail);
			};
		}

		private static void StopSession()
		{
			MultiplayerSession s;
			Thread t;
			lock (sGate)
			{
				s = sSession; sSession = null; sPumping = false; t = sPump; sPump = null;
			}
			object board = null;
			try { board = ModSceneQuery.CurrentBoard(); } catch { }
			ModBoardCoopRuntime.DisableMirror(board);
			sStartRequested = false;
			sPendingEndResult = null;
			sHostSnapshot = string.Empty;
			sClientSnapshot = string.Empty;
			sClientSnapshotTick = -1;
			sAppliedClientTick = -1;
			sHostSnapshotRaw = 0;
			lock (sHostCommandGate) sHostCommands.Clear();
			lock (sPendingCommandGate) sPendingCommands.Clear();
			if (s != null)
			{
				try { s.Close(); } catch { }
			}
			if (t != null && t != Thread.CurrentThread)
			{
				try { t.Join(600); } catch { }
			}
		}

		private static void PumpLoop(MultiplayerSession theSession)
		{
			while (sPumping && theSession != null)
			{
				try
				{
					theSession.Update(0.02);
					DrainPendingCommands(theSession);
					MultiplayerSessionState st = theSession.State;
					if (st == MultiplayerSessionState.Lobby)
					{
						MultiplayerParticipant local = theSession.LocalParticipant;
						if (local != null && !local.Ready) theSession.SetReady(true);
						if (theSession.IsHost && sStartRequested)
						{
							sStartRequested = false;
							string reason;
							if (theSession.CanStartMatch(out reason))
							{
								string startReason;
								if (!theSession.StartMatch(out startReason)) Log("[mp_coop_demo] 开始对局失败: " + startReason);
								else Log("[mp_coop_demo] 对局已开始（真实 Board 房主权威快照流）");
							}
							else
							{
								Log("[mp_coop_demo] 开始对局失败: " + reason);
							}
						}
					}
					else if (st == MultiplayerSessionState.Running)
					{
						string end = sPendingEndResult;
						if (theSession.IsHost && end != null)
						{
							// 在主线程 UpdateFrame 检测关卡结束/房主结束请求后，由 pump 线程在 tick 之外调用会话 API。
							sPendingEndResult = null;
							try { theSession.HostEndMatch(end, "host_end"); }
							catch (Exception ex) { Log("[mp_coop_demo] 结束对局失败: " + ex.Message); }
						}
					}
					else if (st == MultiplayerSessionState.Ended || st == MultiplayerSessionState.Closed)
					{
						break;
					}
				}
				catch (Exception ex)
				{
					Log("[mp_coop_demo] 驱动异常: " + ex.Message);
				}
				Thread.Sleep(20);
			}
		}

		private static void DrainPendingCommands(MultiplayerSession theSession)
		{
			while (true)
			{
				PendingCommand cmd;
				lock (sPendingCommandGate)
				{
					if (sPendingCommands.Count == 0) break;
					cmd = sPendingCommands.Dequeue();
				}
				if (theSession.State != MultiplayerSessionState.Running) continue;
				string err;
				long seq = theSession.SubmitCommand(cmd.Type, cmd.Payload, out err);
				if (seq <= 0) Log("[mp_coop_demo] 提交命令失败 " + cmd.Type + ": " + err);
			}
		}

		private static void OnClientAction(string theType, string thePayload)
		{
			MultiplayerSession s = sSession;
			if (s == null || s.IsHost) return;
			if (s.State != MultiplayerSessionState.Running) return;
			PendingCommand cmd = new PendingCommand();
			cmd.Type = theType;
			cmd.Payload = thePayload;
			lock (sPendingCommandGate) sPendingCommands.Enqueue(cmd);
		}

		// ---------------------------------------------------------------------
		// 主线程：应用客户端命令、抓取房主真实 Board 快照、应用客户端快照
		// ---------------------------------------------------------------------
		private static void OnUpdateFrame(object theSender, ModFrameEventArgs theArgs)
		{
			MultiplayerSession s = sSession;
			object board = null;
			try { board = ModSceneQuery.CurrentBoard(); } catch { }
			if (s == null)
			{
				// 没有会话时确保真实 Board 不处于镜像冻结状态。
				if (board != null && ModBoardCoopRuntime.IsMirror(board)) ModBoardCoopRuntime.DisableMirror(board);
				return;
			}
			MultiplayerSessionState st = s.State;
			if (st == MultiplayerSessionState.Running)
			{
				if (s.IsHost) OnHostFrame(s, board);
				else OnClientFrame(s, board);
			}
			else if (st == MultiplayerSessionState.Ended)
			{
				// 结束后冻结在最终真实棋盘画面，直到玩家主动离开会话。
				if (board != null && !s.IsHost)
				{
					// 先应用可能随 MatchEnded 同批到达的最后一张快照，再保持镜像冻结。
					OnClientFrame(s, board);
					if (!ModBoardCoopRuntime.IsMirror(board))
					{
						try { ModBoardCoopRuntime.EnableMirror(board); } catch { }
					}
				}
			}
		}

		private static void OnHostFrame(MultiplayerSession s, object board)
		{
			if (board == null) return;
			ApplyQueuedHostCommands(board);
			if (sPendingEndResult != null) return;
			bool won, ended; string reason;
			if (ModBoardCoopRuntime.IsFinished(board, out won, out reason))
			{
				string result = "{\"winner\":\"" + (won ? "plants" : "zombies") + "\",\"reason\":\"" + reason + "\"}";
				sPendingEndResult = result;
				// 结束前再抓一张最终快照，确保客户端停在终局画面。
				CaptureHostBoard(board, true);
				Log("[mp_coop_demo] 房主检测到关卡结束：" + reason + "，请求结束联机对局");
				return;
			}
			long now = Environment.TickCount64;
			if (now - sLastCaptureMs >= CaptureIntervalMs) CaptureHostBoard(board, false);
		}

		private static void CaptureHostBoard(object board, bool force)
		{
			sLastCaptureMs = Environment.TickCount64;
			int raw;
			string err;
			string snap = ModBoardCoopRuntime.CaptureSnapshot(board, out raw, out err);
			if (string.IsNullOrEmpty(snap))
			{
				if (sCaptureCount == 0 || (sCaptureCount % 50) == 0) Log("[mp_coop_demo] 房主抓取快照失败: " + err);
				return;
			}
			sHostSnapshot = snap;
			sHostSnapshotRaw = raw;
			sCaptureCount++;
			if (sCaptureCount == 1 || (sCaptureCount % 100) == 0)
			{
				Log("[mp_coop_demo] 房主快照 #" + sCaptureCount + " 原生字节=" + raw + " base64=" + snap.Length + " " + ModBoardCoopRuntime.DescribeBoard(board));
			}
		}

		private static void ApplyQueuedHostCommands(object board)
		{
			for (int n = 0; n < 32; n++)
			{
				HostCommand cmd;
				lock (sHostCommandGate)
				{
					if (sHostCommands.Count == 0) break;
					cmd = sHostCommands.Dequeue();
				}
				string err = null;
				bool ok = false;
				JObject obj;
				try { obj = JObject.Parse(cmd.Payload ?? "{}"); } catch { err = "invalid_json"; obj = new JObject(); }
				if (cmd.Type == "ping") { ok = true; }
				else if (cmd.Type == "plant")
				{
					ok = ModBoardCoopRuntime.ApplyPlantCommand(board, IntOf(obj, "bank", -1), IntOf(obj, "seed", -1), IntOf(obj, "row", -1), IntOf(obj, "col", -1), out err);
				}
				else if (cmd.Type == "shovel")
				{
					ok = ModBoardCoopRuntime.ApplyShovelCommand(board, IntOf(obj, "row", -1), IntOf(obj, "col", -1), out err);
				}
				else if (cmd.Type == "collect")
				{
					ok = ModBoardCoopRuntime.ApplyCollectCommand(board, IntOf(obj, "i", -1), IntOf(obj, "type", -1), IntOf(obj, "x", 0), IntOf(obj, "y", 0), out err);
				}
				else err = "unknown_command";
				if (ok)
				{
					sAppliedCommands++;
					if (sAppliedCommands <= 5 || (sAppliedCommands % 20) == 0)
					{
						Log("[mp_coop_demo] 房主应用 " + cmd.ParticipantId + " 的 " + cmd.Type + " @" + cmd.Tick + "（累计 " + sAppliedCommands + "） " + ModBoardCoopRuntime.DescribeBoard(board));
					}
				}
				else
				{
					sRejectedCommands++;
					Log("[mp_coop_demo] 房主拒绝 " + cmd.ParticipantId + " 的 " + cmd.Type + " @" + cmd.Tick + ": " + (err ?? "failed") + " payload=" + cmd.Payload);
				}
			}
		}

		private static void OnClientFrame(MultiplayerSession s, object board)
		{
			if (board == null)
			{
				if (sApplyFailCount == 0 || (sApplyFailCount % 200) == 0)
				{
					sApplyFailCount++;
					Log("[mp_coop_demo] 客户端等待真实关卡：当前没有 Board，无法载入房主快照");
				}
				return;
			}
			try
			{
				if (!ModBoardCoopRuntime.IsMirror(board)) ModBoardCoopRuntime.EnableMirror(board);
			}
			catch (Exception ex) { Log("[mp_coop_demo] 冻结客户端真实 Board 失败: " + ex.Message); }
			long tick = sClientSnapshotTick;
			string snap = sClientSnapshot;
			if (string.IsNullOrEmpty(snap) || tick == sAppliedClientTick) return;
			int raw; string err;
			bool ok = ModBoardCoopRuntime.ApplySnapshot(board, snap, out raw, out err);
			if (!ok)
			{
				sApplyFailCount++;
				if (sApplyFailCount <= 5 || (sApplyFailCount % 100) == 0) Log("[mp_coop_demo] 客户端载入快照失败 tick=" + tick + " raw=" + raw + " err=" + err);
				return;
			}
			sAppliedClientTick = tick;
			sApplyCount++;
			if (sApplyCount <= 3 || (sApplyCount % 50) == 0)
			{
				Log("[mp_coop_demo] 客户端载入真实 Board 快照 tick=" + tick + " 原生字节=" + raw + "（累计 " + sApplyCount + "） " + ModBoardCoopRuntime.DescribeBoard(board));
			}
		}
	}
}
