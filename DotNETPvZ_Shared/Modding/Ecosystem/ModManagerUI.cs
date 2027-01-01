// ============================================================================
// 模组生态 A-04 / A-05 / A-06：游戏内 MOD 管理器（原生对话框 UI）
// 复用 ResourcePackManagerUI 的对话框样式；实际逻辑全部在 ModManagerService（无 UI 依赖）。
// 布局约束：逻辑画布为 800×480（宽屏开启后宽度随窗口扩到 800..1120），管理器面板必须
// 完整落在虚拟视口内——主面板采用自绘紧凑布局，提示/确认框按视口宽度与高度自适应。
// ============================================================================
using System;
using System.Collections.Generic;
using System.IO;
using System.Text;
using Sexy;

namespace Lawn.Modding
{
	public static class ModManagerUI
	{
		private const int ManagerDialogId = 9020, TextDialogId = 9021, ConfirmDialogId = 9022;
		private static bool sPendingOpen, sHooked;

		public static bool IsOpen
		{
			get { LawnApp app = GlobalStaticVars.gSexyAppBase as LawnApp; return app != null && app.GetDialog((Dialogs)ManagerDialogId) != null; }
		}

		public static void Open()
		{
			if (!DialogResourcesReady())
			{
				sPendingOpen = true;
				if (!sHooked) { sHooked = true; ModEvents.UpdateFrame += OnUpdateFrame; }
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

		private static void OnUpdateFrame(object sender, ModFrameEventArgs e)
		{
			if (!sPendingOpen) { ModEvents.UpdateFrame -= OnUpdateFrame; sHooked = false; return; }
			if (!DialogResourcesReady()) return;
			sPendingOpen = false; ModEvents.UpdateFrame -= OnUpdateFrame; sHooked = false;
			OpenNow();
		}

		private static void OpenNow()
		{
			LawnApp app = GlobalStaticVars.gSexyAppBase as LawnApp;
			if (app == null || app.GetDialog((Dialogs)ManagerDialogId) != null) return;
			try
			{
				ModManagerDialog dialog = new ModManagerDialog(app);
				// 对比逻辑像素而非 InvertAndScale：InvertAndScale(640) 在 800×480 画布下为 960 > 800，
				// 会把对话框挤出屏幕两侧（行按钮被裁切、文本与标题栏错位）。
				int width = Math.Min(920, Math.Max(560, ViewportState.VirtualWidth - 24));
				int height = Math.Min(468, Math.Max(380, ViewportState.VirtualHeight - 12));
				LawnApp.CenterDialog(dialog, width, height);
				app.AddDialog((Dialogs)ManagerDialogId, dialog);
				app.mWidgetManager.SetFocus(dialog);
			}
			catch (Exception ex) { ModDiagnostics.Log("ModManager", "打开 MOD 管理器失败: " + ex); }
		}

		/// <summary>按当前虚拟视口把标准提示/确认框限制在屏幕内，并在文本过高时先加宽再收敛高度。</summary>
		private static void CenterDialogFitted(LawnDialog theDialog, int thePreferredWidth)
		{
			int vw = ViewportState.VirtualWidth;
			int vh = ViewportState.VirtualHeight;
			int maxW = Math.Max(240, vw - 32);
			int maxH = Math.Max(180, vh - 16);
			int width = Math.Min(maxW, thePreferredWidth);
			int height = theDialog.GetPreferredHeight(width);
			if (height > maxH)
			{
				int wider = Math.Min(maxW, thePreferredWidth + 200);
				if (wider > width)
				{
					width = wider;
					height = theDialog.GetPreferredHeight(width);
				}
				if (height > maxH) height = maxH;
			}
			LawnApp.CenterDialog(theDialog, width, height);
		}

		internal static void ShowText(string theTitle, string theText)
		{
			LawnApp app = GlobalStaticVars.gSexyAppBase as LawnApp;
			if (app == null) return;
			try
			{
				ModManagerTextDialog dlg = new ModManagerTextDialog(app, TextDialogId, theTitle, theText ?? string.Empty);
				CenterDialogFitted(dlg, 620);
				app.AddDialog((Dialogs)TextDialogId, dlg);
				app.mWidgetManager.SetFocus(dlg);
			}
			catch (Exception ex) { ModDiagnostics.Log("ModManager", "显示提示失败: " + ex); }
		}

		/// <summary>
		/// 读档失败提示（如存档 MOD 指纹不一致）：详情可能包含整串加载顺序，文本很长，
		/// 原生 LawnDialog 用大号字且不裁剪/不滚动会撑出屏幕；改用自绘可滚动面板并限制在视口内。
		/// 按钮结果按原 DIALOG_LOAD_GAME 协议回交 LawnApp 处理（备份并新开 / 取消）。
		/// </summary>
		internal static void ShowLoadFailure(string theTitle, string theBody, string theYesLabel, string theNoLabel)
		{
			LawnApp app = GlobalStaticVars.gSexyAppBase as LawnApp;
			if (app == null) return;
			try
			{
				ModLoadFailureDialog dlg = new ModLoadFailureDialog(app, (int)Dialogs.DIALOG_LOAD_GAME, theTitle, theBody ?? string.Empty, theYesLabel, theNoLabel);
				CenterDialogFitted(dlg, 680);
				app.AddDialog((Dialogs)dlg.mId, dlg);
				app.mWidgetManager.SetFocus(dlg);
			}
			catch (Exception ex) { ModDiagnostics.Log("ModManager", "显示读档失败提示失败: " + ex); }
		}

		internal static void ShowConfirm(string theTitle, string theText, string theYesLabel, string theNoLabel, Action theOnConfirm)
		{
			LawnApp app = GlobalStaticVars.gSexyAppBase as LawnApp;
			if (app == null) { try { theOnConfirm?.Invoke(); } catch { } return; }
			try
			{
				ModManagerConfirmDialog dlg = new ModManagerConfirmDialog(app, ConfirmDialogId, theTitle, theText ?? string.Empty, theYesLabel, theNoLabel, theOnConfirm);
				CenterDialogFitted(dlg, 620);
				app.AddDialog((Dialogs)ConfirmDialogId, dlg);
				app.mWidgetManager.SetFocus(dlg);
			}
			catch (Exception ex) { ModDiagnostics.Log("ModManager", "显示确认框失败: " + ex); }
		}
	}

	internal sealed class ModManagerDialog : LawnDialog
	{
		private const int RowBase = 3300, PrevId = 3310, NextId = 3311, ToggleId = 3320, UpId = 3321, DownId = 3322, ImportId = 3323,
			UninstallId = 3324, DetailsId = 3325, ApplyId = 3326, NewProfileId = 3327, DeleteProfileId = 3328, SwitchProfileId = 3329, ReloadId = 3330, CloseId = 3331;
		private const int PageSize = 5;

		// 自绘紧凑面板的几何常量（逻辑像素，800×480 画布内完整可见；宽屏时随面板宽度拉伸）。
		private const int PanelPad = 16;
		private const int TitleY = 0, DividerY = 28, StatusY = 32, HintY = 56;
		private const int RowsTop = 100, RowH = 36, RowStep = 42;
		private const int ActCols = 5, ActGap = 8, ActH = 34, ActStep = 40;

		private readonly List<ModPanelButton> mRows = new List<ModPanelButton>();
		private readonly string[] mRowRawLabels = new string[PageSize];
		private readonly ModPanelButton mPrev, mNext, mToggle, mUp, mDown, mImport, mUninstall, mDetails, mApply, mNewProfile, mDeleteProfile, mSwitchProfile, mReload, mClose;
		private ModManagerSnapshot mSnapshot = new ModManagerSnapshot();
		private int mSelectedHash, mPage;
		private string mStatusLine = string.Empty;
		private string mHintLine = string.Empty;

		public ModManagerDialog(LawnApp theApp) : base(theApp, null, 9020, true, "MOD 管理", "", "关闭", 3)
		{
			// 原生对话框边框（标题栏 + 大号底栏）在 800×480 画布上会占掉过多高度，管理器改为自绘面板：
			// 深色半透明底板 + 标题 + 两行状态 + 5 行 MOD 列表 + 3 行操作按钮，全部落在视口内。
			this.mDrawStandardBack = false;
			this.mVerticalCenterText = false;
			// 关闭控件裁剪，使 Draw 里的全屏压暗遮罩能真正覆盖对话框面板之外的区域。
			this.mClip = false;
			for (int i = 0; i < PageSize; i++) { this.mRows.Add(MakePanelButton(RowBase + i, this, string.Empty, true)); this.mRowRawLabels[i] = string.Empty; }
			this.mPrev = MakePanelButton(PrevId, this, "上一页", false);
			this.mNext = MakePanelButton(NextId, this, "下一页", false);
			this.mToggle = MakePanelButton(ToggleId, this, "启用", false);
			this.mUp = MakePanelButton(UpId, this, "上移", false);
			this.mDown = MakePanelButton(DownId, this, "下移", false);
			this.mImport = MakePanelButton(ImportId, this, "导入 ZIP", false);
			this.mUninstall = MakePanelButton(UninstallId, this, "卸载", false);
			this.mDetails = MakePanelButton(DetailsId, this, "详情", false);
			this.mApply = MakePanelButton(ApplyId, this, "应用变更", false);
			this.mNewProfile = MakePanelButton(NewProfileId, this, "新建档案", false);
			this.mDeleteProfile = MakePanelButton(DeleteProfileId, this, "删除档案", false);
			this.mSwitchProfile = MakePanelButton(SwitchProfileId, this, "切换档案", false);
			this.mReload = MakePanelButton(ReloadId, this, "重新扫描", false);
			this.mClose = MakePanelButton(CloseId, this, "关闭", false);
			if (this.mLawnYesButton != null) { this.mLawnYesButton.mLabel = "关闭"; this.mLawnYesButton.mVisible = false; }
			this.Refresh();
		}

		private static ModPanelButton MakePanelButton(int theId, ButtonListener theListener, string theLabel, bool theLeftAlign)
		{
			ModPanelButton button = new ModPanelButton(theId, theListener, theLabel);
			button.LeftAlign = theLeftAlign;
			button.mHeight = (int)Constants.InvertAndScale(33f);
			button.mHasAlpha = true;
			button.mHasTransparencies = true;
			return button;
		}

		private void Refresh()
		{
			try { this.mSnapshot = ModManagerService.Scan(); }
			catch (Exception ex) { this.mSnapshot = new ModManagerSnapshot(); this.mSnapshot.LoadErrors.Add("扫描失败: " + ex.Message); }
			List<ModManagerEntry> entries = this.mSnapshot.Entries;
			int pages = Math.Max(1, (entries.Count + PageSize - 1) / PageSize);
			if (this.mPage >= pages) this.mPage = pages - 1;
			if (this.mPage < 0) this.mPage = 0;
			for (int i = 0; i < PageSize; i++)
			{
				int idx = this.mPage * PageSize + i;
				ModPanelButton b = this.mRows[i];
				if (idx < entries.Count)
				{
					ModManagerEntry e = entries[idx];
					bool selected = this.mSelectedHash != 0 && e.Id.GetHashCode() == this.mSelectedHash;
					StringBuilder label = new StringBuilder();
					label.Append(selected ? "> " : "  ").Append(e.StatusLabel()).Append(' ').Append(string.IsNullOrEmpty(e.Name) ? e.Id : e.Name);
					label.Append(" v").Append(e.Version).Append(" (").Append(e.Id).Append(") 顺").Append(e.Order);
					if (e.PendingOps > 0) label.Append(" [待应用").Append(e.PendingOps).Append(']');
					if (!string.IsNullOrEmpty(e.Error)) label.Append(" [错误:").Append(Shorten(e.Error, 14)).Append(']');
					this.mRowRawLabels[i] = label.ToString();
					b.Highlight = selected;
					b.mVisible = true; b.SetDisabled(false);
				}
				else { this.mRowRawLabels[i] = string.Empty; b.Highlight = false; b.SetLabel(""); b.mVisible = false; b.SetDisabled(true); }
			}
			this.ApplyRowLabels();
			this.mPrev.mVisible = this.mPage > 0; this.mPrev.SetDisabled(this.mPage <= 0);
			this.mNext.mVisible = this.mPage < pages - 1; this.mNext.SetDisabled(this.mPage >= pages - 1);
			ModManagerEntry sel = this.Selected;
			bool hasSel = sel != null;
			this.mToggle.SetDisabled(!hasSel);
			this.mToggle.SetLabel(hasSel && sel.Enabled ? "停用" : "启用");
			this.mUp.SetDisabled(!hasSel); this.mDown.SetDisabled(!hasSel);
			this.mUninstall.SetDisabled(!hasSel);
			this.mDetails.SetDisabled(!hasSel);
			int pending = this.mSnapshot.Pending.Count;
			this.mApply.SetLabel("应用变更(" + pending + ")");
			this.mApply.SetDisabled(pending == 0);
			this.mImport.SetLabel("导入 ZIP(" + this.mSnapshot.ImportCandidates.Count + ")");
			this.mSwitchProfile.SetLabel("切换档案");
			this.mDeleteProfile.SetDisabled(this.mSnapshot.Profiles.Count <= 1);
			int profileIndex = this.mSnapshot.Profiles.IndexOf(this.mSnapshot.ActiveProfile);
			StringBuilder status = new StringBuilder();
			status.Append("档案 ").Append(this.mSnapshot.ActiveProfile).Append(" (").Append(Math.Max(1, profileIndex + 1)).Append('/').Append(Math.Max(1, this.mSnapshot.Profiles.Count)).Append(')');
			status.Append("   已安装 ").Append(entries.Count).Append("   加载错误 ").Append(this.mSnapshot.LoadErrors.Count).Append("   待应用 ").Append(pending);
			status.Append("   第 ").Append(this.mPage + 1).Append('/').Append(pages).Append(" 页");
			this.mStatusLine = status.ToString();
			this.mHintLine = "导入 ZIP 放 Mods/Import；应用变更后热重启（共享契约需完整重启）";
			this.MarkDirty();
		}

		/// <summary>按按钮可用宽度截断行标签（超长名称用省略号收尾，避免文字超出按钮/屏幕被裁切）。</summary>
		private void ApplyRowLabels()
		{
			int maxWidth = this.mWidth - PanelPad * 2 - ModPanelButton.LeftPad * 2;
			for (int i = 0; i < this.mRows.Count; i++)
			{
				this.mRows[i].SetLabel(FitLabel(this.mRowRawLabels[i], maxWidth));
			}
		}

		private static string FitLabel(string theText, int theMaxWidth)
		{
			return PanelText.FitTail(theText, theMaxWidth, Resources.FONT_DWARVENTODCRAFT15);
		}

		private static string Shorten(string theText, int theMax)
		{
			if (string.IsNullOrEmpty(theText) || theText.Length <= theMax) return theText ?? string.Empty;
			return theText.Substring(0, theMax) + "…";
		}

		private ModManagerEntry Selected
		{
			get
			{
				if (this.mSelectedHash == 0) return null;
				foreach (ModManagerEntry e in this.mSnapshot.Entries)
					if (!string.IsNullOrEmpty(e.Id) && e.Id.GetHashCode() == this.mSelectedHash) return e;
				return null;
			}
		}

		public override void Resize(int theX, int theY, int theWidth, int theHeight)
		{
			base.Resize(theX, theY, theWidth, theHeight);
			int innerW = Math.Max(200, theWidth - PanelPad * 2);
			int firstY = RowsTop;
			for (int i = 0; i < this.mRows.Count; i++) this.mRows[i].Resize(PanelPad, firstY + i * RowStep, innerW, RowH);
			this.ApplyRowLabels();
			int rowsEnd = firstY + (PageSize - 1) * RowStep + RowH;
			// 操作按钮区固定在面板底部（3 行 × 5 列），与列表之间至少留 10px 间距。
			int actsTop = Math.Max(rowsEnd + 10, theHeight - (ActStep * 2 + ActH) - 24);
			int colW = Math.Max(60, (innerW - ActGap * (ActCols - 1)) / ActCols);
			int col0 = PanelPad, col1 = col0 + colW + ActGap, col2 = col1 + colW + ActGap, col3 = col2 + colW + ActGap, col4 = col3 + colW + ActGap;
			int y0 = actsTop, y1 = y0 + ActStep, y2 = y1 + ActStep;
			// 第 1 行：翻页 / 启停 / 应用 / 关闭
			this.mPrev.Resize(col0, y0, colW, ActH);
			this.mNext.Resize(col1, y0, colW, ActH);
			this.mToggle.Resize(col2, y0, colW, ActH);
			this.mApply.Resize(col3, y0, colW, ActH);
			this.mClose.Resize(col4, y0, colW, ActH);
			// 第 2 行：顺序 / 卸载 / 详情 / 重新扫描
			this.mUp.Resize(col0, y1, colW, ActH);
			this.mDown.Resize(col1, y1, colW, ActH);
			this.mUninstall.Resize(col2, y1, colW, ActH);
			this.mDetails.Resize(col3, y1, colW, ActH);
			this.mReload.Resize(col4, y1, colW, ActH);
			// 第 3 行：档案 / 导入
			this.mNewProfile.Resize(col0, y2, colW, ActH);
			this.mDeleteProfile.Resize(col1, y2, colW, ActH);
			this.mSwitchProfile.Resize(col2, y2, colW, ActH);
			this.mImport.Resize(col3, y2, colW, ActH);
		}

		public override void AddedToManager(WidgetManager theWidgetManager)
		{
			base.AddedToManager(theWidgetManager);
			for (int i = 0; i < this.mRows.Count; i++) this.AddWidget(this.mRows[i]);
			this.AddWidget(this.mPrev); this.AddWidget(this.mNext); this.AddWidget(this.mToggle); this.AddWidget(this.mUp); this.AddWidget(this.mDown);
			this.AddWidget(this.mImport); this.AddWidget(this.mUninstall); this.AddWidget(this.mDetails); this.AddWidget(this.mApply);
			this.AddWidget(this.mNewProfile); this.AddWidget(this.mDeleteProfile); this.AddWidget(this.mSwitchProfile); this.AddWidget(this.mReload); this.AddWidget(this.mClose);
		}

		public override void RemovedFromManager(WidgetManager theWidgetManager)
		{
			for (int i = 0; i < this.mRows.Count; i++) this.RemoveWidget(this.mRows[i]);
			this.RemoveWidget(this.mPrev); this.RemoveWidget(this.mNext); this.RemoveWidget(this.mToggle); this.RemoveWidget(this.mUp); this.RemoveWidget(this.mDown);
			this.RemoveWidget(this.mImport); this.RemoveWidget(this.mUninstall); this.RemoveWidget(this.mDetails); this.RemoveWidget(this.mApply);
			this.RemoveWidget(this.mNewProfile); this.RemoveWidget(this.mDeleteProfile); this.RemoveWidget(this.mSwitchProfile); this.RemoveWidget(this.mReload); this.RemoveWidget(this.mClose);
			base.RemovedFromManager(theWidgetManager);
		}

		public override void Dispose()
		{
			for (int i = 0; i < this.mRows.Count; i++) this.mRows[i].Dispose();
			this.mPrev.Dispose(); this.mNext.Dispose(); this.mToggle.Dispose(); this.mUp.Dispose(); this.mDown.Dispose();
			this.mImport.Dispose(); this.mUninstall.Dispose(); this.mDetails.Dispose(); this.mApply.Dispose();
			this.mNewProfile.Dispose(); this.mDeleteProfile.Dispose(); this.mSwitchProfile.Dispose(); this.mReload.Dispose(); this.mClose.Dispose();
			base.Dispose();
		}

		public override void Draw(Graphics g)
		{
			int vw = ViewportState.VirtualWidth;
			int vh = ViewportState.VirtualHeight;
			// 全屏压暗遮罩：让模态面板与背后主菜单分层（面板之外按屏幕坐标铺满，宽屏同样覆盖整屏）。
			g.SetColor(new SexyColor(0, 0, 0, 150));
			g.FillRect(-this.mX, -this.mY, vw, vh);
			// 面板底与双层描边
			g.SetColor(new SexyColor(22, 24, 40));
			g.FillRect(0, 0, this.mWidth, this.mHeight);
			g.SetColor(new SexyColor(104, 110, 176));
			g.DrawRect(0, 0, this.mWidth - 1, this.mHeight - 1);
			g.SetColor(new SexyColor(58, 62, 104));
			g.DrawRect(3, 3, this.mWidth - 7, this.mHeight - 7);
			g.SetColor(new SexyColor(74, 78, 130));
			g.FillRect(PanelPad, DividerY, this.mWidth - PanelPad * 2, 2);
			Font font = Resources.FONT_DWARVENTODCRAFT15;
			if (font != null)
			{
				try { GlobalStaticVars.mGlobalContent.SetLocalizeFont(Loc_Font.kYahei); } catch { }
				g.SetFont(font);
				g.SetScale(1f);
				const string title = "MOD 管理";
				int titleW = PanelText.MeasureWidth(title, font);
				g.SetColor(new SexyColor(240, 205, 110));
				g.DrawString(title, Math.Max(PanelPad, (this.mWidth - titleW) / 2), TitleY);
				g.SetColor(new SexyColor(226, 220, 190));
				g.DrawString(FitLabel(this.mStatusLine, this.mWidth - PanelPad * 2), PanelPad, StatusY);
				g.SetColor(new SexyColor(158, 168, 190));
				g.DrawString(FitLabel(this.mHintLine, this.mWidth - PanelPad * 2), PanelPad, HintY);
			}
			g.SetColor(SexyColor.White);
			g.SetScale(1f);
		}

		private void ApplyPendingAndReport()
		{
			ModManagerApplyReport report = ModManagerService.ApplyPending();
			ModHotRestartReport restart = null;
			if (report.Applied.Count > 0)
			{
				try { restart = ModHotReloader.HotRestart(ModManagerService.ResolveBaseDirectory(), null); }
				catch (Exception ex)
				{
					restart = new ModHotRestartReport();
					restart.RequiresFullRestart = true;
					restart.Blockers.Add("热重启异常: " + ex.Message);
					restart.BuildText();
				}
				if (restart != null && restart.Performed && !restart.RequiresFullRestart)
					RefreshMainMenuAfterHotRestart(this.mApp, this);
			}
			this.Refresh();
			string text = string.IsNullOrEmpty(report.Text) ? report.BuildText() : report.Text;
			if (restart != null)
			{
				text += "\n\n" + (string.IsNullOrEmpty(restart.Text) ? restart.BuildText() : restart.Text);
				if (restart.Performed && !restart.RequiresFullRestart) text += "\n\n变更已热重启生效，无需重启游戏。";
				else if (restart.RequiresFullRestart) text += "\n\n变更已写入磁盘；需完整重启游戏后生效。";
			}
			string title = report.Ok ? "MOD 变更已应用" : "MOD 变更（部分失败）";
			if (restart != null && restart.RequiresFullRestart) title = "MOD 变更（需完整重启）";
			else if (restart != null && restart.Performed && !restart.Ok) title = "MOD 变更（热重启有失败项）";
			ModManagerUI.ShowText(title, text);
		}

		/// <summary>热重启成功后重建主菜单，使新 MOD 注入的菜单入口、错误计数与布局立即生效。</summary>
		private static void RefreshMainMenuAfterHotRestart(LawnApp theApp, Widget theFocusWidget)
		{
			if (theApp == null) return;
			try
			{
				if (theApp.mBoard != null || theApp.mGameScene == GameScenes.SCENE_MENU)
				{
					theApp.ShowGameSelector();
					// ShowGameSelector 会把焦点给新主菜单；管理器对话框仍在前台，焦点还给它（随后结果对话框会再接管）。
					if (theFocusWidget != null && theApp.mWidgetManager != null) theApp.mWidgetManager.SetFocus(theFocusWidget);
				}
			}
			catch (Exception ex) { ModDiagnostics.Log("ModManager", "热重启后刷新主菜单失败: " + ex.Message); }
		}

		private static void SaveCurrentBoardBestEffort(LawnApp theApp)
		{
			try
			{
				Board board = theApp != null ? theApp.mBoard : null;
				if (board == null || theApp.mPlayerInfo == null || !theApp.IsAdventureMode()) return;
				GlobalMembersSaveGame.LawnSaveGame(board, LawnCommon.GetSavedGameName(theApp.mGameMode, (int)theApp.mPlayerInfo.mId));
			}
			catch { }
		}

		public override void ButtonDepress(int theId)
		{
			if (theId >= RowBase && theId < RowBase + PageSize)
			{
				int idx = this.mPage * PageSize + (theId - RowBase);
				if (idx >= 0 && idx < this.mSnapshot.Entries.Count)
				{
					this.mSelectedHash = this.mSnapshot.Entries[idx].Id.GetHashCode();
					this.Refresh();
					this.mApp.PlaySample(Resources.SOUND_TAP);
				}
				return;
			}
			if (theId == PrevId) { if (this.mPage > 0) this.mPage--; this.Refresh(); return; }
			if (theId == NextId) { if ((this.mPage + 1) * PageSize < this.mSnapshot.Entries.Count) this.mPage++; this.Refresh(); return; }
			if (theId == ReloadId) { this.mSelectedHash = 0; this.mPage = 0; this.Refresh(); return; }
			ModManagerEntry sel = this.Selected;
			if (theId == ToggleId && sel != null)
			{
				ModManagerService.QueueEnable(sel.Id, !sel.Enabled);
				this.Refresh();
				return;
			}
			if (theId == UpId && sel != null) { ModManagerService.QueueMove(sel.Id, -1); this.Refresh(); return; }
			if (theId == DownId && sel != null) { ModManagerService.QueueMove(sel.Id, 1); this.Refresh(); return; }
			if (theId == ImportId)
			{
				List<string> zips = new List<string>(this.mSnapshot.ImportCandidates);
				if (zips.Count == 0)
				{
					ModManagerUI.ShowText("导入 ZIP", "未在 Mods/Import/ 中发现 ZIP。\n请把 MOD 压缩包（含 mod.json 的 ZIP 或目录压缩包）放入 Mods/Import/ 后点击“重新扫描”。");
					return;
				}
				ModManagerUI.ShowConfirm("导入 ZIP", "发现 " + zips.Count + " 个待导入 ZIP（同 ID 将作为更新）。\n确认导入并应用到当前档案 " + this.mSnapshot.ActiveProfile + "？", "导入并应用", "取消", delegate
				{
					foreach (string zip in zips) ModManagerService.QueueImport(zip, true);
					this.ApplyPendingAndReport();
				});
				return;
			}
			if (theId == UninstallId && sel != null)
			{
				string id = sel.Id;
				ModManagerUI.ShowConfirm("卸载 MOD", "从当前档案移除并删除磁盘目录: " + id + "？\n共享归档在其他档案仍引用时保留。", "卸载", "取消", delegate
				{
					ModManagerService.QueueUninstall(id);
					this.ApplyPendingAndReport();
				});
				return;
			}
			if (theId == DetailsId && sel != null)
			{
				StringBuilder sb = new StringBuilder();
				sb.Append("ID: ").Append(sel.Id).Append('\n');
				sb.Append("名称: ").Append(sel.Name).Append('\n');
				sb.Append("版本: ").Append(sel.Version).Append("    作者: ").Append(string.IsNullOrEmpty(sel.Author) ? "未知" : sel.Author).Append('\n');
				sb.Append("状态: ").Append(sel.StatusLabel()).Append("    类型: ").Append(sel.Kind).Append("    顺序: ").Append(sel.Order).Append('\n');
				sb.Append("目录: ").Append(string.IsNullOrEmpty(sel.Directory) ? "(仅档案记录，未安装于磁盘)" : "Mods/" + sel.Directory).Append('\n');
				sb.Append("内容哈希: ").Append(sel.ContentHash).Append('\n');
				if (!string.IsNullOrEmpty(sel.Description)) sb.Append("描述: ").Append(sel.Description).Append('\n');
				if (!string.IsNullOrEmpty(sel.Error)) sb.Append("错误: ").Append(sel.Error).Append('\n');
				if (sel.PendingOps > 0) sb.Append("待应用操作: ").Append(sel.PendingOps).Append(" 项\n");
				if (this.mSnapshot.LoadErrors.Count > 0)
				{
					sb.Append("\n启动加载错误（").Append(this.mSnapshot.LoadErrors.Count).Append(" 条）:\n");
					int max = Math.Min(this.mSnapshot.LoadErrors.Count, 6);
					for (int i = 0; i < max; i++) sb.Append("• ").Append(Shorten(this.mSnapshot.LoadErrors[i], 80)).Append('\n');
				}
				ModManagerUI.ShowText("MOD 详情", sb.ToString());
				return;
			}
			if (theId == ApplyId)
			{
				int pending = this.mSnapshot.Pending.Count;
				if (pending == 0) return;
				ModManagerUI.ShowConfirm("应用变更", "将应用 " + pending + " 项待应用变更（会先尽量保存当前关卡）。\n应用后立即热重启 MOD：卸载当前 MOD 并按新启停/顺序重新加载，无需重启游戏；共享契约 MOD 的变更需完整重启。确认应用？", "应用并热重启", "取消", delegate
				{
					SaveCurrentBoardBestEffort(this.mApp);
					this.ApplyPendingAndReport();
				});
				return;
			}
			if (theId == NewProfileId)
			{
				string name = NextProfileName(this.mSnapshot.Profiles);
				string err;
				if (!ModManagerService.CreateProfile(name, true, null, out err)) { ModManagerUI.ShowText("新建档案失败", err); return; }
				ModManagerService.QueueProfileSwitch(name);
				this.Refresh();
				ModManagerUI.ShowText("已新建档案", "已新建档案 " + name + "（复制当前档案的 MOD 列表）并加入待应用队列；点击“应用变更”切换。");
				return;
			}
			if (theId == DeleteProfileId)
			{
				string current = this.mSnapshot.ActiveProfile;
				if (this.mSnapshot.Profiles.Count <= 1) return;
				ModManagerUI.ShowConfirm("删除档案", "删除档案 " + current + "？\n其记录会被清理，未被其他档案引用的共享归档也会被删除。", "删除", "取消", delegate
				{
					string err;
					if (!ModManagerService.DeleteProfile(current, null, out err)) { ModManagerUI.ShowText("删除档案失败", err); return; }
					ModManagerSnapshot after = ModManagerService.Scan();
					ModManagerService.QueueProfileSwitch(after.ActiveProfile);
					this.Refresh();
					ModManagerUI.ShowText("档案已删除", "已删除档案 " + current + "；当前档案切换为 " + after.ActiveProfile + "（点击“应用变更”同步磁盘）。");
				});
				return;
			}
			if (theId == SwitchProfileId)
			{
				List<string> profiles = this.mSnapshot.Profiles;
				if (profiles.Count <= 1)
				{
					ModManagerUI.ShowText("切换档案", "只有一个档案。可先点“新建档案”创建第二个档案。");
					return;
				}
				int idx = profiles.IndexOf(this.mSnapshot.ActiveProfile);
				string next = profiles[(idx + 1) % profiles.Count];
				ModManagerUI.ShowConfirm("切换档案", "切换到档案 " + next + "？\n应用后磁盘上的启用/顺序会按该档案同步，并热重启 MOD 使其立即生效（共享契约变更需完整重启）。", "切换并应用", "取消", delegate
				{
					ModManagerService.QueueProfileSwitch(next);
					this.ApplyPendingAndReport();
				});
				return;
			}
			if (theId == CloseId || (this.mLawnYesButton != null && theId == this.mLawnYesButton.mId)) { this.mApp.KillDialog((Dialogs)9020); return; }
			base.ButtonDepress(theId);
		}

		private static string NextProfileName(List<string> theExisting)
		{
			for (int i = 2; i < 1000; i++)
			{
				string candidate = "profile" + i;
				if (!theExisting.Contains(candidate)) return candidate;
			}
			return "profile_" + DateTime.Now.Ticks;
		}

		public override void KeyDown(KeyCode theKey)
		{
			if (theKey == KeyCode.KEYCODE_ESCAPE) { this.mApp.KillDialog((Dialogs)9020); return; }
			base.KeyDown(theKey);
		}

		public override bool BackButtonPress()
		{
			this.mApp.KillDialog((Dialogs)9020);
			return true;
		}
	}

	/// <summary>
	/// MOD 管理器面板用石质按钮：外观沿用原版 DrawStoneButton（不画内建标签），标签改由本类按
	/// 本地化字体的实际字宽/行高居中（操作按钮）或左对齐（MOD 列表行）绘制。
	/// 原版 DrawStoneButton 用“字符数×固定字宽”估算宽度且带固定偏移，中英混排或较长标签会偏左溢出。
	/// </summary>
	internal sealed class ModPanelButton : LawnStoneButton
	{
		public const int LeftPad = 12;
		public bool LeftAlign;
		public bool Highlight;

		public ModPanelButton(int theId, ButtonListener theListener, string theLabel) : base(null, theId, theListener)
		{
			this.mTranslateX = 1;
			this.mTranslateY = 1;
			this.SetLabel(theLabel ?? string.Empty);
		}

		public override void Draw(Graphics g)
		{
			if (this.mBtnNoDraw) return;
			bool flag = this.mIsDown && this.mIsOver && !this.mDisabled;
			flag ^= this.mInverted;
			bool flag2 = this.mIsOver && !this.mDisabled;
			GameButton.DrawStoneButton(g, 0, 0, this.mWidth, this.mHeight, flag, flag2, string.Empty, this.mFont, 1f);
			string text = this.mLabel;
			Font font = this.mFont;
			if (string.IsNullOrEmpty(text) || font == null) return;
			try { GlobalStaticVars.mGlobalContent.SetLocalizeFont(Loc_Font.kYahei); } catch { }
			int textW = PanelText.MeasureWidth(text, font);
			int lineH = PanelText.LineHeight(font);
			int tx = this.LeftAlign ? LeftPad : Math.Max(2, (this.mWidth - textW) / 2);
			int ty = Math.Max(1, (this.mHeight - lineH) / 2);
			SexyColor color;
			if (this.mDisabled) color = new SexyColor(110, 128, 104);
			else if (this.Highlight) color = new SexyColor(250, 228, 130);
			else color = new SexyColor(21, 175, 0);
			g.SetFont(font);
			g.SetScale(1f);
			g.SetColor(color);
			g.DrawString(text, tx, ty);
			g.SetColor(SexyColor.White);
		}
	}

	/// <summary>本地化字体度量：宽屏/资源包下字体可能被替换，优先按实际 SpriteFont 测量，失败回退原版估算。</summary>
	internal static class PanelText
	{
		/// <summary>提示/确认框正文相对标题的小号缩放，保证长文本在 480 高的逻辑画布内尽量完整显示。</summary>
		public const float BodyFontScale = 0.74f;
		private static float sSavedScale = -1f;

		private static GlobalContentManager SelectPanelFont()
		{
			GlobalContentManager gc = GlobalStaticVars.mGlobalContent;
			if (gc != null) gc.SetLocalizeFont(Loc_Font.kYahei);
			return gc;
		}

		/// <summary>切换为正文小号字（记录原缩放以便恢复）；与 PopBodyScale 成对调用。</summary>
		public static void PushBodyScale()
		{
			sSavedScale = -1f;
			try
			{
				GlobalContentManager gc = SelectPanelFont();
				if (gc == null) return;
				sSavedScale = gc.GetLocalizedFontScale();
				gc.SetLocalizedFontScale(BodyFontScale);
			}
			catch { sSavedScale = -1f; }
		}

		public static void PopBodyScale()
		{
			try
			{
				if (sSavedScale > 0f)
				{
					GlobalContentManager gc = GlobalStaticVars.mGlobalContent;
					if (gc != null) gc.SetLocalizedFontScale(sSavedScale);
				}
			}
			catch { }
			sSavedScale = -1f;
		}

		public static int MeasureWidth(string theText, Font theFont)
		{
			if (string.IsNullOrEmpty(theText)) return 0;
			try
			{
				if (theFont == null || !theFont.UsesReplacementRenderer)
				{
					GlobalContentManager gc = SelectPanelFont();
					if (gc != null)
					{
						Microsoft.Xna.Framework.Graphics.SpriteFont sf = gc.GetLocalizedFont();
						if (sf != null)
						{
							float width = MeasureLocalizedWidth(sf, gc.GetLocalizedFallbackFont(), theText);
							return (int)Math.Ceiling((double)width * (double)gc.GetLocalizedFontScale());
						}
					}
				}
			}
			catch { }
			return theFont != null ? theFont.StringWidth(theText) : 0;
		}

		/// <summary>
		/// 与 Font.DrawString 实际绘制路径等宽：主字库连续段整段计宽；缺失字符改用扩展回退字库
		/// （YaheiExt）或占位字 '口' 的字宽累加（整串直接 MeasureString 会把缺失字符按默认字宽低估）。
		/// </summary>
		private static float MeasureLocalizedWidth(Microsoft.Xna.Framework.Graphics.SpriteFont theFont, Microsoft.Xna.Framework.Graphics.SpriteFont theFallback, string theText)
		{
			if (theFallback == null) return theFont.MeasureString(theText).X;
			bool useFallback = false;
			for (int k = 0; k < theText.Length; k++)
			{
				char ck = theText[k];
				if (!theFont.Characters.Contains(ck) && theFallback.Characters.Contains(ck)) { useFallback = true; break; }
			}
			if (!useFallback) return theFont.MeasureString(theText).X;
			float total = 0f;
			int i = 0;
			while (i < theText.Length)
			{
				char c = theText[i];
				if (theFont.Characters.Contains(c))
				{
					int start = i;
					while (i < theText.Length && theFont.Characters.Contains(theText[i])) i++;
					total += theFont.MeasureString(theText.Substring(start, i - start)).X;
				}
				else if (theFallback.Characters.Contains(c))
				{
					total += theFallback.MeasureString(c.ToString()).X;
					i++;
				}
				else
				{
					if (theFont.Characters.Contains('口')) total += theFont.MeasureString("口").X;
					i++;
				}
			}
			return total;
		}

		public static int LineHeight(Font theFont)
		{
			try
			{
				if (theFont == null || !theFont.UsesReplacementRenderer)
				{
					GlobalContentManager gc = SelectPanelFont();
					if (gc != null)
					{
						Microsoft.Xna.Framework.Graphics.SpriteFont sf = gc.GetLocalizedFont();
						if (sf != null) return (int)Math.Ceiling((double)sf.LineSpacing * (double)gc.GetLocalizedFontScale());
					}
				}
			}
			catch { }
			return theFont != null ? theFont.GetHeight() : 16;
		}

		/// <summary>单行截断：超出宽度时截掉尾部并追加省略号（按真实字宽度量）。</summary>
		public static string FitTail(string theText, int theMaxWidth, Font theFont)
		{
			if (string.IsNullOrEmpty(theText)) return string.Empty;
			if (theFont == null || theMaxWidth <= 0) return theText;
			try
			{
				if (MeasureWidth(theText, theFont) <= theMaxWidth) return theText;
				string trimmed = theText;
				while (trimmed.Length > 1 && MeasureWidth(trimmed + "…", theFont) > theMaxWidth)
				{
					trimmed = trimmed.Substring(0, trimmed.Length - 1);
				}
				return trimmed + "…";
			}
			catch { return theText; }
		}

		/// <summary>
		/// 自动换行：先按 '\n' 分段，段内按真实字宽逐字换行（中文无空格）；英文单词/路径优先在最近
		/// 空格处断行，避免单词被拆开。空段保留为空行。
		/// </summary>
		public static string[] WrapText(string theText, int theMaxWidth, Font theFont)
		{
			List<string> lines = new List<string>();
			string text = (theText ?? string.Empty).Replace("\r\n", "\n").Replace('\r', '\n');
			string[] paragraphs = text.Split('\n');
			int width = Math.Max(40, theMaxWidth);
			for (int p = 0; p < paragraphs.Length; p++)
			{
				string para = paragraphs[p];
				if (para.Length == 0) { lines.Add(string.Empty); continue; }
				StringBuilder cur = new StringBuilder();
				int lastSpace = -1;
				for (int i = 0; i < para.Length; i++)
				{
					char ch = para[i];
					if (ch == '\t') ch = ' ';
					if (cur.Length > 0 && MeasureWidth(cur.ToString() + ch, theFont) > width)
					{
						string curStr = cur.ToString();
						int breakAt = curStr.Length;
						if (lastSpace > 0 && IsWordChar(ch)) breakAt = lastSpace;
						string head = curStr.Substring(0, breakAt).TrimEnd();
						string tail = breakAt < curStr.Length ? curStr.Substring(breakAt).TrimStart() : string.Empty;
						lines.Add(head);
						cur.Length = 0;
						cur.Append(tail);
						cur.Append(ch);
						lastSpace = -1;
					}
					else
					{
						cur.Append(ch);
						if (ch == ' ') lastSpace = cur.Length - 1;
					}
				}
				lines.Add(cur.ToString().TrimEnd());
			}
			return lines.ToArray();
		}

		private static bool IsWordChar(char theChar)
		{
			return theChar < 128 && (char.IsLetterOrDigit(theChar) || theChar == '_' || theChar == '/' || theChar == '.' || theChar == '-');
		}
	}

	/// <summary>
	/// MOD 管理器提示/确认框的共用自绘面板：全屏遮罩 + 深色底板 + 金色标题 + 自动换行正文 + 底部石质按钮。
	/// 不使用 LawnDialog 原生贴图边框与原生按钮：原生实现用字体估算行数与高度（本地化/替换字体下严重偏差），
	/// 会导致正文与标题重叠、文字溢出面板。这里正文按 SpriteFont 实际字宽逐字换行，尺寸随视口自适应。
	/// </summary>
	internal abstract class ModMessageDialog : LawnDialog
	{
		protected const int Pad = 16, TitleY = 1, DividerY = 34, TextTop = 42, BottomPad = 10, BtnAreaGap = 10, BtnH = 32;
		private const int LineGap = 2;

		protected readonly int mDialogId;
		protected readonly string mTitleText;
		protected readonly string mBodyText;
		protected ModPanelButton mBtnA, mBtnB;
		private string[] mWrappedLines;
		private int mWrappedWidth = -1;
		private int mWrappedLineHeight = 24;
		// 正文过长时按 modMenu 模组的做法上下拖动滑动查看：行偏移 + 拖动状态 + 拖动时闪现并淡出的滚动指示条。
		private int mScrollLine;
		private bool mScrollDragging;
		private float mScrollDragStartY;
		private int mScrollDragStartLine;
		private float mScrollIndicatorAlpha;
		private int mScrollIndicatorHold;

		protected ModMessageDialog(LawnApp theApp, int theDialogId, string theTitle, string theBody)
			: base(theApp, null, theDialogId, true, string.Empty, string.Empty, string.Empty, 0)
		{
			// 不透传标题/正文给 LawnDialog：避开 TodStringTranslate 对 [..] 的解析，内容由本类自己绘制。
			this.mDialogId = theDialogId;
			this.mTitleText = theTitle ?? string.Empty;
			this.mBodyText = theBody ?? string.Empty;
			this.mDrawStandardBack = false;
			this.mVerticalCenterText = false;
			// 关闭控件裁剪，使 Draw 里的全屏压暗遮罩能覆盖面板外的管理器/主菜单区域（否则面板外仍显示下层亮色内容）。
			this.mClip = false;
		}

		/// <summary>右键/返回键关闭（不触发确认操作）。</summary>
		protected abstract void Dismiss();

		public override bool BackButtonPress()
		{
			this.Dismiss();
			return true;
		}

		protected void CreateButtonA(string theLabel, int theId)
		{
			this.mBtnA = new ModPanelButton(theId, this, theLabel ?? string.Empty);
			this.mBtnA.mHeight = BtnH;
			this.mBtnA.mHasAlpha = true;
			this.mBtnA.mHasTransparencies = true;
		}

		protected void CreateButtonB(string theLabel, int theId)
		{
			this.mBtnB = new ModPanelButton(theId, this, theLabel ?? string.Empty);
			this.mBtnB.mHeight = BtnH;
			this.mBtnB.mHasAlpha = true;
			this.mBtnB.mHasTransparencies = true;
		}

		private void EnsureWrapped(int thePanelWidth)
		{
			int maxW = Math.Max(80, thePanelWidth - Pad * 2);
			if (this.mWrappedLines != null && this.mWrappedWidth == maxW) return;
			Font font = Resources.FONT_DWARVENTODCRAFT15;
			bool widthChanged = this.mWrappedWidth != maxW;
			this.mWrappedWidth = maxW;
			try
			{
				PanelText.PushBodyScale();
				this.mWrappedLineHeight = PanelText.LineHeight(font) + LineGap;
				string[] wrapped = PanelText.WrapText(this.mBodyText, maxW, font);
				// 去掉正文末尾多余的连续空行（例如以 '\n' 结尾的详情文本），避免无意义地触发滚动。
				int end = wrapped.Length;
				while (end > 1 && string.IsNullOrEmpty(wrapped[end - 1])) end--;
				if (end != wrapped.Length) Array.Resize(ref wrapped, end);
				this.mWrappedLines = wrapped;
			}
			finally { PanelText.PopBodyScale(); }
			// 换行宽度变化后行数会变：回落顶部并重新钳制（避免停留在越界偏移）。
			if (widthChanged) this.mScrollLine = 0;
			else this.ClampScroll();
		}

		/// <summary>正文区当前高度可完整显示的行数（底部为按钮区上沿）。</summary>
		private int VisibleLines()
		{
			int lineH = Math.Max(1, this.mWrappedLineHeight);
			int bodyBottom = this.mHeight - BottomPad - BtnH - BtnAreaGap;
			return Math.Max(1, (bodyBottom - TextTop + LineGap) / lineH);
		}

		private void ClampScroll()
		{
			if (this.mWrappedLines == null) return;
			int max = Math.Max(0, this.mWrappedLines.Length - this.VisibleLines());
			if (this.mScrollLine > max) this.mScrollLine = max;
			if (this.mScrollLine < 0) this.mScrollLine = 0;
		}

		private bool HasScrollableOverflow()
		{
			return this.mWrappedLines != null && this.mWrappedLines.Length > this.VisibleLines();
		}

		private void FlashScrollIndicator()
		{
			this.mScrollIndicatorAlpha = 1f;
			this.mScrollIndicatorHold = 55;
		}

		/// <summary>正文区是否可拖动滚动（仅当正文行数超过可见行数且按在正文区域内）。</summary>
		private bool InScrollArea(float theLocalY)
		{
			if (!this.HasScrollableOverflow()) return false;
			int bottom = TextTop + this.VisibleLines() * Math.Max(1, this.mWrappedLineHeight);
			return theLocalY >= TextTop - 6 && theLocalY <= bottom + 6;
		}

		/// <summary>按给定面板宽度计算完整高度（标题 + 全部正文行 + 按钮区）；过高时由调用方钳到视口高度。</summary>
		public override int GetPreferredHeight(int theWidth)
		{
			this.EnsureWrapped(theWidth);
			int bodyH = this.mWrappedLines.Length * this.mWrappedLineHeight;
			return TextTop + bodyH + BtnAreaGap + BtnH + BottomPad;
		}

		public override void Resize(int theX, int theY, int theWidth, int theHeight)
		{
			base.Resize(theX, theY, theWidth, theHeight);
			this.EnsureWrapped(theWidth);
			int btnY = Math.Max(TextTop, theHeight - BottomPad - BtnH);
			int innerW = Math.Max(80, theWidth - Pad * 2);
			if (this.mBtnA != null && this.mBtnB != null)
			{
				int gap = 16;
				int w = Math.Min(200, Math.Max(80, (innerW - gap) / 2));
				int x0 = (theWidth - (w * 2 + gap)) / 2;
				this.mBtnA.Resize(x0, btnY, w, BtnH);
				this.mBtnB.Resize(x0 + w + gap, btnY, w, BtnH);
			}
			else if (this.mBtnA != null)
			{
				int w = Math.Min(200, innerW);
				this.mBtnA.Resize((theWidth - w) / 2, btnY, w, BtnH);
			}
			this.ClampScroll();
			this.MarkDirty();
		}

		public override void AddedToManager(WidgetManager theWidgetManager)
		{
			base.AddedToManager(theWidgetManager);
			if (this.mBtnA != null) this.AddWidget(this.mBtnA);
			if (this.mBtnB != null) this.AddWidget(this.mBtnB);
			// 打开时若正文超出可见区，短暂闪现滚动指示条，提示可上下拖动查看。
			if (this.HasScrollableOverflow()) this.FlashScrollIndicator();
		}

		public override void Update()
		{
			base.Update();
			if (this.mScrollIndicatorHold > 0) { this.mScrollIndicatorHold--; this.mScrollIndicatorAlpha = 1f; }
			else if (this.mScrollIndicatorAlpha > 0f) { this.mScrollIndicatorAlpha = Math.Max(0f, this.mScrollIndicatorAlpha - 0.035f); this.MarkDirty(); }
		}

		public override void TouchBegan(_Touch touch)
		{
			if (this.InScrollArea(touch.location.Y))
			{
				this.mScrollDragging = true;
				this.mScrollDragStartY = touch.location.Y;
				this.mScrollDragStartLine = this.mScrollLine;
				return;
			}
			base.TouchBegan(touch);
		}

		public override void TouchMoved(_Touch touch)
		{
			if (this.mScrollDragging)
			{
				int max = Math.Max(0, this.mWrappedLines.Length - this.VisibleLines());
				float draggedUp = this.mScrollDragStartY - touch.location.Y;
				int deltaLines = (int)Math.Round(draggedUp / Math.Max(1, this.mWrappedLineHeight));
				int next = Math.Max(0, Math.Min(max, this.mScrollDragStartLine + deltaLines));
				if (next != this.mScrollLine)
				{
					this.mScrollLine = next;
					this.FlashScrollIndicator();
					this.MarkDirty();
				}
				return;
			}
			base.TouchMoved(touch);
		}

		public override void TouchEnded(_Touch touch)
		{
			if (this.mScrollDragging) { this.mScrollDragging = false; return; }
			base.TouchEnded(touch);
		}

		public override void TouchesCanceled()
		{
			if (this.mScrollDragging) { this.mScrollDragging = false; return; }
			base.TouchesCanceled();
		}

		public override void RemovedFromManager(WidgetManager theWidgetManager)
		{
			if (this.mBtnA != null) this.RemoveWidget(this.mBtnA);
			if (this.mBtnB != null) this.RemoveWidget(this.mBtnB);
			base.RemovedFromManager(theWidgetManager);
		}

		public override void Dispose()
		{
			if (this.mBtnA != null) this.mBtnA.Dispose();
			if (this.mBtnB != null) this.mBtnB.Dispose();
			base.Dispose();
		}

		public override void Draw(Graphics g)
		{
			int vw = ViewportState.VirtualWidth;
			int vh = ViewportState.VirtualHeight;
			g.SetColor(new SexyColor(0, 0, 0, 225));
			g.FillRect(-this.mX, -this.mY, vw, vh);
			g.SetColor(new SexyColor(22, 24, 40));
			g.FillRect(0, 0, this.mWidth, this.mHeight);
			g.SetColor(new SexyColor(104, 110, 176));
			g.DrawRect(0, 0, this.mWidth - 1, this.mHeight - 1);
			g.SetColor(new SexyColor(58, 62, 104));
			g.DrawRect(3, 3, this.mWidth - 7, this.mHeight - 7);
			g.SetColor(new SexyColor(74, 78, 130));
			g.FillRect(Pad, DividerY, this.mWidth - Pad * 2, 2);
			Font font = Resources.FONT_DWARVENTODCRAFT15;
			if (font != null)
			{
				try { GlobalStaticVars.mGlobalContent.SetLocalizeFont(Loc_Font.kYahei); } catch { }
				g.SetFont(font);
				g.SetScale(1f);
				int innerW = Math.Max(80, this.mWidth - Pad * 2);
				string title = PanelText.FitTail(this.mTitleText, innerW, font);
				int titleW = PanelText.MeasureWidth(title, font);
				g.SetColor(new SexyColor(240, 205, 110));
				g.DrawString(title, Math.Max(Pad, (this.mWidth - titleW) / 2), TitleY);
				this.EnsureWrapped(this.mWidth);
				string[] lines = this.mWrappedLines;
				int lineH = Math.Max(1, this.mWrappedLineHeight);
				int visible = this.VisibleLines();
				int maxScroll = Math.Max(0, lines.Length - visible);
				if (this.mScrollLine > maxScroll) this.mScrollLine = maxScroll;
				int lastVisible = Math.Min(lines.Length, this.mScrollLine + visible);
				// 正文按与测量时相同的本地化小号字绘制（PushBodyScale 与 EnsureWrapped 的度量参数一致）。
				try
				{
					PanelText.PushBodyScale();
					g.SetColor(new SexyColor(230, 224, 198));
					int y = TextTop;
					for (int i = this.mScrollLine; i < lastVisible; i++)
					{
						string line = lines[i];
						if (!string.IsNullOrEmpty(line)) g.DrawString(line, Pad, y);
						y += lineH;
					}
				}
				finally { PanelText.PopBodyScale(); }
				// 内容超出可显示行数时，拖动后闪现原版 ScrollWidget 同一张白色指示条并淡出（与 modMenu 模组一致）。
				if (lines.Length > visible && visible > 0 && this.mScrollIndicatorAlpha > 0f)
				{
					Image indicator = AtlasResources.IMAGE_SCROLL_INDICATOR;
					int alpha = Math.Max(0, Math.Min(255, (int)(255f * this.mScrollIndicatorAlpha)));
					if (indicator != null && alpha > 0)
					{
						int trackHeight = Math.Max(indicator.mHeight, visible * lineH - LineGap);
						int thumbHeight = Math.Max(indicator.mHeight, trackHeight * visible / Math.Max(visible + 1, lines.Length));
						thumbHeight = Math.Min(trackHeight, thumbHeight);
						int thumbY = TextTop + (trackHeight - thumbHeight) * this.mScrollLine / Math.Max(1, maxScroll);
						int indicatorX = this.mWidth - Pad + 3;
						g.SetColor(new SexyColor(255, 255, 255, (byte)alpha));
						ScrollWidget.DrawVerticalStretchableImage(g, indicator, new TRect(indicatorX, thumbY, indicator.mWidth, thumbHeight));
					}
				}
			}
			g.SetColor(SexyColor.White);
			g.SetScale(1f);
		}
	}

	internal sealed class ModManagerTextDialog : ModMessageDialog
	{
		public ModManagerTextDialog(LawnApp theApp, int theDialogId, string theTitle, string theLines)
			: base(theApp, theDialogId, theTitle, theLines)
		{
			this.CreateButtonA("关闭", 1000);
		}

		protected override void Dismiss()
		{
			this.mApp.KillDialog((Dialogs)this.mDialogId);
		}

		public override void ButtonDepress(int theId)
		{
			this.Dismiss();
		}

		public override void KeyDown(KeyCode theKey)
		{
			if (theKey == KeyCode.KEYCODE_ESCAPE) { this.Dismiss(); return; }
			base.KeyDown(theKey);
		}
	}

	internal sealed class ModManagerConfirmDialog : ModMessageDialog
	{
		private readonly Action mOnConfirm;
		private bool mDone;

		public ModManagerConfirmDialog(LawnApp theApp, int theDialogId, string theTitle, string theLines, string theYesLabel, string theNoLabel, Action theOnConfirm)
			: base(theApp, theDialogId, theTitle, theLines)
		{
			this.mOnConfirm = theOnConfirm;
			this.CreateButtonA(string.IsNullOrEmpty(theYesLabel) ? "确定" : theYesLabel, 1000);
			this.CreateButtonB(string.IsNullOrEmpty(theNoLabel) ? "取消" : theNoLabel, 1001);
		}

		protected override void Dismiss()
		{
			this.ButtonDepress(1001);
		}

		public override void ButtonDepress(int theId)
		{
			if (this.mDone) return;
			if (theId == 1000)
			{
				this.mDone = true;
				this.mApp.KillDialog((Dialogs)this.mDialogId);
				try { if (this.mOnConfirm != null) this.mOnConfirm(); }
				catch (Exception ex)
				{
					ModDiagnostics.Log("ModManager", "确认操作失败: " + ex);
					ModManagerUI.ShowText("操作失败", ex.Message);
				}
				return;
			}
			if (theId == 1001)
			{
				this.mDone = true;
				this.mApp.KillDialog((Dialogs)this.mDialogId);
			}
		}

		public override void KeyDown(KeyCode theKey)
		{
			if (theKey == KeyCode.KEYCODE_ESCAPE) { this.ButtonDepress(1001); return; }
			base.KeyDown(theKey);
		}
	}

	/// <summary>
	/// 读档失败提示（长文本）：复用可滚动自绘面板；确认/取消按原 DIALOG_LOAD_GAME 按钮协议回交 LawnApp，
	/// 由 LawnApp.ButtonDepress 统一完成 KillDialog + 备份并新开或取消（不在此重复业务逻辑）。
	/// </summary>
	internal sealed class ModLoadFailureDialog : ModMessageDialog
	{
		private bool mDone;

		public ModLoadFailureDialog(LawnApp theApp, int theDialogId, string theTitle, string theBody, string theYesLabel, string theNoLabel)
			: base(theApp, theDialogId, theTitle, theBody)
		{
			this.CreateButtonA(string.IsNullOrEmpty(theYesLabel) ? "确定" : theYesLabel, 1000);
			this.CreateButtonB(string.IsNullOrEmpty(theNoLabel) ? "取消" : theNoLabel, 1001);
		}

		protected override void Dismiss()
		{
			this.ButtonDepress(1001);
		}

		public override void ButtonDepress(int theId)
		{
			if (this.mDone) return;
			if (theId != 1000 && theId != 1001) return;
			this.mDone = true;
			this.mApp.DialogButtonDepress(this.mDialogId, theId);
		}

		public override void KeyDown(KeyCode theKey)
		{
			if (theKey == KeyCode.KEYCODE_ESCAPE) { this.ButtonDepress(1001); return; }
			if (theKey == KeyCode.KEYCODE_RETURN || theKey == KeyCode.KEYCODE_SPACE) { this.ButtonDepress(1000); return; }
			base.KeyDown(theKey);
		}
	}
}
