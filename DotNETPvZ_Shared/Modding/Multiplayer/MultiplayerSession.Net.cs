// ============================================================================
// 联机框架：会话网络状态机（房主监听/大厅/加载/固定 tick 推进/广播 与 客户端握手/收包/分歧冻结/重同步/重连）。
// 与主文件 MultiplayerSession.cs 同属 partial class；所有方法均由 Update() 在单线程驱动。
// ============================================================================
using System;
using System.Collections.Generic;
using System.Globalization;
using System.Threading;
using System.Threading.Tasks;
using Newtonsoft.Json.Linq;

namespace Lawn.Modding
{
	public sealed partial class MultiplayerSession
	{
		// ================= 房主字段 =================
		private IMultiplayerListener mListener;
		private readonly List<HostLink> mHostLinks = new List<HostLink>();
		private Task<IMultiplayerConnection> mPendingAccept;
		private CancellationTokenSource mAcceptCts;
		private readonly Dictionary<string, ParticipantCommandState> mParticipantStates = new Dictionary<string, ParticipantCommandState>(StringComparer.Ordinal);
		private readonly SortedDictionary<long, ScheduledBatch> mScheduled = new SortedDictionary<long, ScheduledBatch>();
		private readonly HashSet<string> mPendingResync = new HashSet<string>(StringComparer.Ordinal);
		private readonly HashSet<string> mLoadedPlayers = new HashSet<string>(StringComparer.Ordinal);
		private readonly Dictionary<string, long> mDisconnectedAtMs = new Dictionary<string, long>(StringComparer.Ordinal);
		private long mHostLocalSeq;
		private long mNextGlobalSeq;
		private long mLoadingStartedMs;
		private int mNextJoinOrder;

		// 已接受命令追踪（用于房主执行后回报 command_result；按全局序号索引，有界）
		private sealed class SentCommandInfo
		{
			public string ParticipantId = string.Empty;
			public string TypeId = string.Empty;
			public long ScheduledTick;
		}
		private const int MaxTrackedSentCommands = 4096;
		private const int MaxPresencePayloadBytes = 512;
		private readonly SortedDictionary<long, SentCommandInfo> mSentCommands = new SortedDictionary<long, SentCommandInfo>();

		// ================= 客户端字段 =================
		private IMultiplayerConnection mConn;
		private Task<IMultiplayerConnection> mPendingConnect;
		private CancellationTokenSource mPendingConnectCts;
		private long mReconnectNextAtMs;
		private long mReconnectDeadlineMs;
		private int mReconnectAttempts;
		private long mHelloSentMs;
		private bool mAwaitingHelloAck;
		private long mLastRecvFromHostMs;
		private long mLastSeqFromHost;
		private long mNextClientSeq;
		private readonly Dictionary<long, PendingLocalCommand> mPendingLocal = new Dictionary<long, PendingLocalCommand>();
		private long mLastResyncRequestMs;
		private MultiplayerDivergenceInfo mLastDivergence;
		private string mLastRejectCode = string.Empty;
		private string mLastRejectReason = string.Empty;

		/// <summary>最近一次握手被房主拒绝的稳定代码（如 content_mismatch）；成功后清空。</summary>
		public string LastRejectCode { get { return this.mLastRejectCode; } }
		public string LastRejectReason { get { return this.mLastRejectReason; } }

		// =====================================================================
		// 房主：启动 / 接受连接 / 收包 / tick 推进 / 宽限与超时
		// =====================================================================
		private bool StartHostCore(out string theError)
		{
			theError = null;
			IMultiplayerTransport transport = MultiplayerTransports.Resolve(this.mConfig.TransportId);
			if (transport == null) { theError = "传输未注册: " + this.mConfig.TransportId; return false; }
			try
			{
				MultiplayerEndpointOptions options = this.mConfig.ToEndpointOptions();
				options.Port = this.mConfig.Port;
				this.mListener = transport.ListenAsync(options, CancellationToken.None).GetAwaiter().GetResult();
			}
			catch (Exception ex)
			{
				theError = "监听失败: " + ex.GetBaseException().Message;
				return false;
			}
			if (this.mListener == null) { theError = "监听失败"; return false; }
			this.mLocalPort = this.mListener.Port;
			this.mLocalEndpoint = this.mListener.Endpoint ?? string.Empty;
			this.mSessionId = this.NewToken().Substring(0, 16);
			this.mSeed = this.mConfig.SessionSeed != 0 ? this.mConfig.SessionSeed : this.NewRandomSeed();
			this.mNextPlayerNumber = 1;
			this.mNextJoinOrder = 1;
			this.mCurrentTick = 0;
			this.mContext.Tick = 0;
			this.mMatchState.Reset(this.mSeed);

			MultiplayerSlotDefinition slot = this.AllocateSlotForPlayer(this.mConfig.PreferredSlot);
			if (slot == null)
			{
				theError = "模式没有可供房主使用的槽位";
				try { this.mListener.Close(); } catch { }
				this.mListener = null;
				return false;
			}
			MultiplayerParticipant host = new MultiplayerParticipant();
			host.PlayerId = "p" + (this.mNextPlayerNumber++);
			host.DisplayName = SanitizeName(this.mConfig.DisplayName, "Host");
			ApplySlotToParticipant(host, slot);
			host.IsHost = true;
			host.Connected = true;
			host.Ready = true;
			host.IsLocal = true;
			host.Active = true;
			host.JoinedOrder = 0;
			host.ReconnectToken = string.Empty;
			this.mParticipants.Add(host);
			this.mLocalPlayerId = host.PlayerId;
			this.BuildHostRecord();

			try
			{
				this.mAcceptCts = new CancellationTokenSource();
				this.mPendingAccept = this.mListener.AcceptAsync(this.mAcceptCts.Token);
			}
			catch (Exception ex)
			{
				theError = "监听启动失败: " + ex.Message;
				try { this.mListener.Close(); } catch { }
				this.mListener = null;
				return false;
			}
			this.mState = MultiplayerSessionState.Lobby;
			this.Log("房主会话已创建: session=" + this.mSessionId + " mode=" + this.mMode.Id + " endpoint=" + this.mLocalEndpoint);
			this.RaiseStateChanged();
			this.RaiseLobbyChanged();
			return true;
		}

		private long NewRandomSeed()
		{
			byte[] bytes = Guid.NewGuid().ToByteArray();
			long value = BitConverter.ToInt64(bytes, 0);
			if (value == 0) value = 1;
			return value;
		}

		private void PollHostAccept()
		{
			if (this.mPendingAccept == null) return;
			if (!this.mPendingAccept.IsCompleted) return;
			Task<IMultiplayerConnection> task = this.mPendingAccept;
			this.mPendingAccept = null;
			if (this.mState != MultiplayerSessionState.Closed && this.mListener != null && this.mAcceptCts != null)
			{
				try { this.mPendingAccept = this.mListener.AcceptAsync(this.mAcceptCts.Token); }
				catch { }
			}
			if (task.Status != TaskStatus.RanToCompletion)
			{
				if (this.mState != MultiplayerSessionState.Closed && !task.IsCanceled)
					this.Log("接受连接失败: " + (task.Exception != null ? task.Exception.GetBaseException().Message : "canceled"));
				return;
			}
			IMultiplayerConnection conn = task.Result;
			if (conn == null) return;
			if (this.mState == MultiplayerSessionState.Closed)
			{
				try { conn.Close(MultiplayerDisconnectReason.HostClosed, "session closed"); } catch { }
				return;
			}
			if (this.mHostLinks.Count >= 64)
			{
				try { conn.Close(MultiplayerDisconnectReason.Kicked, "too_many_connections"); } catch { }
				return;
			}
			HostLink link = new HostLink();
			link.Conn = conn;
			link.ConnectedAtMs = this.NowMs();
			link.LastRecvMs = link.ConnectedAtMs;
			this.mHostLinks.Add(link);
		}

		private void UpdateHost(double theDeltaSeconds)
		{
			this.PollHostAccept();
			long now = this.NowMs();
			HostLink[] links = this.mHostLinks.ToArray();
			for (int i = 0; i < links.Length; i++)
			{
				HostLink link = links[i];
				if (link == null || link.Conn == null || !this.mHostLinks.Contains(link)) continue;
				if (!link.Closing)
				{
					int count = 0;
					byte[] payload;
					while (count < MaxMessagesPerUpdate && link.Conn.TryReceive(out payload))
					{
						count++;
						link.LastRecvMs = now;
						MultiplayerEnvelope env;
						string perr;
						if (!MultiplayerEnvelope.TryFromBytes(payload, out env, out perr))
						{
							this.Log("收到畸形信封(" + link.Conn.RemoteEndpoint + "): " + perr);
							this.SendHostReject(link, MultiplayerRejectCodes.ProtocolError, perr, true);
							break;
						}
						if (env.Type != MultiplayerMessageTypes.Hello)
						{
							if (!link.Authenticated)
							{
								this.SendHostReject(link, MultiplayerRejectCodes.BadRequest, "未完成握手", true);
								break;
							}
							if (env.Seq > 0 && env.Seq <= link.LastSeqFromClient)
							{
								this.SendHostReject(link, MultiplayerRejectCodes.ProtocolError, "信封序号重复或乱序", true);
								break;
							}
							if (env.Seq > 0) link.LastSeqFromClient = env.Seq;
						}
						else if (env.Seq > 0 && env.Seq > link.LastSeqFromClient)
						{
							link.LastSeqFromClient = env.Seq;
						}
						this.EnvelopesReceived++;
						this.HostHandleMessage(link, env);
						if (this.mState == MultiplayerSessionState.Closed || link.Closing) break;
						if (!this.mHostLinks.Contains(link)) break;
					}
				}
				if (!this.mHostLinks.Contains(link)) continue;
				if (link.Conn == null || !link.Conn.IsOpen)
				{
					this.HostHandleLinkClosed(link);
					continue;
				}
				if (link.Closing && link.CloseAtMs > 0 && now >= link.CloseAtMs)
				{
					try { link.Conn.Close(MultiplayerDisconnectReason.LocalClosed, "closing"); } catch { }
					this.mHostLinks.Remove(link);
					continue;
				}
				if (!link.Closing && !link.Authenticated && now - link.ConnectedAtMs > Math.Max(2000, this.mConfig.ConnectTimeoutMs))
				{
					this.SendHostReject(link, MultiplayerRejectCodes.ProtocolError, "握手超时", true);
					continue;
				}
				if (!link.Closing && this.mPeerTimeoutMs > 0 && now - link.LastRecvMs > this.mPeerTimeoutMs)
				{
					this.Log("对端心跳超时: " + (link.Authenticated ? link.ParticipantId : link.Conn.RemoteEndpoint));
					try { link.Conn.Close(MultiplayerDisconnectReason.Timeout, "heartbeat_timeout"); } catch { }
					this.HostHandleLinkClosed(link);
				}
			}
			if (this.mState == MultiplayerSessionState.Closed) return;
			this.HostProcessReconnectGrace(now);

			if (this.mState == MultiplayerSessionState.Running)
			{
				this.mTickAccumulator += theDeltaSeconds * this.mTickRate;
				int steps = 0;
				while (this.mTickAccumulator >= 1.0 && steps < 8 && this.mState == MultiplayerSessionState.Running)
				{
					this.mTickAccumulator -= 1.0;
					steps++;
					this.HostStepTick();
				}
				if (this.mTickAccumulator > 4.0) this.mTickAccumulator = 0;
			}
			this.FlushHostEvents();
			if (this.mState == MultiplayerSessionState.Loading && now - this.mLoadingStartedMs > Math.Max(5000, this.mConfig.ConnectTimeoutMs * 2))
				this.HostAbortLoading("加载超时");
		}

		private void HostHandleLinkClosed(HostLink link)
		{
			if (link == null) return;
			this.mHostLinks.Remove(link);
			if (link.ClosedHandled) return;
			link.ClosedHandled = true;
			if (this.mState == MultiplayerSessionState.Closed) return;
			if (!link.Authenticated || string.IsNullOrEmpty(link.ParticipantId)) return;
			if (link.Closing) return;
			// 同一参与者可能已由新连接替换（重连）
			for (int i = 0; i < this.mHostLinks.Count; i++)
			{
				HostLink other = this.mHostLinks[i];
				if (other != null && other.Authenticated && !other.Closing && other.Conn != null && other.Conn.IsOpen && other.ParticipantId == link.ParticipantId) return;
			}
			MultiplayerParticipant p = this.FindParticipantInternal(link.ParticipantId);
			if (p == null) return;
			this.HostParticipantLost(p, link.Conn != null ? link.Conn.CloseReason : MultiplayerDisconnectReason.None, link.Conn != null ? link.Conn.CloseDetail : null);
		}

		private void HostParticipantLost(MultiplayerParticipant p, MultiplayerDisconnectReason reason, string detail)
		{
			if (p == null) return;
			if (this.mState == MultiplayerSessionState.Lobby)
			{
				this.mParticipants.Remove(p);
				this.mDisconnectedAtMs.Remove(p.PlayerId);
				this.Log("玩家离开大厅: " + p.DisplayName + (string.IsNullOrEmpty(detail) ? "" : " (" + detail + ")"));
				this.HostBroadcastLobbyState();
				this.RaiseLobbyChanged();
				this.RaiseParticipantChanged(p.Clone(false));
				return;
			}
			if (this.mState == MultiplayerSessionState.Loading)
			{
				this.mParticipants.Remove(p);
				this.mLoadedPlayers.Remove(p.PlayerId);
				this.mDisconnectedAtMs.Remove(p.PlayerId);
				this.HostAbortLoading("玩家在加载中断开: " + p.DisplayName);
				return;
			}
			if (this.mState == MultiplayerSessionState.Running || this.mState == MultiplayerSessionState.Paused || this.mState == MultiplayerSessionState.Frozen)
			{
				p.Connected = false;
				p.Ready = false;
				this.mPendingResync.Remove(p.PlayerId);
				this.RaiseParticipantChanged(p.Clone(false));
				if (this.mReconnectGraceMs <= 0)
				{
					this.HostExpireParticipant(p, "left");
				}
				else
				{
					this.mDisconnectedAtMs[p.PlayerId] = this.NowMs() + this.mReconnectGraceMs;
					this.Log("玩家断线，保留槽位等待重连: " + p.DisplayName + " (" + this.mReconnectGraceMs + "ms)");
					this.HostBroadcastLobbyState();
				}
				return;
			}
			p.Connected = false;
			this.RaiseParticipantChanged(p.Clone(false));
		}

		private void HostProcessReconnectGrace(long theNowMs)
		{
			if (this.mDisconnectedAtMs.Count == 0) return;
			List<string> expired = null;
			foreach (KeyValuePair<string, long> kv in this.mDisconnectedAtMs)
			{
				if (theNowMs < kv.Value) continue;
				if (expired == null) expired = new List<string>();
				expired.Add(kv.Key);
			}
			if (expired == null) return;
			for (int i = 0; i < expired.Count; i++)
			{
				string pid = expired[i];
				this.mDisconnectedAtMs.Remove(pid);
				MultiplayerParticipant p = this.FindParticipantInternal(pid);
				if (p != null && p.Active) this.HostExpireParticipant(p, "reconnect_timeout");
			}
		}

		private void HostExpireParticipant(MultiplayerParticipant p, string theDetail)
		{
			if (p == null) return;
			this.mDisconnectedAtMs.Remove(p.PlayerId);
			this.mPendingResync.Remove(p.PlayerId);
			if (!p.Active) return;
			p.Active = false;
			p.Connected = false;
			p.Ready = false;
			this.Log("参与者离开对局: " + p.DisplayName + " (" + theDetail + ")");
			this.HostBroadcastLobbyState();
			this.RaiseLobbyChanged();
			this.RaiseParticipantChanged(p.Clone(false));
		}

		private void HostRemoveParticipantByLeave(MultiplayerParticipant p)
		{
			if (p == null) return;
			if (this.mState == MultiplayerSessionState.Lobby)
			{
				this.mParticipants.Remove(p);
				this.mDisconnectedAtMs.Remove(p.PlayerId);
				this.HostBroadcastLobbyState();
				this.RaiseLobbyChanged();
				this.RaiseParticipantChanged(p.Clone(false));
				return;
			}
			if (this.mState == MultiplayerSessionState.Loading)
			{
				this.mParticipants.Remove(p);
				this.mLoadedPlayers.Remove(p.PlayerId);
				this.mDisconnectedAtMs.Remove(p.PlayerId);
				this.HostAbortLoading("玩家在加载中离开: " + p.DisplayName);
				return;
			}
			if (this.mState == MultiplayerSessionState.Running || this.mState == MultiplayerSessionState.Paused || this.mState == MultiplayerSessionState.Frozen)
			{
				this.HostExpireParticipant(p, "left");
				return;
			}
			p.Connected = false;
			this.RaiseParticipantChanged(p.Clone(false));
		}

		// ================= 房主：消息分发 =================
		private void HostHandleMessage(HostLink link, MultiplayerEnvelope env)
		{
			if (link == null || env == null) return;
			JObject body = env.Body ?? new JObject();
			switch (env.Type)
			{
				case MultiplayerMessageTypes.Hello:
					this.HostHandleHello(link, body);
					return;
				case MultiplayerMessageTypes.Heartbeat:
					return;
				case MultiplayerMessageTypes.Leave:
					if (link.Authenticated)
					{
						MultiplayerParticipant leaving = this.FindParticipantInternal(link.ParticipantId);
						if (leaving != null) this.HostRemoveParticipantByLeave(leaving);
					}
					if (link.Authenticated)
					{
						JObject db = new JObject();
						db["reason"] = "LocalClosed";
						db["detail"] = "left";
						this.SendToLink(link, MultiplayerMessageTypes.Disconnect, db);
					}
					link.Closing = true;
					link.CloseAtMs = this.NowMs() + 100;
					return;
				case MultiplayerMessageTypes.JoinSlot:
					if (this.mState != MultiplayerSessionState.Lobby) { this.SendLobbyStateTo(link); return; }
					{
						string slotId = MultiplayerJson.GetString(body, "slotId", string.Empty);
						string reason;
						if (!this.HostApplySlotChange(link.ParticipantId, slotId, out reason))
						{
							this.Log("换槽被忽略(" + link.ParticipantId + "): " + reason);
							this.SendLobbyStateTo(link);
						}
					}
					return;
				case MultiplayerMessageTypes.Ready:
					{
						MultiplayerParticipant rp = this.FindParticipantInternal(link.ParticipantId);
						if (rp == null || this.mState != MultiplayerSessionState.Lobby) return;
						rp.Ready = MultiplayerJson.GetBool(body, "ready", false);
						this.HostBroadcastLobbyState();
						this.RaiseParticipantChanged(rp.Clone(false));
					}
					return;
				case MultiplayerMessageTypes.Command:
					this.HostHandleClientCommand(link, body);
					return;
				case MultiplayerMessageTypes.ClientLoaded:
					if (this.mState != MultiplayerSessionState.Loading) return;
					this.mLoadedPlayers.Add(link.ParticipantId);
					this.HostCheckLoadingComplete();
					return;
				case MultiplayerMessageTypes.Pause:
					if (this.mState == MultiplayerSessionState.Running) this.HostPause();
					return;
				case MultiplayerMessageTypes.Resume:
					if (this.mState == MultiplayerSessionState.Paused) this.HostResume();
					return;
				case MultiplayerMessageTypes.RequestResync:
					if (this.mState == MultiplayerSessionState.Ended) { this.HostSendMatchEndedTo(link); return; }
					if (this.mState == MultiplayerSessionState.Running || this.mState == MultiplayerSessionState.Paused || this.mState == MultiplayerSessionState.Frozen)
						this.HostSendResync(link);
					return;
				case MultiplayerMessageTypes.ResyncAck:
					this.mPendingResync.Remove(link.ParticipantId);
					this.Log("重同步完成: " + link.ParticipantId + " tick=" + MultiplayerJson.GetLong(body, "tick", -1));
					return;
				case MultiplayerMessageTypes.Event:
					return;
				case MultiplayerMessageTypes.Presence:
					this.HostHandleClientPresence(link, body);
					return;
				case MultiplayerMessageTypes.Disconnect:
					if (link.Authenticated)
					{
						MultiplayerParticipant dp = this.FindParticipantInternal(link.ParticipantId);
						if (dp != null) this.HostParticipantLost(dp, MultiplayerDisconnectReason.RemoteClosed, MultiplayerJson.GetString(body, "detail", "disconnect"));
					}
					link.Closing = true;
					link.CloseAtMs = this.NowMs() + 100;
					return;
				default:
					this.SendHostReject(link, MultiplayerRejectCodes.BadRequest, "不支持的消息类型: " + env.Type, false);
					return;
			}
		}

		private void HostHandleHello(HostLink link, JObject body)
		{
			if (link.Authenticated || link.Closing)
			{
				this.SendHostReject(link, MultiplayerRejectCodes.BadRequest, "重复握手", true);
				return;
			}
			string protocol = MultiplayerJson.GetString(body, "protocol", string.Empty);
			string modeId = MultiplayerJson.GetString(body, "modeId", string.Empty);
			string modeVersion = MultiplayerJson.GetString(body, "modeVersion", string.Empty);
			string name = SanitizeName(MultiplayerJson.GetString(body, "name", null), "Player");
			string preferredSlot = MultiplayerJson.GetString(body, "preferredSlot", string.Empty) ?? string.Empty;
			string reconnectToken = MultiplayerJson.GetString(body, "reconnectToken", string.Empty) ?? string.Empty;
			MultiplayerContentStamp remoteStamp = MultiplayerContentStamp.FromJObject(MultiplayerJson.GetObject(body, "stamp"));

			if (!string.Equals(protocol, MultiplayerProtocol.ProtocolId, StringComparison.Ordinal))
			{
				this.SendHostReject(link, MultiplayerRejectCodes.ProtocolMismatch, "协议不一致 host=" + MultiplayerProtocol.ProtocolId + " client=" + protocol, true);
				return;
			}
			if (!string.Equals(modeId, this.mMode.Id, StringComparison.Ordinal))
			{
				this.SendHostReject(link, MultiplayerRejectCodes.ModeNotFound, "模式不存在: " + modeId, true);
				return;
			}
			if (!string.Equals(modeVersion, this.mMode.Version, StringComparison.Ordinal))
			{
				this.SendHostReject(link, MultiplayerRejectCodes.ModeVersionMismatch, "模式版本不一致 host=" + this.mMode.Version + " client=" + modeVersion, true);
				return;
			}
			string stampDetail;
			if (!MultiplayerContentStamp.Compare(this.mLocalStamp, remoteStamp, out stampDetail))
			{
				this.SendHostReject(link, MultiplayerRejectCodes.ContentMismatch, stampDetail, true);
				return;
			}

			bool resumed = false;
			MultiplayerParticipant participant = null;

			if (!string.IsNullOrEmpty(reconnectToken))
			{
				for (int i = 0; i < this.mParticipants.Count; i++)
				{
					MultiplayerParticipant cand = this.mParticipants[i];
					if (cand == null || cand.IsHost || string.IsNullOrEmpty(cand.ReconnectToken)) continue;
					if (string.Equals(cand.ReconnectToken, reconnectToken, StringComparison.Ordinal)) { participant = cand; break; }
				}
				if (participant == null || !participant.Active || this.mState == MultiplayerSessionState.Ended)
				{
					this.SendHostReject(link, MultiplayerRejectCodes.InvalidReconnect, "重连令牌无效或宽限已过期", true);
					return;
				}
				resumed = true;
			}

			if (resumed)
			{
				if (this.mState == MultiplayerSessionState.Loading)
				{
					this.SendHostReject(link, MultiplayerRejectCodes.AlreadyStarted, "对局正在加载中", true);
					return;
				}
			}
			else
			{
				bool midJoinAllowed = this.mConfig.AllowMidGameJoin
					&& (this.mState == MultiplayerSessionState.Running || this.mState == MultiplayerSessionState.Paused || this.mState == MultiplayerSessionState.Frozen);
				if (this.mState != MultiplayerSessionState.Lobby && !midJoinAllowed)
				{
					this.SendHostReject(link, MultiplayerRejectCodes.AlreadyStarted, "对局已开始，无法加入", true);
					return;
				}
				if (this.mState == MultiplayerSessionState.Lobby || midJoinAllowed)
				{
					MultiplayerSlotDefinition slot = this.AllocateSlotForPlayer(preferredSlot);
					if (slot == null)
					{
						this.SendHostReject(link, MultiplayerRejectCodes.RoomFull, "房间已满", true);
						return;
					}
					if (midJoinAllowed && IsSpectatorSlot(slot))
					{
						this.SendHostReject(link, MultiplayerRejectCodes.RoomFull, "房间已满（对局中只能以玩家槽位中途加入）", true);
						return;
					}
					participant = new MultiplayerParticipant();
					participant.PlayerId = "p" + (this.mNextPlayerNumber++);
					participant.DisplayName = this.UniqueDisplayName(name);
					participant.IsHost = false;
					participant.Connected = true;
					participant.Ready = midJoinAllowed;
					participant.Active = true;
					participant.JoinedOrder = this.mNextJoinOrder++;
					participant.ReconnectToken = this.NewToken();
					ApplySlotToParticipant(participant, slot);
					this.mParticipants.Add(participant);
					if (midJoinAllowed) this.Log("中途加入: " + participant.DisplayName + " -> " + participant.PlayerId + " slot=" + participant.SlotId);
				}
			}
			if (participant == null)
			{
				this.SendHostReject(link, MultiplayerRejectCodes.BadRequest, "无法创建参与者", true);
				return;
			}

			// 同一参与者的旧连接（重连替换）
			for (int i = 0; i < this.mHostLinks.Count; i++)
			{
				HostLink old = this.mHostLinks[i];
				if (old == null || ReferenceEquals(old, link)) continue;
				if (!old.Authenticated || old.ParticipantId != participant.PlayerId) continue;
				old.Closing = true;
				old.CloseAtMs = this.NowMs() + 50;
				if (old.Conn != null && old.Conn.IsOpen)
				{
					try { old.Conn.Close(MultiplayerDisconnectReason.Replaced, "replaced_by_reconnect"); } catch { }
				}
			}

			link.Authenticated = true;
			link.ParticipantId = participant.PlayerId;
			participant.Connected = true;
			participant.IsLocal = false;
			this.mDisconnectedAtMs.Remove(participant.PlayerId);
			this.Log((resumed ? "玩家重连: " : "玩家加入: ") + participant.DisplayName + " -> " + participant.PlayerId + " slot=" + participant.SlotId);

			JObject ack = new JObject();
			ack["playerId"] = participant.PlayerId;
			ack["reconnectToken"] = participant.ReconnectToken ?? string.Empty;
			ack["sessionId"] = this.mSessionId;
			ack["resumed"] = resumed;
			ack["state"] = MultiplayerStateWire.ToWire(this.mState);
			ack["modeId"] = this.mMode.Id;
			ack["modeVersion"] = this.mMode.Version;
			this.SendToLink(link, MultiplayerMessageTypes.HelloAck, ack);

			if (resumed)
			{
				if (this.mState == MultiplayerSessionState.Running || this.mState == MultiplayerSessionState.Paused || this.mState == MultiplayerSessionState.Frozen)
				{
					this.HostSendResync(link);
				}
				else if (this.mState == MultiplayerSessionState.Ended)
				{
					this.HostSendMatchEndedTo(link);
				}
				else
				{
					this.SendLobbyStateTo(link);
				}
				this.RaiseParticipantChanged(participant.Clone(false));
			}
			else if (this.mState == MultiplayerSessionState.Running || this.mState == MultiplayerSessionState.Paused || this.mState == MultiplayerSessionState.Frozen)
			{
				// 中途加入：对局进行中无 lobby/加载流程，直接把当前权威快照作为初始状态发给新玩家（客户端按 Resync 应用）。
				this.HostSendResync(link);
				this.RaiseParticipantChanged(participant.Clone(false));
			}
			this.HostBroadcastLobbyState();
			this.RaiseLobbyChanged();
		}

		private string UniqueDisplayName(string theName)
		{
			string name = theName ?? "Player";
			bool clash = false;
			for (int i = 0; i < this.mParticipants.Count; i++)
			{
				MultiplayerParticipant p = this.mParticipants[i];
				if (p != null && p.Active && string.Equals(p.DisplayName, name, StringComparison.Ordinal)) { clash = true; break; }
			}
			if (!clash) return name;
			for (int n = 2; n < 100; n++)
			{
				string candidate = name + "(" + n + ")";
				bool used = false;
				for (int i = 0; i < this.mParticipants.Count; i++)
				{
					MultiplayerParticipant p = this.mParticipants[i];
					if (p != null && p.Active && string.Equals(p.DisplayName, candidate, StringComparison.Ordinal)) { used = true; break; }
				}
				if (!used) return candidate;
			}
			return name;
		}

		private static bool IsSpectatorSlot(MultiplayerSlotDefinition theSlot)
		{
			return theSlot != null && (theSlot.IsSpectator || theSlot.Controller == MultiplayerControllerKind.Spectator);
		}

		private static bool IsSlotAssignableToPlayer(MultiplayerSlotDefinition theSlot)
		{
			if (theSlot == null) return false;
			return theSlot.IsSpectator || theSlot.Controller == MultiplayerControllerKind.Human || theSlot.Controller == MultiplayerControllerKind.Spectator;
		}

		private static void ApplySlotToParticipant(MultiplayerParticipant theParticipant, MultiplayerSlotDefinition theSlot)
		{
			theParticipant.SlotId = theSlot.Id;
			theParticipant.TeamId = theSlot.TeamId ?? string.Empty;
			theParticipant.FactionId = theSlot.FactionId ?? string.Empty;
			theParticipant.Controller = IsSpectatorSlot(theSlot) ? MultiplayerControllerKind.Spectator : MultiplayerControllerKind.Human;
		}

		private bool IsSlotFree(string theSlotId)
		{
			if (string.IsNullOrEmpty(theSlotId)) return true;
			for (int i = 0; i < this.mParticipants.Count; i++)
			{
				MultiplayerParticipant p = this.mParticipants[i];
				if (p == null || !p.Active) continue;
				if (string.Equals(p.SlotId, theSlotId, StringComparison.Ordinal)) return false;
			}
			return true;
		}

		private MultiplayerSlotDefinition AllocateSlotForPlayer(string thePreferred)
		{
			if (!string.IsNullOrEmpty(thePreferred))
			{
				MultiplayerSlotDefinition pref = this.mMode.FindSlot(thePreferred);
				if (IsSlotAssignableToPlayer(pref) && this.IsSlotFree(pref.Id)) return pref;
			}
			for (int i = 0; i < this.mMode.Slots.Length; i++)
			{
				MultiplayerSlotDefinition s = this.mMode.Slots[i];
				if (!IsSlotAssignableToPlayer(s) || IsSpectatorSlot(s)) continue;
				if (this.IsSlotFree(s.Id)) return s;
			}
			for (int i = 0; i < this.mMode.Slots.Length; i++)
			{
				MultiplayerSlotDefinition s = this.mMode.Slots[i];
				if (!IsSlotAssignableToPlayer(s) || !IsSpectatorSlot(s)) continue;
				if (this.IsSlotFree(s.Id)) return s;
			}
			return null;
		}

		private bool HostApplySlotChange(string theParticipantId, string theSlotId)
		{
			string reason;
			return this.HostApplySlotChange(theParticipantId, theSlotId, out reason);
		}

		private bool HostApplySlotChange(string theParticipantId, string theSlotId, out string theReason)
		{
			theReason = null;
			MultiplayerParticipant p = this.FindParticipantInternal(theParticipantId);
			if (p == null || !p.Active) { theReason = "参与者不存在"; return false; }
			MultiplayerSlotDefinition slot = this.mMode.FindSlot(theSlotId);
			if (slot == null) { theReason = "槽位不存在: " + theSlotId; return false; }
			if (!IsSlotAssignableToPlayer(slot)) { theReason = "槽位不可由玩家占用: " + theSlotId; return false; }
			for (int i = 0; i < this.mParticipants.Count; i++)
			{
				MultiplayerParticipant other = this.mParticipants[i];
				if (other == null || other == p || !other.Active) continue;
				if (string.Equals(other.SlotId, slot.Id, StringComparison.Ordinal)) { theReason = "槽位已被占用: " + slot.Id; return false; }
			}
			if (string.Equals(p.SlotId, slot.Id, StringComparison.Ordinal))
			{
				if (!p.IsHost) p.Ready = false;
				this.HostBroadcastLobbyState();
				this.RaiseParticipantChanged(p.Clone(false));
				return true;
			}
			ApplySlotToParticipant(p, slot);
			if (!p.IsHost) p.Ready = false;
			if (this.mState == MultiplayerSessionState.Lobby)
			{
				this.HostBroadcastLobbyState();
				this.RaiseLobbyChanged();
			}
			this.RaiseParticipantChanged(p.Clone(false));
			return true;
		}

		// ================= 房主：大厅/开局/暂停/结束 =================
		private JObject BuildLobbyStateBody()
		{
			JObject body = new JObject();
			body["sessionId"] = this.mSessionId;
			body["state"] = MultiplayerStateWire.ToWire(this.mState);
			body["modeId"] = this.mMode.Id;
			body["modeVersion"] = this.mMode.Version;
			body["minPlayers"] = this.mMode.MinPlayers;
			body["maxPlayers"] = this.mMode.MaxPlayers;
			body["tickRate"] = this.mTickRate;
			body["inputDelay"] = this.mInputDelayTicks;
			body["hashInterval"] = this.mHashIntervalTicks;
			body["reconnectGraceMs"] = this.mReconnectGraceMs;
			body["peerTimeoutMs"] = this.mPeerTimeoutMs;
			body["heartbeatIntervalMs"] = this.mHeartbeatIntervalMs;
			body["maxCommandPayloadBytes"] = this.mMaxCommandPayloadBytes;
			body["commandsPerSecond"] = this.mCommandsPerSecond;
			body["maxCommandsPerBatch"] = this.mMaxCommandsPerBatch;
			JArray arr = new JArray();
			for (int i = 0; i < this.mParticipants.Count; i++)
			{
				MultiplayerParticipant p = this.mParticipants[i];
				if (p != null) arr.Add(p.ToLobbyJObject());
			}
			body["participants"] = arr;
			return body;
		}

		private void HostBroadcastLobbyState()
		{
			if (this.mState == MultiplayerSessionState.Closed) return;
			this.HostBroadcast(MultiplayerMessageTypes.LobbyState, this.BuildLobbyStateBody());
		}

		private void SendLobbyStateTo(HostLink theLink)
		{
			if (theLink == null || !theLink.Authenticated) return;
			this.SendToLink(theLink, MultiplayerMessageTypes.LobbyState, this.BuildLobbyStateBody());
		}

		private JObject BuildStartMatchBody()
		{
			JObject body = new JObject();
			body["sessionId"] = this.mSessionId;
			body["modeId"] = this.mMode.Id;
			body["modeVersion"] = this.mMode.Version;
			body["syncModel"] = this.mSyncModel != null ? this.mSyncModel.Id : MultiplayerSyncModels.HostOrderedReplicated;
			body["seed"] = this.mSeed;
			body["tickRate"] = this.mTickRate;
			body["inputDelay"] = this.mInputDelayTicks;
			body["hashInterval"] = this.mHashIntervalTicks;
			body["reconnectGraceMs"] = this.mReconnectGraceMs;
			body["peerTimeoutMs"] = this.mPeerTimeoutMs;
			body["heartbeatIntervalMs"] = this.mHeartbeatIntervalMs;
			body["maxCommandPayloadBytes"] = this.mMaxCommandPayloadBytes;
			body["commandsPerSecond"] = this.mCommandsPerSecond;
			body["maxCommandsPerBatch"] = this.mMaxCommandsPerBatch;
			JArray arr = new JArray();
			for (int i = 0; i < this.mParticipants.Count; i++)
			{
				MultiplayerParticipant p = this.mParticipants[i];
				if (p != null) arr.Add(p.ToLobbyJObject());
			}
			body["participants"] = arr;
			return body;
		}

		private void BuildHostRecord()
		{
			MultiplayerMatchRecord r = new MultiplayerMatchRecord();
			r.ModeId = this.mMode.Id;
			r.ModeVersion = this.mMode.Version;
			r.ContentDigest = this.mLocalStamp.ComputeDigest();
			r.SyncModel = this.mSyncModel != null ? this.mSyncModel.Id : MultiplayerSyncModels.HostOrderedReplicated;
			r.Seed = this.mSeed;
			r.TickRate = this.mTickRate;
			r.InputDelayTicks = this.mInputDelayTicks;
			r.HashIntervalTicks = this.mHashIntervalTicks;
			r.CreatedUtc = DateTime.UtcNow.ToString("o", CultureInfo.InvariantCulture);
			for (int i = 0; i < this.mParticipants.Count; i++)
			{
				MultiplayerParticipant p = this.mParticipants[i];
				if (p != null) r.Participants.Add(p.Clone(false));
			}
			this.mRecord = r;
		}

		private void BuildClientRecord()
		{
			MultiplayerMatchRecord r = new MultiplayerMatchRecord();
			r.ModeId = this.mMode.Id;
			r.ModeVersion = this.mMode.Version;
			r.ContentDigest = this.mLocalStamp.ComputeDigest();
			r.SyncModel = this.mSyncModel != null ? this.mSyncModel.Id : MultiplayerSyncModels.HostOrderedReplicated;
			r.Seed = this.mSeed;
			r.TickRate = this.mTickRate;
			r.InputDelayTicks = this.mInputDelayTicks;
			r.HashIntervalTicks = this.mHashIntervalTicks;
			r.CreatedUtc = DateTime.UtcNow.ToString("o", CultureInfo.InvariantCulture);
			for (int i = 0; i < this.mParticipants.Count; i++)
			{
				MultiplayerParticipant p = this.mParticipants[i];
				if (p != null) r.Participants.Add(p.Clone(false));
			}
			this.mRecord = r;
		}

		private bool HostStartMatch(out string theError)
		{
			theError = null;
			if (this.mState != MultiplayerSessionState.Lobby) { theError = "当前状态不能开始对局"; return false; }
			if (!this.CanStartMatch(out theError)) { this.SetError(theError); return false; }
			this.mCurrentTick = 0;
			this.mTickAccumulator = 0;
			this.mContext.Tick = 0;
			this.mMatchState.Reset(this.mSeed);
			this.mScheduled.Clear();
			this.mPendingEvents.Clear();
			this.mPendingEndResult = null;
			this.mResult = null;
			this.mParticipantStates.Clear();
			this.mHostLocalSeq = 0;
			this.mNextGlobalSeq = 0;
			this.mLoadedPlayers.Clear();
			this.mDisconnectedAtMs.Clear();
			this.mPendingResync.Clear();
			this.BuildHostRecord();
			this.mState = MultiplayerSessionState.Loading;
			this.mLoadingStartedMs = this.NowMs();
			if (!this.InvokeSessionStart())
			{
				theError = string.IsNullOrEmpty(this.LastError) ? "模式 OnSessionStart 失败" : this.LastError;
				this.mState = MultiplayerSessionState.Lobby;
				this.HostBroadcastLobbyState();
				this.RaiseStateChanged();
				return false;
			}
			this.mLoadedPlayers.Add(this.mLocalPlayerId);
			this.HostBroadcast(MultiplayerMessageTypes.StartMatch, this.BuildStartMatchBody());
			this.RaiseStateChanged();
			this.RaiseLobbyChanged();
			this.HostCheckLoadingComplete();
			return true;
		}

		private void HostHandleClientLoaded(HostLink theLink)
		{
			if (theLink == null || !theLink.Authenticated) return;
			if (this.mState != MultiplayerSessionState.Loading) return;
			this.mLoadedPlayers.Add(theLink.ParticipantId);
			this.HostCheckLoadingComplete();
		}

		private void HostCheckLoadingComplete()
		{
			if (this.mState != MultiplayerSessionState.Loading) return;
			int humans = 0;
			for (int i = 0; i < this.mParticipants.Count; i++)
			{
				MultiplayerParticipant p = this.mParticipants[i];
				if (p == null || !p.Active || p.IsSpectator) continue;
				humans++;
				if (p.IsHost) continue;
				if (!p.Connected) { this.HostAbortLoading("玩家连接已断开: " + p.DisplayName); return; }
				if (!this.mLoadedPlayers.Contains(p.PlayerId)) return;
			}
			if (humans < this.mMode.MinPlayers) { this.HostAbortLoading("人数不足"); return; }
			this.HostBeginRunning();
		}

		private void HostBeginRunning()
		{
			if (this.mState != MultiplayerSessionState.Loading) return;
			this.mState = MultiplayerSessionState.Running;
			this.mCurrentTick = 0;
			this.mContext.Tick = 0;
			this.mTickAccumulator = 0;
			JObject body = new JObject();
			body["tick"] = 0;
			body["state"] = "running";
			this.HostBroadcast(MultiplayerMessageTypes.StartRunning, body);
			IMultiplayerStartSnapshotModel startSnapshot = this.mSyncModel as IMultiplayerStartSnapshotModel;
			if (startSnapshot != null && startSnapshot.RequiresStartSnapshot)
			{
				// 锁步类同步模型：开局把房主初始状态（tick 0）作为重同步快照推给所有已认证客户端；
				// 之后各端只按 tick 执行相同命令序列，不再逐 tick 下发快照。
				HostLink[] links = this.mHostLinks.ToArray();
				for (int i = 0; i < links.Length; i++)
				{
					HostLink link = links[i];
					if (link == null || !link.Authenticated || link.Closing || link.ParticipantId == this.mLocalPlayerId) continue;
					this.HostSendResync(link);
				}
			}
			this.Log("对局开始: session=" + this.mSessionId + " tickRate=" + this.mTickRate + " sync=" + (this.mSyncModel != null ? this.mSyncModel.Id : "?"));
			this.RaiseStateChanged();
		}

		private void HostAbortLoading(string theReason)
		{
			if (this.mState != MultiplayerSessionState.Loading) return;
			this.mState = MultiplayerSessionState.Lobby;
			this.mCurrentTick = 0;
			this.mContext.Tick = 0;
			this.mTickAccumulator = 0;
			this.mScheduled.Clear();
			this.mLoadedPlayers.Clear();
			this.mPendingEvents.Clear();
			this.mPendingEndResult = null;
			this.SetError(theReason);
			this.HostBroadcastLobbyState();
			this.RaiseStateChanged();
			this.RaiseLobbyChanged();
		}

		private bool HostPause()
		{
			if (this.mState != MultiplayerSessionState.Running) return false;
			this.mState = MultiplayerSessionState.Paused;
			this.mTickAccumulator = 0;
			JObject body = new JObject();
			body["tick"] = this.mCurrentTick;
			this.HostBroadcast(MultiplayerMessageTypes.Pause, body);
			this.RaiseStateChanged();
			return true;
		}

		private bool HostResume()
		{
			if (this.mState != MultiplayerSessionState.Paused) return false;
			this.mState = MultiplayerSessionState.Running;
			this.mTickAccumulator = 0;
			JObject body = new JObject();
			body["tick"] = this.mCurrentTick;
			this.HostBroadcast(MultiplayerMessageTypes.Resume, body);
			this.RaiseStateChanged();
			return true;
		}

		private void HostFinalizeMatch(string theResultJson, string theReason, bool theBroadcast)
		{
			if (this.mState == MultiplayerSessionState.Ended || this.mState == MultiplayerSessionState.Closed) return;
			this.FlushHostEvents();
			long finalTick = this.mCurrentTick;
			string finalHash = this.ComputeStateHashInternal();
			MultiplayerMatchResult result = new MultiplayerMatchResult();
			result.ResultJson = string.IsNullOrEmpty(theResultJson) ? "{}" : theResultJson;
			result.FinalTick = finalTick;
			result.FinalHash = finalHash;
			result.Reason = theReason ?? string.Empty;
			this.mResult = result;
			if (this.mRecord != null) this.mRecord.Result = result.Clone();
			this.mState = MultiplayerSessionState.Ended;
			this.mTickAccumulator = 0;
			if (theBroadcast)
			{
				JObject body = new JObject();
				body["result"] = result.ToJObject();
				body["tick"] = finalTick;
				this.HostBroadcast(MultiplayerMessageTypes.MatchEnded, body);
			}
			this.Log("对局结束: reason=" + result.Reason + " tick=" + finalTick + " hash=" + (finalHash.Length > 12 ? finalHash.Substring(0, 12) : finalHash));
			this.RaiseStateChanged();
			this.RaiseEnded(result);
			this.InvokeMatchEndedCallbacks();
		}

		private void HostSendMatchEndedTo(HostLink theLink)
		{
			if (theLink == null || this.mResult == null) return;
			JObject body = new JObject();
			body["result"] = this.mResult.ToJObject();
			body["tick"] = this.mResult.FinalTick;
			this.SendToLink(theLink, MultiplayerMessageTypes.MatchEnded, body);
		}

		// ================= 房主：固定 tick 推进 =================
		private void HostStepTick()
		{
			if (this.mState != MultiplayerSessionState.Running) return;
			long tick = this.mCurrentTick + 1;
			ScheduledBatch batch = null;
			if (this.mScheduled.TryGetValue(tick, out batch)) this.mScheduled.Remove(tick);
			this.mCurrentTick = tick;
			this.mContext.Tick = tick;

			JArray applied = null;
			if (batch != null && batch.Entries.Count > 0)
			{
				applied = new JArray();
				for (int i = 0; i < batch.Entries.Count; i++)
				{
					MultiplayerCommand cmd = batch.Entries[i];
					if (cmd == null) continue;
					MultiplayerParticipant p = this.FindParticipantInternal(cmd.ParticipantId);
					if (p == null)
					{
						p = new MultiplayerParticipant();
						p.PlayerId = cmd.ParticipantId;
						p.DisplayName = cmd.ParticipantId;
						p.Connected = false;
						p.Active = false;
					}
					this.InvokeOnCommandCore(p, cmd.TypeId, cmd.PayloadJson, tick, cmd.GlobalSeq);
					if (this.mRecord != null)
					{
						MultiplayerRecordedCommand rc = new MultiplayerRecordedCommand();
						rc.Tick = tick;
						rc.GlobalSeq = cmd.GlobalSeq;
						rc.ParticipantId = cmd.ParticipantId;
						rc.TypeId = cmd.TypeId;
						rc.PayloadJson = cmd.PayloadJson;
						this.mRecord.Commands.Add(rc);
					}
					JObject cj = new JObject();
					cj["g"] = cmd.GlobalSeq;
					cj["p"] = cmd.ParticipantId;
					cj["type"] = cmd.TypeId;
					cj["payload"] = cmd.PayloadJson;
					applied.Add(cj);
				}
			}

			this.InvokeOnTick(tick);

			string hash = null;
			if (this.mSyncModel != null && this.mSyncModel.ShouldHashTick(tick, this.mHashIntervalTicks))
			{
				hash = this.ComputeStateHashInternal();
				if (this.mRecord != null)
				{
					MultiplayerRecordedHash rh = new MultiplayerRecordedHash();
					rh.Tick = tick;
					rh.Hash = hash;
					this.mRecord.Hashes.Add(rh);
				}
			}

			this.FlushHostEvents();

			JObject body = new JObject();
			body["tick"] = tick;
			body["cmds"] = applied != null ? (JArray)applied : new JArray();
			if (!string.IsNullOrEmpty(hash)) body["hash"] = hash;
			if (this.mSyncModel != null && !this.mSyncModel.RequiresDeterministicSimulation)
			{
				// HostAuthoritative：房主独占模拟，随每个 tick 附带完整权威快照；客户端只应用快照呈现/接收反馈。
				string snapshotHash;
				string snapshotJson = this.HostBuildSnapshot(out snapshotHash);
				if (!string.IsNullOrEmpty(snapshotJson))
				{
					try { body["snapshot"] = JObject.Parse(snapshotJson); } catch { }
				}
			}
			this.HostBroadcast(MultiplayerMessageTypes.TickBatch, body);
			this.RaiseTickAdvanced(tick);

			if (this.mPendingEndResult != null && (this.mState == MultiplayerSessionState.Running || this.mState == MultiplayerSessionState.Paused))
			{
				string endResult = this.mPendingEndResult;
				this.mPendingEndResult = null;
				this.HostFinalizeMatch(endResult, "mode_end", true);
			}
		}

		// ================= 房主：命令处理 =================
		private ParticipantCommandState GetCommandState(string theParticipantId)
		{
			ParticipantCommandState st;
			if (!this.mParticipantStates.TryGetValue(theParticipantId, out st) || st == null)
			{
				st = new ParticipantCommandState();
				st.Tokens = this.mCommandsPerSecond;
				st.BucketLastMs = this.NowMs();
				this.mParticipantStates[theParticipantId] = st;
			}
			return st;
		}

		private bool TryTakeCommandToken(ParticipantCommandState theState)
		{
			long now = this.NowMs();
			long elapsed = now - theState.BucketLastMs;
			if (elapsed > 0)
			{
				double add = elapsed * (double)this.mCommandsPerSecond / 1000.0;
				theState.Tokens = Math.Min(this.mCommandsPerSecond, theState.Tokens + add);
				theState.BucketLastMs = now;
			}
			if (theState.Tokens < 1.0) return false;
			theState.Tokens -= 1.0;
			return true;
		}

		private ScheduledBatch GetOrCreateBatch(long theTick)
		{
			ScheduledBatch batch;
			if (!this.mScheduled.TryGetValue(theTick, out batch) || batch == null)
			{
				batch = new ScheduledBatch();
				this.mScheduled[theTick] = batch;
			}
			return batch;
		}

		private MultiplayerCommandFeedback HostMakeReject(MultiplayerParticipant p, long clientSeq, string type, MultiplayerCommandRejectCode code, string reason)
		{
			MultiplayerCommandFeedback fb = new MultiplayerCommandFeedback();
			fb.ParticipantId = p != null ? p.PlayerId : string.Empty;
			fb.ClientSeq = clientSeq;
			fb.Accepted = false;
			fb.Code = code;
			fb.Reason = reason ?? code.ToWire();
			fb.TypeId = type ?? string.Empty;
			return fb;
		}

		internal MultiplayerCommandFeedback HostProcessCommand(MultiplayerParticipant theParticipant, HostLink theLink, long theClientSeq, string theTypeId, string thePayloadJson)
		{
			string type = theTypeId ?? string.Empty;
			string payload = string.IsNullOrEmpty(thePayloadJson) ? "{}" : thePayloadJson;
			MultiplayerCommandFeedback fb;
			ParticipantCommandState st = null;

			if (theParticipant == null)
			{
				fb = this.HostMakeReject(theParticipant, theClientSeq, type, MultiplayerCommandRejectCode.UnknownParticipant, "参与者不存在");
				this.DeliverCommandFeedback(theParticipant, theLink, fb);
				return fb;
			}
			st = this.GetCommandState(theParticipant.PlayerId);

			if (this.mState == MultiplayerSessionState.Paused)
			{
				fb = this.HostMakeReject(theParticipant, theClientSeq, type, MultiplayerCommandRejectCode.Paused, "会话已暂停");
			}
			else if (this.mState != MultiplayerSessionState.Running)
			{
				fb = this.HostMakeReject(theParticipant, theClientSeq, type, MultiplayerCommandRejectCode.SessionNotRunning, "会话未处于运行状态");
			}
			else if (!theParticipant.Active)
			{
				fb = this.HostMakeReject(theParticipant, theClientSeq, type, MultiplayerCommandRejectCode.Unauthorized, "参与者已失效");
			}
			else if (theParticipant.IsSpectator)
			{
				fb = this.HostMakeReject(theParticipant, theClientSeq, type, MultiplayerCommandRejectCode.Spectator, "观战者不能提交命令");
			}
			else if (!this.mMode.DeclaresCommand(type))
			{
				fb = this.HostMakeReject(theParticipant, theClientSeq, type, MultiplayerCommandRejectCode.UnknownCommand, "未知命令类型: " + type);
			}
			else
			{
				int payloadBytes = 0;
				try { payloadBytes = MultiplayerProtocol.StrictUtf8.GetByteCount(payload); } catch { payloadBytes = int.MaxValue; }
				if (payloadBytes > this.mMaxCommandPayloadBytes)
				{
					fb = this.HostMakeReject(theParticipant, theClientSeq, type, MultiplayerCommandRejectCode.PayloadTooLarge, "载荷超限: " + payloadBytes + ">" + this.mMaxCommandPayloadBytes);
				}
				else
				{
					JToken token;
					string perr;
					if (!MultiplayerJson.TryParse(payload, this.mMaxCommandPayloadBytes, 8, out token, out perr))
					{
						fb = this.HostMakeReject(theParticipant, theClientSeq, type, MultiplayerCommandRejectCode.InvalidPayload, "载荷不是合法 JSON: " + perr);
					}
					else if (theClientSeq <= st.LastSeq)
					{
						fb = this.HostMakeReject(theParticipant, theClientSeq, type, MultiplayerCommandRejectCode.StaleSequence, "过期或重复的命令序号: " + theClientSeq + " <= " + st.LastSeq);
					}
					else
					{
						st.LastSeq = theClientSeq;
						if (!this.TryTakeCommandToken(st))
						{
							fb = this.HostMakeReject(theParticipant, theClientSeq, type, MultiplayerCommandRejectCode.RateLimited, "命令频率超限");
						}
						else
						{
							string validatorReason = null;
							bool validatorOk = true;
							if (this.mCallbacks != null && this.mCallbacks.ValidateCommand != null)
							{
								try
								{
									validatorOk = this.mCallbacks.ValidateCommand(this.mContext, theParticipant, type, payload, out validatorReason);
								}
								catch (Exception ex)
								{
									validatorOk = false;
									validatorReason = "validator_exception: " + ex.Message;
									ModMultiplayer.NoteIsolatedException();
								}
							}
							if (!validatorOk)
							{
								fb = this.HostMakeReject(theParticipant, theClientSeq, type, MultiplayerCommandRejectCode.NotAllowed, string.IsNullOrEmpty(validatorReason) ? "命令被模式校验拒绝" : validatorReason);
							}
							else
							{
								long tick = this.mSyncModel != null ? this.mSyncModel.ScheduleTick(this.mCurrentTick, this.mInputDelayTicks) : this.mCurrentTick + Math.Max(1, this.mInputDelayTicks);
								if (tick <= this.mCurrentTick) tick = this.mCurrentTick + 1;
								ScheduledBatch batch = this.GetOrCreateBatch(tick);
								if (batch.Entries.Count >= this.mMaxCommandsPerBatch || batch.PayloadBytes + payloadBytes > MultiplayerProtocol.MaxBatchPayloadBytes)
								{
									fb = this.HostMakeReject(theParticipant, theClientSeq, type, MultiplayerCommandRejectCode.QueueFull, "该 tick 的命令队列已满");
								}
								else
								{
									long globalSeq = ++this.mNextGlobalSeq;
									MultiplayerCommand cmd = new MultiplayerCommand();
									cmd.ParticipantId = theParticipant.PlayerId;
									cmd.ClientSeq = theClientSeq;
									cmd.GlobalSeq = globalSeq;
									cmd.Tick = tick;
									cmd.TypeId = type;
									cmd.PayloadJson = payload;
									batch.Entries.Add(cmd);
									batch.PayloadBytes += payloadBytes;
									this.TrackSentCommand(globalSeq, theParticipant.PlayerId, type, tick);
									fb = new MultiplayerCommandFeedback();
									fb.ParticipantId = theParticipant.PlayerId;
									fb.ClientSeq = theClientSeq;
									fb.Accepted = true;
									fb.GlobalSeq = globalSeq;
									fb.ScheduledTick = tick;
									fb.Code = MultiplayerCommandRejectCode.None;
									fb.TypeId = type;
								}
							}
						}
					}
				}
			}

			st.History[theClientSeq] = fb;
			while (st.History.Count > MaxHistoryPerParticipant)
			{
				long firstKey = 0;
				bool found = false;
				foreach (long k in st.History.Keys) { firstKey = k; found = true; break; }
				if (!found) break;
				st.History.Remove(firstKey);
			}
			this.DeliverCommandFeedback(theParticipant, theLink, fb);
			return fb;
		}

		private void DeliverCommandFeedback(MultiplayerParticipant theParticipant, HostLink theLink, MultiplayerCommandFeedback theFeedback)
		{
			if (theFeedback == null) return;
			if (theLink != null)
			{
				if (theLink.Conn == null || !theLink.Conn.IsOpen) return;
				JObject body = new JObject();
				body["seq"] = theFeedback.ClientSeq;
				body["type"] = theFeedback.TypeId ?? string.Empty;
				body["accepted"] = theFeedback.Accepted;
				if (theFeedback.Accepted)
				{
					body["g"] = theFeedback.GlobalSeq;
					body["tick"] = theFeedback.ScheduledTick;
					this.SendToLink(theLink, MultiplayerMessageTypes.CommandAccepted, body);
				}
				else
				{
					body["code"] = theFeedback.Code.ToWire();
					body["reason"] = theFeedback.Reason ?? string.Empty;
					this.SendToLink(theLink, MultiplayerMessageTypes.CommandRejected, body);
				}
				return;
			}
			if (theFeedback.Accepted) this.RaiseCommandAccepted(theFeedback);
			else this.RaiseCommandRejected(theFeedback);
		}

		private void HostHandleClientCommand(HostLink theLink, JObject theBody)
		{
			MultiplayerParticipant p = this.FindParticipantInternal(theLink.ParticipantId);
			long seq = MultiplayerJson.GetLong(theBody, "seq", 0);
			string type = MultiplayerJson.GetString(theBody, "type", string.Empty);
			string payload = MultiplayerJson.GetString(theBody, "payload", "{}");
			if (string.IsNullOrEmpty(payload)) payload = "{}";
			if (seq <= 0)
			{
				MultiplayerCommandFeedback bad = this.HostMakeReject(p, seq, type, MultiplayerCommandRejectCode.InvalidPayload, "命令序号非法");
				this.DeliverCommandFeedback(p, theLink, bad);
				return;
			}
			this.HostProcessCommand(p, theLink, seq, type, payload);
		}

		// ================= 房主：命令结果回执 / 存在感中继 =================
		private void TrackSentCommand(long theGlobalSeq, string theParticipantId, string theTypeId, long theTick)
		{
			SentCommandInfo info = new SentCommandInfo();
			info.ParticipantId = theParticipantId ?? string.Empty;
			info.TypeId = theTypeId ?? string.Empty;
			info.ScheduledTick = theTick;
			this.mSentCommands[theGlobalSeq] = info;
			while (this.mSentCommands.Count > MaxTrackedSentCommands)
			{
				long oldest = 0;
				bool found = false;
				foreach (long k in this.mSentCommands.Keys) { oldest = k; found = true; break; }
				if (!found) break;
				this.mSentCommands.Remove(oldest);
			}
		}

		/// <summary>
		/// 房主：回报一条已接受命令在模式/棋盘层的执行结果（如应用失败）。广播 command_result 并触发本地 CommandResult 事件；
		/// 未知全局序号或非房主返回 false。接受类回执（theAccepted=true）可用于清除客户端的“待生效”提示。
		/// </summary>
		public bool ReportCommandResult(long theGlobalSeq, bool theAccepted, string theReason = null)
		{
			if (this.mRole != MultiplayerSessionRole.Host) return false;
			if (this.mState == MultiplayerSessionState.Closed || this.mState == MultiplayerSessionState.Created) return false;
			SentCommandInfo info;
			if (!this.mSentCommands.TryGetValue(theGlobalSeq, out info) || info == null) return false;
			MultiplayerCommandFeedback fb = new MultiplayerCommandFeedback();
			fb.ParticipantId = info.ParticipantId;
			fb.GlobalSeq = theGlobalSeq;
			fb.ScheduledTick = info.ScheduledTick;
			fb.TypeId = info.TypeId;
			fb.Accepted = theAccepted;
			fb.Code = theAccepted ? MultiplayerCommandRejectCode.None : MultiplayerCommandRejectCode.ModeRejected;
			fb.Reason = theReason ?? string.Empty;
			JObject body = new JObject();
			body["g"] = theGlobalSeq;
			body["p"] = info.ParticipantId;
			body["type"] = info.TypeId;
			body["tick"] = info.ScheduledTick;
			body["accepted"] = theAccepted;
			if (!theAccepted)
			{
				body["code"] = MultiplayerCommandRejectCode.ModeRejected.ToWire();
				body["reason"] = MultiplayerProtocol.Truncate(fb.Reason, 200);
			}
			this.HostBroadcast(MultiplayerMessageTypes.CommandResult, body);
			this.RaiseCommandResult(fb);
			return true;
		}

		/// <summary>发送表现层存在感（指针/手持卡/预览等，不参与模拟与哈希）；载荷须为 JSON 对象且不超过 512 字节。</summary>
		public bool SendPresence(string thePayloadJson)
		{
			string payload = thePayloadJson ?? string.Empty;
			if (payload.Length == 0 || payload.Length > MaxPresencePayloadBytes) return false;
			if (this.mState != MultiplayerSessionState.Running && this.mState != MultiplayerSessionState.Paused) return false;
			JToken token;
			string perr;
			if (!MultiplayerJson.TryParse(payload, MaxPresencePayloadBytes, 8, out token, out perr) || !(token is JObject)) return false;
			if (this.mRole == MultiplayerSessionRole.Host)
			{
				if (string.IsNullOrEmpty(this.mLocalPlayerId)) return false;
				this.HostRelayPresence(this.mLocalPlayerId, payload, null);
				return true;
			}
			if (this.mConn == null || !this.mConn.IsOpen || string.IsNullOrEmpty(this.mLocalPlayerId)) return false;
			JObject body = new JObject();
			body["p"] = this.mLocalPlayerId;
			body["payload"] = payload;
			return this.SendToHost(MultiplayerMessageTypes.Presence, body);
		}

		private void HostRelayPresence(string theParticipantId, string thePayload, HostLink theExceptLink)
		{
			if (this.mState == MultiplayerSessionState.Closed) return;
			JObject relay = new JObject();
			relay["p"] = theParticipantId ?? string.Empty;
			relay["payload"] = thePayload ?? "{}";
			HostLink[] links = this.mHostLinks.ToArray();
			for (int i = 0; i < links.Length; i++)
			{
				HostLink link = links[i];
				if (link == null || object.ReferenceEquals(link, theExceptLink) || !link.Authenticated || link.Closing || link.Conn == null || !link.Conn.IsOpen) continue;
				this.SendToLink(link, MultiplayerMessageTypes.Presence, relay);
			}
			// 不向发送者自身回显：房主本地存在的 Raise 仅对“其他参与者”触达。
			if (!string.Equals(theParticipantId ?? string.Empty, this.mLocalPlayerId ?? string.Empty, StringComparison.Ordinal))
				this.RaisePresence(theParticipantId ?? string.Empty, thePayload ?? "{}");
		}

		private void HostHandleClientPresence(HostLink theLink, JObject theBody)
		{
			if (theLink == null || !theLink.Authenticated || string.IsNullOrEmpty(theLink.ParticipantId)) return;
			if (this.mState != MultiplayerSessionState.Running && this.mState != MultiplayerSessionState.Paused) return;
			string payload = MultiplayerJson.GetString(theBody, "payload", string.Empty);
			if (string.IsNullOrEmpty(payload) || payload.Length > MaxPresencePayloadBytes) return;
			JToken token;
			string perr;
			if (!MultiplayerJson.TryParse(payload, MaxPresencePayloadBytes, 8, out token, out perr) || !(token is JObject)) return;
			this.HostRelayPresence(theLink.ParticipantId, payload, theLink);
		}

		private void HostSendResync(HostLink theLink)
		{
			if (theLink == null || !theLink.Authenticated) return;
			string hash;
			string json = this.HostBuildSnapshot(out hash);
			JToken snapToken;
			string perr;
			if (!MultiplayerJson.TryParse(json, MultiplayerProtocol.MaxSnapshotBytes, 64, out snapToken, out perr))
			{
				this.SetError("快照序列化失败: " + perr);
				return;
			}
			JObject body = new JObject();
			body["tick"] = this.mCurrentTick;
			body["hash"] = hash;
			body["state"] = MultiplayerStateWire.ToWire(this.mState);
			body["snapshot"] = snapToken;
			if (!this.SendToLink(theLink, MultiplayerMessageTypes.Resync, body))
			{
				this.Log("发送重同步快照失败: " + theLink.ParticipantId);
				return;
			}
			this.mPendingResync.Add(theLink.ParticipantId);
		}

		private void FlushHostEvents()
		{
			if (this.mState == MultiplayerSessionState.Closed || this.mPendingEvents.Count == 0) return;
			KeyValuePair<string, string>[] copy = this.mPendingEvents.ToArray();
			this.mPendingEvents.Clear();
			for (int i = 0; i < copy.Length; i++)
			{
				JObject body = new JObject();
				body["type"] = copy[i].Key ?? string.Empty;
				body["payload"] = copy[i].Value ?? "{}";
				this.HostBroadcast(MultiplayerMessageTypes.Event, body);
			}
		}

		// ================= 房主：信封发送 =================
		private bool SendToLink(HostLink theLink, string theType, JObject theBody)
		{
			if (theLink == null || theLink.Conn == null || !theLink.Conn.IsOpen) return false;
			MultiplayerEnvelope env = new MultiplayerEnvelope(theType, theBody ?? new JObject(), ++this.mNextEnvelopeSeq);
			byte[] bytes = env.ToBytes();
			if (bytes.Length > MultiplayerProtocol.MaxPayloadBytes)
			{
				this.Log("发送超限被丢弃: " + theType + " bytes=" + bytes.Length);
				return false;
			}
			bool ok = theLink.Conn.Send(bytes);
			if (ok) { this.EnvelopesSent++; theLink.LastSeqSent = env.Seq; }
			return ok;
		}

		private void HostBroadcast(string theType, JObject theBody)
		{
			if (this.mState == MultiplayerSessionState.Closed) return;
			HostLink[] links = this.mHostLinks.ToArray();
			for (int i = 0; i < links.Length; i++)
			{
				HostLink link = links[i];
				if (link == null || !link.Authenticated || link.Closing || link.Conn == null || !link.Conn.IsOpen) continue;
				this.SendToLink(link, theType, theBody);
			}
		}

		private void SendHostReject(HostLink theLink, string theCode, string theReason, bool theCloseAfter)
		{
			if (theLink == null) return;
			JObject body = new JObject();
			body["code"] = theCode ?? MultiplayerRejectCodes.BadRequest;
			body["reason"] = MultiplayerProtocol.Truncate(theReason ?? theCode ?? string.Empty, 200);
			this.SendToLink(theLink, MultiplayerMessageTypes.Reject, body);
			if (theCloseAfter)
			{
				theLink.Closing = true;
				theLink.CloseAtMs = this.NowMs() + 100;
			}
		}

		// =====================================================================
		// 客户端：连接 / 握手 / 收包 / 重同步 / 重连
		// =====================================================================
		private bool ConnectCore(out string theError)
		{
			theError = null;
			IMultiplayerTransport transport = MultiplayerTransports.Resolve(this.mConfig.TransportId);
			if (transport == null) { theError = "传输未注册: " + this.mConfig.TransportId; return false; }
			try
			{
				CancellationTokenSource cts = new CancellationTokenSource(Math.Max(100, this.mConfig.ConnectTimeoutMs));
				this.mConn = transport.ConnectAsync(this.mConfig.ToEndpointOptions(), cts.Token).GetAwaiter().GetResult();
			}
			catch (Exception ex)
			{
				theError = "连接失败: " + ex.GetBaseException().Message;
				this.mConn = null;
				return false;
			}
			if (this.mConn == null) { theError = "连接失败"; return false; }
			this.mState = MultiplayerSessionState.Created;
			this.mLastRecvFromHostMs = this.NowMs();
			this.mHelloSentMs = this.mLastRecvFromHostMs;
			this.mLastRejectCode = string.Empty;
			this.mLastRejectReason = string.Empty;
			this.SendHello(false);
			return true;
		}

		private bool SendHello(bool theResume)
		{
			JObject body = new JObject();
			body["protocol"] = MultiplayerProtocol.ProtocolId;
			body["gameVersion"] = MultiplayerProtocol.GameVersion;
			body["modeId"] = this.mMode.Id;
			body["modeVersion"] = this.mMode.Version;
			body["name"] = SanitizeName(this.mConfig.DisplayName, "Player");
			body["preferredSlot"] = this.mConfig.PreferredSlot ?? string.Empty;
			body["stamp"] = this.mLocalStamp.ToJObject();
			body["reconnectToken"] = theResume ? (this.mLocalReconnectToken ?? string.Empty) : string.Empty;
			this.mAwaitingHelloAck = true;
			return this.SendToHost(MultiplayerMessageTypes.Hello, body);
		}

		private bool SendToHost(string theType, JObject theBody)
		{
			if (this.mConn == null || !this.mConn.IsOpen) return false;
			MultiplayerEnvelope env = new MultiplayerEnvelope(theType, theBody ?? new JObject(), ++this.mNextEnvelopeSeq);
			byte[] bytes = env.ToBytes();
			if (bytes.Length > MultiplayerProtocol.MaxPayloadBytes)
			{
				this.Log("发送超限被丢弃: " + theType + " bytes=" + bytes.Length);
				return false;
			}
			bool ok = this.mConn.Send(bytes);
			if (ok) this.EnvelopesSent++;
			return ok;
		}

		private void CloseClientConn(MultiplayerDisconnectReason theReason, string theDetail)
		{
			IMultiplayerConnection c = this.mConn;
			this.mConn = null;
			if (c == null) return;
			try { c.Close(theReason, theDetail); } catch { }
		}

		private void UpdateClient(double theDeltaSeconds)
		{
			long now = this.NowMs();
			if (this.mState == MultiplayerSessionState.Disconnected && this.mConn == null)
			{
				this.UpdateClientReconnect(now);
				return;
			}
			if (this.mAwaitingHelloAck && this.mConfig.ConnectTimeoutMs > 0 && now - this.mHelloSentMs > Math.Max(500, this.mConfig.ConnectTimeoutMs))
			{
				this.mAwaitingHelloAck = false;
				if (this.mState == MultiplayerSessionState.Created)
				{
					this.SetError("握手超时");
					this.CloseClientConn(MultiplayerDisconnectReason.Timeout, "handshake_timeout");
					this.ClientHandleConnectionLoss(MultiplayerDisconnectReason.Timeout, "handshake_timeout");
					return;
				}
				this.CloseClientConn(MultiplayerDisconnectReason.Timeout, "reconnect_handshake_timeout");
				this.ScheduleReconnect(now);
				return;
			}
			if (this.mConn == null) return;

			int count = 0;
			byte[] payload;
			while (count < MaxMessagesPerUpdate && this.mConn != null && this.mConn.TryReceive(out payload))
			{
				count++;
				this.mLastRecvFromHostMs = now;
				MultiplayerEnvelope env;
				string perr;
				if (!MultiplayerEnvelope.TryFromBytes(payload, out env, out perr))
				{
					this.Log("收到畸形信封: " + perr);
					this.CloseClientConn(MultiplayerDisconnectReason.ProtocolError, "malformed_envelope");
					this.ClientHandleConnectionLoss(MultiplayerDisconnectReason.ProtocolError, perr);
					return;
				}
				if (env.Seq > 0)
				{
					if (env.Seq <= this.mLastSeqFromHost)
					{
						this.Log("信封序号异常: " + env.Seq + " <= " + this.mLastSeqFromHost);
						this.CloseClientConn(MultiplayerDisconnectReason.ProtocolError, "sequence_error");
						this.ClientHandleConnectionLoss(MultiplayerDisconnectReason.ProtocolError, "sequence_error");
						return;
					}
					this.mLastSeqFromHost = env.Seq;
				}
				this.EnvelopesReceived++;
				this.ClientHandleMessage(env);
				if (this.mState == MultiplayerSessionState.Closed || this.mConn == null) return;
			}
			if (this.mConn != null && !this.mConn.IsOpen)
			{
				MultiplayerDisconnectReason rr = this.mConn.CloseReason;
				string dd = this.mConn.CloseDetail;
				this.CloseClientConn(rr, dd);
				this.ClientHandleConnectionLoss(rr == MultiplayerDisconnectReason.None ? MultiplayerDisconnectReason.ConnectionFailed : rr, dd);
				return;
			}
			if (this.mConn != null && this.mPeerTimeoutMs > 0 && now - this.mLastRecvFromHostMs > this.mPeerTimeoutMs)
			{
				this.Log("房主心跳超时");
				this.CloseClientConn(MultiplayerDisconnectReason.Timeout, "heartbeat_timeout");
				this.ClientHandleConnectionLoss(MultiplayerDisconnectReason.Timeout, "heartbeat_timeout");
				return;
			}
			if (this.mState == MultiplayerSessionState.Frozen && this.mConn != null && this.mConn.IsOpen && now - this.mLastResyncRequestMs >= 250)
			{
				this.mLastResyncRequestMs = now;
				JObject rb = new JObject();
				rb["tick"] = this.mCurrentTick;
				rb["hash"] = this.mLastDivergence != null ? (this.mLastDivergence.ActualHash ?? string.Empty) : string.Empty;
				this.SendToHost(MultiplayerMessageTypes.RequestResync, rb);
			}
		}

		private void ClientHandleMessage(MultiplayerEnvelope env)
		{
			if (env == null) return;
			JObject body = env.Body ?? new JObject();
			switch (env.Type)
			{
				case MultiplayerMessageTypes.HelloAck:
					this.ClientHandleHelloAck(body);
					return;
				case MultiplayerMessageTypes.Reject:
					this.ClientHandleReject(body);
					return;
				case MultiplayerMessageTypes.LobbyState:
					this.ClientHandleLobbyState(body);
					return;
				case MultiplayerMessageTypes.StartMatch:
					this.ClientHandleStartMatch(body);
					return;
				case MultiplayerMessageTypes.StartRunning:
					{
						if (this.mState != MultiplayerSessionState.Loading) return;
						this.mState = MultiplayerSessionState.Running;
						this.mCurrentTick = MultiplayerJson.GetLong(body, "tick", 0);
						this.mContext.Tick = this.mCurrentTick;
						this.mTickAccumulator = 0;
						this.RaiseStateChanged();
					}
					return;
				case MultiplayerMessageTypes.TickBatch:
					this.ClientHandleTickBatch(body);
					return;
				case MultiplayerMessageTypes.CommandAccepted:
					this.ClientHandleCommandAccepted(body);
					return;
				case MultiplayerMessageTypes.CommandRejected:
					this.ClientHandleCommandRejected(body);
					return;
				case MultiplayerMessageTypes.CommandResult:
					this.ClientHandleCommandResult(body);
					return;
				case MultiplayerMessageTypes.Presence:
					this.ClientHandlePresence(body);
					return;
				case MultiplayerMessageTypes.Pause:
					{
						if (this.mState != MultiplayerSessionState.Running) return;
						this.mState = MultiplayerSessionState.Paused;
						this.mTickAccumulator = 0;
						this.RaiseStateChanged();
					}
					return;
				case MultiplayerMessageTypes.Resume:
					{
						if (this.mState != MultiplayerSessionState.Paused) return;
						this.mState = MultiplayerSessionState.Running;
						this.mTickAccumulator = 0;
						this.RaiseStateChanged();
					}
					return;
				case MultiplayerMessageTypes.Resync:
					this.ClientHandleResync(body);
					return;
				case MultiplayerMessageTypes.MatchEnded:
					this.ClientHandleMatchEnded(body);
					return;
				case MultiplayerMessageTypes.Event:
					{
						string et = MultiplayerJson.GetString(body, "type", string.Empty);
						string ep = MultiplayerJson.GetString(body, "payload", "{}");
						if (!string.IsNullOrEmpty(et)) this.RaiseEphemeralEvent(et, ep ?? "{}");
					}
					return;
				case MultiplayerMessageTypes.Disconnect:
					{
						string reasonStr = MultiplayerJson.GetString(body, "reason", "HostClosed");
						string detail = MultiplayerJson.GetString(body, "detail", string.Empty);
						MultiplayerDisconnectReason reason = string.Equals(reasonStr, "SessionEnded", StringComparison.OrdinalIgnoreCase)
							? MultiplayerDisconnectReason.SessionEnded
							: (string.Equals(reasonStr, "Kicked", StringComparison.OrdinalIgnoreCase) ? MultiplayerDisconnectReason.Kicked : MultiplayerDisconnectReason.HostClosed);
						this.CloseClientConn(reason, detail);
						this.ClientHandleConnectionLoss(reason, detail);
					}
					return;
				case MultiplayerMessageTypes.Heartbeat:
					return;
				default:
					this.Log("客户端忽略未知/不适用消息: " + env.Type);
					return;
			}
		}

		private void ClientHandleHelloAck(JObject theBody)
		{
			this.mLocalPlayerId = MultiplayerJson.GetString(theBody, "playerId", this.mLocalPlayerId ?? string.Empty) ?? string.Empty;
			string token = MultiplayerJson.GetString(theBody, "reconnectToken", null);
			if (!string.IsNullOrEmpty(token)) this.mLocalReconnectToken = token;
			this.mSessionId = MultiplayerJson.GetString(theBody, "sessionId", this.mSessionId ?? string.Empty) ?? string.Empty;
			bool resumed = MultiplayerJson.GetBool(theBody, "resumed", false);
			this.mAwaitingHelloAck = false;
			this.mReconnectAttempts = 0;
			this.mLastRejectCode = string.Empty;
			this.mLastRejectReason = string.Empty;
			if (!resumed)
			{
				this.mState = MultiplayerSessionState.Lobby;
				this.RaiseStateChanged();
				return;
			}
			MultiplayerSessionState target = MultiplayerStateWire.Parse(MultiplayerJson.GetString(theBody, "state", "running"), MultiplayerSessionState.Running);
			this.mState = target;
			this.RaiseStateChanged();
			if (target == MultiplayerSessionState.Lobby) this.RaiseLobbyChanged();
		}

		private void ClientHandleReject(JObject theBody)
		{
			string code = MultiplayerJson.GetString(theBody, "code", MultiplayerRejectCodes.BadRequest);
			string reason = MultiplayerJson.GetString(theBody, "reason", string.Empty);
			this.mLastRejectCode = code ?? string.Empty;
			this.mLastRejectReason = reason ?? string.Empty;
			this.Log("房主拒绝请求: " + code + " " + reason);
			if (this.mState == MultiplayerSessionState.Created || (this.mState == MultiplayerSessionState.Disconnected && this.mConn != null))
			{
				this.SetError("连接被拒绝: " + code + (string.IsNullOrEmpty(reason) ? "" : " (" + reason + ")"));
				this.mAwaitingHelloAck = false;
				this.CloseClientConn(MultiplayerDisconnectReason.Kicked, code);
				if (this.mState == MultiplayerSessionState.Disconnected) this.RaiseDisconnected(MultiplayerDisconnectReason.Kicked, code);
				this.CloseInternal(MultiplayerDisconnectReason.Kicked, code, false);
				return;
			}
			this.mLastError = string.Empty;
			this.RaiseEphemeralEvent("mp.reject", code ?? string.Empty);
		}

		private void ApplyParticipantsArray(JArray theArray)
		{
			if (theArray == null) return;
			this.mParticipants.Clear();
			for (int i = 0; i < theArray.Count; i++)
			{
				JObject po = theArray[i] as JObject;
				if (po == null) continue;
				MultiplayerParticipant p = MultiplayerParticipant.FromJObject(po);
				if (string.IsNullOrEmpty(p.PlayerId)) continue;
				p.IsLocal = p.PlayerId == this.mLocalPlayerId;
				this.mParticipants.Add(p);
			}
		}

		private void ClientApplyMatchParams(JObject theBody)
		{
			this.mSessionId = MultiplayerJson.GetString(theBody, "sessionId", this.mSessionId ?? string.Empty) ?? string.Empty;
			int num;
			num = MultiplayerJson.GetInt(theBody, "tickRate", this.mTickRate);
			this.mTickRate = Clamp(num, 1, 200);
			num = MultiplayerJson.GetInt(theBody, "inputDelay", this.mInputDelayTicks);
			this.mInputDelayTicks = Clamp(num, 0, 20);
			num = MultiplayerJson.GetInt(theBody, "hashInterval", this.mHashIntervalTicks);
			this.mHashIntervalTicks = num <= 0 ? 10 : Math.Min(1000, num);
			num = MultiplayerJson.GetInt(theBody, "reconnectGraceMs", this.mReconnectGraceMs);
			this.mReconnectGraceMs = Clamp(num, 0, 600000);
			num = MultiplayerJson.GetInt(theBody, "peerTimeoutMs", this.mPeerTimeoutMs);
			this.mPeerTimeoutMs = Clamp(num, 0, 600000);
			num = MultiplayerJson.GetInt(theBody, "heartbeatIntervalMs", this.mHeartbeatIntervalMs);
			this.mHeartbeatIntervalMs = num <= 0 ? 1000 : Math.Min(60000, num);
			num = MultiplayerJson.GetInt(theBody, "maxCommandPayloadBytes", this.mMaxCommandPayloadBytes);
			this.mMaxCommandPayloadBytes = Clamp(num, 16, 8192);
			num = MultiplayerJson.GetInt(theBody, "commandsPerSecond", this.mCommandsPerSecond);
			this.mCommandsPerSecond = num <= 0 ? 30 : Math.Min(10000, num);
			num = MultiplayerJson.GetInt(theBody, "maxCommandsPerBatch", this.mMaxCommandsPerBatch);
			this.mMaxCommandsPerBatch = Clamp(num, 1, MultiplayerProtocol.MaxCommandsPerBatch);
		}

		private void ClientHandleLobbyState(JObject theBody)
		{
			this.ClientApplyMatchParams(theBody);
			this.ApplyParticipantsArray(MultiplayerJson.GetArray(theBody, "participants"));
			MultiplayerSessionState hostState = MultiplayerStateWire.Parse(MultiplayerJson.GetString(theBody, "state", string.Empty), this.mState);
			bool changed = false;
			if ((this.mState == MultiplayerSessionState.Created || this.mState == MultiplayerSessionState.Lobby || this.mState == MultiplayerSessionState.Loading || this.mState == MultiplayerSessionState.Disconnected) && hostState == MultiplayerSessionState.Lobby && this.mState != MultiplayerSessionState.Lobby)
			{
				this.mState = MultiplayerSessionState.Lobby;
				changed = true;
			}
			this.RaiseLobbyChanged();
			if (changed) this.RaiseStateChanged();
		}

		private void ClientHandleStartMatch(JObject theBody)
		{
			if (this.mState == MultiplayerSessionState.Loading || this.mState == MultiplayerSessionState.Running || this.mState == MultiplayerSessionState.Paused || this.mState == MultiplayerSessionState.Frozen || this.mState == MultiplayerSessionState.Ended) return;
			this.ClientApplyMatchParams(theBody);
			string syncId = MultiplayerJson.GetString(theBody, "syncModel", string.Empty);
			if (!string.IsNullOrEmpty(syncId))
			{
				IMultiplayerSyncModel hostSync = MultiplayerSyncModels.Resolve(syncId);
				if (hostSync == null || !this.mMode.SupportsSyncModel(hostSync.Id))
				{
					this.SetError("房主同步模型不受当前模式支持: " + syncId);
					return;
				}
				this.mSyncModel = hostSync;
			}
			this.mSeed = MultiplayerJson.GetLong(theBody, "seed", this.mSeed);
			this.mCurrentTick = 0;
			this.mContext.Tick = 0;
			this.mTickAccumulator = 0;
			this.mPendingLocal.Clear();
			this.mPendingEndResult = null;
			this.mResult = null;
			this.mNextClientSeq = 0;
			this.mLastDivergence = null;
			this.mLastResyncRequestMs = 0;
			this.mLocalPort = 0;
			this.ApplyParticipantsArray(MultiplayerJson.GetArray(theBody, "participants"));
			this.mMatchState.Reset(this.mSeed);
			this.mState = MultiplayerSessionState.Loading;
			this.BuildClientRecord();
			this.InvokeSessionStart();
			this.RaiseStateChanged();
			this.RaiseLobbyChanged();
			JObject loaded = new JObject();
			loaded["tick"] = 0;
			this.SendToHost(MultiplayerMessageTypes.ClientLoaded, loaded);
		}

		private void ClientHandleTickBatch(JObject theBody)
		{
			if (this.mState != MultiplayerSessionState.Running) return;
			long tick = MultiplayerJson.GetLong(theBody, "tick", -1);
			long expected = this.mCurrentTick + 1;
			if (tick != expected)
			{
				if (tick == this.mCurrentTick) return; // 重复批次（重同步后可能重发）
				this.ClientDiverged(tick, string.Empty, this.ComputeStateHashInternal(), "tick_gap expected=" + expected + " got=" + tick);
				return;
			}
			if (this.mSyncModel != null && !this.mSyncModel.RequiresDeterministicSimulation)
			{
				// HostAuthoritative：客户端不执行命令/OnTick，只应用房主下发的权威快照（用于呈现/输入反馈）。
				JObject snapObj = MultiplayerJson.GetObject(theBody, "snapshot");
				if (snapObj == null)
				{
					this.ClientDiverged(tick, string.Empty, this.ComputeStateHashInternal(), "authoritative_snapshot_missing");
					return;
				}
				MultiplayerSnapshot snap;
				string perr;
				if (!MultiplayerSnapshot.TryParse(MultiplayerJson.Serialize(snapObj), out snap, out perr) || snap.Tick != tick)
				{
					this.ClientDiverged(tick, snap != null ? snap.Hash : string.Empty, this.ComputeStateHashInternal(), "authoritative_snapshot_invalid:" + (perr ?? "tick_mismatch"));
					return;
				}
				string applyError;
				if (!this.ApplySnapshotObject(snap, out applyError))
				{
					this.ClientDiverged(tick, snap.Hash ?? string.Empty, this.ComputeStateHashInternal(), "authoritative_snapshot:" + applyError);
					return;
				}
				this.mCurrentTick = tick;
				this.mContext.Tick = tick;
				if (this.mPendingEndResult != null) this.mPendingEndResult = null;
				this.RaiseTickAdvanced(tick);
				return;
			}
			JArray cmds = MultiplayerJson.GetArray(theBody, "cmds");
			if (cmds != null)
			{
				for (int i = 0; i < cmds.Count; i++)
				{
					JObject cj = cmds[i] as JObject;
					if (cj == null) continue;
					string pid = MultiplayerJson.GetString(cj, "p", string.Empty);
					string type = MultiplayerJson.GetString(cj, "type", string.Empty);
					string payload = MultiplayerJson.GetString(cj, "payload", "{}");
					if (string.IsNullOrEmpty(payload)) payload = "{}";
					MultiplayerParticipant p = this.FindParticipantInternal(pid);
					if (p == null)
					{
						p = new MultiplayerParticipant();
						p.PlayerId = pid;
						p.DisplayName = pid;
						p.Connected = false;
						p.Active = false;
					}
					this.InvokeOnCommandCore(p, type, payload, tick, MultiplayerJson.GetLong(cj, "g", 0));
				}
			}
			this.mCurrentTick = tick;
			this.mContext.Tick = tick;
			this.InvokeOnTick(tick);
			string remoteHash = MultiplayerJson.GetString(theBody, "hash", null);
			if (!string.IsNullOrEmpty(remoteHash))
			{
				string localHash = this.ComputeStateHashInternal();
				if (!string.Equals(localHash, remoteHash, StringComparison.Ordinal))
				{
					this.ClientDiverged(tick, remoteHash, localHash, "hash_mismatch");
					return;
				}
			}
			if (this.mPendingEndResult != null) this.mPendingEndResult = null; // 结束以房主 MatchEnded 为准
			this.RaiseTickAdvanced(tick);
		}

		private void ClientDiverged(long theTick, string theExpectedHash, string theActualHash, string theDetail)
		{
			if (this.mState == MultiplayerSessionState.Closed || this.mState == MultiplayerSessionState.Frozen) return;
			this.mState = MultiplayerSessionState.Frozen;
			this.mTickAccumulator = 0;
			MultiplayerDivergenceInfo info = new MultiplayerDivergenceInfo();
			info.Tick = theTick;
			info.ExpectedHash = theExpectedHash ?? string.Empty;
			info.ActualHash = theActualHash ?? string.Empty;
			info.ParticipantId = this.mLocalPlayerId;
			info.Detail = theDetail ?? string.Empty;
			info.Repaired = false;
			this.mLastDivergence = info;
			this.SetError("状态校验失败(tick " + theTick + "): " + theDetail);
			this.RaiseStateChanged();
			this.RaiseDiverged(info);
			this.mLastResyncRequestMs = this.NowMs();
			JObject rb = new JObject();
			rb["tick"] = theTick;
			rb["hash"] = info.ActualHash;
			this.SendToHost(MultiplayerMessageTypes.RequestResync, rb);
		}

		private void ClientHandleCommandAccepted(JObject theBody)
		{
			long seq = MultiplayerJson.GetLong(theBody, "seq", 0);
			PendingLocalCommand pending;
			this.mPendingLocal.TryGetValue(seq, out pending);
			this.mPendingLocal.Remove(seq);
			MultiplayerCommandFeedback fb = new MultiplayerCommandFeedback();
			fb.ParticipantId = this.mLocalPlayerId;
			fb.ClientSeq = seq;
			fb.Accepted = true;
			fb.GlobalSeq = MultiplayerJson.GetLong(theBody, "g", 0);
			fb.ScheduledTick = MultiplayerJson.GetLong(theBody, "tick", 0);
			fb.TypeId = pending != null ? pending.TypeId : (MultiplayerJson.GetString(theBody, "type", string.Empty) ?? string.Empty);
			this.RaiseCommandAccepted(fb);
		}

		private void ClientHandleCommandRejected(JObject theBody)
		{
			long seq = MultiplayerJson.GetLong(theBody, "seq", 0);
			PendingLocalCommand pending;
			this.mPendingLocal.TryGetValue(seq, out pending);
			this.mPendingLocal.Remove(seq);
			MultiplayerCommandFeedback fb = new MultiplayerCommandFeedback();
			fb.ParticipantId = this.mLocalPlayerId;
			fb.ClientSeq = seq;
			fb.Accepted = false;
			fb.Code = MultiplayerEnums.ParseRejectCode(MultiplayerJson.GetString(theBody, "code", string.Empty));
			fb.Reason = MultiplayerJson.GetString(theBody, "reason", string.Empty) ?? string.Empty;
			fb.TypeId = pending != null ? pending.TypeId : (MultiplayerJson.GetString(theBody, "type", string.Empty) ?? string.Empty);
			this.RaiseCommandRejected(fb);
		}

		private void ClientHandleCommandResult(JObject theBody)
		{
			MultiplayerCommandFeedback fb = new MultiplayerCommandFeedback();
			fb.GlobalSeq = MultiplayerJson.GetLong(theBody, "g", 0);
			fb.ParticipantId = MultiplayerJson.GetString(theBody, "p", string.Empty);
			fb.TypeId = MultiplayerJson.GetString(theBody, "type", string.Empty);
			fb.ScheduledTick = MultiplayerJson.GetLong(theBody, "tick", 0);
			fb.Accepted = MultiplayerJson.GetBool(theBody, "accepted", false);
			fb.Code = MultiplayerEnums.ParseRejectCode(MultiplayerJson.GetString(theBody, "code", string.Empty));
			fb.Reason = MultiplayerJson.GetString(theBody, "reason", string.Empty) ?? string.Empty;
			this.RaiseCommandResult(fb);
		}

		private void ClientHandlePresence(JObject theBody)
		{
			if (this.mState != MultiplayerSessionState.Running && this.mState != MultiplayerSessionState.Paused) return;
			string p = MultiplayerJson.GetString(theBody, "p", string.Empty);
			string payload = MultiplayerJson.GetString(theBody, "payload", string.Empty);
			if (string.IsNullOrEmpty(p) || string.IsNullOrEmpty(payload) || payload.Length > MaxPresencePayloadBytes) return;
			if (p == this.mLocalPlayerId) return;
			this.RaisePresence(p, payload);
		}

		private void ClientHandleResync(JObject theBody)
		{
			JObject snapObj = MultiplayerJson.GetObject(theBody, "snapshot");
			if (snapObj == null)
			{
				this.SetError("重同步快照缺失");
				this.mLastResyncRequestMs = this.NowMs() - 200;
				return;
			}
			string snapJson = MultiplayerJson.Serialize(snapObj);
			MultiplayerSnapshot snap;
			string perr;
			if (!MultiplayerSnapshot.TryParse(snapJson, out snap, out perr))
			{
				this.SetError("重同步快照解析失败: " + perr);
				this.mLastResyncRequestMs = this.NowMs() - 200;
				return;
			}
			string beforeHash = this.mLastDivergence != null ? (this.mLastDivergence.ActualHash ?? string.Empty) : string.Empty;
			string applyError;
			if (!this.ApplySnapshotObject(snap, out applyError))
			{
				this.SetError("重同步应用失败: " + applyError);
				this.mLastResyncRequestMs = this.NowMs() - 200;
				return;
			}
			MultiplayerSessionState target = MultiplayerStateWire.Parse(snap.State, MultiplayerSessionState.Running);
			if (target == MultiplayerSessionState.Paused) this.mState = MultiplayerSessionState.Paused;
			else if (target == MultiplayerSessionState.Ended) this.mState = MultiplayerSessionState.Ended;
			else if (target == MultiplayerSessionState.Lobby) this.mState = MultiplayerSessionState.Lobby;
			else this.mState = MultiplayerSessionState.Running;
			this.mContext.Tick = this.mCurrentTick;
			this.mTickAccumulator = 0;
			this.mPendingLocal.Clear();
			this.mLastError = string.Empty;

			JObject ack = new JObject();
			ack["tick"] = this.mCurrentTick;
			ack["hash"] = snap.Hash ?? string.Empty;
			this.SendToHost(MultiplayerMessageTypes.ResyncAck, ack);

			MultiplayerDivergenceInfo info = new MultiplayerDivergenceInfo();
			info.Tick = snap.Tick;
			info.ExpectedHash = snap.Hash ?? string.Empty;
			info.ActualHash = beforeHash;
			info.ParticipantId = this.mLocalPlayerId;
			info.Detail = "resync";
			info.Repaired = true;
			this.mLastDivergence = null;
			this.Log("重同步完成: tick=" + snap.Tick + " state=" + MultiplayerStateWire.ToWire(this.mState));
			this.RaiseStateChanged();
			this.RaiseResynced(info);
		}

		private void ClientHandleMatchEnded(JObject theBody)
		{
			if (this.mState == MultiplayerSessionState.Closed || this.mState == MultiplayerSessionState.Ended) return;
			JObject ro = MultiplayerJson.GetObject(theBody, "result");
			MultiplayerMatchResult result = MultiplayerMatchResult.FromJObject(ro);
			if (result == null)
			{
				result = new MultiplayerMatchResult();
				result.ResultJson = "{}";
				result.FinalTick = MultiplayerJson.GetLong(theBody, "tick", this.mCurrentTick);
				result.FinalHash = string.Empty;
				result.Reason = "host_end";
			}
			this.mResult = result;
			if (this.mRecord != null) this.mRecord.Result = result.Clone();
			this.mState = MultiplayerSessionState.Ended;
			this.mTickAccumulator = 0;
			this.mPendingLocal.Clear();
			this.RaiseStateChanged();
			this.RaiseEnded(result);
			this.InvokeMatchEndedCallbacks();
		}

		// ================= 客户端：断线处理与自动重连 =================
		private void ClientHandleConnectionLoss(MultiplayerDisconnectReason theReason, string theDetail)
		{
			if (this.mState == MultiplayerSessionState.Closed) return;
			if (this.mState == MultiplayerSessionState.Created)
			{
				this.SetError("连接失败: " + theReason + (string.IsNullOrEmpty(theDetail) ? "" : " (" + theDetail + ")"));
				this.mAwaitingHelloAck = false;
				this.CloseInternal(theReason, theDetail ?? "connect_failed", false);
				return;
			}
			if (this.mState == MultiplayerSessionState.Ended)
			{
				this.CloseInternal(MultiplayerDisconnectReason.SessionEnded, theDetail ?? "host closed", false);
				return;
			}
			if (this.mState == MultiplayerSessionState.Disconnected)
			{
				this.mAwaitingHelloAck = false;
				this.mReconnectNextAtMs = this.NowMs();
				return;
			}
			this.SetError("连接中断: " + theReason + (string.IsNullOrEmpty(theDetail) ? "" : " (" + theDetail + ")"));
			this.mAwaitingHelloAck = false;
			this.RaiseDisconnected(theReason, theDetail ?? string.Empty);
			if (this.mConfig.AutoReconnect && !string.IsNullOrEmpty(this.mLocalReconnectToken))
			{
				this.mState = MultiplayerSessionState.Disconnected;
				this.mTickAccumulator = 0;
				this.mPendingConnect = null;
				this.mReconnectAttempts = 0;
				this.mReconnectNextAtMs = this.NowMs();
				this.RaiseStateChanged();
			}
			else
			{
				this.CloseInternal(theReason, theDetail ?? string.Empty, false);
			}
		}

		private void UpdateClientReconnect(long theNowMs)
		{
			if (!this.mConfig.AutoReconnect || string.IsNullOrEmpty(this.mLocalReconnectToken))
			{
				this.CloseInternal(MultiplayerDisconnectReason.ConnectionFailed, "reconnect_unavailable", false);
				return;
			}
			if (this.mPendingConnect == null && theNowMs >= this.mReconnectNextAtMs)
			{
				IMultiplayerTransport transport = MultiplayerTransports.Resolve(this.mConfig.TransportId);
				if (transport == null) { this.ScheduleReconnect(theNowMs); return; }
				this.mPendingConnectCts = new CancellationTokenSource();
				this.mPendingConnectCts.CancelAfter(Math.Max(100, this.mConfig.ConnectTimeoutMs));
				this.mReconnectDeadlineMs = theNowMs + Math.Max(200, this.mConfig.ConnectTimeoutMs) + 200;
				try { this.mPendingConnect = transport.ConnectAsync(this.mConfig.ToEndpointOptions(), this.mPendingConnectCts.Token); }
				catch
				{
					this.mPendingConnect = null;
					this.ScheduleReconnect(theNowMs);
					return;
				}
			}
			if (this.mPendingConnect != null)
			{
				if (this.mPendingConnect.IsCompleted)
				{
					Task<IMultiplayerConnection> task = this.mPendingConnect;
					this.mPendingConnect = null;
					if (this.mPendingConnectCts != null) { try { this.mPendingConnectCts.Dispose(); } catch { } this.mPendingConnectCts = null; }
					IMultiplayerConnection conn = null;
					if (task.Status == TaskStatus.RanToCompletion) conn = task.Result;
					if (conn != null)
					{
						this.mConn = conn;
						this.mLastRecvFromHostMs = this.NowMs();
						this.mLastSeqFromHost = 0;
						this.mHelloSentMs = this.mLastRecvFromHostMs;
						this.mLastRejectCode = string.Empty;
						this.mLastRejectReason = string.Empty;
						this.SendHello(true);
					}
					else
					{
						this.ScheduleReconnect(theNowMs);
					}
				}
				else if (theNowMs > this.mReconnectDeadlineMs)
				{
					this.ScheduleReconnect(theNowMs);
				}
			}
		}

		private void ScheduleReconnect(long theNowMs)
		{
			if (this.mPendingConnectCts != null) { try { this.mPendingConnectCts.Cancel(); } catch { } this.mPendingConnectCts = null; }
			this.mPendingConnect = null;
			this.mAwaitingHelloAck = false;
			this.mReconnectAttempts++;
			if (this.mReconnectAttempts > 60)
			{
				this.SetError("重连失败次数过多");
				this.CloseInternal(MultiplayerDisconnectReason.ConnectionFailed, "reconnect_failed", false);
				return;
			}
			this.mReconnectNextAtMs = theNowMs + 250;
			this.Log("重连失败，稍后重试 (attempt " + this.mReconnectAttempts + ")");
		}

		// ================= 心跳 =================
		private void SendHeartbeats()
		{
			if (this.mRole == MultiplayerSessionRole.Host)
			{
				if (this.mState == MultiplayerSessionState.Closed) return;
				JObject hb = new JObject();
				hb["t"] = this.NowMs();
				this.HostBroadcast(MultiplayerMessageTypes.Heartbeat, hb);
				return;
			}
			if (this.mState == MultiplayerSessionState.Created || this.mState == MultiplayerSessionState.Closed || this.mAwaitingHelloAck) return;
			if (this.mConn == null || !this.mConn.IsOpen) return;
			JObject chb = new JObject();
			chb["t"] = this.NowMs();
			this.SendToHost(MultiplayerMessageTypes.Heartbeat, chb);
		}

		// ================= 仅测试/诊断：模拟底层连接中断（不改变会话状态，由 Update() 按断线流程处理） =================
		internal void TestDropConnection()
		{
			if (this.mConn != null)
			{
				try { this.mConn.Close(MultiplayerDisconnectReason.TransportError, "test_drop"); } catch { }
			}
		}

		// ================= 关闭 =================
		private void CloseInternal(MultiplayerDisconnectReason theReason, string theDetail, bool theNotifyClients)
		{
			if (this.mState == MultiplayerSessionState.Closed) return;
			this.mState = MultiplayerSessionState.Closed;
			this.mTickAccumulator = 0;
			if (this.mRole == MultiplayerSessionRole.Host)
			{
				if (this.mAcceptCts != null) { try { this.mAcceptCts.Cancel(); } catch { } this.mAcceptCts = null; }
				this.mPendingAccept = null;
				if (this.mListener != null) { try { this.mListener.Close(); } catch { } this.mListener = null; }
				HostLink[] links = this.mHostLinks.ToArray();
				this.mHostLinks.Clear();
				for (int i = 0; i < links.Length; i++)
				{
					HostLink link = links[i];
					if (link == null || link.Conn == null) continue;
					try
					{
						if (theNotifyClients && link.Authenticated && !link.ClosedHandled && link.Conn.IsOpen)
						{
							JObject body = new JObject();
							body["reason"] = theReason.ToString();
							body["detail"] = theDetail ?? string.Empty;
							this.SendToLink(link, MultiplayerMessageTypes.Disconnect, body);
						}
						link.Closing = true;
						link.ClosedHandled = true;
						link.Conn.Close(MultiplayerDisconnectReason.LocalClosed, "host_closed");
					}
					catch { }
				}
			}
			else
			{
				if (this.mPendingConnectCts != null) { try { this.mPendingConnectCts.Cancel(); } catch { } this.mPendingConnectCts = null; }
				this.mPendingConnect = null;
				this.mAwaitingHelloAck = false;
				IMultiplayerConnection c = this.mConn;
				this.mConn = null;
				if (c != null) { try { c.Close(theReason, theDetail); } catch { } }
				this.mPendingLocal.Clear();
			}
			this.RaiseStateChanged();
			this.RaiseClosed(theReason, theDetail ?? string.Empty);
		}

		// ================= 回放（离线确定性校验） =================
		internal static bool RunReplay(MultiplayerModeEntry theEntry, MultiplayerMatchRecord theRecord, MultiplayerReplayReport theReport)
		{
			if (theEntry == null || theEntry.Definition == null) { theReport.Error = "模式未注册"; return false; }
			if (theRecord == null) { theReport.Error = "记录为空"; return false; }
			MultiplayerModeDefinition def = theEntry.Definition;
			if (!string.IsNullOrEmpty(theRecord.Protocol) && !string.Equals(theRecord.Protocol, MultiplayerProtocol.ProtocolId, StringComparison.Ordinal))
			{
				theReport.Error = "protocol_mismatch";
				return false;
			}
			if (!string.Equals(theRecord.ModeId, def.Id, StringComparison.Ordinal))
			{
				theReport.Error = "mode_mismatch: " + theRecord.ModeId;
				return false;
			}
			string syncId = string.IsNullOrEmpty(theRecord.SyncModel) ? MultiplayerSyncModels.HostOrderedReplicated : theRecord.SyncModel;
			if (MultiplayerSyncModels.Resolve(syncId) == null)
			{
				theReport.Error = "sync_model_unavailable: " + syncId;
				return false;
			}
			MultiplayerSessionConfig cfg = new MultiplayerSessionConfig();
			cfg.ModeId = def.Id;
			cfg.SyncModelId = syncId;
			cfg.TickRate = Math.Max(1, theRecord.TickRate);
			cfg.InputDelayTicks = Math.Max(1, theRecord.InputDelayTicks);
			cfg.HashIntervalTicks = Math.Max(1, theRecord.HashIntervalTicks);
			cfg.SessionSeed = theRecord.Seed;

			MultiplayerSession session = new MultiplayerSession(MultiplayerSessionRole.Host, string.IsNullOrEmpty(theEntry.OwnerId) ? "replay" : theEntry.OwnerId, theEntry, cfg);
			try
			{
				session.mReplayMode = true;
				session.mSessionId = "replay";
				session.mSeed = theRecord.Seed;
				session.mCurrentTick = 0;
				session.mContext.Tick = 0;
				session.mMatchState.Reset(theRecord.Seed);

				// 参与者（Active/Connected 视为对局中状态；不含重连令牌）
				string hostPid = string.Empty;
				for (int i = 0; i < theRecord.Participants.Count; i++)
				{
					MultiplayerParticipant src = theRecord.Participants[i];
					if (src == null) continue;
					MultiplayerParticipant p = src.Clone(false);
					p.Connected = true;
					p.Active = true;
					p.IsLocal = false;
					if (p.IsHost && string.IsNullOrEmpty(hostPid)) hostPid = p.PlayerId;
					session.mParticipants.Add(p);
				}
				if (string.IsNullOrEmpty(hostPid) && session.mParticipants.Count > 0) hostPid = session.mParticipants[0].PlayerId;
				session.mLocalPlayerId = hostPid;
				for (int i = 0; i < session.mParticipants.Count; i++)
					session.mParticipants[i].IsLocal = session.mParticipants[i].PlayerId == hostPid;

				session.mState = MultiplayerSessionState.Loading;
				if (!session.InvokeSessionStart())
				{
					theReport.Error = "session_start_failed: " + session.LastError;
					return false;
				}
				session.mState = MultiplayerSessionState.Running;

				List<MultiplayerRecordedCommand> cmds = new List<MultiplayerRecordedCommand>(theRecord.Commands ?? new List<MultiplayerRecordedCommand>());
				cmds.Sort(delegate(MultiplayerRecordedCommand a, MultiplayerRecordedCommand b)
				{
					int c = a.Tick.CompareTo(b.Tick);
					return c != 0 ? c : a.GlobalSeq.CompareTo(b.GlobalSeq);
				});
				Dictionary<long, string> hashes = new Dictionary<long, string>();
				long targetTick = 0;
				for (int i = 0; i < theRecord.Hashes.Count; i++)
				{
					MultiplayerRecordedHash h = theRecord.Hashes[i];
					if (h == null) continue;
					hashes[h.Tick] = h.Hash ?? string.Empty;
					if (h.Tick > targetTick) targetTick = h.Tick;
				}
				for (int i = 0; i < cmds.Count; i++)
				{
					MultiplayerRecordedCommand c = cmds[i];
					if (c == null) continue;
					if (c.Tick > targetTick) targetTick = c.Tick;
				}
				if (theRecord.Result != null && theRecord.Result.FinalTick > targetTick) targetTick = theRecord.Result.FinalTick;
				theReport.ExpectedFinalHash = theRecord.Result != null ? (theRecord.Result.FinalHash ?? string.Empty) : string.Empty;
				theReport.ExpectedResultJson = theRecord.Result != null ? (theRecord.Result.ResultJson ?? "{}") : "{}";

				int idx = 0;
				int applied = 0;
				for (long tick = 1; tick <= targetTick; tick++)
				{
					session.mCurrentTick = tick;
					session.mContext.Tick = tick;
					while (idx < cmds.Count && cmds[idx] != null && cmds[idx].Tick < tick)
					{
						// 记录中迟到的过期命令：补在当前 tick 之前应用会破坏顺序，按记录原 tick 应用
						MultiplayerRecordedCommand late = cmds[idx++];
						MultiplayerParticipant lp = session.FindParticipantInternal(late.ParticipantId);
						if (lp == null) { lp = new MultiplayerParticipant(); lp.PlayerId = late.ParticipantId; lp.DisplayName = late.ParticipantId; }
						session.InvokeOnCommandCore(lp, late.TypeId, late.PayloadJson, tick);
						applied++;
					}
					while (idx < cmds.Count && cmds[idx] != null && cmds[idx].Tick == tick)
					{
						MultiplayerRecordedCommand c = cmds[idx++];
						MultiplayerParticipant p = session.FindParticipantInternal(c.ParticipantId);
						if (p == null) { p = new MultiplayerParticipant(); p.PlayerId = c.ParticipantId; p.DisplayName = c.ParticipantId; }
						session.InvokeOnCommandCore(p, c.TypeId, c.PayloadJson, tick);
						applied++;
					}
					session.InvokeOnTick(tick);
					theReport.ReplayedTicks = tick;
					string expected;
					if (hashes.TryGetValue(tick, out expected) && !string.IsNullOrEmpty(expected))
					{
						string actual = session.ComputeStateHashInternal();
						if (!string.Equals(actual, expected, StringComparison.Ordinal))
						{
							theReport.FirstMismatchTick = tick;
							theReport.ActualFinalHash = actual;
							theReport.CommandCount = applied;
							theReport.ComputedResultJson = session.mPendingEndResult ?? "{}";
							theReport.Success = false;
							theReport.Error = "hash_mismatch_at_tick_" + tick;
							return false;
						}
					}
				}
				theReport.CommandCount = applied;
				theReport.ReplayedTicks = targetTick;
				theReport.ActualFinalHash = session.ComputeStateHashInternal();
				theReport.ComputedResultJson = session.mPendingEndResult ?? "{}";
				if (!string.IsNullOrEmpty(theReport.ExpectedFinalHash) && !string.Equals(theReport.ExpectedFinalHash, theReport.ActualFinalHash, StringComparison.Ordinal))
				{
					theReport.FirstMismatchTick = targetTick;
					theReport.Success = false;
					theReport.Error = "final_hash_mismatch";
					return false;
				}
				theReport.Success = true;
				theReport.Error = string.Empty;
				return true;
			}
			finally
			{
				try { session.Dispose(); } catch { }
			}
		}
	}
}
