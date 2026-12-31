// ============================================================================
// ModRng：棋盘级确定性随机流公开 API。
// * 每个 (棋盘, owner, streamId) 一条独立流；同一棋盘上不同 streamId / 不同 owner
//   互不影响，不同棋盘之间不共享状态。
// * 种子 = 棋盘 mBoardRandSeed + owner + streamId 的稳定哈希（与进程/平台无关），
//   流在首次使用时懒创建；算法为 SplitMix64，状态可序列化并随存档恢复。
// * 所有入口异常隔离；非法参数只记录日志并返回安全值，不抛出。
// ============================================================================
using System;
using System.Collections.Generic;
using System.Reflection;

namespace Lawn.Modding
{
	/// <summary>
	/// 棋盘级确定性随机源。推荐用带命名空间的 streamId（如 <c>"my_mod:loot"</c>）区分用途；
	/// 相同棋盘 + 相同 owner + 相同 streamId 的抽取顺序与结果完全可复现。
	/// </summary>
	public static class ModRng
	{
		/// <summary>返回 [0, int.MaxValue) 的随机整数。</summary>
		public static int NextInt(object theBoard, string theStreamId)
		{
			return ModSimulationRuntime.RngNextInt(ModSimulationRuntime.OwnerFrom(Assembly.GetCallingAssembly()), theBoard as Board, theStreamId);
		}

		/// <summary>返回 [0, theMaxExclusive) 的随机整数（无偏拒绝采样）。theMaxExclusive &lt;= 0 时记日志并返回 0。</summary>
		public static int NextInt(object theBoard, string theStreamId, int theMaxExclusive)
		{
			return ModSimulationRuntime.RngNextInt(ModSimulationRuntime.OwnerFrom(Assembly.GetCallingAssembly()), theBoard as Board, theStreamId, theMaxExclusive);
		}

		/// <summary>返回 [theMinInclusive, theMaxExclusive) 的随机整数（无偏拒绝采样）。区间非法时记日志并返回 min。</summary>
		public static int NextInt(object theBoard, string theStreamId, int theMinInclusive, int theMaxExclusive)
		{
			return ModSimulationRuntime.RngNextInt(ModSimulationRuntime.OwnerFrom(Assembly.GetCallingAssembly()), theBoard as Board, theStreamId, theMinInclusive, theMaxExclusive);
		}

		/// <summary>返回 [0, 1) 的单精度随机数（24 位尾数精度）。</summary>
		public static float NextFloat(object theBoard, string theStreamId)
		{
			return ModSimulationRuntime.RngNextFloat(ModSimulationRuntime.OwnerFrom(Assembly.GetCallingAssembly()), theBoard as Board, theStreamId);
		}

		/// <summary>返回 [theMinInclusive, theMaxExclusive) 的单精度随机数；区间非法/NaN/无穷时记日志并返回 min。</summary>
		public static float NextFloat(object theBoard, string theStreamId, float theMinInclusive, float theMaxExclusive)
		{
			return ModSimulationRuntime.RngNextFloat(ModSimulationRuntime.OwnerFrom(Assembly.GetCallingAssembly()), theBoard as Board, theStreamId, theMinInclusive, theMaxExclusive);
		}

		/// <summary>返回 true/false（各约 50%）。</summary>
		public static bool NextBool(object theBoard, string theStreamId)
		{
			return ModSimulationRuntime.RngNextBool(ModSimulationRuntime.OwnerFrom(Assembly.GetCallingAssembly()), theBoard as Board, theStreamId);
		}

		/// <summary>按概率返回 bool：probability &lt;= 0 恒 false，&gt;= 1 恒 true，中间值取 [0,1) 随机数比较。</summary>
		public static bool NextBool(object theBoard, string theStreamId, float theProbability)
		{
			return ModSimulationRuntime.RngChance(ModSimulationRuntime.OwnerFrom(Assembly.GetCallingAssembly()), theBoard as Board, theStreamId, theProbability);
		}

		/// <summary>以 theProbability（0~1）的概率返回 true；等价于 <see cref="NextBool(object,string,float)"/>。</summary>
		public static bool Chance(object theBoard, string theStreamId, float theProbability)
		{
			return ModSimulationRuntime.RngChance(ModSimulationRuntime.OwnerFrom(Assembly.GetCallingAssembly()), theBoard as Board, theStreamId, theProbability);
		}

		/// <summary>用该随机流原地 Fisher–Yates 洗牌；列表为 null 或元素不足 2 个时不做任何事。</summary>
		public static void Shuffle<T>(object theBoard, string theStreamId, IList<T> theList)
		{
			ModSimulationRuntime.RngShuffle(ModSimulationRuntime.OwnerFrom(Assembly.GetCallingAssembly()), theBoard as Board, theStreamId, theList);
		}

		/// <summary>读取流的内部状态（不透明字符串，格式 <c>r1:&lt;16 位十六进制&gt;</c>）；流不存在或未保存过时返回 null。</summary>
		public static string GetState(object theBoard, string theStreamId)
		{
			return ModSimulationRuntime.RngGetState(ModSimulationRuntime.OwnerFrom(Assembly.GetCallingAssembly()), theBoard as Board, theStreamId);
		}

		/// <summary>把流恢复到先前 <see cref="GetState"/> 保存的状态（流不存在则创建）；状态字符串非法时记日志并返回 false。</summary>
		public static bool SetState(object theBoard, string theStreamId, string theState)
		{
			return ModSimulationRuntime.RngSetState(ModSimulationRuntime.OwnerFrom(Assembly.GetCallingAssembly()), theBoard as Board, theStreamId, theState);
		}

		/// <summary>流是否已存在（运行时已创建或存在尚未消费的存档快照）。</summary>
		public static bool HasStream(object theBoard, string theStreamId)
		{
			return ModSimulationRuntime.RngHasStream(ModSimulationRuntime.OwnerFrom(Assembly.GetCallingAssembly()), theBoard as Board, theStreamId);
		}

		/// <summary>移除运行时流与对应的存档快照；下次使用时按种子重新开始。</summary>
		public static bool RemoveStream(object theBoard, string theStreamId)
		{
			return ModSimulationRuntime.RngRemoveStream(ModSimulationRuntime.OwnerFrom(Assembly.GetCallingAssembly()), theBoard as Board, theStreamId);
		}

		/// <summary>重置流到初始派生种子（等价于移除后重新创建）。</summary>
		public static bool ResetStream(object theBoard, string theStreamId)
		{
			return ModSimulationRuntime.RngRemoveStream(ModSimulationRuntime.OwnerFrom(Assembly.GetCallingAssembly()), theBoard as Board, theStreamId);
		}
	}
}
