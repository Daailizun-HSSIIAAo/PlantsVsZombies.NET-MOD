// ============================================================================
// 棋盘级模拟服务运行时（ModRng / ModScheduler / ModState 的底层实现）。
//
// * 运行时状态按 Board 实例存放在 ConditionalWeakTable 中，棋盘销毁即回收；
//   不同棋盘之间不共享任何 RNG 流、任务或状态实例。
// * 持久化数据以保留键形式写入 board.mModData（随现有 MOD 存档段保存）：
//     $sim$state$<key>    = "1;<version>;<payload>"
//     $sim$rng$<streamId> = "r1:<16 位十六进制 state>"
//     $sim$task$<taskId>  = "1;<mode>;<interval>;<remaining>"
//   保留键由 ModSaveApi 对外隐藏并禁止写入；存档前由 OnBoardSaving 写出，
//   读档后由 OnBoardLoaded 还原并消费（未注册键的原始数据会保留，等待热重载后重新注册）。
// * 所有公开入口与用户回调（create/save/restore/migrate/调度回调）均异常隔离，
//   绝不向游戏主循环抛出异常。
// * 线程安全：全局单锁 + Monitor 可重入；回调内重入 ModRng/ModScheduler/ModState
//   不会破坏状态，调度器 tick 重入由 InTick 标记直接忽略。
// ============================================================================
using System;
using System.Collections.Generic;
using System.Globalization;
using System.Runtime.CompilerServices;
using System.Text;
using Lawn;

namespace Lawn.Modding
{
	internal sealed class ModRngStream
	{
		public string Owner;
		public string StreamId;
		public ulong State;

		/// <summary>SplitMix64：推进并返回一个 64 位随机数（调用方需持有运行时锁）。</summary>
		public ulong NextUInt64()
		{
			unchecked
			{
				this.State += 0x9E3779B97F4A7C15UL;
				ulong z = this.State;
				z = (z ^ (z >> 30)) * 0xBF58476D1CE4E5B9UL;
				z = (z ^ (z >> 27)) * 0x94D049BB133111EBUL;
				return z ^ (z >> 31);
			}
		}
	}

	internal sealed class ModScheduledTask
	{
		public string Owner;
		/// <summary>具名任务 ID；匿名任务为 null。</summary>
		public string TaskId;
		/// <summary>匿名任务句柄（&gt;0）；具名任务为 0。</summary>
		public int Handle;
		public bool Repeating;
		public int Interval;
		public int Remaining;
		/// <summary>回调；读档/热重载后为 null（挂起），重新注册相同任务 ID 时绑定。</summary>
		public Action Callback;
		public long Sequence;

		public bool IsNamed { get { return this.TaskId != null; } }
	}

	internal sealed class ModStateRegistration
	{
		public string Owner;
		public string Key;
		public Type ValueType;
		public int Version;
		public long Id;
		public Func<object> Create;
		public Func<object, string> Save;
		public Action<object, string> Restore;
		public Func<int, string, string> Migrate;
	}

	internal sealed class ModStateEntry
	{
		public ModStateRegistration Definition;
		public object Instance;
		public bool HasInstance;
	}

	internal sealed class ModBoardSimulation
	{
		public Board Board;
		public readonly Dictionary<string, ModRngStream> Streams = new Dictionary<string, ModRngStream>(StringComparer.Ordinal);
		/// <summary>具名任务：MakeKey(owner, taskId) → task。</summary>
		public readonly Dictionary<string, ModScheduledTask> Tasks = new Dictionary<string, ModScheduledTask>(StringComparer.Ordinal);
		/// <summary>匿名任务：handle → task。</summary>
		public readonly Dictionary<int, ModScheduledTask> Anonymous = new Dictionary<int, ModScheduledTask>();
		/// <summary>活动状态：MakeKey(owner, key) → entry。</summary>
		public readonly Dictionary<string, ModStateEntry> States = new Dictionary<string, ModStateEntry>(StringComparer.Ordinal);
		public int NextHandle;
		public long NextSequence;
		public bool InTick;
	}

	internal static class ModSimulationRuntime
	{
		internal const string ReservedKeyPrefix = "$sim$";
		internal const string StateKeyPrefix = ReservedKeyPrefix + "state$";
		internal const string RngKeyPrefix = ReservedKeyPrefix + "rng$";
		internal const string TaskKeyPrefix = ReservedKeyPrefix + "task$";

		private const string StateValueTag = "1";
		private const string RngValueTag = "r1";
		private const string TaskValueTag = "1";
		private const ulong FnvOffset = 14695981039346656037UL;
		private const ulong FnvPrime = 1099511628211UL;

		private static readonly object sLock = new object();
		private static readonly ConditionalWeakTable<Board, ModBoardSimulation> sBoards = new ConditionalWeakTable<Board, ModBoardSimulation>();
		private static readonly List<WeakReference<ModBoardSimulation>> sBoardRefs = new List<WeakReference<ModBoardSimulation>>();
		private static readonly Dictionary<string, ModStateRegistration> sStateRegistrations = new Dictionary<string, ModStateRegistration>(StringComparer.Ordinal);
		private static long sNextRegistrationId;

		// ================= 通用辅助 =================
		internal static string OwnerFrom(System.Reflection.Assembly theCaller)
		{
			try
			{
				ModOwner owner = ModContext.ResolveOwner(theCaller);
				return owner != null && !string.IsNullOrEmpty(owner.Id) ? owner.Id : "unknown";
			}
			catch { return "unknown"; }
		}

		internal static void Log(string theMessage)
		{
			try { ModSavePersistence.Log("[sim] " + theMessage); }
			catch { }
		}

		private static string MakeKey(string theOwner, string theId)
		{
			string owner = theOwner ?? string.Empty;
			return owner.Length.ToString(CultureInfo.InvariantCulture) + "|" + owner + (theId ?? string.Empty);
		}

		/// <summary>在指定 MOD 的上下文作用域内执行用户回调，保证回调内调用宿主 API 时 owner 归属正确。</summary>
		private static void InvokeAs(string theOwner, Action theAction)
		{
			if (theAction == null) return;
			using (ModContext.Push(string.IsNullOrEmpty(theOwner) ? "unknown" : theOwner, theOwner, null))
			{
				theAction();
			}
		}

		private static T InvokeAs<T>(string theOwner, Func<T> theFunc)
		{
			using (ModContext.Push(string.IsNullOrEmpty(theOwner) ? "unknown" : theOwner, theOwner, null))
			{
				return theFunc();
			}
		}

		private static bool OwnerEquals(string theA, string theB)
		{
			return string.Equals(theA, theB, StringComparison.OrdinalIgnoreCase);
		}

		/// <summary>校验 streamId / taskId / 状态 key：非空、≤128 字符、不以保留前缀 @ 开头、无控制字符。</summary>
		internal static bool IsValidId(string theId, out string theReason)
		{
			theReason = null;
			if (string.IsNullOrEmpty(theId)) { theReason = "不能为空"; return false; }
			if (theId.Length > 128) { theReason = "长度超过 128"; return false; }
			if (theId[0] == '@') { theReason = "不能以保留前缀 @ 开头"; return false; }
			for (int i = 0; i < theId.Length; i++)
			{
				if (char.IsControl(theId[i])) { theReason = "不能包含控制字符"; return false; }
			}
			return true;
		}

		private static bool IsValidOwner(string theOwner, out string theReason)
		{
			if (!ModSavePersistence.IsValidOwner(theOwner, out theReason))
			{
				theReason = "owner 非法: " + theReason;
				return false;
			}
			return true;
		}

		private static ModBoardSimulation GetSim(Board theBoard, bool theCreate)
		{
			if (theBoard == null) return null;
			ModBoardSimulation sim;
			if (sBoards.TryGetValue(theBoard, out sim)) return sim;
			if (!theCreate) return null;
			sim = new ModBoardSimulation();
			sim.Board = theBoard;
			sBoards.Add(theBoard, sim);
			sBoardRefs.Add(new WeakReference<ModBoardSimulation>(sim));
			PruneBoardRefs();
			return sim;
		}

		private static void PruneBoardRefs()
		{
			for (int i = sBoardRefs.Count - 1; i >= 0; i--)
			{
				ModBoardSimulation sim;
				if (sBoardRefs[i] == null || !sBoardRefs[i].TryGetTarget(out sim) || sim == null || sim.Board == null) sBoardRefs.RemoveAt(i);
			}
		}

		private static List<ModBoardSimulation> SnapshotSims()
		{
			PruneBoardRefs();
			List<ModBoardSimulation> result = new List<ModBoardSimulation>(sBoardRefs.Count);
			for (int i = 0; i < sBoardRefs.Count; i++)
			{
				ModBoardSimulation sim;
				if (sBoardRefs[i] != null && sBoardRefs[i].TryGetTarget(out sim) && sim != null) result.Add(sim);
			}
			return result;
		}

		// ================= mModData 保留键读写 =================
		private static string ReadRaw(Board theBoard, string theOwner, string theKey)
		{
			if (theBoard == null || theBoard.mModData == null || string.IsNullOrEmpty(theOwner) || string.IsNullOrEmpty(theKey)) return null;
			Dictionary<string, string> map;
			if (!theBoard.mModData.TryGetValue(theOwner, out map) || map == null) return null;
			string value;
			return map.TryGetValue(theKey, out value) ? value : null;
		}

		private static bool WriteRaw(Board theBoard, string theOwner, string theKey, string theValue)
		{
			if (theBoard == null || string.IsNullOrEmpty(theOwner) || string.IsNullOrEmpty(theKey) || theValue == null) return false;
			if (theBoard.mModData == null) theBoard.mModData = new Dictionary<string, Dictionary<string, string>>(StringComparer.Ordinal);
			string reason;
			if (!ModSavePersistence.TrySetValue(theBoard.mModData, theOwner, theKey, theValue, "board", out reason))
			{
				Log("模拟状态写入保留键失败（不阻断存档）: owner=" + theOwner + " key=" + theKey + " reason=" + (reason ?? "未知"));
				return false;
			}
			return true;
		}

		private static bool RemoveRaw(Board theBoard, string theOwner, string theKey)
		{
			if (theBoard == null || theBoard.mModData == null || string.IsNullOrEmpty(theOwner) || string.IsNullOrEmpty(theKey)) return false;
			Dictionary<string, string> map;
			if (!theBoard.mModData.TryGetValue(theOwner, out map) || map == null) return false;
			bool removed = map.Remove(theKey);
			if (map.Count == 0) theBoard.mModData.Remove(theOwner);
			return removed;
		}

		/// <summary>删除指定 owner（忽略大小写）名下全部模拟保留键；不清除 MOD 自己的普通键。</summary>
		private static void RemoveAllSimRawForOwner(Board theBoard, string theOwner)
		{
			if (theBoard == null || theBoard.mModData == null || string.IsNullOrEmpty(theOwner)) return;
			List<string> ownerKeys = new List<string>();
			foreach (KeyValuePair<string, Dictionary<string, string>> kv in theBoard.mModData)
				if (OwnerEquals(kv.Key, theOwner)) ownerKeys.Add(kv.Key);
			for (int i = 0; i < ownerKeys.Count; i++)
			{
				Dictionary<string, string> map = theBoard.mModData[ownerKeys[i]];
				if (map != null)
				{
					List<string> simKeys = new List<string>();
					foreach (KeyValuePair<string, string> kv in map)
						if (!string.IsNullOrEmpty(kv.Key) && kv.Key.StartsWith(ReservedKeyPrefix, StringComparison.Ordinal)) simKeys.Add(kv.Key);
					for (int k = 0; k < simKeys.Count; k++) map.Remove(simKeys[k]);
				}
				if (map == null || map.Count == 0) theBoard.mModData.Remove(ownerKeys[i]);
			}
		}

		// ================= 棋盘生命周期 =================
		/// <summary>新关卡/读档前/销毁棋盘：丢弃本棋盘的 RNG 流、调度任务与状态内存槽（不触碰 mModData）。</summary>
		internal static void ResetBoard(Board theBoard)
		{
			if (theBoard == null) return;
			try
			{
				lock (sLock)
				{
					ModBoardSimulation sim;
					if (!sBoards.TryGetValue(theBoard, out sim) || sim == null) return;
					sim.Streams.Clear();
					sim.Tasks.Clear();
					sim.Anonymous.Clear();
					sim.States.Clear();
					sim.InTick = false;
					sim.NextHandle = 0;
					sim.NextSequence = 0;
				}
			}
			catch (Exception ex) { Log("重置棋盘模拟状态异常（已忽略）: " + ex.Message); }
		}

		/// <summary>存档钩子（Board.SaveToFile 调用 WriteSection 之前）：运行 ModState 的 save 委托并写出全部保留键。</summary>
		internal static void OnBoardSaving(Board theBoard)
		{
			if (theBoard == null) return;
			try
			{
				lock (sLock)
				{
					ModBoardSimulation sim;
					if (!sBoards.TryGetValue(theBoard, out sim) || sim == null) return;

					// 1) 已实例化的结构化状态：调用 save 委托并写入快照。
					List<ModStateEntry> entries = new List<ModStateEntry>(sim.States.Values);
					for (int i = 0; i < entries.Count; i++)
					{
						ModStateEntry entry = entries[i];
						ModStateRegistration reg = entry != null ? entry.Definition : null;
						if (reg == null || !entry.HasInstance) continue;
						string payload;
						try { payload = InvokeAs(reg.Owner, delegate { return reg.Save(entry.Instance); }); }
						catch (Exception ex) { Log("ModState 保存异常（已隔离，保留上次快照）: owner=" + reg.Owner + " key=" + reg.Key + " error=" + ex.Message); continue; }
						if (payload == null) { Log("ModState save 返回 null（已跳过）: owner=" + reg.Owner + " key=" + reg.Key); continue; }
						// save 委托内可能 Remove/Reset 同一 key，写入前复核仍为同一条目。
						ModStateEntry current;
						if (!sim.States.TryGetValue(MakeKey(reg.Owner, reg.Key), out current) || !object.ReferenceEquals(current, entry)) continue;
						WriteRaw(theBoard, reg.Owner, StateKeyPrefix + reg.Key, EncodeStateValue(reg.Version, payload));
					}

					// 2) RNG 流状态（在状态 save 回调之后快照，以包含回调内新创建的流）。
					List<ModRngStream> streams = new List<ModRngStream>(sim.Streams.Values);
					for (int i = 0; i < streams.Count; i++)
					{
						ModRngStream stream = streams[i];
						if (stream == null) continue;
						WriteRaw(theBoard, stream.Owner, RngKeyPrefix + stream.StreamId, SerializeRngState(stream.State));
					}

					// 3) 具名调度任务（匿名任务无稳定身份，不跨存档）。
					List<ModScheduledTask> tasks = new List<ModScheduledTask>(sim.Tasks.Values);
					for (int i = 0; i < tasks.Count; i++)
					{
						ModScheduledTask task = tasks[i];
						if (task == null || !task.IsNamed) continue;
						WriteRaw(theBoard, task.Owner, TaskKeyPrefix + task.TaskId, EncodeTask(task));
					}
				}
			}
			catch (Exception ex) { Log("保存模拟状态异常（已忽略，存档继续）: " + ex.Message); }
		}

		/// <summary>读档钩子（Board.LoadFromFile 在 ApplyLoaded 之后、BoardLoaded 事件之前调用）：从保留键重建运行时。</summary>
		internal static void OnBoardLoaded(Board theBoard)
		{
			if (theBoard == null) return;
			try
			{
				lock (sLock)
				{
					ModBoardSimulation sim = GetSim(theBoard, true);
					sim.Streams.Clear();
					sim.Tasks.Clear();
					sim.Anonymous.Clear();
					sim.States.Clear();
					sim.InTick = false;
					sim.NextHandle = 0;
					sim.NextSequence = 0;
					if (theBoard.mModData == null || theBoard.mModData.Count == 0) return;
					// 快照 owner 列表：消费保留键时可能把已空的 owner 字典从 mModData 移除。
					List<string> owners = new List<string>(theBoard.mModData.Keys);

					// 第一遍：RNG 流与调度任务（按 mModData 既有插入顺序还原，保持任务执行顺序）。
					for (int oi = 0; oi < owners.Count; oi++)
					{
						string owner = owners[oi];
						Dictionary<string, string> map;
						if (!theBoard.mModData.TryGetValue(owner, out map)) continue;
						if (string.IsNullOrEmpty(owner) || map == null) continue;
						List<string> keys = new List<string>(map.Keys);
						for (int k = 0; k < keys.Count; k++)
						{
							string key = keys[k];
							if (key == null) continue;
							if (key.StartsWith(RngKeyPrefix, StringComparison.Ordinal))
							{
								RestoreRngRaw(sim, owner, key, map[key]);
							}
							else if (key.StartsWith(TaskKeyPrefix, StringComparison.Ordinal))
							{
								RestoreTaskRaw(sim, owner, key, map[key]);
							}
						}
					}

					// 第二遍：已注册的结构化状态（未注册 key 的原始数据保留，供热重载后重新注册时恢复）。
					for (int oi = 0; oi < owners.Count; oi++)
					{
						string owner = owners[oi];
						Dictionary<string, string> map;
						if (!theBoard.mModData.TryGetValue(owner, out map)) continue;
						if (string.IsNullOrEmpty(owner) || map == null) continue;
						List<string> keys = new List<string>(map.Keys);
						for (int k = 0; k < keys.Count; k++)
						{
							string key = keys[k];
							if (key == null || !key.StartsWith(StateKeyPrefix, StringComparison.Ordinal)) continue;
							string stateKey = key.Substring(StateKeyPrefix.Length);
							ModStateRegistration reg;
							if (!sStateRegistrations.TryGetValue(MakeKey(owner, stateKey), out reg)) continue;
							EnsureStateEntry(sim, reg);
						}
					}
				}
			}
			catch (Exception ex) { Log("恢复模拟状态异常（已忽略，读档继续）: " + ex.Message); }
		}

		private static void RestoreRngRaw(ModBoardSimulation theSim, string theOwner, string theKey, string theValue)
		{
			string streamId = theKey.Substring(RngKeyPrefix.Length);
			string reason;
			if (!IsValidId(streamId, out reason)) { Log("读档跳过非法 RNG 保留键: owner=" + theOwner + " reason=" + reason); RemoveRaw(theSim.Board, theOwner, theKey); return; }
			ulong state;
			if (!TryParseRngState(theValue, out state)) { Log("读档跳过损坏 RNG 状态: owner=" + theOwner + " stream=" + streamId); RemoveRaw(theSim.Board, theOwner, theKey); return; }
			string mapKey = MakeKey(theOwner, streamId);
			if (!theSim.Streams.ContainsKey(mapKey))
				theSim.Streams[mapKey] = new ModRngStream { Owner = theOwner, StreamId = streamId, State = state };
			RemoveRaw(theSim.Board, theOwner, theKey);
		}

		private static void RestoreTaskRaw(ModBoardSimulation theSim, string theOwner, string theKey, string theValue)
		{
			string taskId = theKey.Substring(TaskKeyPrefix.Length);
			string reason;
			if (!IsValidId(taskId, out reason)) { Log("读档跳过非法调度保留键: owner=" + theOwner + " reason=" + reason); RemoveRaw(theSim.Board, theOwner, theKey); return; }
			int mode, interval, remaining;
			if (!TryDecodeTask(theValue, out mode, out interval, out remaining))
			{
				Log("读档跳过损坏调度任务: owner=" + theOwner + " task=" + taskId);
				RemoveRaw(theSim.Board, theOwner, theKey);
				return;
			}
			string mapKey = MakeKey(theOwner, taskId);
			if (!theSim.Tasks.ContainsKey(mapKey))
			{
				bool repeating = mode == 1;
				ModScheduledTask task = new ModScheduledTask();
				task.Owner = theOwner;
				task.TaskId = taskId;
				task.Repeating = repeating;
				task.Interval = repeating ? Math.Max(1, interval) : 0;
				task.Remaining = Math.Max(1, remaining);
				task.Callback = null;
				task.Sequence = ++theSim.NextSequence;
				theSim.Tasks[mapKey] = task;
			}
			RemoveRaw(theSim.Board, theOwner, theKey);
		}

		// ================= 编码/解码 =================
		private static string EncodeStateValue(int theVersion, string thePayload)
		{
			return StateValueTag + ";" + theVersion.ToString(CultureInfo.InvariantCulture) + ";" + (thePayload ?? string.Empty);
		}

		private static bool TryDecodeStateValue(string theRaw, out int theVersion, out string thePayload)
		{
			theVersion = 0;
			thePayload = null;
			if (string.IsNullOrEmpty(theRaw)) return false;
			if (!theRaw.StartsWith(StateValueTag + ";", StringComparison.Ordinal)) return false;
			int firstEnd = StateValueTag.Length;
			int second = theRaw.IndexOf(';', firstEnd + 1);
			if (second < 0) return false;
			string versionText = theRaw.Substring(firstEnd + 1, second - firstEnd - 1);
			if (!int.TryParse(versionText, NumberStyles.Integer, CultureInfo.InvariantCulture, out theVersion)) return false;
			thePayload = theRaw.Substring(second + 1);
			return true;
		}

		private static string EncodeTask(ModScheduledTask theTask)
		{
			return TaskValueTag + ";" + (theTask.Repeating ? "1" : "0") + ";" + theTask.Interval.ToString(CultureInfo.InvariantCulture) + ";" + theTask.Remaining.ToString(CultureInfo.InvariantCulture);
		}

		private static bool TryDecodeTask(string theRaw, out int theMode, out int theInterval, out int theRemaining)
		{
			theMode = 0;
			theInterval = 0;
			theRemaining = 0;
			if (string.IsNullOrEmpty(theRaw)) return false;
			string[] parts = theRaw.Split(';');
			if (parts.Length != 4 || parts[0] != TaskValueTag) return false;
			if (!int.TryParse(parts[1], NumberStyles.Integer, CultureInfo.InvariantCulture, out theMode)) return false;
			if (!int.TryParse(parts[2], NumberStyles.Integer, CultureInfo.InvariantCulture, out theInterval)) return false;
			if (!int.TryParse(parts[3], NumberStyles.Integer, CultureInfo.InvariantCulture, out theRemaining)) return false;
			if (theMode != 0 && theMode != 1) return false;
			if (theMode == 1 && theInterval <= 0) return false;
			if (theRemaining < 0) return false;
			return true;
		}

		// ================= RNG =================
		private static ulong HashText(string theText, ulong theHash)
		{
			byte[] bytes = Encoding.UTF8.GetBytes(theText ?? string.Empty);
			ulong h = theHash;
			unchecked
			{
				for (int i = 0; i < bytes.Length; i++) { h ^= bytes[i]; h *= FnvPrime; }
			}
			return h;
		}

		private static ulong Mix64(ulong z)
		{
			unchecked
			{
				z = (z ^ (z >> 30)) * 0xBF58476D1CE4E5B9UL;
				z = (z ^ (z >> 27)) * 0x94D049BB133111EBUL;
				return z ^ (z >> 31);
			}
		}

		/// <summary>稳定派生种子：棋盘 mBoardRandSeed + owner + streamId（FNV-1a 64 + SplitMix64 收尾），与进程/平台无关。</summary>
		internal static ulong DeriveStreamSeed(int theBoardSeed, string theOwner, string theStreamId)
		{
			ulong h = FnvOffset;
			unchecked
			{
				h = HashText("ModRng.v1", h);
				h ^= 0x1F; h *= FnvPrime;
				uint seed = (uint)theBoardSeed;
				for (int i = 0; i < 4; i++) { h ^= (byte)(seed >> (8 * i)); h *= FnvPrime; }
				h ^= 0x1F; h *= FnvPrime;
				h = HashText(theOwner ?? string.Empty, h);
				h ^= 0x1F; h *= FnvPrime;
				h = HashText(theStreamId ?? string.Empty, h);
				h += 0x9E3779B97F4A7C15UL;
				h = Mix64(h);
			}
			return h;
		}

		private static string SerializeRngState(ulong theState)
		{
			return RngValueTag + ":" + theState.ToString("X16", CultureInfo.InvariantCulture);
		}

		private static bool TryParseRngState(string theText, out ulong theState)
		{
			theState = 0;
			if (string.IsNullOrEmpty(theText)) return false;
			string text = theText.Trim();
			if (!text.StartsWith(RngValueTag + ":", StringComparison.Ordinal)) return false;
			string hex = text.Substring(RngValueTag.Length + 1);
			if (hex.Length == 0 || hex.Length > 16) return false;
			return ulong.TryParse(hex, NumberStyles.HexNumber, CultureInfo.InvariantCulture, out theState);
		}

		private static ModRngStream EnsureRngStream(Board theBoard, string theOwner, string theStreamId, bool theLog)
		{
			if (theBoard == null) { if (theLog) Log("ModRng: theBoard 不是有效 Board"); return null; }
			string reason;
			if (!IsValidId(theStreamId, out reason)) { if (theLog) Log("ModRng: streamId 非法（" + reason + "）"); return null; }
			if (!IsValidOwner(theOwner, out reason)) { if (theLog) Log("ModRng: " + reason); return null; }
			ModBoardSimulation sim = GetSim(theBoard, true);
			string mapKey = MakeKey(theOwner, theStreamId);
			ModRngStream stream;
			if (sim.Streams.TryGetValue(mapKey, out stream) && stream != null) return stream;
			ulong state = 0;
			bool hasSaved = false;
			string rawKey = RngKeyPrefix + theStreamId;
			string raw = ReadRaw(theBoard, theOwner, rawKey);
			if (raw != null)
			{
				if (TryParseRngState(raw, out state))
				{
					hasSaved = true;
				}
				else
				{
					if (theLog) Log("ModRng: 损坏的 RNG 状态快照已丢弃: owner=" + theOwner + " stream=" + theStreamId);
				}
				RemoveRaw(theBoard, theOwner, rawKey);
			}
			if (!hasSaved) state = DeriveStreamSeed(theBoard.mBoardRandSeed, theOwner, theStreamId);
			stream = new ModRngStream();
			stream.Owner = theOwner;
			stream.StreamId = theStreamId;
			stream.State = state;
			sim.Streams[mapKey] = stream;
			return stream;
		}

		private static ulong NextBounded(ModRngStream theStream, ulong theRange)
		{
			if (theRange <= 1) return 0;
			ulong limit = ulong.MaxValue - (ulong.MaxValue % theRange);
			ulong r;
			do { r = theStream.NextUInt64(); } while (r >= limit);
			return r % theRange;
		}

		internal static int RngNextInt(string theOwner, Board theBoard, string theStreamId)
		{
			try
			{
				lock (sLock)
				{
					ModRngStream stream = EnsureRngStream(theBoard, theOwner, theStreamId, true);
					if (stream == null) return 0;
					return (int)(stream.NextUInt64() >> 33);
				}
			}
			catch (Exception ex) { Log("ModRng.NextInt 异常（已隔离）: " + ex.Message); return 0; }
		}

		internal static int RngNextInt(string theOwner, Board theBoard, string theStreamId, int theMaxExclusive)
		{
			if (theMaxExclusive <= 0)
			{
				Log("ModRng.NextInt 上界必须 > 0（收到 " + theMaxExclusive + "），返回 0");
				return 0;
			}
			try
			{
				lock (sLock)
				{
					ModRngStream stream = EnsureRngStream(theBoard, theOwner, theStreamId, true);
					if (stream == null) return 0;
					return (int)NextBounded(stream, (ulong)theMaxExclusive);
				}
			}
			catch (Exception ex) { Log("ModRng.NextInt 异常（已隔离）: " + ex.Message); return 0; }
		}

		internal static int RngNextInt(string theOwner, Board theBoard, string theStreamId, int theMinInclusive, int theMaxExclusive)
		{
			if (theMaxExclusive <= theMinInclusive)
			{
				Log("ModRng.NextInt 区间非法（min=" + theMinInclusive + " max=" + theMaxExclusive + "），返回 min");
				return theMinInclusive;
			}
			try
			{
				lock (sLock)
				{
					ModRngStream stream = EnsureRngStream(theBoard, theOwner, theStreamId, true);
					if (stream == null) return theMinInclusive;
					ulong range = (ulong)((long)theMaxExclusive - (long)theMinInclusive);
					return (int)((long)theMinInclusive + (long)NextBounded(stream, range));
				}
			}
			catch (Exception ex) { Log("ModRng.NextInt 异常（已隔离）: " + ex.Message); return theMinInclusive; }
		}

		internal static float RngNextFloat(string theOwner, Board theBoard, string theStreamId)
		{
			try
			{
				lock (sLock)
				{
					ModRngStream stream = EnsureRngStream(theBoard, theOwner, theStreamId, true);
					if (stream == null) return 0f;
					return NextFloatCore(stream);
				}
			}
			catch (Exception ex) { Log("ModRng.NextFloat 异常（已隔离）: " + ex.Message); return 0f; }
		}

		private static float NextFloatCore(ModRngStream theStream)
		{
			return (float)((theStream.NextUInt64() >> 40) * (1.0 / 16777216.0));
		}

		internal static float RngNextFloat(string theOwner, Board theBoard, string theStreamId, float theMinInclusive, float theMaxExclusive)
		{
			if (float.IsNaN(theMinInclusive) || float.IsNaN(theMaxExclusive) || float.IsInfinity(theMinInclusive) || float.IsInfinity(theMaxExclusive) || theMaxExclusive <= theMinInclusive)
			{
				Log("ModRng.NextFloat 区间非法（min=" + theMinInclusive + " max=" + theMaxExclusive + "），返回 min");
				return theMinInclusive;
			}
			try
			{
				lock (sLock)
				{
					ModRngStream stream = EnsureRngStream(theBoard, theOwner, theStreamId, true);
					if (stream == null) return theMinInclusive;
					double unit = (stream.NextUInt64() >> 40) * (1.0 / 16777216.0);
					double value = (double)theMinInclusive + ((double)theMaxExclusive - (double)theMinInclusive) * unit;
					float result = (float)value;
					if (result >= theMaxExclusive) result = MathF.BitDecrement(theMaxExclusive);
					if (result < theMinInclusive) result = theMinInclusive;
					return result;
				}
			}
			catch (Exception ex) { Log("ModRng.NextFloat 异常（已隔离）: " + ex.Message); return theMinInclusive; }
		}

		internal static bool RngNextBool(string theOwner, Board theBoard, string theStreamId)
		{
			try
			{
				lock (sLock)
				{
					ModRngStream stream = EnsureRngStream(theBoard, theOwner, theStreamId, true);
					if (stream == null) return false;
					return (stream.NextUInt64() & 1UL) != 0UL;
				}
			}
			catch (Exception ex) { Log("ModRng.NextBool 异常（已隔离）: " + ex.Message); return false; }
		}

		internal static bool RngChance(string theOwner, Board theBoard, string theStreamId, float theProbability)
		{
			if (float.IsNaN(theProbability) || theProbability <= 0f) return false;
			if (theProbability >= 1f) return true;
			try
			{
				lock (sLock)
				{
					ModRngStream stream = EnsureRngStream(theBoard, theOwner, theStreamId, true);
					if (stream == null) return false;
					return NextFloatCore(stream) < theProbability;
				}
			}
			catch (Exception ex) { Log("ModRng.Chance 异常（已隔离）: " + ex.Message); return false; }
		}

		internal static void RngShuffle<T>(string theOwner, Board theBoard, string theStreamId, IList<T> theList)
		{
			if (theList == null) { Log("ModRng.Shuffle: 列表为 null"); return; }
			try
			{
				lock (sLock)
				{
					ModRngStream stream = EnsureRngStream(theBoard, theOwner, theStreamId, true);
					if (stream == null) return;
					for (int i = theList.Count - 1; i > 0; i--)
					{
						int j = (int)NextBounded(stream, (ulong)(i + 1));
						if (j == i) continue;
						T tmp = theList[i];
						theList[i] = theList[j];
						theList[j] = tmp;
					}
				}
			}
			catch (Exception ex) { Log("ModRng.Shuffle 异常（已隔离）: " + ex.Message); }
		}

		internal static string RngGetState(string theOwner, Board theBoard, string theStreamId)
		{
			try
			{
				lock (sLock)
				{
					if (theBoard == null) { Log("ModRng.GetState: theBoard 不是有效 Board"); return null; }
					string reason;
					if (!IsValidId(theStreamId, out reason)) { Log("ModRng.GetState: streamId 非法（" + reason + "）"); return null; }
					ModBoardSimulation sim = GetSim(theBoard, false);
					ModRngStream stream;
					if (sim != null && sim.Streams.TryGetValue(MakeKey(theOwner, theStreamId), out stream) && stream != null)
						return SerializeRngState(stream.State);
					ulong state;
					string raw = ReadRaw(theBoard, theOwner, RngKeyPrefix + theStreamId);
					if (raw != null && TryParseRngState(raw, out state)) return SerializeRngState(state);
					return null;
				}
			}
			catch (Exception ex) { Log("ModRng.GetState 异常（已隔离）: " + ex.Message); return null; }
		}

		internal static bool RngSetState(string theOwner, Board theBoard, string theStreamId, string theState)
		{
			try
			{
				if (theBoard == null) { Log("ModRng.SetState: theBoard 不是有效 Board"); return false; }
				string reason;
				if (!IsValidId(theStreamId, out reason)) { Log("ModRng.SetState: streamId 非法（" + reason + "）"); return false; }
				if (!IsValidOwner(theOwner, out reason)) { Log("ModRng.SetState: " + reason); return false; }
				ulong state;
				if (!TryParseRngState(theState, out state)) { Log("ModRng.SetState: 状态字符串非法（期望 r1:<16位十六进制>）"); return false; }
				lock (sLock)
				{
					ModBoardSimulation sim = GetSim(theBoard, true);
					string mapKey = MakeKey(theOwner, theStreamId);
					ModRngStream stream;
					if (!sim.Streams.TryGetValue(mapKey, out stream) || stream == null)
					{
						stream = new ModRngStream();
						stream.Owner = theOwner;
						stream.StreamId = theStreamId;
						sim.Streams[mapKey] = stream;
					}
					stream.State = state;
					RemoveRaw(theBoard, theOwner, RngKeyPrefix + theStreamId);
					return true;
				}
			}
			catch (Exception ex) { Log("ModRng.SetState 异常（已隔离）: " + ex.Message); return false; }
		}

		internal static bool RngHasStream(string theOwner, Board theBoard, string theStreamId)
		{
			try
			{
				lock (sLock)
				{
					if (theBoard == null) return false;
					ModBoardSimulation sim = GetSim(theBoard, false);
					if (sim != null && sim.Streams.ContainsKey(MakeKey(theOwner, theStreamId))) return true;
					ulong state;
					return TryParseRngState(ReadRaw(theBoard, theOwner, RngKeyPrefix + theStreamId), out state);
				}
			}
			catch { return false; }
		}

		internal static bool RngRemoveStream(string theOwner, Board theBoard, string theStreamId)
		{
			try
			{
				lock (sLock)
				{
					if (theBoard == null) return false;
					ModBoardSimulation sim = GetSim(theBoard, false);
					bool removed = false;
					if (sim != null && sim.Streams.Remove(MakeKey(theOwner, theStreamId))) removed = true;
					if (RemoveRaw(theBoard, theOwner, RngKeyPrefix + theStreamId)) removed = true;
					return removed;
				}
			}
			catch (Exception ex) { Log("ModRng.RemoveStream 异常（已隔离）: " + ex.Message); return false; }
		}

		// ================= 调度器 =================
		private static int ClampTicks(int theTicks)
		{
			return theTicks <= 0 ? 1 : theTicks;
		}

		private static int ScheduleAnonymous(string theOwner, Board theBoard, bool theRepeating, int theTicks, Action theCallback)
		{
			try
			{
				if (theBoard == null) { Log("ModScheduler: theBoard 不是有效 Board"); return 0; }
				if (theCallback == null) { Log("ModScheduler: 回调为 null"); return 0; }
				if (!IsValidOwner(theOwner, out string reason)) { Log("ModScheduler: " + reason); return 0; }
				int ticks = ClampTicks(theTicks);
				lock (sLock)
				{
					ModBoardSimulation sim = GetSim(theBoard, true);
					if (sim.NextHandle < 0) sim.NextHandle = 0;
					int handle = sim.NextHandle + 1;
					if (handle <= 0) handle = 1;
					sim.NextHandle = handle;
					ModScheduledTask task = new ModScheduledTask();
					task.Owner = theOwner;
					task.TaskId = null;
					task.Handle = handle;
					task.Repeating = theRepeating;
					task.Interval = theRepeating ? ticks : 0;
					task.Remaining = ticks;
					task.Callback = theCallback;
					task.Sequence = ++sim.NextSequence;
					sim.Anonymous[handle] = task;
					return handle;
				}
			}
			catch (Exception ex) { Log("ModScheduler 匿名任务注册异常（已隔离）: " + ex.Message); return 0; }
		}

		internal static int ScheduleAfterAnonymous(string theOwner, Board theBoard, int theTicks, Action theCallback)
		{
			return ScheduleAnonymous(theOwner, theBoard, false, theTicks, theCallback);
		}

		internal static int ScheduleEveryAnonymous(string theOwner, Board theBoard, int theIntervalTicks, Action theCallback)
		{
			return ScheduleAnonymous(theOwner, theBoard, true, theIntervalTicks, theCallback);
		}

		private static bool ScheduleNamed(string theOwner, Board theBoard, string theTaskId, bool theRepeating, int theTicks, Action theCallback)
		{
			try
			{
				if (theBoard == null) { Log("ModScheduler: theBoard 不是有效 Board"); return false; }
				if (theCallback == null) { Log("ModScheduler: 回调为 null"); return false; }
				if (!IsValidOwner(theOwner, out string ownerReason)) { Log("ModScheduler: " + ownerReason); return false; }
				if (!IsValidId(theTaskId, out string reason)) { Log("ModScheduler: taskId 非法（" + reason + "）"); return false; }
				int ticks = ClampTicks(theTicks);
				lock (sLock)
				{
					ModBoardSimulation sim = GetSim(theBoard, true);
					string mapKey = MakeKey(theOwner, theTaskId);
					string rawKey = TaskKeyPrefix + theTaskId;
					ModScheduledTask task;
					if (sim.Tasks.TryGetValue(mapKey, out task) && task != null)
					{
						if (task.Repeating == theRepeating)
						{
							// 相同任务 ID 重复注册：视为重新绑定回调，保留剩余 ticks（读档后恢复切记使用此路径）。
							task.Callback = theCallback;
							if (theRepeating)
							{
								task.Interval = ticks;
								if (task.Remaining > ticks) task.Remaining = ticks;
								if (task.Remaining <= 0) task.Remaining = ticks;
							}
							else if (task.Remaining <= 0)
							{
								task.Remaining = ticks;
							}
							return true;
						}
						// 模式变化（After ↔ Every）：按新定义重建，并丢弃旧模式的存档快照。
						RemoveRaw(theBoard, theOwner, rawKey);
						task = null;
					}
					int remaining = ticks;
					int interval = theRepeating ? ticks : 0;
					// 运行时不存在但存在未消费的保留快照：热重载后重新注册时沿用剩余 ticks。
					string raw = ReadRaw(theBoard, theOwner, rawKey);
					if (raw != null)
					{
						int rawMode, rawInterval, rawRemaining;
						if (TryDecodeTask(raw, out rawMode, out rawInterval, out rawRemaining))
						{
							if ((rawMode == 1) == theRepeating)
							{
								remaining = rawRemaining;
								if (theRepeating)
								{
									if (remaining > ticks) remaining = ticks;
									if (remaining <= 0) remaining = ticks;
								}
								if (remaining <= 0) remaining = ticks;
							}
						}
						else
						{
							Log("ModScheduler: 损坏的任务快照已丢弃: owner=" + theOwner + " task=" + theTaskId);
						}
						RemoveRaw(theBoard, theOwner, rawKey);
					}
					task = new ModScheduledTask();
					task.Owner = theOwner;
					task.TaskId = theTaskId;
					task.Handle = 0;
					task.Repeating = theRepeating;
					task.Interval = interval;
					task.Remaining = remaining;
					task.Callback = theCallback;
					task.Sequence = ++sim.NextSequence;
					sim.Tasks[mapKey] = task;
					return true;
				}
			}
			catch (Exception ex) { Log("ModScheduler 具名任务注册异常（已隔离）: " + ex.Message); return false; }
		}

		internal static bool ScheduleAfterNamed(string theOwner, Board theBoard, string theTaskId, int theTicks, Action theCallback)
		{
			return ScheduleNamed(theOwner, theBoard, theTaskId, false, theTicks, theCallback);
		}

		internal static bool ScheduleEveryNamed(string theOwner, Board theBoard, string theTaskId, int theIntervalTicks, Action theCallback)
		{
			return ScheduleNamed(theOwner, theBoard, theTaskId, true, theIntervalTicks, theCallback);
		}

		internal static bool CancelAnonymous(string theOwner, Board theBoard, int theHandle)
		{
			try
			{
				if (theBoard == null || theHandle <= 0) return false;
				lock (sLock)
				{
					ModBoardSimulation sim = GetSim(theBoard, false);
					if (sim == null) return false;
					ModScheduledTask task;
					if (!sim.Anonymous.TryGetValue(theHandle, out task) || task == null) return false;
					if (!OwnerEquals(task.Owner, theOwner)) return false;
					return sim.Anonymous.Remove(theHandle);
				}
			}
			catch (Exception ex) { Log("ModScheduler.Cancel 异常（已隔离）: " + ex.Message); return false; }
		}

		internal static bool CancelNamed(string theOwner, Board theBoard, string theTaskId)
		{
			try
			{
				if (theBoard == null) return false;
				if (!IsValidId(theTaskId, out string reason)) { Log("ModScheduler.Cancel: taskId 非法（" + reason + "）"); return false; }
				lock (sLock)
				{
					ModBoardSimulation sim = GetSim(theBoard, false);
					bool removed = false;
					if (sim != null && sim.Tasks.Remove(MakeKey(theOwner, theTaskId))) removed = true;
					// 未注册的残留快照也一并清除，避免下次存档复活已取消任务。
					if (RemoveRaw(theBoard, theOwner, TaskKeyPrefix + theTaskId)) removed = true;
					return removed;
				}
			}
			catch (Exception ex) { Log("ModScheduler.Cancel 异常（已隔离）: " + ex.Message); return false; }
		}

		internal static bool HasNamedTask(string theOwner, Board theBoard, string theTaskId)
		{
			try
			{
				if (theBoard == null || string.IsNullOrEmpty(theTaskId)) return false;
				lock (sLock)
				{
					ModBoardSimulation sim = GetSim(theBoard, false);
					if (sim != null && sim.Tasks.ContainsKey(MakeKey(theOwner, theTaskId))) return true;
					int mode, interval, remaining;
					return TryDecodeTask(ReadRaw(theBoard, theOwner, TaskKeyPrefix + theTaskId), out mode, out interval, out remaining);
				}
			}
			catch { return false; }
		}

		internal static int GetRemainingTicks(string theOwner, Board theBoard, string theTaskId)
		{
			try
			{
				if (theBoard == null || string.IsNullOrEmpty(theTaskId)) return -1;
				lock (sLock)
				{
					ModBoardSimulation sim = GetSim(theBoard, false);
					ModScheduledTask task;
					if (sim != null && sim.Tasks.TryGetValue(MakeKey(theOwner, theTaskId), out task) && task != null) return task.Remaining;
					int mode, interval, remaining;
					if (TryDecodeTask(ReadRaw(theBoard, theOwner, TaskKeyPrefix + theTaskId), out mode, out interval, out remaining)) return remaining;
					return -1;
				}
			}
			catch { return -1; }
		}

		internal static string[] GetNamedTaskIds(string theOwner, Board theBoard)
		{
			try
			{
				if (theBoard == null) return new string[0];
				lock (sLock)
				{
					List<string> ids = new List<string>();
					ModBoardSimulation sim = GetSim(theBoard, false);
					if (sim != null)
					{
						foreach (KeyValuePair<string, ModScheduledTask> kv in sim.Tasks)
						{
							ModScheduledTask task = kv.Value;
							if (task != null && task.IsNamed && OwnerEquals(task.Owner, theOwner) && !ids.Contains(task.TaskId)) ids.Add(task.TaskId);
						}
					}
					// 未消费的保留任务（热重载后尚未重新注册）也列出。
					if (theBoard.mModData != null)
					{
						foreach (KeyValuePair<string, Dictionary<string, string>> ownerKv in theBoard.mModData)
						{
							if (!OwnerEquals(ownerKv.Key, theOwner) || ownerKv.Value == null) continue;
							foreach (KeyValuePair<string, string> kv in ownerKv.Value)
							{
								if (kv.Key == null || !kv.Key.StartsWith(TaskKeyPrefix, StringComparison.Ordinal)) continue;
								string id = kv.Key.Substring(TaskKeyPrefix.Length);
								if (!ids.Contains(id)) ids.Add(id);
							}
						}
					}
					return ids.ToArray();
				}
			}
			catch { return new string[0]; }
		}

		internal static int RemoveTasksByOwner(string theOwner, Board theBoard)
		{
			try
			{
				if (theBoard == null || string.IsNullOrEmpty(theOwner)) return 0;
				lock (sLock)
				{
					ModBoardSimulation sim = GetSim(theBoard, false);
					int removed = 0;
					if (sim != null)
					{
						List<string> keys = new List<string>();
						foreach (KeyValuePair<string, ModScheduledTask> kv in sim.Tasks)
							if (kv.Value != null && OwnerEquals(kv.Value.Owner, theOwner)) keys.Add(kv.Key);
						for (int i = 0; i < keys.Count; i++) { if (sim.Tasks.Remove(keys[i])) removed++; }
						List<int> handles = new List<int>();
						foreach (KeyValuePair<int, ModScheduledTask> kv in sim.Anonymous)
							if (kv.Value != null && OwnerEquals(kv.Value.Owner, theOwner)) handles.Add(kv.Key);
						for (int i = 0; i < handles.Count; i++) { if (sim.Anonymous.Remove(handles[i])) removed++; }
					}
					// 清除未消费的任务保留键。
					if (theBoard.mModData != null)
					{
						List<string> ownerKeys = new List<string>();
						foreach (KeyValuePair<string, Dictionary<string, string>> kv in theBoard.mModData)
							if (OwnerEquals(kv.Key, theOwner)) ownerKeys.Add(kv.Key);
						for (int i = 0; i < ownerKeys.Count; i++)
						{
							Dictionary<string, string> map = theBoard.mModData[ownerKeys[i]];
							if (map == null) continue;
							List<string> taskKeys = new List<string>();
							foreach (KeyValuePair<string, string> kv in map)
								if (kv.Key != null && kv.Key.StartsWith(TaskKeyPrefix, StringComparison.Ordinal)) taskKeys.Add(kv.Key);
							for (int k = 0; k < taskKeys.Count; k++) map.Remove(taskKeys[k]);
							if (map.Count == 0) theBoard.mModData.Remove(ownerKeys[i]);
						}
					}
					return removed;
				}
			}
			catch (Exception ex) { Log("ModScheduler.RemoveByOwner 异常（已隔离）: " + ex.Message); return 0; }
		}

		/// <summary>推进一个逻辑 tick：仅推进已绑定回调的任务；挂起任务（读档后尚未重新注册）不计时。返回本 tick 触发的回调数。</summary>
		internal static int TickBoard(Board theBoard)
		{
			if (theBoard == null) return 0;
			int fired = 0;
			try
			{
				lock (sLock)
				{
					ModBoardSimulation sim;
					if (!sBoards.TryGetValue(theBoard, out sim) || sim == null) return 0;
					if (sim.InTick) return 0;
					sim.InTick = true;
					try
					{
						// 挂起任务（Callback == null）不推进，等待 MOD 用相同任务 ID 重新注册。
						foreach (KeyValuePair<string, ModScheduledTask> kv in sim.Tasks)
						{
							ModScheduledTask task = kv.Value;
							if (task != null && task.Callback != null && task.Remaining > 0) task.Remaining--;
						}
						foreach (KeyValuePair<int, ModScheduledTask> kv in sim.Anonymous)
						{
							ModScheduledTask task = kv.Value;
							if (task != null && task.Callback != null && task.Remaining > 0) task.Remaining--;
						}
						while (true)
						{
							ModScheduledTask next = FindNextDue(sim);
							if (next == null) break;
							Action callback = next.Callback;
							if (next.IsNamed)
							{
								if (next.Repeating)
								{
									next.Remaining = Math.Max(1, next.Interval);
								}
								else
								{
									sim.Tasks.Remove(MakeKey(next.Owner, next.TaskId));
									RemoveRaw(theBoard, next.Owner, TaskKeyPrefix + next.TaskId);
								}
							}
							else
							{
								if (next.Repeating)
								{
									next.Remaining = Math.Max(1, next.Interval);
								}
								else
								{
									sim.Anonymous.Remove(next.Handle);
								}
							}
							fired++;
							try { InvokeAs(next.Owner, callback); }
							catch (Exception ex)
							{
								Log("调度回调异常（已隔离）: owner=" + (next.Owner ?? "?") + " task=" + (next.IsNamed ? next.TaskId : "#" + next.Handle) + " error=" + ex.Message);
							}
						}
					}
					finally { sim.InTick = false; }
				}
			}
			catch (Exception ex) { Log("调度 tick 异常（已隔离）: " + ex.Message); }
			return fired;
		}

		private static ModScheduledTask FindNextDue(ModBoardSimulation theSim)
		{
			ModScheduledTask next = null;
			foreach (KeyValuePair<string, ModScheduledTask> kv in theSim.Tasks)
			{
				ModScheduledTask task = kv.Value;
				if (task == null || task.Callback == null || task.Remaining > 0) continue;
				if (next == null || task.Sequence < next.Sequence) next = task;
			}
			foreach (KeyValuePair<int, ModScheduledTask> kv in theSim.Anonymous)
			{
				ModScheduledTask task = kv.Value;
				if (task == null || task.Callback == null || task.Remaining > 0) continue;
				if (next == null || task.Sequence < next.Sequence) next = task;
			}
			return next;
		}

		// ================= 结构化状态 =================
		private sealed class StateRegistrationHandle : IDisposable
		{
			private readonly long mId;
			private readonly string mOwner;
			private readonly string mKey;
			private bool mDisposed;
			public StateRegistrationHandle(string theOwner, string theKey, long theId) { this.mOwner = theOwner; this.mKey = theKey; this.mId = theId; }
			public void Dispose()
			{
				if (this.mDisposed) return;
				this.mDisposed = true;
				UnregisterState(this.mOwner, this.mKey, this.mId);
			}
		}

		private sealed class NoopDisposable : IDisposable
		{
			public static readonly NoopDisposable Instance = new NoopDisposable();
			public void Dispose() { }
		}

		internal static IDisposable RegisterState<T>(string theOwner, string theKey, Func<T> theCreate, Func<T, string> theSave, Action<T, string> theRestore, int theVersion, Func<int, string, string> theMigrate)
		{
			try
			{
				if (!IsValidOwner(theOwner, out string ownerReason)) { Log("ModState.Register: " + ownerReason); return NoopDisposable.Instance; }
				if (!IsValidId(theKey, out string keyReason)) { Log("ModState.Register: key 非法（" + keyReason + "）"); return NoopDisposable.Instance; }
				if (theCreate == null || theSave == null || theRestore == null)
				{
					Log("ModState.Register: create/save/restore 均不能为 null（key=" + theKey + "）");
					return NoopDisposable.Instance;
				}
				ModStateRegistration reg = new ModStateRegistration();
				reg.Owner = theOwner;
				reg.Key = theKey;
				reg.ValueType = typeof(T);
				reg.Version = theVersion;
				reg.Id = ++sNextRegistrationId;
				reg.Create = delegate { return (object)theCreate(); };
				reg.Save = delegate(object instance) { return theSave((T)instance); };
				reg.Restore = delegate(object instance, string payload) { theRestore((T)instance, payload); };
				reg.Migrate = theMigrate == null ? null : (Func<int, string, string>)delegate(int oldVersion, string payload) { return theMigrate(oldVersion, payload); };
				lock (sLock)
				{
					string mapKey = MakeKey(theOwner, theKey);
					sStateRegistrations[mapKey] = reg;
					string rawKey = StateKeyPrefix + theKey;
					// 热重载/读档后重新注册：为已有存档快照的棋盘立即恢复实例。
					List<ModBoardSimulation> sims = SnapshotSims();
					for (int i = 0; i < sims.Count; i++)
					{
						ModBoardSimulation sim = sims[i];
						if (sim == null || sim.Board == null) continue;
						ModStateEntry existing;
						if (sim.States.TryGetValue(mapKey, out existing) && existing != null)
						{
							if (existing.Definition != null && existing.Definition.ValueType != reg.ValueType)
							{
								// 同一 key 重新注册为不同类型：丢弃旧类型实例，按新定义重建/恢复。
								sim.States.Remove(mapKey);
								RemoveRaw(sim.Board, theOwner, rawKey);
							}
							else
							{
								existing.Definition = reg;
							}
						}
						if (ReadRaw(sim.Board, theOwner, rawKey) == null) continue;
						EnsureStateEntry(sim, reg);
					}
				}
				return new StateRegistrationHandle(theOwner, theKey, reg.Id);
			}
			catch (Exception ex)
			{
				Log("ModState.Register 异常（已隔离）: key=" + theKey + " error=" + ex.Message);
				return NoopDisposable.Instance;
			}
		}

		internal static bool UnregisterState(string theOwner, string theKey, long theExpectedId)
		{
			try
			{
				if (string.IsNullOrEmpty(theOwner) || string.IsNullOrEmpty(theKey)) return false;
				lock (sLock)
				{
					string mapKey = MakeKey(theOwner, theKey);
					ModStateRegistration reg;
					if (!sStateRegistrations.TryGetValue(mapKey, out reg) || reg == null) return false;
					if (theExpectedId != 0 && reg.Id != theExpectedId) return false;
					sStateRegistrations.Remove(mapKey);
					List<ModBoardSimulation> sims = SnapshotSims();
					for (int i = 0; i < sims.Count; i++)
					{
						ModBoardSimulation sim = sims[i];
						if (sim == null) continue;
						ModStateEntry entry;
						if (sim.States.TryGetValue(mapKey, out entry) && entry != null)
						{
							// 注销前把活动实例刷新为最新快照：重新注册（或热重载）后恢复的是最新值而非上次存盘值。
							FlushStateEntry(sim, entry);
							sim.States.Remove(mapKey);
						}
					}
					// 不删除保留快照：已保存数据保留，重新注册后仍可恢复。
					return true;
				}
			}
			catch (Exception ex) { Log("ModState.Unregister 异常（已隔离）: " + ex.Message); return false; }
		}

		private static bool TryGetRegistration(string theOwner, string theKey, out ModStateRegistration theRegistration)
		{
			theRegistration = null;
			if (string.IsNullOrEmpty(theOwner) || string.IsNullOrEmpty(theKey)) return false;
			return sStateRegistrations.TryGetValue(MakeKey(theOwner, theKey), out theRegistration) && theRegistration != null;
		}

		internal static bool IsStateRegistered(string theOwner, string theKey)
		{
			try
			{
				lock (sLock)
				{
					ModStateRegistration reg;
					return TryGetRegistration(theOwner, theKey, out reg);
				}
			}
			catch { return false; }
		}

		private static ModStateEntry EnsureStateEntry(ModBoardSimulation theSim, ModStateRegistration theReg)
		{
			string mapKey = MakeKey(theReg.Owner, theReg.Key);
			ModStateEntry entry;
			if (theSim.States.TryGetValue(mapKey, out entry) && entry != null)
			{
				entry.Definition = theReg;
				if (entry.HasInstance) return entry;
			}
			else
			{
				entry = new ModStateEntry();
				entry.Definition = theReg;
				theSim.States[mapKey] = entry;
			}
			if (!entry.HasInstance)
			{
				try
				{
					entry.Instance = InvokeAs(theReg.Owner, delegate { return theReg.Create(); });
					entry.HasInstance = true;
				}
				catch (Exception ex)
				{
					entry.Instance = null;
					entry.HasInstance = false;
					Log("ModState 创建默认实例异常（已隔离）: owner=" + theReg.Owner + " key=" + theReg.Key + " error=" + ex.Message);
				}
			}
			string rawKey = StateKeyPrefix + theReg.Key;
			string raw = ReadRaw(theSim.Board, theReg.Owner, rawKey);
			if (raw != null)
			{
				bool handled = ApplyStateRaw(entry, theReg, raw);
				// 只有成功恢复或已按回退策略处理（版本不匹配/损坏/恢复异常）才消费快照；
				// 默认实例创建失败时保留原始数据，等待下次重试。
				if (handled) RemoveRaw(theSim.Board, theReg.Owner, rawKey);
			}
			return entry;
		}

		private static bool ApplyStateRaw(ModStateEntry theEntry, ModStateRegistration theReg, string theRaw)
		{
			int savedVersion;
			string payload;
			if (!TryDecodeStateValue(theRaw, out savedVersion, out payload))
			{
				Log("ModState 存档格式非法，已回退默认值: owner=" + theReg.Owner + " key=" + theReg.Key);
				return true;
			}
			if (savedVersion != theReg.Version)
			{
				if (theReg.Migrate == null)
				{
					Log("ModState 版本不匹配且未提供 migrate，已回退默认值: owner=" + theReg.Owner + " key=" + theReg.Key + " savedVersion=" + savedVersion + " currentVersion=" + theReg.Version);
					return true;
				}
				string migrated;
				try { migrated = InvokeAs(theReg.Owner, delegate { return theReg.Migrate(savedVersion, payload); }); }
				catch (Exception ex)
				{
					Log("ModState migrate 异常，已回退默认值: owner=" + theReg.Owner + " key=" + theReg.Key + " fromVersion=" + savedVersion + " error=" + ex.Message);
					return true;
				}
				if (migrated == null)
				{
					Log("ModState migrate 返回 null，已回退默认值: owner=" + theReg.Owner + " key=" + theReg.Key + " fromVersion=" + savedVersion);
					return true;
				}
				payload = migrated;
			}
			if (!theEntry.HasInstance)
			{
				Log("ModState 无法恢复（默认实例不可用，已保留原始快照待重试）: owner=" + theReg.Owner + " key=" + theReg.Key);
				return false;
			}
			try
			{
				InvokeAs(theReg.Owner, delegate { theReg.Restore(theEntry.Instance, payload); });
				return true;
			}
			catch (Exception ex)
			{
				Log("ModState 恢复异常，已回退默认值: owner=" + theReg.Owner + " key=" + theReg.Key + " error=" + ex.Message);
				try
				{
					theEntry.Instance = InvokeAs(theReg.Owner, delegate { return theReg.Create(); });
					theEntry.HasInstance = true;
				}
				catch (Exception createEx)
				{
					theEntry.Instance = null;
					theEntry.HasInstance = false;
					Log("ModState 回退时重建默认实例失败: owner=" + theReg.Owner + " key=" + theReg.Key + " error=" + createEx.Message);
				}
				return true;
			}
		}

		internal static bool TryGetState<T>(string theOwner, Board theBoard, string theKey, out T theValue)
		{
			theValue = default(T);
			try
			{
				lock (sLock)
				{
					if (theBoard == null) { Log("ModState: theBoard 不是有效 Board"); return false; }
					if (!IsValidId(theKey, out string keyReason)) { Log("ModState: key 非法（" + keyReason + "）"); return false; }
					ModStateRegistration reg;
					if (!TryGetRegistration(theOwner, theKey, out reg))
					{
						Log("ModState 读取未注册 key（安全失败）: owner=" + (theOwner ?? "?") + " key=" + theKey);
						return false;
					}
					if (reg.ValueType != typeof(T))
					{
						Log("ModState 类型不匹配: owner=" + theOwner + " key=" + theKey + " registered=" + reg.ValueType.Name + " requested=" + typeof(T).Name);
						return false;
					}
					ModBoardSimulation sim = GetSim(theBoard, true);
					ModStateEntry entry = EnsureStateEntry(sim, reg);
					if (!entry.HasInstance) return false;
					theValue = (T)entry.Instance;
					return true;
				}
			}
			catch (Exception ex) { Log("ModState.Get 异常（已隔离）: " + ex.Message); return false; }
		}

		internal static bool SetState<T>(string theOwner, Board theBoard, string theKey, T theValue)
		{
			try
			{
				lock (sLock)
				{
					if (theBoard == null) { Log("ModState.Set: theBoard 不是有效 Board"); return false; }
					if (!IsValidId(theKey, out string keyReason)) { Log("ModState.Set: key 非法（" + keyReason + "）"); return false; }
					ModStateRegistration reg;
					if (!TryGetRegistration(theOwner, theKey, out reg))
					{
						Log("ModState 写入未注册 key（安全失败）: owner=" + (theOwner ?? "?") + " key=" + theKey);
						return false;
					}
					if (reg.ValueType != typeof(T))
					{
						Log("ModState 类型不匹配: owner=" + theOwner + " key=" + theKey + " registered=" + reg.ValueType.Name + " requested=" + typeof(T).Name);
						return false;
					}
					ModBoardSimulation sim = GetSim(theBoard, true);
					ModStateEntry entry = EnsureStateEntry(sim, reg);
					entry.Instance = (object)theValue;
					entry.HasInstance = true;
					return true;
				}
			}
			catch (Exception ex) { Log("ModState.Set 异常（已隔离）: " + ex.Message); return false; }
		}

		internal static bool RemoveState(string theOwner, Board theBoard, string theKey)
		{
			try
			{
				lock (sLock)
				{
					if (theBoard == null || string.IsNullOrEmpty(theKey)) return false;
					bool removed = false;
					ModBoardSimulation sim = GetSim(theBoard, false);
					if (sim != null && sim.States.Remove(MakeKey(theOwner, theKey))) removed = true;
					if (RemoveRaw(theBoard, theOwner, StateKeyPrefix + theKey)) removed = true;
					return removed;
				}
			}
			catch (Exception ex) { Log("ModState.Remove 异常（已隔离）: " + ex.Message); return false; }
		}

		internal static bool ResetState(string theOwner, Board theBoard, string theKey)
		{
			try
			{
				lock (sLock)
				{
					if (theBoard == null) { Log("ModState.Reset: theBoard 不是有效 Board"); return false; }
					ModStateRegistration reg;
					if (!TryGetRegistration(theOwner, theKey, out reg))
					{
						Log("ModState.Reset 未注册 key（安全失败）: owner=" + (theOwner ?? "?") + " key=" + theKey);
						return false;
					}
					ModBoardSimulation sim = GetSim(theBoard, true);
					ModStateEntry entry = EnsureStateEntry(sim, reg);
					try
					{
						entry.Instance = InvokeAs(reg.Owner, delegate { return reg.Create(); });
						entry.HasInstance = true;
					}
					catch (Exception ex)
					{
						Log("ModState.Reset 创建默认实例异常（已隔离）: owner=" + theOwner + " key=" + theKey + " error=" + ex.Message);
						return false;
					}
					RemoveRaw(theBoard, theOwner, StateKeyPrefix + theKey);
					return true;
				}
			}
			catch (Exception ex) { Log("ModState.Reset 异常（已隔离）: " + ex.Message); return false; }
		}

		// ================= Owner 卸载/热重载清理 =================
		/// <summary>
		/// 清理某个 Owner 的模拟服务：
		/// * 总是移除全局 ModState 注册表与该 Owner 的任务/流/状态内存槽；
		/// * preserveData=true（热重载）：先把活动状态、RNG 状态、未到期具名任务刷新为保留快照再丢弃内存槽，
		///   重新加载后的新版本重新注册/重新调度即可从快照恢复；
		/// * preserveData=false（彻底卸载）：同时移除本 Owner 的全部模拟保留键（不触碰存档文件）。
		/// </summary>
		internal static void CleanupOwner(string theOwner, bool thePreserveData)
		{
			if (string.IsNullOrEmpty(theOwner)) return;
			try
			{
				lock (sLock)
				{
					// 1) 全局注册表
					List<string> regKeys = new List<string>();
					foreach (KeyValuePair<string, ModStateRegistration> kv in sStateRegistrations)
						if (kv.Value != null && OwnerEquals(kv.Value.Owner, theOwner)) regKeys.Add(kv.Key);
					for (int i = 0; i < regKeys.Count; i++) sStateRegistrations.Remove(regKeys[i]);

					// 2) 每个存活棋盘的运行时
					List<ModBoardSimulation> sims = SnapshotSims();
					for (int s = 0; s < sims.Count; s++)
					{
						ModBoardSimulation sim = sims[s];
						if (sim == null || sim.Board == null) continue;

						// 状态内存槽
						List<string> stateKeys = new List<string>();
						foreach (KeyValuePair<string, ModStateEntry> kv in sim.States)
							if (kv.Value != null && kv.Value.Definition != null && OwnerEquals(kv.Value.Definition.Owner, theOwner)) stateKeys.Add(kv.Key);
						for (int i = 0; i < stateKeys.Count; i++)
						{
							ModStateEntry entry = sim.States[stateKeys[i]];
							if (thePreserveData) FlushStateEntry(sim, entry);
							sim.States.Remove(stateKeys[i]);
						}

						// RNG 流
						List<string> streamKeys = new List<string>();
						foreach (KeyValuePair<string, ModRngStream> kv in sim.Streams)
							if (kv.Value != null && OwnerEquals(kv.Value.Owner, theOwner)) streamKeys.Add(kv.Key);
						for (int i = 0; i < streamKeys.Count; i++)
						{
							ModRngStream stream = sim.Streams[streamKeys[i]];
							if (thePreserveData && stream != null)
							{
								WriteRaw(sim.Board, stream.Owner, RngKeyPrefix + stream.StreamId, SerializeRngState(stream.State));
							}
							sim.Streams.Remove(streamKeys[i]);
						}

						// 具名任务
						List<string> taskKeys = new List<string>();
						foreach (KeyValuePair<string, ModScheduledTask> kv in sim.Tasks)
							if (kv.Value != null && OwnerEquals(kv.Value.Owner, theOwner)) taskKeys.Add(kv.Key);
						for (int i = 0; i < taskKeys.Count; i++)
						{
							ModScheduledTask task = sim.Tasks[taskKeys[i]];
							if (thePreserveData && task != null && task.IsNamed)
								WriteRaw(sim.Board, task.Owner, TaskKeyPrefix + task.TaskId, EncodeTask(task));
							sim.Tasks.Remove(taskKeys[i]);
						}

						// 匿名任务（无稳定身份，无法跨热重载/存档）
						List<int> handles = new List<int>();
						foreach (KeyValuePair<int, ModScheduledTask> kv in sim.Anonymous)
							if (kv.Value != null && OwnerEquals(kv.Value.Owner, theOwner)) handles.Add(kv.Key);
						for (int i = 0; i < handles.Count; i++) sim.Anonymous.Remove(handles[i]);

						if (!thePreserveData) RemoveAllSimRawForOwner(sim.Board, theOwner);
					}
				}
			}
			catch (Exception ex) { Log("清理 Owner 模拟服务异常（已忽略）: owner=" + theOwner + " error=" + ex.Message); }
		}

		private static void FlushStateEntry(ModBoardSimulation theSim, ModStateEntry theEntry)
		{
			if (theSim == null || theEntry == null || theEntry.Definition == null || !theEntry.HasInstance) return;
			ModStateRegistration reg = theEntry.Definition;
			string payload;
			try { payload = InvokeAs(reg.Owner, delegate { return reg.Save(theEntry.Instance); }); }
			catch (Exception ex) { Log("热重载刷新状态异常（保留上次快照）: owner=" + reg.Owner + " key=" + reg.Key + " error=" + ex.Message); return; }
			if (payload == null) { Log("热重载刷新状态 save 返回 null（已跳过）: owner=" + reg.Owner + " key=" + reg.Key); return; }
			WriteRaw(theSim.Board, reg.Owner, StateKeyPrefix + reg.Key, EncodeStateValue(reg.Version, payload));
		}
	}
}
