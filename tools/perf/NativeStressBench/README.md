# 原版源码千僵尸压力基准（NativeStressBench）

`NativeStressBench` 直接引用真实 `LAWN.dll`，用反射字段初始化在内存中构造 **1000 只真实 `Lawn.Zombie` 对象**，
按 6 行铺满 90..770 像素屏幕范围（每行约 166–167 只，列间距 4px），并构造 100 株真实 `Lawn.Plant`、
玩家豌豆 `Lawn.Projectile`。僵尸全部通过正式 `Board.AddToZombieList` 登记进主列表与行列表，因此同时覆盖
生产行索引快路径；测试夹具未登记时源码会回退原全表路径。

## 测量范围（重要）

这是**无窗口、无渲染的原版源码热点压力测试**，不是完整 `Board.UpdateGameObjects` 或真实对局：

- 直接强类型委托调用原始方法：`Projectile.FindCollisionTarget`、`Plant.FindTargetZombie`、
  `Zombie.FindZombieTarget`、`CombatTarget.FindBlockingGridObstacle`、`PlantGridItemCombat.TryHitStraight/TryHitLob`、
  `CombatTarget.CollectEnemyGridItems/CollectZombies`。
- 不运行 `Zombie.Update` 的移动/动画/附件/音频、不运行绘制/粒子/UI，也不消耗随机数；
  每个被测方法只读同一稳定棋盘，`checksum` 为命中次数/结果摘要。
- `native_1000z_tick_query_workload` 是由单项实测构成的**合成逻辑 tick 查询工作量**：
  1000 次格位障碍检查 + 50 株植物各索敌一行 + 200 次投射物目标扫描 + 250 次（平均每 tick）同阵营近战搜索。
  它用于汇总本轮源码查询优化，不等价于真实完整 tick 的 CPU 时间。

正式原始数据存于 `localDocs/perf-data-native/{baseline,optimized}-run{1,2,3}.csv`（每场景 8 轮预热 + 31 轮、
每轮独立耗时与本线程分配），元数据在同名 `.meta.txt`，含 `LAWN.dll` SHA-256。三次独立进程交替运行，
取每轮中位数的三次中位数；绝对 ns 会随 CPU 频率变化，应使用同批基线/优化比例。

## 正确性探针（基线与优化都必须通过）

1. 三个生成顺序 A/B/C 同 X、同一投射物可命中；反转行列表模拟绘制重排，仍须命中原主列表首项 A；A 死亡后命中 B。
2. 混合阵营：将一名僵尸设为被魅惑并置提示后，普通僵尸同行近战搜索必须命中它；反向查询也必须成立。
3. 植物索敌：行内候选中较晚生成但 rect.X 更小者应被选中，验证“最小 rect.X”语义不被行列表排序改变。

## 复现

```powershell
# 优化后：引用当前 GL Release 宿主
dotnet build tools\perf\NativeStressBench\NativeStressBench.csproj -c Release --nologo -v q -o artifacts\perf\native-run-optimized
Copy-Item DotNETPvZ_GL_PC\bin\Release\net10.0\LAWN.dll artifacts\perf\native-run-optimized -Force
dotnet artifacts\perf\native-run-optimized\NativeStressBench.dll --out localDocs\perf-data-native\optimized-run1.csv --label optimized-run1
```

基线：从本报告优化前的本地提交 `bb18897` 构建原生 Release 并以 `-p:GameDir=<基线输出目录>` 构建同一基准，
交替运行 base/opt 各三次。宿主 `LAWN.dll` 依赖的 MonoGame/Newtonsoft/Harmony 等运行时 DLL 需位于输出目录。
