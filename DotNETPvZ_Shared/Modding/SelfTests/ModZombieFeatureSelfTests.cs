// ============================================================================
// MOD 僵尸/防具/魅惑特性 API 自检合集（原 5 个独立自检文件合并，魅惑强化自检为新增）。
// 各测试类保持原类名与命名空间，测试项与断言内容不变。
// ============================================================================

using System;
using System.Collections.Generic;
using System.Runtime.Serialization;
using System.Text;
using Lawn;

// ============================================================================
// 源文件：ModZombieStatsSelfTest.cs
// ============================================================================
namespace Lawn.Modding
{
	/// <summary>
	/// ModZombieStatsRegistry headless 自检：注册校验 / 归属归一化 / 优先级与同优后注册胜 /
	/// 同实例换 Id / 自定义僵尸类型值 / owner 清理，以及初始化缝 ApplyInitStats 的查询端
	/// （BodyHealth / HelmHealth / ShieldHealth / FlyingHealth 命中与原版回退、null 字段不跨条目合并）。
	/// 注意：headless 僵尸用 GetUninitializedObject 构造、仅设置属性相关字段；
	/// 真实构造初始化全流程、最大血量同步与存档序列化不在 headless 演练范围（由局内行为覆盖）。
	/// </summary>
	internal static class ModZombieStatsSelfTest
	{
		private const string Owner = "zombie_stats_selftest";

		private static bool Throws<T>(Action theAction) where T : Exception
		{
			try { theAction(); return false; }
			catch (T) { return true; }
			catch { return false; }
		}

		private static Zombie HeadlessZombie(ZombieType theType, int theBody, int theHelm, int theShield, int theFlying)
		{
			Zombie z = (Zombie)FormatterServices.GetUninitializedObject(typeof(Zombie));
			z.mZombieType = theType;
			z.mBodyHealth = theBody;
			z.mHelmHealth = theHelm;
			z.mShieldHealth = theShield;
			z.mFlyingHealth = theFlying;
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
				using (ModContext.Activate(new ModOwner(Owner, "ZombieStatsSelfTest", typeof(ModZombieStatsSelfTest).Assembly)))
				{
					// ---- 1) 注册校验 ----
					Expect(Throws<ArgumentNullException>(delegate { ModZombieStatsRegistry.Register(null); }), "ZS01 null override rejected");
					Expect(Throws<ArgumentException>(delegate { ModZombieStatsRegistry.Register(new ModZombieStatsOverride()); }), "ZS02 missing id rejected");
					Expect(Throws<ArgumentException>(delegate { ModZombieStatsRegistry.Register(new ModZombieStatsOverride { Id = "other:stolen", ZombieType = 7, HelmHealth = 1 }); }), "ZS03 foreign owner prefix rejected");
					Expect(Throws<ArgumentException>(delegate { ModZombieStatsRegistry.Register(new ModZombieStatsOverride { Id = "bad", ZombieType = -1, HelmHealth = 1 }); }), "ZS04 negative zombie type rejected");
					Expect(Throws<ArgumentException>(delegate { ModZombieStatsRegistry.Register(new ModZombieStatsOverride { Id = "bad", ZombieType = 7, BodyHealth = -1 }); })
						&& Throws<ArgumentException>(delegate { ModZombieStatsRegistry.Register(new ModZombieStatsOverride { Id = "bad", ZombieType = 7, HelmHealth = -1 }); })
						&& Throws<ArgumentException>(delegate { ModZombieStatsRegistry.Register(new ModZombieStatsOverride { Id = "bad", ZombieType = 7, ShieldHealth = -1 }); })
						&& Throws<ArgumentException>(delegate { ModZombieStatsRegistry.Register(new ModZombieStatsOverride { Id = "bad", ZombieType = 7, FlyingHealth = -1 }); }), "ZS05 negative health fields rejected");
					Expect(Throws<ArgumentException>(delegate { ModZombieStatsRegistry.Register(new ModZombieStatsOverride { Id = "bad", ZombieType = 7 }); }), "ZS06 all-null fields rejected");

					// ---- 2) 注册归一化与查询 ----
					ModZombieStatsOverride football = ModZombieStatsRegistry.Register(new ModZombieStatsOverride { Id = "football_bulk", ZombieType = (int)ZombieType.ZOMBIE_FOOTBALL, HelmHealth = 2800 });
					Expect(football.IsActive && football.OwnerId == Owner && football.Id == Owner + ":football_bulk" && football.Name == "football_bulk" && ModZombieStatsRegistry.HasAny, "ZS20 register normalizes id/name, marks active and sets HasAny");
					Expect(ReferenceEquals(ModZombieStatsRegistry.GetOverride("football_bulk"), football), "ZS21 GetOverride local name");
					Expect(ReferenceEquals(ModZombieStatsRegistry.GetOverride(Owner + ":football_bulk"), football), "ZS22 GetOverride full id");
					Expect(ModZombieStatsRegistry.GetOverride("nonexistent_xyz") == null, "ZS23 missing id returns null");

					// ---- 3) 初始化缝：单项覆盖 / 原版回退 / 空对象 ----
					Zombie footballZ = HeadlessZombie(ZombieType.ZOMBIE_FOOTBALL, 270, 1400, 0, 0);
					ModZombieStatsRegistry.ApplyInitStats(footballZ);
					Expect(footballZ.mHelmHealth == 2800 && footballZ.mBodyHealth == 270, "ZS30 HelmHealth applied, unset BodyHealth keeps vanilla");
					Zombie cone = HeadlessZombie(ZombieType.ZOMBIE_TRAFFIC_CONE, 270, 370, 0, 0);
					ModZombieStatsRegistry.ApplyInitStats(cone);
					Expect(cone.mHelmHealth == 370 && cone.mBodyHealth == 270, "ZS31 unregistered type keeps vanilla values");
					ModZombieStatsRegistry.ApplyInitStats(null);
					Expect(true, "ZS32 null zombie is safe");

					// ---- 4) 初始化缝：多字段 / 飞行物 ----
					ModZombieStatsRegistry.Register(new ModZombieStatsOverride { Id = "newspaper_bulk", ZombieType = (int)ZombieType.ZOMBIE_NEWSPAPER, ShieldHealth = 1200, BodyHealth = 720 });
					Zombie newspaper = HeadlessZombie(ZombieType.ZOMBIE_NEWSPAPER, 270, 0, 150, 0);
					ModZombieStatsRegistry.ApplyInitStats(newspaper);
					Expect(newspaper.mShieldHealth == 1200 && newspaper.mBodyHealth == 720, "ZS40 shield+body multi-field override applied");
					ModZombieStatsRegistry.Register(new ModZombieStatsOverride { Id = "balloon_air", ZombieType = (int)ZombieType.ZOMBIE_BALLOON, FlyingHealth = 60 });
					Zombie balloon = HeadlessZombie(ZombieType.ZOMBIE_BALLOON, 270, 0, 0, 20);
					ModZombieStatsRegistry.ApplyInitStats(balloon);
					Expect(balloon.mFlyingHealth == 60 && balloon.mBodyHealth == 270, "ZS41 flying override applied, body untouched");

					// ---- 5) 优先级与同优后注册胜；胜出条目 null 字段不跨条目合并 ----
					ModZombieStatsRegistry.Register(new ModZombieStatsOverride { Id = "dancer_low", ZombieType = (int)ZombieType.ZOMBIE_DANCER, BodyHealth = 900, Priority = 0 });
					ModZombieStatsRegistry.Register(new ModZombieStatsOverride { Id = "dancer_high", ZombieType = (int)ZombieType.ZOMBIE_DANCER, BodyHealth = 1350, Priority = 5 });
					Zombie dancer = HeadlessZombie(ZombieType.ZOMBIE_DANCER, 500, 0, 0, 0);
					ModZombieStatsRegistry.ApplyInitStats(dancer);
					Expect(dancer.mBodyHealth == 1350, "ZS50 higher priority wins");
					Expect(dancer.mHelmHealth == 0 && dancer.mShieldHealth == 0, "ZS51 winner null fields do not merge from loser");
					ModZombieStatsRegistry.Register(new ModZombieStatsOverride { Id = "dancer_high2", ZombieType = (int)ZombieType.ZOMBIE_DANCER, BodyHealth = 1500, Priority = 5 });
					ModZombieStatsRegistry.ApplyInitStats(dancer);
					Expect(dancer.mBodyHealth == 1500, "ZS52 same priority later registration wins");

					// ---- 6) 同实例换 Id ----
					ModZombieStatsOverride moved = new ModZombieStatsOverride { Id = "mv_old", ZombieType = (int)ZombieType.ZOMBIE_PAIL, HelmHealth = 1000 };
					ModZombieStatsRegistry.Register(moved);
					moved.Id = "mv_new";
					ModZombieStatsRegistry.Register(moved);
					Expect(ModZombieStatsRegistry.GetOverride("mv_old") == null && ReferenceEquals(ModZombieStatsRegistry.GetOverride("mv_new"), moved), "ZS60 same-instance id change removes old key");

					// ---- 7) 自定义僵尸类型值 ----
					ModZombieStatsRegistry.Register(new ModZombieStatsOverride { Id = "custom_type", ZombieType = 190003, BodyHealth = 5000 });
					Zombie custom = HeadlessZombie((ZombieType)190003, 100, 0, 0, 0);
					ModZombieStatsRegistry.ApplyInitStats(custom);
					Expect(custom.mBodyHealth == 5000, "ZS70 custom zombie type override supported");

					// ---- 8) 注销与按 owner 清理 ----
					Expect(ModZombieStatsRegistry.Unregister("mv_new"), "ZS80 Unregister by local id");
					Expect(!ModZombieStatsRegistry.Unregister("mv_new"), "ZS81 Unregister missing id returns false");
					Expect(ModZombieStatsRegistry.GetOverride("football_bulk") != null, "ZS82 other overrides untouched");
					int removed = ModZombieStatsRegistry.UnregisterByOwner(Owner);
					int leftForOwner = 0;
					foreach (ModZombieStatsOverride d in ModZombieStatsRegistry.GetOverrides()) if (d.OwnerId == Owner) leftForOwner++;
					Expect(removed >= 7 && leftForOwner == 0, "ZS83 UnregisterByOwner clears all own overrides");
					Expect(ModZombieStatsRegistry.UnregisterByOwner("no_such_owner_xyz") == 0, "ZS84 unknown owner cleanup returns 0");
				}
			}
			catch (Exception ex)
			{
				failed++;
				fails.Add("exception: " + ex);
			}
			finally
			{
				try { ModZombieStatsRegistry.UnregisterByOwner(Owner); } catch { }
			}

			theReport.AppendLine("僵尸属性覆盖 API 自检: " + (failed == 0 ? "通过" : "失败！") + " (" + passed + " passed, " + failed + " failed)" + (fails.Count == 0 ? string.Empty : " [failed: " + string.Join(", ", fails) + "]"));
			return failed == 0;
		}
	}
}

// ============================================================================
// 源文件：ModZombieSunDropSelfTest.cs
// ============================================================================
namespace Lawn.Modding
{
	/// <summary>
	/// ModZombieSunDropRegistry headless 自检：注册校验 / 归属归一化 / 单一胜出优先级仲裁 /
	/// 同优先级后注册胜 / 币种覆盖与缺省 / DropAllSunSizes 三阳光各一 / MinAdventureWorld 冒险世界门槛 / 同实例换 Id / 注销与 owner 清理，以及死亡缝查询端 TryGetDropConfig。
	/// 注意：本注册表是「全局单一胜出」机制（不按僵尸类型分桶），与其它 owner 共享同一胜出条目；
	/// 故仲裁用例一律使用高于其它 MOD（Priority=0）的优先级确保本自检胜出，不依赖注册顺序，也不假设注册表为空。
	/// 真实掷骰掉落、AddCoin 落地与收取不在 headless 演练范围（由局内行为覆盖）。
	/// </summary>
	internal static class ModZombieSunDropSelfTest
	{
		private const string Owner = "zombie_sun_drop_selftest";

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
				using (ModContext.Activate(new ModOwner(Owner, "ZombieSunDropSelfTest", typeof(ModZombieSunDropSelfTest).Assembly)))
				{
					// ---- 1) 注册校验 ----
					Expect(Throws<ArgumentNullException>(delegate { ModZombieSunDropRegistry.Register(null); }), "ZSD01 null override rejected");
					Expect(Throws<ArgumentException>(delegate { ModZombieSunDropRegistry.Register(new ModZombieSunDropOverride()); }), "ZSD02 missing id rejected");
					Expect(Throws<ArgumentException>(delegate { ModZombieSunDropRegistry.Register(new ModZombieSunDropOverride { Id = "other:stolen", DropChancePercent = 1 }); }), "ZSD03 foreign owner prefix rejected");
					Expect(Throws<ArgumentException>(delegate { ModZombieSunDropRegistry.Register(new ModZombieSunDropOverride { Id = ":lead", DropChancePercent = 1 }); })
						&& Throws<ArgumentException>(delegate { ModZombieSunDropRegistry.Register(new ModZombieSunDropOverride { Id = "trail:", DropChancePercent = 1 }); })
						&& Throws<ArgumentException>(delegate { ModZombieSunDropRegistry.Register(new ModZombieSunDropOverride { Id = "a:b:c", DropChancePercent = 1 }); }), "ZSD04 malformed id rejected");
					Expect(Throws<ArgumentException>(delegate { ModZombieSunDropRegistry.Register(new ModZombieSunDropOverride { Id = "sd_nochance" }); }), "ZSD05 missing DropChancePercent rejected");
					Expect(Throws<ArgumentException>(delegate { ModZombieSunDropRegistry.Register(new ModZombieSunDropOverride { Id = "sd_low", DropChancePercent = -1 }); })
						&& Throws<ArgumentException>(delegate { ModZombieSunDropRegistry.Register(new ModZombieSunDropOverride { Id = "sd_high", DropChancePercent = 101 }); }), "ZSD06 DropChancePercent out of [0,100] rejected");
					Expect(Throws<ArgumentException>(delegate { ModZombieSunDropRegistry.Register(new ModZombieSunDropOverride { Id = "sd_coin", DropChancePercent = 50, SunCoinType = 999 }); })
						&& Throws<ArgumentException>(delegate { ModZombieSunDropRegistry.Register(new ModZombieSunDropOverride { Id = "sd_coin_none", DropChancePercent = 50, SunCoinType = (int)CoinType.COIN_NONE }); })
						, "ZSD07 out-of-range/COIN_NONE SunCoinType rejected");
					ModZombieSunDropOverride goldDropCfg = ModZombieSunDropRegistry.Register(new ModZombieSunDropOverride { Id = "sd_coin_gold_ok", DropChancePercent = 1, SunCoinType = (int)CoinType.COIN_GOLD, Priority = -100 });
					ModZombieSunDropOverride cardDropCfg = ModZombieSunDropRegistry.Register(new ModZombieSunDropOverride { Id = "sd_coin_card_ok", DropChancePercent = 1, SunCoinType = (int)CoinType.COIN_USABLE_SEED_PACKET, Priority = -101 });
					Expect(goldDropCfg != null && cardDropCfg != null && goldDropCfg.IsActive && cardDropCfg.IsActive, "ZSD08 non-sun/plant-card coin types accepted");

					// ---- 2) 注册归一化与查询 ----
					ModZombieSunDropOverride config = ModZombieSunDropRegistry.Register(new ModZombieSunDropOverride { Id = "sd_config", DropChancePercent = 20 });
					Expect(config.IsActive && config.OwnerId == Owner && config.Id == Owner + ":sd_config" && config.Name == "sd_config" && ModZombieSunDropRegistry.HasAny, "ZSD10 register normalizes id/name, marks active and sets HasAny");
					Expect(ReferenceEquals(ModZombieSunDropRegistry.GetOverride("sd_config"), config), "ZSD11 GetOverride local name");
					Expect(ReferenceEquals(ModZombieSunDropRegistry.GetOverride(Owner + ":sd_config"), config), "ZSD12 GetOverride full id");
					Expect(ModZombieSunDropRegistry.GetOverride("nonexistent_xyz") == null, "ZSD13 missing id returns null");

					// ---- 3) 单一胜出：优先级仲裁（高优先级确保胜出，不依赖其它 owner 注册顺序）----
					ModZombieSunDropRegistry.Register(new ModZombieSunDropOverride { Id = "sd_lo", DropChancePercent = 10, Priority = 10 });
					ModZombieSunDropOverride hi = ModZombieSunDropRegistry.Register(new ModZombieSunDropOverride { Id = "sd_hi", DropChancePercent = 50, Priority = 20 });
					int chance;
					CoinType coin;
					bool dropAll;
					Expect(ReferenceEquals(ModZombieSunDropRegistry.GetEffectiveOverride(), hi)
						&& ModZombieSunDropRegistry.TryGetDropConfig(out chance, out coin, out dropAll, out int minWorld) && chance == 50, "ZSD20 higher priority wins and TryGetDropConfig reports its chance");
					ModZombieSunDropOverride hi2 = ModZombieSunDropRegistry.Register(new ModZombieSunDropOverride { Id = "sd_hi2", DropChancePercent = 60, Priority = 20 });
					Expect(ReferenceEquals(ModZombieSunDropRegistry.GetEffectiveOverride(), hi2)
						&& ModZombieSunDropRegistry.TryGetDropConfig(out chance, out coin, out dropAll, out minWorld) && chance == 60 && coin == CoinType.COIN_SUN, "ZSD21 same priority later wins, null SunCoinType defaults to COIN_SUN");

					// ---- 4) 币种覆盖 ----
					ModZombieSunDropRegistry.Register(new ModZombieSunDropOverride { Id = "sd_bigcoin", DropChancePercent = 30, SunCoinType = (int)CoinType.COIN_LARGESUN, Priority = 30 });
					Expect(ModZombieSunDropRegistry.TryGetDropConfig(out chance, out coin, out dropAll, out minWorld) && chance == 30 && coin == CoinType.COIN_LARGESUN, "ZSD30 SunCoinType override applied to winner");

					// ---- 4b) DropAllSunSizes：掉落大中小三个阳光各一个----
					ModZombieSunDropRegistry.Register(new ModZombieSunDropOverride { Id = "sd_spread", DropChancePercent = 40, DropAllSunSizes = true, Priority = 40 });
					Expect(ModZombieSunDropRegistry.TryGetDropConfig(out chance, out coin, out dropAll, out minWorld) && chance == 40 && dropAll, "ZSD60 DropAllSunSizes=true winner reports dropAllSizes");
					ModZombieSunDropRegistry.Register(new ModZombieSunDropOverride { Id = "sd_single", DropChancePercent = 45, Priority = 45 });
					Expect(ModZombieSunDropRegistry.TryGetDropConfig(out chance, out coin, out dropAll, out minWorld) && chance == 45 && !dropAll, "ZSD61 default single-coin config reports dropAllSizes=false");

					// ---- 4c) MinAdventureWorld 冒险世界门槛----
					ModZombieSunDropOverride worldCfg = ModZombieSunDropRegistry.Register(new ModZombieSunDropOverride { Id = "sd_world", DropChancePercent = 50, MinAdventureWorld = 2, Priority = 55 });
					Expect(worldCfg.MinAdventureWorld == 2 && ReferenceEquals(ModZombieSunDropRegistry.GetEffectiveOverride(), worldCfg), "ZSD62 MinAdventureWorld=2 recorded and wins at higher priority");
					Expect(ModZombieSunDropRegistry.GetEffectiveOverride().MinAdventureWorld == 2 && ModZombieSunDropRegistry.TryGetDropConfig(out chance, out coin, out dropAll, out minWorld) && minWorld == 2, "ZSD63 effective config exposes MinAdventureWorld to the death-seam gate");
					ModZombieSunDropOverride noWorldCfg = ModZombieSunDropRegistry.Register(new ModZombieSunDropOverride { Id = "sd_noworld", DropChancePercent = 51, Priority = 56 });
					Expect(noWorldCfg.MinAdventureWorld == 0 && ReferenceEquals(ModZombieSunDropRegistry.GetEffectiveOverride(), noWorldCfg) && ModZombieSunDropRegistry.TryGetDropConfig(out chance, out coin, out dropAll, out minWorld) && minWorld == 0, "ZSD64 default MinAdventureWorld=0 (no gate) wins");
					ModZombieSunDropOverride negWorldCfg = ModZombieSunDropRegistry.Register(new ModZombieSunDropOverride { Id = "sd_negworld", DropChancePercent = 52, MinAdventureWorld = -5, Priority = 57 });
					Expect(negWorldCfg.MinAdventureWorld == -5 && ReferenceEquals(ModZombieSunDropRegistry.GetEffectiveOverride(), negWorldCfg) && ModZombieSunDropRegistry.TryGetDropConfig(out chance, out coin, out dropAll, out minWorld) && minWorld == -5, "ZSD65 negative MinAdventureWorld accepted, <=0 means no gate");
					// 注册后修改定义对象不应改变生效快照（门槛从 Entry 读取）
					worldCfg.MinAdventureWorld = 99;
					ModZombieSunDropRegistry.Register(new ModZombieSunDropOverride { Id = "sd_world_snap", DropChancePercent = 53, MinAdventureWorld = 3, Priority = 58 });
					ModZombieSunDropOverride snapCfg = ModZombieSunDropRegistry.GetEffectiveOverride();
					Expect(snapCfg != null && snapCfg.MinAdventureWorld == 3 && ModZombieSunDropRegistry.TryGetDropConfig(out chance, out coin, out dropAll, out minWorld) && minWorld == 3, "ZSD66 definition mutation does not change effective gate snapshot");
					ModZombieSunDropOverride snapMoved = new ModZombieSunDropOverride { Id = "sd_world_restore", DropChancePercent = 54, MinAdventureWorld = 2, Priority = 59 };
					ModZombieSunDropRegistry.Register(snapMoved);

					// ---- 5) 同实例换 Id（默认优先级，不影响上面胜出条目）----
					ModZombieSunDropOverride moved = new ModZombieSunDropOverride { Id = "sd_mv_old", DropChancePercent = 15 };
					ModZombieSunDropRegistry.Register(moved);
					moved.Id = "sd_mv_new";
					ModZombieSunDropRegistry.Register(moved);
					Expect(ModZombieSunDropRegistry.GetOverride("sd_mv_old") == null && ReferenceEquals(ModZombieSunDropRegistry.GetOverride("sd_mv_new"), moved), "ZSD40 same-instance id change removes old key");

					// ---- 6) 注销与按 owner 清理 ----
					Expect(ModZombieSunDropRegistry.Unregister("sd_mv_new"), "ZSD50 Unregister by local id");
					Expect(!ModZombieSunDropRegistry.Unregister("sd_mv_new"), "ZSD51 Unregister missing id returns false");
					int ownBefore = 0;
					foreach (ModZombieSunDropOverride d in ModZombieSunDropRegistry.GetOverrides()) if (d.OwnerId == Owner) ownBefore++;
					Expect(ownBefore >= 5, "ZSD52 GetOverrides lists own active configs");
					int removed = ModZombieSunDropRegistry.UnregisterByOwner(Owner);
					int leftForOwner = 0;
					foreach (ModZombieSunDropOverride d in ModZombieSunDropRegistry.GetOverrides()) if (d.OwnerId == Owner) leftForOwner++;
					Expect(removed >= 5 && leftForOwner == 0, "ZSD53 UnregisterByOwner clears all own overrides");
					Expect(ModZombieSunDropRegistry.UnregisterByOwner("no_such_owner_xyz") == 0, "ZSD54 unknown owner cleanup returns 0");
				}
			}
			catch (Exception ex)
			{
				failed++;
				fails.Add("exception: " + ex);
			}
			finally
			{
				try { ModZombieSunDropRegistry.UnregisterByOwner(Owner); } catch { }
			}

			theReport.AppendLine("僵尸掉落阳光 API 自检: " + (failed == 0 ? "通过" : "失败！") + " (" + passed + " passed, " + failed + " failed)" + (fails.Count == 0 ? string.Empty : " [failed: " + string.Join(", ", fails) + "]"));
			return failed == 0;
		}
	}
}

// ============================================================================
// 源文件：ModNewspaperRageSelfTest.cs
// ============================================================================
namespace Lawn.Modding
{
	/// <summary>
	/// ModNewspaperRageRegistry headless 自检：注册校验 / 归属归一化 / 优先级与同优后注册胜 /
	/// 同实例换 Id / 自定义僵尸类型 / owner 清理 / 注销，破报缝查询端 TryGetInvincibleTicks 及暴怒速度/伤害倍率查询端
	/// TryGetSpeedMultiplier / TryGetDamageMultiplier / 脆弱本体查询端 TryGetFragileBody 的命中 / 缺省 / 未注册。
	/// 注意：本注册表与 其它 MOD 等共享，故断言一律使用独立测试僵尸类型
	/// （9991+，远离真实枚举值），不假设注册表为空、不断言 HasAny 为 false。
	/// 真实破报触发、无敌计时递减与硬控暂停、伤害免疫、暴怒速度/伤害倍率应用由局内行为覆盖（headless 不演练完整 Zombie 更新流）。
	/// </summary>
	internal static class ModNewspaperRageSelfTest
	{
		private const string Owner = "newspaper_rage_selftest";
		private const int TypeBasic = 9991;
		private const int TypePriority = 9992;
		private const int TypeSamePriority = 9993;
		private const int TypeReId = 9994;
		private const int TypeMult = 9995;
		private const int TypeNoMult = 9996;
		private const int TypeFragile = 9997;
		private const int TypeMiss = 9999;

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
				using (ModContext.Activate(new ModOwner(Owner, "NewspaperRageSelfTest", typeof(ModNewspaperRageSelfTest).Assembly)))
				{
					// ---- 1) 注册校验 ----
					Expect(Throws<ArgumentNullException>(delegate { ModNewspaperRageRegistry.Register(null); }), "NR01 null override rejected");
					Expect(Throws<ArgumentException>(delegate { ModNewspaperRageRegistry.Register(new ModNewspaperRageOverride { ZombieType = TypeBasic, InvincibleTicks = 10 }); }), "NR02 empty Id rejected");
					Expect(Throws<ArgumentException>(delegate { ModNewspaperRageRegistry.Register(new ModNewspaperRageOverride { Id = ":local", ZombieType = TypeBasic, InvincibleTicks = 10 }); }), "NR03 leading-colon Id rejected");
					Expect(Throws<ArgumentException>(delegate { ModNewspaperRageRegistry.Register(new ModNewspaperRageOverride { Id = "owner:", ZombieType = TypeBasic, InvincibleTicks = 10 }); }), "NR04 trailing-colon Id rejected");
					Expect(Throws<ArgumentException>(delegate { ModNewspaperRageRegistry.Register(new ModNewspaperRageOverride { Id = "other_owner:local", ZombieType = TypeBasic, InvincibleTicks = 10 }); }), "NR05 other-owner Id rejected");
					Expect(Throws<ArgumentException>(delegate { ModNewspaperRageRegistry.Register(new ModNewspaperRageOverride { Id = "neg_type", ZombieType = -1, InvincibleTicks = 10 }); }), "NR06 negative ZombieType rejected");
					Expect(Throws<ArgumentException>(delegate { ModNewspaperRageRegistry.Register(new ModNewspaperRageOverride { Id = "zero_ticks", ZombieType = TypeBasic, InvincibleTicks = 0 }); }), "NR07 zero InvincibleTicks rejected");
					Expect(Throws<ArgumentException>(delegate { ModNewspaperRageRegistry.Register(new ModNewspaperRageOverride { Id = "neg_ticks", ZombieType = TypeBasic, InvincibleTicks = -5 }); }), "NR08 negative InvincibleTicks rejected");

					// ---- 2) 注册成功：Id 归一化 / OwnerId / IsActive / Name 缺省 ----
					ModNewspaperRageOverride basic = ModNewspaperRageRegistry.Register(new ModNewspaperRageOverride { Id = "basic", ZombieType = TypeBasic, InvincibleTicks = 161 });
					Expect(basic != null && basic.Id == Owner + ":basic", "NR09 Id normalized to owner:local");
					Expect(basic.OwnerId == Owner && basic.IsActive, "NR10 OwnerId set and IsActive");
					Expect(basic.Name == "basic", "NR11 Name defaults to local Id");

					// ---- 3) 破报缝查询端：命中 ----
					int ticks;
					Expect(ModNewspaperRageRegistry.TryGetInvincibleTicks(TypeBasic, out ticks) && ticks == 161, "NR12 TryGetInvincibleTicks hit returns configured ticks");
					Expect(ModNewspaperRageRegistry.GetEffectiveOverride(TypeBasic) == basic, "NR13 GetEffectiveOverride returns winning entry");

					// ---- 4) 未命中 ----
					int missTicks = 123;
					Expect(!ModNewspaperRageRegistry.TryGetInvincibleTicks(TypeMiss, out missTicks) && missTicks == 0, "NR14 TryGetInvincibleTicks miss returns false and zeroes ticks");
					Expect(ModNewspaperRageRegistry.GetEffectiveOverride(TypeMiss) == null, "NR15 GetEffectiveOverride null for unregistered type");

					// ---- 5) 优先级仲裁：高优先级胜出 ----
					ModNewspaperRageRegistry.Register(new ModNewspaperRageOverride { Id = "low", ZombieType = TypePriority, InvincibleTicks = 10, Priority = 0 });
					ModNewspaperRageOverride high = ModNewspaperRageRegistry.Register(new ModNewspaperRageOverride { Id = "high", ZombieType = TypePriority, InvincibleTicks = 20, Priority = 10 });
					Expect(ModNewspaperRageRegistry.GetEffectiveOverride(TypePriority) == high, "NR16 higher priority wins");
					Expect(ModNewspaperRageRegistry.TryGetInvincibleTicks(TypePriority, out ticks) && ticks == 20, "NR17 winning ticks from higher priority");

					// ---- 6) 同优先级后注册胜出 ----
					ModNewspaperRageRegistry.Register(new ModNewspaperRageOverride { Id = "first", ZombieType = TypeSamePriority, InvincibleTicks = 30, Priority = 5 });
					ModNewspaperRageOverride second = ModNewspaperRageRegistry.Register(new ModNewspaperRageOverride { Id = "second", ZombieType = TypeSamePriority, InvincibleTicks = 40, Priority = 5 });
					Expect(ModNewspaperRageRegistry.GetEffectiveOverride(TypeSamePriority) == second, "NR18 same priority later registration wins");

					// ---- 7) 同实例换 Id 重注册：旧键移除、不重复 ----
					ModNewspaperRageOverride reId = ModNewspaperRageRegistry.Register(new ModNewspaperRageOverride { Id = "reid_old", ZombieType = TypeReId, InvincibleTicks = 50 });
					reId.Id = "reid_new";
					ModNewspaperRageRegistry.Register(reId);
					Expect(ModNewspaperRageRegistry.GetOverride("reid_old") == null && ModNewspaperRageRegistry.GetOverride("reid_new") == reId, "NR19 same-instance re-Id removes old key");

					// ---- 8) GetOverride 本地 Id 补全 ----
					Expect(ModNewspaperRageRegistry.GetOverride("basic") == basic, "NR20 GetOverride completes local Id with caller owner");

					// ---- 9) GetOverrides 副本 ----
					List<ModNewspaperRageOverride> all = ModNewspaperRageRegistry.GetOverrides();
					bool hasBasic = false;
					foreach (ModNewspaperRageOverride o in all) if (o == basic) hasBasic = true;
					Expect(hasBasic, "NR21 GetOverrides copy contains registered entry");

					// ---- 10) 注销 ----
					Expect(ModNewspaperRageRegistry.Unregister("basic"), "NR22 Unregister by local Id returns true");
					Expect(ModNewspaperRageRegistry.GetEffectiveOverride(TypeBasic) == null, "NR23 entry gone after Unregister");

					// ---- 11) 暴怒速度/伤害倍率：校验（设置时须为 >0 有限值） ----
					Expect(Throws<ArgumentException>(delegate { ModNewspaperRageRegistry.Register(new ModNewspaperRageOverride { Id = "bad_speed", ZombieType = TypeMult, InvincibleTicks = 10, SpeedMultiplier = 0f }); }), "NR24 zero SpeedMultiplier rejected");
					Expect(Throws<ArgumentException>(delegate { ModNewspaperRageRegistry.Register(new ModNewspaperRageOverride { Id = "bad_speed2", ZombieType = TypeMult, InvincibleTicks = 10, SpeedMultiplier = -1f }); }), "NR25 negative SpeedMultiplier rejected");
					Expect(Throws<ArgumentException>(delegate { ModNewspaperRageRegistry.Register(new ModNewspaperRageOverride { Id = "bad_speed3", ZombieType = TypeMult, InvincibleTicks = 10, SpeedMultiplier = float.PositiveInfinity }); }), "NR26 infinite SpeedMultiplier rejected");
					Expect(Throws<ArgumentException>(delegate { ModNewspaperRageRegistry.Register(new ModNewspaperRageOverride { Id = "bad_dmg", ZombieType = TypeMult, InvincibleTicks = 10, DamageMultiplier = 0f }); }), "NR27 zero DamageMultiplier rejected");
					Expect(Throws<ArgumentException>(delegate { ModNewspaperRageRegistry.Register(new ModNewspaperRageOverride { Id = "bad_dmg2", ZombieType = TypeMult, InvincibleTicks = 10, DamageMultiplier = float.NaN }); }), "NR28 NaN DamageMultiplier rejected");

					// ---- 12) 暴怒速度/伤害倍率：命中 / 缺省 / 未注册 ----
					ModNewspaperRageOverride mult = ModNewspaperRageRegistry.Register(new ModNewspaperRageOverride { Id = "mult", ZombieType = TypeMult, InvincibleTicks = 10, SpeedMultiplier = 4f, DamageMultiplier = 2f });
					float speedMult, dmgMult;
					Expect(ModNewspaperRageRegistry.TryGetSpeedMultiplier(TypeMult, out speedMult) && speedMult == 4f, "NR29 TryGetSpeedMultiplier hit returns configured value");
					Expect(ModNewspaperRageRegistry.TryGetDamageMultiplier(TypeMult, out dmgMult) && dmgMult == 2f, "NR30 TryGetDamageMultiplier hit returns configured value");
					Expect(mult.SpeedMultiplier == 4f && mult.DamageMultiplier == 2f, "NR31 multipliers carried on definition");
					ModNewspaperRageRegistry.Register(new ModNewspaperRageOverride { Id = "nomult", ZombieType = TypeNoMult, InvincibleTicks = 10 });
					float missSpeed = 9f, missDmg = 9f;
					Expect(!ModNewspaperRageRegistry.TryGetSpeedMultiplier(TypeNoMult, out missSpeed) && missSpeed == 1f, "NR32 TryGetSpeedMultiplier false when unset, defaults to 1");
					Expect(!ModNewspaperRageRegistry.TryGetDamageMultiplier(TypeNoMult, out missDmg) && missDmg == 1f, "NR33 TryGetDamageMultiplier false when unset, defaults to 1");
					Expect(!ModNewspaperRageRegistry.TryGetSpeedMultiplier(TypeMiss, out missSpeed) && !ModNewspaperRageRegistry.TryGetDamageMultiplier(TypeMiss, out missDmg), "NR34 multiplier queries false for unregistered type");
					// ---- 13) 破报后脆弱本体：校验 / 命中 / 缺省 / 未注册 ----
					Expect(Throws<ArgumentException>(delegate { ModNewspaperRageRegistry.Register(new ModNewspaperRageOverride { Id = "bad_fragile", ZombieType = TypeFragile, InvincibleTicks = 10, FragileBodyHealth = 0 }); }), "NR35 zero FragileBodyHealth rejected");
					Expect(Throws<ArgumentException>(delegate { ModNewspaperRageRegistry.Register(new ModNewspaperRageOverride { Id = "bad_fragile2", ZombieType = TypeFragile, InvincibleTicks = 10, FragileBodyHealth = -1 }); }), "NR36 negative FragileBodyHealth rejected");
					Expect(Throws<ArgumentException>(delegate { ModNewspaperRageRegistry.Register(new ModNewspaperRageOverride { Id = "bad_recovered", ZombieType = TypeFragile, InvincibleTicks = 10, RecoveredBodyHealth = 0 }); }), "NR37 zero RecoveredBodyHealth rejected");
					ModNewspaperRageOverride fragile = ModNewspaperRageRegistry.Register(new ModNewspaperRageOverride { Id = "fragile", ZombieType = TypeFragile, InvincibleTicks = 10, FragileBodyHealth = 270, RecoveredBodyHealth = 720 });
					int fragVal = 9, recVal = 9;
					Expect(ModNewspaperRageRegistry.TryGetFragileBody(TypeFragile, out fragVal, out recVal) && fragVal == 270 && recVal == 720, "NR38 TryGetFragileBody hit returns configured values");
					Expect(fragile.FragileBodyHealth == 270 && fragile.RecoveredBodyHealth == 720, "NR39 fragile fields carried on definition");
					int missFrag = 9, missRec = 9;
					Expect(!ModNewspaperRageRegistry.TryGetFragileBody(TypeNoMult, out missFrag, out missRec) && missFrag == 0 && missRec == 0, "NR40 TryGetFragileBody false when unset, zeroes values");
					Expect(!ModNewspaperRageRegistry.TryGetFragileBody(TypeMiss, out missFrag, out missRec), "NR41 TryGetFragileBody false for unregistered type");
				}
			}
			catch (Exception ex)
			{
				failed++;
				fails.Add("exception: " + ex);
			}
			finally
			{
				try { ModNewspaperRageRegistry.UnregisterByOwner(Owner); } catch { }
			}

			theReport.AppendLine("报纸暴怒配置 API 自检: " + (failed == 0 ? "通过" : "失败！") + " (" + passed + " passed, " + failed + " failed)" + (fails.Count == 0 ? string.Empty : " [failed: " + string.Join(", ", fails) + "]"));
			return failed == 0;
		}
	}
}

// ============================================================================
// 源文件：ModZombiePierceSelfTest.cs
// ============================================================================
namespace Lawn.Modding
{
	/// <summary>
	/// ModZombiePierceRegistry headless 自检：注册校验 / 归属归一化 / 优先级与同优后注册胜 /
	/// 同实例换 Id / 自定义僵尸类型 / owner 清理 / 注销，穿甲缝查询端 TryGetThreshold 的命中 / 缺省 / 未注册。
	/// 注意：本注册表与 其它 MOD 等共享，故断言一律使用独立测试僵尸类型
	/// （9971-9979，远离真实枚举值），不假设注册表为空、不断言 HasAny 为 false。
	/// 真实穿甲触发（护甲路由 armed 判定、铁桶连带打掉、溢出直入本体）由局内行为覆盖（headless 不演练完整 Zombie 更新流）。
	/// </summary>
	internal static class ModZombiePierceSelfTest
	{
		private const string Owner = "zombie_pierce_selftest";
		private const int TypeBasic = 9971;
		private const int TypePriority = 9972;
		private const int TypeSamePriority = 9973;
		private const int TypeReId = 9974;
		private const int TypeMiss = 9979;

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
				using (ModContext.Activate(new ModOwner(Owner, "ZombiePierceSelfTest", typeof(ModZombiePierceSelfTest).Assembly)))
				{
					// ---- 1) 注册校验 ----
					Expect(Throws<ArgumentNullException>(delegate { ModZombiePierceRegistry.Register(null); }), "PZ01 null override rejected");
					Expect(Throws<ArgumentException>(delegate { ModZombiePierceRegistry.Register(new ModZombiePierceOverride { ZombieType = TypeBasic, ThresholdDamage = 1100 }); }), "PZ02 empty Id rejected");
					Expect(Throws<ArgumentException>(delegate { ModZombiePierceRegistry.Register(new ModZombiePierceOverride { Id = ":local", ZombieType = TypeBasic, ThresholdDamage = 1100 }); }), "PZ03 leading-colon Id rejected");
					Expect(Throws<ArgumentException>(delegate { ModZombiePierceRegistry.Register(new ModZombiePierceOverride { Id = "owner:", ZombieType = TypeBasic, ThresholdDamage = 1100 }); }), "PZ04 trailing-colon Id rejected");
					Expect(Throws<ArgumentException>(delegate { ModZombiePierceRegistry.Register(new ModZombiePierceOverride { Id = "other_owner:local", ZombieType = TypeBasic, ThresholdDamage = 1100 }); }), "PZ05 other-owner Id rejected");
					Expect(Throws<ArgumentException>(delegate { ModZombiePierceRegistry.Register(new ModZombiePierceOverride { Id = "neg_type", ZombieType = -1, ThresholdDamage = 1100 }); }), "PZ06 negative ZombieType rejected");
					Expect(Throws<ArgumentException>(delegate { ModZombiePierceRegistry.Register(new ModZombiePierceOverride { Id = "zero_thresh", ZombieType = TypeBasic, ThresholdDamage = 0 }); }), "PZ07 zero ThresholdDamage rejected");
					Expect(Throws<ArgumentException>(delegate { ModZombiePierceRegistry.Register(new ModZombiePierceOverride { Id = "neg_thresh", ZombieType = TypeBasic, ThresholdDamage = -5 }); }), "PZ08 negative ThresholdDamage rejected");

					// ---- 2) 注册成功：Id 归一化 / OwnerId / IsActive / Name 缺省 ----
					ModZombiePierceOverride basic = ModZombiePierceRegistry.Register(new ModZombiePierceOverride { Id = "basic", ZombieType = TypeBasic, ThresholdDamage = 1100 });
					Expect(basic != null && basic.Id == Owner + ":basic", "PZ09 Id normalized to owner:local");
					Expect(basic.OwnerId == Owner && basic.IsActive, "PZ10 OwnerId set and IsActive");
					Expect(basic.Name == "basic", "PZ11 Name defaults to local Id");

					// ---- 3) 穿甲缝查询端：命中 ----
					int threshold;
					Expect(ModZombiePierceRegistry.TryGetThreshold(TypeBasic, out threshold) && threshold == 1100, "PZ12 TryGetThreshold hit returns configured threshold");
					Expect(ModZombiePierceRegistry.GetEffectiveOverride(TypeBasic) == basic, "PZ13 GetEffectiveOverride returns winning entry");

					// ---- 4) 未命中 ----
					int missThreshold = 123;
					Expect(!ModZombiePierceRegistry.TryGetThreshold(TypeMiss, out missThreshold) && missThreshold == 0, "PZ14 TryGetThreshold miss returns false and zeroes threshold");
					Expect(ModZombiePierceRegistry.GetEffectiveOverride(TypeMiss) == null, "PZ15 GetEffectiveOverride null for unregistered type");

					// ---- 5) 优先级仲裁：高优先级胜出 ----
					ModZombiePierceRegistry.Register(new ModZombiePierceOverride { Id = "low", ZombieType = TypePriority, ThresholdDamage = 100, Priority = 0 });
					ModZombiePierceOverride high = ModZombiePierceRegistry.Register(new ModZombiePierceOverride { Id = "high", ZombieType = TypePriority, ThresholdDamage = 200, Priority = 10 });
					Expect(ModZombiePierceRegistry.GetEffectiveOverride(TypePriority) == high, "PZ16 higher priority wins");
					Expect(ModZombiePierceRegistry.TryGetThreshold(TypePriority, out threshold) && threshold == 200, "PZ17 winning threshold from higher priority");

					// ---- 6) 同优先级后注册胜出 ----
					ModZombiePierceRegistry.Register(new ModZombiePierceOverride { Id = "first", ZombieType = TypeSamePriority, ThresholdDamage = 300, Priority = 5 });
					ModZombiePierceOverride second = ModZombiePierceRegistry.Register(new ModZombiePierceOverride { Id = "second", ZombieType = TypeSamePriority, ThresholdDamage = 400, Priority = 5 });
					Expect(ModZombiePierceRegistry.GetEffectiveOverride(TypeSamePriority) == second, "PZ18 same priority later registration wins");

					// ---- 7) 同实例换 Id 重注册：旧键移除、不重复 ----
					ModZombiePierceOverride reId = ModZombiePierceRegistry.Register(new ModZombiePierceOverride { Id = "reid_old", ZombieType = TypeReId, ThresholdDamage = 500 });
					reId.Id = "reid_new";
					ModZombiePierceRegistry.Register(reId);
					Expect(ModZombiePierceRegistry.GetOverride("reid_old") == null && ModZombiePierceRegistry.GetOverride("reid_new") == reId, "PZ19 same-instance re-Id removes old key");

					// ---- 8) GetOverride 本地 Id 补全 ----
					Expect(ModZombiePierceRegistry.GetOverride("basic") == basic, "PZ20 GetOverride completes local Id with caller owner");

					// ---- 9) GetOverrides 副本 ----
					List<ModZombiePierceOverride> all = ModZombiePierceRegistry.GetOverrides();
					bool hasBasic = false;
					foreach (ModZombiePierceOverride o in all) if (o == basic) hasBasic = true;
					Expect(hasBasic, "PZ21 GetOverrides copy contains registered entry");

					// ---- 10) 注销 ----
					Expect(ModZombiePierceRegistry.Unregister("basic"), "PZ22 Unregister by local Id returns true");
					Expect(ModZombiePierceRegistry.GetEffectiveOverride(TypeBasic) == null, "PZ23 entry gone after Unregister");

					// ---- 11) owner 清理（置末：会清空本 owner 全部条目） ----
					ModZombiePierceRegistry.Register(new ModZombiePierceOverride { Id = "extra", ZombieType = TypeBasic, ThresholdDamage = 600 });
					int removed = ModZombiePierceRegistry.UnregisterByOwner(Owner);
					Expect(removed >= 2 && ModZombiePierceRegistry.GetEffectiveOverride(TypePriority) == null, "PZ24 UnregisterByOwner clears all owner entries");
				}
			}
			catch (Exception ex)
			{
				failed++;
				fails.Add("exception: " + ex);
			}
			finally
			{
				try { ModZombiePierceRegistry.UnregisterByOwner(Owner); } catch { }
			}

			theReport.AppendLine("僵尸穿甲配置 API 自检: " + (failed == 0 ? "通过" : "失败！") + " (" + passed + " passed, " + failed + " failed)" + (fails.Count == 0 ? string.Empty : " [failed: " + string.Join(", ", fails) + "]"));
			return failed == 0;
		}
	}
}

// ============================================================================
// 源文件：ModArmorPrioritySelfTest.cs
// ============================================================================
namespace Lawn.Modding
{
	/// <summary>
	/// ModArmorPriorityRegistry headless 自检：注册校验 / 归属归一化 / 默认开关 / 优先级与同优后注册胜 /
	/// 同实例换 Id / 注销与 owner 清理 / 减速缝 IsChillBlocked、灰烬缝 IsAshInstantKillBlocked 与
	/// NormalizeAshFlags 的命中 / 关闭 / 非灰烬标志保留。
	/// 注意：本注册表与 其它 MOD 等共享，故不断言注册表为空、
	/// 仲裁用例用高于其它 owner 的优先级确保本自检胜出；清理断言只检查本 owner 的条目。
	/// 真实缝行为（完好盔命中不减速、灰烬管线顺序吸收）由局内行为覆盖（headless 不演练完整 Zombie/Plant 更新流）。
	/// </summary>
	internal static class ModArmorPrioritySelfTest
	{
		private const string Owner = "armor_priority_selftest";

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
				using (ModContext.Activate(new ModOwner(Owner, "ArmorPrioritySelfTest", typeof(ModArmorPrioritySelfTest).Assembly)))
				{
					// ---- 1) 注册校验 ----
					Expect(Throws<ArgumentNullException>(delegate { ModArmorPriorityRegistry.Register(null); }), "AP01 null override rejected");
					Expect(Throws<ArgumentException>(delegate { ModArmorPriorityRegistry.Register(new ModArmorPriorityOverride()); }), "AP02 empty Id rejected");
					Expect(Throws<ArgumentException>(delegate { ModArmorPriorityRegistry.Register(new ModArmorPriorityOverride { Id = ":local" }); }), "AP03 leading-colon Id rejected");
					Expect(Throws<ArgumentException>(delegate { ModArmorPriorityRegistry.Register(new ModArmorPriorityOverride { Id = "owner:" }); }), "AP04 trailing-colon Id rejected");
					Expect(Throws<ArgumentException>(delegate { ModArmorPriorityRegistry.Register(new ModArmorPriorityOverride { Id = "other_owner:local" }); }), "AP05 other-owner Id rejected");
					Expect(Throws<ArgumentException>(delegate { ModArmorPriorityRegistry.Register(new ModArmorPriorityOverride { Id = "a:b:c" }); }), "AP06 double-colon Id rejected");

					// ---- 2) 注册归一化 + 默认开关 ----
					ModArmorPriorityOverride def = ModArmorPriorityRegistry.Register(new ModArmorPriorityOverride
					{
						Id = "basic",
						Priority = 100
					});
					Expect(def.IsActive && def.OwnerId == Owner && def.Id == Owner + ":basic" && def.Name == "basic", "AP10 register normalizes id/owner/name, marks active");
					Expect(ModArmorPriorityRegistry.HasAny, "AP11 HasAny true after register");
					Expect(def.BlockChillThroughIntactArmor && def.ArmorBlocksAshInstantKill, "AP12 both switches default true");
					Expect(ReferenceEquals(ModArmorPriorityRegistry.GetOverride("basic"), def), "AP13 GetOverride local name");
					Expect(ReferenceEquals(ModArmorPriorityRegistry.GetOverride(Owner + ":basic"), def), "AP14 GetOverride full id");
					Expect(ModArmorPriorityRegistry.GetOverride("nonexistent_xyz") == null, "AP15 missing id returns null");
					Expect(ReferenceEquals(ModArmorPriorityRegistry.GetEffectiveOverride(), def), "AP16 GetEffectiveOverride returns single entry");

					// ---- 3) 查询端：减速缝 / 灰烬缝 ----
					Expect(ModArmorPriorityRegistry.IsChillBlocked(), "AP20 IsChillBlocked true with default switch");
					Expect(ModArmorPriorityRegistry.IsAshInstantKillBlocked(), "AP21 IsAshInstantKillBlocked true with default switch");
					Expect(ModArmorPriorityRegistry.NormalizeAshFlags(18U) == 16U, "AP22 NormalizeAshFlags strips bit1 from 18U -> 16U");
					Expect(ModArmorPriorityRegistry.NormalizeAshFlags(0U) == 0U, "AP23 NormalizeAshFlags keeps 0");
					Expect(ModArmorPriorityRegistry.NormalizeAshFlags(4U) == 4U, "AP24 NormalizeAshFlags keeps non-ash flags");
					Expect(ModArmorPriorityRegistry.NormalizeAshFlags(16U) == 16U, "AP25 NormalizeAshFlags keeps ash-only flags");

					// ---- 4) 优先级仲裁（使用更高优先级确保本自检胜出）+ 开关关闭语义 ----
					ModArmorPriorityRegistry.Register(new ModArmorPriorityOverride { Id = "low", Priority = 50 });
					ModArmorPriorityOverride high = ModArmorPriorityRegistry.Register(new ModArmorPriorityOverride { Id = "high", Priority = 200, BlockChillThroughIntactArmor = false });
					Expect(ReferenceEquals(ModArmorPriorityRegistry.GetEffectiveOverride(), high), "AP30 higher priority wins");
					Expect(!ModArmorPriorityRegistry.IsChillBlocked(), "AP31 winner chill switch false -> IsChillBlocked false");
					Expect(ModArmorPriorityRegistry.IsAshInstantKillBlocked(), "AP32 winner ash switch default true -> still blocked");
					Expect(ModArmorPriorityRegistry.NormalizeAshFlags(18U) == 16U, "AP33 winner ash on -> flags normalized");
					ModArmorPriorityOverride high2 = ModArmorPriorityRegistry.Register(new ModArmorPriorityOverride { Id = "high2", Priority = 200, ArmorBlocksAshInstantKill = false });
					Expect(ReferenceEquals(ModArmorPriorityRegistry.GetEffectiveOverride(), high2), "AP34 same priority later registration wins");
					Expect(!ModArmorPriorityRegistry.IsAshInstantKillBlocked(), "AP35 winner ash switch false -> not blocked");
					Expect(ModArmorPriorityRegistry.NormalizeAshFlags(18U) == 18U, "AP36 winner ash off -> flags untouched");

					// ---- 5) 同实例换 Id（旧键移除） ----
					ModArmorPriorityOverride reId = new ModArmorPriorityOverride { Id = "reid_a", Priority = 10 };
					ModArmorPriorityRegistry.Register(reId);
					reId.Id = "reid_b";
					ModArmorPriorityRegistry.Register(reId);
					Expect(ModArmorPriorityRegistry.GetOverride("reid_a") == null && ReferenceEquals(ModArmorPriorityRegistry.GetOverride("reid_b"), reId), "AP40 same instance re-Id removes old key");

					// ---- 6) 注销与 owner 清理 ----
					Expect(ModArmorPriorityRegistry.Unregister("low"), "AP50 Unregister by local id");
					Expect(!ModArmorPriorityRegistry.Unregister("low"), "AP51 Unregister missing id returns false");
					Expect(ModArmorPriorityRegistry.GetOverride("high2") != null, "AP52 other overrides untouched");
					int removed = ModArmorPriorityRegistry.UnregisterByOwner(Owner);
					Expect(removed >= 4, "AP53 UnregisterByOwner removes all owner entries");
					int leftForOwner = 0;
					foreach (ModArmorPriorityOverride d in ModArmorPriorityRegistry.GetOverrides()) if (d.OwnerId == Owner) leftForOwner++;
					Expect(leftForOwner == 0, "AP54 no owner entries left after cleanup");
				}
			}
			catch (Exception ex)
			{
				failed++;
				fails.Add("exception: " + ex);
			}
			finally
			{
				try { ModArmorPriorityRegistry.UnregisterByOwner(Owner); } catch { }
			}

			theReport.AppendLine("防具优先判定 API 自检: " + (failed == 0 ? "通过" : "失败！") + " (" + passed + " passed, " + failed + " failed)" + (fails.Count == 0 ? string.Empty : " [failed: " + string.Join(", ", fails) + "]"));
			return failed == 0;
		}
	}
}

// ============================================================================
// 源文件：ModZombieCharmSelfTest.cs
// ============================================================================
namespace Lawn.Modding
{
	/// <summary>
	/// ModZombieCharmRegistry headless 自检：注册校验 / 归属归一化 / 局部与全局匹配、特化优先 /
	/// 优先级与同优后注册胜 / 同实例换 Id / 注销、UnregisterByOwner 与 owner 隔离 /
	/// ApplyOnCharm 对 headless Zombie 的加血+回满、清减速（不清冰 Trap）、缩放与上限、全局回退。
	/// 注意：本注册表为新增全局共享注册表；自检用独立测试僵尸类型 9981-9990 与高优先级（100+），
	/// 计数/清理断言按本 owner 与专用 other owner 隔离（不假设注册表为空）；若存在其它 MOD 的全局条目，
	/// "空注册表无操作"类断言自动跳过，避免与共存 MOD（如 pvz95）互相污染。
	/// StartMindControlled 依赖 mApp/mBoard，headless 不演练其 seam；ApplyOnCharm 直接调用覆盖效果端。
	/// </summary>
	internal static class ModZombieCharmSelfTest
	{
		private const string Owner = "zombie_charm_selftest";
		private const string OtherOwner = "zombie_charm_other";

		private static bool Throws<T>(Action theAction) where T : Exception
		{
			try { theAction(); return false; }
			catch (T) { return true; }
			catch { return false; }
		}

		private static int CountOwner(string theOwner)
		{
			int count = 0;
			foreach (ModZombieCharmOverride d in ModZombieCharmRegistry.GetOverrides()) if (d.OwnerId == theOwner) count++;
			return count;
		}

		private static Zombie HeadlessZombie(int theType, int theBodyMax, int theBody, int theHelmMax, int theHelm, int theShieldMax, int theShield, int theFlyingMax, int theFlying, int theChilled, int theIceTrap, float theScale)
		{
			Zombie z = (Zombie)FormatterServices.GetUninitializedObject(typeof(Zombie));
			z.mZombieType = (ZombieType)theType;
			z.mBodyMaxHealth = theBodyMax;
			z.mBodyHealth = theBody;
			z.mHelmMaxHealth = theHelmMax;
			z.mHelmHealth = theHelm;
			z.mShieldMaxHealth = theShieldMax;
			z.mShieldHealth = theShield;
			z.mFlyingMaxHealth = theFlyingMax;
			z.mFlyingHealth = theFlying;
			z.mChilledCounter = theChilled;
			z.mIceTrapCounter = theIceTrap;
			z.mScaleZombie = theScale;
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
				using (ModContext.Activate(new ModOwner(Owner, "ZombieCharmSelfTest", typeof(ModZombieCharmSelfTest).Assembly)))
				{
					int totalBeforeRejected = ModZombieCharmRegistry.GetOverrides().Count;
					bool hasAnyBeforeRejected = ModZombieCharmRegistry.HasAny;
					// ---- 1) 注册校验 ----
					Expect(Throws<ArgumentNullException>(delegate { ModZombieCharmRegistry.Register(null); }), "CH01 null override rejected");
					Expect(Throws<ArgumentException>(delegate { ModZombieCharmRegistry.Register(new ModZombieCharmOverride()); }), "CH02 missing Id rejected");
					Expect(Throws<ArgumentException>(delegate { ModZombieCharmRegistry.Register(new ModZombieCharmOverride { Id = ":local", ClearChill = true }); })
						&& Throws<ArgumentException>(delegate { ModZombieCharmRegistry.Register(new ModZombieCharmOverride { Id = Owner + ":", ClearChill = true }); })
						&& Throws<ArgumentException>(delegate { ModZombieCharmRegistry.Register(new ModZombieCharmOverride { Id = "a:b:c", ClearChill = true }); }), "CH03 malformed Id rejected (leading/trailing/double colon)");
					Expect(Throws<ArgumentException>(delegate { ModZombieCharmRegistry.Register(new ModZombieCharmOverride { Id = "other:stolen", ClearChill = true }); }), "CH04 foreign owner prefix rejected");
					Expect(Throws<ArgumentException>(delegate { ModZombieCharmRegistry.Register(new ModZombieCharmOverride { Id = "bad", ZombieType = -2, ClearChill = true }); })
						&& Throws<ArgumentException>(delegate { ModZombieCharmRegistry.Register(new ModZombieCharmOverride { Id = "bad", ZombieType = -100, ClearChill = true }); }), "CH05 ZombieType < -1 rejected (-1 is the global sentinel)");
					Expect(Throws<ArgumentException>(delegate { ModZombieCharmRegistry.Register(new ModZombieCharmOverride { Id = "bad", BodyHealthBonus = -1, HealToFull = true }); })
						&& Throws<ArgumentException>(delegate { ModZombieCharmRegistry.Register(new ModZombieCharmOverride { Id = "bad", HelmHealthBonus = -1, HealToFull = true }); })
						&& Throws<ArgumentException>(delegate { ModZombieCharmRegistry.Register(new ModZombieCharmOverride { Id = "bad", ShieldHealthBonus = -1, HealToFull = true }); })
						&& Throws<ArgumentException>(delegate { ModZombieCharmRegistry.Register(new ModZombieCharmOverride { Id = "bad", FlyingHealthBonus = -1, HealToFull = true }); }), "CH06 negative health bonus fields rejected");
					Expect(Throws<ArgumentException>(delegate { ModZombieCharmRegistry.Register(new ModZombieCharmOverride { Id = "bad", ScaleMultiplier = 0f }); })
						&& Throws<ArgumentException>(delegate { ModZombieCharmRegistry.Register(new ModZombieCharmOverride { Id = "bad", ScaleMultiplier = -1f }); })
						&& Throws<ArgumentException>(delegate { ModZombieCharmRegistry.Register(new ModZombieCharmOverride { Id = "bad", ScaleMultiplier = float.NaN }); })
						&& Throws<ArgumentException>(delegate { ModZombieCharmRegistry.Register(new ModZombieCharmOverride { Id = "bad", ScaleMultiplier = float.PositiveInfinity }); })
						&& Throws<ArgumentException>(delegate { ModZombieCharmRegistry.Register(new ModZombieCharmOverride { Id = "bad", ScaleMultiplier = 10.5f }); }), "CH07 invalid ScaleMultiplier rejected (0/negative/NaN/Infinity/>10)");
					Expect(Throws<ArgumentException>(delegate { ModZombieCharmRegistry.Register(new ModZombieCharmOverride { Id = "no_effect" }); })
						&& Throws<ArgumentException>(delegate { ModZombieCharmRegistry.Register(new ModZombieCharmOverride { Id = "no_effect", Name = "无效果", ZombieType = 9981 }); }), "CH08 no effective effect rejected");
					Expect(CountOwner(Owner) == 0 && ModZombieCharmRegistry.GetOverrides().Count == totalBeforeRejected && ModZombieCharmRegistry.HasAny == hasAnyBeforeRejected, "CH09 rejected registrations leave registry unchanged");

					// ---- 2) 注册归一化与查询、特化桶优先级 ----
					ModZombieCharmOverride specLow = ModZombieCharmRegistry.Register(new ModZombieCharmOverride { Id = "spec_low", ZombieType = 9981, Priority = 100, BodyHealthBonus = 50 });
					Expect(specLow.IsActive && specLow.OwnerId == Owner && specLow.Id == Owner + ":spec_low" && specLow.Name == "spec_low" && ModZombieCharmRegistry.HasAny, "CH10 register normalizes id/owner/name, marks active and sets HasAny");
					Expect(ReferenceEquals(ModZombieCharmRegistry.GetOverride("spec_low"), specLow)
						&& ReferenceEquals(ModZombieCharmRegistry.GetOverride(Owner + ":spec_low"), specLow)
						&& ModZombieCharmRegistry.GetOverride("nonexistent_xyz") == null, "CH11 GetOverride local name / full id / missing");
					Expect(ReferenceEquals(ModZombieCharmRegistry.GetEffectiveOverride(9981), specLow)
						&& !ReferenceEquals(ModZombieCharmRegistry.GetEffectiveOverride(9982), specLow), "CH12 effective override for specific type; unmatched type is not this specific entry");
					Expect(CountOwner(Owner) == 1, "CH13 GetOverrides lists active own entries");
					ModZombieCharmOverride specHigh = ModZombieCharmRegistry.Register(new ModZombieCharmOverride
					{
						Id = "spec_high", ZombieType = 9981, Priority = 200,
						BodyHealthBonus = 200, HelmHealthBonus = 200, ShieldHealthBonus = 200, FlyingHealthBonus = 200,
						HealToFull = true, ClearChill = true, ScaleMultiplier = 1.3f
					});
					Expect(ReferenceEquals(ModZombieCharmRegistry.GetEffectiveOverride(9981), specHigh) && specLow.IsActive, "CH14 higher priority wins within specific bucket (loser stays active)");
					ModZombieCharmOverride specHigh2 = ModZombieCharmRegistry.Register(new ModZombieCharmOverride { Id = "spec_high", ZombieType = 9981, Priority = 200, BodyHealthBonus = 300 });
					Expect(ReferenceEquals(ModZombieCharmRegistry.GetEffectiveOverride(9981), specHigh2), "CH15 same priority later registration wins");
					Expect(!specHigh.IsActive && specHigh2.IsActive, "CH16 same-Id replacement marks old definition inactive, new one active");
					ModZombieCharmOverride type2 = ModZombieCharmRegistry.Register(new ModZombieCharmOverride { Id = "type2", ZombieType = 9982, Priority = 50, ClearChill = true });
					Expect(ReferenceEquals(ModZombieCharmRegistry.GetEffectiveOverride(9982), type2) && ReferenceEquals(ModZombieCharmRegistry.GetEffectiveOverride(9981), specHigh2), "CH17 entries bucket independently per zombie type");

					// ---- 3) 全局桶与特化优先 ----
					ModZombieCharmOverride globalHi = ModZombieCharmRegistry.Register(new ModZombieCharmOverride { Id = "global_hi", ZombieType = -1, Priority = 900, ClearChill = true, HealToFull = true });
					Expect(globalHi.OwnerId == Owner && globalHi.Id == Owner + ":global_hi" && ReferenceEquals(ModZombieCharmRegistry.GetEffectiveOverride(-1), globalHi), "CH20 global (-1) entry normalizes and is effective for -1 query");
					Expect(ReferenceEquals(ModZombieCharmRegistry.GetEffectiveOverride(9983), globalHi) && ReferenceEquals(ModZombieCharmRegistry.GetEffectiveOverride(9984), globalHi), "CH21 global entry is the fallback for types without a specific entry");
					Expect(ReferenceEquals(ModZombieCharmRegistry.GetEffectiveOverride(9981), specHigh2) && ReferenceEquals(ModZombieCharmRegistry.GetEffectiveOverride(9982), type2), "CH22 specific entry beats a higher-priority global entry");
					ModZombieCharmRegistry.Register(new ModZombieCharmOverride { Id = "global_lo", Priority = 100, HealToFull = true });
					Expect(ReferenceEquals(ModZombieCharmRegistry.GetEffectiveOverride(9983), globalHi), "CH23 higher priority wins within global bucket");
					ModZombieCharmOverride globalSame = ModZombieCharmRegistry.Register(new ModZombieCharmOverride { Id = "global_same", Priority = 900, ClearChill = true });
					Expect(ReferenceEquals(ModZombieCharmRegistry.GetEffectiveOverride(9983), globalSame), "CH24 same priority later registration wins within global bucket");
					Expect(CountOwner(Owner) == 6, "CH25 GetOverrides lists all active own entries (specific x3 + global x3)");

					// ---- 4) 同实例换 Id ----
					ModZombieCharmOverride moved = new ModZombieCharmOverride { Id = "mv_a", ZombieType = 9984, Priority = 50, BodyHealthBonus = 7 };
					ModZombieCharmRegistry.Register(moved);
					moved.Id = "mv_b";
					ModZombieCharmRegistry.Register(moved);
					Expect(ModZombieCharmRegistry.GetOverride("mv_a") == null && ReferenceEquals(ModZombieCharmRegistry.GetOverride("mv_b"), moved), "CH30 same-instance Id change removes the old key");
					Expect(ReferenceEquals(ModZombieCharmRegistry.GetEffectiveOverride(9984), moved) && CountOwner(Owner) == 7, "CH31 moved instance is effective for its type and only one entry remains");

					// ---- 5) 注销与 owner 隔离 ----
					ModZombieCharmOverride foreign;
					using (ModContext.Activate(new ModOwner(OtherOwner, "OtherCharmOwner", typeof(ModZombieCharmSelfTest).Assembly)))
					{
						foreign = ModZombieCharmRegistry.Register(new ModZombieCharmOverride { Id = "foreign", ZombieType = 9971, BodyHealthBonus = 1 });
					}
					Expect(foreign.OwnerId == OtherOwner && foreign.Id == OtherOwner + ":foreign", "CH40 other owner entry normalizes under its own owner");
					Expect(!ModZombieCharmRegistry.Unregister("foreign") && ReferenceEquals(ModZombieCharmRegistry.GetOverride(OtherOwner + ":foreign"), foreign), "CH41 Unregister local name resolves only under caller owner, cannot reach another owner's entry");
					Expect(!ModZombieCharmRegistry.Unregister(OtherOwner + ":foreign") && ReferenceEquals(ModZombieCharmRegistry.GetOverride(OtherOwner + ":foreign"), foreign), "CH42 Unregister explicit foreign full id rejected by owner check");
					Expect(ModZombieCharmRegistry.Unregister("spec_low") && !ModZombieCharmRegistry.Unregister("spec_low"), "CH43 Unregister by local id returns true once, false when missing");
					Expect(ModZombieCharmRegistry.GetOverride("type2") != null && ModZombieCharmRegistry.GetOverride(OtherOwner + ":foreign") != null, "CH44 Unregister leaves other entries untouched");
					int removed = ModZombieCharmRegistry.UnregisterByOwner(Owner);
					int leftForOwner = 0;
					foreach (ModZombieCharmOverride d in ModZombieCharmRegistry.GetOverrides()) if (d.OwnerId == Owner) leftForOwner++;
					Expect(removed == 6 && leftForOwner == 0, "CH45 UnregisterByOwner removes all own entries (6) and leaves none for the owner");
					Expect(ReferenceEquals(ModZombieCharmRegistry.GetOverride(OtherOwner + ":foreign"), foreign) && ModZombieCharmRegistry.HasAny, "CH46 UnregisterByOwner keeps other owner's entry and HasAny stays true");
					Expect(ModZombieCharmRegistry.UnregisterByOwner("no_such_owner_xyz") == 0 && ModZombieCharmRegistry.UnregisterByOwner(null) == 0, "CH47 unknown/null owner cleanup returns 0");
					Expect(ModZombieCharmRegistry.UnregisterByOwner(OtherOwner) == 1 && ModZombieCharmRegistry.GetOverride(OtherOwner + ":foreign") == null && ModZombieCharmRegistry.HasAny == (ModZombieCharmRegistry.GetOverrides().Count > 0), "CH48 cleanup of other owner removes its entry and HasAny tracks remaining entries");

					// ---- 6) ApplyOnCharm（headless Zombie：mApp/mBoard 为 null、mScaleZombie 可先置 0） ----
					ModZombieCharmRegistry.ApplyOnCharm(null);
					bool emptyNoOp = true;
					if (ModZombieCharmRegistry.GetOverrides().Count == 0)
					{
						Zombie untouched = HeadlessZombie(9990, 270, 123, 0, 0, 0, 0, 0, 0, 45, 11, 1f);
						ModZombieCharmRegistry.ApplyOnCharm(untouched);
						emptyNoOp = untouched.mBodyHealth == 123 && untouched.mBodyMaxHealth == 270 && untouched.mChilledCounter == 45 && untouched.mIceTrapCounter == 11 && untouched.mScaleZombie == 1f && untouched.mHelmMaxHealth == 0;
					}
					Expect(emptyNoOp, "CH50 null zombie is safe; empty registry is a no-op when no foreign entries exist");

					ModZombieCharmRegistry.Register(new ModZombieCharmOverride
					{
						Id = "apply_full", ZombieType = 9985, Priority = 100,
						BodyHealthBonus = 200, HelmHealthBonus = 200, ShieldHealthBonus = 200, FlyingHealthBonus = 200,
						HealToFull = true, ClearChill = true, ScaleMultiplier = 1.3f
					});
					Zombie z = HeadlessZombie(9985, 270, 100, 1400, 500, 0, 0, 20, 5, 77, 33, 1f);
					ModZombieCharmRegistry.ApplyOnCharm(z);
					Expect(z.mBodyMaxHealth == 470 && z.mBodyHealth == 470, "CH51 body pool: +200 max & health then HealToFull");
					Expect(z.mHelmMaxHealth == 1600 && z.mHelmHealth == 1600, "CH52 helm pool: +200 max & health then HealToFull");
					Expect(z.mShieldMaxHealth == 0 && z.mShieldHealth == 0, "CH53 absent shield pool (0/0) is neither created nor healed");
					Expect(z.mFlyingMaxHealth == 220 && z.mFlyingHealth == 220, "CH54 flying pool: +200 max & health then HealToFull");
					Expect(z.mChilledCounter == 0 && z.mIceTrapCounter == 33, "CH55 ClearChill clears mChilledCounter only, keeps IceTrap");
					Expect(Math.Abs(z.mScaleZombie - 1.3f) < 0.0001f, "CH56 ScaleMultiplier multiplies current mScaleZombie (1 x 1.3)");

					// 6b) 仅 ClearChill：不改血量/缩放；headless 无 mApp/mBoard 时安全清零减速
					ModZombieCharmRegistry.Register(new ModZombieCharmOverride { Id = "apply_chill", ZombieType = 9986, Priority = 100, ClearChill = true });
					Zombie chill = HeadlessZombie(9986, 270, 120, 0, 0, 0, 0, 0, 0, 50, 0, 1f);
					ModZombieCharmRegistry.ApplyOnCharm(chill);
					Expect(chill.mChilledCounter == 0 && chill.mBodyHealth == 120 && chill.mBodyMaxHealth == 270, "CH57 ClearChill-only clears chill without changing health pools");
					Expect(chill.mScaleZombie == 1f, "CH58 ClearChill-only leaves scale untouched");
					Zombie chillZero = HeadlessZombie(9986, 270, 270, 0, 0, 0, 0, 0, 0, 0, 0, 1f);
					ModZombieCharmRegistry.ApplyOnCharm(chillZero);
					Expect(chillZero.mChilledCounter == 0 && chillZero.mBodyHealth == 270, "CH59 ClearChill with zero counter is a no-op");

					// 6c) 仅缩放：mScaleZombie=0（未初始化/headless）按 1f 基准；结果上限 10f
					ModZombieCharmRegistry.Register(new ModZombieCharmOverride { Id = "apply_scale", ZombieType = 9987, Priority = 100, ScaleMultiplier = 2f });
					Zombie scaleZero = HeadlessZombie(9987, 270, 270, 0, 0, 0, 0, 0, 0, 0, 0, 0f);
					ModZombieCharmRegistry.ApplyOnCharm(scaleZero);
					Expect(scaleZero.mScaleZombie == 2f, "CH60 zero mScaleZombie treated as 1f base (0 -> 2)");
					Zombie scaleCap = HeadlessZombie(9987, 270, 270, 0, 0, 0, 0, 0, 0, 0, 0, 6f);
					ModZombieCharmRegistry.ApplyOnCharm(scaleCap);
					Expect(scaleCap.mScaleZombie == 10f, "CH61 scaled result capped at 10f (6 x 2 -> 10)");

					// 6d) 仅 HealToFull：加血项为 0 时仍回满现存池、不创建缺失池
					ModZombieCharmRegistry.Register(new ModZombieCharmOverride { Id = "apply_heal", ZombieType = 9988, Priority = 100, HealToFull = true });
					Zombie heal = HeadlessZombie(9988, 270, 10, 1400, 100, 0, 0, 0, 0, 0, 0, 1f);
					ModZombieCharmRegistry.ApplyOnCharm(heal);
					Expect(heal.mBodyHealth == 270 && heal.mHelmHealth == 1400 && heal.mShieldMaxHealth == 0 && heal.mShieldHealth == 0 && heal.mFlyingHealth == 0, "CH62 HealToFull-only fills existing pools without bonuses or creating absent pools");
					Expect(heal.mScaleZombie == 1f, "CH63 HealToFull-only leaves scale untouched");

					// 6e) 全局回退与特化优先（全局优先级更高时仍由特化条目生效）
					ModZombieCharmRegistry.Register(new ModZombieCharmOverride { Id = "apply_global_hi", ZombieType = -1, Priority = 500, BodyHealthBonus = 999 });
					Zombie globalZ = HeadlessZombie(9989, 270, 200, 0, 0, 0, 0, 0, 0, 0, 0, 1f);
					ModZombieCharmRegistry.ApplyOnCharm(globalZ);
					Expect(globalZ.mBodyMaxHealth == 1269 && globalZ.mBodyHealth == 1199, "CH64 global entry applies to an unmatched type (+999 bonus, no heal)");
					Zombie specificZ = HeadlessZombie(9985, 270, 100, 1400, 1400, 0, 0, 0, 0, 0, 0, 1f);
					ModZombieCharmRegistry.ApplyOnCharm(specificZ);
					Expect(specificZ.mBodyMaxHealth == 470 && specificZ.mBodyHealth == 470 && specificZ.mHelmMaxHealth == 1600, "CH65 specific entry wins in ApplyOnCharm over a higher-priority global entry");

					// 6f) 最终清理：Apply 条目全部移除后效果不再生效
					int applyRemoved = ModZombieCharmRegistry.UnregisterByOwner(Owner);
					Expect(applyRemoved == 5 && CountOwner(Owner) == 0 && ModZombieCharmRegistry.HasAny == (ModZombieCharmRegistry.GetOverrides().Count > 0), "CH66 UnregisterByOwner removes all own apply entries (5)");
					Zombie afterCleanup = HeadlessZombie(9985, 270, 100, 1400, 500, 0, 0, 20, 5, 77, 33, 1f);
					ModZombieCharmRegistry.ApplyOnCharm(afterCleanup);
					bool cleanupNoOp = true;
					if (ModZombieCharmRegistry.GetOverrides().Count == 0)
						cleanupNoOp = afterCleanup.mBodyMaxHealth == 270 && afterCleanup.mBodyHealth == 100 && afterCleanup.mChilledCounter == 77 && afterCleanup.mScaleZombie == 1f;
					else
						cleanupNoOp = CountOwner(Owner) == 0;
					Expect(cleanupNoOp, "CH67 ApplyOnCharm after cleanup is a no-op when no foreign entries exist; otherwise own entries are gone");
				}
			}
			catch (Exception ex)
			{
				failed++;
				fails.Add("exception: " + ex);
			}
			finally
			{
				try { ModZombieCharmRegistry.UnregisterByOwner(Owner); } catch { }
				try { ModZombieCharmRegistry.UnregisterByOwner(OtherOwner); } catch { }
			}

			theReport.AppendLine("僵尸魅惑强化 API 自检: " + (failed == 0 ? "通过" : "失败！") + " (" + passed + " passed, " + failed + " failed)" + (fails.Count == 0 ? string.Empty : " [failed: " + string.Join(", ", fails) + "]"));
			return failed == 0;
		}
	}
}
