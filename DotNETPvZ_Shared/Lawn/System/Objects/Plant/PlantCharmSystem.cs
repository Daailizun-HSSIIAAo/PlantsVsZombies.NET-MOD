using System;
using System.Collections.Generic;
using Lawn.Modding;
using Microsoft.Xna.Framework;
using Sexy;
using Sexy.TodLib;

namespace Lawn
{
	/// <summary>
	/// 原版植物魅惑（倒戈到僵尸阵营）。规则与原版 Zombie.mMindControlled 对称：
	/// 只攻击未魅惑植物、不被僵尸索敌/啃食/碾压；藤蔓/生产/辅助类停止生效，纯被动承伤。
	/// 原生布尔随 Board 存档保存；攻击为宿主内置通用逻辑，不依赖任何 MOD。
	/// </summary>
	internal static class PlantCharmSystem
	{
		public static readonly SexyColor CharmTint = new SexyColor(128, 64, 192, 255);

		private static bool IsTargetableNormalPlant(Plant p, Plant attacker)
		{
			return p != null && !ReferenceEquals(p, attacker) && !p.mDead && !p.mMindControlled && p.mPlantHealth > 0 && p.mIsOnBoard && p.mSeedType != SeedType.SEED_NONE;
		}

		private static bool IsShooterDamage(SeedType type)
		{
			switch (type)
			{
				case SeedType.SEED_PEASHOOTER: case SeedType.SEED_SNOWPEA: case SeedType.SEED_REPEATER:
				case SeedType.SEED_SPLITPEA: case SeedType.SEED_SEASHROOM: case SeedType.SEED_PUFFSHROOM:
				case SeedType.SEED_SCAREDYSHROOM: case SeedType.SEED_CACTUS: case SeedType.SEED_GATLINGPEA:
				case SeedType.SEED_LEFTPEATER:
					return true;
				default: return false;
			}
		}

		private static Plant FindLeftInRow(Plant shooter, int row)
		{
			Board b = shooter.mBoard;
			Plant best = null;
			for (int i = 0; i < b.mPlants.Count; i++)
			{
				Plant p = b.mPlants[i];
				if (!IsTargetableNormalPlant(p, shooter) || p.mRow != row || p.mPlantCol >= shooter.mPlantCol) continue;
				if (best == null || p.mPlantCol > best.mPlantCol) best = p;
			}
			return best;
		}

		private static Plant FindNearestLeftAnyRow(Plant shooter, bool aquaticOnly = false)
		{
			Board b = shooter.mBoard;
			Plant best = null; float bestScore = float.MaxValue;
			float sx = shooter.mX + shooter.mWidth * 0.5f;
			for (int i = 0; i < b.mPlants.Count; i++)
			{
				Plant p = b.mPlants[i];
				if (!IsTargetableNormalPlant(p, shooter) || p.mPlantCol >= shooter.mPlantCol) continue;
				if (aquaticOnly && !Plant.IsAquatic(p.mSeedType)) continue;
				float dx = (sx - (p.mX + p.mWidth * 0.5f)) / 80f;
				float dy = p.mRow - shooter.mRow;
				float score = dx * dx + dy * dy * (aquaticOnly ? 1.5f : 0.75f);
				if (score < bestScore) { best = p; bestScore = score; }
			}
			return best;
		}

		private static void DamagePlant(Plant attacker, Plant target, int amount, ModPlantDamageKind kind = ModPlantDamageKind.Special)
		{
			if (!IsTargetableNormalPlant(target, attacker)) return;
			ModPlantDamageApi.Damage(target, amount, kind, attacker, 0U);
		}

		private static void FireHostileProjectile(Plant p, int row, ProjectileType projectileType, byte effect = 0, bool moveLeft = true)
		{
			if (p == null || p.mBoard == null || p.mApp == null || row < 0 || row >= Constants.MOD_MAX_GRIDSIZEY) return;
			int x = p.mX + p.mWidth / 2 + (moveLeft ? -8 : 8);
			int y = p.mY + Math.Max(12, p.mHeight / 2 - 5);
			Projectile proj = p.mBoard.AddProjectile(x, y, p.mRenderOrder, row, projectileType);
			if (proj == null) return;
			proj.mMotionType = moveLeft ? ProjectileMotion.MOTION_BACKWARDS : ProjectileMotion.MOTION_STRAIGHT; // 左向为主；裂荚右向使用正常直线运动
			proj.mFromCharmedPlant = true;
			proj.mCharmedEffect = effect;
			p.PlayModShootingAnimation();
		}

		private static void FireHostileLob(Plant p, SeedType type)
		{
			if (p == null || p.mBoard == null || p.mApp == null) return;
			Plant target = FindNearestLeftAnyRow(p);
			if (target == null) return;
			ProjectileType pt = type == SeedType.SEED_CABBAGEPULT ? ProjectileType.PROJECTILE_CABBAGE : type == SeedType.SEED_KERNELPULT ? ProjectileType.PROJECTILE_KERNEL : type == SeedType.SEED_MELONPULT ? ProjectileType.PROJECTILE_MELON : ProjectileType.PROJECTILE_WINTERMELON;
			int sx = p.mX + (type == SeedType.SEED_CABBAGEPULT ? 5 : type == SeedType.SEED_KERNELPULT ? 19 : 25);
			int sy = p.mY + (type == SeedType.SEED_CABBAGEPULT ? -12 : type == SeedType.SEED_KERNELPULT ? -37 : -46);
			Projectile proj = p.mBoard.AddProjectile(sx, sy, p.mRenderOrder - 1, p.mRow, pt);
			if (proj == null) return;
			proj.mFromCharmedPlant = true;
			proj.mDamageRangeFlags = p.GetDamageRangeFlags(PlantWeapon.WEAPON_PRIMARY);
			proj.mMotionType = ProjectileMotion.MOTION_LOBBED;
			float dx = (target.mX + target.mWidth / 2f) - sx - 10f;
			if (dx > -40f) dx = -40f;
			float dy = (target.mY + target.mHeight / 2f) - sy;
			proj.mVelX = dx / 120f; proj.mVelY = 0f; proj.mVelZ = -7f + dy / 120f; proj.mAccZ = 0.115f;
			p.PlayModShootingAnimation();
		}

		/// <summary>倒戈投手子弹的落点检测：返回被命中的普通植物。</summary>
		public static Plant FindNormalPlantAtProjectile(Projectile proj)
		{
			if (proj == null || proj.mBoard == null || proj.mDead) return null;
			Board b = proj.mBoard;
			TRect pr = proj.GetProjectileRect();
			for (int i = 0; i < b.mPlants.Count; i++)
			{
				Plant q = b.mPlants[i];
				if (q == null || q.mDead || q.mMindControlled || !q.mIsOnBoard || q.mPlantHealth <= 0 || q.mSeedType == SeedType.SEED_PUMPKINSHELL) continue;
				if (GameConstants.GetRectOverlap(pr, q.GetPlantRect()) >= 0) return q;
			}
			return null;
		}

		/// <summary>倒戈投手命中普通植物后的附加效果与溅射。</summary>
		public static void ApplyHostileLobEffects(Projectile proj, Plant target)
		{
			if (proj == null || target == null) return;
			if (proj.mProjectileType == ProjectileType.PROJECTILE_WINTERMELON)
			{
				ModStatusRegistry.ApplyPlantChill(target, 300, 0.5f, proj);
				for (int i = 0; i < proj.mBoard.mPlants.Count; i++)
				{
					Plant q = proj.mBoard.mPlants[i];
					if (q == null || q == target || q.mDead || q.mMindControlled || q.mRow != target.mRow || Math.Abs(q.mPlantCol - target.mPlantCol) > 1) continue;
					ModPlantDamageApi.Apply(q, 40, ModPlantDamageKind.Projectile, proj, (uint)proj.mDamageRangeFlags);
					ModStatusRegistry.ApplyPlantChill(q, 300, 0.5f, proj);
				}
			}
			else if (proj.mProjectileType == ProjectileType.PROJECTILE_MELON)
			{
				for (int i = 0; i < proj.mBoard.mPlants.Count; i++)
				{
					Plant q = proj.mBoard.mPlants[i];
					if (q == null || q == target || q.mDead || q.mMindControlled || q.mRow != target.mRow || Math.Abs(q.mPlantCol - target.mPlantCol) > 1) continue;
					ModPlantDamageApi.Apply(q, 40, ModPlantDamageKind.Projectile, proj, (uint)proj.mDamageRangeFlags);
				}
			}
			else if (proj.mProjectileType == ProjectileType.PROJECTILE_KERNEL && RandomNumbers.NextNumber(100) < 25)
			{
				ModStatusRegistry.ApplyPlantButter(target, 400, proj);
				proj.mCharmedEffect = 2;
			}
		}

		private static void UpdateCharmedInstant(Plant p, SeedType type)
		{
			// 保留原版引信：被魅惑后继续播放原版爆炸前摇，倒计时归零才生效，而不是立即引爆。
			if (p.mDoSpecialCountdown > 0) p.mDoSpecialCountdown--;
			if (p.mDoSpecialCountdown <= 0) DetonateInstant(p, type);
		}

		/// <summary>倒戈食人花完整复用原版 State：READY→咬合前摇70→吞咽/咀嚼动画→DIGESTING 4000→swallow→idle。</summary>
		private static void UpdateCharmedChomper(Plant p)
		{
			if (p.mStateCountdown > 0) p.mStateCountdown--;
			Reanimation reanimation = p.mApp.ReanimationTryToGet(p.mBodyReanimID);
			if (p.mState == PlantState.STATE_READY)
			{
				Plant target = FindLeftInRow(p, p.mRow);
				if (target != null && Math.Abs(target.mPlantCol - p.mPlantCol) <= 2)
				{
					p.PlayBodyReanim(GlobalMembersReanimIds.ReanimTrackId_anim_bite, ReanimLoopType.REANIM_PLAY_ONCE_AND_HOLD, 20, 24f);
					p.mState = PlantState.STATE_CHOMPER_BITING;
					p.mStateCountdown = 70;
				}
				return;
			}
			if (p.mState == PlantState.STATE_CHOMPER_BITING)
			{
				if (p.mStateCountdown <= 0)
				{
					p.mApp.PlayFoley(FoleyType.FOLEY_BIGCHOMP);
					Plant target = FindLeftInRow(p, p.mRow);
					bool missed = target == null || Math.Abs(target.mPlantCol - p.mPlantCol) > 2;
					if (missed) { p.mState = PlantState.STATE_CHOMPER_BITING_MISSED; return; }
					// 普通植物被咬中立即击杀，之后原版咀嚼/消化/吞咽动画照常计时。
					ModPlantDamageApi.Damage(target, 100000, ModPlantDamageKind.Special, p, 0U);
					p.mState = PlantState.STATE_CHOMPER_BITING_GOT_ONE;
				}
				return;
			}
			if (p.mState == PlantState.STATE_CHOMPER_BITING_GOT_ONE)
			{
				if (reanimation != null && reanimation.mLoopCount > 0)
				{
					p.PlayBodyReanim(GlobalMembersReanimIds.ReanimTrackId_anim_chew, ReanimLoopType.REANIM_LOOP, 0, 15f);
					p.mState = PlantState.STATE_CHOMPER_DIGESTING;
					p.mStateCountdown = 4000;
				}
				return;
			}
			if (p.mState == PlantState.STATE_CHOMPER_DIGESTING)
			{
				if (p.mStateCountdown <= 0)
				{
					p.PlayBodyReanim(GlobalMembersReanimIds.ReanimTrackId_anim_swallow, ReanimLoopType.REANIM_PLAY_ONCE_AND_HOLD, 20, 12f);
					p.mState = PlantState.STATE_CHOMPER_SWALLOWING;
				}
				return;
			}
			if ((p.mState == PlantState.STATE_CHOMPER_SWALLOWING || p.mState == PlantState.STATE_CHOMPER_BITING_MISSED) && reanimation != null && reanimation.mLoopCount > 0)
			{
				p.PlayIdleAnim(reanimation.mDefinition.mFPS);
				p.mState = PlantState.STATE_READY;
			}
		}

		private static void DoCharmedSquashDamage(Plant p)
		{
			for (int i = 0; i < p.mBoard.mPlants.Count; i++)
			{
				Plant q = p.mBoard.mPlants[i];
				if (q == null || q.mDead || q.mMindControlled || q.mPlantHealth <= 0 || q.mRow != p.mRow) continue;
				if (Math.Abs((q.mX + q.mWidth / 2f) - (p.mX + p.mWidth / 2f)) > 85f) continue;
				ModPlantDamageApi.Damage(q, 1800, ModPlantDamageKind.Special, p, 0U);
			}
		}

		/// <summary>倒戈窝瓜原版时序：NOTREADY→LOOK(80)→PRE_LAUNCH(30)→RISING(50)→FALLING(10)，第4帧伤害，落地尘土/震屏，DONE_FALLING(100)后消失。</summary>
		private static void UpdateCharmedSquash(Plant p)
		{
			if (p.mStateCountdown > 0) p.mStateCountdown--;
			if (p.mState == PlantState.STATE_NOTREADY)
			{
				Plant target = FindLeftInRow(p, p.mRow);
				if (target == null || target.mPlantCol < p.mPlantCol - 2) return;
				p.mTargetX = target.mX + target.mWidth / 2 - p.mWidth / 2;
				p.mState = PlantState.STATE_SQUASH_LOOK;
				p.mStateCountdown = 80;
				p.PlayBodyReanim(p.mTargetX < p.mX ? GlobalMembersReanimIds.ReanimTrackId_anim_lookleft : GlobalMembersReanimIds.ReanimTrackId_anim_lookright, ReanimLoopType.REANIM_PLAY_ONCE_AND_HOLD, 10, 24f);
				p.mApp.PlayFoley(FoleyType.FOLEY_SQUASH_HMM);
				return;
			}
			if (p.mState == PlantState.STATE_SQUASH_LOOK)
			{
				if (p.mStateCountdown <= 0)
				{
					p.PlayBodyReanim(GlobalMembersReanimIds.ReanimTrackId_anim_jumpup, ReanimLoopType.REANIM_PLAY_ONCE_AND_HOLD, 20, 24f);
					p.mState = PlantState.STATE_SQUASH_PRE_LAUNCH;
					p.mStateCountdown = 30;
				}
				return;
			}
			if (p.mState == PlantState.STATE_SQUASH_PRE_LAUNCH)
			{
				if (p.mStateCountdown <= 0)
				{
					Plant target = FindLeftInRow(p, p.mRow);
					if (target != null && target.mPlantCol >= p.mPlantCol - 2) p.mTargetX = target.mX + target.mWidth / 2 - p.mWidth / 2;
					p.mState = PlantState.STATE_SQUASH_RISING;
					p.mStateCountdown = 50;
					p.mRenderOrder = Board.MakeRenderOrder(RenderLayer.RENDER_LAYER_PROJECTILE, p.mRow, 0);
				}
				return;
			}
			int theGridX = p.mBoard.PixelToGridXKeepOnBoard(p.mTargetX, p.mY);
			int thePositionEnd = p.mTargetX;
			int num = p.mBoard.GridToPixelY(theGridX, p.mRow) + 8;
			if (p.mState == PlantState.STATE_SQUASH_RISING)
			{
				int startX = p.mBoard.GridToPixelX(p.mPlantCol, p.mStartRow);
				int startY = p.mBoard.GridToPixelY(p.mPlantCol, p.mStartRow);
				p.mX = TodCommon.TodAnimateCurve(50, 20, p.mStateCountdown, startX, thePositionEnd, TodCurves.CURVE_EASE_IN_OUT);
				p.mY = TodCommon.TodAnimateCurve(50, 20, p.mStateCountdown, startY, num - 120, TodCurves.CURVE_EASE_IN_OUT);
				if (p.mStateCountdown <= 0)
				{
					p.PlayBodyReanim(GlobalMembersReanimIds.ReanimTrackId_anim_jumpdown, ReanimLoopType.REANIM_PLAY_ONCE_AND_HOLD, 0, 60f);
					p.mState = PlantState.STATE_SQUASH_FALLING;
					p.mStateCountdown = 10;
				}
				return;
			}
			if (p.mState == PlantState.STATE_SQUASH_FALLING)
			{
				p.mY = TodCommon.TodAnimateCurve(10, 0, p.mStateCountdown, num - 120, num, TodCurves.CURVE_LINEAR);
				if (p.mStateCountdown == 4) DoCharmedSquashDamage(p);
				if (p.mStateCountdown <= 0)
				{
					if (p.mBoard.IsPoolSquare(theGridX, p.mRow))
					{
						p.mApp.AddReanimation(p.mX - 11f, p.mY + 20f, p.mRenderOrder + 1, ReanimationType.REANIM_SPLASH);
						p.mApp.PlayFoley(FoleyType.FOLEY_SPLAT);
						p.mApp.PlaySample(Resources.SOUND_ZOMBIESPLASH);
						p.Die();
						return;
					}
					p.mState = PlantState.STATE_SQUASH_DONE_FALLING;
					p.mStateCountdown = 100;
					p.mBoard.ShakeBoard(1, 4);
					p.mApp.PlayFoley(FoleyType.FOLEY_THUMP);
					float offsetY = 80f;
					if (p.mBoard.StageHasRoof()) offsetY -= 11f;
					p.mApp.AddTodParticle(p.mX + 40f, p.mY + offsetY, p.mRenderOrder + 4, ParticleEffect.PARTICLE_DUST_SQUASH);
				}
				return;
			}
			if (p.mState == PlantState.STATE_SQUASH_DONE_FALLING && p.mStateCountdown <= 0) p.Die();
		}

		/// <summary>倒戈玉米加农炮复用原版 ARMING/LOADING/READY/FIRING 状态、装填动画、射击动画、FOLEY_COBLAUNCH 与真实 PROJECTILE_COBBIG；就绪后自动向左瞄准普通植物。</summary>
		private static void UpdateCharmedCob(Plant p)
		{
			p.UpdateShooting();
			if (p.mStateCountdown > 0) p.mStateCountdown--;
			p.UpdateCobCannon();
			if (p.mState == PlantState.STATE_COBCANNON_READY)
			{
				Plant target = FindNearestLeftAnyRow(p);
				if (target != null) p.CobCannonFire(target.mX + target.mWidth / 2, target.mY + target.mHeight / 2);
			}
		}

		public static void DamageNormalPlantsInCobRadius(Projectile proj)
		{
			if (proj == null || proj.mBoard == null) return;
			int cx = (int)proj.mPosX + 80, cy = (int)proj.mPosY + 40;
			for (int i = 0; i < proj.mBoard.mPlants.Count; i++)
			{
				Plant q = proj.mBoard.mPlants[i];
				if (q == null || q.mDead || q.mMindControlled || q.mPlantHealth <= 0) continue;
				if (Math.Abs(q.mRow - proj.mRow) > 1) continue;
				if (GameConstants.GetCircleRectOverlap(cx, cy, 115, q.GetPlantRect()))
					ModPlantDamageApi.Apply(q, 1800, ModPlantDamageKind.Special, proj, 0U);
			}
			try { proj.mApp.PlayFoley(FoleyType.FOLEY_EXPLOSION); proj.mBoard.ShakeBoard(3, -4); } catch { }
		}

		public static bool ApplyCharmTint(Plant p, Reanimation body)
		{
			if (p == null || !p.mMindControlled || body == null) return false;
			body.mColorOverride = CharmTint;
			return true;
		}

		/// <summary>
		/// 魅惑植物的纯视觉镜像：围绕植物自身宽度中心压入水平翻转矩阵（x → 2·中心 − x），只影响绘制指令，
		/// 不改 mX/mY、不改动画播放方向/帧、不生成额外表现，也不改变任何索敌或攻击逻辑。
		/// 绘制结束由调用方 popTransform；矩阵栈会同时作用于 Reanimation 与静态贴图。
		/// </summary>
		internal static bool PushCharmedMirror(Graphics g, Plant p)
		{
			if (g == null || p == null || !p.mMindControlled) return false;
			float s = Constants.S > 0f ? Constants.S : 0.8f;
			float localHalfWidth = Math.Max(1, p.mWidth) * 0.5f * s;
			float centerX = g.mTransX + localHalfWidth;
			SexyTransform2D mirror = new SexyTransform2D(
				Matrix.CreateTranslation(-centerX, 0f, 0f) *
				Matrix.CreateScale(-1f, 1f, 1f) *
				Matrix.CreateTranslation(centerX, 0f, 0f));
			Graphics.PushTransform(ref mirror, true);
			return true;
		}

		/// <summary>
		/// 普通直线射手的反向索敌补充：原版寻找僵尸打不到倒戈植物时，把右侧最近的魅惑植物视为敌方目标并走原有 Fire 发射植物阵营子弹。
		/// 若该行原本就有正常僵尸目标，则完全交给原版 Shooting，避免重复开火。
		/// </summary>
		public static void UpdateNormalFallback(Plant p)
		{
			if (p == null || p.mDead || p.mMindControlled || p.mBoard == null || p.mApp == null || p.mSquished) return;
			if (ModStatusRegistry.IsPlantTargetingBlocked(p)) return;
			if (p.mCharmAttackCooldown > 0) p.mCharmAttackCooldown--;
			SeedType type = p.mSeedType;
			if (type == SeedType.SEED_IMITATER) type = p.mImitaterType;
			// 普通植物若正在射击，其 mShootingCounter 只能由原版 UpdateShooting 推进并在 ==1 时发射。
			// 这里不能调用仅播放动画的 UpdateModFormShootingPresentation：它会额外扣一次计数，
			// 使偶数初始计数的投手(卷心菜32/玉米30/西瓜36/冰西瓜36)从2直接跳到0，永远跳过 Fire。
			bool straight = type == SeedType.SEED_PEASHOOTER || type == SeedType.SEED_SNOWPEA || type == SeedType.SEED_REPEATER || type == SeedType.SEED_SPLITPEA
				|| type == SeedType.SEED_GATLINGPEA || type == SeedType.SEED_PUFFSHROOM || type == SeedType.SEED_SCAREDYSHROOM || type == SeedType.SEED_SEASHROOM || type == SeedType.SEED_CACTUS;
			bool lobber = type == SeedType.SEED_CABBAGEPULT || type == SeedType.SEED_KERNELPULT || type == SeedType.SEED_MELONPULT || type == SeedType.SEED_WINTERMELON;
			bool area = type == SeedType.SEED_FUMESHROOM || type == SeedType.SEED_GLOOMSHROOM;
			if ((!straight && !lobber && !area) || p.mCharmAttackCooldown > 0) return;
			Plant hostile = null;
			for (int i = 0; i < p.mBoard.mPlants.Count; i++)
			{
				Plant q = p.mBoard.mPlants[i];
				if (q == null || q.mDead || !q.mMindControlled || q.mPlantHealth <= 0) continue;
				if (area)
				{
					int dc = q.mPlantCol - p.mPlantCol, dr = Math.Abs(q.mRow - p.mRow);
					if (type == SeedType.SEED_GLOOMSHROOM ? (Math.Abs(dc) <= 1 && dr <= 1) : (dc > 0 && dc <= 4 && dr == 0)) { hostile = q; break; }
					continue;
				}
				if (q.mPlantCol <= p.mPlantCol) continue;
				if (straight && q.mRow != p.mRow) continue;
				if (hostile == null || q.mPlantCol < hostile.mPlantCol || (lobber && q.mRow == p.mRow && q.mPlantCol == hostile.mPlantCol)) hostile = q;
			}
			if (hostile == null) return;
			try
			{
				if (area)
				{
					// 原版喷射需要僵尸目标；无同行/范围内僵尸时才由倒戈植物接管目标，避免双重喷射。
					bool originalHasTarget = false;
					if (type == SeedType.SEED_GLOOMSHROOM)
					{
						for (int rr = Math.Max(0, p.mRow - 1); rr <= Math.Min(Constants.MOD_MAX_GRIDSIZEY - 1, p.mRow + 1); rr++)
							if (p.FindTargetZombie(rr, PlantWeapon.WEAPON_PRIMARY) != null) { originalHasTarget = true; break; }
					}
					else originalHasTarget = p.FindTargetZombie(p.mRow, PlantWeapon.WEAPON_PRIMARY) != null;
					if (originalHasTarget) return;
					bool hitAny = false;
					for (int i = 0; i < p.mBoard.mPlants.Count; i++)
					{
						Plant q = p.mBoard.mPlants[i];
						if (q == null || ReferenceEquals(q, p) || q.mDead || !q.mMindControlled || q.mPlantHealth <= 0) continue;
						int dc = q.mPlantCol - p.mPlantCol, dr = Math.Abs(q.mRow - p.mRow);
						bool inArea = type == SeedType.SEED_GLOOMSHROOM ? (Math.Abs(dc) <= 1 && dr <= 1) : (dc > 0 && dc <= 4 && dr == 0);
						if (!inArea) continue;
						ModPlantDamageApi.Damage(q, 20, ModPlantDamageKind.Projectile, p, 0U);
						hitAny = true;
					}
					if (hitAny)
					{
						if (type == SeedType.SEED_FUMESHROOM) { try { p.mApp.PlayFoley(FoleyType.FOLEY_FUME); } catch { } }
						p.mCharmAttackCooldown = 150;
					}
					return;
				}
				if (lobber)
				{
					// 原版没有僵尸目标时瞄准屏幕外固定点；倒戈植物是合法敌方时改按原版抛物线初速度瞄准该植物。
					if (p.mBoard.mZombies.Count > 0 && p.FindTargetZombie(p.mRow, PlantWeapon.WEAPON_PRIMARY) != null) return;
					ProjectileType pt = type == SeedType.SEED_CABBAGEPULT ? ProjectileType.PROJECTILE_CABBAGE : type == SeedType.SEED_KERNELPULT ? ProjectileType.PROJECTILE_KERNEL : type == SeedType.SEED_MELONPULT ? ProjectileType.PROJECTILE_MELON : ProjectileType.PROJECTILE_WINTERMELON;
					int sx = p.mX + (type == SeedType.SEED_CABBAGEPULT ? 5 : type == SeedType.SEED_KERNELPULT ? 19 : 25);
					int sy = p.mY + (type == SeedType.SEED_CABBAGEPULT ? -12 : type == SeedType.SEED_KERNELPULT ? -37 : -46);
					Projectile proj = p.mBoard.AddProjectile(sx, sy, p.mRenderOrder - 1, p.mRow, pt);
					if (proj == null) return;
					proj.mDamageRangeFlags = p.GetDamageRangeFlags(PlantWeapon.WEAPON_PRIMARY);
					proj.mMotionType = ProjectileMotion.MOTION_LOBBED;
					float dx = (hostile.mX + hostile.mWidth / 2f) - sx - 30f;
					if (dx < 40f) dx = 40f;
					float dy = (hostile.mY + hostile.mHeight / 2f) - sy;
					proj.mVelX = dx / 120f; proj.mVelY = 0f; proj.mVelZ = -7f + dy / 120f; proj.mAccZ = 0.115f;
					p.mCharmAttackCooldown = 300;
					return;
				}
				if (p.FindTargetZombie(p.mRow, PlantWeapon.WEAPON_PRIMARY) != null) return;
				// 原版 Fire 仅发射植物阵营子弹；其碰撞会先经 PlantCharmSystem.TryHitCharmedPlant 命中倒戈植物并附加寒冰/黄油等效果。
				p.Fire(null, p.mRow, PlantWeapon.WEAPON_PRIMARY);
				p.mCharmAttackCooldown = 150;
			}
			catch { }
		}

		public static void Update(Plant p)
		{
			if (p == null || !p.mMindControlled || p.mDead || p.mSquished) return;
			Board b = p.mBoard;
			if (b == null || p.mApp == null || p.mApp.mGameScene != GameScenes.SCENE_PLAYING) return;
			SeedType type = p.mSeedType;
			if (type == SeedType.SEED_IMITATER) type = p.mImitaterType;

			// 一次性爆炸/控制类：沿用原版引信和动作，倒计时归零再按原版范围/表现镜像到普通植物。
			if (type == SeedType.SEED_CHERRYBOMB || type == SeedType.SEED_DOOMSHROOM || type == SeedType.SEED_JALAPENO || type == SeedType.SEED_ICESHROOM)
			{
				UpdateCharmedInstant(p, type);
				return;
			}
			// 特殊植物完整复用原版有限状态机；不再由通用冷却直接扣血。
			if (type == SeedType.SEED_CHOMPER) { UpdateCharmedChomper(p); return; }
			if (type == SeedType.SEED_SQUASH) { UpdateCharmedSquash(p); return; }
			if (type == SeedType.SEED_COBCANNON) { UpdateCharmedCob(p); return; }
			if (type == SeedType.SEED_TORCHWOOD)
			{
				// 倒戈火炬树桩保持待机动画，但不为普通植物子弹增益；其自身不作为主动攻击手。
				return;
			}
			if (p.mShootingCounter > 0) p.UpdateModFormShootingPresentation();

			if (p.mCharmAttackCooldown > 0) { p.mCharmAttackCooldown--; return; }

			if (IsShooterDamage(type))
			{
				Plant t = FindLeftInRow(p, p.mRow);
				bool any = false;
				ProjectileType hostileType = type == SeedType.SEED_SNOWPEA ? ProjectileType.PROJECTILE_SNOWPEA : type == SeedType.SEED_CACTUS ? ProjectileType.PROJECTILE_SPIKE : (type == SeedType.SEED_PUFFSHROOM || type == SeedType.SEED_SEASHROOM || type == SeedType.SEED_SCAREDYSHROOM) ? ProjectileType.PROJECTILE_PUFF : ProjectileType.PROJECTILE_PEA;
				byte effect = type == SeedType.SEED_SNOWPEA ? (byte)1 : (byte)0;
				if (type == SeedType.SEED_SPLITPEA)
				{
					Plant right = null;
					for (int i = 0; i < b.mPlants.Count; i++) { Plant q = b.mPlants[i]; if (IsTargetableNormalPlant(q, p) && q.mRow == p.mRow && q.mPlantCol > p.mPlantCol && (right == null || q.mPlantCol < right.mPlantCol)) right = q; }
					if (right != null) { FireHostileProjectile(p, p.mRow, ProjectileType.PROJECTILE_PEA, 0, false); any = true; }
				}
				if (t != null) { FireHostileProjectile(p, p.mRow, hostileType, effect); any = true; }
				if (any) p.mCharmAttackCooldown = 150;
				if (any) { try { p.PlayModShootingAnimation(); } catch { } }
				return;
			}
			if (type == SeedType.SEED_THREEPEATER)
			{
				bool any = false;
				for (int r = Math.Max(0, p.mRow - 1); r <= Math.Min(Constants.MOD_MAX_GRIDSIZEY - 1, p.mRow + 1); r++) { Plant t = FindLeftInRow(p, r); if (t != null) { FireHostileProjectile(p, r, ProjectileType.PROJECTILE_PEA); any = true; } }
				if (any) p.mCharmAttackCooldown = 150;
				if (any) { try { p.PlayModShootingAnimation(); } catch { } }
				return;
			}
			if (type == SeedType.SEED_FUMESHROOM)
			{
				bool any = false;
				for (int i = 0; i < b.mPlants.Count; i++) { Plant q = b.mPlants[i]; if (IsTargetableNormalPlant(q, p) && q.mRow == p.mRow && q.mPlantCol < p.mPlantCol && q.mPlantCol >= p.mPlantCol - 4) { DamagePlant(p, q, 20); any = true; } }
				if (any) { p.mCharmAttackCooldown = 150; try { p.mApp.PlayFoley(FoleyType.FOLEY_FUME); p.PlayModShootingAnimation(); } catch { } }
				return;
			}
			if (type == SeedType.SEED_GLOOMSHROOM)
			{
				bool any = false;
				for (int i = 0; i < b.mPlants.Count; i++) { Plant q = b.mPlants[i]; if (IsTargetableNormalPlant(q, p) && Math.Abs(q.mRow - p.mRow) <= 1 && Math.Abs(q.mPlantCol - p.mPlantCol) <= 1) { DamagePlant(p, q, 20); any = true; } }
				if (any) { p.mCharmAttackCooldown = 150; try { p.PlayModShootingAnimation(); } catch { } }
				return;
			}
			if (type == SeedType.SEED_STARFRUIT)
			{
				Plant t = FindLeftInRow(p, p.mRow);
				if (t == null) return;
				FireHostileProjectile(p, p.mRow, ProjectileType.PROJECTILE_STAR);
				for (int dr = -1; dr <= 1; dr += 2)
				{
					int rr = p.mRow + dr;
					if (rr >= 0 && rr < Constants.MOD_MAX_GRIDSIZEY && FindLeftInRow(p, rr) != null) FireHostileProjectile(p, rr, ProjectileType.PROJECTILE_STAR);
				}
				p.mCharmAttackCooldown = 150;
				return;
			}
			if (type == SeedType.SEED_CABBAGEPULT || type == SeedType.SEED_KERNELPULT || type == SeedType.SEED_MELONPULT || type == SeedType.SEED_WINTERMELON)
			{
				Plant t = FindNearestLeftAnyRow(p);
				if (t == null) return;
				FireHostileLob(p, type);
				p.mCharmAttackCooldown = (type == SeedType.SEED_MELONPULT || type == SeedType.SEED_WINTERMELON) ? 300 : 150;
				return;
			}
			if (type == SeedType.SEED_CATTAIL)
			{
				Plant t = FindNearestLeftAnyRow(p);
				if (t == null) return;
				FireHostileProjectile(p, t.mRow, ProjectileType.PROJECTILE_SPIKE);
				p.mCharmAttackCooldown = 300;
				return;
			}
			// 其余植物（向日葵/阳光菇等经济、磁力菇、大蒜、叶子保护伞、咖啡豆、南瓜头/花盆/睡莲等辅助、地雷/地刺/缠绕水草/墓碑吞噬者/寒冰菇之外的纯被动）魅惑后失效，仅保留承伤。
		}

		private static void DetonateInstant(Plant p, SeedType type)
		{
			Board b = p.mBoard;
			int cx = p.mX + p.mWidth / 2, cy = p.mY + p.mHeight / 2;
			if (type == SeedType.SEED_ICESHROOM)
			{
				for (int i = 0; i < b.mPlants.Count; i++) { Plant q = b.mPlants[i]; if (IsTargetableNormalPlant(q, p)) { ModStatusRegistry.ApplyPlantButter(q, 400, p); ModStatusRegistry.ApplyPlantChill(q, 1000, 0.5f, p); } }
				p.mApp.PlayFoley(FoleyType.FOLEY_FROZEN);
				p.mApp.AddTodParticle(cx, cy, 400000, ParticleEffect.PARTICLE_ICE_TRAP);
				p.Die();
				return;
			}
			int damage = 1800;
			for (int i = 0; i < b.mPlants.Count; i++)
			{
				Plant q = b.mPlants[i];
				if (!IsTargetableNormalPlant(q, p)) continue;
				int qx = q.mX + q.mWidth / 2, qy = q.mY + q.mHeight / 2;
				bool hit = false;
				if (type == SeedType.SEED_JALAPENO) hit = q.mRow == p.mRow;
				else if (type == SeedType.SEED_CHERRYBOMB) { int dx = qx - cx, dy = qy - cy; hit = dx * dx + dy * dy <= 115 * 115; }
				else if (type == SeedType.SEED_DOOMSHROOM) { int dx = qx - cx, dy = qy - cy; hit = dx * dx + dy * dy <= 250 * 250; }
				if (hit) DamagePlant(p, q, damage);
			}
			if (type == SeedType.SEED_CHERRYBOMB)
			{
				try
				{
					p.mApp.PlayFoley(FoleyType.FOLEY_CHERRYBOMB); p.mApp.PlayFoley(FoleyType.FOLEY_JUICY);
					p.mApp.AddTodParticle(cx, cy, 400000, ParticleEffect.PARTICLE_POWIE);
					p.mApp.Vibrate(); b.ShakeBoard(3, -4);
				}
				catch { }
				p.Die();
				return;
			}
			if (type == SeedType.SEED_JALAPENO)
			{
				try
				{
					p.mApp.PlayFoley(FoleyType.FOLEY_JALAPENO_IGNITE); p.mApp.PlayFoley(FoleyType.FOLEY_JUICY);
					b.DoFwoosh(p.mRow); b.ShakeBoard(3, -4); p.mApp.Vibrate();
					if (b.mIceTimer[p.mRow] > 0) b.mIceTimer[p.mRow] = 20;
				}
				catch { }
				p.Die();
				return;
			}
			if (type == SeedType.SEED_DOOMSHROOM)
			{
				try
				{
					p.mApp.PlaySample(Resources.SOUND_DOOMSHROOM);
					p.mApp.AddTodParticle(cx, cy, 400000, ParticleEffect.PARTICLE_DOOM);
					b.AddACrater(p.mPlantCol, p.mRow).mGridItemCounter = 18000;
					b.ShakeBoard(3, -4); p.mApp.Vibrate(); b.mDoomsUsed++;
				}
				catch { }
				p.Die();
			}
		}

		/// <summary>普通植物阵营的飞行子弹命中倒戈植物：返回true表示已消耗本次命中。</summary>
		public static Plant FindCharmedPlantAtProjectile(Projectile proj)
		{
			if (proj == null || proj.mBoard == null || proj.mDead) return null;
			Board b = proj.mBoard;
			TRect pr = proj.GetProjectileRect();
			Plant best = null; int bestCol = -1;
			for (int i = 0; i < b.mPlants.Count; i++)
			{
				Plant q = b.mPlants[i];
				if (q == null || q.mDead || !q.mMindControlled || !q.mIsOnBoard || q.mPlantHealth <= 0) continue;
				if (q.mSeedType == SeedType.SEED_PUMPKINSHELL)
				{
					bool shieldsNormal = false;
					for (int j = 0; j < b.mPlants.Count; j++) { Plant inner = b.mPlants[j]; if (inner != null && !ReferenceEquals(inner, q) && !inner.mDead && !inner.mMindControlled && inner.mRow == q.mRow && inner.mPlantCol == q.mPlantCol && inner.mSeedType != SeedType.SEED_PUMPKINSHELL) { shieldsNormal = true; break; } }
					if (shieldsNormal) continue;
				}
				if (GameConstants.GetRectOverlap(pr, q.GetPlantRect()) < 0) continue;
				if (q.mPlantCol > bestCol) { best = q; bestCol = q.mPlantCol; }
			}
			return best;
		}

		/// <summary>普通植物投手命中倒戈植物后的弹种附加效果（黄油/冰瓜减速，西瓜类对周围倒戈植物溅射）。</summary>
		public static void ApplyNormalLobPlantEffects(Projectile proj, Plant target)
		{
			if (proj == null || target == null) return;
			if (proj.mProjectileType == ProjectileType.PROJECTILE_BUTTER) ModStatusRegistry.ApplyPlantButter(target, 400, proj);
			else if (proj.mProjectileType == ProjectileType.PROJECTILE_WINTERMELON)
			{
				ModStatusRegistry.ApplyPlantChill(target, 300, 0.5f, proj);
				for (int i = 0; i < proj.mBoard.mPlants.Count; i++)
				{
					Plant q = proj.mBoard.mPlants[i];
					if (q == null || q == target || q.mDead || !q.mMindControlled || q.mRow != target.mRow || Math.Abs(q.mPlantCol - target.mPlantCol) > 1) continue;
					ModPlantDamageApi.Apply(q, 40, ModPlantDamageKind.Projectile, proj, (uint)proj.mDamageRangeFlags);
					ModStatusRegistry.ApplyPlantChill(q, 300, 0.5f, proj);
				}
			}
			else if (proj.mProjectileType == ProjectileType.PROJECTILE_MELON)
			{
				for (int i = 0; i < proj.mBoard.mPlants.Count; i++)
				{
					Plant q = proj.mBoard.mPlants[i];
					if (q == null || q == target || q.mDead || !q.mMindControlled || q.mRow != target.mRow || Math.Abs(q.mPlantCol - target.mPlantCol) > 1) continue;
					ModPlantDamageApi.Apply(q, 40, ModPlantDamageKind.Projectile, proj, (uint)proj.mDamageRangeFlags);
				}
			}
		}

		/// <summary>普通植物阵营的飞行子弹命中倒戈植物：返回true表示已消耗本次命中。</summary>
		public static bool TryHitCharmedPlant(Projectile proj)
		{
			if (proj == null || proj.mBoard == null || proj.mDead) return false;
			if (proj.mFromCharmedPlant) return false; // 倒戈投手/射手子弹归僵尸阵营，不命中同类倒戈植物
			ProjectileType t = proj.mProjectileType;
			// 僵尸阵营/控制后僵尸子弹不攻击倒戈植物（它们同属僵尸阵营）；自定义 FromZombie 同理。
			ModProjectileDefinition md = ModContentRegistry.GetProjectileDefinition((int)t);
			if (t == ProjectileType.PROJECTILE_ZOMBIE_PEA || t == ProjectileType.PROJECTILE_ZOMBIE_PEA_MIND_CONTROL || (md != null && md.FromZombie)) return false;
			Board b = proj.mBoard;
			TRect pr = proj.GetProjectileRect();
			for (int i = 0; i < b.mPlants.Count; i++)
			{
				Plant q = b.mPlants[i];
				if (q == null || q.mDead || !q.mMindControlled || !q.mIsOnBoard || q.mPlantHealth <= 0) continue;
				// 倒戈南瓜头不再替内部普通植物挡子弹：同格存在普通植物时直接跳过外层南瓜，允许火力继续穿透（南瓜本身也不能再靠这一层获得保护）。
				if (q.mSeedType == SeedType.SEED_PUMPKINSHELL)
				{
					bool shieldsNormal = false;
					for (int j = 0; j < b.mPlants.Count; j++) { Plant inner = b.mPlants[j]; if (inner != null && !ReferenceEquals(inner, q) && !inner.mDead && !inner.mMindControlled && inner.mRow == q.mRow && inner.mPlantCol == q.mPlantCol && inner.mSeedType != SeedType.SEED_PUMPKINSHELL) { shieldsNormal = true; break; } }
					if (shieldsNormal) continue;
				}
				TRect qr = q.GetPlantRect();
				if (GameConstants.GetRectOverlap(pr, qr) < 0) continue;
				ProjectileDefinition def = proj.GetProjectileDef();
				int dmg = def != null ? def.mDamage : 20;
				ModPlantDamageApi.Apply(q, dmg, ModPlantDamageKind.Projectile, proj, (uint)proj.mDamageRangeFlags);
				if (t == ProjectileType.PROJECTILE_SNOWPEA || t == ProjectileType.PROJECTILE_WINTERMELON) ModStatusRegistry.ApplyPlantChill(q, 300, 0.5f, proj);
				else if (t == ProjectileType.PROJECTILE_BUTTER) ModStatusRegistry.ApplyPlantButter(q, 400, proj);
				q.mEatenFlashCountdown = Math.Max(q.mEatenFlashCountdown, 25);
				proj.mApp.PlayFoley(FoleyType.FOLEY_SPLAT);
				proj.Die();
				return true;
			}
			return false;
		}

		/// <summary>倒戈植物发射的普通植物外观系敌对子弹（豌豆/寒冰/孢子/刺/杨桃）命中普通植物。</summary>
		public static bool TryHitNormalPlantByHostileProjectile(Projectile proj)
		{
			if (proj == null || proj.mBoard == null || proj.mDead || !proj.mFromCharmedPlant) return false;
			if (proj.mMotionType == ProjectileMotion.MOTION_LOBBED) return false; // 抛物线由 UpdateLobMotion 落点结算并处理溅射/黄油
			ProjectileType t = proj.mProjectileType;
			if (t == ProjectileType.PROJECTILE_ZOMBIE_PEA || t == ProjectileType.PROJECTILE_ZOMBIE_PEA_MIND_CONTROL) return false; // 原版僵尸弹分支自行处理
			Board b = proj.mBoard;
			TRect pr = proj.GetProjectileRect();
			for (int i = 0; i < b.mPlants.Count; i++)
			{
				Plant q = b.mPlants[i];
				if (q == null || q.mDead || q.mMindControlled || !q.mIsOnBoard || q.mPlantHealth <= 0) continue;
				if (t == ProjectileType.PROJECTILE_PUFF && proj.mProjectileAge >= 75) continue;
				if (GameConstants.GetRectOverlap(pr, q.GetPlantRect()) < 0) continue;
				ProjectileDefinition def = proj.GetProjectileDef();
				int dmg = def != null ? def.mDamage : 20;
				ModPlantDamageApi.Apply(q, dmg, ModPlantDamageKind.Projectile, proj, (uint)proj.mDamageRangeFlags);
				if (t == ProjectileType.PROJECTILE_SNOWPEA) ModStatusRegistry.ApplyPlantChill(q, 300, 0.5f, proj);
				else if (t == ProjectileType.PROJECTILE_BUTTER) ModStatusRegistry.ApplyPlantButter(q, 400, proj);
				q.mEatenFlashCountdown = Math.Max(q.mEatenFlashCountdown, 25);
				try { proj.mApp.PlayFoley(FoleyType.FOLEY_SPLAT); } catch { }
				proj.Die();
				return true;
			}
			return false;
		}
	}
}
