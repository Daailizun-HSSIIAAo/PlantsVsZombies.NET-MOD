// ============================================================================
// 联机框架：协议标识、信封编解码、帧格式与通用 JSON 辅助。
// * 协议标识 pvz-mp/1；所有消息为 UTF-8 JSON 信封 { v, type, seq, body }。
// * 限制：单帧最大字节数、JSON 最大深度、严格 UTF-8；超限/畸形包一律拒绝并给出原因。
// * 帧格式（传输层）：4 字节大端无符号长度 + 负载字节。
// ============================================================================
using System;
using System.IO;
using System.Security.Cryptography;
using System.Text;
using Newtonsoft.Json;
using Newtonsoft.Json.Linq;

namespace Lawn.Modding
{
	public static class MultiplayerProtocol
	{
		public const string ProtocolId = "pvz-mp/1";
		public const string GameVersion = "3.0.0";
		public const int EnvelopeVersion = 1;
		/// <summary>单帧负载（编码后的信封）最大字节数。超过直接按超限拒绝。</summary>
		public const int MaxPayloadBytes = 2 * 1024 * 1024;
		/// <summary>JSON 最大嵌套深度（信封 body 内的深度）。</summary>
		public const int MaxJsonDepth = 24;
		/// <summary>协议默认命令载荷上限（字节）；会话配置可再收紧。</summary>
		public const int DefaultMaxCommandPayloadBytes = 2048;
		/// <summary>单个 TickBatch 最多携带命令条数。</summary>
		public const int MaxCommandsPerBatch = 64;
		/// <summary>单个 TickBatch 的命令载荷累计字节上限（保证整帧不超过 MaxPayloadBytes）。</summary>
		public const int MaxBatchPayloadBytes = 64 * 1024;
		// 真实 Board 联机（HostAuthoritative）会在快照 ModeState 中内嵌原生 Board 存档（Base64）；
		// 完整棋盘+波次表+实体状态可能超过旧 200KB 上限，这里放宽到 1MB/2MB。
		public const int MaxSnapshotBytes = 1024 * 1024;
		public const int FrameHeaderBytes = 4;

		public static readonly UTF8Encoding StrictUtf8 = new UTF8Encoding(false, true);

		public static string Sha256Hex(byte[] theBytes)
		{
			if (theBytes == null) theBytes = new byte[0];
			using (SHA256 sha = SHA256.Create())
			{
				byte[] hash = sha.ComputeHash(theBytes);
				StringBuilder sb = new StringBuilder(hash.Length * 2);
				for (int i = 0; i < hash.Length; i++) sb.Append(hash[i].ToString("x2"));
				return sb.ToString();
			}
		}

		public static string Sha256Hex(string theText)
		{
			return Sha256Hex(StrictUtf8.GetBytes(theText ?? string.Empty));
		}

		/// <summary>把负载字节加上 4 字节大端长度前缀（测试/独立通道用）。</summary>
		public static byte[] EncodeFrame(byte[] thePayload)
		{
			int length = thePayload != null ? thePayload.Length : 0;
			byte[] result = new byte[FrameHeaderBytes + length];
			result[0] = (byte)((length >> 24) & 0xFF);
			result[1] = (byte)((length >> 16) & 0xFF);
			result[2] = (byte)((length >> 8) & 0xFF);
			result[3] = (byte)(length & 0xFF);
			if (length > 0) Buffer.BlockCopy(thePayload, 0, result, FrameHeaderBytes, length);
			return result;
		}

		/// <summary>从流读取一帧（阻塞）；EOF/超限/非法长度返回 null 并给出原因。</summary>
		public static byte[] ReadFrame(Stream theStream, int theMaxBytes, out string theError)
		{
			theError = null;
			byte[] header = new byte[FrameHeaderBytes];
			int read = ReadExact(theStream, header, 0, FrameHeaderBytes);
			if (read == 0) { theError = "eof"; return null; }
			if (read < FrameHeaderBytes) { theError = "truncated_header"; return null; }
			long length = ((long)header[0] << 24) | ((long)header[1] << 16) | ((long)header[2] << 8) | header[3];
			if (length <= 0 || length > theMaxBytes) { theError = "invalid_length:" + length; return null; }
			byte[] payload = new byte[(int)length];
			int got = ReadExact(theStream, payload, 0, (int)length);
			if (got < length) { theError = "truncated_payload"; return null; }
			return payload;
		}

		private static int ReadExact(Stream theStream, byte[] theBuffer, int theOffset, int theCount)
		{
			int total = 0;
			while (total < theCount)
			{
				int n;
				try { n = theStream.Read(theBuffer, theOffset + total, theCount - total); }
				catch { return total; }
				if (n <= 0) break;
				total += n;
			}
			return total;
		}

		internal static string Truncate(string theText, int theMax)
		{
			if (string.IsNullOrEmpty(theText)) return string.Empty;
			if (theText.Length <= theMax) return theText;
			return theText.Substring(0, Math.Max(0, theMax - 1)) + "…";
		}
	}

	/// <summary>联机消息类型（线上名称稳定）。</summary>
	public static class MultiplayerMessageTypes
	{
		public const string Hello = "hello";
		public const string HelloAck = "hello_ack";
		public const string Reject = "reject";
		public const string LobbyState = "lobby_state";
		public const string JoinSlot = "join_slot";
		public const string Ready = "ready";
		public const string Leave = "leave";
		public const string StartMatch = "start_match";
		public const string ClientLoaded = "client_loaded";
		public const string StartRunning = "start_running";
		public const string Command = "command";
		public const string CommandAccepted = "command_accepted";
		public const string CommandRejected = "command_rejected";
		/// <summary>房主在命令执行后回报模式层的结果（如棋盘应用失败），广播给所有端。</summary>
		public const string CommandResult = "command_result";
		public const string TickBatch = "tick_batch";
		public const string Pause = "pause";
		public const string Resume = "resume";
		public const string RequestResync = "request_resync";
		public const string Resync = "resync";
		public const string ResyncAck = "resync_ack";
		public const string Event = "event";
		/// <summary>表现层存在感（指针/手持卡/预览），不参与模拟与哈希；房主中继。</summary>
		public const string Presence = "presence";
		public const string MatchEnded = "match_ended";
		public const string Heartbeat = "heartbeat";
		public const string Disconnect = "disconnect";

		private static readonly string[] sAll = new string[]
		{
			Hello, HelloAck, Reject, LobbyState, JoinSlot, Ready, Leave, StartMatch, ClientLoaded, StartRunning,
			Command, CommandAccepted, CommandRejected, CommandResult, TickBatch, Pause, Resume, RequestResync, Resync, ResyncAck,
			Event, Presence, MatchEnded, Heartbeat, Disconnect
		};

		public static string[] All { get { return (string[])sAll.Clone(); } }

		public static bool IsKnown(string theType)
		{
			if (string.IsNullOrEmpty(theType)) return false;
			for (int i = 0; i < sAll.Length; i++) if (string.Equals(sAll[i], theType, StringComparison.Ordinal)) return true;
			return false;
		}
	}

	/// <summary>握手/房间拒绝码（稳定英文，附可读中文原因）。</summary>
	public static class MultiplayerRejectCodes
	{
		public const string ProtocolMismatch = "protocol_mismatch";
		public const string ModeNotFound = "mode_not_found";
		public const string ModeVersionMismatch = "mode_version_mismatch";
		public const string ContentMismatch = "content_mismatch";
		public const string RoomFull = "room_full";
		public const string AlreadyStarted = "already_started";
		public const string InvalidReconnect = "invalid_reconnect";
		public const string BadRequest = "bad_request";
		public const string Kicked = "kicked";
		public const string RateLimited = "rate_limited";
		public const string SyncModelUnsupported = "sync_model_unsupported";
		public const string NotEnoughPlayers = "not_enough_players";
		public const string PlayersNotReady = "players_not_ready";
		public const string Unauthorized = "unauthorized";
		public const string InvalidPayload = "invalid_payload";
		public const string UnknownCommand = "unknown_command";
		public const string Spectator = "spectator";
		public const string SessionNotRunning = "session_not_running";
		public const string Paused = "paused";
		public const string StaleSequence = "stale_sequence";
		public const string CommandQueueFull = "command_queue_full";
		public const string PayloadTooLarge = "payload_too_large";
		public const string InvalidState = "invalid_state";
		public const string ProtocolError = "protocol_error";
		public const string SessionClosed = "session_closed";
	}

	/// <summary>JSON 辅助：统一深度限制与严格 UTF-8。</summary>
	public static class MultiplayerJson
	{
		public static string Serialize(JToken theToken)
		{
			if (theToken == null) return "null";
			using (StringWriter sw = new StringWriter(System.Globalization.CultureInfo.InvariantCulture))
			using (JsonTextWriter writer = new JsonTextWriter(sw))
			{
				writer.Formatting = Formatting.None;
				theToken.WriteTo(writer);
				return sw.ToString();
			}
		}

		public static bool TryParse(string theJson, int theMaxBytes, int theMaxDepth, out JToken theToken, out string theError)
		{
			theToken = null;
			theError = null;
			if (theJson == null) { theError = "empty"; return false; }
			int byteCount = MultiplayerProtocol.StrictUtf8.GetByteCount(theJson);
			if (byteCount > theMaxBytes) { theError = "too_large(" + byteCount + ">" + theMaxBytes + ")"; return false; }
			try
			{
				using (StringReader sr = new StringReader(theJson))
				using (JsonTextReader reader = new JsonTextReader(sr))
				{
					reader.DateParseHandling = DateParseHandling.None;
					reader.FloatParseHandling = FloatParseHandling.Decimal;
					reader.MaxDepth = Math.Max(1, theMaxDepth);
					theToken = JToken.ReadFrom(reader);
					// 确认没有尾随内容
					if (reader.Read())
					{
						theError = "trailing_content";
						theToken = null;
						return false;
					}
				}
				return true;
			}
			catch (Exception ex)
			{
				theError = "json_error:" + ex.Message;
				theToken = null;
				return false;
			}
		}

		public static bool TryParseBytes(byte[] theBytes, int theMaxBytes, int theMaxDepth, out JToken theToken, out string theError)
		{
			theToken = null;
			theError = null;
			if (theBytes == null) { theError = "empty"; return false; }
			if (theBytes.Length > theMaxBytes) { theError = "too_large(" + theBytes.Length + ">" + theMaxBytes + ")"; return false; }
			string json;
			try { json = MultiplayerProtocol.StrictUtf8.GetString(theBytes); }
			catch { theError = "invalid_utf8"; return false; }
			return TryParse(json, theMaxBytes, theMaxDepth, out theToken, out theError);
		}

		public static string GetString(JObject theObj, string theKey, string theDefault = null)
		{
			if (theObj == null) return theDefault;
			JToken t = theObj[theKey];
			if (t == null || t.Type == JTokenType.Null) return theDefault;
			if (t.Type == JTokenType.String) return (string)t;
			if (t.Type == JTokenType.Integer || t.Type == JTokenType.Float || t.Type == JTokenType.Boolean) return t.ToString();
			return theDefault;
		}

		public static int GetInt(JObject theObj, string theKey, int theDefault = 0)
		{
			if (theObj == null) return theDefault;
			JToken t = theObj[theKey];
			if (t == null || (t.Type != JTokenType.Integer && t.Type != JTokenType.Float)) return theDefault;
			try { return t.Value<int>(); } catch { return theDefault; }
		}

		public static long GetLong(JObject theObj, string theKey, long theDefault = 0)
		{
			if (theObj == null) return theDefault;
			JToken t = theObj[theKey];
			if (t == null || (t.Type != JTokenType.Integer && t.Type != JTokenType.Float)) return theDefault;
			try { return t.Value<long>(); } catch { return theDefault; }
		}

		public static bool GetBool(JObject theObj, string theKey, bool theDefault = false)
		{
			if (theObj == null) return theDefault;
			JToken t = theObj[theKey];
			if (t == null) return theDefault;
			if (t.Type == JTokenType.Boolean) return (bool)t;
			return theDefault;
		}

		public static JObject GetObject(JObject theObj, string theKey)
		{
			if (theObj == null) return null;
			return theObj[theKey] as JObject;
		}

		public static JArray GetArray(JObject theObj, string theKey)
		{
			if (theObj == null) return null;
			return theObj[theKey] as JArray;
		}
	}

	/// <summary>联机协议信封：{ v, type, seq, body }。</summary>
	public sealed class MultiplayerEnvelope
	{
		public int Version = MultiplayerProtocol.EnvelopeVersion;
		public string Type;
		public long Seq;
		public JObject Body = new JObject();

		public MultiplayerEnvelope() { }

		public MultiplayerEnvelope(string theType, JObject theBody = null, long theSeq = 0)
		{
			this.Type = theType;
			this.Body = theBody ?? new JObject();
			this.Seq = theSeq;
		}

		public string ToJson()
		{
			JObject root = new JObject();
			root["v"] = this.Version;
			root["type"] = this.Type ?? string.Empty;
			root["seq"] = this.Seq;
			root["body"] = this.Body ?? new JObject();
			return MultiplayerJson.Serialize(root);
		}

		public byte[] ToBytes()
		{
			return MultiplayerProtocol.StrictUtf8.GetBytes(this.ToJson());
		}

		public static bool TryFromJson(string theJson, out MultiplayerEnvelope theEnvelope, out string theError)
		{
			theEnvelope = null;
			theError = null;
			JToken token;
			if (!MultiplayerJson.TryParse(theJson, MultiplayerProtocol.MaxPayloadBytes, MultiplayerProtocol.MaxJsonDepth, out token, out theError)) return false;
			return FromToken(token, out theEnvelope, out theError);
		}

		public static bool TryFromBytes(byte[] theBytes, out MultiplayerEnvelope theEnvelope, out string theError)
		{
			theEnvelope = null;
			theError = null;
			JToken token;
			if (!MultiplayerJson.TryParseBytes(theBytes, MultiplayerProtocol.MaxPayloadBytes, MultiplayerProtocol.MaxJsonDepth, out token, out theError)) return false;
			return FromToken(token, out theEnvelope, out theError);
		}

		private static bool FromToken(JToken theToken, out MultiplayerEnvelope theEnvelope, out string theError)
		{
			theEnvelope = null;
			theError = null;
			JObject root = theToken as JObject;
			if (root == null) { theError = "envelope_not_object"; return false; }
			int version = MultiplayerJson.GetInt(root, "v", -1);
			if (version != MultiplayerProtocol.EnvelopeVersion) { theError = "envelope_version:" + version; return false; }
			string type = MultiplayerJson.GetString(root, "type", null);
			if (!MultiplayerMessageTypes.IsKnown(type)) { theError = "unknown_type:" + (type ?? "<null>"); return false; }
			long seq = MultiplayerJson.GetLong(root, "seq", 0);
			JObject body = MultiplayerJson.GetObject(root, "body");
			if (body == null) { theError = "missing_body"; return false; }
			MultiplayerEnvelope env = new MultiplayerEnvelope();
			env.Version = version;
			env.Type = type;
			env.Seq = seq;
			env.Body = body;
			theEnvelope = env;
			return true;
		}
	}
}
