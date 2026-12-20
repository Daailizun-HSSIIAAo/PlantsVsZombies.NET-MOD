using System;
using Lawn.Modding;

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

		public PlantZombieRangedBehaviour(int theProjectileType, int theIntervalTicks, int theShotsPerAttack = 1, int theBurstSpacingTicks = 0, int theOffsetX = -42, int theOffsetY = 34)
		{
			this.mProjectileType = theProjectileType;
			this.mIntervalTicks = Math.Max(1, theIntervalTicks);
			this.mShotsPerAttack = Math.Max(1, Math.Min(8, theShotsPerAttack));
			this.mBurstSpacingTicks = Math.Max(0, theBurstSpacingTicks);
			this.mOffsetX = theOffsetX;
			this.mOffsetY = theOffsetY;
		}

		public override void OnSpawn(ModZombieContext theCtx)
		{
			theCtx.Timer = this.mIntervalTicks / 2;
			theCtx.Timer2 = 0;
			theCtx.Data = 0;
		}

		public override void OnUpdate(ModZombieContext theCtx)
		{
			if (theCtx.IsDead) return;
			int burstLeft = theCtx.Data is int ? (int)theCtx.Data : 0;
			if (theCtx.Timer > 0) theCtx.Timer--;
			if (theCtx.Timer <= 0 && burstLeft <= 0 && theCtx.HasPlantToLeft())
			{
				theCtx.Timer = this.mIntervalTicks;
				burstLeft = this.mShotsPerAttack;
				theCtx.Timer2 = 0;
			}
			if (burstLeft > 0)
			{
				if (theCtx.Timer2 > 0) theCtx.Timer2--;
				if (theCtx.Timer2 <= 0 && theCtx.HasPlantToLeft())
				{
					theCtx.FireProjectile(this.mProjectileType, this.mOffsetX, this.mOffsetY);
					burstLeft--;
					theCtx.Timer2 = this.mBurstSpacingTicks;
				}
			}
			theCtx.Data = burstLeft;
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
