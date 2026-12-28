// ============================================================================
// PvZ.NET 可扩展内容「行为类」——模仿原版 Plant / Zombie / Projectile 的生命周期方法
//
// 设计：数据定义（ModContentRegistry 的 *Definition）负责身份、数值、外观与形态；
//       行为类负责代码逻辑。MOD 继承下列基类并重写需要的方法，Context 提供强类型封装：
//         * 原版对象/棋盘以 object 暴露（原版类型 internal）；
//         * 坐标、行、生命、子弹速度等常用字段可直接读写；
//         * 每实例计时器/自定义数据（Timer/Timer2/CustomFloat/Data）由游戏侧按实例保存；
//         * 辅助动作 SpawnZombieAt / SpawnZombieAtSelf / FireProjectile / ProduceSun / Heal；
//         * 回调异常逐个隔离，不影响游戏主循环。
//
// 分发点（非枚举项）：ModZombieBehaviour 的 OnSpawn/OnUpdate/OnTakeDamage/OnDeath；
//   ModPlantBehaviour 的 OnInitialize/OnTick/OnFormEnter/OnFormExit/OnClick/OnDie
//   （OnFire 为历史遗留回调，当前引擎不再调用，详见其注释）；
//   ModProjectileBehaviour 的 OnInitialize/OnUpdate/OnImpact/OnPlantHit/OnDie。
// 未绑定行为对象时仅一次字典查找/判空，原版逻辑完全不变。
// ============================================================================
using System;
using System.Collections.Generic;
using Lawn;

namespace Lawn.Modding
{
	/// <summary>僵尸行为上下文（每个僵尸实例复用）。</summary>
	public sealed class ModZombieContext
	{
		internal Zombie mZombie;
		public int Timer;
		public int Timer2;
		public float CustomFloat;
		public object Data;

		internal ModZombieContext(Zombie theZombie) { this.mZombie = theZombie; }

		/// <summary>底层 Lawn.Zombie（internal 类型，以 object 暴露）。</summary>
		public object Zombie { get { return this.mZombie; } }
		public object Board { get { return this.mZombie != null ? this.mZombie.mBoard : null; } }
		public int Row { get { return this.mZombie != null ? this.mZombie.mRow : -1; } }
		public float X { get { return this.mZombie != null ? this.mZombie.mPosX : 0f; } set { if (this.mZombie != null) this.mZombie.mPosX = value; } }
		public float Y { get { return this.mZombie != null ? this.mZombie.mPosY : 0f; } set { if (this.mZombie != null) this.mZombie.mPosY = value; } }
		public int Health { get { return this.mZombie != null ? this.mZombie.mBodyHealth : 0; } set { if (this.mZombie != null) this.mZombie.mBodyHealth = value; } }
		public int MaxHealth { get { return this.mZombie != null ? this.mZombie.mBodyMaxHealth : 0; } }
		public bool IsDead { get { return this.mZombie == null || this.mZombie.mDead; } }
		/// <summary>是否为关卡预览（-2）或 UI 展示（-3）非实战僵尸（同 ModWaveApi.IsNonGameplayZombie）。</summary>
		public bool IsNonGameplayZombie { get { return ModWaveApi.IsNonGameplayZombie(this.mZombie); } }
		public int ArchetypeId { get { return this.mZombie != null ? this.mZombie.mModZombieDefId : 0; } }

		/// <summary>统计棋盘上存活的指定僵尸原型数量（常用于限制召唤上限）。</summary>
		public int CountZombiesByArchetype(int theArchetypeId)
		{
			if (this.mZombie == null || this.mZombie.mBoard == null) return 0;
			int n = 0;
			List<Zombie> list = this.mZombie.mBoard.mZombies;
			for (int i = 0; i < list.Count; i++)
			{
				Zombie z = list[i];
				if (z != null && !z.mDead && z.mModZombieDefId == theArchetypeId) n++;
			}
			return n;
		}

		/// <summary>在指定行/像素 X 生成指定原型的僵尸（真实加入棋盘）。</summary>
		public object SpawnZombieAt(int theArchetypeId, int theRow, int thePixelX)
		{
			return SpawnZombieAt(theArchetypeId, theRow, thePixelX, ModZombieElitePolicy.MayBeElite);
		}

		/// <summary>在指定行/像素 X 生成指定原型的僵尸，并指定精英化策略。</summary>
		public object SpawnZombieAt(int theArchetypeId, int theRow, int thePixelX, ModZombieElitePolicy theElitePolicy)
		{
			if (this.mZombie == null) return null;
			return ModContentRegistry.SpawnZombieAt(this.mZombie.mBoard, theRow, thePixelX, theArchetypeId, theElitePolicy);
		}

		/// <summary>在当前僵尸所在位置（同 X、同行）召唤一只指定原型的僵尸。</summary>
		public object SpawnZombieAtSelf(int theArchetypeId)
		{
			return SpawnZombieAtSelf(theArchetypeId, ModZombieElitePolicy.MayBeElite);
		}

		/// <summary>在当前僵尸所在位置（同 X、同行）召唤一只指定原型的僵尸，并指定精英化策略。</summary>
		public object SpawnZombieAtSelf(int theArchetypeId, ModZombieElitePolicy theElitePolicy)
		{
			if (this.mZombie == null) return null;
			return ModContentRegistry.SpawnZombieAt(this.mZombie.mBoard, this.mZombie.mRow, (int)this.mZombie.mPosX, theArchetypeId, theElitePolicy);
		}

		/// <summary>在指定行/像素 X 生成原版僵尸，并指定精英化策略。</summary>
		public object SpawnVanillaZombieAt(int theZombieType, int theRow, int thePixelX, ModZombieElitePolicy theElitePolicy = ModZombieElitePolicy.MayBeElite)
		{
			if (this.mZombie == null) return null;
			return ModContentRegistry.SpawnVanillaZombieAt(this.mZombie.mBoard, theRow, thePixelX, theZombieType, theElitePolicy);
		}

		/// <summary>本行左侧（朝向房子方向）是否有存活植物，常用于判断远程僵尸是否开火。</summary>
		public bool HasPlantToLeft()
		{
			if (this.mZombie == null || this.mZombie.mBoard == null) return false;
			for (int i = 0; i < this.mZombie.mBoard.mPlants.Count; i++)
			{
				Plant p = this.mZombie.mBoard.mPlants[i];
				if (p != null && !p.mDead && p.mRow == this.mZombie.mRow && p.mX < this.mZombie.mPosX) return true;
			}
			return false;
		}

		/// <summary>从本僵尸位置向左侧发射一枚指定子弹（用于僵尸阵营的远程攻击/自定义抛射物行为）。</summary>
		public object FireProjectile(int theProjectileType, int theOffsetX, int theOffsetY)
		{
			if (this.mZombie == null || this.mZombie.mBoard == null) return null;
			int ro = Lawn.Board.MakeRenderOrder(RenderLayer.RENDER_LAYER_PROJECTILE, this.mZombie.mRow, 0);
			return this.mZombie.mBoard.AddProjectile((int)this.mZombie.mPosX + theOffsetX, (int)this.mZombie.mPosY + theOffsetY, ro, this.mZombie.mRow, (ProjectileType)theProjectileType);
		}
	}

	/// <summary>僵尸行为基类：模仿 Lawn.Zombie 生命周期方法。</summary>
	public abstract class ModZombieBehaviour
	{
		/// <summary>原型初始化完成、属性/着色已套用之后调用一次。</summary>
		public virtual void OnSpawn(ModZombieContext theCtx) { }
		/// <summary>正常行动状态下每逻辑帧调用（在 UpdatePlaying 及其内建原型更新/远程攻击之后，在 Bungee/Pogo 等特殊更新与 Animate 之前）。</summary>
		public virtual void OnUpdate(ModZombieContext theCtx) { }
		/// <summary>受到伤害时调用（在所有全局 Hook Prefix 之后、护甲/本体结算之前）。修改 damage/flags 生效；返回 true 取消本次伤害。</summary>
		public virtual bool OnTakeDamage(ModZombieContext theCtx, ref int theDamage, ref uint theDamageFlags) { return false; }
		/// <summary>僵尸被标记死亡时调用一次（可在此分裂/触发亡语）。</summary>
		public virtual void OnDeath(ModZombieContext theCtx) { }
	}

	/// <summary>植物行为上下文（每个植物实例复用）。</summary>
	public sealed class ModPlantContext
	{
		internal Plant mPlant;
		public int Timer;
		public int Timer2;
		public float CustomFloat;
		public object Data;
		/// <summary>
		/// 默认 true。对绑定到原版植物的行为有效：OnTick 之后仍会执行原版 UpdateShooting 等更新，置 false 可跳过它并由 MOD 完全接管。
		/// 对注册为 MOD 形态的植物无效：形态驱动植物的内建阳光/射击更新本身就不会执行，始终由 OnTick 负责全部逻辑。
		/// </summary>
		public bool UseDefaultUpdate = true;

		internal ModPlantContext(Plant thePlant) { this.mPlant = thePlant; }

		public object Plant { get { return this.mPlant; } }
		public object Board { get { return this.mPlant != null ? this.mPlant.mBoard : null; } }
		public int Row { get { return this.mPlant != null ? this.mPlant.mRow : -1; } }
		public int Col { get { return this.mPlant != null ? this.mPlant.mPlantCol : -1; } }
		public int SeedId { get { return this.mPlant != null ? (int)this.mPlant.mSeedType : -1; } }
		public int FormIndex { get { return this.mPlant != null ? this.mPlant.mModFormIndex : 0; } }
		public int Health { get { return this.mPlant != null ? this.mPlant.mPlantHealth : 0; } set { if (this.mPlant != null) this.mPlant.mPlantHealth = value; } }
		public int MaxHealth { get { return this.mPlant != null ? this.mPlant.mPlantMaxHealth : 0; } }
		public bool IsDead { get { return this.mPlant == null || this.mPlant.mDead; } }

		public void Heal(int theAmount)
		{
			if (this.mPlant == null || theAmount == 0) return;
			int max = Math.Max(1, this.mPlant.mPlantMaxHealth);
			// 用 long 计算增量并只补到当前上限，避免满血 + int.MaxValue 溢出反被钳到 1 血。
			if (theAmount <= 0) return;
			long healed = (long)this.mPlant.mPlantHealth + theAmount;
			this.mPlant.mPlantHealth = (int)Math.Max(1L, Math.Min(max, healed));
		}

		/// <summary>在本植物位置产出阳光：每 50 产出一枚可收集阳光。</summary>
		public object ProduceSun(int theSunAmount)
		{
			if (this.mPlant == null || this.mPlant.mBoard == null) return null;
			// ≤0 明确不产阳光；正整数按 50 向下取整，避免 Math.Abs(int.MinValue) 溢出和负需求反而产出。
			if (theSunAmount <= 0) return null;
			int coins = theSunAmount / 50;
			if (coins <= 0) return null;
			for (int i = 0; i < coins; i++)
			{
				this.mPlant.mBoard.AddCoin(this.mPlant.mX - i * 12, this.mPlant.mY + i * 6, CoinType.COIN_SUN, CoinMotion.COIN_MOTION_FROM_PLANT);
			}
			return null;
		}

		/// <summary>本行前方是否有存活僵尸，常用于判断射手是否开火。</summary>
		public bool HasZombieInRow()
		{
			if (this.mPlant == null || this.mPlant.mBoard == null) return false;
			// 草坪最右边界（格坐标 0..GRIDSIZEX-1，每格80像素）；僵尸未进入草坪前不属于可索敌目标。
			int lawnRightBoundary = Sexy.Constants.LAWN_XMIN + Sexy.Constants.GRIDSIZEX * 80;
			uint rangeFlags = (uint)this.mPlant.GetDamageRangeFlags(PlantWeapon.WEAPON_PRIMARY);
			for (int i = 0; i < this.mPlant.mBoard.mZombies.Count; i++)
			{
				Zombie z = this.mPlant.mBoard.mZombies[i];
				if (z == null || z.mDead || z.mRow != this.mPlant.mRow) continue;
				if (z.mX > lawnRightBoundary || z.mX < this.mPlant.mX - 20) continue;
				if (!z.EffectedByDamage(rangeFlags)) continue;
				return true;
			}
			return false;
		}

		/// <summary>从本植物位置发射一枚指定子弹（自动继承植物的伤害范围标志）。offset 相对于植物 mX/mY。</summary>
		public object FireProjectile(int theProjectileType, int theOffsetX, int theOffsetY)
		{
			if (this.mPlant == null || this.mPlant.mBoard == null) return null;
			int renderOrder = Lawn.Board.MakeRenderOrder(RenderLayer.RENDER_LAYER_PROJECTILE, this.mPlant.mRow, 0);
			Projectile p = this.mPlant.mBoard.AddProjectile(this.mPlant.mX + theOffsetX, this.mPlant.mY + theOffsetY, renderOrder, this.mPlant.mRow, (ProjectileType)theProjectileType);
			if (p != null) p.mDamageRangeFlags = this.mPlant.GetDamageRangeFlags(PlantWeapon.WEAPON_PRIMARY);
			return p;
		}

		/// <summary>播放与原版一致的射击动画（头/身 reanimation 的 anim_shooting）。MOD 形态由 UpdateModFormShootingPresentation 推进并收尾，不进入原版 UpdateShooting 的开火逻辑；绑定原版植物的行为才由原版 UpdateShooting 收尾。</summary>
		public void PlayShootAnimation()
		{
			if (this.mPlant != null) this.mPlant.PlayModShootingAnimation();
		}

		/// <summary>
		/// 从植物嘴部发射子弹：按视觉基线自动计算原版嘴部/发射口偏移并播放原版射击动画。
		/// 新植物射击请优先使用本方法，不再手写像素偏移。
		/// </summary>
		public object FireProjectileFromMouth(int theProjectileType)
		{
			if (this.mPlant == null || this.mPlant.mBoard == null) return null;
			int mouthX, mouthY;
			this.mPlant.GetModProjectileLaunchOffset(out mouthX, out mouthY);
			this.mPlant.PlayModShootingAnimation();
			return this.FireProjectile(theProjectileType, mouthX - this.mPlant.mX, mouthY - this.mPlant.mY);
		}

		/// <summary>在棋盘任意行/像素 X 生成指定原型的僵尸。</summary>
		public object SpawnZombieAt(int theArchetypeId, int theRow, int thePixelX)
		{
			return SpawnZombieAt(theArchetypeId, theRow, thePixelX, ModZombieElitePolicy.MayBeElite);
		}

		/// <summary>在棋盘指定行/像素 X 生成指定原型的僵尸，并指定精英化策略。</summary>
		public object SpawnZombieAt(int theArchetypeId, int theRow, int thePixelX, ModZombieElitePolicy theElitePolicy)
		{
			if (this.mPlant == null) return null;
			return ModContentRegistry.SpawnZombieAt(this.mPlant.mBoard, theRow, thePixelX, theArchetypeId, theElitePolicy);
		}

		/// <summary>在棋盘指定行/像素 X 生成原版僵尸，并指定精英化策略。</summary>
		public object SpawnVanillaZombieAt(int theZombieType, int theRow, int thePixelX, ModZombieElitePolicy theElitePolicy = ModZombieElitePolicy.MayBeElite)
		{
			if (this.mPlant == null) return null;
			return ModContentRegistry.SpawnVanillaZombieAt(this.mPlant.mBoard, theRow, thePixelX, theZombieType, theElitePolicy);
		}
	}

	/// <summary>植物（含每个形态）行为基类：模仿 Lawn.Plant 生命周期与动作方法。</summary>
	public abstract class ModPlantBehaviour
	{
		/// <summary>植物初始化并套用首形态后调用一次（绑定到原版植物时则在首次驱动更新的 OnTick 之前补调一次）。</summary>
		public virtual void OnInitialize(ModPlantContext theCtx) { }
		/// <summary>
		/// 每逻辑帧由 TickPlant 调用。MOD 形态（含给原版植物注册的多形态）执行完本回调即跳过原版 UpdateShooting 等内建更新，阳光生产/射击等机制需自行实现；
		/// 绑定到原版植物的行为在本回调之后仍会继续原版更新，可将 ctx.UseDefaultUpdate 置 false 以跳过。
		/// </summary>
		public virtual void OnTick(ModPlantContext theCtx) { }
		/// <summary>历史遗留回调：旧的内建射击流程会在生成子弹前调用并可修改 projectileType/shots；当前离线版形态管线不再调用 OnFire，请在 OnTick 中自行实现射击。</summary>
		public virtual void OnFire(ModPlantContext theCtx, ref int theProjectileType, ref int theShots) { }
		/// <summary>成功切换到新形态时调用（不限于点击：官方长按植物与第三方 RequestSwitch 等任意成功切换都会触发）。</summary>
		public virtual void OnFormEnter(ModPlantContext theCtx, int theOldForm, int theNewForm) { }
		/// <summary>形态即将离开（切换前）调用。</summary>
		public virtual void OnFormExit(ModPlantContext theCtx, int theLeavingForm, int theNextForm) { }
		/// <summary>旧式点击回调：仅当切换请求启用 OnClick（如官方长按植物切换）且切换成功时，在 OnFormEnter 之后调用；并非每次切换都会触发。</summary>
		public virtual void OnClick(ModPlantContext theCtx) { }
		/// <summary>植物死亡时调用一次。</summary>
		public virtual void OnDie(ModPlantContext theCtx) { }
	}

	/// <summary>子弹行为上下文（每个子弹实例复用）。</summary>
	public sealed class ModProjectileContext
	{
		internal Projectile mProjectile;
		internal float mOriginX;
		internal float mOriginY;
		internal float mOriginZ;
		public int Timer;
		public int Timer2;
		public float CustomFloat;
		public object Data;

		internal ModProjectileContext(Projectile theProjectile) { this.mProjectile = theProjectile; }

		public object Projectile { get { return this.mProjectile; } }
		public object Board { get { return this.mProjectile != null ? this.mProjectile.mBoard : null; } }
		public int Row { get { return this.mProjectile != null ? this.mProjectile.mRow : -1; } }
		public int Type { get { return this.mProjectile != null ? (int)this.mProjectile.mProjectileType : -1; } }
		public int Age { get { return this.mProjectile != null ? this.mProjectile.mProjectileAge : 0; } }
		/// <summary>当前旋转角（弧度）；自定义 DrawCallback 可直接传入 ModDrawContext.DrawArt。</summary>
		public float Rotation { get { return this.mProjectile != null ? this.mProjectile.mRotation : 0f; } set { if (this.mProjectile != null) this.mProjectile.mRotation = value; } }
		/// <summary>当前每 tick 旋转速度（弧度）。</summary>
		public float RotationSpeed { get { return this.mProjectile != null ? this.mProjectile.mRotationSpeed : 0f; } set { if (this.mProjectile != null) this.mProjectile.mRotationSpeed = value; } }
		/// <summary>当前自定义图集帧索引（由 VisualFrameCount/VisualFrameTicks 自动推进或回调修改）。</summary>
		public int Frame { get { return this.mProjectile != null ? this.mProjectile.mFrame : 0; } set { if (this.mProjectile != null) this.mProjectile.mFrame = value; } }
		public float X { get { return this.mProjectile != null ? this.mProjectile.mPosX : 0f; } set { if (this.mProjectile != null) this.mProjectile.mPosX = value; } }
		public float Y { get { return this.mProjectile != null ? this.mProjectile.mPosY : 0f; } set { if (this.mProjectile != null) this.mProjectile.mPosY = value; } }
		/// <summary>子弹高度偏移（mPosZ；负值向上，绘制/碰撞使用 mPosY + mPosZ）。</summary>
		public float Z { get { return this.mProjectile != null ? this.mProjectile.mPosZ : 0f; } set { if (this.mProjectile != null) this.mProjectile.mPosZ = value; } }
		/// <summary>本发子弹初始化时的初始坐标（用于相对轨迹计算，sin/cos 偏移等）。</summary>
		public float OriginX { get { return this.mOriginX; } }
		public float OriginY { get { return this.mOriginY; } }
		public float OriginZ { get { return this.mOriginZ; } }
		public bool FromZombie { get { return this.mProjectile != null && this.mProjectile.mProjectileType >= 0 && (ModContentRegistry.GetProjectileDefinition((int)this.mProjectile.mProjectileType) != null && ModContentRegistry.GetProjectileDefinition((int)this.mProjectile.mProjectileType).FromZombie); } }
		public float VelocityX { get { return this.mProjectile != null ? this.mProjectile.mVelX : 0f; } set { if (this.mProjectile != null) this.mProjectile.mVelX = value; } }
		public float VelocityY { get { return this.mProjectile != null ? this.mProjectile.mVelY : 0f; } set { if (this.mProjectile != null) this.mProjectile.mVelY = value; } }
		public bool IsDead { get { return this.mProjectile == null || this.mProjectile.mDead; } }
		/// <summary>本枚子弹是否忽略发射行做命中判定（对象级参数，可随时读取/修改；原版与自定义子弹均生效）。</summary>
		public bool IgnoreZombieRow { get { return this.mProjectile != null && this.mProjectile.mIgnoreZombieRowCollision; } set { if (this.mProjectile != null) this.mProjectile.mIgnoreZombieRowCollision = value; } }
	}

	/// <summary>子弹行为基类：模仿 Lawn.Projectile 生命周期与命中方法。</summary>
	public abstract class ModProjectileBehaviour
	{
		/// <summary>子弹初始化完成后调用一次。</summary>
		public virtual void OnInitialize(ModProjectileContext theCtx) { }
		/// <summary>每逻辑帧更新前调用（可修改坐标/速度等）。</summary>
		public virtual void OnUpdate(ModProjectileContext theCtx) { }
		/// <summary>子弹命中僵尸、原版伤害结算前调用；可修改 damage。目标可能为 null（例如纯粒子命中）。</summary>
		public virtual void OnImpact(ModProjectileContext theCtx, ModZombieContext theTarget, ref int theDamage) { }
		/// <summary>僵尸阵营自定义子弹命中植物、扣血前调用；可修改 damage。</summary>
		public virtual void OnPlantHit(ModProjectileContext theCtx, ModPlantContext thePlant, ref int theDamage) { }
		/// <summary>子弹销毁时调用一次。</summary>
		public virtual void OnDie(ModProjectileContext theCtx) { }
	}

	/// <summary>
	/// 自定义子弹轨迹基类：引擎在每 tick 调用 OnUpdate 后接管原生位移，使用回调写入的 ctx.X/Y/Z 作为本 tick 最终位置，
	/// 然后更新像素坐标并执行原版命中（僵尸/植物）、Pierce、离屏销毁等检测；可与 Behaviour 共存（Behaviour.OnUpdate 先执行）。
	/// 可用 ctx.Age、ctx.OriginX/Y/Z 与 sin/cos 等函数实现任意曲线；也可直接给 ModProjectileDefinition.TrajectoryUpdate 赋值 lambda。
	/// </summary>
	public abstract class ModProjectileTrajectory
	{
		public virtual void OnInitialize(ModProjectileContext theCtx) { }
		public abstract void OnUpdate(ModProjectileContext theCtx);
	}
}
