using System;
using Sexy;

namespace Lawn
{
	/// <summary>
	/// 原生显示设置对话框：分辨率、全屏、无边框、缩放策略与宽屏适配开关。
	/// 每次修改立即通过 DisplayManager 应用并持久化到 display_settings.json；
	/// 宽屏关闭时逻辑画布恒为 800x480（逐像素保持原版），开启后宽度随窗口宽高比扩展。
	/// </summary>
	internal sealed class DisplaySettingsDialog : LawnDialog
	{
		private const int PrevResolutionId = 100;
		private const int ResolutionInfoId = 101;
		private const int NextResolutionId = 102;
		private const int ScaleModeId = 103;
		private const int FullScreenId = 104;
		private const int BorderlessId = 105;
		private const int ResetId = 106;
		private const int WideScreenId = 107;

		private readonly LawnStoneButton mPrevResolutionButton;
		private readonly LawnStoneButton mResolutionInfoButton;
		private readonly LawnStoneButton mNextResolutionButton;
		private readonly LawnStoneButton mScaleModeButton;
		private readonly LawnStoneButton mFullScreenButton;
		private readonly LawnStoneButton mBorderlessButton;
		private readonly LawnStoneButton mResetButton;
		private readonly LawnStoneButton mWideScreenButton;

		private DisplayResolution[] mResolutions = new DisplayResolution[0];
		private bool mSubscribed;

		public DisplaySettingsDialog(LawnApp theApp)
			: base(theApp, null, (int)Dialogs.DIALOG_DISPLAYSETTINGS, true, "显示设置", "", "[DIALOG_BUTTON_OK]", 3)
		{
			// 自绘控件占用中下部空间，标题下方只放状态/说明文本。
			this.mVerticalCenterText = false;
			this.mTallBottom = true;
			this.mButtonHeight = (int)Constants.InvertAndScale(33f);
			this.mPrevResolutionButton = GameButton.MakeButton(PrevResolutionId, this, "<");
			this.mResolutionInfoButton = GameButton.MakeButton(ResolutionInfoId, this, "分辨率");
			this.mNextResolutionButton = GameButton.MakeButton(NextResolutionId, this, ">");
			this.mScaleModeButton = GameButton.MakeButton(ScaleModeId, this, "缩放策略");
			this.mFullScreenButton = GameButton.MakeButton(FullScreenId, this, "全屏");
			this.mBorderlessButton = GameButton.MakeButton(BorderlessId, this, "无边框");
			this.mResetButton = GameButton.MakeButton(ResetId, this, "恢复默认设置");
			this.mWideScreenButton = GameButton.MakeButton(WideScreenId, this, "宽屏适配");
			this.mResolutions = LoadResolutions();
			DisplayManager.Changed += this.OnDisplaySettingsChanged;
			this.mSubscribed = true;
			this.RefreshControls();
		}

		private static DisplayResolution[] LoadResolutions()
		{
			try
			{
				DisplayResolution[] list = DisplayManager.GetAvailableResolutions();
				if (list != null && list.Length > 0)
				{
					return list;
				}
			}
			catch
			{
			}
			DisplaySettings current = DisplayManager.Current;
			return new DisplayResolution[]
			{
				new DisplayResolution(current.Width, current.Height)
			};
		}

		public override int GetPreferredHeight(int theWidth)
		{
			// 逻辑画布为 800x480：窗口高度必须小于 BOARD_HEIGHT，否则居中后
			// mY 为负会把顶部标题/边框裁掉。312f * 1.5 ≈ 468，上下各留边距。
			int height = (int)Constants.InvertAndScale(312f);
			return Math.Min(height, Constants.BOARD_HEIGHT - (int)Constants.InvertAndScale(8f));
		}

		public override void Dispose()
		{
			if (this.mSubscribed)
			{
				DisplayManager.Changed -= this.OnDisplaySettingsChanged;
				this.mSubscribed = false;
			}
			if (this.mPrevResolutionButton != null) this.mPrevResolutionButton.Dispose();
			if (this.mResolutionInfoButton != null) this.mResolutionInfoButton.Dispose();
			if (this.mNextResolutionButton != null) this.mNextResolutionButton.Dispose();
			if (this.mScaleModeButton != null) this.mScaleModeButton.Dispose();
			if (this.mFullScreenButton != null) this.mFullScreenButton.Dispose();
			if (this.mBorderlessButton != null) this.mBorderlessButton.Dispose();
			if (this.mResetButton != null) this.mResetButton.Dispose();
			if (this.mWideScreenButton != null) this.mWideScreenButton.Dispose();
			base.Dispose();
		}

		public override void AddedToManager(WidgetManager theWidgetManager)
		{
			base.AddedToManager(theWidgetManager);
			this.AddWidget(this.mPrevResolutionButton);
			this.AddWidget(this.mResolutionInfoButton);
			this.AddWidget(this.mNextResolutionButton);
			this.AddWidget(this.mScaleModeButton);
			this.AddWidget(this.mFullScreenButton);
			this.AddWidget(this.mBorderlessButton);
			this.AddWidget(this.mResetButton);
			this.AddWidget(this.mWideScreenButton);
		}

		public override void RemovedFromManager(WidgetManager theWidgetManager)
		{
			this.RemoveWidget(this.mPrevResolutionButton);
			this.RemoveWidget(this.mResolutionInfoButton);
			this.RemoveWidget(this.mNextResolutionButton);
			this.RemoveWidget(this.mScaleModeButton);
			this.RemoveWidget(this.mFullScreenButton);
			this.RemoveWidget(this.mBorderlessButton);
			this.RemoveWidget(this.mResetButton);
			this.RemoveWidget(this.mWideScreenButton);
			base.RemovedFromManager(theWidgetManager);
		}

		public override void Resize(int theX, int theY, int theWidth, int theHeight)
		{
			base.Resize(theX, theY, theWidth, theHeight);
			int margin = (int)Constants.InvertAndScale(40f);
			int rowH = (int)Constants.InvertAndScale(30f);
			int rowGap = (int)Constants.InvertAndScale(5f);
			int arrowW = (int)Constants.InvertAndScale(40f);
			int contentWidth = Math.Max(120, theWidth - margin * 2);
			int infoW = Math.Max(80, contentWidth - arrowW * 2 - rowGap * 2);
			// 标题与说明文本位于控件上方；底部约 110 逻辑像素留给「确定」按钮，
			// 四行控件需在按钮上方结束（468 高度下：y3 + rowH = 339 < 358）。
			int top = (int)Constants.InvertAndScale(92f);
			int y0 = top;
			this.mPrevResolutionButton.Resize(margin, y0, arrowW, rowH);
			this.mResolutionInfoButton.Resize(margin + arrowW + rowGap, y0, infoW, rowH);
			this.mNextResolutionButton.Resize(margin + arrowW + rowGap + infoW + rowGap, y0, arrowW, rowH);
			int y1 = y0 + rowH + rowGap;
			this.mScaleModeButton.Resize(margin, y1, contentWidth, rowH);
			int y2 = y1 + rowH + rowGap;
			int halfW = Math.Max(80, (contentWidth - rowGap) / 2);
			this.mFullScreenButton.Resize(margin, y2, halfW, rowH);
			this.mBorderlessButton.Resize(margin + contentWidth - halfW, y2, halfW, rowH);
			int y3 = y2 + rowH + rowGap;
			// 第 4 行：左半“宽屏适配”开关，右半“恢复默认设置”，不新增行高以免挤压底部按钮区。
			this.mWideScreenButton.Resize(margin, y3, halfW, rowH);
			this.mResetButton.Resize(margin + contentWidth - halfW, y3, halfW, rowH);
		}

		private void OnDisplaySettingsChanged(DisplaySettings theSettings)
		{
			this.RefreshControls();
		}

		private void RefreshControls()
		{
			DisplaySettings settings = DisplayManager.Current;
			bool supportsWindowed = DisplayManager.SupportsWindowedMode;
			bool isFullScreen = supportsWindowed && settings.FullScreen;
			bool canCycleResolution = supportsWindowed && !isFullScreen && this.mResolutions != null && this.mResolutions.Length > 1;
			if (isFullScreen)
			{
				// PC 全屏使用无边框窗口全屏（桌面分辨率），分辨率选择只在窗口化时生效。
				DisplayResolution desktop = DisplayManager.GetCurrentDisplayResolution();
				this.mResolutionInfoButton.SetLabel(string.Format("桌面 {0} x {1} (全屏)", desktop.Width, desktop.Height));
			}
			else
			{
				this.mResolutionInfoButton.SetLabel(string.Format("{0} x {1}", settings.Width, settings.Height));
			}
			this.mResolutionInfoButton.SetDisabled(!canCycleResolution);
			this.mPrevResolutionButton.SetDisabled(!canCycleResolution);
			this.mNextResolutionButton.SetDisabled(!canCycleResolution);
			this.mScaleModeButton.SetLabel("缩放策略: " + DisplaySettings.GetScaleModeDisplayName(settings.ScaleMode));
			this.mScaleModeButton.SetDisabled(false);
			this.mWideScreenButton.SetLabel("宽屏适配: " + (settings.WideScreen ? "开" : "关"));
			this.mWideScreenButton.SetDisabled(false);
			if (supportsWindowed)
			{
				this.mFullScreenButton.SetLabel("全屏: " + (settings.FullScreen ? "开" : "关"));
				this.mFullScreenButton.SetDisabled(false);
				this.mBorderlessButton.SetLabel("无边框: " + (settings.Borderless ? "开" : "关"));
				this.mBorderlessButton.SetDisabled(settings.FullScreen);
			}
			else
			{
				this.mFullScreenButton.SetLabel("全屏: 开 (平台固定)");
				this.mFullScreenButton.SetDisabled(true);
				this.mBorderlessButton.SetLabel("无边框: 不支持");
				this.mBorderlessButton.SetDisabled(true);
			}
			// 标题下方只保留固定说明；操作结果不再写入 mDialogLines，避免长状态文字向下压到按钮区域。
			this.mDialogLines = "修改会立即生效并保存到 " + DisplayManager.ConfigFileName;
			this.MarkDirty();
		}

		private int FindResolutionIndex(DisplaySettings theSettings)
		{
			if (this.mResolutions == null)
			{
				return -1;
			}
			for (int i = 0; i < this.mResolutions.Length; i++)
			{
				if (this.mResolutions[i].Width == theSettings.Width && this.mResolutions[i].Height == theSettings.Height)
				{
					return i;
				}
			}
			return -1;
		}

		private void StepResolution(int theDelta)
		{
			if (!DisplayManager.SupportsWindowedMode || DisplayManager.Current.FullScreen || this.mResolutions == null || this.mResolutions.Length <= 1)
			{
				return;
			}
			DisplaySettings settings = DisplayManager.Current;
			int index = this.FindResolutionIndex(settings);
			if (index < 0)
			{
				index = 0;
			}
			else
			{
				index = (index + theDelta + this.mResolutions.Length) % this.mResolutions.Length;
			}
			DisplayResolution target = this.mResolutions[index];
			if (target.Width == settings.Width && target.Height == settings.Height)
			{
				return;
			}
			settings.Width = target.Width;
			settings.Height = target.Height;
			this.CommitSettings(settings);
		}

		private void StepScaleMode()
		{
			DisplayScaleMode[] modes = DisplayManager.GetAvailableScaleModes();
			if (modes == null || modes.Length == 0)
			{
				return;
			}
			DisplaySettings settings = DisplayManager.Current;
			int index = Array.IndexOf(modes, settings.ScaleMode);
			if (index < 0)
			{
				index = 0;
			}
			else
			{
				index = (index + 1) % modes.Length;
			}
			settings.ScaleMode = modes[index];
			this.CommitSettings(settings);
		}

		private void CommitSettings(DisplaySettings theSettings)
		{
			DisplayManager.Apply(theSettings, true);
			// 对话框不追加“已保存…”状态行：该行在部分字体下换行后会与底部按钮重叠。
			// DisplayManager.Apply 自行负责失败回滚并保留 LastError 供设置页其它入口查询。
			this.RefreshControls();
		}

		public override void ButtonDepress(int theId)
		{
			if (theId == 1000 || theId == 1001)
			{
				if (this.mApp != null)
				{
					this.mApp.KillDialog(Dialogs.DIALOG_DISPLAYSETTINGS);
				}
				return;
			}
			if (this.mUpdateCnt <= this.mButtonDelay)
			{
				return;
			}
			switch (theId)
			{
				case PrevResolutionId:
					this.StepResolution(-1);
					return;
				case ResolutionInfoId:
				case NextResolutionId:
					this.StepResolution(1);
					return;
				case ScaleModeId:
					this.StepScaleMode();
					return;
				case FullScreenId:
				{
					if (!DisplayManager.SupportsWindowedMode)
					{
						return;
					}
					DisplaySettings settings = DisplayManager.Current;
					settings.FullScreen = !settings.FullScreen;
					if (settings.FullScreen)
					{
						settings.Borderless = false;
					}
					this.CommitSettings(settings);
					return;
				}
				case BorderlessId:
				{
					DisplaySettings settings = DisplayManager.Current;
					if (!DisplayManager.SupportsWindowedMode || settings.FullScreen)
					{
						return;
					}
					settings.Borderless = !settings.Borderless;
					this.CommitSettings(settings);
					return;
				}
				case WideScreenId:
				{
					DisplaySettings wideSettings = DisplayManager.Current;
					wideSettings.WideScreen = !wideSettings.WideScreen;
					this.CommitSettings(wideSettings);
					return;
				}
				case ResetId:
					this.CommitSettings(DisplayManager.CreateDefaultSettings());
					this.mResolutions = LoadResolutions();
					this.RefreshControls();
					return;
				default:
					base.ButtonDepress(theId);
					return;
			}
		}

		public override void KeyDown(KeyCode theKey)
		{
			if (theKey == KeyCode.KEYCODE_ESCAPE)
			{
				this.ButtonDepress(1000);
				return;
			}
			base.KeyDown(theKey);
		}
	}
}
