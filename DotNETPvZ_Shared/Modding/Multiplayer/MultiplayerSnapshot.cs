// ============================================================================
// 联机框架：会话状态线名与快照（重同步/重连/重放诊断）。
// 快照包含：tick、种子、会话状态、共享匹配状态（玩家 KV/实体/随机）与模式私有状态；校验和防篡改。
// ============================================================================
using System;
using Newtonsoft.Json.Linq;

namespace Lawn.Modding
{
	public static class MultiplayerStateWire
	{
		public static string ToWire(MultiplayerSessionState theState)
		{
			switch (theState)
			{
				case MultiplayerSessionState.Created: return "created";
				case MultiplayerSessionState.Lobby: return "lobby";
				case MultiplayerSessionState.Loading: return "loading";
				case MultiplayerSessionState.Running: return "running";
				case MultiplayerSessionState.Paused: return "paused";
				case MultiplayerSessionState.Frozen: return "frozen";
				case MultiplayerSessionState.Disconnected: return "disconnected";
				case MultiplayerSessionState.Ended: return "ended";
				case MultiplayerSessionState.Closed: return "closed";
				default: return "unknown";
			}
		}

		public static MultiplayerSessionState Parse(string theWire, MultiplayerSessionState theDefault = MultiplayerSessionState.Created)
		{
			if (string.IsNullOrEmpty(theWire)) return theDefault;
			switch (theWire.Trim().ToLowerInvariant())
			{
				case "created": return MultiplayerSessionState.Created;
				case "lobby": return MultiplayerSessionState.Lobby;
				case "loading": return MultiplayerSessionState.Loading;
				case "running": return MultiplayerSessionState.Running;
				case "paused": return MultiplayerSessionState.Paused;
				case "frozen": return MultiplayerSessionState.Frozen;
				case "disconnected": return MultiplayerSessionState.Disconnected;
				case "ended": return MultiplayerSessionState.Ended;
				case "closed": return MultiplayerSessionState.Closed;
				default: return theDefault;
			}
		}
	}

	public sealed class MultiplayerSnapshot
	{
		public const int CurrentVersion = 1;
		public int Version = CurrentVersion;
		public long Tick;
		public long Seed;
		public string State = "running";
		public JObject MatchState;
		public string ModeState = string.Empty;
		public string Hash = string.Empty;
		public MultiplayerMatchResult Result;

		public string ToJson()
		{
			JObject o = new JObject();
			o["v"] = this.Version;
			o["tick"] = this.Tick;
			o["seed"] = this.Seed;
			o["state"] = this.State ?? string.Empty;
			o["hash"] = this.Hash ?? string.Empty;
			o["modeState"] = this.ModeState ?? string.Empty;
			o["matchState"] = this.MatchState ?? new JObject();
			if (this.Result != null) o["result"] = this.Result.ToJObject();
			return MultiplayerJson.Serialize(o);
		}

		public static bool TryParse(string theJson, out MultiplayerSnapshot theSnapshot, out string theError)
		{
			theSnapshot = null;
			theError = null;
			JToken token;
			if (!MultiplayerJson.TryParse(theJson, MultiplayerProtocol.MaxSnapshotBytes, 64, out token, out theError)) return false;
			JObject root = token as JObject;
			if (root == null) { theError = "snapshot_not_object"; return false; }
			int version = MultiplayerJson.GetInt(root, "v", -1);
			if (version != CurrentVersion) { theError = "snapshot_version:" + version; return false; }
			MultiplayerSnapshot s = new MultiplayerSnapshot();
			s.Version = version;
			s.Tick = MultiplayerJson.GetLong(root, "tick", -1);
			if (s.Tick < 0) { theError = "snapshot_tick_invalid"; return false; }
			s.Seed = MultiplayerJson.GetLong(root, "seed", 0);
			s.State = MultiplayerJson.GetString(root, "state", "running");
			s.Hash = MultiplayerJson.GetString(root, "hash", string.Empty);
			s.ModeState = MultiplayerJson.GetString(root, "modeState", string.Empty) ?? string.Empty;
			s.MatchState = MultiplayerJson.GetObject(root, "matchState");
			if (s.MatchState == null) { theError = "snapshot_match_state_missing"; return false; }
			JObject result = MultiplayerJson.GetObject(root, "result");
			if (result != null) s.Result = MultiplayerMatchResult.FromJObject(result);
			theSnapshot = s;
			return true;
		}
	}
}
