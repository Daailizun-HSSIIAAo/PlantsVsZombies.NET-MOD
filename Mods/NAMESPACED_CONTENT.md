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

PC `--mod-verify` 新增「命名空间内容/附加形态/读档标号重映射自检」5 项，覆盖：

- 两个 Owner 注册相同本地名的植物/子弹/僵尸分别得到不同数字与命名空间 Id，限定名可查、裸名歧义失败；
- 多个 Owner 向同一植物附加形态并合并多形态池；
- 同一 Owner 重注册只替换自身贡献；
- 卸载 Owner 只移除其贡献；
- 模拟加载顺序变化后按存档内容表重映射植物 SeedType、形态索引、子弹类型、僵尸原型及系统条目。
