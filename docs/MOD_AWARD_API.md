# 关卡获胜奖励界面 API（MOD_AWARD_API）

关卡获胜后的结算界面已改为**可翻页奖励界面**，由引擎负责底板、标题、页码与左右箭头翻页；
每页的**绘制**与**文本描述**完全交给注册者。默认奖励（特殊物品、新植物、植物新形态）与 MOD 奖励
按首页优先级合并在同一组页中。

## 1. 首页排序规则

`ModAwardCategory` 枚举值越小越靠前，同类别内按 `Priority` **降序**，同优先级按注册/收集顺序：

| 类别 | 枚举值 | 示例 |
|---|---|---|
| `SpecialItem` | 0 | 纸 note、铲子、图鉴、车钥匙、Taco、浇水壶、钱袋、奖杯 |
| `NewPlant` | 1 | 冒险模式该关首次获得的植物 |
| `NewPlantForm` | 2 | 植物新形态 / 解锁的新法术等 |
| `Other` | 3 | 其他 MOD 自定义奖励，按 `Priority` 决定顺序 |

钱袋、钻石钱袋、奖杯金币在 `Coin.Collect()` 中通过 `ModAwardRegistry.Submit(...)` 进入奖励界面；
`LawnApp.CheckForGameEnd()` 在有待展示奖励时会强制进入奖励界面，防止原版「跳过结算」分支吞掉奖励。

## 2. 注册 / 提交奖励页

```csharp
using Lawn.Modding;

// 常驻注册：每次关卡结算按 IsAvailable 动态判定
ModAwardRegistry.Register(new ModAwardSpec
{
    Id = "my_new_form",                 // 自动加 owner 前缀：my_mod:my_new_form
    Title = "[NEW_PLANT]",              // 可写本地化键或普通文字
    Description = "解锁了某种新形态",      // 描述文本由注册者提供
    Category = ModAwardCategory.NewPlantForm,
    Priority = 10,
    IsAvailable = delegate { return MySave.HasNewForm; },
    Draw = delegate(ModDrawContext d, ModUIRect r)
    {
        // r 为 800x480 逻辑虚拟屏中的奖励展示区（Constants.AwardScreen_BrownRect）
        ModUIPaint.RoundedRect(r, 10, new SexyColor(60, 45, 90));
        ModDrawApi.DrawImageStretched("my_mod:form_icon", r.X + 20, r.Y + 20, 120, 120);
    }
});

// 一次性提交：适合 ModEvents.LevelWon 回调里上报「本关新获得」
ModAwardRegistry.Submit(new ModAwardSpec
{
    Id = "spell_unlock_ice",
    Title = "解锁新法术",
    Description = spell.Description,     // 文本由法术自身描述提供
    Category = ModAwardCategory.NewPlantForm,
    Priority = 0,
    Draw = delegate(ModDrawContext d, ModUIRect r)
    {
        MagicSpellArtResolver.Draw(spell, r, d, false); // 法术自身绘制
    }
});
```

- `Register(spec)`：常驻注册，同 Id 覆盖；`Unregister(id)` / `ClearByOwner(ownerId)` 注销。
- `Submit(spec)`：一次性提交，进入奖励界面展示后自动消费（`ClearPending()`），不会重复出现。
- `IsAvailable`：`Func<bool>`，返回 `false` 时不展示；异常被隔离。
- `Draw`：`Action<ModDrawContext, ModUIRect>`，可空（此时只显示文本）。绘制可用 `ModDrawApi` /
  `ModUIPaint`（逻辑 800x480 坐标）或 `d.DrawArt(...)`；`d.OwnerId` 为当前注册者，可用于按 owner 解析美术资源。
- `FullScreenDraw`（仅在 `ModAwardPage` 上）：整屏绘制回调（参数为 `Sexy.Graphics`），用于原版纸 note 等整屏页。
- 翻页：多页时显示 `当前页 / 总页数` 与左右箭头；点击箭头或 `MouseUp` 命中区域切换，`mApp.PlaySample` 播放音效。
  箭头矩形（800x480 逻辑坐标）：左 `(56, 188, 44, 70)`，右 `(700, 188, 44, 70)`。

## 3. 新植物 / 植物新形态解锁机制

`ModAwardUnlockApi` 提供两种写法，可在对应关的奖励界面首页自动展示解锁项：

### 3.1 默认便捷方法：通过某关获得

```csharp
// 冒险通过第 3 关后解锁（mPlayerInfo.GetLevel() > 3，天然持久化）
ModAwardUnlockApi.UnlockByLevel(
    "my_new_form", 3,
    "新形态：烈焰豌豆", "通关 3-1 解锁",
    delegate(ModDrawContext d, ModUIRect r) { ... },
    ModAwardCategory.NewPlantForm, 10);

// 指定 GameMode
ModAwardUnlockApi.UnlockByLevel("my_challenge_form", GameMode.GAMEMODE_ADVENTURE, 3, ...);
```

只在**刚通过那一关**的奖励界面展示一次；重复结算不会重复展示。

### 3.2 完全自定义解锁

```csharp
ModAwardUnlockApi.Register(new ModAwardUnlockSpec
{
    Id = "custom_form",
    Category = ModAwardCategory.NewPlant,
    Title = "自定义植物",
    Description = "达成隐藏条件解锁",
    IsUnlocked = delegate(object app) { return MySave.Unlocked && MyFlags.Done; }, // 参数实际是 LawnApp
    OnUnlocked = delegate(object app) { MySave.Unlocked = true; },               // 在奖励界面展示时触发
    Draw = delegate(ModDrawContext d, ModUIRect r) { ... }
});
```

- `IsUnlocked`（`Func<object,bool>`）非 null 时优先于 `UnlockAfterLevel`，注册者完全决定如何判定解锁。
- `OnUnlocked`（`Action<object>`）由 `AwardScreen.BuildAwardPages()` 在展示该页时调用一次，用于写存档/改状态。
- `IsUnlocked(id, app)` 可随时查询；`Unregister(id)` / `ClearByOwner(ownerId)` 注销。

## 4. 魔法版接入示例

`MagicEdition` 在 `ModEvents.LevelWon` 中不再向菜单右上角弹消息，而是：

```csharp
ModAwardRegistry.Submit(new ModAwardSpec
{
    Id = "spell_unlock_" + spell.Id,
    Title = "解锁新法术",
    Description = spell.Description ?? string.Empty,
    Category = ModAwardCategory.NewPlantForm,
    Draw = delegate(ModDrawContext d, ModUIRect r) { MagicSpellArtResolver.Draw(spell, r, d, false); }
});
```

释放法术按钮的视觉改由 `ModWorldRenderOrderApi.Register(..., ModWorldRenderLayer.BeforePlants, ...)`
绘制，位于植物/僵尸之前；点击控件保持透明命中区，固定尺寸 `104x34`、贴近右下角 `(sw - 110, sh - 40)`
（距右约 6px、距下约 6px），不随钱袋显隐移动；仅在游戏内且未打开法术书/未进入选点/无原生 UI 遮挡时显示。

## 5. 自检

`ModAwardSelfTest` 已接入 `LAWN.exe --mod-verify`，覆盖：注册/提交/优先级排序/绘制与描述回调/
`IsAvailable`/pending 消费/注销、按关解锁与完全自定义解锁、箭头翻页命中与索引切换。
