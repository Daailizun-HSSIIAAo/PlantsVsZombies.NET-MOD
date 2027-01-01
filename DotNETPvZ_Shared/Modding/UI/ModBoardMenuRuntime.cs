// ============================================================================
// Board 内 MOD 功能菜单的宿主 UI 运行时。
// * 入口按钮位于原释放法术按钮（钱袋）锚点，由宿主绘制；任何 MOD 注册项可见时出现。
// * 列表为宿主面板（最多 3 行，支持滚轮/拖动/滚动条）；二级配置面板在右侧，
//   由条目 Owner 创建，但位置/尺寸由宿主统一控制。
// * 仅当没有其它模态 MOD 面板、原生界面未遮挡且棋盘可交互时显示入口。
// ============================================================================
using System;
using System.Collections.Generic;
using System.Globalization;
using System.Linq;
using System.Reflection;
using Lawn;
using Microsoft.Xna.Framework;
using Sexy;
using Sexy.TodLib;

namespace Lawn.Modding
{
	internal static class ModBoardMenuRuntime
	{
		internal const int TriggerWidth = 88;
		internal const int TriggerHeight = 34;
		internal const int RowHeight = 34;
		internal const int MaxVisibleRows = 3;
		private const int ListGap = 5;
		private const int ListWidth = 236;
		private const int ListPadding = 4;
		private const int ScrollReserve = 8;
		private const int PanelGap = 8;
		private const int FooterHeight = 42;
		private const string HostOwner = "pvz";

		// 仅宿主无头自检使用；生产运行始终为 null。
		internal static object TestBoardOverride;
		internal static bool? TestPlayableOverride;
		internal static ModUIRect? TestAnchorOverride;

		private static bool sUpdateHooked;
		private static ModCustomWidget sTrigger;
		private static ModPanel sListPanel;
		private static ModCustomWidget sListWidget;
		private static ModPanel sSecondaryPanel;
		private static string sSecondaryEntryId;
		private static object sOpenedBoard;
		private static bool sAllowTrigger;
		private static int sScrollOffset;
		private static int sHoverRow = -1;
		private static bool sDragMoved;
		private static bool sDragScrollbar;
		private static int sDragStartY;
		private static int sDragStartOffset;
		private static string sLastGateReason;

		internal static bool IsOpen { get { return sListPanel != null && ModUIApi.IsPanelAlive(sListPanel.Handle); } }
		internal static bool IsTriggerShown { get { return sAllowTrigger; } }
		internal static int ScrollOffsetForTest { get { return sScrollOffset; } }
		internal static ModUIRect GetListRect() { return sListPanel != null && ModUIApi.IsPanelAlive(sListPanel.Handle) ? sListPanel.Rect : default(ModUIRect); }
		internal static ModUIRect GetSecondaryRect() { return sSecondaryPanel != null && ModUIApi.IsPanelAlive(sSecondaryPanel.Handle) ? sSecondaryPanel.Rect : default(ModUIRect); }

		internal static void ResetForTest()
		{
			try { CloseMenu(); } catch { }
			try { CloseSecondary(); } catch { }
			ResetListState(); ResetSecondaryState();
			sOpenedBoard = null; sAllowTrigger = false;
			try { if (sTrigger != null && ModUIApi.IsWidgetAlive(sTrigger.Handle)) ModUIApi.RemoveWidgetByHandle(sTrigger.Handle); } catch { }
			sTrigger = null;
			TestBoardOverride = null; TestPlayableOverride = null; TestAnchorOverride = null;
		}

		private static readonly SexyColor PanelBg = new SexyColor(26, 21, 39, 252);
		private static readonly SexyColor PanelBorder = new SexyColor(204, 170, 108, 255);
		private static readonly SexyColor HoverBg = new SexyColor(86, 63, 124, 238);
		private static readonly SexyColor TextNormal = new SexyColor(255, 242, 214, 255);
		private static readonly SexyColor TextAccent = new SexyColor(255, 224, 132, 255);
		private static readonly SexyColor TextDanger = new SexyColor(255, 158, 144, 255);
		private static readonly SexyColor TextDisabled = new SexyColor(154, 144, 128, 230);
		private static readonly SexyColor TextMuted = new SexyColor(194, 174, 150, 240);
		private static readonly SexyColor Divider = new SexyColor(255, 240, 205, 22);
		private static readonly SexyColor ScrollTrack = new SexyColor(14, 10, 20, 220);
		private static readonly SexyColor ScrollThumb = new SexyColor(198, 164, 106, 240);

		private static void Log(string theMessage) { try { Console.WriteLine("[board_menu] " + theMessage); } catch { } }

		internal static void NotifyEntriesChanged()
		{
			try
			{
				EnsureRuntime();
				if (sListPanel != null) CloseMenu();
				else UpdateChrome();
			}
			catch (Exception ex) { Log("NotifyEntriesChanged failed: " + ex.Message); }
		}

		private static void EnsureRuntime()
		{
			if (!sUpdateHooked)
			{
				try
				{
					using (ModContext.Activate(new ModOwner(HostOwner, "PvZ Engine", typeof(ModBoardMenuRuntime).Assembly)))
						ModEvents.UpdateFrame += OnUpdateFrame;
					sUpdateHooked = true;
				}
				catch (Exception ex) { Log("subscribe UpdateFrame failed: " + ex.Message); }
			}
			EnsureTriggerWidget();
		}

		private static void EnsureTriggerWidget()
		{
			if (sTrigger != null && !sTrigger.IsDead && ModUIApi.IsWidgetAlive(sTrigger.Handle)) return;
			try
			{
				ModUIApi.RunInOwnerScope(HostOwner, delegate
				{
					sTrigger = ModUIApi.AddCustomWidget(new ModCustomWidget
					{
						Id = "board_menu_trigger", Rect = new ModUIRect(0, 0, TriggerWidth, TriggerHeight),
						Visible = true, Enabled = true, Focusable = false, DrawInNonLevelScenes = false, ZOrder = 1250,
						HitTest = delegate(ModCustomWidget cw, int x, int y) { return sAllowTrigger && sListPanel == null && cw.Rect.Contains(x, y); },
						OnDraw = DrawTrigger, OnClick = OnTriggerClick
					});
				});
			}
			catch (Exception ex) { Log("create trigger failed: " + ex.Message); sTrigger = null; }
		}

		private static void OnUpdateFrame(object sender, ModFrameEventArgs e)
		{
			try { UpdateChrome(); } catch (Exception ex) { Log("UpdateChrome failed: " + ex.Message); }
		}

		private static void UpdateChrome()
		{
			if (!sUpdateHooked) return;
			EnsureTriggerWidget();
			if (sListPanel != null && !ModUIApi.IsPanelAlive(sListPanel.Handle)) ResetListState();
			if (sSecondaryPanel != null && !ModUIApi.IsPanelAlive(sSecondaryPanel.Handle)) ResetSecondaryState();
			if (sSecondaryPanel != null && !string.IsNullOrEmpty(sSecondaryEntryId) && FindVisibleById(sSecondaryEntryId) == null) CloseSecondary();

			object current = ResolveCurrentBoard();
			if (sListPanel != null)
			{
				bool invalidBoard = TestBoardOverride == null && (current == null || (sOpenedBoard != null && !ReferenceEquals(sOpenedBoard, current)));
				if (invalidBoard || HasForeignModal() || VisibleEntries().Length == 0)
				{
					CloseMenu();
				}
				else
				{
					sAllowTrigger = false;
					PositionPanels(current);
				}
			}
			else
			{
				sAllowTrigger = CanShowTrigger(current);
				if (sAllowTrigger)
				{
					ModUIRect r = ComputeAnchorRect(current);
					if (sTrigger != null && !RectEquals(sTrigger.Rect, r))
					{
						sTrigger.Rect = r;
						sTrigger.Invalidate();
					}
				}
			}
		}

		private static object ResolveCurrentBoard()
		{
			if (TestBoardOverride != null) return TestBoardOverride;
			try { return ModDebugApi.CurrentBoard; } catch { return null; }
		}

		private static bool HasForeignModal()
		{
			try
			{
				int listHandle = sListPanel != null ? sListPanel.Handle : 0;
				int secHandle = sSecondaryPanel != null ? sSecondaryPanel.Handle : 0;
				ModPanel[] panels = ModUIApi.GetPanels();
				for (int i = 0; i < panels.Length; i++)
				{
					ModPanel p = panels[i];
					if (p == null || !p.Visible || !p.Modal) continue;
					if (p.Handle == listHandle || p.Handle == secHandle) continue;
					return true;
				}
			}
			catch { }
			return false;
		}

		private static bool IsSeedChooserOpen(LawnApp app)
		{
			try
			{
				SeedChooserScreen sc = app != null ? app.mSeedChooserScreen : null;
				if (sc == null || !sc.mMouseVisible) return false;
				return sc.mY > -150 && sc.mY < 150;
			}
			catch { return false; }
		}

		private static bool CanShowTrigger(object theBoard)
		{
			string reason;
			if (sListPanel != null) reason = "menu-open";
			else if (VisibleEntries().Length == 0) reason = "no-entries";
			else if (TestPlayableOverride.HasValue) reason = TestPlayableOverride.Value && theBoard != null ? "ok-test" : "test-hidden";
			else
			{
				Board board = theBoard as Board;
				if (board == null) reason = "board-null";
				else if (!ModUIApi.IsLevelScene()) reason = "not-level-scene";
				else
				{
					LawnApp app = board.mApp ?? GlobalStaticVars.gLawnApp;
					if (app == null) reason = "app-null";
					else if (app.mGameScene != GameScenes.SCENE_PLAYING) reason = "scene:" + app.mGameScene;
					else if (app.mWidgetManager != null && app.mWidgetManager.mBaseModalWidget != null) reason = "native-modal";
					else if (!board.CanInteractWithBoardButtons()) reason = "not-interactable";
					else if (IsSeedChooserOpen(app)) reason = "seed-chooser";
					else if (board.mLevelComplete || ModNativeWorldApi.IsLevelComplete(board) || ModNativeWorldApi.IsAwardScreenShowing(board)) reason = "finished";
					else if (HasForeignModal()) reason = "foreign-modal";
					else reason = "ok";
				}
			}
			if (!string.Equals(reason, sLastGateReason, StringComparison.Ordinal))
			{
				sLastGateReason = reason;
				Log("trigger gate: " + reason);
			}
			return reason == "ok" || reason == "ok-test";
		}

		private static ModUIRect ComputeCoinBankRect(Board board)
		{
			int x = 110, y = 430, w = 96, h = 44;
			try
			{
				Point pos = Constants.UICoinBankPosition;
				int px = pos.X, py = pos.Y;
				// 无头自检/资源尚未初始化时 Constants 可能为 (0,0)；与原版初始化值一致回退，
				// 保证入口仍锚定在钱袋区域而不是屏幕左上角。
				if (px == 0 && py == 0) { px = 110; py = 479; }
				Image img = AtlasResources.IMAGE_COINBANK;
				if (img != null && img.mWidth > 0 && img.mHeight > 0) { w = img.mWidth; h = img.mHeight; }
				int hud = board.HudOffsetX;
				x = px + board.mX + hud;
				y = py - h - 1 + board.mY;
				LawnApp app = board.mApp ?? GlobalStaticVars.gLawnApp;
				if (app != null)
				{
					if (app.IsSlotMachineLevel()) x -= 50;
					if (app.mGameMode == GameMode.GAMEMODE_CHALLENGE_ZEN_GARDEN) x = 450 + hud;
					else if (app.mCrazyDaveState != CrazyDaveState.CRAZY_DAVE_OFF) x = 150 + hud;
				}
			}
			catch { }
			return new ModUIRect(x, y, w, h);
		}

		private static bool IsCoinBankVisible(Board board)
		{
			try
			{
				if (board == null || board.mCoinBankFadeCount <= 0) return false;
				LawnApp app = board.mApp ?? GlobalStaticVars.gLawnApp;
				if (app == null) return false;
				return app.mGameScene == GameScenes.SCENE_PLAYING || app.mCrazyDaveState != CrazyDaveState.CRAZY_DAVE_OFF;
			}
			catch { return false; }
		}

		internal static ModUIRect ComputeAnchorRect(object theBoard = null)
		{
			if (TestAnchorOverride.HasValue) return TestAnchorOverride.Value;
			Board board = (theBoard ?? ResolveCurrentBoard()) as Board;
			int sw = ModDrawApi.ScreenWidth > 0 ? ModDrawApi.ScreenWidth : 800;
			int sh = ModDrawApi.ScreenHeight > 0 ? ModDrawApi.ScreenHeight : 480;
			if (board == null) return new ModUIRect(4, Math.Max(4, sh - TriggerHeight - 4), TriggerWidth, TriggerHeight);
			ModUIRect coin = ComputeCoinBankRect(board);
			int x = IsCoinBankVisible(board) ? coin.Right + ListGap : coin.X;
			int y = coin.Y + (coin.Height - TriggerHeight) / 2;
			x = Math.Max(4, Math.Min(x, sw - TriggerWidth - 4));
			y = Math.Max(4, Math.Min(y, sh - TriggerHeight - 4));
			return new ModUIRect(x, y, TriggerWidth, TriggerHeight);
		}

		private static bool RectEquals(ModUIRect a, ModUIRect b) { return a.X == b.X && a.Y == b.Y && a.Width == b.Width && a.Height == b.Height; }

		private static bool EvalVisible(ModBoardMenuEntry e)
		{
			if (e == null || e.IsVisible == null) return true;
			try
			{
				using (ModContext.Activate(new ModOwner(e.OwnerId, e.OwnerName, null))) return e.IsVisible();
			}
			catch (Exception ex) { Log("entry IsVisible failed: " + e.Id + " " + ex.Message); return false; }
		}

		private static bool EvalEnabled(ModBoardMenuEntry e)
		{
			if (e == null || !e.Enabled) return false;
			if (e.IsEnabled == null) return true;
			try
			{
				using (ModContext.Activate(new ModOwner(e.OwnerId, e.OwnerName, null))) return e.IsEnabled();
			}
			catch (Exception ex) { Log("entry IsEnabled failed: " + e.Id + " " + ex.Message); return false; }
		}

		private static string EvalText(ModBoardMenuEntry e)
		{
			if (e == null) return string.Empty;
			if (e.GetText == null) return e.Text ?? string.Empty;
			try
			{
				using (ModContext.Activate(new ModOwner(e.OwnerId, e.OwnerName, null))) return e.GetText() ?? string.Empty;
			}
			catch { return e.Text ?? string.Empty; }
		}

		private static string EvalTooltip(ModBoardMenuEntry e)
		{
			if (e == null) return string.Empty;
			if (e.GetTooltip == null) return e.Tooltip ?? string.Empty;
			try
			{
				using (ModContext.Activate(new ModOwner(e.OwnerId, e.OwnerName, null))) return e.GetTooltip() ?? string.Empty;
			}
			catch { return e.Tooltip ?? string.Empty; }
		}

		private static bool ReadChecked(ModBoardMenuEntry e)
		{
			if (e == null) return false;
			if (e.GetChecked == null) return e.Checked;
			try
			{
				using (ModContext.Activate(new ModOwner(e.OwnerId, e.OwnerName, null))) return e.GetChecked();
			}
			catch { return e.Checked; }
		}

		private static int ReadChoice(ModBoardMenuEntry e)
		{
			if (e == null) return -1;
			if (e.GetChoiceIndex != null)
			{
				try
				{
					using (ModContext.Activate(new ModOwner(e.OwnerId, e.OwnerName, null))) return e.GetChoiceIndex();
				}
				catch { }
			}
			return e.ChoiceIndex;
		}

		private static float ReadValue(ModBoardMenuEntry e)
		{
			if (e == null) return 0f;
			if (e.GetValue != null)
			{
				try
				{
					using (ModContext.Activate(new ModOwner(e.OwnerId, e.OwnerName, null))) return e.GetValue();
				}
				catch { }
			}
			return e.Value;
		}

		private static string EvalTrailing(ModBoardMenuEntry e)
		{
			if (e == null) return string.Empty;
			if (e.GetTrailingText != null)
			{
				try
				{
					using (ModContext.Activate(new ModOwner(e.OwnerId, e.OwnerName, null))) return e.GetTrailingText() ?? string.Empty;
				}
				catch { }
			}
			switch (e.Kind)
			{
				case ModBoardMenuEntryKind.Toggle: return ReadChecked(e) ? "开" : "关";
				case ModBoardMenuEntryKind.Choice:
					int idx = ReadChoice(e);
					return e.Choices != null && idx >= 0 && idx < e.Choices.Length ? (e.Choices[idx] ?? string.Empty) : string.Empty;
				case ModBoardMenuEntryKind.Slider: return ReadValue(e).ToString("0.##", CultureInfo.InvariantCulture);
				default: return e.TrailingText ?? string.Empty;
			}
		}

		private static bool EntryHasPanel(ModBoardMenuEntry e)
		{
			if (e == null) return false;
			return e.BuildPanel != null || e.Kind == ModBoardMenuEntryKind.Toggle || e.Kind == ModBoardMenuEntryKind.Choice || e.Kind == ModBoardMenuEntryKind.Slider;
		}

		private static ModBoardMenuEntry[] VisibleEntries()
		{
			ModBoardMenuEntry[] all = ModBoardMenuApi.SnapshotEntriesForRuntime();
			if (all.Length == 0) return all;
			List<ModBoardMenuEntry> vis = new List<ModBoardMenuEntry>(all.Length);
			for (int i = 0; i < all.Length; i++) if (EvalVisible(all[i])) vis.Add(all[i]);
			return vis.ToArray();
		}

		private static ModBoardMenuEntry FindVisibleById(string id)
		{
			if (string.IsNullOrEmpty(id)) return null;
			ModBoardMenuEntry[] vis = VisibleEntries();
			for (int i = 0; i < vis.Length; i++) if (string.Equals(vis[i].Id, id, StringComparison.OrdinalIgnoreCase)) return vis[i];
			return null;
		}

		private static void InvokeInEntryScope(ModBoardMenuEntry e, Action action)
		{
			if (action == null) return;
			try
			{
				using (ModContext.Activate(new ModOwner(e.OwnerId, e.OwnerName, null))) action();
			}
			catch (Exception ex) { Log("entry callback failed: " + (e != null ? e.Id : "?") + " " + ex.Message); }
		}

		private static void InvalidateList()
		{
			if (sListWidget != null && !sListWidget.IsDead) sListWidget.Invalidate();
			else if (sListPanel != null) sListPanel.Invalidate();
		}

		// ===================== 入口按钮 =====================
		private static void OnTriggerClick(ModCustomWidget cw, ModUIPointerEvent e)
		{
			if (sListPanel != null) CloseMenu();
			else OpenMenu(null);
		}

		private static void DrawTrigger(ModCustomWidget w, ModDrawContext d)
		{
			if (!sAllowTrigger || sListPanel != null || w == null || !w.Visible) return;
			ModUIRect r = w.Rect;
			bool hov = w.IsHovered || w.IsPressed;
			ModUIPaint.Shadow(r, 4, 80);
			ModUIPaint.RoundedRect(r, 7, hov ? new SexyColor(88, 60, 146, 252) : new SexyColor(56, 39, 100, 246));
			ModUIPaint.RoundedOutline(r, 7, hov ? new SexyColor(255, 225, 132) : new SexyColor(208, 174, 110), 2);
			int ty = r.Y + Math.Max(0, (r.Height - ModDrawApi.MeasureTextHeight()) / 2);
			ModDrawApi.DrawText("✦", r.X + 14, ty, new SexyColor(255, 225, 132), DrawStringJustification.DS_ALIGN_CENTER, 0.95f);
			ModDrawApi.DrawText("功能", r.X + r.Width / 2 + 6, ty, new SexyColor(255, 244, 218), DrawStringJustification.DS_ALIGN_CENTER);
		}

		// ===================== 打开/关闭 =====================
		internal static bool OpenMenu(object theBoard)
		{
			try
			{
				EnsureRuntime();
				if (sListPanel != null) CloseMenu();
				object board = theBoard ?? ResolveCurrentBoard();
				if (board == null) return false;
				ModBoardMenuEntry[] vis = VisibleEntries();
				if (vis.Length == 0) return false;
				if (theBoard == null && !CanShowTrigger(board)) return false;

				int sw = ModDrawApi.ScreenWidth > 0 ? ModDrawApi.ScreenWidth : 800;
				int sh = ModDrawApi.ScreenHeight > 0 ? ModDrawApi.ScreenHeight : 480;
				ModUIRect anchor = ComputeAnchorRect(board);
				int rows = Math.Min(vis.Length, MaxVisibleRows);
				int panelH = rows * RowHeight + ListPadding * 2;
				int panelW = Math.Min(ListWidth, Math.Max(160, sw - 8));
				int px = Math.Max(4, Math.Min(anchor.X, sw - panelW - 4));
				int py = anchor.Y - 6 - panelH;
				if (py < 4) py = anchor.Y + TriggerHeight + 6;
				py = Math.Max(4, Math.Min(py, sh - panelH - 4));

				sOpenedBoard = board; sScrollOffset = 0; sHoverRow = -1; sDragMoved = false;
				ModUIApi.RunInOwnerScope(HostOwner, delegate
				{
					sListPanel = ModUIApi.AddPanel(new ModPanelSpec
					{
						Id = "board_menu_list", Title = "", X = px, Y = py, Width = panelW, Height = panelH,
						Anchor = ModUIAnchor.LeftTop, Modal = true, PauseGame = true, Draggable = false,
						CloseOnEscape = true, CloseOnBack = true, CloseOnOutsideClick = true,
						Lifecycle = ModUILifecycle.Level, VisibleIn = ModUIVisibility.Always, CacheToRenderTarget = false,
						ZOrder = 10000, BackgroundColor = PanelBg, BorderColor = PanelBorder, OnClose = OnListClosed
					});
					if (sListPanel != null)
					{
						sListWidget = new ModCustomWidget
						{
							Id = "board_menu_list_widget", Rect = new ModUIRect(0, 0, panelW, panelH), Focusable = false, ClipToPanel = true,
							OnDraw = DrawList, OnClick = OnListClick, OnPointerDown = OnListPointerDown, OnPointerMove = OnListPointerMove,
							OnPointerUp = OnListPointerUp, OnPointerCancel = OnListPointerCancel, OnWheel = OnListWheel,
							OnHoverEnter = OnListHoverEnter, OnHoverLeave = OnListHoverLeave
						};
						ModUIApi.AddCustomWidget(sListPanel.Handle, sListWidget);
					}
				});
				if (sListPanel == null) { ResetListState(); sOpenedBoard = null; return false; }
				sAllowTrigger = false;
				return true;
			}
			catch (Exception ex) { Log("OpenMenu failed: " + ex.Message); ResetListState(); sOpenedBoard = null; return false; }
		}

		internal static void CloseMenu()
		{
			ModPanel p = sListPanel;
			if (p != null && ModUIApi.IsPanelAlive(p.Handle)) p.Close();
			else { ResetListState(); CloseSecondary(); sOpenedBoard = null; }
		}

		private static void ResetListState()
		{
			sListPanel = null; sListWidget = null; sScrollOffset = 0; sHoverRow = -1; sDragMoved = false;
		}

		private static void OnListClosed(ModPanel p)
		{
			if (p == null || sListPanel == null || sListPanel.Handle != p.Handle) return;
			ResetListState();
			CloseSecondary();
			sOpenedBoard = null;
			sAllowTrigger = false;
		}

		internal static void CloseSecondary()
		{
			ModPanel p = sSecondaryPanel;
			if (p != null && ModUIApi.IsPanelAlive(p.Handle)) p.Close();
			else ResetSecondaryState();
		}

		private static void ResetSecondaryState()
		{
			sSecondaryPanel = null; sSecondaryEntryId = null;
		}

		private static void OnSecondaryClosed(ModPanel p)
		{
			if (p != null && sSecondaryPanel != null && sSecondaryPanel.Handle == p.Handle) ResetSecondaryState();
		}

		private static void PositionPanels(object board)
		{
			if (sListPanel == null || !ModUIApi.IsPanelAlive(sListPanel.Handle)) return;
			int sw = ModDrawApi.ScreenWidth > 0 ? ModDrawApi.ScreenWidth : 800;
			int sh = ModDrawApi.ScreenHeight > 0 ? ModDrawApi.ScreenHeight : 480;
			ModUIRect anchor = ComputeAnchorRect(board ?? sOpenedBoard);
			int px = Math.Max(4, Math.Min(anchor.X, sw - sListPanel.Rect.Width - 4));
			int py = anchor.Y - 6 - sListPanel.Rect.Height;
			if (py < 4) py = anchor.Y + TriggerHeight + 6;
			py = Math.Max(4, Math.Min(py, sh - sListPanel.Rect.Height - 4));
			if (px != sListPanel.Rect.X || py != sListPanel.Rect.Y) sListPanel.Move(px, py);
			if (sSecondaryPanel != null && ModUIApi.IsPanelAlive(sSecondaryPanel.Handle))
			{
				int sx = sListPanel.Rect.Right + PanelGap;
				if (sx + sSecondaryPanel.Rect.Width > sw - 4) sx = Math.Max(4, sw - 4 - sSecondaryPanel.Rect.Width);
				int sy = Math.Max(4, Math.Min(sListPanel.Rect.Y, sh - sSecondaryPanel.Rect.Height - 4));
				if (sx != sSecondaryPanel.Rect.X || sy != sSecondaryPanel.Rect.Y) sSecondaryPanel.Move(sx, sy);
			}
		}

		// ===================== 列表布局/滚动 =====================
		private static int ContentHeight(int count) { return count * RowHeight; }

		private static int ViewportHeight(ModPanel p) { return p != null ? Math.Max(0, p.Rect.Height - ListPadding * 2) : 0; }

		private static int MaxScroll(int count)
		{
			return Math.Max(0, ContentHeight(count) - ViewportHeight(sListPanel));
		}

		private static void ClampScroll(int count)
		{
			int max = MaxScroll(count);
			if (sScrollOffset < 0) sScrollOffset = 0;
			if (sScrollOffset > max) sScrollOffset = max;
		}

		private static ModUIRect RowRect(ModPanel panel, int index, int count)
		{
			int reserve = MaxScroll(count) > 0 ? ScrollReserve : 0;
			int y = panel.Rect.Y + ListPadding - sScrollOffset + index * RowHeight;
			return new ModUIRect(panel.Rect.X + ListPadding, y, panel.Rect.Width - ListPadding * 2 - reserve, RowHeight);
		}

		private static int RowIndexAt(int x, int y)
		{
			if (sListPanel == null) return -1;
			ModBoardMenuEntry[] vis = VisibleEntries();
			int count = vis.Length;
			if (count == 0) return -1;
			ModUIRect panelRect = sListPanel.Rect;
			if (y < panelRect.Y + ListPadding || y >= panelRect.Bottom - ListPadding) return -1;
			int reserve = MaxScroll(count) > 0 ? ScrollReserve : 0;
			int rowLeft = panelRect.X + ListPadding, rowRight = panelRect.Right - ListPadding - reserve;
			if (x < rowLeft || x >= rowRight) return -1;
			int idx = (y - (panelRect.Y + ListPadding) + sScrollOffset) / RowHeight;
			return idx >= 0 && idx < count ? idx : -1;
		}

		private static void UpdateHover(ModCustomWidget w, int x, int y)
		{
			int idx = RowIndexAt(x, y);
			if (idx != sHoverRow) { sHoverRow = idx; if (w != null) w.Invalidate(); }
		}

		private static bool IsInScrollbar(ModCustomWidget w, int x, int y)
		{
			if (sListPanel == null) return false;
			int count = VisibleEntries().Length;
			if (MaxScroll(count) <= 0) return false;
			ModUIRect p = sListPanel.Rect;
			return x >= p.Right - ListPadding - ScrollReserve && x < p.Right - ListPadding && y >= p.Y + ListPadding && y < p.Bottom - ListPadding;
		}

		private static void OnListHoverEnter(ModCustomWidget w, ModUIPointerEvent e) { UpdateHover(w, e.X, e.Y); }
		private static void OnListHoverLeave(ModCustomWidget w, ModUIPointerEvent e) { sHoverRow = -1; }

		private static void OnListPointerDown(ModCustomWidget w, ModUIPointerEvent e)
		{
			sDragStartY = e.Y; sDragStartOffset = sScrollOffset; sDragMoved = false;
			sDragScrollbar = IsInScrollbar(w, e.X, e.Y);
		}

		private static void OnListPointerMove(ModCustomWidget w, ModUIPointerEvent e)
		{
			int count = VisibleEntries().Length;
			if (w.IsPressed)
			{
				if (sDragScrollbar)
				{
					int max = MaxScroll(count);
					if (max > 0)
					{
						ModUIRect p = sListPanel.Rect;
						int track = Math.Max(1, ViewportHeight(sListPanel) - 8);
						int val = (int)Math.Round((e.Y - (p.Y + ListPadding + 4)) * (double)max / track);
						int clamped = Math.Max(0, Math.Min(max, val));
						if (clamped != sScrollOffset) { sScrollOffset = clamped; sDragMoved = true; w.Invalidate(); }
					}
				}
				else if (Math.Abs(e.Y - sDragStartY) >= 4 && MaxScroll(count) > 0)
				{
					sDragMoved = true;
					int max = MaxScroll(count);
					sScrollOffset = Math.Max(0, Math.Min(max, sDragStartOffset - (e.Y - sDragStartY)));
					w.Invalidate();
				}
			}
			UpdateHover(w, e.X, e.Y);
		}

		private static void OnListPointerUp(ModCustomWidget w, ModUIPointerEvent e) { }
		private static void OnListPointerCancel(ModCustomWidget w, ModUIPointerEvent e) { sDragMoved = false; sDragScrollbar = false; }

		private static void OnListWheel(ModCustomWidget w, ModUIPointerEvent e)
		{
			int count = VisibleEntries().Length;
			int max = MaxScroll(count);
			if (max <= 0) return;
			int step = Math.Sign(e.DeltaY) * RowHeight;
			int next = Math.Max(0, Math.Min(max, sScrollOffset - step));
			if (next != sScrollOffset) { sScrollOffset = next; w.Invalidate(); }
			UpdateHover(w, e.X, e.Y);
			e.Handled = true;
		}

		private static void OnListClick(ModCustomWidget w, ModUIPointerEvent e)
		{
			if (sDragMoved) { sDragMoved = false; sDragScrollbar = false; return; }
			if (sListPanel == null) return;
			if (IsInScrollbar(w, e.X, e.Y)) return;
			ModBoardMenuEntry[] vis = VisibleEntries();
			int idx = RowIndexAt(e.X, e.Y);
			if (idx < 0 || idx >= vis.Length) return;
			ModBoardMenuEntry entry = vis[idx];
			if (!EvalEnabled(entry)) return;
			if (EntryHasPanel(entry)) { OpenSecondary(entry); return; }
			InvokeEntry(entry);
		}

		private static void InvokeEntry(ModBoardMenuEntry entry)
		{
			Action action = entry.OnInvoke;
			if (action == null) return;
			if (entry.CloseMenuOnInvoke) CloseMenu();
			InvokeInEntryScope(entry, action);
			if (!entry.CloseMenuOnInvoke) InvalidateList();
		}

		private static string FitText(string theText, int theMaxWidth, string theFontId)
		{
			if (string.IsNullOrEmpty(theText) || theMaxWidth <= 0) return string.Empty;
			if (ModDrawApi.MeasureTextWidth(theText, theFontId) <= theMaxWidth) return theText;
			string s = theText;
			while (s.Length > 1)
			{
				s = s.Substring(0, s.Length - 1);
				if (ModDrawApi.MeasureTextWidth(s + "...", theFontId) <= theMaxWidth) return s + "...";
			}
			return "...";
		}

		private static void DrawList(ModCustomWidget w, ModDrawContext d)
		{
			if (sListPanel == null || sListWidget == null) return;
			ModBoardMenuEntry[] vis = VisibleEntries();
			int count = vis.Length;
			ClampScroll(count);
			if (count == 0) return;
			ModUIRect panelRect = sListPanel.Rect;
			int maxScroll = MaxScroll(count);
			int reserve = maxScroll > 0 ? ScrollReserve : 0;
			int rowW = panelRect.Width - ListPadding * 2 - reserve;
			ModUITheme th = ModUIApi.CurrentTheme;
			int pointerX, pointerY; bool hasPointer = ModUIApi.TryGetPointerPosition(out pointerX, out pointerY);
			int hoverFromPointer = hasPointer ? RowIndexAt(pointerX, pointerY) : sHoverRow;
			for (int i = 0; i < count; i++)
			{
				ModUIRect row = RowRect(sListPanel, i, count);
				if (row.Bottom <= panelRect.Y + ListPadding || row.Y >= panelRect.Bottom - ListPadding) continue;
				ModBoardMenuEntry e = vis[i];
				bool hover = i == hoverFromPointer && hoverFromPointer >= 0;
				bool enabled = EvalEnabled(e);
				if (hover && enabled) ModUIPaint.RoundedRect(row, 5, HoverBg);
				if (row.Y + row.Height <= panelRect.Bottom - ListPadding) ModDrawApi.FillRect(row.X + 8, row.Bottom - 1, Math.Max(0, row.Width - 16), 1, Divider);

				if (e.CustomDraw != null)
				{
					ModBoardMenuRowContext rc = new ModBoardMenuRowContext { Entry = e, Rect = row, Hovered = hover, Enabled = enabled, Index = i };
					try
					{
						using (ModContext.Activate(new ModOwner(e.OwnerId, e.OwnerName, null))) e.CustomDraw(d, rc);
					}
					catch (Exception ex) { Log("CustomDraw failed: " + e.Id + " " + ex.Message); }
					continue;
				}

				string text = EvalText(e);
				string trailing = EvalTrailing(e);
				bool hasPanel = EntryHasPanel(e);
				int textH = Math.Max(14, ModDrawApi.MeasureTextHeight(th.FontId));
				int ty = row.Y + Math.Max(0, (row.Height - textH) / 2);
				int rowRight = row.Right;
				int arrowW = hasPanel ? 12 : 0;
				if (hasPanel) ModDrawApi.DrawText(">", rowRight - 8, ty, enabled ? TextMuted : TextDisabled, DrawStringJustification.DS_ALIGN_RIGHT, 1f, th.FontId);
				int trailingW = string.IsNullOrEmpty(trailing) ? 0 : ModDrawApi.MeasureTextWidth(trailing, th.FontId);
				int maxTrailing = Math.Max(0, Math.Min(96, row.Width / 3));
				string showTrailing = trailingW > maxTrailing ? FitText(trailing, maxTrailing, th.FontId) : trailing;
				int drawnTrailingW = string.IsNullOrEmpty(showTrailing) ? 0 : ModDrawApi.MeasureTextWidth(showTrailing, th.FontId);
				int trailingX = rowRight - arrowW - 6;
				if (!string.IsNullOrEmpty(showTrailing))
				{
					ModDrawApi.DrawText(showTrailing, trailingX, ty, enabled ? TextAccent : TextDisabled, DrawStringJustification.DS_ALIGN_RIGHT, 1f, th.FontId);
					trailingX -= drawnTrailingW + 8;
				}
				int startX = row.X + 10;
				bool drewIcon = false;
				if (!string.IsNullOrEmpty(e.IconArtId))
				{
					try { drewIcon = ModDrawApi.DrawImageStretched(e.IconArtId, row.X + 8, row.Y + Math.Max(1, (row.Height - 22) / 2), 22, 22); } catch { drewIcon = false; }
					if (drewIcon) startX = row.X + 36;
				}
				if (!drewIcon && !string.IsNullOrEmpty(e.Glyph))
				{
					ModDrawApi.DrawText(e.Glyph, row.X + 16, ty, enabled ? TextAccent : TextDisabled, DrawStringJustification.DS_ALIGN_CENTER, 1f, th.FontId);
					startX = row.X + 32;
				}
				int maxTextW = Math.Max(0, trailingX - startX - (string.IsNullOrEmpty(showTrailing) ? (hasPanel ? 8 : 4) : 6));
				string showText = FitText(text, maxTextW, th.FontId);
				SexyColor tc = !enabled ? TextDisabled : (e.Tone == ModBoardMenuTone.Danger ? TextDanger : (e.Tone == ModBoardMenuTone.Accent ? TextAccent : TextNormal));
				ModDrawApi.DrawText(showText, startX, ty, tc, DrawStringJustification.DS_ALIGN_LEFT, 1f, th.FontId);
			}

			if (maxScroll > 0)
			{
				ModUIRect track = new ModUIRect(panelRect.Right - ListPadding - ScrollReserve + 2, panelRect.Y + ListPadding + 4, 4, Math.Max(1, ViewportHeight(sListPanel) - 8));
				ModUIPaint.RoundedRect(track, 2, ScrollTrack);
				int contentH = ContentHeight(count);
				int thumb = Math.Max(16, track.Height * ViewportHeight(sListPanel) / Math.Max(1, contentH));
				int ty = track.Y + (int)Math.Round((double)(track.Height - thumb) * sScrollOffset / Math.Max(1, maxScroll));
				ModUIPaint.RoundedRect(new ModUIRect(track.X, ty, track.Width, thumb), 2, ScrollThumb);
			}
		}

		// ===================== 二级面板 =====================
		private static int DefaultPanelHeight(ModBoardMenuEntry e)
		{
			if (e == null) return 200;
			if (e.PanelHeight > 0) return e.PanelHeight;
			switch (e.Kind)
			{
				case ModBoardMenuEntryKind.Toggle:
				case ModBoardMenuEntryKind.Choice:
				case ModBoardMenuEntryKind.Slider: return 132;
				default: return 200;
			}
		}

		private static void OpenSecondary(ModBoardMenuEntry entry)
		{
			try
			{
				if (sListPanel == null || entry == null) return;
				CloseSecondary();
				int sw = ModDrawApi.ScreenWidth > 0 ? ModDrawApi.ScreenWidth : 800;
				int sh = ModDrawApi.ScreenHeight > 0 ? ModDrawApi.ScreenHeight : 480;
				int w = Math.Max(240, Math.Min(entry.PanelWidth, Math.Max(240, sw - 16)));
				int h = Math.Max(100, Math.Min(DefaultPanelHeight(entry), Math.Max(100, sh - 16)));
				int x = sListPanel.Rect.Right + PanelGap;
				if (x + w > sw - 4) x = Math.Max(4, sw - 4 - w);
				int y = Math.Max(4, Math.Min(sListPanel.Rect.Y, sh - 4 - h));
				string title = EvalText(entry);
				ModPanel panel = null;
				ModBoardMenuPanel wrapper = null;
				ModUIApi.RunInOwnerScope(entry.OwnerId, delegate
				{
					panel = ModUIApi.AddPanel(new ModPanelSpec
					{
						Id = "board_menu_panel", Title = title ?? string.Empty, X = x, Y = y, Width = w, Height = h,
						Anchor = ModUIAnchor.LeftTop, Modal = true, PauseGame = true, Draggable = false,
						CloseOnEscape = true, CloseOnBack = true, CloseOnOutsideClick = true,
						Lifecycle = ModUILifecycle.Level, VisibleIn = ModUIVisibility.Always, CacheToRenderTarget = false,
						ZOrder = 10001, BackgroundColor = PanelBg, BorderColor = PanelBorder, OnClose = OnSecondaryClosed
					});
					if (panel == null) return;
					sSecondaryPanel = panel; sSecondaryEntryId = entry.Id;
					wrapper = new ModBoardMenuPanel(panel, entry);
				});
				if (panel == null || wrapper == null) { ResetSecondaryState(); return; }

				if (entry.BuildPanel != null)
				{
					InvokeInEntryScope(entry, delegate { entry.BuildPanel(wrapper); });
				}
				else
				{
					switch (entry.Kind)
					{
						case ModBoardMenuEntryKind.Toggle:
							wrapper.AddToggle("启用", ReadChecked(entry), delegate(bool v)
							{
								entry.Checked = v;
								InvokeInEntryScope(entry, delegate { if (entry.OnToggled != null) entry.OnToggled(v); });
								InvalidateList();
							});
							break;
						case ModBoardMenuEntryKind.Choice:
							wrapper.AddChoice("选项", entry.Choices ?? new string[0], ReadChoice(entry), delegate(int idx)
							{
								entry.ChoiceIndex = idx;
								InvokeInEntryScope(entry, delegate { if (entry.OnChoiceChanged != null) entry.OnChoiceChanged(idx); });
								InvalidateList();
							});
							break;
						case ModBoardMenuEntryKind.Slider:
							wrapper.AddSlider("数值", entry.Min, entry.Max, ReadValue(entry), entry.Step, delegate(float v)
							{
								entry.Value = v;
								InvokeInEntryScope(entry, delegate { if (entry.OnValueChanged != null) entry.OnValueChanged(v); });
								InvalidateList();
							});
							break;
					}
				}

				// Footer close button: created inside the panel owner so it cleans up with the MOD.
				try
				{
					ModUIWidgets.AddButton(panel.Handle, new ModButtonSpec
					{
						Text = "关闭", X = Math.Max(12, w - 84), Y = h - 36, Width = 72, Height = 28,
						OnClick = delegate { CloseSecondary(); }, Tooltip = "关闭配置面板"
					});
				}
				catch (Exception ex) { Log("add close button failed: " + ex.Message); }
			}
			catch (Exception ex)
			{
				Log("OpenSecondary failed: " + ex.Message);
				CloseSecondary();
			}
		}
	}
}
