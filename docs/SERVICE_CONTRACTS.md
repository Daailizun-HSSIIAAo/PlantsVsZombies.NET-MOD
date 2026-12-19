# 引擎服务契约（ModServiceRegistry）

`Lawn.Modding.ModServiceRegistry` 是引擎侧的服务契约注册表。提供方 MOD 注册服务实现或标准委托操作，使用方 MOD 只引用 LAWN 的公共类型即可在运行时**可选查询、调用、降级**，不需要直接引用提供方 DLL，也不需要取消 ALC 隔离或 share。

- 适合：可选功能提供、插件式 Provider、热重载替换实现、多个提供方按优先级回退。
- 不适合：需要访问提供方内部私有类型；该类强耦合请用 `shared: true` API 程序集。

---

## 1. 两种形态

### A. Typed 服务接口（契约类型在 LAWN 或共享契约程序集）

引擎/共享契约程序集中定义公共接口：

```csharp
namespace Lawn.Modding.Contracts
{
    public interface IMyEconomyService
    {
        int GetCoins(string playerKey);
        void AddCoins(string playerKey, int amount);
    }
}
```

提供方 MOD 实现并注册（Owner 自动取调用程序集）：

```csharp
using Lawn.Modding;

public sealed class EconomyServiceImpl : IMyEconomyService
{
    public int GetCoins(string key) => 100;
    public void AddCoins(string key, int amount) { /* ... */ }
}

public static void OnModLoaded(ModInfo info)
{
    ModServiceRegistry.Register<IMyEconomyService>(
        "my_mod.economy",       // 服务 Id
        2,                      // 服务版本
        new EconomyServiceImpl(),
        10);                    // 可选 priority，默认 0
}
```

使用方可选调用：

```csharp
IMyEconomyService economy;
if (ModServiceRegistry.TryGetService<IMyEconomyService>("my_mod.economy", minVersion: 1, out economy))
{
    economy.AddCoins("player", 50);
}
else
{
    // 提供方未安装/禁用/版本不足 → 降级
}
```

- 接口必须来自双方共享的类型身份（LAWN 引擎程序集或 `shared: true` 的共享契约程序集）；只有 `add_all` 这类共享契约程序集能提供第三方新接口类型。
- 接口类型不匹配、版本低于 `minVersion` 的实现不会被返回。

### B. 标准委托操作（无需共享接口程序集）

使用 BCL 共享委托类型（`Func<...>`、`Action<...>` 等）把方法注册为命名操作：

```csharp
// 提供方
ModServiceRegistry.RegisterOperation("my_mod.math", 1, "Double", (Func<int, int>)(x => x * 2));

// 使用方（可选）
Func<int, int> doubleValue;
if (ModServiceRegistry.TryGetOperation<Func<int, int>>("my_mod.math", "Double", out doubleValue))
{
    int result = doubleValue(21); // 42
}
else
{
    // 未安装/未注册/签名不符 → 降级
}
```

- 提供方与使用方不需要共享任何自定义接口 DLL；只要双方使用相同的服务 Id、操作名和标准委托签名即可。
- 适用于轻量、可选的功能调用：数学/工具函数、格式化、额外效果触发、事件桥接等。复杂多方法 API 仍推荐共享接口。
- 操作名和服务 Id 大小写不敏感。

---

## 2. 注册表 API

### Typed 服务

```csharp
ModServiceDescriptor Register<TContract>(string serviceId, int version, TContract implementation, int priority = 0);
bool TryGetService<TContract>(string serviceId, out TContract service);
bool TryGetService<TContract>(string serviceId, int minVersion, out TContract service);
TContract GetService<TContract>(string serviceId, TContract fallback = default(TContract));
bool IsServiceAvailable<TContract>(string serviceId, int minVersion = 0);
ModServiceDescriptor[] GetServices();
int UnregisterService(string serviceId); // 仅注销调用方 Owner 的实现
```

### 委托操作

```csharp
ModServiceOperationDescriptor RegisterOperation(string serviceId, int version, string operationName, Delegate handler, int priority = 0);
bool TryGetOperation<TDelegate>(string serviceId, string operationName, out TDelegate handler) where TDelegate : Delegate;
bool TryGetOperation<TDelegate>(string serviceId, string operationName, int minVersion, out TDelegate handler) where TDelegate : Delegate;
bool IsOperationAvailable<TDelegate>(string serviceId, string operationName, int minVersion = 0) where TDelegate : Delegate;
ModServiceOperationDescriptor[] GetOperations();
int UnregisterOperation(string serviceId, string operationName = null); // 仅注销调用方 Owner 的操作
```

### 清理

```csharp
int RemoveByOwner(string ownerId);
```

- `Register*` 自动按调用方程序集解析 Owner。
- 同一 Owner 重复注册相同 ServiceId（或相同 ServiceId + OperationName）会覆盖旧实现，便于热重载/更新版本。
- 不同 Owner 可注册同一 ServiceId 的实现；`TryGet*` 按 **priority 高者优先** → 同优先级 version 高者优先 → 同版本优先选最新注册（热重载后新注册者优先）。
- 版本低于请求 `minVersion`、接口类型/委托类型不匹配的实现会被跳过；全部不满足返回 `false`，调用方走降级逻辑。
- 空 ServiceId、负数版本、null 实现会抛 `ArgumentException` / `ArgumentOutOfRangeException`，便于开发期尽早发现错误。
- 描述符包含 `OwnerId/OwnerName/Version/Priority/ContractTypeName`（操作含 `DelegateTypeName`），可用于调试/发现。

---

## 3. 生命周期

- MOD 热重载/卸载时，`ModHotReloader` 自动调用 `ModServiceRegistry.RemoveByOwner(ownerId)`，清理旧版本注册的服务与操作，避免旧程序集被委托引用而无法卸载。
- 新版本加载后在 `OnModLoaded` 重新注册即可；使用方每次 `TryGet*` 都查询当前注册表，无需缓存旧实现。
- 消费方可在 `OnModLoaded` 或真正调用功能时查询；提供方缺失时 `TryGet*` 返回 `false`，不抛异常。

---

## 4. 与可选依赖 / share / 事件的关系

| 机制 | 适用 |
|---|---|
| `ModServiceRegistry` Typed 接口 | 引擎已有公共接口或共享契约程序集；实现可插拔、可降级、可热替换，不直接引用提供方实现 DLL |
| `ModServiceRegistry` 委托操作 | 不想新增共享契约 DLL 的轻量可选 API，用 `Func/Action` 标准签名 |
| `optionalDependencies` + `shared: true` | 直接调用 `add_all` 等大型既有共享 API 程序集 |
| `ModEvents` / `ModContentRegistry` / `ModSaveApi` | 广播联动、内容消费、开放数据互通 |
| `ModMenuRegistry` | 纯 UI 菜单回调，不是业务服务 |

服务契约可以与 `optionalDependencies` 共存：提供方可以用 `shared:false`（普通隔离 MOD）注册服务实现，使用方只要引用 LAWN 的契约类型即可；因此无需把实现 MOD 改为 shared。

---

## 5. 自检

PC `LAWN.exe --mod-verify` 包含「引擎服务契约自检」，验证：

- Typed 服务注册、Owner 归属与调用；
- 多提供方优先级/版本择优；
- 最低版本不满足时不可用；
- 同 Owner 覆盖注册及更高版本胜出；
- 标准委托操作注册、调用、签名不匹配不可用；
- 非法参数被拒绝；
- `RemoveByOwner` 清理服务与操作后不可再查询。
