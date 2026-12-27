using System;
using System.Collections.Generic;
using System.Runtime.Serialization;
using System.Text;
using Lawn;
using Sexy;
using Sexy.TodLib;

namespace Lawn.Modding
{
	internal static class ModProjectileLobSelfTest
	{
		private const string Owner = "projectile_lob_selftest";
		private sealed class CaptureBehaviour : ModProjectileBehaviour
		{
			public float SeenVelocityX = float.NaN;
			public override void OnInitialize(ModProjectileContext theCtx) { this.SeenVelocityX = theCtx.VelocityX; }
		}

		private static Projectile MakeProjectile(int theType, Board theBoard, float theX, float theY, int theRow)
		{
			Projectile p = (Projectile)FormatterServices.GetUninitializedObject(typeof(Projectile));
			p.mProjectileType = (ProjectileType)theType; p.mBoard = theBoard; p.mPosX = theX; p.mPosY = theY; p.mPosZ = 0f;
			p.mRow = theRow; p.mDead = false; p.mMotionType = ProjectileMotion.MOTION_STRAIGHT; p.mVelX = 0f; p.mVelY = 0f; p.mVelZ = 0f; p.mAccZ = 0f;
			p.mProjectileAge = 0; p.mRotation = 0f; p.mRotationSpeed = 0f;
			p.mApp = (LawnApp)FormatterServices.GetUninitializedObject(typeof(LawnApp)); p.mX = (int)theX; p.mY = (int)theY; p.mWidth = 40; p.mHeight = 40;
			return p;
		}

		private static void CheckTargetSelection(Action<bool, string> expect)
		{
			var board = (Board)System.Runtime.CompilerServices.RuntimeHelpers.GetUninitializedObject(typeof(Board));
			board.mZombies = new List<Zombie>();
			board.mPlants = new List<Plant>();
			board.mBackground = BackgroundType.BACKGROUND_3_POOL;
			var shot = MakeProjectile((int)ProjectileType.PROJECTILE_PEA, board, 300, 300, 2);
			board.mApp = shot.mApp;
			board.mApp.mBoard = board;
			board.mApp.mGameMode = GameMode.GAMEMODE_CHALLENGE_LAST_STAND;
			shot.mDamageRangeFlags = 1;

			Zombie Target(int x)
			{
				var z = (Zombie)System.Runtime.CompilerServices.RuntimeHelpers.GetUninitializedObject(typeof(Zombie));
				z.mApp = board.mApp; z.mBoard = board; z.mRow = 2; z.mX = x; z.mY = 300;
				z.mPosX = x; z.mPosY = 300; z.mHasHead = true; z.mBodyHealth = 270;
				z.mZombieType = ZombieType.ZOMBIE_NORMAL; z.mZombieHeight = ZombieHeight.HEIGHT_ZOMBIE_NORMAL;
				z.mZombiePhase = ZombiePhase.PHASE_ZOMBIE_NORMAL;
				z.mWidth = 80; z.mHeight = 100;
				z.mZombieAttackRect = z.mZombieRect = new TRect(0, 0, 80, 100);
				board.mZombies.Add(z);
				return z;
			}

			Zombie edge = Target(340), first = Target(310), second = Target(310);
			expect(shot.FindCollisionTarget() == first && shot.FindCollisionTarget() == first,
				"cold and warm projectile collision select leftmost then insertion order");
			first.mRow = 3;
			expect(shot.FindCollisionTarget() == second, "same-frame row mutation remains visible");
			second.mMindControlled = true;
			expect(shot.FindCollisionTarget() == edge && edge.FindZombieTarget() == second,
				"touching projectile edge and opposing mind-controlled zombie");
			second.mMindControlled = false;
			expect(edge.FindZombieTarget() == null, "same-frame faction change clears melee target");

			board.mZombies.Remove(edge);
			first.mRow = 2;
			var plant = (Plant)System.Runtime.CompilerServices.RuntimeHelpers.GetUninitializedObject(typeof(Plant));
			plant.mBoard = board; plant.mApp = board.mApp; plant.mRow = 2; plant.mX = 230;
			plant.mSeedType = SeedType.SEED_PEASHOOTER;
			var kelp = (Plant)System.Runtime.CompilerServices.RuntimeHelpers.GetUninitializedObject(typeof(Plant));
			kelp.mSeedType = SeedType.SEED_TANGLEKELP;
			kelp.mTargetZombieID = first;
			board.mPlants.Add(kelp);
			expect(plant.FindTargetZombie(2, PlantWeapon.WEAPON_PRIMARY) == first, "ordinary pea still targets a kelp victim");
			plant.mSeedType = SeedType.SEED_CHOMPER;
			expect(plant.FindTargetZombie(2, PlantWeapon.WEAPON_PRIMARY) == second, "chomper excludes kelp victim");
			first.mRow = 3;
			second.mDead = true;
			plant.mSeedType = SeedType.SEED_GLOOMSHROOM;
			expect(plant.FindTargetZombie(2, PlantWeapon.WEAPON_PRIMARY) == first, "gloom-shroom accepts adjacent lane");
			shot.mProjectileType = ProjectileType.PROJECTILE_MELON;
			expect(shot.IsZombieHitBySplash(first), "melon splash covers adjacent lane");
			shot.mProjectileType = ProjectileType.PROJECTILE_FIREBALL;
			expect(!shot.IsZombieHitBySplash(first), "fire splash restricted to current lane");
			first.mRow = 2;
			expect(shot.IsZombieHitBySplash(first), "fire splash sees changed lane");
			first.mZombieType = ZombieType.ZOMBIE_CATAPULT;
			expect(!shot.IsZombieHitBySplash(first), "fire resistance still applies");
		}

		internal static bool Run(StringBuilder theReport)
		{
			int passed = 0, failed = 0; List<string> fails = new List<string>();
			int oldWideBoardWidth = Constants.WIDE_BOARD_WIDTH;
			Action<bool, string> Expect = (ok, name) => { if (ok) passed++; else { failed++; fails.Add(name); } };
			try
			{
				CaptureBehaviour capture = new CaptureBehaviour();
				int zombieLob, plantLob, captureLob, rowLockedShot, freeAimShot;
				using (ModContext.Activate(new ModOwner(Owner, "ProjectileLobSelfTest", typeof(ModProjectileLobSelfTest).Assembly)))
				{
					zombieLob = ModContentRegistry.RegisterProjectile(new ModProjectileDefinition
					{
						Id = "zombie_lob", Name = "ZombieLob", VisualType = 0, Damage = 40, FromZombie = true, Lobbed = true,
						LobFlightTicks = 100f, LobRiseSpeed = 8f, LobGravity = 0.1f, LobLandingHeight = -20f, LobTargetOffsetX = -10f,
						LobFallbackDistance = 700f, InitialRotationDegrees = 30f, SpinDegreesPerTick = -4f
					});
					plantLob = ModContentRegistry.RegisterProjectile(new ModProjectileDefinition
					{
						Id = "plant_lob", Name = "PlantLob", VisualType = 0, Damage = 40, FromZombie = false, Lobbed = true,
						LobFlightTicks = 120f, LobRiseSpeed = 7f, LobGravity = 0.115f, LobFallbackDistance = 700f
					});
					captureLob = ModContentRegistry.RegisterProjectile(new ModProjectileDefinition
					{
						Id = "capture_lob", Name = "CaptureLob", VisualType = 0, Damage = 10, FromZombie = true, Lobbed = true,
						LobFlightTicks = 100f, LobRiseSpeed = 8f, LobGravity = 0.1f, Behaviour = capture
					});
					int melonFx = ModContentRegistry.RegisterProjectile(new ModProjectileDefinition { Id = "melon_fx", Name = "MelonFx", VisualType = 3, Damage = 80, FromZombie = true, Lobbed = true, SplashRadius = 100f, SplashDamage = 26 });
					int winterFx = ModContentRegistry.RegisterProjectile(new ModProjectileDefinition { Id = "winter_fx", Name = "WinterFx", VisualType = 5, Damage = 80, FromZombie = true, Lobbed = true, SplashRadius = 100f, SplashDamage = 26, PlantChillTicks = 300, PlantChillSpeedMultiplier = 0.5f });
					rowLockedShot = ModContentRegistry.RegisterProjectile(new ModProjectileDefinition { Id = "row_locked", Name = "RowLocked", VisualType = 0, Damage = 20, FromZombie = false });
					freeAimShot = ModContentRegistry.RegisterProjectile(new ModProjectileDefinition { Id = "free_aim", Name = "FreeAim", VisualType = 0, Damage = 20, FromZombie = false, IgnoreZombieRow = true });
					Func<int, Plant> makeFxPlant = delegate(int x)
					{
						Plant p = (Plant)FormatterServices.GetUninitializedObject(typeof(Plant)); p.mDead = false; p.mRow = 1; p.mPlantCol = x / 80; p.mX = x; p.mY = 200; p.mPlantHealth = 300; p.mPlantMaxHealth = 300; p.mSeedType = SeedType.SEED_PEASHOOTER; return p;
					};
					Plant mL = makeFxPlant(120), mM = makeFxPlant(200), mR = makeFxPlant(280);
					Board fxBoard = (Board)FormatterServices.GetUninitializedObject(typeof(Board)); fxBoard.mPlants = new List<Plant> { mL, mM, mR };
					Projectile fxProj = MakeProjectile(melonFx, fxBoard, 200f, 200f, 1); fxProj.mApp = null; fxProj.mRenderOrder = 0; fxProj.mDamageRangeFlags = 0;
					System.Reflection.MethodInfo fxMethod = typeof(Projectile).GetMethod("ApplyCustomZombiePlantHitEffects", System.Reflection.BindingFlags.Instance | System.Reflection.BindingFlags.NonPublic);
					if (fxMethod != null) fxMethod.Invoke(fxProj, new object[] { ModContentRegistry.GetProjectileDefinition(melonFx), mM });
					Expect(fxMethod != null && mL.mPlantHealth == 274 && mM.mPlantHealth == 300 && mR.mPlantHealth == 274, "melon splash damages both left and right adjacent plants immediately (26 each)");
					Plant wL = makeFxPlant(120), wM = makeFxPlant(200), wR = makeFxPlant(280);
					fxBoard.mPlants = new List<Plant> { wL, wM, wR }; fxProj.mProjectileType = (ProjectileType)winterFx;
					if (fxMethod != null) fxMethod.Invoke(fxProj, new object[] { ModContentRegistry.GetProjectileDefinition(winterFx), wM });
					Expect(fxMethod != null && wL.mPlantHealth == 274 && wM.mPlantHealth == 300 && wR.mPlantHealth == 274, "winter melon splash damages both adjacent plants immediately");
					Expect(ModStatusRegistry.HasStatus(wL, ModStatusRegistry.PlantChillStatusId) && ModStatusRegistry.HasStatus(wR, ModStatusRegistry.PlantChillStatusId) && ModStatusRegistry.HasStatus(wM, ModStatusRegistry.PlantChillStatusId) && ModStatusRegistry.HasStatus(wL, ModStatusRegistry.PlantButterStatusId) == false, "winter melon applies plant chill status to primary and both splash neighbours immediately");
				}

				Board board = (Board)FormatterServices.GetUninitializedObject(typeof(Board));
				board.mPlants = new List<Plant>(); board.mZombies = new List<Zombie>();
				Func<int, float, float, bool, Plant> makePlant = (row, x, y, dead) =>
				{
					Plant p = (Plant)FormatterServices.GetUninitializedObject(typeof(Plant)); p.mRow = row; p.mX = (int)x; p.mY = (int)y; p.mDead = dead; return p;
				};
				board.mPlants.Add(makePlant(2, 300f, 170f, false));
				board.mPlants.Add(makePlant(2, 420f, 170f, false)); // 最近的左侧植物 = 目标
				board.mPlants.Add(makePlant(3, 460f, 170f, false)); // 其它行忽略
				board.mPlants.Add(makePlant(2, 480f, 170f, true));  // 死亡忽略
				board.mPlants.Add(makePlant(2, 520f, 170f, false)); // 右侧（后方）忽略

				Projectile pz = MakeProjectile(zombieLob, board, 500f, 180f, 2);
				ModContentRegistry.DispatchProjectileInitialize(pz);
				// target = nearest plant 420 + offset -10 = 410; distance=-90 /100 => velX=-0.9; dy=170-180=-10 => velZ=-8-0.1=-8.1
				Expect(pz.mMotionType == ProjectileMotion.MOTION_LOBBED && Math.Abs(pz.mVelX + 0.9f) < 0.001f && Math.Abs(pz.mVelZ + 8.1f) < 0.001f && pz.mVelY == 0f && Math.Abs(pz.mAccZ - 0.1f) < 0.001f,
					"zombie-faction lob auto-targets nearest plant to left with offset and computes parabolic launch");
				Expect(Math.Abs(pz.mRotation - 30f * (float)Math.PI / 180f) < 0.001f && Math.Abs(pz.mRotationSpeed + 4f * (float)Math.PI / 180f) < 0.001f, "custom projectile initial rotation/spin degrees configured");
				float startX = pz.mPosX, startPosZ = pz.mPosZ, startVelZ = pz.mVelZ;
				for (int t = 0; t < 10; t++)
				{
					pz.mProjectileAge++;
					pz.UpdateLobMotion();
				}
				Expect(pz.mPosX < startX && pz.mPosZ < startPosZ && pz.mPosZ < -30f && pz.mVelZ > startVelZ && pz.mVelZ < 0f && Math.Abs(pz.mPosY - 180f) < 0.001f,
					"first ticks rise in posZ forming arc while moving left toward target (not straight forward)");
				pz.mX = -1000; pz.mY = -1000;
				pz.UpdateLobMotion();
				Expect(pz.mX == (int)pz.mPosX && pz.mY == (int)(pz.mPosY + pz.mPosZ),
					"lob collision rect mX/mY is committed to current-frame position before target detection");

				// 无目标：按 FallbackDistance 向左抛出；FromZombie=false 时向右寻找最近僵尸
				board.mPlants.Clear();
				Projectile fallback = MakeProjectile(zombieLob, board, 500f, 180f, 2);
				ModContentRegistry.DispatchProjectileInitialize(fallback);
				Expect(fallback.mMotionType == ProjectileMotion.MOTION_LOBBED && Math.Abs(fallback.mVelX + 7.1f) < 0.001f && Math.Abs(fallback.mVelZ + 8f) < 0.001f && Math.Abs(fallback.mAccZ - 0.1f) < 0.001f,
					"lob without target uses fallback distance + configured target offset and gravity");

				Zombie z1 = (Zombie)FormatterServices.GetUninitializedObject(typeof(Zombie)); z1.mRow = 2; z1.mX = 900; z1.mDead = false;
				Zombie z2 = (Zombie)FormatterServices.GetUninitializedObject(typeof(Zombie)); z2.mRow = 2; z2.mX = 720; z2.mDead = false;
				Zombie z3 = (Zombie)FormatterServices.GetUninitializedObject(typeof(Zombie)); z3.mRow = 2; z3.mX = 600; z3.mDead = true;
				board.mZombies.Add(z1); board.mZombies.Add(z2); board.mZombies.Add(z3);
				Projectile pp = MakeProjectile(plantLob, board, 500f, 220f, 2);
				ModContentRegistry.DispatchProjectileInitialize(pp);
				// 最近存活右侧僵尸 x=720 -> target=760（+40）; distance=260 /120 => 2.1667
				Expect(pp.mMotionType == ProjectileMotion.MOTION_LOBBED && pp.mVelX > 2.15f && pp.mVelX < 2.18f && pp.mAccZ > 0.114f && pp.mAccZ < 0.116f && pp.mVelZ < -5f && pp.mVelZ > -15f,
					"plant-faction lob auto-targets nearest live zombie to right (x=720 -> velX=260/120)");

				Projectile pc = MakeProjectile(captureLob, board, 500f, 180f, 2);
				ModContentRegistry.DispatchProjectileInitialize(pc);
				Expect(pc.mMotionType == ProjectileMotion.MOTION_LOBBED && !float.IsNaN(capture.SeenVelocityX) && capture.SeenVelocityX < 0f && Math.Abs(capture.SeenVelocityX - pc.mVelX) < 0.001f,
					"lob velocity initialization precedes Behaviour.OnInitialize so behaviour can inspect/override");
				ModProjectileDefinition def = ModContentRegistry.GetProjectileDefinition(zombieLob);
				Expect(def != null && def.Lobbed && def.FromZombie && def.LobFlightTicks == 100f && def.LobRiseSpeed == 8f && def.LobGravity == 0.1f && def.LobLandingHeight == -20f && def.LobTargetOffsetX == -10f && def.SpinDegreesPerTick == -4f && def.InitialRotationDegrees == 30f,
					"projectile definition exposes lob/rotation fields");

				// 行标记开关：僵尸与弹体坐标重叠但行不同（row0 vs projectile row2）；默认只打本行，IgnoreZombieRow=true 时只看当前坐标矩形重叠。
				if (Constants.WIDE_BOARD_WIDTH < 900) Constants.WIDE_BOARD_WIDTH = 900; // 纯算法自检未走游戏常量初始化；正常运行时为宽屏边界，非0
				Zombie crossRow = (Zombie)FormatterServices.GetUninitializedObject(typeof(Zombie));
				crossRow.mRow = 0; crossRow.mX = 310; crossRow.mY = 300; crossRow.mDead = false; crossRow.mWidth = 80; crossRow.mHeight = 100;
				crossRow.mZombieType = ZombieType.ZOMBIE_NORMAL; crossRow.mZombiePhase = ZombiePhase.PHASE_ZOMBIE_NORMAL; crossRow.mZombieHeight = ZombieHeight.HEIGHT_ZOMBIE_NORMAL;
				crossRow.mMindControlled = false; crossRow.mInPool = false; crossRow.mIsEating = false; crossRow.mBodyHealth = 270; crossRow.mBodyMaxHealth = 270;
				crossRow.mZombieRect = new TRect(0, 0, 80, 100);
				System.Reflection.FieldInfo cachedRectField = typeof(Zombie).GetField("cachedZombieRect", System.Reflection.BindingFlags.Instance | System.Reflection.BindingFlags.NonPublic);
				// cachedZombieRect 是已叠加 mX/mY 的世界坐标矩形缓存；GetZombieRect 命中缓存时直接返回它。
				if (cachedRectField != null) cachedRectField.SetValue(crossRow, new TRect(310, 300, 80, 100));
				crossRow.cachedZombieRectUpToDate = true;
				board.mZombies.Clear(); board.mZombies.Add(crossRow);
				Projectile locked = MakeProjectile(rowLockedShot, board, 300f, 300f, 2);
				Projectile free = MakeProjectile(freeAimShot, board, 300f, 300f, 2);
				// 类定义的 IgnoreZombieRow 在初始化时写入每枚子弹对象；两个对象此后互不影响。
				ModContentRegistry.DispatchProjectileInitialize(locked);
				ModContentRegistry.DispatchProjectileInitialize(free);
				locked.mDamageRangeFlags = 1; free.mDamageRangeFlags = 1;
				ModProjectileDefinition lockedDef = ModContentRegistry.GetProjectileDefinition(rowLockedShot), freeDef = ModContentRegistry.GetProjectileDefinition(freeAimShot);
				Expect(lockedDef != null && freeDef != null && lockedDef.IgnoreZombieRow == false && freeDef.IgnoreZombieRow == true && locked.FindCollisionTarget() == null && object.ReferenceEquals(free.FindCollisionTarget(), crossRow),
					"IgnoreZombieRow=false keeps same-row-only targeting; true hits overlapping zombie from another row by current coordinates");
				Projectile originalPea = MakeProjectile((int)ProjectileType.PROJECTILE_PEA, board, 300f, 300f, 2);
				Projectile originalPea2 = MakeProjectile((int)ProjectileType.PROJECTILE_PEA, board, 300f, 300f, 2);
				originalPea.mDamageRangeFlags = 1; originalPea2.mDamageRangeFlags = 1;
				ModVanillaObjectApi.SetIgnoreZombieRow(originalPea, true);
				Expect(originalPea.FindCollisionTarget() != null && originalPea2.FindCollisionTarget() == null && ModVanillaObjectApi.GetIgnoreZombieRow(originalPea) && !ModVanillaObjectApi.GetIgnoreZombieRow(originalPea2),
					"native ProjectileType instances carry independent per-object IgnoreZombieRow flags");
				Expect(!locked.IsZombieHitBySplash(crossRow) && free.IsZombieHitBySplash(crossRow),
					"IgnoreZombieRow also removes row window from zombie splash collision");
				System.Reflection.MethodInfo mcMethod = typeof(Projectile).GetMethod("FindCollisionMindControlledTarget", System.Reflection.BindingFlags.Instance | System.Reflection.BindingFlags.NonPublic);
				crossRow.mMindControlled = true;
				object lockedMc = mcMethod != null ? mcMethod.Invoke(locked, null) : null;
				object freeMc = mcMethod != null ? mcMethod.Invoke(free, null) : null;
				crossRow.mMindControlled = false;
				Expect(mcMethod != null && lockedMc == null && object.ReferenceEquals(freeMc, crossRow),
					"IgnoreZombieRow applies to mind-controlled zombie target collision as well");
				CheckTargetSelection(Expect);
			}
			catch (Exception ex) { failed++; fails.Add("exception: " + ex.GetType().Name + ": " + ex.Message + " @ " + ex.StackTrace); }
			finally
			{
				Constants.WIDE_BOARD_WIDTH = oldWideBoardWidth;
				try { using (ModContext.Activate(new ModOwner(Owner, "ProjectileLobSelfTest", typeof(ModProjectileLobSelfTest).Assembly))) { ModContentRegistry.UnregisterByOwner(Owner); } } catch { }
			}
			theReport.AppendLine("自定义子弹抛射行为自检: " + (failed == 0 ? "通过" : "失败！") + " (" + passed + " passed, " + failed + " failed)" + (fails.Count > 0 ? " [failed: " + string.Join(", ", fails.ToArray()) + "]" : "（僵尸阵营自动瞄准左侧最近植物 / 目标偏移与初速度重力 / 前10tick上升抛物线运动 / 自定义初始角与旋转速度 / 无目标兜底距离 / 植物阵营自动瞄准右侧最近存活僵尸 / Lob初始化先于Behaviour.OnInitialize / 定义字段）"));
			return failed == 0;
		}
	}
}
