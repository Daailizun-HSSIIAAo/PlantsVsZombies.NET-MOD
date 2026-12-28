// ============================================================================
// PvZ.NET 布局扩展配置（游戏侧公开 API）
//
// 供外部 MOD（例如官方「新增全集」）声明式调整少量不影响核心逻辑的布局参数：
//   ExtraSeedSlots —— 卡槽栏额外槽位数（在存档/模式原有槽位数之上追加，任意非负整数）。
//   游戏侧在创建棋盘/种子栏时读取并实际扩容 SeedBank 卡槽数组、布局与选卡上限，
//   无需 Harmony 补丁；三端同一实现。
// ============================================================================
using System;

namespace Lawn.Modding
{
	/// <summary>MOD 可声明的布局扩展参数。新棋盘在创建时读取该值（通常在 OnModLoaded / ModsLoaded 中设置）；若在棋盘已存在后修改，需调用 ModContentRegistry.ResizeSeedBankForLayout 立即同步当前棋盘。</summary>
	public static class ModLayoutConfig
	{
		/// <summary>历史兼容常量：不再强制限制为 6；实际可配置任意非负额外槽位数（仅受进程内存限制）。</summary>
		public const int MaxExtraSeedSlots = int.MaxValue;

		private static int sExtraSeedSlots;

		/// <summary>额外卡槽数（任意非负整数，负数按 0 处理；无固定上限）。</summary>
		public static int ExtraSeedSlots
		{
			get { return sExtraSeedSlots; }
			set
			{
				if (value < 0) value = 0;
				sExtraSeedSlots = value;
				ModOwnedRuntimeSettings.SetExtraSlots(value, System.Reflection.Assembly.GetCallingAssembly());
			}
		}
		internal static void RestoreOwnedExtraSlots(int v) { sExtraSeedSlots = v; }
	}
}
