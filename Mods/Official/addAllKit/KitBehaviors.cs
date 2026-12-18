// ============================================================================
// 参数化行为配方（独立 add_all_kit，不进入纯 API add_all）
// 所有数值/条件/回调都由调用方提供；仅封装通用「计时器/条件/动作」机制。
// ============================================================================
using System;
using Lawn.Modding;
using PvZ.Modding.AddAll;

namespace PvZ.Modding.AddAllKit
{
	public sealed class KitBehaviors
	{
		internal KitBehaviors() { }

		public ModPlantBehaviour PeriodicFire(int intervalTicks, Func<ModPlantContext, bool> shouldFire, int projectileType, int initialDelay = -1, int shots = 1, Action<ModPlantContext> onFire = null)
		{
			return new PeriodicFireRecipe(intervalTicks, shouldFire, projectileType, null, initialDelay, shots, onFire);
		}
		public ModPlantBehaviour PeriodicFire(int intervalTicks, Func<ModPlantContext, bool> shouldFire, ProjectileHandle projectile, int initialDelay = -1, int shots = 1, Action<ModPlantContext> onFire = null)
		{
			return new PeriodicFireRecipe(intervalTicks, shouldFire, projectile.Value, projectile.Id, initialDelay, shots, onFire);
		}
		public ModPlantBehaviour PeriodicFire(int intervalTicks, Func<ModPlantContext, bool> shouldFire, string projectileId, int initialDelay = -1, int shots = 1, Action<ModPlantContext> onFire = null)
		{
			return new PeriodicFireRecipe(intervalTicks, shouldFire, -1, projectileId, initialDelay, shots, onFire);
		}

		public ModPlantBehaviour SunProducer(int amount, int intervalTicks, int initialDelay = -1)
		{
			return new SunProducerRecipe(amount, intervalTicks, initialDelay);
		}

		public ModZombieBehaviour Summoner(int archetypeId, int everyTicks, int maxAlive = 0, Action<string> log = null)
		{
			return new SummonerRecipe(archetypeId, null, everyTicks, maxAlive, log);
		}
		public ModZombieBehaviour Summoner(ZombieHandle archetype, int everyTicks, int maxAlive = 0, Action<string> log = null)
		{
			return new SummonerRecipe(archetype.Value, archetype.Id, everyTicks, maxAlive, log);
		}
		public ModZombieBehaviour Summoner(string archetypeId, int everyTicks, int maxAlive = 0, Action<string> log = null)
		{
			return new SummonerRecipe(-1, archetypeId, everyTicks, maxAlive, log);
		}

		public ModZombieBehaviour DamageCap(int maxPerHit)
		{
			return new DamageCapRecipe(maxPerHit);
		}

		/// <summary>周期远程攻击僵尸行为：每 everyTicks 计时到点且条件满足时从自身发射子弹（偏移由调用方给出）。</summary>
		public ModZombieBehaviour PeriodicProjectile(int intervalTicks, Func<ModZombieContext, bool> shouldFire, int projectileType, int offsetX = -10, int offsetY = 18)
		{
			return new PeriodicProjectileRecipe(intervalTicks, shouldFire, projectileType, offsetX, offsetY);
		}

		public ModZombieBehaviour Deathrattle(Action<ModZombieContext> onDeath)
		{
			return new DeathrattleRecipe(onDeath);
		}

		public ModZombieBehaviour Compose(params ModZombieBehaviour[] behaviours)
		{
			return new ZombieCompositeRecipe(behaviours);
		}

		public ModPlantBehaviour ComposePlant(params ModPlantBehaviour[] behaviours)
		{
			return new PlantCompositeRecipe(behaviours);
		}
	}

	internal sealed class PeriodicFireRecipe : ModPlantBehaviour
	{
		private readonly int mInterval, mShots, mInitialDelay, mOnFireEvery;
		private readonly Func<ModPlantContext, bool> mShouldFire;
		private readonly Action<ModPlantContext> mOnFire;
		private int mProjectileType;
		private readonly string mProjectileId;
		internal PeriodicFireRecipe(int every, Func<ModPlantContext, bool> shouldFire, int projectileType, string projectileId, int initialDelay, int shots, Action<ModPlantContext> onFire)
		{
			this.mInterval = Math.Max(1, every); this.mShouldFire = shouldFire; this.mProjectileType = projectileType; this.mProjectileId = projectileId;
			this.mInitialDelay = initialDelay; this.mShots = Math.Max(1, Math.Min(ModContentLimits.MaxShotsPerAttack, shots)); this.mOnFire = onFire;
		}
		private int ResolveProjectile()
		{
			if (this.mProjectileType >= 0 && (this.mProjectileType < ModContentLimits.ProjectileBase || ModContentRegistry.IsProjectileActive(this.mProjectileType))) return this.mProjectileType;
			if (!string.IsNullOrEmpty(this.mProjectileId))
			{
				int t;
				if (ModContentRegistry.TryGetProjectileTypeById(this.mProjectileId, out t) && ModContentRegistry.IsProjectileActive(t)) { this.mProjectileType = t; return t; }
				throw new InvalidOperationException("PeriodicFire 引用的子弹未注册或已停用: " + this.mProjectileId);
			}
			throw new InvalidOperationException("PeriodicFire 需要有效 projectileType/ProjectileHandle/字符串 Id");
		}
		public override void OnInitialize(ModPlantContext theCtx) { theCtx.Timer = this.mInitialDelay >= 0 ? this.mInitialDelay : Math.Max(0, this.mInterval / 2); }
		public override void OnTick(ModPlantContext theCtx)
		{
			if (theCtx.Timer > 0) theCtx.Timer--;
			if (theCtx.Timer > 0) return;
			if (this.mShouldFire != null && !this.mShouldFire(theCtx)) return;
			this.mProjectileType = this.ResolveProjectile();
			theCtx.Timer = this.mInterval;
			for (int i = 0; i < this.mShots; i++) theCtx.FireProjectileFromMouth(this.mProjectileType);
			if (this.mOnFire != null) this.mOnFire(theCtx);
		}
	}

	internal sealed class SunProducerRecipe : ModPlantBehaviour
	{
		private readonly int mAmount, mInterval, mInitialDelay;
		internal SunProducerRecipe(int amount, int every, int initialDelay) { this.mAmount = amount; this.mInterval = Math.Max(1, every); this.mInitialDelay = initialDelay; }
		public override void OnInitialize(ModPlantContext theCtx) { theCtx.Timer2 = this.mInitialDelay >= 0 ? this.mInitialDelay : Math.Max(1, this.mInterval / 3); }
		public override void OnTick(ModPlantContext theCtx)
		{
			if (theCtx.Timer2 > 0) theCtx.Timer2--;
			if (theCtx.Timer2 > 0) return;
			theCtx.Timer2 = this.mInterval;
			theCtx.ProduceSun(this.mAmount);
		}
	}

	internal sealed class SummonerRecipe : ModZombieBehaviour
	{
		private readonly int mEvery, mMaxAlive;
		private readonly Action<string> mLog;
		private int mArchetypeId;
		private readonly string mArchetypeKey;
		internal SummonerRecipe(int archetypeId, string archetypeKey, int every, int maxAlive, Action<string> log)
		{
			this.mArchetypeId = archetypeId; this.mArchetypeKey = archetypeKey; this.mEvery = Math.Max(1, every); this.mMaxAlive = Math.Max(0, maxAlive); this.mLog = log;
		}
		private int ResolveArchetype()
		{
			if (this.mArchetypeId > 0 && ModContentRegistry.IsZombieArchetypeActive(this.mArchetypeId)) return this.mArchetypeId;
			if (!string.IsNullOrEmpty(this.mArchetypeKey))
			{
				int id;
				if (ModContentRegistry.TryGetZombieArchetypeId(this.mArchetypeKey, out id) && ModContentRegistry.IsZombieArchetypeActive(id)) { this.mArchetypeId = id; return id; }
				throw new InvalidOperationException("Summoner 引用的僵尸原型未注册或已停用: " + this.mArchetypeKey);
			}
			throw new InvalidOperationException("Summoner 需要有效 archetypeId/ZombieHandle/字符串 Id");
		}
		public override void OnSpawn(ModZombieContext theCtx) { theCtx.Timer = 0; }
		public override void OnUpdate(ModZombieContext theCtx)
		{
			if (theCtx.IsDead) return;
			theCtx.Timer++;
			if (theCtx.Timer < this.mEvery) return;
			int id = this.ResolveArchetype();
			if (this.mMaxAlive > 0 && theCtx.CountZombiesByArchetype(id) >= this.mMaxAlive) return;
			theCtx.Timer = 0;
			object minion = theCtx.SpawnZombieAtSelf(id);
			if (minion != null && this.mLog != null) this.mLog("Summoner 在 X=" + (int)theCtx.X + " row=" + theCtx.Row + " 召唤原型 " + id);
		}
	}

	internal sealed class DamageCapRecipe : ModZombieBehaviour
	{
		private readonly int mMax;
		internal DamageCapRecipe(int maxPerHit) { this.mMax = maxPerHit; }
		public override bool OnTakeDamage(ModZombieContext theCtx, ref int theDamage, ref uint theDamageFlags)
		{
			if (this.mMax > 0 && theDamage > this.mMax) theDamage = this.mMax;
			return false;
		}
	}

	internal sealed class DeathrattleRecipe : ModZombieBehaviour
	{
		private readonly Action<ModZombieContext> mOnDeath;
		internal DeathrattleRecipe(Action<ModZombieContext> onDeath) { this.mOnDeath = onDeath; }
		public override void OnDeath(ModZombieContext theCtx) { if (this.mOnDeath != null) this.mOnDeath(theCtx); }
	}

	internal sealed class PeriodicProjectileRecipe : ModZombieBehaviour
	{
		private readonly int mInterval, mProjectileType, mOffsetX, mOffsetY;
		private readonly Func<ModZombieContext, bool> mShouldFire;
		internal PeriodicProjectileRecipe(int every, Func<ModZombieContext, bool> shouldFire, int projectileType, int offsetX, int offsetY)
		{
			this.mInterval = Math.Max(1, every); this.mShouldFire = shouldFire; this.mProjectileType = projectileType; this.mOffsetX = offsetX; this.mOffsetY = offsetY;
		}
		public override void OnSpawn(ModZombieContext theCtx) { theCtx.Timer = 0; }
		public override void OnUpdate(ModZombieContext theCtx)
		{
			if (theCtx.IsDead) return;
			theCtx.Timer++;
			if (theCtx.Timer < this.mInterval) return;
			if (this.mShouldFire != null && !this.mShouldFire(theCtx)) return;
			theCtx.Timer = 0;
			theCtx.FireProjectile(this.mProjectileType, this.mOffsetX, this.mOffsetY);
		}
	}

	internal sealed class ZombieCompositeRecipe : ModZombieBehaviour
	{
		private readonly ModZombieBehaviour[] mItems;
		internal ZombieCompositeRecipe(ModZombieBehaviour[] items) { this.mItems = items ?? new ModZombieBehaviour[0]; }
		private void Safe(Action<ModZombieBehaviour> action, string what)
		{
			for (int i = 0; i < this.mItems.Length; i++)
			{
				if (this.mItems[i] == null) continue;
				try { action(this.mItems[i]); } catch (Exception ex) { Console.WriteLine("[add_all_kit] " + what + " 配方异常（已隔离）: " + ex.Message); }
			}
		}
		public override void OnSpawn(ModZombieContext c) { this.Safe(b => b.OnSpawn(c), "OnSpawn"); }
		public override void OnUpdate(ModZombieContext c) { this.Safe(b => b.OnUpdate(c), "OnUpdate"); }
		public override void OnDeath(ModZombieContext c) { this.Safe(b => b.OnDeath(c), "OnDeath"); }
		public override bool OnTakeDamage(ModZombieContext c, ref int damage, ref uint flags)
		{
			bool cancel = false;
			for (int i = 0; i < this.mItems.Length; i++)
			{
				if (this.mItems[i] == null) continue;
				try { if (this.mItems[i].OnTakeDamage(c, ref damage, ref flags)) cancel = true; }
				catch (Exception ex) { Console.WriteLine("[add_all_kit] OnTakeDamage 配方异常（已隔离）: " + ex.Message); }
			}
			return cancel;
		}
	}

	internal sealed class PlantCompositeRecipe : ModPlantBehaviour
	{
		private readonly ModPlantBehaviour[] mItems;
		internal PlantCompositeRecipe(ModPlantBehaviour[] items) { this.mItems = items ?? new ModPlantBehaviour[0]; }
		private void Safe(Action<ModPlantBehaviour> action, string what)
		{
			for (int i = 0; i < this.mItems.Length; i++)
			{
				if (this.mItems[i] == null) continue;
				try { action(this.mItems[i]); } catch (Exception ex) { Console.WriteLine("[add_all_kit] " + what + " 配方异常（已隔离）: " + ex.Message); }
			}
		}
		public override void OnInitialize(ModPlantContext c) { this.Safe(b => b.OnInitialize(c), "OnInitialize"); }
		public override void OnTick(ModPlantContext c) { this.Safe(b => b.OnTick(c), "OnTick"); }
		public override void OnDie(ModPlantContext c) { this.Safe(b => b.OnDie(c), "OnDie"); }
		public override void OnClick(ModPlantContext c) { this.Safe(b => b.OnClick(c), "OnClick"); }
		public override void OnFormEnter(ModPlantContext c, int oldForm, int newForm) { this.Safe(b => b.OnFormEnter(c, oldForm, newForm), "OnFormEnter"); }
		public override void OnFormExit(ModPlantContext c, int oldForm, int nextForm) { this.Safe(b => b.OnFormExit(c, oldForm, nextForm), "OnFormExit"); }
		public override void OnFire(ModPlantContext c, ref int projectileType, ref int shots)
		{
			for (int i = 0; i < this.mItems.Length; i++)
			{
				if (this.mItems[i] == null) continue;
				try { this.mItems[i].OnFire(c, ref projectileType, ref shots); }
				catch (Exception ex) { Console.WriteLine("[add_all_kit] OnFire 配方异常（已隔离）: " + ex.Message); }
			}
		}
	}
}
