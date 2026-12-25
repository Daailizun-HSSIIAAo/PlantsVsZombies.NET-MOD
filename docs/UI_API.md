# 扩展 MOD UI API

实现位于 `Modding/ModUIFramework.cs`，保留旧 `ModUIApi.AddButton/AddTextInput/AddList`、`ModDialogApi`、`ModNativeDialogApi` 兼容行为。新面板/控件由独立的 owner 清理逻辑管理，全部回调异常隔离。

## 坐标、屏幕与 HUD 安全区域

输入与绘制坐标均为游戏逻辑像素；XNA/PC 的窗口缩放、手机安全区由原宿主桥接，MOD 回调无需自行乘 `Constants.S`。`ModDrawApi.ScreenWidth/ScreenHeight` 是逻辑屏幕宽高。

```csharp
ModUIHudLayout hud = ModUIApi.GetHudLayout();
// hud.SafeArea, hud.SeedBank, hud.TopMenuButton, hud.ShovelSlot : ModUIRect
ModUIWorldPoint p = ModUIApi.PointerHitTest(logicalX, logicalY);
// p.Valid, p.Col, p.Row, p.X, p.Y, p.Board
```

`GetHudLayout()` 给出版本无关的保守逻辑矩形：屏幕、安全区、种子卡槽区域、右上角菜单按钮、铲子槽位（默认布局估算，资源包替换 HUD 时可用于避让）。`PointerHitTest` 读取当前棋盘真实 `PixelToGridX/Y`，可用于点击场上目标/法术施放。

## 锚点布局

```csharp
ModPanelSpec spec = new ModPanelSpec
{
    Id = "my_mod.hud", X = 20, Y = 12, Width = 360, Height = 48,
    Anchor = ModUIAnchor.Center, // LeftTop / TopCenter / RightTop / CenterLeft / Center / CenterRight / LeftBottom / BottomCenter / RightBottom / Stretch
    MarginLeft = 0, MarginTop = 0, MarginRight = 0, MarginBottom = 0,
    Lifecycle = ModUILifecycle.Level
};
```

- `LeftTop` 使用 `X/Y + MarginLeft/Top`；其它锚点相对逻辑屏幕居中/停靠/拉伸并应用边距。
- `ResolveAnchor(parentRect, anchor, width, height, margins...)` 是公开纯函数，可用于自定义布局或测试。
- `ModPanel.Move(x,y)` 切到 LeftTop 并重排；`ModUIFramework.Relayout()` 在创建面板/屏幕变化时重新计算，面板移动会同步平移其子控件绝对矩形。
- `Lifecycle.Level` 面板在关卡开始/载入/胜利/失败时自动关闭；`Session` 不随关卡自动关闭；`Persistent` 常驻直至 owner 清理。热重载/关闭由 `ModLoader.UnregisterState` 清理。

## 面板容器、模态、暂停和层级

```csharp
ModPanel panel = ModUIApi.AddPanel(new ModPanelSpec
{
    Id = "my_mod.spells", Title = "法术书", X = 140, Y = 60, Width = 380, Height = 260,
    Modal = true, PauseGame = true, CloseOnEscape = true, CloseOnBack = true,
    Layer = ModUILayer.AboveVanillaHUD, ZOrder = 10,
    BackgroundColor = new SexyColor(26, 34, 48, 246),
    BorderColor = new SexyColor(210, 188, 120), TitleColor = new SexyColor(255, 224, 140),
    OnDraw = (p, draw) => { /* 自绘标题栏、底纹、装饰，draw.DrawArt(...) */ },
    OnClose = p => { /* 保存/恢复状态 */ }
});
```

- `Layer`: `AboveGame(0)` / `AboveVanillaHUD(100)` / `AboveDialogs(200)`，同级按 `ZOrder`、创建次序绘制和命中。当前宿主的 `RaiseUIDraw` 在所有原版 Widget 之后绘制覆盖层，所以所有新层都物理位于原版 UI 之上；层内顺序和输入优先级严格按以上规则。
- `Modal=true`：最高层模态面板打开时，面板外触摸/鼠标、滚轮、键盘均被消费，不可穿透到棋盘/卡槽/铲子/原版按钮；同层或更高层（`AboveDialogs`）面板仍可命中。无模态面板时，面板外事件不消费并继续传给原版。
- `PauseGame=true`：`Board.Update` 顶部检查 UI 暂停标志，冻结棋盘、实体、割草机、挑战与过场更新；UI 指针/键盘和绘制继续运行，关闭最后一个暂停面板即恢复。可在面板按钮回调中 `ModUIApi.HandleKey(27)` 或 `panel.Close()` 关闭。
- `Draggable=true`：按住面板空白本体（标题栏、边框、控件间隙）可拖动整个面板并夹紧在屏幕内，子控件仍独立响应指针；移动时子控件同步位移。
- `CacheToRenderTarget=true`（默认）：静态面板整帧缓存到离屏 RenderTarget；自绘内容或外部数据变化时调用 `panel.Invalidate()`（子控件变化也可调用 `widget.Invalidate()`）使缓存失效。每帧都变化的动态面板可设为 `false`，直接写入当帧绘制命令批次。
- 指针右击走自定义框架路径；Esc/安卓返回键（27）：先结束拖拽/清焦点，再关闭最上层 `Modal && CloseOnEscape` 面板。
- `Panel.Visible=false` 隐藏并释放其子控件命中；重新显示恢复。`Close()`/`RemovePanel` 关闭并移除所有子控件。`IsPanelAlive`、`GetPanels`、`IsWidgetAlive`、`RemoveWidgetByHandle`、`IsGamePausedByUI` 供状态查询。

## 自绘控件 `ModCustomWidget`

```csharp
ModCustomWidget slot = ModUIApi.AddCustomWidget(panel.Handle, new ModCustomWidget
{
    Id = "fireball", Rect = new ModUIRect(16, 44, 64, 64), // 相对所属面板左上角
    Focusable = true, Draggable = true, Data = "fireball",
    Tooltip = "拖动到场上目标", TooltipDelayMs = 450,
    OnDraw = (w, draw) => {
        var state = w.State; // Normal/Hovered/Pressed/Disabled/Selected
        ModUIPaint.RoundedRect(w.Rect, 6, new SexyColor(110, 55, 45, 240));
        ModUIPaint.RoundedOutline(w.Rect, 6, w.IsHovered ? new SexyColor(255,220,130) : new SexyColor(190,165,110), 2);
        draw.DrawArt("my_mod:art/fireball", w.Rect.X + 32, w.Rect.Y + 32, -0.1f, 1.5f, 1.5f);
    },
    OnPointerDown = (w, e) => { }, OnPointerMove = (w, e) => { },
    OnPointerUp = (w, e) => { }, OnPointerCancel = (w, e) => { },
    OnClick = (w, e) => { }, OnDoubleClick = (w, e) => { }, OnRightClick = (w, e) => { }, OnLongPress = (w, e) => { },
    OnHoverEnter = (w, e) => { }, OnHoverLeave = (w, e) => { },
    OnDragStart = (w, e) => { }, OnDrag = (w, e) => { }, OnDragEnd = (w, e) => { },
    OnKeyDown = (w, key) => false, OnFocus = w => { }, OnBlur = w => { },
    HitTest = null // 可替换为圆形/多边形/文字等自定义命中；null 使用 Rect.Contains
});
```

- 指针按下捕获：移出控件仍持续收到 `OnPointerMove`；抬起若在矩形内触发 `OnClick`，350ms 内同位置再次抬起触发 `OnDoubleClick`；按住 ≥650ms 未移动触发 `OnLongPress`；右键 `OnRightClick`；`OnPointerCancel` 在清理/取消捕获时触发，宿主快捷键 Esc 亦可取消拖拽。
- `Draggable=true`：移动超过 4px 启动 `OnDragStart`，随后 `OnDrag`，抬起 `OnDragEnd` 且不触发 `OnClick`。`ModUIApi.DragState` 提供 `Active/Source/X/Y/DeltaX/DeltaY/Payload`，绘制阶段自动在指针处渲染源控件缩略拖影。示例法术可在 `OnDragEnd` 调 `PointerHitTest(e.X,e.Y)` 获取目标格并生成效果。
- `Enabled=false` 消费命中但不触发回调、不聚焦，`State=Disabled`。`Focusable=true` 参与 Tab 顺序；Enter 调 `OnClick`；Esc 先失焦；支持 `ShowFocusRing` 四角焦点框。
- `Visible=false` 不命中/不绘制；`IsWidgetAlive(handle)` 校验句柄是否仍存活，`RemoveWidgetByHandle` 移除单个，`RemoveWidgetsByOwner` 批量清理，`ClearWidgetsByOwner` 同步清理旧控件、面板、键位、主题。
- `OnDraw` 可选择 `draw.DrawArt(...)` 或 `ModDrawApi` / `ModUIPaint`。`ClipToPanel=true` 且面板 `ClipContent=true` 时，渲染裁剪到面板内部。
- Tooltip：`w.Tooltip` + `TooltipDelayMs`，或 `ModUIApi.SetTooltip(handle, text, delay)`；悬停达到延迟后自动在指针右下显示，靠右/下屏幕边缘时自动翻到左侧/上方，支持 `\n` 多行。

### 内置控件工厂

均返回 `ModCustomWidget`（Checkbox/Radio 返回 `ModSelectableWidget`），可继续访问/修改 `Selected/Data/OnDraw/IsFocused`：

```csharp
ModUIWidgets.AddButton(panel.Handle, new ModButtonSpec {
    X = 12, Y = 12, Width = 150, Height = 36, Text = "施放", IconArtId = "my_mod:art/icon",
    OnClick = () => { }, WantsFocus = true, Toggle = false, HoverColor = new SexyColor(70, 110, 120),
    NineSliceArt = null, Tooltip = "快捷键 B", ClickSound = "my_mod:sfx/click"
});
var check = ModUIWidgets.AddCheckbox(panel.Handle, new ModUISelectableSpec { X = 12, Y = 56, Width = 120, Height = 28, Text = "自动瞄准" });
ModUIWidgets.AddRadio(panel.Handle, new ModUISelectableSpec { X = 12, Y = 88, Width = 120, Height = 28, Text = "A", Radio = true });
ModUIWidgets.AddSlider(panel.Handle, new ModSliderSpec { X = 12, Y = 120, Width = 180, Height = 28, Min = 0, Max = 100, Step = 5, ShowValue = true, OnChanged = v => { } });
ModUIWidgets.AddDropdown(panel.Handle, new ModDropdownSpec { X = 12, Y = 152, Width = 180, Items = new[]{"火","冰"}, OnSelect = i => { } });
ModUIWidgets.AddProgress(panel.Handle, new ModProgressSpec { X = 12, Y = 190, Width = 200, Value = 0.6f, ShowPercent = true });
ModUIWidgets.AddImageBox(panel.Handle, 12, 210, 48, 48, "my_mod:art/frame", "图片框");
```

Button 增强字段：`IconArtId/IconSize/IconGap`（图标+文字混排）、`NineSliceArt` 或主题 `Button*Art` 单图背景、多态 `Normal/Pressed/Hover/Disabled/Selected`、`HoverColor/DisabledColor/TextColor`、`Disabled`、`Toggle/Selected`、`Draggable`、`Tooltip`、`ClickSound`。

`ModUITheme`：注册并通过 `SetTheme("owner:theme")` 切换全局默认皮肤；`PanelBackground/Backdrop/Surface/SurfaceHover/SurfacePressed/SurfaceSelected/SurfaceDisabled/Border/BorderHover/Accent/Text/TextMuted/TextDisabled/Danger/Shadow/CornerRadius/Padding/Gap/FontId` 以及 `PanelArt/ButtonNormalArt/HoverArt/PressedArt/DisabledArt/NineSliceArt[9]`。旧面板与内置控件在创建时读取当前主题；旧 `ModDialogApi` 保持原行为。

## 绘制辅助 `ModUIPaint`

```csharp
ModUIPaint.RoundedRect(rect, 8, color);
ModUIPaint.RoundedOutline(rect, 8, color, 2);
ModUIPaint.GradientRect(rect, topColor, bottomColor);          // 默认纵向，可 horizontal:true
ModUIPaint.Shadow(rect, 8, 90);
ModUIPaint.Circle(cx, cy, radius, color);
ModUIPaint.NineSlice(rect, nineArtIds, 12, 12);                  // TL,T,TR,L,C,R,BL,B,BR 九张独立美术
ModUIPaint.PolygonClip(new ModUIShapeMask { Mode = 0, Rect = rect }); // 推入裁剪；配合 draw.DrawArt
```

裁剪/变换沿现有 `ModDrawApi`，每帧 `UIDraw` 开始时自动清空（无需手动复位）。九宫格采用九张独立切图，因为公开绘制桥只接受整张图拉伸；圆角/圆形由辅助绘制生成缓存遮罩，`ModUIPolygon` 另提供任意多边形的扫描线包含测试与裁剪。

### 渲染批次、文本缓存与面板缓存

- `UIDraw` 期间全部 MOD 绘制调用先追加轻量命令，`EndFrame` 时统一提交；按裁剪矩形/变换矩阵/混合状态分组，连续相同状态（含文本）复用同一 `SpriteBatch` 批次，仅在状态切换时拆分，回调抛异常也会冲刷命令并恢复原生图形设备状态。
- 文本测量与布局（含富文本自动换行）使用有界缓存；字体注册变化或资源包切换时自动失效。
- 圆角矩形/描边使用缓存的角部 alpha 遮罩加中段四边形一次提交；渐变、圆形与阴影使用缓存纹理，超限半径或纹理创建失败时退回扫描线路径。
- 面板级 `CacheToRenderTarget` 缓存与 `ModUISelfTest` 的拖动断言配合，使静态界面帧只重绘一次；动态内容记得调用 `Invalidate()`。

## 键位绑定

```csharp
ModKeyBinding binding = ModUIApi.RegisterKeyBinding(new ModKeyBindingSpec
{
    Id = "open_spells", KeyCode = 'B', Priority = 20, Description = "打开法术书",
    When = () => true,
    Callback = (b, key) => { panel.Visible = !panel.Visible; return true; } // 返回 true 消费
});
binding.KeyCode = 'K'; ModUIApi.UnregisterKeyBinding(binding.Id);
```

同一按键按 `Priority` 降序派发，`When` 为 false 跳过，回调返回 true 消费并停止；焦点控件 `OnKeyDown` 与 Tab/Enter/Esc 导航优先于普通游戏输入。键位自动随 owner 清理。

## 滚动区域、折叠分组与 MOD 菜单子页面（第二轮补充）

```csharp
ModCustomWidget scroll = ModUIWidgets.AddScrollArea(panel.Handle, new ModScrollSpec {
    X = 12, Y = 40, Width = 260, Height = 140, ContentHeight = 620, Step = 32,
    OnScroll = offset => { },
    OnContentDraw = (viewport, draw) => {
        // 在视口内按 viewport.ScrollOffset 绘制长文本/列表/网格；框架自动裁剪并画滚动条。
    }
});
var fold = ModUIWidgets.AddCollapsible(panel.Handle, new ModCollapsibleSpec {
    X = 12, Y = 12, Width = 260, Title = "高级选项", Expanded = true,
    OnToggle = expanded => { /* 按 expanded 显隐所属子控件 */ }
});
```

- `AddScrollArea`：滚轮/拖动内容/拖动滚动条/键盘上下 PageUp PageDown 滚动，自动夹紧到 `[0, ContentHeight-Height]`；`ModUIViewport` 暴露视口内坐标、滚动偏移与进度；绘制自动裁剪、释放裁剪并画轨道/滑块；支持空内容由回调自绘空状态。
- `AddCollapsible`：可聚焦分组头，点击/Enter 切换 `ModCollapsibleGroup.Expanded` 并回调 `OnToggle`；完整图层树/递归折叠仍由 MOD 按 Expanded 管理。
- `ModMenuRegistry.RegisterPage(new ModMenuPageSpec { Id, Title, Description, RequiresCheatMode, When, OnOpen })`：注册 MOD 自有详情子页。官方 `modMenu` 的 `ModDetailDialog` 自动收集当前 MOD 的页面并列出 `(页) 标题`，点击先关闭详情，再在 `RunInOwnerScope(page.OwnerId, ...)` 中执行 `OnOpen(page)`，因此回调里 `AddPanel/AddWidget/RegisterKeyBinding` 正确归属该 MOD。`When` 控制场景/条件显隐，`UnregisterPage` 注销，`RemoveItemsByOwner`/热重载同时清理页面。
- 本轮自检扩为 **26 passed, 0 failed**，新增断言：滚动区域拖动修改偏移并触发 `OnScroll`、折叠头点击切换、菜单页注册/owner 作用域回调/`When` 隐藏/注销。

## 文本输入增强与旧对话框自定义 chrome（第三轮补充）

`ModTextInputSpec` 新字段：

- `Multiline`：Enter 插入换行；输入框按字体行高只绘制 `ViewLine` 起始的可见行，随光标/选区自动滚动（`GetInputViewLine` 查询），普通单行输入 Enter 仍提交。
- 焦点文本输入同时接收宿主 IME/软键盘提交（`ModTextInputApi.HandleCommittedText`），`ModUIApi.InsertInputText` 在光标处插入并替换选区，遵守 `MaxLength`/`ReadOnly`。
- `MaxLength`：限制追加字符数，剪贴板/IME 通过 `ModUIApi.InsertInputText(text)` 同样受限。
- `Password`：显示为等长 `*`，实际值仍为原文；`ReadOnly`：可聚焦但不修改。
- `OnChanged(text)`：每次插入/退格后回调，异常隔离；`BackgroundColor/PlaceholderColor/TextColor/BorderColor/FocusBorderColor` 样式。
- 多行 Enter 始终插入换行；需要提交由外部按钮/回调调用 `OnSubmit`。

旧 `ModDialogSpec` 兼容扩展：

- `Centered=false` 时用 `X/Y` 定位；`BackgroundColor/TitleColor/BorderColor/TextColor/BackdropColor/IconArtId` 控制默认主题。
- `CustomChrome=true`：跳过默认底板、标题与图标，`OnDraw(ModDialogContext)` 接收完整对话框矩形自绘（圆角/渐变/九宫格等）；`HideDefaultButtons=true` 可隐藏默认按钮绘制，命中布局仍由同一标签/回调提供，完整自定义交互建议用新 `ModPanel`。
- `Scrollable/ContentHeight/ScrollOffset`：滚轮调整偏移并夹紧，`ModDialogContext.ScrollOffset` 传给 `OnDraw` 由 MOD 偏移内容；`OnClose` 在关闭时触发。
- 旧输入框/对话框既有调用及按钮行为保持兼容。

第三轮将 `ModUISelfTest` 扩为 **30 passed, 0 failed**：增加最大长度/密码原文与变化回调/退格、多行 Enter 换行、只读不改内容、旧对话框自定义位置/CustomChrome/滚轮偏移/OnClose。

## 链式构造器、补间动画与原生对话框定位（第四轮补充）

```csharp
ModPanel p = ModUIApi.Panel("my_mod.spells", "法术", 80, 50, 320, 220)
    .Modal().PauseGame().Layer(ModUILayer.AboveDialogs).ZOrder(10)
    .Lifecycle(ModUILifecycle.Level).Anchor(ModUIAnchor.Center)
    .Background(new SexyColor(24, 32, 46, 245)).OnDraw((panel, draw) => { }).Build();
ModCustomWidget b = ModUIApi.Button("施放", 10, 44, 120, 34).Icon("my_mod:art/fire", 22).Tooltip("提示")
    .NineSlice(art9).Colors(normal, hover, pressed).OnClick(() => { }).AddTo(p.Handle);
```

- `ModPanelBuilder`：Modal/PauseGame/Layer/ZOrder/Lifecycle/Anchor/Margin/CloseOnEscape/Visible/Draggable/ClipContent/Background/Border/TitleColor/BackgroundArt/Font/OnDraw/OnClose/OnShow → `Build()`。Build 在捕获的 owner 作用域注册。
- `ModButtonBuilder`：At/Size/Icon/Tooltip/NineSlice/Disabled/Toggle/Selected/Draggable/ClickSound/OnClick/Colors/TextColor/WantsFocus → `AddTo(panelHandle)`。
- `ModUIApi.Animate(from, to, durationMs, onValue, ease, onComplete)` 注册逐帧补间，随 UI Tick 执行，完成自动移除，owner 清理自动 Cancel；`ModUIEase` 支持 Linear/InQuad/OutQuad/InOutQuad/OutCubic/InOutCubic/OutBack。`ModUITween.ValueAt(nowMs)` 可作为纯函数用于单次自绘过渡，`Cancel()` 取消。
- `ModNativeDialogSpec.CustomPosition=true` 配合 `X/Y` 支持原生模态对话框按逻辑像素绝对定位，默认仍居中；原有字段/按钮/关闭语义不变。
- `ModUISelfTest` 扩为 **33 passed, 0 failed**，新增构造器、补间/缓动、原生定位字段断言。

## 数据列表、输入编辑、富文本、关键帧时间轴与多边形裁剪（第五轮补充）

### 多列分页/筛选/排序数据列表

```csharp
ModDataListSpec ls = new ModDataListSpec {
    X = 12, Y = 40, Width = 360, Height = 260, RowHeight = 28, PageSize = 8,
    Columns = new[] {
        new ModDataColumn { Title = "名称", Weight = 2f, Sortable = true },
        new ModDataColumn { Title = "类型", Weight = 1f }
    },
    Rows = new List<ModDataListRow> { new ModDataListRow(myData, "苹果", "法术") },
    OnSelect = row => { }, OnActivate = row => { }, OnPageChanged = p => { }, OnFilterChanged = f => { }
};
ModDataList list = ModUIWidgets.AddDataList(panel.Handle, ls);
list.SetFilter("苹果"); list.NextPage(); list.PrevPage(); list.SortBy(0); list.SetRows(newRows); list.Refresh();
```

- 多列独立权重/标题/字体、表头点击排序升降序、忽略大小写包含筛选（用户点击筛选栏用键盘/IME 输入或代码 `SetFilter`）
- 分页上一页/下一页、滚轮翻页、键盘左右/PageUp/PageDown、键盘输入筛选/退格、Esc 停止编辑；筛选栏聚焦时支持 IME/软键盘提交文本
- 行选中/多选开关、禁用行、条纹背景、启用/选中颜色、表头与单元格分隔线、过宽文字按列宽二分查找截断并缓存结果
- 分页底栏 `当前页/总页数 共N项`、空状态 `EmptyText`、事件 `OnSelect/OnActivate/OnPageChanged/OnFilterChanged`
- 自动裁剪到列表视口；控制器暴露 `PageIndex/PageCount/FilteredRows/Filter/SortColumn/SortDescending`，提供 `SetRows(rows/string[])`、`Refresh`、`NextPage/PrevPage/SortBy`。

### 文本输入：选区、光标、剪贴板、多行内部滚动

- Entry 维护真实 `Cursor/SelectionAnchor/ViewLine`；鼠标/触摸按下定位字符，拖动扩展选区。
- `ModUIApi.HandleKeyWithModifiers(keyCode, ctrl, shift)`：Shift+左右/上下/Home/End 扩展选区；Ctrl+左右按词移动；Ctrl+A 全选；Ctrl+C/V/X；普通 `HandleKey` 也识别控制码 1/3/22/24 和 Delete(46)/Home(35)/End(36)/方向键。
- 渲染：选中区域半透明高亮、真实光标竖线、密码模式掩码等长位置一致；多行输入按行高只绘制 `ViewLine` 起始的可见行，移动/输入/删除后自动保证光标所在行可见。
- `ModClipboard.GetText/SetText`：Windows 桌面使用 `user32` 全局剪贴板（`GMEM_MOVEABLE` + GlobalLock 正确写入）；Android 或系统调用失败时使用进程内缓冲，接口始终可用。
- `ModUIApi.InsertInputText` 改为在光标处插入并替换选区，遵守密码/只读/多行/MaxLength。
- 查询 `GetInputCursor/GetInputSelectionLength/GetInputViewLine`。

### 富文本颜色片段与内联图标

```csharp
int h = ModRichText.Draw("伤害 [c=#ffcc00]+25[/c] [icon=my_mod:art/fire:20:20] 灼烧",
    x, y, 260, new SexyColor(255,255,255), fontId);
List<ModRichTextSpan> spans = ModRichText.Parse(markup, defaultColor);
```

- `[c=#RRGGBB]` / `[color=#AARRGGBB]` 开标签与 `[/c]` / `[/color]` 闭合、支持嵌套栈。
- `[icon=artId:width:height]` 内联图标占用行内宽度并按行高垂直居中，内联换行、普通文本逐字符按 `MeasureTextWidth` 自动换行。
- `ModRichText.Parse` 暴露颜色文本片段/图标片段供自定义布局复用。

### 多轨道关键帧时间轴

```csharp
ModUITimeline tl = new ModUITimeline()
    .AddTrack("alpha", 0f,
        new ModUIKeyframe { TimeMs = 0, Value = 0f, Ease = ModUIEase.OutCubic },
        new ModUIKeyframe { TimeMs = 180, Value = 1f })
    .AddTrack("slide", 0f,
        new ModUIKeyframe { TimeMs = 0, Value = 40f },
        new ModUIKeyframe { TimeMs = 180, Value = 0f, Ease = ModUIEase.OutBack });
float a = tl.Evaluate("alpha", 90); tl.Sample(90, (track, value) => { });
```

- 任意多命名轨道/任意多个有序关键帧；每段采用起始关键帧的缓动，钳制两端，默认值用于无关键帧轨道。
- `Evaluate(track,timeMs)` 单点求值、`Sample(timeMs, callback)` 广播所有轨道并异常隔离；可与 `ModUIApi.Animate`/`ModUITween` 或逐帧 `Tick` 结合驱动复杂位移/缩放/透明/颜色混合。

### 任意多边形精确裁剪与填充

`ModUIPolygon` 使用扫描线奇偶规则：

- `Contains(points,x,y)` 精确点在多边形内测试（支持凹多边形/星形）
- `Spans(points,y,minX,maxX)` 返回该行内部交叉区间
- `Fill(points,color,clipRect?)` 逐行精确填充任意凹多边形
- `Outline(points,color,thickness,closed)` 绘制边界
- `ClipDraw(points, drawAction, clipRect?)` 对多边形的每条扫描线区间设置裁剪矩形并调用绘制回调，实现任意凹多边形像素级裁剪（每个横纵像素行/区间重绘，回调应只绘制目标元素并避免副作用；复杂度约 O(高度×区间×绘制成本)）

第五轮将 `ModUISelfTest` 扩为 **39 passed, 0 failed**：新增分页/筛选/升降序断言、Shift 选区/Ctrl+A/C/V/X 与 OnChanged、多行 ViewLine 滚动、富文本颜色/图标解析、多关键帧缓动求值、三角形和凹星形包含/扫描线区间测试；并修复 Windows 剪贴板内存锁定避免堆损坏。

### 原生对话框图标与滚动长文本

`ModNativeDialogSpec` 新增：

- `IconArtId`：在原生对话框内容区左上绘制 MOD/原版美术图标
- `Scrollable=true`：`Message` 作为可滚动长文本渲染，保留原版标题/按钮/拖拽/关闭/owner 语义；`ModNativeDialogHost.Draw` 临时清空默认文本自绘自动换行长文本、裁剪内容视口并绘制滚动条
- 滚轮通过 `WidgetManager.MouseWheel → ModNativeDialogApi.HandleWheel → Host.ScrollBy` 调整偏移；`PageUp/PageDown` 委托宿主滚轮
- 可选 `FontId` 指定长文本字体；`MouseWheel` override 支持直接宿主调用

## 自检与当前边界

官方 `Mods/Official/Tools/headTuner` 动画部件调节器已迁移到本框架：使用保留式 `ModPanel`（背景、边框、层级、指针命中均由框架负责）、`ModUIWidgets.AddButton` 和 `ModIconList` 图标列表；旧版 `ModUIApi.AddList / AddButton / SetListItems` 与 `ModEvents.UIDraw` 手工面板已移除。移动面板调用 `ModPanel.Move`，列表选择、精度按钮与实时参数绘制仍保持原有功能。

新增 `ModUISelfTest.Run` 已接入 `LAWN.exe --mod-verify`，覆盖：主题注册切换、面板位置/暂停状态、模态外部拦截、子控件随面板偏移、面板拖动与子控件交互、指针按下/移动捕获、拖拽状态与源 Payload、抬起结束不误触点击、单击/双击、右键、Tab 焦点、控件按键消费、两次 Esc（先失焦再关卡）、Checkbox、Slider、Dropdown、Progress/ImageBox/ScrollArea/Collapsible 注册与交互、Level 生命周期关闭与 Persistent 保留、键位优先级/消费/注销、Disabled 不触发、owner 批量清理释放拖拽、菜单子页注册/When/owner 回调、锚点计算和 HUD 查询、旧文本输入增强/IME/选区/多行滚动与旧对话框自定义样式；当前 **41 passed, 0 failed**。

所有列出的 UI 方向现已提供公开 API。仍可继续增强的非阻塞项：原生滚动长文本目前采用简化固定行高/按宽度逐字符换行（布局结果有界缓存）；多边形裁剪为精确像素扫描线（非抗锯齿、回调按扫描线多次执行）；富文本暂不支持粗体/斜体/超链接点击；系统剪贴板仅在 Windows 桌面接入，其它平台使用进程内缓冲。
