// ============================================================================
// 统一僵尸受伤 API（P1-9）：与 ModPlantDamageApi 对称。
// 所有走 Zombie.TakeDamage 的伤害（含原版子弹/植物/状态效果）都会在护甲/本体结算前
// 触发 ZombieTakingDamage；可直接调用 ModZombieDamageApi.Damage 发起带来源类型的伤害。
// ============================================================================
using System;
using Lawn;

namespace Lawn.Modding
{
	public enum ModZombieDamageKind
	{
		Generic = 0,
		Projectile = 1,
		Plant = 2,
		StatusEffect = 3,
		Special = 4
	}

	public sealed class ModZombieDamageContext
	{
		public object Zombie;
		public object Source;
		public ModZombieDamageKind Kind;
		private int mAmount;
		private uint mDamageFlags;
		public bool Cancelled;
		public int HealthBefore;
		public int HealthAfter;
		/// <summary>是否在 ZombieTakingDamage 事件派发过程中（此期间禁止递归调用 Damage）。</summary>
		public bool IsInEvent;

		public int Amount { get { return this.mAmount; } set { this.mAmount = Math.Max(0, value); } }
		public uint DamageFlags { get { return this.mDamageFlags; } set { this.mDamageFlags = value; } }
		public void Cancel() { this.Cancelled = true; }
	}

	public static class ModZombieDamageApi
	{
		private sealed class PendingRequest
		{
			internal ModZombieDamageKind Kind;
			internal object Source;
			internal ModZombieDamageContext Context;
		}

		[ThreadStatic] private static PendingRequest tPending;
		[ThreadStatic] private static bool tDispatching;

		/// <summary>任意僵尸将受到伤害前触发（在所有 ModHooks Prefix 之后、Behaviour/护甲/本体之前）；可修改 Amount/DamageFlags 或 Cancel。</summary>
		public static event Action<ModZombieDamageContext> ZombieTakingDamage;

		public static int Damage(object theZombie, int theAmount)
		{
			return Damage(theZombie, theAmount, ModZombieDamageKind.Generic, null, 0U);
		}

		/// <summary>发起一次统一僵尸伤害。返回经过事件修改后的请求伤害（被取消/无效目标返回 0）；护甲吸收后的实际扣血以僵尸状态为准。</summary>
		public static int Damage(object theZombie, int theAmount, ModZombieDamageKind theKind, object theSource = null, uint theFlags = 0U)
		{
			if (tDispatching) throw new InvalidOperationException("禁止在 ZombieTakingDamage 事件回调内递归调用 ModZombieDamageApi.Damage");
			Zombie z = theZombie as Zombie;
			if (z == null || z.mDead || z.IsDeadOrDying() || theAmount <= 0) return 0;
			PendingRequest previous = tPending;
			PendingRequest req = new PendingRequest();
			req.Kind = theKind; req.Source = theSource;
			tPending = req;
			try
			{
				z.TakeDamage(theAmount, theFlags);
				if (req.Context == null) return 0;
				req.Context.HealthAfter = z.mBodyHealth;
				return req.Context.Cancelled ? 0 : req.Context.Amount;
			}
			finally { tPending = previous; }
		}

		public static bool CanDamage(object theZombie)
		{
			Zombie z = theZombie as Zombie;
			return z != null && !z.mDead && !z.IsDeadOrDying();
		}

		internal static bool ApplyModifiers(Zombie theZombie, ref int theDamage, ref uint theDamageFlags)
		{
			if (theZombie == null) return false;
			PendingRequest req = tPending;
			ModZombieDamageContext ctx = new ModZombieDamageContext();
			ctx.Zombie = theZombie;
			ctx.Kind = req != null ? req.Kind : ModZombieDamageKind.Generic;
			ctx.Source = req != null ? req.Source : null;
			ctx.Amount = theDamage;
			ctx.DamageFlags = theDamageFlags;
			ctx.HealthBefore = theZombie.mBodyHealth;
			if (req != null) req.Context = ctx;
			Action<ModZombieDamageContext> handler = ZombieTakingDamage;
			if (handler != null)
			{
				Delegate[] list = handler.GetInvocationList();
				bool prevDispatching = tDispatching;
				tDispatching = true;
				ctx.IsInEvent = true;
				try
				{
					for (int i = 0; i < list.Length; i++)
					{
						try { ((Action<ModZombieDamageContext>)list[i])(ctx); }
						catch (Exception ex) { Console.WriteLine("[mod_zombie_damage] ZombieTakingDamage 订阅者异常（已隔离）: " + ex.Message); }
					}
				}
				finally { ctx.IsInEvent = false; tDispatching = prevDispatching; }
			}
			theDamage = ctx.Cancelled ? 0 : ctx.Amount;
			theDamageFlags = ctx.DamageFlags;
			return ctx.Cancelled || theDamage <= 0;
		}
	}
}
