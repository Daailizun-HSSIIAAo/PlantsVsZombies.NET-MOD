# ResourcePacks（资源包，独立于 Mods）

此目录存放**资源包**源码/示例；资源包仍独立于 `Mods/` 管理，但 MOD 现在也可以在自己的根目录下放置 `assets/` 内置覆盖原版或其它资源（随 MOD 加载生效、卸载失效，见下方说明）：

- `Mods/`：带程序集的 MOD，使用 `Lawn.Modding.*` 注册代码/内容；
- `ResourcePacks/`：纯资源覆盖包（图片、字体、重动画、音效、文本），由 `Lawn.ResourcePacks.ResourcePackManager` 与游戏 UI 管理，不执行代码。

游戏运行目录同级的 `ResourcePacks/` 才会被读取；可在其中放入：

```text
ResourcePacks/
├── pack_id/
│   ├── pack.json
│   └── assets/pvz/{image,font,reanim,sound,text}/...
├── pack_id.zip
└── enabled.json   （管理器自动保存，优先级从高到低）
```

完整格式、逻辑资源 Id、优先级、压缩包、覆盖范围、管理器与 API 见 [docs/RESOURCE_PACK_API.md](../docs/RESOURCE_PACK_API.md)。

Android 设备目录：`/sdcard/Android/data/net.mnjs.pvzcsharp.mod/files/ResourcePacks/`（与 `.../files/Mods/` 同级）。`tools/deploy_mods_android.ps1` 会把本目录下的包推送到该独立目录，不会混入 `Mods/`。

## MOD 内置资源覆盖（与资源包格式相同）

游戏执行目录 `Mods/<modId>/assets/` 下的文件由 MOD 自己携带，不需要 `pack.json`，使用与资源包一致的 `assets/<namespace>/<type>/<文件名>` 布局：

```text
Mods/plant_zombie_plus/
├── PlantZombiePlus.dll
├── mod.json
└── assets/pvz/reanim/zombie.reanim    # 覆盖原版 REANIM_ZOMBIE
```

- 仅在 MOD 成功提交/加载后生效；MOD 卸载、热重载替换、依赖级联卸载或回滚时自动撤销并恢复下层资源/原版资源。
- 使用与资源包相同的逻辑 Id、解析器和覆盖范围；例如 `assets/pvz/reanim/zombie.reanim` 对应 `pvz:reanim/zombie`（原版 `ReanimationType.REANIM_ZOMBIE`），也支持 `assets/pvz/image/`、`assets/pvz/font/`、`assets/pvz/sound/`、`assets/pvz/text/` 及自定义命名空间。
- 外部已启用资源包仍优先于 MOD 内置资源；多个 MOD 同时提供同一逻辑 Id 时，`mod.json` 的 `order` 数值较大者优先，其次按 MOD id 字典序靠前者优先。
- 在资源包管理器中显示为 `mod:<modId>`，名称带「（MOD 内置资源）」，随所属 MOD 启停、不可单独停用或拖动；不会写入 `enabled.json`。
- `tools/build_mod_samples.ps1` 部署示例 MOD 时会同时复制 `art/` 与 `assets/`；`tools/deploy_mods_android.ps1` 同步 MOD 目录下的资源子目录时也会带上 `assets/`。
