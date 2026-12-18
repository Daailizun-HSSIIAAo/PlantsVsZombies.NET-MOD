// ============================================================================
// 轻量场景状态查询（P0 仅提供当前棋盘/卡槽/阳光/波次等基础标量；
// 完整实体枚举与实体句柄属于 P1 的公开 ModSceneApi，不在本文件冒充完成）
// ============================================================================
namespace Lawn.Modding
{
	public static class ModSceneQuery
	{
		public static object CurrentBoard() { return ModDebugApi.CurrentBoard; }
		public static int CardSlots(object theBoard) { Board b = theBoard as Board; return b != null && b.mSeedBank != null ? b.mSeedBank.mNumPackets : 0; }
		public static int Sun(object theBoard) { Board b = theBoard as Board; return b != null ? b.mSunMoney : 0; }
		public static int Wave(object theBoard) { Board b = theBoard as Board; return b != null ? b.mCurrentWave : 0; }
		public static int Level(object theBoard) { Board b = theBoard as Board; return b != null ? b.mLevel : 0; }
	}
}
