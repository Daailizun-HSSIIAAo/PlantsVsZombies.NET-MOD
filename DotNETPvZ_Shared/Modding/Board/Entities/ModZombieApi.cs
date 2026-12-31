// ============================================================================
// Zombie 语义操作 API：把 MOD 常用的宿主扩展字段/方法（移动锁定、啃咬倍率、
// 停止进食、动画刷新、撑杆额外翻越）收敛为受控入口，避免直接反射私有成员。
//
// * 所有方法接受 ModZombieView（可由 ModSceneApi.TryGetZombieView 从事件参数转换）；
//   Dead/无效视图返回 false，绝不抛出。
// * 行走锁定按调用方 Owner 记录；同一僵尸可被多个 MOD 锁定，任一 Owner 未解锁时保持锁定。
//   Owner 卸载/热重载时由 ModCleanupRegistry 自动释放，不把僵尸永久留在锁定状态。
// * 其余操作是宿主已有语义的直接封装，不改变原版伤害/状态/动画管线。
// ============================================================================
using System;
using System.Collections.Generic;
using System.Reflection;
using System.Runtime.CompilerServices;
using Lawn;
using Sexy.TodLib;

namespace Lawn.Modding
{
	public static class ModZombieApi
	{
		private const int MaxExtraPoleVaultCharges = 32;
		private const float MinBiteRateMultiplier = 0.1f;
		private const float MaxBiteRateMultiplier = 100f;
		private const int FallbackYuckyHoldTicks = 168;
		private const int DefaultWalkBlendTicks = 20;

		private sealed class MoveLockState
		{
			public readonly WeakReference<Zombie> Zombie;
			public readonly HashSet<string> Owners = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
			public MoveLockState(Zombie theZombie) { this.Zombie = new WeakReference<Zombie>(theZombie); }
		}

		// 静默行切换会话：ADV 由宿主每 tick 推进；MOD 只负责发起，不再自己数 tick/压计数器/换行。
		private sealed class SilentRowSwitchState
		{
			public Zombie Zombie;
			public Board Board;
			public int DesiredRow;
			public int HoldTicks;
			public int ElapsedTicks;
			public float OriginalVelocityX;
		}

		private static readonly object sLockGate = new object();
		private static readonly object sRowSwitchGate = new object();
		private static readonly ConditionalWeakTable<Zombie, MoveLockState> sMoveLocks = new ConditionalWeakTable<Zombie, MoveLockState>();
		private static readonly List<WeakReference<MoveLockState>> sMoveLockStates = new List<WeakReference<MoveLockState>>();
		private static readonly HashSet<string> sLockCleanupOwners = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
		private static readonly List<SilentRowSwitchState> sSilentRowSwitches = new List<SilentRowSwitchState>();

		private static string OwnerFrom(Assembly theCaller)
		{
			try
			{
				string id = ModContext.ResolveOwner(theCaller).Id;
				return string.IsNullOrEmpty(id) ? "unknown" : id;
			}
			catch { return "unknown"; }
		}

		private static void Log(string theMessage)
		{
			try { Console.WriteLine("[mod_zombie] " + theMessage); } catch { }
		}

		private static void PruneMoveLockStatesLocked()
		{
			for (int i = sMoveLockStates.Count - 1; i >= 0; i--)
			{
				MoveLockState state;
				if (!sMoveLockStates[i].TryGetTarget(out state)) { sMoveLockStates.RemoveAt(i); continue; }
				Zombie zombie;
				if (!state.Zombie.TryGetTarget(out zombie)) sMoveLockStates.RemoveAt(i);
			}
		}

		private static void ReleaseMovementLock(string theOwner)
		{
			if (string.IsNullOrEmpty(theOwner)) return;
			lock (sLockGate)
			{
				for (int i = sMoveLockStates.Count - 1; i >= 0; i--)
				{
					MoveLockState state;
					if (!sMoveLockStates[i].TryGetTarget(out state)) { sMoveLockStates.RemoveAt(i); continue; }
					Zombie zombie;
					if (!state.Zombie.TryGetTarget(out zombie)) { sMoveLockStates.RemoveAt(i); continue; }
					if (!state.Owners.Remove(theOwner)) continue;
					zombie.mModStandStill = state.Owners.Count > 0;
				}
			}
		}

		private static bool SetMovementLockedCore(Zombie theZombie, bool theLocked, string theOwner)
		{
			if (theZombie == null || theZombie.mDead) return false;
			bool shouldRegisterCleanup = false;
			lock (sLockGate)
			{
				if (sMoveLockStates.Count > 64) PruneMoveLockStatesLocked();
				MoveLockState state;
				if (!sMoveLocks.TryGetValue(theZombie, out state))
				{
					state = new MoveLockState(theZombie);
					sMoveLocks.Add(theZombie, state);
					sMoveLockStates.Add(new WeakReference<MoveLockState>(state));
				}
				if (theLocked)
				{
					state.Owners.Add(theOwner);
					if (sLockCleanupOwners.Add(theOwner)) shouldRegisterCleanup = true;
				}
				else state.Owners.Remove(theOwner);
				theZombie.mModStandStill = state.Owners.Count > 0;
			}
			if (shouldRegisterCleanup)
			{
				ModCleanupRegistry.Register(theOwner, delegate
				{
					lock (sLockGate) sLockCleanupOwners.Remove(theOwner);
					ReleaseMovementLock(theOwner);
				});
			}
			return true;
		}

		/// <summary>
		/// 锁定/解除僵尸的行走位移（宿主 mModStandStill）。按 Owner 叠加，任一 MOD 未解锁时保持锁定；
		/// 只阻止 UpdateZombieWalking 的位移，不修改动画、啃咬或速度字段。
		/// </summary>
		[MethodImpl(MethodImplOptions.NoInlining)]
		public static bool SetMovementLocked(ModZombieView theZombie, bool theLocked)
		{
			if (!theZombie.IsValid) return false;
			return SetMovementLockedCore(theZombie.mZombie, theLocked, OwnerFrom(Assembly.GetCallingAssembly()));
		}

		/// <summary>自检专用：以显式 Owner 验证多 MOD 叠加与自动释放，生产 MOD 不应调用。</summary>
		internal static bool SetMovementLockedForTest(ModZombieView theZombie, bool theLocked, string theOwner)
		{
			return theZombie.IsValid && !string.IsNullOrEmpty(theOwner) && SetMovementLockedCore(theZombie.mZombie, theLocked, theOwner);
		}

		/// <summary>设置撑杆落地/站定后的啃咬速率倍率（宿主 mModBiteRateMultiplier）；正常值为 1，值域 0.1~100。</summary>
		public static bool SetBiteRateMultiplier(ModZombieView theZombie, float theMultiplier)
		{
			if (!theZombie.IsValid || float.IsNaN(theMultiplier) || float.IsInfinity(theMultiplier) || theMultiplier <= 0f) return false;
			theZombie.mZombie.mModBiteRateMultiplier = Math.Max(MinBiteRateMultiplier, Math.Min(MaxBiteRateMultiplier, theMultiplier));
			return true;
		}

		/// <summary>停止当前进食（宿主 StopEating），用于魅惑/换行/强制重新索敌等场景。原为进食状态时返回 true。</summary>
		public static bool StopEating(ModZombieView theZombie)
		{
			if (!theZombie.IsValid || !theZombie.mZombie.mIsEating) return false;
			try { theZombie.mZombie.StopEating(); return true; }
			catch (Exception ex) { Log("StopEating failed: " + ex.Message); return false; }
		}

		/// <summary>按当前移动/状态重新计算行走动画速率（宿主 UpdateAnimSpeed）。修改速度或啃咬倍率后可按需调用。</summary>
		public static bool RefreshAnimationSpeed(ModZombieView theZombie)
		{
			if (!theZombie.IsValid) return false;
			try { theZombie.mZombie.UpdateAnimSpeed(); return true; }
			catch (Exception ex) { Log("RefreshAnimationSpeed failed: " + ex.Message); return false; }
		}

		/// <summary>为撑杆僵尸装填并触发下一次额外翻越（+160 设计像素，即原版 2 格）。至少保证 1 次充能，已有更多充能时保留。</summary>
		public static bool ArmExtraPoleVault(ModZombieView theZombie)
		{
			if (!theZombie.IsValid || !theZombie.mZombie.mHasHead || theZombie.mZombie.IsDeadOrDying()) return false;
			try
			{
				if (theZombie.mZombie.mModExtraPoleVaultsRemaining <= 0) theZombie.mZombie.mModExtraPoleVaultsRemaining = 1;
				int before = theZombie.mZombie.mModExtraPoleVaultsRemaining;
				theZombie.mZombie.ModArmExtraPoleVault();
				return theZombie.mZombie.mModExtraPoleVaultsRemaining < before;
			}
			catch (Exception ex) { Log("ArmExtraPoleVault failed: " + ex.Message); return false; }
		}

		/// <summary>设置撑杆额外翻越的待用充能数（0~32）。置 0 可取消尚未装填的额外翻越。</summary>
		public static bool SetExtraPoleVaultCharges(ModZombieView theZombie, int theCharges)
		{
			if (!theZombie.IsValid || theCharges < 0) return false;
			theZombie.mZombie.mModExtraPoleVaultsRemaining = Math.Min(MaxExtraPoleVaultCharges, theCharges);
			return true;
		}

		public static bool ClearExtraPoleVaultCharges(ModZombieView theZombie)
		{
			return SetExtraPoleVaultCharges(theZombie, 0);
		}

		// ============================================================================
		// 原版 helm（路障/铁桶等）语义：持有数值 + 轨道可见性由宿主一起维护。
		// ============================================================================

		/// <summary>把当前 helm 对应轨道重新设为可见（Pail→anim_bucket/隐藏 anim_hair 等）。
		/// 原版会周期性重设轨道可见性，MOD 可在 OnUpdate 中调用以重申外观；无 helm/耐久为 0/类型无原生轨道时返回 false。</summary>
		public static bool RefreshHelmVisual(ModZombieView theZombie)
		{
			if (!theZombie.IsValid) return false;
			Zombie zombie = theZombie.mZombie;
			if (!zombie.mHasHelm || zombie.mHelmHealth <= 0 || zombie.mHelmType == HelmType.HELMTYPE_NONE) return false;
			return ApplyHelmVisual(zombie, zombie.mHelmType, true);
		}

		/// <summary>设置原生 helm 的类型、当前耐久与上限，并同步对应轨道可见性（明确支持 Pail：显示 anim_bucket、隐藏 anim_hair；
		/// 同时支持路障/橄榄球/挖掘者）。theMaxHealth 传负数时等于 theHealth；theType 为 NONE 时等价于 ClearHelm。
		/// 不改写受伤阶段贴图（由原版 TakeHelmDamage/DropHelm 管线维护），无效视图或负耐久返回 false。</summary>
		public static bool SetHelm(ModZombieView theZombie, HelmType theType, int theHealth, int theMaxHealth = -1)
		{
			if (!theZombie.IsValid) return false;
			if (theType == HelmType.HELMTYPE_NONE) return ClearHelm(theZombie);
			if (theHealth < 0) return false;
			int maxHealth = theMaxHealth < 0 ? theHealth : theMaxHealth;
			Zombie zombie = theZombie.mZombie;
			HelmType oldType = zombie.mHelmType;
			if (oldType != HelmType.HELMTYPE_NONE && oldType != theType) ApplyHelmVisual(zombie, oldType, false);
			zombie.mHasHelm = true;
			zombie.mHelmType = theType;
			zombie.mHelmHealth = theHealth;
			zombie.mHelmMaxHealth = maxHealth;
			if (theHealth > 0) ApplyHelmVisual(zombie, theType, true);
			return true;
		}

		/// <summary>清除原生 helm：清空 mHasHelm/mHelmType/mHelmHealth/mHelmMaxHealth，并隐藏对应 helm 轨道；
		/// 原版僵尸恢复 anim_hair（带自定义植物头的原型不恢复原版头发）。</summary>
		public static bool ClearHelm(ModZombieView theZombie)
		{
			if (!theZombie.IsValid) return false;
			Zombie zombie = theZombie.mZombie;
			HelmType oldType = zombie.mHelmType;
			zombie.mHasHelm = false;
			zombie.mHelmType = HelmType.HELMTYPE_NONE;
			zombie.mHelmHealth = 0;
			zombie.mHelmMaxHealth = 0;
			if (oldType != HelmType.HELMTYPE_NONE) ApplyHelmVisual(zombie, oldType, false);
			return true;
		}

		/// <summary>读取原生 helm 状态；仅当僵尸持有原生 helm 时返回 true，否则输出 NONE/0/0 并返回 false。</summary>
		public static bool TryGetHelm(ModZombieView theZombie, out HelmType theType, out int theHealth, out int theMaxHealth)
		{
			theType = HelmType.HELMTYPE_NONE; theHealth = 0; theMaxHealth = 0;
			if (!theZombie.IsValid) return false;
			Zombie zombie = theZombie.mZombie;
			if (!zombie.mHasHelm || zombie.mHelmType == HelmType.HELMTYPE_NONE) return false;
			theType = zombie.mHelmType;
			theHealth = zombie.mHelmHealth;
			theMaxHealth = zombie.mHelmMaxHealth;
			return true;
		}

		private static bool ApplyHelmVisual(Zombie theZombie, HelmType theType, bool theVisible)
		{
			if (theZombie == null) return false;
			try
			{
				// 无头/无重动画（无头自检、离场回收）时 ReanimShowPrefix 会抛异常：视觉失败不影响数值状态。
				switch (theType)
				{
					case HelmType.HELMTYPE_PAIL:
						theZombie.ReanimShowPrefix("anim_bucket", theVisible ? 0 : -1);
						theZombie.ReanimShowPrefix("anim_hair", theVisible ? -1 : (theZombie.mModZombieDefId <= 0 ? 0 : -1));
						return true;
					case HelmType.HELMTYPE_TRAFFIC_CONE:
						theZombie.ReanimShowPrefix("anim_cone", theVisible ? 0 : -1);
						theZombie.ReanimShowPrefix("anim_hair", theVisible ? -1 : (theZombie.mModZombieDefId <= 0 ? 0 : -1));
						return true;
					case HelmType.HELMTYPE_FOOTBALL:
						theZombie.ReanimShowPrefix("zombie_football_helmet", theVisible ? 0 : -1);
						theZombie.ReanimShowPrefix("anim_hair", theVisible ? -1 : (theZombie.mModZombieDefId <= 0 ? 0 : -1));
						return true;
					case HelmType.HELMTYPE_DIGGER:
						theZombie.ReanimShowPrefix("zombie_digger_hardhat", theVisible ? 0 : -1);
						return true;
					default:
						return false;
				}
			}
			catch { return false; }
		}

		// ============================================================================
		// 行切换：静默多 tick 会话 + 立即安全换行。
		// ============================================================================

		private static bool IsPoolRow(Board theBoard, int theRow)
		{
			return theBoard != null && theBoard.mPlantRow != null && theRow >= 0 && theRow < theBoard.mPlantRow.Length
				&& theBoard.mPlantRow[theRow] == PlantRowType.PLANTROW_POOL;
		}

		private static bool IsValidRowTarget(Board theBoard, int theRow)
		{
			if (theBoard == null || theRow < 0) return false;
			try { return theBoard.RowCanHaveZombies(theRow); }
			catch { return false; }
		}

		/// <summary>相邻换行合法性：目标行可出怪、与当前行同为陆地或同为水池（原版大蒜换行规则）。</summary>
		private static bool IsValidAdjacentSwitchTarget(Board theBoard, int theCurrentRow, int theTargetRow)
		{
			if (theBoard == null || theCurrentRow < 0 || theTargetRow == theCurrentRow) return false;
			if (Math.Abs(theTargetRow - theCurrentRow) != 1) return false;
			if (!IsValidRowTarget(theBoard, theTargetRow)) return false;
			return IsPoolRow(theBoard, theCurrentRow) == IsPoolRow(theBoard, theTargetRow);
		}

		private static SilentRowSwitchState FindSilentRowSwitchLocked(Zombie theZombie)
		{
			for (int i = 0; i < sSilentRowSwitches.Count; i++)
			{
				if (ReferenceEquals(sSilentRowSwitches[i].Zombie, theZombie)) return sSilentRowSwitches[i];
			}
			return null;
		}

		/// <summary>
		/// 启动一次“静默行切换”会话：借用原版 yuckyFace 的停步/冻结与禁止啃食语义，但不播放嫌弃脸/FOLEY_YUCK，
		/// 由宿主在后续每个逻辑 tick 推进（压制 69tick 表情阈值），持续 theHoldTicks 后恢复行走动画并维护行列表 + mRow。
		/// theHoldTicks≤0 使用原版 GameConstants.YUCKI_HOLD_TIME（168）。目标必须是与当前行相邻、可出怪且水池属性相同的行。
		/// 死亡/无效、目标非法或已处于大蒜反应/另一次会话时返回 false。
		/// </summary>
		public static bool TryStartSilentRowSwitch(ModZombieView theZombie, int theTargetRow, int theHoldTicks = 0)
		{
			if (!theZombie.IsValid) return false;
			Zombie zombie = theZombie.mZombie;
			if (zombie.IsDeadOrDying()) return false;
			Board board = zombie.mBoard;
			int currentRow = zombie.mRow;
			if (!IsValidAdjacentSwitchTarget(board, currentRow, theTargetRow)) return false;
			if (zombie.mYuckyFace) return false;
			int hold = theHoldTicks > 0 ? theHoldTicks : (GameConstants.YUCKI_HOLD_TIME > 0 ? GameConstants.YUCKI_HOLD_TIME : FallbackYuckyHoldTicks);
			lock (sRowSwitchGate)
			{
				if (FindSilentRowSwitchLocked(zombie) != null) return false;
				// 原版进入 yucky 反应会停止进食并清空目标；顺序与旧 MOD 实现一致：先停啃食，再进入静默停顿。
				if (zombie.mIsEating)
				{
					try { zombie.StopEating(); }
					catch (Exception ex) { Log("TryStartSilentRowSwitch StopEating failed: " + ex.Message); }
				}
				zombie.mTargetPlantID = null;
				float originalVelocityX = zombie.mVelX;
				zombie.mYuckyFace = true;
				zombie.mYuckyFaceCounter = 0;
				zombie.mYuckyToRow = theTargetRow;
				zombie.mYuckySwitchRowsLate = false;
				zombie.mVelX = 0f;
				// 原版进入大蒜反应时会刷新动画速度（mYuckyFace 且计数低于 HOLD → 速率 0）。旧 MOD 只置 mVelX=0，
				// 对带 _ground 轨道的行走动画不会真正停住；宿主会话启动时补一次刷新，确保“静默停顿”语义成立。
				try { zombie.UpdateAnimSpeed(); }
				catch (Exception ex) { Log("TryStartSilentRowSwitch UpdateAnimSpeed failed: " + ex.Message); }
				sSilentRowSwitches.Add(new SilentRowSwitchState
				{
					Zombie = zombie,
					Board = board,
					DesiredRow = theTargetRow,
					HoldTicks = hold,
					ElapsedTicks = 0,
					OriginalVelocityX = originalVelocityX
				});
			}
			return true;
		}

		/// <summary>取消进行中的静默行切换：清除 yucky 借用状态并恢复启动前的行走速度（当前速度为 0 时）。</summary>
		public static bool CancelSilentRowSwitch(ModZombieView theZombie)
		{
			if (!theZombie.IsValid) return false;
			Zombie zombie = theZombie.mZombie;
			SilentRowSwitchState state;
			lock (sRowSwitchGate)
			{
				state = FindSilentRowSwitchLocked(zombie);
				if (state != null) sSilentRowSwitches.Remove(state);
			}
			if (state == null) return false;
			zombie.mYuckyFace = false;
			zombie.mYuckyFaceCounter = 0;
			zombie.mYuckyToRow = 0;
			zombie.mYuckySwitchRowsLate = false;
			if (zombie.mVelX == 0f && state.OriginalVelocityX != 0f) zombie.mVelX = state.OriginalVelocityX;
			return true;
		}

		/// <summary>当前是否存在由 TryStartSilentRowSwitch 启动且尚未结束的静默行切换会话。</summary>
		public static bool IsSilentRowSwitchActive(ModZombieView theZombie)
		{
			if (!theZombie.IsValid) return false;
			lock (sRowSwitchGate) return FindSilentRowSwitchLocked(theZombie.mZombie) != null;
		}

		/// <summary>
		/// 宿主内部：每 tick 在棋盘更新完僵尸后推进本棋盘的静默行切换会话。
		/// 继续压制原版 yucky 阈值；到达 hold 时清除借用状态、恢复行走动画、维护 Board.ZombieSwitchRow + SetRow 并刷新动画速度。
		/// 原版 yucky 标志被其它逻辑提前清除时安全中止并恢复原速度。
		/// </summary>
		internal static void AdvanceSilentRowSwitches(Board theBoard)
		{
			if (theBoard == null) return;
			List<SilentRowSwitchState> snapshot = null;
			lock (sRowSwitchGate)
			{
				if (sSilentRowSwitches.Count == 0) return;
				for (int i = 0; i < sSilentRowSwitches.Count; i++)
				{
					if (!ReferenceEquals(sSilentRowSwitches[i].Board, theBoard)) continue;
					if (snapshot == null) snapshot = new List<SilentRowSwitchState>();
					snapshot.Add(sSilentRowSwitches[i]);
				}
			}
			if (snapshot == null) return;
			for (int i = 0; i < snapshot.Count; i++)
			{
				SilentRowSwitchState state = snapshot[i];
				bool finished = true;
				try { finished = AdvanceSilentRowSwitchCore(state); }
				catch (Exception ex) { Log("AdvanceSilentRowSwitches failed: " + ex.Message); }
				if (!finished) continue;
				lock (sRowSwitchGate) sSilentRowSwitches.Remove(state);
			}
		}

		/// <summary>单个会话推进一 tick；返回 true 表示会话结束（完成或中止）。</summary>
		private static bool AdvanceSilentRowSwitchCore(SilentRowSwitchState theState)
		{
			Zombie zombie = theState.Zombie;
			if (zombie == null || zombie.mDead || zombie.IsDeadOrDying()) return true;
			if (!zombie.mYuckyFace)
			{
				// 被其它原版逻辑/伤害强制清掉反应标志时安全中止，不留下零速度。
				if (zombie.mVelX == 0f && theState.OriginalVelocityX != 0f) zombie.mVelX = theState.OriginalVelocityX;
				return true;
			}
			// 压制原版阈值：计数器每 tick 归零，69tick 表情/音效分支永不触发，也不会让原版随机选行。
			zombie.mYuckyFaceCounter = 0;
			zombie.mYuckySwitchRowsLate = false;
			zombie.mYuckyToRow = theState.DesiredRow;
			theState.ElapsedTicks++;
			if (theState.ElapsedTicks < theState.HoldTicks) return false;

			Board board = theState.Board;
			int current = zombie.mRow;
			int desired = theState.DesiredRow;
			zombie.mYuckyFace = false;
			zombie.mYuckyFaceCounter = 0;
			zombie.mYuckySwitchRowsLate = false;
			bool targetOk = board != null && current >= 0 && IsValidRowTarget(board, desired)
				&& (current == desired || IsValidAdjacentSwitchTarget(board, current, desired));
			if (!targetOk)
			{
				if (theState.OriginalVelocityX != 0f) zombie.mVelX = theState.OriginalVelocityX;
				return true;
			}
			// 与原版换行时点一致：先恢复行走动画/速度，再把行列表与 mRow 切到目标相邻行；
			// 不直接改 mPosY，让原版行走逐帧平滑过道。每一步单独兜底，避免动画上下文异常阻断行切换。
			try { zombie.StartWalkAnim(20); }
			catch (Exception ex) { Log("SilentRowSwitch StartWalkAnim failed: " + ex.Message); }
			if (current != desired)
			{
				try { board.ZombieSwitchRow(zombie, desired); }
				catch (Exception ex) { Log("SilentRowSwitch ZombieSwitchRow failed: " + ex.Message); }
				try { zombie.SetRow(desired); }
				catch (Exception ex) { Log("SilentRowSwitch SetRow failed: " + ex.Message); }
			}
			try { zombie.UpdateAnimSpeed(); }
			catch (Exception ex) { Log("SilentRowSwitch UpdateAnimSpeed failed: " + ex.Message); }
			return true;
		}

		/// <summary>内部：僵尸对象被回收复用时丢弃可能残留的静默行切换会话（不写任何回收字段）。</summary>
		internal static void NotifyZombieReset(Zombie theZombie)
		{
			if (theZombie == null || sSilentRowSwitches.Count == 0) return;
			lock (sRowSwitchGate)
			{
				for (int i = sSilentRowSwitches.Count - 1; i >= 0; i--)
				{
					if (ReferenceEquals(sSilentRowSwitches[i].Zombie, theZombie)) sSilentRowSwitches.RemoveAt(i);
				}
			}
		}

		/// <summary>
		/// 立即安全换行（不经过多 tick 停顿）：停止进食、清除旧目标，调用 Board.ZombieSwitchRow 维护行列表、
		/// Zombie.SetRow 更新 mRow/mRenderOrder，并把 mPosY/mY/mX 同步到新行；随后刷新动画速度。
		/// 目标必须是可出怪且与当前行水池属性相同的行（相邻非必需）。无效视图/死亡/非法目标返回 false。
		/// </summary>
		public static bool TryChangeRow(ModZombieView theZombie, int theTargetRow)
		{
			if (!theZombie.IsValid) return false;
			Zombie zombie = theZombie.mZombie;
			if (zombie.IsDeadOrDying()) return false;
			Board board = zombie.mBoard;
			int oldRow = zombie.mRow;
			if (board == null || oldRow < 0 || oldRow == theTargetRow) return false;
			if (!IsValidRowTarget(board, theTargetRow)) return false;
			if (IsPoolRow(board, oldRow) != IsPoolRow(board, theTargetRow)) return false;
			if (zombie.mIsEating)
			{
				try { zombie.StopEating(); }
				catch (Exception ex) { Log("TryChangeRow StopEating failed: " + ex.Message); }
			}
			zombie.mTargetPlantID = null;
			try { board.ZombieSwitchRow(zombie, theTargetRow); }
			catch (Exception ex) { Log("TryChangeRow ZombieSwitchRow failed: " + ex.Message); }
			try { zombie.SetRow(theTargetRow); }
			catch (Exception ex) { Log("TryChangeRow SetRow failed: " + ex.Message); }
			float posY = zombie.mPosY;
			try { posY = zombie.GetPosYBasedOnRow(theTargetRow); }
			catch (Exception ex) { Log("TryChangeRow GetPosYBasedOnRow failed: " + ex.Message); }
			zombie.mPosY = posY;
			zombie.mY = (int)posY;
			zombie.mX = (int)zombie.mPosX;
			try { zombie.UpdateAnimSpeed(); }
			catch (Exception ex) { Log("TryChangeRow UpdateAnimSpeed failed: " + ex.Message); }
			return zombie.mRow == theTargetRow;
		}

		// ============================================================================
		// 动画 / 轨道位置语义：替代对 Zombie.PlayZombieReanim / StartWalkAnim / GetTrackPosition 的直接反射。
		// ============================================================================

		/// <summary>读取僵尸本体重动画指定轨道在设计像素坐标系中的实际位置（随待机/行走/跳跃姿态变化）。
		/// 无效视图/空轨道/非有限坐标返回 false 且输出 0。</summary>
		public static bool TryGetTrackPosition(ModZombieView theZombie, string theTrackName, out float theX, out float theY)
		{
			theX = 0f; theY = 0f;
			if (!theZombie.IsValid || string.IsNullOrEmpty(theTrackName)) return false;
			try
			{
				string track = theTrackName;
				float x = 0f, y = 0f;
				theZombie.mZombie.GetTrackPosition(ref track, ref x, ref y);
				if (float.IsNaN(x) || float.IsNaN(y) || float.IsInfinity(x) || float.IsInfinity(y)) return false;
				theX = x; theY = y;
				return true;
			}
			catch (Exception ex) { Log("TryGetTrackPosition failed: " + ex.Message); return false; }
		}

		/// <summary>播放僵尸主体动画层，等价于宿主 Zombie.PlayZombieReanim(ref track, loop, blend, rate)：
		/// 同步记录 lastPlayedReanim* 以便读档重建，并按当前状态刷新动画速度。默认 REANIM_LOOP / 0 融合帧 / 0 速率（沿用当前原速）。</summary>
		public static bool PlayBodyAnimation(ModZombieView theZombie, string theTrackName, ReanimLoopType theLoopType = ReanimLoopType.REANIM_LOOP, int theBlendTicks = 0, float theAnimRate = 0f)
		{
			if (!theZombie.IsValid || string.IsNullOrEmpty(theTrackName)) return false;
			if (theBlendTicks < 0 || theBlendTicks > 255) return false;
			if (float.IsNaN(theAnimRate) || float.IsInfinity(theAnimRate)) return false;
			try
			{
				string track = theTrackName;
				theZombie.mZombie.PlayZombieReanim(ref track, theLoopType, (byte)theBlendTicks, theAnimRate);
				return true;
			}
			catch (Exception ex) { Log("PlayBodyAnimation failed: " + ex.Message); return false; }
		}

		/// <summary>按宿主 StartWalkAnim 语义恢复行走动画（含 PickRandomSpeed、泳池/梯子/报纸/跳舞等分支与阶段判断）。
		/// 默认融合 20 帧，即 StartWalkAnim(20)；无效视图或越界融合帧返回 false。</summary>
		public static bool StartWalkAnimation(ModZombieView theZombie, int theBlendTicks = DefaultWalkBlendTicks)
		{
			if (!theZombie.IsValid) return false;
			if (theBlendTicks < 0 || theBlendTicks > 255) return false;
			try
			{
				theZombie.mZombie.StartWalkAnim((byte)theBlendTicks);
				return true;
			}
			catch (Exception ex) { Log("StartWalkAnimation failed: " + ex.Message); return false; }
		}
	}
}
