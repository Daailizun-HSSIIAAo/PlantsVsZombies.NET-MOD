// ============================================================================
// 联机框架：公共数据模型（模式定义/槽位/参与者/命令/配置/结果/事件参数）。
// 模式规则完全由 MOD 回调实现；宿主只定义结构与会话能力。
// ============================================================================
using System;
using System.Collections.Generic;
using Newtonsoft.Json.Linq;

namespace Lawn.Modding
{
	public enum MultiplayerSessionRole
	{
		Host = 0,
		Client = 1
	}

	public enum MultiplayerSessionState
	{
		Created = 0,
		Lobby,
		Loading,
		Running,
		Paused,
		/// <summary>哈希不一致，已冻结模拟并等待重同步修复。</summary>
		Frozen,
		/// <summary>客户端与房主连接中断，等待重连（维护剩余状态，不推进 tick）。</summary>
		Disconnected,
		Ended,
		Closed
	}

	public enum MultiplayerControllerKind
	{
		Human = 0,
		LocalAI = 1,
		RemoteAI = 2,
		Spectator = 3
	}

	public enum MultiplayerTeamRelation
	{
		Neutral = 0,
		Friendly = 1,
		Hostile = 2
	}

	public enum MultiplayerCommandRejectCode
	{
		None = 0,
		UnknownCommand,
		InvalidPayload,
		Unauthorized,
		Spectator,
		SessionNotRunning,
		Paused,
		RateLimited,
		PayloadTooLarge,
		StaleSequence,
		UnknownParticipant,
		QueueFull,
		NotAllowed,
		/// <summary>会话已接受并执行命令，但模式/棋盘层应用失败（由房主经 command_result 回执）。</summary>
		ModeRejected
	}

	public static class MultiplayerEnums
	{
		public static string ToWire(this MultiplayerControllerKind theKind)
		{
			switch (theKind)
			{
				case MultiplayerControllerKind.Spectator: return "spectator";
				case MultiplayerControllerKind.LocalAI: return "local_ai";
				case MultiplayerControllerKind.RemoteAI: return "remote_ai";
				default: return "human";
			}
		}

		public static MultiplayerControllerKind ParseController(string theWire, MultiplayerControllerKind theDefault = MultiplayerControllerKind.Human)
		{
			if (string.IsNullOrEmpty(theWire)) return theDefault;
			switch (theWire.Trim().ToLowerInvariant())
			{
				case "spectator": return MultiplayerControllerKind.Spectator;
				case "local_ai": return MultiplayerControllerKind.LocalAI;
				case "remote_ai": return MultiplayerControllerKind.RemoteAI;
				case "human": return MultiplayerControllerKind.Human;
				default: return theDefault;
			}
		}

		public static string ToWire(this MultiplayerCommandRejectCode theCode)
		{
			switch (theCode)
			{
				case MultiplayerCommandRejectCode.UnknownCommand: return "unknown_command";
				case MultiplayerCommandRejectCode.InvalidPayload: return "invalid_payload";
				case MultiplayerCommandRejectCode.Unauthorized: return "unauthorized";
				case MultiplayerCommandRejectCode.Spectator: return "spectator";
				case MultiplayerCommandRejectCode.SessionNotRunning: return "session_not_running";
				case MultiplayerCommandRejectCode.Paused: return "paused";
				case MultiplayerCommandRejectCode.RateLimited: return "rate_limited";
				case MultiplayerCommandRejectCode.PayloadTooLarge: return "payload_too_large";
				case MultiplayerCommandRejectCode.StaleSequence: return "stale_sequence";
				case MultiplayerCommandRejectCode.UnknownParticipant: return "unknown_participant";
				case MultiplayerCommandRejectCode.QueueFull: return "queue_full";
				case MultiplayerCommandRejectCode.NotAllowed: return "not_allowed";
				case MultiplayerCommandRejectCode.ModeRejected: return "mode_rejected";
				default: return "none";
			}
		}

		public static MultiplayerCommandRejectCode ParseRejectCode(string theWire)
		{
			if (string.IsNullOrEmpty(theWire)) return MultiplayerCommandRejectCode.None;
			switch (theWire.Trim().ToLowerInvariant())
			{
				case "unknown_command": return MultiplayerCommandRejectCode.UnknownCommand;
				case "invalid_payload": return MultiplayerCommandRejectCode.InvalidPayload;
				case "unauthorized": return MultiplayerCommandRejectCode.Unauthorized;
				case "spectator": return MultiplayerCommandRejectCode.Spectator;
				case "session_not_running": return MultiplayerCommandRejectCode.SessionNotRunning;
				case "paused": return MultiplayerCommandRejectCode.Paused;
				case "rate_limited": return MultiplayerCommandRejectCode.RateLimited;
				case "payload_too_large": return MultiplayerCommandRejectCode.PayloadTooLarge;
				case "stale_sequence": return MultiplayerCommandRejectCode.StaleSequence;
				case "unknown_participant": return MultiplayerCommandRejectCode.UnknownParticipant;
				case "queue_full": return MultiplayerCommandRejectCode.QueueFull;
				case "not_allowed": return MultiplayerCommandRejectCode.NotAllowed;
				case "mode_rejected": return MultiplayerCommandRejectCode.ModeRejected;
				default: return MultiplayerCommandRejectCode.None;
			}
		}
	}

	/// <summary>模式槽位定义：槽位 → 队伍/阵营/控制器。一个槽位可被一名参与者占据。</summary>
	public sealed class MultiplayerSlotDefinition
	{
		public string Id;
		public string DisplayName;
		public string TeamId;
		public string FactionId;
		public bool IsSpectator;
		public MultiplayerControllerKind Controller = MultiplayerControllerKind.Human;

		public MultiplayerSlotDefinition() { }

		public MultiplayerSlotDefinition(string theId, string theTeamId, string theFactionId, string theDisplayName = null, bool theIsSpectator = false)
		{
			this.Id = theId;
			this.TeamId = theTeamId;
			this.FactionId = theFactionId;
			this.DisplayName = theDisplayName ?? theId;
			this.IsSpectator = theIsSpectator;
			this.Controller = theIsSpectator ? MultiplayerControllerKind.Spectator : MultiplayerControllerKind.Human;
		}

		internal MultiplayerSlotDefinition Clone()
		{
			return new MultiplayerSlotDefinition
			{
				Id = this.Id, DisplayName = this.DisplayName, TeamId = this.TeamId, FactionId = this.FactionId,
				IsSpectator = this.IsSpectator, Controller = this.Controller
			};
		}
	}

	/// <summary>MOD 注册的联机模式定义（槽位/人数/命令集合/同步模型声明）。</summary>
	public sealed class MultiplayerModeDefinition
	{
		public string Id;
		public string DisplayName;
		public string Version = "1.0.0";
		public string Description;
		public int MinPlayers = 2;
		public int MaxPlayers = 2;
		public MultiplayerSlotDefinition[] Slots = new MultiplayerSlotDefinition[0];
		public string[] SupportedSyncModels = new string[] { MultiplayerSyncModels.HostOrderedReplicated };
		public bool RequiresDeterministicSimulation = true;
		/// <summary>模式声明的语义命令类型（如 "deploy"、"attack"）；未声明的类型在入口即被拒绝。</summary>
		public string[] Commands = new string[0];

		public MultiplayerSlotDefinition FindSlot(string theSlotId)
		{
			if (string.IsNullOrEmpty(theSlotId) || this.Slots == null) return null;
			for (int i = 0; i < this.Slots.Length; i++)
				if (this.Slots[i] != null && string.Equals(this.Slots[i].Id, theSlotId, StringComparison.Ordinal)) return this.Slots[i];
			return null;
		}

		public bool DeclaresCommand(string theTypeId)
		{
			if (string.IsNullOrEmpty(theTypeId) || this.Commands == null) return false;
			for (int i = 0; i < this.Commands.Length; i++)
				if (string.Equals(this.Commands[i], theTypeId, StringComparison.Ordinal)) return true;
			return false;
		}

		public bool SupportsSyncModel(string theModelId)
		{
			if (string.IsNullOrEmpty(theModelId) || this.SupportedSyncModels == null) return false;
			for (int i = 0; i < this.SupportedSyncModels.Length; i++)
				if (string.Equals(this.SupportedSyncModels[i], theModelId, StringComparison.OrdinalIgnoreCase)) return true;
			return false;
		}

		internal bool Validate(out string theError)
		{
			theError = null;
			if (string.IsNullOrWhiteSpace(this.Id)) { theError = "模式 Id 不能为空"; return false; }
			int colon = this.Id.IndexOf(':');
			if (colon <= 0 || colon >= this.Id.Length - 1) { theError = "模式 Id 必须为 <owner>:<name> 形式: " + this.Id; return false; }
			if (this.MinPlayers < 1 || this.MaxPlayers < this.MinPlayers || this.MaxPlayers > 64) { theError = "模式人数配置非法 (MinPlayers/MaxPlayers)"; return false; }
			if (this.Slots == null || this.Slots.Length < this.MaxPlayers) { theError = "槽位数量少于 MaxPlayers"; return false; }
			int humanSlots = 0;
			HashSet<string> seen = new HashSet<string>(StringComparer.Ordinal);
			for (int i = 0; i < this.Slots.Length; i++)
			{
				MultiplayerSlotDefinition s = this.Slots[i];
				if (s == null || string.IsNullOrWhiteSpace(s.Id)) { theError = "槽位 Id 为空"; return false; }
				if (!seen.Add(s.Id)) { theError = "槽位 Id 重复: " + s.Id; return false; }
				if (!s.IsSpectator && s.Controller != MultiplayerControllerKind.Spectator) humanSlots++;
			}
			if (humanSlots < this.MinPlayers) { theError = "非观战槽位数量少于 MinPlayers"; return false; }
			HashSet<string> cmds = new HashSet<string>(StringComparer.Ordinal);
			for (int i = 0; this.Commands != null && i < this.Commands.Length; i++)
			{
				if (string.IsNullOrWhiteSpace(this.Commands[i])) { theError = "命令类型 Id 为空"; return false; }
				if (!cmds.Add(this.Commands[i])) { theError = "命令类型重复: " + this.Commands[i]; return false; }
			}
			if (this.SupportedSyncModels == null || this.SupportedSyncModels.Length == 0) { theError = "未声明支持的同步模型"; return false; }
			return true;
		}

		internal JObject ToJObject()
		{
			JObject o = new JObject();
			o["id"] = this.Id;
			o["name"] = this.DisplayName ?? this.Id;
			o["version"] = this.Version ?? "0.0.0";
			o["minPlayers"] = this.MinPlayers;
			o["maxPlayers"] = this.MaxPlayers;
			o["requiresDeterministic"] = this.RequiresDeterministicSimulation;
			JArray slots = new JArray();
			for (int i = 0; this.Slots != null && i < this.Slots.Length; i++)
			{
				MultiplayerSlotDefinition s = this.Slots[i];
				if (s == null) continue;
				JObject so = new JObject();
				so["id"] = s.Id;
				so["name"] = s.DisplayName ?? s.Id;
				so["team"] = s.TeamId ?? string.Empty;
				so["faction"] = s.FactionId ?? string.Empty;
				so["spectator"] = s.IsSpectator;
				so["controller"] = s.Controller.ToWire();
				slots.Add(so);
			}
			o["slots"] = slots;
			JArray cmds = new JArray();
			for (int i = 0; this.Commands != null && i < this.Commands.Length; i++) cmds.Add(this.Commands[i]);
			o["commands"] = cmds;
			JArray sync = new JArray();
			for (int i = 0; this.SupportedSyncModels != null && i < this.SupportedSyncModels.Length; i++) sync.Add(this.SupportedSyncModels[i]);
			o["syncModels"] = sync;
			return o;
		}
	}

	public delegate bool MultiplayerCommandValidator(MultiplayerModeContext theContext, MultiplayerParticipant theParticipant, string theCommandType, string thePayloadJson, out string theReason);

	/// <summary>模式回调集合：所有决定规则的地方（命令校验/执行、tick、胜负、状态序列化与哈希）。</summary>
	public sealed class MultiplayerModeCallbacks
	{
		/// <summary>双方按同一顺序进入对局时调用（初始化模式状态；host/client 各自执行）。</summary>
		public Action<MultiplayerModeContext> OnSessionStart;
		/// <summary>每个模拟 tick 在应用该 tick 的命令后调用。</summary>
		public Action<MultiplayerModeContext, long> OnTick;
		/// <summary>按房主定序应用一条语义命令；所有端在指定 tick 前以相同顺序调用。</summary>
		public Action<MultiplayerModeContext, MultiplayerParticipant, string, string> OnCommand;
		/// <summary>房主收到命令时的前置校验（返回 false 拒绝并给出原因）；不调用则只做宿主内置校验。</summary>
		public MultiplayerCommandValidator ValidateCommand;
		/// <summary>导出模式私有状态（字符串，可为 null/空）；随快照/重同步/重连恢复。</summary>
		public Func<MultiplayerModeContext, string> CaptureState;
		/// <summary>恢复模式私有状态（由 CaptureState 产生的字符串）。</summary>
		public Action<MultiplayerModeContext, string> RestoreState;
		/// <summary>计算模式状态摘要（稳定字符串）；与宿主玩家状态/实体/随机/进度合并为状态哈希。</summary>
		public Func<MultiplayerModeContext, string> ComputeStateHash;
		/// <summary>对局结束时回调（本地视角；不得在此发起新的模拟命令）。</summary>
		public Action<MultiplayerModeContext, MultiplayerMatchResult> OnMatchEnded;
		/// <summary>收到房主广播的表现层事件（不参与模拟/哈希）。</summary>
		public Action<MultiplayerModeContext, string, string> OnEphemeralEvent;
	}

	/// <summary>参与者（玩家/观战者）。PlayerId 在会话内稳定（p1、p2…）。</summary>
	public sealed class MultiplayerParticipant
	{
		public string PlayerId = string.Empty;
		public string DisplayName = string.Empty;
		public string SlotId = string.Empty;
		public string TeamId = string.Empty;
		public string FactionId = string.Empty;
		public MultiplayerControllerKind Controller = MultiplayerControllerKind.Human;
		public bool IsHost;
		public bool Connected;
		public bool Ready;
		public bool IsLocal;
		/// <summary>是否仍是对局参与者（宽限期满后离开/被移除时为 false）。</summary>
		public bool Active = true;
		/// <summary>重连令牌（仅房主/本人客户端持有，不广播给其他参与者）。</summary>
		public string ReconnectToken = string.Empty;
		public int JoinedOrder;

		public bool IsSpectator { get { return this.Controller == MultiplayerControllerKind.Spectator; } }

		internal MultiplayerParticipant Clone(bool theIncludeSecret = false)
		{
			MultiplayerParticipant p = new MultiplayerParticipant();
			p.PlayerId = this.PlayerId; p.DisplayName = this.DisplayName; p.SlotId = this.SlotId;
			p.TeamId = this.TeamId; p.FactionId = this.FactionId; p.Controller = this.Controller;
			p.IsHost = this.IsHost; p.Connected = this.Connected; p.Ready = this.Ready; p.IsLocal = this.IsLocal;
			p.Active = this.Active; p.JoinedOrder = this.JoinedOrder;
			p.ReconnectToken = theIncludeSecret ? this.ReconnectToken : string.Empty;
			return p;
		}

		internal JObject ToLobbyJObject()
		{
			JObject o = new JObject();
			o["playerId"] = this.PlayerId;
			o["name"] = this.DisplayName;
			o["slotId"] = this.SlotId;
			o["teamId"] = this.TeamId;
			o["factionId"] = this.FactionId;
			o["controller"] = this.Controller.ToWire();
			o["isHost"] = this.IsHost;
			o["connected"] = this.Connected;
			o["ready"] = this.Ready;
			o["active"] = this.Active;
			return o;
		}

		internal static MultiplayerParticipant FromJObject(JObject theObj)
		{
			MultiplayerParticipant p = new MultiplayerParticipant();
			if (theObj == null) return p;
			p.PlayerId = MultiplayerJson.GetString(theObj, "playerId", string.Empty);
			p.DisplayName = MultiplayerJson.GetString(theObj, "name", string.Empty);
			p.SlotId = MultiplayerJson.GetString(theObj, "slotId", string.Empty);
			p.TeamId = MultiplayerJson.GetString(theObj, "teamId", string.Empty);
			p.FactionId = MultiplayerJson.GetString(theObj, "factionId", string.Empty);
			p.Controller = MultiplayerEnums.ParseController(MultiplayerJson.GetString(theObj, "controller", "human"));
			p.IsHost = MultiplayerJson.GetBool(theObj, "isHost");
			p.Connected = MultiplayerJson.GetBool(theObj, "connected", true);
			p.Ready = MultiplayerJson.GetBool(theObj, "ready");
			p.Active = MultiplayerJson.GetBool(theObj, "active", true);
			return p;
		}
	}

	/// <summary>一条语义命令（客户端本地序号 → 房主分配的全局序号与执行 tick）。</summary>
	public sealed class MultiplayerCommand
	{
		public string ParticipantId = string.Empty;
		public long ClientSeq;
		public long GlobalSeq;
		public long Tick;
		public string TypeId = string.Empty;
		public string PayloadJson = "{}";
	}

	/// <summary>命令反馈（接受/拒绝）。</summary>
	public sealed class MultiplayerCommandFeedback
	{
		public string ParticipantId = string.Empty;
		public long ClientSeq;
		public bool Accepted;
		public long GlobalSeq;
		public long ScheduledTick;
		public MultiplayerCommandRejectCode Code;
		public string Reason = string.Empty;
		public string TypeId = string.Empty;
	}

	public sealed class MultiplayerDivergenceInfo
	{
		public long Tick;
		public string ExpectedHash = string.Empty;
		public string ActualHash = string.Empty;
		public string ParticipantId = string.Empty;
		public string Detail = string.Empty;
		public bool Repaired;
	}

	public sealed class MultiplayerMatchResult
	{
		/// <summary>模式自定义结果（由模式解释，如 {"winner":"p1","scores":...}）。</summary>
		public string ResultJson = "{}";
		public long FinalTick;
		public string FinalHash = string.Empty;
		public string Reason = string.Empty;

		internal JObject ToJObject()
		{
			JObject o = new JObject();
			o["resultJson"] = this.ResultJson ?? "{}";
			o["finalTick"] = this.FinalTick;
			o["finalHash"] = this.FinalHash ?? string.Empty;
			o["reason"] = this.Reason ?? string.Empty;
			return o;
		}

		internal static MultiplayerMatchResult FromJObject(JObject theObj)
		{
			if (theObj == null) return null;
			MultiplayerMatchResult r = new MultiplayerMatchResult();
			r.ResultJson = MultiplayerJson.GetString(theObj, "resultJson", "{}");
			r.FinalTick = MultiplayerJson.GetLong(theObj, "finalTick", 0);
			r.FinalHash = MultiplayerJson.GetString(theObj, "finalHash", string.Empty);
			r.Reason = MultiplayerJson.GetString(theObj, "reason", string.Empty);
			return r;
		}

		internal MultiplayerMatchResult Clone()
		{
			return new MultiplayerMatchResult { ResultJson = this.ResultJson, FinalTick = this.FinalTick, FinalHash = this.FinalHash, Reason = this.Reason };
		}
	}

	/// <summary>会话配置（房主与客户端共用；客户端忽略种子/监听相关字段）。</summary>
	public sealed class MultiplayerSessionConfig
	{
		public string DisplayName = "Player";
		public string ModeId = string.Empty;
		/// <summary>期望槽位；为空时自动分配第一个空闲非观战槽位。</summary>
		public string PreferredSlot = string.Empty;
		public string TransportId = "loopback";
		public string Address = "127.0.0.1";
		/// <summary>房主：监听端口（0=自动）；客户端：连接端口。</summary>
		public int Port;
		public string Channel = "default";
		public string SyncModelId = MultiplayerSyncModels.HostOrderedReplicated;
		/// <summary>固定模拟频率（tick/秒）；模拟仅由 tick 推进，与帧率无关。</summary>
		public int TickRate = 50;
		/// <summary>命令提前量：房主把命令安排到 CurrentTick + InputDelayTicks。</summary>
		public int InputDelayTicks = 2;
		/// <summary>每隔多少 tick 计算并校验状态哈希（&lt;=0 使用默认 10）。</summary>
		public int HashIntervalTicks = 10;
		/// <summary>房主会话种子；0 表示开局时随机生成（非模拟用途）。</summary>
		public long SessionSeed;
		/// <summary>客户端断线后房主保留槽位的宽限毫秒数。</summary>
		public int ReconnectGraceMs = 15000;
		/// <summary>对端心跳超时毫秒数（&lt;=0 关闭心跳超时）。</summary>
		public int PeerTimeoutMs = 15000;
		public int HeartbeatIntervalMs = 1000;
		public int MaxCommandPayloadBytes = MultiplayerProtocol.DefaultMaxCommandPayloadBytes;
		/// <summary>每名玩家每秒命令数上限（令牌桶容量/回填率）。</summary>
		public int CommandsPerSecond = 30;
		public int ConnectTimeoutMs = 5000;
		/// <summary>单个 TickBatch 最多命令数（达到上限后新命令在下一个 tick 排队前先被拒绝）。</summary>
		public int MaxCommandsPerBatch = MultiplayerProtocol.MaxCommandsPerBatch;
		/// <summary>客户端断线后由 Update() 自动尝试重连。</summary>
		public bool AutoReconnect;
		/// <summary>对局进行中（Running/Paused/Frozen）是否允许新玩家从空闲槽位中途加入；加入后由房主下发重同步快照作为初始状态（适用于锁步模型）。</summary>
		public bool AllowMidGameJoin;

		public MultiplayerSessionConfig Clone()
		{
			return (MultiplayerSessionConfig)this.MemberwiseClone();
		}

		internal MultiplayerEndpointOptions ToEndpointOptions()
		{
			return new MultiplayerEndpointOptions
			{
				Address = this.Address,
				Port = this.Port,
				Channel = this.Channel,
				ConnectTimeoutMs = this.ConnectTimeoutMs,
				MaxFrameBytes = MultiplayerProtocol.MaxPayloadBytes
			};
		}
	}

	public sealed class MultiplayerLobbyParticipantInfo
	{
		public string PlayerId = string.Empty;
		public string DisplayName = string.Empty;
		public string SlotId = string.Empty;
		public string TeamId = string.Empty;
		public string FactionId = string.Empty;
		public MultiplayerControllerKind Controller;
		public bool IsHost;
		public bool Connected;
		public bool Ready;
		public bool IsLocal;
	}
}
