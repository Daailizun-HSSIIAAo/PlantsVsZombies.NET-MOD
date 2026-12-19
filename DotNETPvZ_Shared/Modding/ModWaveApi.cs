// ============================================================================
// 只读波次规划查询：波数、每波原版僵尸点数预算、每波计划怪名单快照。
// 预算在 Board.PickZombieWaves 规划时持久化；旧存档/未初始化时按同一公式懒重算。
// ============================================================================
using System;

namespace Lawn.Modding
{
	public static class ModWaveApi
	{
		/// <summary>本关总波数（Board.mNumWaves）。无波次关卡为 0。</summary>
		public static int GetNumWaves(object theBoard)
		{
			Board board = theBoard as Board;
			return board != null ? board.mNumWaves : 0;
		}

		/// <summary>
		/// 指定波次的原版僵尸点数预算（规划时实际用于随机出怪的预算值）。
		/// 旧存档/未初始化时按同一规划公式懒重算并缓存；越界或无效棋盘返回 0。
		/// </summary>
		public static int GetWaveZombiePoints(object theBoard, int theWaveIndex)
		{
			Board board = theBoard as Board;
			if (board == null || theWaveIndex < 0 || theWaveIndex >= board.mNumWaves || theWaveIndex >= 100) return 0;
			return board.GetWaveZombiePointsAt(theWaveIndex);
		}

		/// <summary>
		/// 指定波次的计划怪类型名单快照（ZombieType 的 int，按槽位顺序，不含终止项）。
		/// 每次调用返回新数组；越界波次返回空数组。
		/// </summary>
		public static int[] GetWaveZombiePlan(object theBoard, int theWaveIndex)
		{
			Board board = theBoard as Board;
			if (board == null || theWaveIndex < 0 || theWaveIndex >= board.mNumWaves || theWaveIndex >= 100 || board.mZombiesInWave == null) return new int[0];
			int length = 0;
			int max = Math.Min(50, board.mZombiesInWave.GetLength(1));
			while (length < max && board.mZombiesInWave[theWaveIndex, length] != ZombieType.ZOMBIE_INVALID) length++;
			int[] result = new int[length];
			for (int i = 0; i < length; i++) result[i] = (int)board.mZombiesInWave[theWaveIndex, i];
			return result;
		}

		/// <summary>该僵尸是否由波次开始时的初始 mZombiesInWave 计划直接出场；false 表示关卡进行中动态出现的僵尸（召唤、墓碑、空投、额外追加等）。</summary>
		public static bool IsPredeterminedWaveSpawn(object theZombie)
		{
			Zombie z = theZombie as Zombie;
			return z != null && z.mModFromInitialWavePlan;
		}
	}
}
