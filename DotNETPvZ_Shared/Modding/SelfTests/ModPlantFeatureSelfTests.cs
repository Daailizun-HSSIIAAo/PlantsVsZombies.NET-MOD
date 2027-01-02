// ============================================================================
// MOD 植物/卡槽/阳光特性 API 自检合集（原 9 个独立自检文件合并）。
// 各测试类保持原类名与命名空间，测试项与断言内容不变。
// ============================================================================

using System;
using System.Collections.Generic;
using System.Reflection;
using System.Runtime.Serialization;
using System.Text;
using Lawn;

// ============================================================================
// 源文件：ModSeedPacketStatsSelfTest.cs
// ============================================================================
namespace Lawn.Modding
{
	/// <summary>
	/// 卡槽数值覆盖注册表（ModSeedPacketStatsRegistry）的 headless 自检：
	/// 注册校验/归属/优先级/Imitater 解析/按 owner 清理/同实例换 Id，
	/// 以及三条原版缝的回归：Plant.GetCost（费用覆盖）、Plant.GetRefreshTime（冷却覆盖与原版回退）、
	/// SeedPacket.SetPacketType（开局冷却覆盖与原版回退）。
	/// 注意：headless 模式下 GlobalStaticVars.gLawnApp / gSexyAppBase 未初始化，
	/// Plant.GetCost 的原版回退路径（读 gLawnApp.mGameMode）不可直接调用，只断言覆盖命中路径；
	/// GetRefreshTime 的原版值经静态植物表断言（不触碰 gLawnApp）。
	/// </summary>
	internal static class ModSeedPacketStatsSelfTest
	{
		private const string Owner = "packet_stats_selftest";
		private const string Ns = Owner + ":";
		private const string OtherOwner = "packet_stats_selftest_b";

		private static bool Throws<T>(Action theAction) where T : Exception
		{
			try
			{
				theAction();
				return false;
			}
			catch (T)
			{
				return true;
			}
			catch
			{
				return false;
			}
		}

		private static SeedPacket HeadlessPacket(LawnApp theApp, SeedType theType, SeedType theImitater)
		{
			SeedPacket p = (SeedPacket)FormatterServices.GetUninitializedObject(typeof(SeedPacket));
			p.mApp = theApp;
			p.mBoard = (Board)FormatterServices.GetUninitializedObject(typeof(Board));
			p.mIndex = 0;
			p.mPacketType = theType;
			p.mImitaterType = theImitater;
			p.mActive = true;
			p.mRefreshing = false;
			p.mRefreshCounter = 0;
			p.mRefreshTime = 0;
			p.mTimesUsed = 0;
			p.mOffsetY = 0;
			p.mModEntryFormIndex = 0;
			return p;
		}

		internal static bool Run(StringBuilder theReport)
		{
			int passed = 0, failed = 0;
			List<string> fails = new List<string>();
			Action<bool, string> Expect = delegate(bool ok, string name)
			{
				if (ok) passed++;
				else { failed++; fails.Add(name); }
			};

			try
			{
				using (ModContext.Activate(new ModOwner(Owner, "SeedPacketStatsSelfTest", typeof(ModSeedPacketStatsSelfTest).Assembly)))
				{
					// ---- 1) 注册校验 ----
					Expect(Throws<ArgumentNullException>(delegate { ModSeedPacketStatsRegistry.Register(null); }), "K01 null override rejected");
					Expect(Throws<ArgumentException>(delegate { ModSeedPacketStatsRegistry.Register(new ModSeedPacketStatsOverride()); }), "K02 missing id rejected");
					Expect(Throws<ArgumentException>(delegate { ModSeedPacketStatsRegistry.Register(new ModSeedPacketStatsOverride { Id = "other:stolen", SeedType = 0, SunCost = 1 }); }), "K03 foreign owner prefix rejected");
					Expect(Throws<ArgumentException>(delegate { ModSeedPacketStatsRegistry.Register(new ModSeedPacketStatsOverride { Id = "bad", SeedType = -1, SunCost = 1 }); }), "K04 negative seed type rejected");
					Expect(Throws<ArgumentException>(delegate { ModSeedPacketStatsRegistry.Register(new ModSeedPacketStatsOverride { Id = "bad", SeedType = 0, SunCost = -1 }); })
						&& Throws<ArgumentException>(delegate { ModSeedPacketStatsRegistry.Register(new ModSeedPacketStatsOverride { Id = "bad", SeedType = 0, CooldownRefreshTime = -1 }); })
						&& Throws<ArgumentException>(delegate { ModSeedPacketStatsRegistry.Register(new ModSeedPacketStatsOverride { Id = "bad", SeedType = 0, InitialRefreshTime = -1 }); }), "K05 negative cost/cooldown/initial rejected");
					Expect(Throws<ArgumentException>(delegate { ModSeedPacketStatsRegistry.Register(new ModSeedPacketStatsOverride { Id = "bad", SeedType = 0 }); }), "K06 all-null stat fields rejected");

					// ---- 2) 注册、查询与归属 ----
					ModSeedPacketStatsOverride potato = ModSeedPacketStatsRegistry.Register(new ModSeedPacketStatsOverride { Id = "potato", SeedType = (int)SeedType.SEED_POTATOMINE, SunCost = 50 });
					Expect(potato.IsActive && potato.OwnerId == Owner && potato.Id == Ns + "potato" && potato.Name == "potato" && ModSeedPacketStatsRegistry.HasAny, "K07 register normalizes id/name, marks active and sets HasAny");
					int cost;
					Expect(ModSeedPacketStatsRegistry.TryGetSunCost(SeedType.SEED_POTATOMINE, SeedType.SEED_NONE, out cost) && cost == 50, "K08a sun cost override hit");
					Expect(!ModSeedPacketStatsRegistry.TryGetSunCost(SeedType.SEED_SUNFLOWER, SeedType.SEED_NONE, out cost), "K08b unregistered seed misses");
					ModSeedPacketStatsRegistry.Register(new ModSeedPacketStatsOverride { Id = "cherry_cd", SeedType = (int)SeedType.SEED_CHERRYBOMB, CooldownRefreshTime = 7777 });
					int cd;
					Expect(ModSeedPacketStatsRegistry.TryGetCooldownRefreshTime(SeedType.SEED_CHERRYBOMB, SeedType.SEED_NONE, out cd) && cd == 7777
						&& !ModSeedPacketStatsRegistry.TryGetSunCost(SeedType.SEED_CHERRYBOMB, SeedType.SEED_NONE, out cost)
						&& !ModSeedPacketStatsRegistry.TryGetInitialRefreshTime(SeedType.SEED_CHERRYBOMB, SeedType.SEED_NONE, out cd), "K09 cooldown-only override does not leak into other fields");

					// ---- 3) Imitater 解析 ----
					Expect(ModSeedPacketStatsRegistry.TryGetSunCost(SeedType.SEED_IMITATER, SeedType.SEED_POTATOMINE, out cost) && cost == 50, "K10a imitater follows imitated seed override");
					Expect(!ModSeedPacketStatsRegistry.TryGetSunCost(SeedType.SEED_IMITATER, SeedType.SEED_NONE, out cost), "K10b imitater without target does not match imitated seed");
					ModSeedPacketStatsRegistry.Register(new ModSeedPacketStatsOverride { Id = "imit", SeedType = (int)SeedType.SEED_IMITATER, SunCost = 33 });
					Expect(ModSeedPacketStatsRegistry.TryGetSunCost(SeedType.SEED_IMITATER, SeedType.SEED_NONE, out cost) && cost == 33
						&& ModSeedPacketStatsRegistry.TryGetSunCost(SeedType.SEED_IMITATER, SeedType.SEED_POTATOMINE, out cost) && cost == 50, "K10c explicit imitater override applies only without imitated target");
					ModSeedPacketStatsRegistry.Unregister("imit");

					// ---- 4) 优先级与后注册优先 ----
					ModSeedPacketStatsRegistry.Register(new ModSeedPacketStatsOverride { Id = "pri_low", SeedType = (int)SeedType.SEED_WALLNUT, SunCost = 100, Priority = 0 });
					ModSeedPacketStatsRegistry.Register(new ModSeedPacketStatsOverride { Id = "pri_high", SeedType = (int)SeedType.SEED_WALLNUT, SunCost = 200, Priority = 5 });
					Expect(ModSeedPacketStatsRegistry.TryGetSunCost(SeedType.SEED_WALLNUT, SeedType.SEED_NONE, out cost) && cost == 200, "K11a higher priority wins");
					ModSeedPacketStatsRegistry.Register(new ModSeedPacketStatsOverride { Id = "pri_high2", SeedType = (int)SeedType.SEED_WALLNUT, SunCost = 300, Priority = 5 });
					Expect(ModSeedPacketStatsRegistry.TryGetSunCost(SeedType.SEED_WALLNUT, SeedType.SEED_NONE, out cost) && cost == 300, "K11b same priority later registration wins");

					// ---- 5) 自定义植物种子 ----
					ModSeedPacketStatsRegistry.Register(new ModSeedPacketStatsOverride { Id = "custom_seed", SeedType = 190002, SunCost = 7 });
					Expect(ModSeedPacketStatsRegistry.TryGetSunCost((SeedType)190002, SeedType.SEED_NONE, out cost) && cost == 7, "K12 custom plant seed override supported");
					ModSeedPacketStatsRegistry.Unregister("custom_seed");

					// ---- 6) 原版缝：Plant.GetCost 费用覆盖（headless 下只测覆盖命中路径）----
					Expect(Plant.GetCost(SeedType.SEED_POTATOMINE, SeedType.SEED_NONE) == 50 && ModSeedPacketStatsRegistry.GetEffectiveSunCost(SeedType.SEED_POTATOMINE, SeedType.SEED_NONE) == 50, "K13 Plant.GetCost seam returns override");

					// ---- 7) 原版缝：Plant.GetRefreshTime 冷却覆盖与原版回退（静态表，安全）----
					Expect(Plant.GetRefreshTime(SeedType.SEED_POTATOMINE, SeedType.SEED_NONE) == 3000, "K14a vanilla refresh time baseline");
					ModSeedPacketStatsRegistry.Register(new ModSeedPacketStatsOverride { Id = "potato_cd", SeedType = (int)SeedType.SEED_POTATOMINE, CooldownRefreshTime = 9999 });
					Expect(Plant.GetRefreshTime(SeedType.SEED_POTATOMINE, SeedType.SEED_NONE) == 9999 && ModSeedPacketStatsRegistry.GetEffectiveRefreshTime(SeedType.SEED_POTATOMINE, SeedType.SEED_NONE) == 9999, "K14b GetRefreshTime seam returns override");
					ModSeedPacketStatsRegistry.Unregister("potato_cd");
					Expect(Plant.GetRefreshTime(SeedType.SEED_POTATOMINE, SeedType.SEED_NONE) == 3000, "K14c unregister restores vanilla refresh time");

				// ---- 8) 原版缝：SeedPacket.SetPacketType 开局冷却覆盖与原版回退 ----
				LawnApp app = (LawnApp)FormatterServices.GetUninitializedObject(typeof(LawnApp));
				// 绕过 mPlayerInfo 属性 setter：setter 会连带调用 SetMusicVolume/SetSfxVolume，
				// headless 无音频设备时抛 NRE；改为直接注入私有 backing 字段 _playerInfo。
				// SetPacketType 的关卡门控（IsIZombieLevel/IsScaryPotterLevel/IsWhackAZombieLevel）
				// 只读 mGameMode/mLevel 等标量字段，零值 PlayerInfo + 默认 GAMEMODE_ADVENTURE 即安全。
				PlayerInfo playerInfo = (PlayerInfo)FormatterServices.GetUninitializedObject(typeof(PlayerInfo));
				typeof(LawnApp).GetField("_playerInfo", BindingFlags.NonPublic | BindingFlags.Instance).SetValue(app, playerInfo);
				SeedPacket packet = HeadlessPacket(app, SeedType.SEED_POTATOMINE, SeedType.SEED_NONE);
					ModSeedPacketStatsRegistry.Register(new ModSeedPacketStatsOverride { Id = "init_cd", SeedType = (int)SeedType.SEED_POTATOMINE, InitialRefreshTime = 2000 });
					packet.SetPacketType(SeedType.SEED_POTATOMINE, SeedType.SEED_NONE);
					Expect(packet.mRefreshTime == 2000 && packet.mRefreshing && !packet.mActive, "K15a initial cooldown override applied by SetPacketType");
					ModSeedPacketStatsRegistry.Register(new ModSeedPacketStatsOverride { Id = "init_cd", SeedType = (int)SeedType.SEED_POTATOMINE, InitialRefreshTime = 0 });
					packet.SetPacketType(SeedType.SEED_POTATOMINE, SeedType.SEED_NONE);
					Expect(packet.mRefreshTime == 0 && !packet.mRefreshing && packet.mActive, "K15b initial cooldown 0 means ready at start");
					ModSeedPacketStatsRegistry.Unregister("init_cd");
					packet.SetPacketType(SeedType.SEED_POTATOMINE, SeedType.SEED_NONE);
					// 原版回退：土豆雷原版 refresh=3000 命中 SetPacketType 的 ==3000 分支（开局 2000、不可用）
					Expect(packet.mRefreshTime == 2000 && packet.mRefreshing && !packet.mActive, "K15c unregister restores vanilla initial cooldown path");

					// ---- 9) 查询/注销/归属隔离 ----
					Expect(ModSeedPacketStatsRegistry.GetOverride("pri_low") != null && ModSeedPacketStatsRegistry.GetOverride(Ns + "pri_low") != null && ModSeedPacketStatsRegistry.GetOverride("missing") == null, "K16a lookup by local/qualified/missing id");
					Expect(Array.IndexOf(ModSeedPacketStatsRegistry.GetOverrides(), ModSeedPacketStatsRegistry.GetOverride("pri_low")) >= 0, "K16b snapshot enumerates registered overrides");
					Expect(!ModSeedPacketStatsRegistry.Unregister("missing"), "K16c unregister missing is a no-op");
					ModSeedPacketStatsRegistry.Register(new ModSeedPacketStatsOverride { Id = "dup_a", SeedType = (int)SeedType.SEED_SNOWPEA, SunCost = 11 });
					ModSeedPacketStatsOverride dup = ModSeedPacketStatsRegistry.GetOverride("dup_a");
					dup.Id = "dup_b";
					ModSeedPacketStatsRegistry.Register(dup);
					Expect(ModSeedPacketStatsRegistry.GetOverride("dup_a") == null && ModSeedPacketStatsRegistry.GetOverride("dup_b") == dup && ModSeedPacketStatsRegistry.TryGetSunCost(SeedType.SEED_SNOWPEA, SeedType.SEED_NONE, out cost) && cost == 11, "K16d re-registering same instance under new id removes old key");
					ModSeedPacketStatsOverride dupReplacement = ModSeedPacketStatsRegistry.Register(new ModSeedPacketStatsOverride { Id = "dup_b", SeedType = (int)SeedType.SEED_SNOWPEA, SunCost = 12 });
					Expect(!dup.IsActive && dupReplacement.IsActive && ModSeedPacketStatsRegistry.TryGetSunCost(SeedType.SEED_SNOWPEA, SeedType.SEED_NONE, out cost) && cost == 12, "K16e same-id re-registration deactivates previous definition");

					using (ModContext.Activate(new ModOwner(OtherOwner, "SeedPacketStatsSelfTestB", typeof(ModSeedPacketStatsSelfTest).Assembly)))
					{
						ModSeedPacketStatsRegistry.Register(new ModSeedPacketStatsOverride { Id = "b_only", SeedType = (int)SeedType.SEED_REPEATER, SunCost = 1 });
					}
					Expect(!ModSeedPacketStatsRegistry.Unregister("b_only"), "K17a foreign owner cannot unregister another's override");
					int removedA = ModSeedPacketStatsRegistry.UnregisterByOwner(Owner);
					Expect(removedA > 0 && !ModSeedPacketStatsRegistry.TryGetSunCost(SeedType.SEED_WALLNUT, SeedType.SEED_NONE, out cost)
						&& ModSeedPacketStatsRegistry.TryGetSunCost(SeedType.SEED_REPEATER, SeedType.SEED_NONE, out cost) && cost == 1, "K17b UnregisterByOwner removes only calling owner's overrides");
					Expect(ModSeedPacketStatsRegistry.UnregisterByOwner(OtherOwner) == 1 && !ModSeedPacketStatsRegistry.HasAny, "K17c last cleanup clears HasAny");
					Expect(!ModSeedPacketStatsRegistry.TryGetSunCost(SeedType.SEED_POTATOMINE, SeedType.SEED_NONE, out cost) && Plant.GetRefreshTime(SeedType.SEED_POTATOMINE, SeedType.SEED_NONE) == 3000, "K17d fully cleaned registry leaves vanilla behavior");
				}
			}
			catch (Exception ex)
			{
				failed++;
				fails.Add("exception: " + ex);
			}
			try { ModSeedPacketStatsRegistry.UnregisterByOwner(Owner); ModSeedPacketStatsRegistry.UnregisterByOwner(OtherOwner); } catch { }

			theReport.AppendLine("卡槽数值覆盖 API 自检: " + (failed == 0 ? "通过" : "失败！") + " (" + passed + " passed, " + failed + " failed)" + (fails.Count == 0 ? string.Empty : " [failed: " + string.Join(", ", fails) + "]"));
			return failed == 0;
		}
	}
}

// ============================================================================
// 源文件：ModPlantStatsSelfTest.cs
// ============================================================================
namespace Lawn.Modding
{
	/// <summary>
	/// ModPlantStatsRegistry headless 自检：注册校验 / 归属归一化 / 优先级与同优后注册胜 /
	/// 同实例换 Id / 自定义植物种子 / owner 清理，以及两条原版缝的查询端：
	/// 初始化缝 ApplyInitStats（Health / LaunchRate 命中与原版回退）、生产缝 TryGetSunDrop（币种覆盖 / 个数覆盖 / 无 SunCoinType 不生效）。
	/// 注意：headless 植物用 GetUninitializedObject 构造、仅设置属性相关字段；
	/// 真实 PlantInitialize / UpdateProductionPlant 全流程与 AddCoin 落地不在 headless 演练范围（由局内行为覆盖）。
	/// </summary>
	internal static class ModPlantStatsSelfTest
	{
		private const string Owner = "plant_stats_selftest";

		private static bool Throws<T>(Action theAction) where T : Exception
		{
			try { theAction(); return false; }
			catch (T) { return true; }
			catch { return false; }
		}

		private static Plant HeadlessPlant(SeedType theSeedType, int theHealth, int theLaunchRate)
		{
			Plant p = (Plant)FormatterServices.GetUninitializedObject(typeof(Plant));
			p.mSeedType = theSeedType;
			p.mPlantHealth = theHealth;
			p.mLaunchRate = theLaunchRate;
			return p;
		}

		internal static bool Run(StringBuilder theReport)
		{
			int passed = 0, failed = 0;
			List<string> fails = new List<string>();
			Action<bool, string> Expect = delegate(bool ok, string name)
			{
				if (ok) passed++;
				else { failed++; fails.Add(name); }
			};

			try
			{
				using (ModContext.Activate(new ModOwner(Owner, "PlantStatsSelfTest", typeof(ModPlantStatsSelfTest).Assembly)))
				{
					// ---- 1) 注册校验 ----
					Expect(Throws<ArgumentNullException>(delegate { ModPlantStatsRegistry.Register(null); }), "PS01 null override rejected");
					Expect(Throws<ArgumentException>(delegate { ModPlantStatsRegistry.Register(new ModPlantStatsOverride()); }), "PS02 missing id rejected");
					Expect(Throws<ArgumentException>(delegate { ModPlantStatsRegistry.Register(new ModPlantStatsOverride { Id = "other:stolen", SeedType = 4, Health = 1 }); }), "PS03 foreign owner prefix rejected");
					Expect(Throws<ArgumentException>(delegate { ModPlantStatsRegistry.Register(new ModPlantStatsOverride { Id = "bad", SeedType = -1, Health = 1 }); }), "PS04 negative seed rejected");
					Expect(Throws<ArgumentException>(delegate { ModPlantStatsRegistry.Register(new ModPlantStatsOverride { Id = "bad", SeedType = 4, Health = -1 }); })
						&& Throws<ArgumentException>(delegate { ModPlantStatsRegistry.Register(new ModPlantStatsOverride { Id = "bad", SeedType = 4, LaunchRate = -1 }); })
						&& Throws<ArgumentException>(delegate { ModPlantStatsRegistry.Register(new ModPlantStatsOverride { Id = "bad", SeedType = 4, SunCoinType = (int)CoinType.COIN_SUN, SunDropCount = -1 }); })
						&& Throws<ArgumentException>(delegate { ModPlantStatsRegistry.Register(new ModPlantStatsOverride { Id = "bad", SeedType = 4, SunCoinType = (int)CoinType.COIN_SUN, SunDropCount = 0 }); })
						&& Throws<ArgumentException>(delegate { ModPlantStatsRegistry.Register(new ModPlantStatsOverride { Id = "bad", SeedType = 4, SunDropCount = 2 }); }), "PS05 negative health/launch/count, zero count and count-without-coin rejected");
					Expect(Throws<ArgumentException>(delegate { ModPlantStatsRegistry.Register(new ModPlantStatsOverride { Id = "bad", SeedType = 4, SunCoinType = 999 }); })
						&& Throws<ArgumentException>(delegate { ModPlantStatsRegistry.Register(new ModPlantStatsOverride { Id = "bad", SeedType = 4, SunCoinType = (int)CoinType.COIN_NONE }); }), "PS06 out-of-range/COIN_NONE coin type rejected");
					Expect(Throws<ArgumentException>(delegate { ModPlantStatsRegistry.Register(new ModPlantStatsOverride { Id = "bad", SeedType = 4 }); }), "PS07 all-null fields rejected");
					Expect(Throws<ArgumentException>(delegate { ModPlantStatsRegistry.Register(new ModPlantStatsOverride { Id = "bad", SeedType = 4, SunCoinTypes = new int[0] }); })
						&& Throws<ArgumentException>(delegate { ModPlantStatsRegistry.Register(new ModPlantStatsOverride { Id = "bad", SeedType = 4, SunCoinTypes = new int[] { (int)CoinType.COIN_NONE } }); })
						&& Throws<ArgumentException>(delegate { ModPlantStatsRegistry.Register(new ModPlantStatsOverride { Id = "bad", SeedType = 4, SunCoinTypes = new int[] { (int)CoinType.COIN_SUN, (int)CoinType.COIN_LARGESUN }, SunCoinWeights = new int[] { 1 } }); })
						&& Throws<ArgumentException>(delegate { ModPlantStatsRegistry.Register(new ModPlantStatsOverride { Id = "bad", SeedType = 4, SunCoinTypes = new int[] { (int)CoinType.COIN_SUN }, SunCoinWeights = new int[] { 0 } }); })
						&& Throws<ArgumentException>(delegate { ModPlantStatsRegistry.Register(new ModPlantStatsOverride { Id = "bad", SeedType = 4, SunCoinWeights = new int[] { 1 } }); }), "PS08 invalid multi-coin / weight combinations rejected");
					Expect(Throws<ArgumentException>(delegate { ModPlantStatsRegistry.Register(new ModPlantStatsOverride { Id = "bad", SeedType = 4, FirstProductionIntervalMin = -1 }); })
						&& Throws<ArgumentException>(delegate { ModPlantStatsRegistry.Register(new ModPlantStatsOverride { Id = "bad", SeedType = 4, ProductionIntervalMin = 100, ProductionIntervalMax = 50 }); })
						&& Throws<ArgumentException>(delegate { ModPlantStatsRegistry.Register(new ModPlantStatsOverride { Id = "bad", SeedType = 4, VolleyShots = 0 }); })
						&& Throws<ArgumentException>(delegate { ModPlantStatsRegistry.Register(new ModPlantStatsOverride { Id = "bad", SeedType = 4, VolleyShots = 65 }); })
						&& Throws<ArgumentException>(delegate { ModPlantStatsRegistry.Register(new ModPlantStatsOverride { Id = "bad", SeedType = 4, ExtraShotAtLaunchCounter = -1 }); }), "PS09 invalid production intervals / volley shots / extra-shot counter rejected");

					// ---- 2) 注册归一化与查询 ----
					ModPlantStatsOverride sun50 = ModPlantStatsRegistry.Register(new ModPlantStatsOverride { Id = "sun50", SeedType = (int)SeedType.SEED_SUNFLOWER, SunCoinType = (int)CoinType.COIN_LARGESUN });
					Expect(sun50.IsActive && sun50.OwnerId == Owner && sun50.Id == Owner + ":sun50" && sun50.Name == "sun50" && ModPlantStatsRegistry.HasAny, "PS20 register normalizes id/name, marks active and sets HasAny");
					Expect(ReferenceEquals(ModPlantStatsRegistry.GetOverride("sun50"), sun50), "PS21 GetOverride local name");
					Expect(ReferenceEquals(ModPlantStatsRegistry.GetOverride(Owner + ":sun50"), sun50), "PS22 GetOverride full id");
					Expect(ModPlantStatsRegistry.GetOverride("nonexistent_xyz") == null, "PS23 missing id returns null");

					// ---- 3) 初始化缝：Health / LaunchRate ----
					ModPlantStatsRegistry.Register(new ModPlantStatsOverride { Id = "tallnut_bulk", SeedType = (int)SeedType.SEED_TALLNUT, Health = 4000, LaunchRate = 900 });
					Plant tall = HeadlessPlant(SeedType.SEED_TALLNUT, 800, 750);
					ModPlantStatsRegistry.ApplyInitStats(tall);
					Expect(tall.mPlantHealth == 4000 && tall.mLaunchRate == 900 && tall.mLaunchCounter >= 0 && tall.mLaunchCounter <= 900, "PS30 Health+LaunchRate applied at init with counter reseeded to new rate");
					Plant pea = HeadlessPlant((SeedType)190001, 300, 150);
					ModPlantStatsRegistry.ApplyInitStats(pea);
					Expect(pea.mPlantHealth == 300 && pea.mLaunchRate == 150, "PS31 unregistered custom seed keeps vanilla values");
					ModPlantStatsRegistry.ApplyInitStats(null);
					Expect(true, "PS32 null plant is safe");

					// ---- 4) 生产缝：币种 / 个数 ----
					CoinType coinOut;
					int countOut;
					Plant sf = HeadlessPlant(SeedType.SEED_SUNFLOWER, 300, 2500);
					Expect(ModPlantStatsRegistry.TryGetSunDrop(sf, out coinOut, out countOut) && coinOut == CoinType.COIN_LARGESUN && countOut == 1, "PS40 coin override hits with default count 1");
					ModPlantStatsRegistry.Register(new ModPlantStatsOverride { Id = "marigold_mix", SeedType = (int)SeedType.SEED_MARIGOLD, SunCoinType = (int)CoinType.COIN_SUN, SunDropCount = 3 });
					Plant marigold = HeadlessPlant(SeedType.SEED_MARIGOLD, 400, 1500);
					Expect(ModPlantStatsRegistry.TryGetSunDrop(marigold, out coinOut, out countOut) && coinOut == CoinType.COIN_SUN && countOut == 3, "PS41 drop count override");
					ModPlantStatsRegistry.Register(new ModPlantStatsOverride { Id = "gold_coin_drop", SeedType = 190030, SunCoinType = (int)CoinType.COIN_GOLD });
					Plant goldDrop = HeadlessPlant((SeedType)190030, 300, 750);
					Expect(ModPlantStatsRegistry.TryGetSunDrop(goldDrop, out coinOut, out countOut) && coinOut == CoinType.COIN_GOLD && countOut == 1, "PS41b non-sun coin type accepted");
					ModPlantStatsRegistry.Register(new ModPlantStatsOverride { Id = "card_packet_drop", SeedType = 190031, SunCoinType = (int)CoinType.COIN_USABLE_SEED_PACKET });
					Plant cardDrop = HeadlessPlant((SeedType)190031, 300, 750);
					Expect(ModPlantStatsRegistry.TryGetSunDrop(cardDrop, out coinOut, out countOut) && coinOut == CoinType.COIN_USABLE_SEED_PACKET && countOut == 1, "PS41c plant-card/seed-packet coin type accepted");
					Expect(!ModPlantStatsRegistry.TryGetSunDrop(tall, out coinOut, out countOut), "PS42 health-only override does not affect production seam");
					Expect(!ModPlantStatsRegistry.TryGetSunDrop(pea, out coinOut, out countOut), "PS43 unregistered seed misses production seam");
					Expect(!ModPlantStatsRegistry.TryGetSunDrop(null, out coinOut, out countOut), "PS44 null plant misses production seam");

					// ---- 4b) 多币种随机（加权）/ 首轮与后续生产间隔 / 齐射发数 ----
					ModPlantStatsRegistry.Register(new ModPlantStatsOverride
					{
						Id = "multi_coin_drop",
						SeedType = 190032,
						SunCoinTypes = new int[] { (int)CoinType.COIN_SUN, (int)CoinType.COIN_LARGESUN },
						SunCoinWeights = new int[] { 1, 3 }
					});
					Plant multi = HeadlessPlant((SeedType)190032, 300, 2500);
					int[] multiPlanTypes;
					int[] multiPlanWeights;
					int multiPlanCount;
					Expect(ModPlantStatsRegistry.TryGetSunDropPlan(multi, out multiPlanTypes, out multiPlanWeights, out multiPlanCount)
						&& multiPlanTypes.Length == 2 && multiPlanWeights.Length == 2 && multiPlanCount == 1,
						"PS45 multi-coin plan exposes candidate snapshot and default count");
					bool sawSun = false, sawLarge = false, onlyCandidates = true;
					for (int i = 0; i < 200; i++)
					{
						CoinType picked = (CoinType)ModPlantStatsRegistry.PickSunCoin(multiPlanTypes, multiPlanWeights);
						if (picked == CoinType.COIN_SUN) sawSun = true;
						else if (picked == CoinType.COIN_LARGESUN) sawLarge = true;
						else onlyCandidates = false;
					}
					Expect(sawSun && sawLarge && onlyCandidates, "PS46 weighted multi-coin picks only candidates and can produce both");
					ModPlantStatsRegistry.Register(new ModPlantStatsOverride
					{
						Id = "marigold_timing",
						SeedType = (int)SeedType.SEED_MARIGOLD,
						SunCoinTypes = new int[] { (int)CoinType.COIN_SUN, (int)CoinType.COIN_LARGESUN },
						FirstProductionIntervalMin = 300,
						FirstProductionIntervalMax = 1250,
						ProductionIntervalMin = 2350,
						ProductionIntervalMax = 2500
					});
					Plant timed = HeadlessPlant(SeedType.SEED_MARIGOLD, 300, 2500);
					timed.mLaunchCounter = -1;
					ModPlantStatsRegistry.ApplyInitProductionCounter(timed);
					Expect(timed.mLaunchCounter >= 300 && timed.mLaunchCounter <= 1250, "PS47 first production counter override applied within range");
					timed.mLaunchCounter = 0;
					ModPlantStatsRegistry.ApplyPostProductionCounter(timed);
					Expect(timed.mLaunchCounter >= 2350 && timed.mLaunchCounter <= 2500, "PS48 post-production counter override applied within range");
					ModPlantStatsRegistry.Register(new ModPlantStatsOverride { Id = "single_interval", SeedType = 190033, FirstProductionIntervalMin = 500 });
					Plant singleTimed = HeadlessPlant((SeedType)190033, 300, 2500);
					ModPlantStatsRegistry.ApplyInitProductionCounter(singleTimed);
					Expect(singleTimed.mLaunchCounter == 500, "PS49 one-sided interval uses same value for both bounds");
					ModPlantStatsRegistry.Register(new ModPlantStatsOverride { Id = "volley_six", SeedType = (int)SeedType.SEED_GATLINGPEA, VolleyShots = 6 });
					Plant gatling = HeadlessPlant(SeedType.SEED_GATLINGPEA, 300, 150);
					int sixShots = 0;
					for (int tick = 1; tick <= 100; tick++) if (ModPlantStatsRegistry.ShouldFireVolleyShot(gatling, tick)) sixShots++;
					Expect(sixShots == 6, "PS50 VolleyShots=6 fires exactly six ticks");
					Plant plainGatling = HeadlessPlant((SeedType)190034, 300, 150);
					int fourShots = 0;
					for (int tick = 1; tick <= 100; tick++) if (ModPlantStatsRegistry.ShouldFireVolleyShot(plainGatling, tick)) fourShots++;
					Expect(fourShots == 4, "PS51 unregistered gatling keeps vanilla four shots");
					ModPlantStatsRegistry.Register(new ModPlantStatsOverride { Id = "extra_shot_off", SeedType = 190035, ExtraShotAtLaunchCounter = 0 });
					Plant extraOff = HeadlessPlant((SeedType)190035, 300, 150);
					int extraCounter;
					Expect(ModPlantStatsRegistry.TryGetExtraShotCounter(extraOff, out extraCounter) && extraCounter == 0, "PS52 ExtraShotAtLaunchCounter=0 exposes extra-shot disable");
					ModPlantStatsRegistry.Register(new ModPlantStatsOverride { Id = "extra_shot_custom", SeedType = 190036, ExtraShotAtLaunchCounter = 30 });
					Plant extraCustom = HeadlessPlant((SeedType)190036, 300, 150);
					Expect(ModPlantStatsRegistry.TryGetExtraShotCounter(extraCustom, out extraCounter) && extraCounter == 30, "PS53 ExtraShotAtLaunchCounter positive override exposed");
					Expect(!ModPlantStatsRegistry.TryGetExtraShotCounter(plainGatling, out extraCounter), "PS54 unregistered plant has no extra-shot override");

					// ---- 5) 优先级与同优后注册胜；胜出条目 null 字段不跨条目合并 ----
					ModPlantStatsRegistry.Register(new ModPlantStatsOverride { Id = "wn_low", SeedType = (int)SeedType.SEED_WALLNUT, Health = 1000, LaunchRate = 111, Priority = 0 });
					ModPlantStatsRegistry.Register(new ModPlantStatsOverride { Id = "wn_high", SeedType = (int)SeedType.SEED_WALLNUT, Health = 2000, Priority = 5 });
					Plant wn = HeadlessPlant(SeedType.SEED_WALLNUT, 400, 750);
					ModPlantStatsRegistry.ApplyInitStats(wn);
					Expect(wn.mPlantHealth == 2000, "PS50 higher priority wins");
					Expect(wn.mLaunchRate == 750, "PS51 winner null fields do not merge from loser");
					ModPlantStatsRegistry.Register(new ModPlantStatsOverride { Id = "wn_high2", SeedType = (int)SeedType.SEED_WALLNUT, Health = 3000, Priority = 5 });
					ModPlantStatsRegistry.ApplyInitStats(wn);
					Expect(wn.mPlantHealth == 3000, "PS52 same priority later registration wins");

					// ---- 6) 同实例换 Id ----
					ModPlantStatsOverride moved = new ModPlantStatsOverride { Id = "mv_old", SeedType = (int)SeedType.SEED_CHERRYBOMB, Health = 500 };
					ModPlantStatsRegistry.Register(moved);
					moved.Id = "mv_new";
					ModPlantStatsRegistry.Register(moved);
					Expect(ModPlantStatsRegistry.GetOverride("mv_old") == null && ReferenceEquals(ModPlantStatsRegistry.GetOverride("mv_new"), moved), "PS60 same-instance id change removes old key");

					// ---- 7) 自定义植物种子值 ----
					ModPlantStatsRegistry.Register(new ModPlantStatsOverride { Id = "custom_seed", SeedType = 190002, Health = 16200 });
					Plant custom = HeadlessPlant((SeedType)190002, 100, 0);
					ModPlantStatsRegistry.ApplyInitStats(custom);
					Expect(custom.mPlantHealth == 16200, "PS70 custom plant seed override supported");

					// ---- 8) 注销与按 owner 清理 ----
					Expect(ModPlantStatsRegistry.Unregister("mv_new"), "PS80 Unregister by local id");
					Expect(!ModPlantStatsRegistry.Unregister("mv_new"), "PS81 Unregister missing id returns false");
					Expect(ModPlantStatsRegistry.GetOverride("sun50") != null, "PS82 other overrides untouched");
					int removed = ModPlantStatsRegistry.UnregisterByOwner(Owner);
					int leftForOwner = 0;
					foreach (ModPlantStatsOverride d in ModPlantStatsRegistry.GetOverrides()) if (d.OwnerId == Owner) leftForOwner++;
					Expect(removed >= 6 && leftForOwner == 0, "PS83 UnregisterByOwner clears all own overrides");
					Expect(ModPlantStatsRegistry.UnregisterByOwner("no_such_owner_xyz") == 0, "PS84 unknown owner cleanup returns 0");
				}
			}
			catch (Exception ex)
			{
				failed++;
				fails.Add("exception: " + ex);
			}
			finally
			{
				try { ModPlantStatsRegistry.UnregisterByOwner(Owner); } catch { }
			}

			theReport.AppendLine("植物属性覆盖 API 自检: " + (failed == 0 ? "通过" : "失败！") + " (" + passed + " passed, " + failed + " failed)" + (fails.Count == 0 ? string.Empty : " [failed: " + string.Join(", ", fails) + "]"));
			return failed == 0;
		}
	}
}

// ============================================================================
// 源文件：ModPlantInteractionSelfTest.cs
// ============================================================================
namespace Lawn.Modding
{
	/// <summary>
	/// ModPlantInteractionRegistry headless 自检：注册校验 / 归属归一化 / 优先级 / owner 清理，
	/// 碾压交互位映射（MapCrushInteraction 全组合）与两条原版缝的查询端（IsSquashImmune / IsCatapultTargetImmune）。
	/// 注意：headless 僵尸/植物用 GetUninitializedObject 构造、仅设置类型字段；
	/// 真实 SquishAllInSquare / FindCatapultTarget 全流程不在 headless 演练范围（由局内行为覆盖）。
	/// </summary>
	internal static class ModPlantInteractionSelfTest
	{
		private const string Owner = "plant_interaction_selftest";

		private static bool Throws<T>(Action theAction) where T : Exception
		{
			try { theAction(); return false; }
			catch (T) { return true; }
			catch { return false; }
		}

		private static Plant HeadlessPlant(SeedType theSeedType)
		{
			Plant p = (Plant)FormatterServices.GetUninitializedObject(typeof(Plant));
			p.mSeedType = theSeedType;
			return p;
		}

		private static Zombie HeadlessZombie(ZombieType theType)
		{
			Zombie z = (Zombie)FormatterServices.GetUninitializedObject(typeof(Zombie));
			z.mZombieType = theType;
			return z;
		}

		internal static bool Run(StringBuilder theReport)
		{
			int passed = 0, failed = 0;
			List<string> fails = new List<string>();
			Action<bool, string> Expect = delegate(bool ok, string name)
			{
				if (ok) passed++;
				else { failed++; fails.Add(name); }
			};

			try
			{
				using (ModContext.Activate(new ModOwner(Owner, "PlantInteractionSelfTest", typeof(ModPlantInteractionSelfTest).Assembly)))
				{
					// ---- 1) 未注册卡种（专用自定义种子，独立于其他 MOD 的注册）：无规则、无豁免 ----
					ModPlantInteraction probeMask;
					Expect(!ModPlantInteractionRegistry.TryGetIgnoreMask(190001, out probeMask), "PI01 unregistered custom seed has no rule");
					Expect(!ModPlantInteractionRegistry.IsSquashImmune(HeadlessPlant((SeedType)190001), HeadlessZombie(ZombieType.ZOMBIE_ZAMBONI), Zombie.ZombieAttackType.ATTACKTYPE_DRIVE_OVER), "PI02 no registration means no immunity");
					Expect(!ModPlantInteractionRegistry.IsCatapultTargetImmune(HeadlessPlant((SeedType)190001)), "PI03 no registration means no catapult immunity");

					// ---- 2) 注册校验 ----
					Expect(Throws<ArgumentNullException>(delegate { ModPlantInteractionRegistry.Register(null); }), "PI10 null rejected");
					Expect(Throws<ArgumentException>(delegate { ModPlantInteractionRegistry.Register(new ModPlantInteractionOverride()); }), "PI11 missing id rejected");
					Expect(Throws<ArgumentException>(delegate { ModPlantInteractionRegistry.Register(new ModPlantInteractionOverride { Id = "other:stolen", SeedType = 23 }); }), "PI12 foreign owner rejected");
					Expect(Throws<ArgumentException>(delegate { ModPlantInteractionRegistry.Register(new ModPlantInteractionOverride { Id = "bad", SeedType = -1 }); }), "PI13 negative seed rejected");

					// ---- 3) 归一化与快照查询 ----
					ModPlantInteractionOverride tallDef = ModPlantInteractionRegistry.Register(new ModPlantInteractionOverride { Id = "tallnut_crush", SeedType = (int)SeedType.SEED_TALLNUT, IgnoreMask = ModPlantInteraction.VehicleCrush | ModPlantInteraction.CatapultTarget });
					Expect(tallDef.IsActive && tallDef.OwnerId == Owner && tallDef.Id == Owner + ":tallnut_crush" && ModPlantInteractionRegistry.HasAny, "PI20 normalized and HasAny");
					ModPlantInteraction mask;
					Expect(ModPlantInteractionRegistry.TryGetIgnoreMask((int)SeedType.SEED_TALLNUT, out mask) && mask == (ModPlantInteraction.VehicleCrush | ModPlantInteraction.CatapultTarget), "PI21 TryGetIgnoreMask hit");
					Expect(!ModPlantInteractionRegistry.TryGetIgnoreMask(190001, out mask), "PI22 unregistered seed misses");

					// ---- 4) 碾压交互位映射（全组合） ----
					Expect(ModPlantInteractionRegistry.MapCrushInteraction(HeadlessZombie(ZombieType.ZOMBIE_ZAMBONI), Zombie.ZombieAttackType.ATTACKTYPE_DRIVE_OVER) == ModPlantInteraction.VehicleCrush, "PI30a zamboni drive-over maps to VehicleCrush");
					Expect(ModPlantInteractionRegistry.MapCrushInteraction(HeadlessZombie(ZombieType.ZOMBIE_BOBSLED), Zombie.ZombieAttackType.ATTACKTYPE_DRIVE_OVER) == ModPlantInteraction.VehicleCrush, "PI30b bobsled maps to VehicleCrush");
					Expect(ModPlantInteractionRegistry.MapCrushInteraction(HeadlessZombie(ZombieType.ZOMBIE_CATAPULT), Zombie.ZombieAttackType.ATTACKTYPE_DRIVE_OVER) == ModPlantInteraction.VehicleCrush, "PI30c catapult chassis maps to VehicleCrush");
					Expect(ModPlantInteractionRegistry.MapCrushInteraction(HeadlessZombie(ZombieType.ZOMBIE_BOSS), Zombie.ZombieAttackType.ATTACKTYPE_DRIVE_OVER) == ModPlantInteraction.BossFireCrush, "PI30d boss fireball maps to BossFireCrush");
					Expect(ModPlantInteractionRegistry.MapCrushInteraction(HeadlessZombie(ZombieType.ZOMBIE_NORMAL), Zombie.ZombieAttackType.ATTACKTYPE_DRIVE_OVER) == ModPlantInteraction.None, "PI30e normal zombie drive-over maps to None");
					Expect(ModPlantInteractionRegistry.MapCrushInteraction(HeadlessZombie(ZombieType.ZOMBIE_GARGANTUAR), Zombie.ZombieAttackType.ATTACKTYPE_CHEW) == ModPlantInteraction.GargantuarSmash, "PI30f gargantuar smash maps");
					Expect(ModPlantInteractionRegistry.MapCrushInteraction(HeadlessZombie(ZombieType.ZOMBIE_REDEYE_GARGANTUAR), Zombie.ZombieAttackType.ATTACKTYPE_CHEW) == ModPlantInteraction.GargantuarSmash, "PI30g redeye maps");
					Expect(ModPlantInteractionRegistry.MapCrushInteraction(HeadlessZombie(ZombieType.ZOMBIE_NORMAL), Zombie.ZombieAttackType.ATTACKTYPE_CHEW) == ModPlantInteraction.None, "PI30h normal chew maps to None");
					Expect(ModPlantInteractionRegistry.MapCrushInteraction(null, Zombie.ZombieAttackType.ATTACKTYPE_DRIVE_OVER) == ModPlantInteraction.None, "PI30i null zombie maps to None");

					// ---- 5) 缝1：SquishAllInSquare 豁免判定 ----
					Plant tall = HeadlessPlant(SeedType.SEED_TALLNUT);
					Expect(ModPlantInteractionRegistry.IsSquashImmune(tall, HeadlessZombie(ZombieType.ZOMBIE_ZAMBONI), Zombie.ZombieAttackType.ATTACKTYPE_DRIVE_OVER), "PI40a tallnut immune to vehicle crush");
					Expect(!ModPlantInteractionRegistry.IsSquashImmune(tall, HeadlessZombie(ZombieType.ZOMBIE_GARGANTUAR), Zombie.ZombieAttackType.ATTACKTYPE_CHEW), "PI40b garg smash not in mask");
					Expect(!ModPlantInteractionRegistry.IsSquashImmune(tall, HeadlessZombie(ZombieType.ZOMBIE_BOSS), Zombie.ZombieAttackType.ATTACKTYPE_DRIVE_OVER), "PI40c boss fireball not in mask");
					Expect(!ModPlantInteractionRegistry.IsSquashImmune(tall, HeadlessZombie(ZombieType.ZOMBIE_NORMAL), Zombie.ZombieAttackType.ATTACKTYPE_DRIVE_OVER), "PI40d unmapped combo never immune");
					Expect(!ModPlantInteractionRegistry.IsSquashImmune(HeadlessPlant((SeedType)190001), HeadlessZombie(ZombieType.ZOMBIE_ZAMBONI), Zombie.ZombieAttackType.ATTACKTYPE_DRIVE_OVER), "PI40e unregistered seed stays vanilla");
					Expect(!ModPlantInteractionRegistry.IsSquashImmune(null, HeadlessZombie(ZombieType.ZOMBIE_ZAMBONI), Zombie.ZombieAttackType.ATTACKTYPE_DRIVE_OVER), "PI40f null plant safe");

					// ---- 6) 缝2：投石车索敌豁免判定 ----
					Expect(ModPlantInteractionRegistry.IsCatapultTargetImmune(tall), "PI50a tallnut immune to catapult targeting");
					Expect(!ModPlantInteractionRegistry.IsCatapultTargetImmune(HeadlessPlant((SeedType)190001)), "PI50b unregistered seed targetable");
					Expect(!ModPlantInteractionRegistry.IsCatapultTargetImmune(null), "PI50c null plant safe");

					// ---- 7) 优先级与同优后注册胜（胜出掩码不合并） ----
					ModPlantInteractionRegistry.Register(new ModPlantInteractionOverride { Id = "pri_low", SeedType = (int)SeedType.SEED_WALLNUT, IgnoreMask = ModPlantInteraction.VehicleCrush, Priority = 0 });
					ModPlantInteractionRegistry.Register(new ModPlantInteractionOverride { Id = "pri_high", SeedType = (int)SeedType.SEED_WALLNUT, IgnoreMask = ModPlantInteraction.CatapultTarget, Priority = 5 });
					Plant wn = HeadlessPlant(SeedType.SEED_WALLNUT);
					Expect(!ModPlantInteractionRegistry.IsSquashImmune(wn, HeadlessZombie(ZombieType.ZOMBIE_ZAMBONI), Zombie.ZombieAttackType.ATTACKTYPE_DRIVE_OVER)
						&& ModPlantInteractionRegistry.IsCatapultTargetImmune(wn), "PI60 winner mask wins without merging");

					// ---- 8) 自定义种子 / 注销与按 owner 清理 ----
					ModPlantInteractionRegistry.Register(new ModPlantInteractionOverride { Id = "custom_seed", SeedType = 190003, IgnoreMask = ModPlantInteraction.VehicleCrush });
					Expect(ModPlantInteractionRegistry.IsSquashImmune(HeadlessPlant((SeedType)190003), HeadlessZombie(ZombieType.ZOMBIE_ZAMBONI), Zombie.ZombieAttackType.ATTACKTYPE_DRIVE_OVER), "PI70 custom seed supported");
					Expect(ModPlantInteractionRegistry.Unregister("pri_high"), "PI80 Unregister by local id");
					int removed = ModPlantInteractionRegistry.UnregisterByOwner(Owner);
					int leftForOwner = 0;
					foreach (ModPlantInteractionOverride d in ModPlantInteractionRegistry.GetOverrides()) if (d.OwnerId == Owner) leftForOwner++;
					Expect(removed >= 3 && leftForOwner == 0, "PI81 UnregisterByOwner clears all own overrides");
					Expect(ModPlantInteractionRegistry.UnregisterByOwner("no_such_owner_xyz") == 0, "PI82 unknown owner returns 0");
				}
			}
			catch (Exception ex)
			{
				failed++;
				fails.Add("exception: " + ex);
			}
			finally
			{
				try { ModPlantInteractionRegistry.UnregisterByOwner(Owner); } catch { }
			}

			theReport.AppendLine("植物交互豁免 API 自检: " + (failed == 0 ? "通过" : "失败！") + " (" + passed + " passed, " + failed + " failed)" + (fails.Count == 0 ? string.Empty : " [failed: " + string.Join(", ", fails) + "]"));
			return failed == 0;
		}
	}
}

// ============================================================================
// 源文件：ModPlantTransformSelfTest.cs
// ============================================================================
namespace Lawn.Modding
{
	/// <summary>
	/// ModPlantTransformRegistry headless 自检：注册校验 / 归属归一化 / 优先级与同优后注册胜 /
	/// owner 清理，伤害管道缝的变身判定端 TryTransform（阈值边界 / 一次性 / 死株与空对象安全），
	/// 以及自定义触发谓词（替代阈值 / 异常隔离 / 上下文快照）与自定义变身回调
	///（默认动作叠加 / Cancel 否决 / 覆盖目标 / 关闭状态重置 / 异常隔离）。
	/// 注意：headless 植物用 GetUninitializedObject 构造、仅设置变身相关字段；
	/// 真实 ModPlantDamageApi.Apply 派发与引擎每 tick 状态机分派不在 headless 演练范围（由局内行为覆盖）。
	/// </summary>
	internal static class ModPlantTransformSelfTest
	{
		private const string Owner = "plant_transform_selftest";

		private static bool Throws<T>(Action theAction) where T : Exception
		{
			try { theAction(); return false; }
			catch (T) { return true; }
			catch { return false; }
		}

		private static Plant HeadlessPlant(SeedType theSeedType, int theHealth)
		{
			Plant p = (Plant)FormatterServices.GetUninitializedObject(typeof(Plant));
			p.mSeedType = theSeedType;
			p.mPlantHealth = theHealth;
			p.mDead = false;
			p.mState = PlantState.STATE_READY;
			return p;
		}

		internal static bool Run(StringBuilder theReport)
		{
			int passed = 0, failed = 0;
			List<string> fails = new List<string>();
			Action<bool, string> Expect = delegate(bool ok, string name)
			{
				if (ok) passed++;
				else { failed++; fails.Add(name); }
			};

			try
			{
				using (ModContext.Activate(new ModOwner(Owner, "PlantTransformSelfTest", typeof(ModPlantTransformSelfTest).Assembly)))
				{
					// ---- 1) 注册校验 ----
					Expect(Throws<ArgumentNullException>(delegate { ModPlantTransformRegistry.Register(null); }), "PT01 null override rejected");
					Expect(Throws<ArgumentException>(delegate { ModPlantTransformRegistry.Register(new ModPlantTransformOverride()); }), "PT02 missing id rejected");
					Expect(Throws<ArgumentException>(delegate { ModPlantTransformRegistry.Register(new ModPlantTransformOverride { Id = "other:stolen", SeedType = 23, TransformToSeedType = 3, HealthThreshold = 300 }); }), "PT03 foreign owner prefix rejected");
					Expect(Throws<ArgumentException>(delegate { ModPlantTransformRegistry.Register(new ModPlantTransformOverride { Id = "bad", SeedType = -1, TransformToSeedType = 3, HealthThreshold = 300 }); }), "PT04 negative seed rejected");
					Expect(Throws<ArgumentException>(delegate { ModPlantTransformRegistry.Register(new ModPlantTransformOverride { Id = "bad", SeedType = 23, TransformToSeedType = -1, HealthThreshold = 300 }); }), "PT05 negative target rejected");
					Expect(Throws<ArgumentException>(delegate { ModPlantTransformRegistry.Register(new ModPlantTransformOverride { Id = "bad", SeedType = 23, TransformToSeedType = 3, HealthThreshold = 0 }); })
						&& Throws<ArgumentException>(delegate { ModPlantTransformRegistry.Register(new ModPlantTransformOverride { Id = "bad", SeedType = 23, TransformToSeedType = 3, HealthThreshold = -5 }); }), "PT06 non-positive threshold rejected");
					Expect(Throws<ArgumentException>(delegate { ModPlantTransformRegistry.Register(new ModPlantTransformOverride { Id = "bad", SeedType = 23, TransformToSeedType = 190005, HealthThreshold = 300 }); }), "PT07 invalid/unregistered target seed rejected");
					Expect(Throws<ArgumentException>(delegate { ModPlantTransformRegistry.Register(new ModPlantTransformOverride { Id = "bad", SeedType = 23, TransformToSeedType = 23, HealthThreshold = 300 }); }), "PT08 same source/target rejected");

					// ---- 2) 归一化与查询 ----
					ModPlantTransformOverride rule = ModPlantTransformRegistry.Register(new ModPlantTransformOverride { Id = "tallnut_squash", SeedType = (int)SeedType.SEED_TALLNUT, TransformToSeedType = (int)SeedType.SEED_SQUASH, HealthThreshold = 300 });
					Expect(rule.IsActive && rule.OwnerId == Owner && rule.Id == Owner + ":tallnut_squash" && rule.Name == "tallnut_squash" && ModPlantTransformRegistry.HasAny, "PT20 register normalizes id/name, marks active and sets HasAny");
					Expect(ReferenceEquals(ModPlantTransformRegistry.GetOverride("tallnut_squash"), rule), "PT21 GetOverride local name");
					Expect(ReferenceEquals(ModPlantTransformRegistry.GetOverride(Owner + ":tallnut_squash"), rule), "PT22 GetOverride full id");
					Expect(ModPlantTransformRegistry.GetOverride("nonexistent_xyz") == null, "PT23 missing id returns null");
					Expect(ReferenceEquals(ModPlantTransformRegistry.GetEffectiveOverride((int)SeedType.SEED_TALLNUT), rule), "PT24 GetEffectiveOverride by seed");

					// ---- 3) 变身判定（阈值边界 / 死株 / 空对象 / 未注册卡种） ----
					Plant low = HeadlessPlant(SeedType.SEED_TALLNUT, 280);
					Expect(ModPlantTransformRegistry.TryTransform(low) && low.mSeedType == SeedType.SEED_SQUASH && low.mState == PlantState.STATE_NOTREADY, "PT30 health below threshold transforms to target with state reset");
					Plant above = HeadlessPlant(SeedType.SEED_TALLNUT, 301);
					Expect(!ModPlantTransformRegistry.TryTransform(above) && above.mSeedType == SeedType.SEED_TALLNUT && above.mState == PlantState.STATE_READY, "PT31 health above threshold does not transform");
					Plant edge = HeadlessPlant(SeedType.SEED_TALLNUT, 300);
					Expect(ModPlantTransformRegistry.TryTransform(edge) && edge.mSeedType == SeedType.SEED_SQUASH, "PT32 health exactly at threshold transforms");
					Plant dead = HeadlessPlant(SeedType.SEED_TALLNUT, 0);
					Expect(!ModPlantTransformRegistry.TryTransform(dead) && dead.mSeedType == SeedType.SEED_TALLNUT, "PT33 zero health does not transform");
					Plant killed = HeadlessPlant(SeedType.SEED_TALLNUT, 100);
					killed.mDead = true;
					Expect(!ModPlantTransformRegistry.TryTransform(killed), "PT34 dead plant does not transform");
					Expect(!ModPlantTransformRegistry.TryTransform(HeadlessPlant((SeedType)190001, 10)), "PT35 unregistered seed does not transform");
					Expect(!ModPlantTransformRegistry.TryTransform(null), "PT36 null plant is safe");

					// ---- 4) 一次性：变身后的植物（已是倭瓜）不再触发 ----
					int stateBefore = (int)low.mState;
					Expect(!ModPlantTransformRegistry.TryTransform(low) && (int)low.mState == stateBefore, "PT40 transformed plant never re-triggers");

					// ---- 5) 优先级与同优后注册胜 ----
					ModPlantTransformRegistry.Register(new ModPlantTransformOverride { Id = "wn_low", SeedType = (int)SeedType.SEED_WALLNUT, TransformToSeedType = (int)SeedType.SEED_SQUASH, HealthThreshold = 100, Priority = 0 });
					ModPlantTransformRegistry.Register(new ModPlantTransformOverride { Id = "wn_high", SeedType = (int)SeedType.SEED_WALLNUT, TransformToSeedType = (int)SeedType.SEED_CHERRYBOMB, HealthThreshold = 100, Priority = 5 });
					Plant wn = HeadlessPlant(SeedType.SEED_WALLNUT, 50);
					Expect(ModPlantTransformRegistry.TryTransform(wn) && wn.mSeedType == SeedType.SEED_CHERRYBOMB, "PT50 higher priority target wins");
					ModPlantTransformRegistry.Register(new ModPlantTransformOverride { Id = "wn_high2", SeedType = (int)SeedType.SEED_WALLNUT, TransformToSeedType = (int)SeedType.SEED_JALAPENO, HealthThreshold = 100, Priority = 5 });
					Plant wn2 = HeadlessPlant(SeedType.SEED_WALLNUT, 50);
					Expect(ModPlantTransformRegistry.TryTransform(wn2) && wn2.mSeedType == SeedType.SEED_JALAPENO, "PT51 same priority later registration wins");

					// ---- 6) 自定义植物种子值 ----
					ModPlantTransformRegistry.Register(new ModPlantTransformOverride { Id = "custom_seed", SeedType = 190004, TransformToSeedType = (int)SeedType.SEED_SQUASH, HealthThreshold = 10 });
					Plant custom = HeadlessPlant((SeedType)190004, 5);
					Expect(ModPlantTransformRegistry.TryTransform(custom) && custom.mSeedType == SeedType.SEED_SQUASH, "PT60 custom seed transform supported");

					// ---- 7) 自定义触发谓词（替代阈值条件） ----
					ModPlantTransformOverride pred = null;
					bool predThrew = false;
					try { pred = ModPlantTransformRegistry.Register(new ModPlantTransformOverride { Id = "pred_health", SeedType = 190006, TransformToSeedType = (int)SeedType.SEED_SQUASH, HealthThreshold = 0, ShouldTransform = delegate(ModPlantTransformContext c) { return c.Health <= 100; } }); }
					catch (Exception) { predThrew = true; }
					Expect(!predThrew && pred != null && pred.IsActive, "PT80 predicate allows non-positive threshold");
					Plant p81 = HeadlessPlant((SeedType)190006, 50);
					Expect(ModPlantTransformRegistry.TryTransform(p81) && p81.mSeedType == SeedType.SEED_SQUASH, "PT81 predicate replaces threshold condition");
					Plant p82 = HeadlessPlant((SeedType)190006, 500);
					Expect(!ModPlantTransformRegistry.TryTransform(p82) && (int)p82.mSeedType == 190006, "PT82 predicate false does not transform");
					ModPlantTransformRegistry.Register(new ModPlantTransformOverride { Id = "pred_throw", SeedType = 190008, TransformToSeedType = (int)SeedType.SEED_SQUASH, HealthThreshold = 0, ShouldTransform = delegate(ModPlantTransformContext c) { throw new InvalidOperationException("x"); } });
					Plant p83 = HeadlessPlant((SeedType)190008, 10);
					Expect(!ModPlantTransformRegistry.TryTransform(p83) && (int)p83.mSeedType == 190008, "PT83 predicate exception isolated as no-transform");
					ModPlantTransformContext seen84 = null;
					ModPlantTransformRegistry.Register(new ModPlantTransformOverride { Id = "pred_ctx", SeedType = 190009, TransformToSeedType = (int)SeedType.SEED_SQUASH, HealthThreshold = 0, ShouldTransform = delegate(ModPlantTransformContext c) { seen84 = c; return false; } });
					Plant p84 = HeadlessPlant((SeedType)190009, 77);
					ModPlantTransformRegistry.TryTransform(p84, 200, 123);
					Expect(seen84 != null && seen84.Health == 77 && seen84.HealthBefore == 200 && seen84.LastDamage == 123 && seen84.SeedType == 190009 && seen84.Rule != null && ReferenceEquals(seen84.Plant, p84) && seen84.TargetSeedType == (int)SeedType.SEED_SQUASH && seen84.ResetToNotReady, "PT84 context snapshot populated");

					// ---- 8) 自定义变身回调（默认动作之前；可否决/覆盖/关状态重置；异常隔离） ----
					int cb85 = 0;
					ModPlantTransformRegistry.Register(new ModPlantTransformOverride { Id = "cb_default", SeedType = 190010, TransformToSeedType = (int)SeedType.SEED_SQUASH, HealthThreshold = 100, OnTransform = delegate(ModPlantTransformContext c) { cb85++; } });
					Plant p85 = HeadlessPlant((SeedType)190010, 50);
					Expect(ModPlantTransformRegistry.TryTransform(p85) && cb85 == 1 && p85.mSeedType == SeedType.SEED_SQUASH && p85.mState == PlantState.STATE_NOTREADY, "PT85 callback fires and default transform applies");
					ModPlantTransformRegistry.Register(new ModPlantTransformOverride { Id = "cb_cancel", SeedType = 190012, TransformToSeedType = (int)SeedType.SEED_SQUASH, HealthThreshold = 100, OnTransform = delegate(ModPlantTransformContext c) { c.Cancel = true; } });
					Plant p86 = HeadlessPlant((SeedType)190012, 50);
					Expect(!ModPlantTransformRegistry.TryTransform(p86) && (int)p86.mSeedType == 190012 && p86.mState == PlantState.STATE_READY, "PT86 callback cancel skips default action");
					ModPlantTransformRegistry.Register(new ModPlantTransformOverride { Id = "cb_target", SeedType = 190013, TransformToSeedType = (int)SeedType.SEED_SQUASH, HealthThreshold = 100, OnTransform = delegate(ModPlantTransformContext c) { c.TargetSeedType = (int)SeedType.SEED_WALLNUT; } });
					Plant p87 = HeadlessPlant((SeedType)190013, 50);
					Expect(ModPlantTransformRegistry.TryTransform(p87) && p87.mSeedType == SeedType.SEED_WALLNUT, "PT87 callback overrides target seed");
					ModPlantTransformRegistry.Register(new ModPlantTransformOverride { Id = "cb_state", SeedType = 190015, TransformToSeedType = (int)SeedType.SEED_SQUASH, HealthThreshold = 100, OnTransform = delegate(ModPlantTransformContext c) { c.ResetToNotReady = false; } });
					Plant p88 = HeadlessPlant((SeedType)190015, 50);
					Expect(ModPlantTransformRegistry.TryTransform(p88) && p88.mSeedType == SeedType.SEED_SQUASH && p88.mState == PlantState.STATE_READY, "PT88 callback keeps state when reset disabled");
					ModPlantTransformRegistry.Register(new ModPlantTransformOverride { Id = "cb_throw", SeedType = 190016, TransformToSeedType = (int)SeedType.SEED_SQUASH, HealthThreshold = 100, OnTransform = delegate(ModPlantTransformContext c) { throw new InvalidOperationException("x"); } });
					Plant p89 = HeadlessPlant((SeedType)190016, 50);
					Expect(ModPlantTransformRegistry.TryTransform(p89) && p89.mSeedType == SeedType.SEED_SQUASH, "PT89 callback exception isolated, default action still applies");
					ModPlantTransformRegistry.Register(new ModPlantTransformOverride { Id = "cb_negtarget", SeedType = 190017, TransformToSeedType = (int)SeedType.SEED_SQUASH, HealthThreshold = 100, OnTransform = delegate(ModPlantTransformContext c) { c.TargetSeedType = -1; } });
					Plant p90 = HeadlessPlant((SeedType)190017, 50);
					Expect(ModPlantTransformRegistry.TryTransform(p90) && p90.mSeedType == SeedType.SEED_SQUASH, "PT90 negative target override falls back to rule target");
					ModPlantTransformContext seen91 = null;
					ModPlantTransformRegistry.Register(new ModPlantTransformOverride { Id = "pred_cb_combo", SeedType = 190018, TransformToSeedType = (int)SeedType.SEED_SQUASH, HealthThreshold = 0, ShouldTransform = delegate(ModPlantTransformContext c) { return c.HealthBefore >= 100; }, OnTransform = delegate(ModPlantTransformContext c) { seen91 = c; c.TargetSeedType = (int)SeedType.SEED_CHERRYBOMB; } });
					Plant p91 = HeadlessPlant((SeedType)190018, 90);
					Expect(ModPlantTransformRegistry.TryTransform(p91, 300, 210) && p91.mSeedType == SeedType.SEED_CHERRYBOMB && seen91 != null && seen91.LastDamage == 210, "PT91 predicate+callback compose with shared context");

					// ---- 9) 注销与按 owner 清理 ----
					Expect(ModPlantTransformRegistry.Unregister("wn_high2"), "PT70 Unregister by local id");
					Expect(!ModPlantTransformRegistry.Unregister("wn_high2"), "PT71 Unregister missing id returns false");
					Expect(ModPlantTransformRegistry.GetOverride("tallnut_squash") != null, "PT72 other overrides untouched");
					int removed = ModPlantTransformRegistry.UnregisterByOwner(Owner);
					int leftForOwner = 0;
					foreach (ModPlantTransformOverride d in ModPlantTransformRegistry.GetOverrides()) if (d.OwnerId == Owner) leftForOwner++;
					Expect(removed >= 4 && leftForOwner == 0, "PT73 UnregisterByOwner clears all own overrides");
					Expect(ModPlantTransformRegistry.UnregisterByOwner("no_such_owner_xyz") == 0, "PT74 unknown owner cleanup returns 0");
				}
			}
			catch (Exception ex)
			{
				failed++;
				fails.Add("exception: " + ex);
			}
			finally
			{
				try { ModPlantTransformRegistry.UnregisterByOwner(Owner); } catch { }
			}

			theReport.AppendLine("植物变身 API 自检: " + (failed == 0 ? "通过" : "失败！") + " (" + passed + " passed, " + failed + " failed)" + (fails.Count == 0 ? string.Empty : " [failed: " + string.Join(", ", fails) + "]"));
			return failed == 0;
		}
	}
}

// ============================================================================
// 源文件：ModPlantSpawnSelfTest.cs
// ============================================================================
namespace Lawn.Modding
{
	/// <summary>
	/// SpawnVanillaPlantAt / SpawnVanillaPlant 参数校验与格位夹取的 headless 自检。
	/// 注意：真实 Board.AddPlant 种植流程（效果/统计/钩子前缀）需要活棋盘，不在 headless 演练范围
	/// （由局内行为与 ModHostEvent 系列自检覆盖）；此处只验证防御性返回 null 与夹取数学。
	/// </summary>
	internal static class ModPlantSpawnSelfTest
	{
		internal static bool Run(StringBuilder theReport)
		{
			int passed = 0, failed = 0;
			List<string> fails = new List<string>();
			Action<bool, string> Expect = delegate(bool ok, string name)
			{
				if (ok) passed++;
				else { failed++; fails.Add(name); }
			};

			try
			{
				// ---- 1) 参数校验：防御性返回 null（与 SpawnVanillaZombieAt 同语义） ----
				Expect(ModContentRegistry.SpawnVanillaPlantAt(null, 1, 1, (int)SeedType.SEED_PEASHOOTER) == null, "SP01 null board returns null");
				Expect(ModContentRegistry.SpawnVanillaPlantAt(new object(), 1, 1, (int)SeedType.SEED_PEASHOOTER) == null, "SP02 non-board object returns null");
				Expect(ModContentRegistry.SpawnVanillaPlant(null, 1, 1, (int)SeedType.SEED_SUNFLOWER) == null, "SP03 convenience overload null board");
				Expect(ModContentRegistry.SpawnVanillaPlantAt(new object(), 1, 1, (int)SeedType.SEED_NONE) == null, "SP04 SEED_NONE rejected");
				Expect(ModContentRegistry.SpawnVanillaPlantAt(new object(), 1, 1, (int)SeedType.NUM_SEED_TYPES) == null, "SP05 seed beyond NUM rejected");
				Expect(ModContentRegistry.SpawnVanillaPlantAt(new object(), 1, 1, -5) == null, "SP06 negative seed rejected");

				// ---- 2) 格位夹取数学（ClampSpawnGrid，与 SpawnVanillaZombieAt 行夹取同口径） ----
				int row = -3, col = 99;
				ModContentRegistry.ClampSpawnGrid(9, 5, ref row, ref col);
				Expect(row == 0 && col == 4, "SP10 negative and overflow clamped");
				row = 4; col = 2;
				ModContentRegistry.ClampSpawnGrid(9, 5, ref row, ref col);
				Expect(row == 4 && col == 2, "SP11 in-range passthrough");
				row = 7; col = 3;
				ModContentRegistry.ClampSpawnGrid(0, 0, ref row, ref col);
				Expect(row == 0 && col == 0, "SP12 degenerate board clamps to 0");
			}
			catch (Exception ex)
			{
				failed++;
				fails.Add("exception: " + ex);
			}

			theReport.AppendLine("原版植物生成 API 自检: " + (failed == 0 ? "通过" : "失败！") + " (" + passed + " passed, " + failed + " failed)" + (fails.Count == 0 ? string.Empty : " [failed: " + string.Join(", ", fails) + "]"));
			return failed == 0;
		}
	}
}

// ============================================================================
// 源文件：ModBloverSelfTest.cs
// ============================================================================
namespace Lawn.Modding
{
	/// <summary>
	/// ModBloverRegistry headless 自检：注册校验 / 归属归一化 / 单一胜出优先级仲裁 /
	/// 同优先级后注册胜 / 快照隔离（注册后改原定义不影响生效配置）/ 同实例换 Id / 注销与 owner 清理，
	/// 以及缝查询端 TryGetBloverConfig。
	/// 注意：本注册表是「全局单一胜出」机制（不按僵尸类型分桶），与其它 owner 共享同一胜出条目；
	/// 故仲裁用例一律使用高于其它 MOD（Priority=0）的优先级确保本自检胜出，不依赖注册顺序，也不假设注册表为空。
	/// 真实三叶草触发、全屏伤害结算、mBlowingAway 吹走与 ApplyChill 减速应用不在 headless 演练范围（由局内行为覆盖）。
	/// </summary>
	internal static class ModBloverSelfTest
	{
		private const string Owner = "clover_selftest";

		private static bool Throws<T>(Action theAction) where T : Exception
		{
			try { theAction(); return false; }
			catch (T) { return true; }
			catch { return false; }
		}

		internal static bool Run(StringBuilder theReport)
		{
			int passed = 0, failed = 0;
			List<string> fails = new List<string>();
			Action<bool, string> Expect = delegate(bool ok, string name)
			{
				if (ok) passed++;
				else { failed++; fails.Add(name); }
			};

			try
			{
				using (ModContext.Activate(new ModOwner(Owner, "CloverSelfTest", typeof(ModBloverSelfTest).Assembly)))
				{
					// ---- 1) 注册校验 ----
					Expect(Throws<ArgumentNullException>(delegate { ModBloverRegistry.Register(null); }), "BL01 null override rejected");
					Expect(Throws<ArgumentException>(delegate { ModBloverRegistry.Register(new ModBloverOverride()); }), "BL02 missing Id rejected");
					Expect(Throws<ArgumentException>(delegate { ModBloverRegistry.Register(new ModBloverOverride { Id = "a:b:c", SlowTicks = 1000 }); }), "BL03 malformed Id rejected");
					Expect(Throws<ArgumentException>(delegate { ModBloverRegistry.Register(new ModBloverOverride { Id = "other_owner:x", SlowTicks = 1000 }); }), "BL04 foreign owner prefix rejected");
					Expect(Throws<ArgumentException>(delegate { ModBloverRegistry.Register(new ModBloverOverride { Id = "bl_dmg", SlowTicks = 1000, ScreenDamage = -1 }); }), "BL05 negative ScreenDamage rejected");
					Expect(Throws<ArgumentException>(delegate { ModBloverRegistry.Register(new ModBloverOverride { Id = "bl_slow0", ScreenDamage = 50, SlowTicks = 0 }); }), "BL06 SlowTicks must be > 0");
					Expect(Throws<ArgumentException>(delegate { ModBloverRegistry.Register(new ModBloverOverride { Id = "bl_fog", SlowTicks = 1000, FogBlownTicks = -1 }); }), "BL07 negative FogBlownTicks rejected");
					Expect(Throws<ArgumentException>(delegate { ModBloverRegistry.Register(new ModBloverOverride { Id = "bl_type", SlowTicks = 1000, BlowAwayRules = new List<ModBloverZombieRule> { new ModBloverZombieRule { ZombieType = 999 } } }); }), "BL08 rule ZombieType out of range rejected");
					Expect(Throws<ArgumentException>(delegate { ModBloverRegistry.Register(new ModBloverOverride { Id = "bl_nullrule", SlowTicks = 1000, BlowAwayRules = new List<ModBloverZombieRule> { null } }); }), "BL09 null rule element rejected");
					Expect(Throws<ArgumentException>(delegate { ModBloverRegistry.Register(new ModBloverOverride { Id = "bl_flags", SlowTicks = 1000, ScreenDamageFlags = -1 }); }), "BL09b negative ScreenDamageFlags rejected");

					// ---- 2) 归属归一化与查询 ----
					ModBloverOverride cfg = ModBloverRegistry.Register(new ModBloverOverride { Id = "bl_base", Name = "selftest base", ScreenDamage = 50, FogBlownTicks = 6000, SlowTicks = 1000, RemoveConeHats = true, Priority = 10 });
					Expect(cfg.Id == Owner + ":bl_base" && cfg.IsActive, "BL10 registered Id normalized to owner:local and IsActive");
					Expect(ModBloverRegistry.HasAny, "BL11 HasAny true after register");
					Expect(ReferenceEquals(ModBloverRegistry.GetOverride("bl_base"), cfg), "BL12 GetOverride by local id finds definition");
					Expect(ModBloverRegistry.GetOverride("bl_missing") == null, "BL13 GetOverride missing returns null");

					// ---- 3) 单一胜出优先级仲裁（高于其它 MOD Priority=0）----
					ModBloverOverride lo = ModBloverRegistry.Register(new ModBloverOverride { Id = "bl_lo", SlowTicks = 800, Priority = 20 });
					ModBloverOverride hi = ModBloverRegistry.Register(new ModBloverOverride { Id = "bl_hi", SlowTicks = 900, Priority = 30 });
					Expect(ReferenceEquals(ModBloverRegistry.GetEffectiveOverride(), hi), "BL20 higher priority wins");
					ModBloverOverride hi2 = ModBloverRegistry.Register(new ModBloverOverride { Id = "bl_hi2", SlowTicks = 950, Priority = 30 });
					Expect(ReferenceEquals(ModBloverRegistry.GetEffectiveOverride(), hi2), "BL21 same priority later registration wins");

					// ---- 4) 快照隔离与查询端 ----
					ModBloverOverride snap = ModBloverRegistry.Register(new ModBloverOverride
					{
						Id = "bl_snap",
						ScreenDamage = 50,
						ScreenDamageFlags = 5,
						FogBlownTicks = 6000,
						SlowTicks = 1000,
						RemoveConeHats = true,
						Priority = 40,
						BlowAwayRules = new List<ModBloverZombieRule> { new ModBloverZombieRule { ZombieType = (int)ZombieType.ZOMBIE_POGO, WhenBouncing = true } },
						SlowRules = new List<ModBloverZombieRule> { new ModBloverZombieRule { ZombieType = (int)ZombieType.ZOMBIE_BUNGEE } }
					});
					// 注册后改原定义：不应影响已生效配置（注册时深拷贝快照）
					snap.ScreenDamage = 999;
					snap.BlowAwayRules[0].ZombieType = (int)ZombieType.ZOMBIE_NORMAL;
					snap.BlowAwayRules.Add(new ModBloverZombieRule { ZombieType = (int)ZombieType.ZOMBIE_IMP });
					snap.SlowRules.Clear();
					ModBloverConfig sc = ModBloverRegistry.TryGetBloverConfig();
					Expect(sc != null && ReferenceEquals(ModBloverRegistry.GetEffectiveOverride(), snap), "BL30 snapshot registration wins and query returns config");
					Expect(sc != null && sc.ScreenDamage == 50 && sc.FogBlownTicks == 6000 && sc.SlowTicks == 1000 && sc.RemoveConeHats, "BL31 snapshot scalars isolated from later definition mutation");
					Expect(sc != null && sc.BlowAway != null && sc.BlowAway.Length == 1 && sc.BlowAway[0].ZombieType == (int)ZombieType.ZOMBIE_POGO && sc.BlowAway[0].WhenBouncing, "BL32 blow-away rules deep-copied (mutation/addition invisible)");
					Expect(sc != null && sc.Slow != null && sc.Slow.Length == 1 && sc.Slow[0].ZombieType == (int)ZombieType.ZOMBIE_BUNGEE, "BL33 slow rules deep-copied (clear invisible)");
					Expect(sc != null && sc.ScreenDamageFlags == 5, "BL34 ScreenDamageFlags snapshot exposed");

					// ---- 5) 同实例换 Id ----
					ModBloverOverride moved = ModBloverRegistry.Register(new ModBloverOverride { Id = "bl_mv_old", SlowTicks = 700, Priority = 50 });
					moved.Id = "bl_mv_new";
					ModBloverRegistry.Register(moved);
					Expect(ModBloverRegistry.GetOverride("bl_mv_old") == null && ReferenceEquals(ModBloverRegistry.GetOverride("bl_mv_new"), moved), "BL40 same-instance id change removes old key");

					// ---- 6) 注销与按 owner 清理 ----
					Expect(ModBloverRegistry.Unregister("bl_mv_new"), "BL50 Unregister by local id");
					Expect(!ModBloverRegistry.Unregister("bl_missing"), "BL51 Unregister missing returns false");
					int removed = ModBloverRegistry.UnregisterByOwner(Owner);
					Expect(removed >= 5, "BL52 UnregisterByOwner removes all selftest entries");
					Expect(ModBloverRegistry.GetOverride("bl_base") == null, "BL53 selftest entries gone after owner cleanup");
					Expect(ModBloverRegistry.UnregisterByOwner("no_such_owner_xyz") == 0, "BL54 UnregisterByOwner unknown owner returns 0");
				}
			}
			catch (Exception ex)
			{
				failed++;
				fails.Add("unexpected exception: " + ex.Message);
			}
			finally
			{
				try { ModBloverRegistry.UnregisterByOwner(Owner); } catch { }
			}

			theReport.AppendLine("三叶草增强 API 自检: " + (failed == 0 ? "通过" : "失败！") + " (" + passed + " passed, " + failed + " failed)" + (fails.Count == 0 ? string.Empty : " [failed: " + string.Join(", ", fails) + "]"));
			return failed == 0;
		}
	}
}

// ============================================================================
// 源文件：ModSunValueSelfTest.cs
// ============================================================================
namespace Lawn.Modding
{
	/// <summary>
	/// ModSunValueRegistry headless 自检：注册校验 / 归属归一化 / 按币种分桶胜出（优先级仲裁 + 同优先级后注册胜）/
	/// 同实例换 Id / 注销与 owner 清理，以及阳光数值缝查询端 TryGetSunValue 命中 / 非阳光币种未命中。
	/// 注意：本注册表按币种分桶且与其它 MOD 共享，故仲裁用例一律使用高于 其它 MOD 的优先级
	/// 确保本自检胜出，不依赖注册顺序、不假设注册表为空；非阳光币种（COIN_GOLD）用于验证未命中（调用方回退原版）。
	/// 真实阳光结算（Coin.GetSunValue 在收集/生产时读取覆盖值）由局内行为覆盖（headless 不演练完整收取流程）。
	/// </summary>
	internal static class ModSunValueSelfTest
	{
		private const string Owner = "sun_value_selftest";
		private const int PriHigh = 100;
		private const int PriHigher = 200;

		private static bool Throws<T>(Action theAction) where T : Exception
		{
			try { theAction(); return false; }
			catch (T) { return true; }
			catch { return false; }
		}

		internal static bool Run(StringBuilder theReport)
		{
			int passed = 0, failed = 0;
			List<string> fails = new List<string>();
			Action<bool, string> Expect = delegate(bool ok, string name)
			{
				if (ok) passed++;
				else { failed++; fails.Add(name); }
			};

			try
			{
				using (ModContext.Activate(new ModOwner(Owner, "SunValueSelfTest", typeof(ModSunValueSelfTest).Assembly)))
				{
					// ---- 1) 注册校验 ----
					Expect(Throws<ArgumentNullException>(delegate { ModSunValueRegistry.Register(null); }), "SV01 null override rejected");
					Expect(Throws<ArgumentException>(delegate { ModSunValueRegistry.Register(new ModSunValueOverride()); }), "SV02 missing id rejected");
					Expect(Throws<ArgumentException>(delegate { ModSunValueRegistry.Register(new ModSunValueOverride { Id = "other:stolen", CoinType = (int)CoinType.COIN_SUN, Value = 1 }); }), "SV03 foreign owner prefix rejected");
					Expect(Throws<ArgumentException>(delegate { ModSunValueRegistry.Register(new ModSunValueOverride { Id = ":lead", CoinType = (int)CoinType.COIN_SUN, Value = 1 }); })
						&& Throws<ArgumentException>(delegate { ModSunValueRegistry.Register(new ModSunValueOverride { Id = "trail:", CoinType = (int)CoinType.COIN_SUN, Value = 1 }); })
						&& Throws<ArgumentException>(delegate { ModSunValueRegistry.Register(new ModSunValueOverride { Id = "a:b:c", CoinType = (int)CoinType.COIN_SUN, Value = 1 }); }), "SV04 malformed id rejected");
					Expect(Throws<ArgumentException>(delegate { ModSunValueRegistry.Register(new ModSunValueOverride { Id = "sv_gold", CoinType = (int)CoinType.COIN_GOLD, Value = 1 }); }), "SV05 non-sun CoinType rejected");
					Expect(Throws<ArgumentException>(delegate { ModSunValueRegistry.Register(new ModSunValueOverride { Id = "sv_zero", CoinType = (int)CoinType.COIN_SUN, Value = 0 }); })
						&& Throws<ArgumentException>(delegate { ModSunValueRegistry.Register(new ModSunValueOverride { Id = "sv_neg", CoinType = (int)CoinType.COIN_SUN, Value = -5 }); }), "SV06 non-positive Value rejected");

					// ---- 2) 注册归一化与查询 ----
					ModSunValueOverride svSun = ModSunValueRegistry.Register(new ModSunValueOverride { Id = "sv_sun", CoinType = (int)CoinType.COIN_SUN, Value = 111, Priority = PriHigh });
					Expect(svSun.IsActive && svSun.OwnerId == Owner && svSun.Id == Owner + ":sv_sun" && svSun.Name == "sv_sun" && ModSunValueRegistry.HasAny, "SV10 register normalizes id/name, marks active and sets HasAny");
					Expect(ReferenceEquals(ModSunValueRegistry.GetOverride("sv_sun"), svSun), "SV11 GetOverride local name");
					Expect(ReferenceEquals(ModSunValueRegistry.GetOverride(Owner + ":sv_sun"), svSun), "SV12 GetOverride full id");
					Expect(ModSunValueRegistry.GetOverride("nonexistent_xyz") == null, "SV13 missing id returns null");

					// ---- 3) 按币种分桶胜出（使用高优先级确保胜出）----
					ModSunValueRegistry.Register(new ModSunValueOverride { Id = "sv_small", CoinType = (int)CoinType.COIN_SMALLSUN, Value = 222, Priority = PriHigh });
					ModSunValueRegistry.Register(new ModSunValueOverride { Id = "sv_large", CoinType = (int)CoinType.COIN_LARGESUN, Value = 333, Priority = PriHigh });
					int val;
					Expect(ModSunValueRegistry.TryGetSunValue((int)CoinType.COIN_SUN, out val) && val == 111
						&& ModSunValueRegistry.TryGetSunValue((int)CoinType.COIN_SMALLSUN, out val) && val == 222
						&& ModSunValueRegistry.TryGetSunValue((int)CoinType.COIN_LARGESUN, out val) && val == 333, "SV20 per-coin-type bucketing: each sun coin reports its own override");

					// ---- 4) 同币种优先级仲裁 ----
					ModSunValueRegistry.Register(new ModSunValueOverride { Id = "sv_sun_p", CoinType = (int)CoinType.COIN_SUN, Value = 444, Priority = PriHigher });
					Expect(ModSunValueRegistry.TryGetSunValue((int)CoinType.COIN_SUN, out val) && val == 444
						&& ModSunValueRegistry.TryGetSunValue((int)CoinType.COIN_SMALLSUN, out val) && val == 222, "SV21 higher priority wins for its coin type, other coins isolated");

					// ---- 5) 同优先级后注册胜 ----
					ModSunValueOverride svSunP2 = ModSunValueRegistry.Register(new ModSunValueOverride { Id = "sv_sun_p2", CoinType = (int)CoinType.COIN_SUN, Value = 555, Priority = PriHigher });
					Expect(ModSunValueRegistry.TryGetSunValue((int)CoinType.COIN_SUN, out val) && val == 555
						&& ReferenceEquals(ModSunValueRegistry.GetEffectiveOverride((int)CoinType.COIN_SUN), svSunP2), "SV22 same priority later wins, GetEffectiveOverride reports winner");

					// ---- 6) 非阳光币种未命中（调用方回退原版）----
					Expect(!ModSunValueRegistry.TryGetSunValue((int)CoinType.COIN_GOLD, out val) && val == 0, "SV30 non-sun coin type misses and value defaults to 0");

					// ---- 7) 同实例换 Id ----
					ModSunValueOverride moved = new ModSunValueOverride { Id = "sv_mv_old", CoinType = (int)CoinType.COIN_SUN, Value = 999 };
					ModSunValueRegistry.Register(moved);
					moved.Id = "sv_mv_new";
					ModSunValueRegistry.Register(moved);
					Expect(ModSunValueRegistry.GetOverride("sv_mv_old") == null && ReferenceEquals(ModSunValueRegistry.GetOverride("sv_mv_new"), moved), "SV40 same-instance id change removes old key");

					// ---- 8) 注销与按 owner 清理 ----
					Expect(ModSunValueRegistry.Unregister("sv_mv_new"), "SV50 Unregister by local id");
					Expect(!ModSunValueRegistry.Unregister("sv_mv_new"), "SV51 Unregister missing id returns false");
					int ownBefore = 0;
					foreach (ModSunValueOverride d in ModSunValueRegistry.GetOverrides()) if (d.OwnerId == Owner) ownBefore++;
					Expect(ownBefore >= 5, "SV52 GetOverrides lists own active configs");
					int removed = ModSunValueRegistry.UnregisterByOwner(Owner);
					int leftForOwner = 0;
					foreach (ModSunValueOverride d in ModSunValueRegistry.GetOverrides()) if (d.OwnerId == Owner) leftForOwner++;
					Expect(removed >= 5 && leftForOwner == 0, "SV53 UnregisterByOwner clears all own overrides");
					Expect(ModSunValueRegistry.UnregisterByOwner("no_such_owner_xyz") == 0, "SV54 unknown owner cleanup returns 0");
				}
			}
			catch (Exception ex)
			{
				failed++;
				fails.Add("exception: " + ex);
			}
			finally
			{
				try { ModSunValueRegistry.UnregisterByOwner(Owner); } catch { }
			}

			theReport.AppendLine("阳光数值 API 自检: " + (failed == 0 ? "通过" : "失败！") + " (" + passed + " passed, " + failed + " failed)" + (fails.Count == 0 ? string.Empty : " [failed: " + string.Join(", ", fails) + "]"));
			return failed == 0;
		}
	}
}

// ============================================================================
// 源文件：ModSunCapSelfTest.cs
// ============================================================================
namespace Lawn.Modding
{
	/// <summary>
	/// 阳光上限（ModOwnedRuntimeSettings + ModDebugApi.SetSunCap/GetSunCap）headless 自检：
	/// 设置生效 / 负值钳制 / 重设生效 / 清理回落 / 未知 owner 清理返回 0。
	/// 注意：阳光上限是进程级共享策略（与其它 MOD 共享同一生效值），本自检在自己的 ModContext 内设置并清理；
	/// 断言只依赖"本自检后注册者 Order 更高必胜出"与"清理后回落到剩余 owner 或原版 9990"，不假设注册表为空或某个具体全局值。
	/// Board.AddSunMoney 缝只是读取 EffectiveSunCap（读取模式已被其它缝证明），不在 headless 演练范围（由局内行为覆盖）。
	/// </summary>
	internal static class ModSunCapSelfTest
	{
		private const string Owner = "sun_cap_selftest";

		internal static bool Run(StringBuilder theReport)
		{
			int passed = 0, failed = 0;
			List<string> fails = new List<string>();
			Action<bool, string> Expect = delegate(bool ok, string name)
			{
				if (ok) passed++;
				else { failed++; fails.Add(name); }
			};

			try
			{
				using (ModContext.Activate(new ModOwner(Owner, "SunCapSelfTest", typeof(ModSunCapSelfTest).Assembly)))
				{
					// 1) 公共封装设置生效（本自检在 MOD 加载后运行、Order 更高，确保胜出）
					ModDebugApi.SetSunCap(2000000000);
					Expect(ModDebugApi.GetSunCap() == 2000000000, "SC01 SetSunCap raises effective cap to 2 billion");

					// 2) 负值钳制为 0
					ModDebugApi.SetSunCap(-5);
					Expect(ModDebugApi.GetSunCap() == 0, "SC02 negative cap clamped to 0");

					// 3) 重设生效；随后清理：回落到剩余 owner 或原版 9990（必然不再是本自检刚设的值）
					ModDebugApi.SetSunCap(777);
					Expect(ModDebugApi.GetSunCap() == 777, "SC03 re-set takes effect");
					ModOwnedRuntimeSettings.UnregisterByOwner(Owner);
					int afterCleanup = ModDebugApi.GetSunCap();
					Expect(afterCleanup != 777 && afterCleanup >= 0, "SC04 cleanup reverts to remaining owner or vanilla 9990");

					// 4) 未知 owner 清理返回 0 且不改变生效值
					int before = ModDebugApi.GetSunCap();
					Expect(ModOwnedRuntimeSettings.UnregisterByOwner("no_such_owner_sc") == 0 && ModDebugApi.GetSunCap() == before, "SC05 unknown owner cleanup returns 0, effective unchanged");
				}
			}
			catch (Exception ex)
			{
				failed++;
				fails.Add("exception: " + ex);
			}
			finally
			{
				try { ModOwnedRuntimeSettings.UnregisterByOwner(Owner); } catch { }
			}

			theReport.AppendLine("阳光上限 API 自检: " + (failed == 0 ? "通过" : "失败！") + " (" + passed + " passed, " + failed + " failed)" + (fails.Count == 0 ? string.Empty : " [failed: " + string.Join(", ", fails) + "]"));
			return failed == 0;
		}
	}
}

// ============================================================================
// 源文件：ModVanillaMechanicsSelfTest.cs
// ============================================================================
namespace Lawn.Modding
{
	/// <summary>
	/// ModVanillaMechanicsRegistry headless 自检：巨人砸击改造（ModGargantuarSmashRegistry）、
	/// 磁力菇选目标过滤（ModMagnetTargetRegistry）、大嘴花吞噬改造（ModChomperRegistry）、阳光菇
	/// 成长产量改造（ModSunShroomRegistry）、火爆辣椒冰爆改造（ModJalapenoRegistry）、玉米投手黄油冰冻改造（ModKernelPultRegistry）、土豆地雷出土爆炸
	/// 改造（ModPotatoMineRegistry）、胆小菇躲藏无视改造（ModScaredyShroomRegistry）与植物攻击范围改造（ModPlantAttackRangeRegistry）的注册校验 / 归属归一化 / 优先级与同优后注册胜 / owner 清理 / 查询端，以及九条原版缝的判定端：
	///   - 巨人砸击缝 TryHandleGargantuarSmash：未注册卡种 / 死株 / 空对象安全；致命一击变身分支
	///     （写 mSeedType + 重置 STATE_NOTREADY、血量保持变身前正值）；非致命与未配变异的致命分支
	///     经统一伤害管道扣血（headless 实体上 Apply 的事件派发为空、减伤为 0，仅扣血可演练）。
	///   - 磁力菇缝 IsMagnetTargetExcluded：屏蔽位命中 / 未命中 / 多位并集 / 越界头盔 / 空对象安全。
	///   - 大嘴花缝 TryGetBiteInsteadOfSwallowTypes / GetDigestionCountdown：啃咬集合三态语义
	///     （定义集合→按集合判定 / 集合为 null→沿用原版 / 未注册→原版）与消化倒计时覆盖/原版回退。
	///   - 阳光菇缝 GetGrowthCountdown / TryGetProductionCoin：成长倒计时覆盖/原版回退与状态相关
	///     币种（幼苗/成熟）覆盖、某状态未设覆盖时回退原版、空对象安全。
	///   - 火爆辣椒缝 TryGetConfig：伤害/冰冻时长配置查询、仅伤害覆盖时冰冻时长为 0、未注册卡种与
	///     空对象安全（原版灰烬即死回退由局内 BurnRow 行为覆盖）。
	///   - 玉米投手黄油缝 TryGetFreezeTicks：全局冰冻时长配置查询（HasAny 短路）、未注册时返回 false
	///     （原版黄油眩晕回退由局内 Projectile 黄油命中行为覆盖）。
	///   - 土豆地雷缝 TryGetEmergeCountdown / TryGetExplosionConfig：出土倒计时覆盖/原版回退（1500）、爆炸半径
	///     与行范围覆盖/原版回退（60/0）、仅出土覆盖时爆炸配置回退原版默认、未注册卡种与空对象安全
	///     （原版出土/爆炸回退由局内 Plant 初始化与 DoSpecial 行为覆盖）。
	///   - 胆小菇缝 TryGetHideStatusId / IsHidingState：躲藏状态 Id 按卡种绑定 / 未注册卡种返回 false（原版躲藏仍被啃）、
	///     躲藏状态判定（lowering / scared / raising 为躲藏、ready 非躲藏）、空对象安全（原版施加/移除由局内 UpdateScaredyShroom 行为覆盖）。
	///   - 植物攻击范围缝 TryGetForwardWidth：前方攻击宽度按卡种覆盖 / 未注册卡种返回 false（原版宽度）、
	///     注册了但未设 ForwardWidth 时返回 false（原版宽度）、空对象安全（原版矩形宽度由局内 GetPlantAttackRect 行为覆盖）。
	/// 注意：headless 实体用 GetUninitializedObject 构造、仅设置缝判定相关字段；巨人 TakeDamage 反伤、
	/// ModPlantDamageApi 事件派发与引擎每 tick 状态机分派不在 headless 演练范围（由局内行为覆盖）。
	/// </summary>
	internal static class ModVanillaMechanicsSelfTest
	{
		private const string Owner = "vanilla_mechanics_selftest";

		private static bool Throws<T>(Action theAction) where T : Exception
		{
			try { theAction(); return false; }
			catch (T) { return true; }
			catch { return false; }
		}

		private static Plant HeadlessPlant(SeedType theSeedType, int theHealth)
		{
			Plant p = (Plant)FormatterServices.GetUninitializedObject(typeof(Plant));
			p.mSeedType = theSeedType;
			p.mPlantHealth = theHealth;
			p.mDead = false;
			p.mState = PlantState.STATE_READY;
			return p;
		}

		private static Zombie HeadlessZombie(HelmType theHelmType)
		{
			Zombie z = (Zombie)FormatterServices.GetUninitializedObject(typeof(Zombie));
			z.mHelmType = theHelmType;
			return z;
		}

		internal static bool Run(StringBuilder theReport)
		{
			int passed = 0, failed = 0;
			List<string> fails = new List<string>();
			Action<bool, string> Expect = delegate(bool ok, string name)
			{
				if (ok) passed++;
				else { failed++; fails.Add(name); }
			};

			try
			{
				using (ModContext.Activate(new ModOwner(Owner, "VanillaMechanicsSelfTest", typeof(ModVanillaMechanicsSelfTest).Assembly)))
				{
					// ================= 巨人砸击改造 =================
					// ---- 1) 注册校验 ----
					Expect(Throws<ArgumentNullException>(delegate { ModGargantuarSmashRegistry.Register(null); }), "GM01 null override rejected");
					Expect(Throws<ArgumentException>(delegate { ModGargantuarSmashRegistry.Register(new ModGargantuarSmashOverride()); }), "GM02 missing id rejected");
					Expect(Throws<ArgumentException>(delegate { ModGargantuarSmashRegistry.Register(new ModGargantuarSmashOverride { Id = "other:stolen", SeedType = 46, SmashDamage = 1800 }); }), "GM03 foreign owner prefix rejected");
					Expect(Throws<ArgumentException>(delegate { ModGargantuarSmashRegistry.Register(new ModGargantuarSmashOverride { Id = "bad", SeedType = -1, SmashDamage = 1800 }); }), "GM04 negative seed rejected");
					Expect(Throws<ArgumentException>(delegate { ModGargantuarSmashRegistry.Register(new ModGargantuarSmashOverride { Id = "bad", SeedType = 46 }); }), "GM05 missing SmashDamage rejected");
					Expect(Throws<ArgumentException>(delegate { ModGargantuarSmashRegistry.Register(new ModGargantuarSmashOverride { Id = "bad", SeedType = 46, SmashDamage = -1 }); }), "GM06 negative SmashDamage rejected");
					Expect(Throws<ArgumentException>(delegate { ModGargantuarSmashRegistry.Register(new ModGargantuarSmashOverride { Id = "bad", SeedType = 46, SmashDamage = 100, ReflectDamage = -5 }); }), "GM07 negative ReflectDamage rejected");
					Expect(Throws<ArgumentException>(delegate { ModGargantuarSmashRegistry.Register(new ModGargantuarSmashOverride { Id = "bad", SeedType = 46, SmashDamage = 100, TransformOnLethalSeedType = -2 }); }), "GM08 TransformOnLethalSeedType below -1 rejected");
					Expect(Throws<ArgumentException>(delegate { ModGargantuarSmashRegistry.Register(new ModGargantuarSmashOverride { Id = "bad", SeedType = 46, SmashDamage = 100, ReflectDamageFlags = -1 }); })
						&& Throws<ArgumentException>(delegate { ModGargantuarSmashRegistry.Register(new ModGargantuarSmashOverride { Id = "bad", SeedType = 46, SmashDamage = 100, SmashDamageFlags = -1 }); }), "GM09 negative flags rejected");

					// ---- 2) 归一化与查询 ----
					ModGargantuarSmashOverride spike = ModGargantuarSmashRegistry.Register(new ModGargantuarSmashOverride { Id = "spikerock_smash", SeedType = (int)SeedType.SEED_SPIKEROCK, SmashDamage = 1800, ReflectDamage = 20, ReflectDamageFlags = 32, SmashDamageFlags = 0 });
					Expect(spike.IsActive && spike.OwnerId == Owner && spike.Id == Owner + ":spikerock_smash" && spike.Name == "spikerock_smash" && ModGargantuarSmashRegistry.HasAny, "GM20 register normalizes id/name, marks active and sets HasAny");
					Expect(ReferenceEquals(ModGargantuarSmashRegistry.GetOverride("spikerock_smash"), spike), "GM21 GetOverride local name");
					Expect(ReferenceEquals(ModGargantuarSmashRegistry.GetOverride(Owner + ":spikerock_smash"), spike), "GM22 GetOverride full id");
					Expect(ModGargantuarSmashRegistry.GetOverride("nonexistent_xyz") == null, "GM23 missing id returns null");
					Expect(ReferenceEquals(ModGargantuarSmashRegistry.GetEffectiveOverride((int)SeedType.SEED_SPIKEROCK), spike), "GM24 GetEffectiveOverride by seed");
					int smashDmg;
					Expect(ModGargantuarSmashRegistry.TryGetSmashDamage((int)SeedType.SEED_SPIKEROCK, out smashDmg) && smashDmg == 1800, "GM25 TryGetSmashDamage returns registered damage");
					Expect(!ModGargantuarSmashRegistry.TryGetSmashDamage(190001, out smashDmg), "GM26 TryGetSmashDamage unregistered seed returns false");

					// ---- 3) 砸击缝判定端：安全分支 ----
					Expect(!ModGargantuarSmashRegistry.TryHandleGargantuarSmash(HeadlessZombie(HelmType.HELMTYPE_NONE), null), "GM30 null plant is safe");
					Plant deadPlant = HeadlessPlant(SeedType.SEED_SPIKEROCK, 1000);
					deadPlant.mDead = true;
					Expect(!ModGargantuarSmashRegistry.TryHandleGargantuarSmash(HeadlessZombie(HelmType.HELMTYPE_NONE), deadPlant), "GM31 dead plant not handled");
					Expect(!ModGargantuarSmashRegistry.TryHandleGargantuarSmash(HeadlessZombie(HelmType.HELMTYPE_NONE), HeadlessPlant((SeedType)190001, 1000)), "GM32 unregistered seed falls through to vanilla");

					// ---- 4) 致命一击变身分支（ReflectDamage=null 避开 headless TakeDamage）----
					ModGargantuarSmashRegistry.Register(new ModGargantuarSmashOverride { Id = "tallnut_lethal", SeedType = (int)SeedType.SEED_TALLNUT, SmashDamage = 1800, TransformOnLethalSeedType = (int)SeedType.SEED_SQUASH });
					Plant lethal = HeadlessPlant(SeedType.SEED_TALLNUT, 800);
					Expect(ModGargantuarSmashRegistry.TryHandleGargantuarSmash(HeadlessZombie(HelmType.HELMTYPE_NONE), lethal)
						&& lethal.mSeedType == SeedType.SEED_SQUASH && lethal.mState == PlantState.STATE_NOTREADY && lethal.mPlantHealth == 800,
						"GM33 lethal smash transforms to target, preserves health, resets state");
					// 变身后的植物（已是倭瓜）不再命中高坚果改造缝
					Expect(!ModGargantuarSmashRegistry.TryHandleGargantuarSmash(HeadlessZombie(HelmType.HELMTYPE_NONE), lethal), "GM34 transformed plant no longer matches smash rule");

					// ---- 5) 非致命 / 未配变异的致命：经伤害管道扣血 ----
					ModGargantuarSmashRegistry.Register(new ModGargantuarSmashOverride { Id = "spike_plain", SeedType = 190002, SmashDamage = 500 });
					Plant nonLethal = HeadlessPlant((SeedType)190002, 5000);
					Expect(ModGargantuarSmashRegistry.TryHandleGargantuarSmash(HeadlessZombie(HelmType.HELMTYPE_NONE), nonLethal) && nonLethal.mPlantHealth == 4500 && nonLethal.mSeedType == (SeedType)190002,
						"GM35 non-lethal smash reduces health via damage pipeline, no transform");
					Plant lethalNoTransform = HeadlessPlant((SeedType)190002, 100);
					Expect(ModGargantuarSmashRegistry.TryHandleGargantuarSmash(HeadlessZombie(HelmType.HELMTYPE_NONE), lethalNoTransform) && lethalNoTransform.mPlantHealth <= 0 && lethalNoTransform.mSeedType == (SeedType)190002,
						"GM36 lethal smash without transform target reduces health to <=0, no transform");

					// ---- 6) 优先级与同优后注册胜 ----
					ModGargantuarSmashRegistry.Register(new ModGargantuarSmashOverride { Id = "wn_low", SeedType = (int)SeedType.SEED_WALLNUT, SmashDamage = 100, Priority = 0 });
					ModGargantuarSmashOverride wnHigh = ModGargantuarSmashRegistry.Register(new ModGargantuarSmashOverride { Id = "wn_high", SeedType = (int)SeedType.SEED_WALLNUT, SmashDamage = 900, Priority = 5 });
					int wnDmg;
					Expect(ModGargantuarSmashRegistry.TryGetSmashDamage((int)SeedType.SEED_WALLNUT, out wnDmg) && wnDmg == 900, "GM50 higher priority smash wins");
					ModGargantuarSmashRegistry.Register(new ModGargantuarSmashOverride { Id = "wn_high2", SeedType = (int)SeedType.SEED_WALLNUT, SmashDamage = 700, Priority = 5 });
					Expect(ModGargantuarSmashRegistry.TryGetSmashDamage((int)SeedType.SEED_WALLNUT, out wnDmg) && wnDmg == 700, "GM51 same priority later registration wins");
					Expect(ReferenceEquals(ModGargantuarSmashRegistry.GetEffectiveOverride((int)SeedType.SEED_WALLNUT), wnHigh) == false, "GM52 effective override is the latest same-priority entry");

					// ---- 7) 注销与按 owner 清理 ----
					Expect(ModGargantuarSmashRegistry.Unregister("wn_high2"), "GM70 Unregister by local id");
					Expect(!ModGargantuarSmashRegistry.Unregister("wn_high2"), "GM71 Unregister missing id returns false");
					Expect(ModGargantuarSmashRegistry.GetOverride("spikerock_smash") != null, "GM72 other overrides untouched");
					int removed = ModGargantuarSmashRegistry.UnregisterByOwner(Owner);
					int leftForOwner = 0;
					foreach (ModGargantuarSmashOverride d in ModGargantuarSmashRegistry.GetOverrides()) if (d.OwnerId == Owner) leftForOwner++;
					Expect(removed >= 5 && leftForOwner == 0, "GM73 UnregisterByOwner clears all own overrides");
					Expect(ModGargantuarSmashRegistry.UnregisterByOwner("no_such_owner_xyz") == 0, "GM74 unknown owner cleanup returns 0");

					// ================= 磁力菇选目标过滤 =================
					// ---- 8) 注册校验 ----
					Expect(Throws<ArgumentNullException>(delegate { ModMagnetTargetRegistry.Register(null); }), "MT01 null override rejected");
					Expect(Throws<ArgumentException>(delegate { ModMagnetTargetRegistry.Register(new ModMagnetTargetOverride()); }), "MT02 missing id rejected");
					Expect(Throws<ArgumentException>(delegate { ModMagnetTargetRegistry.Register(new ModMagnetTargetOverride { Id = "other:stolen", ExcludeHelmTypeMask = 8 }); }), "MT03 foreign owner prefix rejected");
					Expect(Throws<ArgumentException>(delegate { ModMagnetTargetRegistry.Register(new ModMagnetTargetOverride { Id = "bad", ExcludeHelmTypeMask = 0 }); }), "MT04 zero mask rejected");
					Expect(Throws<ArgumentException>(delegate { ModMagnetTargetRegistry.Register(new ModMagnetTargetOverride { Id = "bad", ExcludeHelmTypeMask = -1 }); }), "MT05 negative mask rejected");

					// ---- 9) 归一化与查询 ----
					ModMagnetTargetOverride football = ModMagnetTargetRegistry.Register(new ModMagnetTargetOverride { Id = "magnet_no_football", ExcludeHelmTypeMask = 1 << (int)HelmType.HELMTYPE_FOOTBALL });
					Expect(football.IsActive && football.OwnerId == Owner && football.Id == Owner + ":magnet_no_football" && football.Name == "magnet_no_football" && ModMagnetTargetRegistry.HasAny, "MT20 register normalizes id/name, marks active and sets HasAny");
					Expect(ReferenceEquals(ModMagnetTargetRegistry.GetOverride("magnet_no_football"), football), "MT21 GetOverride local name");
					Expect(ReferenceEquals(ModMagnetTargetRegistry.GetOverride(Owner + ":magnet_no_football"), football), "MT22 GetOverride full id");
					Expect(ModMagnetTargetRegistry.GetOverride("nonexistent_xyz") == null, "MT23 missing id returns null");

					// ---- 10) 选目标缝判定端 ----
					Expect(ModMagnetTargetRegistry.IsMagnetTargetExcluded(HeadlessZombie(HelmType.HELMTYPE_FOOTBALL)), "MT30 football helm excluded");
					Expect(!ModMagnetTargetRegistry.IsMagnetTargetExcluded(HeadlessZombie(HelmType.HELMTYPE_PAIL)), "MT31 other helm not excluded");
					Expect(!ModMagnetTargetRegistry.IsMagnetTargetExcluded(HeadlessZombie(HelmType.HELMTYPE_NONE)), "MT32 no helm not excluded");
					Expect(!ModMagnetTargetRegistry.IsMagnetTargetExcluded(null), "MT33 null zombie is safe");
					Expect(ModMagnetTargetRegistry.IsExcluded((int)HelmType.HELMTYPE_FOOTBALL) && !ModMagnetTargetRegistry.IsExcluded((int)HelmType.HELMTYPE_PAIL), "MT34 IsExcluded query endpoint");
					Expect(!ModMagnetTargetRegistry.IsExcluded(31) && !ModMagnetTargetRegistry.IsExcluded(-1), "MT35 out-of-range helm value not excluded");

					// ---- 11) 多位并集 ----
					ModMagnetTargetRegistry.Register(new ModMagnetTargetOverride { Id = "magnet_no_pail", ExcludeHelmTypeMask = 1 << (int)HelmType.HELMTYPE_PAIL });
					Expect(ModMagnetTargetRegistry.IsMagnetTargetExcluded(HeadlessZombie(HelmType.HELMTYPE_FOOTBALL)) && ModMagnetTargetRegistry.IsMagnetTargetExcluded(HeadlessZombie(HelmType.HELMTYPE_PAIL)), "MT50 multiple rules union their helm masks");
					Expect(!ModMagnetTargetRegistry.IsMagnetTargetExcluded(HeadlessZombie(HelmType.HELMTYPE_TRAFFIC_CONE)), "MT51 unlisted helm still not excluded under union");
					Expect(Throws<ArgumentException>(delegate { ModMagnetTargetRegistry.Register(new ModMagnetTargetOverride { Id = "bad", ExcludeHelmTypeMask = 0, ExcludeZombieTypes = new int[0] }); })
						&& Throws<ArgumentException>(delegate { ModMagnetTargetRegistry.Register(new ModMagnetTargetOverride { Id = "bad", ExcludeZombieTypes = new int[] { -1 } }); }), "MT52 empty/invalid ExcludeZombieTypes rejected");
					ModMagnetTargetRegistry.Register(new ModMagnetTargetOverride { Id = "magnet_no_football_type", ExcludeZombieTypes = new int[] { (int)ZombieType.ZOMBIE_FOOTBALL } });
					Zombie footballTypeZombie = HeadlessZombie(HelmType.HELMTYPE_TRAFFIC_CONE);
					footballTypeZombie.mZombieType = ZombieType.ZOMBIE_FOOTBALL;
					Expect(ModMagnetTargetRegistry.IsMagnetTargetExcluded(footballTypeZombie), "MT53 ExcludeZombieTypes excludes matching zombie type even without helm mask");
					Expect(!ModMagnetTargetRegistry.IsMagnetTargetExcluded(HeadlessZombie(HelmType.HELMTYPE_TRAFFIC_CONE)), "MT54 other zombie types unaffected by type exclusion");

					// ---- 12) 注销与按 owner 清理 ----
					Expect(ModMagnetTargetRegistry.Unregister("magnet_no_pail"), "MT70 Unregister by local id");
					Expect(!ModMagnetTargetRegistry.Unregister("magnet_no_pail"), "MT71 Unregister missing id returns false");
					Expect(ModMagnetTargetRegistry.GetOverride("magnet_no_football") != null, "MT72 other overrides untouched");
					int removedMagnet = ModMagnetTargetRegistry.UnregisterByOwner(Owner);
					int leftMagnetForOwner = 0;
					foreach (ModMagnetTargetOverride d in ModMagnetTargetRegistry.GetOverrides()) if (d.OwnerId == Owner) leftMagnetForOwner++;
					Expect(removedMagnet >= 1 && leftMagnetForOwner == 0, "MT73 UnregisterByOwner clears all own rules");
					Expect(ModMagnetTargetRegistry.UnregisterByOwner("no_such_owner_xyz") == 0, "MT74 unknown owner cleanup returns 0");

					// ================= 大嘴花吞噬改造 =================
					// ---- 13) 注册校验 ----
					Expect(Throws<ArgumentNullException>(delegate { ModChomperRegistry.Register(null); }), "CH01 null override rejected");
					Expect(Throws<ArgumentException>(delegate { ModChomperRegistry.Register(new ModChomperOverride()); }), "CH02 missing id rejected");
					Expect(Throws<ArgumentException>(delegate { ModChomperRegistry.Register(new ModChomperOverride { Id = "other:stolen", SeedType = (int)SeedType.SEED_CHOMPER }); }), "CH03 foreign owner prefix rejected");
					Expect(Throws<ArgumentException>(delegate { ModChomperRegistry.Register(new ModChomperOverride { Id = "bad", SeedType = -1 }); }), "CH04 negative seed rejected");
					Expect(Throws<ArgumentException>(delegate { ModChomperRegistry.Register(new ModChomperOverride { Id = "bad", SeedType = (int)SeedType.SEED_CHOMPER, DigestionCountdown = 0 }); }), "CH05 non-positive DigestionCountdown rejected");
					Expect(Throws<ArgumentException>(delegate { ModChomperRegistry.Register(new ModChomperOverride { Id = "bad", SeedType = (int)SeedType.SEED_CHOMPER, BiteInsteadOfSwallowZombieTypes = new int[] { -1 } }); }), "CH06 negative zombie type rejected");
					Expect(Throws<ArgumentException>(delegate { ModChomperRegistry.Register(new ModChomperOverride { Id = "bad", SeedType = (int)SeedType.SEED_CHOMPER, BiteDamage = -1 }); }), "CH07 negative BiteDamage rejected");

					// ---- 14) 归一化与查询 ----
					ModChomperOverride chomperFull = ModChomperRegistry.Register(new ModChomperOverride
					{
						Id = "chomper_full",
						SeedType = (int)SeedType.SEED_CHOMPER,
						BiteInsteadOfSwallowZombieTypes = new int[] { (int)ZombieType.ZOMBIE_GARGANTUAR, (int)ZombieType.ZOMBIE_FOOTBALL },
						DigestionCountdown = 2500,
						BiteDamage = 55
					});
					Expect(chomperFull.IsActive && chomperFull.OwnerId == Owner && chomperFull.Id == Owner + ":chomper_full" && chomperFull.Name == "chomper_full" && ModChomperRegistry.HasAny, "CH20 register normalizes id/name, marks active and sets HasAny");
					Expect(ReferenceEquals(ModChomperRegistry.GetOverride("chomper_full"), chomperFull), "CH21 GetOverride local name");
					Expect(ReferenceEquals(ModChomperRegistry.GetOverride(Owner + ":chomper_full"), chomperFull), "CH22 GetOverride full id");
					Expect(ModChomperRegistry.GetOverride("nonexistent_xyz") == null, "CH23 missing id returns null");
					Expect(ReferenceEquals(ModChomperRegistry.GetEffectiveOverride((int)SeedType.SEED_CHOMPER), chomperFull), "CH24 GetEffectiveOverride by seed");

					// ---- 15) 吞噬缝判定端：啃咬集合三态语义 ----
					// 定义集合 → true（调用方按集合判定）；集合为 null → false（调用方沿用原版）；未注册 → false。
					int[] biteTypes;
					Expect(ModChomperRegistry.TryGetBiteInsteadOfSwallowTypes(HeadlessPlant(SeedType.SEED_CHOMPER, 300), out biteTypes)
						&& biteTypes.Length == 2
						&& Array.IndexOf(biteTypes, (int)ZombieType.ZOMBIE_GARGANTUAR) >= 0
						&& Array.IndexOf(biteTypes, (int)ZombieType.ZOMBIE_FOOTBALL) >= 0
						&& Array.IndexOf(biteTypes, (int)ZombieType.ZOMBIE_BOSS) < 0,
						"CH30 registered bite set returned verbatim (gargantuar+football, boss excluded)");
					Expect(!ModChomperRegistry.TryGetBiteInsteadOfSwallowTypes(HeadlessPlant((SeedType)190001, 300), out biteTypes), "CH31 unregistered seed returns false (vanilla fallback)");
					// 仅消化覆盖（未定义啃咬集合）→ false，调用方沿用原版啃咬集合（关键：不因"僵尸不在集合"误回退原版）
					ModChomperRegistry.Register(new ModChomperOverride { Id = "chomper_digest_only", SeedType = 190003, DigestionCountdown = 3000 });
					Expect(!ModChomperRegistry.TryGetBiteInsteadOfSwallowTypes(HeadlessPlant((SeedType)190003, 300), out biteTypes), "CH32 digest-only override (null bite set) returns false");
					Expect(!ModChomperRegistry.TryGetBiteInsteadOfSwallowTypes(null, out biteTypes), "CH33 null chomper is safe");

					// ---- 16) 消化倒计时缝判定端 ----
					Expect(ModChomperRegistry.GetDigestionCountdown(HeadlessPlant(SeedType.SEED_CHOMPER, 300)) == 2500, "CH40 digestion countdown override applies");
					Expect(ModChomperRegistry.GetDigestionCountdown(HeadlessPlant((SeedType)190003, 300)) == 3000, "CH41 digest-only override applies");
					Expect(ModChomperRegistry.GetDigestionCountdown(HeadlessPlant((SeedType)190001, 300)) == 4000, "CH42 unregistered seed returns vanilla 4000");
					Expect(ModChomperRegistry.GetDigestionCountdown(null) == 4000, "CH43 null chomper returns vanilla 4000");
					Expect(ModChomperRegistry.GetBiteDamage(HeadlessPlant(SeedType.SEED_CHOMPER, 300)) == 55, "CH44 BiteDamage override applies");
					Expect(ModChomperRegistry.GetBiteDamage(HeadlessPlant((SeedType)190001, 300)) == 40 && ModChomperRegistry.GetBiteDamage(null) == 40, "CH45 unregistered/null chomper returns vanilla BiteDamage 40");

					// ---- 17) 优先级与同优后注册胜 ----
					ModChomperRegistry.Register(new ModChomperOverride { Id = "prio_low", SeedType = 190004, DigestionCountdown = 1000, Priority = 0 });
					ModChomperRegistry.Register(new ModChomperOverride { Id = "prio_high", SeedType = 190004, DigestionCountdown = 2000, Priority = 5 });
					Expect(ModChomperRegistry.GetDigestionCountdown(HeadlessPlant((SeedType)190004, 300)) == 2000, "CH50 higher priority wins");
					ModChomperOverride prioHigh2 = ModChomperRegistry.Register(new ModChomperOverride { Id = "prio_high2", SeedType = 190004, DigestionCountdown = 3000, Priority = 5 });
					Expect(ModChomperRegistry.GetDigestionCountdown(HeadlessPlant((SeedType)190004, 300)) == 3000, "CH51 same priority later registration wins");
					Expect(ReferenceEquals(ModChomperRegistry.GetEffectiveOverride(190004), prioHigh2), "CH52 effective override is the latest same-priority entry");

					// ---- 18) 注销与按 owner 清理 ----
					Expect(ModChomperRegistry.Unregister("prio_high2"), "CH70 Unregister by local id");
					Expect(!ModChomperRegistry.Unregister("prio_high2"), "CH71 Unregister missing id returns false");
					Expect(ModChomperRegistry.GetOverride("chomper_full") != null, "CH72 other overrides untouched");
					int removedChomper = ModChomperRegistry.UnregisterByOwner(Owner);
					int leftChomperForOwner = 0;
					foreach (ModChomperOverride d in ModChomperRegistry.GetOverrides()) if (d.OwnerId == Owner) leftChomperForOwner++;
					Expect(removedChomper >= 4 && leftChomperForOwner == 0, "CH73 UnregisterByOwner clears all own overrides");
					Expect(ModChomperRegistry.UnregisterByOwner("no_such_owner_xyz") == 0, "CH74 unknown owner cleanup returns 0");

					// ================= 阳光菇成长与产量 =================
					// ---- 19) 注册校验 ----
					Expect(Throws<ArgumentNullException>(delegate { ModSunShroomRegistry.Register(null); }), "SS01 null override rejected");
					Expect(Throws<ArgumentException>(delegate { ModSunShroomRegistry.Register(new ModSunShroomOverride()); }), "SS02 missing id rejected");
					Expect(Throws<ArgumentException>(delegate { ModSunShroomRegistry.Register(new ModSunShroomOverride { Id = "other:stolen", SeedType = (int)SeedType.SEED_SUNSHROOM, GrowthCountdown = 9000 }); }), "SS03 foreign owner prefix rejected");
					Expect(Throws<ArgumentException>(delegate { ModSunShroomRegistry.Register(new ModSunShroomOverride { Id = "bad", SeedType = -1, GrowthCountdown = 9000 }); }), "SS04 negative seed rejected");
					Expect(Throws<ArgumentException>(delegate { ModSunShroomRegistry.Register(new ModSunShroomOverride { Id = "bad", SeedType = (int)SeedType.SEED_SUNSHROOM, GrowthCountdown = 0 }); }), "SS05 non-positive GrowthCountdown rejected");
					Expect(Throws<ArgumentException>(delegate { ModSunShroomRegistry.Register(new ModSunShroomOverride { Id = "bad", SeedType = (int)SeedType.SEED_SUNSHROOM, SmallSunCoinType = -1 }); }), "SS06 negative SmallSunCoinType rejected");
					int invalidCoin = Enum.GetValues(typeof(CoinType)).Length;
					Expect(Throws<ArgumentException>(delegate { ModSunShroomRegistry.Register(new ModSunShroomOverride { Id = "bad", SeedType = (int)SeedType.SEED_SUNSHROOM, BigSunCoinType = invalidCoin }); }), "SS07 out-of-range BigSunCoinType rejected");
					Expect(Throws<ArgumentException>(delegate { ModSunShroomRegistry.Register(new ModSunShroomOverride { Id = "bad", SeedType = (int)SeedType.SEED_SUNSHROOM }); }), "SS08 all fields null rejected");
					Expect(Throws<ArgumentException>(delegate { ModSunShroomRegistry.Register(new ModSunShroomOverride { Id = "bad", SeedType = (int)SeedType.SEED_SUNSHROOM, SmallSunDropCount = 0 }); })
						&& Throws<ArgumentException>(delegate { ModSunShroomRegistry.Register(new ModSunShroomOverride { Id = "bad", SeedType = (int)SeedType.SEED_SUNSHROOM, BigSunDropCount = -1 }); }), "SS09 non-positive drop counts rejected");

					// ---- 20) 归一化与查询 ----
					ModSunShroomOverride sunshroomFull = ModSunShroomRegistry.Register(new ModSunShroomOverride
					{
						Id = "sunshroom_test",
						SeedType = (int)SeedType.SEED_SUNSHROOM,
						GrowthCountdown = 9000,
						SmallSunCoinType = (int)CoinType.COIN_SUN,
						BigSunCoinType = (int)CoinType.COIN_LARGESUN,
						SmallSunDropCount = 2,
						BigSunDropCount = 3
					});
					Expect(sunshroomFull.IsActive && sunshroomFull.OwnerId == Owner && sunshroomFull.Id == Owner + ":sunshroom_test" && sunshroomFull.Name == "sunshroom_test" && ModSunShroomRegistry.HasAny, "SS20 register normalizes id/name, marks active and sets HasAny");
					Expect(ReferenceEquals(ModSunShroomRegistry.GetOverride("sunshroom_test"), sunshroomFull), "SS21 GetOverride local name");
					Expect(ReferenceEquals(ModSunShroomRegistry.GetOverride(Owner + ":sunshroom_test"), sunshroomFull), "SS22 GetOverride full id");
					Expect(ModSunShroomRegistry.GetOverride("nonexistent_xyz") == null, "SS23 missing id returns null");
					Expect(ReferenceEquals(ModSunShroomRegistry.GetEffectiveOverride((int)SeedType.SEED_SUNSHROOM), sunshroomFull), "SS24 GetEffectiveOverride by seed");

					// ---- 21) 成长倒计时缝判定端 ----
					Expect(ModSunShroomRegistry.GetGrowthCountdown(HeadlessPlant(SeedType.SEED_SUNSHROOM, 300)) == 9000, "SS30 growth countdown override applies");
					Expect(ModSunShroomRegistry.GetGrowthCountdown(HeadlessPlant((SeedType)190001, 300)) == 12000, "SS31 unregistered seed returns vanilla 12000");
					// 仅产量覆盖（未设 GrowthCountdown）→ 成长时间保持原版
					ModSunShroomRegistry.Register(new ModSunShroomOverride { Id = "sunshroom_small_only", SeedType = 190005, SmallSunCoinType = (int)CoinType.COIN_SUN });
					Expect(ModSunShroomRegistry.GetGrowthCountdown(HeadlessPlant((SeedType)190005, 300)) == 12000, "SS32 coin-only override keeps vanilla growth");
					Expect(ModSunShroomRegistry.GetGrowthCountdown(null) == 12000, "SS33 null sun-shroom returns vanilla 12000");

					// ---- 22) 产量缝判定端：状态相关币种 ----
					CoinType prodCoin;
					Plant ssSmall = HeadlessPlant(SeedType.SEED_SUNSHROOM, 300);
					ssSmall.mState = PlantState.STATE_SUNSHROOM_SMALL;
					Expect(ModSunShroomRegistry.TryGetProductionCoin(ssSmall, out prodCoin) && prodCoin == CoinType.COIN_SUN, "SS40 small state yields small coin override");
					Plant ssBig = HeadlessPlant(SeedType.SEED_SUNSHROOM, 300);
					ssBig.mState = PlantState.STATE_SUNSHROOM_BIG;
					Expect(ModSunShroomRegistry.TryGetProductionCoin(ssBig, out prodCoin) && prodCoin == CoinType.COIN_LARGESUN, "SS41 big state yields big coin override");
					// 仅设幼苗币种的注册：成熟期未设覆盖 → false（调用方沿用原版成熟币种）
					Plant ssPartialBig = HeadlessPlant((SeedType)190005, 300);
					ssPartialBig.mState = PlantState.STATE_SUNSHROOM_BIG;
					Expect(!ModSunShroomRegistry.TryGetProductionCoin(ssPartialBig, out prodCoin), "SS42 state without coin override falls back to vanilla");
					Expect(!ModSunShroomRegistry.TryGetProductionCoin(HeadlessPlant((SeedType)190001, 300), out prodCoin), "SS43 unregistered seed returns false");
					Expect(!ModSunShroomRegistry.TryGetProductionCoin(null, out prodCoin), "SS44 null sun-shroom is safe");
					Expect(ModSunShroomRegistry.GetProductionDropCount(ssSmall) == 2 && ModSunShroomRegistry.GetProductionDropCount(ssBig) == 3, "SS45 state-specific drop counts override");
					Expect(ModSunShroomRegistry.GetProductionDropCount(HeadlessPlant((SeedType)190001, 300)) == 1 && ModSunShroomRegistry.GetProductionDropCount(null) == 1, "SS46 unregistered/null sun-shroom returns vanilla drop count 1");

					// ---- 23) 优先级与同优后注册胜 ----
					ModSunShroomRegistry.Register(new ModSunShroomOverride { Id = "ss_prio_low", SeedType = 190006, GrowthCountdown = 1000, Priority = 0 });
					ModSunShroomRegistry.Register(new ModSunShroomOverride { Id = "ss_prio_high", SeedType = 190006, GrowthCountdown = 2000, Priority = 5 });
					Expect(ModSunShroomRegistry.GetGrowthCountdown(HeadlessPlant((SeedType)190006, 300)) == 2000, "SS50 higher priority wins");
					ModSunShroomOverride ssPrioHigh2 = ModSunShroomRegistry.Register(new ModSunShroomOverride { Id = "ss_prio_high2", SeedType = 190006, GrowthCountdown = 3000, Priority = 5 });
					Expect(ModSunShroomRegistry.GetGrowthCountdown(HeadlessPlant((SeedType)190006, 300)) == 3000, "SS51 same priority later registration wins");
					Expect(ReferenceEquals(ModSunShroomRegistry.GetEffectiveOverride(190006), ssPrioHigh2), "SS52 effective override is the latest same-priority entry");

					// ---- 24) 注销与按 owner 清理 ----
					Expect(ModSunShroomRegistry.Unregister("ss_prio_high2"), "SS70 Unregister by local id");
					Expect(!ModSunShroomRegistry.Unregister("ss_prio_high2"), "SS71 Unregister missing id returns false");
					Expect(ModSunShroomRegistry.GetOverride("sunshroom_test") != null, "SS72 other overrides untouched");
					int removedSunShroom = ModSunShroomRegistry.UnregisterByOwner(Owner);
					int leftSunShroomForOwner = 0;
					foreach (ModSunShroomOverride d in ModSunShroomRegistry.GetOverrides()) if (d.OwnerId == Owner) leftSunShroomForOwner++;
					Expect(removedSunShroom >= 4 && leftSunShroomForOwner == 0, "SS73 UnregisterByOwner clears all own overrides");
					Expect(ModSunShroomRegistry.UnregisterByOwner("no_such_owner_xyz") == 0, "SS74 unknown owner cleanup returns 0");

					// ================= 火爆辣椒冰爆改造 =================
					// ---- 25) 注册校验 ----
					Expect(Throws<ArgumentNullException>(delegate { ModJalapenoRegistry.Register(null); }), "JL01 null override rejected");
					Expect(Throws<ArgumentException>(delegate { ModJalapenoRegistry.Register(new ModJalapenoOverride()); }), "JL02 missing id rejected");
					Expect(Throws<ArgumentException>(delegate { ModJalapenoRegistry.Register(new ModJalapenoOverride { Id = "other:stolen", SeedType = (int)SeedType.SEED_JALAPENO, Damage = 1000 }); }), "JL03 foreign owner prefix rejected");
					Expect(Throws<ArgumentException>(delegate { ModJalapenoRegistry.Register(new ModJalapenoOverride { Id = "bad", SeedType = -1, Damage = 1000 }); }), "JL04 negative seed rejected");
					Expect(Throws<ArgumentException>(delegate { ModJalapenoRegistry.Register(new ModJalapenoOverride { Id = "bad", SeedType = (int)SeedType.SEED_JALAPENO, Damage = -1 }); }), "JL05 negative Damage rejected");
					Expect(Throws<ArgumentException>(delegate { ModJalapenoRegistry.Register(new ModJalapenoOverride { Id = "bad", SeedType = (int)SeedType.SEED_JALAPENO, Damage = 1000, FreezeTicks = 0 }); }), "JL06 non-positive FreezeTicks rejected");
					Expect(Throws<ArgumentException>(delegate { ModJalapenoRegistry.Register(new ModJalapenoOverride { Id = "bad", SeedType = (int)SeedType.SEED_JALAPENO, Damage = 1000, FreezeTicks = -5 }); }), "JL07 negative FreezeTicks rejected");
					Expect(Throws<ArgumentException>(delegate { ModJalapenoRegistry.Register(new ModJalapenoOverride { Id = "bad", SeedType = (int)SeedType.SEED_JALAPENO, Damage = 1000, RowRange = -1 }); })
						&& Throws<ArgumentException>(delegate { ModJalapenoRegistry.Register(new ModJalapenoOverride { Id = "bad", SeedType = (int)SeedType.SEED_JALAPENO, Damage = 1000, DamageFlags = -1 }); })
						&& Throws<ArgumentException>(delegate { ModJalapenoRegistry.Register(new ModJalapenoOverride { Id = "bad", SeedType = (int)SeedType.SEED_JALAPENO, Damage = 1000, SlowTicks = 0 }); })
						&& Throws<ArgumentException>(delegate { ModJalapenoRegistry.Register(new ModJalapenoOverride { Id = "bad", SeedType = (int)SeedType.SEED_JALAPENO, Damage = 1000, StatusDurationTicks = 0 }); })
						&& Throws<ArgumentException>(delegate { ModJalapenoRegistry.Register(new ModJalapenoOverride { Id = "bad", SeedType = (int)SeedType.SEED_JALAPENO, Damage = 1000, FreezeStatusId = "no_such_status" }); })
						&& Throws<ArgumentException>(delegate { ModJalapenoRegistry.Register(new ModJalapenoOverride { Id = "bad", SeedType = (int)SeedType.SEED_JALAPENO, Damage = 1000, StatusEffectId = "no_such_status" }); }), "JL08 invalid row range/damage flags/slow/status config rejected");

					// ---- 26) 归一化与查询 ----
					ModJalapenoOverride jalapenoFull = ModJalapenoRegistry.Register(new ModJalapenoOverride
					{
						Id = "jalapeno_test",
						SeedType = (int)SeedType.SEED_JALAPENO,
						Damage = 1000,
						FreezeTicks = 700
					});
					Expect(jalapenoFull.IsActive && jalapenoFull.OwnerId == Owner && jalapenoFull.Id == Owner + ":jalapeno_test" && jalapenoFull.Name == "jalapeno_test" && ModJalapenoRegistry.HasAny, "JL20 register normalizes id/name, marks active and sets HasAny");
					Expect(ReferenceEquals(ModJalapenoRegistry.GetOverride("jalapeno_test"), jalapenoFull), "JL21 GetOverride local name");
					Expect(ReferenceEquals(ModJalapenoRegistry.GetOverride(Owner + ":jalapeno_test"), jalapenoFull), "JL22 GetOverride full id");
					Expect(ModJalapenoRegistry.GetOverride("nonexistent_xyz") == null, "JL23 missing id returns null");
					Expect(ReferenceEquals(ModJalapenoRegistry.GetEffectiveOverride((int)SeedType.SEED_JALAPENO), jalapenoFull), "JL24 GetEffectiveOverride by seed");

					// ---- 27) 冰爆缝判定端 ----
					int jlDamage;
					int jlFreeze;
					Expect(ModJalapenoRegistry.TryGetConfig(HeadlessPlant(SeedType.SEED_JALAPENO, 300), out jlDamage, out jlFreeze) && jlDamage == 1000 && jlFreeze == 700, "JL30 registered seed yields damage and freeze config");
					Expect(!ModJalapenoRegistry.TryGetConfig(HeadlessPlant((SeedType)190001, 300), out jlDamage, out jlFreeze), "JL31 unregistered seed returns false (vanilla ash)");
					// 仅伤害覆盖（未设 FreezeTicks）→ 冰冻时长为 0（不冰冻）
					ModJalapenoRegistry.Register(new ModJalapenoOverride { Id = "jalapeno_damage_only", SeedType = 190008, Damage = 500 });
					Expect(ModJalapenoRegistry.TryGetConfig(HeadlessPlant((SeedType)190008, 300), out jlDamage, out jlFreeze) && jlDamage == 500 && jlFreeze == 0, "JL32 damage-only override yields zero freeze");
					Expect(!ModJalapenoRegistry.TryGetConfig(null, out jlDamage, out jlFreeze), "JL33 null jalapeno is safe");
					ModJalapenoOverride jalapenoRich = ModJalapenoRegistry.Register(new ModJalapenoOverride
					{
						Id = "jalapeno_rich", SeedType = 190014, Damage = 777, FreezeTicks = 123,
						RowRange = 2, DamageFlags = 0, SlowTicks = 55, ClearColdEffects = true,
						DestroyLadders = false, AffectHostilePlants = false
					});
					ModJalapenoConfig jlConfig;
					Expect(ModJalapenoRegistry.TryGetConfig(HeadlessPlant((SeedType)190014, 300), out jlConfig)
						&& jlConfig.Damage == 777 && jlConfig.FreezeTicks == 123 && jlConfig.RowRange == 2
						&& jlConfig.HasDamageFlags && jlConfig.DamageFlags == 0 && jlConfig.SlowTicks == 55
						&& jlConfig.ClearColdEffects && !jlConfig.DestroyLadders && !jlConfig.AffectHostilePlants,
						"JL34 extended row-effect snapshot config exposed");

					// ---- 28) 优先级与同优后注册胜 ----
					ModJalapenoRegistry.Register(new ModJalapenoOverride { Id = "jl_prio_low", SeedType = 190007, Damage = 100, Priority = 0 });
					ModJalapenoRegistry.Register(new ModJalapenoOverride { Id = "jl_prio_high", SeedType = 190007, Damage = 200, Priority = 5 });
					Expect(ModJalapenoRegistry.TryGetConfig(HeadlessPlant((SeedType)190007, 300), out jlDamage, out jlFreeze) && jlDamage == 200, "JL50 higher priority wins");
					ModJalapenoOverride jlPrioHigh2 = ModJalapenoRegistry.Register(new ModJalapenoOverride { Id = "jl_prio_high2", SeedType = 190007, Damage = 300, Priority = 5 });
					Expect(ModJalapenoRegistry.TryGetConfig(HeadlessPlant((SeedType)190007, 300), out jlDamage, out jlFreeze) && jlDamage == 300, "JL51 same priority later registration wins");
					Expect(ReferenceEquals(ModJalapenoRegistry.GetEffectiveOverride(190007), jlPrioHigh2), "JL52 effective override is the latest same-priority entry");

					// ---- 29) 注销与按 owner 清理 ----
					Expect(ModJalapenoRegistry.Unregister("jl_prio_high2"), "JL70 Unregister by local id");
					Expect(!ModJalapenoRegistry.Unregister("jl_prio_high2"), "JL71 Unregister missing id returns false");
					Expect(ModJalapenoRegistry.GetOverride("jalapeno_test") != null, "JL72 other overrides untouched");
					int removedJalapeno = ModJalapenoRegistry.UnregisterByOwner(Owner);
					int leftJalapenoForOwner = 0;
					foreach (ModJalapenoOverride d in ModJalapenoRegistry.GetOverrides()) if (d.OwnerId == Owner) leftJalapenoForOwner++;
					Expect(removedJalapeno >= 4 && leftJalapenoForOwner == 0, "JL73 UnregisterByOwner clears all own overrides");
					Expect(ModJalapenoRegistry.UnregisterByOwner("no_such_owner_xyz") == 0, "JL74 unknown owner cleanup returns 0");

					// ================= 土豆地雷出土与爆炸改造 =================
					// ---- 30) 注册校验 ----
					Expect(Throws<ArgumentNullException>(delegate { ModPotatoMineRegistry.Register(null); }), "PM01 null override rejected");
					Expect(Throws<ArgumentException>(delegate { ModPotatoMineRegistry.Register(new ModPotatoMineOverride()); }), "PM02 missing id rejected");
					Expect(Throws<ArgumentException>(delegate { ModPotatoMineRegistry.Register(new ModPotatoMineOverride { Id = "other:stolen", SeedType = (int)SeedType.SEED_POTATOMINE, EmergeCountdown = 1000 }); }), "PM03 foreign owner prefix rejected");
					Expect(Throws<ArgumentException>(delegate { ModPotatoMineRegistry.Register(new ModPotatoMineOverride { Id = "bad", SeedType = -1, EmergeCountdown = 1000 }); }), "PM04 negative seed rejected");
					Expect(Throws<ArgumentException>(delegate { ModPotatoMineRegistry.Register(new ModPotatoMineOverride { Id = "bad", SeedType = (int)SeedType.SEED_POTATOMINE, EmergeCountdown = 0 }); }), "PM05 non-positive EmergeCountdown rejected");
					Expect(Throws<ArgumentException>(delegate { ModPotatoMineRegistry.Register(new ModPotatoMineOverride { Id = "bad", SeedType = (int)SeedType.SEED_POTATOMINE, ExplosionRadius = 0 }); }), "PM06 non-positive ExplosionRadius rejected");
					Expect(Throws<ArgumentException>(delegate { ModPotatoMineRegistry.Register(new ModPotatoMineOverride { Id = "bad", SeedType = (int)SeedType.SEED_POTATOMINE, ExplosionRowRange = -1 }); }), "PM07 negative ExplosionRowRange rejected");
					Expect(Throws<ArgumentException>(delegate { ModPotatoMineRegistry.Register(new ModPotatoMineOverride { Id = "bad", SeedType = (int)SeedType.SEED_POTATOMINE, ExplosionDamage = -1 }); })
						&& Throws<ArgumentException>(delegate { ModPotatoMineRegistry.Register(new ModPotatoMineOverride { Id = "bad", SeedType = (int)SeedType.SEED_POTATOMINE, ExplosionDamageFlags = -1 }); }), "PM08 negative ExplosionDamage/Flags rejected");

					// ---- 31) 归一化与查询 ----
					ModPotatoMineOverride potatoFull = ModPotatoMineRegistry.Register(new ModPotatoMineOverride
					{
						Id = "potato_test",
						SeedType = (int)SeedType.SEED_POTATOMINE,
						EmergeCountdown = 1000,
						ExplosionRadius = 115,
						ExplosionRowRange = 1
					});
					Expect(potatoFull.IsActive && potatoFull.OwnerId == Owner && potatoFull.Id == Owner + ":potato_test" && potatoFull.Name == "potato_test" && ModPotatoMineRegistry.HasAny, "PM20 register normalizes id/name, marks active and sets HasAny");
					Expect(ReferenceEquals(ModPotatoMineRegistry.GetOverride("potato_test"), potatoFull), "PM21 GetOverride local name");
					Expect(ReferenceEquals(ModPotatoMineRegistry.GetOverride(Owner + ":potato_test"), potatoFull), "PM22 GetOverride full id");
					Expect(ModPotatoMineRegistry.GetOverride("nonexistent_xyz") == null, "PM23 missing id returns null");
					Expect(ReferenceEquals(ModPotatoMineRegistry.GetEffectiveOverride((int)SeedType.SEED_POTATOMINE), potatoFull), "PM24 GetEffectiveOverride by seed");

					// ---- 32) 出土/爆炸缝判定端 ----
					int pmEmerge;
					int pmRadius;
					int pmRowRange;
					Expect(ModPotatoMineRegistry.TryGetEmergeCountdown(HeadlessPlant(SeedType.SEED_POTATOMINE, 300), out pmEmerge) && pmEmerge == 1000, "PM30 registered seed yields emerge countdown");
					Expect(ModPotatoMineRegistry.TryGetExplosionConfig(HeadlessPlant(SeedType.SEED_POTATOMINE, 300), out pmRadius, out pmRowRange) && pmRadius == 115 && pmRowRange == 1, "PM31 registered seed yields explosion radius and row range");
					Expect(!ModPotatoMineRegistry.TryGetEmergeCountdown(HeadlessPlant((SeedType)190001, 300), out pmEmerge), "PM32 unregistered seed emerge returns false (vanilla)");
					Expect(!ModPotatoMineRegistry.TryGetExplosionConfig(HeadlessPlant((SeedType)190001, 300), out pmRadius, out pmRowRange), "PM33 unregistered seed explosion returns false (vanilla)");
					// 仅出土覆盖（未设爆炸字段）→ 爆炸配置回退原版默认 60 / 0
					ModPotatoMineRegistry.Register(new ModPotatoMineOverride { Id = "potato_emerge_only", SeedType = 190010, EmergeCountdown = 800 });
					Expect(ModPotatoMineRegistry.TryGetExplosionConfig(HeadlessPlant((SeedType)190010, 300), out pmRadius, out pmRowRange) && pmRadius == 60 && pmRowRange == 0, "PM34 emerge-only override yields vanilla explosion defaults");
					Expect(!ModPotatoMineRegistry.TryGetEmergeCountdown(null, out pmEmerge), "PM35 null potato is safe");
					ModPotatoMineOverride potatoRich = ModPotatoMineRegistry.Register(new ModPotatoMineOverride
					{
						Id = "potato_rich", SeedType = 190015, EmergeCountdown = 600, ExplosionRadius = 90, ExplosionRowRange = 2,
						ExplosionDamage = 1234, ExplosionDamageFlags = 0, DestroyLadders = false
					});
					int pmDamage, pmDamageFlags;
					bool pmDestroyLadders;
					Expect(ModPotatoMineRegistry.TryGetExplosionConfig(HeadlessPlant((SeedType)190015, 300), out pmRadius, out pmRowRange, out pmDamage, out pmDamageFlags, out pmDestroyLadders)
						&& pmRadius == 90 && pmRowRange == 2 && pmDamage == 1234 && pmDamageFlags == 0 && !pmDestroyLadders,
						"PM36 extended explosion config exposed");

					// ---- 33) 优先级与同优后注册胜 ----
					ModPotatoMineRegistry.Register(new ModPotatoMineOverride { Id = "pm_prio_low", SeedType = 190009, EmergeCountdown = 500, Priority = 0 });
					ModPotatoMineRegistry.Register(new ModPotatoMineOverride { Id = "pm_prio_high", SeedType = 190009, EmergeCountdown = 900, Priority = 5 });
					Expect(ModPotatoMineRegistry.TryGetEmergeCountdown(HeadlessPlant((SeedType)190009, 300), out pmEmerge) && pmEmerge == 900, "PM50 higher priority wins");
					ModPotatoMineOverride pmPrioHigh2 = ModPotatoMineRegistry.Register(new ModPotatoMineOverride { Id = "pm_prio_high2", SeedType = 190009, EmergeCountdown = 1200, Priority = 5 });
					Expect(ModPotatoMineRegistry.TryGetEmergeCountdown(HeadlessPlant((SeedType)190009, 300), out pmEmerge) && pmEmerge == 1200, "PM51 same priority later registration wins");
					Expect(ReferenceEquals(ModPotatoMineRegistry.GetEffectiveOverride(190009), pmPrioHigh2), "PM52 effective override is the latest same-priority entry");

					// ---- 34) 注销与按 owner 清理 ----
					Expect(ModPotatoMineRegistry.Unregister("pm_prio_high2"), "PM70 Unregister by local id");
					Expect(!ModPotatoMineRegistry.Unregister("pm_prio_high2"), "PM71 Unregister missing id returns false");
					Expect(ModPotatoMineRegistry.GetOverride("potato_test") != null, "PM72 other overrides untouched");
					int removedPotato = ModPotatoMineRegistry.UnregisterByOwner(Owner);
					int leftPotatoForOwner = 0;
					foreach (ModPotatoMineOverride d in ModPotatoMineRegistry.GetOverrides()) if (d.OwnerId == Owner) leftPotatoForOwner++;
					Expect(removedPotato >= 4 && leftPotatoForOwner == 0, "PM73 UnregisterByOwner clears all own overrides");
					Expect(ModPotatoMineRegistry.UnregisterByOwner("no_such_owner_xyz") == 0, "PM74 unknown owner cleanup returns 0");

					// ================= 胆小菇躲藏无视改造 =================
					// ---- 35) 注册校验 ----
					Expect(Throws<ArgumentNullException>(delegate { ModScaredyShroomRegistry.Register(null); }), "SHY01 null override rejected");
					Expect(Throws<ArgumentException>(delegate { ModScaredyShroomRegistry.Register(new ModScaredyShroomOverride()); }), "SHY02 missing id rejected");
					Expect(Throws<ArgumentException>(delegate { ModScaredyShroomRegistry.Register(new ModScaredyShroomOverride { Id = "other:stolen", SeedType = (int)SeedType.SEED_SCAREDYSHROOM, HideStatusId = "x" }); }), "SHY03 foreign owner prefix rejected");
					Expect(Throws<ArgumentException>(delegate { ModScaredyShroomRegistry.Register(new ModScaredyShroomOverride { Id = "bad", SeedType = -1, HideStatusId = "x" }); }), "SHY04 negative seed rejected");
					Expect(Throws<ArgumentException>(delegate { ModScaredyShroomRegistry.Register(new ModScaredyShroomOverride { Id = "bad", SeedType = (int)SeedType.SEED_SCAREDYSHROOM, HideStatusId = "" }); }), "SHY05 empty HideStatusId rejected");
					ModStatusRegistry.RegisterStatus(new ModStatusDefinition { Id = "ss_ignore_test", Name = "hide ignore", TargetEntity = ModStatusTarget.Plant, IgnoredByZombieTargeting = true });
					ModStatusRegistry.RegisterStatus(new ModStatusDefinition { Id = "ss_low", Name = "hide low", TargetEntity = ModStatusTarget.Plant, IgnoredByZombieTargeting = true });
					ModStatusRegistry.RegisterStatus(new ModStatusDefinition { Id = "ss_high", Name = "hide high", TargetEntity = ModStatusTarget.Plant, IgnoredByZombieTargeting = true });
					ModStatusRegistry.RegisterStatus(new ModStatusDefinition { Id = "ss_high2", Name = "hide high2", TargetEntity = ModStatusTarget.Plant, IgnoredByZombieTargeting = true });
					Expect(Throws<ArgumentException>(delegate { ModScaredyShroomRegistry.Register(new ModScaredyShroomOverride { Id = "bad", SeedType = (int)SeedType.SEED_SCAREDYSHROOM, HideStatusId = "no_such_status" }); })
						&& Throws<ArgumentException>(delegate { ModScaredyShroomRegistry.Register(new ModScaredyShroomOverride { Id = "bad", SeedType = (int)SeedType.SEED_SCAREDYSHROOM, HideStatusId = ModStatusRegistry.PlantChillStatusId }); }), "SHY06 unregistered or non-ignore status rejected");
					Expect(Throws<ArgumentException>(delegate { ModScaredyShroomRegistry.Register(new ModScaredyShroomOverride { Id = "bad", SeedType = (int)SeedType.SEED_SCAREDYSHROOM, HideStatusId = "ss_ignore_test", HideStatusDurationTicks = 0 }); }), "SHY07 non-positive HideStatusDurationTicks rejected");

					// ---- 36) 归一化与查询 ----
					ModScaredyShroomOverride scaredyFull = ModScaredyShroomRegistry.Register(new ModScaredyShroomOverride
					{
						Id = "scaredy_test",
						SeedType = (int)SeedType.SEED_SCAREDYSHROOM,
						HideStatusId = "ss_ignore_test",
						HideStatusDurationTicks = 500
					});
					Expect(scaredyFull.IsActive && scaredyFull.OwnerId == Owner && scaredyFull.Id == Owner + ":scaredy_test" && scaredyFull.Name == "scaredy_test" && ModScaredyShroomRegistry.HasAny, "SHY20 register normalizes id/name, marks active and sets HasAny");
					Expect(ReferenceEquals(ModScaredyShroomRegistry.GetOverride("scaredy_test"), scaredyFull), "SHY21 GetOverride local name");
					Expect(ReferenceEquals(ModScaredyShroomRegistry.GetOverride(Owner + ":scaredy_test"), scaredyFull), "SHY22 GetOverride full id");
					Expect(ModScaredyShroomRegistry.GetOverride("nonexistent_xyz") == null, "SHY23 missing id returns null");
					Expect(ReferenceEquals(ModScaredyShroomRegistry.GetEffectiveOverride((int)SeedType.SEED_SCAREDYSHROOM), scaredyFull), "SHY24 GetEffectiveOverride by seed");

					// ---- 37) 躲藏缝判定端 ----
					string shyStatusId;
					Expect(ModScaredyShroomRegistry.TryGetHideStatusId(HeadlessPlant(SeedType.SEED_SCAREDYSHROOM, 300), out shyStatusId) && shyStatusId == "ss_ignore_test", "SHY30 registered seed yields hide status id");
					Expect(!ModScaredyShroomRegistry.TryGetHideStatusId(HeadlessPlant((SeedType)190001, 300), out shyStatusId), "SHY31 unregistered seed returns false (vanilla)");
					Expect(!ModScaredyShroomRegistry.TryGetHideStatusId(null, out shyStatusId), "SHY32 null shroom is safe");
					Expect(ModScaredyShroomRegistry.IsHidingState(PlantState.STATE_SCAREDYSHROOM_LOWERING) && ModScaredyShroomRegistry.IsHidingState(PlantState.STATE_SCAREDYSHROOM_SCARED) && ModScaredyShroomRegistry.IsHidingState(PlantState.STATE_SCAREDYSHROOM_RAISING), "SHY33 hiding states detected");
					Expect(!ModScaredyShroomRegistry.IsHidingState(PlantState.STATE_READY), "SHY34 ready is not a hiding state");
					Expect(ModScaredyShroomRegistry.GetHideStatusDuration(HeadlessPlant(SeedType.SEED_SCAREDYSHROOM, 300)) == 500
						&& ModScaredyShroomRegistry.GetHideStatusDuration(HeadlessPlant((SeedType)190001, 300)) == ModScaredyShroomRegistry.HideStatusDurationTicks,
						"SHY35 hide duration override and vanilla fallback");

					// ---- 38) 优先级与同优后注册胜 ----
					ModScaredyShroomRegistry.Register(new ModScaredyShroomOverride { Id = "ss_prio_low", SeedType = 190011, HideStatusId = "ss_low", Priority = 0 });
					ModScaredyShroomRegistry.Register(new ModScaredyShroomOverride { Id = "ss_prio_high", SeedType = 190011, HideStatusId = "ss_high", Priority = 5 });
					Expect(ModScaredyShroomRegistry.TryGetHideStatusId(HeadlessPlant((SeedType)190011, 300), out shyStatusId) && shyStatusId == "ss_high", "SHY50 higher priority wins");
					ModScaredyShroomOverride shyPrioHigh2 = ModScaredyShroomRegistry.Register(new ModScaredyShroomOverride { Id = "ss_prio_high2", SeedType = 190011, HideStatusId = "ss_high2", Priority = 5 });
					Expect(ModScaredyShroomRegistry.TryGetHideStatusId(HeadlessPlant((SeedType)190011, 300), out shyStatusId) && shyStatusId == "ss_high2", "SHY51 same priority later registration wins");
					Expect(ReferenceEquals(ModScaredyShroomRegistry.GetEffectiveOverride(190011), shyPrioHigh2), "SHY52 effective override is the latest same-priority entry");

					// ---- 39) 注销与按 owner 清理 ----
					Expect(ModScaredyShroomRegistry.Unregister("ss_prio_high2"), "SHY70 Unregister by local id");
					Expect(!ModScaredyShroomRegistry.Unregister("ss_prio_high2"), "SHY71 Unregister missing id returns false");
					Expect(ModScaredyShroomRegistry.GetOverride("scaredy_test") != null, "SHY72 other overrides untouched");
					int removedScaredy = ModScaredyShroomRegistry.UnregisterByOwner(Owner);
					int leftScaredyForOwner = 0;
					foreach (ModScaredyShroomOverride d in ModScaredyShroomRegistry.GetOverrides()) if (d.OwnerId == Owner) leftScaredyForOwner++;
					Expect(removedScaredy >= 3 && leftScaredyForOwner == 0, "SHY73 UnregisterByOwner clears all own overrides");
					Expect(ModScaredyShroomRegistry.UnregisterByOwner("no_such_owner_xyz") == 0, "SHY74 unknown owner cleanup returns 0");

					// ================= 植物攻击范围改造 =================
					// ---- 40) 注册校验 ----
					Expect(Throws<ArgumentNullException>(delegate { ModPlantAttackRangeRegistry.Register(null); }), "PAR01 null override rejected");
					Expect(Throws<ArgumentException>(delegate { ModPlantAttackRangeRegistry.Register(new ModPlantAttackRangeOverride()); }), "PAR02 missing id rejected");
					Expect(Throws<ArgumentException>(delegate { ModPlantAttackRangeRegistry.Register(new ModPlantAttackRangeOverride { Id = "other:stolen", SeedType = (int)SeedType.SEED_CHOMPER, ForwardWidth = 200 }); }), "PAR03 foreign owner prefix rejected");
					Expect(Throws<ArgumentException>(delegate { ModPlantAttackRangeRegistry.Register(new ModPlantAttackRangeOverride { Id = "bad", SeedType = -1, ForwardWidth = 200 }); }), "PAR04 negative seed rejected");
					Expect(Throws<ArgumentException>(delegate { ModPlantAttackRangeRegistry.Register(new ModPlantAttackRangeOverride { Id = "bad", SeedType = (int)SeedType.SEED_CHOMPER, ForwardWidth = 0 }); }), "PAR05 zero ForwardWidth rejected");
					Expect(Throws<ArgumentException>(delegate { ModPlantAttackRangeRegistry.Register(new ModPlantAttackRangeOverride { Id = "bad", SeedType = (int)SeedType.SEED_CHOMPER, ForwardWidth = -10 }); }), "PAR06 negative ForwardWidth rejected");
					Expect(Throws<ArgumentException>(delegate { ModPlantAttackRangeRegistry.Register(new ModPlantAttackRangeOverride { Id = "bad", SeedType = (int)SeedType.SEED_CHOMPER, Width = 0 }); })
						&& Throws<ArgumentException>(delegate { ModPlantAttackRangeRegistry.Register(new ModPlantAttackRangeOverride { Id = "bad", SeedType = (int)SeedType.SEED_CHOMPER, Height = -1 }); }), "PAR07 non-positive Width/Height rejected");

					// ---- 41) 归一化与查询 ----
					ModPlantAttackRangeOverride rangeFull = ModPlantAttackRangeRegistry.Register(new ModPlantAttackRangeOverride
					{
						Id = "range_test",
						SeedType = (int)SeedType.SEED_CHOMPER,
						ForwardWidth = 200
					});
					Expect(rangeFull.IsActive && rangeFull.OwnerId == Owner && rangeFull.Id == Owner + ":range_test" && rangeFull.Name == "range_test" && ModPlantAttackRangeRegistry.HasAny, "PAR20 register normalizes id/name, marks active and sets HasAny");
					Expect(ReferenceEquals(ModPlantAttackRangeRegistry.GetOverride("range_test"), rangeFull), "PAR21 GetOverride local name");
					Expect(ReferenceEquals(ModPlantAttackRangeRegistry.GetOverride(Owner + ":range_test"), rangeFull), "PAR22 GetOverride full id");
					Expect(ModPlantAttackRangeRegistry.GetOverride("nonexistent_xyz") == null, "PAR23 missing id returns null");
					Expect(ReferenceEquals(ModPlantAttackRangeRegistry.GetEffectiveOverride((int)SeedType.SEED_CHOMPER), rangeFull), "PAR24 GetEffectiveOverride by seed");

					// ---- 42) 攻击范围缝判定端 ----
					int parWidth;
					Expect(ModPlantAttackRangeRegistry.TryGetForwardWidth(HeadlessPlant(SeedType.SEED_CHOMPER, 300), out parWidth) && parWidth == 200, "PAR30 registered seed yields forward width");
					Expect(!ModPlantAttackRangeRegistry.TryGetForwardWidth(HeadlessPlant((SeedType)190001, 300), out parWidth), "PAR31 unregistered seed returns false (vanilla)");
					Expect(!ModPlantAttackRangeRegistry.TryGetForwardWidth(null, out parWidth), "PAR32 null plant is safe");
					// 注册了但未设 ForwardWidth（null）→ 返回 false（原版宽度，不覆盖）
					ModPlantAttackRangeRegistry.Register(new ModPlantAttackRangeOverride { Id = "range_null_width", SeedType = 190013 });
					Expect(!ModPlantAttackRangeRegistry.TryGetForwardWidth(HeadlessPlant((SeedType)190013, 300), out parWidth), "PAR33 registered but no ForwardWidth returns false");
					ModPlantAttackRangeRegistry.Register(new ModPlantAttackRangeOverride { Id = "range_rect", SeedType = 190016, XOffset = 12, YOffset = -8, Width = 250, Height = 90 });
					int parX, parY, parW, parH;
					Expect(ModPlantAttackRangeRegistry.TryGetRectOverride(HeadlessPlant((SeedType)190016, 300), out parX, out parY, out parW, out parH)
						&& parX == 12 && parY == -8 && parW == 250 && parH == 90,
						"PAR34 extended rect override (offset/width/height) exposed");
					Expect(!ModPlantAttackRangeRegistry.TryGetRectOverride(HeadlessPlant(SeedType.SEED_CHOMPER, 300), out parX, out parY, out parW, out parH), "PAR35 ForwardWidth-only / unregistered rules do not hit rect-override path");

					// ---- 43) 优先级与同优后注册胜 ----
					ModPlantAttackRangeRegistry.Register(new ModPlantAttackRangeOverride { Id = "par_prio_low", SeedType = 190012, ForwardWidth = 100, Priority = 0 });
					ModPlantAttackRangeRegistry.Register(new ModPlantAttackRangeOverride { Id = "par_prio_high", SeedType = 190012, ForwardWidth = 300, Priority = 5 });
					Expect(ModPlantAttackRangeRegistry.TryGetForwardWidth(HeadlessPlant((SeedType)190012, 300), out parWidth) && parWidth == 300, "PAR50 higher priority wins");
					ModPlantAttackRangeOverride parPrioHigh2 = ModPlantAttackRangeRegistry.Register(new ModPlantAttackRangeOverride { Id = "par_prio_high2", SeedType = 190012, ForwardWidth = 400, Priority = 5 });
					Expect(ModPlantAttackRangeRegistry.TryGetForwardWidth(HeadlessPlant((SeedType)190012, 300), out parWidth) && parWidth == 400, "PAR51 same priority later registration wins");
					Expect(ReferenceEquals(ModPlantAttackRangeRegistry.GetEffectiveOverride(190012), parPrioHigh2), "PAR52 effective override is the latest same-priority entry");

					// ---- 44) 注销与按 owner 清理 ----
					Expect(ModPlantAttackRangeRegistry.Unregister("par_prio_high2"), "PAR70 Unregister by local id");
					Expect(!ModPlantAttackRangeRegistry.Unregister("par_prio_high2"), "PAR71 Unregister missing id returns false");
					Expect(ModPlantAttackRangeRegistry.GetOverride("range_test") != null, "PAR72 other overrides untouched");
					int removedRange = ModPlantAttackRangeRegistry.UnregisterByOwner(Owner);
					int leftRangeForOwner = 0;
					foreach (ModPlantAttackRangeOverride d in ModPlantAttackRangeRegistry.GetOverrides()) if (d.OwnerId == Owner) leftRangeForOwner++;
					Expect(removedRange >= 4 && leftRangeForOwner == 0, "PAR73 UnregisterByOwner clears all own overrides");
					Expect(ModPlantAttackRangeRegistry.UnregisterByOwner("no_such_owner_xyz") == 0, "PAR74 unknown owner cleanup returns 0");
					// ================= 玉米投手黄油冰冻改造 =================
					// ---- 45) 注册校验 ----
					Expect(Throws<ArgumentNullException>(delegate { ModKernelPultRegistry.Register(null); }), "KP01 null override rejected");
					Expect(Throws<ArgumentException>(delegate { ModKernelPultRegistry.Register(new ModKernelPultOverride()); }), "KP02 missing id rejected");
					Expect(Throws<ArgumentException>(delegate { ModKernelPultRegistry.Register(new ModKernelPultOverride { Id = "other:stolen", FreezeTicks = 400 }); }), "KP03 foreign owner prefix rejected");
					Expect(Throws<ArgumentException>(delegate { ModKernelPultRegistry.Register(new ModKernelPultOverride { Id = "bad", FreezeTicks = 0 }); }), "KP04 non-positive FreezeTicks rejected");
					Expect(Throws<ArgumentException>(delegate { ModKernelPultRegistry.Register(new ModKernelPultOverride { Id = "bad", FreezeTicks = -5 }); }), "KP05 negative FreezeTicks rejected");
					Expect(Throws<ArgumentException>(delegate { ModKernelPultRegistry.Register(new ModKernelPultOverride { Id = "bad", FreezeTicks = 400, SlowTicks = 0 }); })
						&& Throws<ArgumentException>(delegate { ModKernelPultRegistry.Register(new ModKernelPultOverride { Id = "bad", FreezeTicks = 400, StatusDurationTicks = 0 }); })
						&& Throws<ArgumentException>(delegate { ModKernelPultRegistry.Register(new ModKernelPultOverride { Id = "bad", FreezeTicks = 400, FreezeStatusId = "no_such_status" }); })
						&& Throws<ArgumentException>(delegate { ModKernelPultRegistry.Register(new ModKernelPultOverride { Id = "bad", FreezeTicks = 400, StatusEffectId = "no_such_status" }); }), "KP06 invalid extended butter config rejected");

					// ---- 46) 归一化与查询 ----
					ModKernelPultOverride kpFull = ModKernelPultRegistry.Register(new ModKernelPultOverride
					{
						Id = "kernelpult_test",
						FreezeTicks = 400,
						SlowTicks = 50,
						StatusEffectId = ModStatusRegistry.ZombieFreezeStatusId,
						StatusDurationTicks = 25
					});
					Expect(kpFull.IsActive && kpFull.OwnerId == Owner && kpFull.Id == Owner + ":kernelpult_test" && kpFull.Name == "kernelpult_test" && ModKernelPultRegistry.HasAny, "KP20 register normalizes id/name, marks active and sets HasAny");
					Expect(ReferenceEquals(ModKernelPultRegistry.GetOverride("kernelpult_test"), kpFull), "KP21 GetOverride local name");
					Expect(ReferenceEquals(ModKernelPultRegistry.GetOverride(Owner + ":kernelpult_test"), kpFull), "KP22 GetOverride full id");
					Expect(ModKernelPultRegistry.GetOverride("nonexistent_xyz") == null, "KP23 missing id returns null");
					Expect(ReferenceEquals(ModKernelPultRegistry.GetEffectiveOverride(), kpFull), "KP24 GetEffectiveOverride returns winning entry");

					// ---- 47) 黄油缝判定端 ----
					int kpFreeze;
					Expect(ModKernelPultRegistry.TryGetFreezeTicks(out kpFreeze) && kpFreeze == 400, "KP30 registered override yields freeze config");
					ModKernelPultConfig kpConfig;
					Expect(ModKernelPultRegistry.TryGetConfig(out kpConfig) && kpConfig.FreezeTicks == 400 && kpConfig.SlowTicks == 50
						&& kpConfig.StatusEffectId == ModStatusRegistry.ZombieFreezeStatusId && kpConfig.StatusDurationTicks == 25,
						"KP31 extended butter snapshot config exposed");

					// ---- 48) 优先级与同优后注册胜 ----
					ModKernelPultRegistry.Register(new ModKernelPultOverride { Id = "kp_prio_low", FreezeTicks = 100, Priority = 0 });
					ModKernelPultRegistry.Register(new ModKernelPultOverride { Id = "kp_prio_high", FreezeTicks = 900, Priority = 5 });
					Expect(ModKernelPultRegistry.TryGetFreezeTicks(out kpFreeze) && kpFreeze == 900, "KP50 higher priority wins");
					ModKernelPultOverride kpPrioHigh2 = ModKernelPultRegistry.Register(new ModKernelPultOverride { Id = "kp_prio_high2", FreezeTicks = 700, Priority = 5 });
					Expect(ModKernelPultRegistry.TryGetFreezeTicks(out kpFreeze) && kpFreeze == 700, "KP51 same priority later registration wins");
					Expect(ReferenceEquals(ModKernelPultRegistry.GetEffectiveOverride(), kpPrioHigh2), "KP52 effective override is the latest same-priority entry");

					// ---- 49) 注销与按 owner 清理 ----
					Expect(ModKernelPultRegistry.Unregister("kp_prio_high2"), "KP70 Unregister by local id");
					Expect(!ModKernelPultRegistry.Unregister("kp_prio_high2"), "KP71 Unregister missing id returns false");
					Expect(ModKernelPultRegistry.GetOverride("kernelpult_test") != null, "KP72 other overrides untouched");
					int removedKernelPult = ModKernelPultRegistry.UnregisterByOwner(Owner);
					int leftKernelPultForOwner = 0;
					foreach (ModKernelPultOverride d in ModKernelPultRegistry.GetOverrides()) if (d.OwnerId == Owner) leftKernelPultForOwner++;
					Expect(removedKernelPult >= 3 && leftKernelPultForOwner == 0, "KP73 UnregisterByOwner clears all own overrides");
					Expect(ModKernelPultRegistry.UnregisterByOwner("no_such_owner_xyz") == 0, "KP74 unknown owner cleanup returns 0");
				}
			}
			catch (Exception ex)
			{
				failed++;
				fails.Add("exception: " + ex);
			}
			finally
			{
				try { ModGargantuarSmashRegistry.UnregisterByOwner(Owner); } catch { }
				try { ModMagnetTargetRegistry.UnregisterByOwner(Owner); } catch { }
				try { ModChomperRegistry.UnregisterByOwner(Owner); } catch { }
				try { ModSunShroomRegistry.UnregisterByOwner(Owner); } catch { }
				try { ModJalapenoRegistry.UnregisterByOwner(Owner); } catch { }
				try { ModPotatoMineRegistry.UnregisterByOwner(Owner); } catch { }
				try { ModScaredyShroomRegistry.UnregisterByOwner(Owner); } catch { }
				try { ModStatusRegistry.UnregisterStatusesByOwner(Owner); } catch { }
				try { ModPlantAttackRangeRegistry.UnregisterByOwner(Owner); } catch { }
				try { ModKernelPultRegistry.UnregisterByOwner(Owner); } catch { }
			}

			theReport.AppendLine("原版机制改造 API 自检: " + (failed == 0 ? "通过" : "失败！") + " (" + passed + " passed, " + failed + " failed)" + (fails.Count == 0 ? string.Empty : " [failed: " + string.Join(", ", fails) + "]"));
			return failed == 0;
		}
	}

	/// <summary>
	/// ModTorchwoodConversionRegistry headless 自检：注册校验 / 归一化与查询 / 优先级与同优后注册胜 /
	/// IsChillBypassAllowed 例外表并集 / 同实例换 Id / 注销与 owner 清理 / ICEFIRE 伤害标记（bit2+bit6）。
	/// 注意：真实火炬树桩重叠转换（mApp/mBoard 依赖）由局内行为覆盖；自检使用独立测试弹种/僵尸类型，
	/// 共存 MOD 已有条目时计数与清理均按本 owner 隔离。
	/// </summary>
	internal static class ModTorchwoodConversionSelfTest
	{
		private const string Owner = "torchwood_conversion_selftest";

		private static bool Throws<T>(Action theAction) where T : Exception
		{
			try { theAction(); return false; }
			catch (T) { return true; }
			catch { return false; }
		}

		private static int CountOwner(string theOwner)
		{
			int count = 0;
			foreach (ModTorchwoodConversionOverride d in ModTorchwoodConversionRegistry.GetOverrides()) if (d.OwnerId == theOwner) count++;
			return count;
		}

		internal static bool Run(StringBuilder theReport)
		{
			int passed = 0, failed = 0;
			List<string> fails = new List<string>();
			Action<bool, string> Expect = delegate(bool ok, string name)
			{
				if (ok) passed++;
				else { failed++; fails.Add(name); }
			};

			try
			{
				using (ModContext.Activate(new ModOwner(Owner, "TorchwoodConversionSelfTest", typeof(ModTorchwoodConversionSelfTest).Assembly)))
				{
					int beforeCount = ModTorchwoodConversionRegistry.GetOverrides().Count;
					bool beforeHasAny = ModTorchwoodConversionRegistry.HasAny;

					// ---- 1) 注册校验 ----
					Expect(Throws<ArgumentNullException>(delegate { ModTorchwoodConversionRegistry.Register(null); }), "TC01 null override rejected");
					Expect(Throws<ArgumentException>(delegate { ModTorchwoodConversionRegistry.Register(new ModTorchwoodConversionOverride()); }), "TC02 missing Id rejected");
					Expect(Throws<ArgumentException>(delegate { ModTorchwoodConversionRegistry.Register(new ModTorchwoodConversionOverride { Id = "other:stolen", FromProjectileType = (int)ProjectileType.PROJECTILE_CABBAGE, ToProjectileType = (int)ProjectileType.PROJECTILE_MELON }); }), "TC03 foreign owner prefix rejected");
					Expect(Throws<ArgumentException>(delegate { ModTorchwoodConversionRegistry.Register(new ModTorchwoodConversionOverride { Id = "bad", FromProjectileType = -1, ToProjectileType = (int)ProjectileType.PROJECTILE_MELON }); })
						&& Throws<ArgumentException>(delegate { ModTorchwoodConversionRegistry.Register(new ModTorchwoodConversionOverride { Id = "bad", FromProjectileType = (int)ProjectileType.PROJECTILE_CABBAGE, ToProjectileType = 999 }); }), "TC04 invalid projectile types rejected");
					Expect(Throws<ArgumentException>(delegate { ModTorchwoodConversionRegistry.Register(new ModTorchwoodConversionOverride { Id = "bad", FromProjectileType = (int)ProjectileType.PROJECTILE_CABBAGE, ToProjectileType = (int)ProjectileType.PROJECTILE_CABBAGE }); }), "TC05 same source/target rejected");
					Expect(Throws<ArgumentException>(delegate { ModTorchwoodConversionRegistry.Register(new ModTorchwoodConversionOverride { Id = "bad", FromProjectileType = (int)ProjectileType.PROJECTILE_CABBAGE, ToProjectileType = (int)ProjectileType.PROJECTILE_MELON, ChillBypassArmorZombieTypes = new int[] { (int)ZombieType.ZOMBIE_FOOTBALL } }); }), "TC06 bypass list only allowed for ICEFIRE target");
					Expect(Throws<ArgumentException>(delegate { ModTorchwoodConversionRegistry.Register(new ModTorchwoodConversionOverride { Id = "bad", FromProjectileType = (int)ProjectileType.PROJECTILE_CABBAGE, ToProjectileType = (int)ProjectileType.PROJECTILE_ICEFIRE, ChillBypassArmorZombieTypes = new int[] { 999 } }); }), "TC07 invalid bypass zombie type rejected");
					Expect(CountOwner(Owner) == 0 && ModTorchwoodConversionRegistry.GetOverrides().Count == beforeCount && ModTorchwoodConversionRegistry.HasAny == beforeHasAny, "TC08 rejected registrations leave registry unchanged");

					// ---- 2) 归一化、查询与优先级 ----
					ModTorchwoodConversionOverride low = ModTorchwoodConversionRegistry.Register(new ModTorchwoodConversionOverride { Id = "cabbage_melon_low", FromProjectileType = (int)ProjectileType.PROJECTILE_CABBAGE, ToProjectileType = (int)ProjectileType.PROJECTILE_MELON, Priority = 10 });
					Expect(low.IsActive && low.OwnerId == Owner && low.Id == Owner + ":cabbage_melon_low" && low.Name == "cabbage_melon_low" && ModTorchwoodConversionRegistry.HasAny, "TC10 register normalizes id/owner/name, marks active and sets HasAny");
					Expect(ReferenceEquals(ModTorchwoodConversionRegistry.GetOverride("cabbage_melon_low"), low) && ReferenceEquals(ModTorchwoodConversionRegistry.GetOverride(Owner + ":cabbage_melon_low"), low) && ModTorchwoodConversionRegistry.GetOverride("nonexistent_xyz") == null, "TC11 GetOverride local/full/missing");
					int toType;
					Expect(ModTorchwoodConversionRegistry.TryGetConversion((int)ProjectileType.PROJECTILE_CABBAGE, out toType) && toType == (int)ProjectileType.PROJECTILE_MELON && ReferenceEquals(ModTorchwoodConversionRegistry.GetEffectiveOverride((int)ProjectileType.PROJECTILE_CABBAGE), low), "TC12 conversion query hits registered source");
					Expect(!ModTorchwoodConversionRegistry.TryGetConversion((int)ProjectileType.PROJECTILE_ZOMBIE_PEA, out toType) && ModTorchwoodConversionRegistry.GetEffectiveOverride((int)ProjectileType.PROJECTILE_ZOMBIE_PEA) == null, "TC13 unregistered source misses conversion");
					ModTorchwoodConversionOverride high = ModTorchwoodConversionRegistry.Register(new ModTorchwoodConversionOverride { Id = "cabbage_melon_high", FromProjectileType = (int)ProjectileType.PROJECTILE_CABBAGE, ToProjectileType = (int)ProjectileType.PROJECTILE_WINTERMELON, Priority = 20 });
					Expect(ReferenceEquals(ModTorchwoodConversionRegistry.GetEffectiveOverride((int)ProjectileType.PROJECTILE_CABBAGE), high) && low.IsActive, "TC14 higher priority wins within source bucket");
					ModTorchwoodConversionOverride high2 = ModTorchwoodConversionRegistry.Register(new ModTorchwoodConversionOverride { Id = "cabbage_melon_high", FromProjectileType = (int)ProjectileType.PROJECTILE_CABBAGE, ToProjectileType = (int)ProjectileType.PROJECTILE_WINTERMELON, Priority = 20 });
					Expect(ReferenceEquals(ModTorchwoodConversionRegistry.GetEffectiveOverride((int)ProjectileType.PROJECTILE_CABBAGE), high2) && !high.IsActive, "TC15 same priority later registration wins and old same-Id inactive");
					ModTorchwoodConversionOverride low2 = ModTorchwoodConversionRegistry.Register(new ModTorchwoodConversionOverride { Id = "cabbage_melon_low2", FromProjectileType = (int)ProjectileType.PROJECTILE_CABBAGE, ToProjectileType = (int)ProjectileType.PROJECTILE_MELON, Priority = 5 });

					// ---- 3) 冰火例外表（并集）----
					ModTorchwoodConversionOverride iceRule = ModTorchwoodConversionRegistry.Register(new ModTorchwoodConversionOverride { Id = "melon_icefire", FromProjectileType = (int)ProjectileType.PROJECTILE_MELON, ToProjectileType = (int)ProjectileType.PROJECTILE_ICEFIRE, ChillBypassArmorZombieTypes = new int[] { (int)ZombieType.ZOMBIE_FOOTBALL }, Priority = 5 });
					Expect(ModTorchwoodConversionRegistry.TryGetConversion((int)ProjectileType.PROJECTILE_MELON, out toType) && toType == (int)ProjectileType.PROJECTILE_ICEFIRE, "TC20 ICEFIRE conversion target resolved");
					Expect(ModTorchwoodConversionRegistry.IsChillBypassAllowed((int)ZombieType.ZOMBIE_FOOTBALL), "TC21 bypass list includes registered zombie type");
					Expect(!ModTorchwoodConversionRegistry.IsChillBypassAllowed((int)ZombieType.ZOMBIE_IMP), "TC22 bypass list does not include unrelated zombie type");

					// ---- 4) 同实例换 Id ----
					ModTorchwoodConversionOverride moved = new ModTorchwoodConversionOverride { Id = "move_a", FromProjectileType = (int)ProjectileType.PROJECTILE_KERNEL, ToProjectileType = (int)ProjectileType.PROJECTILE_BUTTER, Priority = 1 };
					ModTorchwoodConversionRegistry.Register(moved);
					moved.Id = "move_b";
					ModTorchwoodConversionRegistry.Register(moved);
					Expect(ModTorchwoodConversionRegistry.GetOverride("move_a") == null && ReferenceEquals(ModTorchwoodConversionRegistry.GetOverride("move_b"), moved) && ModTorchwoodConversionRegistry.TryGetConversion((int)ProjectileType.PROJECTILE_KERNEL, out toType) && toType == (int)ProjectileType.PROJECTILE_BUTTER, "TC30 same-instance Id change removes old key and stays effective");

					// ---- 5) 弹丸伤害标记（headless，仅属性查询）----
					Projectile iceShot = (Projectile)FormatterServices.GetUninitializedObject(typeof(Projectile));
					iceShot.mProjectileType = ProjectileType.PROJECTILE_ICEFIRE;
					uint iceFlags = iceShot.GetDamageFlags(null);
					Expect((iceFlags & 4U) != 0U && (iceFlags & 64U) != 0U, "TC40 ICEFIRE sets chill bit2 and bypass bit6");
					Projectile snowShot = (Projectile)FormatterServices.GetUninitializedObject(typeof(Projectile));
					snowShot.mProjectileType = ProjectileType.PROJECTILE_SNOWPEA;
					uint snowFlags = snowShot.GetDamageFlags(null);
					Expect((snowFlags & 4U) != 0U && (snowFlags & 64U) == 0U, "TC41 SNOWPEA sets chill bit2 without bypass bit6");

					// ---- 6) 注销与按 owner 清理 ----
					Expect(ModTorchwoodConversionRegistry.Unregister("cabbage_melon_low2") && !ModTorchwoodConversionRegistry.Unregister("cabbage_melon_low2"), "TC50 Unregister local id true once then false");
					Expect(ModTorchwoodConversionRegistry.GetOverride("cabbage_melon_high") != null, "TC51 Unregister leaves other entries untouched");
					int removed = ModTorchwoodConversionRegistry.UnregisterByOwner(Owner);
					Expect(removed >= 4 && CountOwner(Owner) == 0, "TC52 UnregisterByOwner clears all own entries");
					Expect(ModTorchwoodConversionRegistry.UnregisterByOwner("no_such_owner_xyz") == 0, "TC53 unknown owner cleanup returns 0");
					Expect(!ModTorchwoodConversionRegistry.TryGetConversion((int)ProjectileType.PROJECTILE_CABBAGE, out toType) && !ModTorchwoodConversionRegistry.IsChillBypassAllowed((int)ZombieType.ZOMBIE_FOOTBALL), "TC54 cleaned rules no longer resolve and bypass entry removed");
				}
			}
			catch (Exception ex)
			{
				failed++;
				fails.Add("exception: " + ex);
			}
			finally
			{
				try { ModTorchwoodConversionRegistry.UnregisterByOwner(Owner); } catch { }
			}

			theReport.AppendLine("火炬树桩弹道转换 API 自检: " + (failed == 0 ? "通过" : "失败！") + " (" + passed + " passed, " + failed + " failed)" + (fails.Count == 0 ? string.Empty : " [failed: " + string.Join(", ", fails) + "]"));
			return failed == 0;
		}
	}

	/// <summary>
	/// ModProjectileTuningRegistry headless 自检：注册校验 / 归一化与查询 / 优先级与同优后注册胜 /
	/// GetEffectiveDamage / TryGetStraighten / 同实例换 Id / 注销与 owner 清理。
	/// 自检使用 Pvz95 未使用的弹种（PUFF / SPIKE）隔离；真实星形变轨与命中伤害由局内行为覆盖。
	/// </summary>
	internal static class ModProjectileTuningSelfTest
	{
		private const string Owner = "projectile_tuning_selftest";

		private static bool Throws<T>(Action theAction) where T : Exception
		{
			try { theAction(); return false; }
			catch (T) { return true; }
			catch { return false; }
		}

		private static int CountOwner(string theOwner)
		{
			int count = 0;
			foreach (ModProjectileTuningOverride d in ModProjectileTuningRegistry.GetOverrides()) if (d.OwnerId == theOwner) count++;
			return count;
		}

		internal static bool Run(StringBuilder theReport)
		{
			int passed = 0, failed = 0;
			List<string> fails = new List<string>();
			Action<bool, string> Expect = delegate(bool ok, string name)
			{
				if (ok) passed++;
				else { failed++; fails.Add(name); }
			};

			try
			{
				using (ModContext.Activate(new ModOwner(Owner, "ProjectileTuningSelfTest", typeof(ModProjectileTuningSelfTest).Assembly)))
				{
					int beforeCount = ModProjectileTuningRegistry.GetOverrides().Count;
					bool beforeHasAny = ModProjectileTuningRegistry.HasAny;

					// ---- 1) 注册校验 ----
					Expect(Throws<ArgumentNullException>(delegate { ModProjectileTuningRegistry.Register(null); }), "PT01 null override rejected");
					Expect(Throws<ArgumentException>(delegate { ModProjectileTuningRegistry.Register(new ModProjectileTuningOverride()); }), "PT02 missing Id rejected");
					Expect(Throws<ArgumentException>(delegate { ModProjectileTuningRegistry.Register(new ModProjectileTuningOverride { Id = "other:stolen", ProjectileType = (int)ProjectileType.PROJECTILE_PUFF, Damage = 1 }); }), "PT03 foreign owner prefix rejected");
					Expect(Throws<ArgumentException>(delegate { ModProjectileTuningRegistry.Register(new ModProjectileTuningOverride { Id = "bad", ProjectileType = -1, Damage = 1 }); })
						&& Throws<ArgumentException>(delegate { ModProjectileTuningRegistry.Register(new ModProjectileTuningOverride { Id = "bad", ProjectileType = 999, Damage = 1 }); }), "PT04 invalid projectile type rejected");
					Expect(Throws<ArgumentException>(delegate { ModProjectileTuningRegistry.Register(new ModProjectileTuningOverride { Id = "bad", ProjectileType = (int)ProjectileType.PROJECTILE_PUFF, Damage = -1 }); }), "PT05 negative damage rejected");
					Expect(Throws<ArgumentException>(delegate { ModProjectileTuningRegistry.Register(new ModProjectileTuningOverride { Id = "bad", ProjectileType = (int)ProjectileType.PROJECTILE_SPIKE, StraightenAfterAgeTicks = 0 }); })
						&& Throws<ArgumentException>(delegate { ModProjectileTuningRegistry.Register(new ModProjectileTuningOverride { Id = "bad", ProjectileType = (int)ProjectileType.PROJECTILE_STAR, StraightenSpeedX = 3f }); })
						&& Throws<ArgumentException>(delegate { ModProjectileTuningRegistry.Register(new ModProjectileTuningOverride { Id = "bad", ProjectileType = (int)ProjectileType.PROJECTILE_SPIKE, StraightenAfterAgeTicks = 10, StraightenSpeedX = float.NaN }); }), "PT06 invalid straighten age/speed rejected");
					Expect(Throws<ArgumentException>(delegate { ModProjectileTuningRegistry.Register(new ModProjectileTuningOverride { Id = "bad", ProjectileType = (int)ProjectileType.PROJECTILE_PUFF, Damage = 1, RequiredMotionType = 99 }); })
						&& Throws<ArgumentException>(delegate { ModProjectileTuningRegistry.Register(new ModProjectileTuningOverride { Id = "bad", ProjectileType = (int)ProjectileType.PROJECTILE_PUFF, Damage = 1, LifetimeTicks = 0 }); })
						&& Throws<ArgumentException>(delegate { ModProjectileTuningRegistry.Register(new ModProjectileTuningOverride { Id = "bad", ProjectileType = (int)ProjectileType.PROJECTILE_PUFF, Damage = 1, AddDamageFlags = -1 }); })
						&& Throws<ArgumentException>(delegate { ModProjectileTuningRegistry.Register(new ModProjectileTuningOverride { Id = "bad", ProjectileType = (int)ProjectileType.PROJECTILE_PUFF, Damage = 1, Effects = new List<ModProjectileEffectRule> { new ModProjectileEffectRule { StatusEffectId = "" } } }); })
						&& Throws<ArgumentException>(delegate { ModProjectileTuningRegistry.Register(new ModProjectileTuningOverride { Id = "bad", ProjectileType = (int)ProjectileType.PROJECTILE_PUFF, Damage = 1, Effects = new List<ModProjectileEffectRule> { new ModProjectileEffectRule { StatusEffectId = "no_such_status" } } }); })
						&& Throws<ArgumentException>(delegate { ModProjectileTuningRegistry.Register(new ModProjectileTuningOverride { Id = "bad", ProjectileType = (int)ProjectileType.PROJECTILE_PUFF, Damage = 1, Effects = new List<ModProjectileEffectRule> { new ModProjectileEffectRule { StatusEffectId = ModStatusRegistry.PlantChillStatusId } } }); })
						&& Throws<ArgumentException>(delegate { ModProjectileTuningRegistry.Register(new ModProjectileTuningOverride { Id = "bad", ProjectileType = (int)ProjectileType.PROJECTILE_PUFF, Damage = 1, Effects = new List<ModProjectileEffectRule> { new ModProjectileEffectRule { StatusEffectId = ModStatusRegistry.ZombieFreezeStatusId, DurationTicks = 0 } } }); })
						&& Throws<ArgumentException>(delegate { ModProjectileTuningRegistry.Register(new ModProjectileTuningOverride { Id = "bad", ProjectileType = (int)ProjectileType.PROJECTILE_PUFF, Damage = 1, Effects = new List<ModProjectileEffectRule> { new ModProjectileEffectRule { StatusEffectId = ModStatusRegistry.ZombieFreezeStatusId, Stacks = 0 } } }); })
						&& Throws<ArgumentException>(delegate { ModProjectileTuningRegistry.Register(new ModProjectileTuningOverride { Id = "bad", ProjectileType = (int)ProjectileType.PROJECTILE_PUFF, Damage = 1, Effects = new List<ModProjectileEffectRule> { new ModProjectileEffectRule { StatusEffectId = ModStatusRegistry.ZombieFreezeStatusId, ZombieTypes = new int[] { -1 } } } }); })
						&& Throws<ArgumentException>(delegate { ModProjectileTuningRegistry.Register(new ModProjectileTuningOverride { Id = "bad", ProjectileType = (int)ProjectileType.PROJECTILE_PUFF, FrameDamageTotal = 10 }); })
						&& Throws<ArgumentException>(delegate { ModProjectileTuningRegistry.Register(new ModProjectileTuningOverride { Id = "bad", ProjectileType = (int)ProjectileType.PROJECTILE_PUFF, FrameDamagePerTick = 1, FrameDamageTotal = 0 }); })
						&& Throws<ArgumentException>(delegate { ModProjectileTuningRegistry.Register(new ModProjectileTuningOverride { Id = "bad", ProjectileType = (int)ProjectileType.PROJECTILE_PUFF, FrameDamagePerTick = 1, FrameDamageMaxTargets = 0 }); })
						&& Throws<ArgumentException>(delegate { ModProjectileTuningRegistry.Register(new ModProjectileTuningOverride { Id = "bad", ProjectileType = (int)ProjectileType.PROJECTILE_PUFF, RetargetAfterTarget = true }); }), "PT06b invalid motion type / frame-damage config rejected");
					Expect(Throws<ArgumentException>(delegate { ModProjectileTuningRegistry.Register(new ModProjectileTuningOverride { Id = "bad", ProjectileType = (int)ProjectileType.PROJECTILE_PUFF }); }), "PT07 no effect fields rejected");
					Expect(CountOwner(Owner) == 0 && ModProjectileTuningRegistry.GetOverrides().Count == beforeCount && ModProjectileTuningRegistry.HasAny == beforeHasAny, "PT08 rejected registrations leave registry unchanged");

					// ---- 2) 归一化、伤害覆盖与优先级 ----
					ModProjectileTuningOverride dmgLow = ModProjectileTuningRegistry.Register(new ModProjectileTuningOverride { Id = "puff_dmg_low", ProjectileType = (int)ProjectileType.PROJECTILE_PUFF, Damage = 30, Priority = 10 });
					Expect(dmgLow.IsActive && dmgLow.OwnerId == Owner && dmgLow.Id == Owner + ":puff_dmg_low" && dmgLow.Name == "puff_dmg_low" && ModProjectileTuningRegistry.HasAny, "PT10 register normalizes id/owner/name, marks active and sets HasAny");
					Expect(ReferenceEquals(ModProjectileTuningRegistry.GetOverride("puff_dmg_low"), dmgLow) && ReferenceEquals(ModProjectileTuningRegistry.GetOverride(Owner + ":puff_dmg_low"), dmgLow) && ModProjectileTuningRegistry.GetOverride("nonexistent_xyz") == null, "PT11 GetOverride local/full/missing");
					int dmgOut;
					Expect(ModProjectileTuningRegistry.GetEffectiveDamage((int)ProjectileType.PROJECTILE_PUFF, 20) == 30 && ModProjectileTuningRegistry.TryGetDamage((int)ProjectileType.PROJECTILE_PUFF, out dmgOut) && dmgOut == 30, "PT12 damage override applies");
					Expect(ModProjectileTuningRegistry.GetEffectiveDamage((int)ProjectileType.PROJECTILE_CABBAGE, 40) == 40 && !ModProjectileTuningRegistry.TryGetDamage((int)ProjectileType.PROJECTILE_CABBAGE, out dmgOut), "PT13 unregistered projectile keeps vanilla damage");
					ModProjectileTuningOverride dmgHigh = ModProjectileTuningRegistry.Register(new ModProjectileTuningOverride { Id = "puff_dmg_high", ProjectileType = (int)ProjectileType.PROJECTILE_PUFF, Damage = 50, Priority = 20 });
					Expect(ReferenceEquals(ModProjectileTuningRegistry.GetEffectiveOverride((int)ProjectileType.PROJECTILE_PUFF), dmgHigh) && dmgLow.IsActive && ModProjectileTuningRegistry.GetEffectiveDamage((int)ProjectileType.PROJECTILE_PUFF, 20) == 50, "PT14 higher priority wins within projectile bucket");
					ModProjectileTuningOverride dmgHigh2 = ModProjectileTuningRegistry.Register(new ModProjectileTuningOverride { Id = "puff_dmg_high", ProjectileType = (int)ProjectileType.PROJECTILE_PUFF, Damage = 60, Priority = 20 });
					Expect(ReferenceEquals(ModProjectileTuningRegistry.GetEffectiveOverride((int)ProjectileType.PROJECTILE_PUFF), dmgHigh2) && !dmgHigh.IsActive && ModProjectileTuningRegistry.GetEffectiveDamage((int)ProjectileType.PROJECTILE_PUFF, 20) == 60, "PT15 same priority later registration wins and old same-Id inactive");

					// ---- 3) 星形变轨配置 ----
					ModProjectileTuningOverride starRule = ModProjectileTuningRegistry.Register(new ModProjectileTuningOverride { Id = "spike_straighten", ProjectileType = (int)ProjectileType.PROJECTILE_SPIKE, StraightenAfterAgeTicks = 48, Priority = 5 });
					int ageOut; float speedOut;
					Expect(ModProjectileTuningRegistry.TryGetStraighten((int)ProjectileType.PROJECTILE_SPIKE, out ageOut, out speedOut) && ageOut == 48 && Math.Abs(speedOut - 3.33f) < 0.001f, "PT20 straighten config resolved with default 3.33 horizontal speed");
					Expect(!ModProjectileTuningRegistry.TryGetStraighten((int)ProjectileType.PROJECTILE_CABBAGE, out ageOut, out speedOut), "PT21 unregistered projectile has no straighten config");
					ModProjectileTuningOverride starRule2 = ModProjectileTuningRegistry.Register(new ModProjectileTuningOverride { Id = "spike_straighten_default", ProjectileType = (int)ProjectileType.PROJECTILE_SPIKE, StraightenAfterAgeTicks = 40, StraightenSpeedX = 5f, Priority = 1 });
					ModProjectileTuningRegistry.Register(new ModProjectileTuningOverride { Id = "spike_straighten", ProjectileType = (int)ProjectileType.PROJECTILE_SPIKE, StraightenAfterAgeTicks = 48, StraightenSpeedX = 4f, Priority = 5 });
					Expect(ModProjectileTuningRegistry.TryGetStraighten((int)ProjectileType.PROJECTILE_SPIKE, out ageOut, out speedOut) && ageOut == 48 && Math.Abs(speedOut - 4f) < 0.001f, "PT22 higher priority straighten config wins and custom speed applies");

					// ---- 4) 同实例换 Id ----
					ModProjectileTuningOverride moved = new ModProjectileTuningOverride { Id = "move_a", ProjectileType = (int)ProjectileType.PROJECTILE_CABBAGE, Damage = 99, Priority = 1 };
					ModProjectileTuningRegistry.Register(moved);
					moved.Id = "move_b";
					ModProjectileTuningRegistry.Register(moved);
					Expect(ModProjectileTuningRegistry.GetOverride("move_a") == null && ReferenceEquals(ModProjectileTuningRegistry.GetOverride("move_b"), moved) && ModProjectileTuningRegistry.GetEffectiveDamage((int)ProjectileType.PROJECTILE_CABBAGE, 40) == 99, "PT30 same-instance Id change removes old key and stays effective");

					// ---- 4b) 弹道类型区分：同弹种按 MOTION_STRAIGHT / MOTION_HOMING 分别生效 ----
					ModProjectileTuningOverride kernelStraight = ModProjectileTuningRegistry.Register(new ModProjectileTuningOverride
					{
						Id = "kernel_straight_frame", ProjectileType = (int)ProjectileType.PROJECTILE_KERNEL,
						RequiredMotionType = (int)ProjectileMotion.MOTION_STRAIGHT,
						FrameDamagePerTick = 1, FrameDamageTotal = 64, FrameDamageMaxTargets = 3
					});
					ModProjectileTuningOverride kernelHoming = ModProjectileTuningRegistry.Register(new ModProjectileTuningOverride
					{
						Id = "kernel_homing_frame", ProjectileType = (int)ProjectileType.PROJECTILE_KERNEL,
						RequiredMotionType = (int)ProjectileMotion.MOTION_HOMING,
						FrameDamagePerTick = 1, FrameDamageTotal = 64, FrameDamageMaxTargets = 2, RetargetAfterTarget = true
					});
					int perTickOut, totalOut, maxTargetsOut; bool retargetOut;
					Expect(ModProjectileTuningRegistry.TryGetFrameDamage((int)ProjectileType.PROJECTILE_KERNEL, (int)ProjectileMotion.MOTION_STRAIGHT, out perTickOut, out totalOut, out maxTargetsOut, out retargetOut)
						&& perTickOut == 1 && totalOut == 64 && maxTargetsOut == 3 && !retargetOut, "PT31 straight-motion frame config resolved");
					Expect(ModProjectileTuningRegistry.TryGetFrameDamage((int)ProjectileType.PROJECTILE_KERNEL, (int)ProjectileMotion.MOTION_HOMING, out perTickOut, out totalOut, out maxTargetsOut, out retargetOut)
						&& maxTargetsOut == 2 && retargetOut, "PT32 homing-motion frame config resolved");
					Expect(!ModProjectileTuningRegistry.TryGetFrameDamage((int)ProjectileType.PROJECTILE_KERNEL, (int)ProjectileMotion.MOTION_LOBBED, out perTickOut, out totalOut, out maxTargetsOut, out retargetOut), "PT33 unmatched motion type falls back to no wildcard rule");
					ModProjectileTuningRegistry.Register(new ModProjectileTuningOverride { Id = "cabbage_homing_dmg", ProjectileType = (int)ProjectileType.PROJECTILE_CABBAGE, RequiredMotionType = (int)ProjectileMotion.MOTION_HOMING, Damage = 123 });
					Expect(ModProjectileTuningRegistry.GetEffectiveDamage((int)ProjectileType.PROJECTILE_CABBAGE, (int)ProjectileMotion.MOTION_HOMING, 40) == 123
						&& ModProjectileTuningRegistry.GetEffectiveDamage((int)ProjectileType.PROJECTILE_CABBAGE, (int)ProjectileMotion.MOTION_STRAIGHT, 40) == 99, "PT34 exact-motion damage beats wildcard; other motions use wildcard");
					ModProjectileTuningRegistry.Register(new ModProjectileTuningOverride
					{
						Id = "butter_extra", ProjectileType = (int)ProjectileType.PROJECTILE_BUTTER, LifetimeTicks = 7, IgnoreZombieRow = true, AddDamageFlags = 4,
						Effects = new List<ModProjectileEffectRule> { new ModProjectileEffectRule { StatusEffectId = ModStatusRegistry.ZombieFreezeStatusId, DurationTicks = 10, Stacks = 2, ZombieTypes = new int[] { (int)ZombieType.ZOMBIE_NORMAL } } }
					});
					int butterLife, butterAddFlags; bool butterIgnoreRow;
					Expect(ModProjectileTuningRegistry.TryGetExtraBehavior((int)ProjectileType.PROJECTILE_BUTTER, (int)ProjectileMotion.MOTION_STRAIGHT, out butterLife, out butterIgnoreRow, out butterAddFlags)
						&& butterLife == 7 && butterIgnoreRow && butterAddFlags == 4, "PT35 Lifetime/IgnoreZombieRow/AddDamageFlags tuning resolved");
					Projectile butterShot = (Projectile)FormatterServices.GetUninitializedObject(typeof(Projectile));
					butterShot.mProjectileType = ProjectileType.PROJECTILE_BUTTER;
					Expect((butterShot.GetDamageFlags(null) & 4U) != 0U, "PT36 tuning AddDamageFlags sets damage bit2");

					// ---- 5) 注销与按 owner 清理 ----
					Expect(ModProjectileTuningRegistry.Unregister("move_b") && !ModProjectileTuningRegistry.Unregister("move_b"), "PT40 Unregister local id true once then false");
					Expect(ModProjectileTuningRegistry.GetOverride("puff_dmg_high") != null, "PT41 Unregister leaves other entries untouched");
					int removed = ModProjectileTuningRegistry.UnregisterByOwner(Owner);
					Expect(removed >= 4 && CountOwner(Owner) == 0, "PT42 UnregisterByOwner clears all own entries");
					Expect(ModProjectileTuningRegistry.UnregisterByOwner("no_such_owner_xyz") == 0, "PT43 unknown owner cleanup returns 0");
					Expect(ModProjectileTuningRegistry.GetEffectiveDamage((int)ProjectileType.PROJECTILE_PUFF, 20) == 20 && !ModProjectileTuningRegistry.TryGetStraighten((int)ProjectileType.PROJECTILE_SPIKE, out ageOut, out speedOut), "PT44 cleaned rules fall back to vanilla");
					Expect(!ModProjectileTuningRegistry.TryGetFrameDamage((int)ProjectileType.PROJECTILE_KERNEL, (int)ProjectileMotion.MOTION_STRAIGHT, out perTickOut, out totalOut, out maxTargetsOut, out retargetOut)
						&& ModProjectileTuningRegistry.GetEffectiveDamage((int)ProjectileType.PROJECTILE_CABBAGE, (int)ProjectileMotion.MOTION_HOMING, 40) == 40, "PT45 cleaned frame/motion rules fall back to vanilla");
				}
			}
			catch (Exception ex)
			{
				failed++;
				fails.Add("exception: " + ex);
			}
			finally
			{
				try { ModProjectileTuningRegistry.UnregisterByOwner(Owner); } catch { }
			}

			theReport.AppendLine("原版子弹调优 API 自检: " + (failed == 0 ? "通过" : "失败！") + " (" + passed + " passed, " + failed + " failed)" + (fails.Count == 0 ? string.Empty : " [failed: " + string.Join(", ", fails) + "]"));
			return failed == 0;
		}
	}
}
