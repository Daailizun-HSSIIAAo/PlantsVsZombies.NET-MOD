using System;
using System.Collections.Generic;
using Lawn;
using Lawn.Modding;

namespace AnimTrackDemo
{
	public static class AnimTrackDemoMod
	{
		private const string ModId = "anim_track_demo";
		private static int sCrackedConeArchetypeId;
		private static bool sConeHidden;

		public static void OnModLoaded(ModInfo theInfo)
		{
			ModZombieArchetypeDefinition def = new ModZombieArchetypeDefinition();
			def.Id = "cracked_cone";
			def.Name = "裂甲路障";
			def.BaseZombieType = (int)ZombieType.ZOMBIE_TRAFFIC_CONE;
			def.ElitePoints = 1;
			def.HealthScale = 1f;
			def.SpeedScale = 1f;
			// 定义级轨道规则：路障僵尸一刷出即换用原版第二档受损路障图，并隐藏头发轨。
			def.TrackRules = new List<ModTrackRule>
			{
				new ModTrackRule { TrackName = "anim_cone", ImageOverrideId = "IMAGE_REANIM_ZOMBIE_CONE2" },
				new ModTrackRule { TrackName = "anim_hair", Hide = true }
			};
			sCrackedConeArchetypeId = ModContentRegistry.RegisterZombieArchetype(def);
			ModMenuRegistry.RegisterItem(ModId + ".spawn", "生成一只裂甲路障（动画轨道示例）", SpawnExample, ModMenuScope.InGame);
			ModMenuRegistry.RegisterItem(ModId + ".toggle_cone", "切换裂甲路障的路障轨显隐", ToggleCone, ModMenuScope.InGame);
		}

		public static void OnModUnloading(ModInfo theInfo)
		{
			ModMenuRegistry.UnregisterItem(ModId + ".spawn");
			ModMenuRegistry.UnregisterItem(ModId + ".toggle_cone");
		}

		private static void SpawnExample()
		{
			object board = ModSceneQuery.CurrentBoard();
			if (board == null || sCrackedConeArchetypeId <= 0) return;
			ModContentRegistry.SpawnZombieAt(board, 2, 760, sCrackedConeArchetypeId);
		}

		private static void ToggleCone()
		{
			ModZombieView[] zombies = ModSceneApi.GetZombies(null);
			sConeHidden = !sConeHidden;
			for (int i = 0; i < zombies.Length; i++)
			{
				if (zombies[i].ArchetypeId != sCrackedConeArchetypeId) continue;
				// 运行时单体覆盖：后调用者胜，可随时用 ModAnimTrackApi 查询/恢复（临时状态不入存档）。
				if (sConeHidden) ModAnimTrackApi.HideTrack(zombies[i].Zombie, "anim_cone");
				else
				{
					ModAnimTrackApi.ShowTrack(zombies[i].Zombie, "anim_cone");
					ModAnimTrackApi.SetTrackImageOverride(zombies[i].Zombie, "anim_cone", "IMAGE_REANIM_ZOMBIE_CONE2");
				}
			}
		}
	}
}
