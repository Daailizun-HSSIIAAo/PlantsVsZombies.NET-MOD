using System;

namespace Lawn
{
	
	public enum GameSelectorButtons
	{
		
		GameSelector_Adventure = 100,
		
		GameSelector_Quickplay,
		
		GameSelector_QuickplayDay,
		
		GameSelector_QuickplayNight,
		
		GameSelector_QuickplayPool,
		
		GameSelector_QuickplayFog,
		
		GameSelector_QuickplayRoof,
		
		GameSelector_QuickplayBonus,
		
		GameSelector_QuickplayBack,
		
		GameSelector_Options,
		
		GameSelector_Help,
		
		GameSelector_Quit,
		
		GameSelector_Store,
		
		GameSelector_UnlockGame,
		
		GameSelector_Almanac,
		
		GameSelector_MoreGames,
		
		GameSelector_MoreGamesBack,
		
		GameSelector_Achievements,
		
		GameSelector_AchievementsBack,
		
		GameSelector_UpdateAvailable,
		
		GameSelector_Leaderboards,
		
		GameSelector_MiniGames,
		
		GameSelector_Vasebreaker,
		
		GameSelector_IZombie,
		
		GameSelector_ZenGarden,

		GameSelector_UserDialog,

		GameSelector_ChallengePageSurvival,

		GameSelector_ChallengePageLimbo,

		/// <summary>主菜单原生入口：资源包管理（仅主菜单，不在游戏内暂停菜单出现）。</summary>
		GameSelector_ResourcePacks,

		/// <summary>主菜单原生入口：MOD 管理（安装/更新/卸载/启停/排序/档案）。</summary>
		GameSelector_ModManager,
	}
}
