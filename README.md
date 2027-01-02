# 植物大战僵尸 MOD 版（PlantsVsZombies.NET Fork）

> **MOD 版 3.0.0** · 基于 [Mewnojs/PlantsVsZombies.NET](https://github.com/Mewnojs/PlantsVsZombies.NET) 的独立维护分支
> 维护者：[@HSSIIAAo](https://github.com/HSSIIAAo) · 仓库：[Daailizun-HSSIIAAo/PlantsVsZombies.NET-MOD](https://github.com/Daailizun-HSSIIAAo/PlantsVsZombies.NET-MOD)

用 C# / MonoGame 重制的《植物大战僵尸》，支持 Windows PC 与 Android。本分支在继承上游代码的基础上，重点加入并完善了**外置 MOD 系统、开发者 API、MOD 菜单、Android 适配与多项界面/玩法修复**，打包为可独立安装的 **MOD 版**。

![Version](https://img.shields.io/badge/version-3.0.0--MOD-blue)
![Platform](https://img.shields.io/badge/platform-Windows%20%7C%20Android-green)
![License](https://img.shields.io/badge/license-MIT-orange)

---

## 目录

- [MOD 版特性](#mod-版特性)
- [下载与安装](#下载与安装)
- [从源码构建](#从源码构建)
- [MOD 开发](#mod-开发)
- [项目结构](#项目结构)
- [已修复的典型问题](#已修复的典型问题)
- [验证与自检](#验证与自检)
- [贡献指南](#贡献指南)
- [上游致谢与许可](#上游致谢与许可)

---

## MOD 版特性

### 1. 完整的外置 MOD 框架

- **外置目录加载**：PC 为游戏执行目录 `Mods/<modId>/`；Android 为 `/sdcard/Android/data/net.mnjs.pvzcsharp.mod/files/Mods/<modId>/`。
- **Android APK 内置 MOD**：由 `tools/android_bundled_mods.txt` 指定的 MOD 与魔法版随 APK 打包，首启/APK 升级时自动解压到上述目录并加载，无需逐个推送；玩家仍可外置追加或替换 MOD，冲突时外置优先。
- **PC 快捷操作**：数字键 `1-9` / `0` 选择当前卡槽页第 1-10 个可见槽位（多页卡槽按当前页映射，同时支持小键盘）；鼠标中键切换「高级暂停」，冻结全部关卡流程与被动表现——植物、僵尸、子弹、小推车、出怪波次、计时、重动画/粒子、阳光漂移与过期、金币旋转淡出、卡牌冷却及槽位机滚动均停止。仅保留玩家主动交互：拖动/选择/种植/铲除、菜单按钮、多形态卡长按，以及玩家亲自点击收集的阳光/金币完成入账（未点击的不会自行移动或消失）。以上仅电脑版提供，Android 暂不支持。
- **两种 MOD 类型**
  - 事件型：仅订阅公开 `ModEvents`，PC/Android 通用，可运行时热重载；
  - 补丁型：PC 使用 Harmony；Android 无 `Reflection.Emit`，由构建期 Cecil 预补丁注入。
- **热重载**：`ModHotReloader` 自动监听 MOD 目录变化，支持手动重载，并按程序集/所有者清理事件、菜单、配置、内容、状态与已注册 Hook。
- **MOD 菜单**：原版选项/暂停菜单内的「MOD 菜单」；支持触屏、分页、搜索、MOD 独立详情页、功能执行与配置项，兼容 `Mods/<modId>/mod_config.ini` 持久化。
- **通用 Hook**
  - `ModHooks`：固定热扩展点 Prefix/Postfix；
  - `ModDynamicHooks` + `tools/ModHooksGen`：DX / GL 构建自动导入 `tools/ModHooksGen/DotNETPvZ.ModHooksGen.targets`（构建后自动注入 bin/obj `LAWN.dll` 并生成 `artifacts/mod_hooks_catalog.json`），Android 构建管线同样自动注入；运行时按 `类型::方法(参数)` 注册；
  - `ModEvents` 覆盖关卡/波次、植物、僵尸、子弹、金币/阳光、绘制、输入、热重载生命周期及阳光生产事件；
  - `ModSaveEvents`（Board 存档/读档）与 `ModProfileEvents`（玩家档案加载/保存/创建/更名/删除/切换）提供宿主级通用事件，详见 [MOD_HOST_EVENTS.md](docs/MOD_HOST_EVENTS.md)。

### 2. 官方开发者 API `add_all`（v2.2.0）与工具包 `add_all_kit`

- **`Mods/Official/API/addAll`**：纯公开 API，不包含具体植物/数值/行为实现。
  - 强类型句柄：`PlantHandle` / `ProjectileHandle` / `ZombieHandle` / `ContentInfo`
  - 流式构建器：`PlantBuilder` / `ProjectileBuilder` / `ZombieBuilder` / `FormBuilder`
  - 统一门面：`AddAll.Content`、`AddAll.Levels`、`AddAll.Scene`
  - API 版本与能力声明、`[AddAllRequiresApi]` 加载前预检
- **`Mods/Official/API/addAllKit`**：编译期工具包（消费者复制 `AddAllKit.dll`）
  - 日志轮转、配置绑定、JSON 作用域存储、生命周期清理、内容校验；
  - 行为配方：`PeriodicFire`、`SunProducer`、`Summoner`、`DamageCap`、`Deathrattle`、`PeriodicProjectile`、`ComposePlant`；
  - 数据驱动内容包 `AddAllKit.ContentPacks`。
- **P0 / P1 / P2 能力**
  - 内容所有者作用域、软停用与稳定数字 Id 墓碑；
  - 统一僵尸伤害 `ModZombieDamageApi`（可改伤害、取消、按来源分类、异常隔离）；
  - 只读实体视图 `ModSceneApi`（植物/僵尸/子弹枚举、行查询、附近查询、范围遍历与受控动作）；
  - 形态查询与直接设置 `GetFormCount / GetFormNames / SetForm`；
  - 出怪注入 `ModSpawnApi.OnSpawning`（可改类型/行/波次/取消）；
- 状态效果系统 `ModStatusRegistry`（僵尸 **与植物** 双实体：刷新/延长/叠层、加速/减速/眩晕、周期伤害、植物回复/减伤、冰冻、临时着色、状态变化事件）；植物用法见 [docs/PLANT_STATUS_API.md](docs/PLANT_STATUS_API.md)；
  - 子弹数据扩展：溅射、穿透、寿命、命中附加状态；
  - 僵尸变形 `TransformZombie`（保留生命百分比、重算上限、重新触发原型 OnSpawn）；
  - 图鉴：自定义植物/僵尸自动进入原版图鉴画廊，支持自定义标题/描述条目；
  - 数据驱动内容包（`schemaVersion` 1/2：v2 在 v1 基础上增加 `art/particles/sounds`，白名单配方、完整校验、dry-run、失败回滚）。

> **资源与界面门面：** 音频门面、自定义美术/粒子/音效注册、MOD 重动画（原生管线与 `art/reanim/*.json` 配方）以及扩展 UI 框架均已实现；字段、语义与示例见 [docs/ART_FX_AUDIO_API.md](docs/ART_FX_AUDIO_API.md)、[docs/UI_API.md](docs/UI_API.md)、[docs/FONT_XNB_API.md](docs/FONT_XNB_API.md)。

### 3. 关卡扩展与自定义入口

- `AddAll.Levels` 支持自定义关卡注册，并可在原版迷你游戏 / 我是僵尸 / 砸罐子入口追加、配置每页卡片数与翻页。
- 新增 `ModLevelRegistry.RegisterEntry` / `AddAll.Levels.RegisterCustomEntry`：
  - 不依赖原版四类选关页，直接在本 MOD 的菜单功能项生成入口；
  - 可配置标题、说明、作用域、是否需要作弊模式、固定关卡 Id 或完全自定义 `OnActivate`；
  - 随 MOD 所有者卸载自动清理。
- 内置示例 `extraLevels` 提供迷你游戏、我是僵尸、砸罐子、冒险模式扩展关卡及「自定义入口：阳光洪流」。

### 4. MOD 版打包标识

| 项目 | 值 |
|---|---|
| 应用显示名称 | 植物大战僵尸MOD版 |
| Android 包名 | `net.mnjs.pvzcsharp.mod` |
| Android versionName | `3.0.0` |
| Android versionCode | `30000` |
| PC 版本 | `3.0.0` |

独立包名可与原版 `net.mnjs.pvzcsharp` 共存，不会覆盖原版存档与外部目录。

### 5. 显示适配与显示设置 API

- `DisplayManager` / `DisplaySettings` / `DisplaySelfTest` 统一管理 `display_settings.json` 的分辨率、全屏、无边框与缩放策略；PC 全屏采用无边框窗口全屏（桌面分辨率）以避免鼠标坐标错位，Android 固定全屏。
- 支持 `Fit` / `Stretch`（默认）/ `Crop` / `Integer` 四种缩放模式，全部绘制、输入逆映射与裁剪统一读取 `ScreenScales`。
- 原版选项菜单新增原生「显示设置」对话框；MOD 可通过 `ModDisplayApi` 读写当前设置、枚举分辨率/缩放模式、订阅 `Changed` 事件并持久化。

---

## 下载与安装

### Android

预编译 APK 会在 [GitHub Releases](https://github.com/Daailizun-HSSIIAAo/PlantsVsZombies.NET-MOD/releases) 发布（若尚未上传，可按下方「从源码构建」生成）。

1. 安装 `植物大战僵尸MOD版` APK。
2. 首次启动后会在应用外部目录创建 `Mods/`。
3. 默认随仓库提供的示例 MOD 可在构建后推送到设备，也可以只安装 APK 体验基础游戏与 MOD 框架。

> 当前构建默认使用调试签名；正式长期分发前建议配置自己的 keystore，并避免把密码/密钥提交到仓库。

### Windows PC

1. 获取 `Assets.zip`（见下方「资源版权说明」）。
2. 将 `Assets.zip` 放在 `LAWN.exe` 同目录，运行时自动解压/加载。
3. 运行 `LAWN.exe`；MOD 目录同级的 `Mods/<modId>/`。
4. 首次运行请在原版「选项」中按需开启作弊模式（部分作弊/调试类 MOD 功能需要）。

### 资源版权说明

《植物大战僵尸》原版美术、音频、字体等素材版权归原权利方所有，**不属于本项目 MIT 许可证授权范围**。公开仓库中用于兼容/开发测试的 `Assets.zip` 仅为方便构建；如需公开发布可分发版本，请先确认你拥有相应素材的分发授权，或仅发布代码/工具并让用户在合法前提下自行准备资源。

---

## 从源码构建

### 环境要求

- Windows 10/11
- .NET SDK 10（Android 工程目标 `net10.0-android`，另需 `dotnet workload install android`；构建工具 `ModPrepatch` / `ModHooksGen` 目标 `net10.0`）
- Android SDK
- PowerShell 7（`pwsh`）
- Android 工程需要先准备 `DotNETPvZ_Android/Assets/`：从仓库根目录复制/解压 `Assets.zip` 的资产内容到该目录

### PC 构建

```powershell
# WindowsDX 版本
dotnet build DotNETPvZ_DX_PC\DotNETPvZ_DX_PC.csproj -c Release

# 或 DesktopGL 版本
dotnet build DotNETPvZ_GL_PC\DotNETPvZ_GL_PC.csproj -c Release
```

DX 产物位于 `bin\Release\net10.0-windows\`，GL 产物位于 `bin\Release\net10.0\`。DX / GL 构建完成后会自动运行 `tools\ModHooksGen`，原地注入 `bin` 与 `obj` 的 `LAWN.dll`（带 `PvZHooksGen` 元数据标记，已注入的增量构建会跳过），并写入完整 Hook 目录 `artifacts\mod_hooks_catalog.json`；`--mod-verify` 会实际执行注入后的动态桥自检。确保运行目录有 `Assets.zip`，并按需将构建出的 `Mods\` 放到该目录。

### 升级后首次启动

DX 需要 .NET 10 Desktop Runtime，GL 的目标框架是 .NET 10。升级时保留旧目录和原有 MOD 配置。新旧程序的完整路径发生变化时，Windows 隔离存储可能分成两个目录。请在第一次启动新版本前关闭游戏，用 PowerShell 7.6 或更高版本预览迁移。下面以 DX 为例。

~~~powershell
$bin = Join-Path $PWD 'DotNETPvZ_DX_PC\bin\Release'
.\tools\Migrate-PvzUserData.ps1 -OldLawnDll "$bin\netcoreapp3.1\LAWN.dll" -NewLawnDll "$bin\net10.0-windows\LAWN.dll" -WhatIf
~~~

核对预览中的来源和目标后去掉 `-WhatIf`。GL 使用 `DotNETPvZ_GL_PC` 和 `net10.0`。工具只将指定的 `docs\userdata` 复制到空目标，校验副本后整体迁入。遇到已有进度会停止，旧数据保留在原位置。可用 `Get-Help .\tools\Migrate-PvzUserData.ps1 -Full` 查看显式目录模式。魔法版的独立档案仍存放在用户文档目录的 userdata 下，具体迁移方式见对应魔法版说明。

### 构建示例与官方 MOD

```powershell
pwsh -NoProfile -File tools\build_mod_samples.ps1
```

脚本默认只构建并部署官方运行 MOD（`modmenu`、`add_all`、`elite_waves`、`head_tuner`、`cheat_debug`）到 PC/GL 输出目录；`Mods\Samples` 下的演示/示例源码（含 `ExtraLevels`）仅保留在 GitHub 供参考，不进入游戏部署。开发自检时可加 `-IncludeSamples` 一并构建部署示例。脚本同时复制消费者需要的额外 DLL（如 `AddAllKit.dll`）与 JSON 数据包。

MOD 自检：

```powershell
# 在 PC 输出目录执行
.\LAWN.exe --mod-verify
# 查看 mod_verify_report.txt、mods_log.txt、Mods\p0_selftest\p0_selftest_log.txt
```

### 验证与压力测试

两端共用 `--mod-verify` 入口，验证时建议使用复制出来的运行目录。配套魔法版可运行 `..\PlantsVsZombies.NET-MagicEdition\install.ps1 -GameRoot $PWD` 部署。依赖它的第三方 MOD 应在 `mod.json` 的 `dependencies` 声明 `magic_edition`，通过 `exportedLibraries` 共享提供方实际引用的 MagicLib，避免创建两份法术注册表。

以下命令从本仓库根目录运行。渲染探针需要可用的图形驱动，只创建离屏设备。

~~~powershell
$game = (Resolve-Path .\DotNETPvZ_DX_PC\bin\Release\net10.0-windows).Path
pwsh -NoProfile -File .\tools\tests\RenderPool.Tests.ps1 -GameDir $game
$probe = Join-Path ([IO.Path]::GetTempPath()) ([guid]::NewGuid().ToString('N'))
dotnet build .\tools\tests\RenderProbe -c Release "-p:GameDir=$game" -o $probe
dotnet "$probe\RenderProbe.dll"
pwsh -NoProfile -File .\tools\tests\Bundle.Tests.ps1
~~~

### Android 完整构建（含 MOD 预补丁）

默认从同级 `PlantsVsZombies.NET-MagicEdition` 构建魔法版，可用 `-MagicRoot` 指定源码目录。`-StageOnly -IncludeSamples` 只生成暂存目录，不会替换 APK 资产、连接 ADB 或安装到设备。将输出的 Stage 路径传给 `tools\tests\Bundle.Tests.ps1 -Stage <目录> -IncludeSamples` 可以验证打包和补丁清单。

```powershell
# 实体手机：替换为 adb devices -l 显示的序列号
pwsh -NoProfile -File tools\build_android_patched.ps1 -Device <手机序列号>

# MuMu 模拟器示例（默认设备即 127.0.0.1:16384）
pwsh -NoProfile -File tools\build_android_patched.ps1
```

管线步骤：构建 MOD → 按 `tools/android_bundled_mods.txt` 收集内置 MOD 到 `DotNETPvZ_Android/Assets/Mods` → `ModPrepatch` 注入补丁型 MOD → `ModHooksGen` 注入全量动态 Hook → 重打包签名 APK → 安装到设备（内置 MOD 随包生效，加 `-IncludeSamples` 才额外推送示例）。

产物：

```text
DotNETPvZ_Android\bin\Release\net10.0-android\net.mnjs.pvzcsharp.mod-Signed.apk
```

仅部署 MOD（不重打 APK）：

```powershell
pwsh -NoProfile -File tools\deploy_mods_android.ps1 -Device <手机序列号>
```

> 直接 `dotnet build` Android 适合只测试事件型 MOD/基础游戏；发布 MOD 版请使用完整 `build_android_patched.ps1` 管线，否则依赖构建期预补丁的 MOD 不会生效。

### 新建 MOD 工程

```powershell
pwsh -NoProfile -File tools\New-Mod.ps1 -Id my_mod -Name "我的MOD" -Depends add_all -WithKit
```

不依赖 `add_all` 的纯事件 MOD 可省略 `-Depends add_all`；`-WithKit` 会引用 `AddAllKit`。

---

## MOD 开发

开始前请阅读：

- [MOD 系统文档](Mods/README.md)
- [AddAll API 介绍](docs/ADD_ALL_API.md)
- [美术/特效/音频/重动画 API](docs/ART_FX_AUDIO_API.md)
- [扩展 UI API](docs/UI_API.md)
- [字体与原生 XNB 重动画 API](docs/FONT_XNB_API.md)
- [植物状态效果 API](docs/PLANT_STATUS_API.md)
- [动画轨道控制 API](docs/ANIM_TRACK_API.md)
- [关卡出怪/精英类型修改 API](docs/LEVEL_SPAWN_API.md)
- [资源包系统 API](docs/RESOURCE_PACK_API.md)
- [精英出怪编排（elite_waves）介绍](docs/ELITE_WAVES.md)
- [MOD 自定义数据存档 API（ModSaveApi）](docs/MOD_SAVE_API.md)
- [宿主通用事件（Board 存档/读档与 Profile 生命周期）](docs/MOD_HOST_EVENTS.md)
- [可选依赖与可选 API 调用（optionalDependencies）](docs/OPTIONAL_DEPENDENCIES.md)
- [引擎服务契约（ModServiceRegistry）](docs/SERVICE_CONTRACTS.md)
- [植物多形态切换体系（三种官方方式 + 第三方扩展）](docs/PLANT_FORM_SWITCHING.md)
- [命名空间化内容与附加形态、存档标号映射](docs/NAMESPACED_CONTENT.md)
- [MOD 防具 API（头饰与手持）](docs/MOD_ARMOR_API.md)
- [MOD 自定义地图 / 场景 API（ModMapRegistry）](docs/MOD_MAP_API.md)
- [MOD 卡槽 API：背景样式（ModSeedPacketStyleRegistry）与数值覆盖（ModSeedPacketStatsRegistry）](docs/MOD_SEED_PACKET_STYLE_API.md)

### 最小事件 MOD 示例

```csharp
using Lawn.Modding;

public static class MyMod
{
    public static void OnModLoaded(ModInfo info)
    {
        ModEvents.PlantProducedSun += (sender, e) =>
        {
            // e.BonusSunDrops 控制额外掉落的阳光数
        };
    }
}
```

事件订阅会在热重载/卸载时由 MOD 框架自动清理。

### 内容数据包示例

`Mods/Samples/ContentPackDemo/content_pack.json` 展示了不写 C# 行为代码、仅通过 JSON 声明内容：

- 子弹（伤害、减速、颜色、视觉复用）
- 植物（花费、生命、冷却、产阳光、周期射击或两者组合）
- 僵尸原型（基础原型、精英点数、生命/速度缩放、周期投掷、单次受伤封顶）

加载入口：`AddAllKit.ContentPacks.LoadFromFile(path, dryRun)` / `LoadFromString(json, dryRun)`。

### 现有官方 API / 官方工具 / 示例 MOD

**官方 API**（`Mods/Official/API/`）：

| MOD | 目录 | 说明 |
|---|---|---|
| `add_all` | `Mods/Official/API/addAll` | 官方纯 API（v2.2.0），不包含具体内容 |
| `add_all_kit` | `Mods/Official/API/addAllKit` | 编译期工具包/行为配方/数据包加载器 |

**官方工具**（`Mods/Official/Tools/`）：

| MOD | 目录 | 说明 |
|---|---|---|
| `modMenu` | `Mods/Official/Tools/modMenu` | 游戏内 MOD 菜单（选项/暂停菜单入口，触屏可用） |
| `head_tuner` | `Mods/Official/Tools/headTuner` | 动画部件可视化调节器：面板可拖动、按僵尸类型筛选部位并实时调偏移/旋转/缩放 |
| `elite_waves` | `Mods/Official/Tools/elite_waves` | 精英怪出怪编排：系统1 按波次预算配平 / 系统2 随机概率，`config.json` 按关卡配置允许池 |
| `cheat_debug` | `Mods/Official/Tools/cheatDebug` | 作弊调试：一键通关/解锁/金币/清怪等 |

**示例 MOD**（`Mods/Samples/`）：

| MOD | 目录 | 说明 |
|---|---|---|
| `extra_levels` | `Mods/Samples/ExtraLevels` | 自定义关卡、原版入口翻页与自定义入口示例（依赖 `add_all`） |
| `add_all_demo` | `Mods/Samples/AddAllDemo` | 新增植物/子弹/僵尸/多形态完整示例 |
| `elite_forms` | `Mods/Samples/EliteFormsDemo` | 精英怪与多形态示例 |
| `content_pack_demo` | `Mods/Samples/ContentPackDemo` | 纯 JSON 数据包示例 |
| `art_fx_demo` | `Mods/Samples/ArtFxDemo` | 美术/粒子特效/音效/重动画示例 |
| `anim_track_demo` | `Mods/Samples/AnimTrackDemo` | 动画轨道控制示例 |
| `armor_demo` | `Mods/Samples/ArmorDemo` | MOD 头饰/手持防具示例 |
| `plant_zombie_plus` | `Mods/Samples/PlantZombiePlus` | 植物僵尸精英与自定义头部动画示例 |
| `plant_status_demo` | `Mods/Samples/PlantStatusDemo` | 植物专属减速状态示例：霜铃花周期对同行相邻植物施加 0.5 倍速迟缓与蓝色着色 |
| `optional_api_demo` | `Mods/Samples/OptionalApiDemo` | 可选依赖示例：`add_all` 存在时调用其共享 API，缺失时安全降级 |
| `sunflower_boost` | `Mods/Samples/SunflowerBoost` | 向日葵产量翻倍（纯事件驱动） |
| `custom_map_demo` | `Mods/Samples/CustomMapDemo` | 自定义地图/场景：9×6 泳池与 7×5 窄屋顶，菜单直接进入 |
| `spell_ui_demo` | `Mods/Samples/SpellUIDemo` | 保留式 `ModPanel` 新 UI 框架示例 |
| `seed_packet_style_demo` | `Mods/Samples/SeedPacketStyleDemo` | 种子包背景样式：图集晴空普通卡、自绘紫卡与向日葵金色卡面 |
| `zombie_damage_log` / `prepatch_probe` / `hot_hooks_demo` / `auto_hooks_demo` | `Mods/Samples/...` | Hook 与预补丁示例 |
| `p0_selftest` | `Mods/Samples/AddAllP0SelfTest` | 108 项 API/热重载/清理自检 |

---

## 项目结构

```text
PlantsVsZombies.NET/
├── DotNETPvZ_DX_PC/          WindowsDX 桌面工程
├── DotNETPvZ_GL_PC/          DesktopGL 桌面工程
├── DotNETPvZ_Android/        Android（.NET 10）工程
├── DotNETPvZ_Shared/         三端共享游戏逻辑与原版 UI
│   ├── Lawn/                 游戏机制、UI、对象
│   ├── Sexy/                 资源、输入、图形与 Widget 基础设施
│   ├── Sexy.TodLib/          动画、渲染、曲线等
│   └── Modding/              MOD 加载器、事件、Hook、内容/关卡/状态/图鉴 API
├── Mods/
│   ├── Official/
│   │   ├── API/              官方 API 与配套工具包
│   │   └── Tools/            官方工具（modMenu、headTuner）
│   ├── Samples/              示例与自检 MOD（含 ExtraLevels）
│   └── README.md             MOD 使用/制作文档
├── docs/                      公开 API 与制作说明文档
│   ├── ADD_ALL_API.md         AddAll API 介绍
│   ├── ELITE_WAVES.md         精英出怪编排说明
│   ├── MOD_SAVE_API.md        MOD 自定义数据存档 API 介绍
│   ├── OPTIONAL_DEPENDENCIES.md 可选依赖与可选 API 调用
│   └── （其余美术/音频/防具/状态/轨道/形态等 API 文档）
├── tools/                    构建、预补丁、Hook 生成、MOD 脚手架与部署脚本
├── Assets.zip                游戏资源包（版权归原权利方，不属于 MIT 授权）
└── LICENSE                   MIT（Copyright © 2021 MnJS）
```

架构上遵循上游设计：

- **Lawn**：游戏规则、关卡、对象、UI 与 MOD 系统；
- **Sexy**：多媒体/资源/输入管理与 Widget 基础；
- **Sexy.TodLib**：动画、粒子、曲线等渲染逻辑。

---

## 已修复的典型问题

- **Android 16 / API 36 启动崩溃**：动态注册 IME 调试接收器在 API 33+ 显式使用 `RECEIVER_NOT_EXPORTED`。
- **手机版向日葵产量翻倍无效**：移除对 Harmony/预注入的依赖，改为 `ModEvents.PlantProducedSun` 纯事件驱动。
- **形态射手多发射一枚原版子弹**：MOD 形态驱动植物只推进射击动画收尾，不再进入原版 `UpdateShooting` 的开火分支。
- **游戏内卡槽翻页按钮无效 / 与翻页条重叠**：修正 Board 局部坐标换算；按屏幕高度与底栏预留空间动态计算每页容量（7 张/页）。
- **选卡界面已选卡槽与游戏内不一致**：选卡界面左侧已选卡槽复用同一分页容量、槽位间距、底栏翻页，并支持循环翻页。
- **自定义植物选中后消失**：选中后仍绘制原位置的暗色占位格；点击命中按连续槽位反查真实 `SeedType`。
- **传送带关卡出现翻页/卡牌堆叠**：传送带模式强制单页无底栏，保留原版 `mY` 纵向槽位基准与 `mOffsetY` 滑入动画。
- **作弊一键通关后点击冒险崩溃**：`Challenge.Init` 对 QuickPlay 模式跳过无效的挑战名称数组索引；自定义冒险改用普通白天模板。
- **MOD 菜单详情长文重复/省略号异常**、Android 关闭 MOD 菜单崩溃等问题已修复。

---

## 验证与自检

- `LAWN.exe --mod-verify`：PC 加载与热重载自检，预期 `结果: PASS`；默认仅加载 **5 个官方运行 MOD**（`modmenu`、`add_all`、`elite_waves`、`head_tuner`、`cheat_debug`）。开发自检可用 `-IncludeSamples` 额外部署示例（含 `extra_levels`）。
- `p0_selftest`：**108 项**断言，覆盖内容注册/句柄/构建器/生命周期/热重载清理、数据包校验、状态/子弹字段、图鉴条目、自定义入口等。
- `--mod-verify` 内置「MOD 自定义存档自检」：**21 项**断言，覆盖存档段往返、全部实体类型、8 个 mMod* 字段还原、开放读取/写入隔离、64KB/256KB/1MB 上限、坏段降级、nextId 修复、卸载清理与 `LevelLoaded` 事件。
- `--mod-verify` 内置「引擎服务契约自检」：覆盖 Typed 服务接口、委托操作、版本/优先级择优、Owner 覆盖与卸载清理。
- `--mod-verify` 内置「关卡名/僵尸着色自检」：4 项，覆盖自定义关卡 HUD 名称查询、自定义冒险主界面 `6-1…6-10 → 7-1…` 逢十进一编号、僵尸原型着色的应用/清除与读档重套。
- `--mod-verify` 内置「植物状态效果 API 自检」：**37 项**断言，覆盖僵尸/植物双实体目标过滤、植物 DoT 与治疗封顶、作用速率 0/0.5/2、最强减伤与 DoT 穿透、事件隔离、着色幂等还原、死亡兜底、owner 清理与视图透传；既有僵尸减速/DoT/冰冻/着色路径同步回归。
- `--mod-verify` 内置「显示设置/自由缩放自检」：85 项断言，覆盖 Fit/Stretch/Crop/Integer 缩放与逆映射、裁剪矩阵、JSON 容错、分辨率筛选与事件隔离。
- `--mod-verify` 内置「扩展 UI 自检」：41 项断言，覆盖主题、面板锚点/拖动/缓存、模态拦截、自绘控件指针与键盘、拖拽、数据列表分页/筛选/排序、文本选区/剪贴板/IME、富文本、关键帧、多边形裁剪、生命周期与 owner 清理。
- `--mod-verify` 内置「动画轨道控制 API 自检」：**30 项**断言，覆盖轨道/渲染组查询、单轨与前缀显隐、ShowOnlyTrack、图像覆写缺失降级、颜色与播放控制、定义级 `ModTrackRule`、僵尸/植物施加、读档重施加、附件挂接/脱离与卸载保持；用法见 [docs/ANIM_TRACK_API.md](docs/ANIM_TRACK_API.md)。
- `anim_track_demo` 示例见 `Mods/Samples/AnimTrackDemo`（仅 GitHub 源码，默认不部署）。
- **`plant_zombie_plus`（植物僵尸加强）示例**见 [Mods/Samples/PlantZombiePlus/README.md](Mods/Samples/PlantZombiePlus/README.md)：纯公开 API 为全部植物僵尸新增铁门(1点)/铁桶(2点)/铁门铁桶(4点)精英，新增六种可发射子弹的植物僵尸（原版僵尸身体 + 对应原版植物头部重动画附件）；图鉴精英默认隐藏、新僵尸默认显示，示例新增僵尸显式隐藏。

**新增僵尸/植物自定义动画：** `ModEntityAnimationApi` + `ModPlantDefinition.Animations` / `ModZombieArchetypeDefinition.Animations` + AddAll `.BodyAnimation(...).AttachAnimation(...)` 支持用 `ModReanimRegistry` 自定义重动画或原版 `ReanimationType` 替换主体、挂接多个附件并设置偏移/缩放/旋转/播放/循环/速度；`AttachmentTrackExists / GetAttachmentTrackNames / PlayAttachmentAnimation` 可单独驱动挂件动画层（如原版投手 `anim_shooting` 投掷动作）；详见 [docs/ANIM_TRACK_API.md](docs/ANIM_TRACK_API.md)。

**自定义子弹抛射：** `ModProjectileDefinition.Lobbed / LobFlightTicks / LobRiseSpeed / LobGravity / LobLandingHeight / LobTargetOffsetX,Y / LobFallbackDistance / InitialRotationDegrees / SpinDegreesPerTick` 与 AddAll `.Lob(...).Spin(...)` 支持抛物线自动瞄准、落地碰撞和自旋动画；详见 [docs/ANIM_TRACK_API.md](docs/ANIM_TRACK_API.md)。

**自定义子弹轨迹：** `ModProjectileDefinition.Trajectory` / `TrajectoryInitialize` / `TrajectoryUpdate`（或 `ModProjectileTrajectory` 子类）+ `ModProjectileContext.OriginX/Y/Z / X/Y/Z / Age / FromZombie` 支持 sin/cos/螺旋等任意函数轨迹，轨迹回调最终坐标后走原版命中/穿透/离屏检测；AddAll 提供 `.Trajectory(...)`。详见 [docs/ANIM_TRACK_API.md](docs/ANIM_TRACK_API.md)。

**关卡点数倍率：** `ModLevelDefinition.ZombiePointsMultiplier / ElitePointsMultiplier` 与 `ModLevelRegistry.RegisterPointMultipliers / ClearPointMultipliers / TryGetEffectivePointMultipliersForContext` 支持自定义关卡与原版关卡分别设置僵尸点数倍率和精英点数倍率；系统1精英预算在僵尸点数乘倍率后按比例计算并保留小数余量，再乘精英点数倍率（总预算倍率=两者相乘，4×4=16），精英造价保持原始1/2/4点。详见 [docs/LEVEL_SPAWN_API.md](docs/LEVEL_SPAWN_API.md)。
- 原生 `.xnb` 重动画并行加载与 MOD 字体注册（SpriteFont XNB + TTF/OTF 运行时栅格化）已实现，详见 [docs/FONT_XNB_API.md](docs/FONT_XNB_API.md)。
- 重动画现已同时支持社区原始 XML `.reanim` 与 PC `.reanim.compiled`（含 MOD `RegisterReanimFromFile` / `LoadNativeReanimFiles` 与资源包覆盖），详见 [docs/ART_FX_AUDIO_API.md](docs/ART_FX_AUDIO_API.md)。
- 关卡出怪/精英类型修改 API：`ModLevelSpawnApi.SetAllowedZombieTypes` 自定义本关允许出怪表（原版加权随机池），`SetZombieTypes / SetWaveZombiePlan(s) / SetEliteTypes` 可针对原版关卡或自定义关卡覆盖普通波次类型、直接指定每波完整出怪列表与精英允许池，支持跨 MOD 修改、优先级与热重载清理，详见 [docs/LEVEL_SPAWN_API.md](docs/LEVEL_SPAWN_API.md)。
- 水路出怪支持 API：`ModPoolSpawnApi` 可让原版 `ZombieType`、自定义僵尸原型及其精英原型在泳池行自然生成并进入泳池状态，支持 `poolOnly`、父原型继承、优先级与热重载清理，详见 [docs/WATER_SPAWN_API.md](docs/WATER_SPAWN_API.md)。
- 自定义格子属性出怪：`ModGridAttributeDefinition.DefaultZombieSpawnAllowed` 可为属性行选择默认允许或默认禁止出怪；`ModGridSpawnApi` 按属性值显式允许/禁止原版僵尸、自定义僵尸与精英原型（支持父链继承、优先级、热重载清理），详见 [docs/WORLD_EXTENSION_API.md](docs/WORLD_EXTENSION_API.md)。
- 独立 **资源包系统**（`ResourcePacks/`，与 `Mods/` 分开）：逻辑资源 Id、优先级与热切换、冲突查看、目录/zip、MOD 图片/字体/音效/重动画覆盖、原版图集/重动画/内置与本地化字体映射、游戏内管理器；已加载 MOD 也可通过自身根目录 `assets/` 随 MOD 生命周期覆盖原版/其它资源（外部资源包优先），详见 [docs/RESOURCE_PACK_API.md](docs/RESOURCE_PACK_API.md)。
- 主界面自定义冒险关卡号统一显示为第 6 章 `6-1、6-2…`；多个 MOD 同时注册冒险模式时点击后弹出按 MOD 分类的选择面板（每页 4 项）。
- `--mod-verify` 内置「命名空间内容/附加形态/读档标号重映射自检」：8 项，覆盖多 MOD 同名内容隔离、附加形态与多形态池合并、存档命名空间表重映射，以及自定义僵尸原型父子精英层级/有效基础类型/Behaviour 继承/循环检测。
- `--mod-verify` 内置「多形态切换体系自检」：**16 项**断言，覆盖恰好三种官方触发器、长按植物切换（短按不切换）、选卡循环/入场形态初始化、第三方统一切换、关卡内卡槽长按只改卡槽不改已种植物、选卡变体序列化、特定形态卡槽背景上下文，以及通用 `FormPool` 的主形态/次形态/长按分支分级切换池与清除回退。
- Android：已在 MuMu 模拟器与 Android 16 实体手机验证完整管线构建、安装启动、MOD 加载与主要 UI 修复。

自行测试时请以实际日志为准：PC 日志位于 `LAWN.exe` 所在输出目录的 `mods_log.txt`、`mod_verify_report.txt` 及 `Mods/<modId>/*_log.txt`；Android 可用 `adb logcat` 查看 `PVZ-MOD` / `PVZ-IME` / `DOTNET` 标签。

---

## 贡献指南

1. 向 MOD 版提交贡献：Fork 本仓库 [Daailizun-HSSIIAAo/PlantsVsZombies.NET-MOD](https://github.com/Daailizun-HSSIIAAo/PlantsVsZombies.NET-MOD) 后提交 PR；若要给官方上游贡献基础游戏改动，请 Fork [Mewnojs/PlantsVsZombies.NET](https://github.com/Mewnojs/PlantsVsZombies.NET)。
2. 新建功能分支，例如 `feat/my-mod` 或 `fix/issue-description`。
3. 遵循解耦原则：优先通过公开 Hook/API 扩展；只有通用扩展接缝才修改游戏源码。
4. 提交前运行 `tools\build_mod_samples.ps1` 与 `LAWN.exe --mod-verify`，涉及 Android 时运行完整管线验证日志。
5. 提交 Pull Request，说明改动目的、测试步骤与日志结果。

问题反馈请尽量附上：

- 设备型号 / Android 版本（或 PC 系统）
- 复现步骤
- `logs` / `logcat` 中崩溃栈
- 已安装 MOD 列表与版本

---

## 上游致谢与许可

- **上游项目**：[Mewnojs/PlantsVsZombies.NET](https://github.com/Mewnojs/PlantsVsZombies.NET)，原移植作者 **MnJS / 2508大帝** 及所有上游贡献者。
- **历史来源**：Gitee 分支上的 Android 适配、MOD 系统与社区贡献者。
- **MOD 版作者**：Daailizun、[@HSSIIAAo](https://github.com/HSSIIAAo)，负责 MOD 版 3.0.0 的 API 完善、打包标识、移动端与 UI 修复。
- **许可**：代码遵循 [MIT License](LICENSE)（Copyright © 2021 MnJS）；请保留原版权声明。
- **素材**：游戏美术、音频、商标等归原权利方所有，不在 MIT 授权范围内。
- **上游交流群**：884792079（原 README 信息，仅供上游社区交流参考）。

---

如果这个 MOD 版对你有帮助，欢迎 Star、提交 Issue 或 PR；也请支持原作者的上游项目。
