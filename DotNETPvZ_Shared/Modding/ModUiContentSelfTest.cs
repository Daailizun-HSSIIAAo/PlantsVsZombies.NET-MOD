using System;
using System.Runtime.Serialization;
using System.Text;
using Lawn;

namespace Lawn.Modding
{
	internal static class ModUiContentSelfTest
	{
		internal static bool Run(StringBuilder theReport)
		{
			int passed = 0, failed = 0;
			string error = null;
			try
			{
				using (ModContext.Activate(new ModOwner("ui_selftest", "UiSelfTest", typeof(ModUiContentSelfTest).Assembly)))
				{
					// 自定义冒险 HUD 名称查询（自检内自注册，不依赖任何外置示例 MOD）
					ModLevelDefinition selftestLevel = new ModLevelDefinition();
					selftestLevel.Id = "selftest.level.name";
					selftestLevel.Name = "自检关卡名称";
					selftestLevel.Category = ModLevelCategory.Adventure;
					selftestLevel.AdventureTemplateLevel = 1;
					ModLevelRegistry.Register(selftestLevel);
					string name = ModLevelRegistry.GetLevelName("selftest.level.name");
					if (name == "自检关卡名称" && ModLevelRegistry.GetLevelName("no.such.level") == null && ModLevelRegistry.GetLevelName(null) == null) passed++; else failed++;
					// 自定义冒险主界面编号与原版一样逢十进一：6-1…6-10 → 7-1…7-10 → 8-1…
					if (ModLevelRegistry.GetAdventureStageCode(1) == "6-1" && ModLevelRegistry.GetAdventureStageCode(10) == "6-10" && ModLevelRegistry.GetAdventureStageCode(11) == "7-1" && ModLevelRegistry.GetAdventureStageCode(12) == "7-2" && ModLevelRegistry.GetAdventureStageCode(20) == "7-10" && ModLevelRegistry.GetAdventureStageCode(21) == "8-1" && ModLevelRegistry.GetAdventureStageCode(40) == "9-10") passed++; else failed++;
					// 僵尸原型着色字段：应用定义后设置，切换为纯白定义后清除（实际渲染由 Zombie.Draw 每帧相乘）
					ModZombieArchetypeDefinition tinted = new ModZombieArchetypeDefinition { Id = "selftest.tint.zombie", Name = "着色测试", BaseZombieType = 0, HealthScale = 1f, SpeedScale = 1f, TintR = 100, TintG = 150, TintB = 200, TintA = 120 };
					ModZombieArchetypeDefinition plain = new ModZombieArchetypeDefinition { Id = "selftest.tint.plain", Name = "纯白测试", BaseZombieType = 0, HealthScale = 1f, SpeedScale = 1f };
					int tintId, plainId;
					tintId = ModContentRegistry.RegisterZombieArchetype(tinted);
					plainId = ModContentRegistry.RegisterZombieArchetype(plain);
					Zombie z = (Zombie)FormatterServices.GetUninitializedObject(typeof(Zombie));
					z.mBodyHealth = 300;
					z.mVelX = 1f;
					ModContentRegistry.ApplyZombieArchetype(z, tintId);
					bool applied = z.mModHasTint && z.mModTintR == 100 && z.mModTintG == 150 && z.mModTintB == 200 && z.mModTintA == 120;
					ModContentRegistry.ApplyZombieArchetype(z, plainId);
					bool cleared = !z.mModHasTint && z.mModTintR == 255 && z.mModTintG == 255 && z.mModTintB == 255 && z.mModTintA == 255;
					if (applied && cleared) passed++; else failed++;
					z.mModZombieDefId = tintId; // 模拟读档恢复 mModZombieDefId 后重套着色
					ModContentRegistry.ReapplyZombieTintFromArchetype(z);
					if (z.mModHasTint && z.mModTintR == 100 && z.mModTintG == 150 && z.mModTintB == 200 && z.mModTintA == 120) passed++; else failed++;
				}
			}
			catch (Exception ex)
			{
				failed++; error = ex.Message;
			}
			bool ok = failed == 0;
			theReport.AppendLine("关卡名/僵尸着色自检: " + (ok ? "通过" : "失败！") + " (" + passed + " passed, " + failed + " failed)" + (error != null ? " [" + error + "]" : "（自定义关卡名查询 / 6-1…6-10→7-1逢十进一编号 / 原型着色应用与清除 / 读档重套着色）"));
			return ok;
		}
	}
}
