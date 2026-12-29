# ZombieStressMod：真实 LAWN.exe 进程内压测探针

仅用于**隔离复制的运行目录**，不要装进日常游玩目录。它只在命令行含 `--zombie-stress=...` 时启用；否则 `OnModLoaded` 立即返回。启用后会自行引导新档案、进入冒险第 1 关、清空现有关卡僵尸、用正式 `ModContentRegistry.SpawnVanillaZombieAt` 一次性生成指定数量僵尸，完成后 `Environment.Exit` 退出该隔离进程。

## 测什么

- 以 Harmony 补丁包围实际被调用的 `Lawn.LawnApp.DrawGame(GameTime)`，统计真实绘制回调耗时（包含棋盘、所有重动画、影子、粒子、UI 的完整绘制）。
- 用宿主公开 `ModHooks.AddPrefix/Postfix<ModUpdateGameObjectsArgs>` 包围每一次真实 `Lawn.Board.UpdateGameObjects`，统计完整逻辑更新耗时与当前线程分配；不包含 `ProcessDeleteQueue`、`RaiseUpdateFrame` 或绘制。
- `ModEvents.UpdateFrame`（每帧实际更新次数）记录阶段；阶段切换严格发生在真实绘制回调之后，避免 MonoGame catch-up 同帧多次更新导致采样窗口被瞬间耗尽。
- 渲染帧间隔 = 相邻两次 `LawnApp.DrawGame` 进入时间差，包含前一帧 Update+Draw+等待；FPS 约 `1000 / median(frame gap ms)`。
- 输出 JSON 统计（min/median/mean/p95/max）和逐 tick CSV；`zero` 阶段为空棋盘，`loaded` 阶段为目标数量活僵尸。僵尸数从正式 `Board.mZombies` 读取。`spawnMs/spawnKB` 是生成阶段耗时/分配。
- JSON 的 `drawCalls`/`drawPhaseCalls` 可确认 Harmony 补丁确实执行；正式结果中 `drawPhaseCalls=[10,20,15,40]` 与采样帧数一致。

## 参数

`--zombie-stress=1000 --stress-out=<absolute.json> --stress-zero-warmup=10 --stress-zero-measure=20 --stress-warmup=15 --stress-measure=40 --stress-timeout=210`

- 前两个 warmup/measure 是空棋盘绘制帧数；后两个是生成僵尸后的预热/采样**绘制帧数**（名称沿用早期版本，实际口径为 draws）。
- 示例样本30帧绘制后逻辑 tick 约50~60次（每显示帧推进约1.7个原版100Hz逻辑 tick），逐 tick 样本数见报告。

## 实际运行方式（隔离）

1. 复制最终 `DotNETPvZ_DX_PC\bin\Release\net10.0-windows` 到 `artifacts\stress\run-dx`，清空其 `Mods`，仅放本探针 DLL + `mod.json`。保留 Assets.zip/Content/runtime 等真实游戏文件；`docs/` 由隔离进程在自身工作目录生成，不碰用户存档。
2. 构建：

```powershell
dotnet build tools\perf\ZombieStressMod\ZombieStressMod.csproj -c Release --nologo -v q
Copy-Item tools\perf\ZombieStressMod\bin\Release\net10.0\ZombieStressMod.dll,tools\perf\ZombieStressMod\mod.json -Destination artifacts\stress\run-dx\Mods\zombie_stress -Force
```

3. 启动隔离 `LAWN.exe`，参数如上，轮询 `--stress-out` 指定 JSON 完成。正式数据在 `localDocs/real-game-stress/`，隔离运行文件和临时 profile 在忽略目录 `artifacts/stress/`。

## 注意事项

- 孤立的真实游戏进程在后台由本探针自行推进标题加载、菜单与关卡；曾尝试 `computer-use` 获取窗口但因访问审批超时未使用 CUA 输入。本探针只操作自己启动的隔离进程，不向用户已有窗口发送输入。
- 实际测得的 GameScene 为真实 `SCENE_PLAYING`，`activeRows=6`，100/500/1000 请求全部成功、0失败，结束前读取 `mZombies.Count` 为目标值。无自然波次到达的迹象影响很小，报告如实记录实际计数。
- 这批真实数据只针对最终优化后 Release，不含基线真实进程 A/B；用于验证游戏确能承受1000真实僵尸并量化真实逻辑/绘制成本，不能把前后微基准比例套到真实 Draw。
