# 联机框架 API 与集成指南（Multiplayer Framework）

> 版本：`pvz-mp/1`（`ModMultiplayer.ProtocolId` / `MultiplayerProtocol.ProtocolId`）
> 定位：**宿主提供通用多人会话框架，联机方式与玩法由 MOD 定义**。宿主不内置 PvP / ZvZ 规则；联机框架默认关闭，不开启会话时单机、存档、800×480 行为完全不变。

## 1. 分层与边界

| 层 | 宿主提供 | MOD 提供 |
|---|---|---|
| 协议 | `MultiplayerProtocol` / `MultiplayerEnvelope` / `MultiplayerMessageTypes` / `MultiplayerRejectCodes`：JSON 信封 `{v,type,seq,body}`、4 字节大端长度帧、UTF-8/深度/大小上限、内容指纹 `MultiplayerContentStamp` | 命令 JSON 载荷（由模式校验） |
| 传输 | `IMultiplayerTransport` / `IMultiplayerConnection` / `IMultiplayerListener`；内置 `loopback`（单进程多会话）与 `tcp`（直连监听/连接） | 可注册自定义传输，Id 必须为 `<owner>:<name>`（如 `my_mod:relay`）；`loopback`/`tcp` 不可覆盖 |
| 同步模型 | `IMultiplayerSyncModel`；内置 `HostOrderedReplicated`（房主定序 + 未来 tick 广播 + 各端本地锁步模拟）与 `HostAuthoritative`（房主独占模拟 + 每 tick 权威快照，客户端仅应用快照/呈现） | 可注册自定义同步模型（Id `<owner>:<name>`）；模式须在 `SupportedSyncModels` 显式声明所用模型 |
| 会话 | `MultiplayerSession`：`Created → Lobby → Loading → Running ↔ Paused → Frozen(分歧) → Ended / Closed`、大厅/槽位/Ready/开始屏障、命令校验-排序-限流-确认/拒绝、固定 tick 时钟、状态哈希与分歧冻结、快照重同步、断线宽限与自动重连、比赛记录与离线回放 | — |
| 玩法 | `MultiplayerModeDefinition` + `MultiplayerModeCallbacks` + `MultiplayerModeContext`：模式注册/校验、共享状态容器（每玩家 KV、实体与阵营/敌我关系、确定性 RNG `MultiplayerRng`）、`EndMatch`、表现事件 `SendEvent` | 槽位/队伍/阵营、命令集合与规则、独立资源（阳光/脑子等）、胜负条件、回合/重赛、HUD 与卡组（用既有 `ModUIApi`/`ModDrawApi`/`ModBoardMenuApi`） |
| 持久化辅助 | `ModMultiplayer.CaptureBoardModState` / `RestoreBoardModState`：捕获/恢复棋盘子 MOD 运行态段（`ModState`/`ModRng`/`ModScheduler`/`ModSaveApi`） | 模式自定义快照 `CaptureState`/`RestoreState`/`ComputeStateHash` |

### 1.1 v1 决策（MP-01 / MP-10 ADR 摘要）

- **拓扑**：Loopback（同进程测试/演示）+ Listen Server（TCP 直连，房主兼任玩家）。
- **首个同步模型**：`HostOrderedReplicated`。要求模式声明确定性模拟（`RequiresDeterministicSimulation`）；适用于同构建、同平台、受信任局域网/朋友局。
- **共享棋盘范围**：v1 为单一共享对局状态（`MultiplayerMatchState`）+ 由模式自行驱动棋盘；不做分屏/多棋盘。
- **协议版本策略**：协议标识 `pvz-mp/1`；握手校验 协议版本 → 模式 ID → 模式版本 → 内容指纹（游戏版本 + MOD 集合顺序/版本/内容哈希 + 模式）；不匹配一律 `reject`，不进入加载。
- **`HostAuthoritative`（房主独占模拟，客户端仅快照）**：作为可选内置模型落地（MP-10）。房主执行 `OnCommand`/`OnTick` 并在每个 `tick_batch` 附带完整 `MultiplayerSnapshot`；客户端不执行命令/模拟回调，只应用快照（`ApplySnapshotObject` → `RestoreState`）并触发 `TickAdvanced`，仍可 `SubmitCommand` 由房主校验执行。模式需 `RequiresDeterministicSimulation=false`、`SupportedSyncModels` 含 `host_authoritative`、实现 `CaptureState/RestoreState/ComputeStateHash`。该模型适合非确定性或公网友好的房主权威玩法；成本是每 tick 全量快照（真实 Board 快照已放宽到 1MB 快照/2MB 帧上限），增量快照/压缩留待后续。**真实 Board 接入已作为 CoopDemo 的 `coop_board` 模式落地**：房主原生 Board 快照放在 `ModeState`，客户端真实 Board 冻结并镜像显示（见第 11 节与 `ADR_联机框架决策记录.md` §7）；PvP/ZvZ 仍以 `MultiplayerMatchState` + HUD 呈现。
- **非目标**：匹配服/大厅发现服、公网 NAT 穿透、反作弊沙箱、容器化/守护进程运维、宿主内玩法规格；无头主机/客户端与独立目录打包已提供（MP-21）。

## 2. 快速开始

### 2.1 注册模式（MOD 入口）

```csharp
using Lawn.Modding;

public static class MyMod
{
    public static void OnModLoaded(ModInfo info)
    {
        string err;
        if (!ModMultiplayer.TryRegisterMode(new MultiplayerModeDefinition
        {
            Id = "my_mod:duel",              // 必须 <owner>:<name>，owner 为 MOD id
            DisplayName = "决斗（示例）",
            Version = "1.0.0",
            MinPlayers = 2, MaxPlayers = 2,
            Slots = new[]
            {
                new MultiplayerSlotDefinition("p1", "red",  "plants_a", "玩家 A"),
                new MultiplayerSlotDefinition("p2", "blue", "plants_b", "玩家 B"),
                new MultiplayerSlotDefinition("spec", "", "", "观战者", true),
            },
            Commands = new[] { "add", "ping" },
        }, new MultiplayerModeCallbacks
        {
            OnSessionStart = ctx => { foreach (var p in ctx.Participants) if (!p.IsSpectator) ctx.GetPlayer(p.PlayerId).SetInt("score", 0); },
            OnTick = (ctx, tick) => { /* 固定 tick 的确定性规则 */ },
            ValidateCommand = (ctx, p, type, payload, out string reason) => { reason = null; return true; },
            OnCommand = (ctx, p, type, payload) => { /* 按全局顺序在指定 tick 执行 */ },
            CaptureState = ctx => "{}",
            RestoreState = (ctx, json) => { },
            ComputeStateHash = ctx => ctx.Tick.ToString(),
        }, out err)) throw new System.InvalidOperationException(err);
    }
}
```

- `ModMultiplayer.RegisterMode`（失败抛异常）/ `TryRegisterMode`（返回错误）；同 Owner 重注册覆盖，跨 Owner 抢占拒绝。
- 校验：`Id` 命名空间、`Min/MaxPlayers` 与槽位数量一致、槽位 Id 唯一、命令声明不重复等（`MultiplayerModeDefinition.Validate`）。
- 模式/传输/同步模型/会话均由 `ModLoader.CleanupOwnerRuntime` 在卸载/热重载时按 Owner 自动清理。

### 2.2 创建/加入会话并驱动

```csharp
var hostCfg = new MultiplayerSessionConfig {
    DisplayName = "房主", ModeId = "my_mod:duel",
    TransportId = "tcp", Port = 27015,      // 0 = 自动分配
    SessionSeed = 20260101, TickRate = 50, InputDelayTicks = 2, HashIntervalTicks = 10,
};
MultiplayerSession host = ModMultiplayer.StartHost(hostCfg, out string err);
// 客户端
var joinCfg = new MultiplayerSessionConfig {
    DisplayName = "挑战者", ModeId = "my_mod:duel",
    TransportId = "tcp", Address = "127.0.0.1", Port = 27015, AutoReconnect = true,
};
MultiplayerSession client = ModMultiplayer.Connect(joinCfg, out err);
```

**驱动**：会话是单线程轮询模型，MOD 需周期性调用 `session.Update(double dt)`（如每 20ms 一次，`dt` 为真实经过时间；`Update(0)` 只收发包不推进 tick）。不要跨线程并发调用同一会话。
常见流程：`Lobby` 内 `SetReady(true)`、房主 `CanStartMatch(out reason)` → `StartMatch(out reason)`；`Running` 中 `SubmitCommand(type, payloadJson, out err)`；`RequestPause/RequestResume`、`HostEndMatch(resultJson, reason)`、`Leave` / `Close`。

无头运行（MP-21，不创建窗口）：

```powershell
# 专用主机（默认 PreferredSlot=spec 占观战槽；两个客户端进 p1/p2）+ 两个自动客户端
pwsh -NoProfile -File tools\mp_headless.ps1 -Mode mp_pvp_demo:pvp_plants -Auto enemy:strike
pwsh -NoProfile -File tools\mp_headless.ps1 -Mode mp_zvz_demo:zvz_zombies -Auto enemy:rush
# 打包独立运行目录/zip
pwsh -NoProfile -File tools\package_headless_host.ps1
artifacts\headless-host\LAWN.exe --mp-headless-host --mode=mp_pvp_demo:pvp_plants --port=27015
```

> 合作模式 `mp_coop_demo:coop_board` 需要真实原版 Board（图形进程），不能走无头 `--mp-headless-*` / Loopback 示例探针；请用两个真实游戏进程按第 11 节“真实 Board 联机”步骤体验，或运行 `artifacts/board_probe_coop.py` 自动化双进程验证。

## 3. 协议与消息

- 帧：`4 字节大端长度 + JSON 负载`；`MultiplayerProtocol.EncodeFrame/ReadFrame`；单帧上限 `MaxPayloadBytes = 2MB`、快照上限 `MaxSnapshotBytes = 1MB`（为真实 Board 原生快照放大；普通命令仍受默认 2048 字节限制，会话可收紧到 8192），信封深度上限 `MaxJsonDepth = 24`。
- 信封：`{"v":1,"type":"...","seq":n,"body":{...}}`；`seq` 每链路单调递增，重复/过期序号被拒绝。
- `start_match` body 含 `syncModel`（房主实际同步模型）；客户端据此切换并校验模式支持。`HostOrderedReplicated` 的 `tick_batch{tick,cmds,hash?}` 按原规则；`HostAuthoritative` 的 `tick_batch` 额外携带 `snapshot`（完整权威快照，客户端不使用 `cmds` 本地重放）。
- 消息类型（`MultiplayerMessageTypes`）：`hello/hello_ack/reject/lobby_state/join_slot/ready/leave/start_match/client_loaded/start_running/command/command_accepted/command_rejected/tick_batch/pause/resume/request_resync/resync/resync_ack/event/match_ended/heartbeat/disconnect`。
- `hello` 字段：`protocol、gameVersion、modeId、modeVersion、name、preferredSlot、reconnectToken、stamp(modeId/modeVersion/modsDigest/gameVersion/protocol)`。握手校验失败返回 `reject` 并给出拒绝码与中文可读原因。
- 拒绝码（`MultiplayerRejectCodes` / `MultiplayerCommandRejectCode`）：`protocol_mismatch、mode_not_found、mode_version_mismatch、content_mismatch、invalid_reconnect、already_started、room_full、bad_request、protocol_error、stale_sequence、not_allowed、spectator、paused、session_not_running、payload_too_large、invalid_payload、rate_limited、queue_full、unknown_command` 等。
- `tick_batch{tick, cmds:[{g,p,type,payload}], hash?}`：房主把命令排到 `ScheduleTick(CurrentTick, InputDelayTicks)`（`HostOrderedReplicated` 为 `当前 tick + 输入延迟`，保底 `+1`），同一 tick 内按全局序号稳定排序；客户端要求 tick 严格 `CurrentTick+1`，重复忽略，跳号/哈希不符即进入 `Frozen` 并请求重同步。

## 4. 会话配置（`MultiplayerSessionConfig`）

| 字段 | 默认 | 说明 |
|---|---|---|
| `DisplayName` | `Player` | 大厅显示名（重名自动加后缀） |
| `ModeId` | — | 已注册模式 Id |
| `PreferredSlot` | 空 | 希望加入的槽位（空=自动分配第一个空闲非观战槽位） |
| `TransportId` | `loopback` | `loopback` / `tcp` / 自定义 |
| `Address` / `Port` / `Channel` | `127.0.0.1` / 0 / `default` | TCP 地址端口；Loopback 通道名 |
| `SyncModelId` | `HostOrderedReplicated` | 必须是模式声明支持的同步模型；可选 `host_authoritative`（客户端以房主 `start_match.syncModel` 为准） |
| `TickRate` / `InputDelayTicks` / `HashIntervalTicks` | 50 / 2 / 10 | 固定模拟频率、输入提前量、哈希校验间隔 |
| `SessionSeed` | 0 | 房主种子（0=开局随机生成） |
| `ReconnectGraceMs` / `PeerTimeoutMs` / `HeartbeatIntervalMs` | 15000 / 15000 / 1000 | 断线宽限、心跳超时、心跳间隔 |
| `MaxCommandPayloadBytes` / `CommandsPerSecond` / `MaxCommandsPerBatch` | 2048 / 30 / 64 | 安全限流（令牌桶 + 单批容量 + 单条载荷上限） |
| `ConnectTimeoutMs` / `AutoReconnect` | 5000 / false | 连接超时、客户端自动重连 |

## 5. 状态机、命令与反馈

- 状态：`Created → Lobby → Loading → Running → Paused → Ended → Closed`；分歧时 `Running → Frozen → (Resync) → Running`。`StateChanged`/`LobbyChanged`/`ParticipantChanged`/`TickAdvanced`/`CommandAccepted`/`CommandRejected`/`Diverged`/`Resynced`/`Ended`/`Disconnected`/`Closed`/`EphemeralEvent` 事件。
- 槽位管理：`SetReady(bool)`、`RequestSlot(slotId)`、`HostMoveParticipant(pid, slotId)`（房主可移动任意参与者含观战槽位）、`Participants`、`LocalParticipant`、`LocalPlayerId`。
- 命令提交：`SubmitCommand(type, payloadJson, out err)` 返回本地玩家序号；房主校验顺序：会话/参与者/状态 → 观战拒绝 → 模式是否声明命令 → 载荷字节上限 → JSON 深度/语法 → 序号递进 → 令牌桶限流 → 模式 `ValidateCommand` → 批次容量 → 分配全局序号并排入未来 tick。
- 房主的本地命令直接 `HostProcessCommand` 走同一校验链，反馈通过 `CommandAccepted/CommandRejected` 事件给出（`MultiplayerCommandFeedback{Accepted, Code, Reason, GlobalSeq, ScheduledTick}`）。
- 模式回调异常被逐消息/逐 tick 隔离（房主不崩溃，记录日志并继续推进）。

## 6. 模式上下文（`MultiplayerModeContext`）

- `Session`、`ModeId/ModeVersion`、`Tick`、`Seed`、`IsHost`、`LocalPlayer`、`Participants`。
- `Players`（`MultiplayerPlayerStateStore`）：每玩家独立 KV（`SetInt/GetInt/AddInt/TrySpend/SetString/GetString/Remove`），天然不串账；`TrySpend` 用于原子扣费。
- `Entities`（`MultiplayerEntityStore`）：`Spawn(owner, kind, x, y, hp, data, factionOverride, teamOverride)`、`Find`、`All`、`Remove/RemoveAll`；实体可 `Damage/Heal/Kill`；关系判定 `GetRelation/AreEnemies/CanTarget`，优先级：阵营对显式覆盖 → 队伍对显式覆盖 → 默认（同队伍友好、跨队伍敌对；无队伍按同阵营友好/异阵营敌对）。
- `Rng`（`MultiplayerRng`）：64 位确定性 PRNG（`NextUInt64/NextInt/NextFloat/NextBool/Chance/Shuffle`，`GetStateHex/RestoreStateHex` 可快照恢复）；模式模拟请只用它，避免 `Random.Shared/DateTime/Guid/Stopwatch`。
- `EndMatch(resultJson)`：模式自定义结果 JSON（如 `{"winner":"p1","reason":"base_destroyed"}`），房主在 tick/命令内调用最可靠；`SendEvent(type, payloadJson)`：仅房主调用有效，广播表现层事件，不参与模拟与哈希。
- **HostAuthoritative 模式差异**：仅房主执行 `OnCommand`/`OnTick`；客户端回调只执行 `OnSessionStart`、`RestoreState`（每 tick 快照应用）与结果/结束通知，`OnTick`/`OnCommand` 在客户端不触发；所有模拟状态须在 `CaptureState` 中可序列化。HUD/表现读取恢复后的 `MatchState`/展示状态即可。
- `CaptureState/RestoreState/ComputeStateHash`：返回规范化字符串（稳定字段顺序、排除渲染/音频/UI/时间）；用于快照重同步与周期哈希。

## 7. 快照、重同步与重连

- 周期哈希：房主每 `HashIntervalTicks` 在 `tick_batch` 附带哈希；客户端计算本地哈希不符或 tick 跳号 → `Frozen`、触发 `Diverged`、每 250ms 发 `request_resync`；房主回 `resync{snapshot}`（`MultiplayerSnapshot`：tick、种子、参与者、模式快照、可选棋盘 MOD 段），客户端 `ApplySnapshot` → 模式 `RestoreState` → 回 `resync_ack{tick,hash}` → `Running` 并触发 `Resynced`。快照可接 `TestSnapshotHook`/防篡改校验。
- 断线：房主保留槽位至 `ReconnectGraceMs`（期间 `Connected=false, Active=true`），超时移除并广播；客户端 `AutoReconnect=true` 时进入 `Disconnected` 并以 `reconnectToken` 重连，`hello_ack{resumed:true}` 后由房主发快照恢复；`Loading` 期间重连回 `already_started`，对局结束回 `match_ended`。
- `MultiplayerSession.ExportSnapshotJson()` 可导出快照 JSON；`ReplayRecord(record, out report)` 用当前模式回调离线重放比赛记录并校对逐 tick 哈希与最终结果。

## 8. 比赛记录与回放

`MultiplayerMatchRecord` 记录协议/游戏版本、模式 ID/版本、MOD 集合内容哈希、同步模型、种子、参与者/槽位、按 tick 排序的命令、结果、每哈希间隔的状态哈希时间线；`MultiplayerMatchReplay` 输出 `MultiplayerReplayReport{Success, Error, FirstMismatchTick, ExpectedFinalHash, ActualFinalHash, ReplayedTicks, CommandCount, ComputedResultJson, ExpectedResultJson}`。会话在 `MatchRecord` 属性暴露当前/终局记录。

## 9. 安全与限流

- 所有客户端输入只作为意图：房主校验参与者/槽位/权限/命令声明/载荷大小/JSON 合法/序号/令牌桶/模式规则；拒绝不会污染状态或使房主崩溃。
- 帧与 JSON 上限、每参与者 512 条反馈历史、批次容量上限（超限 `queue_full`）、单批载荷 64KB 上限。
- MOD 是受信任本地代码（无沙箱）；传输加密/TLS/中继留作传输扩展；公网竞技方向为后续 `HostAuthoritative` + 可信 MOD 包。

## 10. 自检与探针

- `LAWN.exe --mod-verify` 的 **联机自检**（`ModMultiplayerSelfTest`，DX/GL 两后端均运行，**255 passed / 0 failed**）覆盖：信封/帧/内容指纹、对局状态/阵营关系/确定性 RNG、`HostOrderedReplicated` 与 `HostAuthoritative` 同步模型及注册表命名空间、原始 Loopback 连接的线级握手拒绝、完整 Loopback 对局（大厅/槽位/开局/命令接受与拒绝/限流/暂停/哈希/分歧冻结与重同步/快照防篡改/回放/断线自动重连/宽限过期/结束）、**HostAuthoritative 房主独占 OnTick/OnCommand + 客户端只应用快照 + 同步模型协商 + 回放**、观战者只读、模式异常隔离、TCP 传输（原始帧 + 端点会话）、棋盘 MOD 段快照往返、Owner 清理（监听器/模式/同步模型/会话）。
- `tools/mp_probe.ps1`：双进程 TCP 探针（两个独立 `LAWN.exe --mp-probe host|join` 进程完成握手→开局→命令→tick→哈希一致→模式结束，并比对 `FINAL_HASH/RESULT/SEED`）；同时运行 `--mp-probe examples` 用宿主框架驱动官方 HUD 示例模式（PvP / ZvZ，Loopback）直到模式自身判出胜负并验证回放。产物写入 `artifacts/mp_probe_*.txt`、`artifacts/mp_examples.txt`。
- **真实 Board 联机双进程 GUI 探针**：`artifacts/board_probe_coop.py` 启动两个 DX 游戏进程，真实进入冒险 1-1、建房/加入、房主开始后验证真实 Board 快照同步、房主原生种植、客户端语义 `plant`/`shovel`/`collect` 与画面一致；证据见 `artifacts/boardtest/` 与 `mp_coop_board.log`。
- **无头三进程（MP-21）**：`tools/mp_headless.ps1` 启动 1 个 `--mp-headless-host`（默认占观战槽的专用主机）+ 2 个 `--mp-headless-client`，自动 Ready/开局并按 `--auto=enemy:strike|enemy:rush|cell:deploy|ping|none` 提交命令，比对三端 `FINAL_HASH/RESULT/SEED/FINAL_TICK`、退出码、分歧/拒绝计数；产物 `artifacts/mp_headless_*.txt`。`tools/package_headless_host.ps1` 生成独立可运行目录 `artifacts/headless-host/` 与 `headless-host.zip`（不含窗口资源，按需带示例 MOD）。

## 11. 官方示例 MOD

| MOD | 模式 Id | 说明 |
|---|---|---|
| `Mods/Official/Multiplayer/PvpDemo`（`mp_pvp_demo`） | `mp_pvp_demo:pvp_plants` | 植物对植物 PvP：p1 红队 / p2 蓝队 / 观战；命令 `deploy`（50 阳光放植物）/ `strike`（25 阳光打对手基地 15 并摧毁其最小 Id 存活植物）/ `ping`；每 20 tick +25 阳光（上限 300）；基地 100，归零判负；3000 tick 超时比基地耐久。主菜单 MOD 菜单提供创建/加入/离开（TCP 27015）。 |
| `Mods/Official/Multiplayer/ZvzDemo`（`mp_zvz_demo`） | `mp_zvz_demo:zvz_zombies` | 僵尸对僵尸 ZvZ：玩家默认即僵尸阵营；命令 `spawn`（40 脑子召唤 30 血僵尸）/ `rush`（60 脑子，伤害 = 10 + 己方存活僵尸数×3）/ `ping`；每 20 tick +8 脑子（上限 400）；墓碑 120，归零判负；TCP 27016。 |
| `Mods/Official/Multiplayer/CoopDemo`（`mp_coop_demo`） | `mp_coop_demo:coop_board` | **真实 Board 合作**：2–4 名玩家共同操作同一局真实 PvZ 关卡（p1–p4 + 观战）。房主运行原版 Board；`HostAuthoritative` 每 tick 附带原生 Board 存档快照（`ModeState` Base64，当前实测约 56–59KB 原生/74–79KB Base64）。客户端真实 Board 冻结并由快照驱动显示；点击真实卡槽/草坪/金币转换为语义命令 `plant {bank,seed,row,col}` / `shovel {row,col}` / `collect {i,type,x,y}`，房主校验后应用到真实 Board。TCP 27017。 |

**真实 Board 联机操作步骤（CoopDemo）**：

1. 所有玩家启动游戏并进入同一真实关卡（例如冒险 1-1：完成开场对话并选择 10 张种子卡，点击“开始”进入草坪）。
2. 房主在「MOD 菜单 → 植物防御（Coop）→ 联机合作：创建房间」建房；其他玩家在同一页面点击“加入房间”。大厅会自动 Ready。
3. 等所有人都进入关卡后，房主点击「开始对局」。客户端真实 Board 会被房主初始快照接管；客户端原生点击被拦截，种植/铲除/收阳光会作为语义命令发给房主，由房主应用到真实 Board 后再由快照同步回来。
4. 关卡胜利/失败由房主真实 Board 判定并广播结束；也可由房主在「植物防御（Coop）→ 下一页 → 联机合作：房主结束当前对局」提前结束。结束后客户端停在最终真实棋盘画面，可在 MOD 菜单点“离开”。

PvP / ZvZ 仍保留原棋盘内 **HUD**（`ModEvents.SubscribeUIDraw` + `ModDrawApi`，纯表现、可菜单开关）：本地/远端玩家卡、资源/基地、行动费用、简化战场实体标记、Ready/暂停/观战/结果面板；HUD 右上角提供 **× 关闭按钮**，关闭后可在 MOD 菜单重新开启。PvP/ZvZ 双开两个游戏进程即可体验，或运行 `tools/mp_headless.ps1` 无窗口三进程验证。真实 Board Coop 不再使用 HUD 小游戏，客户端看到的就是原版关卡画面。

## 12. 已知限制（v1）

- 示例 MOD 已提供棋盘内 HUD/卡组费用/远端信息/结果面板（通过 `ModEvents.SubscribeUIDraw` + `ModDrawApi`，可菜单开关）；宿主不定义具体 HUD 布局（MP-15）。
- 真实 Board Coop（`coop_board`）当前为 **MVP**：房主权威 + 全量原生 Board 快照，不是确定性锁步；客户端只渲染房主快照，本地指针/选卡高亮仅为本地表现。不支持断线重连、中途加入、观战者语义操作；暂不覆盖玉米加农炮/锤子/手套等特殊工具，使用前请所有玩家进入同一普通关卡。平台依赖真实 Board 与图形进程（桌面 DX/GL）。
- 真实 Board 快照当前为每约 25ms 抓取、会话 20Hz 下发，原生约 56–59KB/帧（Base64 约 74–79KB）；随实体增多会增长，已放宽到 1MB 快照 / 2MB 帧上限，未做增量或压缩。快照抓取时会抑制排行榜/MOD 存档钩子；客户端载入时跳过 MOD 读档钩子，以免污染 MOD 状态。
- PvP / ZvZ 示例仍不使用真实 `Board` 实体（仅在对局状态内生成抽象实体，配合 HUD 演示）。
- `HostAuthoritative` 每 tick 全量快照，未做增量/压缩；真实 Board 联机目前通过 `ModeState` 承载原生 Board 存档，不保证对 MOD 自定义棋盘/特殊工具完全兼容。
- 无头主机为桌面命令行与打包目录（MP-21），不含容器化/守护进程/移动端联机 UI。
