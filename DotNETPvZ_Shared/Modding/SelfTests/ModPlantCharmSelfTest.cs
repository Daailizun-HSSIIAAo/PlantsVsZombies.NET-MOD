using System;
using System.Collections.Generic;
using System.Runtime.Serialization;
using System.Text;
using Lawn;
using Sexy;
using Sexy.TodLib;

namespace Lawn.Modding
{
	internal static class ModPlantCharmSelfTest
	{
		public static bool Run(StringBuilder theReport)
		{
			int passed = 0, failed = 0;
			Action<bool> expect = ok => { if (ok) passed++; else failed++; };
			try
			{
				Plant p = (Plant)FormatterServices.GetUninitializedObject(typeof(Plant));
				p.mDead = false; p.mPlantHealth = 300; p.mMindControlled = false;
				expect(p.mMindControlled == false && !ModPlantCharmApi.IsCharmed(p) && !ModPlantCharmApi.Restore(p));
				expect(ModPlantCharmApi.Charm(p) && p.mMindControlled && ModPlantCharmApi.IsCharmed(p));
				expect(ModPlantCharmApi.Charm(p) && ModPlantCharmApi.IsCharmed(p)); // 幂等
				Reanimation body = (Reanimation)FormatterServices.GetUninitializedObject(typeof(Reanimation));
				body.mColorOverride = new SexyColor(255, 255, 255);
				expect(PlantCharmSystem.ApplyCharmTint(p, body) && body.mColorOverride.mRed == 128 && body.mColorOverride.mGreen == 64 && body.mColorOverride.mBlue == 192);
				expect(ModPlantCharmApi.Restore(p) && !p.mMindControlled && !ModPlantCharmApi.IsCharmed(p) && !ModPlantCharmApi.Restore(p));
				expect(PlantCharmSystem.ApplyCharmTint(p, body) == false);
				p.mDead = true;
				expect(!ModPlantCharmApi.Charm(p) && !p.mMindControlled);
				expect(ModPlantCharmApi.Charm(null) == false && ModPlantCharmApi.Restore(null) == false && ModPlantCharmApi.IsCharmed(null) == false);

				// 回归：普通（未魅惑）投手的射击计数只能由原版 UpdateShooting 单次推进。
				// 魅惑反向索敌的 normal fallback 曾对普通植物额外调用纯动画递减，偶数初始计数的投手因此跳过 Fire 帧。
				Board emptyBoard = (Board)FormatterServices.GetUninitializedObject(typeof(Board));
				emptyBoard.mPlants = new List<Plant>(); emptyBoard.mZombies = new List<Zombie>();
				LawnApp fakeApp = (LawnApp)FormatterServices.GetUninitializedObject(typeof(LawnApp));
				SeedType[] shooterTypes = new[] { SeedType.SEED_CABBAGEPULT, SeedType.SEED_KERNELPULT, SeedType.SEED_MELONPULT, SeedType.SEED_WINTERMELON, SeedType.SEED_PEASHOOTER };
				bool counterPreserved = true;
				for (int i = 0; i < shooterTypes.Length; i++)
				{
					Plant normal = (Plant)FormatterServices.GetUninitializedObject(typeof(Plant));
					normal.mSeedType = shooterTypes[i]; normal.mImitaterType = SeedType.SEED_NONE; normal.mDead = false; normal.mMindControlled = false; normal.mSquished = false;
					normal.mBoard = emptyBoard; normal.mApp = fakeApp; normal.mShootingCounter = 30; normal.mCharmAttackCooldown = 0;
					PlantCharmSystem.UpdateNormalFallback(normal);
					if (normal.mShootingCounter != 30) counterPreserved = false;
				}
				expect(counterPreserved);
			}
			catch (Exception ex) { failed++; theReport.AppendLine("[charm] exception: " + ex.Message); }
			theReport.AppendLine("原生植物魅惑 API 自检: " + (failed == 0 ? "通过" : "失败") + " (" + passed + " passed, " + failed + " failed)（默认普通 / Charm幂等 / Restore / 紫色染色 / 死亡与空对象拒绝 / 普通射手与投手计数不被 fallback 重复递减）");
			return failed == 0;
		}
	}
}
