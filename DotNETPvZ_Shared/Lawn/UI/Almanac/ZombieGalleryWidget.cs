using System;
using Sexy;

namespace Lawn
{
	
	internal class ZombieGalleryWidget : Widget
	{
		
		public ZombieGalleryWidget(AlmanacDialog theDialog)
		{
			this.mDialog = theDialog;
			this.mWidth = Constants.ZombieGallerySize.X;
			this.mHeight = Constants.ZombieGallerySize.Y;
			int extra = this.GetCustomZombies().Length;
			if (extra > 0)
			{
				// 原版把雪人/小鬼/僵王等放在特殊位置（Boss、小鬼在底行居中/偏左），
				// 自定义僵尸必须从所有原版条目（含特殊位置）的最低边之下开始，避免与僵王/小鬼重叠。
				int startY = this.GetCustomZombiesStartY();
				int rows = (extra + 2) / 3;
				int itemHeight = (int)Constants.InvertAndScale(76f);
				int lastBottom = startY + (rows - 1) * Constants.Almanac_ZombieSpace.Y + itemHeight;
				this.mHeight = Math.Max(this.mHeight, lastBottom + 8);
			}
		}

		/// <summary>返回自定义僵尸区域的起始 Y：低于原版普通网格与小鬼/僵王等特殊定位条目的最低边。</summary>
		private int GetCustomZombiesStartY()
		{
			int itemHeight = (int)Constants.InvertAndScale(76f);
			int maxBottom = 0;
			for (int i = 0; i < GameConstants.NUM_ALMANAC_ZOMBIES; i++)
			{
				ZombieType zombieType = (ZombieType)i;
				if (zombieType == ZombieType.ZOMBIE_INVALID) continue;
				int px = 0, py = 0;
				this.GetZombiePosition(zombieType, ref px, ref py);
				maxBottom = Math.Max(maxBottom, py + itemHeight);
			}
			int gap = Math.Max(4, (int)Constants.InvertAndScale(4f));
			return maxBottom + gap;
		}

		
		public override void MouseUp(int x, int y, int theClickCount)
		{
			ZombieType zombieType = this.ZombieHitTest(x, y);
			if (zombieType != ZombieType.ZOMBIE_INVALID)
			{
				this.mDialog.ZombieSelected(zombieType);
				return;
			}
			int customId = this.CustomZombieHitTest(x, y);
			if (customId > 0) this.mDialog.CustomZombieSelected(customId);
		}

		public Lawn.Modding.ModZombieArchetypeDefinition[] GetCustomZombies()
		{
			System.Collections.Generic.List<Lawn.Modding.ModZombieArchetypeDefinition> list = new System.Collections.Generic.List<Lawn.Modding.ModZombieArchetypeDefinition>();
			bool seedPreview = this.mDialog != null && this.mDialog.mShowSeedPreviewCustomZombies;
			foreach (Lawn.Modding.ModZombieArchetypeDefinition d in Lawn.Modding.ModContentRegistry.GetZombieArchetypes())
			{
				if (seedPreview ? Lawn.Modding.ModAlmanacRegistry.IsZombieVisibleInSeedPreview(d) : Lawn.Modding.ModAlmanacRegistry.IsZombieVisibleInAlmanac(d)) list.Add(d);
			}
			return list.ToArray();
		}

		public void GetCustomZombiePosition(int theIndex, ref int x, ref int y)
		{
			x = theIndex % 3 * Constants.Almanac_ZombieSpace.X;
			y = this.GetCustomZombiesStartY() + theIndex / 3 * Constants.Almanac_ZombieSpace.Y;
		}

		public int CustomZombieHitTest(int x, int y)
		{
			Lawn.Modding.ModZombieArchetypeDefinition[] customs = this.GetCustomZombies();
			for (int i = 0; i < customs.Length; i++)
			{
				int cx = 0, cy = 0; this.GetCustomZombiePosition(i, ref cx, ref cy);
				if (x >= cx && y >= cy && (float)x < (float)cx + Constants.InvertAndScale(76f) && (float)y < (float)cy + Constants.InvertAndScale(76f)) return Lawn.Modding.ModContentRegistry.GetZombieArchetypeId(customs[i].Id);
			}
			return 0;
		}

		
		public ZombieType GetZombieType(int theIndex)
		{
			if (theIndex >= (int)ZombieType.NUM_ZOMBIE_TYPES)
			{
				return ZombieType.ZOMBIE_INVALID;
			}
			return (ZombieType)theIndex;
		}

		
		public ZombieType ZombieHitTest(int x, int y)
		{
			for (int i = 0; i < GameConstants.NUM_ALMANAC_ZOMBIES; i++)
			{
				if (i < (int)ZombieType.NUM_ZOMBIE_TYPES)
				{
					ZombieType zombieType = this.GetZombieType(i);
					if (zombieType != ZombieType.ZOMBIE_INVALID && this.ZombieIsShown(zombieType))
					{
						int num = 0;
						int num2 = 0;
						this.GetZombiePosition(zombieType, ref num, ref num2);
						if (x >= num && y >= num2 && (float)x < (float)num + Constants.InvertAndScale(76f) && (float)y < (float)num2 + Constants.InvertAndScale(76f))
						{
							return zombieType;
						}
					}
				}
			}
			return ZombieType.ZOMBIE_INVALID;
		}

		
		public void GetZombiePosition(ZombieType theZombieType, ref int x, ref int y)
		{
			if (theZombieType == ZombieType.ZOMBIE_BOSS)
			{
				x = Constants.Almanac_BossPosition.X;
				y = Constants.Almanac_BossPosition.Y;
				return;
			}
			if (theZombieType == ZombieType.ZOMBIE_IMP)
			{
				x = Constants.Almanac_ImpPosition.X;
				y = Constants.Almanac_ImpPosition.Y;
				return;
			}
			x = (int)((int)theZombieType % 3 * Constants.Almanac_ZombieSpace.X);
			y = (int)(5 + (int)theZombieType / 3 * Constants.Almanac_ZombieSpace.Y);
		}

		
		public bool ZombieIsShown(ZombieType theZombieType)
		{
			ZombieDefinition zombieDefinition = Zombie.GetZombieDefinition(theZombieType);
			int level = this.mDialog.mApp.mPlayerInfo.GetLevel();
			if (this.mDialog.mApp.IsTrialStageLocked() && theZombieType > ZombieType.ZOMBIE_SNORKEL)
			{
				return false;
			}
			if (theZombieType == ZombieType.ZOMBIE_YETI)
			{
				return this.mDialog.mApp.CanSpawnYetis() || this.mDialog.ZombieHasSilhouette(ZombieType.ZOMBIE_YETI);
			}
			return theZombieType <= ZombieType.ZOMBIE_BOSS && (this.mDialog.mApp.HasFinishedAdventure() || (zombieDefinition.mStartingLevel <= level && (zombieDefinition.mStartingLevel != level || (theZombieType != ZombieType.ZOMBIE_IMP && theZombieType != ZombieType.ZOMBIE_BOBSLED && theZombieType != ZombieType.ZOMBIE_BACKUP_DANCER) || AlmanacDialog.gZombieDefeated[(int)theZombieType])));
		}

		
		public override void Draw(Graphics g)
		{
			for (int i = 0; i < GameConstants.NUM_ALMANAC_ZOMBIES; i++)
			{
				ZombieType zombieType = this.GetZombieType(i);
				int num = 0;
				int num2 = 0;
				this.GetZombiePosition(zombieType, ref num, ref num2);
				if (zombieType != ZombieType.ZOMBIE_INVALID)
				{
					if (!this.ZombieIsShown(zombieType))
					{
						g.DrawImage(AtlasResources.IMAGE_ALMANAC_ZOMBIEBLANK, num, num2);
					}
					else
					{
						g.DrawImage(AtlasResources.IMAGE_ALMANAC_ZOMBIEWINDOW, num + (int)Constants.InvertAndScale(5f), num2 + (int)Constants.InvertAndScale(6f));
						ZombieType zombieType2 = zombieType;
						Graphics @new = Graphics.GetNew(g);
						@new.ClipRect(
							new TRect(num + Constants.ZombieGalleryWidget_Window_Clip.X, num2 + Constants.ZombieGalleryWidget_Window_Clip.Y, Constants.ZombieGalleryWidget_Window_Clip.Width, Constants.ZombieGalleryWidget_Window_Clip.Height)
							);
						if (this.mDialog.ZombieHasSilhouette(zombieType))
						{
							@new.SetColor(new SexyColor(0, 0, 0, 64));
							@new.SetColorizeImages(true);
						}
						this.mDialog.mApp.mReanimatorCache.DrawCachedZombie(@new, (float)(num + (int)Constants.InvertAndScale((float)AlmanacDialog.ZombieOffsets[(int)zombieType2].mX)), (float)(num2 + (int)Constants.InvertAndScale((float)AlmanacDialog.ZombieOffsets[(int)zombieType2].mY)), zombieType2);
						@new.SetColorizeImages(false);
						g.DrawImage(AtlasResources.IMAGE_ALMANAC_ZOMBIEWINDOW2, num + Constants.ZombieGalleryWidget_Window_Offset.X, num2 + Constants.ZombieGalleryWidget_Window_Offset.Y);
						@new.PrepareForReuse();
					}
				}
			}
			Lawn.Modding.ModZombieArchetypeDefinition[] customs = this.GetCustomZombies();
			for (int ci = 0; ci < customs.Length; ci++)
			{
				int cx = 0, cy = 0; this.GetCustomZombiePosition(ci, ref cx, ref cy);
				int visualType = Math.Max(0, Math.Min((int)ZombieType.ZOMBIE_BOSS, customs[ci].BaseZombieType));
				g.DrawImage(AtlasResources.IMAGE_ALMANAC_ZOMBIEWINDOW, cx + (int)Constants.InvertAndScale(5f), cy + (int)Constants.InvertAndScale(6f));
				Graphics customG = Graphics.GetNew(g);
				customG.ClipRect(new TRect(cx + Constants.ZombieGalleryWidget_Window_Clip.X, cy + Constants.ZombieGalleryWidget_Window_Clip.Y, Constants.ZombieGalleryWidget_Window_Clip.Width, Constants.ZombieGalleryWidget_Window_Clip.Height));
				this.mDialog.mApp.mReanimatorCache.DrawCachedZombie(customG, (float)(cx + (int)Constants.InvertAndScale((float)AlmanacDialog.ZombieOffsets[visualType].mX)), (float)(cy + (int)Constants.InvertAndScale((float)AlmanacDialog.ZombieOffsets[visualType].mY)), (ZombieType)visualType);
				g.DrawImage(AtlasResources.IMAGE_ALMANAC_ZOMBIEWINDOW2, cx + Constants.ZombieGalleryWidget_Window_Offset.X, cy + Constants.ZombieGalleryWidget_Window_Offset.Y);
				customG.PrepareForReuse();
			}
		}

		
		public AlmanacDialog mDialog;
	}
}
