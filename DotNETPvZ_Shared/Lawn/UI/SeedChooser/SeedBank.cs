using System;
using Sexy;
using Sexy.TodLib;

namespace Lawn
{
	
	internal class SeedBank : GameObject
	{
		
		public SeedBank()
		{
			this.mWidth = (int)Constants.InvertAndScale(62f);
			this.mHeight = this.mApp.mHeight;
			this.mNumPackets = 0;
			this.mCutSceneDarken = 255;
			this.mConveyorBeltCounter = 0;
			this.mPosScaled = false;
			this.mModPageIndex = 0;
			for (int i = 0; i < this.mSeedPackets.Length; i++)
			{
				this.mSeedPackets[i] = new SeedPacket();
			}
		}

		
		public void Draw(Graphics g)
		{
			if (this.mBoard.mCutScene != null && this.mBoard.mCutScene.IsBeforePreloading())
			{
				return;
			}
			if (this.mApp.mGameScene != GameScenes.SCENE_PLAYING)
			{
				g.mTransX -= this.mBoard.mX;
				g.mTransY -= this.mBoard.mY;
			}
			else
			{
				g.mTransX -= Constants.Board_Offset_AspectRatio_Correction;
			}
			if (!this.mApp.IsSlotMachineLevel() && this.mBoard.HasConveyorBeltSeedBank())
			{
				for (int i = -(this.mConveyorBeltCounter / 4) % Resources.IMAGE_CONVEYORBELT_BELT.mHeight; i < this.mHeight; i += Resources.IMAGE_CONVEYORBELT_BELT.mHeight)
				{
					g.DrawImage(Resources.IMAGE_CONVEYORBELT_BELT, 0, i);
				}
				g.DrawImage(Resources.IMAGE_CONVEYORBELT_BACKDROP, 0, 0);
				g.SetClipRect(ref Constants.ConveyorBeltClipRect);
			}
		float cardScale = this.GetCardScale();
		this.GetVisibleRange(out int pageStart, out int pageEnd);
		for (int j = pageStart; j < pageEnd; j++)
		{
			SeedPacket seedPacket = this.mSeedPackets[j];
			if (seedPacket.mPacketType != SeedType.SEED_NONE && seedPacket.BeginDraw(g))
			{
				g.SetScale(cardScale, cardScale, 0f, 0f);
				seedPacket.DrawBackground(g);
				g.SetScale(1f, 1f);
				seedPacket.EndDraw(g);
			}
		}
		for (int k = pageStart; k < pageEnd; k++)
		{
			SeedPacket seedPacket2 = this.mSeedPackets[k];
			if (seedPacket2.mPacketType != SeedType.SEED_NONE && seedPacket2.BeginDraw(g))
			{
				g.SetScale(cardScale, cardScale, 0f, 0f);
				seedPacket2.Draw(g);
				g.SetScale(1f, 1f);
				seedPacket2.EndDraw(g);
			}
		}
		for (int l = pageStart; l < pageEnd; l++)
		{
			SeedPacket seedPacket3 = this.mSeedPackets[l];
			if (seedPacket3.mPacketType != SeedType.SEED_NONE && seedPacket3.BeginDraw(g))
			{
				g.SetScale(cardScale, cardScale, 0f, 0f);
				seedPacket3.DrawOverlay(g);
				g.SetScale(1f, 1f);
				seedPacket3.EndDraw(g);
			}
		}
			g.ClearClipRect();
			if (this.mModPageCount > 1)
			{
				int footerH = (int)Constants.InvertAndScale(24f);
				int footerY = this.mHeight - footerH;
				g.SetColor(new SexyColor(38, 28, 18, 220));
				g.FillRect(0, footerY, this.mWidth, footerH);
				g.SetFont(Resources.FONT_DWARVENTODCRAFT15);
				g.SetColor(new SexyColor(245, 222, 120));
				string pageText = (this.mModPageIndex + 1) + "/" + this.mModPageCount;
				int tw = g.StringWidth(pageText);
				g.DrawString(pageText, (this.mWidth - tw) / 2, footerY + (int)Constants.InvertAndScale(2f));
				g.SetColor(this.mModPageIndex > 0 ? new SexyColor(120, 255, 140) : new SexyColor(110, 110, 110));
				g.DrawString("<", (int)Constants.InvertAndScale(5f), footerY + (int)Constants.InvertAndScale(2f));
				g.SetColor(this.mModPageIndex < this.mModPageCount - 1 ? new SexyColor(120, 255, 140) : new SexyColor(110, 110, 110));
				string gt = ">";
				g.DrawString(gt, this.mWidth - g.StringWidth(gt) - (int)Constants.InvertAndScale(5f), footerY + (int)Constants.InvertAndScale(2f));
			}
			this.mApp.IsSlotMachineLevel();
			if (this.mApp.mGameScene != GameScenes.SCENE_PLAYING)
			{
				g.mTransX += this.mBoard.mX;
				g.mTransY += this.mBoard.mY;
			}
		}

		
		public override bool SaveToFile(Sexy.Buffer b)
		{
			try
			{
				base.SaveToFile(b);
				int packetCount = this.mSeedPackets.Length;
				bool hasVariants = false;
				for (int i = 0; i < packetCount; i++)
				{
					if (this.mSeedPackets[i] != null && this.mSeedPackets[i].mModEntryFormIndex != 0) { hasVariants = true; break; }
				}
				if (packetCount == 9 && !hasVariants)
				{
					// 原生 9 槽且无选卡形态变体：保持旧格式逐字节不变，旧引擎/旧存档双方兼容。
					b.WriteLong(this.mConveyorBeltCounter);
					b.WriteLong(this.mCutSceneDarken);
					b.WriteLong(this.mNumPackets);
					for (int i = 0; i < packetCount; i++) this.SavePacketSlot(b, i, false);
				}
				else if (!hasVariants)
				{
					// 仅扩容卡槽（无形态变体）：沿用 SBK2 扩展格式（无每包变体尾字段），兼容前一版存档。
					b.WriteLong(SeedBank.SaveMagicExtended);
					b.WriteLong(packetCount);
					b.WriteLong(this.mConveyorBeltCounter);
					b.WriteLong(this.mCutSceneDarken);
					b.WriteLong(this.mNumPackets);
					for (int i = 0; i < packetCount; i++) this.SavePacketSlot(b, i, false);
				}
				else
				{
					// SBK3：扩容卡槽或存在 Loadout 形态变体，在每个 SeedPacket 末尾附带 EntryFormIndex。
					// 读取方必须按扩展格式消费全部记录，避免后续原版字段错位/丢档；旧 SBK2/旧格式仍可读取。
					b.WriteLong(SeedBank.SaveMagicExtendedV3);
					b.WriteLong(packetCount);
					b.WriteLong(this.mConveyorBeltCounter);
					b.WriteLong(this.mCutSceneDarken);
					b.WriteLong(this.mNumPackets);
					for (int i = 0; i < packetCount; i++) this.SavePacketSlot(b, i, true);
				}
			}
			catch (Exception ex)
			{
				string message = ex.Message;
				return false;
			}
			return true;
		}

		private const int SaveMagicExtended = unchecked((int)0x53424B32);
		private const int SaveMagicExtendedV3 = unchecked((int)0x53424B33);

		private void SavePacketSlot(Sexy.Buffer b, int theIndex, bool theIncludeVariant)
		{
			b.WriteBoolean(this.mSeedPackets[theIndex] != null);
			if (this.mSeedPackets[theIndex] != null) this.mSeedPackets[theIndex].SaveToFile(b, theIncludeVariant);
		}

		
		public override bool LoadFromFile(Sexy.Buffer b)
		{
			try
			{
				base.LoadFromFile(b);
				int first = b.ReadLong();
				int packetCount;
				bool hasLoadoutVariants = false;
				if (first == SeedBank.SaveMagicExtended || first == SeedBank.SaveMagicExtendedV3)
				{
					packetCount = b.ReadLong();
					this.EnsureCapacity(Math.Max(9, packetCount));
					this.mConveyorBeltCounter = b.ReadLong();
					hasLoadoutVariants = first == SeedBank.SaveMagicExtendedV3;
				}
				else
				{
					// 旧存档（含未扩容的原始 9 槽格式）：首字段就是 mConveyorBeltCounter。
					this.mConveyorBeltCounter = first;
					packetCount = this.mSeedPackets.Length;
				}
				this.mCutSceneDarken = b.ReadLong();
				this.mNumPackets = b.ReadLong();
				for (int i = 0; i < packetCount; i++)
				{
					bool flag = b.ReadBoolean();
					if (flag)
					{
						this.mSeedPackets[i] = new SeedPacket();
						this.mSeedPackets[i].LoadFromFile(b, hasLoadoutVariants);
					}
					else
					{
						this.mSeedPackets[i] = null;
					}
				}
				// 读档后按当前布局/模式重新计算分页与卡槽坐标，补回分页切换按钮并修复槽位错乱（旧存档/新存档都适用）。
				if (this.mBoard != null)
				{
					int desiredCapacity = Math.Max(Math.Max(9, packetCount), this.mBoard.GetNumSeedsInBank());
					this.EnsureCapacity(desiredCapacity);
					for (int i = 0; i < this.mSeedPackets.Length; i++)
					{
						if (this.mSeedPackets[i] == null) this.mSeedPackets[i] = new SeedPacket();
						this.mSeedPackets[i].mIndex = i;
					}
					this.mModPageIndex = 0;
					this.UpdateHeight();
				}
			}
			catch (Exception ex)
			{
				string message = ex.Message;
				return false;
			}
			return true;
		}

		
		public void DrawSun(Graphics g)
		{
			if (this.mBoard.mCutScene != null && (this.mBoard.mCutScene.IsBeforePreloading() || this.mApp.mGameMode == GameMode.GAMEMODE_INTRO))
			{
				return;
			}
			if (!this.mBoard.HasConveyorBeltSeedBank())
			{
				int i = Math.Max(this.mBoard.mSunMoney, 0);
				string theText = LawnApp.ToString(i);
				SexyColor theColor = new SexyColor(0, 0, 0);
				if (this.mBoard.mOutOfMoneyCounter > 0 && this.mBoard.mOutOfMoneyCounter % 20 < 10)
				{
					theColor = new SexyColor(255, 0, 0);
				}
				int num = Constants.UISunBankPositionX - Constants.Board_Offset_AspectRatio_Correction;
				int mX = this.mX;
				g.DrawImage(AtlasResources.IMAGE_DAN_SUNBANK, num, mX);
				GlobalStaticVars.mGlobalContent.SetLocalizeFont(Loc_Font.kArial);
				TodCommon.TodDrawString(g, theText, num + Constants.UISunBankTextOffset.X, mX + 5 + Constants.UISunBankTextOffset.Y, Resources.FONT_CONTINUUMBOLD14OUTLINE, theColor, DrawStringJustification.DS_ALIGN_CENTER);
			}
		}

		
		public bool MouseHitTest(int x, int y, out HitResult theHitResult)
		{
			theHitResult = default(HitResult);
			// 鼠标坐标是 Board 局部坐标（板 mX 偏移可能为 80 或 0）；换算为与 Draw 一致的卡槽栏本地 X。
			int localX = x + this.mBoard.mX;
			if (localX < -2 || localX > this.mWidth + 4)
			{
				return false;
			}
		SeedPacket seedPacket = null;
		int num = this.GetCardHeight() * 2;
			this.GetVisibleRange(out int pageStart, out int pageEnd);
			int footerH = (int)Constants.InvertAndScale(24f);
			int footerY = this.mHeight - footerH;
			if (this.mModPageCount > 1 && y >= footerY && y <= this.mHeight)
			{
				// 整条底栏都消费点击，防止翻页时误选/误种；箭头区域按卡片栏本地宽度分左右半区。
				this.mPageClickHandled = true;
				bool leftHalf = localX < this.mWidth / 2;
				if (leftHalf && this.mModPageIndex > 0)
				{
					this.mModPageIndex--;
					this.mApp.PlaySample(Resources.SOUND_TAP);
				}
				else if (!leftHalf && this.mModPageIndex < this.mModPageCount - 1)
				{
					this.mModPageIndex++;
					this.mApp.PlaySample(Resources.SOUND_TAP);
				}
				return false;
			}
			for (int i = pageStart; i < pageEnd; i++)
			{
				SeedPacket seedPacket2 = this.mSeedPackets[i];
				if (seedPacket2.mPacketType != SeedType.SEED_NONE)
				{
					int num2 = seedPacket2.CenterY();
					if (num2 <= this.mHeight)
					{
						int num3 = Math.Abs(num2 - y);
						if (num3 < num)
						{
							num = num3;
							seedPacket = seedPacket2;
						}
					}
				}
			}
			if (seedPacket != null)
			{
				theHitResult.mObject = seedPacket;
				theHitResult.mObjectType = GameObjectType.OBJECT_TYPE_SEEDPACKET;
				return true;
			}
			theHitResult.mObject = null;
			theHitResult.mObjectType = GameObjectType.OBJECT_TYPE_NONE;
			return false;
		}

		
		public void Move(int x, int y)
		{
			this.mX = x - ((this.mApp.mGameScene != GameScenes.SCENE_PLAYING) ? 0 : Constants.Board_Offset_AspectRatio_Correction);
			this.mY = y;
		}

		
		public bool ContainsPoint(int theX, int theY)
		{
			return theX >= this.mX && theX < this.mX + this.mWidth && theY >= this.mY && theY < this.mY + this.mHeight;
		}

		
		public int GetNumSeedsOnConveyorBelt()
		{
			for (int i = 0; i < this.mNumPackets; i++)
			{
				SeedPacket seedPacket = this.mSeedPackets[i];
				if (seedPacket.mPacketType == SeedType.SEED_NONE)
				{
					return i;
				}
			}
			return this.mNumPackets;
		}

		/// <summary>电脑端数字键快捷选卡：选择当前卡槽页内第 thePageOffset 个可见槽位（0 基，最多 10 个），行为等同短按对应卡牌。</summary>
		internal bool TrySelectVisiblePacket(int thePageOffset)
		{
			if (this.mApp == null || this.mBoard == null || thePageOffset < 0 || thePageOffset >= 10) return false;
			if (this.mApp.mGameScene != GameScenes.SCENE_PLAYING || this.mBoard.mPaused) return false;
			// 传送带不是分页卡槽，保留其原有交互；槽位机、小游戏等仍按当前页实际卡牌走原版短按选择。
			if (this.mBoard.HasConveyorBeltSeedBank() || this.mModPageCount <= 0) return false;
			this.GetVisibleRange(out int pageStart, out int pageEnd);
			int index = pageStart + thePageOffset;
			if (index < pageStart || index >= pageEnd || index >= this.mNumPackets || this.mSeedPackets == null || index >= this.mSeedPackets.Length) return false;
			SeedPacket packet = this.mSeedPackets[index];
			if (packet == null || packet.mPacketType == SeedType.SEED_NONE) return false;
			packet.SelectPacketOnClick();
			return true;
		}

		
		public void AddSeed(SeedType theSeedType)
		{
			Debug.ASSERT(this.mBoard.HasConveyorBeltSeedBank());
			Debug.ASSERT(theSeedType != SeedType.SEED_NONE);
			int numSeedsOnConveyorBelt = this.GetNumSeedsOnConveyorBelt();
			if (numSeedsOnConveyorBelt == this.mNumPackets)
			{
				return;
			}
			SeedPacket seedPacket = this.mSeedPackets[numSeedsOnConveyorBelt];
			seedPacket.mPacketType = theSeedType;
			seedPacket.mRefreshCounter = 0;
			seedPacket.mRefreshTime = 0;
			seedPacket.mRefreshing = false;
			seedPacket.mActive = true;
			seedPacket.mOffsetY = (int)Constants.InvertAndScale(400f) - 35 * numSeedsOnConveyorBelt;
			if (numSeedsOnConveyorBelt > 0)
			{
				SeedPacket seedPacket2 = this.mSeedPackets[numSeedsOnConveyorBelt - 1];
				if (seedPacket.mOffsetY < seedPacket2.mOffsetY)
				{
					seedPacket.mOffsetY = seedPacket2.mOffsetY + 40;
				}
			}
		}

		
		public void RemoveSeed(int theIndex)
		{
			Debug.ASSERT(this.mBoard.HasConveyorBeltSeedBank());
			Debug.ASSERT(theIndex >= 0 && theIndex < this.GetNumSeedsOnConveyorBelt());
			for (int i = theIndex; i < this.mNumPackets; i++)
			{
				SeedPacket seedPacket = this.mSeedPackets[i];
				if (seedPacket.mPacketType == SeedType.SEED_NONE)
				{
					return;
				}
				if (i == this.mNumPackets - 1)
				{
					seedPacket.mPacketType = SeedType.SEED_NONE;
					seedPacket.mOffsetY = 0;
				}
				else
				{
					SeedPacket seedPacket2 = this.mSeedPackets[i + 1];
					seedPacket.mPacketType = seedPacket2.mPacketType;
					seedPacket.mOffsetY = seedPacket2.mOffsetY + Constants.SMALL_SEEDPACKET_HEIGHT;
				}
				seedPacket.mRefreshCounter = 0;
				seedPacket.mRefreshTime = 0;
				seedPacket.mRefreshing = false;
				seedPacket.mActive = true;
			}
		}

		
		public int CountOfTypeOnConveyorBelt(SeedType aSeedType)
		{
			int num = 0;
			for (int i = 0; i < this.mNumPackets; i++)
			{
				SeedPacket seedPacket = this.mSeedPackets[i];
				if (seedPacket.mPacketType == aSeedType)
				{
					num++;
				}
			}
			return num;
		}

		
		public void UpdateConveyorBelt()
		{
			this.mConveyorBeltCounter++;
			if (this.mConveyorBeltCounter % 4 == 0)
			{
				for (int i = 0; i < this.mNumPackets; i++)
				{
					SeedPacket seedPacket = this.mSeedPackets[i];
					if (seedPacket.mOffsetY > 0)
					{
						seedPacket.mOffsetY = Math.Max(seedPacket.mOffsetY - 1, 0);
					}
				}
			}
		}

		
		public void UpdateHeight()
		{
			this.mNumPackets = this.mBoard.GetNumSeedsInBank();
			this.mHeight = this.mApp.mHeight;
			if (this.mBoard.HasConveyorBeltSeedBank())
			{
				// 传送带关卡不使用选卡/卡槽分页：所有当前传送带卡牌始终可见、可点击，不显示翻页底栏。
				this.mModPageSize = Math.Max(1, this.mNumPackets);
				this.mModPageCount = 1;
				this.mModPageIndex = 0;
				this.mPageClickHandled = false;
				this.RefreshPagePositions();
				return;
			}
			this.mModPageSize = Math.Max(1, this.ComputeFittingPageSize());
			this.mModPageCount = Math.Max(1, (this.mNumPackets + this.mModPageSize - 1) / this.mModPageSize);
			if (this.mModPageIndex >= this.mModPageCount) this.mModPageIndex = this.mModPageCount - 1;
			if (this.mModPageIndex < 0) this.mModPageIndex = 0;
			this.RefreshPagePositions();
		}

		/// <summary>每页可见槽位数：关卡内与选卡界面共用，固定 10 张一页，超出自动分页。</summary>
		public const int ModSeedSlotPageSize = 10;
		public int mModPageIndex;
		public int mModPageCount = 1;
		public int mModPageSize = ModSeedSlotPageSize;
		private bool mPageClickHandled;

		/// <summary>当前页容量（一页固定 10 张，不随屏幕高度缩水）。</summary>
		private int ComputeFittingPageSize()
		{
			return ModSeedSlotPageSize;
		}

		/// <summary>
		/// 计算单页卡槽的行距：≤7 张沿用原版间距；≥8 张按可用高度均分并等比缩放卡片，
		/// 保证 10 张卡片完整落在翻页条上方。
		/// </summary>
		internal static int ComputeCardPitch(int theCount, int theScreenHeight)
		{
			int count = Math.Max(1, theCount);
			if (count <= 7) return Constants.SMALL_SEEDPACKET_HEIGHT + (int)Constants.InvertAndScale(8f);
			int footerH = (int)Constants.InvertAndScale(24f);
			int bottomLimit = theScreenHeight - footerH - (int)Constants.InvertAndScale(2f);
			int pitch = bottomLimit / count;
			return Math.Max(1, Math.Min(Constants.SMALL_SEEDPACKET_HEIGHT, pitch));
		}

		/// <summary>卡片相对原生 SMALL_SEEDPACKET 尺寸的等比缩放系数（≤1）。</summary>
		internal static float ComputeCardScale(int theCount, int theScreenHeight)
		{
			int h = Constants.SMALL_SEEDPACKET_HEIGHT;
			return h > 0 ? Math.Min(1f, (float)ComputeCardPitch(theCount, theScreenHeight) / h) : 1f;
		}

		public float GetCardScale()
		{
			if (this.mBoard != null && this.mBoard.HasConveyorBeltSeedBank()) return 1f;
			return ComputeCardScale(this.mModPageSize, this.mHeight);
		}

		public int GetCardWidth()
		{
			return Math.Max(1, (int)Math.Round(Constants.SMALL_SEEDPACKET_WIDTH * this.GetCardScale()));
		}

		public int GetCardHeight()
		{
			return Math.Max(1, (int)Math.Round(Constants.SMALL_SEEDPACKET_HEIGHT * this.GetCardScale()));
		}

		private void GetVisibleRange(out int theStart, out int theEnd)
		{
			int size = Math.Max(1, this.mModPageSize);
			theStart = Math.Max(0, this.mModPageIndex * size);
			theEnd = Math.Min(this.mNumPackets, theStart + size);
		}

		public void RefreshPagePositions()
		{
			if (this.mBoard != null && this.mBoard.HasConveyorBeltSeedBank())
			{
				// 传送带卡牌仍需原版的纵向槽位基准 mY（各卡槽依次排列），
				// mOffsetY 只是在此基础上叠加入场下滑动画。把所有 mY 清 0 会让滑入结束后全部堆到同一位置。
				for (int i = 0; i < this.mNumPackets && i < this.mSeedPackets.Length; i++)
				{
					if (this.mSeedPackets[i] != null)
					{
						this.mSeedPackets[i].mY = this.mBoard.GetSeedPacketPositionY(i);
						this.mSeedPackets[i].mWidth = Constants.SMALL_SEEDPACKET_WIDTH;
						this.mSeedPackets[i].mHeight = Constants.SMALL_SEEDPACKET_HEIGHT;
					}
				}
				return;
			}
			int size = Math.Max(1, this.mModPageSize);
			int cardW = this.GetCardWidth();
			int cardH = this.GetCardHeight();
			for (int i = 0; i < this.mNumPackets && i < this.mSeedPackets.Length; i++)
			{
				SeedPacket seedPacket = this.mSeedPackets[i];
				if (seedPacket == null) continue;
				seedPacket.mY = this.mBoard.GetSeedPacketPositionYForCount(i % size, size);
				seedPacket.mWidth = cardW;
				seedPacket.mHeight = cardH;
			}
		}

		public bool ConsumePageClick()
		{
			bool hit = this.mPageClickHandled;
			this.mPageClickHandled = false;
			return hit;
		}

		/// <summary>MOD 扩展卡槽：把固定 9 格的卡槽数组扩容到指定容量（新增槽位创建空的 SeedPacket）。</summary>
		public void EnsureCapacity(int theCount)
		{
			if (theCount <= this.mSeedPackets.Length)
			{
				return;
			}
			SeedPacket[] larger = new SeedPacket[theCount];
			for (int i = 0; i < theCount; i++)
			{
				if (i < this.mSeedPackets.Length && this.mSeedPackets[i] != null)
				{
					larger[i] = this.mSeedPackets[i];
				}
				else
				{
					larger[i] = new SeedPacket();
				}
			}
			this.mSeedPackets = larger;
		}

		
		public void RefreshAllPackets()
		{
			for (int i = 0; i < this.mNumPackets; i++)
			{
				SeedPacket seedPacket = this.mSeedPackets[i];
				if (seedPacket.mPacketType == SeedType.SEED_NONE)
				{
					return;
				}
				if (seedPacket.mRefreshing)
				{
					seedPacket.mRefreshCounter = 0;
					seedPacket.mRefreshing = false;
					seedPacket.Activate();
					seedPacket.FlashIfReady();
				}
			}
		}

		
		public int mNumPackets;

		
		public SeedPacket[] mSeedPackets = new SeedPacket[9];

		
		public int mCutSceneDarken;

		
		public int mConveyorBeltCounter;
	}
}
