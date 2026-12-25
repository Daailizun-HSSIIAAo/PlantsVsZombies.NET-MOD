using System;
using System.Collections.Generic;
using Lawn.Modding;
using Sexy;

namespace ArtFxDemo
{
	/// <summary>
	/// Minimal event-driven Art/FX sample: no Harmony patches and no engine types are
	/// required in the MOD. Build this project and copy its folder under the game's
/// Mods directory (including art/images/fx/star.png and mod.json).
	/// </summary>
	public static class ArtFxDemoMod
	{
		private static bool sRegistered;

		public static void OnModLoaded(ModInfo theInfo)
		{
			if (sRegistered) return;
			sRegistered = true;
			ModArtRegistry.RegisterArt(new ModArtDefinition
			{
				Id = "star", Name = "Demo star", Path = "fx/star.png", FrameWidth = 1, FrameHeight = 1
			});
			ModParticleRegistry.RegisterParticle(new ModParticleDefinition
			{
				Id = "spark", Name = "Demo spark",
				Emitters = new List<ModParticleEmitter>
				{
					new ModParticleEmitter
					{
						Name = "body", ImageId = "star", ImageRow = 0, ImageCol = 0, ImageFrames = 1,
						EmitterType = ModParticleEmitterType.Circle,
						SystemDuration = new List<ModKeyframe> { new ModKeyframe { Time = 0f, Value = 2f } },
						SpawnMinActive = 3, SpawnMaxActive = 8, SpawnMaxLaunched = 12,
						EmitterRadius = new List<ModKeyframe> { new ModKeyframe { Time = 0f, Value = 28f } },
						ParticleDuration = new List<ModKeyframe> { new ModKeyframe { Time = 0f, Value = 1.2f } },
						LaunchSpeed = 0.35f, LaunchAngle = 20f,
						SystemRed = new List<ModKeyframe> { new ModKeyframe { Time = 0f, Value = 1f } },
						SystemAlpha = new List<ModKeyframe> { new ModKeyframe { Time = 0f, Value = 1f }, new ModKeyframe { Time = 1f, Value = 0f } }
					}
				}
			});
			ModEffects.RegisterParticleEffect(new ModParticleEffectDefinition
			{
				Id = "celebrate", Name = "Demo burst", ImageId = "star",
				MinDurationMs = 400, MaxDurationMs = 800, MinParticles = 6, MaxParticles = 12,
				MinSpeed = 25, MaxSpeed = 75, Gravity = 25f
			});
			ModLevelEventApi.LevelStarted += OnLevelStarted;
			ModEvents.UIDraw += OnUIDraw;
		}

		private static void OnLevelStarted(object theSender, ModBoardEventArgs theArgs)
		{
			ModEffects.PlayParticleEffect("celebrate", 420f, 260f);
			ModParticleApi.SpawnParticle("spark", 420, 260);
		}

		private static void OnUIDraw(object theSender, ModDrawEventArgs theArgs)
		{
			ModDrawApi.FillRect(16, 16, 210, 42, new SexyColor(20, 28, 42, 220));
			ModDrawApi.DrawImageStretched("star", 24, 22, 30, 30);
			ModDrawApi.DrawText("Art / FX API Demo", 62, 28, new SexyColor(255, 224, 120));
		}
	}
}
