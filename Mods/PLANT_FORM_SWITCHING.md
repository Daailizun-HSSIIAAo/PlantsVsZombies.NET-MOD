# 植物多形态切换体系（Plant Form Switching）

引擎把“选卡带入形态”和“关卡内切换”统一为 **Form（形态）+ Carrier（载体）+ Scope（作用域）+ Trigger（触发器）+ Policy/Outcome（规则与结果）** 的一套语言，但两者仍是独立体系，仅通过“生成植物时初始化一次”单向衔接。

- 代码：[ModPlantFormSwitch.cs](../DotNETPvZ_Shared/Modding/ModPlantFormSwitch.cs)、[ModContentRegistry.cs](../DotNETPvZ_Shared/Modding/ModContentRegistry.cs)
- 官方 **只内置三种切换方式**：
  1. **点击植物**（原有行为）
  2. **选卡阶段长按卡牌**：选择要带入的入场形态
  3. **关卡内长按植物**：运行期切换到下一形态
- 生命阈值、攻击计数、阳光、波次、环境、相邻植物等自动路径**不内置**，留给第三方 MOD 通过公开 `ModPlantFormSwitch` 统一请求接口自行开发。

---

## 1. 统一语言

| 概念 | 说明 |
|---|---|
| Form / 形态 | `ModPlantFormDefinition`：名称、行为、攻击/产阳光、生命上限、Tint、切换冷却、切换阳光消耗等 |
| FormCarrier / 载体 | `ChosenSeed` + `SeedPacket`（选卡/卡槽配置） 与 `Plant`（关卡内实例） |
| EntryForm / 入场形态 | 选卡阶段为某张卡选择的初始形态索引 `mModEntryFormIndex`；默认 0 |
| ActiveForm / 当前形态 | 植物实例的 `mModFormIndex`，运行时由对局切换修改 |
| Loadout Scope | 只在选卡界面生效：长按循环 `ChosenSeed.mModEntryFormIndex`，不创建/不修改任何植物实例，不触发形态冷却/阳光/OnEnter |
| Runtime Scope | 只在关卡内对植物实例生效，遵守冷却/阳光、触发 OnFormExit/OnFormEnter、更新生命/着色/计数并广播 `PlantFormChanged` |
| Trigger / 触发器 | 官方三个常量 + 第三方自定义字符串 Id |
| Outcome / 结果 | `Success`、`InvalidCarrier`、`FormsDisabled`、`InvalidTargetIndex`、`SameForm`、`Cooldown`、`InsufficientSun`、`Rejected` |

### 单向桥接

```text
ChosenSeed.mModEntryFormIndex  ──CloseSeedChooser──▶ SeedPacket.mModEntryFormIndex
                                                              │
                                                        种下时传入一次
                                                              ▼
Plant.mModEntryFormIndex ──PlantInitialize / InitPlant 消费一次──▶ Plant.mModFormIndex = 指定入场形态
                                                              （随后字段重置为 -1）
```

- 选卡配置进入关卡后成为卡槽/种子包数据，**关卡内不再回写 Loadout**。
- 运行时切换只修改植物实例的 `ActiveForm`，不回写卡槽的 `EntryForm`。
- 直接由 MOD 生成、未经过卡槽初始化的植物 `mModEntryFormIndex = -1`，使用默认首形态。
- 初始形态只调用该形态 `Behaviour.OnInitialize`；不会调用旧形态 OnExit，也不会调用 OnClick。
- `Plant.Initialize` 之后切换沿用原逻辑（目标形态 OnFormEnter；点击切到目标且成功时还会调用 OnClick）。

---

## 2. 官方只提供的三种方式

### ① 点击植物（原有行为，保持兼容）

- 对注册了 ≥2 个形态且启用的植物，短按释放时循环到下一形态。
- 遵守目标形态 `SwitchCooldown` 与 `SwitchSunCost`；成功播放 SOUND_TAP，冷却/阳光不足播放 SOUND_BUZZER（仍消费点击）。
- 成功切换会调用目标形态 `Behaviour.OnFormEnter`，随后调用 `Behaviour.OnClick`（旧式点击回调）并广播 `PlantFormChanged`。
- 单形态或未启用多形态的植物不拦截点击，继续走原版逻辑。
- 触发日志 `trigger=official.click`。

### ② 选卡阶段长按（Loadout）

- 在选卡界面 **长按可多种形态的原版/自定义卡牌**（卡池中的卡或左侧已选卡槽均可）。
- 长按阈值 `ModPlantFormSwitch.LongPressTicks = 30` 逻辑 tick，与关卡内长按共用同一阈值。
- 长按触发后循环该卡的入场形态：`0→1→2→…→0`，仅修改 `ChosenSeed.mModEntryFormIndex`；不检查战斗冷却/阳光/条件。
- 已选卡池中的卡长按循环形态且 **保持已选**；短按仍为原版“移回卡池”。
- 卡池网格中长按循环形态；松手仍按原版点击语义选入卡槽，带新形态。
- 左侧已选槽位底部显示紧凑徽标，例如 `形2 炎阳`（形态序号 + 名称前两字）；默认第 1 形态也会显示，表示可长按。
- 日志：`[mod_forms] Loadout 长按: seed=... 入场形态 0 -> 1 「...」`。
- 进入关卡后，卡槽的 EntryForm 成为植物初始形态；Loadout 长按不再对关卡内植物生效，也不能修改已带入的入场配置。
- 触发常量：`ModPlantFormSwitch.TriggerLoadoutLongPress`。

### ③ 关卡内长按植物（Runtime）

- 对多形态植物按住达到 `LongPressTicks` → 循环到下一形态（与点击相同的下一形态目标与冷却/阳光规则）。
- **不调用 `Behaviour.OnClick`**（OnClick 仅代表点击手势），仍调用旧/新形态 OnExit/OnEnter、更新系统字段并广播 `PlantFormChanged`。
- 若在长按阈值前松手 → 识别为点击，执行原有点击切换。
- 长按一旦触发，松手不会再额外触发一次点击，避免“一次长按切两格”。
- 日志 `trigger=official.runtime.long_press`。
- 触发常量：`ModPlantFormSwitch.TriggerRuntimeLongPress`。

> 手势仲裁由 `Plant.MouseDown → HandlePlantPointerDown`、`Plant.Update → UpdatePlantPointerLongPress` 完成，瞬态字段不存档；休眠/死亡/回收会清理。

---

## 3. 第三方扩展 API

第三方不需要改引擎源码，也不需要注册“触发器类型”；直接在自己的 `OnTick`、`ModEvents` 回调、自定义手势 Hook 或辅助 MOD 中调用统一请求：

```csharp
using Lawn.Modding;

// 典型：第三方自定义自动切换条件（例如低血量进入防御形态）
ModPlantFormSwitchOutcome outcome = ModPlantFormSwitch.RequestSwitch(
    plant,                 // Plant 实例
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
- 只允许权威接口 `ModPlantFormSwitch`/`SetForm` 修改形态；第三方仍可通过 `ModContentRegistry.GetForm/GetPlantForms` 查询。
- 公共辅助：
  - `ModPlantFormSwitch.OfficialTriggers`：恰好三个官方常量；
  - `ModPlantFormSwitch.IsOfficialTrigger(string)`；
  - `ModPlantFormSwitch.GetCurrentFormIndex(object)`；
  - `ModContentRegistry.HasMultiplePlantForms(object)` / `HasMultiplePlantFormsForSeed(int)`；
  - `ModContentRegistry.CycleLoadoutEntryForm(int seedType,int currentIndex)`；
  - `ModContentRegistry.GetPlantFormName(int seedType,int formIndex)`。
- 成功切换仍通过 `ModEvents.PlantFormChanged` 广播，第三方可订阅或按需在 OnTick/ENGINE 事件里驱动自己的路径。
- 第三方触发日志为 `trigger=<自定义Id>`，便于区分来源。

### 示例：第三方自动路径（伪代码）

```csharp
public override void OnTick(ModPlantContext ctx)
{
    // 自己的规则引擎决定何时调用；引擎不提供“低血量自动切换”内置规则
    int hp = ctx.Health;
    int max = Math.Max(1, ctx.MaxHealth);
    if (hp * 100 / max <= 30 && ctx.FormIndex == 0)
        ModPlantFormSwitch.RequestSwitch(ctx.Plant, 2, "mymod.health_auto");
}
```

---

## 4. 存档与兼容

- **选卡形态**（`ChosenSeed.mModEntryFormIndex` / `SeedPacket.mModEntryFormIndex`）随 SeedBank 存档保存：
  - 原生 9 槽且所有形态为默认 0：保持旧原版/旧存档布局逐字节不变；
  - 仅扩容卡槽、无形态变体：沿用 `SBK2` 扩展格式（兼容前一版）；
  - 存在选卡形态变体：使用 `SBK3` 扩展格式，在每个 SeedPacket 记录末尾附带 `EntryFormIndex`；读取时按实际槽位数完整消费，避免错位丢档。
  - 旧版 9 槽/旧 SBK2/无变体记录读入后 `EntryFormIndex = 0`。
- **关卡内运行态**：`mModFormIndex`、`mModFormSwitchCooldown`、`mModFormSunCounter`、`mModFormAttackCounter` 仍由 ModSave 系统内置条目保存/还原（见 MOD_SAVE_API.md）。手势瞬态与已消费的 EntryForm 不写入植物存档；初始形态已经存入 `mModFormIndex`。
- **生存模式重新选卡**：`SeedChooserScreen` 初始化时从已有 `SeedBank` 种子包复制 `mModEntryFormIndex` 到 `ChosenSeed`；再次 CloseSeedChooser 时写回新的 SeedPacket。

---

## 5. 自检

PC `LAWN.exe --mod-verify` 含「多形态切换体系自检」（9 项）：

- 官方触发器恰好三个且自定义 trigger 不被误判为官方；
- 选卡循环 0→1→2→0 与形态名称查询；
- EntryForm 仅在初次初始化消费一次、默认/越界回退；
- 第三方自定义 Trigger 经统一 Request 成功、遵守表单 OnExit/OnEnter；
- SameForm / InvalidTarget ； 
- 官方点击触发 OnClick，官方关卡内长按不触发 OnClick；
- SeedPacket 变体尾字段往返及旧格式无变体读取为默认 0。
