# 命名空间化内容与附加形态

MOD 系统现在为新增植物、子弹、僵尸原型以及植物形态分配唯一的命名空间稳定 Id：

```text
ownerId:localId
```

- `ownerId` 自动取调用程序集对应的 MOD id；第三方无需手写前缀。
- 本地 Id 可以自定义（`ModPlantFormDefinition.Id`、`ModPlantDefinition.Id`、`ModProjectileDefinition.Id`、`ModZombieArchetypeDefinition.Id`）。
- 同一个本地名在不同 MOD 下互不冲突：`mod_a:shared.plant` 与 `mod_b:shared.plant` 是两个不同内容，数字标号由引擎自动分配。
- 定义对象新增 `NamespacedId` 字段，注册后即带最终稳定键。
- 旧调用（以原始 `def.Id` 查询/注销）在全局唯一时继续兼容；当不同 MOD 使用相同本地名时，裸名查询视为歧义失败，必须使用完整的 `ownerId:localId`。

## 附加形态与多形态池

`ModContentRegistry.RegisterPlantForms(seedType, forms...)` 现在是按 Owner 贡献的附加式注册：

- 同一 Owner 重注册：只替换自己的贡献，不影响其他模组。
- **新注册的自定义植物自动保留原始外观**：`RegisterPlant(def)` 生成的首形态（Id=`owner:base`）作为 0 号形态持续保留；之后同 Owner 调用 `RegisterPlantForms` 添加的形态从索引 1 起追加，不再覆盖最原始样子。若显式提供 `Id="base"` 的形态则用它替换该原始形态；旧存档按命名空间形态 Id 重映射，索引变化不会错位。
- 不同 Owner 注册同一植物：各自形态段按注册顺序追加共存，不再抛“槽位冲突”。
- 每个形态自动获得命名空间 Id，例如 `mod_a:frost`；未填写 `ModPlantFormDefinition.Id` 时自动生成 `form0`、`form1`…。
- 同一 Owner 在一次贡献中不能出现重复本地形态 Id。

`RegisterPlantFormPool` 也支持同一植物多 Owner 并存：

- 第一个 Owner 建立池；
- 后续不同 Owner 注册时，其 `LoadoutForms` 拼接到主形态循环序列、`SeedBankChildren` 按主形态键合并、`ClickGroups` 追加；
- 同一 Owner 重注册仍整体替换自己原先建立的池；`ClearPlantFormPool`/`UnregisterByOwner` 会清除该 Owner 参与的池配置。

## 存档：保留新增类的 MOD 身份

关卡存档（ModSave 段升级到 v2，仍兼容读取 v1）会附带内容命名空间表：记录本次保存时每个数字标号的来源，包括：

- 新增植物 `SeedType` → `owner:plantLocalId`；
- 新增子弹 `ProjectileType` → `owner:projectileLocalId`；
- 新增僵尸原型数值 Id → `owner:zombieLocalId`（`mModZombieDefId`）；
- 每个植物形态索引 → `owner:formLocalId`。

读档时在 `LoadingComplete` / MOD 数据还原之前按表重映射当前加载环境中的新数字标号：

- 即使新增/移除其他 MOD、加载顺序变化导致引擎给同一内容分配了不同数字，存档中的植物/种子包/子弹/僵尸原型/植物形态仍映射回对应的同一命名空间内容，不会错认成别的类；
- `Zombie.mModProjectileType` 与系统内置条目（僵尸原型字段、子弹字段、植物 `mModFormIndex`）一并重映射；
- 某个命名空间内容当前未加载时记录日志并保留旧数字标号，不把它误映射到其他 MOD 的内容；
- v1 旧存档没有内容表，按原有数字标号读取；v2 内容表只追加在 ModSave 段内部，不改变原版字段布局。

## 自检

PC `--mod-verify` 新增「命名空间内容/附加形态/读档标号重映射自检」8 项，覆盖：

- 两个 Owner 注册相同本地名的植物/子弹/僵尸分别得到不同数字与命名空间 Id，限定名可查、裸名歧义失败；
- 多个 Owner 向同一植物附加形态并合并多形态池；
- 同一 Owner 重注册只替换自身贡献；
- 卸载 Owner 只移除其贡献；
- 模拟加载顺序变化后按存档内容表重映射植物 SeedType、形态索引、子弹类型、僵尸原型及系统条目；
- 僵尸原型父级层级：有效基础类型/Behaviour 继承、子原型列表、后代判断与循环父链拒绝。

## 多 MOD 冒险模式的 6-x 显示与选择

- 主线通关且存在未通关自定义冒险时，主界面冒险模式统一显示第 6 章编号，并**与原版一样逢十进一**：`6-1…6-10 → 7-1…7-10 → 8-1… → 9-10`（不会出现 `6-11`、`6-12`；`mLevel = 50 + ordinal` 送入原版关卡号绘制，单章最多显示至 9-10）。可用 `ModLevelRegistry.GetAdventureStageCode(ordinal)` 获取编号字符串（1→`6-1`、10→`6-10`、11→`7-1`、12→`7-2`）。
- 新增 `ModLevelRegistry.GetAdventureEntryOptions()`：按注册顺序为每个注册过冒险模式的 MOD 返回其下一个未通关冒险关卡。
- 仅有一个提供方时点击冒险模式保持原行为直接进入；有多个 MOD 同时提供未通关冒险时，先弹出 `ModAdventureSelectDialog` 选择面板：
  - 每个 MOD 显示一行“MOD 名称 · 关卡名称”；
  - 每页最多 4 项，超过提供上一页/下一页；
  - 点击一项进入该 MOD 的冒险关；取消返回主菜单；
  - 每个 MOD 完成当前关卡后，其选项自动推进到该 MOD 的下一个冒险关。

## 僵尸原型的父级精英层级

`ModZombieArchetypeDefinition` 新增可选父级引用：

```csharp
// 根：自定义新僵尸（使用原版 ZOMBIE_PAIL 基础行为）
int root = ModContentRegistry.RegisterZombieArchetype(new ModZombieArchetypeDefinition {
    Id = "nova_zombie",
    BaseZombieType = (int)ZombieType.ZOMBIE_PAIL,
    ElitePoints = 0,
    ZombiePoints = 4,                  // 僵尸点数（普通出怪预算消耗，独立于精英点数）；普通新僵尸请显式填写
    ZombieWeight = 1600,               // 注册默认权重：波次选怪候选项未显式填 Weight 时使用；<=0 不入池
    Behaviour = new NovaBrain(),
});

// 子精英：挂在自定义根原型下
int elite = ModContentRegistry.RegisterZombieArchetype(new ModZombieArchetypeDefinition {
    Id = "nova_elite",
    ParentArchetypeId = "nova_zombie", // 同 Owner 本地名，自动解析为 my_mod:nova_zombie
    ElitePoints = 3,
    ZombiePoints = 0,                  // 精英形态不携带/不继承僵尸点数（GetZombiePoints 返回0）；升级只消耗独立的 ElitePoints=3
    ZombieWeight = 1000,               // 精英固定权重：入精英池（<=0剔除）；系统2命中后抽选权重=ZombieWeight/ElitePoints
    HealthScale = 2f,
    Behaviour = null,                  // 未填时沿父链继承 NovaBrain
});

// 孙精英：完整命名空间写法，支持多级嵌套
int lord = ModContentRegistry.RegisterZombieArchetype(new ModZombieArchetypeDefinition {
    Id = "nova_lord",
    ParentArchetypeId = "my_mod:nova_elite",
    ElitePoints = 6,
    HealthScale = 3f,
    TintR = 255, TintG = 80, TintB = 80,
});
```

- `ParentArchetypeId` 可写本地名（同 Owner）或完整 `ownerId:localId`；引擎写入 `ParentNamespacedId`。
- 允许任意注册顺序：子级可先于父级注册；父级尚未加载/缺失时该父子关系暂不生效，子级有效基础类型安全回退到自己的 `BaseZombieType`。
- `GetZombieEffectiveBaseType(id)`：沿父链找到最终根原型的原版基础 `ZombieType`；`SpawnZombie` / `SpawnZombieAt` 与 `elite_waves` 允许池解析均使用该有效基础类型。注意 `elite_waves` 系统1/系统2转化还会额外校验“自定义根父原型 Id”一致：挂在自定义原型下的子精英只升级该自定义原型自身的僵尸，不会吃掉底模相同（如 `base=0`）的原版普通僵尸槽位。
- `GetZombieParentArchetypeId(id)`、`GetZombieChildArchetypeIds(parentId)`、`IsZombieArchetypeDescendantOf(id, ancestorId)` 提供父级、直接子级、后代查询。
- 自引用与循环父链（A 父 B、B 父 A、或多跳循环）在注册时抛 `InvalidOperationException`，失败的注册完整回滚。
- 继承规则：**最终基础类型沿父链取根原型；Behaviour 自身为空时沿父链继承最近父级 Behaviour；数值（生命/速度/精英点数/着色/子弹等）默认由子级显式定义，不做自动叠乘或隐式复制**。
- 存档 ModSave v2 的僵尸原型 Kind=2 内容表按命名空间 Id 记录每个原型，父/子/孙均独立映射；读档后无需额外格式即可稳定恢复为当前加载环境中的新数字 Id。
