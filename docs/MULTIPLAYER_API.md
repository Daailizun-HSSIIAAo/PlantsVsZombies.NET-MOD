# 联机框架 API 与集成指南（Multiplayer Framework）

> 版本：`pvz-mp/1`（`ModMultiplayer.ProtocolId` / `MultiplayerProtocol.ProtocolId`）
> 定位：**宿主提供通用多人会话框架，联机方式与玩法由 MOD 定义**。宿主不内置 PvP / ZvZ 规则；联机框架默认关闭，不开启会话时单机、存档、800×480 行为完全不变。

## 1. 分层与边界

| 层 | 宿主提供 | MOD 提供 |
|---|---|---|
| 协议 | `MultiplayerProtocol` / `MultiplayerEnvelope` / `MultiplayerMessageTypes` / `MultiplayerRejectCodes`：JSON 信封 `{v,type,seq,body}`、4 字节大端长度帧、UTF-8/深度/大小上限、内容指纹 `MultiplayerContentStamp` | 命令 JSON 载荷（由模式校验） |
| 传输 | `IMultiplayerTransport` / `IMultiplayerConnection` / `IMultiplayerListener`；内置 `loopback`（单进程多会话）与 `tcp`（直连监听/连接） | 可注册自定义传输，Id 必须为 `<owner>:<name>`（如 `my_mod:relay`）；`loopback`/`tcp` 不可覆盖 |
| 同步模型 | `IMultiplayerSyncModel`；内置 `HostOrderedReplicated`（房主定序 + 未来 tick 广播 + 各端本地锁步模拟）、`HostAuthoritative`（房主独占模拟 + 每 tick 权威快照，客户端仅应用快照/呈现）与 `BoardLockstep`（棋盘确定性锁步：开局/重连/中途加入/失配时快照同步，之后各端本地按同一命令流与随机种子推进真实 Board，不逐 tick 下发快照） | 可注册自定义同步模型（Id `<owner>:<name>`）；模式须在 `SupportedSyncModels` 显式声明所用模型 |
| 会话 | `MultiplayerSession`：`Created → Lobby → Loading → Running ↔ Paused → Frozen(分歧) → Ended / Closed`、大厅/槽位/Ready/开始屏障、命令校验-排序-限流-确认/拒绝、固定 tick 时钟、状态哈希与分歧冻结、快照重同步、断线宽限与自动重连、比赛记录与离线回放 | — |
| 玩法 | `MultiplayerModeDefinition` + `MultiplayerModeCallbacks` + `MultiplayerModeContext`：模式注册/校验、共享状态容器（每玩家 KV、实体与阵营/敌我关系、确定性 RNG `MultiplayerRng`）、`EndMatch`、表现事件 `SendEvent` | 槽位/队伍/阵营、命令集合与规则、独立资源（阳光/脑子等）、胜负条件、回合/重赛、HUD 与卡组（用既有 `ModUIApi`/`ModDrawApi`/`ModBoardMenuApi`） |
| 持久化辅助 | `ModMultiplayer.CaptureBoardModState` / `RestoreBoardModState`：捕获/恢复棋盘子 MOD 运行态段（`ModState`/`ModRng`/`ModScheduler`/`ModSaveApi`） | 模式自定义快照 `CaptureState`/`RestoreState`/`ComputeStateHash` |
| 发现与表现 | `MultiplayerLanDiscovery` + `MultiplayerLanBeacon`（房主广播）/ `MultiplayerLanBrowser`（客户端监听房间列表）：UDP 广播房间发现，不依赖会话；`MultiplayerSession.SendPresence` / `PresenceReceived`：指针/手持卡等表现层通道（不参与模拟与哈希）；`CommandResult` 事件：房主回执命令在模式/棋盘层是否真正生效 | 信标载荷 JSON（模式/名称/端口/人数等）、局域网房间列表 UI 与加入流程、presence 载荷与绘制 |

### 1.1 v1 决策（MP-01 / MP-10 ADR 摘要）

- **拓扑**：Loopback（同进程测试/演示）+ Listen Server（TCP 直连，房主兼任玩家）。
- **首个同步模型**：`HostOrderedReplicated`。要求模式声明确定性模拟（`RequiresDeterministicSimulation`）；适用于同构建、同平台、受信任局域网/朋友局。
- **共享棋盘范围**：v1 为单一共享对局状态（`MultiplayerMatchState`）+ 由模式自行驱动棋盘；不做分屏/多棋盘。
- **协议版本策略**：协议标识 `pvz-mp/1`；握手校验 协议版本 → 模式 ID → 模式版本 → 内容指纹（游戏版本 + MOD 集合顺序/版本/内容哈希 + 模式）；不匹配一律 `reject`，不进入加载。
- **`HostAuthoritative`（房主独占模拟，客户端仅快照）**：作为可选内置模型落地（MP-10）。房主执行 `OnCommand`/`OnTick` 并在每个 `tick_batch` 附带完整 `MultiplayerSnapshot`；客户端不执行命令/模拟回调，只应用快照（`ApplySnapshotObject` → `RestoreState`）并触发 `TickAdvanced`，仍可 `SubmitCommand` 由房主校验执行。模式需 `RequiresDeterministicSimulation=false`、`SupportedSyncModels` 含 `host_authoritative`、实现 `CaptureState/RestoreState/ComputeStateHash`。该模型适合非确定性或公网友好的房主权威玩法；成本是每 tick 全量快照（真实 Board 快照已放宽到 1MB 快照/2MB 帧上限，CoopDemo 的原生 Board 快照进一步用 `ModBoardCoopRuntime.EncodeSnapshotBytes` 做 Deflate 压缩 `b2z:`），增量快照留待后续。**真实 Board 接入已作为 CoopDemo 的 `coop_board` 模式落地**：房主原生 Board 快照放在 `ModeState`，客户端真实 Board 冻结并镜像显示（见第 11 节与 `ADR_联机框架决策记录.md` §7）；PvP/ZvZ 仍以 `MultiplayerMatchState` + HUD 呈现。
- **`BoardLockstep`（棋盘确定性锁步，参考 pvz95-coop 后的主推方案）**：内置第三个同步模型（`MultiplayerSyncModels.BoardLockstep = "board_lockstep"`），实现 `IMultiplayerStartSnapshotModel`（`RequiresStartSnapshot=true`）。开局时房主把 tick 0 的初始状态经 `resync` 通道推给所有客户端；之后**不随 tick 下发快照**，各端按房主定序的同一命令流、在相同 tick 用同一随机种子本地执行 `OnCommand`/`OnTick` 并推进模拟，周期比对状态哈希，不一致才冻结并请求快照重同步。全量快照只用于：开局初始状态、断线重连、中途加入（`AllowMidGameJoin=true` 时从空闲玩家槽位加入，房主发当前快照作为初始状态）、分歧重同步。真实 Board 的确定性基础：`RandomNumbers` 改为 SplitMix64 并支持 `Seed(long)`/`CaptureState`/`RestoreState`，呈现层（粒子/过场/UI 音效/光标等）改用独立呈现随机流不干扰逻辑流；`ModBoardCoopRuntime` 提供 `EnableLockstep/IsLockstep/StepLockstep/EnableInputCapture`、快照载荷头携带逻辑随机流状态（v1 `PVZL` 头 + 原生 Board 存档；锁步会话使用 v2 全状态载荷 = 原生 Board 存档 + MOD 存档段 + 随机流状态，`CaptureFullSnapshot`/`ApplySnapshot`）、`ComputeBoardStateHash` 仅投影模拟相关字段（阳光/波次/卡槽/植物/僵尸/子弹/金币/网格物/小推车 + 逻辑随机流状态）。CoopDemo 的 `mp_coop_demo:coop_board_lockstep` 即使用该模型。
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

> 合作模式 `mp_coop_demo:coop_board`（房主权威）与 `mp_coop_demo:coop_board_lockstep`（棋盘锁步）需要真实原版 Board（图形进程），不能走无头 `--mp-headless-*` / Loopback 示例探针；请用两个真实游戏进程按第 11 节“真实 Board 联机”步骤体验，或运行 `artifacts/board_probe_coop.py` 自动化双进程验证。锁步模型本身可在 Loopback 上由 `ModMultiplayerSelfTest.RunLockstepFlow` 做确定性/分歧/中途加入自检。

## 3. 协议与消息

- 帧：`4 字节大端长度 + JSON 负载`；`MultiplayerProtocol.EncodeFrame/ReadFrame`；单帧上限 `MaxPayloadBytes = 2MB`、快照上限 `MaxSnapshotBytes = 1MB`（为真实 Board 原生快照放大；普通命令仍受默认 2048 字节限制，会话可收紧到 8192），信封深度上限 `MaxJsonDepth = 24`。
- 信封：`{"v":1,"type":"...","seq":n,"body":{...}}`；`seq` 每链路单调递增，重复/过期序号被拒绝。
- `start_match` body 含 `syncModel`（房主实际同步模型）；客户端据此切换并校验模式支持。`HostOrderedReplicated` 的 `tick_batch{tick,cmds,hash?}` 按原规则；`HostAuthoritative` 的 `tick_batch` 额外携带 `snapshot`（完整权威快照，客户端不使用 `cmds` 本地重放）；`BoardLockstep` 的 `tick_batch` 与 `HostOrderedReplicated` 同格式（只有 `tick/cmds/hash?`，**不携带快照**），初始状态在 `start_running` 之后由房主经 `resync` 推送。
- 消息类型（`MultiplayerMessageTypes`）：`hello/hello_ack/reject/lobby_state/join_slot/ready/leave/start_match/client_loaded/start_running/command/command_accepted/command_rejected/command_result/tick_batch/pause/resume/request_resync/resync/resync_ack/event/match_ended/presence/heartbeat/disconnect`。
- `command_result{g,p,type,tick,accepted,code?,reason?}`：房主经 `ReportCommandResult(globalSeq, accepted, reason)` 发出的“已接受命令在模式/棋盘层的执行结果”回执（`g` 为全局命令序号、`p` 为提交者、`tick` 为计划执行 tick）；`accepted=false` 时携带 `code:"mode_rejected"` 与原因（≤200 字符）。接受类回执（`accepted=true`）不带 `code`，可用于清除客户端“待生效”提示。仅房主可发；未知全局序号或非房主返回 `false`。
- `presence{p,payload}`：表现层存在感（指针坐标、手持卡槽/铲子等），不参与模拟与哈希。载荷必须是 JSON 对象且 ≤512 字节；房主原样中继给其他已认证客户端（不回显给自己），客户端发往房主再转发；仅在 `Running`/`Paused` 状态转发与接收；不合法载荷被静默丢弃。
- `hello` 字段：`protocol、gameVersion、modeId、modeVersion、name、preferredSlot、reconnectToken、stamp(modeId/modeVersion/modsDigest/gameVersion/protocol)`。握手校验失败返回 `reject` 并给出拒绝码与中文可读原因。
- 拒绝码（`MultiplayerRejectCodes` / `MultiplayerCommandRejectCode`）：`protocol_mismatch、mode_not_found、mode_version_mismatch、content_mismatch、invalid_reconnect、already_started、room_full、bad_request、protocol_error、stale_sequence、not_allowed、spectator、paused、session_not_running、payload_too_large、invalid_payload、rate_limited、queue_full、unknown_command、mode_rejected` 等。（`mode_rejected` 仅出现在 `command_result` 中，表示命令已通过会话校验并排程，但模式/棋盘层应用失败。）
- `tick_batch{tick, cmds:[{g,p,type,payload}], hash?}`：房主把命令排到 `ScheduleTick(CurrentTick, InputDelayTicks)`（`HostOrderedReplicated` 为 `当前 tick + 输入延迟`，保底 `+1`），同一 tick 内按全局序号稳定排序；客户端要求 tick 严格 `CurrentTick+1`，重复忽略，跳号/哈希不符即进入 `Frozen` 并请求重同步。

## 4. 会话配置（`MultiplayerSessionConfig`）

| 字段 | 默认 | 说明 |
|---|---|---|
| `DisplayName` | `Player` | 大厅显示名（重名自动加后缀） |
| `ModeId` | — | 已注册模式 Id |
| `PreferredSlot` | 空 | 希望加入的槽位（空=自动分配第一个空闲非观战槽位） |
| `TransportId` | `loopback` | `loopback` / `tcp` / 自定义 |
| `Address` / `Port` / `Channel` | `127.0.0.1` / 0 / `default` | TCP 地址端口；Loopback 通道名 |
| `SyncModelId` | `HostOrderedReplicated` | 必须是模式声明支持的同步模型；可选 `host_authoritative`、`board_lockstep`（客户端以房主 `start_match.syncModel` 为准） |
| `TickRate` / `InputDelayTicks` / `HashIntervalTicks` | 50 / 2 / 10 | 固定模拟频率、输入提前量、哈希校验间隔 |
| `SessionSeed` | 0 | 房主种子（0=开局随机生成） |
| `ReconnectGraceMs` / `PeerTimeoutMs` / `HeartbeatIntervalMs` | 15000 / 15000 / 1000 | 断线宽限、心跳超时、心跳间隔 |
| `MaxCommandPayloadBytes` / `CommandsPerSecond` / `MaxCommandsPerBatch` | 2048 / 30 / 64 | 安全限流（令牌桶 + 单批容量 + 单条载荷上限） |
| `ConnectTimeoutMs` / `AutoReconnect` | 5000 / false | 连接超时、客户端自动重连 |
| `AllowMidGameJoin` | false | 对局进行中（Running/Paused/Frozen）允许新玩家从空闲玩家槽位中途加入，房主以 `resync` 推送当前状态作为初始快照；观战槽位与已占用槽位仍拒绝 |

## 5. 状态机、命令与反馈

- 状态：`Created → Lobby → Loading → Running → Paused → Ended → Closed`；分歧时 `Running → Frozen → (Resync) → Running`。`StateChanged`/`LobbyChanged`/`ParticipantChanged`/`TickAdvanced`/`CommandAccepted`/`CommandRejected`/`CommandResult`/`PresenceReceived`/`Diverged`/`Resynced`/`Ended`/`Disconnected`/`Closed`/`EphemeralEvent` 事件。
- 槽位管理：`SetReady(bool)`、`RequestSlot(slotId)`、`HostMoveParticipant(pid, slotId)`（房主可移动任意参与者含观战槽位）、`Participants`、`LocalParticipant`、`LocalPlayerId`。
- 命令提交：`SubmitCommand(type, payloadJson, out err)` 返回本地玩家序号；房主校验顺序：会话/参与者/状态 → 观战拒绝 → 模式是否声明命令 → 载荷字节上限 → JSON 深度/语法 → 序号递进 → 令牌桶限流 → 模式 `ValidateCommand` → 批次容量 → 分配全局序号并排入未来 tick。
- 房主的本地命令直接 `HostProcessCommand` 走同一校验链，反馈通过 `CommandAccepted/CommandRejected` 事件给出（`MultiplayerCommandFeedback{Accepted, Code, Reason, GlobalSeq, ScheduledTick}`）。
- **命令结果回执（`command_result`）**：会话接受命令只代表通过校验并排入 tick；模式在 `OnCommand` 中真正应用（如棋盘层种植失败）后，房主用 `ctx.CurrentCommandGlobalSeq` 取全局序号并调用 `ctx.ReportCommandResult(seq, accepted, reason)`（或 `session.ReportCommandResult(...)`）。房主向所有端广播 `command_result` 并触发本地 `CommandResult` 事件；客户端在 `CommandResult` 事件收到 `MultiplayerCommandFeedback{ParticipantId, GlobalSeq, ScheduledTick, TypeId, Accepted, Code, Reason}`。失败固定 `Code = MultiplayerCommandRejectCode.ModeRejected`（wire `mode_rejected`）；未知全局序号、非房主或会话未进入 Running/Paused 之前调用返回 `false`。
- **存在感通道（`presence`）**：`session.SendPresence(json)` 发送 JSON 对象（≤512 字节，`Running`/`Paused` 有效）的表现层状态；其他端通过 `PresenceReceived(session, participantId, payloadJson)` 收到，**不回显给发送者自己**。用于远端指针、手持卡/铲子等，不参与模拟、回放与哈希；超长/非 JSON 对象/非运行态返回 `false`。
- 模式回调异常被逐消息/逐 tick 隔离（房主不崩溃，记录日志并继续推进）。

## 6. 模式上下文（`MultiplayerModeContext`）

- `Session`、`ModeId/ModeVersion`、`Tick`、`Seed`、`IsHost`、`LocalPlayer`、`Participants`。
- `Players`（`MultiplayerPlayerStateStore`）：每玩家独立 KV（`SetInt/GetInt/AddInt/TrySpend/SetString/GetString/Remove`），天然不串账；`TrySpend` 用于原子扣费。
- `Entities`（`MultiplayerEntityStore`）：`Spawn(owner, kind, x, y, hp, data, factionOverride, teamOverride)`、`Find`、`All`、`Remove/RemoveAll`；实体可 `Damage/Heal/Kill`；关系判定 `GetRelation/AreEnemies/CanTarget`，优先级：阵营对显式覆盖 → 队伍对显式覆盖 → 默认（同队伍友好、跨队伍敌对；无队伍按同阵营友好/异阵营敌对）。
- `Rng`（`MultiplayerRng`）：64 位确定性 PRNG（`NextUInt64/NextInt/NextFloat/NextBool/Chance/Shuffle`，`GetStateHex/RestoreStateHex` 可快照恢复）；模式模拟请只用它，避免 `Random.Shared/DateTime/Guid/Stopwatch`。
- `EndMatch(resultJson)`：模式自定义结果 JSON（如 `{"winner":"p1","reason":"base_destroyed"}`），房主在 tick/命令内调用最可靠；`SendEvent(type, payloadJson)`：仅房主调用有效，广播表现层事件，不参与模拟与哈希。
- **HostAuthoritative 模式差异**：仅房主执行 `OnCommand`/`OnTick`；客户端回调只执行 `OnSessionStart`、`RestoreState`（每 tick 快照应用）与结果/结束通知，`OnTick`/`OnCommand` 在客户端不触发；所有模拟状态须在 `CaptureState` 中可序列化。HUD/表现读取恢复后的 `MatchState`/展示状态即可。
- **命令执行期上下文**：`CurrentCommandGlobalSeq` 仅在 `OnCommand` 执行期间为当前命令的全局序号（其他时刻为 0）；`ReportCommandResult(globalSeq, accepted, reason)` 等价于 `session.ReportCommandResult(...)`，供模式在应用失败时回执 `mode_rejected`。
- **表现层存在感**：`session.SendPresence(payloadJson)` / `session.PresenceReceived` 与 `MultiplayerLanDiscovery`（第 12 节）都不进入 `CaptureState`/哈希，也不参与回放。
- `CaptureState/RestoreState/ComputeStateHash`：返回规范化字符串（稳定字段顺序、排除渲染/音频/UI/时间）；用于快照重同步与周期哈希。

## 7. 快照、重同步与重连

- 周期哈希：房主每 `HashIntervalTicks` 在 `tick_batch` 附带哈希；客户端计算本地哈希不符或 tick 跳号 → `Frozen`、触发 `Diverged`、每 250ms 发 `request_resync`；房主回 `resync{snapshot}`（`MultiplayerSnapshot`：tick、种子、参与者、模式快照、可选棋盘 MOD 段），客户端 `ApplySnapshot` → 模式 `RestoreState` → 回 `resync_ack{tick,hash}` → `Running` 并触发 `Resynced`。快照可接 `TestSnapshotHook`/防篡改校验。
- **BoardLockstep 的开局/中途加入**：`start_running` 广播后，房主立即向每个已认证客户端发一次 `resync`（tick 0 初始快照，经 `CaptureState` 取得，模式可在回调内冻结真实 Board 并把模拟步进权交给联机 tick）；`AllowMidGameJoin=true` 时，对局中 `hello` 通过的新参与者直接分配空闲玩家槽位、置 `Ready=true`，房主同样用 `resync` 推送当前 tick 的权威状态，客户端应用后以 `Running` 继续接收后续 `tick_batch`；未开启时普通连接仍以 `already_started` 拒绝。
- **锁步全状态快照（v2 载荷）**：`ModBoardCoopRuntime.CaptureFullSnapshot(board, out raw, out err)` 在原生 Board 存档之后附带 MOD 存档段（`ModSaveEvents.BoardSaving` → `ModSimulationRuntime.OnBoardSaving` → `ModSavePersistence.WriteSection`，与正常存档同构，含 `mModData`/实体 KV/内容指纹），随机流状态放入载荷头；载荷布局 `[PVZL][version=2][rng 8B][nativeLen 4B][native][modSection]`（`CaptureSnapshot` 仍为 v1 原生快照，供 HostAuthoritative 镜像与兼容）。`ApplySnapshot(..., theMirrorFreeze:false, ...)` 遇到非空 MOD 段时走完整读档路径（不抑制 `BoardLoading/BoardLoaded/LevelLoaded`，执行 `ApplyLoaded`/`RemapLoadedContent`），恢复原生棋盘与 MOD 运行态；v1 或 MOD 段为空时退回原生快照路径，并在载入后 `ResetBoard` + `RaiseLevelLoaded` 重建 MOD 运行态（避免陈旧 MOD 运行态残留）。CoopDemo 锁步会话用 `CaptureFullSnapshot` 抓取开局/重同步快照。约定：MOD 的关卡级持久运行态需写入存档段（`mModData`/实体 KV/模拟服务状态）；纯表现随机（粒子/音效变体/抖动等）必须使用 `RandomNumbers.NextPresentation*`（如 `TodFoley` 音效变体选择已改走呈现流），否则某个进程独立播放表现会消耗共享逻辑随机流并导致锁步哈希分歧。
- 断线：房主保留槽位至 `ReconnectGraceMs`（期间 `Connected=false, Active=true`），超时移除并广播；客户端 `AutoReconnect=true` 时进入 `Disconnected` 并以 `reconnectToken` 重连，`hello_ack{resumed:true}` 后由房主发快照恢复；`Loading` 期间重连回 `already_started`，对局结束回 `match_ended`。
- `MultiplayerSession.ExportSnapshotJson()` 可导出快照 JSON；`ReplayRecord(record, out report)` 用当前模式回调离线重放比赛记录并校对逐 tick 哈希与最终结果。

## 8. 比赛记录与回放

`MultiplayerMatchRecord` 记录协议/游戏版本、模式 ID/版本、MOD 集合内容哈希、同步模型、种子、参与者/槽位、按 tick 排序的命令、结果、每哈希间隔的状态哈希时间线；`MultiplayerMatchReplay` 输出 `MultiplayerReplayReport{Success, Error, FirstMismatchTick, ExpectedFinalHash, ActualFinalHash, ReplayedTicks, CommandCount, ComputedResultJson, ExpectedResultJson}`。会话在 `MatchRecord` 属性暴露当前/终局记录。

## 9. 安全与限流

- 所有客户端输入只作为意图：房主校验参与者/槽位/权限/命令声明/载荷大小/JSON 合法/序号/令牌桶/模式规则；拒绝不会污染状态或使房主崩溃。
- 帧与 JSON 上限、每参与者 512 条反馈历史、批次容量上限（超限 `queue_full`）、单批载荷 64KB 上限。
- MOD 是受信任本地代码（无沙箱）；传输加密/TLS/中继留作传输扩展；公网竞技方向为后续 `HostAuthoritative` + 可信 MOD 包。

## 10. 自检与探针

- `LAWN.exe --mod-verify` 的 **联机自检**（`ModMultiplayerSelfTest`，DX/GL 两后端均运行，**436 passed / 0 failed**）覆盖：信封/帧/内容指纹、对局状态/阵营关系/确定性 RNG、`HostOrderedReplicated` / `HostAuthoritative` / `BoardLockstep` 同步模型及注册表命名空间、原始 Loopback 连接的线级握手拒绝、完整 Loopback 对局（大厅/槽位/开局/命令接受与拒绝/限流/暂停/哈希/分歧冻结与重同步/快照防篡改/回放/断线自动重连/宽限过期/结束）、**HostAuthoritative 房主独占 OnTick/OnCommand + 客户端只应用快照 + 同步模型协商 + 回放**、**命令结果回执（`command_result`/`ModeRejected`/未知序号与非房主拒绝/三端扇出）与存在感通道（三方互发、自身不回显、非法载荷拒绝）**、**棋盘锁步（模式声明约束、开局初始快照只推一次、各端本地执行同一命令流、不逐 tick 推快照、哈希分歧冻结→快照重同步收敛、`AllowMidGameJoin` 中途加入携带当前状态并继续同步、未开启时 `already_started` 拒绝）**、观战者只读、模式异常隔离、TCP 传输（原始帧 + 端点会话）、棋盘 MOD 段快照往返、**局域网发现（报头编解码/截断/坏包拒绝、UDP 信标↔监听端到端发现与载荷更新）与快照编解码（`b2z:` 往返/`b1:` 兼容/坏前缀/损坏/解压上限/`PVZL` v1 原生载荷与 v2 全状态载荷拆分（原生字节+MOD 段+随机流状态，空 MOD 段/越界 nativeLen 校验）/房主输入捕获开关）**、**确定性数学（`RunDeterministicMathChecks`）、特殊工具/长按多形态命令哈希与本地按压状态机（`RunSpecialToolStateChecks`/`RunLongPressFormChecks`：`form_bank`/`form_plant` 目标校验与应用、卡槽/植物形态字段哈希敏感度、阈值前不发命令/恰达阈值发一次/短按选卡/长按不重复、目标死亡取消、锁步前置死亡清理）**、Owner 清理（监听器/模式/同步模型/会话）。
- `tools/mp_probe.ps1`：双进程 TCP 探针（两个独立 `LAWN.exe --mp-probe host|join` 进程完成握手→开局→命令→tick→哈希一致→模式结束，并比对 `FINAL_HASH/RESULT/SEED`）；同时运行 `--mp-probe examples` 用宿主框架驱动官方 HUD 示例模式（PvP / ZvZ，Loopback）直到模式自身判出胜负并验证回放。产物写入 `artifacts/mp_probe_*.txt`、`artifacts/mp_examples.txt`。
- **真实 Board 联机双进程 GUI 探针**：`artifacts/board_probe_coop.py` 启动两个 DX 游戏进程，真实进入冒险 1-1、建房/加入、房主开始后验证真实 Board 快照同步、房主原生种植、客户端语义 `plant`/`shovel`/`collect` 与画面一致；证据见 `artifacts/boardtest/` 与 `mp_coop_board.log`。
- **棋盘锁步真实双进程 GUI 探针**：`artifacts/board_probe_lockstep.py` / `artifacts/board_probe_lockstep_bg.py [startonly|full]` 启动两个 DX 进程进入冒险 1-1、创建/加入锁步房间、开始锁步对局；`full` 还会执行客户端/房主种植、截图定位并点击阳光推进教程、二次种植与截图 `L00–L23`，全程日志不得出现 `检测到分歧`/`Frozen`/`snapshot_hash_mismatch`/`锁步载入快照失败`。验证记录：`artifacts/boardtest_lockstep/run17_full.txt`、`run18_full.txt`（带逐 25 tick 哈希诊断：tick 0–4950 共 199 个哈希点双端完全一致，无任何重同步）与 `run19_full_clean.txt`（移除临时诊断后的干净构建复跑，无分歧事件）；**PvZ 1-1 教程关需先点击左上角种子包（约 `(35,30)` 窗口像素）再点车道内（约 `y=390`）才能种植**，早期探针误点 `(35,225)` 导致未真正进入战斗；修正后 `run_fix2.txt`/`run_fix3.txt`（修复锁步死亡清理并入逻辑 tick 后的两局，各约 100 秒活跃对局：2 株豌豆射手持续射击、僵尸与多波推进、阳光收集，期间 0 次 `hash_mismatch`、无重同步）；修复前 `run_diag5.txt` 捕获到实机分歧样本（一端 `pj` 残留 `mDead=1` 投掷物）。探针要求游戏目录 `mp_coop_demo.json` 的地址为 `127.0.0.1`（避免先前误点局域网房间写入其他地址）。
- **无头三进程（MP-21）**：`tools/mp_headless.ps1` 启动 1 个 `--mp-headless-host`（默认占观战槽的专用主机）+ 2 个 `--mp-headless-client`，自动 Ready/开局并按 `--auto=enemy:strike|enemy:rush|cell:deploy|ping|none` 提交命令，比对三端 `FINAL_HASH/RESULT/SEED/FINAL_TICK`、退出码、分歧/拒绝计数；产物 `artifacts/mp_headless_*.txt`。`tools/package_headless_host.ps1` 生成独立可运行目录 `artifacts/headless-host/` 与 `headless-host.zip`（不含窗口资源，按需带示例 MOD）。

## 11. 官方示例 MOD

| MOD | 模式 Id | 说明 |
|---|---|---|
| `Mods/Official/Multiplayer/PvpDemo`（`mp_pvp_demo`） | `mp_pvp_demo:pvp_plants` | 植物对植物 PvP：p1 红队 / p2 蓝队 / 观战；命令 `deploy`（50 阳光放植物）/ `strike`（25 阳光打对手基地 15 并摧毁其最小 Id 存活植物）/ `ping`；每 20 tick +25 阳光（上限 300）；基地 100，归零判负；3000 tick 超时比基地耐久。主菜单 MOD 菜单提供创建/加入/离开（TCP 27015）。 |
| `Mods/Official/Multiplayer/ZvzDemo`（`mp_zvz_demo`） | `mp_zvz_demo:zvz_zombies` | 僵尸对僵尸 ZvZ：玩家默认即僵尸阵营；命令 `spawn`（40 脑子召唤 30 血僵尸）/ `rush`（60 脑子，伤害 = 10 + 己方存活僵尸数×3）/ `ping`；每 20 tick +8 脑子（上限 400）；墓碑 120，归零判负；TCP 27016。 |
| `Mods/Official/Multiplayer/CoopDemo`（`mp_coop_demo`） | `mp_coop_demo:coop_board`（房主权威）/ `mp_coop_demo:coop_board_lockstep`（棋盘锁步） | **真实 Board 合作**：2–4 名玩家共同操作同一局真实 PvZ 关卡（p1–p4 + 观战）。两种模式共用统一命令流（房主与客户端的点击均经 `ModBoardCoopRuntime.EnableInputCapture`/`EnableHostInputCapture` 捕获为 `plant`/`shovel`/`collect`/`cobcannon`/`hammer`/`glove`/`form_bank`/`form_plant` 语义命令，其中 `form_bank`/`form_plant` 由长按多形态卡槽/多形态植物达到阈值触发；棋盘层失败回执 `command_result`/`mode_rejected`）与表现层 presence（指针/手持卡/铲子，50ms 采样）、断线重连（30 秒宽限）、局域网发现（UDP 45231）与地址设置面板（游戏目录 `mp_coop_demo.json`）。`coop_board`：`HostAuthoritative`，房主周期广播 Deflate 压缩原生快照（`b2z:`），客户端真实 Board 冻结镜像；`coop_board_lockstep`：`BoardLockstep`，各端按 tick（100/s，输入延迟 4 tick，哈希间隔 25 tick）以同一随机种子本地推进真实 Board，快照只用于开局/重连/中途加入/失配重同步（不逐 tick 下发），支持 `AllowMidGameJoin` 中途加入空闲玩家槽位。TCP 27017。 |

**真实 Board 联机操作步骤（CoopDemo 2.2.0）**：

1. 所有玩家启动游戏并进入同一真实关卡（例如冒险 1-1：完成开场对话并选择 10 张种子卡，点击“开始”进入草坪）。
2. 房主在「MOD 菜单 → 植物防御（Coop）→ 联机合作：创建房间」建房（默认端口 TCP 27017，房主权威快照模式）；或点「联机合作·锁步：创建房间」（`board_lockstep`，确定性锁步，支持中途加入）。其他玩家在同一页面点击对应的“加入房间”（默认 `127.0.0.1:27017`）。
   - 同局域网可直接点「联机合作：局域网房间列表」：列出自动发现（UDP 45231 广播，4 秒无信标视为离线）的房主房间，单击一行即填入地址并加入（两种模式共用）。
   - 跨机/换端口可点「联机合作：设置房间地址」：填写 `IP/主机` 与 `端口`（也支持 `host:port` 一并填写），保存后写入游戏目录 `mp_coop_demo.json` 并刷新“加入房间”菜单项文字。
3. 大厅会自动 Ready。等所有人都进入关卡后，房主点击「开始对局」。
   - **房主权威模式（coop_board）**：客户端真实 Board 被房主初始快照接管；客户端原生点击被拦截，种植/铲除/收阳光作为语义命令发给房主，由房主应用到真实 Board 后再由压缩快照同步回来；房主自己的点击同样经命令流应用。
   - **棋盘锁步模式（coop_board_lockstep）**：房主开始后先下发 tick 0 初始快照（各端以同一会话种子播种 `RandomNumbers`），之后各端按 100 tick/s 本地推进真实 Board、执行同一命令流，不逐 tick 传快照；每 25 tick 比对一次状态哈希，不一致自动冻结并由房主快照重同步。对局中队友可随时通过同一“创建/加入”入口加入空闲玩家槽位（房主权威/远程加入）；加入后由房主下发当前快照续玩。
   - 两种模式都会在各端底部弹出未生效命令提示条（`command_result` + `mode_rejected`），并以彩色小方块 + 名字标签显示队友指针与手持卡/铲子位置。
4. 关卡胜利/失败由房主真实 Board 判定并广播结束（锁步模式由房主在 tick 回调中检测并 `EndMatch`）；也可由房主在「植物防御（Coop）→ 下一页 → 联机合作：房主结束当前对局」提前结束。结束后客户端停在最终真实棋盘画面，可在 MOD 菜单点“离开”。对局进行中短时掉线（≤30 秒）会自动重连并恢复快照；超时则移除该玩家。

PvP / ZvZ 仍保留原棋盘内 **HUD**（`ModEvents.SubscribeUIDraw` + `ModDrawApi`，纯表现、可菜单开关）：本地/远端玩家卡、资源/基地、行动费用、简化战场实体标记、Ready/暂停/观战/结果面板；HUD 右上角提供 **× 关闭按钮**，关闭后可在 MOD 菜单重新开启。PvP/ZvZ 双开两个游戏进程即可体验，或运行 `tools/mp_headless.ps1` 无窗口三进程验证。真实 Board Coop 不再使用 HUD 小游戏，客户端看到的就是原版关卡画面。

## 12. 局域网发现（LAN Discovery）

`DotNETPvZ_Shared/Modding/Multiplayer/MultiplayerLanDiscovery.cs`（`namespace Lawn.Modding`）提供不依赖会话的轻量房间发现：

| 类型 | 成员 | 说明 |
|---|---|---|
| `MultiplayerLanRoom` | `Address` / `Payload` / `LastSeenMs` | 发现到的房间：信标来源地址、载荷原文、最后收到时间 |
| `MultiplayerLanDiscovery` | `DefaultPort = 45231`、`ProtocolTag = "pvz-mp-lan/1"`、`MaxPayloadBytes = 512`、`RoomTimeoutMs = 4000` | 常量与 `EncodeDatagram/TryDecodeDatagram`（首行标签 + `\n` + 载荷；编码超长截断，解码遇到坏标签/空载荷/超长一律丢弃） |
| `MultiplayerLanBeacon` | 构造 `(int thePort = DefaultPort, string thePayload = null, int theIntervalMs = 1000)`；`Payload`（可随时更新）、`Start()/Stop()/IsRunning/SentCount`、`Dispose()` | 房主侧：后台线程周期向 `255.255.255.255:port` 与 `127.0.0.1:port` 各发一份（广播被网络环境拦截时仍保证本机回环可发现）；所有 socket 异常被隔离并写入 `ModDiagnostics.Log("Multiplayer", ...)` |
| `MultiplayerLanBrowser` | 构造 `(int thePort = DefaultPort)`；`Start()/Stop()/IsRunning/BoundPort/ReceivedCount`、`Rooms`（未超时房间快照，按 `Address` 排序）、`Dispose()` | 客户端侧：`ReuseAddress` 绑定 `0.0.0.0:port` 接收信标，按来源地址去重，超过 `RoomTimeoutMs` 自动移除 |

- 载荷格式由 MOD 自定义（建议 JSON 对象，例如 `{"tag":"mp_coop_demo","mode":"mp_coop_demo:coop_board","name":...,"port":27017,"players":2,"maxPlayers":4}`）；发现到房间后读取 `Payload` 里的 `port` 建连，不要假设信标端口即游戏 TCP 端口。
- 仅面向受信任局域网：无认证、无加密、不经过会话协议；不参与模拟、哈希与回放。接收方应对载荷做长度/解析/字段校验（CoopDemo 会校验 `tag` 与 `mode`）。

## 13. 已知限制（v1）

- 示例 MOD 已提供棋盘内 HUD/卡组费用/远端信息/结果面板（通过 `ModEvents.SubscribeUIDraw` + `ModDrawApi`，可菜单开关）；宿主不定义具体 HUD 布局（MP-15）。
- 真实 Board Coop 提供两种模式：
  - `coop_board`（**HostAuthoritative**）：房主独占模拟，每 tick（20Hz）携带压缩原生 Board 快照；客户端只渲染房主快照。不支持中途加入（对局开始后加入会被拒绝）。
  - `coop_board_lockstep`（**BoardLockstep**）：确定性锁步，各端本地推进真实 Board，快照只用于开局/重连/中途加入/失配重同步；支持 `AllowMidGameJoin` 中途加入空闲玩家槽位。依赖 `RandomNumbers` 确定性（SplitMix64 + 逻辑/呈现双随机流）、`Board` 逻辑层去时间/去外部随机，以及 `Sexy.TodLib.DeterministicMath` 确定性浮点数学（`Sin/Cos/Atan2/Sqrt/Pow/Round` 仅由 IEEE-754 基本四则、位运算与精确取整实现；模拟实体 `Board/Challenge/Coin/GridItem/Plant/Projectile/Zombie/CombatTarget/TodCommon/TodParticleEmitter/ReanimatorXnaHelpers` 中参与模拟的 `Math.Sin/Cos/Atan2/Sqrt/Pow/Round` 已全部替换为 `DeterministicMath`；纯 UI 表现层仍保留 `Math.*`，不参与模拟与哈希）。
  - **特殊工具已纳入锁步命令流与状态哈希**：`cobcannon`（玉米加农炮，`{"plant":n,"x":px,"y":py}`，玩家像素坐标；要求植物 `mState==STATE_COBCANNON_READY` 且光标不处于 `PLANT_FROM_DUPLICATOR`；两端以同一 `Board.MouseDownCobcannonFire` 路径开火并清零 `mCobCannonCursorDelayCounter`）、`hammer`（锤子，`{"x":px,"y":py}`，仅 `IsWhackAZombieLevel()` 且尚未 `HasLevelAwardDropped()`；应用前重建 `REANIM_HAMMER` 光标重动画再走 `Challenge.MouseDownWhackAZombie`）、`glove`（手套，`{"plant":n,"fromCol":c,"fromRow":r,"toCol":c2,"toRow":r2}`，仅禅境花园且源植物 `mPottedPlantIndex!=-1`、目标格为空；原子执行 `ZenGarden.MovePlant`，抓取中间态只存在于本地光标不入模拟）。CoopDemo 的两种锁步模式定义与校验均加入 `cobcannon/hammer/glove`（共 `plant/shovel/collect/cobcannon/hammer/glove/ping`），`ModBoardCoopRuntime` 提供 `ApplyCobCannonCommand/ApplyHammerCommand/ApplyGloveCommand` 并做前置校验与失败原因回传。
  - **长按类多 tick 手势已纳入锁步命令流（植物形态切换）**：`form_bank`（长按已种下关卡内的多形态种子卡槽，`{"bank":n,"to":t}`）与 `form_plant`（长按多形态植物，`{"plant":n,"to":t}`）。本地按压状态机：`Board.MouseDown`（输入捕获）在多形态卡槽/多形态且未被铲子/卡槽/手套占用的植物上进入按压，按压由逻辑 tick 推进（锁步 `StepLockstep` 每步 `AdvanceLocalLongPress(board,1)`；房主权威 `AdvanceLocalInput(board)` 按 `TickCount64` 每 10ms 折 1 tick，上限 200ms），达到官方 `ModPlantFormSwitch.LongPressTicks`（30）时发一次 `form_*` 命令（携带本地算得的目标形态 `to`，仅发一次），阈值前松手按短按语义处理（卡槽=选卡、植物=无操作），`Board.MouseUp` 开头 `TryHandleClientMouseUp` 消费按压、`mDownButtons&1==0`/目标失效/快照载入/切换捕获时取消。命令应用：`ApplyFormBankCommand`/`ApplyFormPlantCommand` 先按当前状态重算目标形态校验（`form_target_mismatch`）再调官方 `SeedPacket.HandleModBankLongPress`/`ModContentRegistry.HandlePlantLongPress`（冷却/阳光不足仍视为已消费）；`form_bank` 仅循环卡槽入场形态，`form_plant` 由官方入口推进植物当前形态。CoopDemo 命令集扩为 `plant/shovel/collect/cobcannon/hammer/glove/form_bank/form_plant/ping`，`ValidateCommand` 校验 `bank 0..15/to 0..1023`、`plant 0..4096/to 0..1023`。**限制**：关卡外选卡界面（`SeedChooserScreen`/`SeedPacketsWidget` 的 Loadout 长按）不在对局 Board 内，不纳入联机命令流；`form_bank` 在老虎机关卡禁用；被拒（`bad_bank/empty_packet/slot_machine/forms_disabled/form_target_mismatch/no_plant`）返回原因。
  - **状态哈希扩展**：描述符新增 `ch` 段（`mChallengeState/mChallengeStateCounter/mChallengeGridX/mChallengeGridY/mChallengeScore/mScaryPotterPots/mSlotMachineRollCount/mSurvivalStage`），`b` 段追加 `mCobCannonCursorDelayCounter/mCobCannonMouseX/mCobCannonMouseY`，`sb` 行每个卡槽追加 `mModEntryFormIndex`，`pl` 行每植物追加 `mTargetX/mTargetY/mGloveGrabbed` 以及多形态字段 `mModFormIndex/mModFormSwitchCooldown/mModFormSunCounter/mModFormAttackCounter/mModFormBaseMaxHealth`；哈希头仍为 `pvz-board-lockstep-hash/1`，字段集已变更，要求联机两端使用同一版本。
  - **锁步死亡清理已并入逻辑 tick**：原生 `LawnApp.UpdateFrames` 每帧 `ProcessDeleteQueue()` 会在任意帧移除死亡投掷物/僵尸/植物，锁步下两端原生帧节奏不同，导致同一 tick 的 `pj/zb` 分量分歧（实机曾复现：一端 `pj` 残留 `mDead=1` 投掷物、另一端已清除，随后 `zb` 漂移）。现在 `StepLockstep` 每逻辑 tick 先 `PurgeDeadBeforeTick(board)`（`Board.ProcessDeleteQueue()`）再 `board.Update()`（与原生帧序一致），且锁步启用期间原生帧循环跳过棋盘清理（`!IsLockstep`）；退出锁步恢复正常原生清理。
  - **快照载入后表现补帧**：`ApplySnapshot` 在非镜像冻结路径（锁步快照载入/重同步成功）后调用 `ModBoardCoopRuntime.CatchUpPresentation(board, frames)`（内部 `CatchUpEffectSystem` 循环 `EffectSystem.Update()` + `ProcessDeleteQueue()`；帧数钳制到 `[0, MaxPresentationCatchUpFrames=8]`，镜像端按真实经过时间累计换算为 1..6 帧传入；只推进粒子/重动画/拖尾与回收队列，不触碰逻辑随机流，`RandomNumbers.CaptureState()` 前后不变）。
  - **剩余边界**：`Board.SaveToFile`/`File` I/O；MOD 自定义逻辑若使用 `Random.Shared`/`DateTime`/非确定性集合顺序、或非锁步路径消耗逻辑随机流（须用呈现流）、或直接调用 `System.Math` 超越函数/取整而不走 `DeterministicMath`，仍会触发哈希分歧并回落快照重同步。**跨平台浮点一致性承诺范围**：仅覆盖已迁移到 `DeterministicMath` 的原版模拟路径与以 IEEE-754 四则/位运算表达的 MOD 逻辑；同一 .NET 运行时下跨 Windows/Linux 与不同 CPU 架构理论上按位一致（`--mod-verify` 的 `RunDeterministicMathChecks` 对 11 组输入与 `Math.*` 误差 < 1e-12、可重复按位一致做回归），但不同 CPU 架构/运行时组合尚未实机交叉验证，桥接层（图形、音频、平台）不在承诺内。已通过真实双进程 GUI 实机验证（含精英波次等已加载 MOD 的冒险 1-1，tick 0–4950 全哈希一致；以及修复死亡清理时机后 2 局各约 100 秒活跃对局——2 株豌豆射手持续射击、多只僵尸/多波推进、阳光收集——全程 0 次 `hash_mismatch`，`artifacts/boardtest_lockstep/run_fix2.txt`、`run_fix3.txt`）与 436 项联机自检。观战者语义操作不开放，使用前请所有玩家进入同一普通关卡；平台依赖真实 Board 与图形进程（桌面 DX/GL）。断线重连为 30 秒宽限 + 快照恢复（客户端 `AutoReconnect`）。
- 真实 Board 快照为 Deflate 压缩 + Base64（`b2z:`，兼容旧 `b1:` 未压缩快照），解压后原生上限 4MB（防解压炸弹）；房主权威模式 20Hz 下发，随实体增多快照体积会增长，受 1MB 快照 / 2MB 帧上限约束；锁步模式不逐 tick 下发快照，带宽主要来自命令与 presence。HostAuthoritative 原生快照抓取/载入会抑制排行榜与 MOD 存档/读档钩子（避免镜像端污染 MOD 状态）；锁步 v2 全状态快照另行在原生字节后携带 MOD 存档段，载入时走完整读档钩子以恢复 MOD 运行态；MOD 段生成失败或为空（v1）时锁步端降级为原生快照并在载入后 `ResetBoard` + `LevelLoaded` 重建 MOD 运行态。
- 锁步模式中 `Board` 原生更新被 `ModBoardCoopRuntime.EnableLockstep` 接管：只有在联机 tick（`StepLockstep`）内才推进模拟，本地帧循环不再独立步进；退出会话需 `DisableLockstep` 恢复原生更新。
- PvP / ZvZ 示例仍不使用真实 `Board` 实体（仅在对局状态内生成抽象实体，配合 HUD 演示）。
- `HostAuthoritative` 每 tick 全量快照，未做增量承载；真实 Board 联机目前通过 `ModeState` 承载原生 Board 存档，镜像端不提供本地模拟与特殊工具命令流（`cobcannon/hammer/glove` 仅在锁步模式命令流中生效），不保证对 MOD 自定义棋盘完全兼容。`presence` 通道为尽力而为（无确认、无重传、无历史补发），仅适用于指针/手持卡等瞬态表现。
- LAN 信标依赖 UDP 广播可达（部分路由器/防火墙/AP 隔离会拦截）；发现失败时仍可手动填写地址与端口加入。
- 无头主机为桌面命令行与打包目录（MP-21），不含容器化/守护进程/移动端联机 UI。
