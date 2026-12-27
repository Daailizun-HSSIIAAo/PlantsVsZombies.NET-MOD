// ============================================================================
// 统一植物受伤入口（游戏内部与所有 MOD 共用同一条伤害管线）
// * 游戏内僵尸啃食、子弹命中、特殊伤害全部走本 API，不再各自直接减 mPlantHealth；
// * 开发者可直接调用 ModPlantDamageApi.Damage(plantObject, amount, ...)；
// * 通过事件 PlantTakingDamage 统一修改伤害值、追加标志或取消本次伤害（异常隔离）。
// ============================================================================
using System;
using Lawn;

namespace Lawn.Modding
{
	public enum ModPlantDamageKind
	{
		Generic = 0,
		Projectile = 1,
		ZombieBite = 2,
		Special = 3,
		StatusEffect = 4
	}

	/// <summary>一次植物受伤的上下文；可在 PlantTakingDamage 订阅中修改 Amount / Cancelled。</summary>
	public sealed class ModPlantDamageContext
	{
		public object Plant;
		public object Source;
		public ModPlantDamageKind Kind;
		private int mAmount;
		private uint mDamageFlags;
		public bool Cancelled;
		public int HealthBefore;
		public int HealthAfter;
		/// <summary>本次伤害实际适用的状态减伤比例（0..1；无减伤或 StatusEffect 种类为 0）。</summary>
		public float DamageReductionApplied;
		public bool IsDead { get { return this.HealthBefore <= 0; } }

		public int Amount
		{
			get { return this.mAmount; }
			set { this.mAmount = Math.Max(0, value); }
		}

		public uint DamageFlags
		{
			get { return this.mDamageFlags; }
			set { this.mDamageFlags = value; }
		}

		public void Cancel() { this.Cancelled = true; }
	}

	public static class ModPlantDamageApi
	{
		[ThreadStatic] private static bool tDispatching;
		/// <summary>当前线程是否正在派发 PlantTakingDamage（期间框架可延迟结算嵌套伤害，避免重入放大）。</summary>
		public static bool IsInEvent { get { return tDispatching; } }
		/// <summary>任意植物将受到伤害前触发；可修改 ctx.Amount / ctx.Cancel()。逐订阅者异常隔离。</summary>
		private static readonly ModOwnedEvent<Action<ModPlantDamageContext>> sTakingDamage = new ModOwnedEvent<Action<ModPlantDamageContext>>();
		public static event Action<ModPlantDamageContext> PlantTakingDamage
		{
			add { sTakingDamage.Add(value, ModContext.ResolveSubscriberOwner()); }
			remove { sTakingDamage.Remove(value); }
		}
		public static int RemoveHandlersByOwner(string ownerId) { return sTakingDamage.RemoveByOwner(ownerId); }

		/// <summary>统一植物受伤函数（公开便捷入口）。返回最终实际扣除的伤害值（被取消时为 0）。</summary>
		public static int Damage(object thePlant, int theDamage)
		{
			return Apply(thePlant as Plant, theDamage, ModPlantDamageKind.Generic, null, 0U);
		}

		public static int Damage(object thePlant, int theDamage, ModPlantDamageKind theKind, object theSource = null, uint theDamageFlags = 0U)
		{
			return Apply(thePlant as Plant, theDamage, theKind, theSource, theDamageFlags);
		}

		/// <summary>查询植物当前能否作为有效伤害目标。</summary>
		public static bool CanDamage(object thePlant)
		{
			Plant p = thePlant as Plant;
			return p != null && !p.mDead && p.mPlantHealth > 0;
		}

		internal static int Apply(Plant thePlant, int theDamage, ModPlantDamageKind theKind, object theSource, uint theDamageFlags)
		{
			if (thePlant == null || thePlant.mDead || thePlant.mPlantHealth <= 0 || theDamage <= 0) return 0;
			ModPlantDamageContext ctx = new ModPlantDamageContext();
			ctx.Plant = thePlant;
			ctx.Source = theSource;
			ctx.Kind = theKind;
			ctx.Amount = theDamage;
			ctx.DamageFlags = theDamageFlags;
			ctx.HealthBefore = thePlant.mPlantHealth;
			var list = sTakingDamage.SnapshotOwned();
			if (list.Length > 0)
			{
				bool prevDispatching = tDispatching; tDispatching = true;
				for (int i = 0; i < list.Length; i++)
				{
					try { using (ModContext.Activate(new ModOwner(list[i].Value, list[i].Value, null))) list[i].Key(ctx); }
					catch (Exception ex) { ModDiagnostics.Log("PlantDamage.Event", ex.GetType().Name + ": " + ex.Message); }
				}
				tDispatching = prevDispatching;
			}
			if (ctx.Cancelled || ctx.Amount <= 0) return 0;
			// 植物状态减伤：在事件派发之后应用（订阅者仍可 Cancel/改 Amount）；DoT/StatusEffect 穿透减伤，多状态取最强不乘算。
			float reduction = ModStatusRegistry.GetBestDamageReduction(thePlant);
			if (reduction > 0f && theKind != ModPlantDamageKind.StatusEffect)
			{
				ctx.DamageReductionApplied = reduction;
				ctx.Amount = (int)(ctx.Amount * (1f - reduction));
				if (ctx.Amount <= 0) return 0;
			}
			thePlant.mPlantHealth -= ctx.Amount;
			ctx.HealthAfter = thePlant.mPlantHealth;
			return ctx.Amount;
		}
	}
}
