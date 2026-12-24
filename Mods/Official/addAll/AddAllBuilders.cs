using System;
using System.Collections.Generic;
using System.Linq;
using System.Reflection;
using Lawn.Modding;

namespace PvZ.Modding.AddAll
{
	internal static class OwnerTools
	{
		internal static int ResolveProjectile(string theId, ProjectileHandle theHandle, int theFallback, out string theResolvedId)
		{
			theResolvedId = null;
			if (!string.IsNullOrEmpty(theId))
			{
				int t;
				if (!ModContentRegistry.TryGetProjectileTypeById(theId, out t) || !ModContentRegistry.IsProjectileActive(t))
					throw new InvalidOperationException("引用的子弹未注册或已停用: " + theId);
				theResolvedId = theId;
				return t;
			}
			if (theHandle.IsValid) return theHandle.Value;
			return theFallback;
		}
	}

	/// <summary>植物流式构建器（高层入口）。所有数值均由调用方传入，API 不含默认具体内容。</summary>
	public sealed class PlantBuilder
	{
		private readonly ModOwner mOwner;
		private readonly ModPlantDefinition mDef;
		private string mProjectileId;
		private ProjectileHandle mProjectileHandle;
		internal PlantBuilder(ModOwner theOwner, string theId) { this.mOwner = theOwner; this.mDef = new ModPlantDefinition(); this.mDef.Id = theId; this.mDef.Name = theId; }
		public PlantBuilder Name(string v) { this.mDef.Name = v; return this; }
		public PlantBuilder Visual(int v) { this.mDef.VisualSeedType = v; return this; }
		public PlantBuilder Cost(int v) { this.mDef.Cost = v; return this; }
		public PlantBuilder Health(int v) { this.mDef.MaxHealth = v; return this; }
		public PlantBuilder Refresh(int ticks) { this.mDef.RefreshTime = ticks; return this; }
		public PlantBuilder Sun(int amount, int every) { this.mDef.ProducesSun = true; this.mDef.SunPerCycle = amount; this.mDef.SunInterval = every; return this; }
		public PlantBuilder Attack(int every, int shots, int projectileType) { this.mDef.AttackInterval = every; this.mDef.ShotsPerAttack = shots; this.mDef.ProjectileType = projectileType; this.mProjectileId = null; this.mProjectileHandle = ProjectileHandle.None; return this; }
		public PlantBuilder Attack(int every, int shots, ProjectileHandle projectile) { this.mDef.AttackInterval = every; this.mDef.ShotsPerAttack = shots; this.mProjectileHandle = projectile; this.mProjectileId = null; return this; }
		public PlantBuilder Attack(int every, int shots, string projectileId) { this.mDef.AttackInterval = every; this.mDef.ShotsPerAttack = shots; this.mProjectileId = projectileId; this.mProjectileHandle = ProjectileHandle.None; return this; }
		public PlantBuilder AlwaysAvailable(bool v = true) { this.mDef.AlwaysAvailable = v; return this; }
		public PlantBuilder Behaviour(ModPlantBehaviour v) { this.mDef.Behaviour = v; return this; }
		/// <summary>设置卡槽/选卡头像的现场合成规则（原版缓存植物图 + 染色/翻转/缩放）；未设置时按 Visual 自动推导。</summary>
		public PlantBuilder Avatar(ModPlantAvatarRule rule) { this.mDef.AvatarRule = rule; return this; }
		public PlantBuilder Avatar(int sourceVisualSeed, int tintR = 255, int tintG = 255, int tintB = 255, bool flipX = false, float scale = 1f)
		{
			this.mDef.AvatarRule = new ModPlantAvatarRule { SourceVisualSeed = sourceVisualSeed, TintR = tintR, TintG = tintG, TintB = tintB, FlipX = flipX, Scale = scale };
			return this;
		}
		/// <summary>用自定义美术（ModArtRegistry 注册的图片，可复用场上植物同一张图）作为卡槽/选卡头像底图。</summary>
		public PlantBuilder AvatarArt(string artId, int frame = 0, int tintR = 255, int tintG = 255, int tintB = 255, bool flipX = false, float scale = 1f)
		{
			this.mDef.AvatarRule = new ModPlantAvatarRule { ArtId = artId, ArtFrame = frame, TintR = tintR, TintG = tintG, TintB = tintB, FlipX = flipX, Scale = scale };
			return this;
		}
		/// <summary>指定用哪段重动画渲染卡面头像（留空 AnimationTrack/AnimationTime 取默认轨道与第 0 秒）；不设置时会自动取主体动画绑定。</summary>
		public PlantBuilder AvatarAnimation(string animationId, string animationTrack = null, float animationTime = 0f)
		{
			this.mDef.AvatarRule = new ModPlantAvatarRule { AnimationId = animationId, AnimationTrack = animationTrack, AnimationTime = animationTime };
			return this;
		}
		/// <summary>追加一条定义级动画绑定（主体或附件）。ReanimationId 支持 MOD 注册重动画 Id 或原版 ReanimationType 名。</summary>
		public PlantBuilder Animation(ModEntityAnimationBinding binding) { if (binding != null) { if (this.mDef.Animations == null) this.mDef.Animations = new List<ModEntityAnimationBinding>(); this.mDef.Animations.Add(binding); } return this; }
		public PlantBuilder Animations(params ModEntityAnimationBinding[] bindings) { if (bindings != null) foreach (ModEntityAnimationBinding b in bindings) this.Animation(b); return this; }
		/// <summary>替换植物主体重动画（自定义 MOD 重动画或原版 ReanimationType 名）。</summary>
		public PlantBuilder BodyAnimation(string reanimationId, string playTrack = null, Sexy.TodLib.ReanimLoopType loopType = Sexy.TodLib.ReanimLoopType.REANIM_LOOP, float animRate = 0f)
		{
			return this.Animation(new ModEntityAnimationBinding { ReanimationId = reanimationId, PlayTrack = playTrack, LoopType = loopType, AnimRate = animRate });
		}
		/// <summary>向植物主体指定轨道挂接原版或自定义重动画附件。</summary>
		public PlantBuilder AttachAnimation(string parentTrack, string reanimationId, int dx = 0, int dy = 0, string playTrack = null, Sexy.TodLib.ReanimLoopType loopType = Sexy.TodLib.ReanimLoopType.REANIM_LOOP, float animRate = 0f, float scaleX = 1f, float scaleY = 1f, float rotationDegrees = 0f)
		{
			return this.Animation(new ModEntityAnimationBinding { ParentTrack = parentTrack, ReanimationId = reanimationId, OffsetX = dx, OffsetY = dy, PlayTrack = playTrack, LoopType = loopType, AnimRate = animRate, ScaleX = scaleX, ScaleY = scaleY, RotationDegrees = rotationDegrees });
		}
		public PlantHandle Register()
		{
			string resolvedId;
			this.mDef.ProjectileType = OwnerTools.ResolveProjectile(this.mProjectileId, this.mProjectileHandle, this.mDef.ProjectileType, out resolvedId);
			int id;
			using (ModContext.Activate(this.mOwner)) id = ModContentRegistry.RegisterPlant(this.mDef);
			return new PlantHandle(id, this.mDef.Id);
		}
	}

	public sealed class ProjectileBuilder
	{
		private readonly ModOwner mOwner;
		private readonly ModProjectileDefinition mDef;
		internal ProjectileBuilder(ModOwner theOwner, string theId) { this.mOwner = theOwner; this.mDef = new ModProjectileDefinition(); this.mDef.Id = theId; this.mDef.Name = theId; }
		public ProjectileBuilder Name(string v) { this.mDef.Name = v; return this; }
		public ProjectileBuilder Visual(int v) { this.mDef.VisualType = v; return this; }
		/// <summary>使用自定义图像（ModArtRegistry 美术 Id 或原版 IMAGE_*）；frameCount/frameTicks 可播放横向逐帧动画。</summary>
		public ProjectileBuilder CustomImage(string artId, int frameCount = 1, int frameTicks = 1) { this.mDef.VisualArtId = artId ?? string.Empty; this.mDef.VisualFrameCount = Math.Max(1, frameCount); this.mDef.VisualFrameTicks = Math.Max(1, frameTicks); return this; }
		public ProjectileBuilder Damage(int v) { this.mDef.Damage = v; return this; }
		public ProjectileBuilder FromZombie(bool v = true) { this.mDef.FromZombie = v; return this; }
		/// <summary>true=碰撞僵尸时忽略发射行 mRow，完全按当前坐标矩形重叠判定（直接命中/心灵控制目标/溅射均适用）；默认false保持只打本行。</summary>
		public ProjectileBuilder IgnoreZombieRow(bool v = true) { this.mDef.IgnoreZombieRow = v; return this; }
		public ProjectileBuilder Chill(bool v = true) { this.mDef.Chill = v; return this; }
		public ProjectileBuilder Tint(int r, int g, int b) { this.mDef.TintR = r; this.mDef.TintG = g; this.mDef.TintB = b; return this; }
		public ProjectileBuilder Splash(float radius, int damage = 0) { this.mDef.SplashRadius = Math.Max(0f, radius); this.mDef.SplashDamage = Math.Max(0, damage); return this; }
		public ProjectileBuilder Pierce(int additionalTargets) { this.mDef.PierceCount = Math.Max(0, additionalTargets); return this; }
		public ProjectileBuilder Lifetime(int ticks) { this.mDef.LifetimeTicks = Math.Max(0, ticks); return this; }
		public ProjectileBuilder AppliesStatus(string statusId, int durationTicks = -1) { this.mDef.StatusEffectId = statusId; this.mDef.StatusDurationTicks = durationTicks; return this; }
		/// <summary>启用/关闭原版式抛物线抛射（自动瞄准本行最近相反阵营目标）。</summary>
		public ProjectileBuilder Lobbed(bool v = true) { this.mDef.Lobbed = v; return this; }
		/// <summary>启用抛物线并设置参数：标称水平飞行tick、上抛初速、每tick重力加速度、下降落地posZ阈值、目标X/Y偏移、无目标兜底距离。</summary>
		public ProjectileBuilder Lob(float flightTicks = 120f, float riseSpeed = 7f, float gravity = 0.115f, float landingHeight = -25f, float targetOffsetX = 0f, float targetOffsetY = 0f, float fallbackDistance = 700f)
		{
			this.mDef.Lobbed = true; this.mDef.LobFlightTicks = flightTicks; this.mDef.LobRiseSpeed = riseSpeed; this.mDef.LobGravity = gravity;
			this.mDef.LobLandingHeight = landingHeight; this.mDef.LobTargetOffsetX = targetOffsetX; this.mDef.LobTargetOffsetY = targetOffsetY; this.mDef.LobFallbackDistance = fallbackDistance;
			return this;
		}
		/// <summary>自定义子弹旋转表现：初始角度（度）与每tick旋转角度（度）。</summary>
		public ProjectileBuilder Spin(float initialDegrees = 0f, float degreesPerTick = 0f) { this.mDef.InitialRotationDegrees = initialDegrees; this.mDef.SpinDegreesPerTick = degreesPerTick; return this; }
		/// <summary>使用轨迹对象接管每 tick 坐标（sin/cos/螺旋/追踪等任意曲线）。</summary>
		public ProjectileBuilder Trajectory(ModProjectileTrajectory trajectory) { this.mDef.Trajectory = trajectory; return this; }
		/// <summary>使用轨迹委托接管每 tick 坐标：回调内设置 ctx.X/Y/Z；initialize 在初始化时调用一次。</summary>
		public ProjectileBuilder Trajectory(Action<ModProjectileContext> update, Action<ModProjectileContext> initialize = null) { this.mDef.TrajectoryUpdate = update; this.mDef.TrajectoryInitialize = initialize; return this; }
		public ProjectileBuilder Behaviour(ModProjectileBehaviour v) { this.mDef.Behaviour = v; return this; }
		public ProjectileHandle Register()
		{
			int id;
			using (ModContext.Activate(this.mOwner)) id = ModContentRegistry.RegisterProjectile(this.mDef);
			return new ProjectileHandle(id, this.mDef.Id);
		}
	}

	public sealed class ZombieBuilder
	{
		private readonly ModOwner mOwner;
		private readonly ModZombieArchetypeDefinition mDef;
		private string mProjectileId;
		private ProjectileHandle mProjectileHandle;
		internal ZombieBuilder(ModOwner theOwner, string theId) { this.mOwner = theOwner; this.mDef = new ModZombieArchetypeDefinition(); this.mDef.Id = theId; this.mDef.Name = theId; this.mDef.ElitePoints = 0; }
		public ZombieBuilder Name(string v) { this.mDef.Name = v; return this; }
		public ZombieBuilder Base(int v) { this.mDef.BaseZombieType = v; return this; }
		public ZombieBuilder ElitePoints(int v) { this.mDef.ElitePoints = v; return this; }
		/// <summary>设置僵尸点数（普通出怪预算消耗；与精英点数独立）。</summary>
		public ZombieBuilder ZombiePoints(int v) { this.mDef.ZombiePoints = v; return this; }
		/// <summary>设置注册默认权重（基础波次选怪 / 精英池筛选与系统2权重=权重/精英点数）。</summary>
		public ZombieBuilder ZombieWeight(int v) { this.mDef.ZombieWeight = v; return this; }
		/// <summary>图鉴显示策略：Auto=精英默认隐藏/新僵尸默认显示；Show 强制显示；Hide 强制隐藏。</summary>
		public ZombieBuilder AlmanacVisibility(ModAlmanacVisibility v) { this.mDef.AlmanacVisibility = v; return this; }
		/// <summary>强制在图鉴显示（省略=true）；精英也可使用自动文案或配合自写 ModAlmanacEntry。</summary>
		public ZombieBuilder ShowInAlmanac(bool v = true) { this.mDef.AlmanacVisibility = v ? ModAlmanacVisibility.Show : ModAlmanacVisibility.Hide; return this; }
		/// <summary>强制不在图鉴显示（新僵尸默认显示，可用此隐藏）。</summary>
		public ZombieBuilder HideInAlmanac() { this.mDef.AlmanacVisibility = ModAlmanacVisibility.Hide; return this; }
		/// <summary>是否在选卡界面僵尸预览中展示（普通新僵尸默认展示，可设 false 隐藏；精英默认仅图鉴可见时展示）。</summary>
		public ZombieBuilder ShowInSeedPreview(bool v = true) { this.mDef.ShowInSeedPreview = v; return this; }
		public ZombieBuilder HealthScale(float v) { this.mDef.HealthScale = v; return this; }
		public ZombieBuilder BonusHealth(int v) { this.mDef.BonusHealth = v; return this; }
		public ZombieBuilder Speed(float v) { this.mDef.SpeedScale = v; return this; }
		public ZombieBuilder Tint(int r, int g, int b) { this.mDef.TintR = r; this.mDef.TintG = g; this.mDef.TintB = b; return this; }
		public ZombieBuilder Description(string v) { this.mDef.Description = v; return this; }
		public ZombieBuilder Behaviour(ModZombieBehaviour v) { this.mDef.Behaviour = v; return this; }
		/// <summary>追加一条定义级动画绑定（主体或附件）；子精英未配置时继承父级整个列表。</summary>
		public ZombieBuilder Animation(ModEntityAnimationBinding binding) { if (binding != null) { if (this.mDef.Animations == null) this.mDef.Animations = new List<ModEntityAnimationBinding>(); this.mDef.Animations.Add(binding); } return this; }
		public ZombieBuilder Animations(params ModEntityAnimationBinding[] bindings) { if (bindings != null) foreach (ModEntityAnimationBinding b in bindings) this.Animation(b); return this; }
		/// <summary>替换僵尸主体重动画（自定义 MOD 重动画或原版 ReanimationType 名）。</summary>
		public ZombieBuilder BodyAnimation(string reanimationId, string playTrack = null, Sexy.TodLib.ReanimLoopType loopType = Sexy.TodLib.ReanimLoopType.REANIM_LOOP, float animRate = 0f)
		{
			return this.Animation(new ModEntityAnimationBinding { ReanimationId = reanimationId, PlayTrack = playTrack, LoopType = loopType, AnimRate = animRate });
		}
		/// <summary>向僵尸主体（自定义主体）指定轨道挂接原版或自定义重动画附件，如自定义头部。</summary>
		public ZombieBuilder AttachAnimation(string parentTrack, string reanimationId, int dx = 0, int dy = 0, string playTrack = null, Sexy.TodLib.ReanimLoopType loopType = Sexy.TodLib.ReanimLoopType.REANIM_LOOP, float animRate = 0f, float scaleX = 1f, float scaleY = 1f, float rotationDegrees = 0f)
		{
			return this.Animation(new ModEntityAnimationBinding { ParentTrack = parentTrack, ReanimationId = reanimationId, OffsetX = dx, OffsetY = dy, PlayTrack = playTrack, LoopType = loopType, AnimRate = animRate, ScaleX = scaleX, ScaleY = scaleY, RotationDegrees = rotationDegrees });
		}
		public ZombieBuilder Throws(int projectileType, int every) { this.mDef.ProjectileType = projectileType; this.mDef.ShootInterval = every; this.mProjectileId = null; this.mProjectileHandle = ProjectileHandle.None; return this; }
		public ZombieBuilder Throws(ProjectileHandle projectile, int every) { this.mDef.ShootInterval = every; this.mProjectileHandle = projectile; this.mProjectileId = null; return this; }
		public ZombieBuilder Throws(string projectileId, int every) { this.mDef.ShootInterval = every; this.mProjectileId = projectileId; this.mProjectileHandle = ProjectileHandle.None; return this; }
		public ZombieHandle Register()
		{
			string resolvedId;
			this.mDef.ProjectileType = OwnerTools.ResolveProjectile(this.mProjectileId, this.mProjectileHandle, this.mDef.ProjectileType, out resolvedId);
			int id;
			using (ModContext.Activate(this.mOwner)) id = ModContentRegistry.RegisterZombieArchetype(this.mDef);
			return new ZombieHandle(id, this.mDef.Id);
		}
	}

	/// <summary>P2-15 状态效果流式构建器；所有数值/着色/周期伤害由调用方传入。</summary>
	public sealed class StatusBuilder
	{
		private readonly ModOwner mOwner;
		private readonly ModStatusDefinition mDef;
		internal StatusBuilder(ModOwner theOwner, string theId) { this.mOwner = theOwner; this.mDef = new ModStatusDefinition(); this.mDef.Id = theId; this.mDef.Name = theId; }
		public StatusBuilder Name(string v) { this.mDef.Name = v; return this; }
		public StatusBuilder Duration(int ticks) { this.mDef.DurationTicks = ticks; return this; }
		public StatusBuilder MaxStacks(int v) { this.mDef.MaxStacks = v; return this; }
		public StatusBuilder StackMode(ModStatusStackMode v) { this.mDef.StackMode = v; return this; }
		public StatusBuilder Speed(float multiplier) { this.mDef.SpeedMultiplier = multiplier; return this; }
		public StatusBuilder DamagePerTick(int amount, int everyTicks = 50) { this.mDef.DamagePerTick = amount; this.mDef.TickIntervalTicks = everyTicks; return this; }
		public StatusBuilder Chill(bool v = true) { this.mDef.ApplyChill = v; return this; }
		public StatusBuilder Tint(int r, int g, int b) { this.mDef.TintR = r; this.mDef.TintG = g; this.mDef.TintB = b; return this; }
		public StatusBuilder Target(ModStatusTarget v) { this.mDef.TargetEntity = v; return this; }
		public StatusBuilder HealPerTick(int amount, int everyTicks = 50) { this.mDef.HealPerTick = amount; this.mDef.TickIntervalTicks = everyTicks; return this; }
		public StatusBuilder DamageReduction(float ratio) { this.mDef.DamageReduction = ratio; return this; }
		public ModStatusDefinition Register()
		{
			using (ModContext.Activate(this.mOwner)) return ModStatusRegistry.RegisterStatus(this.mDef);
		}
	}

	public sealed class FormBuilder
	{
		private readonly ModPlantFormDefinition mDef;
		private string mProjectileId;
		private ProjectileHandle mProjectileHandle;
		internal FormBuilder(string theName) { this.mDef = new ModPlantFormDefinition(); this.mDef.Name = theName ?? string.Empty; }
		public FormBuilder Name(string v) { this.mDef.Name = v; return this; }
		public FormBuilder Mechanic(string v) { this.mDef.Mechanic = v; return this; }
		public FormBuilder Sun(int amount, int every) { this.mDef.SunProduction = amount; this.mDef.SunInterval = every; return this; }
		public FormBuilder Attack(int every, int shots, int projectileType) { this.mDef.AttackInterval = every; this.mDef.ShotsPerAttack = shots; this.mDef.ProjectileType = projectileType; this.mProjectileId = null; this.mProjectileHandle = ProjectileHandle.None; return this; }
		public FormBuilder Attack(int every, int shots, ProjectileHandle projectile) { this.mDef.AttackInterval = every; this.mDef.ShotsPerAttack = shots; this.mProjectileHandle = projectile; this.mProjectileId = null; return this; }
		public FormBuilder Attack(int every, int shots, string projectileId) { this.mDef.AttackInterval = every; this.mDef.ShotsPerAttack = shots; this.mProjectileId = projectileId; this.mProjectileHandle = ProjectileHandle.None; return this; }
		public FormBuilder Health(int v) { this.mDef.MaxHealth = v; return this; }
		public FormBuilder Switch(int cooldownTicks, int sunCost) { this.mDef.SwitchCooldown = cooldownTicks; this.mDef.SwitchSunCost = sunCost; return this; }
		public FormBuilder Tint(int r, int g, int b) { this.mDef.TintR = r; this.mDef.TintG = g; this.mDef.TintB = b; return this; }
		public FormBuilder Behaviour(ModPlantBehaviour v) { this.mDef.Behaviour = v; return this; }
		/// <summary>设置该形态在卡槽/选卡上的现场合成头像规则；未设置时沿用植物规则并把 Tint 套到头像上。</summary>
		public FormBuilder Avatar(ModPlantAvatarRule rule) { this.mDef.AvatarRule = rule; return this; }
		public FormBuilder Avatar(int sourceVisualSeed, int tintR = 255, int tintG = 255, int tintB = 255, bool flipX = false, float scale = 1f)
		{
			this.mDef.AvatarRule = new ModPlantAvatarRule { SourceVisualSeed = sourceVisualSeed, TintR = tintR, TintG = tintG, TintB = tintB, FlipX = flipX, Scale = scale };
			return this;
		}
		/// <summary>用自定义美术（ModArtRegistry 注册的图片）作为该形态的卡槽/选卡头像底图。</summary>
		public FormBuilder AvatarArt(string artId, int frame = 0, int tintR = 255, int tintG = 255, int tintB = 255, bool flipX = false, float scale = 1f)
		{
			this.mDef.AvatarRule = new ModPlantAvatarRule { ArtId = artId, ArtFrame = frame, TintR = tintR, TintG = tintG, TintB = tintB, FlipX = flipX, Scale = scale };
			return this;
		}
		/// <summary>指定该形态用哪段重动画渲染卡面头像；不设置时沿用植物动画快照并套用形态 Tint。</summary>
		public FormBuilder AvatarAnimation(string animationId, string animationTrack = null, float animationTime = 0f)
		{
			this.mDef.AvatarRule = new ModPlantAvatarRule { AnimationId = animationId, AnimationTrack = animationTrack, AnimationTime = animationTime };
			return this;
		}
		/// <summary>提交构建；字符串子弹引用在这里解析为稳定数值。</summary>
		public ModPlantFormDefinition Build()
		{
			string resolvedId;
			this.mDef.ProjectileType = OwnerTools.ResolveProjectile(this.mProjectileId, this.mProjectileHandle, this.mDef.ProjectileType, out resolvedId);
			return this.mDef;
		}
		/// <summary>提交构建并追加到指定植物形态数组（配合 PlantFormApi.Register 使用）。</summary>
		public static ModPlantFormDefinition[] Array(params FormBuilder[] theBuilders)
		{
			if (theBuilders == null) return new ModPlantFormDefinition[0];
			ModPlantFormDefinition[] arr = new ModPlantFormDefinition[theBuilders.Length];
			for (int i = 0; i < arr.Length; i++) arr[i] = theBuilders[i] == null ? null : theBuilders[i].Build();
			return arr;
		}
	}

	/// <summary>高层内容入口：AddAll.Content.*。</summary>
	public sealed class ContentFacade
	{
		internal ContentFacade() { }
		public PlantBuilder Plant(string theId) { return new PlantBuilder(ModContext.ResolveOwner(Assembly.GetCallingAssembly()), theId); }
		public ProjectileBuilder Projectile(string theId) { return new ProjectileBuilder(ModContext.ResolveOwner(Assembly.GetCallingAssembly()), theId); }
		public ZombieBuilder Zombie(string theId) { return new ZombieBuilder(ModContext.ResolveOwner(Assembly.GetCallingAssembly()), theId); }
		public StatusBuilder Status(string theId) { return new StatusBuilder(ModContext.ResolveOwner(Assembly.GetCallingAssembly()), theId); }
		public FormBuilder Form(string theName) { return new FormBuilder(theName); }
		public ModStatusDefinition RegisterStatus(ModStatusDefinition theDefinition) { return AddAllContentApi.RegisterStatus(theDefinition); }
		public bool TryResolveStatus(string theId, out ModStatusDefinition theDefinition) { return ModStatusRegistry.TryGetStatusDefinition(theId, out theDefinition); }

		public PlantHandle Register(ModPlantDefinition theDefinition) { return new PlantHandle(AddAllContentApi.RegisterPlant(theDefinition), theDefinition != null ? theDefinition.Id : null); }
		public ProjectileHandle Register(ModProjectileDefinition theDefinition) { return new ProjectileHandle(AddAllContentApi.RegisterProjectile(theDefinition), theDefinition != null ? theDefinition.Id : null); }
		public ZombieHandle Register(ModZombieArchetypeDefinition theDefinition) { return new ZombieHandle(AddAllContentApi.RegisterZombie(theDefinition), theDefinition != null ? theDefinition.Id : null); }

		public bool TryResolvePlant(string theId, out PlantHandle theHandle) { int v; if (ModContentRegistry.TryGetPlantSeedTypeById(theId, out v)) { theHandle = new PlantHandle(v, theId); return true; } theHandle = PlantHandle.None; return false; }
		public bool TryResolveProjectile(string theId, out ProjectileHandle theHandle) { int v; if (ModContentRegistry.TryGetProjectileTypeById(theId, out v)) { theHandle = new ProjectileHandle(v, theId); return true; } theHandle = ProjectileHandle.None; return false; }
		public bool TryResolveZombie(string theId, out ZombieHandle theHandle) { int v; if (ModContentRegistry.TryGetZombieArchetypeId(theId, out v)) { theHandle = new ZombieHandle(v, theId); return true; } theHandle = ZombieHandle.None; return false; }
		public PlantHandle ResolvePlant(string theId) { PlantHandle h; if (!TryResolvePlant(theId, out h)) throw new InvalidOperationException("未注册的植物 Id: " + theId); return h; }
		public ProjectileHandle ResolveProjectile(string theId) { ProjectileHandle h; if (!TryResolveProjectile(theId, out h)) throw new InvalidOperationException("未注册的子弹 Id: " + theId); return h; }
		public ZombieHandle ResolveZombie(string theId) { ZombieHandle h; if (!TryResolveZombie(theId, out h)) throw new InvalidOperationException("未注册的僵尸原型 Id: " + theId); return h; }

		public bool IsPlantActive(PlantHandle h) { return ModContentRegistry.IsPlantActive(h.Value); }
		public bool IsProjectileActive(ProjectileHandle h) { return ModContentRegistry.IsProjectileActive(h.Value); }
		public bool IsZombieActive(ZombieHandle h) { return ModContentRegistry.IsZombieArchetypeActive(h.Value); }

		/// <summary>汇总所有已注册内容（含其它 MOD 的；软停用项标记 IsActive=false）。</summary>
		public IReadOnlyList<ContentInfo> Summary()
		{
			List<ContentInfo> list = new List<ContentInfo>();
			foreach (int seed in ModContentRegistry.GetCustomPlantSeedTypes()) AddPlantInfo(list, seed, true);
			// 停用植物：通过已知 id 查询状态补充（GetCustomPlantSeedTypes 只列活跃项）
			foreach (ModPlantDefinition def in ModContentRegistry.GetAllPlantDefinitions())
			{
				if (def != null && !def.IsActive) list.Add(new ContentInfo { Kind = "plant", Id = def.Id, Name = def.Name, NumericId = ModContentRegistry.GetPlantSeedTypeById(def.Id), OwnerId = def.OwnerId, IsActive = false });
			}
			foreach (ModZombieArchetypeDefinition z in ModContentRegistry.GetZombieArchetypes()) list.Add(new ContentInfo { Kind = "zombie", Id = z.Id, Name = z.Name, NumericId = ModContentRegistry.GetZombieArchetypeId(z.Id), OwnerId = z.OwnerId, IsActive = z.IsActive });
			foreach (ModZombieArchetypeDefinition z in ModContentRegistry.GetAllZombieDefinitions()) if (z != null && !z.IsActive) list.Add(new ContentInfo { Kind = "zombie", Id = z.Id, Name = z.Name, NumericId = ModContentRegistry.GetZombieArchetypeId(z.Id), OwnerId = z.OwnerId, IsActive = false });
			foreach (ModProjectileDefinition p in ModContentRegistry.GetAllProjectileDefinitions()) list.Add(new ContentInfo { Kind = "projectile", Id = p.Id, Name = p.Name, NumericId = ModContentRegistry.GetProjectileTypeById(p.Id), OwnerId = p.OwnerId, IsActive = p.IsActive });
			return list.OrderBy(i => i.Kind).ThenBy(i => i.NumericId).ToArray();
		}
		private static void AddPlantInfo(List<ContentInfo> list, int seed, bool active)
		{
			ModPlantDefinition def = ModContentRegistry.GetPlantDefinition(seed);
			if (def != null) list.Add(new ContentInfo { Kind = "plant", Id = def.Id, Name = def.Name, NumericId = seed, OwnerId = def.OwnerId, IsActive = def.IsActive });
		}
	}

	/// <summary>关卡门面：包装 ModLevelRegistry，保留其全部能力并提供更简短的注册入口。</summary>
	public sealed class LevelFacade
	{
		internal LevelFacade() { }
		public ModLevelDefinition Register(ModLevelDefinition theDefinition)
		{
			ModOwner owner = ModContext.ResolveOwner(Assembly.GetCallingAssembly());
			using (ModContext.Activate(owner)) return ModLevelRegistry.Register(theDefinition);
		}
		/// <summary>为已注册自定义关卡声明自己的精英允许白名单（最高优先级；空列表=禁止所有精英）。</summary>
		public ModLevelDefinition RegisterAllowedElites(string levelId, params string[] eliteIds)
		{
			ModOwner owner = ModContext.ResolveOwner(Assembly.GetCallingAssembly());
			using (ModContext.Activate(owner)) return ModLevelRegistry.RegisterAllowedElites(levelId, eliteIds);
		}
		/// <summary>清除自定义关卡的精英白名单覆盖并恢复普通规则解析。</summary>
		public bool ClearAllowedElites(string levelId)
		{
			ModOwner owner = ModContext.ResolveOwner(Assembly.GetCallingAssembly());
			using (ModContext.Activate(owner)) return ModLevelRegistry.ClearAllowedElites(levelId);
		}
		public bool TryGetAllowedElites(string levelId, out string[] eliteIds) { return ModLevelRegistry.TryGetAllowedEliteIdsForLevel(levelId, out eliteIds); }
		public ModLevelDefinition RegisterMiniGame(string id, string name, int templateGameMode, Action<object> onReady = null, string description = null) { return this.Register(this.Make(id, name, ModLevelCategory.MiniGame, templateGameMode, onReady, description)); }
		public ModLevelDefinition RegisterIZombie(string id, string name, int templateGameMode, Action<object> onReady = null, string description = null) { return this.Register(this.Make(id, name, ModLevelCategory.IZombie, templateGameMode, onReady, description)); }
		public ModLevelDefinition RegisterVasebreaker(string id, string name, int templateGameMode, Action<object> onReady = null, string description = null) { return this.Register(this.Make(id, name, ModLevelCategory.Vasebreaker, templateGameMode, onReady, description)); }
		public ModLevelDefinition RegisterAdventure(string id, string name, int adventureTemplateLevel, int rewardPlantSeedType = -1, Action<object> onReady = null, string description = null)
		{
			ModLevelDefinition d = this.Make(id, name, ModLevelCategory.Adventure, 0, onReady, description);
			d.AdventureTemplateLevel = adventureTemplateLevel; d.RewardPlantSeedType = rewardPlantSeedType;
			return this.Register(d);
		}
		private ModLevelDefinition Make(string id, string name, ModLevelCategory category, int templateGameMode, Action<object> onReady, string description)
		{
			ModLevelDefinition d = new ModLevelDefinition();
			d.Id = id; d.Name = name; d.Category = category; d.TemplateGameMode = templateGameMode; d.OnReady = onReady; d.Description = description ?? string.Empty;
			return d;
		}
		public void SetPageSize(ModLevelCategory category, int pageSize) { ModOwner owner = ModContext.ResolveOwner(Assembly.GetCallingAssembly()); using (ModContext.Activate(owner)) ModLevelRegistry.SetEntryPageSize(category, pageSize); }
		public int GetPageSize(ModLevelCategory category) { return ModLevelRegistry.GetEntryPageSize(category); }
		public bool EnableAdventureEntry { get { return ModLevelRegistry.EnableAdventureEntry; } set { ModLevelRegistry.EnableAdventureEntry = value; } }
		public IReadOnlyList<ModLevelDefinition> All { get { return ModLevelRegistry.AllLevels; } }
		public IReadOnlyList<ModLevelDefinition> Get(ModLevelCategory category) { return ModLevelRegistry.GetLevels(category); }
		public bool Launch(string id) { return ModLevelRegistry.LaunchCustomLevel(id); }
		public bool IsAdventureCompleted(string id) { return ModLevelRegistry.IsAdventureLevelCompleted(id); }
		public bool TryEnterNextAdventure() { return ModLevelRegistry.TryEnterNextAdventureLevel(); }
		public ModLevelEntryDefinition RegisterEntry(ModLevelEntryDefinition theEntry)
		{
			ModOwner owner = ModContext.ResolveOwner(Assembly.GetCallingAssembly());
			using (ModContext.Activate(owner)) return ModLevelRegistry.RegisterEntry(theEntry);
		}
		public ModLevelEntryDefinition RegisterCustomEntry(string id, string label, string levelId, string description = null, ModMenuScope scope = ModMenuScope.Menu, bool requiresCheatMode = false)
		{
			return this.RegisterCustomEntry(id, label, null, levelId, description, scope, requiresCheatMode);
		}
		public ModLevelEntryDefinition RegisterCustomEntry(string id, string label, Action onActivate, string description = null, ModMenuScope scope = ModMenuScope.Menu, bool requiresCheatMode = false)
		{
			return this.RegisterCustomEntry(id, label, onActivate, null, description, scope, requiresCheatMode);
		}
		private ModLevelEntryDefinition RegisterCustomEntry(string id, string label, Action onActivate, string levelId, string description, ModMenuScope scope, bool requiresCheatMode)
		{
			ModLevelEntryDefinition e = new ModLevelEntryDefinition();
			e.Id = id; e.Label = label; e.Description = description ?? string.Empty; e.LevelId = levelId ?? string.Empty; e.OnActivate = onActivate; e.Scope = scope; e.RequiresCheatMode = requiresCheatMode;
			return this.RegisterEntry(e);
		}
		public IReadOnlyList<ModLevelEntryDefinition> Entries { get { return ModLevelRegistry.Entries; } }
	}

	/// <summary>基础场景状态门面（P0 标量查询；完整实体枚举属于 P1）。</summary>
	public sealed class SceneFacade
	{
		internal SceneFacade() { }
		public object CurrentBoard() { return ModSceneQuery.CurrentBoard(); }
		public int CardSlots(object theBoard = null) { return ModSceneQuery.CardSlots(theBoard ?? ModSceneQuery.CurrentBoard()); }
		public int Sun(object theBoard = null) { return ModSceneQuery.Sun(theBoard ?? ModSceneQuery.CurrentBoard()); }
		public int Wave(object theBoard = null) { return ModSceneQuery.Wave(theBoard ?? ModSceneQuery.CurrentBoard()); }
		public int Level(object theBoard = null) { return ModSceneQuery.Level(theBoard ?? ModSceneQuery.CurrentBoard()); }
		public ModPlantView[] Plants(object theBoard = null, bool includeDead = false) { return ModSceneApi.GetPlants(theBoard, includeDead); }
		public ModZombieView[] Zombies(object theBoard = null, bool includeDead = false) { return ModSceneApi.GetZombies(theBoard, includeDead); }
		public ModProjectileView[] Projectiles(object theBoard = null, bool includeDead = false) { return ModSceneApi.GetProjectiles(theBoard, includeDead); }
		public ModPlantView[] PlantsInRow(int row, object theBoard = null, bool includeDead = false) { return ModSceneApi.GetPlantsInRow(theBoard, row, includeDead); }
		public ModZombieView[] ZombiesInRow(int row, object theBoard = null, bool includeDead = false) { return ModSceneApi.GetZombiesInRow(theBoard, row, includeDead); }
		public ModZombieView[] ZombiesNear(float x, float radius, int row = -1, object theBoard = null, bool includeDead = false) { return ModSceneApi.GetZombiesNear(theBoard, x, radius, row, includeDead); }
		public ModPlantView PlantAt(int row, int col, object theBoard = null) { return ModSceneApi.GetPlantAt(theBoard, row, col); }
		public int ForEachPlant(Action<ModPlantView> action, object theBoard = null) { return ModSceneApi.ForEachPlant(theBoard, action); }
		public int ForEachZombie(Action<ModZombieView> action, object theBoard = null) { return ModSceneApi.ForEachZombie(theBoard, action); }
		public int ForEachProjectile(Action<ModProjectileView> action, object theBoard = null) { return ModSceneApi.ForEachProjectile(theBoard, action); }
	}

	/// <summary>统一入口门：AddAll.Content / AddAll.Levels / AddAll.Scene。</summary>
	public static class AddAll
	{
		private static readonly ContentFacade sContent = new ContentFacade();
		private static readonly LevelFacade sLevels = new LevelFacade();
		private static readonly SceneFacade sScene = new SceneFacade();
		public static ContentFacade Content { get { return sContent; } }
		public static LevelFacade Levels { get { return sLevels; } }
		public static SceneFacade Scene { get { return sScene; } }
		public static bool EnsureApi(int major, int minor) { return AddAllApi.EnsureApi(major, minor); }
		public static string Version { get { return AddAllApi.Version; } }
	}
}
