// ============================================================================
// 联机框架：会话核心（房主/客户端共用状态机、生命周期、公共 API、tick 驱动与哈希/快照）。
// 状态机：Created → Lobby → Loading → Running ⇄ Paused / Frozen → Ended → Closed。
// 所有会话方法须由同一线程调用（游戏主线程或自检线程）；网络 I/O 在传输后台线程完成，
// Update() 在主线程轮询入站帧与连接关闭状态，状态机本身无并发竞争。
// ============================================================================
using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.Globalization;
using System.Text;
using System.Threading;
using System.Threading.Tasks;
using Newtonsoft.Json.Linq;

namespace Lawn.Modding
{
	internal sealed class HostLink
	{
		public IMultiplayerConnection Conn;
		public string ParticipantId = string.Empty;
		public bool Authenticated;
		public bool Closing;
		public long CloseAtMs;
		public long LastRecvMs;
		public long ConnectedAtMs;
		public bool ClosedHandled;
		public long LastSeqFromClient;
		public long LastSeqSent;
	}

	internal sealed class ScheduledBatch
	{
		public readonly List<MultiplayerCommand> Entries = new List<MultiplayerCommand>();
		public int PayloadBytes;
	}

	internal sealed class ParticipantCommandState
	{
		public long LastSeq;
		public readonly SortedDictionary<long, MultiplayerCommandFeedback> History = new SortedDictionary<long, MultiplayerCommandFeedback>();
		public double Tokens;
		public long BucketLastMs;
	}

	internal sealed class PendingLocalCommand
	{
		public long Seq;
		public string TypeId = string.Empty;
		public string PayloadJson = "{}";
		public long SubmittedMs;
	}

	public sealed partial class MultiplayerSession : IDisposable
	{
		private const int MaxHistoryPerParticipant = 512;
		private const int MaxPendingLocalCommands = 128;
		private const int MaxMessagesPerUpdate = 512;

		private readonly MultiplayerSessionRole mRole;
		private readonly string mOwnerId;
		private readonly MultiplayerModeEntry mEntry;
		private readonly MultiplayerModeDefinition mMode;
		private readonly MultiplayerModeCallbacks mCallbacks;
		private IMultiplayerSyncModel mSyncModel;
		private MultiplayerSessionConfig mConfig;
		private MultiplayerContentStamp mLocalStamp;
		private readonly MultiplayerMatchState mMatchState;
		private readonly MultiplayerModeContext mContext;
		private readonly List<MultiplayerParticipant> mParticipants = new List<MultiplayerParticipant>();
		private readonly Stopwatch mClock = Stopwatch.StartNew();

		private string mSessionId = string.Empty;
		private MultiplayerSessionState mState = MultiplayerSessionState.Created;
		private string mLastError = string.Empty;
		private long mSeed;
		private long mCurrentTick;
		private string mLocalPlayerId = string.Empty;
		private string mLocalReconnectToken = string.Empty;
		private int mNextPlayerNumber = 1;
		private MultiplayerMatchResult mResult;
		private MultiplayerMatchRecord mRecord;
		private long mNextEnvelopeSeq;
		private bool mDisposed;

		// 生效参数（客户端在 StartMatch 时按房主下发更新）
		private int mTickRate;
		private int mInputDelayTicks;
		private int mHashIntervalTicks;
		private int mReconnectGraceMs;
		private int mPeerTimeoutMs;
		private int mHeartbeatIntervalMs;
		private int mMaxCommandPayloadBytes;
		private int mCommandsPerSecond;
		private int mMaxCommandsPerBatch;

		// 通用计时
		private long mLastUpdateMs;
		private double mTickAccumulator;
		private long mLastHeartbeatMs;

		// 会话统计（诊断）
		public int EnvelopesSent { get; private set; }
		public int EnvelopesReceived { get; private set; }
		public long ScriptVersion { get; private set; }

		// 事件
		public event Action<MultiplayerSession> StateChanged;
		public event Action<MultiplayerSession> LobbyChanged;
		public event Action<MultiplayerSession, MultiplayerParticipant> ParticipantChanged;
		public event Action<MultiplayerSession, long> TickAdvanced;
		public event Action<MultiplayerSession, MultiplayerCommandFeedback> CommandAccepted;
		public event Action<MultiplayerSession, MultiplayerCommandFeedback> CommandRejected;
		/// <summary>房主回报的命令执行结果（模式/棋盘层应用失败时为 Accepted=false, Code=ModeRejected）。</summary>
		public event Action<MultiplayerSession, MultiplayerCommandFeedback> CommandResult;
		/// <summary>收到其他参与者的表现层存在感（指针/手持卡等）；参数为 (participantId, payloadJson)。</summary>
		public event Action<MultiplayerSession, string, string> PresenceReceived;
		public event Action<MultiplayerSession, MultiplayerDivergenceInfo> Diverged;
		public event Action<MultiplayerSession, MultiplayerDivergenceInfo> Resynced;
		public event Action<MultiplayerSession, MultiplayerMatchResult> Ended;
		public event Action<MultiplayerSession, MultiplayerDisconnectReason, string> Closed;
		public event Action<MultiplayerSession, MultiplayerDisconnectReason, string> Disconnected;
		public event Action<MultiplayerSession, string, string> EphemeralEvent;
		public event Action<MultiplayerSession, string> MessageLogged;

		// ================= 公共属性 =================
		public MultiplayerSessionRole Role { get { return this.mRole; } }
		public bool IsHost { get { return this.mRole == MultiplayerSessionRole.Host; } }
		public MultiplayerSessionState State { get { return this.mState; } }
		public string StatusDetail { get { return this.mLastError; } }
		public string LastError { get { return this.mLastError; } }
		public string SessionId { get { return this.mSessionId; } }
		public string OwnerId { get { return this.mOwnerId; } }
		public string LocalPlayerId { get { return this.mLocalPlayerId; } }
		public MultiplayerModeDefinition Mode { get { return this.mMode; } }
		public MultiplayerSessionConfig Config { get { return this.mConfig; } }
		public IMultiplayerSyncModel SyncModel { get { return this.mSyncModel; } }
		public long Seed { get { return this.mSeed; } }
		public long CurrentTick { get { return this.mCurrentTick; } }
		internal void SetTickFromContext(long theTick) { this.mCurrentTick = theTick; }
		public int TickRate { get { return this.mTickRate; } }
		public MultiplayerMatchState MatchState { get { return this.mMatchState; } }
		public MultiplayerModeContext Context { get { return this.mContext; } }
		public MultiplayerMatchResult Result { get { return this.mResult; } }
		public MultiplayerMatchRecord MatchRecord { get { return this.mRecord; } }
		public int LocalPort { get { return this.mLocalPort; } }
		public string LocalEndpoint { get { return this.mLocalEndpoint; } }
		/// <summary>房主：是否正在等待重同步修复（Frozen 为修复中）。</summary>
		public bool IsResyncing { get { return this.mRole == MultiplayerSessionRole.Host && this.mPendingResync.Count > 0; } }
		internal bool IsReplay { get { return this.mReplayMode; } }
		internal long CurrentCommandGlobalSeq { get { return this.mCurrentCommandGlobalSeq; } }

		/// <summary>本地参与者副本（客户端握手前为 null）。</summary>
		public MultiplayerParticipant LocalParticipant
		{
			get
			{
				if (string.IsNullOrEmpty(this.mLocalPlayerId)) return null;
				for (int i = 0; i < this.mParticipants.Count; i++)
					if (this.mParticipants[i].PlayerId == this.mLocalPlayerId) return this.mParticipants[i].Clone(true);
				return null;
			}
		}

		/// <summary>参与者列表副本（IsLocal 已标记；不含重连令牌）。</summary>
		public MultiplayerParticipant[] Participants
		{
			get
			{
				MultiplayerParticipant[] arr = new MultiplayerParticipant[this.mParticipants.Count];
				for (int i = 0; i < arr.Length; i++)
				{
					arr[i] = this.mParticipants[i].Clone(false);
					arr[i].IsLocal = arr[i].PlayerId == this.mLocalPlayerId;
				}
				return arr;
			}
		}

		internal MultiplayerParticipant FindParticipantInternal(string thePlayerId)
		{
			if (string.IsNullOrEmpty(thePlayerId)) return null;
			for (int i = 0; i < this.mParticipants.Count; i++)
				if (this.mParticipants[i].PlayerId == thePlayerId) return this.mParticipants[i];
			return null;
		}

		internal int FindParticipantIndex(string thePlayerId)
		{
			for (int i = 0; i < this.mParticipants.Count; i++) if (this.mParticipants[i].PlayerId == thePlayerId) return i;
			return -1;
		}

		// ================= 构造与工厂 =================
		private MultiplayerSession(MultiplayerSessionRole theRole, string theOwnerId, MultiplayerModeEntry theEntry, MultiplayerSessionConfig theConfig)
		{
			this.mRole = theRole;
			this.mOwnerId = string.IsNullOrEmpty(theOwnerId) ? "unknown" : theOwnerId;
			this.mEntry = theEntry;
			this.mMode = theEntry.Definition;
			this.mCallbacks = theEntry.Callbacks;
			this.mConfig = theConfig.Clone();
			this.mTickRate = Clamp(this.mConfig.TickRate, 1, 200);
			this.mInputDelayTicks = Clamp(this.mConfig.InputDelayTicks, 0, 20);
			this.mHashIntervalTicks = this.mConfig.HashIntervalTicks <= 0 ? 10 : Math.Min(1000, this.mConfig.HashIntervalTicks);
			this.mReconnectGraceMs = Clamp(this.mConfig.ReconnectGraceMs, 0, 600000);
			this.mPeerTimeoutMs = Clamp(this.mConfig.PeerTimeoutMs, 0, 600000);
			this.mHeartbeatIntervalMs = this.mConfig.HeartbeatIntervalMs <= 0 ? 1000 : Math.Min(60000, this.mConfig.HeartbeatIntervalMs);
			this.mMaxCommandPayloadBytes = Clamp(this.mConfig.MaxCommandPayloadBytes, 16, 8192);
			this.mCommandsPerSecond = this.mConfig.CommandsPerSecond <= 0 ? 30 : Math.Min(10000, this.mConfig.CommandsPerSecond);
			this.mMaxCommandsPerBatch = Clamp(this.mConfig.MaxCommandsPerBatch, 1, MultiplayerProtocol.MaxCommandsPerBatch);
			IMultiplayerSyncModel resolvedSync = MultiplayerSyncModels.Resolve(this.mConfig.SyncModelId);
			this.mSyncModel = resolvedSync ?? MultiplayerSyncModels.Resolve(MultiplayerSyncModels.HostOrderedReplicated);
			this.mMatchState = new MultiplayerMatchState(this.FindParticipantInternal);
			this.mContext = new MultiplayerModeContext(this);
			this.mLastUpdateMs = this.NowMs();
			this.mLocalStamp = MultiplayerContentStamp.Capture(this.mMode.Id, this.mMode.Version);
		}

		private static int Clamp(int theValue, int theMin, int theMax)
		{
			if (theValue < theMin) return theMin;
			if (theValue > theMax) return theMax;
			return theValue;
		}

		internal static MultiplayerSession CreateHost(string theOwnerId, MultiplayerModeEntry theEntry, MultiplayerSessionConfig theConfig, out string theError)
		{
			theError = null;
			MultiplayerModeEntry entry = theEntry;
			MultiplayerSessionConfig cfg = theConfig.Clone();
			cfg.ModeId = entry.Definition.Id;
			IMultiplayerSyncModel sync = MultiplayerSyncModels.Resolve(cfg.SyncModelId);
			if (sync == null) { theError = "同步模型未注册: " + cfg.SyncModelId; return null; }
			if (!entry.Definition.SupportsSyncModel(sync.Id)) { theError = "模式不支持同步模型: " + sync.Id; return null; }
			if (entry.Definition.RequiresDeterministicSimulation && !sync.RequiresDeterministicSimulation) { theError = "模式要求确定性模拟，但同步模型不支持: " + sync.Id; return null; }
			if (MultiplayerTransports.Resolve(cfg.TransportId) == null) { theError = "传输未注册: " + cfg.TransportId; return null; }
			MultiplayerSession session = new MultiplayerSession(MultiplayerSessionRole.Host, theOwnerId, entry, cfg);
			if (!session.StartHostCore(out theError)) { session.Dispose(); return null; }
			return session;
		}

		internal static MultiplayerSession CreateClient(string theOwnerId, MultiplayerModeEntry theEntry, MultiplayerSessionConfig theConfig, out string theError)
		{
			theError = null;
			MultiplayerSessionConfig cfg = theConfig.Clone();
			cfg.ModeId = theEntry.Definition.Id;
			IMultiplayerSyncModel sync = MultiplayerSyncModels.Resolve(cfg.SyncModelId);
			if (sync == null) { theError = "同步模型未注册: " + cfg.SyncModelId; return null; }
			if (MultiplayerTransports.Resolve(cfg.TransportId) == null) { theError = "传输未注册: " + cfg.TransportId; return null; }
			MultiplayerSession session = new MultiplayerSession(MultiplayerSessionRole.Client, theOwnerId, theEntry, cfg);
			if (!session.ConnectCore(out theError)) { session.Dispose(); return null; }
			return session;
		}

		// ================= 时间/日志/事件辅助 =================
		private long NowMs() { return this.mClock.ElapsedMilliseconds; }

		internal void Log(string theMessage)
		{
			if (string.IsNullOrEmpty(theMessage)) return;
			try { ModDiagnostics.Log("Multiplayer", theMessage); } catch { }
			Delegate handler = this.MessageLogged;
			if (handler != null) InvokeIsolated(handler, this, theMessage);
		}

		internal static void InvokeIsolated(Delegate theHandler, params object[] theArgs)
		{
			if (theHandler == null) return;
			Delegate[] list = theHandler.GetInvocationList();
			for (int i = 0; i < list.Length; i++)
			{
				try
				{
					if (theArgs.Length == 1) ((Action<MultiplayerSession>)list[i])((MultiplayerSession)theArgs[0]);
					else if (theArgs.Length == 2 && list[i] is Action<MultiplayerSession, string>) ((Action<MultiplayerSession, string>)list[i])((MultiplayerSession)theArgs[0], (string)theArgs[1]);
					else list[i].DynamicInvoke(theArgs);
				}
				catch { ModMultiplayer.NoteIsolatedException(); }
			}
		}

		// 强类型事件 raise：用 GetInvocationList 循环 + try/catch（避免 DynamicInvoke 的 TargetInvocationException 包装开销）
		private void RaiseStateChanged()
		{
			this.ScriptVersion++;
			Action<MultiplayerSession> h = this.StateChanged;
			if (h == null) return;
			foreach (Delegate d in h.GetInvocationList()) { try { ((Action<MultiplayerSession>)d)(this); } catch { ModMultiplayer.NoteIsolatedException(); } }
		}

		private void RaiseLobbyChanged()
		{
			Action<MultiplayerSession> h = this.LobbyChanged;
			if (h == null) return;
			foreach (Delegate d in h.GetInvocationList()) { try { ((Action<MultiplayerSession>)d)(this); } catch { ModMultiplayer.NoteIsolatedException(); } }
		}

		private void RaiseParticipantChanged(MultiplayerParticipant theParticipant)
		{
			Action<MultiplayerSession, MultiplayerParticipant> h = this.ParticipantChanged;
			if (h == null) return;
			foreach (Delegate d in h.GetInvocationList()) { try { ((Action<MultiplayerSession, MultiplayerParticipant>)d)(this, theParticipant); } catch { ModMultiplayer.NoteIsolatedException(); } }
		}

		private void RaiseTickAdvanced(long theTick)
		{
			Action<MultiplayerSession, long> h = this.TickAdvanced;
			if (h == null) return;
			foreach (Delegate d in h.GetInvocationList()) { try { ((Action<MultiplayerSession, long>)d)(this, theTick); } catch { ModMultiplayer.NoteIsolatedException(); } }
		}

		private void RaiseCommandAccepted(MultiplayerCommandFeedback theFeedback)
		{
			Action<MultiplayerSession, MultiplayerCommandFeedback> h = this.CommandAccepted;
			if (h == null) return;
			foreach (Delegate d in h.GetInvocationList()) { try { ((Action<MultiplayerSession, MultiplayerCommandFeedback>)d)(this, theFeedback); } catch { ModMultiplayer.NoteIsolatedException(); } }
		}

		private void RaiseCommandRejected(MultiplayerCommandFeedback theFeedback)
		{
			Action<MultiplayerSession, MultiplayerCommandFeedback> h = this.CommandRejected;
			if (h == null) return;
			foreach (Delegate d in h.GetInvocationList()) { try { ((Action<MultiplayerSession, MultiplayerCommandFeedback>)d)(this, theFeedback); } catch { ModMultiplayer.NoteIsolatedException(); } }
		}

		private void RaiseCommandResult(MultiplayerCommandFeedback theFeedback)
		{
			Action<MultiplayerSession, MultiplayerCommandFeedback> h = this.CommandResult;
			if (h == null) return;
			foreach (Delegate d in h.GetInvocationList()) { try { ((Action<MultiplayerSession, MultiplayerCommandFeedback>)d)(this, theFeedback); } catch { ModMultiplayer.NoteIsolatedException(); } }
		}

		private void RaisePresence(string theParticipantId, string thePayloadJson)
		{
			Action<MultiplayerSession, string, string> h = this.PresenceReceived;
			if (h == null) return;
			foreach (Delegate d in h.GetInvocationList()) { try { ((Action<MultiplayerSession, string, string>)d)(this, theParticipantId, thePayloadJson); } catch { ModMultiplayer.NoteIsolatedException(); } }
		}

		private void RaiseDiverged(MultiplayerDivergenceInfo theInfo)
		{
			Action<MultiplayerSession, MultiplayerDivergenceInfo> h = this.Diverged;
			if (h == null) return;
			foreach (Delegate d in h.GetInvocationList()) { try { ((Action<MultiplayerSession, MultiplayerDivergenceInfo>)d)(this, theInfo); } catch { ModMultiplayer.NoteIsolatedException(); } }
		}

		private void RaiseResynced(MultiplayerDivergenceInfo theInfo)
		{
			Action<MultiplayerSession, MultiplayerDivergenceInfo> h = this.Resynced;
			if (h == null) return;
			foreach (Delegate d in h.GetInvocationList()) { try { ((Action<MultiplayerSession, MultiplayerDivergenceInfo>)d)(this, theInfo); } catch { ModMultiplayer.NoteIsolatedException(); } }
		}

		private void RaiseEnded(MultiplayerMatchResult theResult)
		{
			Action<MultiplayerSession, MultiplayerMatchResult> h = this.Ended;
			if (h == null) return;
			foreach (Delegate d in h.GetInvocationList()) { try { ((Action<MultiplayerSession, MultiplayerMatchResult>)d)(this, theResult); } catch { ModMultiplayer.NoteIsolatedException(); } }
		}

		private void RaiseClosed(MultiplayerDisconnectReason theReason, string theDetail)
		{
			Action<MultiplayerSession, MultiplayerDisconnectReason, string> h = this.Closed;
			if (h == null) return;
			foreach (Delegate d in h.GetInvocationList()) { try { ((Action<MultiplayerSession, MultiplayerDisconnectReason, string>)d)(this, theReason, theDetail); } catch { ModMultiplayer.NoteIsolatedException(); } }
		}

		private void RaiseDisconnected(MultiplayerDisconnectReason theReason, string theDetail)
		{
			Action<MultiplayerSession, MultiplayerDisconnectReason, string> h = this.Disconnected;
			if (h == null) return;
			foreach (Delegate d in h.GetInvocationList()) { try { ((Action<MultiplayerSession, MultiplayerDisconnectReason, string>)d)(this, theReason, theDetail); } catch { ModMultiplayer.NoteIsolatedException(); } }
		}

		private void RaiseEphemeralEvent(string theTypeId, string thePayloadJson)
		{
			Action<MultiplayerSession, string, string> h = this.EphemeralEvent;
			if (h != null)
			{
				foreach (Delegate d in h.GetInvocationList()) { try { ((Action<MultiplayerSession, string, string>)d)(this, theTypeId, thePayloadJson); } catch { ModMultiplayer.NoteIsolatedException(); } }
			}
			if (this.mCallbacks != null && this.mCallbacks.OnEphemeralEvent != null)
			{
				try { this.mCallbacks.OnEphemeralEvent(this.mContext, theTypeId, thePayloadJson); } catch { ModMultiplayer.NoteIsolatedException(); }
			}
		}

		internal void SetError(string theMessage)
		{
			this.mLastError = theMessage ?? string.Empty;
			if (!string.IsNullOrEmpty(theMessage)) this.Log(theMessage);
		}

		// ================= Update =================
		public void Update()
		{
			double dt = (this.NowMs() - this.mLastUpdateMs) / 1000.0;
			this.mLastUpdateMs = this.NowMs();
			if (dt < 0) dt = 0;
			if (dt > 1.0) dt = 1.0;
			this.Update(dt);
		}

		public void Update(double theDeltaSeconds)
		{
			if (this.mDisposed || this.mReplayMode) return;
			if (this.mState == MultiplayerSessionState.Closed) return;
			double dt = theDeltaSeconds;
			if (double.IsNaN(dt) || dt < 0) dt = 0;
			if (dt > 2.0) dt = 2.0;
			this.mLastUpdateMs = this.NowMs();

			if (this.mRole == MultiplayerSessionRole.Host) this.UpdateHost(dt);
			else this.UpdateClient(dt);

			this.UpdateCommonTimers();
		}

		private void UpdateCommonTimers()
		{
			if (this.mState == MultiplayerSessionState.Closed) return;
			long now = this.NowMs();
			if (this.mHeartbeatIntervalMs > 0 && now - this.mLastHeartbeatMs >= this.mHeartbeatIntervalMs)
			{
				this.mLastHeartbeatMs = now;
				this.SendHeartbeats();
			}
		}

		// ================= 公共 API：会话动作 =================
		/// <summary>客户端：设置准备状态（房主忽略）。</summary>
		public bool SetReady(bool theReady)
		{
			if (this.mRole == MultiplayerSessionRole.Client)
			{
				if (this.mConn == null || !this.mConn.IsOpen) { this.SetError("连接未打开"); return false; }
				this.SendToHost(MultiplayerMessageTypes.Ready, new JObject { { "ready", theReady } });
				return true;
			}
			return false;
		}

		/// <summary>客户端：请求切换槽位（房主校验是否空闲）；房主可用 HostMoveParticipant 调整他人槽位。</summary>
		public bool RequestSlot(string theSlotId)
		{
			if (this.mRole == MultiplayerSessionRole.Client)
			{
				if (this.mConn == null || !this.mConn.IsOpen) return false;
				this.SendToHost(MultiplayerMessageTypes.JoinSlot, new JObject { { "slotId", theSlotId ?? string.Empty } });
				return true;
			}
			return false;
		}

		/// <summary>房主：把自己或指定参与者移动到空闲槽位。</summary>
		public bool HostMoveParticipant(string theParticipantId, string theSlotId)
		{
			if (this.mRole != MultiplayerSessionRole.Host || this.mState != MultiplayerSessionState.Lobby) return false;
			return this.HostApplySlotChange(theParticipantId, theSlotId);
		}

		/// <summary>房主：检查是否满足开局条件（人数达 MinPlayers、未超 MaxPlayers、所有非房主参与者已准备）。</summary>
		public bool CanStartMatch(out string theReason)
		{
			theReason = null;
			if (this.mRole != MultiplayerSessionRole.Host) { theReason = "只有房主可以开始对局"; return false; }
			if (this.mState != MultiplayerSessionState.Lobby) { theReason = "当前状态不能开始对局: " + MultiplayerStateWire.ToWire(this.mState); return false; }
			int humans = 0;
			for (int i = 0; i < this.mParticipants.Count; i++)
			{
				MultiplayerParticipant p = this.mParticipants[i];
				if (!p.Active || p.IsSpectator) continue;
				humans++;
				if (!p.IsHost && (!p.Ready || !p.Connected)) { theReason = "玩家尚未全部准备: " + p.DisplayName; return false; }
			}
			if (humans < this.mMode.MinPlayers) { theReason = "人数不足（需要至少 " + this.mMode.MinPlayers + " 名玩家）"; return false; }
			if (humans > this.mMode.MaxPlayers) { theReason = "人数超过上限"; return false; }
			return true;
		}

		/// <summary>房主：开始对局（发送 StartMatch 进入 Loading，所有客户端加载完成后进入 Running）。</summary>
		public bool StartMatch(out string theReason)
		{
			theReason = null;
			if (this.mRole != MultiplayerSessionRole.Host) { theReason = "只有房主可以开始对局"; return false; }
			if (!this.CanStartMatch(out theReason)) { this.SetError(theReason); return false; }
			return this.HostStartMatch(out theReason);
		}

		public bool StartMatch() { string reason; return this.StartMatch(out reason); }

		/// <summary>请求暂停：房主直接暂停并广播；客户端发送暂停请求由房主执行。</summary>
		public bool RequestPause()
		{
			if (this.mRole == MultiplayerSessionRole.Host) return this.HostPause();
			if (this.mConn == null || !this.mConn.IsOpen) return false;
			this.SendToHost(MultiplayerMessageTypes.Pause, new JObject { { "request", true } });
			return true;
		}

		/// <summary>请求恢复：房主直接恢复并广播；客户端发送恢复请求由房主执行。</summary>
		public bool RequestResume()
		{
			if (this.mRole == MultiplayerSessionRole.Host) return this.HostResume();
			if (this.mConn == null || !this.mConn.IsOpen) return false;
			this.SendToHost(MultiplayerMessageTypes.Resume, new JObject { { "request", true } });
			return true;
		}

		/// <summary>房主：以自定义结果立即结束对局并广播 MatchEnded（非确定性外部结束，如主机中止/超时）。</summary>
		public bool HostEndMatch(string theResultJson, string theReason = "host_end")
		{
			if (this.mRole != MultiplayerSessionRole.Host) return false;
			if (this.mState == MultiplayerSessionState.Ended || this.mState == MultiplayerSessionState.Closed) return false;
			this.HostFinalizeMatch(theResultJson ?? "{}", theReason ?? "host_end", true);
			return true;
		}

		/// <summary>离开/关闭会话（客户端会通知房主；房主关闭所有连接与监听）。</summary>
		public void Leave()
		{
			if (this.mState == MultiplayerSessionState.Closed) return;
			if (this.mRole == MultiplayerSessionRole.Client)
			{
				this.SendToHost(MultiplayerMessageTypes.Leave, new JObject());
				this.CloseInternal(MultiplayerDisconnectReason.LocalClosed, "left", true);
			}
			else
			{
				this.CloseInternal(MultiplayerDisconnectReason.LocalClosed, "host closed", true);
			}
		}

		public void Close()
		{
			this.CloseInternal(MultiplayerDisconnectReason.LocalClosed, "closed", false);
		}

		public void Dispose()
		{
			if (this.mDisposed) return;
			this.mDisposed = true;
			try { this.CloseInternal(MultiplayerDisconnectReason.LocalClosed, "disposed", false); } catch { }
		}

		// ================= 命令提交 =================
		/// <summary>提交语义命令。返回本地命令序号（&gt;0）；失败返回 0 并给出原因。</summary>
		public long SubmitCommand(string theTypeId, string thePayloadJson, out string theError)
		{
			theError = null;
			string payload = string.IsNullOrEmpty(thePayloadJson) ? "{}" : thePayloadJson;
			if (string.IsNullOrEmpty(theTypeId)) { theError = "命令类型为空"; return 0; }
			if (this.mRole == MultiplayerSessionRole.Host)
			{
				MultiplayerParticipant local = this.FindParticipantInternal(this.mLocalPlayerId);
				if (local == null) { theError = "本地参与者不存在"; return 0; }
				if (this.mState != MultiplayerSessionState.Running) { theError = "会话未处于运行状态"; return 0; }
				long seq = ++this.mHostLocalSeq;
				MultiplayerCommandFeedback fb = this.HostProcessCommand(local, null, seq, theTypeId, payload);
				if (!fb.Accepted) { theError = string.IsNullOrEmpty(fb.Reason) ? fb.Code.ToWire() : fb.Reason; return 0; }
				return seq;
			}
			if (this.mRole == MultiplayerSessionRole.Client)
			{
				if (this.mState != MultiplayerSessionState.Running) { theError = this.mState == MultiplayerSessionState.Paused ? "会话已暂停" : "会话未处于运行状态"; return 0; }
				if (this.mConn == null || !this.mConn.IsOpen) { theError = "连接已断开"; return 0; }
				if (!this.mMode.DeclaresCommand(theTypeId)) { theError = "未知命令类型: " + theTypeId; return 0; }
				int bytes = MultiplayerProtocol.StrictUtf8.GetByteCount(payload);
				if (bytes > this.mMaxCommandPayloadBytes) { theError = "命令载荷超限"; return 0; }
				JToken token;
				string perr;
				if (!MultiplayerJson.TryParse(payload, this.mMaxCommandPayloadBytes, 8, out token, out perr)) { theError = "命令载荷不是合法 JSON: " + perr; return 0; }
				if (this.mPendingLocal.Count >= MaxPendingLocalCommands) { theError = "待确认命令过多"; return 0; }
				long seq = ++this.mNextClientSeq;
				PendingLocalCommand pending = new PendingLocalCommand { Seq = seq, TypeId = theTypeId, PayloadJson = payload, SubmittedMs = this.NowMs() };
				this.mPendingLocal[seq] = pending;
				bool sent = this.SendToHost(MultiplayerMessageTypes.Command, new JObject
				{
					{ "p", this.mLocalPlayerId }, { "seq", seq }, { "type", theTypeId }, { "payload", payload }
				});
				if (!sent)
				{
					this.mPendingLocal.Remove(seq);
					theError = "发送失败";
					return 0;
				}
				return seq;
			}
			theError = "未知会话角色";
			return 0;
		}

		public long SubmitCommand(string theTypeId, string thePayloadJson = "{}")
		{
			string error;
			return this.SubmitCommand(theTypeId, thePayloadJson, out error);
		}

		// ================= 模式上下文回调入口 =================
		internal void ContextEndMatch(string theResultJson)
		{
			string result = string.IsNullOrEmpty(theResultJson) ? "{}" : theResultJson;
			if (this.mReplayMode) { this.mPendingEndResult = result; return; }
			if (this.mRole == MultiplayerSessionRole.Host)
			{
				if (this.mState == MultiplayerSessionState.Running || this.mState == MultiplayerSessionState.Paused || this.mState == MultiplayerSessionState.Frozen)
				{
					if (this.mPendingEndResult == null) this.mPendingEndResult = result;
				}
			}
			else
			{
				if (this.mPendingEndResult == null) this.mPendingEndResult = result;
			}
		}

		internal void ContextSendEvent(string theTypeId, string thePayloadJson)
		{
			if (this.mRole != MultiplayerSessionRole.Host) return;
			if (string.IsNullOrEmpty(theTypeId)) return;
			string payload = string.IsNullOrEmpty(thePayloadJson) ? "{}" : thePayloadJson;
			if (payload.Length > 2048) payload = "{}";
			if (this.mPendingEvents.Count >= 64) return;
			this.mPendingEvents.Add(new KeyValuePair<string, string>(theTypeId, payload));
			if (this.mState != MultiplayerSessionState.Running && this.mState != MultiplayerSessionState.Paused && this.mState != MultiplayerSessionState.Loading)
				this.FlushHostEvents();
		}

		// ================= 哈希与快照 =================
		internal string ComputeStateHashInternal()
		{
			string modeHash = string.Empty;
			if (this.mCallbacks != null && this.mCallbacks.ComputeStateHash != null)
			{
				try { modeHash = this.mCallbacks.ComputeStateHash(this.mContext) ?? string.Empty; }
				catch (Exception ex) { modeHash = "error:" + ex.GetType().Name; ModMultiplayer.NoteIsolatedException(); }
			}
			StringBuilder sb = new StringBuilder();
			sb.Append("pvz-mp-hash/1\n");
			sb.Append("mode=").Append(this.mMode.Id).Append('@').Append(this.mMode.Version).Append('\n');
			sb.Append("tick=").Append(this.mCurrentTick.ToString(CultureInfo.InvariantCulture)).Append('\n');
			sb.Append("seed=").Append(this.mSeed.ToString(CultureInfo.InvariantCulture)).Append('\n');
			sb.Append("state=").Append(this.mMatchState.CanonicalString()).Append('\n');
			sb.Append("modeHash=").Append(modeHash).Append('\n');
			return MultiplayerProtocol.Sha256Hex(sb.ToString());
		}

		/// <summary>房主：导出当前完整快照 JSON（含校验哈希）；客户端返回 null。</summary>
		public string ExportSnapshotJson()
		{
			if (this.mRole != MultiplayerSessionRole.Host) return null;
			return this.HostBuildSnapshot(out this.mLastBuiltSnapshotHash);
		}

		internal string HostBuildSnapshot(out string theHash)
		{
			this.mContext.Tick = this.mCurrentTick;
			string modeState = string.Empty;
			if (this.mCallbacks != null && this.mCallbacks.CaptureState != null)
			{
				try { modeState = this.mCallbacks.CaptureState(this.mContext) ?? string.Empty; }
				catch (Exception ex) { this.SetError("CaptureState 失败: " + ex.Message); modeState = string.Empty; ModMultiplayer.NoteIsolatedException(); }
			}
			MultiplayerSnapshot snap = new MultiplayerSnapshot();
			snap.Version = MultiplayerSnapshot.CurrentVersion;
			snap.Tick = this.mCurrentTick;
			snap.Seed = this.mSeed;
			snap.State = MultiplayerStateWire.ToWire(this.mState);
			snap.MatchState = this.mMatchState.ToJObject();
			snap.ModeState = modeState;
			if (this.mResult != null) snap.Result = this.mResult.Clone();
			snap.Hash = this.ComputeStateHashInternal();
			if (this.TestSnapshotHook != null)
			{
				try { this.TestSnapshotHook(snap); } catch { }
			}
			theHash = snap.Hash;
			return snap.ToJson();
		}

		/// <summary>把快照应用到当前会话（用于客户端重同步/重连与诊断测试）：恢复状态、调用模式恢复回调并校验哈希。</summary>
		internal bool ApplySnapshotText(string theSnapshotJson, out string theError)
		{
			theError = null;
			MultiplayerSnapshot snap;
			if (!MultiplayerSnapshot.TryParse(theSnapshotJson, out snap, out theError)) return false;
			return this.ApplySnapshotObject(snap, out theError);
		}

		internal bool ApplySnapshotObject(MultiplayerSnapshot theSnapshot, out string theError)
		{
			theError = null;
			if (theSnapshot == null) { theError = "snapshot_missing"; return false; }
			if (theSnapshot.Version != MultiplayerSnapshot.CurrentVersion) { theError = "snapshot_version"; return false; }
			// 先保存旧状态以便失败时告知（不静默继续：失败保持当前冻结状态）
			long oldSeed = this.mSeed;
			long oldTick = this.mCurrentTick;
			this.mSeed = theSnapshot.Seed;
			this.mCurrentTick = theSnapshot.Tick;
			this.mContext.Tick = theSnapshot.Tick;
			this.mMatchState.Reset(theSnapshot.Seed);
			string applyError;
			if (!this.mMatchState.Apply(theSnapshot.MatchState, out applyError))
			{
				this.mSeed = oldSeed; this.mCurrentTick = oldTick; this.mContext.Tick = oldTick;
				theError = "match_state: " + applyError;
				return false;
			}
			if (this.mCallbacks != null && this.mCallbacks.RestoreState != null)
			{
				try { this.mCallbacks.RestoreState(this.mContext, theSnapshot.ModeState ?? string.Empty); }
				catch (Exception ex)
				{
					theError = "restore_mode_state: " + ex.Message;
					this.mSeed = oldSeed; this.mCurrentTick = oldTick; this.mContext.Tick = oldTick;
					return false;
				}
			}
			string localHash = this.ComputeStateHashInternal();
			if (!string.Equals(localHash, theSnapshot.Hash, StringComparison.Ordinal))
			{
				theError = "snapshot_hash_mismatch";
				return false;
			}
			return true;
		}

		/// <summary>仅测试/诊断：供自检篡改快照内容，验证恢复校验路径。</summary>
		internal Action<MultiplayerSnapshot> TestSnapshotHook;

		// ================= 模式回调调用（隔离异常） =================
		private bool InvokeSessionStart()
		{
			this.mContext.Tick = this.mCurrentTick;
			if (this.mCallbacks.OnSessionStart == null) return true;
			try { this.mCallbacks.OnSessionStart(this.mContext); return true; }
			catch (Exception ex)
			{
				this.SetError("模式 OnSessionStart 异常: " + ex.Message);
				ModMultiplayer.NoteIsolatedException();
				return false;
			}
		}

		private void InvokeOnTick(long theTick)
		{
			this.mContext.Tick = theTick;
			if (this.mCallbacks.OnTick == null) return;
			try { this.mCallbacks.OnTick(this.mContext, theTick); }
			catch (Exception ex)
			{
				this.SetError("模式 OnTick 异常(tick " + theTick + "): " + ex.Message);
				ModMultiplayer.NoteIsolatedException();
			}
		}

		private bool InvokeOnCommandCore(MultiplayerParticipant theParticipant, string theTypeId, string thePayloadJson, long theTick, long theGlobalSeq = 0)
		{
			this.mContext.Tick = theTick;
			this.mCurrentCommandGlobalSeq = theGlobalSeq;
			if (this.mCallbacks.OnCommand == null) { this.mCurrentCommandGlobalSeq = 0; return true; }
			try { this.mCallbacks.OnCommand(this.mContext, theParticipant, theTypeId, thePayloadJson ?? "{}"); return true; }
			catch (Exception ex)
			{
				this.SetError("模式 OnCommand 异常(tick " + theTick + ", " + theTypeId + "): " + ex.Message);
				ModMultiplayer.NoteIsolatedException();
				return false;
			}
			finally { this.mCurrentCommandGlobalSeq = 0; }
		}

		private void InvokeMatchEndedCallbacks()
		{
			if (this.mCallbacks.OnMatchEnded == null || this.mResult == null) return;
			this.mContext.Tick = this.mCurrentTick;
			try { this.mCallbacks.OnMatchEnded(this.mContext, this.mResult); }
			catch (Exception ex) { this.SetError("模式 OnMatchEnded 异常: " + ex.Message); ModMultiplayer.NoteIsolatedException(); }
		}

		private string NewToken()
		{
			byte[] bytes = Guid.NewGuid().ToByteArray();
			StringBuilder sb = new StringBuilder(32);
			for (int i = 0; i < bytes.Length; i++) sb.Append(bytes[i].ToString("x2"));
			return sb.ToString();
		}

		private static string SanitizeName(string theName, string theDefault)
		{
			string name = (theName ?? string.Empty).Trim();
			if (name.Length == 0) name = theDefault;
			if (name.Length > 24) name = name.Substring(0, 24);
			StringBuilder sb = new StringBuilder(name.Length);
			for (int i = 0; i < name.Length; i++)
			{
				char c = name[i];
				if (char.IsControl(c)) continue;
				sb.Append(c);
			}
			return sb.Length == 0 ? theDefault : sb.ToString();
		}

		// ================= 子文件共享字段声明（partial 实际字段在各文件内） =================
		private int mLocalPort;
		private string mLocalEndpoint = string.Empty;
		private string mPendingEndResult;
		private readonly List<KeyValuePair<string, string>> mPendingEvents = new List<KeyValuePair<string, string>>();
		private string mLastBuiltSnapshotHash = string.Empty;
		private bool mReplayMode;
		private long mCurrentCommandGlobalSeq;
	}
}
