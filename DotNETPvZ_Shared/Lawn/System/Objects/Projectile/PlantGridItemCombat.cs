using System;
using System.Collections.Generic;
using Lawn.Modding;
using Sexy;

namespace Lawn
{
	/// <summary>
	/// 植物索敌与投射物统一受击适配：所有可攻击格位物品均以 CombatTarget 表示，新增类型只需扩展 CombatTarget 适配。
	/// 原有僵尸管线保持兼容；溅射通过 CombatTarget 同时覆盖僵尸与敌对物品。
	/// </summary>
	internal static class PlantGridItemCombat
	{
		private static List<CombatTarget> Collect(Board b, CombatTeam attacker, bool projectile = true)
		{
			return CombatTarget.CollectEnemyGridItems(b, attacker, projectile);
		}

		private static bool IsStraightBulbSeed(SeedType seed)
		{
			switch (seed)
			{
				case SeedType.SEED_PEASHOOTER: case SeedType.SEED_SNOWPEA: case SeedType.SEED_REPEATER:
				case SeedType.SEED_SPLITPEA: case SeedType.SEED_GATLINGPEA: case SeedType.SEED_PUFFSHROOM:
				case SeedType.SEED_SCAREDYSHROOM: case SeedType.SEED_SEASHROOM: case SeedType.SEED_CACTUS:
				case SeedType.SEED_LEFTPEATER: case SeedType.SEED_CATTAIL:
					return true;
				default: return false;
			}
		}

		private static bool IsLobSeed(SeedType seed)
		{
			return seed == SeedType.SEED_CABBAGEPULT || seed == SeedType.SEED_KERNELPULT || seed == SeedType.SEED_MELONPULT || seed == SeedType.SEED_WINTERMELON;
		}

		private static float ShooterCenterDesignX(Plant p) { return p.mX + p.mWidth * 0.5f; }

		private static bool TryFindStraight(Plant p, int row, PlantWeapon weapon, out CombatTarget found)
		{
			found = null;
			if (p == null || p.mBoard == null || p.mMindControlled || p.mDead || p.mSeedType == SeedType.SEED_NONE) return false;
			if (!CombatTarget.HasAnyGridItems(p.mBoard)) return false;
			SeedType seed = p.mSeedType == SeedType.SEED_IMITATER ? p.mImitaterType : p.mSeedType;
			if (!IsStraightBulbSeed(seed)) return false;
			bool left = (seed == SeedType.SEED_SPLITPEA && weapon == PlantWeapon.WEAPON_SECONDARY) || (seed == SeedType.SEED_LEFTPEATER && weapon == PlantWeapon.WEAPON_PRIMARY);
			float sx = ShooterCenterDesignX(p);
			bool shortRange = seed == SeedType.SEED_PUFFSHROOM || seed == SeedType.SEED_SCAREDYSHROOM || seed == SeedType.SEED_SEASHROOM;
			float best = float.MaxValue;
			foreach (CombatTarget t in Collect(p.mBoard, CombatTeam.Plant))
			{
				if (t.Row != row) continue;
				float dx = left ? sx - t.CenterX : t.CenterX - sx;
				if (dx <= 0f) continue;
				if (shortRange && dx > 255f) continue;
				if (dx < best) { best = dx; found = t; }
			}
			return found != null;
		}

		private static bool TryFindLob(Plant p, out CombatTarget found)
		{
			found = null;
			if (p == null || p.mBoard == null || p.mMindControlled || p.mDead) return false;
			if (!CombatTarget.HasAnyGridItems(p.mBoard)) return false;
			SeedType seed = p.mSeedType == SeedType.SEED_IMITATER ? p.mImitaterType : p.mSeedType;
			if (!IsLobSeed(seed)) return false;
			float sx = ShooterCenterDesignX(p);
			float best = float.MaxValue;
			foreach (CombatTarget t in Collect(p.mBoard, CombatTeam.Plant))
			{
				if (t.Row != p.mRow) continue;
				float dx = t.CenterX - sx;
				if (dx <= 0f) continue;
				if (dx < best) { best = dx; found = t; }
			}
			return found != null;
		}

		internal static bool HasFallbackTarget(Plant p, int row, PlantWeapon weapon)
		{
			CombatTarget t;
			if (TryFindStraight(p, row, weapon, out t)) return true;
			if (TryFindLob(p, out t)) return true;
			return false;
		}

		internal static bool HasThreepeaterFallback(Plant p)
		{
			if (p == null || p.mBoard == null) return false;
			CombatTarget t;
			for (int r = Math.Max(0, p.mRow - 1); r <= Math.Min(p.mRow + 1, ModNativeWorldApi.GetGridRows(p.mBoard) - 1); r++)
				if (r >= 0 && p.mBoard.RowCanHaveZombies(r) && TryFindStraight(p, r, PlantWeapon.WEAPON_PRIMARY, out t)) return true;
			return false;
		}

		internal static bool HasStarfruitFallback(Plant p)
		{
			if (p == null || p.mBoard == null || p.mMindControlled) return false;
			if (!CombatTarget.HasAnyGridItems(p.mBoard)) return false;
			float sx = ShooterCenterDesignX(p);
			foreach (CombatTarget t in Collect(p.mBoard, CombatTeam.Plant)) if (t.CenterX > sx) return true;
			return false;
		}

		internal static bool TryGetLobAim(Plant p, out float designX, out float designY)
		{
			designX = designY = 0f;
			CombatTarget t;
			if (!TryFindLob(p, out t)) return false;
			designX = t.CenterX; designY = t.CenterY;
			return true;
		}

		private static bool EffectiveSplashCandidate(Projectile p, CombatTarget t, int impactRow, CombatTeam team)
		{
			bool fireball = p.mProjectileType == ProjectileType.PROJECTILE_FIREBALL;
			// 溅射只命中攻击方敌对目标；物品按阵营矩阵，僵尸按原始弹道规则。
			if (!t.IsOpposite(team)) return false;
			if (t.Kind != CombatTargetKind.GridItem && t.Kind != CombatTargetKind.Zombie) return false;
			if (fireball)
			{
				if (t.Row != p.mRow) return false;
				TRect r = p.GetProjectileRect(); r.mWidth = 100;
				return GameConstants.GetRectOverlap(r, t.Rect) >= 0;
			}
			if (Math.Abs(t.Row - impactRow) > 1) return false;
			return GameConstants.GetRectOverlap(p.GetProjectileRect(), t.Rect) >= 0;
		}

		/// <summary>
		/// 溅射统一入口：可同时用于子弹命中僵尸或命中物品。original zombie path 对僵尸仍按原逻辑处理，
		/// 此方法负责补齐“僵尸 → 邻近敌物”和“物品 → 邻近僵尸/物品”的跨类型溅射，并保证同一目标不重复结算。
		/// </summary>
		internal static void ApplyCrossSplash(Projectile p, CombatTarget primary, bool includeZombies, bool includeItems, bool skipPrimary)
		{
			if (p == null || p.mBoard == null) return;
			CombatTeam team = CombatTarget.ProjectileTeam(p);
			if (team == CombatTeam.Neutral) return;
			ProjectileType type = p.mProjectileType;
			if (type != ProjectileType.PROJECTILE_MELON && type != ProjectileType.PROJECTILE_WINTERMELON && type != ProjectileType.PROJECTILE_FIREBALL) return;
			if (includeItems && !includeZombies && !CombatTarget.HasAnyGridItems(p.mBoard)) return;
			int damage = Math.Max(1, p.GetProjectileDef().mDamage);
			int impactRow = (type == ProjectileType.PROJECTILE_MELON || type == ProjectileType.PROJECTILE_WINTERMELON) && primary != null ? primary.Row : p.mRow;
			List<CombatTarget> candidates = new List<CombatTarget>();
			if (includeItems) candidates.AddRange(Collect(p.mBoard, team, true));
			if (includeZombies)
			{
				// 命中物品时由本入口同时向邻近敌方僵尸结算溅射；命中僵尸时旧路径已结算僵尸，只调用 includeItems=true 分支避免重复。
				foreach (CombatTarget z in CombatTarget.CollectZombies(p.mBoard)) if (z.IsOpposite(team)) candidates.Add(z);
			}
			List<CombatTarget> hit = new List<CombatTarget>();
			foreach (CombatTarget t in candidates)
			{
				if (skipPrimary && primary != null && ReferenceEquals(t.Raw, primary.Raw)) continue;
				if (!EffectiveSplashCandidate(p, t, impactRow, team)) continue;
				bool dup = false; foreach (CombatTarget e in hit) if (ReferenceEquals(e.Raw, t.Raw)) { dup = true; break; }
				if (!dup) hit.Add(t);
			}
			if (hit.Count == 0) return;
			int otherDamage = damage / 3;
			int cap = type == ProjectileType.PROJECTILE_FIREBALL ? damage : damage * 7;
			int total = otherDamage * hit.Count;
			if (total > cap && total > 0) otherDamage = Math.Max(1, damage * cap / (total * 3));
			for (int i = 0; i < hit.Count; i++)
			{
				CombatTarget t = hit[i];
				if (t.Kind == CombatTargetKind.GridItem || t.Kind == CombatTargetKind.Zombie) t.ApplyDamage(otherDamage, CombatDamageKind.Splash, p);
			}
		}

		private static void ApplyHit(Projectile p, CombatTarget primary)
		{
			int damage = Math.Max(1, p.GetProjectileDef().mDamage);
			ProjectileType type = p.mProjectileType;
			bool splash = type == ProjectileType.PROJECTILE_MELON || type == ProjectileType.PROJECTILE_WINTERMELON || type == ProjectileType.PROJECTILE_FIREBALL;
			primary.ApplyDamage(damage, CombatDamageKind.Projectile, p);
			if (splash) ApplyCrossSplash(p, primary, includeZombies: true, includeItems: true, skipPrimary: true);
			try { p.PlayImpactSound(null); } catch { }
			p.Die();
		}

		private static CombatTarget PickOverlap(Projectile p, bool lob)
		{
			// 每枚直射/未命中道具的抛射物每 tick 都进入这里；空物品表直接返回，避免 New List<CombatTarget>。
			if (!CombatTarget.HasAnyGridItems(p.mBoard)) return null;
			CombatTeam team = CombatTarget.ProjectileTeam(p);
			if (team == CombatTeam.Neutral) return null;
			TRect pr = p.GetProjectileRect();
			CombatTarget best = null; int bestOverlap = -1;
			foreach (CombatTarget t in Collect(p.mBoard, team, true))
			{
				if (!lob && t.Row != p.mRow) continue;
				int overlap = GameConstants.GetRectOverlap(pr, t.Rect);
				if (overlap < 0) continue;
				if (overlap > bestOverlap) { bestOverlap = overlap; best = t; }
			}
			return best;
		}

		internal static bool TryHitStraight(Projectile p)
		{
			if (p == null || p.mBoard == null || p.mDead) return false;
			if (p.mMotionType == ProjectileMotion.MOTION_LOBBED || p.mMotionType == ProjectileMotion.MOTION_HOMING) return false;
			CombatTarget hit = PickOverlap(p, false);
			if (hit == null) return false;
			ApplyHit(p, hit);
			return true;
		}

		internal static bool TryHitLob(Projectile p)
		{
			if (p == null || p.mBoard == null || p.mDead) return false;
			CombatTarget hit = PickOverlap(p, true);
			if (hit == null) return false;
			ApplyHit(p, hit);
			return true;
		}
	}
}
