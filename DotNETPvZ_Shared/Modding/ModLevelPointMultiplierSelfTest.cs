using System;
using System.Text;

namespace Lawn.Modding
{
	internal static class ModLevelPointMultiplierSelfTest
	{
		private const string OwnerA = "point_selftest_a";
		private const string OwnerB = "point_selftest_b";
		private const string OwnerC = "point_selftest_c";
		private static ModOwner Own(string id) { return new ModOwner(id, id, typeof(ModLevelPointMultiplierSelfTest).Assembly); }

		internal static bool Run(StringBuilder theReport)
		{
			int passed = 0, failed = 0; string fail = null;
			Action<bool, string> Expect = (ok, name) => { if (ok) passed++; else { failed++; fail = (fail == null ? string.Empty : fail + ", ") + name; } };
			const string levelKey = "point_selftest.custom_level";
			try
			{
				ModLevelRegistry.UnregisterByOwner(OwnerA); ModLevelRegistry.UnregisterByOwner(OwnerB); ModLevelRegistry.UnregisterByOwner(OwnerC);
				float z, e, eff; string owner;
				// 自定义关卡定义字段注册（4×4 => 僵尸点数4倍，精英原始4倍，精英总倍率16倍）
				ModLevelDefinition level;
				using (ModContext.Activate(Own(OwnerA)))
				{
					level = ModLevelRegistry.Register(new ModLevelDefinition { Id = levelKey, Name = "倍率测试关", Category = ModLevelCategory.MiniGame, TemplateGameMode = (int)GameMode.GAMEMODE_CHALLENGE_WAR_AND_PEAS_2, ZombiePointsMultiplier = 4f, ElitePointsMultiplier = 4f });
				}
				bool hit = ModLevelRegistry.TryGetPointMultipliersForContext((int)GameMode.GAMEMODE_CHALLENGE_WAR_AND_PEAS_2, 1, levelKey, out z, out e, out owner);
				bool effHit = ModLevelRegistry.TryGetEffectivePointMultipliersForContext((int)GameMode.GAMEMODE_CHALLENGE_WAR_AND_PEAS_2, 1, levelKey, out z, out e, out eff, out owner);
				Expect(level != null && hit && effHit && z == 4f && e == 4f && eff == 16f && owner == OwnerA, "custom level definition fields register 4x zombie / 4x elite; effective elite multiplier = 4*4=16");
				Expect(ModLevelRegistry.ScaleZombiePoints(3, z) == 12 && ModLevelRegistry.ScaleElitePoints(1, z, e) == 16 && ModLevelRegistry.ScaleElitePoints(2, z, e) == 32 && ModLevelRegistry.ScaleElitePoints(3, z, e) == 48 && ModLevelRegistry.ScaleElitePoints(5, 1f, 1f) == 5,
					"scaling formulas: zombiePoints*=Z, elitePoints=E*Z*M");
				Expect(ModLevelRegistry.TryGetPointMultipliers(levelKey, out z, out e, out owner) && z == 4f && e == 4f, "exact key query returns registered raw multipliers");

				// 其它 MOD 可通过注册项覆盖自定义关卡；Priority 大者胜，同优先级后注册胜
				using (ModContext.Activate(Own(OwnerB))) ModLevelRegistry.RegisterPointMultipliers(levelKey, 2f, 3f, 1);
				ModLevelRegistry.TryGetEffectivePointMultipliersForContext((int)GameMode.GAMEMODE_CHALLENGE_WAR_AND_PEAS_2, 1, levelKey, out z, out e, out eff, out owner);
				Expect(owner == OwnerB && z == 2f && e == 3f && eff == 6f, "other MOD overrides another MOD custom level with higher priority: 2*3=6");
				using (ModContext.Activate(Own(OwnerC))) ModLevelRegistry.RegisterPointMultipliers(new ModLevelPointMultiplier { LevelKey = levelKey, ZombiePointsMultiplier = 1.5f, ElitePointsMultiplier = 2f, Priority = 5 });
				ModLevelRegistry.TryGetEffectivePointMultipliersForContext((int)GameMode.GAMEMODE_CHALLENGE_WAR_AND_PEAS_2, 1, levelKey, out z, out e, out eff, out owner);
				Expect(owner == OwnerC && z == 1.5f && e == 2f && eff == 3f, "highest priority wins; raw elite and effective elite multipliers kept separate");
				Expect(ModLevelRegistry.ScaleZombiePoints(3, 1.5f) == 5 && ModLevelRegistry.ScaleElitePoints(1, 1.5f, 2f) == 3, "fractional multipliers round AwayFromZero (3*1.5=5, 1*1.5*2=3)");
				// 非法输入原子拒绝
				bool rejected = false;
				using (ModContext.Activate(Own(OwnerA)))
				{
					try { ModLevelRegistry.RegisterPointMultipliers(levelKey, -1f, 2f, 99); } catch (ArgumentException) { rejected = true; }
					try { ModLevelRegistry.RegisterPointMultipliers(levelKey, float.NaN, 2f, 99); } catch (ArgumentException) { rejected = true; }
					try { ModLevelRegistry.Register(new ModLevelDefinition { Id = "point_selftest.bad", TemplateGameMode = 16, ElitePointsMultiplier = float.PositiveInfinity }); } catch (ArgumentException) { rejected = true; }
				}
				ModLevelRegistry.TryGetPointMultipliers(levelKey, out z, out e, out owner);
				Expect(rejected && owner == OwnerC && z == 1.5f && e == 2f, "negative/NaN/Infinity multipliers rejected atomically");
				// 清除上层回退下一个 MOD；移除 Owner 清理全部
				using (ModContext.Activate(Own(OwnerC))) ModLevelRegistry.ClearPointMultipliers(levelKey);
				ModLevelRegistry.TryGetPointMultipliers(levelKey, out z, out e, out owner);
				Expect(owner == OwnerB && z == 2f && e == 3f, "clearing top registration falls back to next MOD");
				using (ModContext.Activate(Own(OwnerB))) ModLevelRegistry.ClearPointMultipliers(levelKey);
				ModLevelRegistry.TryGetPointMultipliers(levelKey, out z, out e, out owner);
				Expect(owner == OwnerA && z == 4f && e == 4f, "clearing other MOD falls back to owning level definition fields");

				// 原版关卡：冒险关号键、模式键、上下文优先级 customId > adventure:N > mode
				string advKey = ModLevelSpawnApi.AdventureLevelKey(5);
				string modeKey = ModLevelSpawnApi.GameModeKey(GameMode.GAMEMODE_ADVENTURE);
				using (ModContext.Activate(Own(OwnerB)))
				{
					ModLevelRegistry.RegisterPointMultipliers(advKey, 4f, 4f);
					ModLevelRegistry.RegisterPointMultipliers(modeKey, 3f, 2f);
				}
				ModLevelRegistry.TryGetEffectivePointMultipliersForContext((int)GameMode.GAMEMODE_ADVENTURE, 5, null, out z, out e, out eff, out owner);
				Expect(owner == OwnerB && z == 4f && e == 4f && eff == 16f, "vanilla adventure level 5 key gets independent 4x/4x -> effective elite 16x");
				ModLevelRegistry.TryGetEffectivePointMultipliersForContext((int)GameMode.GAMEMODE_ADVENTURE, 9, null, out z, out e, out eff, out owner);
				Expect(owner == OwnerB && z == 3f && e == 2f && eff == 6f, "vanilla mode key fallback applies to other adventure levels: 3*2=6");
				ModLevelRegistry.TryGetEffectivePointMultipliersForContext((int)GameMode.GAMEMODE_ADVENTURE, 5, "other_mod.unregistered_custom", out z, out e, out eff, out owner);
				Expect(z == 4f && e == 4f && eff == 16f && owner == OwnerB, "customId without rule falls back to adventure level key");
				using (ModContext.Activate(Own(OwnerC))) ModLevelRegistry.RegisterPointMultipliers("other_mod.unregistered_custom", 5f, 1.2f);
				ModLevelRegistry.TryGetEffectivePointMultipliersForContext((int)GameMode.GAMEMODE_ADVENTURE, 5, "other_mod.unregistered_custom", out z, out e, out eff, out owner);
				Expect(owner == OwnerC && z == 5f && e == 1.2f && Math.Abs(eff - 6f) < 0.001f, "context specificity customId > adventure:N > mode");
				// 默认未注册 1/1/1；0倍率合法
				ModLevelRegistry.TryGetEffectivePointMultipliersForContext((int)GameMode.GAMEMODE_CHALLENGE_BEGHOULED, 1, null, out z, out e, out eff, out owner);
				Expect(z == 1f && e == 1f && eff == 1f && owner == null, "unregistered level defaults to 1x/1x/effective1x");
				using (ModContext.Activate(Own(OwnerC))) ModLevelRegistry.RegisterPointMultipliers("zero_level", 0f, 4f);
				ModLevelRegistry.TryGetEffectivePointMultipliersForContext(0, 1, "zero_level", out z, out e, out eff, out owner);
				Expect(z == 0f && e == 4f && eff == 0f && ModLevelRegistry.ScaleZombiePoints(10, z) == 0 && ModLevelRegistry.ScaleElitePoints(3, z, e) == 0, "zero multipliers allowed: zombie budget 0 and effective elite multiplier 0");
				// UnregisterByOwner 清理关卡字段及注册项
				ModLevelRegistry.UnregisterByOwner(OwnerA);
				ModLevelRegistry.TryGetEffectivePointMultipliersForContext((int)GameMode.GAMEMODE_CHALLENGE_WAR_AND_PEAS_2, 1, levelKey, out z, out e, out eff, out owner);
				Expect(z == 1f && e == 1f && eff == 1f && owner == null, "UnregisterByOwner removes level and its point multiplier entry");

				// 动态僵尸点数/精英点数与原版 mZombieValue 覆盖自检
				using (ModContext.Activate(Own(OwnerA)))
				{
					ModContentRegistry.RegisterZombieArchetype(new ModZombieArchetypeDefinition { Id = "dynamic_z", Name = "动态点数僵尸", BaseZombieType = 0, ElitePoints = 0, ZombiePoints = 2 });
				}
				int dzId = ModContentRegistry.GetZombieArchetypeId(OwnerA + ":dynamic_z");
				ModZombieArchetypeDefinition dzDef = ModContentRegistry.GetZombieArchetype(dzId);
				dzDef.ZombiePointsProvider = delegate(ModZombiePointContext c) { return c.Wave >= 5 ? 6 : 3; };
				Expect(ModContentRegistry.GetZombiePoints(dzId, null, 2) == 3 && ModContentRegistry.GetZombiePoints(dzId, null, 8) == 6 && ModContentRegistry.GetZombiePoints(dzId) == 3, "ZombiePointsProvider dynamically overrides static ZombiePoints by context/wave");
				dzDef.ZombiePointsProvider = delegate(ModZombiePointContext c) { return -1; };
				Expect(ModContentRegistry.GetZombiePoints(dzId) == 2, "negative provider result falls back to static ZombiePoints");

				using (ModContext.Activate(Own(OwnerA)))
				{
					ModContentRegistry.RegisterZombieArchetype(new ModZombieArchetypeDefinition { Id = "dynamic_e", Name = "动态精英点数", BaseZombieType = 0, ElitePoints = 2, ZombiePoints = 4, ParentArchetypeId = "dynamic_z" });
				}
				int deId = ModContentRegistry.GetZombieArchetypeId(OwnerA + ":dynamic_e");
				ModZombieArchetypeDefinition deDef = ModContentRegistry.GetZombieArchetype(deId);
				deDef.ElitePointsProvider = delegate(ModZombiePointContext c) { return c.Wave + 10; };
				Expect(ModContentRegistry.GetElitePoints(deId, null, 3) == 13 && ModContentRegistry.GetElitePoints(deId, null, 0) == 10 && ModContentRegistry.GetZombiePoints(deId, null, 3) == 0, "ElitePointsProvider changes elite cost dynamically while elite identity/ZombiePoints=0 stays fixed");

				ZombieDefinition normalZd = Zombie.GetZombieDefinition(ZombieType.ZOMBIE_NORMAL);
				int staticNormal = normalZd != null ? normalZd.mZombieValue : 1;
				int t1 = ModContentRegistry.RegisterVanillaZombiePointsProvider(ZombieType.ZOMBIE_NORMAL, delegate(ModZombiePointContext c) { return 7; }, 0);
				int t2 = ModContentRegistry.RegisterVanillaZombiePointsProvider(ZombieType.ZOMBIE_NORMAL, delegate(ModZombiePointContext c) { return c.Wave + 20; }, 5);
				Expect(ModContentRegistry.GetVanillaZombiePoints(ZombieType.ZOMBIE_NORMAL, null, 1) == 21, "vanilla mZombieValue provider priority higher wins (wave+20=21)");
				ModContentRegistry.UnregisterVanillaZombiePointsProvider(t2);
				Expect(ModContentRegistry.GetVanillaZombiePoints(ZombieType.ZOMBIE_NORMAL, null, 1) == 7, "unregister higher provider falls back to lower provider (7)");
				ModContentRegistry.UnregisterVanillaZombiePointsProvider(t1);
				Expect(ModContentRegistry.GetVanillaZombiePoints(ZombieType.ZOMBIE_NORMAL, null, 1) == staticNormal, "unregister all vanilla providers restores static mZombieValue");
			}
			catch (Exception ex) { failed++; fail = "exception: " + ex.GetType().Name + ": " + ex.Message; }
			finally
			{
				try { ModLevelRegistry.UnregisterByOwner(OwnerA); } catch { }
				try { ModLevelRegistry.UnregisterByOwner(OwnerB); } catch { }
				try { ModLevelRegistry.UnregisterByOwner(OwnerC); } catch { }
				try { ModContentRegistry.ClearAllVanillaZombiePointsProviders(); } catch { }
				try { ModContentRegistry.UnregisterByOwner(OwnerA); } catch { }
			}
			theReport.AppendLine("关卡点数倍率注册 API 自检: " + (failed == 0 ? "通过" : "失败！") + " (" + passed + " passed, " + failed + " failed)" + (fail != null ? " [" + fail + "]" : "（自定义关卡字段与注册项 / 跨MOD覆盖 / Priority与后注册 / 原始精英倍率与总倍率=僵尸×精英 / 四舍五入缩放 / 非法值原子拒绝 / Clear回退 / 冒险关号键 / GameMode键 / customId>关号>模式 / 默认1倍 / 0倍率 / Owner清理 / 原型与原版mZombieValue动态点数）"));
			return failed == 0;
		}
	}
}
