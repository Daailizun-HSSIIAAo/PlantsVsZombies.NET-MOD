using System;
using Lawn.Modding;
using Sexy.TodLib;

namespace PlantZombiePlus
{
	/// <summary>通用植物僵尸远程行为：间隔发射 + 支持一次攻击连续多发（双发射手），只在本行左侧有存活植物时开火。</summary>
	public sealed class PlantZombieRangedBehaviour : ModZombieBehaviour
	{
		private readonly int mProjectileType;
		private readonly int mIntervalTicks;
		private readonly int mShotsPerAttack;
		private readonly int mBurstSpacingTicks;
		private readonly int mOffsetX;
		private readonly int mOffsetY;
		private readonly string mAnimationParentTrack;
		private readonly string mAttackAnimationTrack;
		private readonly string mIdleAnimationTrack;
		private readonly int mAttackWindupTicks;
		private readonly float mAttackAnimationRate;
		private readonly float mIdleAnimationRate;
		private readonly float mFireLocalX;
		private readonly float mFireLocalY;
		private readonly bool mUsePeaHeadStemOffset;
		private readonly int mButterProjectileType;
		private readonly int mButterChanceDenominator;
		private readonly Random mRng = new Random(unchecked(System.Environment.TickCount * 397 ^ System.Guid.NewGuid().GetHashCode()));

		private sealed class RangedState
		{
			public int BurstLeft;
			public int Windup;
			public bool UseButter;
		}

		public PlantZombieRangedBehaviour(int theProjectileType, int theIntervalTicks, int theShotsPerAttack = 1, int theBurstSpacingTicks = 0, int theOffsetX = -42, int theOffsetY = 34,
			string theAnimationParentTrack = null, string theAttackAnimationTrack = null, string theIdleAnimationTrack = null, int theAttackWindupTicks = 0, float theAttackAnimationRate = 35f, float theIdleAnimationRate = 12f,
			float theFireLocalX = 0f, float theFireLocalY = 0f, bool theUsePeaHeadStemOffset = false, int theButterProjectileType = -1, int theButterChanceDenominator = 0)
		{
			this.mProjectileType = theProjectileType;
			this.mIntervalTicks = Math.Max(1, theIntervalTicks);
			this.mShotsPerAttack = Math.Max(1, Math.Min(8, theShotsPerAttack));
			this.mBurstSpacingTicks = Math.Max(0, theBurstSpacingTicks);
			this.mOffsetX = theOffsetX;
			this.mOffsetY = theOffsetY;
			this.mAnimationParentTrack = theAnimationParentTrack;
			this.mAttackAnimationTrack = theAttackAnimationTrack;
			this.mIdleAnimationTrack = theIdleAnimationTrack;
			this.mAttackWindupTicks = Math.Max(0, theAttackWindupTicks);
			this.mAttackAnimationRate = theAttackAnimationRate;
			this.mIdleAnimationRate = theIdleAnimationRate;
			this.mFireLocalX = theFireLocalX;
			this.mFireLocalY = theFireLocalY;
			this.mUsePeaHeadStemOffset = theUsePeaHeadStemOffset;
			this.mButterProjectileType = theButterProjectileType;
			this.mButterChanceDenominator = theButterChanceDenominator;
		}

		/// <summary>玉米投手原版挂件同时含 Cornpult_kernal 与 Cornpult_butter 两层：按本次实际投掷物切换显示，避免永远叠出黄油。</summary>
		private void SetKernelVisual(ModZombieContext theCtx, bool theButter)
		{
			if (this.mButterProjectileType < 0 || string.IsNullOrEmpty(this.mAnimationParentTrack)) return;
			ModEntityAnimationApi.SetAttachmentTrackPrefixRenderGroup(theCtx.Zombie, this.mAnimationParentTrack, "Cornpult_butter", theButter ? 0 : -1);
			ModEntityAnimationApi.SetAttachmentTrackPrefixRenderGroup(theCtx.Zombie, this.mAnimationParentTrack, "Cornpult_kernal", theButter ? -1 : 0);
		}

		/// <summary>发射位置：优先把植物头重动画坐标系的发射口/投掷篮局部点经附件矩阵变换到实际位置，与头部偏移/镜像/旋转/待机或投掷动画姿态匹配。</summary>
		private void Fire(ModZombieContext theCtx)
		{
			int dx = this.mOffsetX, dy = this.mOffsetY;
			float wx, wy;
			float localX = this.mFireLocalX, localY = this.mFireLocalY;
			if (this.mUsePeaHeadStemOffset && !string.IsNullOrEmpty(this.mAnimationParentTrack))
			{
				// 原版豌豆/寒冰/双发植物：真实口腔点 = anim_stem（无则 anim_idle）当前帧偏移 + (24,-33)，与投手较低的原点偏移明显区分。
				float stemX, stemY;
				if (ModEntityAnimationApi.TryGetAttachmentTrackLocalOffset(theCtx.Zombie, this.mAnimationParentTrack, "anim_stem", out stemX, out stemY)
					|| ModEntityAnimationApi.TryGetAttachmentTrackLocalOffset(theCtx.Zombie, this.mAnimationParentTrack, "anim_idle", out stemX, out stemY))
				{
					localX += stemX; localY += stemY;
				}
			}
			if (!string.IsNullOrEmpty(this.mAnimationParentTrack) && ModEntityAnimationApi.TryGetAttachmentWorldPoint(theCtx.Zombie, this.mAnimationParentTrack, localX, localY, out wx, out wy))
			{
				dx = (int)System.Math.Round(wx - theCtx.X);
				dy = (int)System.Math.Round(wy - theCtx.Y);
			}
			RangedState st = theCtx.Data as RangedState;
			int projectileType = (this.mButterProjectileType >= 0 && st != null && st.UseButter) ? this.mButterProjectileType : this.mProjectileType;
			theCtx.FireProjectile(projectileType, dx, dy);
		}

		public override void OnSpawn(ModZombieContext theCtx)
		{
			theCtx.Timer = this.mIntervalTicks / 2;
			theCtx.Timer2 = 0;
			theCtx.Data = new RangedState();
		}

		public override void OnUpdate(ModZombieContext theCtx)
		{
			if (theCtx.IsDead) return;
			RangedState st = theCtx.Data as RangedState;
			if (st == null) { st = new RangedState(); theCtx.Data = st; }
			if (theCtx.Timer > 0) theCtx.Timer--;
			bool hasPlant = theCtx.HasPlantToLeft();
			if (theCtx.Timer <= 0 && st.BurstLeft <= 0 && st.Windup <= 0 && hasPlant)
			{
				theCtx.Timer = this.mIntervalTicks;
				st.UseButter = false;
				if (this.mButterProjectileType >= 0 && this.mButterChanceDenominator > 0)
				{
					st.UseButter = this.mRng.Next(this.mButterChanceDenominator) == 0;
					this.SetKernelVisual(theCtx, st.UseButter);
				}
				bool playedAttackAnim = false;
				if (!string.IsNullOrEmpty(this.mAnimationParentTrack) && !string.IsNullOrEmpty(this.mAttackAnimationTrack)
					&& ModEntityAnimationApi.AttachmentTrackExists(theCtx.Zombie, this.mAnimationParentTrack, this.mAttackAnimationTrack))
				{
					// 原版投手动画：播放挂件的 anim_shooting（投掷动作，PLAY_ONCE_AND_HOLD），在出手帧再发射，而不是朝前平射。
					playedAttackAnim = ModEntityAnimationApi.PlayAttachmentAnimation(theCtx.Zombie, this.mAnimationParentTrack, this.mAttackAnimationTrack, ReanimLoopType.REANIM_PLAY_ONCE_AND_HOLD, 20, this.mAttackAnimationRate);
					if (playedAttackAnim) st.Windup = Math.Max(1, this.mAttackWindupTicks);
				}
				if (!playedAttackAnim)
				{
					st.BurstLeft = this.mShotsPerAttack;
					theCtx.Timer2 = 0;
				}
			}
			if (st.Windup > 0)
			{
				st.Windup--;
				if (st.Windup <= 0)
				{
					if (hasPlant)
					{
						this.Fire(theCtx);
						st.BurstLeft = Math.Max(0, this.mShotsPerAttack - 1);
						theCtx.Timer2 = this.mBurstSpacingTicks;
					}
					if (!string.IsNullOrEmpty(this.mIdleAnimationTrack))
					{
						ModEntityAnimationApi.PlayAttachmentAnimation(theCtx.Zombie, this.mAnimationParentTrack, this.mIdleAnimationTrack, ReanimLoopType.REANIM_LOOP, 20, this.mIdleAnimationRate);
					}
					st.UseButter = false;
					this.SetKernelVisual(theCtx, false);
				}
			}
			if (st.BurstLeft > 0)
			{
				if (theCtx.Timer2 > 0) theCtx.Timer2--;
				if (theCtx.Timer2 <= 0 && hasPlant)
				{
					this.Fire(theCtx);
					st.BurstLeft--;
					theCtx.Timer2 = this.mBurstSpacingTicks;
				}
			}
		}
	}

	/// <summary>
	/// 手持铁门/铁桶的纯表现行为：使用原版僵尸本体重动画里的门/桶轨道（不修改游戏源码、不改原版资源）。
	/// 铁门显示原版 screen door 盾与双臂；铁桶显示原版 bucket 轨道；两者同时显示。破甲/卸下时恢复普通手臂。
	/// </summary>
	public sealed class PlantZombieHandArmorBehaviour : ModArmorBehaviour
	{
		private readonly bool mShowDoor;
		private readonly bool mShowBucket;

		public PlantZombieHandArmorBehaviour(bool theShowDoor, bool theShowBucket)
		{
			this.mShowDoor = theShowDoor;
			this.mShowBucket = theShowBucket;
		}

		private static void HidePrefix(object theZombie, string thePrefix) { try { ModAnimTrackApi.HideTrackPrefix(theZombie, thePrefix); } catch { } }
		private static void ShowPrefix(object theZombie, string thePrefix) { try { ModAnimTrackApi.ShowTrackPrefix(theZombie, thePrefix); } catch { } }

		private void RefreshVisual(object theZombie)
		{
			if (theZombie == null) return;
			if (this.mShowDoor)
			{
				// 与 Zombie.SetupDoorArms(true) 等价：隐藏普通手臂，显示持门双臂 + 原版 anim_screendoor。
				HidePrefix(theZombie, "Zombie_outerarm_hand");
				HidePrefix(theZombie, "Zombie_outerarm_lower");
				HidePrefix(theZombie, "Zombie_outerarm_upper");
				HidePrefix(theZombie, "anim_innerarm");
				ShowPrefix(theZombie, "Zombie_outerarm_screendoor");
				ShowPrefix(theZombie, "Zombie_innerarm_screendoor");
				ShowPrefix(theZombie, "Zombie_innerarm_screendoor_hand");
				ShowPrefix(theZombie, "anim_screendoor");
			}
			if (this.mShowBucket) ShowPrefix(theZombie, "anim_bucket");
		}

		private void RestoreVisual(object theZombie)
		{
			if (theZombie == null) return;
			if (this.mShowDoor)
			{
				HidePrefix(theZombie, "Zombie_outerarm_screendoor");
				HidePrefix(theZombie, "Zombie_innerarm_screendoor");
				HidePrefix(theZombie, "Zombie_innerarm_screendoor_hand");
				HidePrefix(theZombie, "anim_screendoor");
				ShowPrefix(theZombie, "Zombie_outerarm_hand");
				ShowPrefix(theZombie, "Zombie_outerarm_lower");
				ShowPrefix(theZombie, "Zombie_outerarm_upper");
				ShowPrefix(theZombie, "anim_innerarm");
			}
			if (this.mShowBucket) HidePrefix(theZombie, "anim_bucket");
		}

		public override void OnEquip(ModArmorContext theCtx) { this.RefreshVisual(theCtx != null ? theCtx.Zombie : null); }
		public override void OnBreak(ModArmorContext theCtx, ModArmorRemoveReason theReason) { this.RestoreVisual(theCtx != null ? theCtx.Zombie : null); }
	}
}
