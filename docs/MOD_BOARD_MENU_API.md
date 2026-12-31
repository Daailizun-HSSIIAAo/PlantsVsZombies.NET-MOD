# Board 内 MOD 功能菜单（ModBoardMenuApi）

`Lawn.Modding.ModBoardMenuApi` 在关卡内提供统一的功能菜单：

- 入口按钮固定在原「释放法术」按钮位置（钱袋/释放法术锚点），由宿主绘制；
- 点击后弹出 MOD 注册项列表；每行高度 34px（与释放法术按钮一致），列表最多显示 **3 行**，超出可滚轮/拖动滚动；
- 列表项点击后，可在**右侧**弹出二级配置面板；面板内容由 MOD 用 `ModBoardMenuPanel` 或任意 MOD UI 控件构建；
- 释放法术按钮本身也已作为注册项（`magic_edition:release_spell`）接入该菜单。

> 本 API 是宿主内置能力，不需要声明 `add_all` 依赖。菜单/入口由宿主持有；MOD 只贡献注册项和二级面板内容。

## 1. 注册菜单项

最简单的即时动作：

```csharp
using Lawn.Modding;

ModBoardMenuEntry e = ModBoardMenuApi.RegisterAction(
    id: "my_mod:heal_all",          // 唯一 Id；建议 owner:local
    text: "治疗全部植物",
    onClick: () => ModSceneApi.ForEachPlant(null, p => p.Heal(100)),
    glyph: "♥",
    order: 10);

// 按棋盘状态动态显示/禁用；回调在所属 Owner 作用域内执行
e.IsVisible = () => ModSceneQuery.CurrentBoard() != null;
e.IsEnabled = () => ModSceneQuery.Sun(ModSceneQuery.CurrentBoard()) >= 0;
```

寄存器返回的 `ModBoardMenuEntry` 可继续设置 `IsVisible / IsEnabled / GetText / GetTooltip /
GetTrailingText / Tone / Glyph / IconArtId / CustomDraw / BuildPanel...`。

### 1.1 内置按钮形式

| 工厂 / Kind | 列表显示 | 点击行为 |
|---|---|---|
| `RegisterAction` / `Action` | 文本 + 可选图标/后缀 | 直接调用 `OnInvoke`，默认关闭菜单（可设 `CloseMenuOnInvoke=false`） |
| `RegisterToggle` / `Toggle` | 文本 + 右侧“开/关” | 打开右侧面板，内含标准复选框；改变时更新 `Checked` 并调用 `OnToggled` |
| `RegisterChoice` / `Choice` | 文本 + 当前选项 | 打开右侧面板，内含下拉；点击循环选项并调用 `OnChoiceChanged` |
| `RegisterSlider` / `Slider` | 文本 + 当前数值 | 打开右侧面板，内含滑块；拖动/方向键改变并调用 `OnValueChanged` |
| `RegisterPanel` / `Submenu` | 文本 + 箭头 | 打开右侧面板，由 `BuildPanel` 构建任意配置界面 |
| `Register(...)` / `Custom` | 由 `CustomDraw` 自绘 | 可设 `BuildPanel` 打开右侧面板，或设 `OnInvoke` 执行动作 |

`Register` 可直接提交 `ModBoardMenuEntry`。同一 Owner 重复注册相同 Id 覆盖旧项；不同 Owner 抢同一 Id
会抛 `InvalidOperationException`。`Order` 小者在前，同 Order 按注册顺序。

### 1.2 动态状态

- `IsVisible`：false 时该项不显示；所有项都不可见时入口按钮也隐藏；
- `IsEnabled`：false 时显示为禁用且不可点击；
- `GetText / GetTrailingText / GetTooltip`：动态文本；未提供时使用字段值；
- Toggle / Choice / Slider 可直接修改 `Checked / ChoiceIndex / Value`，或提供
  `GetChecked / GetChoiceIndex / GetValue` 让列表读取外部状态；
- `Tone` 支持 `Normal / Accent / Danger`，用于强调/危险配色；
- `IconArtId`（ModArt 美术）或 `Glyph`（单字符/短文本）二选一；`CustomDraw` 可完全接管行内容。

## 2. 右侧二级配置面板

点击 `Submenu`、`Toggle`、`Choice`、`Slider` 或带 `BuildPanel` 的任意项时，宿主在列表右侧
创建/定位一个模态配置面板。面板底部 40px 由宿主放置「关闭」按钮；可通过 `Close`、Esc、
点击面板外区域关闭。关闭二级面板后列表仍保留。

### 2.1 使用构建辅助（推荐）

```csharp
ModBoardMenuApi.RegisterPanel(
    "my_mod:settings", "我的设置",
    panel =>
    {
        panel.AddText("以下修改即时生效");
        panel.AddToggle("自动治疗", true, v => myMod.AutoHeal = v);
        panel.AddChoice("难度", new[] { "简单", "普通", "困难" }, 1, i => myMod.Difficulty = i);
        panel.AddSlider("倍率", 0.5f, 3f, 1f, 0.1f, v => myMod.Multiplier = v);
        panel.AddButton("立即执行", () => myMod.Run());
    },
    panelWidth: 340, panelHeight: 240);
```

`ModBoardMenuPanel` 的坐标是面板内部相对坐标，`Add*` 会自动从上到下排版并更新 `NextY`；
也可直接读取 `Panel.Handle` 用 `ModUIApi.AddCustomWidget(...)`、`ModUIWidgets.Add*` 添加任意控件。
`ContentWidth`、`ContentBottom`、`ContentTop` 可用于自定义布局。

### 2.2 不使用构建辅助

若不用 `ModBoardMenuPanel`，仍可使用 `ModUIApi.Panel(...)` 等旧 API，但由本菜单创建的二级面板
由宿主统一控制位置/尺寸/关闭；建议使用 `BuildPanel` 回调提供的 `Panel.Handle` 添加子控件，
不要自行另开面板。

## 3. 内置释放法术项

魔法版在 `MagicUI.Initialize` 中注册：

```csharp
ModBoardMenuEntry release = ModBoardMenuApi.RegisterAction(
    "magic_edition:release_spell", "释放法术",
    delegate { OpenBook(MagicBookMode.Release); }, "✦", -100);
release.Tone = ModBoardMenuTone.Accent;
release.IsVisible = delegate { return CanOfferRelease(); }; // 有可施放法术、非选点/选卡态
release.Tooltip = "打开法术书并释放已带入法术";
```

原「释放法术」独立入口按钮不再由 Magic 绘制；入口位置由宿主 `ModBoardMenuApi` 统一提供。
点击菜单里的「释放法术」会打开既有的法术书（居中模态），不属于右侧配置面板；其它需要
右侧配置的 MOD 功能可使用 `RegisterToggle/Choice/Slider/Panel`。

## 4. 布局与交互约束

- 入口矩形：与原释放法术按钮一致（88×34；锚定原版钱袋，钱袋显示时右移；无资源/无棋盘时回退 800×480 安全区域）。
- `ModBoardMenuApi.IsTriggerVisible` 可查询入口当前是否可显示/命中；`GetTriggerRect(board)` 返回设计坐标；`IsOpen` / `GetListRect()` / `GetSecondaryRect()` 可供诊断或测试。
- 列表内容高度 = 可见项数 × 34px；超过 3 行只显示 3 行（可视 102px，外框约 110px），
  滚轮、触屏/鼠标拖动、滚动条均可滚动。列表**不会**随着项数继续变高。
- 列表与二级面板均为模态面板并暂停游戏；点击面板外或按 Esc 关闭当前层；二级面板先于列表关闭。
- 仅当处于可交互关卡场景（非选卡/暂停/对话/通关奖励/禅境花园等）、且没有任何其它模态 MOD 面板时显示入口。
- 原生标题/选单对象可能在部分直启流程中残留，因此门控以 `SCENE_PLAYING` + 棋盘 `CanInteractWithBoardButtons` + 关卡完成/奖励状态为准，而不是简单判断标题字段是否存在。
- 默认 `PauseGame=true`；若未来需要不暂停的菜单，需作为新 API 选项扩展。
- 所有注册项按 Owner 自动清理（`ModLoader.CleanupOwnerRuntime` + `RemoveByOwner`）；MOD 卸载时其二级面板
  也随 Owner UI 清理。入口/列表由引擎 Owner 持有，始终保留。

## 5. 自检

宿主 `--mod-verify` 的「Board 内功能菜单 API 自检」覆盖：

- 6 种条目注册、排序与 Owner 归属；
- 6 项时可视高度严格为 3 行，以及滚轮/拖动滚动；
- Action 点击回调并关闭菜单；
- Toggle / Choice / Slider 的右侧自动配置面板及实际控件点击；
- Submenu 的 `BuildPanel`、右侧定位（列表右边）与自定义按钮点击；
- 点击二级面板外只关闭二级、列表保留；
- 单条目时高度为 1 行；
- `RemoveByOwner` 清理。

## 6. 边界

- 当前不支持嵌套三级面板、拖拽排序、子菜单内再开菜单；需要多级配置请在单个右侧面板内用控件/分组表达。
- 不提供菜单项图标字体渲染，`Glyph` 为文本字符；复杂图标请用 `IconArtId` 或 `CustomDraw`。
- 菜单项和二级面板回调都在对应 Owner 作用域执行，异常被隔离并记录 `[board_menu]` 日志，不影响其它项。
