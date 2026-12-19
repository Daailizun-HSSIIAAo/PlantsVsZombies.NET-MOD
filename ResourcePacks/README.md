# ResourcePacks（资源包，独立于 Mods）

此目录存放**资源包**源码/示例；它与 `Mods/` 完全分开：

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
