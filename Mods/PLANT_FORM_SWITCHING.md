# 植物多形态切换体系（Plant Form Switching）

引擎把“选卡界面选带入形态”“关卡内卡槽选下一次种下形态”“点击已种下的植物切换形态”统一为 **Form（形态）+ Carrier（载体）+ Scope（作用域）+ Trigger（触发器）+ Outcome（结果）** 一套语言，同时保持各体系独立。

- 代码：[ModPlantFormSwitch.cs](../DotNETPvZ_Shared/Modding/ModPlantFormSwitch.cs)、[ModContentRegistry.cs](../DotNETPvZ_Shared/Modding/ModContentRegistry.cs)
- 官方 **只内置三种切换方式**：
  1. **点击已种下的植物**（原有行为，保留）
  2. **关卡外选卡界面长按卡牌**：选择要带入的入场形态
  3. **关卡内长按卡槽（SeedPacketsWidget 的 SeedBank 卡槽）**：选择该卡槽下一次种下的植物入场形态；植物放下后**不能再通过长按切换**（仍保留原有“点击植物切换”这一独立方式）
- 生命阈值、攻击计数、阳光、波次、环境、相邻植物等自动路径**不内置**，由第三方 MOD 通过公开 `ModPlantFormSwitch` 统一请求接口自行开发。

---

## 1. 统一语言

| 概念 | 说明 |
|---|---|
| Form / 形态 | `ModPlantFormDefinition`：名称、行为、攻击/产阳光、生命上限、Tint、切换冷却、切换阳光消耗等 |
| FormCarrier / 载体 | `ChosenSeed`（选卡界面状态）、`SeedPacket`（选卡/关卡内卡槽）与 `Plant`（已种下的实例） |
| EntryForm / 入场形态 | `mModEntryFormIndex`：该卡槽下一次种下植物时使用的初始形态；默认 0 |
| ActiveForm / 当前形态 | 已种下植物的 `Plant.mModFormIndex`，对局内由点击切换或第三方请求修改 |
| Loadout Scope | 关卡外选卡界面：只修改 `ChosenSeed.mModEntryFormIndex`，进入关卡时写入 SeedPacket |
| SeedBank Scope | 关卡内卡槽：只修改 `SeedPacket.mModEntryFormIndex`，仅影响该槽之后种下的植物；已种下的植物实例完全不受影响 |
| Runtime Scope | 已种下植物：`Click` 点击切换或第三方请求修改 `Plant.mModFormIndex` |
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

- 关卡内卡槽长按只改 `SeedPacket.mModEntryFormIndex`，**不修改任何已种下的 Plant**；植物放下后没有“长按植物切换”的官方路径。
- 关卡外 Loadout 配置进入关卡后不再从关卡内回写；关卡内各槽位可在进入关卡后独立再次长按配置（每个卡槽各自保存自己的 EntryForm）。
- 运行时点击切换只修改植物实例的 `ActiveForm`，不回写卡槽的 `EntryForm`。
- 直接由 MOD 生成、未经过卡槽初始化的植物 `mModEntryFormIndex = -1`，使用默认首形态。
- 初始形态只调用该形态 `Behaviour.OnInitialize`；不会调用旧形态 OnExit，也不会调用 OnClick。
- 初始形态确定后再由玩家/第三方修改才走对局切换生命周期。

---

## 2. 官方只提供的三种方式

### ① 点击植物（原有行为，保持兼容）

- 对注册了 ≥2 个形态且启用的植物，按下时立即循环到下一形态（与修改前行为一致）。
- 遵守目标形态 `SwitchCooldown` 与 `SwitchSunCost`；成功播放 SOUND_TAP，冷却/阳光不足播放 SOUND_BUZZER（仍消费点击）。
- 成功切换会调用旧形态 `OnFormExit`、目标形态 `OnFormEnter`，随后调用 `Behaviour.OnClick`（旧式点击回调）并广播 `PlantFormChanged`。
- 单形态或未启用多形态的植物不拦截点击，继续走原版逻辑。
- 日志 `trigger=official.click`。
- 常量：`ModPlantFormSwitch.TriggerClick`。

### ② 关卡外选卡界面长按（Loadout）

- 在选卡界面 **长按可多种形态的原版/自定义卡牌**（卡池中的卡或左侧已选卡槽均可）。
- 长按阈值 `ModPlantFormSwitch.LongPressTicks = 30` 逻辑 tick，与关卡内卡槽长按共用同一阈值。
- 长按触发后循环该卡的入场形态：`0→1→2→…→0`，仅修改 `ChosenSeed.mModEntryFormIndex`；不检查战斗冷却/阳光/条件。
- 已选槽位长按循环形态且 **保持已选**；短按仍为原版“移回卡池”。
- 卡池网格中长按循环形态；松手仍按原版点击语义选入卡槽，带新形态。
- 左侧已选槽位底部显示紧凑徽标，例如 `形2 炎阳`（形态序号 + 名称前两字）；默认第 1 形态也会显示，表示可长按。
- 日志：`[mod_forms] Loadout 长按: seed=... 入场形态 0 -> 1 「...」`。
- 关闭选卡进入关卡时 `ChosenSeed.mModEntryFormIndex` 写入对应 `SeedPacket.mModEntryFormIndex`。
- 常量：`ModPlantFormSwitch.TriggerLoadoutLongPress`。

### ③ 关卡内长按卡槽（SeedBank Scope）

- 在关卡进行中 **长按多形态植物的种子卡槽（SeedBank 内的 SeedPacket）**，达到 `LongPressTicks` 后循环该 **卡槽** 的 `mModEntryFormIndex`。
- 阈值前松手识别为原版短按：拿起该种子卡正常种植。
- 长按触发后松手不会拿起种子卡，也不会放置植物；只改了卡槽配置。
- 之后从该槽种下的植物以新的 EntryForm 初始化；已种下的植物不会被修改。
- **放下后不能再长按切换**：植物实例没有官方长按切换路径；如果需要改变已种下植物形态，只有原有点击切换（或第三方通过统一 API 自行实现）。
- 关卡内卡槽也会显示与选卡界面一致的紧凑徽标，如 `形2 炎阳`。
- 每个卡槽独立保存 `mModEntryFormIndex`，同一植物的不同槽位可分别选择不同入场形态，随 SeedBank 存档保存。
- 日志：`[mod_forms] 关卡内卡槽长按: seed=... packetSlot=... 入场形态 0 -> 1 「...」（仅下次种下生效；已种下植物不可长按切换）`。
- 常量：`ModPlantFormSwitch.TriggerSeedBankLongPress`。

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
  - `ModContentRegistry.GetPlantFormName(int seedType,int formIndex)`。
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

PC `LAWN.exe --mod-verify` 含「多形态切换体系自检」（9 项）：

- 官方触发器恰好三个（Click / LoadoutLongPress / SeedBankLongPress），自定义 trigger 不被误判为官方；
- 选卡循环 0→1→2→0 与形态名称查询；
- EntryForm 仅在初次初始化消费一次、默认/越界回退；
- 第三方自定义 Trigger 经统一 Request 成功、遵守表单 OnExit/OnEnter；
- SameForm / InvalidTarget；
- 官方点击触发 OnClick；关卡内卡槽长按只修改 SeedPacket.mModEntryFormIndex，已种下植物形态/OnClick 计数不变；
- SeedPacket 变体尾字段往返及旧格式无变体读取为默认 0。
