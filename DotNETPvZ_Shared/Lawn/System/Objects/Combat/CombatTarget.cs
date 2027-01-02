using System;
using System.Collections.Generic;
using Lawn.Modding;
using Sexy;

namespace Lawn
{
	internal enum CombatTargetKind { None = 0, Zombie, Plant, GridItem }
	internal enum CombatTeam { Neutral = 0, Plant = 1, Zombie = 2 }
	internal enum CombatDamageKind { Generic = 0, Projectile = 1, Splash = 2, Bite = 3, Status = 4 }

	/// <summary>
	/// 统一受击对象适配层：把僵尸、植物、原生 GridItem、ModGridItem 统一成“阵营 + 有效矩形 + 当前生命 + ApplyDamage”。
	/// 新可受击类型只需在 FromRaw/Collect... 增加一个适配分支，索敌/溅射/伤害调用方不再逐个类型分支。
	/// </summary>
	internal sealed class CombatTarget
	{
		public CombatTargetKind Kind;
		public CombatTeam Team;
		public object Raw;
		public int Row, Col;
		public TRect Rect;        // 设计像素坐标，与 Projectile.GetProjectileRect / Zombie.GetZombieRect 同空间
		public float CenterX, CenterY;

		public bool IsGridItem { get { return this.Kind == CombatTargetKind.GridItem; } }
		public bool HasZombieInteraction(ModGridZombieInteraction flag)
		{
			return this.Kind == CombatTargetKind.GridItem && (ModGridItemCombatApi.GetZombieInteractions(this.Raw) & flag) == flag;
		}
		public int MaxHealth { get { return this.Kind == CombatTargetKind.GridItem ? ModGridItemCombatApi.GetMaxHealth(this.Raw) : this.Health; } }
		public bool AcceptsStatusEffects { get { return this.Kind == CombatTargetKind.Zombie || this.Kind == CombatTargetKind.Plant; } }
		public bool IsOpposite(CombatTeam attacker) { return attacker != CombatTeam.Neutral && this.Team != CombatTeam.Neutral && this.Team != attacker; }

		public bool IsValid
		{
			get
			{
				if (this.Raw == null) return false;
				switch (this.Kind)
				{
					case CombatTargetKind.Zombie:
					{
						Zombie z = this.Raw as Zombie;
						return z != null && !z.mDead && !z.IsDeadOrDying();
					}
					case CombatTargetKind.Plant:
					{
						Plant p = this.Raw as Plant;
						return p != null && !p.mDead && p.mPlantHealth > 0;
					}
					case CombatTargetKind.GridItem:
						return ModGridItemCombatApi.IsCombatItem(this.Raw);
					default: return false;
				}
			}
		}

		public int Health
		{
			get
			{
				if (!this.IsValid) return 0;
				if (this.Kind == CombatTargetKind.Zombie) return ((Zombie)this.Raw).mBodyHealth;
				if (this.Kind == CombatTargetKind.Plant) return ((Plant)this.Raw).mPlantHealth;
				return ModGridItemCombatApi.GetHealth(this.Raw);
			}
		}

		public static CombatTarget FromZombie(Zombie z)
		{
			if (z == null || z.mDead || z.IsDeadOrDying()) return null;
			TRect r = z.GetZombieRect();
			return new CombatTarget { Kind = CombatTargetKind.Zombie, Raw = z, Team = z.mMindControlled ? CombatTeam.Plant : CombatTeam.Zombie, Row = z.mRow, Col = -1, Rect = r, CenterX = r.mX + r.mWidth * 0.5f, CenterY = r.mY + r.mHeight * 0.5f };
		}

		public static CombatTarget FromPlant(Plant p)
		{
			if (p == null || p.mDead || p.mPlantHealth <= 0) return null;
			TRect r = p.GetPlantRect();
			return new CombatTarget { Kind = CombatTargetKind.Plant, Raw = p, Team = p.mMindControlled ? CombatTeam.Zombie : CombatTeam.Plant, Row = p.mRow, Col = p.mPlantCol, Rect = r, CenterX = r.mX + r.mWidth * 0.5f, CenterY = r.mY + r.mHeight * 0.5f };
		}

		public static CombatTarget FromGridItem(object raw)
		{
			if (raw == null || !ModGridItemCombatApi.IsCombatItem(raw)) return null;
			ModGridFaction f = ModGridItemCombatApi.GetFaction(raw);
			CombatTeam team = f == ModGridFaction.Plant ? CombatTeam.Plant : f == ModGridFaction.Zombie ? CombatTeam.Zombie : CombatTeam.Neutral;
			if (team == CombatTeam.Neutral) return null;
			if (raw is ModGridItem m)
			{
				int x = (int)Sexy.TodLib.DeterministicMath.Round(m.X), y = (int)Sexy.TodLib.DeterministicMath.Round(m.Y), w = Math.Max(1, m.Width), h = Math.Max(1, m.Height);
				return new CombatTarget { Kind = CombatTargetKind.GridItem, Raw = raw, Team = team, Row = m.GridY, Col = m.GridX, Rect = new TRect(x, y, w, h), CenterX = x + w * 0.5f, CenterY = y + h * 0.5f };
			}
			GridItem g = raw as GridItem;
			if (g == null) return null;
			Board b = g.mBoard;
			int gx = b != null ? ModNativeWorldApi.GridToDesignX(b, g.mGridX, g.mGridY) : g.mGridX * 80 + 140;
			int gy = b != null ? ModNativeWorldApi.GridToDesignY(b, g.mGridX, g.mGridY) : g.mGridY * 100 + 80;
			return new CombatTarget { Kind = CombatTargetKind.GridItem, Raw = raw, Team = team, Row = g.mGridY, Col = g.mGridX, Rect = new TRect(gx, gy, 80, 100), CenterX = gx + 40f, CenterY = gy + 50f };
		}

		/// <summary>物品是否会被指定阵营的攻击方命中/视为威胁目标（目标标志或弹道阻挡标志）。</summary>
		public bool AcceptsAttackFrom(CombatTeam attacker, bool projectile)
		{
			if (!this.IsOpposite(attacker) || this.Kind != CombatTargetKind.GridItem) return false;
			if (attacker == CombatTeam.Plant)
				return ModGridItemCombatApi.IsEnemyTarget(this.Raw) || (projectile && ModGridItemCombatApi.BlocksPlantProjectiles(this.Raw) && ModGridItemCombatApi.IsDestructible(this.Raw));
			if (attacker == CombatTeam.Zombie)
				return (ModGridItemCombatApi.IsTargetableByZombies(this.Raw) || (projectile && ModGridItemCombatApi.BlocksZombieProjectiles(this.Raw)) || (!projectile && ModGridItemCombatApi.BlocksZombieMovement(this.Raw))) && ModGridItemCombatApi.IsDestructible(this.Raw) && this.IsValid;
			return false;
		}

		public int ApplyDamage(int amount, CombatDamageKind kind, object source = null, uint flags = 0U)
		{
			if (!this.IsValid || amount <= 0) return 0;
			try
			{
				switch (this.Kind)
				{
					case CombatTargetKind.Zombie:
					{
						ModZombieDamageKind zk = kind == CombatDamageKind.Projectile || kind == CombatDamageKind.Splash ? ModZombieDamageKind.Projectile : kind == CombatDamageKind.Bite ? ModZombieDamageKind.Special : ModZombieDamageKind.Generic;
						return ModZombieDamageApi.Damage(this.Raw, amount, zk, source, flags);
					}
					case CombatTargetKind.Plant:
					{
						ModPlantDamageKind pk = kind == CombatDamageKind.Projectile || kind == CombatDamageKind.Splash ? ModPlantDamageKind.Projectile : kind == CombatDamageKind.Bite ? ModPlantDamageKind.ZombieBite : ModPlantDamageKind.Special;
						return ModPlantDamageApi.Apply((Plant)this.Raw, amount, pk, source, flags);
					}
					case CombatTargetKind.GridItem:
						return ModGridItemCombatApi.Damage(this.Raw, amount, source);
					default: return 0;
				}
			}
			catch { return 0; }
		}

		/// <summary>枚举棋盘所有当前可被指定阵营攻击的格位物品（统一原生/自定义，按设计坐标矩形）。</summary>
		public static List<CombatTarget> CollectEnemyGridItems(Board b, CombatTeam attacker, bool projectile)
		{
			List<CombatTarget> list = new List<CombatTarget>();
			if (b == null) return list;
			try { if (b.mGridItems != null) foreach (GridItem g in b.mGridItems) { CombatTarget t = FromGridItem(g); if (t != null && t.AcceptsAttackFrom(attacker, projectile)) list.Add(t); } } catch { }
			try { if (b.mModGridItems != null) foreach (ModGridItem m in b.mModGridItems) { CombatTarget t = FromGridItem(m); if (t != null && t.AcceptsAttackFrom(attacker, projectile)) list.Add(t); } } catch { }
			return list;
		}

		/// <summary>棋盘是否至少有一个格位物品（原生或自定义）。供逐僵尸/逐弹道入口在空棋盘零分配早退。</summary>
		internal static bool HasAnyGridItems(Board b)
		{
			return b != null && ((b.mGridItems != null && b.mGridItems.Count != 0) || (b.mModGridItems != null && b.mModGridItems.Count != 0));
		}

		/// <summary>投射物统一阵营：倒戈植物/僵尸原生弹为 Zombie；普通植物弹、火球、西瓜等为 Plant。未识别默认 Neutral。</summary>
		public static CombatTeam ProjectileTeam(Projectile p)
		{
			if (p == null) return CombatTeam.Neutral;
			if (p.mFromCharmedPlant) return CombatTeam.Zombie;
			ProjectileType type = p.mProjectileType;
			if (type == ProjectileType.PROJECTILE_ZOMBIE_PEA || type == ProjectileType.PROJECTILE_ZOMBIE_PEA_MIND_CONTROL || type == ProjectileType.PROJECTILE_BASKETBALL) return CombatTeam.Zombie;
			ModProjectileDefinition md = ModContentRegistry.GetProjectileDefinition((int)type);
			if (md != null && md.FromZombie) return CombatTeam.Zombie;
			return CombatTeam.Plant;
		}

		public static List<CombatTarget> CollectZombies(Board b)
		{
			List<CombatTarget> list = new List<CombatTarget>();
			if (b == null || b.mZombies == null) return list;
			foreach (Zombie z in b.mZombies) { CombatTarget t = FromZombie(z); if (t != null) list.Add(t); }
			return list;
		}

		/// <summary>哪些僵尸会被植物方实体格位障碍挡住并啃咬：普通步行/啃咬型；撑杆、跳跳、海豚、驾车、投石车、巨人、蹦极、气球、雪橇、矿工、梯子等原版越障/碾压/特殊移动单位直接越过或摧毁，不进入此分支。</summary>
		public static bool CanZombieBiteGridObstacle(Zombie z)
		{
			if (z == null || z.mDead || z.mMindControlled || !z.mHasHead) return false;
			switch (z.mZombieType)
			{
				case ZombieType.ZOMBIE_POLEVAULTER:
				case ZombieType.ZOMBIE_POGO:
				case ZombieType.ZOMBIE_DOLPHIN_RIDER:
				case ZombieType.ZOMBIE_ZAMBONI:
				case ZombieType.ZOMBIE_BOBSLED:
				case ZombieType.ZOMBIE_CATAPULT:
				case ZombieType.ZOMBIE_GARGANTUAR:
				case ZombieType.ZOMBIE_REDEYE_GARGANTUAR:
				case ZombieType.ZOMBIE_BOSS:
				case ZombieType.ZOMBIE_DIGGER:
				case ZombieType.ZOMBIE_BUNGEE:
				case ZombieType.ZOMBIE_BALLOON:
				case ZombieType.ZOMBIE_LADDER:
				case ZombieType.ZOMBIE_CACHED_POLEVAULTER_WITH_POLE:
					return false;
				default: return !z.IsFlying();
			}
		}

		/// <summary>找出行内已进入僵尸啃咬攻击框的最近植物方实体障碍（BlocksZombieMovement），返回统一 CombatTarget 供帧伤结算。</summary>
		public static CombatTarget FindBlockingGridObstacle(Zombie z)
		{
			if (!CanZombieBiteGridObstacle(z) || z.mBoard == null) return null;
			// 绝大多数普通/无尽前中期与压力棋盘没有格位物品。空集合无需计算攻击框，更不必分配候选列表。
			if (!HasAnyGridItems(z.mBoard)) return null;
			TRect bite = z.GetZombieAttackRect();
			CombatTarget best = null;
			foreach (CombatTarget t in CollectEnemyGridItems(z.mBoard, CombatTeam.Zombie, false))
			{
				if (t.Row != z.mRow || !t.IsValid || !t.HasZombieInteraction(ModGridZombieInteraction.WalkersStopAndBite)) continue;
				if (GameConstants.GetRectOverlap(bite, t.Rect) < 20) continue;
				if (best == null || t.Rect.mX > best.Rect.mX) best = t;
			}
			return best;
		}

		/// <summary>按交互标志查找行内进入攻击框的植物方障碍（碾压/投石车等）。</summary>
		public static CombatTarget FindObstacleForZombie(Zombie z, ModGridZombieInteraction required)
		{
			if (z == null || z.mBoard == null || z.mDead) return null;
			if (!HasAnyGridItems(z.mBoard)) return null;
			TRect rect = z.GetZombieAttackRect();
			CombatTarget best = null;
			foreach (CombatTarget t in CollectEnemyGridItems(z.mBoard, CombatTeam.Zombie, false))
			{
				if (t.Row != z.mRow || !t.IsValid || !t.HasZombieInteraction(required)) continue;
				if (GameConstants.GetRectOverlap(rect, t.Rect) < 1) continue;
				if (best == null || t.Rect.mX > best.Rect.mX) best = t;
			}
			return best;
		}

		public int DestroyObstacle(object source = null) { return this.IsValid ? this.ApplyDamage(Math.Max(1, this.Health), CombatDamageKind.Generic, source) : 0; }
	}
}
