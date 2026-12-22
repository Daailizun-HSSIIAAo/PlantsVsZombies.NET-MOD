# 通用空类型（`ModEmptyType.Value = -1`）与完全自定义回调

可新增内容现在都有一个显式的 **Empty 空模板入口**，不填时保持原有默认值不变；需要“零原版基线 + 完全自定义”时显式填 `ModEmptyType.Value`（`-1`）。

| 内容 | 字段 | 普通默认 | Empty 行为 |
|---|---|---|---|
| 子弹 | `ModProjectileDefinition.VisualType` | `0` 豌豆 | `-1`：不套用原版子弹图（也不回退豌豆）、不播自动命中音效/粒子；可由 `VisualArtId` 或 `DrawCallback` 自绘，弹道/行为由回调接管 |
| 植物 | `ModPlantDefinition.VisualSeedType` | `0` 原版豌豆射手外观基线 | `-1`：`Plant.Draw` 跳过全部原版植物绘制（阴影、本体、挂件、染色），只执行 `DrawCallback` |
| 僵尸 | `ModZombieArchetypeDefinition.BaseZombieType` | `0` 普通僵尸 | `-1`：刷出时用普通僵尸作占位宿主/通用移动碰撞，`Zombie.Draw` 与 `DrawShadow` 跳过原版绘制，只执行 `DrawCallback`；逻辑用 Spawn/Update/Death/TakeDamage 回调自定义 |

## 子弹内联回调（不需要写 Behaviour 子类）

```csharp
int shot = ModContentRegistry.RegisterProjectile(new ModProjectileDefinition
{
    Id = "my_mod.star_orb", Name = "自定义星辰弹",
    VisualType = ModEmptyType.Value,        // 空外观：不画豌豆、不自动豌豆碎裂
    VisualArtId = "star_art",               // 可选用 ModArtRegistry 图集
    VisualFrameCount = 4, VisualFrameTicks = 3,
    Damage = 20, FromZombie = true, Lobbed = true, // Lobbed/Trajectory 仍可选
    InitializeCallback = ctx => { /* 初始化计时/额外数据；ctx.X/Y/Z 可写 */ },
    UpdateCallback = ctx => { /* 每 tick；可改速度/Data/生成特效/手动结束 */ },
    ImpactCallback = (ctx, target, ref damage) => { /* 命中僵尸前改 damage；target 可能为 null */ },
    PlantHitCallback = (ctx, plant, ref damage) => { /* 僵尸子弹命中植物前改 damage */ },
    DieCallback = ctx => { /* 销毁清理 */ },
    DrawCallback = (ctx, draw) => {
        // 棋盘像素绝对坐标；角度弧度；可逐帧绘制自定义图集
        draw.DrawArt("star_art", ctx.X + 20f, ctx.Y + ctx.Z + 20f,
                     ctx.Rotation, 1f, 1f, ctx.Frame, 0, false);
    }
});
```

### `ModDrawContext`

- `Entity`：底层实体对象（`ctx.Projectile` 等可对照）
- `DrawArt(artId, centerX, centerY, rotation=0, scaleX=1, scaleY=1, frame=0, row=0, mirror=false, r=255,g=255,b=255,alpha=255)`：绘制 `ModArtRegistry.RegisterArt` 注册的 PNG/JPEG 图集帧；坐标单位为棋盘像素，内部自动应用 `Constants.S` 与 `Board.mX/mY`，遵循当前水体/裁剪矩形；镜像传 `mirror=true`；着色按参数相乘。失败返回 false，不抛异常。
- 回调由引擎逐订阅者异常隔离；`Behaviour` 与内联回调可以同时使用，执行顺序为 Behaviour 再内联回调（植物 Initialize/Tick/Die、僵尸 Spawn/Update/TakeDamage/Death 同理）。

### 子弹空外观时仍然生效的显式字段

`Damage`, `Lobbed/Trajectory`, `SplashRadius/SplashDamage`, `PlantChillTicks`, `PlantButterTicks` 等仍按配置生效，方便“自绘视觉 + 复用状态/溅射机制”；想完全自行结算则保持这些字段为默认 0 并在回调处理。`FromZombie` 空外观落地空爆不会播放默认音效/粒子，也不会误伤僵尸侧。

## 植物与僵尸内联回调

`ModPlantDefinition` / `ModPlantFormDefinition`：`DrawCallback`、`InitializeCallback`、`TickCallback`、`DieCallback`；定义级回调会自动复制到生成的首个形态，形态级回调优先。`VisualSeedType=Empty` 时 `DrawCallback` 是唯一绘制入口。

`ModZombieArchetypeDefinition`：`DrawCallback`、`SpawnCallback`、`UpdateCallback`、`TakeDamageCallback`、`DeathCallback`。`TakeDamageCallback(ctx, ref damage, ref flags)` 返回 true 可取消本次伤害。非空外观的 `DrawCallback` 在原版本体/护具之后作为覆盖层；Empty 外观则替代全部原版绘制。

## 验证

`ModCustomContentSelfTest` 已接入 PC `--mod-verify`：**7 passed, 0 failed**，覆盖 Empty 哨兵 `-1`、子弹 Initialize/Update/Impact/PlantHit/Die 回调与伤害改写、植物回调接线、僵尸 Spawn/受伤取消回调与占位基础类型。
