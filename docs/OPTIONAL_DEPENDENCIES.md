# 可选依赖与可选 API 调用（optionalDependencies）

MOD 可以声明自己**希望利用**另一个 MOD 的 API，但对方不是必须安装：存在时自动优先加载并允许强类型调用；缺失、禁用或加载失败时，本 MOD 仍然正常加载，只是进入降级路径。

---

## 1. mod.json 清单

```json
{
  "id": "optional_api_demo",
  "assembly": "OptionalApiDemoMod.dll",
  "dependencies": [],
  "optionalDependencies": ["add_all"]
}
```

| 字段 | 缺失/禁用时的行为 | 是否强制先加载 |
|---|---|---|
| `dependencies` | 需要方被标记失败/隔离，不加载 | 是（缺失或禁用直接不加载） |
| `optionalDependencies` | 仅跳过可选能力，需要方正常加载 | 否；存在且启用时会尽量排在需要方之前加载，并允许解析它的共享 API 程序集 |
| `interactions` / `linkedMods` | 仅详情页展示，不参与加载 | 否 |

- `optionalDependencies` 也支持字符串数组或 `{mod/id}` 对象数组，格式同 `dependencies`。
- 同一 MOD 同时写在 `dependencies` 和 `optionalDependencies` 时按**必选依赖**处理。
- 可选依赖如果自身因硬依赖缺失而加载失败，不会阻塞需要方。
- 可选依赖之间若有循环，按稳定顺序降级处理，不会因为“可选”边造成加载失败。
- 仍然必须在 `Mods/<id>/mod.json` 中把提供方标为 `"shared": true`，需要方才能解析到默认 ALC 中同一个共享 API 程序集。

---

## 2. 检测与调用模式（推荐：隔离强类型桥接类）

需要方工程可以正常编译引用提供方的 API 程序集（`Private=false`），但**不要使用 `[AddAllRequiresApi]` 之类的硬预检属性**（那会被加载器视为硬要求）；版本检测在确认 API 已加载后由代码执行。

入口只做轻量检测；真正引用对方 API 类型的代码放到另一个桥接类/方法中，只有确认可用后才调用，避免目标 DLL 未安装时在入口方法 JIT 阶段就因程序集解析失败而抛 `FileNotFoundException`：

```csharp
using System;
using Lawn.Modding;

public static class MyOptionalMod
{
    public static void OnModLoaded(ModInfo info)
    {
        // 1) 公共辅助：按 MOD id 判断是否已成功加载
        if (!ModLoader.IsModLoaded("add_all"))
        {
            Log("未安装 add_all，使用内置降级逻辑");
            return;
        }
        try
        {
            // 2) 只有可用时才进入桥接方法（此方法/类才直接引用 AddAll 类型）
            OptionalAddAllBridge.Register();
        }
        catch (Exception ex)
        {
            Log("可选 add_all API 调用失败，已降级: " + ex.Message);
        }
    }
}

internal static class OptionalAddAllBridge
{
    public static void Register()
    {
        if (!PvZ.Modding.AddAll.AddAll.EnsureApi(2, 2)) return;
        // PvZ.Modding.AddAll.AddAll.Content ...
    }
}
```

可用查询 API：

```csharp
bool loaded = ModLoader.IsModLoaded("add_all");
Assembly asm;
if (ModLoader.TryGetLoadedModAssembly("add_all", out asm))
{
    // 共享 API MOD：asm 为默认 ALC 中的那一份程序集；普通 MOD：为其隔离 ALC 入口程序集
}
```

如果只需要很小的可选能力，也可以在确认 `IsModLoaded` 后用反射调用对方公开 API，完全不在入口程序集里保留编译引用。

---

## 3. 加载器行为

`ModLoader` 对 `optionalDependencies` 的处理：

1. 解析可选依赖 id 列表（移除与必选重复项）。
2. 拓扑加载排序：必选依赖必须已完成加载；可选依赖如果存在、启用且仍在待加载队列，则优先加载它，再加载需要方。
3. 需要方的 `ModAssemblyLoadContext` 允许共享程序集解析列表同时包含必选和**已加载的可选依赖**的 `shared` 程序集，因此编译引用在运行时可解析到同一程序集实例。
4. 可选依赖不存在/禁用/加载失败时，仅不提供该程序集解析；需要方照常加载，`IsModLoaded` 返回 `false`。
5. 热重载：目标 MOD 卸载后 `IsModLoaded` / `TryGetLoadedModAssembly` 立即反映当前状态。

---

## 4. 示例 MOD：`optional_api_demo`

源码：[Mods/Samples/OptionalApiDemo](../Mods/Samples/OptionalApiDemo/OptionalApiDemoMod.cs)

- `mod.json`：`dependencies: []`，`optionalDependencies: ["add_all"]`。
- 入口先检查 `ModLoader.IsModLoaded("add_all")`，再调用隔离的 `OptionalAddAllBridge.RegisterDemonstrationContent()`。
- 安装了 add_all：通过可选共享 API 注册演示子弹 `optional_demo.spark` 与植物 `optional_demo.spark_pea`。
- 未安装 add_all：日志输出降级信息，MOD 仍然成功加载，无异常。

PC 验证场景：

- 有 `add_all`：15 个 MOD 全部加载成功，示例日志显示 `add_all API 可用（v2.2.0）...`。
- 临时移除 `add_all`：依赖 add_all 的硬依赖 MOD 按预期失败，而 `optional_api_demo` 仍成功加载，日志显示 `add_all 未加载：本 MOD 进入无 API 降级模式`。

---

## 5. 与事件/注册表/开放数据的关系

- **可选共享 API** 适合可选调用 `add_all` 这类 `shared: true` 的大型 API 程序集。
- **引擎服务契约 `ModServiceRegistry`** 提供更自由的方案：引擎接口或标准 `Func/Action` 委托操作可插拔注册/可选查询，不需要直接引用提供方实现 DLL；详见 [SERVICE_CONTRACTS.md](SERVICE_CONTRACTS.md)。
- 如果只是内容/事件/数据联动，用 `ModContentRegistry`、`ModEvents`、`ModSaveApi` 开放读取即可，完全不需要共享程序集依赖。
- `ModMenuRegistry` 是引擎侧 UI 回调注册表，本身不属于可选共享 API 调用；功能 MOD 注册菜单项时也不需要依赖 `modMenu` 的 DLL。
