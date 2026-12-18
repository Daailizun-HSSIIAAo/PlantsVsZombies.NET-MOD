using System;
using Sexy;

namespace Lawn
{
	
	internal class PlantGalleryWidget : Widget
	{
		
		public PlantGalleryWidget(AlmanacDialog theDialog)
		{
			this.mDialog = theDialog;
			this.mWidth = Constants.PlantGallerySize.X;
			this.mHeight = Constants.PlantGallerySize.Y;
			int extra = Lawn.Modding.ModContentRegistry.GetCustomPlantSeedTypes().Length;
			if (extra > 0) this.mHeight += ((extra + 3) / 4) * (Constants.SMALL_SEEDPACKET_HEIGHT + Constants.Almanac_SeedSpace.Y);
		}

		
		public override void MouseUp(int x, int y, int theClickCount)
		{
			SeedType seedType = this.SeedHitTest(x, y);
			if (seedType != SeedType.SEED_NONE)
			{
				this.mDialog.PlantSelected(seedType);
			}
		}

		
		public SeedType SeedHitTest(int x, int y)
		{
			for (int i = 0; i < GameConstants.NUM_ALMANAC_SEEDS; i++)
			{
				SeedType seedType = (SeedType)i;
				if (this.mDialog.mApp.HasSeedType(seedType))
				{
					int num = 0;
					int num2 = 0;
					this.GetSeedPosition(seedType, ref num, ref num2);
					int small_SEEDPACKET_WIDTH = Constants.SMALL_SEEDPACKET_WIDTH;
					int small_SEEDPACKET_HEIGHT = Constants.SMALL_SEEDPACKET_HEIGHT;
					if (x >= num && y >= num2 && x < num + small_SEEDPACKET_WIDTH && y < num2 + small_SEEDPACKET_HEIGHT)
					{
						return seedType;
					}
				}
			}
			int[] customSeeds = Lawn.Modding.ModContentRegistry.GetCustomPlantSeedTypes();
			for (int ci = 0; ci < customSeeds.Length; ci++)
			{
				SeedType customSeed = (SeedType)customSeeds[ci];
				int cx = 0, cy = 0;
				this.GetSeedPosition(customSeed, ref cx, ref cy);
				int cw = Constants.SMALL_SEEDPACKET_WIDTH;
				int ch = Constants.SMALL_SEEDPACKET_HEIGHT;
				if (x >= cx && y >= cy && x < cx + cw && y < cy + ch) return customSeed;
			}
			return SeedType.SEED_NONE;
		}

		
		public void GetSeedPosition(SeedType theSeedType, ref int x, ref int y)
		{
			if (theSeedType == SeedType.SEED_IMITATER)
			{
				x = Constants.Almanac_ImitatorPosition.X;
				y = Constants.Almanac_ImitatorPosition.Y;
				return;
			}
			if ((int)theSeedType >= Lawn.Modding.ModContentLimits.SeedBase)
			{
				int idx = System.Array.IndexOf(Lawn.Modding.ModContentRegistry.GetCustomPlantSeedTypes(), (int)theSeedType);
				if (idx < 0) { x = -10000; y = -10000; return; }
				int slot = GameConstants.NUM_ALMANAC_SEEDS + idx;
				x = (int)(Constants.Almanac_SeedOffset.X + slot % 4 * (Constants.SMALL_SEEDPACKET_WIDTH + Constants.Almanac_SeedSpace.X));
				y = (int)(Constants.Almanac_SeedOffset.X + slot / 4 * (Constants.SMALL_SEEDPACKET_HEIGHT + Constants.Almanac_SeedSpace.Y));
				return;
			}
			x = (int)(Constants.Almanac_SeedOffset.X + (int)theSeedType % 4 * (Constants.SMALL_SEEDPACKET_WIDTH + Constants.Almanac_SeedSpace.X));
			y = (int)(Constants.Almanac_SeedOffset.X + (int)theSeedType / 4 * (Constants.SMALL_SEEDPACKET_HEIGHT + Constants.Almanac_SeedSpace.Y));
		}

		
		public override void Draw(Graphics g)
		{
			g.HardwareClip();
			bool flag = false;
			bool flag2 = true;
			for (int i = 0; i < 2; i++)
			{
				for (int j = 0; j < GameConstants.NUM_ALMANAC_SEEDS; j++)
				{
					SeedType seedType = (SeedType)j;
					int num = 0;
					int num2 = 0;
					this.GetSeedPosition(seedType, ref num, ref num2);
					if (!this.mDialog.mApp.HasSeedType(seedType))
					{
						g.DrawImage(AtlasResources.IMAGE_ALMANAC_PLANTBLANK, num, num2);
					}
					else
					{
						SeedPacket.DrawSmallSeedPacket(g, (float)num, (float)num2, seedType, SeedType.SEED_NONE, 0f, 255, seedType != SeedType.SEED_IMITATER && flag, false, flag2, seedType != SeedType.SEED_IMITATER && flag2);
					}
				}
				flag = true;
				flag2 = false;
			}
			int[] customSeeds = Lawn.Modding.ModContentRegistry.GetCustomPlantSeedTypes();
			for (int ci = 0; ci < customSeeds.Length; ci++)
			{
				SeedType customSeed = (SeedType)customSeeds[ci];
				int cx = 0, cy = 0;
				this.GetSeedPosition(customSeed, ref cx, ref cy);
				SeedPacket.DrawSmallSeedPacket(g, (float)cx, (float)cy, customSeed, SeedType.SEED_NONE, 0f, 255, true, false, true, true);
			}
			g.EndHardwareClip();
		}

		
		public AlmanacDialog mDialog;
	}
}
