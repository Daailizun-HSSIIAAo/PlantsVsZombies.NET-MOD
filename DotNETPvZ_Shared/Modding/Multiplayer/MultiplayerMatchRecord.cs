// ============================================================================
// 联机框架：比赛记录与回放诊断。
// 记录：协议/游戏版本、模式、内容指纹、种子、参与者、按 tick+全局序号排序的命令、状态哈希时间线、结果。
// 回放：按记录重放同一命令序列并逐步比对哈希，用于验证确定性、定位分歧/缺/多命令。
// ============================================================================
using System;
using System.Collections.Generic;
using System.IO;
using Newtonsoft.Json.Linq;

namespace Lawn.Modding
{
	public sealed class MultiplayerRecordedCommand
	{
		public long Tick;
		public long GlobalSeq;
		public string ParticipantId = string.Empty;
		public string TypeId = string.Empty;
		public string PayloadJson = "{}";

		internal JObject ToJObject()
		{
			JObject o = new JObject();
			o["tick"] = this.Tick;
			o["g"] = this.GlobalSeq;
			o["p"] = this.ParticipantId ?? string.Empty;
			o["type"] = this.TypeId ?? string.Empty;
			o["payload"] = this.PayloadJson ?? "{}";
			return o;
		}

		internal static MultiplayerRecordedCommand FromJObject(JObject theObj)
		{
			if (theObj == null) return null;
			return new MultiplayerRecordedCommand
			{
				Tick = MultiplayerJson.GetLong(theObj, "tick", 0),
				GlobalSeq = MultiplayerJson.GetLong(theObj, "g", 0),
				ParticipantId = MultiplayerJson.GetString(theObj, "p", string.Empty),
				TypeId = MultiplayerJson.GetString(theObj, "type", string.Empty),
				PayloadJson = MultiplayerJson.GetString(theObj, "payload", "{}")
			};
		}
	}

	public sealed class MultiplayerRecordedHash
	{
		public long Tick;
		public string Hash = string.Empty;

		internal JObject ToJObject()
		{
			JObject o = new JObject();
			o["tick"] = this.Tick;
			o["hash"] = this.Hash ?? string.Empty;
			return o;
		}

		internal static MultiplayerRecordedHash FromJObject(JObject theObj)
		{
			if (theObj == null) return null;
			return new MultiplayerRecordedHash { Tick = MultiplayerJson.GetLong(theObj, "tick", 0), Hash = MultiplayerJson.GetString(theObj, "hash", string.Empty) };
		}
	}

	public sealed class MultiplayerReplayReport
	{
		public bool Success;
		public string Error = string.Empty;
		public long FirstMismatchTick = -1;
		public string ExpectedFinalHash = string.Empty;
		public string ActualFinalHash = string.Empty;
		public long ReplayedTicks;
		public int CommandCount;
		public string ComputedResultJson = string.Empty;
		public string ExpectedResultJson = string.Empty;
	}

	public sealed class MultiplayerMatchRecord
	{
		public const int CurrentVersion = 1;
		private const int MaxRecordBytes = 8 * 1024 * 1024;

		public int Version = CurrentVersion;
		public string Protocol = MultiplayerProtocol.ProtocolId;
		public string GameVersion = MultiplayerProtocol.GameVersion;
		public string ModeId = string.Empty;
		public string ModeVersion = string.Empty;
		public string ContentDigest = string.Empty;
		public string SyncModel = MultiplayerSyncModels.HostOrderedReplicated;
		public long Seed;
		public int TickRate = 50;
		public int InputDelayTicks = 2;
		public int HashIntervalTicks = 10;
		public string CreatedUtc = string.Empty;
		public List<MultiplayerParticipant> Participants = new List<MultiplayerParticipant>();
		public List<MultiplayerRecordedCommand> Commands = new List<MultiplayerRecordedCommand>();
		public List<MultiplayerRecordedHash> Hashes = new List<MultiplayerRecordedHash>();
		public MultiplayerMatchResult Result;

		public string ToJson()
		{
			JObject o = new JObject();
			o["v"] = this.Version;
			o["protocol"] = this.Protocol ?? string.Empty;
			o["gameVersion"] = this.GameVersion ?? string.Empty;
			o["modeId"] = this.ModeId ?? string.Empty;
			o["modeVersion"] = this.ModeVersion ?? string.Empty;
			o["contentDigest"] = this.ContentDigest ?? string.Empty;
			o["syncModel"] = this.SyncModel ?? string.Empty;
			o["seed"] = this.Seed;
			o["tickRate"] = this.TickRate;
			o["inputDelay"] = this.InputDelayTicks;
			o["hashInterval"] = this.HashIntervalTicks;
			o["createdUtc"] = this.CreatedUtc ?? string.Empty;
			JArray ps = new JArray();
			for (int i = 0; i < this.Participants.Count; i++)
			{
				MultiplayerParticipant p = this.Participants[i];
				if (p == null) continue;
				JObject po = p.ToLobbyJObject();
				po["joinedOrder"] = p.JoinedOrder;
				ps.Add(po);
			}
			o["participants"] = ps;
			JArray cs = new JArray();
			for (int i = 0; i < this.Commands.Count; i++) cs.Add(this.Commands[i].ToJObject());
			o["commands"] = cs;
			JArray hs = new JArray();
			for (int i = 0; i < this.Hashes.Count; i++) hs.Add(this.Hashes[i].ToJObject());
			o["hashes"] = hs;
			if (this.Result != null) o["result"] = this.Result.ToJObject();
			return MultiplayerJson.Serialize(o);
		}

		public static bool TryParse(string theJson, out MultiplayerMatchRecord theRecord, out string theError)
		{
			theRecord = null;
			theError = null;
			JToken token;
			if (!MultiplayerJson.TryParse(theJson, MaxRecordBytes, 32, out token, out theError)) return false;
			JObject root = token as JObject;
			if (root == null) { theError = "record_not_object"; return false; }
			int version = MultiplayerJson.GetInt(root, "v", -1);
			if (version != CurrentVersion) { theError = "record_version:" + version; return false; }
			MultiplayerMatchRecord r = new MultiplayerMatchRecord();
			r.Version = version;
			r.Protocol = MultiplayerJson.GetString(root, "protocol", string.Empty);
			r.GameVersion = MultiplayerJson.GetString(root, "gameVersion", string.Empty);
			r.ModeId = MultiplayerJson.GetString(root, "modeId", string.Empty);
			r.ModeVersion = MultiplayerJson.GetString(root, "modeVersion", string.Empty);
			r.ContentDigest = MultiplayerJson.GetString(root, "contentDigest", string.Empty);
			r.SyncModel = MultiplayerJson.GetString(root, "syncModel", MultiplayerSyncModels.HostOrderedReplicated);
			r.Seed = MultiplayerJson.GetLong(root, "seed", 0);
			r.TickRate = Math.Max(1, MultiplayerJson.GetInt(root, "tickRate", 50));
			r.InputDelayTicks = Math.Max(1, MultiplayerJson.GetInt(root, "inputDelay", 2));
			r.HashIntervalTicks = Math.Max(1, MultiplayerJson.GetInt(root, "hashInterval", 10));
			r.CreatedUtc = MultiplayerJson.GetString(root, "createdUtc", string.Empty);
			JArray ps = MultiplayerJson.GetArray(root, "participants");
			if (ps != null)
			{
				for (int i = 0; i < ps.Count; i++)
				{
					MultiplayerParticipant p = MultiplayerParticipant.FromJObject(ps[i] as JObject);
					if (p == null) continue;
					p.JoinedOrder = MultiplayerJson.GetInt(ps[i] as JObject, "joinedOrder", i);
					r.Participants.Add(p);
				}
			}
			JArray cs = MultiplayerJson.GetArray(root, "commands");
			if (cs != null)
			{
				for (int i = 0; i < cs.Count; i++)
				{
					MultiplayerRecordedCommand c = MultiplayerRecordedCommand.FromJObject(cs[i] as JObject);
					if (c != null) r.Commands.Add(c);
				}
			}
			JArray hs = MultiplayerJson.GetArray(root, "hashes");
			if (hs != null)
			{
				for (int i = 0; i < hs.Count; i++)
				{
					MultiplayerRecordedHash h = MultiplayerRecordedHash.FromJObject(hs[i] as JObject);
					if (h != null) r.Hashes.Add(h);
				}
			}
			JObject res = MultiplayerJson.GetObject(root, "result");
			if (res != null) r.Result = MultiplayerMatchResult.FromJObject(res);
			theRecord = r;
			return true;
		}

		public bool Save(string thePath, out string theError)
		{
			theError = null;
			try
			{
				string dir = Path.GetDirectoryName(thePath);
				if (!string.IsNullOrEmpty(dir)) Directory.CreateDirectory(dir);
				File.WriteAllText(thePath, this.ToJson(), new System.Text.UTF8Encoding(false));
				return true;
			}
			catch (Exception ex) { theError = ex.Message; return false; }
		}

		public static MultiplayerMatchRecord Load(string thePath, out string theError)
		{
			theError = null;
			try
			{
				if (!File.Exists(thePath)) { theError = "记录文件不存在: " + thePath; return null; }
				string json = File.ReadAllText(thePath, System.Text.Encoding.UTF8);
				MultiplayerMatchRecord r;
				if (!TryParse(json, out r, out theError)) return null;
				return r;
			}
			catch (Exception ex) { theError = ex.Message; return null; }
		}

		/// <summary>按 tick 升序、同 tick 内按全局序号升序排序（规范顺序）。</summary>
		internal void SortCommands()
		{
			this.Commands.Sort(delegate(MultiplayerRecordedCommand a, MultiplayerRecordedCommand b)
			{
				int c = a.Tick.CompareTo(b.Tick);
				return c != 0 ? c : a.GlobalSeq.CompareTo(b.GlobalSeq);
			});
			this.Hashes.Sort(delegate(MultiplayerRecordedHash a, MultiplayerRecordedHash b) { return a.Tick.CompareTo(b.Tick); });
		}
	}
}
