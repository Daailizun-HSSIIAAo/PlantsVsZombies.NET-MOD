# 共享行为图服务（ModBehaviorGraphApi / IModBehaviorGraphService）

`Lawn.Modding.ModBehaviorGraphApi` 是宿主提供的行为图（EffectGraph）共享门面：非 Magic 内容包
可以通过宿主服务契约校验并执行行为图 JSON，而不必直接引用 MagicLib；提供方在加载时注册
`IModBehaviorGraphService`，当前由 `magic_edition` 提供实现。

> 这是“逐步共享运行时”的契约层：图运行时实现仍在 MagicLib；后续若出现更多提供方/消费者，
> 可把通用图引擎下沉到宿主公共程序集，本 API 保持不变。

## 1. 服务契约

```csharp
public enum ModBehaviorGraphEntityKind { Board, Plant, Zombie, Projectile }

public interface IModBehaviorGraphService
{
    bool Validate(string graphJson, out string[] errors);
    bool TryRun(object board, object entity, ModBehaviorGraphEntityKind kind,
                string graphJson, IReadOnlyDictionary<string, float> variables, out string error);
}
```

宿主门面：

```csharp
bool available = ModBehaviorGraphApi.IsAvailable;
bool ok = ModBehaviorGraphApi.Validate(json, out string[] errors);
bool ran = ModBehaviorGraphApi.TryRunBoard(board, json, new Dictionary<string, float> { ["bonus"] = 1f }, out string error);
bool ran2 = ModBehaviorGraphApi.TryRun(board, rawZombie, ModBehaviorGraphEntityKind.Zombie, json, null, out error);
bool ran3 = ModBehaviorGraphApi.TryRunCurrentBoard(json, null, out error);
```

- 服务标识：`ModBehaviorGraphApi.ServiceId = "pvz.behavior_graph"`，最低版本 `ServiceVersion = 1`。
- `TryRun` 仅执行一次图，不建立持久绑定；需要持续效果时由内容包在自己的 `ModPlantBehaviour` /
  `ModZombieBehaviour` / 事件回调中重复调用，或使用 Magic 专用绑定 API。
- `Board` 类型无默认实体目标；Plant/Zombie/Projectile 会把 `entity` 绑定为默认 `target`。
- `variables` 写入图变量表（JSON 公式可用对应名字）。
- 服务未安装、JSON 错误、目标不存在或执行异常都返回 `false` + 可读错误，不抛出。
- graphJson 的 op/目标/条件/事件由提供方决定；Magic 当前支持 MagicLib EffectGraph 的节点、
  注册表扩展、目标参数与条件（见 MagicEdition README 6.13）。

## 2. 提供方（magic_edition）

Magic 在 `MagicMod.OnModLoaded` 中注册：

```csharp
ModServiceRegistry.Register<IModBehaviorGraphService>(
    ModBehaviorGraphApi.ServiceId, ModBehaviorGraphApi.ServiceVersion,
    new MagicBehaviorGraphService());
```

- 提供方实现：`MagicEdition/MagicLib/Spells/MagicBehaviorGraphService.cs`。
- Owner 归属 `magic_edition`；卸载/热重载由宿主 `ModServiceRegistry` 自动移除。
- 独立使用 Magic 内容包但未安装 Magic 时，宿主 API 返回“provider magic_edition required”。

## 3. 非 Magic 消费者示例

`Mods/Samples/GraphServiceDemo` 是一个只引用 LAWN 的示例 MOD：

- `mod.json` 把 `magic_edition` 声明为 `optionalDependencies`；未安装时正常加载并隐藏入口；
- 加载时通过 `ModBehaviorGraphApi.Validate` 校验示例图；
- 通过 `ModBoardMenuApi.RegisterAction` 注册 Board 功能菜单项「行为图：+50 阳光」；
- 点击后调用 `ModBehaviorGraphApi.TryRunBoard(board, "[{\"op\":\"add_sun\",\"amount\":\"50\"}]", null, out error)`；
- 结果写入 `Mods/graph_service_demo/graph_service_demo_log.txt`。

构建：

```powershell
dotnet build Mods\Samples\GraphServiceDemo\GraphServiceDemo.csproj -c Release
pwsh -File tools\build_mod_samples.ps1 -IncludeSamples   # 如需要统一构建全部示例
```

## 4. 自检与验证

- Magic 自检 `GX08` 验证：服务注册可查询、`Validate` 成功、`TryRunBoard` 执行 `add_sun` 改变棋盘阳光。
- 真机探针 `--board-menu-probe=on` 验证：真实游戏内入口按钮可见；点击入口打开列表；点击
  `graph_service_demo:add_sun_via_graph` 后阳光从 150 变为 200，示例 MOD 日志记录
  `run add_sun ok=True`。
- 宿主 `--mod-verify` 加载 12 个 MOD（含示例消费者）0 失败；Board 菜单与现有功能自检全部通过。

## 5. 边界与后续

- 契约当前只覆盖一次图执行；持久绑定、事件订阅、快照/存档由提供方和具体内容负责。
- 不同提供方的行为图 JSON 方言可能不同；消费者应以 `Validate` 结果为准，必要时在启动时显示明确提示。
- 任何 MOD 均可实现并注册该服务；服务版本升级时旧消费者会按 `minVersion` 自动降级/拒绝。
