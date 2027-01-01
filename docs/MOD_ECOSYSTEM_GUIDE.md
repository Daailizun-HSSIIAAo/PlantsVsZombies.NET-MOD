# MOD 生态指南：打包、安装、数据定义、覆盖与存档兼容

> 适用宿主：`MOD API v1.0`（`schemaVersion: 1`，`content.json schemaVersion: 1`）。
> 原有强类型 C# MOD API、依赖图、`shared` 共享契约库、`ModHotReloader` 与全部内置自检保持不变；本指南描述的清单字段、纯数据 `content.json`、管理器与 CLI 是其上的补强层。

## 1. 快速上手（纯数据 MOD 全流程）

以下命令均在游戏执行目录（`LAWN.exe` 所在目录）执行；DX/GL 同一套代码。

```powershell
# 1) 生成纯数据 MOD 模板（另有 resource / code 两类模板）
.\LAWN.exe --mod-init data Mods\my_first_mod my_first_mod "我的第一个数据 MOD"

# 2) 试运行校验（不注册任何内容，不产生副作用）
.\LAWN.exe --mod-validate Mods\my_first_mod --no-deps

# 3) 打包 ZIP（自动计算并写入 contentHash，打包后自校验）
.\LAWN.exe --mod-pack Mods\my_first_mod dist\my_first_mod.zip

# 4) 校验 ZIP
.\LAWN.exe --mod-validate dist\my_first_mod.zip --no-deps

# 5) 安装：把 ZIP 放入 执行目录\Mods\Import\，打开游戏主菜单「MOD 管理」点“导入”，
#    或使用命令行（等价于加入队列并立即应用）：
.\LAWN.exe --mod-manager import dist\my_first_mod.zip
```

- 纯数据 MOD **不需要 DLL / `assembly`**：加载器不创建 `AssemblyLoadContext`，直接把 `content.json` 解析并注册到宿主既有注册器。
- 管理器应用后执行**热重启**：一次性卸载全部非 `shared` MOD，再按磁盘当前 `enabled`/`order` 重新加载并刷新主菜单，变更无需退出游戏即可生效；`shared` 契约程序集常驻默认上下文无法运行中替换，其停用/卸载/版本或内容哈希变化会拦截热重启并提示完整重启。
- 可参考完整无 DLL 示例：`Mods\Samples\DataContentDemo\`（id `data_content_demo`，含 1 张图、2 植物、1 子弹、1 僵尸、种子包样式、文本与资源）。
- 运行 `LAWN.exe --mod-verify` 可回归全部自检（含「模组生态自检」与「MOD 运行时存档 v7 自检」）。

## 2. `mod.json` 清单

原有字段（`id/name/version/author/description/assembly/order/enabled/shared/dependencies/optionalDependencies/interactions/patchClasses/...`）全部兼容；新增字段全部可选，缺省不改变旧行为。

| 字段 | 类型 | 说明 |
|---|---|---|
| `schemaVersion` | int | 清单模式版本，当前支持 `1`（缺省按 1）；大于宿主支持值报错。 |
| `apiVersion` | string | 需要的 MOD API 版本，格式 `主.次`，宿主当前 `1.0`。 |
| `contentHash` | string | 包内容哈希，格式 `sha256:<64 hex>`；由 `--mod-pack` 计算写入。 |
| `locale` | string | 默认语言/区域（如 `zh-CN`、`en-US`），须形如 `xx` 或 `xx-YY`。 |
| `content` | string | 内容索引相对路径（相对 MOD 目录）；缺省时若目录内存在 `content.json` 则自动识别。 |
| `entry` | string | 可选入口 DLL 的相对路径；须为包内安全相对路径且扩展名为 `.dll`。 |
| `assembly` | string | 仍支持；不得为 `.dll` 以外的可执行扩展名。 |

### 2.1 `apiVersion` 兼容规则

- 宿主版本：`MOD API v1.0`（`ModApiVersionPolicy.HostVersion`）。
- **主版本必须相同**：MOD 声明 `2.0` → 拒绝，错误信息 `MOD 需要 MOD API v2.0，宿主提供 v1.0（主版本不兼容）`。
- **次版本不得高于宿主**：MOD 声明 `1.5` → 拒绝，`…（次版本高于宿主）`。
- **同主版本较低次版本**：接受并给出向后兼容警告（`1.0` 无警告）。
- **格式非法**（如 `one`、`1.2.3`）→ 拒绝，`apiVersion 格式非法`。
- 旧 MOD 未声明 `apiVersion` 时按兼容处理，不报错。
- `AddAllRequiresApi` / `shared` 共享库校验继续有效，与 `apiVersion` 互不替代。

### 2.2 内容哈希

- `contentHash` = `sha256:` + `sha256(规范化清单(去掉 contentHash/enabled/order) + 排序后的包内相对路径与字节)`。
- 因此**启用/禁用、调整加载顺序不会使内容哈希失效**；管理器归档按 `ID + 哈希` 共享存储可稳定命中。
- 篡改 `content.json` 或任一包内文件后，加载器/管理器校验会报 `contentHash 不匹配（内容被篡改或打包后修改）`。

## 3. 校验与限制（`--mod-validate` / `--mod-pack` / 导入）

`ValidateDirectory` / `ValidateZip` 均为 **dry-run**，不写全局注册表。拒绝项与限制：

| 项目 | 规则 / 上限 |
|---|---|
| 路径安全 | 拒绝绝对路径、`..`、盘符、NUL、反斜杠混用等；ZIP 条目穿越报 `路径非法/穿越` |
| ZIP | 拒绝未知压缩方式、ZIP64、条目名重复（大小写不敏感）、中央目录损坏；须含根 `mod.json` |
| 文件数量 | ≤ `4096` 个文件（ZIP 条目含目录项另计上限） |
| 单文件 | ≤ `64 MB`；清单 `mod.json` ≤ `1 MB` |
| 整包 | 解压总体积 ≤ `256 MB`；ZIP 体积超过约 `257 MB` 报错 |
| JSON | 解析必须成功；嵌套深度 ≤ `32` 层 |
| PNG | 文件头 + `IHDR` 合法；宽高 `1..8192`（不得为 0 或超限） |
| 依赖 | 默认按 `Mods/` 下实际已安装 MOD 校验 `dependencies` 版本约束；`--no-deps` 跳过 |
| 清单字段 | 未知字段仅警告（`未知清单字段`）；非法值报错 |
| 内容 | 若存在 `content.json` 一并做字段白名单/类型/范围/引用/随包文件存在性校验 |

退出码：`0` 通过，`2` 失败（输出 `PASS` / `FAIL` 摘要）。`--mod-pack` 写出的 ZIP 会在打包后立即再做一次 ZIP 校验。

## 4. 宿主级 `content.json`

`content.json`（或清单 `content` 指定的文件）由宿主 `ModDataContentLoader` 统一解析，最终转换为 `ModContentRegistry` / `ModArtRegistry` / `ModSoundRegistry` / `ModParticleRegistry` / `ModMapRegistry` / `ModSeedPacketStyleRegistry` 等**既有注册器**，不复制模拟逻辑。

```json
{
  "schemaVersion": 1,
  "namespace": "my_first_mod",
  "locale": "zh-CN",
  "art": [
    { "id": "my_art", "name": "MyArt", "path": "my.png", "frameWidth": 32, "frameHeight": 32, "frameCount": 1 }
  ],
  "projectiles": [
    { "id": "my_bolt", "name": "MyBolt", "visual": 0, "damage": 20, "tint": [120, 200, 255], "visualArtId": "my_art" }
  ],
  "plants": [
    { "id": "my_plant", "name": "MyPlant", "visual": 0, "cost": 100, "maxHealth": 300,
      "shoots": { "projectile": "my_bolt", "every": 120, "shots": 1, "behavior": "periodic_fire" } }
  ],
  "zombies": [
    { "id": "my_zombie", "name": "MyZombie", "base": 0, "elitePoints": 1, "healthScale": 1.1 }
  ],
  "seeds": [ { "id": "my_seed", "name": "MySeed", "artId": "my_art", "frameIndex": 0, "priority": 5 } ],
  "presentation": {
    "views": { "my_plant": { "scale": 1.1, "offsetX": 0, "offsetY": 0, "alpha": 1.0, "layer": 0, "tint": [255, 255, 255] } }
  },
  "resources": [ { "id": "my_note", "path": "assets/my_first_mod/note.txt", "type": "text" } ],
  "text": { "zh-CN": { "my_first_mod.greeting": "你好" } }
}
```

支持的表（均为数组，条目 `id` 本命名空间内唯一）：

- **玩法**：`projectiles`、`plants`、`zombies`、`seeds`、`maps`、`levels`
- **表现**：`art`、`sounds`、`particles`、`presentation.views`（缩放/偏移/透明度/层级/着色）、`presentation.defaults`
- **资源与文本**：`resources`（`image/font/reanim/sound/music/text`，扩展名须与 `type` 匹配，文件必须随包存在）、`text`（按 locale 分组的键值覆盖）
- **可选 `namespace`**：若声明必须等于 MOD `id`（不能借 `namespace` 声明其它命名空间）；未声明时命名空间即 MOD `id`。

校验点（错误信息带表名、ID、字段路径，例如 `plants[bad_plant].cost 超出范围 0..9999（-5）`）：

- 未知字段/未知顶层字段、类型不符、数值越界、`behavior` 仅允许白名单（`periodic_fire` 等）；
- 引用必须指向本包声明或当前已注册内容（`shoots.projectile`、`zombies.throws.projectile`、`seeds.artId`、`maps.backgroundArtId`、`levels.allowedEliteIds`、`visualArtId`、`particles.emitters.imageId` 等）；
- `art` / `sounds` 的 `path` 必须是安全相对路径且对应包内文件存在（`引用的随包文件不存在`）；
- 任一条目失败 → **整个 MOD 回滚**，已注册的条目全部撤销，不覆盖已有定义。

### 4.1 覆盖与合并语义

- 条目 `id` 含冒号时视为完整 ID：`<命名空间>:<本地 ID>`。
  - 命名空间等于自身 MOD `id` → **新增定义**（属于自己的命名空间）。
  - 命名空间不等于自身 MOD `id` → **修改已有定义**（数据定义或已注册的 C# 定义）。
- 合并规则：
  - 对象：逐字段递归合并；`null` 表示**删除该字段**；
  - 列表与标量：**整体替换**；
  - 按启用 MOD 的加载顺序依次应用；两个 MOD 修改同一字段时**后加载者胜**；
  - 覆盖其它命名空间时 `id` 不可修改；跨命名空间引用（未带命名空间的引用）按**原定义所属命名空间**解析。
- C# 注册的定义也可被数据 MOD 覆盖：仅允许白名单字段（植物 `name/visual/cost/maxHealth/refreshTime/alwaysAvailable`；子弹 `name/visual/damage/fromZombie/chill/tint/splashRadius/splashDamage/pierceCount/lifetimeTicks/plantChillTicks/plantButterTicks/ignoreZombieRow`；僵尸 `name/elitePoints/zombiePoints/zombieWeight/healthScale/speedScale/bonusHealth/tint/tintA/description/logicUpdateMultiplier`，且僵尸不允许 `null`），其它字段报 `覆盖 C# 注册的 <表> 定义时不支持修改字段 …`。卸载覆盖 MOD 时恢复 C# 原字段。
- 覆盖不存在的目标报 `覆盖目标不存在（既非已有数据定义，也非已注册的 <表> 定义）`。
- 同一份 MOD 加载失败（字段/引用/命名空间等任一错误）整体回滚，不影响已加载的数据或 C# 定义。

## 5. 资源、文本与语言优先级

| 来源 | 用途 | 解析 |
|---|---|---|
| `Mods/<id>/assets/...` | MOD 自带资源（`content.json` 的 `resources` 声明路径即包内 `assets/...`） | 随 MOD 目录解压，声明后可按全 ID 查询 |
| MOD 注册资源（`resources` / C# 注册） | 统一资源 ID 查询与冲突检查 | 需 `type` 与文件扩展名匹配 |
| 外部 `ResourcePacks/` | 系统级资源包（目录/ZIP、启用顺序、覆盖冲突列表） | 维持既有 `ResourcePacks` 体系，不并入 MOD 目录 |

- `Mods/` 与 `ResourcePacks/` 边界：**`ResourcePacks/` 是系统级资源覆盖包**（无代码、按包启用顺序覆盖内置资源）；**`Mods/` 是模组单元**（可含代码/数据/自带资源）。纯资源 MOD 可以只含 `assets/` 无 `content.json`/DLL，加载器识别为资源 MOD，不创建 ALC。
- 语言规则：`content.json` 或清单声明 `locale` 的**最后一个启用的 MOD** 决定默认语言（`ModTextRegistry.DefaultLocale`）；文本键按覆盖优先级解析，显式指定 locale 时取该语言文本；卸载/回滚该 MOD 时默认语言自动回退到上一个声明者（或 `zh-CN`）。

## 6. 游戏内 MOD 管理器与玩家档案

入口：原版主菜单 **「MOD 管理」** 按钮（宿主原生，不依赖 modMenu）。启动时若有 MOD 加载失败，按钮显示 `MOD 管理 [错误 N]`，不阻断启动；进入后失败项显示错误详情，其它 MOD 正常运行。

- **列表字段**：名称、ID、版本、作者、启用状态、顺序、类型（`code`/`data`/`resource`/`hybrid`）、错误状态；支持搜索/分页。
- **操作**：
  - **导入**：把 ZIP 放入 `Mods/Import/` → 点“导入”（同 ID 作为更新需确认/`--update`）；导入成功后 ZIP 移入 `Mods/Import/imported/`。
  - **更新**：同 ID 的较新归档替换磁盘文件（`import <zip> --update`）。
  - **卸载**：从当前档案移除并删除 `Mods/<id>/`，其它档案仍引用的共享归档保留。
  - **启用/禁用**：写回 `mod.json` 的 `enabled`（内容哈希因剔除 `enabled/order` 保持有效）。
  - **上移/下移**：写回 `mod.json` 的 `order`。
  - **档案**：新建（复制当前档案）/ 切换 / 删除（至少保留一个档案）。
  - **应用**：应用前确认并尽量保存当前关卡；应用后立即执行 `ModHotReloader.HotRestart` 热重启（卸载当前非 `shared` MOD → 按磁盘 `enabled`/`order` 重载 → 重建主菜单），无需重启游戏；若变更涉及 `shared` 契约 MOD（停用/卸载/版本或内容哈希变化），则整体拒绝热重启并在结果中列出需完整重启的原因。CLI `--mod-manager apply` 仍只写盘，下次启动生效。
  - 操作失败保留在 `pending.json`（`LastError` 可见），修复条件后重试即可；单个坏清单不会阻塞其它 MOD。
- **档案与归档**：`Mods/.manager/` 下保存
  - `mod_profiles.json`：每个玩家档案记录各 MOD 的 `id/version/contentHash/kind/目录/启用/顺序`；
  - `pending.json`：待应用操作队列（导入/更新/卸载/启停/排序/切换档案）；
  - `archives/<id>/<hash>.zip`：按 ID + 内容哈希共享存储的归档，切换档案时可按归档恢复缺失 MOD；删除档案清理其记录并删除无引用的归档。
- **首次迁移**：首次运行时以现有 `Mods/*/mod.json` 的 `enabled`/`order` 生成 `default` 档案，旧行为不突变。磁盘与档案不一致时以磁盘实际启用/顺序为准。

命令行等价入口（无 UI，适合脚本/排查）：

```text
LAWN.exe --mod-manager list
LAWN.exe --mod-manager import <zip> [--update]
LAWN.exe --mod-manager uninstall <id>
LAWN.exe --mod-manager enable|disable|move-up|move-down <id>
LAWN.exe --mod-manager apply
LAWN.exe --mod-manager profile-list | profile-create <name> | profile-use <name> | profile-delete <name>
```

## 7. 存档内容指纹（存档段 v7）

棋盘存档写入 MOD 数据段 `SectionVersion = 7`，新增内容指纹块（`ModSaveContentFingerprint`）：

- 记录：**存档协议版本**（`ModSaveContentFingerprint.ProtocolVersion`）、**游戏版本**、**基础内容版本**、以及所有**玩法相关 MOD**（带服务端代码或含玩法定义）的有序条目：`id`、`version`、`digest`、`kind`。
- 判定规则：
  - **纳入**：含入口程序集的代码 MOD；`content.json` 含玩法表（`plants/zombies/projectiles/seeds/maps/levels` 等 `gameplay` 内容）的数据/混合 MOD；
  - **排除**：仅资源/表现/文本/视图（`art/sounds/particles/presentation/resources/text`）的 MOD 与纯资源 MOD。
  - `digest` 优先使用清单 `contentHash`；未声明时对目录内容计算稳定哈希（内容改动 digest 改变）。
- 读档校验 `ValidateLoaded(saved, log)`：
  - 旧存档（无指纹）→ 允许读取并提示 `旧存档`（向后兼容）；
  - 指纹一致 → 静默通过；
  - 不一致 → **返回 false 并拒绝直接继续**，`ConsumeLastFailureDetail()` 给出明确差异（新增/移除/变更的玩法 MOD、加载顺序变化、协议/基础内容差异），由读档流程提示玩家（丢弃/新建/只读检查由宿主策略决定），不静默继续。
- 验收覆盖（见 `ModEcosystemSelfTest`）：增/删/改/调序玩法 MOD 后旧档不兼容；只替换资源包/表现 MOD 仍可读。

## 8. 与既有内容包/示例的关系（兼容路径）

- `Mods/Samples/ContentPackDemo`（`add_all` 的 `AddAllKit.ContentPacks` v1/v2 内容包）**保留为兼容路径**，继续由独立示例自检；宿主级 `content.json` 是其上更通用的宿主原生表格式，新 MOD 建议直接使用 `content.json`。
- 现有全部 C# 示例 MOD 与官方 API MOD 不受影响；`tools\build_mod_samples.ps1` 现同时部署无 DLL 示例 `DataContentDemo`（直接复制清单/`content.json`/`art`/`assets`，不经过 `PvZBundleInstaller`）。
- 官方示例列表见 [Mods/README.md](../Mods/README.md)。

## 9. 开发工具与模板

| 命令 | 说明 |
|---|---|
| `--mod-init data <目录> [id] [显示名]` | 纯数据模板：`mod.json`（含 `content`/`apiVersion`/`locale`）+ `content.json` 最小示例 |
| `--mod-init resource <目录> [id] [显示名]` | 纯资源模板：`mod.json` + `assets/<id>/text/readme.txt` |
| `--mod-init code <目录> [id] [显示名]` | C# 模板：`mod.json`（`assembly=<id>.dll`）+ 入口 `OnModLoaded/OnModUnloading` 源码 |
| `--mod-pack <源目录> <输出.zip>` | 校验并打包，写入 `contentHash`，打包后自校验 |
| `--mod-validate <目录或 ZIP> [--no-deps]` | dry-run 校验并输出摘要（PASS/FAIL、`id`、版本、类型、文件数、哈希、错误/警告） |
| `--mod-verify` | 加载全部 MOD 并运行全部内置自检（含模组生态自检：清单/apiVersion/contentHash、打包校验与篡改、纯数据合并·null 删除·C# 覆盖·回滚·文本语言、存档指纹 v7、管理器导入/更新/启停/排序/档案/归档恢复/失败重试、CLI 模板；以及 MOD 热重启自检：共享契约拦截、全量卸载/重载、磁盘启停/新增/移除生效、幂等） |

单 MOD 测试运行说明：

1. 把 MOD 目录或 ZIP 放进游戏执行目录的 `Mods/`（或 `Mods/Import/` 通过管理器导入）；
2. 运行 `LAWN.exe --mod-verify` 查看加载结果（`MOD 加载: 成功 N 个, 失败 M 个`）与各模块自检；
3. 启动游戏在「MOD 管理」确认状态为已启用；数据 MOD 的内容可用 `ModDataContentLoader.TryGetMergedDefinition` / 日志 `mods_log.txt` 核对；进游戏验证实际效果。

## 10. 当前边界

- `content.json` 当前覆盖高价值表（植物/僵尸/子弹/种子/地图/关卡/表现视图/资源/文本）；商店、成就、图鉴、动画定义（`animations` 字段当前仅保留、不生效）等仍走既有强类型 API。
- 数据层只转换到既有注册器；`ContentPackDemo`/`add_all` 内容包与 `content.json` 两套白名单并存（后者为宿主原生，前者保持兼容）。
- 管理器应用后默认热重启生效；`shared: true` 共享契约程序集常驻默认 ALC 无法运行中替换，涉及它们的启停/更新仍需完整重启；热重启期间忽略文件监听的重复事件，失败项保留在 `pending.json` 可重试。
- C# MOD 的编译打包仍走各自 csproj（`--mod-pack` 只负责校验与归档，不编译源码）。
- Android 端读取同一套清单与 `content.json`；管理器 UI 与归档路径使用平台 MOD 根目录。
