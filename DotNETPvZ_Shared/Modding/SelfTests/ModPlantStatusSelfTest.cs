using System;
using System.Runtime.CompilerServices;
using System.Runtime.Serialization;
using System.Text;
using System.Linq;
using Lawn;
using Sexy;
using Sexy.TodLib;

namespace Lawn.Modding
{
	/// <summary>植物状态 API 引擎自检：覆盖双实体目标过滤、DoT/治疗/减伤、作用速率、事件、着色幂等还原、死亡兜底、owner 清理与视图透传。</summary>
	internal static class ModPlantStatusSelfTest
	{
		// 默认使用没有挂载形态着色/行为的原版向日葵，避免已加载示例 MOD 给豌豆射手挂形态后污染纯状态着色断言。
		private static Plant NewPlant(int health, int maxHealth, int seedType = (int)SeedType.SEED_SUNFLOWER)
		{
			Plant p = (Plant)FormatterServices.GetUninitializedObject(typeof(Plant));
			p.mDead = false;
			p.mPlantHealth = health;
			p.mPlantMaxHealth = maxHealth;
			p.mSeedType = (SeedType)seedType;
			p.mModFormIndex = 0;
			p.mRow = 0;
			p.mPlantCol = 0;
			return p;
		}

		private static Zombie NewZombie()
		{
			Zombie z = (Zombie)FormatterServices.GetUninitializedObject(typeof(Zombie));
			z.mDead = false;
			z.mBodyHealth = 300;
			z.mBodyMaxHealth = 300;
			return z;
		}

		internal static bool Run(StringBuilder theReport)
		{
			int passed = 0, failed = 0;
			string failDetail = null;
			Action<bool, string> expect = (ok, name) => { if (ok) passed++; else { failed++; failDetail = (failDetail == null ? string.Empty : failDetail + ", ") + name; } };
			const string owner = "plant_status_selftest";
			int appliedEvents = 0, expiredEvents = 0, removedEvents = 0;
			Action<object, string, int, object> onApplied = (e, id, stacks, source) => { appliedEvents++; };
			Action<object, string> onExpired = (e, id) => { expiredEvents++; };
			Action<object, string> onRemoved = (e, id) => { removedEvents++; };
			Action<object, string, int, object> onThrow = (e, id, stacks, source) => { throw new InvalidOperationException("selftest subscriber"); };
			int afterThrowEvents = 0;
			Action<object, string, int, object> onAfterThrow = (e, id, stacks, source) => { afterThrowEvents++; };
			ModStatusEvents.StatusApplied += onApplied;
			ModStatusEvents.StatusExpired += onExpired;
			ModStatusEvents.StatusRemoved += onRemoved;
			ModStatusEvents.StatusApplied += onThrow;
			ModStatusEvents.StatusApplied += onAfterThrow;
			try
			{
				using (ModContext.Activate(new ModOwner(owner, "PlantStatusSelfTest", typeof(ModPlantStatusSelfTest).Assembly)))
				{
					// 注册校验
					bool badHeal = false, badRed = false, badPolarity = false;
					try { ModStatusRegistry.RegisterStatus(new ModStatusDefinition { Id = "bad_heal", HealPerTick = -1 }); } catch (ArgumentException) { badHeal = true; }
					try { ModStatusRegistry.RegisterStatus(new ModStatusDefinition { Id = "bad_red", DamageReduction = 1.5f }); } catch (ArgumentException) { badRed = true; }
					try { ModStatusRegistry.RegisterStatus(new ModStatusDefinition { Id = "bad_polarity", Polarity = (ModStatusPolarity)99 }); } catch (ArgumentException) { badPolarity = true; }
					expect(badHeal && badRed && badPolarity, "registration validation");
					ModStatusDefinition dot = ModStatusRegistry.RegisterStatus(new ModStatusDefinition { Id = "plant_dot", Name = "Plant DoT", TargetEntity = ModStatusTarget.Plant, DurationTicks = 5, DamagePerTick = 10, TickIntervalTicks = 2, TintR = 200, TintG = 150, TintB = 100 });
					expect(dot.TickIntervalTicks == 2 && dot.TargetEntity == ModStatusTarget.Plant && dot.Polarity == ModStatusPolarity.Neutral && !dot.IsBuff && !dot.IsDebuff, "registration tick interval + default Neutral polarity");
					ModStatusDefinition buffProbe = ModStatusRegistry.RegisterStatus(new ModStatusDefinition { Id = "plant_buff_probe", Name = "增益探针", TargetEntity = ModStatusTarget.Plant, DurationTicks = 10, HealPerTick = 1, TickIntervalTicks = 5, Polarity = ModStatusPolarity.Buff });
					ModStatusDefinition debuffProbe = ModStatusRegistry.RegisterStatus(new ModStatusDefinition { Id = "plant_debuff_probe", Name = "负面探针", TargetEntity = ModStatusTarget.Plant, DurationTicks = 10, DamagePerTick = 1, TickIntervalTicks = 5, Polarity = ModStatusPolarity.Debuff });
					ModStatusDefinition builtInPlantChill = ModStatusRegistry.GetStatusDefinition(ModStatusRegistry.PlantChillStatusId);
					ModStatusDefinition builtInPlantButter = ModStatusRegistry.GetStatusDefinition(ModStatusRegistry.PlantButterStatusId);
					ModStatusDefinition builtInZombieChill = ModStatusRegistry.GetStatusDefinition(ModStatusRegistry.ZombieChillStatusId);
					ModStatusDefinition builtInZombieButter = ModStatusRegistry.GetStatusDefinition(ModStatusRegistry.ZombieButterStatusId);
					ModStatusDefinition builtInZombieFreeze = ModStatusRegistry.GetStatusDefinition(ModStatusRegistry.ZombieFreezeStatusId);
					expect(buffProbe.IsBuff && !buffProbe.IsDebuff && debuffProbe.IsDebuff && !debuffProbe.IsBuff
						&& builtInPlantChill != null && builtInPlantChill.IsDebuff && builtInPlantChill.TargetEntity == ModStatusTarget.Plant
						&& builtInPlantButter != null && builtInPlantButter.IsDebuff && builtInPlantButter.TargetEntity == ModStatusTarget.Plant
						&& builtInZombieChill != null && builtInZombieChill.IsDebuff && builtInZombieChill.TargetEntity == ModStatusTarget.Zombie
						&& builtInZombieButter != null && builtInZombieButter.IsDebuff && builtInZombieButter.TargetEntity == ModStatusTarget.Zombie
						&& builtInZombieFreeze != null && builtInZombieFreeze.IsDebuff && builtInZombieFreeze.TargetEntity == ModStatusTarget.Zombie,
						"explicit Buff/Debuff polarity + Neutral default; plant native chill/butter and zombie native chill/butter/freeze are built-in Debuffs");

					// DoT + 事件 + 到期 + 着色幂等
					Plant p = NewPlant(300, 300);
					appliedEvents = expiredEvents = 0;
					expect(ModStatusRegistry.ApplyStatus(p, "plant_dot"), "plant DoT apply");
					expect(ModStatusRegistry.HasStatus(p, "plant_dot") && ModStatusRegistry.GetStatusStacks(p, "plant_dot") == 1 && ModStatusRegistry.GetStatusRemainingTicks(p, "plant_dot") == 5, "plant status queries");
					expect(appliedEvents == 1 && afterThrowEvents == 1, "StatusApplied / subscriber exception isolation");
					Reanimation body = (Reanimation)FormatterServices.GetUninitializedObject(typeof(Reanimation));
					body.mColorOverride = new SexyColor(255, 255, 255);
					for (int i = 0; i < 5; i++)
					{
						int n = ModStatusRegistry.BeforePlantUpdate(p);
						bool changed = ModStatusRegistry.ApplyPlantStatusTint(p, body);
						if (i == 0) expect(n == 1 && changed && body.mColorOverride.mRed == 200 && body.mColorOverride.mGreen == 150 && body.mColorOverride.mBlue == 100, "plant tick/tint first");
						if (i == 1) expect(changed == false && body.mColorOverride.mRed == 200, "plant tint idempotent");
					}
					expect(p.mPlantHealth == 280 && expiredEvents == 1 && !ModStatusRegistry.HasStatus(p, "plant_dot"), "plant DoT 2 ticks + expiry event");
					expect(body.mColorOverride.mRed == 255 && body.mColorOverride.mGreen == 255 && body.mColorOverride.mBlue == 255, "plant tint restore white on expiry frame");
					expect(!ModStatusRegistry.ApplyPlantStatusTint(p, body), "plant tint restored no write");
					expect(ModStatusRegistry.BeforePlantUpdate(NewPlant(100, 100)) == 1, "no runtime fast path");

					// 叠层模式（DoT 植物侧抽样）
					ModStatusRegistry.RegisterStatus(new ModStatusDefinition { Id = "stack_dot", TargetEntity = ModStatusTarget.Plant, DurationTicks = 10, MaxStacks = 3, StackMode = ModStatusStackMode.Stack, DamagePerTick = 3, TickIntervalTicks = 1 });
					Plant ps = NewPlant(100, 100);
					ModStatusRegistry.ApplyStatus(ps, "stack_dot", 4, 1);
					ModStatusRegistry.ApplyStatus(ps, "stack_dot", 3, 1);
					expect(ModStatusRegistry.GetStatusStacks(ps, "stack_dot") == 2 && ModStatusRegistry.GetStatusRemainingTicks(ps, "stack_dot") == 4, "plant stack mode extend remaining");
					ModStatusRegistry.BeforePlantUpdate(ps);
					expect(ps.mPlantHealth == 94, "plant stacked DoT amount");

					// 治疗封顶共享计时器
					ModStatusRegistry.RegisterStatus(new ModStatusDefinition { Id = "heal", TargetEntity = ModStatusTarget.Plant, DurationTicks = 5, HealPerTick = 25, TickIntervalTicks = 1 });
					Plant ph = NewPlant(100, 130);
					ModStatusRegistry.ApplyStatus(ph, "heal", 4, 1);
					ModStatusRegistry.BeforePlantUpdate(ph); ModStatusRegistry.BeforePlantUpdate(ph); ModStatusRegistry.BeforePlantUpdate(ph);
					expect(ph.mPlantHealth == 130, "plant heal clamp max");

					// 作用速率 0 / 2 / 0.5
					ModStatusRegistry.RegisterStatus(new ModStatusDefinition { Id = "stun", TargetEntity = ModStatusTarget.Plant, DurationTicks = 20, SpeedMultiplier = 0f });
					ModStatusRegistry.RegisterStatus(new ModStatusDefinition { Id = "fast", TargetEntity = ModStatusTarget.Plant, DurationTicks = 20, SpeedMultiplier = 2f });
					ModStatusRegistry.RegisterStatus(new ModStatusDefinition { Id = "half", TargetEntity = ModStatusTarget.Plant, DurationTicks = 20, SpeedMultiplier = 0.5f });
					Plant p0 = NewPlant(100, 100); ModStatusRegistry.ApplyStatus(p0, "stun");
					expect(ModStatusRegistry.BeforePlantUpdate(p0) == 0, "plant speed 0 returns 0 updates");
					Plant p2 = NewPlant(100, 100); ModStatusRegistry.ApplyStatus(p2, "fast");
					expect(ModStatusRegistry.BeforePlantUpdate(p2) == 2, "plant speed 2 returns 2 updates");
					Plant phalf = NewPlant(100, 100); ModStatusRegistry.ApplyStatus(phalf, "half");
					int sum = 0; for (int i = 0; i < 4; i++) sum += ModStatusRegistry.BeforePlantUpdate(phalf);
					expect(sum == 2, "plant fractional speed 0.5 cumulative");

					// 减伤：最强不叠乘、事件先行、DoT 穿透
					ModStatusRegistry.RegisterStatus(new ModStatusDefinition { Id = "armor50", TargetEntity = ModStatusTarget.Plant, DurationTicks = 100, DamageReduction = 0.5f });
					ModStatusRegistry.RegisterStatus(new ModStatusDefinition { Id = "armor80", TargetEntity = ModStatusTarget.Plant, DurationTicks = 100, DamageReduction = 0.8f });
					Plant pa = NewPlant(1000, 1000);
					ModStatusRegistry.ApplyStatus(pa, "armor50"); ModStatusRegistry.ApplyStatus(pa, "armor80");
					float seenReduction = -1f; int seenAmountBefore = -1;
					Action<ModPlantDamageContext> onPlantDamage = c => { if (ReferenceEquals(c.Plant, pa)) { seenReduction = c.DamageReductionApplied; seenAmountBefore = c.Amount; if (c.Kind == ModPlantDamageKind.ZombieBite) c.Amount = 100; } };
					ModPlantDamageApi.PlantTakingDamage += onPlantDamage;
					int dealt = ModPlantDamageApi.Damage(pa, 50, ModPlantDamageKind.ZombieBite, null);
					ModPlantDamageApi.PlantTakingDamage -= onPlantDamage;
					int expectedMitigated = (int)(100f * (1f - 0.8f));
					expect(dealt == expectedMitigated && pa.mPlantHealth == 1000 - expectedMitigated && seenAmountBefore == 50 && seenReduction == 0f, "plant damage reduction max 0.8 after event");
					int dotDealt = ModPlantDamageApi.Damage(pa, 30, ModPlantDamageKind.StatusEffect, "plant_dot");
					expect(dotDealt == 30 && pa.mPlantHealth == 1000 - expectedMitigated - 30, "status DoT bypasses damage reduction");
					var ctx = new ModPlantDamageContext { Amount = 100 };
					ModStatusRegistry.ClearStatuses(pa);
					expect(ModStatusRegistry.GetBestDamageReduction(pa) == 0f, "clearStatuses reduction zero");

					// 统一植物受击入口同步驱动原版白色受击闪光；默认近战/弹道显示，纯状态 DoT 默认不闪，可显式开关，事件可关闭。
					Plant pfDefault = NewPlant(300, 300);
					int pfDefaultDealt = ModPlantDamageApi.Damage(pfDefault, 20);
					expect(pfDefaultDealt == 20 && pfDefault.mPlantHealth == 280 && pfDefault.mEatenFlashCountdown == ModPlantDamageApi.HitFlashTicks, "plant damage default syncs hit flash");
					Plant pfOff = NewPlant(300, 300);
					int pfOffDealt = ModPlantDamageApi.Damage(pfOff, 20, false);
					expect(pfOffDealt == 20 && pfOff.mPlantHealth == 280 && pfOff.mEatenFlashCountdown == 0, "plant damage explicit no-flash still applies damage");
					Plant pfProjectile = NewPlant(300, 300);
					ModPlantDamageApi.Damage(pfProjectile, 20, ModPlantDamageKind.Projectile, null);
					expect(pfProjectile.mPlantHealth == 280 && pfProjectile.mEatenFlashCountdown == ModPlantDamageApi.HitFlashTicks, "projectile hit flash default on");
					Plant pfDot = NewPlant(300, 300);
					ModPlantDamageApi.Damage(pfDot, 20, ModPlantDamageKind.StatusEffect, "plant_dot");
					expect(pfDot.mPlantHealth == 280 && pfDot.mEatenFlashCountdown == 0, "status DoT default stays silent");
					Plant pfDotForced = NewPlant(300, 300);
					ModPlantDamageApi.Damage(pfDotForced, 20, ModPlantDamageKind.StatusEffect, true);
					expect(pfDotForced.mPlantHealth == 280 && pfDotForced.mEatenFlashCountdown == ModPlantDamageApi.HitFlashTicks, "status DoT explicit force flash");
					Plant pfFullOff = NewPlant(300, 300);
					ModPlantDamageApi.Damage(pfFullOff, 20, ModPlantDamageKind.Projectile, null, 0U, false);
					expect(pfFullOff.mPlantHealth == 280 && pfFullOff.mEatenFlashCountdown == 0, "full overload explicit no-flash");
					Plant pfEventOff = NewPlant(300, 300);
					bool eventSawShow = false;
					Action<ModPlantDamageContext> flashPolicy = c => { if (ReferenceEquals(c.Plant, pfEventOff)) { eventSawShow = c.ShowHitEffect; c.ShowHitEffect = false; } };
					ModPlantDamageApi.PlantTakingDamage += flashPolicy;
					int pfEventDealt = ModPlantDamageApi.Damage(pfEventOff, 20, ModPlantDamageKind.ZombieBite, null);
					ModPlantDamageApi.PlantTakingDamage -= flashPolicy;
					expect(pfEventDealt == 20 && pfEventOff.mPlantHealth == 280 && eventSawShow && pfEventOff.mEatenFlashCountdown == 0, "damage event can suppress hit flash");
					Plant pfCancelled = NewPlant(300, 300);
					Action<ModPlantDamageContext> cancelPolicy = c => { if (ReferenceEquals(c.Plant, pfCancelled)) c.Cancel(); };
					ModPlantDamageApi.PlantTakingDamage += cancelPolicy;
					int pfCancelledDealt = ModPlantDamageApi.Damage(pfCancelled, 20);
					ModPlantDamageApi.PlantTakingDamage -= cancelPolicy;
					expect(pfCancelledDealt == 0 && pfCancelled.mPlantHealth == 300 && pfCancelled.mEatenFlashCountdown == 0, "cancelled damage does not flash");

					// TargetEntity 过滤：仅植物 / 仅僵尸 / 两者
					Zombie z = NewZombie();
					expect(!ModStatusRegistry.ApplyStatus(z, "plant_dot") && ModStatusRegistry.GetStatusDefinitions().Length > 0, "plant-only rejects zombie");
					ModStatusRegistry.RegisterStatus(new ModStatusDefinition { Id = "zombie_only", TargetEntity = ModStatusTarget.Zombie, DurationTicks = 10 });
					expect(!ModStatusRegistry.ApplyStatus(p, "zombie_only") && ModStatusRegistry.ApplyStatus(z, "zombie_only"), "zombie-only rejects plant / accepts zombie");
					ModStatusRegistry.RegisterStatus(new ModStatusDefinition { Id = "both_ok", TargetEntity = ModStatusTarget.Both, DurationTicks = 10 });
					expect(ModStatusRegistry.ApplyStatus(p, "both_ok") && ModStatusRegistry.ApplyStatus(z, "both_ok"), "both accepts both");
					// 视图透传
					ModPlantView pv = new ModPlantView(); pv.mPlant = p;
					ModZombieView zv = new ModZombieView(); zv.mZombie = z;
					expect(pv.HasStatus("both_ok") && pv.GetStatusStacks("both_ok") == 1 && pv.GetStatusRemainingTicks("both_ok") == 10 && Array.IndexOf(pv.GetActiveStatusIds(), "both_ok") >= 0, "ModPlantView status passthrough");
					expect(zv.HasStatus("both_ok") && Array.IndexOf(zv.GetActiveStatusIds(), "both_ok") >= 0, "ModZombieView GetActiveStatusIds passthrough");

					// 明确移除 / 清空事件
					removedEvents = 0;
					expect(ModStatusRegistry.RemoveStatus(p, "both_ok") && removedEvents == 1, "RemoveStatus event");
					expect(!ModStatusRegistry.RemoveStatus(p, "both_ok"), "RemoveStatus absent");
					ModStatusRegistry.ClearStatuses(z);
					expect(removedEvents == 3, "ClearStatuses removed events");

					// 死亡兜底：抑制中 DoT 把生命打到 0 或负数都必须给 1 次 Update 触发 Plant.Update 的 <=0 Die()，修复子弹精确扣到0无法击杀。
					ModStatusRegistry.RegisterStatus(new ModStatusDefinition { Id = "lethal_dot", TargetEntity = ModStatusTarget.Plant, DurationTicks = 10, SpeedMultiplier = 0f, DamagePerTick = 50, TickIntervalTicks = 1 });
					Plant pd = NewPlant(5, 100); ModStatusRegistry.ApplyStatus(pd, "lethal_dot");
					expect(ModStatusRegistry.BeforePlantUpdate(pd) == 1 && pd.mPlantHealth == -45, "plant lethal DoT negative forces update 1");
					Plant pz = NewPlant(50, 100); ModStatusRegistry.ApplyStatus(pz, "lethal_dot");
					expect(ModStatusRegistry.BeforePlantUpdate(pz) == 1 && pz.mPlantHealth == 0, "plant health zero forces update 1 so Plant.Update can Die");

					Plant nested = NewPlant(100, 100);
					int nestedCalls = 0;
					ModStatusRegistry.RegisterStatus(new ModStatusDefinition {
						Id = "nested_remove", TargetEntity = ModStatusTarget.Plant, DurationTicks = 10,
						OnRemoveHook = c => { if (++nestedCalls == 1) ModStatusRegistry.RemoveStatus(nested, "nested_remove"); }
					});
					ModStatusRegistry.ApplyStatus(nested, "nested_remove");
					expect(ModStatusRegistry.RemoveStatus(nested, "nested_remove") && nestedCalls == 1, "nested removal runs once");
					ModStatusRegistry.RegisterStatus(new ModStatusDefinition {
						Id = "clear_on_expire", TargetEntity = ModStatusTarget.Plant, DurationTicks = 1,
						OnExpireHook = c => ModStatusRegistry.ClearStatuses(nested)
					});
					ModStatusRegistry.ApplyStatus(nested, "nested_remove");
					ModStatusRegistry.ApplyStatus(nested, "clear_on_expire");
					ModStatusRegistry.BeforePlantUpdate(nested);
					expect(nestedCalls == 2 && ModStatusRegistry.GetActiveStatusIds(nested).Length == 0, "expire can clear other statuses");
					// 定义失活清理 -> Removed 事件
					int appliedAfterRemoval = 0;
					ModStatusRegistry.RegisterStatus(new ModStatusDefinition {
						Id = "remove_on_apply", TargetEntity = ModStatusTarget.Plant, DurationTicks = 10,
						OnApplyHook = c => appliedAfterRemoval++
					});
					Action<object, string, int, object> removeOnApply = (entity, id, count, origin) => ModStatusRegistry.RemoveStatus(entity, id);
					ModStatusEvents.StatusApplied += removeOnApply;
					try { ModStatusRegistry.ApplyStatus(nested, "remove_on_apply"); }
					finally { ModStatusEvents.StatusApplied -= removeOnApply; }
					expect(appliedAfterRemoval == 0 && !ModStatusRegistry.HasStatus(nested, "remove_on_apply"), "removed status skips apply hook");
					ModStatusRegistry.RegisterStatus(new ModStatusDefinition {
						Id = "remove_on_damage", TargetEntity = ModStatusTarget.Plant, DurationTicks = 10, TickIntervalTicks = 1,
						DamagePerTickResolver = c => { ModStatusRegistry.ClearStatuses(nested); return 50; }
					});
					ModStatusRegistry.ApplyStatus(nested, "remove_on_damage");
					ModStatusRegistry.BeforePlantUpdate(nested);
					expect(nested.mPlantHealth == 100, "removed status cannot deal pending damage");
					Plant po = NewPlant(100, 100);
					ModStatusRegistry.RegisterStatus(new ModStatusDefinition { Id = "owner_cleanup", TargetEntity = ModStatusTarget.Plant, DurationTicks = 10 });
					ModStatusRegistry.ApplyStatus(po, "owner_cleanup");
					removedEvents = 0;
					int removedDefs = ModStatusRegistry.UnregisterStatusesByOwner(owner);
					expect(removedDefs > 0 && !ModStatusRegistry.GetStatusDefinitions().Any(d => string.Equals(d.OwnerId, owner, StringComparison.OrdinalIgnoreCase)), "owner definitions removed");
					ModStatusRegistry.BeforePlantUpdate(po);
					expect(removedEvents == 1 && !ModStatusRegistry.HasStatus(po, "owner_cleanup"), "inactive def tick removal RaisesRemoved");

					// 既有僵尸路径回归：小数减速累积、DoT、原版冰冻与着色还原
					ModStatusRegistry.RegisterStatus(new ModStatusDefinition { Id = "zombie_dot", TargetEntity = ModStatusTarget.Zombie, DurationTicks = 3, SpeedMultiplier = 0.5f, DamagePerTick = 10, TickIntervalTicks = 1, ApplyChill = true, TintR = 180, TintG = 120, TintB = 255 });
					Zombie zr = NewZombie();
					zr.mBodyHealth = 100; zr.mBodyMaxHealth = 100;
					expect(ModStatusRegistry.ApplyStatus(zr, "zombie_dot"), "zombie status apply regression");
					int zu0 = ModStatusRegistry.BeforeZombieUpdate(zr);
					int zu1 = ModStatusRegistry.BeforeZombieUpdate(zr);
					int zu2 = ModStatusRegistry.BeforeZombieUpdate(zr);
					expect(zu0 == 0 && zu1 == 1 && zu2 == 1 && zr.mBodyHealth == 70 && zr.mChilledCounter >= 2, "zombie speed credit / DoT / chill regression");
					expect(!zr.mModHasStatusTint && zr.mBodyHealth == 70, "zombie tint restored on expiry");

					// 原版僵尸原生状态镜像：不重复倒计时/不改速度（由原版计数器驱动），查询/施加/移除与 Debuff 分类保持一致。
					Zombie zn = NewZombie();
					expect(ModStatusRegistry.ApplyStatus(zn, ModStatusRegistry.ZombieButterStatusId), "native zombie butter applied through status registry");
					expect(zn.mButteredCounter == 400 && ModStatusRegistry.HasStatus(zn, ModStatusRegistry.ZombieButterStatusId) && ModStatusRegistry.GetStatusRemainingTicks(zn, ModStatusRegistry.ZombieButterStatusId) == 400, "native zombie butter mirrors mButteredCounter");
					expect(ModStatusRegistry.BeforeZombieUpdate(zn) == 1 && ModStatusRegistry.GetStatusRemainingTicks(zn, ModStatusRegistry.ZombieButterStatusId) == 400, "native zombie butter is not double-ticked by generic status pipeline");
					zn.mButteredCounter = 399;
					expect(ModStatusRegistry.GetStatusRemainingTicks(zn, ModStatusRegistry.ZombieButterStatusId) == 399, "native counter decrease reflected by status query");
					zn.mButteredCounter = 0;
					expect(!ModStatusRegistry.HasStatus(zn, ModStatusRegistry.ZombieButterStatusId), "native butter expiry removes mirror status");
					expect(ModStatusRegistry.ApplyStatus(zn, ModStatusRegistry.ZombieButterStatusId, 123) && zn.mButteredCounter == 123 && ModStatusRegistry.RemoveStatus(zn, ModStatusRegistry.ZombieButterStatusId) && zn.mButteredCounter == 0 && !ModStatusRegistry.HasStatus(zn, ModStatusRegistry.ZombieButterStatusId), "explicit duration apply and removal clear native butter");

					expect(ModStatusRegistry.ApplyStatus(zn, ModStatusRegistry.ZombieChillStatusId) && zn.mChilledCounter == 1000 && ModStatusRegistry.HasStatus(zn, ModStatusRegistry.ZombieChillStatusId) && ModStatusRegistry.GetStatusRemainingTicks(zn, ModStatusRegistry.ZombieChillStatusId) == 1000, "native zombie chill mirrors mChilledCounter");
					zn.mChilledCounter = 950;
					expect(ModStatusRegistry.GetStatusRemainingTicks(zn, ModStatusRegistry.ZombieChillStatusId) == 950 && ModStatusRegistry.RemoveStatus(zn, ModStatusRegistry.ZombieChillStatusId) && zn.mChilledCounter == 0, "native zombie chill decrease/removal");

					expect(ModStatusRegistry.ApplyStatus(zn, ModStatusRegistry.ZombieFreezeStatusId, 350) && zn.mIceTrapCounter == 350 && zn.mChilledCounter == 2000, "native zombie freeze sets ice trap + native chill");
					string[] frozenIds = ModStatusRegistry.GetActiveStatusIds(zn);
					expect(frozenIds.Contains(ModStatusRegistry.ZombieFreezeStatusId) && frozenIds.Contains(ModStatusRegistry.ZombieChillStatusId)
						&& ModStatusRegistry.GetStatusRemainingTicks(zn, ModStatusRegistry.ZombieFreezeStatusId) == 350
						&& ModStatusRegistry.GetStatusRemainingTicks(zn, ModStatusRegistry.ZombieChillStatusId) == 2000, "freeze active with separate chill mirror and actual remaining ticks");
					zn.mIceTrapCounter = 300;
					expect(ModStatusRegistry.GetStatusRemainingTicks(zn, ModStatusRegistry.ZombieFreezeStatusId) == 300 && ModStatusRegistry.RemoveStatus(zn, ModStatusRegistry.ZombieFreezeStatusId) && zn.mIceTrapCounter == 0 && ModStatusRegistry.HasStatus(zn, ModStatusRegistry.ZombieChillStatusId), "removing freeze clears only ice trap, leaves native chill active");
					ModStatusRegistry.ClearStatuses(zn);
					expect(!ModStatusRegistry.HasStatus(zn, ModStatusRegistry.ZombieChillStatusId) && !ModStatusRegistry.HasStatus(zn, ModStatusRegistry.ZombieFreezeStatusId) && zn.mChilledCounter == 0 && zn.mIceTrapCounter == 0, "ClearStatuses removes native zombie status counters and mirrors");
					// ================= 索敌无视 / 无法索敌 标志位（与"植物无法索敌"对称的三方向） =================
					// ① 植物被僵尸索敌无视（IgnoredByZombieTargeting，目标=植物）：僵尸选植物目标时跳过（不啃食/不碾压，径直走过）。
					ModStatusDefinition flagIgnByZ = ModStatusRegistry.RegisterStatus(new ModStatusDefinition { Id = "flag_ignored_by_zombie", Name = "被僵尸索敌无视", TargetEntity = ModStatusTarget.Plant, DurationTicks = 30, IgnoredByZombieTargeting = true });
					Plant fpIgn = NewPlant(300, 300);
					expect(flagIgnByZ != null && flagIgnByZ.IgnoredByZombieTargeting, "ignored-by-zombie definition carries flag");
					expect(!ModStatusRegistry.IsIgnoredByZombieTargeting(fpIgn), "ignored-by-zombie false before apply");
					expect(ModStatusRegistry.ApplyStatus(fpIgn, "flag_ignored_by_zombie") && ModStatusRegistry.IsIgnoredByZombieTargeting(fpIgn), "ignored-by-zombie true after apply to plant");
					expect(!ModStatusRegistry.IsIgnoredByZombieTargeting(NewPlant(300, 300)), "ignored-by-zombie false on unapplied plant");
					expect(!ModStatusRegistry.IsIgnoredByPlantTargeting(fpIgn) && !ModStatusRegistry.IsZombieTargetingBlocked(fpIgn), "ignored-by-zombie does not leak to other targeting flags");
					// ② 僵尸无法索敌（BlocksZombieTargeting，目标=僵尸）：与植物侧 IsPlantTargetingBlocked 对称，僵尸选不到任何植物目标。
					ModStatusDefinition flagBlockZ = ModStatusRegistry.RegisterStatus(new ModStatusDefinition { Id = "flag_block_zombie_targeting", Name = "僵尸无法索敌", TargetEntity = ModStatusTarget.Zombie, DurationTicks = 30, BlocksZombieTargeting = true });
					Zombie fzBlock = NewZombie();
					expect(flagBlockZ != null && flagBlockZ.BlocksZombieTargeting, "blocks-zombie-targeting definition carries flag");
					expect(!ModStatusRegistry.IsZombieTargetingBlocked(fzBlock), "blocks-zombie-targeting false before apply");
					expect(ModStatusRegistry.ApplyStatus(fzBlock, "flag_block_zombie_targeting") && ModStatusRegistry.IsZombieTargetingBlocked(fzBlock), "blocks-zombie-targeting true after apply to zombie");
					expect(!ModStatusRegistry.IsZombieTargetingBlocked(NewZombie()), "blocks-zombie-targeting false on unapplied zombie");
					expect(!ModStatusRegistry.IsZombieTargetingBlocked(NewPlant(300, 300)), "blocks-zombie-targeting false on plant (wrong entity)");
					// ③ 僵尸被植物索敌无视（IgnoredByPlantTargeting，目标=僵尸）：植物选僵尸目标时跳过（不开火/不啃咬）。
					ModStatusDefinition flagIgnByP = ModStatusRegistry.RegisterStatus(new ModStatusDefinition { Id = "flag_ignored_by_plant", Name = "被植物索敌无视", TargetEntity = ModStatusTarget.Zombie, DurationTicks = 30, IgnoredByPlantTargeting = true });
					Zombie fzIgn = NewZombie();
					expect(flagIgnByP != null && flagIgnByP.IgnoredByPlantTargeting, "ignored-by-plant definition carries flag");
					expect(!ModStatusRegistry.IsIgnoredByPlantTargeting(fzIgn), "ignored-by-plant false before apply");
					expect(ModStatusRegistry.ApplyStatus(fzIgn, "flag_ignored_by_plant") && ModStatusRegistry.IsIgnoredByPlantTargeting(fzIgn), "ignored-by-plant true after apply to zombie");
					expect(!ModStatusRegistry.IsIgnoredByPlantTargeting(NewZombie()), "ignored-by-plant false on unapplied zombie");
					expect(!ModStatusRegistry.IsIgnoredByZombieTargeting(fzIgn) && !ModStatusRegistry.IsZombieTargetingBlocked(fzIgn), "ignored-by-plant does not leak to other targeting flags");
					// ④ 到期后标志位消失（DurationTicks=1，一次植物 tick 即到期移除）。
					ModStatusRegistry.RegisterStatus(new ModStatusDefinition { Id = "flag_expire_probe", TargetEntity = ModStatusTarget.Both, DurationTicks = 1, IgnoredByZombieTargeting = true });
					Plant fpExpire = NewPlant(300, 300);
					ModStatusRegistry.ApplyStatus(fpExpire, "flag_expire_probe");
					expect(ModStatusRegistry.IsIgnoredByZombieTargeting(fpExpire), "expire probe flag active before tick");
					ModStatusRegistry.BeforePlantUpdate(fpExpire);
					expect(!ModStatusRegistry.IsIgnoredByZombieTargeting(fpExpire), "expire probe flag cleared after expiry");
				}
				// 对象池复用回归：被冰瓜减速的旧植物销毁后，Plant 对象被池复用为新种下的植物时不得继承旧状态/染色/速度累积。
				Plant chilledOld = NewPlant(300, 300, (int)SeedType.SEED_PEASHOOTER);
				expect(ModStatusRegistry.ApplyPlantChill(chilledOld, 300, 0.5f) && ModStatusRegistry.HasStatus(chilledOld, ModStatusRegistry.PlantChillStatusId), "plant chill status can be applied for reuse regression");
				ModStatusRegistry.ClearForReuse(chilledOld);
				chilledOld.mPlantHealth = 300; chilledOld.mDead = false;
				expect(!ModStatusRegistry.HasStatus(chilledOld, ModStatusRegistry.PlantChillStatusId) && ModStatusRegistry.GetActiveStatusIds(chilledOld).Length == 0 && ModStatusRegistry.BeforePlantUpdate(chilledOld) == 1,
					"pooled plant reuse clears stale ice-melon chill status and speed credit (new plant is not ghost-slowed)");
			}
			catch (Exception ex) { failed++; failDetail = ex.GetType().Name + ": " + ex.Message + " @ " + ex.StackTrace; }
			finally
			{
				ModStatusEvents.StatusApplied -= onApplied;
				ModStatusEvents.StatusExpired -= onExpired;
				ModStatusEvents.StatusRemoved -= onRemoved;
				ModStatusEvents.StatusApplied -= onThrow;
				ModStatusEvents.StatusApplied -= onAfterThrow;
				ModStatusRegistry.UnregisterStatusesByOwner(owner);
			}
			theReport.AppendLine("植物状态效果 API 自检: " + (failed == 0 ? "通过" : "失败！") + " (" + passed + " passed, " + failed + " failed)" + (failDetail != null ? " [" + failDetail + "]" : "（双实体目标 / DoT与治疗 / 作用速率0·小数·加速 / 减伤与穿透 / 叠层 / 事件隔离 / 着色幂等还原 / 死亡兜底 / owner清理 / 视图透传 / 索敌无视·无法索敌标志位）"));
			return failed == 0;
		}
	}
}
