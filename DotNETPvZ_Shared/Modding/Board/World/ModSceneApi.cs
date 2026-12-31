// ============================================================================
// P1-10 公开只读实体视图与受控动作（不暴露 internal Lawn 类型给外置 MOD）
// * 查询返回类型化值视图（结构体句柄），默认过滤 mDead；ForEach 版本零列表分配。
// * 修改必须通过视图方法（Damage/Heal/ApplyStatus/Kill 等），统一走公开管线。
// ============================================================================
using System;
using System.Collections.Generic;

namespace Lawn.Modding
{
	public struct ModPlantView : IEquatable<ModPlantView>
	{
		internal Plant mPlant;
		public bool IsValid { get { return this.mPlant != null && !this.mPlant.mDead; } }
		public bool IsAlive { get { return this.IsValid; } }
		public object Plant { get { return this.mPlant; } }
		/// <summary>所属棋盘（离线/测试棋盘按实体归属换算屏幕坐标）。</summary>
		public object Board { get { return this.mPlant != null ? this.mPlant.mBoard : null; } }
		public int SeedType { get { return this.mPlant != null ? (int)this.mPlant.mSeedType : -1; } }
		public string ContentId { get { return this.mPlant != null && ModContentRegistry.IsCustomPlant((int)this.mPlant.mSeedType) ? (ModContentRegistry.GetPlantDefinition((int)this.mPlant.mSeedType) != null ? ModContentRegistry.GetPlantDefinition((int)this.mPlant.mSeedType).Id : null) : null; } }
		public int Row { get { return this.mPlant != null ? this.mPlant.mRow : -1; } }
		public int Col { get { return this.mPlant != null ? this.mPlant.mPlantCol : -1; } }
		public int X { get { return this.mPlant != null ? this.mPlant.mX : 0; } }
		public int Y { get { return this.mPlant != null ? this.mPlant.mY : 0; } }
		public int Health { get { return this.mPlant != null ? this.mPlant.mPlantHealth : 0; } }
		public int MaxHealth { get { return this.mPlant != null ? this.mPlant.mPlantMaxHealth : 0; } }
		public int FormIndex { get { return this.mPlant != null ? this.mPlant.mModFormIndex : 0; } }
		public int Damage(int theAmount) { return ModPlantDamageApi.Damage(this.mPlant, theAmount, ModPlantDamageKind.Generic, null, 0U); }
		public int Damage(int theAmount, ModPlantDamageKind theKind, object theSource = null) { return ModPlantDamageApi.Damage(this.mPlant, theAmount, theKind, theSource, 0U); }
		public void Heal(int theAmount)
		{
			if (this.mPlant == null || this.mPlant.mDead || theAmount <= 0) return;
			this.mPlant.mPlantHealth = Math.Min(this.mPlant.mPlantMaxHealth, this.mPlant.mPlantHealth + theAmount);
		}
		public bool HasStatus(string theStatusId) { return ModStatusRegistry.HasStatus(this.mPlant, theStatusId); }
		public int GetStatusStacks(string theStatusId) { return ModStatusRegistry.GetStatusStacks(this.mPlant, theStatusId); }
		public int GetStatusRemainingTicks(string theStatusId) { return ModStatusRegistry.GetStatusRemainingTicks(this.mPlant, theStatusId); }
		public string[] GetActiveStatusIds() { return ModStatusRegistry.GetActiveStatusIds(this.mPlant); }
		public bool Equals(ModPlantView o) { return ReferenceEquals(this.mPlant, o.mPlant); }
		public override bool Equals(object o) { return o is ModPlantView && this.Equals((ModPlantView)o); }
		public override int GetHashCode() { return this.mPlant != null ? this.mPlant.GetHashCode() : 0; }
		public static bool operator ==(ModPlantView a, ModPlantView b) { return ReferenceEquals(a.mPlant, b.mPlant); }
		public static bool operator !=(ModPlantView a, ModPlantView b) { return !ReferenceEquals(a.mPlant, b.mPlant); }
	}

	public struct ModZombieView : IEquatable<ModZombieView>
	{
		internal Zombie mZombie;
		public bool IsValid { get { return this.mZombie != null && !this.mZombie.mDead; } }
		public bool IsAlive { get { return this.IsValid && !this.mZombie.IsDeadOrDying(); } }
		public object Zombie { get { return this.mZombie; } }
		/// <summary>所属棋盘（离线/测试棋盘按实体归属计算行列，不依赖当前全局棋盘）。</summary>
		public object Board { get { return this.mZombie != null ? this.mZombie.mBoard : null; } }
		public int Row { get { return this.mZombie != null ? this.mZombie.mRow : -1; } }
		public float X { get { return this.mZombie != null ? this.mZombie.mPosX : 0f; } }
		public int Y { get { return this.mZombie != null ? (int)this.mZombie.mPosY : 0; } }
		public int Health { get { return this.mZombie != null ? this.mZombie.mBodyHealth : 0; } }
		public int MaxHealth { get { return this.mZombie != null ? this.mZombie.mBodyMaxHealth : 0; } }
		public int ZombieType { get { return this.mZombie != null ? (int)this.mZombie.mZombieType : -1; } }
		public int ArchetypeId { get { return this.mZombie != null ? this.mZombie.mModZombieDefId : 0; } }
		public string ArchetypeContentId
		{
			get
			{
				if (this.mZombie == null || this.mZombie.mModZombieDefId <= 0) return null;
				ModZombieArchetypeDefinition d = ModContentRegistry.GetZombieArchetype(this.mZombie.mModZombieDefId);
				return d != null ? d.Id : null;
			}
		}
		public bool IsElite { get { return this.ArchetypeId > 0; } }
		/// <summary>是否为关卡预览（-2）或 UI 展示（-3）非实战僵尸（同 ModWaveApi.IsNonGameplayZombie）。</summary>
		public bool IsNonGameplayZombie { get { return ModWaveApi.IsNonGameplayZombie(this.mZombie); } }
		public int ElitePoints { get { if (this.ArchetypeId <= 0) return 0; ModZombieArchetypeDefinition d = ModContentRegistry.GetZombieArchetype(this.ArchetypeId); return d != null ? d.ElitePoints : 0; } }
		/// <summary>该原型的僵尸点数（普通基础原型的出怪预算消耗；精英形态返回0，只使用独立的 ElitePoints）。</summary>
		public int ZombiePoints { get { return this.ArchetypeId > 0 ? ModContentRegistry.GetZombiePoints(this.ArchetypeId) : 0; } }
		/// <summary>该原型的注册默认权重（基础原型用于波次选怪，精英原型用于精英池筛选与系统2 权重/精英点数）。</summary>
		public int ZombieWeight { get { return this.ArchetypeId > 0 ? ModContentRegistry.GetZombieWeight(this.ArchetypeId) : 0; } }
		public bool IsChilled { get { return this.mZombie != null && this.mZombie.mChilledCounter > 0; } }
		public float VelocityX { get { return this.mZombie != null ? this.mZombie.mVelX : 0f; } }
		/// <summary>宿主 ZombiePhase 枚举的整数值；只读，避免 MOD 为读阶段而反射私有字段。</summary>
		public int Phase { get { return this.mZombie != null ? (int)this.mZombie.mZombiePhase : -1; } }
		/// <summary>宿主阶段名（如 PHASE_POLEVAULTER_IN_VAULT）。只读，用于无需引用内部枚举的语义判断。</summary>
		public string PhaseName { get { return this.mZombie != null ? this.mZombie.mZombiePhase.ToString() : string.Empty; } }
		public bool IsInPhase(string thePhaseName) { return !string.IsNullOrEmpty(thePhaseName) && string.Equals(this.PhaseName, thePhaseName.Trim(), StringComparison.OrdinalIgnoreCase); }
		public bool IsEating { get { return this.mZombie != null && this.mZombie.mIsEating; } }
		public bool IsDeadOrDying { get { return this.mZombie == null || this.mZombie.IsDeadOrDying(); } }
		/// <summary>撑杆额外翻越的已装填次数（宿主 mModExtraPoleVaultsRemaining）。</summary>
		public int ExtraPoleVaultsRemaining { get { return this.mZombie != null ? this.mZombie.mModExtraPoleVaultsRemaining : 0; } }
		/// <summary>撑杆已完成翻越次数（宿主 mModPoleVaultCompletedCount）。</summary>
		public int VaultCompletedCount { get { return this.mZombie != null ? this.mZombie.mModPoleVaultCompletedCount : 0; } }
		/// <summary>下一次翻越额外奖励距离（设计像素；ModArmExtraPoleVault 设为 160）。</summary>
		public float NextPoleVaultBonusDistance { get { return this.mZombie != null ? this.mZombie.mModNextPoleVaultBonusDistance : 0f; } }
		/// <summary>最近一次被撑杆翻越的植物；没有或已死亡时返回无效视图。</summary>
		public ModPlantView LastVaultedPlant
		{
			get
			{
				Plant p = this.mZombie != null ? this.mZombie.mModLastPoleVaultedPlant as Plant : null;
				return p != null && !p.mDead ? new ModPlantView { mPlant = p } : default(ModPlantView);
			}
		}
		/// <summary>当前是否处于 MOD 行走锁定（宿主 mModStandStill）。由 ModZombieApi.SetMovementLocked 管理，避免直接写私有字段。</summary>
		public bool IsMovementLocked { get { return this.mZombie != null && this.mZombie.mModStandStill; } }
		public float BiteRateMultiplier { get { return this.mZombie != null ? this.mZombie.mModBiteRateMultiplier : 1f; } }
		/// <summary>是否持有原生 helm（路障/铁桶等，宿主 mHasHelm）。写操作请用 ModZombieApi.SetHelm / ClearHelm。</summary>
		public bool HasHelm { get { return this.mZombie != null && this.mZombie.mHasHelm; } }
		/// <summary>原生 helm 类型（宿主 HelmType）；无 helm 时为 HELMTYPE_NONE。</summary>
		public HelmType HelmType { get { return this.mZombie != null ? this.mZombie.mHelmType : HelmType.HELMTYPE_NONE; } }
		/// <summary>原生 helm 当前耐久（宿主 mHelmHealth）。</summary>
		public int HelmHealth { get { return this.mZombie != null ? this.mZombie.mHelmHealth : 0; } }
		/// <summary>原生 helm 耐久上限（宿主 mHelmMaxHealth）。</summary>
		public int HelmMaxHealth { get { return this.mZombie != null ? this.mZombie.mHelmMaxHealth : 0; } }
		/// <summary>是否处于 ModZombieApi.TryStartSilentRowSwitch 启动且尚未结束的静默行切换会话中。</summary>
		public bool IsSilentRowSwitchActive { get { return ModZombieApi.IsSilentRowSwitchActive(this); } }
		public int Damage(int theAmount) { return ModZombieDamageApi.Damage(this.mZombie, theAmount); }
		public int Damage(int theAmount, ModZombieDamageKind theKind, object theSource = null, uint theFlags = 0U) { return ModZombieDamageApi.Damage(this.mZombie, theAmount, theKind, theSource, theFlags); }
		/// <summary>直接恢复僵尸本体生命（不超过上限；不复活已死亡僵尸，不触发伤害管线）。</summary>
		public int Heal(int theAmount)
		{
			if (this.mZombie == null || this.mZombie.mDead || this.mZombie.IsDeadOrDying() || theAmount <= 0) return 0;
			int max = Math.Max(0, this.mZombie.mBodyMaxHealth);
			int before = this.mZombie.mBodyHealth;
			if (before < max) this.mZombie.mBodyHealth = Math.Min(max, before + theAmount);
			return Math.Max(0, this.mZombie.mBodyHealth - before);
		}
		public bool ApplyStatus(string theStatusId, int theDurationTicks = -1, int theStacks = 1) { return ModStatusRegistry.ApplyStatus(this.mZombie, theStatusId, theDurationTicks, theStacks, null); }
		public bool RemoveStatus(string theStatusId) { return ModStatusRegistry.RemoveStatus(this.mZombie, theStatusId); }
		public bool HasStatus(string theStatusId) { return ModStatusRegistry.HasStatus(this.mZombie, theStatusId); }
		public int GetStatusStacks(string theStatusId) { return ModStatusRegistry.GetStatusStacks(this.mZombie, theStatusId); }
		public int GetStatusRemainingTicks(string theStatusId) { return ModStatusRegistry.GetStatusRemainingTicks(this.mZombie, theStatusId); }
		public string[] GetActiveStatusIds() { return ModStatusRegistry.GetActiveStatusIds(this.mZombie); }
		public void ClearStatuses() { ModStatusRegistry.ClearStatuses(this.mZombie); }
		public bool Transform(int theArchetypeId, bool preserveHealthPercent = true, bool clearStatuses = false) { return ModContentRegistry.TransformZombie(this.mZombie, theArchetypeId, preserveHealthPercent, clearStatuses); }
		public bool Equals(ModZombieView o) { return ReferenceEquals(this.mZombie, o.mZombie); }
		public override bool Equals(object o) { return o is ModZombieView && this.Equals((ModZombieView)o); }
		public override int GetHashCode() { return this.mZombie != null ? this.mZombie.GetHashCode() : 0; }
		public static bool operator ==(ModZombieView a, ModZombieView b) { return ReferenceEquals(a.mZombie, b.mZombie); }
		public static bool operator !=(ModZombieView a, ModZombieView b) { return !ReferenceEquals(a.mZombie, b.mZombie); }
	}

	public struct ModProjectileView : IEquatable<ModProjectileView>
	{
		internal Projectile mProjectile;
		public bool IsValid { get { return this.mProjectile != null && !this.mProjectile.mDead; } }
		public object Projectile { get { return this.mProjectile; } }
		/// <summary>所属棋盘（离线/测试棋盘按实体归属换算屏幕坐标）。</summary>
		public object Board { get { return this.mProjectile != null ? this.mProjectile.mBoard : null; } }
		public int Type { get { return this.mProjectile != null ? (int)this.mProjectile.mProjectileType : -1; } }
		public int Row { get { return this.mProjectile != null ? this.mProjectile.mRow : -1; } }
		public float X { get { return this.mProjectile != null ? this.mProjectile.mPosX : 0f; } }
		public float Y { get { return this.mProjectile != null ? this.mProjectile.mPosY : 0f; } }
		public float VelocityX { get { return this.mProjectile != null ? this.mProjectile.mVelX : 0f; } }
		public float VelocityY { get { return this.mProjectile != null ? this.mProjectile.mVelY : 0f; } }
		public bool IsCustom { get { return this.mProjectile != null && ModContentRegistry.IsCustomProjectile((int)this.mProjectile.mProjectileType); } }
		public bool IsFromZombie
		{
			get
			{
				if (this.mProjectile == null) return false;
				ModProjectileDefinition d = ModContentRegistry.GetProjectileDefinition((int)this.mProjectile.mProjectileType);
				return d != null ? d.FromZombie : (this.Type == (int)ProjectileType.PROJECTILE_ZOMBIE_PEA);
			}
		}
		/// <summary>由 MOD 子弹行为主动销毁/回收此子弹。</summary>
		public void Kill() { if (this.mProjectile != null) this.mProjectile.Die(); }
		public bool Equals(ModProjectileView o) { return ReferenceEquals(this.mProjectile, o.mProjectile); }
		public override bool Equals(object o) { return o is ModProjectileView && this.Equals((ModProjectileView)o); }
		public override int GetHashCode() { return this.mProjectile != null ? this.mProjectile.GetHashCode() : 0; }
		public static bool operator ==(ModProjectileView a, ModProjectileView b) { return ReferenceEquals(a.mProjectile, b.mProjectile); }
		public static bool operator !=(ModProjectileView a, ModProjectileView b) { return !ReferenceEquals(a.mProjectile, b.mProjectile); }
	}

	public static class ModSceneApi
	{
		private static Board Resolve(object theBoard) { return (theBoard ?? ModSceneQuery.CurrentBoard()) as Board; }

		/// <summary>把事件参数/内容回调中的原始僵尸对象转换为类型化视图（不查棋盘、O(1)）；死亡或非僵尸返回 false。</summary>
		public static bool TryGetZombieView(object theZombie, out ModZombieView theView)
		{
			Zombie z = theZombie as Zombie;
			if (z == null || z.mDead) { theView = default(ModZombieView); return false; }
			theView = new ModZombieView { mZombie = z };
			return true;
		}

		/// <summary>把事件参数/内容回调中的原始植物对象转换为类型化视图；死亡或非植物返回 false。</summary>
		public static bool TryGetPlantView(object thePlant, out ModPlantView theView)
		{
			Plant p = thePlant as Plant;
			if (p == null || p.mDead) { theView = default(ModPlantView); return false; }
			theView = new ModPlantView { mPlant = p };
			return true;
		}

		/// <summary>把事件参数/内容回调中的原始子弹对象转换为类型化视图；已死亡或非子弹返回 false。</summary>
		public static bool TryGetProjectileView(object theProjectile, out ModProjectileView theView)
		{
			Projectile p = theProjectile as Projectile;
			if (p == null || p.mDead) { theView = default(ModProjectileView); return false; }
			theView = new ModProjectileView { mProjectile = p };
			return true;
		}

		// 为每个调用方返回独立的快照。通常全部对象都存活时，返回数组本身就是唯一的一次分配，
		// 不会额外创建临时列表或第二个数组。
		public static ModPlantView[] GetPlants(object theBoard = null, bool includeDead = false)
		{
			Board b = Resolve(theBoard);
			if (b == null || b.mPlants.Count == 0) return Array.Empty<ModPlantView>();
			var items = b.mPlants;
			var result = new ModPlantView[items.Count];
			int n = 0;
			for (int i = 0; i < result.Length; ++i)
			{
				Plant item = items[i];
				if (item != null && (includeDead || !item.mDead)) result[n++].mPlant = item;
			}
			if (n != result.Length) Array.Resize(ref result, n);
			return result;
		}

		public static ModZombieView[] GetZombies(object theBoard = null, bool includeDead = false)
		{
			Board b = Resolve(theBoard);
			if (b == null || b.mZombies.Count == 0) return Array.Empty<ModZombieView>();
			var items = b.mZombies;
			var result = new ModZombieView[items.Count];
			int n = 0;
			for (int i = 0; i < result.Length; ++i)
			{
				Zombie item = items[i];
				if (item != null && (includeDead || !item.mDead)) result[n++].mZombie = item;
			}
			if (n != result.Length) Array.Resize(ref result, n);
			return result;
		}

		public static ModProjectileView[] GetProjectiles(object theBoard = null, bool includeDead = false)
		{
			Board b = Resolve(theBoard);
			if (b == null || b.mProjectiles.Count == 0) return Array.Empty<ModProjectileView>();
			var items = b.mProjectiles;
			var result = new ModProjectileView[items.Count];
			int n = 0;
			for (int i = 0; i < result.Length; ++i)
			{
				Projectile item = items[i];
				if (item != null && (includeDead || !item.mDead)) result[n++].mProjectile = item;
			}
			if (n != result.Length) Array.Resize(ref result, n);
			return result;
		}

		public static ModPlantView[] GetPlantsInRow(object theBoard, int theRow, bool includeDead = false)
		{
			Board b = Resolve(theBoard); if (b == null) return new ModPlantView[0];
			List<ModPlantView> list = new List<ModPlantView>();
			for (int i = 0; i < b.mPlants.Count; i++) { Plant p = b.mPlants[i]; if (p != null && p.mRow == theRow && (includeDead || !p.mDead)) list.Add(new ModPlantView { mPlant = p }); }
			return list.ToArray();
		}

		public static ModZombieView[] GetZombiesInRow(object theBoard, int theRow, bool includeDead = false)
		{
			Board b = Resolve(theBoard); if (b == null) return new ModZombieView[0];
			List<ModZombieView> list = new List<ModZombieView>();
			for (int i = 0; i < b.mZombies.Count; i++) { Zombie z = b.mZombies[i]; if (z != null && z.mRow == theRow && (includeDead || !z.mDead)) list.Add(new ModZombieView { mZombie = z }); }
			return list.ToArray();
		}

		public static ModZombieView[] GetZombiesNear(object theBoard, float theX, float theRadius, int theRow = -1, bool includeDead = false)
		{
			Board b = Resolve(theBoard); if (b == null || theRadius < 0f) return new ModZombieView[0];
			float radius = theRadius;
			List<ModZombieView> list = new List<ModZombieView>();
			for (int i = 0; i < b.mZombies.Count; i++)
			{
				Zombie z = b.mZombies[i];
				if (z == null || (!includeDead && z.mDead) || (theRow >= 0 && z.mRow != theRow)) continue;
				if (Math.Abs(z.mPosX - theX) <= radius) list.Add(new ModZombieView { mZombie = z });
			}
			return list.ToArray();
		}

		public static ModPlantView GetPlantAt(object theBoard, int theRow, int theCol)
		{
			Board b = Resolve(theBoard); if (b == null) return default(ModPlantView);
			for (int i = 0; i < b.mPlants.Count; i++) { Plant p = b.mPlants[i]; if (p != null && !p.mDead && p.mRow == theRow && p.mPlantCol == theCol) return new ModPlantView { mPlant = p }; }
			return default(ModPlantView);
		}

		/// <summary>零列表分配遍历存活植物（回调异常隔离）。</summary>
		public static int ForEachPlant(object theBoard, Action<ModPlantView> theAction)
		{
			Board b = Resolve(theBoard); if (b == null || theAction == null) return 0;
			int n = 0;
			for (int i = 0; i < b.mPlants.Count; i++) { Plant p = b.mPlants[i]; if (p == null || p.mDead) continue; try { theAction(new ModPlantView { mPlant = p }); } catch (Exception ex) { Console.WriteLine("[mod_scene] ForEachPlant 回调异常（已隔离）: " + ex.Message); } n++; }
			return n;
		}

		/// <summary>零列表分配遍历存活僵尸（回调异常隔离）。</summary>
		public static int ForEachZombie(object theBoard, Action<ModZombieView> theAction)
		{
			Board b = Resolve(theBoard); if (b == null || theAction == null) return 0;
			int n = 0;
			for (int i = 0; i < b.mZombies.Count; i++) { Zombie z = b.mZombies[i]; if (z == null || z.mDead) continue; try { theAction(new ModZombieView { mZombie = z }); } catch (Exception ex) { Console.WriteLine("[mod_scene] ForEachZombie 回调异常（已隔离）: " + ex.Message); } n++; }
			return n;
		}

		public static int ForEachProjectile(object theBoard, Action<ModProjectileView> theAction)
		{
			Board b = Resolve(theBoard); if (b == null || theAction == null) return 0;
			int n = 0;
			for (int i = 0; i < b.mProjectiles.Count; i++) { Projectile p = b.mProjectiles[i]; if (p == null || p.mDead) continue; try { theAction(new ModProjectileView { mProjectile = p }); } catch (Exception ex) { Console.WriteLine("[mod_scene] ForEachProjectile 回调异常（已隔离）: " + ex.Message); } n++; }
			return n;
		}
	}
}
