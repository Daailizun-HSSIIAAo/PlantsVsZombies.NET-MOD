using System;
using System.Collections.Generic;
using System.Runtime.Serialization;
using System.Text;
using Lawn;
using Sexy;
using Sexy.TodLib;

namespace Lawn.Modding
{
	internal static class ModZombieApiSelfTest
	{
		public static bool Run(StringBuilder theReport)
		{
			int passed = 0, failed = 0;
			Action<bool> expect = ok => { if (ok) passed++; else failed++; };
			try
			{
				Zombie z = (Zombie)FormatterServices.GetUninitializedObject(typeof(Zombie));
				z.mDead = false; z.mHasHead = true; z.mIsEating = false; z.mModStandStill = false;
				z.mModBiteRateMultiplier = 1f; z.mModExtraPoleVaultsRemaining = 1; z.mModPoleVaultCompletedCount = 2;
				z.mModNextPoleVaultBonusDistance = 160f; z.mZombiePhase = ZombiePhase.PHASE_POLEVAULTER_POST_VAULT;
				Plant p = (Plant)FormatterServices.GetUninitializedObject(typeof(Plant)); p.mDead = false;
				z.mModLastPoleVaultedPlant = p;

				ModZombieView view;
				bool viewOk = ModSceneApi.TryGetZombieView(z, out view);
				expect(viewOk && view.IsValid && view.Phase == (int)ZombiePhase.PHASE_POLEVAULTER_POST_VAULT
					&& view.PhaseName == "PHASE_POLEVAULTER_POST_VAULT" && view.IsInPhase("phase_polevaulter_post_vault"));
				expect(view.ExtraPoleVaultsRemaining == 1 && view.VaultCompletedCount == 2
					&& Math.Abs(view.NextPoleVaultBonusDistance - 160f) < 0.001f
					&& view.LastVaultedPlant.IsValid && ReferenceEquals(view.LastVaultedPlant.Plant, p));

				expect(!ModSceneApi.TryGetZombieView(null, out ModZombieView _));
				z.mDead = true; expect(!ModSceneApi.TryGetZombieView(z, out ModZombieView _)); z.mDead = false;
				ModPlantView plantView; expect(ModSceneApi.TryGetPlantView(p, out plantView) && plantView.IsValid && ReferenceEquals(plantView.Plant, p));
				p.mDead = true; expect(!ModSceneApi.TryGetPlantView(p, out ModPlantView _)); p.mDead = false;

				bool lockOk = ModZombieApi.SetMovementLocked(view, true) && z.mModStandStill && view.IsMovementLocked;
				bool unlockOk = ModZombieApi.SetMovementLocked(view, false) && !z.mModStandStill && !view.IsMovementLocked;
				expect(lockOk && unlockOk);
				bool stackA = ModZombieApi.SetMovementLockedForTest(view, true, "zombie_api_selftest_a");
				bool stackB = ModZombieApi.SetMovementLockedForTest(view, true, "zombie_api_selftest_b");
				bool bothHeld = z.mModStandStill;
				ModZombieApi.SetMovementLockedForTest(view, false, "zombie_api_selftest_a");
				bool oneReleased = z.mModStandStill;
				ModZombieApi.SetMovementLockedForTest(view, false, "zombie_api_selftest_b");
				bool allReleased = !z.mModStandStill;
				expect(stackA && stackB && bothHeld && oneReleased && allReleased);
				ModCleanupRegistry.RunOwnerCleanup("zombie_api_selftest_a", null);
				ModCleanupRegistry.RunOwnerCleanup("zombie_api_selftest_b", null);
				ModZombieApi.SetMovementLockedForTest(view, true, "zombie_api_selftest_cleanup");
				bool heldBeforeCleanup = z.mModStandStill;
				ModCleanupRegistry.RunOwnerCleanup("zombie_api_selftest_cleanup", null);
				expect(heldBeforeCleanup && !z.mModStandStill);
				z.mDead = true;
				ModZombieView deadView = view;
				expect(!ModZombieApi.SetMovementLocked(deadView, true) && !ModZombieApi.SetBiteRateMultiplier(deadView, 2f));
				z.mDead = false;

				bool biteOk = ModZombieApi.SetBiteRateMultiplier(view, 2.5f) && Math.Abs(z.mModBiteRateMultiplier - 2.5f) < 0.001f;
				bool biteBad = !ModZombieApi.SetBiteRateMultiplier(view, 0f) && !ModZombieApi.SetBiteRateMultiplier(view, float.NaN)
					&& Math.Abs(z.mModBiteRateMultiplier - 2.5f) < 0.001f;
				expect(biteOk && biteBad && ModZombieApi.SetBiteRateMultiplier(view, 1f) && z.mModBiteRateMultiplier == 1f);

				bool chargeOk = ModZombieApi.SetExtraPoleVaultCharges(view, 2) && z.mModExtraPoleVaultsRemaining == 2;
				bool chargeBad = !ModZombieApi.SetExtraPoleVaultCharges(view, -1) && z.mModExtraPoleVaultsRemaining == 2;
				bool clearOk = ModZombieApi.ClearExtraPoleVaultCharges(view) && z.mModExtraPoleVaultsRemaining == 0;
				expect(chargeOk && chargeBad && clearOk);
				z.mHasHead = false;
				expect(!ModZombieApi.ArmExtraPoleVault(view) && z.mModExtraPoleVaultsRemaining == 0);
				z.mHasHead = true;
				expect(!ModZombieApi.StopEating(view));

				// ============================================================
				// 原生 helm 语义 API
				// ============================================================
				Zombie hz = (Zombie)FormatterServices.GetUninitializedObject(typeof(Zombie));
				hz.mDead = false; hz.mZombiePhase = ZombiePhase.PHASE_ZOMBIE_NORMAL;
				hz.mHasHelm = false; hz.mHelmType = HelmType.HELMTYPE_NONE; hz.mHelmHealth = 0; hz.mHelmMaxHealth = 0;
				ModZombieView hv;
				expect(ModSceneApi.TryGetZombieView(hz, out hv));
				expect(!hv.HasHelm && hv.HelmType == HelmType.HELMTYPE_NONE && hv.HelmHealth == 0 && hv.HelmMaxHealth == 0);
				bool helmSet = ModZombieApi.SetHelm(hv, HelmType.HELMTYPE_PAIL, 1100, 1100)
					&& hz.mHasHelm && hz.mHelmType == HelmType.HELMTYPE_PAIL && hz.mHelmHealth == 1100 && hz.mHelmMaxHealth == 1100
					&& hv.HasHelm && hv.HelmType == HelmType.HELMTYPE_PAIL && hv.HelmHealth == 1100 && hv.HelmMaxHealth == 1100;
				expect(helmSet);
				HelmType hType; int hHp, hMax;
				expect(ModZombieApi.TryGetHelm(hv, out hType, out hHp, out hMax) && hType == HelmType.HELMTYPE_PAIL && hHp == 1100 && hMax == 1100);
				expect(!ModZombieApi.SetHelm(hv, HelmType.HELMTYPE_PAIL, -1) && hz.mHelmHealth == 1100 && hz.mHelmMaxHealth == 1100);
				expect(ModZombieApi.SetHelm(hv, HelmType.HELMTYPE_PAIL, 550) && hz.mHelmHealth == 550 && hz.mHelmMaxHealth == 550);
				expect(!ModZombieApi.RefreshHelmVisual(hv)); // 无头/无重动画对象：视觉重申安全失败，不抛出
				expect(ModZombieApi.ClearHelm(hv) && !hz.mHasHelm && hz.mHelmType == HelmType.HELMTYPE_NONE
					&& hz.mHelmHealth == 0 && hz.mHelmMaxHealth == 0 && !hv.HasHelm && hv.IsAlive);
				expect(!ModZombieApi.TryGetHelm(hv, out hType, out hHp, out hMax) && hType == HelmType.HELMTYPE_NONE && hHp == 0 && hMax == 0);
				expect(!ModZombieApi.RefreshHelmVisual(hv));
				expect(ModZombieApi.SetHelm(hv, HelmType.HELMTYPE_NONE, 100, 100) && !hz.mHasHelm && hz.mHelmType == HelmType.HELMTYPE_NONE);
				hz.mDead = true;
				ModZombieView deadHelmView = hv;
				expect(!ModZombieApi.SetHelm(deadHelmView, HelmType.HELMTYPE_PAIL, 1100, 1100) && !ModZombieApi.ClearHelm(deadHelmView)
					&& !ModZombieApi.RefreshHelmVisual(deadHelmView));
				hz.mDead = false;

				// ============================================================
				// 动画 / 轨道位置语义 API
				// ============================================================
				Zombie az = (Zombie)FormatterServices.GetUninitializedObject(typeof(Zombie));
				az.mDead = false; az.mZombiePhase = ZombiePhase.PHASE_ZOMBIE_NORMAL;
				LawnApp bareApp = (LawnApp)FormatterServices.GetUninitializedObject(typeof(LawnApp));
				az.mApp = bareApp; az.mBodyReanimID = null; az.mPosX = 123.5f; az.mPosY = 45.25f;
				ModZombieView av;
				expect(ModSceneApi.TryGetZombieView(az, out av));
				float trackX, trackY;
				expect(ModZombieApi.TryGetTrackPosition(av, "anim_head1", out trackX, out trackY)
					&& Math.Abs(trackX - 123.5f) < 0.001f && Math.Abs(trackY - 45.25f) < 0.001f);
				expect(!ModZombieApi.TryGetTrackPosition(av, "", out trackX, out trackY));
				expect(ModZombieApi.PlayBodyAnimation(av, "anim_idle", ReanimLoopType.REANIM_LOOP, 20, 0f));
				expect(!ModZombieApi.PlayBodyAnimation(av, "", ReanimLoopType.REANIM_LOOP, 0, 0f));
				expect(!ModZombieApi.PlayBodyAnimation(av, "anim_idle", ReanimLoopType.REANIM_LOOP, 300, 0f));
				expect(!ModZombieApi.PlayBodyAnimation(av, "anim_idle", ReanimLoopType.REANIM_LOOP, 0, float.NaN));
				expect(ModZombieApi.StartWalkAnimation(av) && ModZombieApi.StartWalkAnimation(av, 20));
				expect(!ModZombieApi.StartWalkAnimation(av, -1) && !ModZombieApi.StartWalkAnimation(av, 999));
				az.mDead = true;
				ModZombieView deadAnimView = av;
				expect(!ModZombieApi.TryGetTrackPosition(deadAnimView, "anim_head1", out trackX, out trackY)
					&& !ModZombieApi.PlayBodyAnimation(deadAnimView, "anim_idle") && !ModZombieApi.StartWalkAnimation(deadAnimView));
				az.mDead = false;

				// ============================================================
				// 行切换：静默多 tick 会话 + 立即安全换行
				// ============================================================
				Board board = (Board)FormatterServices.GetUninitializedObject(typeof(Board));
				board.mApp = bareApp;
				board.mPlantRow = new PlantRowType[6];
				for (int i = 0; i < board.mPlantRow.Length; i++) board.mPlantRow[i] = PlantRowType.PLANTROW_NORMAL;
				board.mZombiesRow1 = new List<Zombie>(); board.mZombiesRow2 = new List<Zombie>();
				board.mZombiesRow3 = new List<Zombie>(); board.mZombiesRow4 = new List<Zombie>();
				board.mZombiesRow5 = new List<Zombie>(); board.mZombiesRow6 = new List<Zombie>();
				board.mZombiesRow7 = new List<Zombie>(); board.mZombiesRow8 = new List<Zombie>();
				Zombie sz = (Zombie)FormatterServices.GetUninitializedObject(typeof(Zombie));
				sz.mDead = false; sz.mZombiePhase = ZombiePhase.PHASE_ZOMBIE_NORMAL;
				sz.mApp = bareApp; sz.mBoard = board; sz.mRow = 2; sz.mVelX = 1.5f; sz.mYuckyFace = false; sz.mIsEating = false;
				ModZombieView sv;
				expect(ModSceneApi.TryGetZombieView(sz, out sv));
				expect(!ModZombieApi.TryStartSilentRowSwitch(sv, 4, 3)); // 非相邻
				expect(!ModZombieApi.TryStartSilentRowSwitch(sv, 2, 3)); // 同行
				board.mPlantRow[3] = PlantRowType.PLANTROW_POOL;
				expect(!ModZombieApi.TryStartSilentRowSwitch(sv, 3, 3)); // 陆地→水池
				board.mPlantRow[3] = PlantRowType.PLANTROW_NORMAL;
				bool startOk = ModZombieApi.TryStartSilentRowSwitch(sv, 3, 3)
					&& sz.mYuckyFace && sz.mYuckyFaceCounter == 0 && sz.mYuckyToRow == 3 && !sz.mYuckySwitchRowsLate
					&& sz.mVelX == 0f && sv.IsSilentRowSwitchActive;
				expect(startOk);
				expect(!ModZombieApi.TryStartSilentRowSwitch(sv, 1, 3)); // 已在会话中
				ModZombieApi.AdvanceSilentRowSwitches(board);
				expect(sv.IsSilentRowSwitchActive && sz.mYuckyFace && sz.mYuckyFaceCounter == 0 && sz.mRow == 2);
				ModZombieApi.AdvanceSilentRowSwitches(board);
				expect(sv.IsSilentRowSwitchActive && sz.mYuckyFace && sz.mRow == 2);
				ModZombieApi.AdvanceSilentRowSwitches(board); // 第3 tick 到点：恢复行走动画并换行
				expect(!sv.IsSilentRowSwitchActive && !sz.mYuckyFace && sz.mYuckyFaceCounter == 0 && !sz.mYuckySwitchRowsLate
					&& sz.mRow == 3 && sv.Row == 3 && board.mZombiesRow4.Contains(sz) && !board.mZombiesRow3.Contains(sz));
				// 原版标志被外部清掉时安全中止并恢复启动前速度
				sz.mVelX = 2.25f;
				expect(ModZombieApi.TryStartSilentRowSwitch(sv, 2, 5) && sv.IsSilentRowSwitchActive && sz.mVelX == 0f);
				ModZombieApi.AdvanceSilentRowSwitches(board);
				expect(sv.IsSilentRowSwitchActive && sz.mRow == 3);
				sz.mYuckyFace = false;
				ModZombieApi.AdvanceSilentRowSwitches(board);
				expect(!sv.IsSilentRowSwitchActive && Math.Abs(sz.mVelX - 2.25f) < 0.001f && sz.mRow == 3);
				// 显式取消
				sz.mVelX = 0f;
				expect(ModZombieApi.TryStartSilentRowSwitch(sv, 4, 5) && sv.IsSilentRowSwitchActive);
				bool cancelOk = ModZombieApi.CancelSilentRowSwitch(sv) && !sv.IsSilentRowSwitchActive && !sz.mYuckyFace && sz.mRow == 3;
				expect(cancelOk);
				expect(!ModZombieApi.CancelSilentRowSwitch(sv));
				// 立即安全换行
				bool changeOk = ModZombieApi.TryChangeRow(sv, 2) && sv.Row == 2 && sz.mRow == 2
					&& board.mZombiesRow3.Contains(sz) && !board.mZombiesRow4.Contains(sz);
				expect(changeOk);
				expect(!ModZombieApi.TryChangeRow(sv, 2) && !ModZombieApi.TryChangeRow(sv, 99) && sz.mRow == 2);
				board.mPlantRow[1] = PlantRowType.PLANTROW_DIRT;
				expect(!ModZombieApi.TryChangeRow(sv, 1) && sz.mRow == 2);
				board.mPlantRow[1] = PlantRowType.PLANTROW_POOL;
				expect(!ModZombieApi.TryChangeRow(sv, 1) && sz.mRow == 2); // 陆地→水池
				ModZombieApi.AdvanceSilentRowSwitches(board);
				ModZombieApi.NotifyZombieReset(sz);
			}
			catch (Exception ex)
			{
				failed++;
				theReport.AppendLine("[zombie_api] exception: " + ex.Message);
			}
			theReport.AppendLine("僵尸语义 API 自检: " + (failed == 0 ? "通过" : "失败") + " (" + passed + " passed, " + failed + " failed)（视图形转换 / 阶段、翻越、进食、锁定读取 / Owner 叠加行走锁定与卸载释放 / 啃咬倍率 / 额外翻越充能 / 原生 helm 设置清除与读取 / 轨道位置、主体与行走动画 / 静默多 tick 行切换的启动、压制、完成、中止与取消 / 立即安全换行 / 非法值拒绝）");
			return failed == 0;
		}
	}
}
