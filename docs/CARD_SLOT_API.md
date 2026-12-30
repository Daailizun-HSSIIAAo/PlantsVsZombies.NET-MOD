# 卡槽栏只读查询 API（ModSeedBankApi）

`Lawn.Modding.ModSeedBankApi` 提供关卡内卡槽栏（原版 `SeedBank` / `SeedPacket`）的完整只读查询。所有方法返回独立数组/值视图、无副作用，不会拿卡、改冷却或推进游戏。

`theBoard` 参数可传任意棋盘对象；传 `null` 时使用当前棋盘。无效棋盘、没有卡槽栏（如无卡槽挑战）安全返回 `IsValid=false`、0、空数组或 `-1`。

## 快速开始

```csharp
using Lawn.Modding;

ModSeedBankInfo bank = ModSeedBankApi.GetBank(board); // board 可省略=当前棋盘
if (bank.IsValid)
{
    Console.WriteLine($"卡槽 {bank.SlotCount} 个（容量 {bank.Capacity}），第 {bank.PageIndex + 1}/{bank.PageCount} 页");
    foreach (ModCardSlotInfo slot in bank.Slots) // 含空槽，按稳定 Index
    {
        if (slot.IsEmpty) continue;
        Console.WriteLine($"[{slot.Index}] {slot.DisplayName} seed={slot.SeedType} " +
            $"ready={slot.IsReady} cooling={slot.IsCoolingDown} remain={slot.CooldownTicksRemaining} " +
            $"selected={slot.IsSelected} visible={slot.IsVisible}");
    }
    ModCardSlotInfo held = bank.SelectedSlot;
    if (held.IsValid) Console.WriteLine("当前手持：" + held.DisplayName);
}
```

## 静态方法

| 方法 | 说明 |
|---|---|
| `GetBank(object board = null)` | 返回 `ModSeedBankInfo` 整体快照 |
| `GetSlotCount(object board = null)` | 当前有效卡槽数（`mNumPackets`） |
| `GetSlots(object board = null, bool includeEmpty = true)` | 全部槽位；默认包含空槽以保持 `Index == 槽位下标`；`false` 只返回非空卡 |
| `GetVisibleSlots(object board = null)` | 当前页可见的非空卡槽（按 Index 升序） |
| `GetSlot(object board, int index)` | 单个槽位；越界返回无效槽（`IsValid=false`） |
| `TryGetSlot(object board, int index, out ModCardSlotInfo slot)` | 单槽安全查找，`IsValid` 为真返回 true |
| `GetSelectedSlotIndex(object board = null)` | 当前鼠标从卡槽拿起的槽位下标，否则 `-1` |
| `GetSelectedSlot(object board = null)` | 当前手持卡槽视图 |
| `FindSlotIndex(object board, int seedType, bool matchImitaterTarget = true)` | 首个匹配种子；默认模仿者按目标植物计 |
| `FindSlots(object board, int seedType, bool matchImitaterTarget = true)` | 全部匹配卡槽 |
| `FindSlotIndexByContentId(object board, string contentId)` | 按自定义植物的命名空间 Id 查找（模仿者目标也计入，大小写不敏感） |
| `FindSlotByContentId(object board, string contentId)` | 同上，返回槽位视图 |

## `ModSeedBankInfo`

- `IsValid`：棋盘存在且存在 `SeedBank`。
- `Board` / `SeedBank`：原对象引用（仅高级用途；跨程序集为 `object`）。
- `SlotCount` 当前有效槽数，`Capacity` 槽位数组容量（含未使用预留空槽）。
- `PageIndex`（0 基）、`PageCount`、`PageSize`、`PageStartIndex`（含）、`PageEndIndex`（不含）、`HasPreviousPage`、`HasNextPage`。
- `IsConveyorBelt` 是否传送带卡槽；`IsSlotMachine` 是否老虎机。
- `SelectedSlotIndex` / `SelectedSlot`。
- `Slots` 全部槽位快照；`VisibleSlots` 当前页可见非空卡槽；`GetSlot(index)`。

## `ModCardSlotInfo`

身份与内容：

- `IsValid`：槽位下标处于有效卡槽范围；**空槽也是 Valid**，请用 `IsEmpty` 判断是否有卡。
- `Index`：卡槽栏稳定下标（0 基；无效为 `-1`）。
- `Packet` / `Board`：原对象引用（高级用途）。
- `IsEmpty`：空槽或无效槽。
- `SeedType` / `SeedTypeName`：卡面原始种子类型（模仿者为 `SEED_IMITATER`；空槽 `-1`）。
- `ImitaterType`：模仿者的目标种子；非模仿者 `-1`。
- `IsImitater`、`EffectiveSeedType`：实际代表的种子（模仿者解析为目标植物）。
- `ContentId`：有效植物若为 MOD 自定义植物，返回注册的命名空间 Id；原版为 `null`。
- `DisplayName`：自定义植物返回注册 `Name`；原版返回有效种子枚举名；空槽 `null`。
- `EntryFormIndex` / `EffectiveEntryFormIndex` / `DisplayFormNumber`：卡槽配置的入场形态、实际生效形态、卡面显示序号（多形态系统）。

冷却与可得性：

- `IsActive`：原版 `mActive`（被鼠标拿起时会暂时为 false）。
- `IsRefreshing`：原版 `mRefreshing`。
- `IsCoolingDown`：正常冷却中（未激活、未被选中、非老虎机滚动，且处于刷新状态或 refreshTime>0）。**被当前鼠标持有的卡不算冷却**。
- `CooldownTicksRemaining`：冷却剩余 tick（未刷新时为 0）；`RefreshCounter` / `RefreshTime` 为原始计数。
- `IsReady`：槽位自身已就绪（激活且不在刷新/滚动）；不检查当前阳光与种植前置。
- `CanPickUp`：调用原版只读 `SeedPacket.CanPickUp()`，综合当前暂停/场景/阳光/种植前置条件；安全异常时返回 false。
- `IsSelected`：是否正被鼠标从该槽拿起。
- `IsOnCurrentPage`：是否位于当前分页；`IsVisible`：当前页且非空（实际显示在卡槽栏上）。
- `TimesUsed`、`OffsetY`（传送带入场上滑）、`SlotMachineCountDown`、`X` / `Y` / `Width` / `Height`（卡槽当前逻辑坐标与尺寸）。
- `IsOnConveyorBelt`：所属卡槽栏是否传送带。

## 典型用途

- MOD UI/HUD 显示当前卡槽、冷却条、当前页与手持卡。
- 判断某个种子/自定义植物是否已在卡槽以及具体位置，避免重复添加或选择错误形态。
- 检查冷却结束、阳光是否足够（`CanPickUp`）来触发提示或自动化操作。
- 读取多形态卡槽当前生效入场形态与自定义内容 Id。

本 API 只读；调整额外槽位仍使用 `ModLayoutConfig.ExtraSeedSlots` / `ModContentRegistry.ResizeSeedBankForLayout`，卡槽增删与存档仍由原版及既有内容系统管理。
