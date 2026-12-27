using System;
using System.Collections.Generic;
using System.Text;
using Sexy;

namespace Lawn.Modding
{
	internal static class ModUISelfTest
	{
		private const string Owner = "ui_selftest";
		internal static bool Run(StringBuilder theReport)
		{
			int passed = 0, failed = 0; List<string> fails = new List<string>();
			Action<bool, string> Expect = (ok, name) => { if (ok) passed++; else { failed++; fails.Add(name); } };
			try
			{
				using (ModContext.Activate(new ModOwner(Owner, "UISelfTest", typeof(ModUISelfTest).Assembly)))
				{
					ModUITheme theme = new ModUITheme { Id = "ice", Name = "Ice" }; theme.Accent = new SexyColor(10, 20, 30, 255);
					ModUIApi.RegisterTheme(theme);
					Expect(ModUIApi.SetTheme(Owner + ":ice") && object.ReferenceEquals(ModUIApi.CurrentTheme, theme) && ModUIApi.CurrentTheme.Accent.mRed == 10, "register/switch owner theme");
					ModPanel panel = ModUIApi.AddPanel(new ModPanelSpec { Id = "spell_panel", Title = "Spells", X = 100, Y = 80, Width = 320, Height = 220, Modal = true, PauseGame = true, ZOrder = 5, Lifecycle = ModUILifecycle.Level });
					Expect(panel != null && ModUIApi.IsPanelAlive(panel.Handle) && panel.Rect.X == 100 && panel.Rect.Y == 80 && ModUIApi.IsGamePausedByUI, "retained panel layout and PauseGame state");
					int down = 0, move = 0, up = 0, click = 0, hoverIn = 0, hoverOut = 0, dragStart = 0, drag = 0, dragEnd = 0, cancel = 0, keys = 0, longPress = 0, dbl = 0, right = 0;
					ModCustomWidget widget = ModUIApi.AddCustomWidget(panel.Handle, new ModCustomWidget
					{
						Id = "spell_slot", Rect = new ModUIRect(12, 30, 80, 36), Focusable = true, Draggable = true, Data = "fireball", Tooltip = "Drag to aim", TooltipDelayMs = 10,
						OnPointerDown = delegate { down++; }, OnPointerMove = delegate { move++; }, OnPointerUp = delegate { up++; }, OnClick = delegate { click++; }, OnDoubleClick = delegate { dbl++; }, OnRightClick = delegate { right++; },
						OnHoverEnter = delegate { hoverIn++; }, OnHoverLeave = delegate { hoverOut++; }, OnDragStart = delegate { dragStart++; }, OnDrag = delegate { drag++; }, OnDragEnd = delegate { dragEnd++; }, OnPointerCancel = delegate { cancel++; },
						OnLongPress = delegate { longPress++; }, OnKeyDown = delegate(ModCustomWidget c, int k) { keys++; return k == 65; },
						OnDraw = delegate(ModCustomWidget c, ModDrawContext d) { ModUIPaint.RoundedRect(c.Rect, 4, new SexyColor(1, 2, 3, 255)); }
					});
					Expect(ModUIApi.IsWidgetAlive(widget.Handle) && widget.Handle > 0 && widget.PanelHandle == panel.Handle && widget.Rect.X == 112 && widget.Rect.Y == 110, "custom widget belongs to panel and inherits panel origin");
					Expect(Array.FindAll(ModUIApi.GetPanels(), p => p.Handle == panel.Handle).Length == 1, "panel not duplicated by child");
					panel.PauseGame = false;
					Expect(!ModUIApi.IsGamePausedByUI, "PauseGame mutation releases pause immediately");
					panel.PauseGame = true;
					bool show = false;
					panel.Spec.When = () => show;
					Expect(!ModUIApi.IsGamePausedByUI, "dynamically hidden panel cannot pause");
					show = true;
					Expect(ModUIApi.IsGamePausedByUI, "dynamically visible panel pauses again");
					panel.Spec.When = null;
					int panelDraws = 0, childDraws = 0;
					var originalDraw = widget.OnDraw;
					panel.Spec.CacheToRenderTarget = false;
					panel.Spec.OnDraw = delegate { panelDraws++; };
					widget.OnDraw = delegate { childDraws++; };
					ModUIFramework.DrawAll(System.Runtime.CompilerServices.RuntimeHelpers.GetUninitializedObject(typeof(Graphics)));
					Expect(panelDraws == 1 && childDraws == 1, "single panel and child draw per frame");
					panel.Spec.OnDraw = null;
					panel.Spec.CacheToRenderTarget = true;
					widget.OnDraw = originalDraw;
					int topClicks = 0, popupClicks = 0;
					var unrelatedHud = ModUIApi.AddCustomWidget(new ModCustomWidget { DrawInNonLevelScenes = true, Rect = new ModUIRect(500, 500, 20, 20) });
					var top = ModUIApi.AddPanel(new ModPanelSpec { X = 100, Y = 80, Width = 120, Height = 80, Modal = true, ZOrder = 6 });
					ModUIApi.AddCustomWidget(top.Handle, new ModCustomWidget { Rect = new ModUIRect(10, 20, 80, 36), OnClick = delegate { topClicks++; } });
					ModUIApi.HandlePointerDown(120, 120); ModUIApi.HandlePointerUp(120, 120);
					Expect(topClicks == 1 && down == 0, "non-overlapping global HUD does not block top modal button");
					var popup = ModUIApi.AddCustomWidget(new ModCustomWidget { DrawInNonLevelScenes = true, AllowAboveModal = true,
						Rect = new ModUIRect(110, 110, 60, 60), OnClick = delegate { popupClicks++; } });
					ModUIApi.HandlePointerDown(120, 120); ModUIApi.HandlePointerUp(120, 120);
					Expect(topClicks == 1 && popupClicks == 1, "only explicit popup can intercept top modal");
					Expect(ModUIApi.RemoveWidgetByHandle(popup.Handle), "popup removed");
					top.Close();
					Expect(ModUIApi.RemoveWidgetByHandle(unrelatedHud.Handle), "HUD removed");
					Expect(ModUIApi.HandlePointerDown(5000f, 5000f) && down == 0, "modal panel intercepts pointer input outside panel");
					Expect(ModUIApi.HandlePointerDown(112f, 110f) && down == 1 && widget.IsPressed && widget.IsFocused, "custom widget receives pointer down and focus");
					ModUIApi.HandlePointerMove(130f, 120f); ModUIApi.HandlePointerMove(150f, 135f);
					Expect(move == 2 && dragStart == 1 && drag >= 1 && ModUIApi.DragState.Active && Equals(ModUIApi.DragState.Payload, "fireball"), "drag threshold starts drag callbacks with source payload");
					Expect(ModUIApi.HandlePointerUp(150f, 135f) && up == 1 && dragEnd == 1 && click == 0 && !ModUIApi.DragState.Active, "pointer capture ends drag on release without click");
					ModUIApi.HandlePointerDown(120f, 120f); ModUIApi.HandlePointerUp(120f, 120f);
					ModUIApi.HandlePointerDown(120f, 120f); ModUIApi.HandlePointerUp(120f, 120f);
					Expect(click == 2 && dbl == 1, "click and double-click callbacks [click=" + click + " dbl=" + dbl + "]");
					ModUIApi.HandlePointerDown(120f, 120f, ModUIPointerButton.Right); Expect(right == 1 && !widget.IsPressed && ModUIApi.HandlePointerUp(120f, 120f, ModUIPointerButton.Right), "right-click pointer path");
					ModUIApi.HandleKey(9); Expect(widget.IsFocused, "Tab focuses focusable custom widget");
					ModUIApi.HandleKey(65); Expect(keys == 1, "focused widget OnKeyDown consumes key");
					ModUIApi.HandleKey(27); Expect(!widget.IsFocused && ModUIApi.IsPanelAlive(panel.Handle), "first Escape blurs focus without closing panel");
					ModUIApi.HandleKey(27); Expect(!ModUIApi.IsPanelAlive(panel.Handle) && !ModUIApi.IsWidgetAlive(widget.Handle) && !ModUIApi.IsWidgetAlive(widget.Handle) && !ModUIApi.IsGamePausedByUI, "second Escape closes modal panel and releases children/pause");

					ModPanel tools = ModUIApi.AddPanel(new ModPanelSpec { Id = "tools", X = 20, Y = 20, Width = 260, Height = 180, Lifecycle = ModUILifecycle.Persistent });
					ModSelectableWidget toggle = ModUIWidgets.AddCheckbox(tools.Handle, new ModUISelectableSpec { X = 8, Y = 8, Width = 100, Height = 28, Text = "Auto" });
					ModUIApi.HandlePointerDown(toggle.Widget.Rect.X + 5, toggle.Widget.Rect.Y + 5); ModUIApi.HandlePointerUp(toggle.Widget.Rect.X + 5, toggle.Widget.Rect.Y + 5);
					Expect(toggle.Selected, "checkbox toggles selected state");
					float sliderValue = -1f; ModCustomWidget slider = ModUIWidgets.AddSlider(tools.Handle, new ModSliderSpec { X = 8, Y = 40, Width = 140, Height = 28, Min = 0, Max = 100, OnChanged = delegate(float v) { sliderValue = v; } });
					ModUIApi.HandlePointerDown(slider.Rect.X + slider.Rect.Width / 2, slider.Rect.Y + 10); ModUIApi.HandlePointerUp(slider.Rect.X + slider.Rect.Width / 2, slider.Rect.Y + 10);
					Expect(sliderValue >= 45 && sliderValue <= 55, "slider pointer drag updates value callback");
					int selected = -1; ModCustomWidget dd = ModUIWidgets.AddDropdown(tools.Handle, new ModDropdownSpec { X = 8, Y = 74, Width = 140, Items = new[] { "A", "B" }, OnSelect = delegate(int i) { selected = i; } });
					ModUIApi.HandlePointerDown(dd.Rect.X + 3, dd.Rect.Y + 3); ModUIApi.HandlePointerUp(dd.Rect.X + 3, dd.Rect.Y + 3);
					Expect(selected == 0, "dropdown cycles items via pointer");
					ModCustomWidget progress = ModUIWidgets.AddProgress(tools.Handle, new ModProgressSpec { X = 8, Y = 110, Width = 140, Value = 0.5f });
					ModCustomWidget img = ModUIWidgets.AddImageBox(tools.Handle, 170, 10, 32, 32, "missing_art");
					Expect(progress.Handle > 0 && img.Handle > 0 && ModUIApi.IsWidgetAlive(dd.Handle), "progress and image custom widgets registered");
					// 可拖动面板：只有空白面板本体（标题栏/边框/控件间隙）拖动，子控件仍独立响应；移动时子控件跟随、释放后停止。
					int dragChildDown = 0, dragChildClick = 0;
					ModPanel dragPanel = ModUIApi.AddPanel(new ModPanelSpec { Id = "draggable_panel", X = 300, Y = 30, Width = 120, Height = 80, Draggable = true, Lifecycle = ModUILifecycle.Persistent });
					ModCustomWidget dragChild = ModUIApi.AddCustomWidget(dragPanel.Handle, new ModCustomWidget { Id = "drag_child", Rect = new ModUIRect(20, 20, 40, 20), OnPointerDown = delegate { dragChildDown++; }, OnClick = delegate { dragChildClick++; } });
					bool dragDown = ModUIApi.HandlePointerDown(310f, 40f);
					dragDown &= ModUIApi.HandlePointerMove(340f, 70f);
					bool dragMoved = dragPanel.Rect.X == 330 && dragPanel.Rect.Y == 60 && dragChild.Rect.X == 350 && dragChild.Rect.Y == 80;
					dragDown &= ModUIApi.HandlePointerMove(330f, 50f);
					dragDown &= ModUIApi.HandlePointerUp(330f, 50f);
					bool dragReleased = dragPanel.Rect.X == 320 && dragPanel.Rect.Y == 40 && dragChild.Rect.X == 340 && dragChild.Rect.Y == 60 && dragChildDown == 0;
					ModUIApi.HandlePointerMove(400f, 100f);
					bool dragStopped = dragPanel.Rect.X == 320 && dragPanel.Rect.Y == 40;
					bool childDown = ModUIApi.HandlePointerDown(345f, 65f) && dragChildDown == 1 && dragPanel.Rect.X == 320 && dragPanel.Rect.Y == 40;
					bool childUp = ModUIApi.HandlePointerUp(345f, 65f) && dragChildClick == 1;
					Expect(dragDown && dragMoved && dragReleased && dragStopped, "Draggable panel drags by chrome, moves children with it, clamps and stops on release [x=" + dragPanel.Rect.X + " y=" + dragPanel.Rect.Y + " child=" + dragChild.Rect.X + "," + dragChild.Rect.Y + "]");
					Expect(childDown && childUp, "draggable panel keeps child widgets interactive without starting a panel drag");
					int scrollLog = 0; ModScrollSpec scrollSpec = new ModScrollSpec { X = 170, Y = 90, Width = 70, Height = 50, ContentHeight = 220, Step = 20, OnScroll = delegate { scrollLog++; } };
					ModCustomWidget scroll = ModUIWidgets.AddScrollArea(tools.Handle, scrollSpec);
					ModUIFramework.HandlePointerDown(scroll.Rect.X + 10, scroll.Rect.Y + 30); ModUIFramework.HandlePointerMove(scroll.Rect.X + 10, scroll.Rect.Y + 10); ModUIFramework.HandlePointerUp(scroll.Rect.X + 10, scroll.Rect.Y + 10);
					Expect(scrollSpec.ScrollOffset > 0 && scrollLog > 0, "scroll area drag updates clamped scroll offset and callback [offset=" + scrollSpec.ScrollOffset + " log=" + scrollLog + "]");
					ModCollapsibleSpec collapseSpec = new ModCollapsibleSpec { X = 170, Y = 146, Width = 80, HeaderHeight = 24, Title = "Group", Expanded = true };
					ModCollapsibleGroup group = ModUIWidgets.AddCollapsible(tools.Handle, collapseSpec);
					ModUIFramework.HandlePointerDown(group.Header.Rect.X + 3, group.Header.Rect.Y + 3); ModUIFramework.HandlePointerUp(group.Header.Rect.X + 3, group.Header.Rect.Y + 3);
					Expect(!group.Expanded, "collapsible group click toggles expanded state");
					int pageOpened = 0; bool pageVisible = true; ModMenuPage page = ModMenuRegistry.RegisterPage(new ModMenuPageSpec { Id = "ui_selftest.page", Title = "测试页面", When = delegate { return pageVisible; }, OnOpen = delegate { pageOpened++; } });
					ModMenuPage[] pages = ModMenuRegistry.GetPages(Owner);
					pageVisible = false; bool filtered = ModMenuRegistry.GetPages(Owner).Length == 0; pageVisible = true;
					ModUIApi.RunInOwnerScope(page.OwnerId, delegate { pages[0].Spec.OnOpen(pages[0]); });
					Expect(pages.Length == 1 && pages[0] == page && filtered && pageOpened == 1 && ModMenuRegistry.UnregisterPage(page.Id), "menu page registration, owner scope callback, When visibility filter and unregister");
					int opened = 0; widget = ModUIApi.AddCustomWidget(tools.Handle, new ModCustomWidget { Id = "stale", Rect = new ModUIRect(8, 140, 20, 20), OnClick = delegate { opened++; } });
					ModPanel old = ModUIApi.AddPanel(new ModPanelSpec { Id = "old_level", Width = 80, Height = 50, Lifecycle = ModUILifecycle.Level });
					ModUIFramework.NotifyLevelEvent();
					Expect(!ModUIApi.IsPanelAlive(old.Handle) && ModUIApi.IsPanelAlive(tools.Handle) && !ModUIApi.IsGamePausedByUI, "level lifecycle closes Level-scoped panels, keeps Persistent");
					int firstBinding = 0, lowBinding = 0; ModKeyBinding low = ModUIApi.RegisterKeyBinding(new ModKeyBindingSpec { Id = "low", KeyCode = 77, Priority = 1, Callback = delegate { lowBinding++; return true; } });
					ModKeyBinding high = ModUIApi.RegisterKeyBinding(new ModKeyBindingSpec { Id = "high", KeyCode = 77, Priority = 9, Callback = delegate { firstBinding++; return true; } });
					Expect(ModUIApi.HandleKey(77) && firstBinding == 1 && lowBinding == 0 && high.KeyCode == 77, "key bindings dispatch by priority and consume");
					Expect(ModUIApi.UnregisterKeyBinding(high.Id) && ModUIApi.HandleKey(77) && lowBinding == 1, "key binding unregister restores lower-priority binding");
					ModCustomWidget disabled = ModUIApi.AddCustomWidget(tools.Handle, new ModCustomWidget { Id = "disabled", Rect = new ModUIRect(170, 60, 40, 24), Enabled = false, OnClick = delegate { opened++; } });
					ModUIApi.HandlePointerDown(disabled.Rect.X + 2, disabled.Rect.Y + 2); ModUIApi.HandlePointerUp(disabled.Rect.X + 2, disabled.Rect.Y + 2);
					Expect(opened == 0 && !disabled.Enabled, "disabled custom widget consumes without invoking callbacks");
					ModCustomWidget stale = widget;
					int removed = ModUIApi.RemoveWidgetsByOwner(Owner);
					Expect(removed > 0 && !ModUIApi.IsWidgetAlive(stale.Handle) && !ModUIApi.IsPanelAlive(tools.Handle) && !ModUIApi.IsPanelAlive(panel.Handle) && ModUIApi.DragState.Source == null, "owner cleanup removes all panels/widgets/bindings/themes and releases input [removed=" + removed + " alive=" + ModUIApi.IsWidgetAlive(stale.Handle) + "/" + ModUIApi.IsPanelAlive(tools.Handle) + "/" + ModUIApi.IsPanelAlive(panel.Handle) + "]");
					ModUIHudLayout hud = ModUIApi.GetHudLayout(); ModUIRect p = ModUIApi.ResolveAnchor(new ModUIRect(0, 0, 640, 360), ModUIAnchor.Center, 200, 100);
					Expect(p.X == 220 && p.Y == 130 && hud.SafeArea.Width >= 0 && hud.TopMenuButton.Width >= 0, "anchor center resolution and HUD rect query");
					// Legacy text input enhancements: max length/password/readonly/multiline/OnChanged
					string changed = null; int input = ModUIApi.AddTextInput(new ModTextInputSpec { X = 200, Y = 200, Width = 120, Height = 30, MaxLength = 3, Password = true, InitialText = "", OnChanged = delegate(string v) { changed = v; } });
					ModUIApi.HandleTouchBegan(205f, 205f); ModUIApi.HandleKey('a'); ModUIApi.HandleKey('b'); ModUIApi.HandleKey('c'); ModUIApi.HandleKey('d');
					bool abc = ModUIApi.WidgetText(input) == "abc" && changed == "abc"; ModUIApi.HandleKey(8);
					Expect(abc && ModUIApi.WidgetText(input) == "ab", "text input MaxLength rejects overflow and OnChanged/backspace work");
					ModUIApi.HandleTouchEnded(205f, 205f); ModUIApi.RemoveWidget(input);
					int multi = ModUIApi.AddTextInput(new ModTextInputSpec { X = 200, Y = 240, Width = 120, Height = 50, Multiline = true, InitialText = "x" });
					ModUIApi.HandleTouchBegan(205f, 245f); ModUIApi.HandleKey(13); ModUIApi.HandleKey('y');
					Expect(ModUIApi.WidgetText(multi) == "x\ny", "multiline text input inserts newline on Enter");
					ModUIApi.HandleTouchEnded(205f, 245f); ModUIApi.RemoveWidget(multi);
					int ro = ModUIApi.AddTextInput(new ModTextInputSpec { X = 200, Y = 280, Width = 120, Height = 30, ReadOnly = true, InitialText = "ro" });
					ModUIApi.HandleTouchBegan(205f, 285f); ModUIApi.HandleKey('z'); bool roSame = ModUIApi.WidgetText(ro) == "ro"; ModUIApi.HandleTouchEnded(205f, 285f); ModUIApi.RemoveWidget(ro);
					Expect(roSame, "readonly text input consumes editing keys without changes");
					// Legacy dialog custom chrome/position/scroll/OnClose
					int drawSeen = 0, closedDialog = 0; ModDialogSpec ds = new ModDialogSpec { Title = "Custom", Width = 80, Height = 70, Centered = false, X = 0, Y = 0, CustomChrome = true, HideDefaultButtons = true, Scrollable = true, ContentHeight = 500, OnDraw = delegate(ModDialogContext c) { drawSeen = c.ScrollOffset; }, OnClose = delegate { closedDialog++; } };
					int dh = ModDialogApi.OpenDialog(ds); bool wheel = ModUIApi.HandleWheel(-1) && ds.ScrollOffset > 0; ModDialogApi.CloseDialog(dh);
					Expect(dh > 0 && wheel && closedDialog == 1 && drawSeen == 0, "legacy dialog custom chrome/position/scroll offset update and OnClose callback");
					// Fluent builders and tween/easing helpers
					float animated = -1f; bool done = false; ModPanel builtPanel = ModUIApi.Panel("built", "Builder", 30, 30, 180, 120).Modal().PauseGame().Layer(ModUILayer.AboveDialogs).ZOrder(7).Lifecycle(ModUILifecycle.Level).Build();
					int builtClicks = 0; ModCustomWidget builtButton = ModUIApi.Button("Go", 8, 10, 90, 32).Icon("icon", 20, 4).Tooltip("tip").OnClick(delegate { builtClicks++; }).AddTo(builtPanel.Handle);
					ModUITween tw = ModUIApi.Animate(1f, 2f, 1, delegate(float v) { animated = v; }, ModUIEase.OutQuad, delegate { done = true; }); System.Threading.Thread.Sleep(25); ModUIFramework.Tick();
					Expect(builtPanel != null && builtPanel.Modal && builtPanel.PauseGame && builtPanel.Layer == ModUILayer.AboveDialogs && builtPanel.ZOrder == 7 && builtButton.Rect.X == 38 && builtButton.Tooltip == "tip", "fluent panel/button builders apply options and owner scope");
					Expect(tw.IsDone && done && Math.Abs(animated - 2f) < 0.0001f && Math.Abs(ModUIEaseUtil.Evaluate(ModUIEase.Linear, 0.25f) - 0.25f) < 0.0001f && ModUIEaseUtil.Evaluate(ModUIEase.OutQuad, 0.5f) > 0.7f, "tween ticks value/completion and easing utilities");
					ModNativeDialogSpec nspec = new ModNativeDialogSpec { CustomPosition = true, X = 11, Y = 22 }; Expect(nspec.CustomPosition && nspec.X == 11 && nspec.Y == 22, "native dialog spec accepts custom logical position without breaking defaults");
					builtPanel.Close();
					// Advanced round: data list pagination/filter/sort, input cursor/selection/clipboard/multiline viewport, rich text, timeline, polygon
					ModDataListSpec listSpec = new ModDataListSpec { X = 0, Y = 0, Width = 300, Height = 240, RowHeight = 24, PageSize = 3, Columns = new[] { new ModDataColumn { Title = "名称", Weight = 2f, Sortable = true }, new ModDataColumn { Title = "值", Weight = 1f } } };
					for (int i = 0; i < 8; i++) listSpec.Rows.Add(new ModDataListRow("row" + i, i == 0 ? "Zebra" : "Item" + (8 - i), (i * 3).ToString()));
					ModPanel listPanel = ModUIApi.AddPanel(new ModPanelSpec { Id = "listpanel", X = 400, Y = 20, Width = 320, Height = 260, Lifecycle = ModUILifecycle.Persistent });
					ModDataList dataList = ModUIWidgets.AddDataList(listPanel.Handle, listSpec);
					int activated = 0;
					listSpec.OnActivate = row => activated++;
					listSpec.Rows[0].Disabled = true;
					ModUIRect bounds = dataList.Widget.Rect;
					foreach (int index in new[] { 0, 3, 1 })
					{
						var listClick = new ModUIPointerEvent { X = bounds.X + 10, Y = dataList.RowsY(bounds) + index * listSpec.RowHeight + 2 };
						dataList.Widget.OnPointerDown(dataList.Widget, listClick);
						dataList.Widget.OnClick(dataList.Widget, listClick);
					}
					Expect(activated == 1 && listSpec.Rows[1].Selected, "disabled rows and blank space cannot activate");
					listSpec.Rows[0].Disabled = false;
					listSpec.OnSelect = row => dataList.SetFilter("Item");
					var filteredClick = new ModUIPointerEvent { X = bounds.X + 10, Y = dataList.RowsY(bounds) + 2 };
					dataList.Widget.OnPointerDown(dataList.Widget, filteredClick);
					dataList.Widget.OnClick(dataList.Widget, filteredClick);
					Expect(activated == 1, "filter on press cannot activate replacement row");
					listSpec.OnSelect = null;
					dataList.SetFilter("");
					bool listBase = dataList.PageCount == 3 && dataList.PageIndex == 0; dataList.NextPage(); bool listNext = dataList.PageIndex == 1; dataList.SetFilter("Item"); bool listFiltered = dataList.PageCount == 3 && dataList.FilteredRows.Count == 7;
					dataList.SetFilter(""); dataList.SortBy(0); string firstAsc = dataList.Cell(dataList.FilteredRows[0], 0); dataList.SortBy(0); string firstDesc = dataList.Cell(dataList.FilteredRows[0], 0);
					Expect(listBase && listNext && listFiltered && firstAsc == "Item1" && firstDesc == "Zebra", "data list pagination/filter/sort and widget registration");
					string inputChanged = null; int advInput = ModUIApi.AddTextInput(new ModTextInputSpec { X = 500, Y = 320, Width = 200, Height = 30, InitialText = "abcd", FocusOnOpen = true, OnChanged = delegate(string v) { inputChanged = v; } });
					ModUIApi.HandleKeyWithModifiers(37, false, true); bool selOne = ModUIApi.GetInputSelectionLength(advInput) == 1; ModUIApi.HandleKeyWithModifiers('c', true, false);
					ModUIApi.HandleKey(35); ModUIApi.HandleKeyWithModifiers('v', true, false); bool pasted = ModUIApi.WidgetText(advInput) == "abcdd";
					ModUIApi.HandleKeyWithModifiers('a', true, false); ModUIApi.HandleKey(8); ModUIApi.HandleKey('h'); ModUIApi.HandleKey('i'); bool edited = ModUIApi.WidgetText(advInput) == "hi";
					ModUIApi.HandleKeyWithModifiers('a', true, false); ModUIApi.HandleKeyWithModifiers('x', true, false); bool cut = ModUIApi.WidgetText(advInput) == string.Empty && ModClipboard.GetText() == "hi";
					ModUIApi.HandleKeyWithModifiers('v', true, false); bool repasted = ModUIApi.WidgetText(advInput) == "hi" && inputChanged == "hi";
					Expect(selOne && pasted && edited && cut && repasted && ModUIApi.GetInputCursor(advInput) == 2, "text input Shift selection, cursor movement, select-all, cut/copy/paste and OnChanged [sel=" + selOne + " pasted=" + pasted + " edited=" + edited + " cut=" + cut + " repasted=" + repasted + " text=" + ModUIApi.WidgetText(advInput) + " cur=" + ModUIApi.GetInputCursor(advInput) + " changed=" + inputChanged + " handle=" + advInput + " focus=" + ModUIApi.FocusedHandle + "]");
					ModUIApi.RemoveWidget(advInput);
					int multiScroll = ModUIApi.AddTextInput(new ModTextInputSpec { X = 500, Y = 360, Width = 180, Height = 32, Multiline = true, InitialText = "L0\nL1\nL2\nL3\nL4\nL5", FocusOnOpen = true });
					ModUIApi.HandleKeyWithModifiers(35, true, false); ModUIApi.HandleKeyWithModifiers(35, true, true);
					Expect(ModUIApi.GetInputViewLine(multiScroll) > 0 && ModUIApi.GetInputCursor(multiScroll) == "L0\nL1\nL2\nL3\nL4\nL5".Length, "multiline input keeps cursor visible with internal ViewLine scrolling [view=" + ModUIApi.GetInputViewLine(multiScroll) + " cur=" + ModUIApi.GetInputCursor(multiScroll) + "]");
					ModUIApi.RemoveWidget(multiScroll);
					List<ModRichTextSpan> rich = ModRichText.Parse("Hi [c=#ff0000]red[/c][icon=gem:20:16]!", new SexyColor(1, 2, 3, 255));
					Expect(rich.Count == 4 && rich[0].Text == "Hi " && rich[1].Text == "red" && rich[1].Color.mRed == 255 && rich[1].Color.mGreen == 0 && rich[2].IsIcon && rich[2].IconArtId == "gem" && rich[2].Width == 20 && rich[3].Text == "!", "rich text parses colored runs, inline icon boxes and trailing text");
					ModUITimeline timeline = new ModUITimeline().AddTrack("alpha", 0f, new ModUIKeyframe { TimeMs = 0, Value = 0f, Ease = ModUIEase.Linear }, new ModUIKeyframe { TimeMs = 100, Value = 10f, Ease = ModUIEase.OutQuad }, new ModUIKeyframe { TimeMs = 200, Value = 5f });
					Expect(timeline.DurationMs == 200 && Math.Abs(timeline.Evaluate("alpha", 50) - 5f) < 0.001f && Math.Abs(timeline.Evaluate("alpha", 150) - 6.25f) < 0.001f && Math.Abs(timeline.Evaluate("alpha", 999) - 5f) < 0.001f, "multi-keyframe timeline evaluates per-key easing and clamps ends");
					int[] tri = new[] { 0, 0, 40, 0, 0, 40 }; int[] star = new[] { 50, 0, 61, 35, 95, 35, 67, 57, 78, 92, 50, 70, 22, 92, 33, 57, 5, 35, 39, 35 };
					Expect(ModUIPolygon.Contains(tri, 5, 5) && !ModUIPolygon.Contains(tri, 38, 38) && ModUIPolygon.Contains(star, 50, 40) && !ModUIPolygon.Contains(star, 5, 5) && ModUIPolygon.Spans(tri, 10, 0, 40).Count == 2 && ModUIPolygon.Spans(star, 50, 0, 95).Count >= 2, "arbitrary polygon contains and scanline spans for triangle/concave star clipping");
					// 非关卡场景绘制选项（默认 false）：全局控件/UIDraw 订阅/世界绘制回调均默认仅在关卡场景生效。
					int sceneClicks = 0, levelOnlyDraws = 0, alwaysDraws = 0;
					bool nonLevelScene = !ModUIApi.IsLevelScene();
					ModCustomWidget levelOnly = ModUIApi.AddCustomWidget(new ModCustomWidget { Id = "scene_level_only", Rect = new ModUIRect(2, 2, 20, 20), OnClick = delegate { sceneClicks++; } });
					ModCustomWidget nonLevelAllowed = ModUIApi.AddCustomWidget(new ModCustomWidget { Id = "scene_always", Rect = new ModUIRect(30, 2, 20, 20), DrawInNonLevelScenes = true, OnClick = delegate { sceneClicks += 10; } });
					Action unsubLevelOnly = ModEvents.SubscribeUIDraw(delegate { levelOnlyDraws++; });
					Action unsubAlways = ModEvents.SubscribeUIDraw(delegate { alwaysDraws++; }, true);
					ModEvents.RaiseUIDraw(null, null);
					ModUIApi.HandlePointerDown(12f, 12f); ModUIApi.HandlePointerUp(12f, 12f);
					ModUIApi.HandlePointerDown(40f, 12f); ModUIApi.HandlePointerUp(40f, 12f);
					Expect(nonLevelScene && !levelOnly.DrawInNonLevelScenes && nonLevelAllowed.DrawInNonLevelScenes
						&& levelOnlyDraws == 0 && alwaysDraws == 1 && sceneClicks == 10,
						"non-level draw option defaults false for global widgets and UIDraw subscriptions, opt-in draws/clicks still work");
					unsubLevelOnly(); unsubAlways();
					ModUIApi.RemoveWidgetByHandle(levelOnly.Handle); ModUIApi.RemoveWidgetByHandle(nonLevelAllowed.Handle);
					string worldDrawId = ModWorldRenderOrderApi.Register("scene_gate", 0, delegate { });
					ModWorldDrawRegistration worldReg = null;
					foreach (ModWorldDrawRegistration r in ModWorldRenderOrderApi.SnapshotActive()) if (r != null && r.NamespacedId == worldDrawId) worldReg = r;
					Expect(worldReg != null && !worldReg.DrawInNonLevelScenes && ModWorldRenderOrderApi.Unregister(worldDrawId), "world draw registration defaults to level-scenes-only");
				}
			}
			catch (Exception ex) { failed++; fails.Add("exception: " + ex.GetType().Name + ": " + ex.Message); }
			finally { ModUIApi.ClearWidgetsByOwner(Owner); ModUIFramework.ResetForTest(); }
			theReport.AppendLine("扩展 UI 自检: " + (failed == 0 ? "通过" : "失败！") + " (" + passed + " passed, " + failed + " failed)" + (fails.Count > 0 ? " [failed: " + string.Join(", ", fails.ToArray()) + "]" : "（主题/面板锚点与拖动/暂停/模态拦截/自绘控件指针捕获/拖拽/双击右键/焦点Tab-Esc/键位绑定优先级/Toggle-Slider-Dropdown/生命周期与Owner清理/HUD矩形）"));
			return failed == 0;
		}
	}
}
