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

		// Give each caller its own snapshot. In the usual all-live case the result
		// itself is the only allocation, without a temporary list and second array.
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
