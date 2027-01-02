using System;
using Sexy;
using Sexy.TodLib;

namespace Lawn
{
	
	internal class SeedPacket : GameObject
	{
		
		public SeedPacket()
		{
			this.mPacketType = SeedType.SEED_NONE;
			this.mImitaterType = SeedType.SEED_NONE;
			this.mIndex = -1;
			this.mWidth = Constants.SMALL_SEEDPACKET_WIDTH;
			this.mHeight = Constants.SMALL_SEEDPACKET_HEIGHT;
			this.mRefreshCounter = 0;
			this.mRefreshTime = 0;
			this.mRefreshing = false;
			this.mActive = true;
			this.mOffsetY = 0;
			this.mSlotMachineCountDown = 0;
			this.mSlotMachiningNextSeed = SeedType.SEED_NONE;
			this.mSlotMachiningPosition = 0f;
			this.mTimesUsed = 0;
			this.mPosScaled = false;
			this.mModEntryFormIndex = 0;
		}

		/// <summary>选卡阶段长按选定、带入关卡的入场形态索引；随 SeedBank 存档持久化。默认0。</summary>
		public int mModEntryFormIndex;
		/// <summary>官方关卡内卡槽手势仲裁瞬态：按下中/按住 tick/已触发长按（不存档；只影响卡槽，不影响已种下植物）。</summary>
		private bool mModBankPointerDown;
		private int mModBankPointerHoldTicks;
		private bool mModBankPointerLongFired;

		public override bool SaveToFile(Sexy.Buffer b)
		{
			return this.SaveToFile(b, false);
		}

		internal bool SaveToFile(Sexy.Buffer b, bool theIncludeLoadoutVariant)
		{
			try
			{
				base.SaveToFile(b);
				b.WriteBoolean(this.mActive);
				b.WriteLong((int)this.mImitaterType);
				b.WriteLong(this.mIndex);
				b.WriteLong(this.mOffsetY);
				b.WriteLong((int)this.mPacketType);
				b.WriteLong(this.mRefreshCounter);
				b.WriteBoolean(this.mRefreshing);
				b.WriteLong(this.mRefreshTime);
				b.WriteLong(this.mSlotMachineCountDown);
				b.WriteLong((int)this.mSlotMachiningNextSeed);
				b.WriteFloat(this.mSlotMachiningPosition);
				b.WriteLong(this.mTimesUsed);
				if (theIncludeLoadoutVariant) b.WriteLong(this.mModEntryFormIndex);
			}
			catch (Exception ex)
			{
				string message = ex.Message;
				return false;
			}
			return true;
		}

		
		public override bool LoadFromFile(Sexy.Buffer b)
		{
			return this.LoadFromFile(b, false);
		}

		internal bool LoadFromFile(Sexy.Buffer b, bool theHasLoadoutVariant)
		{
			try
			{
				base.LoadFromFile(b);
				this.mActive = b.ReadBoolean();
				this.mImitaterType = (SeedType)b.ReadLong();
				this.mIndex = b.ReadLong();
				this.mOffsetY = b.ReadLong();
				this.mPacketType = (SeedType)b.ReadLong();
				this.mRefreshCounter = b.ReadLong();
				this.mRefreshing = b.ReadBoolean();
				this.mRefreshTime = b.ReadLong();
				this.mSlotMachineCountDown = b.ReadLong();
				this.mSlotMachiningNextSeed = (SeedType)b.ReadLong();
				this.mSlotMachiningPosition = b.ReadFloat();
				this.mTimesUsed = b.ReadLong();
				this.mModEntryFormIndex = theHasLoadoutVariant ? b.ReadLong() : 0;
			}
			catch (Exception ex)
			{
				string message = ex.Message;
				return false;
			}
			return true;
		}

		
		public void Update()
		{
			if (this.mApp.mGameScene != GameScenes.SCENE_PLAYING)
			{
				return;
			}
			if (this.mPacketType == SeedType.SEED_NONE)
			{
				return;
			}
			// 失焦/输入异常可能让“已从卡槽拿起”的卡停留为 mActive=false 但 mRefreshing=false、mRefreshTime=0。
			// 这种状态不是正常冷却：只要鼠标已不再持有该卡，就恢复可用，避免永久灰槽。真实冷却/槽位机/传送带不受影响。
			if (!this.mActive && !this.mRefreshing && this.mRefreshTime == 0 && this.mSlotMachineCountDown == 0
				&& this.mBoard != null && !this.mBoard.HasConveyorBeltSeedBank() && !this.mApp.IsSlotMachineLevel())
			{
				CursorObject cursor = this.mBoard.mCursorObject;
				bool heldByCursor = cursor != null && cursor.mCursorType == CursorType.CURSOR_TYPE_PLANT_FROM_BANK && cursor.mSeedBankIndex == this.mIndex;
				if (!heldByCursor) this.Activate();
			}
			if (this.mModBankPointerDown) this.UpdateModBankPointerLongPress();
			if (this.mBoard.mMainCounter == 0)
			{
				this.FlashIfReady();
			}
			if (!this.mActive && this.mRefreshing)
			{
				this.mRefreshCounter++;
				if (this.mRefreshCounter > this.mRefreshTime)
				{
					this.mRefreshCounter = 0;
					this.mRefreshing = false;
					this.Activate();
					this.FlashIfReady();
				}
			}
			if (this.mSlotMachineCountDown > 0)
			{
				this.mSlotMachineCountDown--;
				float num = TodCommon.TodAnimateCurveFloat(400, 0, this.mSlotMachineCountDown, 6f, 2f, TodCurves.CURVE_LINEAR);
				this.mSlotMachiningPosition += num * 0.01f;
				if (this.mSlotMachiningPosition >= 1f)
				{
					this.mPacketType = this.mSlotMachiningNextSeed;
					if (this.mSlotMachineCountDown == 0)
					{
						this.mSlotMachiningPosition = 0f;
						this.Activate();
						return;
					}
					this.mSlotMachiningPosition -= 1f;
					this.PickNextSlotMachineSeed();
					return;
				}
				else if (this.mSlotMachineCountDown == 0)
				{
					this.mSlotMachineCountDown = 1;
				}
			}
		}

		
		/// <summary>高级暂停交互专用：只推进多形态卡槽的指针按下/长按/松开判定，不推进冷却、刷新、槽位机滚动或其他计时。</summary>
		internal void UpdateInteractionOnly()
		{
			if (this.mModBankPointerDown) this.UpdateModBankPointerLongPress();
		}

		public void DrawBackground(Graphics g)
		{
			float num = 0f;
			int theGrayness = 255;
			if (this.mBoard.mCursorObject.mCursorType != CursorType.CURSOR_TYPE_PLANT_FROM_BANK || this.mBoard.mCursorObject.mSeedBankIndex != this.mIndex)
			{
				this.GetGraynessAndDarkness(ref theGrayness, ref num);
			}
			if (this.mApp.IsSlotMachineLevel())
			{
				TRect trect = this.mApp.mBoard.mChallenge.SlotMachineRect();
				int num2 = trect.mY + Constants.Challenge_SlotMachine_Y_Offset;
				float num3 = 0.9f;
				int challenge_SlotMachine_ClipHeight = Constants.Challenge_SlotMachine_ClipHeight;
				float num4 = (float)AtlasResources.IMAGE_SEEDPACKETS.GetCelWidth() * num3;
				int num5 = num2 - Constants.Challenge_SlotMachine_Y_Pos + TodCommon.FloatRoundToInt(this.mSlotMachiningPosition * (float)(-(float)challenge_SlotMachine_ClipHeight));
				Graphics @new = Graphics.GetNew(g);
				@new.mTransY = 0;
				@new.mTransX = this.mBoard.mX;
				int challenge_SlotMachine_Gap = Constants.Challenge_SlotMachine_Gap;
				int num6 = trect.mX + Constants.Challenge_SlotMachine_Offset + this.mIndex * TodCommon.FloatRoundToInt((float)challenge_SlotMachine_Gap + num4);
				int challenge_SlotMachine_Shadow_Offset = Constants.Challenge_SlotMachine_Shadow_Offset;
				@new.ClipRect(num6, num2, (int)num4, challenge_SlotMachine_ClipHeight);
				@new.HardwareClip();
				if (this.mSlotMachineCountDown > 0)
				{
					this.DrawSeedPacketSlotMachine(@new, (float)num6, (float)num5, this.mPacketType, SeedType.SEED_NONE, theGrayness, num3);
					this.DrawSeedPacketSlotMachine(@new, (float)num6, (float)num5 + (float)AtlasResources.IMAGE_SEEDPACKETS.GetCelHeight() * num3 - (float)challenge_SlotMachine_Shadow_Offset, this.mSlotMachiningNextSeed, SeedType.SEED_NONE, theGrayness, num3);
				}
				else
				{
					this.DrawSeedPacketSlotMachine(@new, (float)num6, (float)num5, this.mPacketType, SeedType.SEED_NONE, theGrayness, num3);
				}
				@new.EndHardwareClip();
				@new.PrepareForReuse();
				return;
			}
			bool theDrawCostBackground = !this.mBoard.HasConveyorBeltSeedBank() && !this.mApp.IsSlotMachineLevel();
			SeedPacket.DrawSmallSeedPacket(g, 0f, (float)this.mOffsetY, this.mPacketType, this.mImitaterType, 0f, theGrayness, false, true, true, theDrawCostBackground, this.mModEntryFormIndex);
		}

		
		public void Draw(Graphics g)
		{
			if (this.mBoard.HasConveyorBeltSeedBank() || this.mApp.IsSlotMachineLevel())
			{
				return;
			}
			SeedPacket.DrawSmallSeedPacket(g, 0f, (float)this.mOffsetY, this.mPacketType, this.mImitaterType, 0f, 255, true, true, false, false, this.mModEntryFormIndex);
		}

		
		public void DrawOverlay(Graphics g)
		{
			float thePercentDark = 0f;
			int theGrayness = 255;
			bool flag = this.mBoard.mCursorObject.mCursorType == CursorType.CURSOR_TYPE_PLANT_FROM_BANK && this.mBoard.mCursorObject.mSeedBankIndex == this.mIndex;
			if (!flag)
			{
				this.GetGraynessAndDarkness(ref theGrayness, ref thePercentDark);
			}
			if (this.mSlotMachineCountDown > 0)
			{
				int num = TodCommon.FloatRoundToInt(this.mSlotMachiningPosition * (float)(-(float)this.mHeight));
				Graphics @new = Graphics.GetNew(g);
				@new.ClipRect(0, 0, this.mWidth, this.mHeight);
				SeedPacket.DrawSmallSeedPacket(@new, 0f, (float)num, this.mPacketType, SeedType.SEED_NONE, 0f, 128, false, false, false, false);
				SeedPacket.DrawSmallSeedPacket(@new, 0f, (float)(num + this.mHeight), this.mSlotMachiningNextSeed, SeedType.SEED_NONE, 0f, 128, false, false, false, false);
				@new.PrepareForReuse();
				return;
			}
			SeedPacket.DrawSmallSeedPacket(g, 0f, (float)this.mOffsetY, this.mPacketType, this.mImitaterType, thePercentDark, theGrayness, false, true, false, false, this.mModEntryFormIndex);
			if (flag)
			{
				g.DrawImage(AtlasResources.IMAGE_SELECTED_PACKET,
					(int)Math.Round(Constants.SeedPacket_Selector_Pos.X * g.mScaleX),
					(int)Math.Round(this.mOffsetY - Constants.SeedPacket_Selector_Pos.Y * g.mScaleY));
			}
		}

		
		internal static void DrawSeedType(Graphics g, float x, float y, SeedType theSeedType, SeedType theImitaterType)
		{
			Plant.DrawSeedType(g, theSeedType, theImitaterType, DrawVariation.VARIATION_NORMAL, x, y);
		}

		
		/// <summary>
		/// 卡槽右下角阳光弧形底板/数字的实际屏幕矩形（相对卡片左上角，按 g 的缩放系数整体缩放）。
		/// Graphics.SetScale 只缩放 DrawImage 的宽高而不缩放坐标，TodDrawString 更完全忽略 g 缩放，
		/// 因此弧形底板与阳光数字的偏移、尺寸都必须显式乘 uiScaleX/Y，才能与卡面一起缩小。
		/// </summary>
		internal static TRect ComputeCostSlotRect(float x, float y, float uiScaleX, float uiScaleY)
		{
			float sx = uiScaleX > 0f ? uiScaleX : 1f;
			float sy = uiScaleY > 0f ? uiScaleY : 1f;
			float costUx = Constants.SMALL_SEEDPACKET_WIDTH / 81f, costUy = Constants.SMALL_SEEDPACKET_HEIGHT / 52f;
			return new TRect(
				(int)Math.Round(x + 45f * costUx * sx),
				(int)Math.Round(y + 28f * costUy * sy),
				Math.Max(1, (int)Math.Round(35f * costUx * sx)),
				Math.Max(1, (int)Math.Round(22f * costUy * sy)));
		}

		/// <summary>
		/// 冷却暗化遮罩传给 FillRect 的逻辑矩形（未乘 g.mScaleX/Y）。Graphics.FillRect 内部调用 DrawImage，
		/// 会在 PrepareRectsForClipping 中再乘一次 mScaleX/mScaleY，故调用方严禁预先乘 uiScale，否则遮罩按 scale² 缩小。
		/// </summary>
		internal static TRect ComputeCooldownLogicalRect(float x, float y, float thePercentDark)
		{
			float p = Math.Max(0f, Math.Min(1f, thePercentDark));
			int h = TodCommon.FloatRoundToInt((float)Constants.SMALL_SEEDPACKET_HEIGHT * p) + 2;
			return new TRect((int)x, (int)y, Constants.SMALL_SEEDPACKET_WIDTH, h);
		}

		public static void DrawSmallSeedPacket(Graphics g, float x, float y, SeedType theSeedType, SeedType theImitaterType, float thePercentDark, int theGrayness, bool theDrawCost, bool theUseCurrentCost, bool theDrawBackground, bool theDrawCostBackground, int theFormIndex = 0)
		{
			float uiScaleX = g.mScaleX > 0f ? g.mScaleX : 1f;
			float uiScaleY = g.mScaleY > 0f ? g.mScaleY : 1f;
			SeedType seedType = theSeedType;
			if (theSeedType == SeedType.SEED_IMITATER && theImitaterType != SeedType.SEED_NONE)
			{
				seedType = theImitaterType;
			}
			if (seedType == SeedType.SEED_LEFTPEATER)
			{
				seedType = SeedType.SEED_SPROUT;
			}
			if (Lawn.Modding.ModContentRegistry.IsCustomPlant((int)seedType))
			{
				seedType = (SeedType)Lawn.Modding.ModContentRegistry.GetVisualSeedType((int)seedType);
			}
			g.SetDrawMode(Graphics.DrawMode.DRAWMODE_NORMAL);
			g.SetColor(new SexyColor(255, 255, 255, 255));
			if (theGrayness != 255)
			{
				g.SetColor(new SexyColor(theGrayness, theGrayness, theGrayness));
				g.SetColorizeImages(true);
			}
			else if (thePercentDark > 0f)
			{
				g.SetColor(new SexyColor(128, 128, 128, 255));
				g.SetColorizeImages(true);
			}
			if (theDrawBackground)
			{
				if (theSeedType == SeedType.SEED_SLOT_MACHINE_SUN)
				{
					g.DrawImage(AtlasResources.IMAGE_SEEDPACKET_SUN, x, y);
				}
				else if (theSeedType == SeedType.SEED_SLOT_MACHINE_DIAMOND)
				{
					g.DrawImage(AtlasResources.IMAGE_SEEDPACKET_DIAMOND, x, y);
				}
				else if (theSeedType == SeedType.SEED_ZOMBIQUARIUM_SNORKEL)
				{
					g.DrawImage(AtlasResources.IMAGE_SEEDPACKET_ZOMBIEQUARIUM, x, y);
				}
				else if (theSeedType == SeedType.SEED_ZOMBIQUARIUM_TROPHY)
				{
					g.DrawImage(AtlasResources.IMAGE_SEEDPACKET_TROPHY, x, y);
				}
				else if (theSeedType == SeedType.SEED_BEGHOULED_BUTTON_SHUFFLE)
				{
					g.DrawImage(AtlasResources.IMAGE_SEEDPACKET_SHUFFLE, x, y);
				}
				else if (theSeedType == SeedType.SEED_BEGHOULED_BUTTON_CRATER)
				{
					g.DrawImage(AtlasResources.IMAGE_SEEDPACKET_CRATER, x, y);
				}
				else if (GlobalStaticVars.gLawnApp.IsIZombieLevel())
				{
					SeedPacket.DrawIZombieSeedPacket(GlobalStaticVars.gLawnApp, g, x, y, seedType, thePercentDark, theGrayness, theDrawCost, theUseCurrentCost, theDrawBackground, theDrawCostBackground);
				}
				else
				{
					Lawn.Modding.ModSeedPacketContext styleContext = Lawn.Modding.ModSeedPacketStyleRegistry.CreateContext(
						theSeedType, seedType, theImitaterType, thePercentDark, theGrayness, theDrawBackground, theDrawCostBackground, theFormIndex);
					if (!Lawn.Modding.ModSeedPacketStyleRegistry.DrawBackground(g, x, y, styleContext))
						g.DrawImageCel(AtlasResources.IMAGE_SEEDPACKETS, (int)x, (int)y, (int)seedType);
					if (theSeedType == SeedType.SEED_IMITATER)
					{
						g.SetColor(new SexyColor(0, 255, 0, 128));
						// FillRect 内部走 DrawImage，宽高会自动乘 g.mScaleX/Y；传未缩放的逻辑尺寸，避免二次缩放。
						g.FillRect((int)x, (int)y, Constants.SMALL_SEEDPACKET_WIDTH, Constants.SMALL_SEEDPACKET_HEIGHT);
					}
				}
			}
			// 卡槽实测可见区域 80×50，右下角阳光显示区 35×22，相对卡槽左上角偏移 (45,28)。
			// 运行时绘制/命中单元为 81×52，按该基准等比换算；弧形底板与阳光文字共用缩放后的同一矩形，避免两者错位。
			float costUx = Constants.SMALL_SEEDPACKET_WIDTH / 81f, costUy = Constants.SMALL_SEEDPACKET_HEIGHT / 52f;
			TRect costSlot = ComputeCostSlotRect(x, y, uiScaleX, uiScaleY);
			int costSlotX = costSlot.mX, costSlotY = costSlot.mY;
			int costSlotW = costSlot.mWidth, costSlotH = costSlot.mHeight;
			if (theDrawCostBackground)
			{
				Image theImage;
				if (theSeedType == SeedType.SEED_IMITATER)
				{
					theImage = AtlasResources.IMAGE_SEEDPACKETS_GRAY_TAB;
				}
				else if (theSeedType < SeedType.SEED_GATLINGPEA)
				{
					theImage = AtlasResources.IMAGE_SEEDPACKETS_GREEN_TAB;
				}
				else
				{
					theImage = AtlasResources.IMAGE_SEEDPACKETS_PURPLE_TAB;
				}
				// 原版底板 33×20，按实测阳光区 35×22 放在右下角；DrawImage 本身会再乘 g.mScaleX/Y。
				g.DrawImage(theImage, costSlotX, costSlotY,
					Math.Max(1, (int)Math.Round(35f * costUx)), Math.Max(1, (int)Math.Round(22f * costUy)));
			}
			if (thePercentDark > 0f)
			{
				// 冷却暗化遮罩：FillRect -> DrawImage 会在 PrepareRectsForClipping 中把宽高乘一次 g.mScaleX/Y，
				// 而坐标 x/y（mScaleOrigX/Y=0 时）不乘缩放。因此这里必须传未缩放的逻辑宽高，由 Graphics 统一缩放一次，
				// 与卡面 DrawImageCel / 自定义皮肤的 destW/destH 完全重合。
				TRect cd = ComputeCooldownLogicalRect(x, y, thePercentDark);
				g.SetColor(new SexyColor(0, 0, 0, 150));
				g.FillRect(cd.mX, cd.mY, cd.mWidth, cd.mHeight);
			}
			if (theDrawCost)
			{
				string text = string.Empty;
				if (((LawnApp)GlobalStaticVars.gSexyAppBase).mBoard != null && ((LawnApp)GlobalStaticVars.gSexyAppBase).mBoard.PlantUsesAcceleratedPricing(seedType))
				{
					if (theUseCurrentCost)
					{
						text = ((LawnApp)GlobalStaticVars.gSexyAppBase).mBoard.GetCurrentPlantCost(theSeedType, theImitaterType).ToString();
					}
					else
					{
						int cost = Plant.GetCost(theSeedType, theImitaterType);
						text = Common.StrFormat_(TodStringFile.TodStringTranslate("[SEED_PACKET_COST_PLUS]"), cost);
					}
				}
				else
				{
					int cost2 = Plant.GetCost(theSeedType, theImitaterType);
					text = LawnApp.ToString(cost2);
				}
				GlobalStaticVars.mGlobalContent.SetLocalizeFont(Loc_Font.kArial);
				Font costFont = Resources.FONT_PICO129;
				// 无论原版位图字体还是资源包替换字体，都按实际宽高适配到与弧形底板相同的阳光区，水平、垂直居中。
				int costPadX = Math.Max(1, costSlotW / 16), costPadY = Math.Max(1, costSlotH / 12);
				int costInnerW = Math.Max(1, costSlotW - costPadX * 2), costInnerH = Math.Max(1, costSlotH - costPadY * 2);
				int costMeasuredW = Math.Max(1, costFont.StringWidth(text)), costMeasuredH = Math.Max(1, costFont.GetHeight());
				float costFit = Math.Min(1f, Math.Min((float)costInnerW / costMeasuredW, (float)costInnerH / costMeasuredH));
				int costDrawW = (int)Math.Round(costMeasuredW * costFit), costDrawH = (int)Math.Round(costMeasuredH * costFit);
				int costDrawX = costSlotX + (costSlotW - costDrawW) / 2, costDrawY = costSlotY + (costSlotH - costDrawH) / 2;
				TodCommon.TodDrawString(g, text, costDrawX, costDrawY, costFont, SexyColor.Black, DrawStringJustification.DS_ALIGN_LEFT, costFit);
			}
			g.SetColorizeImages(false);
		}

		
		private static void DrawIZombieSeedPacket(LawnApp theApp, Graphics g, float x, float y, SeedType aSeedType, float thePercentDark, int theGrayness, bool theDrawCost, bool theUseCurrentCost, bool theDrawBackground, bool theDrawCostBackground)
		{
			ZombieType izombieTypeFromSeed = SeedPacket.GetIZombieTypeFromSeed(aSeedType);
			if (izombieTypeFromSeed == ZombieType.ZOMBIE_INVALID)
			{
				return;
			}
			g.SetScale(0.75f, 0.5f, 0f, 0f);
			g.DrawImage(AtlasResources.IMAGE_ALMANAC_ZOMBIEWINDOW, x + (float)Constants.IZombie_SeedOffset.X, y + (float)Constants.IZombie_SeedOffset.Y);
			Graphics @new = Graphics.GetNew(g);
			@new.SetScale(1f);
			@new.ClipRect((int)x + Constants.IZombie_ClipOffset.X, (int)y + Constants.IZombie_ClipOffset.Y, Constants.IZombie_ClipOffset.Width, Constants.IZombie_ClipOffset.Height);
			@new.HardwareClip();
			theApp.mReanimatorCache.DrawCachedZombie(@new, x + (float)Constants.ZombieOffsets[(int)izombieTypeFromSeed].X * g.mScaleX, y + (float)Constants.ZombieOffsets[(int)izombieTypeFromSeed].Y * g.mScaleY, izombieTypeFromSeed);
			@new.SetColorizeImages(false);
			@new.EndHardwareClip();
			@new.PrepareForReuse();
			g.DrawImage(AtlasResources.IMAGE_ALMANAC_ZOMBIEWINDOW2, x, y);
			g.SetScale(1f, 1f, 0f, 0f);
		}

		
		private static ZombieType GetIZombieTypeFromSeed(SeedType theSeedType)
		{
			switch (theSeedType)
			{
			case SeedType.SEED_ZOMBIE_NORMAL:
				return ZombieType.ZOMBIE_NORMAL;
			case SeedType.SEED_ZOMBIE_TRAFFIC_CONE:
				return ZombieType.ZOMBIE_TRAFFIC_CONE;
			case SeedType.SEED_ZOMBIE_POLEVAULTER:
				return ZombieType.ZOMBIE_POLEVAULTER;
			case SeedType.SEED_ZOMBIE_PAIL:
				return ZombieType.ZOMBIE_PAIL;
			case SeedType.SEED_ZOMBIE_LADDER:
				return ZombieType.ZOMBIE_LADDER;
			case SeedType.SEED_ZOMBIE_DIGGER:
				return ZombieType.ZOMBIE_DIGGER;
			case SeedType.SEED_ZOMBIE_BUNGEE:
				return ZombieType.ZOMBIE_BUNGEE;
			case SeedType.SEED_ZOMBIE_FOOTBALL:
				return ZombieType.ZOMBIE_FOOTBALL;
			case SeedType.SEED_ZOMBIE_BALLOON:
				return ZombieType.ZOMBIE_BALLOON;
			case SeedType.SEED_ZOMBIE_SCREEN_DOOR:
				return ZombieType.ZOMBIE_DOOR;
			case SeedType.SEED_ZOMBONI:
				return ZombieType.ZOMBIE_ZAMBONI;
			case SeedType.SEED_ZOMBIE_POGO:
				return ZombieType.ZOMBIE_POGO;
			case SeedType.SEED_ZOMBIE_DANCER:
				return ZombieType.ZOMBIE_DANCER;
			case SeedType.SEED_ZOMBIE_GARGANTUAR:
				return ZombieType.ZOMBIE_GARGANTUAR;
			case SeedType.SEED_ZOMBIE_IMP:
				return ZombieType.ZOMBIE_IMP;
			default:
				return ZombieType.ZOMBIE_INVALID;
			}
		}

		
		private void DrawSeedPacketSlotMachine(Graphics g, float x, float y, SeedType theSeedType, SeedType theImitaterType, int theGrayness, float scale)
		{
			SeedType seedType = theSeedType;
			if (theSeedType == SeedType.SEED_IMITATER && theImitaterType != SeedType.SEED_NONE)
			{
				seedType = theImitaterType;
			}
			if (seedType == SeedType.SEED_LEFTPEATER)
			{
				seedType = SeedType.SEED_SPROUT;
			}
			if (theGrayness != 255)
			{
				g.SetColor(new SexyColor(theGrayness, theGrayness, theGrayness));
				g.SetColorizeImages(true);
			}
			if (theSeedType == SeedType.SEED_SLOT_MACHINE_SUN)
			{
				TodCommon.TodDrawImageScaledF(g, AtlasResources.IMAGE_SEEDPACKET_SUN, x, y, scale, scale);
			}
			else if (theSeedType == SeedType.SEED_SLOT_MACHINE_DIAMOND)
			{
				TodCommon.TodDrawImageScaledF(g, AtlasResources.IMAGE_SEEDPACKET_DIAMOND, x, y, scale, scale);
			}
			else
			{
				int theCelCol = (int)seedType % AtlasResources.IMAGE_SEEDPACKETS.mNumCols;
				int theCelRow = (int)seedType / AtlasResources.IMAGE_SEEDPACKETS.mNumCols;
				TodCommon.TodDrawImageCelScaledF(g, AtlasResources.IMAGE_SEEDPACKETS, x, y, theCelCol, theCelRow, scale, scale);
			}
			g.SetColorizeImages(false);
		}

		
		public void MouseDown(int x, int y, int theClickCount)
		{
			if (this.mBoard == null || this.mBoard.mPaused || this.mApp == null || this.mApp.mGameScene != GameScenes.SCENE_PLAYING) return;
			if (this.mPacketType == SeedType.SEED_NONE) return;
			if (!this.mApp.IsSlotMachineLevel() && Lawn.Modding.ModContentRegistry.HasMultiplePlantFormsForSeed((int)this.GetModFormSeedType()))
			{
				// 关卡内多形态卡槽：延迟到松手判定——短按=原版拿起卡片；长按=切换该卡槽下一次种下的入场形态。
				this.mModBankPointerDown = true;
				this.mModBankPointerHoldTicks = 0;
				this.mModBankPointerLongFired = false;
				return;
			}
			this.SelectPacketOnClick();
		}

		private int GetModFormSeedType()
		{
			SeedType seedType = this.mPacketType;
			if (seedType == SeedType.SEED_IMITATER && this.mImitaterType != SeedType.SEED_NONE) seedType = this.mImitaterType;
			return (int)seedType;
		}

		/// <summary>本次种下实际使用的形态索引：由卡槽配置经 FormPool 解析（主形态映到首次形态）。</summary>
		internal int GetModPlantingEntryForm()
		{
			return Lawn.Modding.ModContentRegistry.GetEffectiveSeedBankEntryForm(this.GetModFormSeedType(), this.mModEntryFormIndex);
		}

		/// <summary>官方关卡内卡槽长按动作：只循环本 SeedPacket 的 mModEntryFormIndex，只影响此后从该槽种下的植物。</summary>
		internal void HandleModBankLongPress()
		{
			int seedId = this.GetModFormSeedType();
			if (!Lawn.Modding.ModContentRegistry.HasMultiplePlantFormsForSeed(seedId)) return;
			int oldIndex = this.mModEntryFormIndex;
			int oldEffective = Lawn.Modding.ModContentRegistry.GetEffectiveSeedBankEntryForm(seedId, oldIndex);
			int newIndex = Lawn.Modding.ModContentRegistry.CycleSeedBankEntryForm(seedId, oldIndex);
			this.mModEntryFormIndex = newIndex;
			string formName = Lawn.Modding.ModContentRegistry.GetPlantFormName(seedId, newIndex);
			Console.WriteLine("[mod_forms] 关卡内卡槽长按: seed=" + (SeedType)seedId + " packetSlot=" + this.mIndex + " 入场形态 " + oldEffective + " -> " + newIndex + " 「" + formName + "」（仅下次种下生效）");
			if (this.mApp != null) this.mApp.PlaySample(Resources.SOUND_TAP);
		}

		private void UpdateModBankPointerLongPress()
		{
			if (!this.mModBankPointerDown) return;
			bool stillDown = this.mApp != null && this.mApp.mWidgetManager != null && (this.mApp.mWidgetManager.mDownButtons & 1) != 0;
			if (!stillDown)
			{
				bool wasLong = this.mModBankPointerLongFired;
				this.mModBankPointerDown = false;
				this.mModBankPointerLongFired = false;
				this.mModBankPointerHoldTicks = 0;
				if (!wasLong) this.SelectPacketOnClick();
				return;
			}
			this.mModBankPointerHoldTicks++;
			if (!this.mModBankPointerLongFired && this.mModBankPointerHoldTicks >= Lawn.Modding.ModPlantFormSwitch.LongPressTicks)
			{
				this.mModBankPointerLongFired = true;
				this.HandleModBankLongPress();
			}
		}

		internal void SelectPacketOnClick()
		{
			if (this.mBoard.mPaused || this.mApp.mGameScene != GameScenes.SCENE_PLAYING)
			{
				return;
			}
			if (this.mPacketType == SeedType.SEED_NONE)
			{
				return;
			}
			if (this.mApp.IsSlotMachineLevel())
			{
				if (!this.mBoard.mAdvice.IsBeingDisplayed())
				{
					this.mBoard.DisplayAdvice("[ADVICE_SLOT_MACHINE_PULL]", MessageStyle.MESSAGE_STYLE_HINT_TALL_FAST, AdviceType.ADVICE_NONE);
				}
				this.mBoard.mChallenge.mSlotMachineRollCount = Math.Min(this.mBoard.mChallenge.mSlotMachineRollCount, 2);
				return;
			}
			SeedType seedType = this.mPacketType;
			if (seedType == SeedType.SEED_IMITATER && this.mImitaterType != SeedType.SEED_NONE)
			{
				seedType = this.mImitaterType;
			}
			if (!this.mApp.mEasyPlantingCheat)
			{
				if (!this.mActive)
				{
					this.mApp.PlaySample(Resources.SOUND_BUZZER);
					if (this.mApp.IsFirstTimeAdventureMode() && this.mBoard.mLevel == 1 && this.mBoard.mHelpDisplayed[0])
					{
						this.mBoard.DisplayAdvice("[ADVICE_SEED_REFRESH]", MessageStyle.MESSAGE_STYLE_TUTORIAL_LEVEL1, AdviceType.ADVICE_SEED_REFRESH);
					}
					return;
				}
				int currentPlantCost = this.mBoard.GetCurrentPlantCost(this.mPacketType, this.mImitaterType);
				if (!this.mBoard.CanTakeSunMoney(currentPlantCost) && !this.mBoard.HasConveyorBeltSeedBank())
				{
					this.mApp.PlaySample(Resources.SOUND_BUZZER);
					this.mBoard.mOutOfMoneyCounter = 70;
					if (this.mApp.IsFirstTimeAdventureMode() && this.mBoard.mLevel == 1 && this.mBoard.mHelpDisplayed[0])
					{
						this.mBoard.DisplayAdvice("[ADVICE_CANT_AFFORD_PLANT]", MessageStyle.MESSAGE_STYLE_TUTORIAL_LEVEL1, AdviceType.ADVICE_CANT_AFFORD_PLANT);
					}
					return;
				}
				if (!this.mBoard.PlantingRequirementsMet(seedType))
				{
					this.mApp.PlaySample(Resources.SOUND_BUZZER);
					if (seedType == SeedType.SEED_GATLINGPEA)
					{
						this.mBoard.DisplayAdvice("[ADVICE_PLANT_NEEDS_REPEATER]", MessageStyle.MESSAGE_STYLE_HINT_LONG, AdviceType.ADVICE_PLANT_NEEDS_REPEATER);
						return;
					}
					if (seedType == SeedType.SEED_WINTERMELON)
					{
						this.mBoard.DisplayAdvice("[ADVICE_PLANT_NEEDS_MELONPULT]", MessageStyle.MESSAGE_STYLE_HINT_LONG, AdviceType.ADVICE_PLANT_NEEDS_MELONPULT);
						return;
					}
					if (seedType == SeedType.SEED_TWINSUNFLOWER)
					{
						this.mBoard.DisplayAdvice("[ADVICE_PLANT_NEEDS_SUNFLOWER]", MessageStyle.MESSAGE_STYLE_HINT_LONG, AdviceType.ADVICE_PLANT_NEEDS_SUNFLOWER);
						return;
					}
					if (seedType == SeedType.SEED_SPIKEROCK)
					{
						this.mBoard.DisplayAdvice("[ADVICE_PLANT_NEEDS_SPIKEWEED]", MessageStyle.MESSAGE_STYLE_HINT_LONG, AdviceType.ADVICE_PLANT_NEEDS_SPIKEWEED);
						return;
					}
					if (seedType == SeedType.SEED_COBCANNON)
					{
						this.mBoard.DisplayAdvice("[ADVICE_PLANT_NEEDS_KERNELPULT]", MessageStyle.MESSAGE_STYLE_HINT_LONG, AdviceType.ADVICE_PLANT_NEEDS_KERNELPULT);
						return;
					}
					if (seedType == SeedType.SEED_GOLD_MAGNET)
					{
						this.mBoard.DisplayAdvice("[ADVICE_PLANT_NEEDS_MAGNETSHROOM]", MessageStyle.MESSAGE_STYLE_HINT_LONG, AdviceType.ADVICE_PLANT_NEEDS_MAGNETSHROOM);
						return;
					}
					if (seedType == SeedType.SEED_GLOOMSHROOM)
					{
						this.mBoard.DisplayAdvice("[ADVICE_PLANT_NEEDS_FUMESHROOM]", MessageStyle.MESSAGE_STYLE_HINT_LONG, AdviceType.ADVICE_PLANT_NEEDS_FUMESHROOM);
						return;
					}
					if (seedType == SeedType.SEED_CATTAIL)
					{
						this.mBoard.DisplayAdvice("[ADVICE_PLANT_NEEDS_LILYPAD]", MessageStyle.MESSAGE_STYLE_HINT_LONG, AdviceType.ADVICE_PLANT_NEEDS_LILYPAD);
						return;
					}
					Debug.ASSERT(false);
					return;
				}
			}
			this.mBoard.ClearAdvice(AdviceType.ADVICE_CANT_AFFORD_PLANT);
			this.mBoard.ClearAdvice(AdviceType.ADVICE_PLANT_NEEDS_REPEATER);
			this.mBoard.ClearAdvice(AdviceType.ADVICE_PLANT_NEEDS_MELONPULT);
			this.mBoard.ClearAdvice(AdviceType.ADVICE_PLANT_NEEDS_SUNFLOWER);
			this.mBoard.ClearAdvice(AdviceType.ADVICE_PLANT_NEEDS_KERNELPULT);
			this.mBoard.ClearAdvice(AdviceType.ADVICE_PLANT_NEEDS_SPIKEWEED);
			this.mBoard.ClearAdvice(AdviceType.ADVICE_PLANT_NEEDS_MAGNETSHROOM);
			this.mBoard.ClearAdvice(AdviceType.ADVICE_PLANT_NEEDS_FUMESHROOM);
			this.mBoard.ClearAdvice(AdviceType.ADVICE_PLANT_NEEDS_LILYPAD);
			if (this.mApp.mGameMode == GameMode.GAMEMODE_CHALLENGE_BEGHOULED || this.mApp.mGameMode == GameMode.GAMEMODE_CHALLENGE_BEGHOULED_TWIST)
			{
				this.mBoard.mChallenge.BeghouledPacketClicked(this);
				return;
			}
			this.mBoard.mCursorObject.mType = this.mPacketType;
			this.mBoard.mCursorObject.mImitaterType = this.mImitaterType;
			this.mBoard.mCursorObject.mCursorType = CursorType.CURSOR_TYPE_PLANT_FROM_BANK;
			this.mBoard.mCursorObject.mSeedBankIndex = this.mIndex;
			this.mApp.PlaySample(Resources.SOUND_SEEDLIFT);
			if (this.mBoard.mTutorialState == TutorialState.TUTORIAL_LEVEL_1_PICK_UP_PEASHOOTER)
			{
				this.mBoard.SetTutorialState(TutorialState.TUTORIAL_LEVEL_1_PLANT_PEASHOOTER);
			}
			else if (this.mBoard.mTutorialState == TutorialState.TUTORIAL_LEVEL_2_PICK_UP_SUNFLOWER)
			{
				if (this.mPacketType == SeedType.SEED_SUNFLOWER)
				{
					this.mBoard.SetTutorialState(TutorialState.TUTORIAL_LEVEL_2_PLANT_SUNFLOWER);
				}
				else
				{
					this.mBoard.SetTutorialState(TutorialState.TUTORIAL_LEVEL_2_REFRESH_SUNFLOWER);
				}
			}
			else if (this.mBoard.mTutorialState == TutorialState.TUTORIAL_MORESUN_PICK_UP_SUNFLOWER)
			{
				if (this.mPacketType == SeedType.SEED_SUNFLOWER)
				{
					this.mBoard.SetTutorialState(TutorialState.TUTORIAL_MORESUN_PLANT_SUNFLOWER);
				}
				else
				{
					this.mBoard.SetTutorialState(TutorialState.TUTORIAL_MORESUN_REFRESH_SUNFLOWER);
				}
			}
			else if (this.mBoard.mTutorialState == TutorialState.TUTORIAL_WHACK_A_ZOMBIE_PICK_SEED || this.mBoard.mTutorialState == TutorialState.TUTORIAL_WHACK_A_ZOMBIE_BEFORE_PICK_SEED)
			{
				this.mBoard.SetTutorialState(TutorialState.TUTORIAL_WHACK_A_ZOMBIE_COMPLETED);
			}
			this.Deactivate();
		}

		
		public bool MouseHitTest(int theX, int theY, HitResult theHitResult)
		{
			if (this.mSlotMachineCountDown > 0 || this.mPacketType == SeedType.SEED_NONE)
			{
				theHitResult.mObject = null;
				theHitResult.mObjectType = GameObjectType.OBJECT_TYPE_NONE;
				return false;
			}
			if (theX >= this.mX && theX < this.mX + this.mWidth && theY >= this.mY + this.mOffsetY && theY < this.mY + this.mHeight + this.mOffsetY)
			{
				theHitResult.mObject = this;
				theHitResult.mObjectType = GameObjectType.OBJECT_TYPE_SEEDPACKET;
				return true;
			}
			theHitResult.mObject = null;
			theHitResult.mObjectType = GameObjectType.OBJECT_TYPE_NONE;
			return false;
		}

		
		public void Deactivate()
		{
			this.mActive = false;
			this.mRefreshCounter = 0;
			this.mRefreshTime = 0;
			this.mRefreshing = false;
		}

		
		public void Activate()
		{
			Debug.ASSERT(this.mPacketType != SeedType.SEED_NONE);
			this.mActive = true;
		}

		
		public void PickNextSlotMachineSeed()
		{
			int theTimeAge = this.mBoard.CountPlantByType(SeedType.SEED_PEASHOOTER);
			for (int i = 0; i < this.aSeedWeightArray.Length; i++)
			{
				if (this.aSeedWeightArray[i] != null)
				{
					this.aSeedWeightArray[i].PrepareForReuse();
				}
				this.aSeedWeightArray[i] = TodWeightedArray.GetNewTodWeightedArray();
			}
			int num = 0;
			for (int j = 0; j < 6; j++)
			{
				SeedType seedType = this.SLOT_SEED_TYPES[j];
				int num2 = 100;
				if (seedType == SeedType.SEED_PEASHOOTER)
				{
					num2 = TodCommon.TodAnimateCurve(0, 5, theTimeAge, 200, 100, TodCurves.CURVE_LINEAR);
				}
				if (seedType == SeedType.SEED_SLOT_MACHINE_DIAMOND)
				{
					num2 = 30;
				}
				if (this.mIndex == 2 && seedType != SeedType.SEED_SLOT_MACHINE_DIAMOND && (seedType == this.mBoard.mSeedBank.mSeedPackets[0].mSlotMachiningNextSeed || seedType == this.mBoard.mSeedBank.mSeedPackets[1].mSlotMachiningNextSeed))
				{
					num2 += num2 / 2;
				}
				this.aSeedWeightArray[num].mItem = (int)seedType;
				this.aSeedWeightArray[num].mWeight = num2;
				num++;
			}
			this.mSlotMachiningNextSeed = (SeedType)TodCommon.TodPickFromWeightedArray(this.aSeedWeightArray, num);
		}

		
		public void SlotMachineStart()
		{
			this.mSlotMachineCountDown = 400;
			this.mSlotMachiningPosition = 0f;
			this.PickNextSlotMachineSeed();
		}

		
		public void WasPlanted()
		{
			Debug.ASSERT(this.mPacketType != SeedType.SEED_NONE);
			if (this.mBoard.HasConveyorBeltSeedBank())
			{
				this.mBoard.mSeedBank.RemoveSeed(this.mIndex);
				return;
			}
			if (this.mApp.IsSlotMachineLevel())
			{
				this.Deactivate();
				return;
			}
			if (this.mApp.mGameMode == GameMode.GAMEMODE_CHALLENGE_LAST_STAND && this.mBoard.mChallenge.mChallengeState != ChallengeState.STATECHALLENGE_LAST_STAND_ONSLAUGHT)
			{
				this.mTimesUsed++;
				this.mActive = true;
				this.FlashIfReady();
				return;
			}
			this.mTimesUsed++;
			this.mRefreshing = true;
			this.mRefreshTime = Plant.GetRefreshTime(this.mPacketType, this.mImitaterType);
		}

		
		public void FlashIfReady()
		{
			if (!this.CanPickUp())
			{
				return;
			}
			if (this.mApp.mEasyPlantingCheat)
			{
				return;
			}
			if (this.mBoard.mTutorialState == TutorialState.TUTORIAL_LEVEL_1_REFRESH_PEASHOOTER)
			{
				this.mBoard.SetTutorialState(TutorialState.TUTORIAL_LEVEL_1_PICK_UP_PEASHOOTER);
				return;
			}
			if (this.mBoard.mTutorialState == TutorialState.TUTORIAL_LEVEL_2_REFRESH_SUNFLOWER && this.mPacketType == SeedType.SEED_SUNFLOWER)
			{
				this.mBoard.SetTutorialState(TutorialState.TUTORIAL_LEVEL_2_PICK_UP_SUNFLOWER);
				return;
			}
			if (this.mBoard.mTutorialState == TutorialState.TUTORIAL_MORESUN_REFRESH_SUNFLOWER && this.mPacketType == SeedType.SEED_SUNFLOWER)
			{
				this.mBoard.SetTutorialState(TutorialState.TUTORIAL_MORESUN_PICK_UP_SUNFLOWER);
			}
		}

		
		public bool CanPickUp()
		{
			if (this.mBoard.mPaused || this.mApp.mGameScene != GameScenes.SCENE_PLAYING)
			{
				return false;
			}
			if (this.mPacketType == SeedType.SEED_NONE)
			{
				return false;
			}
			SeedType theSeedType = this.mPacketType;
			if (this.mPacketType == SeedType.SEED_IMITATER && this.mImitaterType != SeedType.SEED_NONE)
			{
				theSeedType = this.mImitaterType;
			}
			if (this.mApp.IsSlotMachineLevel())
			{
				return false;
			}
			if (!this.mApp.mEasyPlantingCheat)
			{
				if (!this.mActive)
				{
					return false;
				}
				int currentPlantCost = this.mBoard.GetCurrentPlantCost(this.mPacketType, this.mImitaterType);
				if (!this.mBoard.CanTakeSunMoney(currentPlantCost) && !this.mBoard.HasConveyorBeltSeedBank())
				{
					return false;
				}
				if (!this.mBoard.PlantingRequirementsMet(theSeedType))
				{
					return false;
				}
			}
			return true;
		}

		
		public void SetPacketType(SeedType theSeedType, SeedType theImitaterType)
		{
			this.mPacketType = theSeedType;
			this.mImitaterType = theImitaterType;
			this.mModEntryFormIndex = 0;
			this.mRefreshCounter = 0;
			this.mRefreshTime = 0;
			this.mRefreshing = false;
			this.mActive = true;
			SeedType theSeedtype = theSeedType;
			if (theSeedType == SeedType.SEED_IMITATER && theImitaterType != SeedType.SEED_NONE)
			{
				theSeedtype = theImitaterType;
			}
			if (this.mApp.mGameMode != GameMode.GAMEMODE_CHALLENGE_BEGHOULED && this.mApp.mGameMode != GameMode.GAMEMODE_CHALLENGE_BEGHOULED_TWIST && this.mApp.mGameMode != GameMode.GAMEMODE_CHALLENGE_LAST_STAND && !this.mApp.IsIZombieLevel() && !this.mApp.IsScaryPotterLevel())
			{
				if (this.mApp.IsWhackAZombieLevel())
				{
					return;
				}
				if (this.mApp.IsSurvivalMode() && this.mBoard.mChallenge.mSurvivalStage > 0)
				{
					return;
				}
				// MOD 通用缝：开局冷却覆盖（ModSeedPacketStatsRegistry）。
				// null=原版默认开局状态；0=开局即用（可压过升级卡等原版开局冷却规则）。
				// 未注册时 TryGetInitialRefreshTime 以单个 bool 检查短路。
				int modInitialRefreshTime;
				if (Lawn.Modding.ModSeedPacketStatsRegistry.TryGetInitialRefreshTime(this.mPacketType, this.mImitaterType, out modInitialRefreshTime))
				{
					this.mRefreshTime = modInitialRefreshTime;
					this.mRefreshing = modInitialRefreshTime > 0;
					this.mActive = modInitialRefreshTime <= 0;
					return;
				}
				if ((Plant.IsUpgrade(theSeedtype) && !((LawnApp)GlobalStaticVars.gSexyAppBase).IsSurvivalMode()) || Plant.GetRefreshTime(this.mPacketType, this.mImitaterType) == 5000)
				{
					this.mRefreshTime = 3500;
					this.mRefreshing = true;
					this.mActive = false;
					return;
				}
				if (Plant.IsUpgrade(theSeedtype) && ((LawnApp)GlobalStaticVars.gSexyAppBase).IsSurvivalMode())
				{
					this.mRefreshTime = 8000;
					this.mRefreshing = true;
					this.mActive = false;
					return;
				}
				if (Plant.GetRefreshTime(this.mPacketType, this.mImitaterType) == 3000)
				{
					this.mRefreshTime = 2000;
					this.mRefreshing = true;
					this.mActive = false;
				}
			}
		}

		
		public void GetGraynessAndDarkness(ref int theGrayness, ref float thePercentDark)
		{
			float num = 0f;
			if (!this.mActive)
			{
				if (this.mRefreshTime == 0)
				{
					num = 1f;
				}
				else
				{
					num = (float)(this.mRefreshTime - this.mRefreshCounter) / (float)this.mRefreshTime;
				}
			}
			SeedType theSeedType = this.mPacketType;
			if (this.mPacketType == SeedType.SEED_IMITATER && this.mImitaterType != SeedType.SEED_NONE)
			{
				theSeedType = this.mImitaterType;
			}
			bool flag = true;
			if (this.mBoard.HasConveyorBeltSeedBank() || this.mApp.IsSlotMachineLevel())
			{
				flag = false;
			}
			int currentPlantCost = this.mBoard.GetCurrentPlantCost(this.mPacketType, this.mImitaterType);
			int num2 = 255;
			if (this.mApp.mGameMode == GameMode.GAMEMODE_CHALLENGE_BEGHOULED && !this.mActive)
			{
				num2 = 64;
			}
			else if (this.mApp.mGameMode == GameMode.GAMEMODE_CHALLENGE_BEGHOULED_TWIST && !this.mActive)
			{
				num2 = 64;
			}
			else if (this.mApp.mGameScene != GameScenes.SCENE_PLAYING)
			{
				num2 = this.mBoard.mSeedBank.mCutSceneDarken;
				num = 0f;
			}
			else if (this.mBoard.mTutorialState == TutorialState.TUTORIAL_LEVEL_1_PICK_UP_PEASHOOTER && this.mBoard.mTutorialTimer == -1 && this.mPacketType == SeedType.SEED_PEASHOOTER)
			{
				num2 = TodCommon.GetFlashingColor(this.mBoard.mMainCounter, 75).mRed;
			}
			else if (this.mBoard.mTutorialState == TutorialState.TUTORIAL_LEVEL_2_PICK_UP_SUNFLOWER && this.mPacketType == SeedType.SEED_SUNFLOWER)
			{
				num2 = TodCommon.GetFlashingColor(this.mBoard.mMainCounter, 75).mRed;
			}
			else if (this.mBoard.mTutorialState == TutorialState.TUTORIAL_MORESUN_PICK_UP_SUNFLOWER && this.mPacketType == SeedType.SEED_SUNFLOWER)
			{
				num2 = TodCommon.GetFlashingColor(this.mBoard.mMainCounter, 75).mRed;
			}
			else if (this.mBoard.mTutorialState == TutorialState.TUTORIAL_WHACK_A_ZOMBIE_PICK_SEED)
			{
				num2 = TodCommon.GetFlashingColor(this.mBoard.mMainCounter, 75).mRed;
			}
			else if (this.mApp.mEasyPlantingCheat)
			{
				num2 = 255;
				num = 0f;
			}
			else if (!this.mBoard.CanTakeSunMoney(currentPlantCost) && flag)
			{
				num2 = 128;
			}
			else if (num > 0f)
			{
				num2 = 128;
			}
			else if (!this.mBoard.PlantingRequirementsMet(theSeedType))
			{
				num2 = 128;
			}
			theGrayness = num2;
			thePercentDark = num;
		}

		
		public int CenterY()
		{
			return this.mY + this.mOffsetY + this.mHeight / 2;
		}

		
		public override string ToString()
		{
			return string.Format("X:{0}, Y:{1},Seed:{2}", this.mX, this.mY, this.mPacketType);
		}

		
		public int mRefreshCounter;

		
		public int mRefreshTime;

		
		public int mIndex;

		
		public int mOffsetY;

		
		public SeedType mPacketType;

		
		public SeedType mImitaterType;

		
		public int mSlotMachineCountDown;

		
		public SeedType mSlotMachiningNextSeed;

		
		public float mSlotMachiningPosition;

		
		public bool mActive;

		
		public bool mRefreshing;

		
		public int mTimesUsed;

		
		private TodWeightedArray[] aSeedWeightArray = new TodWeightedArray[Lawn.Modding.ModContentLimits.SeedArraySize];

		
		private SeedType[] SLOT_SEED_TYPES = new SeedType[]
		{
			SeedType.SEED_SUNFLOWER,
			SeedType.SEED_PEASHOOTER,
			SeedType.SEED_SNOWPEA,
			SeedType.SEED_WALLNUT,
			SeedType.SEED_SLOT_MACHINE_SUN,
			SeedType.SEED_SLOT_MACHINE_DIAMOND
		};
	}
}
