using System;
using System.Collections.Generic;
using Lawn.Modding;
using Sexy;
using Sexy.TodLib;

namespace Lawn
{
	
	internal class NewOptionsDialog : LawnDialog, SliderListener, CheckboxListener
	{
		
		public NewOptionsDialog(LawnApp theApp, bool theFromGameSelector) : base(theApp, null, 2, true, "[OPTIONS_DIALOG_TITLE]", "", "", 0)
		{
			this.mApp = theApp;
			this.mFromGameSelector = theFromGameSelector;
			this.mMusicSliderOn = this.mApp.mMusicEnabled;
			this.SetColor(3, new SexyColor(255, 255, 100));
			this.mAlmanacButton = GameButton.MakeButton(0, this, "[VIEW_ALMANAC_BUTTON]");
			this.mRestartButton = GameButton.MakeButton(2, this, "[RESTART_LEVEL_BUTTON]");
			this.mBackToMainButton = GameButton.MakeButton(1, this, "[MAIN_MENU_BUTTON]");
			this.mBackToGameButton = GameButton.MakeButton(1000, this, "[BACK_TO_GAME]");
			this.mHelpButton = GameButton.MakeButton(6, this, "[HELP]");
			this.mAboutButton = GameButton.MakeButton(7, this, "[ABOUT]");
			this.mMusicVolumeSlider = new Slider(AtlasResources.IMAGE_OPTIONS_SLIDERSLOT, AtlasResources.IMAGE_OPTIONS_SLIDERKNOB2, 4, this);
			double num = theApp.GetMusicVolume();
			num = Math.Max(0.0, Math.Min(1.0, num));
			this.mMusicVolumeSlider.SetValue(num);
			this.mSfxVolumeSlider = new Slider(AtlasResources.IMAGE_OPTIONS_SLIDERSLOT, AtlasResources.IMAGE_OPTIONS_SLIDERKNOB2, 5, this);
			this.mSfxVolumeSlider.SetValue(theApp.GetSfxVolume());
			this.mVibrateCheckbox = LawnCommon.MakeNewCheckbox(8, this, this.mApp.mPlayerInfo.mDoVibration);
			//this.mRunWhileLocked = LawnCommon.MakeNewCheckbox(11, this, this.mApp.mPlayerInfo.mRunWhileLocked);
			this.mCheatCheckBox = LawnCommon.MakeNewCheckbox(11, this, this.mApp.mPlayerInfo.mHasUsedCheatKeys);
			this.mDisplaySettingsButton = GameButton.MakeButton(201, this, "显示设置");
			// MOD 入口按需创建：只有通过 ModOptionsMenuApi 注册了选项按钮的 MOD 才会出现对应按钮；宿主不硬编码任何 MOD 名称。
			ModOptionsButton[] modOptions = ModOptionsMenuApi.GetButtonsForDialog(this.mFromGameSelector);
			for (int i = 0; i < modOptions.Length; i++)
			{
				this.mModOptionButtons.Add(GameButton.MakeButton(ModOptionsButtonIdBase + i, this, modOptions[i].Label));
				this.mModOptionSpecs.Add(modOptions[i]);
			}
			this.mLinkCredits = new HyperlinkWidget(10, this);
			this.mLinkCredits.SetFont(Resources.FONT_BRIANNETOD12);
			this.mLinkCredits.mColor = new SexyColor(255, 255, 136);
			this.mLinkCredits.mOverColor = new SexyColor(0, 0, 255);
			this.mLinkCredits.mDoFinger = true;
			this.mLinkCredits.mLabel = TodStringFile.TodStringTranslate("[OPTIONS_CREDITS_LINK]");
			this.mLinkCredits.mUnderlineSize = 1;
			this.mLinkCredits.mUnderlineOffset = 1;
			if (this.mFromGameSelector)
			{
				this.mRestartButton.SetVisible(false);
				this.mBackToMainButton.SetVisible(false);
				this.mBackToGameButton.SetLabel("[DIALOG_BUTTON_OK]");
			}
			else
			{
				this.mTallBottom = (this.mApp.mGameScene != GameScenes.SCENE_LEVEL_INTRO);
				this.mLinkCredits.SetVisible(false);
			}
			if (this.mApp.mGameMode == GameMode.GAMEMODE_CHALLENGE_ICE || this.mApp.mGameMode == GameMode.GAMEMODE_CHALLENGE_ZEN_GARDEN || this.mApp.mGameMode == GameMode.GAMEMODE_TREE_OF_WISDOM)
			{
				this.mRestartButton.SetVisible(false);
			}
			if (this.mApp.mGameScene == GameScenes.SCENE_LEVEL_INTRO && !this.mApp.mBoard.mCutScene.IsSurvivalRepick())
			{
				this.mRestartButton.SetVisible(false);
			}
			if (!this.mApp.CanShowAlmanac() || this.mApp.mGameScene == GameScenes.SCENE_LEVEL_INTRO || this.mFromGameSelector)
			{
				this.mAlmanacButton.SetVisible(false);
			}
			base.CalcSize(0, 0);
		}

		
		public override void Dispose()
		{
			this.mHelpButton.Dispose();
			this.mAboutButton.Dispose();
			//this.mRunWhileLocked.Dispose();
			this.mMusicVolumeSlider.Dispose();
			this.mSfxVolumeSlider.Dispose();
			this.mVibrateCheckbox.Dispose();
			this.mAlmanacButton.Dispose();
			this.mRestartButton.Dispose();
			this.mBackToMainButton.Dispose();
			this.mBackToGameButton.Dispose();
			this.mDisplaySettingsButton.Dispose();
			for (int i = 0; i < this.mModOptionButtons.Count; i++) this.mModOptionButtons[i].Dispose();
			base.Dispose();
		}

		
		public override int GetPreferredHeight(int theWidth)
		{
			if (this.mFromGameSelector)
			{
				return (int)Constants.InvertAndScale(354f);
			}
			if (this.mApp.mGameScene == GameScenes.SCENE_LEVEL_INTRO)
			{
				return (int)Constants.InvertAndScale(310f);
			}
			return (int)Constants.InvertAndScale(340f);
		}

		
		public override void AddedToManager(WidgetManager theWidgetManager)
		{
			base.AddedToManager(theWidgetManager);
			this.AddWidget(this.mAlmanacButton);
			this.AddWidget(this.mRestartButton);
			this.AddWidget(this.mBackToMainButton);
			this.AddWidget(this.mMusicVolumeSlider);
			this.AddWidget(this.mSfxVolumeSlider);
			this.AddWidget(this.mVibrateCheckbox);
			//this.AddWidget(this.mRunWhileLocked);
			this.AddWidget(this.mCheatCheckBox);
			this.AddWidget(this.mBackToGameButton);
			this.AddWidget(this.mDisplaySettingsButton);
			for (int i = 0; i < this.mModOptionButtons.Count; i++) this.AddWidget(this.mModOptionButtons[i]);
			this.AddWidget(this.mLinkCredits);
			if (this.mFromGameSelector)
			{
				this.AddWidget(this.mAboutButton);
				this.AddWidget(this.mHelpButton);
			}
		}

		
		public override void RemovedFromManager(WidgetManager theWidgetManager)
		{
			base.RemovedFromManager(theWidgetManager);
			this.RemoveWidget(this.mAlmanacButton);
			this.RemoveWidget(this.mMusicVolumeSlider);
			this.RemoveWidget(this.mSfxVolumeSlider);
			this.RemoveWidget(this.mVibrateCheckbox);
			//this.RemoveWidget(this.mRunWhileLocked);
			this.RemoveWidget(this.mCheatCheckBox);
			this.RemoveWidget(this.mBackToMainButton);
			this.RemoveWidget(this.mBackToGameButton);
			this.RemoveWidget(this.mDisplaySettingsButton);
			for (int i = 0; i < this.mModOptionButtons.Count; i++) this.RemoveWidget(this.mModOptionButtons[i]);
			this.RemoveWidget(this.mRestartButton);
			this.RemoveWidget(this.mLinkCredits);
			if (this.mFromGameSelector)
			{
				this.RemoveWidget(this.mAboutButton);
				this.RemoveWidget(this.mHelpButton);
			}
		}

		
		public override void Resize(int theX, int theY, int theWidth, int theHeight)
		{
			base.Resize(theX, theY, theWidth, theHeight);
			int mHeight = AtlasResources.IMAGE_BUTTON_LEFT.mHeight;
			int theX2 = (int)Constants.InvertAndScale(244f);
			this.mMusicVolumeSlider.Resize(theX2, (int)Constants.InvertAndScale(66f), (int)Constants.InvertAndScale(135f), (int)Constants.InvertAndScale(40f));
			this.mSfxVolumeSlider.Resize(theX2, (int)Constants.InvertAndScale(93f), (int)Constants.InvertAndScale(135f), (int)Constants.InvertAndScale(40f));
			this.mVibrateCheckbox.Resize(theX2, (int)Constants.InvertAndScale(125f), (int)Constants.InvertAndScale(46f), (int)Constants.InvertAndScale(45f));
			//this.mRunWhileLocked.Resize(theX2, (int)Constants.InvertAndScale(195f), (int)Constants.InvertAndScale(46f), (int)Constants.InvertAndScale(45f));
			this.mCheatCheckBox.Resize(theX2, (int)Constants.InvertAndScale(195f), (int)Constants.InvertAndScale(46f), (int)Constants.InvertAndScale(45f));
			this.mMusicVolumeSlider.mY += (int)Constants.InvertAndScale(5f);
			this.mSfxVolumeSlider.mY += (int)Constants.InvertAndScale(15f);
			this.mVibrateCheckbox.mY += (int)Constants.InvertAndScale(25f);
			if (this.mFromGameSelector)
			{
				int num = (int)Constants.InvertAndScale(96f);
				// 底部四列：关于 / 帮助 / 显示设置 / 返回游戏
				this.mAboutButton.Resize(this.mWidth / 8 - num / 2, theHeight - (int)Constants.InvertAndScale(50f), num, mHeight);
				this.mHelpButton.Resize(this.mWidth * 3 / 8 - num / 2, theHeight - (int)Constants.InvertAndScale(50f), num, mHeight);
				this.mDisplaySettingsButton.Resize(this.mWidth * 5 / 8 - num / 2, theHeight - (int)Constants.InvertAndScale(50f), num, mHeight);
				this.mBackToGameButton.Resize(this.mWidth * 7 / 8 - num / 2, theHeight - (int)Constants.InvertAndScale(50f), num, mHeight);
				// MOD 注册的附加按钮：单个保持原左侧入口位置避免与右下 credits 重叠；多个时均匀排列在该行。
				int modCount0 = this.mModOptionButtons.Count;
				if (modCount0 > 0)
				{
					int modW0 = modCount0 == 1 ? (int)Constants.InvertAndScale(100f) : Math.Min((int)Constants.InvertAndScale(100f), Math.Max((int)Constants.InvertAndScale(60f), this.mWidth / modCount0 - (int)Constants.InvertAndScale(8f)));
					int modY0 = theHeight - (int)Constants.InvertAndScale(96f);
					for (int i = 0; i < modCount0; i++)
					{
						int centerX0 = modCount0 == 1 ? this.mWidth / 4 : this.mWidth * (2 * i + 1) / (2 * modCount0);
						this.mModOptionButtons[i].Resize(centerX0 - modW0 / 2, modY0, modW0, mHeight);
					}
				}
				this.mLinkCredits.Resize(theWidth - (int)Constants.InvertAndScale(175f), theHeight - (int)Constants.InvertAndScale(90f), (int)Constants.InvertAndScale(190f), this.mLinkCredits.mFont.GetHeight() + (int)Constants.InvertAndScale(8f));
				this.mVersionY = Constants.NewOptionsDialog_Version_Low_Y;
				return;
			}
			if (this.mApp.mGameScene == GameScenes.SCENE_LEVEL_INTRO)
			{
				int num2 = (int)Constants.InvertAndScale(96f);
				int introY = theHeight - (int)Constants.InvertAndScale(50f);
				// 返回游戏 / [MOD 注册按钮...] / 显示设置 / 主菜单：数量随已注册按钮自适应，未安装 modMenu 时不会留下空按钮/空位。
				this.mBackToGameButton.Resize(this.mWidth / 8 - num2 / 2, introY, num2, mHeight);
				int introSlots = 3 + this.mModOptionButtons.Count;
				int introSlot = 1;
				this.mBackToGameButton.Resize(this.mWidth * 1 / (2 * introSlots) - num2 / 2, introY, num2, mHeight);
				for (int i = 0; i < this.mModOptionButtons.Count; i++) this.mModOptionButtons[i].Resize(this.mWidth * (2 * introSlot++ + 1) / (2 * introSlots) - num2 / 2, introY, num2, mHeight);
				this.mDisplaySettingsButton.Resize(this.mWidth * (2 * introSlot++ + 1) / (2 * introSlots) - num2 / 2, introY, num2, mHeight);
				this.mBackToMainButton.Resize(this.mWidth * (2 * introSlot + 1) / (2 * introSlots) - num2 / 2, introY, num2, mHeight);
				this.mVersionY = Constants.NewOptionsDialog_Version_Low_Y;
				return;
			}
			// 游戏中暂停菜单保持原版高度：第一行放返回游戏 / 重新开始 / [MOD 注册按钮...] / 显示设置（按实际数量均分），第二行放主菜单与图鉴。
			int num3 = (int)Constants.InvertAndScale(124f);
			int firstRowW = (int)Constants.InvertAndScale(96f);
			int theY2 = theHeight - (int)Constants.InvertAndScale(79f);
			int theY3 = theHeight - (int)Constants.InvertAndScale(46f);
			int col1 = this.mWidth / 6 - num3 / 2;
			int col2 = this.mWidth / 2 - num3 / 2;
			int rowGap = (int)Constants.InvertAndScale(8f);
			int pauseSlots = 3 + this.mModOptionButtons.Count;
			if (pauseSlots > 4) firstRowW = Math.Max((int)Constants.InvertAndScale(56f), Math.Min(firstRowW, this.mWidth / pauseSlots - (int)Constants.InvertAndScale(8f)));
			int pauseSlot = 0;
			this.mBackToGameButton.Resize(this.mWidth * (2 * pauseSlot++ + 1) / (2 * pauseSlots) - firstRowW / 2, theY2, firstRowW, mHeight);
			this.mRestartButton.Resize(this.mWidth * (2 * pauseSlot++ + 1) / (2 * pauseSlots) - firstRowW / 2, theY2, firstRowW, mHeight);
			for (int i = 0; i < this.mModOptionButtons.Count; i++) this.mModOptionButtons[i].Resize(this.mWidth * (2 * pauseSlot++ + 1) / (2 * pauseSlots) - firstRowW / 2, theY2, firstRowW, mHeight);
			this.mDisplaySettingsButton.Resize(this.mWidth * (2 * pauseSlot + 1) / (2 * pauseSlots) - firstRowW / 2, theY2, firstRowW, mHeight);
			if (this.mApp.CanShowAlmanac())
			{
				this.mBackToMainButton.Resize(this.mWidth / 2 - num3 - rowGap / 2, theY3, num3, mHeight);
				this.mAlmanacButton.Resize(this.mWidth / 2 + rowGap / 2, theY3, num3, mHeight);
			}
			else
			{
				this.mBackToMainButton.Resize(col2, theY3, num3, mHeight);
			}
			this.mVersionY = Constants.NewOptionsDialog_Version_High_Y;
		}

		
		public override void Draw(Graphics g)
		{
			base.Draw(g);
			int newOptionsDialog_Music_Offset = Constants.NewOptionsDialog_Music_Offset;
			int newOptionsDialog_FX_Offset = Constants.NewOptionsDialog_FX_Offset;
			int newOptionsDialog_FullScreenOffset = Constants.NewOptionsDialog_FullScreenOffset;
			SexyColor theColor = new SexyColor(107, 109, 145);
			int num = this.mMusicSliderOn ? Constants.NewOptionsDialog_MusicLabel_On_Y : Constants.NewOptionsDialog_MusicLabel_Off_Y;
			GlobalStaticVars.mGlobalContent.SetLocalizeFont(Loc_Font.kArial);
			int num2 = -24;
			int num3 = 14;
			TodCommon.TodDrawString(g, this.mMusicSliderOn ? "[OPTIONS_MUSIC_VOLUME]" : "[OPTIONS_MUSIC_OFF]", num2 + Constants.NewOptionsDialog_MusicLabel_X, num3 + num + newOptionsDialog_Music_Offset, Resources.FONT_DWARVENTODCRAFT18, theColor, Constants.NewOptionsDialog_VibrationLabel_MaxWidth, DrawStringJustification.DS_ALIGN_RIGHT);
			TodCommon.TodDrawString(g, "[OPTIONS_SOUND_FX]", num2 + Constants.NewOptionsDialog_FXLabel_X, num3 + Constants.NewOptionsDialog_FXLabel_Y + newOptionsDialog_FX_Offset, Resources.FONT_DWARVENTODCRAFT18, theColor, Constants.NewOptionsDialog_VibrationLabel_MaxWidth, DrawStringJustification.DS_ALIGN_RIGHT);
			TodCommon.TodDrawString(g, "[OPTIONS_VABRATION]", num2 + Constants.NewOptionsDialog_VibrationLabel_X, num3 + Constants.NewOptionsDialog_VibrationLabel_Y + newOptionsDialog_FullScreenOffset, Resources.FONT_DWARVENTODCRAFT18, theColor, Constants.NewOptionsDialog_VibrationLabel_MaxWidth, DrawStringJustification.DS_ALIGN_RIGHT);
			//TodCommon.TodDrawString(g, "[OPTIONS_RUN_LOCKED]", num2 + Constants.NewOptionsDialog_VibrationLabel_X, num3 + Constants.NewOptionsDialog_LockedLabel_Y + newOptionsDialog_FullScreenOffset, Resources.FONT_DWARVENTODCRAFT18, theColor, Constants.NewOptionsDialog_VibrationLabel_MaxWidth, DrawStringJustification.DS_ALIGN_RIGHT);
			TodCommon.TodDrawString(g, "[OPTIONS_ADDON_CHEAT]", 
				num2 + Constants.NewOptionsDialog_VibrationLabel_X, 
				num3 + Constants.NewOptionsDialog_LockedLabel_Y + newOptionsDialog_FullScreenOffset, 
				Resources.FONT_DWARVENTODCRAFT18, 
				theColor, 
				Constants.NewOptionsDialog_VibrationLabel_MaxWidth, 
				DrawStringJustification.DS_ALIGN_RIGHT);
			TodCommon.TodDrawString(g, LawnApp.AppVersionNumber, num2 + this.mWidth / 2, num3 - 3 + this.mVersionY, Resources.FONT_PICO129, theColor, DrawStringJustification.DS_ALIGN_CENTER);
		}

		
		public virtual void SliderVal(int theId, double theVal)
		{
			switch (theId)
			{
			case 4:
				if (theVal > GameConstants.MUSIC_SLIDER_THRESHOLD && !this.mApp.mMusicEnabled)
				{
					this.mApp.EnableMusic(true);
				}
				else if (theVal < GameConstants.MUSIC_SLIDER_THRESHOLD && this.mApp.mMusicEnabled)
				{
					this.mApp.EnableMusic(false);
				}
				this.mMusicSliderOn = this.mApp.mMusicEnabled;
				this.mApp.SetMusicVolume(theVal);
				this.mApp.mSoundSystem.RehookupSoundWithMusicVolume();
				return;
			case 5:
				this.mApp.SetSfxVolume(theVal);
				this.mApp.mSoundSystem.RehookupSoundWithMusicVolume();
				if (!this.mSfxVolumeSlider.mDragging)
				{
					this.mApp.PlaySample(Resources.SOUND_BUTTONCLICK);
				}
				return;
			default:
				return;
			}
		}

		
		public override void CheckboxChecked(int theId, bool check)
		{
			this.mApp.PlaySample(Resources.SOUND_BUTTONCLICK);
			switch (theId) 
			{
				case 8:
					this.mApp.mPlayerInfo.mDoVibration = check;
					return;
				//case 11:
				//	this.SetRunWhenLocked(check);
				//	string theDialogHeader = string.Empty;
				//	string theDialogLines = string.Empty;
				//	theDialogHeader = TodStringFile.TodStringTranslate("[WARNING]");
				//	theDialogLines = TodStringFile.TodStringTranslate("[OPTIONS_RUN_LOCKED_MSG]");
				//	LawnDialog lawnDialog = this.mApp.DoDialog(Dialogs.RESTART_WARNING, true, theDialogHeader, theDialogLines, "", 3);
				//	lawnDialog.mLawnYesButton.mLabel = TodStringFile.TodStringTranslate("[DIALOG_BUTTON_OK]");
				//	return;
				case 11:
					this.mApp.mPlayerInfo.mHasUsedCheatKeys = check;
					if (this.mApp.mGameSelector != null) 
					{
						if (check)
						{
							mApp.mGameSelector.AddWidget(mApp.mGameSelector.mChallengePageSurvivalButton);
							mApp.mGameSelector.AddWidget(mApp.mGameSelector.mChallengePageLimboButton);
						}
						else
						{
							mApp.mGameSelector.RemoveWidget(mApp.mGameSelector.mChallengePageSurvivalButton);
							mApp.mGameSelector.RemoveWidget(mApp.mGameSelector.mChallengePageLimboButton);
						}
					}
					return;
				default:
					return;
			}
		}

		
		public override void ButtonPress(int theId)
		{
			this.mApp.PlaySample(Resources.SOUND_GRAVEBUTTON);
		}

		
		public override bool BackButtonPress()
		{
			int mId = this.mBackToGameButton.mId;
			this.ButtonPress(mId);
			this.ButtonDepress(mId);
			return true;
		}

		
		public override void ButtonDepress(int theId)
		{
			base.ButtonDepress(theId);
			switch (theId)
			{
			case 0:
				this.mApp.DoAlmanacDialog(SeedType.SEED_NONE, ZombieType.ZOMBIE_INVALID, null);
				return;
			case 1:
				if (this.mApp.mBoard != null && this.mApp.mBoard.NeedSaveGame())
				{
					this.mApp.DoConfirmBackToMain();
					return;
				}
				if (this.mApp.mBoard != null && this.mApp.mBoard.mCutScene != null && this.mApp.mBoard.mCutScene.IsSurvivalRepick())
				{
					this.mApp.DoConfirmBackToMain();
					return;
				}
				this.mApp.mBoardResult = BoardResult.BOARDRESULT_QUIT;
				this.mApp.DoBackToMain();
				return;
			case 2:
				if (this.mApp.mBoard != null)
				{
					string theDialogHeader = string.Empty;
					string theDialogLines = string.Empty;
					if (this.mApp.IsPuzzleMode())
					{
						theDialogHeader = "[RESTART_PUZZLE_HEADER]";
						theDialogLines = "[RESTART_PUZZLE_BODY]";
					}
					else if (this.mApp.IsChallengeMode())
					{
						theDialogHeader = "[RESTART_CHALLENGE_HEADER]";
						theDialogLines = "[RESTART_CHALLENGE_BODY]";
					}
					else if (this.mApp.IsSurvivalMode())
					{
						theDialogHeader = "[RESTART_SURVIVAL_HEADER]";
						theDialogLines = "[RESTART_SURVIVAL_BODY]";
					}
					else
					{
						theDialogHeader = "[RESTART_LEVEL_HEADER]";
						theDialogLines = "[RESTART_LEVEL_BODY]";
					}
					LawnDialog lawnDialog = this.mApp.DoDialog(Dialogs.DIALOG_CONFIRM_IN_GAME_RESTART, true, theDialogHeader, theDialogLines, "", 1);
					lawnDialog.mLawnYesButton.mLabel = TodStringFile.TodStringTranslate("[DIALOG_BUTTON_OK]");
					lawnDialog.mLawnNoButton.mLabel = TodStringFile.TodStringTranslate("[DIALOG_BUTTON_CANCEL]");
					lawnDialog.mSpaceAfterHeader = (int)Constants.InvertAndScale(20f);
					lawnDialog.mMinWidth = (int)Constants.InvertAndScale(350f);
					lawnDialog.CalcSize(0, 0);
					return;
				}
				break;
			case 3:
				this.mApp.CheckForUpdates();
				break;
			case 4:
			case 5:
			case 8:
			case 9:
				break;
			case 6:
				this.mApp.KillNewOptionsDialog();
				this.mApp.KillGameSelector();
				this.mApp.ShowAwardScreen(AwardType.AWARD_HELP_ZOMBIE_NOTE, false);
				return;
			case 7:
			{
				string empty = string.Empty;
				string theDialogLines2 = string.Empty;
				empty = string.Empty;
				theDialogLines2 = TodStringFile.TodStringTranslate("[ABOUT_1]") + LawnApp.AppVersionNumber
					+ "\n\nMOD版作者：Daailizun、HSSIIAAo";
				LawnDialog lawnDialog2 = this.mApp.DoDialog(Dialogs.DIALOG_ABOUT, true, empty, theDialogLines2,"", 3);
				lawnDialog2.mMinWidth = (int)Constants.InvertAndScale(350f); //350f
				lawnDialog2.mLawnYesButton.mLabel = TodStringFile.TodStringTranslate("[BACK]");
				lawnDialog2.CalcSize(0, 0);
				return;
			}
			case 10:
				this.mApp.KillNewOptionsDialog();
				this.mApp.KillGameSelector();
				this.mApp.ShowCreditScreen();
				return;
			case 201:
				this.mApp.DoDisplaySettingsDialog();
				return;
			default:
				int modIndex = theId - ModOptionsButtonIdBase;
				if (modIndex >= 0 && modIndex < this.mModOptionSpecs.Count)
				{
					// 只有注册该按钮的 MOD 回调决定后续行为（例如 modMenu 自行关闭选项并打开面板）；宿主不内置任何 MOD 入口逻辑。
					ModOptionsMenuApi.InvokeButton(this.mModOptionSpecs[modIndex]);
					return;
				}
				if (theId != 1000)
				{
					return;
				}
				this.mApp.WriteCurrentUserConfig();
				return;
			}
		}

		
		public override void KeyDown(KeyCode theKey)
		{
			if (this.mApp.mBoard != null)
			{
				this.mApp.mBoard.DoTypingCheck(theKey);
			}
			if (theKey == KeyCode.KEYCODE_SPACE || theKey == KeyCode.KEYCODE_RETURN)
			{
				base.ButtonDepress(1000);
				return;
			}
			if (theKey == KeyCode.KEYCODE_ESCAPE)
			{
				base.ButtonDepress(1001);
			}
		}

		
		public override void Update()
		{
			base.Update();
			if (this.mMusicSliderOn && (!this.mApp.mMusicEnabled || this.mApp.GetMusicVolume() == 0.0))
			{
				this.mMusicSliderOn = false;
				this.mMusicVolumeSlider.SetValue(0.0);
			}
		}

		
		private void SetRunWhenLocked(bool value)
		{
			Main.RunWhenLocked = value;
			this.mApp.mPlayerInfo.mRunWhileLocked = value;
		}

		
		public Slider mMusicVolumeSlider;

		
		public Slider mSfxVolumeSlider;

		
		public Checkbox mVibrateCheckbox;

		
		public Checkbox mRunWhileLocked;


		public Checkbox mCheatCheckBox;

		
		public string mVersion = string.Empty;

		
		public int mVersionY;

		
		public LawnStoneButton mAlmanacButton;

		
		public LawnStoneButton mBackToMainButton;

		
		public LawnStoneButton mRestartButton;

		
		public LawnStoneButton mBackToGameButton;

		
		public HyperlinkWidget mLinkCredits;

		
		public LawnStoneButton mAboutButton;

		
		public LawnStoneButton mHelpButton;

		private const int ModOptionsButtonIdBase = 300;
		private readonly List<LawnStoneButton> mModOptionButtons = new List<LawnStoneButton>();
		private readonly List<ModOptionsButton> mModOptionSpecs = new List<ModOptionsButton>();
		public LawnStoneButton mDisplaySettingsButton;

			
		public bool mFromGameSelector;

		
		public bool mMusicSliderOn;
	}
}
