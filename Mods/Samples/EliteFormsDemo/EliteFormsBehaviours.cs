using System;
using Lawn.Modding;

namespace EliteForms
{
	/// <summary>可复用的高级僵尸行为：按固定间隔在自身当前位置召唤指定原型，限制同时存活数，可选单次受伤封顶。</summary>
	public sealed class PeriodicSummonBehaviour : ModZombieBehaviour
	{
		private readonly int mMinionArchetypeId;
		private readonly int mInterval;
		private readonly int mMaxAlive;
		private readonly int mDamageCap;
		private readonly Action<string> mLog;
		private int mSummoned;
		private int mBlocked;

		public PeriodicSummonBehaviour(int theMinionArchetypeId, int theIntervalTicks, int theMaxAlive, int theDamageCap = 0, Action<string> theLog = null)
		{
			this.mMinionArchetypeId = theMinionArchetypeId;
			this.mInterval = Math.Max(1, theIntervalTicks);
			this.mMaxAlive = Math.Max(1, theMaxAlive);
			this.mDamageCap = Math.Max(0, theDamageCap);
			this.mLog = theLog;
		}

		private void Log(string theLine)
		{
			if (this.mLog != null) { try { this.mLog(theLine); } catch { } }
		}

		public override void OnSpawn(ModZombieContext theCtx)
		{
			theCtx.Timer = 0;
			this.Log("周期召唤行为 OnSpawn：初始位置 X=" + (int)theCtx.X + " row=" + theCtx.Row + "，每 " + this.mInterval + " tick 原地召唤，最多同时 " + this.mMaxAlive + " 只");
		}

		public override void OnUpdate(ModZombieContext theCtx)
		{
			if (theCtx.IsDead) return;
			theCtx.Timer++;
			if (theCtx.Timer < this.mInterval) return;
			theCtx.Timer = 0;
			int alive = theCtx.CountZombiesByArchetype(this.mMinionArchetypeId);
			if (alive >= this.mMaxAlive)
			{
				this.mBlocked++;
				return;
			}
			int atX = (int)theCtx.X;
			int row = theCtx.Row;
			object minion = theCtx.SpawnZombieAtSelf(this.mMinionArchetypeId);
			if (minion != null)
			{
				this.mSummoned++;
				this.Log("周期召唤行为 OnUpdate：在自身位置 X=" + atX + " row=" + row + " 召唤仆从（当前存活 " + (alive + 1) + "/" + this.mMaxAlive + "，本实例累计 " + this.mSummoned + " 只）");
			}
		}

		public override bool OnTakeDamage(ModZombieContext theCtx, ref int theDamage, ref uint theDamageFlags)
		{
			if (this.mDamageCap > 0 && theDamage > this.mDamageCap) theDamage = this.mDamageCap;
			return false;
		}

		public override void OnDeath(ModZombieContext theCtx)
		{
			this.Log("周期召唤行为 OnDeath：X=" + (int)theCtx.X + "，本实例累计召唤 " + this.mSummoned + " 只，受上限拦截 " + this.mBlocked + " 次");
		}
	}

	/// <summary>可复用的植物/形态自动行为：读取形态定义中的阳光、攻速、连发、子弹字段并用 ctx 计时器执行（引擎不再内置这些规则）。</summary>
	public sealed class AutoPlantFormBehaviour : ModPlantBehaviour
	{
		private readonly int mSunProduction, mSunInterval, mAttackInterval, mShots, mProjectileType;

		public AutoPlantFormBehaviour(ModPlantFormDefinition theForm)
		{
			if (theForm == null) throw new ArgumentNullException("theForm");
			this.mSunProduction = theForm.SunProduction;
			this.mSunInterval = Math.Max(1, theForm.SunInterval);
			this.mAttackInterval = Math.Max(0, theForm.AttackInterval);
			this.mShots = Math.Max(1, Math.Min(8, theForm.ShotsPerAttack));
			this.mProjectileType = theForm.ProjectileType;
		}

		public override void OnInitialize(ModPlantContext theCtx)
		{
			theCtx.Timer = this.mSunProduction > 0 ? Math.Max(1, this.mSunInterval / 3) : 0;
			theCtx.Timer2 = this.mAttackInterval > 0 ? Math.Max(0, this.mAttackInterval / 2) : 0;
		}

		public override void OnFormEnter(ModPlantContext theCtx, int theOldForm, int theNewForm)
		{
			theCtx.Timer = this.mSunProduction > 0 ? Math.Max(1, this.mSunInterval / 3) : 0;
			theCtx.Timer2 = 0;
		}

		public override void OnTick(ModPlantContext theCtx)
		{
			if (this.mSunProduction > 0)
			{
				if (theCtx.Timer > 0) theCtx.Timer--;
				if (theCtx.Timer <= 0)
				{
					theCtx.Timer = this.mSunInterval;
					theCtx.ProduceSun(this.mSunProduction);
				}
			}
			if (this.mAttackInterval > 0 && this.mProjectileType >= 0)
			{
				if (theCtx.Timer2 > 0) theCtx.Timer2--;
				if (theCtx.Timer2 <= 0 && theCtx.HasZombieInRow())
				{
					theCtx.Timer2 = this.mAttackInterval;
					for (int i = 0; i < this.mShots; i++) theCtx.FireProjectileFromMouth(this.mProjectileType);
				}
			}
		}
	}

	/// <summary>可复用的远程僵尸行为：按间隔检查本行左侧存活植物，从自身位置发射指定子弹。</summary>
	public sealed class PeriodicProjectileBehaviour : ModZombieBehaviour
	{
		private readonly int mProjectileType, mInterval, mOffsetX, mOffsetY;

		public PeriodicProjectileBehaviour(int theProjectileType, int theIntervalTicks, int theOffsetX = -10, int theOffsetY = 18)
		{
			this.mProjectileType = theProjectileType;
			this.mInterval = Math.Max(1, theIntervalTicks);
			this.mOffsetX = theOffsetX;
			this.mOffsetY = theOffsetY;
		}

		public override void OnSpawn(ModZombieContext theCtx)
		{
			theCtx.Timer = 0;
		}

		public override void OnUpdate(ModZombieContext theCtx)
		{
			if (theCtx.IsDead) return;
			theCtx.Timer++;
			if (theCtx.Timer < this.mInterval) return;
			if (!theCtx.HasPlantToLeft()) return;
			theCtx.Timer = 0;
			theCtx.FireProjectile(this.mProjectileType, this.mOffsetX, this.mOffsetY);
		}
	}
}
