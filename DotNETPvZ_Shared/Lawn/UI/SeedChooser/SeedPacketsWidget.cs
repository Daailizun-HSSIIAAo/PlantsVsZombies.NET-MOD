using System;
using Sexy;

namespace Lawn
{
	
	internal class SeedPacketsWidget : Widget
	{
		
		public SeedPacketsWidget(LawnApp theApp, int theNumberOfRows, bool theIsImitaters, SeedPacketsWidgetListener theListener)
		{
			this.mApp = theApp;
			this.mListener = theListener;
			this.mImitaters = theIsImitaters;
this.mRows = theNumberOfRows;
int[] customSeeds = Lawn.Modding.ModContentRegistry.GetCustomPlantSeedTypes();
if (customSeeds.Length > 0)
{
// 自定义植物使用连续槽位（紧接原版 0..47 后），不按全局 SeedType 100+ 直接算行号，
// 否则会留下几十行空白并让滚动/定位异常。
int neededRows = (48 + customSeeds.Length + 3) / 4;
if (neededRows > this.mRows)
{
this.mRows = neededRows;
}
}
this.mWidth = 4 * Constants.SMALL_SEEDPACKET_WIDTH + 3 * Constants.SEED_PACKET_HORIZ_GAP;
			this.mHeight = Constants.SMALL_SEEDPACKET_HEIGHT * this.mRows + (this.mRows - 1) * Constants.SEED_PACKET_VERT_GAP;
		}

		
		public void GetSeedPosition(SeedType theSeedType, ref int theX, ref int theY)
		{
			int slot = (int)theSeedType;
			if (slot >= Lawn.Modding.ModContentLimits.SeedBase)
			{
				int idx = System.Array.IndexOf(Lawn.Modding.ModContentRegistry.GetCustomPlantSeedTypes(), slot);
				if (idx < 0) { theX = -10000; theY = -10000; return; }
				slot = 48 + idx;
			}
			theX = (int)(slot % 4 * (Constants.SMALL_SEEDPACKET_WIDTH + Constants.SEED_PACKET_HORIZ_GAP));
			theY = (int)(slot / 4 * (Constants.SMALL_SEEDPACKET_HEIGHT + Constants.SEED_PACKET_VERT_GAP));
		}

		
		public override void Dispose()
		{
		}

		private SeedType mModPressSeed = SeedType.SEED_NONE;
		private int mModPressTicks;
		private bool mModPressLongFired;
		private bool mModPressActive;

		public override void MouseDown(int x, int y, int theClickCount)
		{
			base.MouseDown(x, y, theClickCount);
			this.mModPressSeed = this.GetModSeedAt(x, y);
			this.mModPressTicks = 0;
			this.mModPressLongFired = false;
			this.mModPressActive = this.mModPressSeed != SeedType.SEED_NONE;
		}

		internal void UpdateModLongPress(bool theStillDown, int theGlobalX, int theGlobalY)
		{
			if (!this.mModPressActive) return;
			if (!theStillDown) return; // 由 MouseUp 清理；若释放事件丢失则下次按下重置
			this.mModPressTicks++;
			if (!this.mModPressLongFired && this.mModPressTicks >= Lawn.Modding.ModPlantFormSwitch.LongPressTicks)
			{
				this.mModPressLongFired = true;
				SeedChooserScreen screen = this.mListener as SeedChooserScreen;
				if (screen != null) screen.HandleModLoadoutLongPress(this.mModPressSeed);
			}
		}

		private SeedType GetModSeedAt(int x, int y)
		{
			if (x < 0) x = 0;
			if (y < 0) y = 0;
			int col = x / (Constants.SMALL_SEEDPACKET_WIDTH + Constants.SEED_PACKET_HORIZ_GAP);
			if (col > 3) col = 3;
			int row = y / (Constants.SMALL_SEEDPACKET_HEIGHT + Constants.SEED_PACKET_VERT_GAP);
			int slot = row * 4 + col;
			if (slot >= 48)
			{
				int[] customSeeds = Lawn.Modding.ModContentRegistry.GetCustomPlantSeedTypes();
				int customIndex = slot - 48;
				if (customIndex < 0 || customIndex >= customSeeds.Length) return SeedType.SEED_NONE;
				return (SeedType)customSeeds[customIndex];
			}
			return (SeedType)slot;
		}

		public override void MouseUp(int x, int y, int theClickCount)
		{
			this.mModPressActive = false;
			this.mModPressTicks = 0;
			this.mModPressLongFired = false;
			if (x < 0)
			{
				x = 0;
			}
			if (y < 0)
			{
				y = 0;
			}
			int num = x / (Constants.SMALL_SEEDPACKET_WIDTH + Constants.SEED_PACKET_HORIZ_GAP);
			if (num > 3)
			{
				num = 3;
			}
			if (num < 0)
			{
				num = 0;
			}
			int num2 = y / (Constants.SMALL_SEEDPACKET_HEIGHT + Constants.SEED_PACKET_VERT_GAP);
			int slot = num2 * 4 + num;
			SeedType clickedSeed;
			if (slot >= 48)
			{
				// 自定义植物在网格中紧跟原版 0..47 使用连续槽位绘制；点击时反查真实 SeedType，不能把槽位 48 当成原版模仿者。
				int[] customSeeds = Lawn.Modding.ModContentRegistry.GetCustomPlantSeedTypes();
				int customIndex = slot - 48;
				if (customIndex < 0 || customIndex >= customSeeds.Length) return;
				clickedSeed = (SeedType)customSeeds[customIndex];
			}
			else
			{
				clickedSeed = (SeedType)slot;
			}
			this.mListener.SeedSelected(clickedSeed);
		}

		
		public void DrawPackets(Graphics g, bool theDrawCost, bool theDrawBackground)
		{
			int num = 44;
			if (this.mRows >= 12)
			{
				num = 48;
			}
			for (int i = 0; i < num; i++)
			{
				int num2 = 0;
				int num3 = 0;
				SeedType seedType = (SeedType)i;
				this.GetSeedPosition(seedType, ref num2, ref num3);
				if (seedType != SeedType.SEED_IMITATER)
				{
					if (this.mApp.HasSeedType(seedType))
					{
						ChosenSeed chosenSeed = this.mApp.mSeedChooserScreen.mChosenSeeds[i];
						if (chosenSeed.mSeedState != ChosenSeedState.SEED_IN_CHOOSER)
						{
							if (this.mImitaters)
							{
								SeedPacket.DrawSmallSeedPacket(g, (float)num2, (float)num3, SeedType.SEED_IMITATER, seedType, 0f, 255, theDrawCost, false, theDrawBackground, theDrawBackground, chosenSeed.mModEntryFormIndex);
							}
							else
							{
								SeedPacket.DrawSmallSeedPacket(g, (float)num2, (float)num3, seedType, SeedType.SEED_NONE, 0f, 55, theDrawCost, false, theDrawBackground, theDrawBackground, chosenSeed.mModEntryFormIndex);
							}
						}
					}
					else
					{
						g.DrawImage(AtlasResources.IMAGE_SEEDPACKETSILHOUETTE, num2, num3);
					}
				}
			}
			// 自定义植物被选中/飞行后也要像原版植物一样留在原位置显示暗色占位格，
			// 而不是直接从选卡网格消失。此处第一遍绘制占位，下面 selectable 循环绘制可选中的亮色卡牌。
			foreach (int customSeedValue in Lawn.Modding.ModContentRegistry.GetCustomPlantSeedTypes())
			{
				SeedType customSeed = (SeedType)customSeedValue;
				int customX = 0, customY = 0;
				this.GetSeedPosition(customSeed, ref customX, ref customY);
				if (!this.mApp.HasSeedType(customSeed))
				{
					g.DrawImage(AtlasResources.IMAGE_SEEDPACKETSILHOUETTE, customX, customY);
					continue;
				}
				ChosenSeed customChosen = this.mApp.mSeedChooserScreen.mChosenSeeds[customSeedValue];
				if (customChosen.mSeedState == ChosenSeedState.SEED_IN_CHOOSER) continue;
				if (this.mImitaters)
				{
					SeedPacket.DrawSmallSeedPacket(g, (float)customX, (float)customY, SeedType.SEED_IMITATER, customSeed, 0f, 255, theDrawCost, false, theDrawBackground, theDrawBackground, customChosen.mModEntryFormIndex);
				}
				else
				{
					SeedPacket.DrawSmallSeedPacket(g, (float)customX, (float)customY, customSeed, SeedType.SEED_NONE, 0f, 55, theDrawCost, false, theDrawBackground, theDrawBackground, customChosen.mModEntryFormIndex);
				}
			}
foreach (int j in Lawn.Modding.ModContentRegistry.GetSelectableSeedTypes())
{
				SeedType theSeedType = (SeedType)j;
				if (this.mApp.HasSeedType(theSeedType))
				{
					ChosenSeed chosenSeed2 = this.mApp.mSeedChooserScreen.mChosenSeeds[j];
					if (chosenSeed2.mSeedState != ChosenSeedState.SEED_FLYING_TO_CHOOSER && chosenSeed2.mSeedState != ChosenSeedState.SEED_FLYING_TO_BANK && chosenSeed2.mSeedState != ChosenSeedState.SEED_PACKET_HIDDEN && chosenSeed2.mSeedState == ChosenSeedState.SEED_IN_CHOOSER)
					{
						bool flag = false;
						uint num4 = this.mApp.mSeedChooserScreen.SeedNotRecommendedToPick(chosenSeed2.mSeedType);
						if (num4 != 0U)
						{
							flag = true;
						}
						else if (this.mApp.mSeedChooserScreen.SeedNotAllowedToPick(chosenSeed2.mSeedType))
						{
							flag = true;
						}
						else if (this.mApp.mSeedChooserScreen.SeedNotAllowedDuringTrial(chosenSeed2.mSeedType))
						{
							flag = true;
						}
						int num5 = 0;
						int num6 = 0;
						this.GetSeedPosition(chosenSeed2.mSeedType, ref num5, ref num6);
						float num7 = (float)(flag ? 115 : 255);
						if (this.mImitaters)
						{
							SeedPacket.DrawSmallSeedPacket(g, (float)num5, (float)num6, SeedType.SEED_IMITATER, chosenSeed2.mSeedType, 0f, (int)num7, theDrawCost, false, theDrawBackground, theDrawBackground, chosenSeed2.mModEntryFormIndex);
						}
						else
						{
							SeedPacket.DrawSmallSeedPacket(g, (float)num5, (float)num6, chosenSeed2.mSeedType, chosenSeed2.mImitaterType, 0f, (int)num7, theDrawCost, false, theDrawBackground, theDrawBackground, chosenSeed2.mModEntryFormIndex);
}
}
				}
			}
		}

		
		public override void Draw(Graphics g)
		{
			g.HardwareClip();
			this.DrawPackets(g, false, true);
			this.DrawPackets(g, true, false);
			g.EndHardwareClip();
		}

		
		public LawnApp mApp;

		
		public int mRows;

		
		public bool mImitaters;

		
		public SeedPacketsWidgetListener mListener;
	}
}
