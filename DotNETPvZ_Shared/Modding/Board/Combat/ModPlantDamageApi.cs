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
		/// <summary>本次伤害生效后是否显示原版植物受击白闪。事件订阅者可置 false 关闭；调用方显式传 false 时不可被事件重新打开。</summary>
		public bool ShowHitEffect = true;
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
		/// <summary>原版植物受击白闪持续时间（tick），与原版子弹/啃咬命中设置的 mEatenFlashCountdown=25 一致。</summary>
		public const int HitFlashTicks = 25;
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
			return Apply(thePlant as Plant, theDamage, ModPlantDamageKind.Generic, null, 0U, true);
		}

		/// <summary>便捷重载：显式控制命中后是否同步显示原版受击白闪（类似僵尸受击闪光）。</summary>
		public static int Damage(object thePlant, int theDamage, bool theShowHitEffect)
		{
			return Apply(thePlant as Plant, theDamage, ModPlantDamageKind.Generic, null, 0U, theShowHitEffect);
		}

		public static int Damage(object thePlant, int theDamage, ModPlantDamageKind theKind, object theSource = null, uint theDamageFlags = 0U)
		{
			// 周期状态伤害不是“被击中”：默认不闪；显式布尔重载仍可按需强制显示。
			return Apply(thePlant as Plant, theDamage, theKind, theSource, theDamageFlags, theKind != ModPlantDamageKind.StatusEffect);
		}

		/// <summary>完整重载：显式选择是否显示受击白闪。theShowHitEffect=false 时只扣血、无任何闪光/附加特效。</summary>
		public static int Damage(object thePlant, int theDamage, ModPlantDamageKind theKind, object theSource, uint theDamageFlags, bool theShowHitEffect)
		{
			return Apply(thePlant as Plant, theDamage, theKind, theSource, theDamageFlags, theShowHitEffect);
		}

		/// <summary>指定伤害种类并显式控制受击白闪；无需来源与标志时使用。</summary>
		public static int Damage(object thePlant, int theDamage, ModPlantDamageKind theKind, bool theShowHitEffect)
		{
			return Apply(thePlant as Plant, theDamage, theKind, null, 0U, theShowHitEffect);
		}

		/// <summary>查询植物当前能否作为有效伤害目标。</summary>
		public static bool CanDamage(object thePlant)
		{
			Plant p = thePlant as Plant;
			return p != null && !p.mDead && p.mPlantHealth > 0;
		}

		internal static int Apply(Plant thePlant, int theDamage, ModPlantDamageKind theKind, object theSource, uint theDamageFlags, bool theShowHitEffect = true)
		{
			if (thePlant == null || thePlant.mDead || thePlant.mPlantHealth <= 0 || theDamage <= 0) return 0;
			ModPlantDamageContext ctx = new ModPlantDamageContext();
			ctx.Plant = thePlant;
			ctx.Source = theSource;
			ctx.Kind = theKind;
			ctx.Amount = theDamage;
			ctx.DamageFlags = theDamageFlags;
			ctx.ShowHitEffect = theShowHitEffect;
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
			// MOD 植物变身：扣血后立即检查（游戏内全部掉血都走本管道）；未注册规则时 HasAny 短路。
			if (Lawn.Modding.ModPlantTransformRegistry.HasAny && ctx.HealthAfter > 0)
			{
				Lawn.Modding.ModPlantTransformRegistry.TryTransform(thePlant, ctx.HealthBefore, ctx.Amount);
			}
			// 与 zombies 的受击闪光同源表现：植物已有 mEatenFlashCountdown 驱动原版白色加色闪烁；
			// 统一伤害入口在真实扣血后同步点亮，调用方/事件可关闭。取消、0伤害或被减伤归零时不闪。
			if (theShowHitEffect && ctx.ShowHitEffect && ctx.Amount > 0)
			{
				thePlant.mEatenFlashCountdown = Math.Max(thePlant.mEatenFlashCountdown, HitFlashTicks);
			}
			return ctx.Amount;
		}
	}
}
