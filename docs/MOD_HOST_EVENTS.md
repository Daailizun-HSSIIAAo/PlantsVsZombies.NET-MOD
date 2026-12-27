# 宿主通用事件：Board 存档/读档与 Player Profile 生命周期

宿主在 `Lawn.Modding` 命名空间提供两组通用事件总线，DX / GL / Android 共用，全部按 `ModOwnedEvent` 记录订阅者 MOD Owner：卸载或热重载时自动退订，也可用 `RemoveHandlersByOwner(ownerId)` / `RemoveHandlersFromAssembly(assembly)` 清理；每个订阅者独立 `try/catch` 隔离，单个 MOD 异常不会影响其它 MOD 和原版流程。

## 1. Board 存档 / 读档：`ModSaveEvents`

| 事件 | 触发点 | 参数 |
|---|---|---|
| `BoardSaving` | `Board.SaveToFile` 序列化开始时（早于 MOD 数据段写入） | `Board`、`Level`、`Buffer` |
| `BoardSaved` | `Board.SaveToFile` 返回前（成功、失败、异常路径均触发） | 同上 + `Success`（失败时为 false） |
| `BoardLoading` | `Board.LoadFromFile` 入口（清空/读取任何字段之前） | `Board`、`Level`、`Buffer` |
| `BoardLoaded` | `Board.LoadFromFile` 完成 MOD 数据段 `ApplyLoaded`、实体 `LoadingComplete`、`nextId` 修复之后，早于 `ModLevelEventApi.LevelLoaded` | 同上 |

- 参数类型为 `ModBoardSaveEventArgs`（`Board` 为 `Lawn.Board` 内部实例的 `object` 引用，`Level` 为整数快照，`Buffer` 为 `Sexy.Buffer` 实例）。
- 需要在原版存档中写入额外派生状态时，可在 `BoardSaving` 中调用 `ModSaveApi.SetBoardData / SetEntityData` 同步进 Board KV / 实体 KV；读取时配合 `BoardLoaded` 或 `LevelLoaded` 重建。
- `Board.SaveToFile` 含 `try/catch`，`ModHooksGen` 会跳过对它的动态 Hook 注入；请优先使用上述宿主事件，而不是依赖对 `SaveToFile` 的静态/动态补丁。

```csharp
public static void OnModLoaded(ModInfo info)
{
    ModSaveEvents.BoardSaving += (s, e) => { /* 保存前同步状态到 ModSaveApi */ };
    ModSaveEvents.BoardSaved  += (s, e) => { /* 记录 e.Success / 清理由本次保存创建的临时状态 */ };
    ModSaveEvents.BoardLoaded += (s, e) => { /* 读档完成后重建派生态 */ };
}
```

## 2. Player Profile 生命周期：`ModProfileEvents`

参数类型为 `ModProfileEventArgs`：`Profile` / `OldProfile` 为原版 `PlayerInfo` 实例（`object`），`PlayerId` / `OldPlayerId` 为 `PlayerInfo.mId` 的十进制字符串，`Name` / `OldName` / `NewName` 为档案名（`Manager*` 事件这些字段为空），`Success` 表示操作是否成功，`ProfileCount` 为操作完成后的档案数量。

| 事件 | 触发点 | 说明 |
|---|---|---|
| `ProfileManagerLoaded` | `ProfileMgr.Load` 结束 | `Success`、`ProfileCount`；内部逐个档案 `LoadDetails` 还会触发 `ProfileLoaded` |
| `ProfileManagerSaved` | `ProfileMgr.Save` 结束 | `Success`、`ProfileCount`；内部逐个档案 `SaveDetails` 还会触发 `ProfileSaved` |
| `ProfileLoaded` | `PlayerInfo.LoadDetails` 结束 | `Profile`、`PlayerId`、`Name`、`Success` |
| `ProfileSaved` | `PlayerInfo.SaveDetails` 结束 | 同上 |
| `ProfileCreated` | `ProfileMgr.AddProfile` 创建新档案后 | `Profile`、`PlayerId`、`Name`、`ProfileCount` |
| `ProfileDeleting` | `PlayerInfo.DeleteUserFiles` 删除原版档案文件之前 | 适合清理该 `PlayerId` 对应的外部/模组数据 |
| `ProfileDeleted` | 原版档案文件删除尝试结束 | `Success` 表示所有原版文件是否成功删除 |
| `ProfileRemoved` | `ProfileMgr.DeleteProfile` 从档案表移除后 | `Profile`、`Success`（是否移除成功）、`ProfileCount` |
| `ProfileRenamed` | `ProfileMgr.RenameProfile` 成功后 | `Profile`、`OldName`、`NewName`、`PlayerId`、`ProfileCount` |
| `ActiveProfileChanged` | `LawnApp.mPlayerInfo` 切换后 | `OldProfile`、`Profile`、`OldPlayerId`、`PlayerId`、`OldName`、`Name`（`NewName` 同步为当前档案名） |

```csharp
public static void OnModLoaded(ModInfo info)
{
    ModProfileEvents.ProfileDeleting += (s, e) => { /* 按 e.PlayerId 删除模组侧档案文件 */ };
    ModProfileEvents.ActiveProfileChanged += (s, e) => { /* 刷新当前档案缓存 */ };
}
```

## 3. 清理与自检

- 事件订阅自动归属到当前加载/作用域的 MOD；卸载/热重载时由 `ModLoader.CleanupOwnerRuntime` 调用 `ModSaveEvents.RemoveHandlersByOwner` / `ModProfileEvents.RemoveHandlersByOwner`。
- 异常隔离计数：`ModSaveEvents.IsolatedExceptionCount`、`ModProfileEvents.IsolatedExceptionCount`。
- PC `LAWN.exe --mod-verify` 报告包含「宿主 Board/Profile 事件自检」，覆盖事件顺序、参数填充、Owner 退订与 Assembly 级清理。
