using System;
using System.Collections.Generic;
using Sexy;
using Lawn.Modding;

namespace Lawn
{
	/// <summary>主线通关后，多 MOD 同时注册冒险模式时的选择面板：按 MOD 列出各自下一个未通关的自定义冒险关。</summary>
	internal sealed class ModAdventureSelectDialog : LawnDialog
	{
		private const int OptionButtonBaseId = 2200;
		private const int PrevButtonId = 2300;
		private const int NextButtonId = 2301;
		private const int RowsPerPage = 4;
		private readonly List<Modding.ModLevelDefinition> mOptions;
		private readonly List<LawnStoneButton> mOptionButtons = new List<LawnStoneButton>();
		private readonly LawnStoneButton mPrevButton;
		private readonly LawnStoneButton mNextButton;
		private int mPage;
		private int mPageCount;

		public ModAdventureSelectDialog(LawnApp theApp, IReadOnlyList<Modding.ModLevelDefinition> theOptions)
			: base(theApp, null, (int)Dialogs.DIALOG_MODADVENTURE, true, "选择冒险模式", "", "[DIALOG_BUTTON_CANCEL]", 3)
		{
			this.mOptions = new List<Modding.ModLevelDefinition>();
			if (theOptions != null) for (int i = 0; i < theOptions.Count; i++) if (theOptions[i] != null) this.mOptions.Add(theOptions[i]);
			this.mPageCount = Math.Max(1, (this.mOptions.Count + RowsPerPage - 1) / RowsPerPage);
			this.mDialogLines = "多个 MOD 提供了冒险新篇。\n请选择要游玩的 MOD 冒险：";
			for (int i = 0; i < RowsPerPage; i++)
			{
				this.mOptionButtons.Add(GameButton.MakeButton(OptionButtonBaseId + i, this, ""));
			}
			this.mPrevButton = GameButton.MakeButton(PrevButtonId, this, "上一页");
			this.mNextButton = GameButton.MakeButton(NextButtonId, this, "下一页");
			this.mTallBottom = true;
			this.CalcSize(0, 70);
			this.RefreshPage();
		}

		private string GetOwnerDisplayName(string theOwnerId)
		{
			try
			{
				IReadOnlyList<ModInfo> mods = ModLoader.LoadedMods;
				for (int i = 0; i < mods.Count; i++)
				{
					ModInfo m = mods[i];
					if (m != null && string.Equals(m.Id, theOwnerId, StringComparison.OrdinalIgnoreCase))
					{
						return string.IsNullOrEmpty(m.Name) ? m.Id : m.Name;
					}
				}
			}
			catch { }
			return string.IsNullOrEmpty(theOwnerId) ? "MOD" : theOwnerId;
		}

		private void RefreshPage()
		{
			if (this.mPage < 0) this.mPage = 0;
			if (this.mPage >= this.mPageCount) this.mPage = this.mPageCount - 1;
			for (int i = 0; i < this.mOptionButtons.Count; i++)
			{
				LawnStoneButton btn = this.mOptionButtons[i];
				int idx = this.mPage * RowsPerPage + i;
				if (idx < this.mOptions.Count)
				{
					Modding.ModLevelDefinition def = this.mOptions[idx];
					string label = this.GetOwnerDisplayName(def.OwnerId) + "  ·  " + def.Name;
					btn.SetLabel(label);
					btn.SetDisabled(false);
					btn.mVisible = true;
				}
				else
				{
					btn.SetLabel("");
					btn.SetDisabled(true);
					btn.mVisible = false;
				}
			}
			bool hasPages = this.mPageCount > 1;
			this.mPrevButton.mVisible = hasPages && this.mPage > 0;
			this.mPrevButton.SetDisabled(!(hasPages && this.mPage > 0));
			this.mNextButton.mVisible = hasPages && this.mPage < this.mPageCount - 1;
			this.mNextButton.SetDisabled(!(hasPages && this.mPage < this.mPageCount - 1));
			this.MarkDirty();
		}

		public override int GetPreferredHeight(int theWidth)
		{
			int baseHeight = base.GetPreferredHeight(theWidth);
			int rowH = AtlasResources.IMAGE_BUTTON_LEFT.mHeight + 6;
			return baseHeight + (RowsPerPage + 2) * rowH;
		}

		public override void Resize(int theX, int theY, int theWidth, int theHeight)
		{
			base.Resize(theX, theY, theWidth, theHeight);
			int rowH = AtlasResources.IMAGE_BUTTON_LEFT.mHeight + 6;
			int btnW = Math.Max((int)Constants.InvertAndScale(220f), theWidth - (int)Constants.InvertAndScale(120f));
			int btnX = (theWidth - btnW) / 2;
			int footerY = this.mLawnYesButton != null ? this.mLawnYesButton.mY : theHeight - rowH - 10;
			int startY = footerY - (RowsPerPage + 2) * rowH;
			for (int i = 0; i < this.mOptionButtons.Count; i++)
			{
				this.mOptionButtons[i].Resize(btnX, startY + i * rowH, btnW, rowH - 6);
			}
			int navY = startY + RowsPerPage * rowH;
			int navW = Math.Max((int)Constants.InvertAndScale(110f), btnW / 2 - 8);
			this.mPrevButton.Resize(btnX, navY, navW, rowH - 6);
			this.mNextButton.Resize(btnX + btnW - navW, navY, navW, rowH - 6);
		}

		public override void AddedToManager(WidgetManager theWidgetManager)
		{
			base.AddedToManager(theWidgetManager);
			for (int i = 0; i < this.mOptionButtons.Count; i++) this.AddWidget(this.mOptionButtons[i]);
			this.AddWidget(this.mPrevButton);
			this.AddWidget(this.mNextButton);
		}

		public override void RemovedFromManager(WidgetManager theWidgetManager)
		{
			for (int i = 0; i < this.mOptionButtons.Count; i++) this.RemoveWidget(this.mOptionButtons[i]);
			this.RemoveWidget(this.mPrevButton);
			this.RemoveWidget(this.mNextButton);
			base.RemovedFromManager(theWidgetManager);
		}

		public override void Dispose()
		{
			for (int i = 0; i < this.mOptionButtons.Count; i++) this.mOptionButtons[i].Dispose();
			this.mPrevButton.Dispose();
			this.mNextButton.Dispose();
			base.Dispose();
		}

		public override void ButtonDepress(int theId)
		{
			if (theId >= OptionButtonBaseId && theId < OptionButtonBaseId + RowsPerPage)
			{
				int idx = this.mPage * RowsPerPage + (theId - OptionButtonBaseId);
				if (idx >= 0 && idx < this.mOptions.Count)
				{
					string levelId = this.mOptions[idx].Id;
					this.mApp.KillDialog(Dialogs.DIALOG_MODADVENTURE);
					Modding.ModLevelRegistry.LaunchCustomLevel(levelId);
				}
				return;
			}
			if (theId == PrevButtonId)
			{
				if (this.mPage > 0) { this.mPage--; this.RefreshPage(); if (this.mApp != null) this.mApp.PlaySample(Resources.SOUND_TAP); }
				return;
			}
			if (theId == NextButtonId)
			{
				if (this.mPage < this.mPageCount - 1) { this.mPage++; this.RefreshPage(); if (this.mApp != null) this.mApp.PlaySample(Resources.SOUND_TAP); }
				return;
			}
			if (this.mLawnYesButton != null && theId == this.mLawnYesButton.mId)
			{
				this.mApp.KillDialog(Dialogs.DIALOG_MODADVENTURE);
				return;
			}
			base.ButtonDepress(theId);
		}
	}
}
