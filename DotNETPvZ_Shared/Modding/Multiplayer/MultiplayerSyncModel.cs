// ============================================================================
// 联机框架：同步模型抽象与首个实现 HostOrderedReplicated（房主定序 + 未来 tick 广播 + 各端本地模拟）。
// 同步模型可替换：会话核心只通过 IMultiplayerSyncModel 取“命令排程 tick / 哈希周期 / 快照能力”。
// ============================================================================
using System;
using System.Collections.Generic;

namespace Lawn.Modding
{
	public interface IMultiplayerSyncModel
	{
		string Id { get; }
		/// <summary>是否要求模拟确定性（锁步/回放）。</summary>
		bool RequiresDeterministicSimulation { get; }
		/// <summary>是否为一条已接受命令分配执行 tick。</summary>
		long ScheduleTick(long theCurrentTick, int theInputDelayTicks);
		/// <summary>该 tick 是否需要计算并校验状态哈希。</summary>
		bool ShouldHashTick(long theTick, int theHashIntervalTicks);
		/// <summary>是否支持基于完整共享快照的重同步/重连。</summary>
		bool SupportsSnapshotResync { get; }
		bool SupportsReconnect { get; }
	}

	/// <summary>HostOrderedReplicated：房主校验并按到达顺序给命令分配未来 tick；所有端在本地执行同一命令序列。</summary>
	public sealed class HostOrderedReplicatedSyncModel : IMultiplayerSyncModel
	{
		public string Id { get { return MultiplayerSyncModels.HostOrderedReplicated; } }
		public bool RequiresDeterministicSimulation { get { return true; } }
		public bool SupportsSnapshotResync { get { return true; } }
		public bool SupportsReconnect { get { return true; } }

		public long ScheduleTick(long theCurrentTick, int theInputDelayTicks)
		{
			int delay = theInputDelayTicks < 1 ? 1 : theInputDelayTicks;
			return theCurrentTick + delay;
		}

		public bool ShouldHashTick(long theTick, int theHashIntervalTicks)
		{
			int interval = theHashIntervalTicks <= 0 ? 10 : theHashIntervalTicks;
			return theTick > 0 && (theTick % interval) == 0;
		}
	}

	/// <summary>
	/// HostAuthoritative（MP-10）：房主独占执行命令与模拟，并把权威快照随 tick 广播；
	/// 客户端不执行 OnCommand/OnTick，只把快照应用到共享状态并触发模式 RestoreState，用于呈现与输入意图。
	/// 不要求锁步确定性；模式需声明 SupportedSyncModels 含 host_authoritative 且 RequiresDeterministicSimulation=false。
	/// </summary>
	public sealed class HostAuthoritativeSyncModel : IMultiplayerSyncModel
	{
		public string Id { get { return MultiplayerSyncModels.HostAuthoritative; } }
		public bool RequiresDeterministicSimulation { get { return false; } }
		public bool SupportsSnapshotResync { get { return true; } }
		public bool SupportsReconnect { get { return true; } }

		public long ScheduleTick(long theCurrentTick, int theInputDelayTicks)
		{
			int delay = theInputDelayTicks < 1 ? 1 : theInputDelayTicks;
			return theCurrentTick + delay;
		}

		public bool ShouldHashTick(long theTick, int theHashIntervalTicks)
		{
			int interval = theHashIntervalTicks <= 0 ? 10 : theHashIntervalTicks;
			return theTick > 0 && (theTick % interval) == 0;
		}
	}

	/// <summary>
	/// 标记接口：声明该同步模型在开局（房主进入 Running）时，需要房主把一份初始权威快照推给所有客户端。
	/// 确定性同步模型用它下发“初始状态”（例如真实 Board 的起始棋盘），之后各端只按 tick 执行相同命令序列；
	/// 快照仅在开局、重连、中途加入与分歧重同步时使用，不随每个 tick 广播。
	/// </summary>
	public interface IMultiplayerStartSnapshotModel : IMultiplayerSyncModel
	{
		bool RequiresStartSnapshot { get; }
	}

	/// <summary>
	/// BoardLockstep（棋盘锁步）：面向真实 Board 的确定性锁步。
	/// 所有端从同一初始快照 + 同一随机种子出发，按房主定序的命令流在每个 tick 本地执行相同命令并推进模拟；
	/// 周期性校验状态哈希，分歧时通过快照重同步；全量快照只用于开局、重连、中途加入与失配修复（不随 tick 下发）。
	/// </summary>
	public sealed class BoardLockstepSyncModel : IMultiplayerStartSnapshotModel
	{
		public string Id { get { return MultiplayerSyncModels.BoardLockstep; } }
		public bool RequiresDeterministicSimulation { get { return true; } }
		public bool SupportsSnapshotResync { get { return true; } }
		public bool SupportsReconnect { get { return true; } }
		public bool RequiresStartSnapshot { get { return true; } }

		public long ScheduleTick(long theCurrentTick, int theInputDelayTicks)
		{
			int delay = theInputDelayTicks < 1 ? 1 : theInputDelayTicks;
			return theCurrentTick + delay;
		}

		public bool ShouldHashTick(long theTick, int theHashIntervalTicks)
		{
			int interval = theHashIntervalTicks <= 0 ? 10 : theHashIntervalTicks;
			return theTick > 0 && (theTick % interval) == 0;
		}
	}

	public static class MultiplayerSyncModels
	{
		public const string HostOrderedReplicated = "host_ordered_replicated";
		/// <summary>房主独占模拟、客户端只应用每 tick 权威快照（MP-10）。模式需关闭 RequiresDeterministicSimulation 并声明支持。</summary>
		public const string HostAuthoritative = "host_authoritative";
		/// <summary>棋盘确定性锁步：各端本地执行同一命令流；快照仅用于开局/重连/中途加入/失配重同步。</summary>
		public const string BoardLockstep = "board_lockstep";

		private static readonly HostOrderedReplicatedSyncModel sOrdered = new HostOrderedReplicatedSyncModel();
		private static readonly HostAuthoritativeSyncModel sAuthoritative = new HostAuthoritativeSyncModel();
		private static readonly BoardLockstepSyncModel sBoardLockstep = new BoardLockstepSyncModel();
		private static readonly object sLock = new object();
		private static readonly List<KeyValuePair<string, IMultiplayerSyncModel>> sCustom = new List<KeyValuePair<string, IMultiplayerSyncModel>>();

		public static IMultiplayerSyncModel Resolve(string theId)
		{
			if (string.IsNullOrEmpty(theId)) return null;
			if (string.Equals(theId, HostOrderedReplicated, StringComparison.OrdinalIgnoreCase)) return sOrdered;
			if (string.Equals(theId, HostAuthoritative, StringComparison.OrdinalIgnoreCase)) return sAuthoritative;
			if (string.Equals(theId, BoardLockstep, StringComparison.OrdinalIgnoreCase)) return sBoardLockstep;
			lock (sLock)
			{
				for (int i = 0; i < sCustom.Count; i++)
					if (string.Equals(sCustom[i].Key, theId, StringComparison.OrdinalIgnoreCase)) return sCustom[i].Value;
			}
			return null;
		}

		public static string[] GetIds()
		{
			lock (sLock)
			{
			string[] ids = new string[sCustom.Count + 3];
			ids[0] = HostOrderedReplicated;
			ids[1] = HostAuthoritative;
			ids[2] = BoardLockstep;
			for (int i = 0; i < sCustom.Count; i++) ids[i + 3] = sCustom[i].Key;
			return ids;
			}
		}

		internal static bool Register(string theOwnerId, IMultiplayerSyncModel theModel, out string theError)
		{
			theError = null;
			if (theModel == null) { theError = "同步模型为空"; return false; }
			string id = theModel.Id ?? string.Empty;
			if (string.IsNullOrWhiteSpace(id) || id.Length > 64) { theError = "同步模型 Id 非法"; return false; }
			if (string.Equals(id, HostOrderedReplicated, StringComparison.OrdinalIgnoreCase)
				|| string.Equals(id, HostAuthoritative, StringComparison.OrdinalIgnoreCase)
				|| string.Equals(id, BoardLockstep, StringComparison.OrdinalIgnoreCase)) { theError = "不能覆盖内置同步模型"; return false; }
			int colon = id.IndexOf(':');
			if (colon <= 0 || colon >= id.Length - 1 || !string.Equals(id.Substring(0, colon), theOwnerId, StringComparison.OrdinalIgnoreCase))
			{
				theError = "自定义同步模型 Id 必须为 <owner>:<name> 形式并归属当前 MOD";
				return false;
			}
			lock (sLock)
			{
				for (int i = 0; i < sCustom.Count; i++)
				{
					if (!string.Equals(sCustom[i].Key, id, StringComparison.OrdinalIgnoreCase)) continue;
					sCustom[i] = new KeyValuePair<string, IMultiplayerSyncModel>(id, theModel);
					return true;
				}
				sCustom.Add(new KeyValuePair<string, IMultiplayerSyncModel>(id, theModel));
			}
			return true;
		}

		internal static int RemoveByOwner(string theOwnerId)
		{
			if (string.IsNullOrEmpty(theOwnerId)) return 0;
			lock (sLock)
			{
				int removed = 0;
				for (int i = sCustom.Count - 1; i >= 0; i--)
				{
					string id = sCustom[i].Key ?? string.Empty;
					int colon = id.IndexOf(':');
					if (colon > 0 && string.Equals(id.Substring(0, colon), theOwnerId, StringComparison.OrdinalIgnoreCase)) { sCustom.RemoveAt(i); removed++; }
				}
				return removed;
			}
		}
	}
}
