using System;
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
			}
			catch (Exception ex) { failed++; theReport.AppendLine("[charm] exception: " + ex.Message); }
			theReport.AppendLine("原生植物魅惑 API 自检: " + (failed == 0 ? "通过" : "失败") + " (" + passed + " passed, " + failed + " failed)（默认普通 / Charm幂等 / Restore / 紫色染色 / 死亡与空对象拒绝）");
			return failed == 0;
		}
	}
}
