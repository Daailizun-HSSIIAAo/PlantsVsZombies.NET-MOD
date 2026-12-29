# MOD 非渲染热路径基准（ModPerfBench）

`ModPerfBench` 直接加载真实 `LAWN.dll`、`MagicLib.dll`、`MagicEdition.dll`，在无窗口进程中构造真实棋盘夹具，
执行宿主状态/局内事件/手动 Hook 与魔法版每 tick 管线。它不进入游戏启动流程、不参与 MOD 加载，也不会写玩家存档
（Magic 档案重定向到临时文件）。

## 输出与判读

- 每个场景先执行 12 轮预热，再独立测量 41 轮；每轮记录 `elapsed_ns`、按测量单位归一化的 `ns_per_unit`、
  每单位线程分配字节数 `bytes_per_unit` 和业务返回值校验 `checksum`。同一场景的基线与优化后校验值应完全一致。
- 原始样本为 CSV，运行元数据与程序集 SHA-256 写入同名 `.meta.txt`。最终测试的原始数据位于
  `localDocs/perf-data/`（本地忽略目录），汇总报告为 `localDocs/MOD版代码性能优化实测报告.md`。
- 重负载集成场景中偶发轮次恰逢 GC/系统抢占会出现毫秒级离群值；它们保留在原始 CSV 中，结论采用每轮中位数
  再做三次独立进程重复的中位数，不采用被离群轮次放大的均值。

## 场景

| 组 | 场景 | 测量单位 |
|---|---|---|
| host-status | 无状态/真实 `frostbite`/`burn+poison` 僵尸的状态 tick、移动倍率、状态查询与刷新、植物 `chill+ward` | 每实体或每调用 |
| host-event | `ZombieUpdated` 无订阅、一个 `On` 订阅、一个强类型订阅、MagicFlag 实际订阅状态 | 每次派发 |
| host-hooks | 两个 `Board.UpdateGameObjects` Postfix 的完整派发与异常回滚快照 | 每次派发（2 handler） |
| host-magic | `SpellSystem.Tick` 空载；mana 资源再生；300 个未到期绑定（带 AimFactory / 无 AimFactory 对照）；逐子系统空闲管线 | 每 tick / 每绑定 tick |
| integration | 100 僵尸×3 真实状态 + 50 植物×2 状态 + 300 个 AimFactory 绑定 + 100 次 `ZombieUpdated` + 2 Postfix + 全魔法逐 tick 管线 | 每棋盘逻辑 tick |

场景使用本地已安装的完整魔法内容（18 个数据驱动法术、6 个状态、3 个反应、1 个资源），程序会校验
`spells.json` 确实加载了数据驱动法术，防止误用仓库内仅含框架定义的占位 `spells.json` 得出偏低数据。

## 复现

```powershell
# 1) 准备完整魔法内容到运行输出（此处为实际安装副本；也可用同版本发布的完整 spells.json/loc.json）
Copy-Item Mods\魔法版\spells.json,Mods\魔法版\loc.json artifacts\perf\run-optimized -Force

# 2) 优化后：引用当前 GL Release 宿主与 MagicEdition Release 构建
dotnet build tools\perf\ModPerfBench\ModPerfBench.csproj -c Release --nologo -v q `
  -p:GameDir=D:\PlantsVsZombies.NET\DotNETPvZ_GL_PC\bin\Release\net10.0 `
  -p:MagicDir=D:\MagicEdition\bin\Release -o artifacts\perf\run-optimized

dotnet artifacts\perf\run-optimized\ModPerfBench.dll `
  --out localDocs\perf-data\optimized-run1.csv --label optimized-run1
```

基线对照：从优化前的提交（主仓 `b5b7af1`、MagicEdition `910b347`）构建相同 Release 程序集，复制到独立目录
`artifacts\perf\baseline`；给 `-p:GameDir=...\artifacts\perf\baseline -p:MagicDir=...\artifacts\perf\baseline -o artifacts\perf\run-baseline`
构建同一个基准程序，再交替运行基线/优化进程各三次。最终结果采用三份 `runN.csv` 的每轮中位数之中位数。

项目设置 `<TieredCompilation>false</TieredCompilation>`，与宿主 `runtimeconfig.json` 一致；工作站 GC。
