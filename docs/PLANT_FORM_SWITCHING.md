# 植物多形态切换体系（Plant Form Switching）

引擎把“选卡界面选带入形态”“关卡内卡槽选下一次种下形态”“长按已种下的植物切换形态”统一为 **Form（形态）+ Carrier（载体）+ Scope（作用域）+ Trigger（触发器）+ Outcome（结果）** 一套语言，同时保持各体系独立。

- 代码：[ModPlantFormSwitch.cs](../DotNETPvZ_Shared/Modding/ModPlantFormSwitch.cs)、[ModContentRegistry.cs](../DotNETPvZ_Shared/Modding/ModContentRegistry.cs)
- 官方 **只内置三种切换方式**：
  1. **长按已种下的植物**：短按不再切换形态；按住达到长按阈值后切换
  2. **关卡外选卡界面长按卡牌**：选择要带入的入场形态
  3. **关卡内长按卡槽（SeedPacketsWidget 的 SeedBank 卡槽）**：选择该卡槽下一次种下的植物入场形态；已种下的植物则通过长按植物本体切换
- 生命阈值、攻击计数、阳光、波次、环境、相邻植物等自动路径**不内置**，由第三方 MOD 通过公开 `ModPlantFormSwitch` 统一请求接口自行开发。

---

## 1. 统一语言

| 概念 | 说明 |
|---|---|
| Form / 形态 | `ModPlantFormDefinition`：名称、行为、攻击/产阳光、生命上限、Tint、切换冷却、切换阳光消耗、卡面头像规则 `AvatarRule` 等 |
| FormCarrier / 载体 | `ChosenSeed`（选卡界面状态）、`SeedPacket`（选卡/关卡内卡槽）与 `Plant`（已种下的实例） |
| EntryForm / 入场形态 | `mModEntryFormIndex`：该卡槽下一次种下植物时使用的初始形态；默认 0 |
| ActiveForm / 当前形态 | 已种下植物的 `Plant.mModFormIndex`，对局内由长按植物切换或第三方请求修改 |
| Loadout Scope | 关卡外选卡界面：只修改 `ChosenSeed.mModEntryFormIndex`，进入关卡时写入 SeedPacket |
| SeedBank Scope | 关卡内卡槽：只修改 `SeedPacket.mModEntryFormIndex`，仅影响该槽之后种下的植物；已种下的植物实例完全不受影响 |
| Runtime Scope | 已种下植物：长按切换或第三方请求修改 `Plant.mModFormIndex` |
| Trigger / 触发器 | 三个官方常量 + 第三方自定义字符串 Id |
| Outcome / 结果 | `Success`、`InvalidCarrier`、`FormsDisabled`、`InvalidTargetIndex`、`SameForm`、`Cooldown`、`InsufficientSun`、`Rejected` |

### 单向桥接

```text
[关卡外选卡界面]
ChosenSeed.mModEntryFormIndex ──CloseSeedChooser──▶ SeedPacket.mModEntryFormIndex（进入关卡时的卡槽配置）
                                                              │
[关卡内卡槽] 长按循环修改同一个 SeedPacket.mModEntryFormIndex ──┤
                                                              │ 种下（放下）时传入一次
                                                              ▼
Plant.mModEntryFormIndex ──PlantInitialize / InitPlant 消费一次──▶ Plant.mModFormIndex = 指定入场形态
                                                              （随后字段重置为 -1）
```

- 关卡内卡槽长按只改 `SeedPacket.mModEntryFormIndex`，**不修改任何已种下的 Plant**；已种下的植物通过长按植物本体切换当前形态。
- 关卡外 Loadout 配置进入关卡后不再从关卡内回写；关卡内各槽位可在进入关卡后独立再次长按配置（每个卡槽各自保存自己的 EntryForm）。
- 运行时切换只修改植物实例的 `ActiveForm`，不回写卡槽的 `EntryForm`。
- 直接由 MOD 生成、未经过卡槽初始化的植物 `mModEntryFormIndex = -1`，使用默认首形态。
- 初始形态只调用该形态 `Behaviour.OnInitialize`；不会调用旧形态 OnExit，也不会调用 OnClick。
- 初始形态确定后再由玩家/第三方修改才走对局切换生命周期。

### 形态与卡面头像（现场合成）

- 卡槽/选卡上的种子包头像按当前生效形态（`ctx.FormIndex`）现场合成：形态未单独配置 `AvatarRule` 时，沿用植物规则或视觉种子推导，并把该形态 `TintR/G/B` 套到头像上（白色不额外染色），与场上 `ApplyFormTint` 一致。
- 形态可设置自己的 `ModPlantFormDefinition.AvatarRule`（基础缓存图 `SourceVisualSeed` 或自定义美术 `ArtId`/`ArtFrame`、`TintR/G/B`、`FlipX`、`Scale`），优先级高于植物规则；设置后卡面头像完全按形态规则合成，不再自动叠加形态 Tint。
- 长按卡槽/选卡切换入场形态后，卡面头像随 `FormIndex` 立即变化；场上植物仍使用原来的 `VisualSeedType` 重动画 + 形态 Tint，规则仅作用于卡片头像。详见 [种子包样式 API](MOD_SEED_PACKET_STYLE_API.md) 的“新增植物与多形态：用规则定义头像”。

---

## 2. 官方只提供的三种方式

### ① 长按植物（原点击切换改为长按）

- 对注册了 ≥2 个形态且启用的植物，短按不再切换形态、不触发 `OnClick`；按住达到 `LongPressTicks = 30` 逻辑 tick 后循环到下一形态。
- 遵守目标形态 `SwitchCooldown` 与 `SwitchSunCost`；成功播放 SOUND_TAP，冷却/阳光不足播放 SOUND_BUZZER（长按已消费，不会在松手时再切换）。
- 成功切换会调用旧形态 `OnFormExit`、目标形态 `OnFormEnter`，随后调用 `Behaviour.OnClick`（旧式点击回调）并广播 `PlantFormChanged`。
- 单形态或未启用多形态的植物不拦截短按，继续走原版逻辑。
- 日志 `trigger=official.plant.long_press`。
- 常量：`ModPlantFormSwitch.TriggerPlantLongPress`（`TriggerClick` 保留为兼容别名，指向同一长按触发器）。

### ② 关卡外选卡界面长按（Loadout）

- 在选卡界面 **长按可多种形态的原版/自定义卡牌**（卡池中的卡或左侧已选卡槽均可）。
- 长按阈值 `ModPlantFormSwitch.LongPressTicks = 30` 逻辑 tick，与关卡内卡槽长按共用同一阈值。
- 长按触发后循环该卡的入场形态：`0→1→2→…→0`，仅修改 `ChosenSeed.mModEntryFormIndex`；不检查战斗冷却/阳光/条件。
- 已选槽位长按循环形态且 **保持已选**；短按仍为原版“移回卡池”。
- 卡池网格中长按循环形态；松手仍按原版点击语义选入卡槽，带新形态。
- 切换形态时**不再在卡槽/卡牌角落绘制任何形态序号数字角标**；长按本身完成循环。
- 日志：`[mod_forms] Loadout 长按: seed=... 入场形态 0 -> 1 「...」`。
- 关闭选卡进入关卡时 `ChosenSeed.mModEntryFormIndex` 写入对应 `SeedPacket.mModEntryFormIndex`。
- 常量：`ModPlantFormSwitch.TriggerLoadoutLongPress`。

### ③ 关卡内长按卡槽（SeedBank Scope）

- 在关卡进行中 **长按多形态植物的种子卡槽（SeedBank 内的 SeedPacket）**，达到 `LongPressTicks` 后循环该 **卡槽** 的 `mModEntryFormIndex`。
- 阈值前松手识别为原版短按：拿起该种子卡正常种植。
- 长按触发后松手不会拿起种子卡，也不会放置植物；只改了卡槽配置。
- 之后从该槽种下的植物以新的 EntryForm 初始化；已种下的植物不会被修改。
- 已种下植物可再长按植物本体切换当前 `ActiveForm`，与卡槽长按互不影响。
- 关卡内卡槽同样**不再绘制右上角/左下角等任何形态序号数字角标**；未配置 FormPool 时仍按整个形态数组循环。
- 每个卡槽独立保存 `mModEntryFormIndex`，同一植物的不同槽位可分别选择不同入场形态，随 SeedBank 存档保存。
- 日志：`[mod_forms] 关卡内卡槽长按: seed=... packetSlot=... 入场形态 0 -> 1 「...」（仅下次种下生效）`。
- 常量：`ModPlantFormSwitch.TriggerSeedBankLongPress`。

---

## 2.5 通用 FormPool 切换池配置（分级形态）

未配置 FormPool 时保持旧版行为：三种官方方式共用整个形态数组顺序循环。
通过 `ModContentRegistry.RegisterPlantFormPool(int seedType, ModPlantFormPoolDefinition pool)` 可分别定义三层形态池，支持“主形态 → 选卡带入；次形态 → 关卡卡槽；分支形态 → 长按植物”的树形结构。

```csharp
var pool = new ModPlantFormPoolDefinition
{
    // 选卡界面长按只循环主形态 形态1 / 形态2（索引 0 / 1）
    LoadoutForms = new[] { 0, 1 },
    // 主形态 → 该主形态下关卡内卡槽可选的次形态顺序
    SeedBankChildren = new Dictionary<int, int[]>
    {
        { 0, new[] { 2, 3 } }, // 形态1 → 次形态1(2)、次形态2(3)
        { 1, new[] { 4, 5 } }, // 形态2 → 次形态1(4)、次形态2(5)
    },
    // 植物长按：每个次形态所属的循环组（包含该次形态自身 + 它的分支形态；字段名 ClickGroups 为兼容保留）
    ClickGroups = new[]
    {
        new[] { 2, 6, 7, 8 },       // 次11 → 分支A/B/C → 回到次11
        new[] { 3, 9, 10, 11 },     // 次12 → 分支A/B/C → 回到次12
        new[] { 4, 12, 13, 14 },    // 次21 → ...
        new[] { 5, 15, 16, 17 },    // 次22 → ...
    }
};
ModContentRegistry.RegisterPlantFormPool(seedType, pool);
```

对应你描述的植物 A：

| 阶段 / 方式 | 可到达形态池 |
|---|---|
| 选卡界面长按 | 只循环 `形态1(0) ↔ 形态2(1)` |
| 选卡选形态1 → 进入关卡卡槽 | 卡槽默认有效形态为 `形态1的次形态1(2)`；长按卡槽只在 `次形态1(2) ↔ 次形态2(3)` 循环，不会跑到形态2的次形态 |
| 选卡选形态2 → 进入关卡卡槽 | 默认有效形态为 `形态2的次形态1(4)`；长按只在 `次形态1(4) ↔ 次形态2(5)` 循环 |
| 种下后长按植物 | 当前次形态在其 `ClickGroups` 循环组内切换：`次11(2)→分11A(6)→分11B(7)→分11C(8)→次11(2)`；其他次形态同理走自己的分支 |
| 已种下植物短按 | 不切换形态、不触发 OnClick |

### 配置语义

- `LoadoutForms`：选卡长按的循环顺序。为空/未配置按整个形态数组。
- `SeedBankChildren`：键为主形态/锚点形态索引，值为该主形态下关卡内卡槽的次形态列表。为空/未配置时关卡内卡槽仍按整个形态数组旧循环。
- 当卡槽配置值是某个主形态键时，**实际显示与将种下的有效形态是该主形态列表的第一个次形态**；首次长按切到第二个次形态，之后在列表内循环。
- 卡槽一旦保存/循环为某个次形态，后续通过它属于哪个 `SeedBankChildren` 列表反查其主形态锚点，继续只在该列表循环；读档/生存模式重新选卡也能正确恢复主形态。
- `ClickGroups`（名称兼容保留）：每个子数组是一组可相互循环的形态索引；长按植物时在当前形态所属组内循环到下一个。配置了 `ClickGroups` 但当前形态不在任何组时，长按被消费但不切换。为空/未配置时长按循环整个形态数组。
- `RegisterPlantFormPool` 会深拷贝配置并按调用方 Owner 归属；同一植物种子形态池冲突（不同 Owner）会抛 `InvalidOperationException`；非法索引 `ArgumentOutOfRangeException`。可用 `GetPlantFormPool` 查询、`ClearPlantFormPool` 清除本 Owner 配置恢复扁平循环。
- 配置可先于或后于 `RegisterPlantForms`；未注册形态时只能在运行时约束索引，注册后校验。切换池只在玩家官方三路径中限制；第三方 `RequestSwitch` 仍可指定任意合法目标形态（第三方可自行查询 `GetLongPressNextFormIndex/GetClickNextFormIndex/GetEffectiveSeedBankEntryForm/CycleSeedBankEntryForm/GetLoadoutRootForm` 遵循同一池规则）。
- 选卡/卡槽持久化：`SeedPacket.mModEntryFormIndex` 保存实际配置值（可能仍是主形态键或已经循环到的次形态）；种子包 SBK3 尾字段原样保存/读回，无需增加存档版本；旧 SBK2/旧档默认值 0 仍兼容。

新增查询辅助：

```csharp
ModContentRegistry.GetPlantFormPool(int seedType);
ModContentRegistry.CycleLoadoutEntryForm(int seedType, int current);
ModContentRegistry.GetEffectiveSeedBankEntryForm(int seedType, int configured);
ModContentRegistry.CycleSeedBankEntryForm(int seedType, int configured);
ModContentRegistry.GetLoadoutRootForm(int seedType, int currentForm);
ModContentRegistry.GetClickNextFormIndex(int seedType, int currentForm);
```

---

## 3. 第三方扩展 API

第三方不需要改引擎源码，也不需要注册“触发器类型”；直接在自己的 `OnTick`、`ModEvents` 回调、自定义手势 Hook 或辅助 MOD 中调用统一请求：

```csharp
using Lawn.Modding;

// 典型：第三方自定义自动切换条件（例如低血量进入防御形态）
ModPlantFormSwitchOutcome outcome = ModPlantFormSwitch.RequestSwitch(
    plant,                 // 已种下的 Plant 实例
    2,                     // 目标形态索引
    "mymod.health_auto");  // 第三方自定义 TriggerId（自由命名）
if (outcome == ModPlantFormSwitchOutcome.Success) { /* ... */ }
```

更便捷的“下一形态”：
```csharp
ModPlantFormSwitchOutcome r = ModPlantFormSwitch.TrySwitchToNext(plant, "mymod.attack_combo", bypassCooldown: false, paySun: true);
```

完整参数重载：
```csharp
RequestSwitch(object thePlant, int theTargetFormIndex, string theTriggerId,
              bool theBypassCooldown, bool thePaySun, bool thePlaySound, bool theInvokeOnClick = false)
```

- 默认 `RequestSwitch(plant,target,trigger)`：遵守冷却、支付目标形态阳光、播放提示音、不调用 OnClick。
- 自动流派可自行决定是否绕过冷却/阳光；引擎只执行请求结果，不内置任何自动判断。
- 公共辅助：
  - `ModPlantFormSwitch.OfficialTriggers`：恰好三个官方常量；
  - `ModPlantFormSwitch.IsOfficialTrigger(string)`；
  - `ModPlantFormSwitch.GetCurrentFormIndex(object)`；
  - `ModContentRegistry.HasMultiplePlantForms(object)` / `HasMultiplePlantFormsForSeed(int)`；
  - `ModContentRegistry.CycleLoadoutEntryForm(int seedType,int currentIndex)`；
  - `ModContentRegistry.GetPlantFormName(int seedType,int formIndex)` / `GetPlantFormId(int seedType,int formIndex)`（供种子包背景样式区分特定形态）。
- 成功切换仍通过 `ModEvents.PlantFormChanged` 广播，第三方可订阅或按需在 OnTick/ENGINE 事件里驱动自己的路径。
- 第三方触发日志为 `trigger=<自定义Id>`，便于区分来源。
- 官方不提供且不自动运行：生命阈值、连击/攻击次数、阳光、时间、波次、环境/相邻、成长分支、复活形态等；全部由第三方通过上述请求接口自行实现。

---

## 4. 存档与兼容

- **选卡/卡槽形态**（`ChosenSeed.mModEntryFormIndex` / `SeedPacket.mModEntryFormIndex`）随 SeedBank 存档保存：
  - 原生 9 槽且所有形态为默认 0：保持旧原版/旧存档布局逐字节不变；
  - 仅扩容卡槽、无形态变体：沿用 `SBK2` 扩展格式（兼容前一版）；
  - 存在选卡形态变体：使用 `SBK3` 扩展格式，在每个 SeedPacket 记录末尾附带 `EntryFormIndex`；读取时按实际槽位数完整消费，避免错位丢档。
  - 旧版 9 槽/旧 SBK2/无变体记录读入后 `EntryFormIndex = 0`。
  - 关卡内各卡槽独立 `mModEntryFormIndex` 一并持久化；读档后再次从该槽种植仍使用对应入场形态。
- **关卡内运行态**：`mModFormIndex`、`mModFormSwitchCooldown`、`mModFormSunCounter`、`mModFormAttackCounter` 仍由 ModSave 系统内置条目保存/还原（见 MOD_SAVE_API.md）。手势瞬态与已消费的 EntryForm 不写入植物存档；初始形态已经存入 `mModFormIndex`。
- **生存模式重新选卡**：`SeedChooserScreen` 初始化时从已有 `SeedBank` 种子包复制 `mModEntryFormIndex` 到 `ChosenSeed`；再次 CloseSeedChooser 时写回新的 SeedPacket。

---

## 5. 自检

PC `LAWN.exe --mod-verify` 含「多形态切换体系自检」（16 项）：

- 官方触发器恰好三个（PlantLongPress / LoadoutLongPress / SeedBankLongPress），`TriggerClick` 为兼容别名，自定义 trigger 不被误判为官方；
- 选卡循环 0→1→2→0 与形态名称查询；
- EntryForm 仅在初次初始化消费一次、默认/越界回退；
- 第三方自定义 Trigger 经统一 Request 成功、遵守表单 OnExit/OnEnter；
- SameForm / InvalidTarget；
- 官方长按植物触发 OnClick、短按不切换；关卡内卡槽长按只修改 SeedPacket.mModEntryFormIndex，已种下植物形态/OnClick 计数不变；
- SeedPacket 变体尾字段往返及旧格式无变体读取为默认 0。
- 通用 FormPool：选卡只循环主形态；主→次映射；卡槽只在本主形态的次形态池循环；长按按次形态分支循环组切换；主形态锚点反查；清除 FormPool 后恢复扁平旧循环。
- 种子包背景样式上下文暴露 `FormIndex` / `ConfiguredFormIndex` / `FormId` / `FormName`，可按 `ModSeedPacketStyle.FormIndex` / `FormIndices` 精确筛选特定形态。
