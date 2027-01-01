// ============================================================================
// 联机框架 SDK 门面（ModMultiplayer）与模式注册表（MultiplayerRegistry）。
// * MOD 通过 ModMultiplayer.RegisterMode/RegisterTransport/RegisterSyncModel 扩展；
//   owner 由调用程序集/上下文解析，模式/传输/同步模型 Id 必须属于自身命名空间。
// * StartHost/Connect 创建会话（归属调用 MOD，卸载/热重载时自动关闭并清理）。
// ============================================================================
using System;
using System.Collections.Generic;

namespace Lawn.Modding
{
	internal sealed class MultiplayerModeEntry
	{
		public string Id;
		public string OwnerId;
		public MultiplayerModeDefinition Definition;
		public MultiplayerModeCallbacks Callbacks;
	}

	internal static class MultiplayerRegistry
	{
		private static readonly object sLock = new object();
		private static readonly Dictionary<string, MultiplayerModeEntry> sModes = new Dictionary<string, MultiplayerModeEntry>(StringComparer.OrdinalIgnoreCase);
		private static readonly List<WeakReference<MultiplayerSession>> sSessions = new List<WeakReference<MultiplayerSession>>();

		internal static bool RegisterMode(string theOwnerId, MultiplayerModeDefinition theDefinition, MultiplayerModeCallbacks theCallbacks, out string theError)
		{
			theError = null;
			if (theDefinition == null) { theError = "模式定义为空"; return false; }
			if (theCallbacks == null) { theError = "模式回调为空"; return false; }
			if (!theDefinition.Validate(out theError)) return false;
			string prefix = theDefinition.Id.Substring(0, theDefinition.Id.IndexOf(':'));
			if (!string.Equals(prefix, theOwnerId, StringComparison.OrdinalIgnoreCase))
			{
				theError = "模式 Id 命名空间不属于当前 MOD: " + theDefinition.Id + " (owner=" + theOwnerId + ")";
				return false;
			}
			lock (sLock)
			{
				MultiplayerModeEntry existing;
				if (sModes.TryGetValue(theDefinition.Id, out existing) && existing != null && !string.Equals(existing.OwnerId, theOwnerId, StringComparison.OrdinalIgnoreCase))
				{
					theError = "模式 Id 已被其他 MOD 注册: " + theDefinition.Id;
					return false;
				}
				MultiplayerModeEntry entry = new MultiplayerModeEntry();
				entry.Id = theDefinition.Id;
				entry.OwnerId = theOwnerId;
				entry.Definition = theDefinition;
				entry.Callbacks = theCallbacks;
				sModes[theDefinition.Id] = entry;
			}
			return true;
		}

		internal static bool TryGetMode(string theModeId, out MultiplayerModeEntry theEntry)
		{
			theEntry = null;
			if (string.IsNullOrEmpty(theModeId)) return false;
			lock (sLock) { return sModes.TryGetValue(theModeId, out theEntry) && theEntry != null; }
		}

		internal static MultiplayerModeDefinition[] GetModeDefinitions()
		{
			lock (sLock)
			{
				MultiplayerModeDefinition[] arr = new MultiplayerModeDefinition[sModes.Count];
				int i = 0;
				foreach (MultiplayerModeEntry e in sModes.Values) arr[i++] = e.Definition;
				Array.Sort(arr, delegate(MultiplayerModeDefinition a, MultiplayerModeDefinition b) { return string.CompareOrdinal(a.Id, b.Id); });
				return arr;
			}
		}

		internal static void TrackSession(MultiplayerSession theSession)
		{
			if (theSession == null) return;
			lock (sLock) { sSessions.Add(new WeakReference<MultiplayerSession>(theSession)); }
		}

		internal static MultiplayerSession[] GetActiveSessions()
		{
			List<MultiplayerSession> list = new List<MultiplayerSession>();
			lock (sLock)
			{
				for (int i = sSessions.Count - 1; i >= 0; i--)
				{
					MultiplayerSession s;
					if (!sSessions[i].TryGetTarget(out s) || s == null) { sSessions.RemoveAt(i); continue; }
					if (s.State != MultiplayerSessionState.Closed) list.Add(s);
				}
			}
			return list.ToArray();
		}

		internal static int RemoveByOwner(string theOwnerId)
		{
			if (string.IsNullOrEmpty(theOwnerId)) return 0;
			int removed = 0;
			lock (sLock)
			{
				List<string> modeIds = new List<string>();
				foreach (KeyValuePair<string, MultiplayerModeEntry> kv in sModes)
					if (kv.Value != null && string.Equals(kv.Value.OwnerId, theOwnerId, StringComparison.OrdinalIgnoreCase)) modeIds.Add(kv.Key);
				for (int i = 0; i < modeIds.Count; i++) { sModes.Remove(modeIds[i]); removed++; }
			}
			MultiplayerTransports.RemoveByOwner(theOwnerId);
			MultiplayerSyncModels.RemoveByOwner(theOwnerId);
			// 关闭属于该 MOD 的会话（在锁外关闭，Close 可能触发回调）
			MultiplayerSession[] sessions = GetActiveSessions();
			for (int i = 0; i < sessions.Length; i++)
			{
				if (!string.Equals(sessions[i].OwnerId, theOwnerId, StringComparison.OrdinalIgnoreCase)) continue;
				try { sessions[i].Close(); } catch { }
			}
			return removed;
		}
	}

	/// <summary>MOD 联机 SDK 门面：模式/传输/同步模型注册、会话创建、回放、板级状态快照辅助。</summary>
	public static class ModMultiplayer
	{
		public const string ProtocolId = MultiplayerProtocol.ProtocolId;
		public const string Version = MultiplayerProtocol.ProtocolId;
		public static int IsolatedExceptionCount;

		private static string ResolveOwnerId()
		{
			try
			{
				string owner = ModContext.ResolveSubscriberOwner();
				return string.IsNullOrEmpty(owner) ? "unknown" : owner;
			}
			catch { return "unknown"; }
		}

		public static bool IsAvailable { get { return true; } }

		/// <summary>注册联机模式（定义 + 回调）。模式 Id 必须为 "&lt;owner&gt;:&lt;name&gt;"；重复注册同 Owner 覆盖。</summary>
		public static void RegisterMode(MultiplayerModeDefinition theDefinition, MultiplayerModeCallbacks theCallbacks)
		{
			string owner = ResolveOwnerId();
			string error;
			if (!MultiplayerRegistry.RegisterMode(owner, theDefinition, theCallbacks, out error))
				throw new InvalidOperationException("ModMultiplayer.RegisterMode 失败: " + error);
		}

		public static bool TryRegisterMode(MultiplayerModeDefinition theDefinition, MultiplayerModeCallbacks theCallbacks, out string theError)
		{
			return MultiplayerRegistry.RegisterMode(ResolveOwnerId(), theDefinition, theCallbacks, out theError);
		}

		/// <summary>注册自定义传输（Id 必须为 "&lt;owner&gt;:&lt;name&gt;"；内置 loopback/tcp 不可覆盖）。</summary>
		public static void RegisterTransport(IMultiplayerTransport theTransport)
		{
			string error;
			if (!MultiplayerTransports.Register(ResolveOwnerId(), theTransport, out error))
				throw new InvalidOperationException("ModMultiplayer.RegisterTransport 失败: " + error);
		}

		/// <summary>注册自定义同步模型（Id 必须为 "&lt;owner&gt;:&lt;name&gt;"）。</summary>
		public static void RegisterSyncModel(IMultiplayerSyncModel theModel)
		{
			string error;
			if (!MultiplayerSyncModels.Register(ResolveOwnerId(), theModel, out error))
				throw new InvalidOperationException("ModMultiplayer.RegisterSyncModel 失败: " + error);
		}

		public static MultiplayerModeDefinition[] GetRegisteredModes() { return MultiplayerRegistry.GetModeDefinitions(); }
		public static string[] GetTransportIds() { return MultiplayerTransports.GetIds(); }
		public static string[] GetSyncModelIds() { return MultiplayerSyncModels.GetIds(); }

		/// <summary>为指定模式/版本计算当前进程的内容握手标识（协议+游戏版本+MOD 集合+模式）。</summary>
		public static string ComputeContentDigest(string theModeId, string theModeVersion)
		{
			return MultiplayerContentStamp.Capture(theModeId, theModeVersion).ComputeDigest();
		}

		/// <summary>创建房主会话（开始监听）。失败返回 null 并给出原因。</summary>
		public static MultiplayerSession StartHost(MultiplayerSessionConfig theConfig, out string theError)
		{
			theError = null;
			if (theConfig == null) { theError = "配置为空"; return null; }
			MultiplayerModeEntry entry;
			if (!MultiplayerRegistry.TryGetMode(theConfig.ModeId, out entry)) { theError = "模式未注册: " + theConfig.ModeId; return null; }
			string owner = ResolveOwnerId();
			MultiplayerSession session = MultiplayerSession.CreateHost(owner, entry, theConfig, out theError);
			if (session != null) MultiplayerRegistry.TrackSession(session);
			return session;
		}

		/// <summary>以客户端身份连接并开始握手（阻塞至 TCP 连接建立或超时）。</summary>
		public static MultiplayerSession Connect(MultiplayerSessionConfig theConfig, out string theError)
		{
			theError = null;
			if (theConfig == null) { theError = "配置为空"; return null; }
			MultiplayerModeEntry entry;
			if (!MultiplayerRegistry.TryGetMode(theConfig.ModeId, out entry)) { theError = "模式未注册: " + theConfig.ModeId; return null; }
			string owner = ResolveOwnerId();
			MultiplayerSession session = MultiplayerSession.CreateClient(owner, entry, theConfig, out theError);
			if (session != null) MultiplayerRegistry.TrackSession(session);
			return session;
		}

		/// <summary>最近创建的未关闭会话（单机/单会话场景便捷入口）。</summary>
		public static MultiplayerSession ActiveSession
		{
			get
			{
				MultiplayerSession[] sessions = MultiplayerRegistry.GetActiveSessions();
				return sessions.Length > 0 ? sessions[sessions.Length - 1] : null;
			}
		}

		public static MultiplayerSession[] GetActiveSessions() { return MultiplayerRegistry.GetActiveSessions(); }

		/// <summary>按比赛记录重放并校验哈希（使用当前进程已注册的模式回调）。</summary>
		public static bool ReplayRecord(MultiplayerMatchRecord theRecord, out MultiplayerReplayReport theReport)
		{
			theReport = new MultiplayerReplayReport();
			if (theRecord == null) { theReport.Error = "记录为空"; return false; }
			MultiplayerModeEntry entry;
			if (!MultiplayerRegistry.TryGetMode(theRecord.ModeId, out entry)) { theReport.Error = "模式未注册: " + theRecord.ModeId; return false; }
			try { return MultiplayerSession.RunReplay(entry, theRecord, theReport); }
			catch (Exception ex) { theReport.Error = "replay_exception: " + ex.Message; return false; }
		}

		/// <summary>捕获棋盘的 MOD 运行态段（ModState/ModRng/ModScheduler/ModSaveApi 数据）为 Base64；用于快照/重同步扩展。</summary>
		public static string CaptureBoardModState(object theBoard)
		{
			try
			{
				Board board = theBoard as Board;
				if (board == null) return null;
				ModSimulationRuntime.OnBoardSaving(board);
				Sexy.Buffer buffer = new Sexy.Buffer();
				if (!ModSavePersistence.WriteSection(buffer, board)) return string.Empty;
				int len = buffer.Data != null ? buffer.Data.Length : 0;
				if (len <= 0) return string.Empty;
				byte[] bytes = new byte[len];
				Buffer.BlockCopy(buffer.Data, 0, bytes, 0, len);
				return Convert.ToBase64String(bytes);
			}
			catch (Exception ex)
			{
				try { ModDiagnostics.Log("Multiplayer", "CaptureBoardModState failed: " + ex.Message); } catch { }
				return null;
			}
		}

		/// <summary>把 CaptureBoardModState 的结果恢复到棋盘（执行 ModSimulationRuntime.OnBoardLoaded 钩子）。</summary>
		public static bool RestoreBoardModState(object theBoard, string theBase64, out string theError)
		{
			theError = null;
			Board board = theBoard as Board;
			if (board == null) { theError = "不是有效棋盘"; return false; }
			if (string.IsNullOrEmpty(theBase64)) return true;
			try
			{
				byte[] bytes = Convert.FromBase64String(theBase64);
				Sexy.Buffer buffer = new Sexy.Buffer();
				buffer.Data = bytes;
				buffer.SeekFront();
				ModSaveLoadedData loaded = ModSavePersistence.ReadSection(buffer);
				if (loaded == null || !loaded.HadSection) { theError = "MOD 段解析失败"; return false; }
				ModSavePersistence.ApplyLoaded(board, loaded);
				ModSimulationRuntime.OnBoardLoaded(board);
				return true;
			}
			catch (Exception ex)
			{
				theError = ex.Message;
				return false;
			}
		}

		internal static void NoteIsolatedException()
		{
			System.Threading.Interlocked.Increment(ref IsolatedExceptionCount);
		}
	}
}
