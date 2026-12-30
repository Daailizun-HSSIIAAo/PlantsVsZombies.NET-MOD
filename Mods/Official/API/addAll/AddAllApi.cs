// ============================================================================
// add_all 官方开发者 API（外置共享契约程序集，mod.json: shared=true）
// P0：纯 API / 薄门面 / 委托适配器 / 内容句柄 / 版本契约 / 关卡与基础场景门面。
// * 不包含任何具体植物、僵尸、子弹、数值、美术或玩法行为实现；
// * 行为配方、Storage、Log、Config/Lifecycle/Verify 辅助位于独立 add_all_kit 工具包；
// * 依赖 MOD 声明 dependencies: ["add_all"]，并可加 [assembly: AddAllRequiresApi(2,1)]。
// ============================================================================
using System;
using System.Reflection;
using System.Runtime.CompilerServices;
using Lawn.Modding;

namespace PvZ.Modding.AddAll
{
	/// <summary>依赖方程序集级 API 版本声明；ModLoader 在加载/打补丁前预检。</summary>
	[AttributeUsage(AttributeTargets.Assembly, AllowMultiple = false)]
	public sealed class AddAllRequiresApiAttribute : Attribute
	{
		public readonly int Major;
		public readonly int Minor;
		public AddAllRequiresApiAttribute(int theMajor, int theMinor) { this.Major = theMajor; this.Minor = theMinor; }
	}

	/// <summary>add_all 共享 API 的版本与能力查询。</summary>
	public static class AddAllApi
	{
		public const int VersionMajor = 2;
		public const int VersionMinor = 2;
		public const string Version = "2.2.0";
		private static readonly string[] sCapabilities = new string[] { "content.ids", "content.handles", "content.builders", "content.owner-scope", "delegates.full", "levels.facade", "levels.custom-entry", "scene.basic", "scene.entities", "damage.zombie", "status.effects", "projectile.data-fields", "zombie.transform", "api.precheck" };
		public static string[] Capabilities { get { return (string[])sCapabilities.Clone(); } }

		[MethodImpl(MethodImplOptions.NoInlining)]
		public static bool EnsureApi(int theMajor, int theMinor)
		{
			if (theMajor > VersionMajor || (theMajor == VersionMajor && theMinor > VersionMinor))
				throw new InvalidOperationException("需要 add_all API >= " + theMajor + "." + theMinor + "，当前为 " + VersionMajor + "." + VersionMinor);
			return true;
		}

		public static bool HasCapability(string theName)
		{
			if (string.IsNullOrEmpty(theName)) return false;
			return Array.IndexOf(sCapabilities, theName) >= 0;
		}
	}

	/// <summary>精英/僵尸原型注册门面（保留既有签名）。</summary>
	public static class EliteZombieApi
	{
		public static int Register(ModZombieArchetypeDefinition theDefinition)
		{
			if (theDefinition == null) throw new ArgumentNullException("theDefinition");
			ModOwner owner = ModContext.ResolveOwner(Assembly.GetCallingAssembly());
			using (ModContext.Activate(owner)) return ModContentRegistry.RegisterZombieArchetype(theDefinition);
		}

		public static ModZombieArchetypeDefinition Define(string theId, string theName, int theElitePoints, int theBaseZombieType = 0)
		{
			ModZombieArchetypeDefinition def = new ModZombieArchetypeDefinition();
			def.Id = theId; def.Name = theName; def.ElitePoints = theElitePoints; def.BaseZombieType = theBaseZombieType;
			return def;
		}
	}

	/// <summary>植物多形态注册门面（支持原版或自定义植物；保留既有签名）。</summary>
	public static class PlantFormApi
	{
		public static void Register(int theSeedType, params ModPlantFormDefinition[] theForms)
		{
			ModOwner owner = ModContext.ResolveOwner(Assembly.GetCallingAssembly());
			using (ModContext.Activate(owner)) ModContentRegistry.RegisterPlantForms(theSeedType, theForms);
		}

		public static void Register(PlantHandle thePlant, params ModPlantFormDefinition[] theForms)
		{
			Register(thePlant.Value, theForms);
		}

		public static ModPlantFormDefinition DefineForm(string theName, int theSunProduction = 0, int theSunInterval = 1500, int theAttackInterval = 0, int theShots = 1, int theProjectileType = -1, int theMaxHealth = 0, int theSwitchCooldown = 0, int theSwitchSunCost = 0, ModPlantAvatarRule theAvatarRule = null)
		{
			ModPlantFormDefinition f = new ModPlantFormDefinition();
			f.Name = theName; f.SunProduction = theSunProduction; f.SunInterval = theSunInterval; f.AttackInterval = theAttackInterval;
			f.ShotsPerAttack = theShots; f.ProjectileType = theProjectileType; f.MaxHealth = theMaxHealth; f.SwitchCooldown = theSwitchCooldown; f.SwitchSunCost = theSwitchSunCost;
			f.AvatarRule = theAvatarRule;
			return f;
		}
	}

	/// <summary>中入口：完整定义工厂与委托行为适配器。</summary>
	public static class AddAllContentApi
	{
		public static ModPlantDefinition DefinePlant(string theId, string theName, int theVisualSeedType, int theCost = 100, int theMaxHealth = 300, int theRefreshTime = 750,
			bool theProducesSun = false, int theSunPerCycle = 50, int theSunInterval = 1500, int theAttackInterval = 0, int theShotsPerAttack = 1, int theProjectileType = -1, bool theAlwaysAvailable = true, ModPlantBehaviour theBehaviour = null, ModPlantAvatarRule theAvatarRule = null)
		{
			ModPlantDefinition d = new ModPlantDefinition();
			d.Id = theId; d.Name = theName; d.VisualSeedType = theVisualSeedType; d.Cost = theCost; d.MaxHealth = theMaxHealth; d.RefreshTime = theRefreshTime;
			d.ProducesSun = theProducesSun; d.SunPerCycle = theSunPerCycle; d.SunInterval = theSunInterval; d.AttackInterval = theAttackInterval;
			d.ShotsPerAttack = theShotsPerAttack; d.ProjectileType = theProjectileType; d.AlwaysAvailable = theAlwaysAvailable; d.Behaviour = theBehaviour;
			d.AvatarRule = theAvatarRule;
			return d;
		}

		public static int RegisterPlant(ModPlantDefinition theDefinition)
		{
			if (theDefinition == null) throw new ArgumentNullException("theDefinition");
			ModOwner owner = ModContext.ResolveOwner(Assembly.GetCallingAssembly());
			using (ModContext.Activate(owner)) return ModContentRegistry.RegisterPlant(theDefinition);
		}

		public static ModProjectileDefinition DefineProjectile(string theId, string theName, int theVisualType, int theDamage, bool theFromZombie = false,
			bool theChill = false, int theTintR = 255, int theTintG = 255, int theTintB = 255, ModProjectileBehaviour theBehaviour = null,
			float theSplashRadius = 0f, int theSplashDamage = 0, int thePierceCount = 0, int theLifetimeTicks = 0, string theStatusEffectId = null, int theStatusDurationTicks = 0)
		{
			ModProjectileDefinition d = new ModProjectileDefinition();
			d.Id = theId; d.Name = theName; d.VisualType = theVisualType; d.Damage = theDamage; d.FromZombie = theFromZombie; d.Chill = theChill;
			d.TintR = theTintR; d.TintG = theTintG; d.TintB = theTintB; d.Behaviour = theBehaviour;
			d.SplashRadius = theSplashRadius; d.SplashDamage = theSplashDamage; d.PierceCount = thePierceCount; d.LifetimeTicks = theLifetimeTicks;
			d.StatusEffectId = theStatusEffectId; d.StatusDurationTicks = theStatusDurationTicks;
			return d;
		}

		public static int RegisterProjectile(ModProjectileDefinition theDefinition)
		{
			if (theDefinition == null) throw new ArgumentNullException("theDefinition");
			ModOwner owner = ModContext.ResolveOwner(Assembly.GetCallingAssembly());
			using (ModContext.Activate(owner)) return ModContentRegistry.RegisterProjectile(theDefinition);
		}

		public static ModZombieArchetypeDefinition DefineZombie(string theId, string theName, int theElitePoints = 0, int theBaseZombieType = 0, float theHealthScale = 1f, float theSpeedScale = 1f,
			int theBonusHealth = 0, int theProjectileType = -1, int theShootInterval = 300, int theTintR = 255, int theTintG = 255, int theTintB = 255, string theDescription = "", ModZombieBehaviour theBehaviour = null)
		{
			ModZombieArchetypeDefinition d = new ModZombieArchetypeDefinition();
			d.Id = theId; d.Name = theName; d.ElitePoints = theElitePoints; d.BaseZombieType = theBaseZombieType; d.HealthScale = theHealthScale; d.SpeedScale = theSpeedScale;
			d.BonusHealth = theBonusHealth; d.ProjectileType = theProjectileType; d.ShootInterval = theShootInterval;
			d.TintR = theTintR; d.TintG = theTintG; d.TintB = theTintB; d.Description = theDescription; d.Behaviour = theBehaviour;
			return d;
		}

		public static int RegisterZombie(ModZombieArchetypeDefinition theDefinition)
		{
			if (theDefinition == null) throw new ArgumentNullException("theDefinition");
			ModOwner owner = ModContext.ResolveOwner(Assembly.GetCallingAssembly());
			using (ModContext.Activate(owner)) return ModContentRegistry.RegisterZombieArchetype(theDefinition);
		}

		/// <summary>把普通委托包装为植物行为对象（含 OnFire/形态回调；ref 参数用自定义委托表达）。</summary>
		public static ModPlantBehaviour PlantBehaviour(Action<ModPlantContext> theOnTick = null, Action<ModPlantContext> theOnInitialize = null, Action<ModPlantContext> theOnDie = null, Action<ModPlantContext> theOnClick = null,
			ModPlantFireDelegate theOnFire = null, ModPlantFormTransitionDelegate theOnFormEnter = null, ModPlantFormTransitionDelegate theOnFormExit = null)
		{
			return new DelegatePlantBehaviour(theOnTick, theOnInitialize, theOnDie, theOnClick, theOnFire, theOnFormEnter, theOnFormExit);
		}

		/// <summary>把普通委托包装为僵尸行为对象（含 OnTakeDamage(ref damage/ref flags)）。</summary>
		public static ModZombieBehaviour ZombieBehaviour(Action<ModZombieContext> theOnUpdate = null, Action<ModZombieContext> theOnSpawn = null, Action<ModZombieContext> theOnDeath = null,
			ModZombieTakeDamageDelegate theOnTakeDamage = null)
		{
			return new DelegateZombieBehaviour(theOnUpdate, theOnSpawn, theOnDeath, theOnTakeDamage);
		}

		/// <summary>把普通委托包装为子弹行为对象（含 OnImpact/OnPlantHit/OnDie）。</summary>
		public static ModProjectileBehaviour ProjectileBehaviour(Action<ModProjectileContext> theOnUpdate = null, Action<ModProjectileContext> theOnInitialize = null,
			ModProjectileImpactDelegate theOnImpact = null, ModProjectilePlantHitDelegate theOnPlantHit = null, Action<ModProjectileContext> theOnDie = null)
		{
			return new DelegateProjectileBehaviour(theOnUpdate, theOnInitialize, theOnImpact, theOnPlantHit, theOnDie);
		}

		public static int DamagePlant(object thePlant, int theAmount) { return ModPlantDamageApi.Damage(thePlant, theAmount); }
		public static int DamagePlant(object thePlant, int theAmount, bool theShowHitEffect) { return ModPlantDamageApi.Damage(thePlant, theAmount, theShowHitEffect); }
		/// <summary>P1-9 统一僵尸伤害公开入口。</summary>
		public static int DamageZombie(object theZombie, int theAmount, ModZombieDamageKind theKind = ModZombieDamageKind.Generic, object theSource = null, uint theFlags = 0U) { return ModZombieDamageApi.Damage(theZombie, theAmount, theKind, theSource, theFlags); }
		public static void OnZombieTakingDamage(Action<ModZombieDamageContext> theHandler) { if (theHandler != null) ModZombieDamageApi.ZombieTakingDamage += theHandler; }
		public static void RemoveZombieTakingDamageHandler(Action<ModZombieDamageContext> theHandler) { if (theHandler != null) ModZombieDamageApi.ZombieTakingDamage -= theHandler; }
		/// <summary>P1-11 直接设置植物形态的公开便捷入口。</summary>
		public static bool SetPlantForm(object thePlant, int theIndex, bool bypassCooldown = true, bool paySun = false, bool playSound = false) { return ModContentRegistry.SetForm(thePlant, theIndex, bypassCooldown, paySun, playSound); }
		/// <summary>P2-19 僵尸变形公开入口。</summary>
		public static bool TransformZombie(object theZombie, ZombieHandle theArchetype, bool preserveHealthPercent = true, bool clearStatuses = false) { return ModContentRegistry.TransformZombie(theZombie, theArchetype.Value, preserveHealthPercent, clearStatuses); }
		public static bool TransformZombie(object theZombie, int theArchetypeId, bool preserveHealthPercent = true, bool clearStatuses = false) { return ModContentRegistry.TransformZombie(theZombie, theArchetypeId, preserveHealthPercent, clearStatuses); }
		/// <summary>P2-15 状态定义注册门面。</summary>
		public static ModStatusDefinition RegisterStatus(ModStatusDefinition theDefinition) { return ModStatusRegistry.RegisterStatus(theDefinition); }
		/// <summary>P2-18 图鉴条目（纯文本标题/描述，自定义植物与活跃僵尸原型会自动出现在原版图鉴画廊）。</summary>
		public static ModAlmanacEntry RegisterAlmanacEntry(ModAlmanacEntry theEntry) { return ModAlmanacRegistry.RegisterEntry(theEntry); }
		public static void OnPlantTakingDamage(Action<ModPlantDamageContext> theHandler) { if (theHandler != null) ModPlantDamageApi.PlantTakingDamage += theHandler; }
		public static void RemovePlantTakingDamageHandler(Action<ModPlantDamageContext> theHandler) { if (theHandler != null) ModPlantDamageApi.PlantTakingDamage -= theHandler; }
	}

	public delegate void ModPlantFireDelegate(ModPlantContext theCtx, ref int theProjectileType, ref int theShots);
	public delegate void ModPlantFormTransitionDelegate(ModPlantContext theCtx, int theOldForm, int theNewForm);
	public delegate bool ModZombieTakeDamageDelegate(ModZombieContext theCtx, ref int theDamage, ref uint theDamageFlags);
	public delegate void ModProjectileImpactDelegate(ModProjectileContext theCtx, ModZombieContext theTarget, ref int theDamage);
	public delegate void ModProjectilePlantHitDelegate(ModProjectileContext theCtx, ModPlantContext thePlant, ref int theDamage);

	/// <summary>委托适配植物行为（无任何具体玩法策略）。</summary>
	public sealed class DelegatePlantBehaviour : ModPlantBehaviour
	{
		private readonly Action<ModPlantContext> mOnTick, mOnInit, mOnDie, mOnClick;
		private readonly ModPlantFireDelegate mOnFire;
		private readonly ModPlantFormTransitionDelegate mOnFormEnter, mOnFormExit;
		public DelegatePlantBehaviour(Action<ModPlantContext> theOnTick, Action<ModPlantContext> theOnInitialize = null, Action<ModPlantContext> theOnDie = null, Action<ModPlantContext> theOnClick = null,
			ModPlantFireDelegate theOnFire = null, ModPlantFormTransitionDelegate theOnFormEnter = null, ModPlantFormTransitionDelegate theOnFormExit = null)
		{ this.mOnTick = theOnTick; this.mOnInit = theOnInitialize; this.mOnDie = theOnDie; this.mOnClick = theOnClick; this.mOnFire = theOnFire; this.mOnFormEnter = theOnFormEnter; this.mOnFormExit = theOnFormExit; }
		public override void OnInitialize(ModPlantContext c) { if (this.mOnInit != null) this.mOnInit(c); }
		public override void OnTick(ModPlantContext c) { if (this.mOnTick != null) this.mOnTick(c); }
		public override void OnFire(ModPlantContext c, ref int theProjectileType, ref int theShots) { if (this.mOnFire != null) this.mOnFire(c, ref theProjectileType, ref theShots); }
		public override void OnFormEnter(ModPlantContext c, int theOldForm, int theNewForm) { if (this.mOnFormEnter != null) this.mOnFormEnter(c, theOldForm, theNewForm); }
		public override void OnFormExit(ModPlantContext c, int theLeavingForm, int theNextForm) { if (this.mOnFormExit != null) this.mOnFormExit(c, theLeavingForm, theNextForm); }
		public override void OnDie(ModPlantContext c) { if (this.mOnDie != null) this.mOnDie(c); }
		public override void OnClick(ModPlantContext c) { if (this.mOnClick != null) this.mOnClick(c); }
	}

	/// <summary>委托适配僵尸行为（无任何具体玩法策略）。</summary>
	public sealed class DelegateZombieBehaviour : ModZombieBehaviour
	{
		private readonly Action<ModZombieContext> mOnUpdate, mOnSpawn, mOnDeath;
		private readonly ModZombieTakeDamageDelegate mOnTakeDamage;
		public DelegateZombieBehaviour(Action<ModZombieContext> theOnUpdate, Action<ModZombieContext> theOnSpawn = null, Action<ModZombieContext> theOnDeath = null, ModZombieTakeDamageDelegate theOnTakeDamage = null)
		{ this.mOnUpdate = theOnUpdate; this.mOnSpawn = theOnSpawn; this.mOnDeath = theOnDeath; this.mOnTakeDamage = theOnTakeDamage; }
		public override void OnSpawn(ModZombieContext c) { if (this.mOnSpawn != null) this.mOnSpawn(c); }
		public override void OnUpdate(ModZombieContext c) { if (this.mOnUpdate != null) this.mOnUpdate(c); }
		public override bool OnTakeDamage(ModZombieContext c, ref int theDamage, ref uint theDamageFlags) { return this.mOnTakeDamage != null && this.mOnTakeDamage(c, ref theDamage, ref theDamageFlags); }
		public override void OnDeath(ModZombieContext c) { if (this.mOnDeath != null) this.mOnDeath(c); }
	}

	/// <summary>委托适配子弹行为（无任何具体玩法策略）。</summary>
	public sealed class DelegateProjectileBehaviour : ModProjectileBehaviour
	{
		private readonly Action<ModProjectileContext> mOnUpdate, mOnInit, mOnDie;
		private readonly ModProjectileImpactDelegate mOnImpact;
		private readonly ModProjectilePlantHitDelegate mOnPlantHit;
		public DelegateProjectileBehaviour(Action<ModProjectileContext> theOnUpdate, Action<ModProjectileContext> theOnInitialize = null, ModProjectileImpactDelegate theOnImpact = null, ModProjectilePlantHitDelegate theOnPlantHit = null, Action<ModProjectileContext> theOnDie = null)
		{ this.mOnUpdate = theOnUpdate; this.mOnInit = theOnInitialize; this.mOnImpact = theOnImpact; this.mOnPlantHit = theOnPlantHit; this.mOnDie = theOnDie; }
		public override void OnInitialize(ModProjectileContext c) { if (this.mOnInit != null) this.mOnInit(c); }
		public override void OnUpdate(ModProjectileContext c) { if (this.mOnUpdate != null) this.mOnUpdate(c); }
		public override void OnImpact(ModProjectileContext c, ModZombieContext theTarget, ref int theDamage) { if (this.mOnImpact != null) this.mOnImpact(c, theTarget, ref theDamage); }
		public override void OnPlantHit(ModProjectileContext c, ModPlantContext thePlant, ref int theDamage) { if (this.mOnPlantHit != null) this.mOnPlantHit(c, thePlant, ref theDamage); }
		public override void OnDie(ModProjectileContext c) { if (this.mOnDie != null) this.mOnDie(c); }
	}
}
