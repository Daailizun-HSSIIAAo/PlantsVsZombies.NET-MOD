# 通用重动画着色 API（Overlay 与 MultiplyTint）

唯一公开门面：`Lawn.Modding.ModAnimationRenderApi`。旧 `ModZombieRenderApi` 已合并移除，不保留兼容层。

## 作用对象

任何持有 `Reanimation` 字段的实例：`Zombie`、`Plant`、`Projectile` 附件、`GridItem`、带重动画字段的 `LawnMower`/`Coin`/UI Widget/过场、直接传入的 `Reanimation`，以及持有重动画字段的 MOD 包装对象。解析为通用字段反射并递归去重附件子重动画，不限于原版类型清单。可用 `GetAnimationCount(entity)` 查询。

运行时真源在重动画/轨道实例上，回池时清零。对可入档实体（`Zombie`、`Plant`、`Projectile`、`Coin`、`LawnMower`、`GridItem`、`ModGridItem`、`ModCoin`）的每次 API 修改，会自动把整对象/分轨道 Overlay 与 MultiplyTint 状态快照写入该实体的持久化 KV，随 MOD 存档段保存；重进 Board 读档时在原生重建与 OnSpawn 之后自动回放，因此整身和分轨道颜色均不会因 `Reanimation.Reset`/池化丢失。清除全部着色会同步移除快照，避免旧色在下次读档复活；没有快照的新实体保持 OnSpawn 默认。直接传入的 `Reanimation`、纯 UI/过场等没有存档载体的对象只在当前实例内存活。不会复制、读回、替换原始纹理，也不会破坏动画帧、变换、裁剪、z顺序或附属效果。

持久化是宿主内建行为，MOD 无需手动调用 `ModSaveApi`。内部保留 Owner 为 `pvz.render.v1`、Key 为 `animations`；请勿用同名 Owner 写入业务数据。

## 一、GPU Overlay：保留纹理 alpha 轮廓，替换/混入 RGB

像素语义：`rgb = lerp(原贴图rgb, 目标RGB × 原alpha, strength)`，最终仍乘轨道 alpha/颜色与原版混合。`strength=0` 原贴图，`1` 纯目标色，中间值逐渐染色；alpha 仍来自原贴图，可保留头发、手指、杆子等细轮廓。

```csharp
// 整只僵尸/整株植物/整个动画对象
ModAnimationRenderApi.SetColorOverlay(zombie, new SexyColor(255, 80, 40), 1f);
// 全身蓝 + 指定轨道橙 + 头轨红（后调用覆盖前者）
ModAnimationRenderApi.SetColorOverlay(zombie, new SexyColor(70, 150, 255), 1f);
ModAnimationRenderApi.SetColorOverlayByPrefix(zombie, "zombie_polevaulter_", new SexyColor(255, 160, 32), 1f);
ModAnimationRenderApi.SetColorOverlay(zombie, "anim_head1", new SexyColor(255, 56, 72), 1f);

ModAnimationRenderApi.ClearTrackColorOverlay(zombie, "anim_head1"); // 撤销例外，恢复继承整对象 Overlay
ModAnimationRenderApi.ClearColorOverlay(zombie);                    // 撤销整对象与全部分轨道 Overlay
```

整对象调用会清除已有轨道 Overlay 例外，使外观统一；之后可重新按轨道叠加。分轨道设置只影响匹配轨道（精确名大小写不敏感；`ByPrefix` 为前缀批量）。

查询：`TryGetColorOverlay(entity, out color, out strength)`；`TryGetTrackColorOverlay(entity, trackName, out enabled, out color, out strength)`。Overlay 依赖 GPU 着色器，`IsColorOverlaySupported` 为 false 时设置保留但退回原色，不崩溃。

## 二、MultiplyTint：原版乘法染色语义，可整对象或分轨道

与 Overlay 不同：保留贴图明暗/细节，只做 `原贴图 × 颜色`。适合受击、元素状态、精英/防具染色。结果等价原版 `mColorOverride` 乘法，但优先级为：

`轨道 MOD MultiplyTint > 整对象 MOD MultiplyTint > 原版逐帧 mColorOverride（精神控制/冰冻/受击等）`

因此不会被 `Zombie.DrawReanim` 每帧重写冲掉；清除后自动恢复原版效果。`mIgnoreColorOverride` 等轨道原版规则仍生效。

```csharp
// 整只僵尸偏冰蓝；单独把头轨改成橙色
ModAnimationRenderApi.SetMultiplyTint(zombie, new SexyColor(110, 220, 255));
ModAnimationRenderApi.SetTrackMultiplyTint(zombie, "anim_head1", new SexyColor(255, 160, 64));
// 整株植物偏红（例如只给第1株）
ModAnimationRenderApi.SetMultiplyTint(plant, new SexyColor(255, 80, 80));
// 按前缀批量
ModAnimationRenderApi.SetMultiplyTintByPrefix(zombie, "zombie_polevaulter_outer", new SexyColor(120, 180, 255));

ModAnimationRenderApi.ClearTrackMultiplyTint(zombie, "anim_head1"); // 回到整对象/原版
ModAnimationRenderApi.ClearMultiplyTint(zombie);                    // 清除整对象与所有分轨道乘法覆盖
ModAnimationRenderApi.ClearAllColorEffects(entity);                 // 两类 MOD 着色全部清除
```

查询：`TryGetMultiplyTint(entity, out color)`、`TryGetTrackMultiplyTint(entity, trackName, out enabled, out color)`。两点可同时使用：先原版乘法压暗/染色，再由 Overlay 混合高亮，alpha 轮廓始终来自原贴图。

## 三、与既有轨道 API 的区别

- `ModAnimTrackApi.SetTrackColor(entity, track, color)`：修改该轨道持久的基础 `mTrackColor`，仍按原版乘法生效，属于轨道自身颜色；此前已有，继续兼容。
- `ModAnimTrackApi.SetColorOverride(entity, color)`：整组/整对象直接写 `mColorOverride`，僵尸会在下一帧被原版状态重写；新代码优先用本页 API 的 `SetMultiplyTint` 或 `SetColorOverlay`。
- `ModAnimationRenderApi.SetColorOverlay(...)`：统一用于任意重动画对象与分轨道。

## 四、实机验证（隔离真实 DX 进程内抓帧）

- `localDocs/pole-vault-live/api-overlay-plant-and-zombie.png`：3株坚果墙整对象 Overlay→纯蓝轮廓；同一帧精英2僵尸整对象 Overlay→纯红轮廓，证明跨植物/僵尸和整对象重绘。
- `localDocs/pole-vault-live/api-overlay-per-track.png`：同一僵尸整对象蓝，`zombie_polevaulter_*` 前缀轨道橙、`anim_head1` 红；未覆盖的 `zombie_outerarm_hand` 等轨道保留整对象蓝。轮廓完整、逐轨颜色独立。
- `localDocs/pole-vault-live/api-multiply-tint-plant-and-per-track.png`：仅第1株坚果墙乘法红染，其余原色；僵尸整对象冰蓝乘法、`anim_head1` 单独橙色，暗部/高光/原始描边保留。
