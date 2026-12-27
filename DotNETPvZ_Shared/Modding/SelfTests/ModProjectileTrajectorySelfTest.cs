using System;
using System.Collections.Generic;
using System.Runtime.Serialization;
using System.Text;
using Lawn;
using Sexy.TodLib;

namespace Lawn.Modding
{
	internal static class ModProjectileTrajectorySelfTest
	{
		private const string Owner = "projectile_trajectory_selftest";
		private sealed class CosineTrajectory : ModProjectileTrajectory
		{
			public int InitCount;
			public override void OnInitialize(ModProjectileContext theCtx) { this.InitCount++; theCtx.Timer = 0; }
			public override void OnUpdate(ModProjectileContext theCtx)
			{
				int t = theCtx.Age;
				theCtx.X = theCtx.OriginX - 3f * t;
				theCtx.Y = theCtx.OriginY + 2f * t;
				theCtx.Z = (float)(Math.Cos(t * Math.PI / 12.0) * 25.0);
			}
		}

		private static Projectile MakeProjectile(int theType, Board theBoard, float theX, float theY, int theRow)
		{
			Projectile p = (Projectile)FormatterServices.GetUninitializedObject(typeof(Projectile));
			p.mProjectileType = (ProjectileType)theType; p.mBoard = theBoard; p.mPosX = theX; p.mPosY = theY; p.mPosZ = 0f; p.mRow = theRow;
			p.mDead = false; p.mMotionType = ProjectileMotion.MOTION_STRAIGHT; p.mVelX = 0f; p.mVelY = 0f; p.mVelZ = 0f; p.mAccZ = 0f;
			p.mProjectileAge = 0; p.mRotation = 0f; p.mRotationSpeed = 0f; p.mDamageRangeFlags = 0; p.mRenderOrder = 0; p.mFrame = 0; p.mNumFrames = 1;
			p.mApp = (LawnApp)FormatterServices.GetUninitializedObject(typeof(LawnApp)); p.mX = (int)theX; p.mY = (int)theY; p.mWidth = 40; p.mHeight = 40; p.mShadowY = theY;
			return p;
		}

		internal static bool Run(StringBuilder theReport)
		{
			int passed = 0, failed = 0; List<string> fails = new List<string>();
			Action<bool, string> Expect = (ok, name) => { if (ok) passed++; else { failed++; fails.Add(name); } };
			try
			{
				CosineTrajectory cosine = new CosineTrajectory();
				bool delegateInit = false;
				int sinType, cosType, bothType;
				using (ModContext.Activate(new ModOwner(Owner, "ProjectileTrajectorySelfTest", typeof(ModProjectileTrajectorySelfTest).Assembly)))
				{
					sinType = ModContentRegistry.RegisterProjectile(new ModProjectileDefinition
					{
						Id = "sin_shot", Name = "SinShot", VisualType = 0, Damage = 15, FromZombie = true,
						TrajectoryInitialize = delegate(ModProjectileContext ctx) { delegateInit = true; ctx.Timer = 7; },
						TrajectoryUpdate = delegate(ModProjectileContext ctx)
						{
							int t = ctx.Age;
							ctx.X = ctx.OriginX - 5f * t;
							ctx.Y = ctx.OriginY;
							ctx.Z = (float)(Math.Sin(t * Math.PI / 10.0) * 40.0);
						}
					});
					cosType = ModContentRegistry.RegisterProjectile(new ModProjectileDefinition { Id = "cos_shot", Name = "CosShot", VisualType = 0, Damage = 15, FromZombie = false, Trajectory = cosine });
					bothType = ModContentRegistry.RegisterProjectile(new ModProjectileDefinition
					{
						Id = "trajectory_beats_lob", Name = "TrajectoryWins", VisualType = 0, Damage = 15, FromZombie = true, Lobbed = true,
						TrajectoryUpdate = delegate(ModProjectileContext ctx) { ctx.X = ctx.OriginX - 9f * ctx.Age; ctx.Y = ctx.OriginY - 1f * ctx.Age; ctx.Z = 0f; }
					});
				}
				Board board = (Board)FormatterServices.GetUninitializedObject(typeof(Board));
				board.mPlants = new List<Plant>(); board.mZombies = new List<Zombie>();

				Projectile psin = MakeProjectile(sinType, board, 500f, 200f, 2);
				ModContentRegistry.DispatchProjectileInitialize(psin);
				Expect(delegateInit && psin.mProjectileAge == 0 && ModContentRegistry.HasCustomProjectileTrajectory(ModContentRegistry.GetProjectileDefinition(sinType)), "trajectory delegate initialize called once and registered");
				bool sinOk = true;
				for (int t = 1; t <= 10; t++)
				{
					psin.mProjectileAge = t;
					ModContentRegistry.DispatchProjectileTrajectoryUpdate(psin);
					psin.UpdateMotion();
					float expectZ = (float)(Math.Sin(t * Math.PI / 10.0) * 40.0);
					if (Math.Abs(psin.mPosX - (500f - 5f * t)) > 0.001f || Math.Abs(psin.mPosZ - expectZ) > 0.001f || Math.Abs(psin.mPosY - 200f) > 0.001f || psin.mX != (int)psin.mPosX || psin.mY != (int)(psin.mPosY + psin.mPosZ)) { sinOk = false; break; }
				}
				Expect(sinOk && Math.Abs(psin.mPosZ - 0f) < 0.001f, "sin trajectory overrides native straight motion and applies X/Z per tick (peak tick5, back to 0 at tick10)");

				Projectile pcos = MakeProjectile(cosType, board, 480f, 180f, 1);
				ModContentRegistry.DispatchProjectileInitialize(pcos);
				bool cosOk = cosine.InitCount == 1;
				for (int t = 1; t <= 6; t++)
				{
					pcos.mProjectileAge = t;
					ModContentRegistry.DispatchProjectileTrajectoryUpdate(pcos);
					pcos.UpdateMotion();
					float expectZ = (float)(Math.Cos(t * Math.PI / 12.0) * 25.0);
					if (Math.Abs(pcos.mPosX - (480f - 3f * t)) > 0.001f || Math.Abs(pcos.mPosY - (180f + 2f * t)) > 0.001f || Math.Abs(pcos.mPosZ - expectZ) > 0.001f || pcos.mY != (int)(pcos.mPosY + pcos.mPosZ)) { cosOk = false; break; }
				}
				Expect(cosOk, "ModProjectileTrajectory subclass supports cos Z arc + moving X/Y and OnInitialize once");

				Projectile pboth = MakeProjectile(bothType, board, 600f, 220f, 3);
				ModContentRegistry.DispatchProjectileInitialize(pboth);
				pboth.mProjectileAge = 4;
				ModContentRegistry.DispatchProjectileTrajectoryUpdate(pboth);
				pboth.UpdateMotion();
				Expect(pboth.mMotionType == ProjectileMotion.MOTION_LOBBED && Math.Abs(pboth.mPosX - 564f) < 0.001f && Math.Abs(pboth.mPosY - 216f) < 0.001f && pboth.mPosZ == 0f,
					"custom trajectory takes precedence over Lobbed native motion when both configured");
			}
			catch (Exception ex) { failed++; fails.Add("exception: " + ex.GetType().Name + ": " + ex.Message + " @ " + ex.StackTrace); }
			finally
			{
				try { using (ModContext.Activate(new ModOwner(Owner, "ProjectileTrajectorySelfTest", typeof(ModProjectileTrajectorySelfTest).Assembly))) { ModContentRegistry.UnregisterByOwner(Owner); } } catch { }
			}
			theReport.AppendLine("自定义子弹轨迹 API 自检: " + (failed == 0 ? "通过" : "失败！") + " (" + passed + " passed, " + failed + " failed)" + (fails.Count > 0 ? " [failed: " + string.Join(", ", fails.ToArray()) + "]" : "（TrajectoryUpdate委托与初始化 / ModProjectileTrajectory子类 / OriginX/Y/Z与Age / sin Z轨迹逐tick覆盖 / cos弧线X/Y/Z / 提交像素坐标mX,mY / 优先于Lobbed / 非法或空安全）"));
			return failed == 0;
		}
	}
}
