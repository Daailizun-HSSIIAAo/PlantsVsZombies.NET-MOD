using System;
using Lawn;

namespace Lawn.Modding
{
	/// <summary>格位物品阵营：以植物视角定义。Zombie 即植物方的敌方，可被植物索敌与攻击。</summary>
	public enum ModGridFaction
	{
		Neutral = 0,
		Plant = 1,
		Zombie = 2
	}

	/// <summary>植物方实体格位障碍可配置的僵尸交互位掩码。默认 None；植物方土壁启用全部适配。</summary>
	[Flags]
	public enum ModGridZombieInteraction
	{
		None = 0,
		WalkersStopAndBite = 1,
		PoleVaultOver = 2,
		DolphinOver = 4,
		PogoJumpOver = 8,
		LadderPlace = 16,
		CatapultTarget = 32,
		GargantuarSmash = 64,
		VehicleCrush = 128,
		BossFireCrush = 256,
		BossIceCrush = 512,
		AllPlantWall = WalkersStopAndBite | PoleVaultOver | DolphinOver | PogoJumpOver | LadderPlace | CatapultTarget | GargantuarSmash | VehicleCrush | BossFireCrush | BossIceCrush
	}

	/// <summary>
	/// 原生 GridItem 与 ModGridItem 共用的统一战斗元数据 API。
	/// 默认全部为 Neutral、不可破坏、不可被植物索敌；原版自带物品默认保持该状态。
	/// 只有显式配置为 Zombie 阵营、可破坏、可索敌且 Health&gt;0 的物品才会进入植物弹道目标。
	/// </summary>
	public static class ModGridItemCombatApi
	{
		private static bool Resolve(object theItem, out GridItem native, out ModGridItem custom)
		{
			native = null; custom = null;
			if (theItem is ModGridItem m) { custom = m; return true; }
			if (theItem is ModNativeGridItemHandle h && h.mItem != null) { native = h.mItem; return true; }
			if (theItem is GridItem g) { native = g; return true; }
			return false;
		}

		public static bool IsValid(object theItem)
		{
			if (!Resolve(theItem, out GridItem g, out ModGridItem m)) return false;
			return m != null ? m.IsValid : (g != null && !g.mDead);
		}

		public static ModGridFaction GetFaction(object theItem)
		{
			if (!Resolve(theItem, out GridItem g, out ModGridItem m)) return ModGridFaction.Neutral;
			return m != null ? m.Faction : g.mFaction;
		}

		public static bool IsDestructible(object theItem)
		{
			if (!Resolve(theItem, out GridItem g, out ModGridItem m)) return false;
			return m != null ? m.Destructible : g.mDestructible;
		}

		public static bool IsTargetable(object theItem)
		{
			if (!Resolve(theItem, out GridItem g, out ModGridItem m)) return false;
			return m != null ? m.TargetableByPlants : g.mTargetableByPlants;
		}

		public static int GetHealth(object theItem)
		{
			if (!Resolve(theItem, out GridItem g, out ModGridItem m)) return 0;
			return m != null ? m.Health : g.mHealth;
		}

		public static bool IsTargetableByZombies(object theItem)
		{
			if (!Resolve(theItem, out GridItem g, out ModGridItem m)) return false;
			return m != null ? m.TargetableByZombies : g.mTargetableByZombies;
		}
		public static bool BlocksZombieMovement(object theItem)
		{
			if (!Resolve(theItem, out GridItem g, out ModGridItem m)) return false;
			return m != null ? m.BlocksZombieMovement : g.mBlocksZombieMovement;
		}
		public static bool BlocksPlantProjectiles(object theItem)
		{
			if (!Resolve(theItem, out GridItem g, out ModGridItem m)) return false;
			return m != null ? m.BlocksPlantProjectiles : g.mBlocksPlantProjectiles;
		}
		public static bool BlocksZombieProjectiles(object theItem)
		{
			if (!Resolve(theItem, out GridItem g, out ModGridItem m)) return false;
			return m != null ? m.BlocksZombieProjectiles : g.mBlocksZombieProjectiles;
		}
		public static ModGridZombieInteraction GetZombieInteractions(object theItem)
		{
			if (!Resolve(theItem, out GridItem g, out ModGridItem m)) return ModGridZombieInteraction.None;
			return m != null ? m.ZombieInteractions : g.mZombieInteractions;
		}
		public static void SetZombieInteractions(object theItem, ModGridZombieInteraction interactions) { if (Resolve(theItem, out GridItem g, out ModGridItem m)) { if (m != null) m.ZombieInteractions = interactions; else g.mZombieInteractions = interactions; } }
		public static void SetTargetableByZombies(object theItem, bool value) { if (Resolve(theItem, out GridItem g, out ModGridItem m)) { if (m != null) m.TargetableByZombies = value; else g.mTargetableByZombies = value; } }
		public static void SetBlocksZombieMovement(object theItem, bool value) { if (Resolve(theItem, out GridItem g, out ModGridItem m)) { if (m != null) m.BlocksZombieMovement = value; else g.mBlocksZombieMovement = value; } }
		public static void SetProjectileBlocking(object theItem, bool plantProjectiles, bool zombieProjectiles) { if (Resolve(theItem, out GridItem g, out ModGridItem m)) { if (m != null) { m.BlocksPlantProjectiles = plantProjectiles; m.BlocksZombieProjectiles = zombieProjectiles; } else { g.mBlocksPlantProjectiles = plantProjectiles; g.mBlocksZombieProjectiles = zombieProjectiles; } } }

		public static int GetMaxHealth(object theItem)
		{
			if (!Resolve(theItem, out GridItem g, out ModGridItem m)) return 0;
			return m != null ? m.MaxHealth : g.mMaxHealth;
		}

		/// <summary>是否为植物方当前可索敌、可被弹道伤害的敌方格位物品。</summary>
		public static bool IsEnemyTarget(object theItem)
		{
			if (!Resolve(theItem, out GridItem g, out ModGridItem m)) return false;
			if (m != null) return m.IsValid && m.Faction == ModGridFaction.Zombie && m.Destructible && m.TargetableByPlants && m.Health > 0;
			return g != null && !g.mDead && g.mFaction == ModGridFaction.Zombie && g.mDestructible && g.mTargetableByPlants && g.mHealth > 0;
		}

		/// <summary>是否为任一参战方：非中立、可破坏、有血量且仍存活（供统一 CombatTarget 枚举；实际是否可被打还需按攻击方检查目标/阻挡标志）。</summary>
		public static bool IsCombatItem(object theItem)
		{
			if (!Resolve(theItem, out GridItem g, out ModGridItem m)) return false;
			if (m != null) return m.IsValid && m.Faction != ModGridFaction.Neutral && m.Destructible && m.Health > 0;
			return g != null && !g.mDead && g.mFaction != ModGridFaction.Neutral && g.mDestructible && g.mHealth > 0;
		}

		public static void SetFaction(object theItem, ModGridFaction faction)
		{
			if (!Resolve(theItem, out GridItem g, out ModGridItem m)) return;
			if (m != null) m.Faction = faction; else g.mFaction = faction;
		}

		public static void SetDestructible(object theItem, bool destructible)
		{
			if (!Resolve(theItem, out GridItem g, out ModGridItem m)) return;
			if (m != null) m.Destructible = destructible; else g.mDestructible = destructible;
		}

		public static void SetTargetable(object theItem, bool targetable)
		{
			if (!Resolve(theItem, out GridItem g, out ModGridItem m)) return;
			if (m != null) m.TargetableByPlants = targetable; else g.mTargetableByPlants = targetable;
		}

		public static void SetHealth(object theItem, int health, int maxHealth = -1)
		{
			if (!Resolve(theItem, out GridItem g, out ModGridItem m)) return;
			if (m != null) { if (maxHealth > 0) m.MaxHealth = maxHealth; m.Health = Math.Max(0, Math.Min(Math.Max(1, m.MaxHealth), health)); }
			else { if (maxHealth > 0) g.mMaxHealth = maxHealth; g.mHealth = Math.Max(0, Math.Min(Math.Max(1, g.mMaxHealth), health)); }
		}

		/// <summary>一次配置完整战斗元数据。maxHealth&lt;=0 时取 health；health 可为0（已耗尽但仍可稍后 SetHealth 复活值）。</summary>
		public static void Configure(object theItem, ModGridFaction faction, bool destructible, bool targetableByPlants, int health, int maxHealth = -1, bool targetableByZombies = false, bool blocksZombieMovement = false, bool blocksPlantProjectiles = false, bool blocksZombieProjectiles = false, ModGridZombieInteraction zombieInteractions = ModGridZombieInteraction.None)
		{
			if (!Resolve(theItem, out GridItem g, out ModGridItem m)) return;
			int max = maxHealth > 0 ? maxHealth : Math.Max(1, health);
			int hp = Math.Max(0, Math.Min(max, health));
			if (m != null) { m.Faction = faction; m.Destructible = destructible; m.TargetableByPlants = targetableByPlants; m.TargetableByZombies = targetableByZombies; m.BlocksZombieMovement = blocksZombieMovement; m.BlocksPlantProjectiles = blocksPlantProjectiles; m.BlocksZombieProjectiles = blocksZombieProjectiles; m.ZombieInteractions = zombieInteractions; m.MaxHealth = max; m.Health = hp; }
			else { g.mFaction = faction; g.mDestructible = destructible; g.mTargetableByPlants = targetableByPlants; g.mTargetableByZombies = targetableByZombies; g.mBlocksZombieMovement = blocksZombieMovement; g.mBlocksPlantProjectiles = blocksPlantProjectiles; g.mBlocksZombieProjectiles = blocksZombieProjectiles; g.mZombieInteractions = zombieInteractions; g.mMaxHealth = max; g.mHealth = hp; }
		}

		/// <summary>对可破坏物品结算伤害并返回实际扣除值；耗尽时走其原有移除流程。</summary>
		public static int Damage(object theItem, int amount, object source = null)
		{
			if (amount <= 0 || !Resolve(theItem, out GridItem g, out ModGridItem m)) return 0;
			if (m != null)
			{
				if (!m.IsValid || !m.Destructible || m.Health <= 0) return 0;
				int dealt = Math.Min(m.Health, amount); m.Health -= dealt;
				try { m.mDefinition?.Behaviour?.OnDamaged(m, dealt, source); } catch { }
				if (m.Health <= 0) m.Remove();
				return dealt;
			}
			if (g == null || g.mDead || !g.mDestructible || g.mHealth <= 0) return 0;
			int nativeDealt = Math.Min(g.mHealth, amount); g.mHealth -= nativeDealt;
			if (g.mHealth <= 0) g.GridItemDie();
			return nativeDealt;
		}
	}
}
