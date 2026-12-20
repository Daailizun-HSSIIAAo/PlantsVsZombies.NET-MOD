using System;
using System.Collections.Generic;
using System.Runtime.Serialization;
using System.Text;
using Lawn;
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

		internal static bool Run(StringBuilder theReport)
		{
			int passed = 0, failed = 0; List<string> fails = new List<string>();
			Action<bool, string> Expect = (ok, name) => { if (ok) passed++; else { failed++; fails.Add(name); } };
			try
			{
				CaptureBehaviour capture = new CaptureBehaviour();
				int zombieLob, plantLob, captureLob;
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
			}
			catch (Exception ex) { failed++; fails.Add("exception: " + ex.GetType().Name + ": " + ex.Message + " @ " + ex.StackTrace); }
			finally
			{
				try { using (ModContext.Activate(new ModOwner(Owner, "ProjectileLobSelfTest", typeof(ModProjectileLobSelfTest).Assembly))) { ModContentRegistry.UnregisterByOwner(Owner); } } catch { }
			}
			theReport.AppendLine("自定义子弹抛射行为自检: " + (failed == 0 ? "通过" : "失败！") + " (" + passed + " passed, " + failed + " failed)" + (fails.Count > 0 ? " [failed: " + string.Join(", ", fails.ToArray()) + "]" : "（僵尸阵营自动瞄准左侧最近植物 / 目标偏移与初速度重力 / 前10tick上升抛物线运动 / 自定义初始角与旋转速度 / 无目标兜底距离 / 植物阵营自动瞄准右侧最近存活僵尸 / Lob初始化先于Behaviour.OnInitialize / 定义字段）"));
			return failed == 0;
		}
	}
}
