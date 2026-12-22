using System;
using System.Collections.Generic;
using Sexy;

namespace Lawn.ResourcePacks
{
	/// <summary>Native entry point for the independent resource pack manager (no mod context/folder coupling).</summary>
	public static class ResourcePackManagerUI
	{
		private const int ManagerDialogId = 9010, ConflictsDialogId = 9011;
		private static bool sPendingOpen, sHooked;
		public static bool IsOpen { get { LawnApp app = GlobalStaticVars.gSexyAppBase as LawnApp; return app != null && app.GetDialog((Dialogs)ManagerDialogId) != null; } }

		public static void Open()
		{
			if (!DialogResourcesReady())
			{
				sPendingOpen = true;
				if (!sHooked) { sHooked = true; Modding.ModEvents.UpdateFrame += OnUpdateFrame; }
				return;
			}
			OpenNow();
		}

		private static bool DialogResourcesReady()
		{
			return Resources.FONT_DWARVENTODCRAFT15 != null && Resources.FONT_CONTINUUMBOLD14OUTLINE != null && Resources.FONT_HOUSEOFTERROR16 != null
				&& AtlasResources.IMAGE_DIALOG_TOPLEFT != null && AtlasResources.IMAGE_DIALOG_TOPRIGHT != null && AtlasResources.IMAGE_DIALOG_TOPMIDDLE != null
				&& AtlasResources.IMAGE_DIALOG_BOTTOMLEFT != null && AtlasResources.IMAGE_DIALOG_BOTTOMMIDDLE != null && AtlasResources.IMAGE_DIALOG_BIGBOTTOMLEFT != null;
		}

		private static void OnUpdateFrame(object sender, Modding.ModFrameEventArgs e)
		{
			if (!sPendingOpen) { Modding.ModEvents.UpdateFrame -= OnUpdateFrame; sHooked = false; return; }
			if (!DialogResourcesReady()) return;
			sPendingOpen = false; Modding.ModEvents.UpdateFrame -= OnUpdateFrame; sHooked = false;
			OpenNow();
		}

		private static void OpenNow()
		{
			LawnApp app = GlobalStaticVars.gSexyAppBase as LawnApp;
			if (app == null || app.GetDialog((Dialogs)ManagerDialogId) != null) return;
			try
			{
				ResourcePackManager.Reload();
				ResourcePackManagerDialog dialog = new ResourcePackManagerDialog(app);
				int width = (int)Constants.InvertAndScale(620f);
				int height = dialog.GetPreferredHeight(width);
				LawnApp.CenterDialog(dialog, width, height);
				app.AddDialog((Dialogs)ManagerDialogId, dialog);
				app.mWidgetManager.SetFocus(dialog);
			}
			catch (Exception ex) { Modding.ModDiagnostics.Log("ResourcePack", "open manager failed: " + ex); }
		}
	}

	internal sealed class ResourcePackManagerDialog : LawnDialog
	{
		private const int RowBase = 3200, PrevId = 3210, NextId = 3211, ToggleId = 3220, UpId = 3221, DownId = 3222, ConflictsId = 3223, ReloadId = 3224, CloseId = 3225;
		private const int PageSize = 5;
		private readonly List<LawnStoneButton> mRows = new List<LawnStoneButton>();
		private readonly LawnStoneButton mPrev, mNext, mToggle, mUp, mDown, mConflicts, mReload, mClose;
		private ResourcePackInfo[] mPacks = new ResourcePackInfo[0];
		private int mSelectedIdHash, mPage;

		public ResourcePackManagerDialog(LawnApp theApp) : base(theApp, null, 9010, true, "资源包管理", "", "关闭", 3)
		{
			this.mDialogLines = "资源包独立存放于 ResourcePacks/（与 Mods/ 分开）。列表按优先级从高到低排列；点击选择，再启用/停用或上移/下移。";
			for (int i = 0; i < PageSize; i++) this.mRows.Add(GameButton.MakeButton(RowBase + i, this, ""));
			this.mPrev = GameButton.MakeButton(PrevId, this, "上一页");
			this.mNext = GameButton.MakeButton(NextId, this, "下一页");
			this.mToggle = GameButton.MakeButton(ToggleId, this, "启用/停用");
			this.mUp = GameButton.MakeButton(UpId, this, "上移(提高优先级)");
			this.mDown = GameButton.MakeButton(DownId, this, "下移");
			this.mConflicts = GameButton.MakeButton(ConflictsId, this, "查看冲突");
			this.mReload = GameButton.MakeButton(ReloadId, this, "重新扫描");
			this.mClose = GameButton.MakeButton(CloseId, this, "关闭");
			// 原版底部大按钮在手机分辨率下会被列表/操作按钮挤出可见区域；统一使用面板内固定行的“关闭”按钮，隐藏原版按钮防止重复。
			if (this.mLawnYesButton != null) { this.mLawnYesButton.mLabel = "关闭"; this.mLawnYesButton.mVisible = false; }
			this.mTallBottom = true;
			this.CalcSize(0, 70);
			this.Refresh();
		}

		private void Refresh()
		{
			this.mPacks = ResourcePackManager.GetPacks();
			int pages = Math.Max(1, (this.mPacks.Length + PageSize - 1) / PageSize);
			if (this.mPage >= pages) this.mPage = pages - 1;
			if (this.mPage < 0) this.mPage = 0;
			for (int i = 0; i < PageSize; i++)
			{
				int idx = this.mPage * PageSize + i;
				LawnStoneButton b = this.mRows[i];
				if (idx < this.mPacks.Length)
				{
					ResourcePackInfo p = this.mPacks[idx];
					string label = (p.Id.GetHashCode() == this.mSelectedIdHash ? "> " : "  ") + (p.Enabled ? "[已启用] " : "[已停用] ") + p.Name + "  v" + p.Version + " (" + p.Id + ")" + (string.IsNullOrEmpty(p.Error) ? "" : "  [错误:" + p.Error + "]");
					b.SetLabel(label); b.mVisible = true; b.SetDisabled(false);
				}
				else { b.SetLabel(""); b.mVisible = false; b.SetDisabled(true); }
			}
			this.mPrev.mVisible = this.mPage > 0; this.mPrev.SetDisabled(this.mPage <= 0);
			this.mNext.mVisible = this.mPage < pages - 1; this.mNext.SetDisabled(this.mPage >= pages - 1);
			ResourcePackInfo sel = this.Selected;
			bool hasSel = sel != null;
			this.mToggle.SetDisabled(!hasSel); this.mUp.SetDisabled(!(hasSel && sel.Enabled)); this.mDown.SetDisabled(!(hasSel && sel.Enabled));
			this.mConflicts.SetLabel("查看冲突 (" + ResourcePackManager.GetConflicts().Length + ")");
			this.MarkDirty();
		}

		private ResourcePackInfo Selected
		{
			get
			{
				if (this.mSelectedIdHash == 0) return null;
				for (int i = 0; i < this.mPacks.Length; i++) if (this.mPacks[i].Id.GetHashCode() == this.mSelectedIdHash) return this.mPacks[i];
				return null;
			}
		}

		public override int GetPreferredHeight(int theWidth) { return base.GetPreferredHeight(theWidth) + (PageSize + 3) * 40; }

		public override void Resize(int theX, int theY, int theWidth, int theHeight)
		{
			base.Resize(theX, theY, theWidth, theHeight);
			int btnW = Math.Max((int)Constants.InvertAndScale(260f), theWidth - (int)Constants.InvertAndScale(80f));
			int x = (theWidth - btnW) / 2, h = 30, firstY = Math.Max(80, theHeight - (PageSize + 5) * 36);
			for (int i = 0; i < this.mRows.Count; i++) this.mRows[i].Resize(x, firstY + i * 36, btnW, h);
			int actionY = firstY + PageSize * 36 + 4;
			int smallW = (btnW - 12) / 3;
			this.mPrev.Resize(x, actionY, smallW, h); this.mNext.Resize(x + (btnW - smallW), actionY, smallW, h);
			this.mToggle.Resize(x, actionY + 36, smallW, h); this.mUp.Resize(x + (btnW - smallW) / 2, actionY + 36, smallW, h); this.mDown.Resize(x + btnW - smallW, actionY + 36, smallW, h);
			this.mConflicts.Resize(x, actionY + 72, smallW, h); this.mReload.Resize(x + smallW + 6, actionY + 72, smallW, h); this.mClose.Resize(x + (smallW + 6) * 2, actionY + 72, btnW - (smallW + 6) * 2, h);
		}

		public override void AddedToManager(WidgetManager theWidgetManager)
		{
			base.AddedToManager(theWidgetManager);
			for (int i = 0; i < this.mRows.Count; i++) this.AddWidget(this.mRows[i]);
			this.AddWidget(this.mPrev); this.AddWidget(this.mNext); this.AddWidget(this.mToggle); this.AddWidget(this.mUp); this.AddWidget(this.mDown); this.AddWidget(this.mConflicts); this.AddWidget(this.mReload); this.AddWidget(this.mClose);
		}

		public override void RemovedFromManager(WidgetManager theWidgetManager)
		{
			for (int i = 0; i < this.mRows.Count; i++) this.RemoveWidget(this.mRows[i]);
			this.RemoveWidget(this.mPrev); this.RemoveWidget(this.mNext); this.RemoveWidget(this.mToggle); this.RemoveWidget(this.mUp); this.RemoveWidget(this.mDown); this.RemoveWidget(this.mConflicts); this.RemoveWidget(this.mReload); this.RemoveWidget(this.mClose);
			base.RemovedFromManager(theWidgetManager);
		}

		public override void Dispose()
		{
			for (int i = 0; i < this.mRows.Count; i++) this.mRows[i].Dispose();
			this.mPrev.Dispose(); this.mNext.Dispose(); this.mToggle.Dispose(); this.mUp.Dispose(); this.mDown.Dispose(); this.mConflicts.Dispose(); this.mReload.Dispose(); this.mClose.Dispose();
			base.Dispose();
		}

		public override void ButtonDepress(int theId)
		{
			if (theId >= RowBase && theId < RowBase + PageSize)
			{
				int idx = this.mPage * PageSize + (theId - RowBase);
				if (idx >= 0 && idx < this.mPacks.Length) { this.mSelectedIdHash = this.mPacks[idx].Id.GetHashCode(); this.Refresh(); this.mApp.PlaySample(Resources.SOUND_TAP); }
				return;
			}
			if (theId == PrevId) { if (this.mPage > 0) this.mPage--; this.Refresh(); return; }
			if (theId == NextId) { if ((this.mPage + 1) * PageSize < this.mPacks.Length) this.mPage++; this.Refresh(); return; }
			ResourcePackInfo sel = this.Selected;
			if (theId == ToggleId && sel != null) { ResourcePackManager.SetPackEnabled(sel.Id, !sel.Enabled); this.Refresh(); return; }
			if (theId == UpId && sel != null) { ResourcePackManager.MovePack(sel.Id, -1); this.Refresh(); return; }
			if (theId == DownId && sel != null) { ResourcePackManager.MovePack(sel.Id, 1); this.Refresh(); return; }
			if (theId == ConflictsId)
			{
				ResourcePackConflict[] list = ResourcePackManager.GetConflicts();
				ResourcePackConflictsDialog dlg = new ResourcePackConflictsDialog(this.mApp, list);
				int w = (int)Constants.InvertAndScale(620f); int h = dlg.GetPreferredHeight(w);
				LawnApp.CenterDialog(dlg, w, h); this.mApp.AddDialog((Dialogs)9011, dlg); this.mApp.mWidgetManager.SetFocus(dlg);
				return;
			}
			if (theId == ReloadId) { ResourcePackManager.Reload(); this.mSelectedIdHash = 0; this.mPage = 0; this.Refresh(); return; }
			if (theId == CloseId || (this.mLawnYesButton != null && theId == this.mLawnYesButton.mId)) { this.mApp.KillDialog((Dialogs)9010); return; }
			base.ButtonDepress(theId);
		}

		public override void KeyDown(KeyCode theKey)
		{
			if (theKey == KeyCode.KEYCODE_ESCAPE) { this.mApp.KillDialog((Dialogs)9010); return; }
			base.KeyDown(theKey);
		}
	}

	internal sealed class ResourcePackConflictsDialog : LawnDialog
	{
		public ResourcePackConflictsDialog(LawnApp theApp, ResourcePackConflict[] theConflicts) : base(theApp, null, 9011, true, "资源包冲突查看", "", "关闭", 3)
		{
			if (theConflicts == null || theConflicts.Length == 0) { this.mDialogLines = "当前没有多个已启用资源包覆盖同一逻辑资源。"; }
			else
			{
				System.Text.StringBuilder sb = new System.Text.StringBuilder();
				sb.AppendLine("共 " + theConflicts.Length + " 个逻辑资源被多个资源包覆盖（最高优先级生效）:");
				int max = Math.Min(theConflicts.Length, 12);
				for (int i = 0; i < max; i++)
				{
					ResourcePackConflict c = theConflicts[i];
					sb.Append("• ").Append(c.LogicalId).Append(" → [").Append(c.WinnerPackId).Append("] ; 覆盖链: ").Append(string.Join(" > ", c.CandidatePackIds)).AppendLine();
				}
				if (theConflicts.Length > max) sb.AppendLine("… 其余 " + (theConflicts.Length - max) + " 项请查看日志或提高对话框扩展");
				this.mDialogLines = sb.ToString();
			}
			this.mTallBottom = true; this.CalcSize(0, 70);
		}
		public override int GetPreferredHeight(int theWidth) { return base.GetPreferredHeight(theWidth) + 80; }
		public override void ButtonDepress(int theId) { this.mApp.KillDialog((Dialogs)9011); }
	}
}
