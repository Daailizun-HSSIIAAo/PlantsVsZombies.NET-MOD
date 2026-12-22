// ============================================================================
// MOD 种子包（卡槽卡片）背景样式示例
//   原本的 sky_normal / violet_premium / sunflower_gold 均已并入官方内置：
//   · 普通卡：官方晴空蓝渐变（ModOfficialSeedPacketTheme.Blue）
//   · 紫卡/升级卡：官方紫晶渐变（ModOfficialSeedPacketTheme.Purple），原 violet_premium
//   · 向日葵、双子向日葵、阳光菇及产阳光自定义植物：官方鎏金渐变（ModOfficialSeedPacketTheme.Gold）
//   · Imitater 按被模仿植物获得对应官方主题，再叠加原生绿色半透明标识
// 本示例因此不再注册任何覆盖样式，加载后直接展示官方内置效果。
// 需要替换官方样式时，在 OnModLoaded 中调用 ModSeedPacketStyleRegistry.Register 即可；
// 普通 MOD 优先级（默认 0）高于官方兜底，完整示例见 docs/MOD_SEED_PACKET_STYLE_API.md。
// ============================================================================
using Lawn.Modding;

namespace SeedPacketStyleDemo
{
	public static class SeedPacketStyleDemoMod
	{
		public static void OnModLoaded(ModInfo theInfo)
		{
			// 官方内置主题自动生效；这里无需注册任何样式。
		}

		public static void OnModUnloading(ModInfo theInfo)
		{
			// 如注册了自定义覆盖，引擎会按 owner 自动清理；官方内置样式保留。
		}
	}
}
