// ============================================================================
// 联机框架：模式运行时上下文（ModMultiplayer SDK 传给模式回调的宿主能力）。
// 提供共享状态容器（每玩家 KV / 实体与敌我关系 / 确定性随机）、参与者列表、本地视角与结束/表现事件入口。
// 模式不直接触碰网络/会话内部字段。
// ============================================================================
using System;
using System.Collections.Generic;

namespace Lawn.Modding
{
	public sealed class MultiplayerModeContext
	{
		private readonly MultiplayerSession mSession;

		internal MultiplayerModeContext(MultiplayerSession theSession) { this.mSession = theSession; }

		public MultiplayerSession Session { get { return this.mSession; } }
		public string ModeId { get { return this.mSession.Mode != null ? this.mSession.Mode.Id : string.Empty; } }
		public string ModeVersion { get { return this.mSession.Mode != null ? this.mSession.Mode.Version : string.Empty; } }
		public long Tick
		{
			get { return this.mSession.CurrentTick; }
			internal set { this.mSession.SetTickFromContext(value); }
		}
		public long Seed { get { return this.mSession.Seed; } }
		public bool IsHost { get { return this.mSession.IsHost; } }
		public MultiplayerParticipant LocalPlayer { get { return this.mSession.LocalParticipant; } }
		public MultiplayerParticipant[] Participants { get { return this.mSession.Participants; } }
		public MultiplayerPlayerStateStore Players { get { return this.mSession.MatchState.Players; } }
		public MultiplayerEntityStore Entities { get { return this.mSession.MatchState.Entities; } }
		public MultiplayerRng Rng { get { return this.mSession.MatchState.Rng; } }

		public MultiplayerPlayerState GetPlayer(string thePlayerId) { return this.mSession.MatchState.Players.Get(thePlayerId); }
		public MultiplayerPlayerState LocalState
		{
			get
			{
				MultiplayerParticipant local = this.mSession.LocalParticipant;
				return this.mSession.MatchState.Players.Get(local != null ? local.PlayerId : string.Empty);
			}
		}

		public MultiplayerParticipant FindParticipant(string thePlayerId)
		{
			return this.mSession.FindParticipantInternal(thePlayerId);
		}

		/// <summary>以模式自定义结果结束对局（结果 JSON 由模式解释）。房主在 tick 内调用最可靠；客户端调用由房主权威结果覆盖。</summary>
		public void EndMatch(string theResultJson) { this.mSession.ContextEndMatch(theResultJson ?? "{}"); }

		/// <summary>发送表现层事件（不参与模拟/哈希）；仅房主调用有效，经会话广播给所有端。</summary>
		public void SendEvent(string theTypeId, string thePayloadJson) { this.mSession.ContextSendEvent(theTypeId, thePayloadJson); }
	}
}
