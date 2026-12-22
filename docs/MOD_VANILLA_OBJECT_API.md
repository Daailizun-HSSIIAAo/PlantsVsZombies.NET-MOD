# 原版对象扩展 API（行为与对象级子弹行参数）

## 子弹逐对象 IgnoreZombieRow

`Projectile.mIgnoreZombieRowCollision` 是每一枚子弹实例的独立布尔值，默认 `false`。命中检测、溅射检测、噬碑藤/受控僵尸目标检测都读取该对象值；同一原版 `ProjectileType` 的不同实例互不影响。

`ModProjectileDefinition.IgnoreZombieRow` 仍保留为兼容字段，但只在自定义子弹初始化时写入新对象的默认值。此后修改对象值或调用 API 会覆盖该默认值。

```csharp
// 订阅引擎的子弹加入事件（Board.AddProjectile 末尾、首次更新前触发）
ModEvents.ProjectileAdded += delegate(object sender, ModProjectileEventArgs e)
{
    ModVanillaObjectApi.SetIgnoreZombieRow(e.Projectile, true);
};

// 或从子弹行为 OnInitialize / OnUpdate：
ctx.IgnoreZombieRow = true;
```

原版与 MOD 子弹都可使用。`ModVanillaObjectApi.GetIgnoreZombieRow(object)` 可读取。

## 为原版类型绑定行为对象

`ModVanillaObjectApi` 将新增内容使用的行为基类复用到原版植物、僵尸、子弹类型：

```csharp
public static ModPlantBehaviour RegisterPlantBehaviour(SeedType seed, ModPlantBehaviour behaviour, int priority = 0);
public static ModPlantBehaviour RegisterPlantBehaviour(int rawSeedType, ModPlantBehaviour behaviour, int priority = 0);
public static ModZombieBehaviour RegisterZombieBehaviour(int rawZombieType, ModZombieBehaviour behaviour, int priority = 0);
public static ModProjectileBehaviour RegisterProjectileBehaviour(int rawProjectileType, ModProjectileBehaviour behaviour, int priority = 0);
```

行为类与自定义内容相同：`ModPlantBehaviour` / `ModZombieBehaviour` / `ModProjectileBehaviour` 的虚方法分别接入原版对象生命周期。

- **植物**：`OnInitialize` / `OnTick` / `OnDie`。`ModPlantContext.UseDefaultUpdate` 默认 `true`，原版阳光/射击继续运行；在 `OnTick` 中设为 `false` 可跳过原版 `UpdateShooting`，由 MOD 用 `ctx.FireProjectile` / `ctx.FireProjectileFromMouth` 接管发射行为，实现原版植物/新形态的替换。原版植物注册了自定义 `ModPlantFormDefinition[]` 时，仍优先使用形态自己的 Behaviour。
- **僵尸**：`OnSpawn` / `OnUpdate` / `OnTakeDamage` / `OnDeath` 与原版 AI 并行执行；可改伤害/取消伤害、在更新中改字段或生成子弹。当前版本不关闭原版僵尸内部 AI。
- **子弹**：`OnInitialize` / `OnUpdate` / `OnImpact` / `OnPlantHit` / `OnDie` 对原版 ProjectileType 生效；可改坐标速度、伤害、对象行参数等，原版位移与命中仍继续执行。

多个 MOD 为同一原版类型注册时：`Priority` 降序，同优先级后注册者胜，只有胜出者的行为被分发。卸载/热重载按 owner 自动清理。`Unregister*Behaviour(type)` 只注销调用者自己的绑定。

这些是**扩展钩子**：植物可完全接管射击更新，僵尸/子弹目前不能替换掉整个原版类内部逻辑，只提供同生命周期回调与字段读写。
