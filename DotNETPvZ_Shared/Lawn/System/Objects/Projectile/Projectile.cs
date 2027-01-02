using System;
using System.Collections.Generic;
using Sexy;
using Sexy.TodLib;

namespace Lawn
{
	
	internal class Projectile : GameObject
	{
		
		public static void PreallocateMemory()
		{
			for (int i = 0; i < 200; i++)
			{
				new Projectile().PrepareForReuse();
			}
		}

		
		internal static Projectile GetNewProjectile()
		{
			if (Projectile.unusedObjects.Count > 0)
			{
				Projectile projectile = Projectile.unusedObjects.Pop();
				projectile.Reset();
				return projectile;
			}
			return new Projectile();
		}

		
		private Projectile()
		{
		}

		
		public override void PrepareForReuse()
		{
			Projectile.unusedObjects.Push(this);
		}

		
		public override bool SaveToFile(Sexy.Buffer b)
		{
			base.SaveToFile(b);
			b.WriteFloat(this.mAccZ);
			b.WriteLong(this.mAnimCounter);
			b.WriteLong(this.mAnimTicksPerFrame);
			b.WriteLong(this.mClickBackoffCounter);
			b.WriteLong(this.mCobTargetRow);
			b.WriteFloat(this.mCobTargetX);
			b.WriteLong(this.mDamageRangeFlags);
			b.WriteBoolean(this.mDead);
			b.WriteLong(this.mFrame);
			b.WriteLong(this.mHitTorchwoodGridX);
			b.WriteLong(this.mLastPortalX);
			b.WriteLong((int)this.mMotionType);
			b.WriteLong(this.mNumFrames);
			b.WriteBoolean(this.mOnHighGround);
			b.WriteFloat(this.mPosX);
			b.WriteFloat(this.mPosY);
			b.WriteFloat(this.mPosZ);
			b.WriteLong(this.mProjectileAge);
			b.WriteLong((int)this.mProjectileType);
			b.WriteFloat(this.mRotation);
			b.WriteFloat(this.mRotationSpeed);
			b.WriteFloat(this.mShadowY);
			b.WriteFloat(this.mVelX);
			b.WriteFloat(this.mVelY);
			b.WriteFloat(this.mVelZ);
			GameObject.SaveId(this.mTargetZombieID, b);
			return true;
		}

		
		public override bool LoadFromFile(Sexy.Buffer b)
		{
			base.LoadFromFile(b);
			this.mAccZ = b.ReadFloat();
			this.mAnimCounter = b.ReadLong();
			this.mAnimTicksPerFrame = b.ReadLong();
			this.mClickBackoffCounter = b.ReadLong();
			this.mCobTargetRow = b.ReadLong();
			this.mCobTargetX = b.ReadFloat();
			this.mDamageRangeFlags = b.ReadLong();
			this.mDead = b.ReadBoolean();
			this.mFrame = b.ReadLong();
			this.mHitTorchwoodGridX = b.ReadLong();
			this.mLastPortalX = b.ReadLong();
			this.mMotionType = (ProjectileMotion)b.ReadLong();
			this.mNumFrames = b.ReadLong();
			this.mOnHighGround = b.ReadBoolean();
			this.mPosX = b.ReadFloat();
			this.mPosY = b.ReadFloat();
			this.mPosZ = b.ReadFloat();
			this.mProjectileAge = b.ReadLong();
			this.mProjectileType = (ProjectileType)b.ReadLong();
			this.mRotation = b.ReadFloat();
			this.mRotationSpeed = b.ReadFloat();
			this.mShadowY = b.ReadFloat();
			this.mVelX = b.ReadFloat();
			this.mVelY = b.ReadFloat();
			this.mVelZ = b.ReadFloat();
			this.mTargetZombieIDSaved = GameObject.LoadId(b);
			return true;
		}

		
		public override void LoadingComplete()
		{
			base.LoadingComplete();
			this.mTargetZombieID = (GameObject.GetObjectById(this.mTargetZombieIDSaved) as Zombie);
			Projectile newProjectile = Projectile.GetNewProjectile();
			newProjectile.ProjectileInitialize(this.mX, this.mY, this.mRenderOrder, this.mRow, this.mProjectileType);
			if (this.mProjectileType == ProjectileType.PROJECTILE_FIREBALL)
			{
				this.ConvertToFireball();
			}
			else if (this.mProjectileType == ProjectileType.PROJECTILE_ICEFIRE)
			{
				this.AttachFirePeaReanim();
			}
		}

		
		protected override void Reset()
		{
			base.Reset();
			Lawn.Modding.ModContentRegistry.ClearEntityRuntimeForReuse(this);
			this.mFrame = 0;
			this.mNumFrames = 0;
			this.mAnimCounter = 0;
			this.mPosX = 0f;
			this.mPosY = 0f;
			this.mPosZ = 0f;
			this.mVelX = 0f;
			this.mVelY = 0f;
			this.mVelZ = 0f;
			this.mAccZ = 0f;
			this.mShadowY = 0f;
			this.mDead = false;
			this.mAnimTicksPerFrame = 0;
			this.mMotionType = ProjectileMotion.MOTION_STRAIGHT;
			this.mProjectileType = ProjectileType.PROJECTILE_PEA;
			this.mProjectileAge = 0;
			this.mClickBackoffCounter = 0;
			this.mRotation = 0f;
			this.mRotationSpeed = 0f;
			this.mOnHighGround = false;
			this.mDamageRangeFlags = 0;
			this.mHitTorchwoodGridX = 0;
			this.mAttachmentID = null;
			this.mCobTargetX = 0f;
			this.mCobTargetRow = 0;
			this.mTargetZombieID = null;
			this.mLastPortalX = 0;
			this.mFromCharmedPlant = false;
			this.mCharmedEffect = 0;
			this.mModOffscreenRightLimit = 0;
			this.ModStickyReset();
		}

		
		public void ProjectileInitialize(int theX, int theY, int theRenderOrder, int theRow, ProjectileType theProjectileType)
		{
			int num = this.mBoard.PixelToGridXKeepOnBoard(theX, theY);
			this.mProjectileType = theProjectileType;
			this.mIgnoreZombieRowCollision = false;
			this.mPosX = (float)theX;
			this.mPosY = (float)theY;
			this.mPosZ = 0f;
			this.mVelX = 0f;
			this.mVelY = 0f;
			this.mVelZ = 0f;
			this.mAccZ = 0f;
			this.mShadowY = (float)this.mBoard.GridToPixelY(num, theRow) + 67f;
			this.mMotionType = ProjectileMotion.MOTION_STRAIGHT;
			this.mFrame = 0;
			this.mNumFrames = 1;
			this.mRow = theRow;
			this.mDamageRangeFlags = 0;
			this.mHitTorchwoodGridX = -1;
			this.mDead = false;
			this.mAttachmentID = null;
			this.mCobTargetX = 0f;
			this.mCobTargetRow = 0;
			this.mTargetZombieID = null;
			this.mLastPortalX = -1;
			this.mModOffscreenRightLimit = (this.mBoard != null ? this.mBoard.WorldRightPixel : Constants.WIDE_BOARD_WIDTH) + 40;
			this.ModStickyReset();
			if (this.mBoard.mGridSquareType[num, this.mRow] == GridSquareType.GRIDSQUARE_HIGH_GROUND)
			{
				this.mOnHighGround = true;
			}
			else
			{
				this.mOnHighGround = false;
			}
			if (this.mBoard.StageHasRoof() && (float)theX < 480f)
			{
				this.mShadowY -= 12f;
			}
			this.mRenderOrder = theRenderOrder;
			this.mProjectileAge = 0;
			this.mClickBackoffCounter = 0;
			this.mRotation = 0f;
			this.mRotationSpeed = 0f;
			this.mWidth = 40;
			this.mHeight = 40;
			this.mAnimTicksPerFrame = 0;
			bool flag = false;
			if (this.mProjectileType == ProjectileType.PROJECTILE_CABBAGE || this.mProjectileType == ProjectileType.PROJECTILE_BUTTER)
			{
				this.mRotation = -0.87964594f;
				this.mRotationSpeed = TodCommon.RandRangeFloat(-0.08f, -0.02f);
			}
			else if (this.mProjectileType == ProjectileType.PROJECTILE_MELON || this.mProjectileType == ProjectileType.PROJECTILE_WINTERMELON)
			{
				this.mRotation = -1.2566371f;
				this.mRotationSpeed = TodCommon.RandRangeFloat(-0.08f, -0.02f);
			}
			else if (this.mProjectileType == ProjectileType.PROJECTILE_KERNEL)
			{
				this.mRotation = 0f;
				this.mRotationSpeed = TodCommon.RandRangeFloat(-0.2f, -0.08f);
			}
			else if (this.mProjectileType == ProjectileType.PROJECTILE_SNOWPEA)
			{
				float num2 = 8f;
				float num3 = 13f;
				TodParticleSystem theParticleSystem = this.mApp.AddTodParticle(this.mPosX + num2, this.mPosY + num3, 400000, ParticleEffect.PARTICLE_SNOWPEA_TRAIL);
				GlobalMembersAttachment.AttachParticle(ref this.mAttachmentID, theParticleSystem, num2, num3);
			}
			else if (this.mProjectileType == ProjectileType.PROJECTILE_FIREBALL)
			{
				Debug.ASSERT(false);
			}
			else if (this.mProjectileType == ProjectileType.PROJECTILE_COBBIG)
			{
				this.mWidth = (int)((float)AtlasResources.IMAGE_REANIM_COBCANNON_COB.GetWidth() * Constants.IS);
				this.mHeight = (int)((float)AtlasResources.IMAGE_REANIM_COBCANNON_COB.GetHeight() * Constants.IS);
				this.mRotation = 1.5707964f;
			}
			else if (this.mProjectileType == ProjectileType.PROJECTILE_PUFF)
			{
				float num4 = 13f;
				float num5 = 13f;
				TodParticleSystem theParticleSystem2 = this.mApp.AddTodParticle(this.mPosX + num4, this.mPosY + num5, 400000, ParticleEffect.PARTICLE_PUFFSHROOM_TRAIL);
				GlobalMembersAttachment.AttachParticle(ref this.mAttachmentID, theParticleSystem2, num4, num5);
			}
			else if (this.mProjectileType != ProjectileType.PROJECTILE_BUTTER)
			{
				if (this.mProjectileType == ProjectileType.PROJECTILE_BASKETBALL)
				{
					this.mRotation = TodCommon.RandRangeFloat(0f, 6.2831855f);
					this.mRotationSpeed = TodCommon.RandRangeFloat(0.05f, 0.1f);
				}
				else if (this.mProjectileType == ProjectileType.PROJECTILE_STAR)
				{
					this.mShadowY += 15f;
					this.mRotationSpeed = TodCommon.RandRangeFloat(0.05f, 0.1f);
					if (RandomNumbers.NextNumber(2) == 0)
					{
						this.mRotationSpeed = -this.mRotationSpeed;
					}
				}
				else if (this.mProjectileType == ProjectileType.PROJECTILE_ZOMBIE_PEA_MIND_CONTROL)
				{
					this.mDamageRangeFlags = 1;
				}
			}
			if (flag)
			{
				this.mAnimCounter = TodCommon.RandRangeInt(0, this.mNumFrames * this.mAnimTicksPerFrame);
			}
			else
			{
				this.mAnimCounter = 0;
			}
			// 自定义植物阵营子弹默认对地面目标生效；植物发射时还会由 ModContentRegistry.TickPlant 写入精确的 GetDamageRangeFlags。
			if (this.mDamageRangeFlags == 0)
			{
				Lawn.Modding.ModProjectileDefinition modProjInit = Lawn.Modding.ModContentRegistry.GetProjectileDefinition((int)this.mProjectileType);
				if (modProjInit != null && !modProjInit.FromZombie)
				{
					this.mDamageRangeFlags = 1;
				}
			}
			this.mX = (int)this.mPosX;
			this.mY = (int)this.mPosY;
			Lawn.Modding.ModContentRegistry.DispatchProjectileInitialize(this);
		}

		
		public void Dispose()
		{
			GlobalMembersAttachment.AttachmentDie(ref this.mAttachmentID);
		}

		
		public void Update()
		{
			this.mProjectileAge += 1;
			Lawn.Modding.ModProjectileDefinition modLifetimeDef = Lawn.Modding.ModContentRegistry.GetProjectileDefinition((int)this.mProjectileType);
			if (modLifetimeDef != null && modLifetimeDef.LifetimeTicks > 0 && this.mProjectileAge > modLifetimeDef.LifetimeTicks)
			{
				this.Die();
				return;
			}
			if (Lawn.Modding.ModProjectileTuningRegistry.HasAny)
			{
				int modTuningLifetime;
				bool modTuningIgnoreRow;
				int modTuningAddFlags;
				if (Lawn.Modding.ModProjectileTuningRegistry.TryGetExtraBehavior((int)this.mProjectileType, (int)this.mMotionType, out modTuningLifetime, out modTuningIgnoreRow, out modTuningAddFlags)
					&& modTuningLifetime > 0 && this.mProjectileAge > modTuningLifetime)
				{
					this.Die();
					return;
				}
			}
			if (this.mApp.mGameScene != GameScenes.SCENE_PLAYING && !this.mBoard.mCutScene.ShouldRunUpsellBoard())
			{
				return;
			}
			int num = 20;
			if (this.mProjectileType == ProjectileType.PROJECTILE_PEA || this.mProjectileType == ProjectileType.PROJECTILE_SNOWPEA || this.mProjectileType == ProjectileType.PROJECTILE_CABBAGE || this.mProjectileType == ProjectileType.PROJECTILE_MELON || this.mProjectileType == ProjectileType.PROJECTILE_WINTERMELON || this.mProjectileType == ProjectileType.PROJECTILE_KERNEL || this.mProjectileType == ProjectileType.PROJECTILE_BUTTER || this.mProjectileType == ProjectileType.PROJECTILE_COBBIG || this.mProjectileType == ProjectileType.PROJECTILE_ZOMBIE_PEA || this.mProjectileType == ProjectileType.PROJECTILE_SPIKE || this.mProjectileType == ProjectileType.PROJECTILE_ZOMBIE_PEA_MIND_CONTROL)
			{
				num = 0;
			}
			if (this.mProjectileAge > num)
			{
				this.mRenderOrder = Board.MakeRenderOrder(RenderLayer.RENDER_LAYER_PROJECTILE, this.mRow, 0);
			}
			if (this.mApp.IsFinalBossLevel())
			{
				this.mRenderOrder = Board.MakeRenderOrder(RenderLayer.RENDER_LAYER_PROJECTILE, 5, 0);
			}
			if (this.mClickBackoffCounter > 0)
			{
				this.mClickBackoffCounter -= 1;
			}
			this.mRotation += this.mRotationSpeed;// * 3f;
			Lawn.Modding.ModContentRegistry.DispatchProjectileUpdate(this);
			Lawn.Modding.ModContentRegistry.DispatchProjectileTrajectoryUpdate(this);
			this.UpdateMotion();
			if (!this.mDead && this.ModIsOffscreen())
			{
				this.Die();
				return;
			}
			GlobalMembersAttachment.AttachmentUpdateAndMove(ref this.mAttachmentID, this.mPosX, this.mPosY + this.mPosZ);
		}

		/// <summary>
		/// 全弹种越界剔除（每枚弹每 tick 仅一次，热路径只做几个浮点比较）：
		/// 左右越界一律销毁；普通弹上下越过 0/600 销毁；抛物线弹允许屏幕上方的高弧线（含玉米加农炮 -700 级），
		/// 仅保留极大安全边界，避免正常弧线被误删。所有调用点最终都经 Projectile.Update，避免各处重复判定。
		/// </summary>
		private bool ModIsOffscreen()
		{
			float x = this.mPosX;
			float width = (float)this.mWidth;
			if (x + width < 0f) return true;
			// 右界在 ProjectileInitialize 时缓存一次（关卡内世界宽固定），热路径不再每弹每 tick 查询 Board/ModMapRegistry。
			int rightLimit = this.mModOffscreenRightLimit > 0
				? this.mModOffscreenRightLimit
				: (this.mBoard != null ? this.mBoard.WorldRightPixel : Constants.WIDE_BOARD_WIDTH) + 40;
			if (x > (float)rightLimit) return true;
			float renderY = this.mPosY + this.mPosZ;
			if (this.mMotionType == ProjectileMotion.MOTION_LOBBED)
			{
				// 合法抛物线在屏幕上方（mPosZ 为负）仍会回落；只在远超出画面上下限时兜底销毁。
				return renderY < -1200f || renderY > 900f;
			}
			return renderY < 0f || renderY > (float)Constants.PC_BOARD_HEIGHT;
		}

		
		public void Draw(Graphics g)
		{
			ProjectileDefinition projectileDef = this.GetProjectileDef();
			g.SetDrawMode(Graphics.DrawMode.DRAWMODE_NORMAL);
			Image image = null;
			float num = 1f;
			Lawn.Modding.ModProjectileDefinition modProjDraw = Lawn.Modding.ModContentRegistry.GetProjectileDefinition((int)this.mProjectileType);
			bool modTinted = false;
			bool modArtAcquired = false;
			if (modProjDraw != null)
			{
				if (!string.IsNullOrWhiteSpace(modProjDraw.VisualArtId))
				{
					image = Lawn.Modding.ModArtRegistry.AcquireImageForOwner(modProjDraw.VisualArtId, modProjDraw.OwnerId);
					if (image != null) modArtAcquired = true;
				}
				if (image == null)
				switch (modProjDraw.VisualType)
				{
					case Lawn.Modding.ModEmptyType.Value: image = null; break;
					case 1: image = AtlasResources.IMAGE_PROJECTILESNOWPEA; break;
					case 2: image = AtlasResources.IMAGE_REANIM_CABBAGEPULT_CABBAGE; break;
					case 3: image = AtlasResources.IMAGE_REANIM_MELONPULT_MELON; break;
					case 5: image = AtlasResources.IMAGE_REANIM_WINTERMELON_PROJECTILE; break;
					case 7: image = AtlasResources.IMAGE_PROJECTILE_STAR; break;
					case 8: image = AtlasResources.IMAGE_PROJECTILECACTUS; break;
					case 9: image = AtlasResources.IMAGE_REANIM_ZOMBIE_CATAPULT_BASKETBALL; break;
					case 10: image = AtlasResources.IMAGE_REANIM_CORNPULT_KERNAL; num = 0.95f; break;
					case 12: image = AtlasResources.IMAGE_REANIM_CORNPULT_BUTTER; num = 0.8f; break;
					default: image = AtlasResources.IMAGE_PROJECTILEPEA; break;
				}
				if (modProjDraw.TintR != 255 || modProjDraw.TintG != 255 || modProjDraw.TintB != 255)
				{
					g.SetColorizeImages(true);
					g.SetColor(new SexyColor(modProjDraw.TintR, modProjDraw.TintG, modProjDraw.TintB));
					modTinted = true;
				}
			}
			else if (this.mProjectileType == ProjectileType.PROJECTILE_COBBIG)
			{
				image = AtlasResources.IMAGE_REANIM_COBCANNON_COB;
				num = 0.9f;
			}
			else if (this.mProjectileType == ProjectileType.PROJECTILE_PEA || this.mProjectileType == ProjectileType.PROJECTILE_ZOMBIE_PEA || this.mProjectileType == ProjectileType.PROJECTILE_ZOMBIE_PEA_MIND_CONTROL)
			{
				image = AtlasResources.IMAGE_PROJECTILEPEA;
				if (this.mProjectileType == ProjectileType.PROJECTILE_ZOMBIE_PEA_MIND_CONTROL)
				{
					g.SetColorizeImages(true);
					g.SetColor(GameConstants.ZOMBIE_MINDCONTROLLED_COLOR);
				}
			}
			else if (this.mProjectileType == ProjectileType.PROJECTILE_SNOWPEA)
			{
				image = AtlasResources.IMAGE_PROJECTILESNOWPEA;
			}
			else if (this.mProjectileType == ProjectileType.PROJECTILE_FIREBALL)
			{
				image = null;
			}
			else if (this.mProjectileType == ProjectileType.PROJECTILE_ICEFIRE)
			{
				image = null;
			}
			else if (this.mProjectileType == ProjectileType.PROJECTILE_SPIKE)
			{
				image = AtlasResources.IMAGE_PROJECTILECACTUS;
			}
			else if (this.mProjectileType == ProjectileType.PROJECTILE_STAR)
			{
				image = AtlasResources.IMAGE_PROJECTILE_STAR;
			}
			else if (this.mProjectileType == ProjectileType.PROJECTILE_PUFF)
			{
				image = AtlasResources.IMAGE_PUFFSHROOM_PUFF1;
				num = TodCommon.TodAnimateCurveFloat(0, 30, this.mProjectileAge, 0.3f, 1f, TodCurves.CURVE_LINEAR);
			}
			else if (this.mProjectileType == ProjectileType.PROJECTILE_BASKETBALL)
			{
				image = AtlasResources.IMAGE_REANIM_ZOMBIE_CATAPULT_BASKETBALL;
				num = 1.1f;
			}
			else if (this.mProjectileType == ProjectileType.PROJECTILE_CABBAGE)
			{
				image = AtlasResources.IMAGE_REANIM_CABBAGEPULT_CABBAGE;
				num = 1f;
			}
			else if (this.mProjectileType == ProjectileType.PROJECTILE_KERNEL)
			{
				image = AtlasResources.IMAGE_REANIM_CORNPULT_KERNAL;
				num = 0.95f;
			}
			else if (this.mProjectileType == ProjectileType.PROJECTILE_BUTTER)
			{
				image = AtlasResources.IMAGE_REANIM_CORNPULT_BUTTER;
				num = 0.8f;
			}
			else if (this.mProjectileType == ProjectileType.PROJECTILE_MELON)
			{
				image = AtlasResources.IMAGE_REANIM_MELONPULT_MELON;
				num = 1f;
			}
			else if (this.mProjectileType == ProjectileType.PROJECTILE_WINTERMELON)
			{
				image = AtlasResources.IMAGE_REANIM_WINTERMELON_PROJECTILE;
				num = 1f;
			}
			else
			{
				Debug.ASSERT(false);
			}
			bool mirror = false;
			if (this.mMotionType == ProjectileMotion.MOTION_BEE_BACKWARDS)
			{
				mirror = true;
			}
			if (image != null)
			{
				Debug.ASSERT(projectileDef.mImageRow < image.mNumRows);
				Debug.ASSERT(this.mFrame < image.mNumCols);
				int celWidth = image.GetCelWidth();
				int celHeight = image.GetCelHeight();
				TRect theSrcRect = new TRect(celWidth * this.mFrame, celHeight * projectileDef.mImageRow, celWidth, celHeight);
				if (TodCommon.FloatApproxEqual(this.mRotation, 0f) && TodCommon.FloatApproxEqual(num, 1f))
				{
					g.DrawImageMirror(image, 0, 0, theSrcRect, mirror);
				}
				else
				{
					float num2 = this.mPosX + (float)celWidth * 0.5f;
					float num3 = this.mPosZ + this.mPosY + (float)celHeight * 0.5f;
					SexyTransform2D sexyTransform2D = default(SexyTransform2D);
					TodCommon.TodScaleRotateTransformMatrix(ref sexyTransform2D.mMatrix, num2 * Constants.S + (float)this.mBoard.mX, num3 * Constants.S + (float)this.mBoard.mY, this.mRotation, num, num);
					TodCommon.TodBltMatrix(g, image, sexyTransform2D.mMatrix, ref g.mClipRect, SexyColor.White, g.mDrawMode, theSrcRect);
				}
			}
			if (this.mAttachmentID != null)
			{
				Graphics @new = Graphics.GetNew(g);
				base.MakeParentGraphicsFrame(@new);
				GlobalMembersAttachment.AttachmentDraw(this.mAttachmentID, @new, false, true);
				@new.PrepareForReuse();
			}
			if (modProjDraw != null) Lawn.Modding.ModContentRegistry.DispatchProjectileDraw(this, g, modProjDraw);
			if (this.mProjectileType == ProjectileType.PROJECTILE_ZOMBIE_PEA_MIND_CONTROL)
			{
				g.SetColorizeImages(false);
			}
			if (modTinted)
			{
				g.SetColorizeImages(false);
			}
			if (modArtAcquired && image != null)
			{
				try { Lawn.Modding.ModArtRegistry.ReleaseParticleImage(image); } catch { }
			}
		}

		
		public void DrawShadow(Graphics g)
		{
			int theCelCol = 0;
			float num = 1f;
			float num2 = 1f;
			float num3 = this.mPosX - (float)this.mX;
			float num4 = this.mPosY - (float)this.mY;
			int num5 = this.mBoard.PixelToGridXKeepOnBoard(this.mX, this.mY);
			bool flag = false;
			if (this.mBoard.mGridSquareType[num5, this.mRow] == GridSquareType.GRIDSQUARE_HIGH_GROUND)
			{
				flag = true;
			}
			if (this.mOnHighGround && !flag)
			{
				num4 += (float)Constants.HIGH_GROUND_HEIGHT;
			}
			else if (!this.mOnHighGround && flag)
			{
				num4 += (float)(-(float)Constants.HIGH_GROUND_HEIGHT);
			}
			if (this.mBoard.StageIsNight())
			{
				theCelCol = 1;
			}
			if (this.mProjectileType == ProjectileType.PROJECTILE_PEA || this.mProjectileType == ProjectileType.PROJECTILE_ZOMBIE_PEA || this.mProjectileType == ProjectileType.PROJECTILE_ZOMBIE_PEA_MIND_CONTROL)
			{
				num3 += 3f;
			}
			else if (this.mProjectileType == ProjectileType.PROJECTILE_SNOWPEA)
			{
				num3 += -1f;
				num = 1.3f;
			}
			else if (this.mProjectileType == ProjectileType.PROJECTILE_STAR)
			{
				num3 += 7f;
			}
			else if (this.mProjectileType == ProjectileType.PROJECTILE_CABBAGE || this.mProjectileType == ProjectileType.PROJECTILE_KERNEL || this.mProjectileType == ProjectileType.PROJECTILE_BUTTER || this.mProjectileType == ProjectileType.PROJECTILE_MELON || this.mProjectileType == ProjectileType.PROJECTILE_WINTERMELON)
			{
				num3 += 3f;
				num4 += 10f;
				num = 1.6f;
			}
			else
			{
				if (this.mProjectileType == ProjectileType.PROJECTILE_PUFF)
				{
					return;
				}
				if (this.mProjectileType == ProjectileType.PROJECTILE_COBBIG)
				{
					num = 1f;
					num2 = 3f;
					num3 += 57f;
				}
				else if (this.mProjectileType == ProjectileType.PROJECTILE_FIREBALL || this.mProjectileType == ProjectileType.PROJECTILE_ICEFIRE)
				{
					num = 1.4f;
				}
			}
			if (this.mMotionType == ProjectileMotion.MOTION_LOBBED)
			{
				float num6 = 200f / (TodCommon.ClampFloat(-this.mPosZ, 0f, 200f) + 200f);
				num *= num6;
			}
			TodCommon.TodDrawImageCelScaledF(g, AtlasResources.IMAGE_PEA_SHADOWS, num3 * Constants.S, (this.mShadowY - this.mPosY + num4) * Constants.S, theCelCol, 0, num * num2, num);
		}

		
		public void Die()
		{
			this.mDead = true;
			Lawn.Modding.ModContentRegistry.DispatchProjectileDie(this);
			if (this.mProjectileType == ProjectileType.PROJECTILE_PUFF || this.mProjectileType == ProjectileType.PROJECTILE_SNOWPEA)
			{
				GlobalMembersAttachment.AttachmentCrossFade(this.mAttachmentID, "FadeOut");
				GlobalMembersAttachment.AttachmentDetach(ref this.mAttachmentID);
				return;
			}
			GlobalMembersAttachment.AttachmentDie(ref this.mAttachmentID);
		}

		
		private void ModStickyReset()
		{
			this.mModStickyActive = false;
			this.mModStickyInitialized = false;
			this.mModStickyBudgetUsed = 0;
			this.mModStickyTargetsHit = 0;
			this.mModStickyPerTick = 0;
			this.mModStickyTotal = 64;
			this.mModStickyMaxTargets = 1;
			this.mModStickyRetarget = false;
		}

		private void ModStickySnapToTarget(Zombie theZombie)
		{
			if (theZombie == null) return;
			this.mPosX = theZombie.mX + 40f;
			this.mPosY = theZombie.mY + 30f;
			this.mPosZ = 0f;
			this.mShadowY = this.mPosY + 67f;
			this.mRow = theZombie.mRow;
			this.mVelX = 0f;
			this.mVelY = 0f;
		}

		/// <summary>帧伤命中：把弹体附着到目标并每 tick 扣血；返回 true 表示已接管本次命中（不再走原版 DoImpact）。</summary>
		private bool ModStickyTryHit(Zombie theZombie)
		{
			if (!Lawn.Modding.ModProjectileTuningRegistry.HasAny) return false;
			int perTick, total, maxTargets;
			bool retarget;
			if (!Lawn.Modding.ModProjectileTuningRegistry.TryGetFrameDamage((int)this.mProjectileType, (int)this.mMotionType, out perTick, out total, out maxTargets, out retarget)) return false;
			if (!this.mModStickyInitialized)
			{
				this.mModStickyInitialized = true;
				this.mModStickyPerTick = perTick;
				this.mModStickyTotal = total;
				this.mModStickyMaxTargets = maxTargets;
				this.mModStickyRetarget = retarget;
			}
			if (this.mModStickyBudgetUsed >= this.mModStickyTotal || this.mModStickyTargetsHit >= this.mModStickyMaxTargets)
			{
				// 预算耗尽/目标数达上限后不再附着/造成伤害，但弹体继续飞行，仅在超出屏幕时销毁。
				return true;
			}
			this.mTargetZombieID = theZombie;
			this.mModStickyActive = true;
			this.mModStickyTargetsHit++;
			this.ModStickySnapToTarget(theZombie);
			Lawn.Modding.ModProjectileTuningRegistry.ApplyEffects((int)this.mProjectileType, (int)this.mMotionType, theZombie, this);
			return true;
		}

		private Zombie ModStickyFindNextTarget(Zombie theCurrent)
		{
			if (this.mBoard == null) return null;
			Zombie best = null;
			float bestDistance = float.MaxValue;
			for (int i = 0; i < this.mBoard.mZombies.Count; i++)
			{
				Zombie candidate = this.mBoard.mZombies[i];
				if (candidate == null || candidate == theCurrent || candidate.mDead || candidate.IsDeadOrDying() || candidate.mMindControlled) continue;
				if (!candidate.EffectedByDamage((uint)this.mDamageRangeFlags)) continue;
				float dx = candidate.mX - this.mPosX;
				float dy = candidate.mY - this.mPosY;
				float dist = dx * dx + dy * dy;
				if (dist < bestDistance)
				{
					bestDistance = dist;
					best = candidate;
				}
			}
			return best;
		}

		/// <summary>帧伤每 tick 更新：附着期间持续 1/帧伤害；预算耗尽/目标死亡后仅解除附着并继续飞行，不在此处销毁（越界才消失）。</summary>
		private void ModStickyUpdate()
		{
			Zombie z = this.mBoard != null ? this.mBoard.ZombieTryToGet(this.mTargetZombieID) : null;
			bool alive = z != null && !z.mDead && !z.IsDeadOrDying();
			if (alive)
			{
				this.ModStickySnapToTarget(z);
				if (this.mModStickyBudgetUsed < this.mModStickyTotal)
				{
					int tickDamage = Math.Min(this.mModStickyPerTick, this.mModStickyTotal - this.mModStickyBudgetUsed);
					uint flags = this.GetDamageFlags(z);
					Lawn.Modding.ModZombieDamageApi.Damage(z, tickDamage, Lawn.Modding.ModZombieDamageKind.Projectile, this, flags);
					this.mModStickyBudgetUsed += tickDamage;
				}
				alive = !z.mDead && !z.IsDeadOrDying();
				if (alive && this.mModStickyBudgetUsed < this.mModStickyTotal) return;
			}
			this.mModStickyActive = false;
			bool budgetExhausted = this.mModStickyBudgetUsed >= this.mModStickyTotal;
			bool targetsExhausted = this.mModStickyTargetsHit >= this.mModStickyMaxTargets;
			if (alive || budgetExhausted || targetsExhausted)
			{
				// 目标仍存活但预算已耗尽，或目标数达上限/预算耗尽后目标死亡：解除附着，保持直行飞出屏幕。
				this.mTargetZombieID = null;
				this.mMotionType = ProjectileMotion.MOTION_STRAIGHT;
				this.mVelX = 3.33f;
				this.mVelY = 0f;
				return;
			}
			if (!this.mModStickyRetarget)
			{
				// 仙人掌：目标提前死亡且预算/目标数未耗尽时保持直行，由正常碰撞继续穿透。
				this.mTargetZombieID = null;
				this.mMotionType = ProjectileMotion.MOTION_STRAIGHT;
				this.mVelX = 3.33f;
				this.mVelY = 0f;
				return;
			}
			Zombie next = this.ModStickyFindNextTarget(z);
			if (next == null)
			{
				// 没有下一个目标时不再强制销毁，保持直行飞出屏幕。
				this.mTargetZombieID = null;
				this.mMotionType = ProjectileMotion.MOTION_STRAIGHT;
				this.mVelX = 3.33f;
				this.mVelY = 0f;
				return;
			}
			// 香蒲：穿透后重新追踪下一个目标，飞抵后再次附着并消耗剩余预算。
			this.mTargetZombieID = next;
			this.mMotionType = ProjectileMotion.MOTION_HOMING;
			this.mVelX = 2f;
			this.mVelY = 0f;
		}

		public void DoImpact(Zombie theZombie)
		{
			if (theZombie != null && Lawn.Modding.ModContentRegistry.IsDuplicatePierceHit(this, theZombie))
			{
				return;
			}
			if (theZombie != null && this.ModStickyTryHit(theZombie))
			{
				return;
			}
			Lawn.Modding.ModProjectileDefinition modImpactDef = Lawn.Modding.ModContentRegistry.GetProjectileDefinition((int)this.mProjectileType);
			if (modImpactDef == null || modImpactDef.VisualType != Lawn.Modding.ModEmptyType.Value) this.PlayImpactSound(theZombie);
			if (this.IsSplashDamage(theZombie))
			{
				if (this.mProjectileType == ProjectileType.PROJECTILE_FIREBALL && theZombie != null)
				{
					theZombie.RemoveColdEffects();
				}
				this.DoSplashDamage(theZombie);
			}
			else if (theZombie != null)
			{
				ProjectileDefinition projectileDef = this.GetProjectileDef();
				uint damageFlags = this.GetDamageFlags(theZombie);
				int mDamage = Lawn.Modding.ModProjectileTuningRegistry.GetEffectiveDamage((int)this.mProjectileType, (int)this.mMotionType, projectileDef.mDamage);
				Lawn.Modding.ModContentRegistry.DispatchProjectileImpact(this, theZombie, ref mDamage);
				ProjectileType projectileType = this.mProjectileType;
				Lawn.Modding.ModZombieDamageApi.Damage(theZombie, mDamage, Lawn.Modding.ModZombieDamageKind.Projectile, this, damageFlags);
				if (!theZombie.mDead && !theZombie.IsDeadOrDying())
					Lawn.Modding.ModProjectileTuningRegistry.ApplyEffects((int)this.mProjectileType, (int)this.mMotionType, theZombie, this);
			}
			if (modImpactDef != null)
			{
				if (modImpactDef.StatusEffectId != null && theZombie != null && !theZombie.mDead)
				{
					Lawn.Modding.ModStatusRegistry.ApplyStatus(theZombie, modImpactDef.StatusEffectId, modImpactDef.StatusDurationTicks, 1, this);
				}
				// 只有植物阵营自定义子弹的僵尸命中有溅射；FromZombie 冰弹/西瓜的植物溅射在 ApplyCustomZombiePlantHitEffects 处理，
				// 对空射击落到地面时绝不能再波及僵尸或残留伤害。
				if (modImpactDef.SplashRadius > 0f && !modImpactDef.FromZombie && this.mBoard != null && this.mBoard.mZombies != null)
				{
					int splashDamage = modImpactDef.SplashDamage > 0 ? modImpactDef.SplashDamage : Math.Max(1, modImpactDef.Damage / 2);
					for (int si = 0; si < this.mBoard.mZombies.Count; si++)
					{
						Zombie other = this.mBoard.mZombies[si];
						if (other == null || ReferenceEquals(other, theZombie) || other.mDead) continue;
						if (Math.Abs(other.mPosX - this.mPosX) > modImpactDef.SplashRadius) continue;
						if (Math.Abs(other.mPosY - this.mPosY) > 140f) continue;
						Lawn.Modding.ModZombieDamageApi.Damage(other, splashDamage, Lawn.Modding.ModZombieDamageKind.Projectile, this, this.GetDamageFlags(other));
						if (modImpactDef.StatusEffectId != null && !other.mDead) Lawn.Modding.ModStatusRegistry.ApplyStatus(other, modImpactDef.StatusEffectId, modImpactDef.StatusDurationTicks, 1, this);
					}
				}
			}
			int aRenderOrder = this.mRenderOrder + 1;
			float num = this.mPosX - this.mVelX;
			float num2 = this.mPosY + this.mPosZ - this.mVelY - this.mVelZ;
			ParticleEffect particleEffect = ParticleEffect.PARTICLE_NONE;
			float num3 = this.mPosX + 12f;
			float num4 = this.mPosY + 12f;
			if (this.mProjectileType == ProjectileType.PROJECTILE_MELON)
			{
				this.mApp.AddTodParticle(num + 30f, num2 + 30f, aRenderOrder, ParticleEffect.PARTICLE_MELONSPLASH);
			}
			else if (this.mProjectileType == ProjectileType.PROJECTILE_WINTERMELON)
			{
				this.mApp.AddTodParticle(num + 30f, num2 + 30f, aRenderOrder, ParticleEffect.PARTICLE_WINTERMELON);
			}
			else if (this.mProjectileType == ProjectileType.PROJECTILE_COBBIG)
			{
				int aRenderOrder2 = Board.MakeRenderOrder(RenderLayer.RENDER_LAYER_GROUND, this.mCobTargetRow, 2);
				this.mApp.AddTodParticle(this.mPosX + 80f, this.mPosY + 40f, aRenderOrder2, ParticleEffect.PARTICLE_BLASTMARK);
				this.mApp.AddTodParticle(this.mPosX + 80f, this.mPosY + 40f, aRenderOrder, ParticleEffect.PARTICLE_POPCORNSPLASH);
				this.mApp.PlaySample(Resources.SOUND_DOOMSHROOM);
				this.mBoard.ShakeBoard(3, -4);
				this.mApp.Vibrate();
			}
			else if (this.mProjectileType == ProjectileType.PROJECTILE_PEA || this.mProjectileType == ProjectileType.PROJECTILE_ZOMBIE_PEA_MIND_CONTROL)
			{
				num3 -= 15f;
				particleEffect = ParticleEffect.PARTICLE_PEA_SPLAT;
			}
			else if (this.mProjectileType == ProjectileType.PROJECTILE_SNOWPEA)
			{
				num3 -= 15f;
				particleEffect = ParticleEffect.PARTICLE_SNOWPEA_SPLAT;
			}
			else if (this.mProjectileType == ProjectileType.PROJECTILE_ICEFIRE)
			{
				num3 -= 15f;
				particleEffect = ParticleEffect.PARTICLE_SNOWPEA_SPLAT;
			}
			else if (this.mProjectileType == ProjectileType.PROJECTILE_FIREBALL)
			{
				if (this.IsSplashDamage(theZombie))
				{
					Reanimation reanimation = this.mApp.AddReanimation(this.mPosX + 38f, this.mPosY - 20f, aRenderOrder, ReanimationType.REANIM_JALAPENO_FIRE);
					reanimation.mAnimTime = 0.25f;
					reanimation.mAnimRate = 24f;
					reanimation.OverrideScale(0.7f, 0.4f);
				}
			}
			else if (this.mProjectileType == ProjectileType.PROJECTILE_STAR)
			{
				particleEffect = ParticleEffect.PARTICLE_STAR_SPLAT;
			}
			else if (this.mProjectileType == ProjectileType.PROJECTILE_PUFF)
			{
				num3 -= 20f;
				particleEffect = ParticleEffect.PARTICLE_PUFF_SPLAT;
			}
			else if (this.mProjectileType == ProjectileType.PROJECTILE_CABBAGE)
			{
				num3 = num - 38f;
				num4 = num2 + 23f;
				particleEffect = ParticleEffect.PARTICLE_CABBAGE_SPLAT;
			}
			else if (this.mProjectileType == ProjectileType.PROJECTILE_BUTTER)
			{
				num3 = num - 20f;
				num4 = num2 + 63f;
				particleEffect = ParticleEffect.PARTICLE_BUTTER_SPLAT;
				if (theZombie != null)
				{
					// MOD 黄油命中效果改造：默认复用原版僵尸冰冻镜像状态（冰冻定身 + 附带减速），
					// 可自定义冻结状态、追加纯减速与任意状态；无改造时沿用原版黄油眩晕。
					Lawn.Modding.ModKernelPultConfig kernelPultConfig;
					if (Lawn.Modding.ModKernelPultRegistry.HasAny && Lawn.Modding.ModKernelPultRegistry.TryGetConfig(out kernelPultConfig))
					{
						string freezeStatusId = string.IsNullOrEmpty(kernelPultConfig.FreezeStatusId)
							? Lawn.Modding.ModStatusRegistry.ZombieFreezeStatusId
							: kernelPultConfig.FreezeStatusId;
						Lawn.Modding.ModStatusRegistry.ApplyStatus(theZombie, freezeStatusId, kernelPultConfig.FreezeTicks, 1, this);
						if (kernelPultConfig.SlowTicks > 0) theZombie.ApplyChill(kernelPultConfig.SlowTicks);
						if (!string.IsNullOrEmpty(kernelPultConfig.StatusEffectId))
							Lawn.Modding.ModStatusRegistry.ApplyStatus(theZombie, kernelPultConfig.StatusEffectId, kernelPultConfig.StatusDurationTicks ?? -1, 1, this);
					}
					else
					{
						theZombie.ApplyButter();
					}
				}
			}
			else if (Lawn.Modding.ModContentRegistry.IsCustomProjectile((int)this.mProjectileType))
			{
				Lawn.Modding.ModProjectileDefinition modProjHit = Lawn.Modding.ModContentRegistry.GetProjectileDefinition((int)this.mProjectileType);
				num3 -= 15f;
				if (modProjHit == null || modProjHit.VisualType != Lawn.Modding.ModEmptyType.Value) particleEffect = modProjHit != null && modProjHit.Chill ? ParticleEffect.PARTICLE_SNOWPEA_SPLAT : ParticleEffect.PARTICLE_PEA_SPLAT;
			}
			if (particleEffect != ParticleEffect.PARTICLE_NONE)
			{
				if (theZombie != null)
				{
					float num5 = num3 + 52f - (float)theZombie.mX;
					float num6 = num4 - (float)theZombie.mY;
					if (theZombie.mZombiePhase == ZombiePhase.PHASE_SNORKEL_WALKING_IN_POOL || theZombie.mZombiePhase == ZombiePhase.PHASE_DOLPHIN_WALKING_IN_POOL)
					{
						num6 += 60f;
					}
					if (this.mMotionType == ProjectileMotion.MOTION_BACKWARDS)
					{
						num5 -= 80f;
					}
					else if (this.mPosX > (float)(theZombie.mX + 40) && this.mMotionType != ProjectileMotion.MOTION_LOBBED)
					{
						num5 -= 60f;
					}
					num6 = TodCommon.ClampFloat(num6, 20f, 100f);
					theZombie.AddAttachedParticle((int)num5, (int)num6, particleEffect);
				}
			else
			{
				this.mApp.AddTodParticle(num3, num4, aRenderOrder, particleEffect);
			}
			}
			Lawn.Modding.ModLevelEventApi.RaiseProjectile(this.mBoard, this, theZombie, Lawn.Modding.ModLevelEventKind.ProjectileHit);
			if (theZombie != null && Lawn.Modding.ModContentRegistry.ShouldProjectilePierce(this, theZombie))
			{
				return;
			}
			this.Die();
		}

		
		public void UpdateMotion()
		{
			if (this.mModStickyActive)
			{
				this.ModStickyUpdate();
				return;
			}
			if (this.mAnimTicksPerFrame > 0)
			{
				this.mAnimCounter = (this.mAnimCounter + 1) % (this.mNumFrames * this.mAnimTicksPerFrame);
				this.mFrame = this.mAnimCounter / this.mAnimTicksPerFrame;
			}
			Lawn.Modding.ModProjectileDefinition modTrajectoryDef = Lawn.Modding.ModContentRegistry.IsCustomProjectile((int)this.mProjectileType) ? Lawn.Modding.ModContentRegistry.GetProjectileDefinition((int)this.mProjectileType) : null;
			if (Lawn.Modding.ModContentRegistry.HasCustomProjectileTrajectory(modTrajectoryDef))
			{
				// 自定义轨迹回调已在 DispatchProjectileTrajectoryUpdate 中写入 X/Y/Z；这里只提交像素坐标并走原版命中/越界检测，不再叠加原生位移。
				this.mX = (int)this.mPosX;
				this.mY = (int)(this.mPosY + this.mPosZ);
				this.CheckForCollision();
				return;
			}
			int mRow = this.mRow;
			float posYBasedOnRow = this.mBoard.GetPosYBasedOnRow(this.mPosX, this.mRow);
			if (this.mMotionType == ProjectileMotion.MOTION_LOBBED)
			{
				this.UpdateLobMotion();
			}
			else
			{
				this.UpdateNormalMotion();
			}
			// 方案 B：把命中/高地/坡度判定统一放到本帧坐标提交之后；
			// 原生 UpdateNormalMotion 不再提前用上一帧 mShadowY 判一次。
			float posYBasedOnRow2 = this.mBoard.GetPosYBasedOnRow(this.mPosX, mRow);
			float num = posYBasedOnRow2 - posYBasedOnRow;
			if (this.mProjectileType == ProjectileType.PROJECTILE_COBBIG)
			{
				num = 0f;
			}
			if (this.mMotionType == ProjectileMotion.MOTION_FLOAT_OVER)
			{
				this.mPosY += num;
			}
			if (this.mMotionType == ProjectileMotion.MOTION_LOBBED)
			{
				this.mPosY += num;
				this.mPosZ -= num;
			}
			// 直射子弹（植物/僵尸/自定义）沿下坡自动下降：地形下降（地面 Y 增大）时跟随地面，保持离地高度；
			// 上坡时不抬升，继续水平飞行并由坡度碰撞判定（沿用屋顶设定）在碰到坡度时消失。
			float straightSlopeDelta = ModProjectileSlopeRules.ComputeFollowDelta(this.mMotionType, num);
			if (straightSlopeDelta != 0f)
			{
				this.mPosY += straightSlopeDelta;
			}
			this.mShadowY += num;
			this.mX = (int)this.mPosX;
			this.mY = (int)(this.mPosY + this.mPosZ);
			if (this.mMotionType != ProjectileMotion.MOTION_LOBBED)
			{
				this.CheckForCollision();
				if (this.mDead) return;
				this.CheckForHighGround();
				if (this.mDead) return;
			}
			if (ModProjectileSlopeRules.ShouldHitSlope(this.mMotionType, this.mProjectileType, this.mShadowY - this.mPosY, Lawn.Modding.ModMapSlopeApi.HasSlope(this.mBoard), num))
			{
				this.DoImpact(null);
				return;
			}
		}

		
		/// <summary>自定义子弹是否声明忽略发射行标记：true 时所有僵尸命中均只看当前坐标矩形重叠。</summary>
		private bool IgnoresZombieRowForCollision()
		{
			// 行忽略是每一枚子弹对象的参数；自定义定义的同名字段只在初始化时作为该对象的默认值写入。
			if (this.mIgnoreZombieRowCollision) return true;
			if (!Lawn.Modding.ModProjectileTuningRegistry.HasAny) return false;
			int modLifetime;
			bool modIgnoreRow;
			int modAddFlags;
			return Lawn.Modding.ModProjectileTuningRegistry.TryGetExtraBehavior((int)this.mProjectileType, (int)this.mMotionType, out modLifetime, out modIgnoreRow, out modAddFlags)
				&& modIgnoreRow;
		}

		
		private Zombie FindCollisionMindControlledTarget()
		{
			// 仅当全部僵尸经正式 AddToZombieList 登记时才信任“从未出现被魅惑僵尸”提示；
			// 夹具/自检直接 mZombies.Add 时继续走原全表扫描。
			if (!this.mBoard.mEverHadMindControlledZombie && this.mBoard.mZombieRowIndexedCount == this.mBoard.mZombies.Count)
			{
				return null;
			}
			TRect projectileRect = this.GetProjectileRect();
			bool ignoreRow = this.IgnoresZombieRowForCollision();
			List<Zombie> rowCandidates;
			if (!ignoreRow && this.mRow >= 0 && this.mRow <= 7 &&
				this.mBoard.TryGetTrustedZombieRow(this.mRow, out rowCandidates) && rowCandidates != null &&
				rowCandidates.Count * 2 < this.mBoard.mZombies.Count)
			{
				// 原实现的条件是 (zombie != null || mX > num)，实际返回主表顺序最后一个重叠者。
				// 行列表按绘制顺序排列，故用插入序号取最大者还原主表顺序。
				Zombie best = null;
				int bestSequence = int.MinValue;
				for (int i = 0; i < rowCandidates.Count; i++)
				{
					Zombie candidate = rowCandidates[i];
					if (candidate == null || candidate.mDead || !candidate.mMindControlled || candidate.mRow != this.mRow) continue;
					if (GameConstants.GetRectOverlap(projectileRect, candidate.GetZombieRect()) < 0) continue;
					int sequence = candidate.mZombieSpawnSequence;
					if (best == null || sequence > bestSequence)
					{
						best = candidate;
						bestSequence = sequence;
					}
				}
				return best;
			}
			Zombie zombie = null;
			int num = 0;
			for (int i = 0; i < this.mBoard.mZombies.Count; i++)
			{
				Zombie zombie2 = this.mBoard.mZombies[i];
				if (!zombie2.mDead && (ignoreRow || zombie2.mRow - this.mRow == 0) && zombie2.mMindControlled)
				{
					TRect zombieRect = zombie2.GetZombieRect();
					int rectOverlap = GameConstants.GetRectOverlap(projectileRect, zombieRect);
					if (rectOverlap >= 0 && (zombie != null || zombie2.mX > num))
					{
						zombie = zombie2;
						num = zombie2.mX;
					}
				}
			}
			return zombie;
		}

		
		public void CheckForCollision()
		{
			if (this.mMotionType == ProjectileMotion.MOTION_PUFF && this.mProjectileAge >= 75)
			{
				this.Die();
				return;
			}
			// 植物阵营飞行子弹先检查倒戈到僵尸阵营的原生魅惑植物；命中则消耗子弹并按其原生伤害/附加效果结算。
			if (Lawn.Modding.ModGridItemApi.TryBlockProjectile(this.mBoard, this)) return;
			// 植物阵营直射子弹命中显式配置为敌方且可破坏的 GridItem/ModGridItem（按原弹种伤害与溅射；状态效果不施加于物品）。
			if (PlantGridItemCombat.TryHitStraight(this)) return;
			if (PlantCharmSystem.TryHitCharmedPlant(this)) return;
			// 倒戈植物发射的植物外观系子弹（豌豆/寒冰/孢子/刺/杨桃）反向检查普通植物；原版僵尸弹仍走下面的僵尸弹分支。
			if (PlantCharmSystem.TryHitNormalPlantByHostileProjectile(this)) return;
			if (this.mFromCharmedPlant && this.mProjectileType != ProjectileType.PROJECTILE_ZOMBIE_PEA) return; // 倒戈子弹绝不命中僵尸/倒戈植物，只等命中普通植物
			Zombie zombie;
			if (this.mMotionType == ProjectileMotion.MOTION_HOMING)
			{
				zombie = this.mBoard.ZombieTryToGet(this.mTargetZombieID);
				if (zombie != null && zombie.EffectedByDamage((uint)this.mDamageRangeFlags))
				{
					TRect projectileRect = this.GetProjectileRect();
					TRect zombieRect = zombie.GetZombieRect();
					int rectOverlap = GameConstants.GetRectOverlap(projectileRect, zombieRect);
					if (rectOverlap >= 0 && this.mPosY > (float)zombieRect.mY && this.mPosY < (float)(zombieRect.mY + zombieRect.mHeight))
					{
						this.DoImpact(zombie);
					}
				}
				return;
			}
			if ((this.mProjectileType == ProjectileType.PROJECTILE_PEA || this.mProjectileType == ProjectileType.PROJECTILE_STAR) && this.mShadowY - this.mPosY > 90f)
			{
				return;
			}
			if (this.mMotionType == ProjectileMotion.MOTION_FLOAT_OVER)
			{
				return;
			}
			if (this.mProjectileType == ProjectileType.PROJECTILE_ZOMBIE_PEA)
			{
				Plant plant = this.FindCollisionTargetPlant();
				if (plant != null)
				{
					ProjectileDefinition projectileDef = this.GetProjectileDef();
					Lawn.Modding.ModPlantDamageApi.Apply(plant, projectileDef.mDamage, Lawn.Modding.ModPlantDamageKind.Projectile, this, (uint)this.mDamageRangeFlags);
					if (this.mCharmedEffect == 1) Lawn.Modding.ModStatusRegistry.ApplyPlantChill(plant, 300, 0.5f, this);
					else if (this.mCharmedEffect == 2) Lawn.Modding.ModStatusRegistry.ApplyPlantButter(plant, 400, this);
					plant.mEatenFlashCountdown = Math.Max(plant.mEatenFlashCountdown, 25);
					this.mApp.PlayFoley(FoleyType.FOLEY_SPLAT);
					this.mApp.AddTodParticle(this.mPosX - 3f, this.mPosY + 17f, this.mRenderOrder + 1, ParticleEffect.PARTICLE_PEA_SPLAT);
					this.Die();
				}
				Zombie zombie2 = this.mFromCharmedPlant ? null : this.FindCollisionMindControlledTarget();
				if (zombie2 != null)
				{
					if (zombie2.mOnHighGround && this.CantHitHighGround())
					{
						return;
					}
					this.DoImpact(zombie2);
				}
				return;
			}
			Lawn.Modding.ModProjectileDefinition modProjZombie = Lawn.Modding.ModContentRegistry.GetProjectileDefinition((int)this.mProjectileType);
			if (modProjZombie != null && modProjZombie.FromZombie)
			{
				Plant plantTarget = this.FindCollisionTargetPlant();
				if (plantTarget != null)
				{
					ProjectileDefinition modProjDefZ = this.GetProjectileDef();
					int modProjDamage = modProjDefZ.mDamage;
					Lawn.Modding.ModContentRegistry.DispatchProjectilePlantHit(this, plantTarget, ref modProjDamage);
					int modPlantDealt = Lawn.Modding.ModPlantDamageApi.Apply(plantTarget, modProjDamage, Lawn.Modding.ModPlantDamageKind.Projectile, this, (uint)this.mDamageRangeFlags);
					if (modPlantDealt > 0) Lawn.Modding.ModContentRegistry.NotifyZombieBulletHit(modPlantDealt, plantTarget.mPlantHealth);
					this.ApplyCustomZombiePlantHitEffects(modProjZombie, plantTarget);
					plantTarget.mEatenFlashCountdown = Math.Max(plantTarget.mEatenFlashCountdown, 25);
					this.Die();
				}
				return;
			}
			zombie = this.FindCollisionTarget();
			if (zombie != null)
			{
				if (zombie.mOnHighGround && this.CantHitHighGround())
				{
					return;
				}
				this.DoImpact(zombie);
			}
		}

		
		public Zombie FindCollisionTarget()
		{
			if (this.PeaAboutToHitTorchwood()) return null;
			TRect projectileRect = this.GetProjectileRect();
			bool ignoreRow = this.IgnoresZombieRowForCollision();
			bool skipDigger = this.mProjectileType == ProjectileType.PROJECTILE_STAR && this.mProjectileAge < 25 && !(this.mVelX < 0f);
			// 普通直射/落点弹只可能命中本行普通僵尸或任意行 Boss。Board 的普通行列表与主表同步时按本行扫描，
			// 并用主表插入序号处理同 X 并列，保持与原全表扫描完全相同的目标与并列优先规则（不依赖绘制排序）。
			// 本行占比过半（例如刻意全挤一行）时直接走原全表路径，避免多一层并列比较拖慢最坏形态。
			List<Zombie> rowCandidates = null;
			if (!ignoreRow && this.mRow >= 0 && this.mRow <= 7 && this.mBoard.TryGetTrustedZombieRow(this.mRow, out rowCandidates) && rowCandidates != null
				&& rowCandidates.Count * 2 < this.mBoard.mZombies.Count)
				return this.FindCollisionTargetInRow(projectileRect, skipDigger, rowCandidates);
			return this.FindCollisionTargetFullScan(projectileRect, ignoreRow, skipDigger);
		}

		private Zombie FindCollisionTargetInRow(TRect projectileRect, bool skipDigger, List<Zombie> rowCandidates)
		{
			Zombie target = null;
			int bestX = 0;
			int bestSpawnSequence = 0;
			int count = rowCandidates.Count;
			for (int i = 0; i < count; i++)
			{
				Zombie candidate = rowCandidates[i];
				if (candidate.mRow != this.mRow && candidate.mZombieType != ZombieType.ZOMBIE_BOSS) continue;
				if (candidate.mDead) continue;
				if (target != null)
				{
					int candidateX = candidate.mX;
					if (candidateX > bestX) continue;
					int candidateSequence = candidate.mZombieSpawnSequence;
					if (candidateX == bestX && candidateSequence >= bestSpawnSequence) continue;
				}
				if (candidate.mZombiePhase == ZombiePhase.PHASE_SNORKEL_WALKING_IN_POOL && !(this.mPosZ > 45f)) continue;
				if (skipDigger && candidate.mZombieType == ZombieType.ZOMBIE_DIGGER) continue;

				// 已缓存的命中框可先排除不相交的目标。首次求框时仍先检查伤害条件。
				bool cached = candidate.cachedZombieRectUpToDate;
				if (cached && GameConstants.GetRectOverlap(projectileRect, candidate.GetZombieRect()) < 0) continue;
				if (!candidate.EffectedByDamage((uint)this.mDamageRangeFlags)) continue;
				if (!cached && GameConstants.GetRectOverlap(projectileRect, candidate.GetZombieRect()) < 0) continue;
				target = candidate;
				bestX = candidate.mX;
				bestSpawnSequence = candidate.mZombieSpawnSequence;
			}
			return target;
		}

		// 保留原方法体作为独立回退路径：忽略行自定义弹、越界行、极端单行集中、以及未登记行列表的测试夹具均不受新增逻辑影响。
		[System.Runtime.CompilerServices.MethodImpl(System.Runtime.CompilerServices.MethodImplOptions.NoInlining)]
		private Zombie FindCollisionTargetFullScan(TRect projectileRect, bool ignoreRow, bool skipDigger)
		{
			Zombie target = null;
			int bestX = 0;
			var zombies = this.mBoard.mZombies;
			// 沿用主列表的生成顺序，同 X 保留首个命中。行列表会按绘制位置重排。
			int count = zombies.Count;
			for (int i = 0; i < count; i++)
			{
				Zombie candidate = zombies[i];
				if (!ignoreRow && candidate.mRow != this.mRow && candidate.mZombieType != ZombieType.ZOMBIE_BOSS) continue;
				if (candidate.mDead || (target != null && candidate.mX >= bestX)) continue;
				if (candidate.mZombiePhase == ZombiePhase.PHASE_SNORKEL_WALKING_IN_POOL && !(this.mPosZ > 45f)) continue;
				if (skipDigger && candidate.mZombieType == ZombieType.ZOMBIE_DIGGER) continue;

				bool cached = candidate.cachedZombieRectUpToDate;
				if (cached && GameConstants.GetRectOverlap(projectileRect, candidate.GetZombieRect()) < 0) continue;
				if (!candidate.EffectedByDamage((uint)this.mDamageRangeFlags)) continue;
				if (!cached && GameConstants.GetRectOverlap(projectileRect, candidate.GetZombieRect()) < 0) continue;
				target = candidate;
				bestX = candidate.mX;
			}
			return target;
		}

		
		public void UpdateLobMotion()
		{
			if (this.mProjectileType == ProjectileType.PROJECTILE_COBBIG && this.mPosZ < -700f)
			{
				this.mVelZ = 8f;
				this.mPosX = this.mCobTargetX;
				this.mRow = this.mCobTargetRow;
				int theGridX = this.mBoard.PixelToGridXKeepOnBoard((int)this.mCobTargetX, 0);
				this.mPosY = (float)this.mBoard.GridToPixelY(theGridX, this.mCobTargetRow);
				this.mShadowY = this.mPosY + 67f;
				this.mRotation = -1.5707964f;
			}
			this.mVelZ += this.mAccZ; //3f * 
			if (this.mApp.mGameMode == GameMode.GAMEMODE_CHALLENGE_HIGH_GRAVITY)
			{
				this.mVelZ += this.mAccZ; //3f *
			}
			this.mPosX += this.mVelX;//3f * 
			this.mPosY += this.mVelY;//3f * 
			this.mPosZ += this.mVelZ;//3f * 
			// 方案 B：碰撞矩形（GetProjectileRect）读取 mX/mY；在本帧位移完成后立即提交，
			// 避免 FindCollisionTargetPlant / FindCollisionTarget 始终落后一帧造成半空错位命中。
			this.mX = (int)this.mPosX;
			this.mY = (int)(this.mPosY + this.mPosZ);
			bool flag = this.mVelZ < 0f;
			Lawn.Modding.ModProjectileDefinition customRisingLob = Lawn.Modding.ModContentRegistry.IsCustomProjectile((int)this.mProjectileType) ? Lawn.Modding.ModContentRegistry.GetProjectileDefinition((int)this.mProjectileType) : null;
			bool customLobRising = customRisingLob != null && customRisingLob.Lobbed;
			if (flag && (this.mProjectileType == ProjectileType.PROJECTILE_BASKETBALL || this.mProjectileType == ProjectileType.PROJECTILE_COBBIG || customLobRising))
			{
				return;
			}
			// 方案 B：保留 mPosZ -= num 的坡度耦合，但把落地/补命中阈值对齐到当前帧离地高度。
			// mPosZ 以发射点 mPosY 为基准，僵尸投手从头部高处发射（mShadowY - mPosY 远大于平地基线 67）
			// 时会在半空提前满足 mPosZ <= landing 而跳过碰撞检测；折算成相对影子地面线的高度后，
			// 平地（mShadowY - mPosY == 67）与原版完全等价，斜坡/高发射点自动按坡面高度对齐。
			float groundRelativeZ = ModProjectileSlopeRules.ComputeGroundRelativeZ(this.mPosZ, this.mShadowY - this.mPosY);
			if (this.mProjectileAge > 20)
			{
				if (flag)
				{
					return;
				}
				float num = 0f;
				if (this.mProjectileType == ProjectileType.PROJECTILE_BUTTER)
				{
					num = -32f;
				}
				else if (this.mProjectileType == ProjectileType.PROJECTILE_BASKETBALL)
				{
					num = 60f;
				}
				else if (this.mProjectileType == ProjectileType.PROJECTILE_MELON || this.mProjectileType == ProjectileType.PROJECTILE_WINTERMELON)
				{
					num = -35f;
				}
				else if (this.mProjectileType == ProjectileType.PROJECTILE_CABBAGE || this.mProjectileType == ProjectileType.PROJECTILE_KERNEL)
				{
					num = -30f;
				}
				else if (this.mProjectileType == ProjectileType.PROJECTILE_COBBIG)
				{
					num = -60f;
				}
				else if (Lawn.Modding.ModContentRegistry.IsCustomProjectile((int)this.mProjectileType))
				{
					Lawn.Modding.ModProjectileDefinition customLobDef = Lawn.Modding.ModContentRegistry.GetProjectileDefinition((int)this.mProjectileType);
					if (customLobDef != null && customLobDef.Lobbed)
					{
						float landing = customLobDef.LobLandingHeight;
						if (float.IsNaN(landing) || float.IsInfinity(landing)) landing = -25f;
						num = landing;
					}
				}
				if (this.mBoard.mPlantRow[this.mRow] == PlantRowType.PLANTROW_POOL)
				{
					num += 40f;
				}
				if (groundRelativeZ <= num)
				{
					return;
				}
			}
			// 抛物线弹药进入落点判定前同样可被自定义格位障碍（土壁等）拦截；回调负责扣耐久并消耗弹药。
			if (Lawn.Modding.ModGridItemApi.TryBlockProjectile(this.mBoard, this)) return;
			// 敌方战斗格位物品：原版投手在无僵尸目标时以真实抛物线命中它，结算主伤害与火球/西瓜溅射。
			if (PlantGridItemCombat.TryHitLob(this)) return;
			Plant plant = null;
			Zombie zombie = null;
			Lawn.Modding.ModProjectileDefinition customLobTargetDef = Lawn.Modding.ModContentRegistry.GetProjectileDefinition((int)this.mProjectileType);
			bool customLobFromZombie = customLobTargetDef != null && customLobTargetDef.Lobbed && customLobTargetDef.FromZombie;
			if (this.mProjectileType == ProjectileType.PROJECTILE_BASKETBALL || this.mProjectileType == ProjectileType.PROJECTILE_ZOMBIE_PEA || customLobFromZombie)
			{
				plant = this.FindCollisionTargetPlant();
			}
			else
			{
				if (this.mFromCharmedPlant)
				{
					// 倒戈投手发射的原版卷心菜/玉米/西瓜抛物线向左飞，以普通植物为落点敌人。
					plant = PlantCharmSystem.FindNormalPlantAtProjectile(this);
				}
				else if (this.mProjectileType == ProjectileType.PROJECTILE_CABBAGE || this.mProjectileType == ProjectileType.PROJECTILE_KERNEL || this.mProjectileType == ProjectileType.PROJECTILE_BUTTER || this.mProjectileType == ProjectileType.PROJECTILE_MELON || this.mProjectileType == ProjectileType.PROJECTILE_WINTERMELON)
					// 普通植物投手（卷心菜/玉米/黄油/西瓜/冰西瓜）的抛射物落点也可命中倒戈到僵尸阵营的魅惑植物。
					plant = PlantCharmSystem.FindCharmedPlantAtProjectile(this);
				if (plant == null) zombie = this.FindCollisionTarget();
			}
			float num2 = 80f;
			if (this.mProjectileType == ProjectileType.PROJECTILE_COBBIG)
			{
				num2 = -40f;
			}
			bool flag2 = groundRelativeZ > num2;
			if (zombie == null && plant == null && !flag2)
			{
				return;
			}
			if (plant != null)
			{
				Plant plant2 = this.mBoard.FindUmbrellaPlant(plant.mPlantCol, plant.mRow);
				if (plant2 != null)
				{
					if (plant2.mState == PlantState.STATE_UMBRELLA_REFLECTING)
					{
						this.mApp.PlayFoley(FoleyType.FOLEY_SPLAT);
						this.mApp.AddTodParticle(this.mPosX + 20f, this.mPosY + 20f, 400001, ParticleEffect.PARTICLE_UMBRELLA_REFLECT);
					}
					else
					{
						if (plant2.mState == PlantState.STATE_UMBRELLA_TRIGGERED)
						{
							return;
						}
						this.mApp.PlayFoley(FoleyType.FOLEY_UMBRELLA);
						plant2.DoSpecial();
						return;
					}
				}
				else
				{
					ProjectileDefinition projectileDef = this.GetProjectileDef();
					Lawn.Modding.ModProjectileDefinition modLobPlantDef = Lawn.Modding.ModContentRegistry.GetProjectileDefinition((int)this.mProjectileType);
					int lobPlantDamage = projectileDef.mDamage;
					bool customZombieLob = modLobPlantDef != null && modLobPlantDef.FromZombie;
					if (customZombieLob)
					{
						// 自定义投手子弹以 ModProjectileDefinition.Damage 为准，并走与普通自定义子弹相同的 PlantHit/Behaviour 回调链。
						lobPlantDamage = Math.Max(1, modLobPlantDef.Damage);
						Lawn.Modding.ModContentRegistry.DispatchProjectilePlantHit(this, plant, ref lobPlantDamage);
					}
					int lobDealt = Lawn.Modding.ModPlantDamageApi.Apply(plant, lobPlantDamage, Lawn.Modding.ModPlantDamageKind.Projectile, this, (uint)this.mDamageRangeFlags);
					if (customZombieLob)
					{
						if (lobDealt > 0) Lawn.Modding.ModContentRegistry.NotifyZombieBulletHit(lobDealt, plant.mPlantHealth);
						this.ApplyCustomZombiePlantHitEffects(modLobPlantDef, plant);
					}
					else
					{
						this.mApp.PlayFoley(FoleyType.FOLEY_SPLAT);
						if (plant.mMindControlled) PlantCharmSystem.ApplyNormalLobPlantEffects(this, plant);
						else if (this.mFromCharmedPlant) PlantCharmSystem.ApplyHostileLobEffects(this, plant);
					}
					plant.mEatenFlashCountdown = Math.Max(plant.mEatenFlashCountdown, 25);
				}
				this.Die();
				return;
			}
			if (this.mProjectileType == ProjectileType.PROJECTILE_COBBIG)
			{
				if (this.mFromCharmedPlant)
				{
					// 倒戈玉米加农炮沿用原版真实炮弹飞行/着陆动画，落点只伤普通植物，不计僵尸击杀成就。
					PlantCharmSystem.DamageNormalPlantsInCobRadius(this);
					this.Die();
					return;
				}
				int liveGargantuarCount = this.mBoard.GetLiveGargantuarCount();
				this.mBoard.KillAllZombiesInRadius(this.mRow, (int)this.mPosX + 80, (int)this.mPosY + 40, 115, 1, true, this.mDamageRangeFlags);
				int liveGargantuarCount2 = this.mBoard.GetLiveGargantuarCount();
				this.mBoard.mGargantuarsKillsByCornCob += liveGargantuarCount - liveGargantuarCount2;
				if (this.mBoard.mGargantuarsKillsByCornCob >= 2)
				{
					this.mBoard.GrantAchievement(AchievementId.ACHIEVEMENT_POPCORN_PARTY, true);
				}
				this.DoImpact(null);
				return;
			}
			this.DoImpact(zombie);
		}

		
		public void CheckForHighGround()
		{
			// 离地高度阈值（豌豆/寒冰/火球/刺/孢子/星星与僵尸/自定义直射弹）已统一交给
			// UpdateMotion → ModProjectileSlopeRules.ShouldHitSlope 按当前帧 mShadowY - mPosY 判定；
			// 这里只保留原版 GRIDSQUARE_HIGH_GROUND 高地格子的命中判定。
			if (!this.CantHitHighGround())
			{
				return;
			}
			int theColumn = this.mBoard.PixelToGridXKeepOnBoard((int)this.mPosX + 30, (int)this.mPosY);
			if (this.mBoard.mGridSquareType[theColumn, this.mRow] == GridSquareType.GRIDSQUARE_HIGH_GROUND)
			{
				this.DoImpact(null);
			}
		}

		
		public bool CantHitHighGround()
		{
			return this.mMotionType != ProjectileMotion.MOTION_BACKWARDS && this.mMotionType != ProjectileMotion.MOTION_HOMING && (this.mProjectileType == ProjectileType.PROJECTILE_PEA || this.mProjectileType == ProjectileType.PROJECTILE_SNOWPEA || this.mProjectileType == ProjectileType.PROJECTILE_ICEFIRE || this.mProjectileType == ProjectileType.PROJECTILE_STAR || this.mProjectileType == ProjectileType.PROJECTILE_PUFF || this.mProjectileType == ProjectileType.PROJECTILE_FIREBALL) && !this.mOnHighGround;
		}

		
		/// <summary>僵尸阵营自定义子弹命中植物后的植物版特效：对应粒子/音效、状态减速（带染色）与横向溅射伤害（含溅射目标的减速）。</summary>
		private void ApplyCustomZombiePlantHitEffects(Lawn.Modding.ModProjectileDefinition theDef, Plant theMainTarget)
		{
			if (theDef == null || !theDef.FromZombie || theMainTarget == null) return;
			float chillMult = theDef.PlantChillSpeedMultiplier;
			if (float.IsNaN(chillMult) || float.IsInfinity(chillMult) || chillMult <= 0f) chillMult = 0.5f;
			if (chillMult > 1f) chillMult = 1f;
			ParticleEffect particle = ParticleEffect.PARTICLE_PEA_SPLAT;
			FoleyType impactSound = FoleyType.FOLEY_SPLAT;
			bool emptyVisual = theDef.VisualType == Lawn.Modding.ModEmptyType.Value;
			if (emptyVisual) { particle = ParticleEffect.PARTICLE_NONE; }
			else switch (theDef.VisualType)
			{
				case 1: particle = ParticleEffect.PARTICLE_SNOWPEA_SPLAT; break;
				case 2: particle = ParticleEffect.PARTICLE_CABBAGE_SPLAT; break;
				case 3: particle = ParticleEffect.PARTICLE_MELONSPLASH; impactSound = FoleyType.FOLEY_MELONIMPACT; break;
				case 5: particle = ParticleEffect.PARTICLE_WINTERMELON; impactSound = FoleyType.FOLEY_MELONIMPACT; break;
				case 7: particle = ParticleEffect.PARTICLE_STAR_SPLAT; break;
				case 10: impactSound = FoleyType.FOLEY_KERNEL_SPLAT; break;
				case 12: particle = ParticleEffect.PARTICLE_BUTTER_SPLAT; impactSound = FoleyType.FOLEY_BUTTER; break;
				default:
					if (theDef.SplashRadius > 0f) { particle = ParticleEffect.PARTICLE_MELONSPLASH; impactSound = FoleyType.FOLEY_MELONIMPACT; }
					break;
			}
			if (this.mApp != null && !emptyVisual)
			{
				try
				{
					this.mApp.PlayFoley(impactSound);
					if (theDef.VisualType == 5) this.mApp.PlayFoley(FoleyType.FOLEY_FROZEN);
					this.mApp.AddTodParticle((float)theMainTarget.mX + 30f, (float)theMainTarget.mY + 30f, this.mRenderOrder + 1, particle);
				}
				catch { }
			}
			if (theDef.PlantChillTicks > 0)
			{
				Lawn.Modding.ModStatusRegistry.ApplyPlantChill(theMainTarget, theDef.PlantChillTicks, chillMult, this);
			}
			if (theDef.PlantButterTicks > 0)
			{
				Lawn.Modding.ModStatusRegistry.ApplyPlantButter(theMainTarget, theDef.PlantButterTicks, this);
			}
			if (theDef.SplashRadius > 0f && this.mBoard != null && this.mBoard.mPlants != null)
			{
				int splashDamage = theDef.SplashDamage > 0 ? theDef.SplashDamage : Math.Max(1, theDef.Damage / 2);
				int centerX = theMainTarget.mX;
				int centerRow = theMainTarget.mRow;
				for (int i = 0; i < this.mBoard.mPlants.Count; i++)
				{
					Plant other = this.mBoard.mPlants[i];
					// 原版西瓜/冰西瓜为落地 3×3 范围溅射：以直接命中植物为中心，前后相邻列（左右对称）及上下相邻行都受影响。
					if (other == null || other == theMainTarget || other.mDead || other.mPlantHealth <= 0) continue;
					if (Math.Abs(other.mRow - centerRow) > 1) continue;
					if (Math.Abs(other.mX - centerX) > theDef.SplashRadius) continue;
					int dealt = Lawn.Modding.ModPlantDamageApi.Apply(other, splashDamage, Lawn.Modding.ModPlantDamageKind.Projectile, this, (uint)this.mDamageRangeFlags);
					if (dealt > 0) Lawn.Modding.ModContentRegistry.NotifyZombieBulletHit(dealt, other.mPlantHealth);
					if (theDef.PlantChillTicks > 0)
					{
						Lawn.Modding.ModStatusRegistry.ApplyPlantChill(other, theDef.PlantChillTicks, chillMult, this);
					}
					if (theDef.PlantButterTicks > 0)
					{
						Lawn.Modding.ModStatusRegistry.ApplyPlantButter(other, theDef.PlantButterTicks, this);
					}
				}
			}
		}

		public void DoSplashDamage(Zombie theZombie)
		{
			ProjectileDefinition projectileDef = this.GetProjectileDef();
			int num = 0;
			int count = this.mBoard.mZombies.Count;
			bool ignoreRow = this.IgnoresZombieRowForCollision();
			bool fireball = this.mProjectileType == ProjectileType.PROJECTILE_FIREBALL;
			bool usedRowBuckets = false;
			if (!ignoreRow && this.mRow >= 0 && this.mRow <= 5)
			{
				int minRow = fireball ? this.mRow : Math.Max(0, this.mRow - 1);
				int maxRow = fireball ? this.mRow : Math.Min(7, this.mRow + 1);
				bool rowsTrusted = true;
				bool sawBoss = false;
				for (int row = minRow; row <= maxRow && rowsTrusted && !sawBoss; row++)
				{
					List<Zombie> rowList;
					if (!this.mBoard.TryGetTrustedZombieRow(row, out rowList) || rowList == null)
					{
						rowsTrusted = false;
						break;
					}
					for (int k = 0; k < rowList.Count; k++)
					{
						if (rowList[k].mZombieType == ZombieType.ZOMBIE_BOSS) { sawBoss = true; break; }
					}
				}
				if (rowsTrusted && !sawBoss)
				{
					// 第一遍只有读取，没有伤害回调；按行桶缩小“计数”候选集合不改变后续结算顺序。
					for (int row = minRow; row <= maxRow; row++)
					{
						List<Zombie> rowList;
						this.mBoard.TryGetTrustedZombieRow(row, out rowList);
						for (int k = 0; k < rowList.Count; k++)
						{
							Zombie zombie = rowList[k];
							if (!zombie.mDead && theZombie != zombie && this.IsZombieHitBySplash(zombie)) num++;
						}
					}
					usedRowBuckets = true;
				}
			}
			if (!usedRowBuckets)
			{
				for (int i = 0; i < count; i++)
				{
					Zombie zombie = this.mBoard.mZombies[i];
					if (zombie.mDead || theZombie == zombie) continue;
					if (!ignoreRow && zombie.mZombieType != ZombieType.ZOMBIE_BOSS)
					{
						int offset = zombie.mRow - this.mRow;
						if (fireball ? offset != 0 : (offset > 1 || offset < -1)) continue;
					}
					if (this.IsZombieHitBySplash(zombie)) num++;
				}
			}
			int mDamage = Lawn.Modding.ModProjectileTuningRegistry.GetEffectiveDamage((int)this.mProjectileType, (int)this.mMotionType, projectileDef.mDamage);
			int num2 = 3;
			int num3 = mDamage / num2;
			int num4 = mDamage * 7;
			if (this.mProjectileType == ProjectileType.PROJECTILE_FIREBALL)
			{
				num4 = mDamage;
			}
			int num5 = num3 * num;
			if (num5 > num4)
			{
				num3 = Math.Max(1, mDamage * num4 / (num5 * num2));
			}
			for (int j = 0; j < count; j++)
			{
				Zombie zombie = this.mBoard.mZombies[j];
				if (zombie.mDead) continue;
				// 第二遍可能有伤害回调，按“当前”行/弹种先做便宜过滤，再交原判定读取实时字段；
				// 仍按原主表 0..count-1 顺序遍历，允许回调改变后续目标的存活/位置/行。
				bool currentIgnoreRow = this.IgnoresZombieRowForCollision();
				bool currentFireball = this.mProjectileType == ProjectileType.PROJECTILE_FIREBALL;
				if (!currentIgnoreRow && zombie.mZombieType != ZombieType.ZOMBIE_BOSS)
				{
					int offset = zombie.mRow - this.mRow;
					if (currentFireball ? offset != 0 : (offset > 1 || offset < -1)) continue;
				}
				if (this.IsZombieHitBySplash(zombie))
				{
					uint damageFlags = this.GetDamageFlags(zombie);
					if (theZombie == zombie)
					{
						zombie.TakeDamage(mDamage, damageFlags);
					}
					else
					{
						zombie.TakeDamage(num3, damageFlags);
					}
					if (!zombie.mDead && !zombie.IsDeadOrDying())
						Lawn.Modding.ModProjectileTuningRegistry.ApplyEffects((int)this.mProjectileType, (int)this.mMotionType, zombie, this);
				}
			}
			// 原版僵尸溅射结算保持不变；统一受击适配额外结算同一爆心范围内的敌对可破坏格位物品（植物方/僵尸方按投射物阵营判断）。
			PlantGridItemCombat.ApplyCrossSplash(this, null, includeZombies: false, includeItems: true, skipPrimary: false);
		}

		
		public ProjectileDefinition GetProjectileDef()
		{
			if (Lawn.Modding.ModContentRegistry.IsCustomProjectile((int)this.mProjectileType))
			{
				ProjectileDefinition customDef = Lawn.Modding.ModContentRegistry.GetEngineProjectileDef((int)this.mProjectileType);
				if (customDef != null)
				{
					return customDef;
				}
			}
			ProjectileDefinition projectileDefinition = GameConstants.gProjectileDefinition[(int)this.mProjectileType];
			Debug.ASSERT(projectileDefinition.mProjectileType == this.mProjectileType);
			return projectileDefinition;
		}

		
		public uint GetDamageFlags(Zombie theZombie)
		{
			uint result = 0U;
			if (this.IsSplashDamage(theZombie))
			{
				TodCommon.SetBit(ref result, 1, 1);
			}
			else if (this.mMotionType == ProjectileMotion.MOTION_LOBBED || this.mMotionType == ProjectileMotion.MOTION_BACKWARDS)
			{
				TodCommon.SetBit(ref result, 0, 1);
			}
			else if (this.mMotionType == ProjectileMotion.MOTION_STAR && this.mVelX < 0f)
			{
				TodCommon.SetBit(ref result, 0, 1);
			}
			if (this.mProjectileType == ProjectileType.PROJECTILE_SNOWPEA || this.mProjectileType == ProjectileType.PROJECTILE_WINTERMELON)
			{
				TodCommon.SetBit(ref result, 2, 1);
			}
			if (this.mProjectileType == ProjectileType.PROJECTILE_ICEFIRE)
			{
				TodCommon.SetBit(ref result, 2, 1);
				// bit6：冰火豌豆标记——命中时允许按 ModTorchwoodConversionRegistry 的例外列表穿透完好防具减速（如二爷）。
				TodCommon.SetBit(ref result, 6, 1);
			}
			if (Lawn.Modding.ModProjectileTuningRegistry.HasAny)
			{
				int modLifetime;
				bool modIgnoreRow;
				int modAddFlags;
				if (Lawn.Modding.ModProjectileTuningRegistry.TryGetExtraBehavior((int)this.mProjectileType, (int)this.mMotionType, out modLifetime, out modIgnoreRow, out modAddFlags) && modAddFlags != 0)
					result |= (uint)modAddFlags;
			}
			if (Lawn.Modding.ModContentRegistry.IsCustomProjectile((int)this.mProjectileType))
			{
				Lawn.Modding.ModProjectileDefinition modProjFlags = Lawn.Modding.ModContentRegistry.GetProjectileDefinition((int)this.mProjectileType);
				if (modProjFlags != null && modProjFlags.Chill)
				{
					TodCommon.SetBit(ref result, 2, 1);
				}
			}
			return result;
		}

		
		public TRect GetProjectileRect()
		{
			if (this.mProjectileType == ProjectileType.PROJECTILE_PEA || this.mProjectileType == ProjectileType.PROJECTILE_SNOWPEA ||
				this.mProjectileType == ProjectileType.PROJECTILE_ICEFIRE ||
				this.mProjectileType == ProjectileType.PROJECTILE_ZOMBIE_PEA || this.mProjectileType == ProjectileType.PROJECTILE_ZOMBIE_PEA_MIND_CONTROL ||
				Lawn.Modding.ModContentRegistry.IsCustomProjectile((int)this.mProjectileType))
			{
				return new TRect(this.mX - 15, this.mY, this.mWidth + 15, this.mHeight);
			}
			if (this.mProjectileType == ProjectileType.PROJECTILE_COBBIG)
			{
				int num = 115;
				return new TRect(this.mX + this.mWidth / 2 - num, this.mY + this.mHeight / 2 - num, num * 2, num * 2);
			}
			if (this.mProjectileType == ProjectileType.PROJECTILE_MELON || this.mProjectileType == ProjectileType.PROJECTILE_WINTERMELON)
			{
				return new TRect(this.mX + 20, this.mY, 60, this.mHeight);
			}
			if (this.mProjectileType == ProjectileType.PROJECTILE_FIREBALL)
			{
				return new TRect(this.mX, this.mY, this.mWidth - 10, this.mHeight);
			}
			if (this.mProjectileType == ProjectileType.PROJECTILE_SPIKE)
			{
				return new TRect(this.mX - 25, this.mY, this.mWidth + 25, this.mHeight);
			}
			return new TRect(this.mX, this.mY, this.mWidth, this.mHeight);
		}

		
		public void UpdateNormalMotion()
		{
			if (this.mMotionType == ProjectileMotion.MOTION_BACKWARDS)
			{
				this.mPosX -= 3.33f;
			}
			else if (this.mMotionType == ProjectileMotion.MOTION_HOMING)
			{
				Zombie zombie = this.mBoard.ZombieTryToGet(this.mTargetZombieID);
				if (zombie != null && zombie.EffectedByDamage((uint)this.mDamageRangeFlags))
				{
					TRect zombieRect = zombie.GetZombieRect();
					SexyVector2 lhs = new SexyVector2(zombie.ZombieTargetLeadX(0f), (float)(zombieRect.mY + zombieRect.mHeight / 2));
					SexyVector2 rhs = new SexyVector2(this.mPosX + (float)(this.mWidth / 2), this.mPosY + (float)(this.mHeight / 2));
					SexyVector2 sexyVector = (lhs - rhs).Normalize();
					SexyVector2 sexyVector2 = new SexyVector2(this.mVelX, this.mVelY);
					sexyVector2.mVector += sexyVector.mVector * (0.001f * (float)this.mProjectileAge);
					sexyVector2 = sexyVector2.Normalize();
					sexyVector2.mVector *= 2f;
					this.mVelX = sexyVector2.x;
					this.mVelY = sexyVector2.y;
					this.mRotation = (float)(-(float)DeterministicMath.Atan2((double)this.mVelY, (double)this.mVelX));
				}
				this.mPosY += this.mVelY; //3f * 
				this.mPosX += this.mVelX; //3f * 
				this.mShadowY += this.mVelY; //3f * 
				this.mRow = this.mBoard.PixelToGridYKeepOnBoard((int)this.mPosX, (int)this.mPosY);
			}
			else if (this.mMotionType == ProjectileMotion.MOTION_STAR)
			{
				int modStraightenAge;
				float modStraightenSpeedX;
				if (Lawn.Modding.ModProjectileTuningRegistry.TryGetStraighten((int)this.mProjectileType, (int)this.mMotionType, out modStraightenAge, out modStraightenSpeedX)
					&& this.mProjectileAge >= modStraightenAge)
				{
					// MOD 原版子弹调优：星形弹道飞行指定弹龄后改为水平正前方（mVelY 归零），锁定当前行并更新影子高度。
					this.mVelY = 0f;
					this.mVelX = modStraightenSpeedX;
					this.mRow = this.mBoard.PixelToGridYKeepOnBoard((int)this.mPosX, (int)this.mPosY);
					this.mShadowY = this.mBoard.GetPosYBasedOnRow(this.mPosX, this.mRow) + 67f;
				}
				this.mPosY += this.mVelY; //3f * 
				this.mPosX += this.mVelX; //3f * 
				this.mShadowY += this.mVelY; //3f * 
				if (this.mVelY != 0f)
				{
					int mRow = this.mBoard.PixelToGridYKeepOnBoard((int)this.mPosX, (int)this.mPosY);
					this.mRow = mRow;
				}
			}
			else if (this.mMotionType == ProjectileMotion.MOTION_BEE)
			{
				if (this.mProjectileAge < 60)
				{
					this.mPosY -= 0.5f;
				}
				this.mPosX += 3.33f;
			}
			else if (this.mMotionType == ProjectileMotion.MOTION_FLOAT_OVER)
			{
				if (this.mVelZ < 0f)
				{
					this.mVelZ += 0.002f;
					this.mVelZ = Math.Min(this.mVelZ, 0f);
					this.mPosY += this.mVelZ;//3f * 
					this.mRotation = 0.3f + -0.70000005f * this.mVelZ * 3.1415927f * 0.25f;
				}
				this.mPosX += 0.4f;
			}
			else if (this.mMotionType == ProjectileMotion.MOTION_BEE_BACKWARDS)
			{
				if (this.mProjectileAge < 60)
				{
					this.mPosY -= 0.5f;
				}
				this.mPosX -= 3.33f;
			}
			else if (this.mMotionType == ProjectileMotion.MOTION_THREEPEATER)
			{
				this.mPosX += 3.33f;
				this.mPosY += this.mVelY;//3f * 
				this.mVelY *= 0.97f;
				this.mShadowY += this.mVelY;//3f * 
			}
			else
			{
				Lawn.Modding.ModProjectileDefinition modProjMove = Lawn.Modding.ModContentRegistry.GetProjectileDefinition((int)this.mProjectileType);
				if (modProjMove != null && modProjMove.FromZombie)
				{
					this.mPosX -= 3.33f;
				}
				else
				{
					this.mPosX += 3.33f;
				}
			}
			if (this.mApp.mGameMode == GameMode.GAMEMODE_CHALLENGE_HIGH_GRAVITY)
			{
				if (this.mMotionType == ProjectileMotion.MOTION_FLOAT_OVER)
				{
					this.mVelZ += 0.004f;
				}
				else
				{
					this.mVelZ += 0.2f;
				}
				this.mPosY += this.mVelZ;//3f * 
			}
			// 命中/高地判定已由 UpdateMotion 在本帧 mX/mY 与坡度补偿之后统一执行。
		}

		
		public Plant FindCollisionTargetPlant()
		{
			TRect projectileRect = this.GetProjectileRect();
			Lawn.Modding.ModProjectileDefinition enemyModDef = Lawn.Modding.ModContentRegistry.GetProjectileDefinition((int)this.mProjectileType);
			bool isEnemyBullet = this.mProjectileType == ProjectileType.PROJECTILE_ZOMBIE_PEA || (enemyModDef != null && enemyModDef.FromZombie);
			// 投手类僵尸的抛物线弹药从空中落下，应能命中矮植株/贴地植物；只有平直飞行的僵尸子弹会从矮植株上方飞过。
			bool isLobbedEnemyProjectile = (enemyModDef != null && enemyModDef.FromZombie && enemyModDef.Lobbed)
				|| this.mProjectileType == ProjectileType.PROJECTILE_BASKETBALL || this.mProjectileType == ProjectileType.PROJECTILE_COBBIG;
			int count = this.mBoard.mPlants.Count;
			for (int i = 0; i < count; i++)
			{
				Plant plant = this.mBoard.mPlants[i];
				if (!plant.mDead && !plant.mMindControlled && this.mRow == plant.mRow && (!isEnemyBullet || isLobbedEnemyProjectile || !Projectile.IsLowProfilePlantForZombieBullet(plant)))
				{
					TRect plantRect = plant.GetPlantRect();
					int rectOverlap = GameConstants.GetRectOverlap(projectileRect, plantRect);
					if (rectOverlap > 8)
					{
						if (this.mProjectileType == ProjectileType.PROJECTILE_ZOMBIE_PEA)
						{
							Plant top = this.mBoard.GetTopPlantAt(plant.mPlantCol, plant.mRow, PlantPriority.TOPPLANT_EATING_ORDER);
							return top != null && !top.mMindControlled ? top : null;
						}
						Plant topCatapult = this.mBoard.GetTopPlantAt(plant.mPlantCol, plant.mRow, PlantPriority.TOPPLANT_CATAPULT_ORDER);
						return topCatapult != null && !topCatapult.mMindControlled ? topCatapult : null;
					}
				}
			}
			return null;
		}

		/// <summary>矮植株/贴地植物：僵尸平直飞行的子弹（含自定义直线 FromZombie 子弹）从上方飞过；抛物线投掷子弹不适用此排除，可以命中它们。</summary>
		private static bool IsLowProfilePlantForZombieBullet(Plant thePlant)
		{
			if (thePlant == null) return false;
			SeedType t = thePlant.mSeedType;
			return t == SeedType.SEED_PUFFSHROOM || t == SeedType.SEED_SEASHROOM || t == SeedType.SEED_SUNSHROOM || t == SeedType.SEED_POTATOMINE
				|| t == SeedType.SEED_SPIKEWEED || t == SeedType.SEED_SPIKEROCK || t == SeedType.SEED_LILYPAD || t == SeedType.SEED_GRAVEBUSTER
				|| t == SeedType.SEED_FLOWERPOT;
		}

		
		private void AttachFirePeaReanim()
		{
			float num = -25f;
			float num2 = -25f;
			Reanimation reanimation = this.mApp.AddReanimation(0f, 0f, 0, ReanimationType.REANIM_FIRE_PEA);
			if (this.mMotionType == ProjectileMotion.MOTION_BACKWARDS)
			{
				reanimation.OverrideScale(-1f, 1f);
				num += 80f;
			}
			reanimation.SetPosition((this.mPosX + num) * Constants.S, (this.mPosY + num2) * Constants.S);
			reanimation.mLoopType = ReanimLoopType.REANIM_LOOP;
			reanimation.mAnimRate = TodCommon.RandRangeFloat(50f, 80f);
			GlobalMembersAttachment.AttachReanim(ref this.mAttachmentID, reanimation, num, num2);
		}


		/// <summary>
		/// MOD 火炬树桩转换缝：把当前弹丸转换为注册表指定的目标弹种并接管 mHitTorchwoodGridX（同一火炬只触发一次）。
		/// 目标为 FIREBALL/ICEFIRE 时挂原版火焰豌豆 reanim；SNOWPEA 挂原版冰豌豆拖尾；其余弹种仅切换类型。
		/// </summary>
		public void ModConvertAtTorchwood(int aGridX, int toProjectileType)
		{
			if (this.mHitTorchwoodGridX == aGridX)
			{
				return;
			}
			this.mHitTorchwoodGridX = aGridX;
			ProjectileType target = (ProjectileType)toProjectileType;
			if (target == ProjectileType.PROJECTILE_FIREBALL || target == ProjectileType.PROJECTILE_ICEFIRE)
			{
				this.mProjectileType = target;
				this.mApp.PlayFoley(FoleyType.FOLEY_FIREPEA);
				this.AttachFirePeaReanim();
				return;
			}
			GlobalMembersAttachment.AttachmentDie(ref this.mAttachmentID);
			this.mProjectileType = target;
			if (target == ProjectileType.PROJECTILE_SNOWPEA)
			{
				float num2 = 8f;
				float num3 = 13f;
				TodParticleSystem theParticleSystem = this.mApp.AddTodParticle(this.mPosX + num2, this.mPosY + num3, 400000, ParticleEffect.PARTICLE_SNOWPEA_TRAIL);
				GlobalMembersAttachment.AttachParticle(ref this.mAttachmentID, theParticleSystem, num2, num3);
			}
			this.mApp.PlayFoley(FoleyType.FOLEY_THROW);
		}


		public void ConvertToFireball()
		{
			this.mProjectileType = ProjectileType.PROJECTILE_FIREBALL;
			this.mApp.PlayFoley(FoleyType.FOLEY_FIREPEA);
			float num = -25f;
			float num2 = -25f;
			Reanimation reanimation = this.mApp.AddReanimation(0f, 0f, 0, ReanimationType.REANIM_FIRE_PEA);
			if (this.mMotionType == ProjectileMotion.MOTION_BACKWARDS)
			{
				reanimation.OverrideScale(-1f, 1f);
				num += 80f;
			}
			reanimation.SetPosition((this.mPosX + num) * Constants.S, (this.mPosY + num2) * Constants.S);
			reanimation.mLoopType = ReanimLoopType.REANIM_LOOP;
			reanimation.mAnimRate = TodCommon.RandRangeFloat(50f, 80f);
			GlobalMembersAttachment.AttachReanim(ref this.mAttachmentID, reanimation, num, num2);
		}

		
		public void ConvertToFireball(int aGridX)
		{
			if (this.mHitTorchwoodGridX == aGridX)
			{
				return;
			}
			this.mProjectileType = ProjectileType.PROJECTILE_FIREBALL;
			this.mHitTorchwoodGridX = aGridX;
			this.mApp.PlayFoley(FoleyType.FOLEY_FIREPEA);
			float num = -25f;
			float num2 = -25f;
			Reanimation reanimation = this.mApp.AddReanimation(0f, 0f, 0, ReanimationType.REANIM_FIRE_PEA);
			if (this.mMotionType == ProjectileMotion.MOTION_BACKWARDS)
			{
				reanimation.OverrideScale(-1f, 1f);
				num += 80f;
			}
			reanimation.SetPosition((this.mPosX + num) * Constants.S, (this.mPosY + num2) * Constants.S);
			reanimation.mLoopType = ReanimLoopType.REANIM_LOOP;
			reanimation.mAnimRate = TodCommon.RandRangeFloat(50f, 80f);
			GlobalMembersAttachment.AttachReanim(ref this.mAttachmentID, reanimation, num, num2);
		}

		
		public void ConvertToPea(int aGridX)
		{
			if (this.mHitTorchwoodGridX == aGridX)
			{
				return;
			}
			GlobalMembersAttachment.AttachmentDie(ref this.mAttachmentID);
			this.mProjectileType = ProjectileType.PROJECTILE_PEA;
			this.mHitTorchwoodGridX = aGridX;
			this.mApp.PlayFoley(FoleyType.FOLEY_THROW);
		}

		
		public bool IsSplashDamage(Zombie theZombie)
		{
			return (this.mProjectileType != ProjectileType.PROJECTILE_FIREBALL || theZombie == null || !theZombie.IsFireResistant()) && (this.mProjectileType == ProjectileType.PROJECTILE_MELON || this.mProjectileType == ProjectileType.PROJECTILE_WINTERMELON || this.mProjectileType == ProjectileType.PROJECTILE_FIREBALL);
		}

		
		public void PlayImpactSound(Zombie theZombie)
		{
			bool flag = true;
			bool flag2 = true;
			if (this.mProjectileType == ProjectileType.PROJECTILE_KERNEL)
			{
				this.mApp.PlayFoley(FoleyType.FOLEY_KERNEL_SPLAT);
				flag = false;
				flag2 = false;
			}
			else if (this.mProjectileType == ProjectileType.PROJECTILE_BUTTER)
			{
				this.mApp.PlayFoley(FoleyType.FOLEY_BUTTER);
				flag2 = false;
			}
			else if (this.mProjectileType == ProjectileType.PROJECTILE_FIREBALL && this.IsSplashDamage(theZombie))
			{
				this.mApp.PlayFoley(FoleyType.FOLEY_IGNITE);
				flag = false;
				flag2 = false;
			}
			else if (this.mProjectileType == ProjectileType.PROJECTILE_MELON || this.mProjectileType == ProjectileType.PROJECTILE_WINTERMELON)
			{
				this.mApp.PlayFoley(FoleyType.FOLEY_MELONIMPACT);
				flag2 = false;
			}
			if (flag)
			{
				if (theZombie != null && theZombie.mHelmType == HelmType.HELMTYPE_PAIL)
				{
					this.mApp.PlayFoley(FoleyType.FOLEY_SHIELD_HIT);
					flag2 = false;
				}
				else if (theZombie != null && theZombie.mHelmType == HelmType.HELMTYPE_TRAFFIC_CONE)
				{
					this.mApp.PlayFoley(FoleyType.FOLEY_PLASTIC_HIT);
				}
				else if (theZombie != null && theZombie.mHelmType == HelmType.HELMTYPE_DIGGER)
				{
					this.mApp.PlayFoley(FoleyType.FOLEY_PLASTIC_HIT);
				}
				else if (theZombie != null && theZombie.mHelmType == HelmType.HELMTYPE_FOOTBALL)
				{
					this.mApp.PlayFoley(FoleyType.FOLEY_PLASTIC_HIT);
				}
			}
			if (flag2)
			{
				this.mApp.PlayFoley(FoleyType.FOLEY_SPLAT);
			}
		}

		
		public bool IsZombieHitBySplash(Zombie theZombie)
		{
			// 伤害回调可改变后续目标。每次仍读取当前行、阵营与矩形，不复用前一遍的命中集合。
			bool fireball = this.mProjectileType == ProjectileType.PROJECTILE_FIREBALL;
			if (!this.IgnoresZombieRowForCollision() && theZombie.mZombieType != ZombieType.ZOMBIE_BOSS)
			{
				int offset = theZombie.mRow - this.mRow;
				if (fireball ? offset != 0 : (offset > 1 || offset < -1)) return false;
			}
			if (fireball && theZombie.IsFireResistant()) return false;
			TRect projectileRect = this.GetProjectileRect();
			if (fireball) projectileRect.mWidth = 100;
			if (GameConstants.GetRectOverlap(projectileRect, theZombie.GetZombieRect()) < 0) return false;
			return theZombie.EffectedByDamage((uint)this.mDamageRangeFlags);
		}

		
		public bool PeaAboutToHitTorchwood()
		{
			if (this.mMotionType != ProjectileMotion.MOTION_STRAIGHT)
			{
				return false;
			}
			if (Lawn.Modding.ModTorchwoodConversionRegistry.HasAny)
			{
				int modConvertedType;
				if (!Lawn.Modding.ModTorchwoodConversionRegistry.TryGetConversion((int)this.mProjectileType, out modConvertedType))
				{
					return false;
				}
			}
			else if (this.mProjectileType != ProjectileType.PROJECTILE_PEA && this.mProjectileType != ProjectileType.PROJECTILE_SNOWPEA && this.mProjectileType != ProjectileType.PROJECTILE_ZOMBIE_PEA_MIND_CONTROL)
			{
				return false;
			}
			List<Plant> candidates = this.mBoard.GetTorchwoodCandidates();
			int count = candidates.Count;
			for (int i = 0; i < count; i++)
			{
				Plant plant = candidates[i];
				if (!plant.mDead && plant.mSeedType == SeedType.SEED_TORCHWOOD && plant.mRow == this.mRow && !plant.NotOnGround() && this.mHitTorchwoodGridX != plant.mPlantCol)
				{
					TRect plantAttackRect = plant.GetPlantAttackRect(PlantWeapon.WEAPON_PRIMARY);
					TRect projectileRect = this.GetProjectileRect();
					projectileRect.mX += 40;
					int rectOverlap = GameConstants.GetRectOverlap(plantAttackRect, projectileRect);
					if (rectOverlap > 10)
					{
						return true;
					}
				}
			}
			return false;
		}

		
		public int mFrame;

		
		public int mNumFrames;

		
		public int mAnimCounter;

		
		public float mPosX;

		
		public float mPosY;

		
		public float mPosZ;

		
		public float mVelX;

		
		public float mVelY;

		
		public float mVelZ;

		
		public float mAccZ;

		
		public float mShadowY;

		
		public bool mDead;

		
		public int mAnimTicksPerFrame;

		
		public ProjectileMotion mMotionType;

		
		public ProjectileType mProjectileType;
		/// <summary>本枚子弹是否忽略发射行做命中判定（原版/自定义子弹一视同仁；可在发射后由行为/API 修改）。</summary>
		public bool mIgnoreZombieRowCollision;

		
		public int mProjectileAge;

		
		public int mClickBackoffCounter;

		
		public float mRotation;

		
		public float mRotationSpeed;

		
		public bool mOnHighGround;

		
		public int mDamageRangeFlags;
		/// <summary>运行时标记：由倒戈植物发射的敌对子弹，不误伤同阵营的魅惑僵尸。</summary>
		internal bool mFromCharmedPlant;
		/// <summary>倒戈植物子弹命中植物时的附加效果：0=无，1=减速，2=黄油。</summary>
		internal byte mCharmedEffect;

		
		public int mHitTorchwoodGridX;

		
		public Attachment mAttachmentID;

		
		public float mCobTargetX;

		
		public int mCobTargetRow;

		
		public Zombie mTargetZombieID;

		
		private int mTargetZombieIDSaved;

		
		public int mLastPortalX;

		// MOD 帧伤附着运行时状态（不存档；读档后回退为普通飞行弹）。
		internal bool mModStickyActive;
		internal bool mModStickyInitialized;
		internal int mModStickyBudgetUsed;
		internal int mModStickyTargetsHit;
		internal int mModStickyPerTick;
		internal int mModStickyTotal;
		internal int mModStickyMaxTargets;
		internal bool mModStickyRetarget;
		private int mModOffscreenRightLimit;

		
		private static Stack<Projectile> unusedObjects = new Stack<Projectile>(200);
	}

	/// <summary>
	/// 直射子弹与地图坡度的交互规则（纯函数，便于自检）：
	/// * 下坡：子弹跟随地面下降，避免悬浮甚至高过碰撞判定线；
	/// * 上坡：不抬升，沿用原版屋顶的离地高度阈值，在碰坡时消失。
	/// </summary>
	internal static class ModProjectileSlopeRules
	{
		/// <summary>沿用原版屋顶/直射子弹撞坡的相对高度阈值（影子线 - 子弹 Y）。</summary>
		internal const float StraightSlopeHitRelativeHeight = 28f;

		/// <summary>水平直射运动：普通直射、反向直射（僵尸豌豆/双发后向）与短程直射孢子。</summary>
		internal static bool IsStraightSlopeFollower(ProjectileMotion theMotion)
		{
			return theMotion == ProjectileMotion.MOTION_STRAIGHT
				|| theMotion == ProjectileMotion.MOTION_BACKWARDS
				|| theMotion == ProjectileMotion.MOTION_PUFF;
		}

		/// <summary>直射子弹随坡度下降的垂直位移：地面下降（groundDelta &gt; 0，Y 向下增大）才跟随；上坡返回 0。</summary>
		internal static float ComputeFollowDelta(ProjectileMotion theMotion, float theGroundDelta)
		{
			return IsStraightSlopeFollower(theMotion) && theGroundDelta > 0f ? theGroundDelta : 0f;
		}

		/// <summary>影子线相对发射基线：平地 mShadowY = GridToPixelY + 67，子弹发射点贴地时 mShadowY - mPosY == 67。</summary>
		internal const float FlatShadowRelativeHeight = 67f;

		/// <summary>
		/// 把以发射点为基准的 mPosZ 折算为「相对当前帧影子地面线」的高度（负数表示仍高于地面）：
		/// 平地（relativeHeight == 67）时与 mPosZ 完全一致；从僵尸头部等高处发射时自动补偿发射高度差，
		/// 使抛射弹落地/补命中阈值与坡面、目标高度对齐，不再在半空提前结束碰撞检测。
		/// </summary>
		internal static float ComputeGroundRelativeZ(float thePosZ, float theRelativeHeight)
		{
			return thePosZ + FlatShadowRelativeHeight - theRelativeHeight;
		}

		/// <summary>统一后的离地高度阈值（相对影子线）：原版孢子/星星沿用各自阈值，其余（含原版豌豆/寒冰/火球与僵尸/自定义直射弹）统一 28px。</summary>
		internal static float GetHighGroundThreshold(ProjectileType theType)
		{
			if (theType == ProjectileType.PROJECTILE_PUFF) return 0f;
			if (theType == ProjectileType.PROJECTILE_STAR) return 23f;
			return StraightSlopeHitRelativeHeight;
		}

		/// <summary>
		/// 统一直射子弹撞坡判定（覆盖原版豌豆/寒冰/火球、僵尸豌豆、心灵控制豌豆与自定义直射弹）：
		/// 仅在存在坡度且本帧前进方向地面抬升（groundDelta &lt; 0）且当前帧离地高度低于对应阈值时触发。
		/// 方案 B：原生类型不再于 UpdateNormalMotion 中提前用上一帧 mShadowY 重复判定，
		/// 所有直射子弹共用同一当前帧阈值，消除左右/阵营之间的判定相位差。
		/// </summary>
		internal static bool ShouldHitSlope(ProjectileMotion theMotion, ProjectileType theType, float theRelativeHeight, bool theHasSlope, float theGroundDelta)
		{
			if (!theHasSlope || theGroundDelta >= 0f) return false;
			if (!IsStraightSlopeFollower(theMotion)) return false;
			return theRelativeHeight < GetHighGroundThreshold(theType);
		}

		/// <summary>是否为僵尸阵营子弹（供局内事件 FromZombie 与玩法特性判定）。</summary>
		internal static bool IsZombieProjectile(ProjectileType theType)
		{
			if (theType == ProjectileType.PROJECTILE_ZOMBIE_PEA || theType == ProjectileType.PROJECTILE_BASKETBALL) return true;
			Lawn.Modding.ModProjectileDefinition def = Lawn.Modding.ModContentRegistry.GetProjectileDefinition((int)theType);
			return def != null && def.FromZombie;
		}
	}
}
