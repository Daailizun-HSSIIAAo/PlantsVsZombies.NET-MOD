# 原生 XNB 重动画与 MOD 字体注册

## 1. 原生 XNB 重动画（并行通道）

`ModReanimRegistry` 在现有 JSON 配方之外增加原生 `.xnb` 读取分支，不写入固定 `gReanimatorDefArray` / `ReanimationType` 表；此外也已支持社区原始 XML `.reanim` 与 PC `.reanim.compiled`，详见 [ART_FX_AUDIO_API.md](ART_FX_AUDIO_API.md)：

```csharp
// 单个文件：路径相对 Mods/<owner>/art/reanim/
ModReanimDefinition def = ModReanimRegistry.RegisterReanimFromXnbFile("Cattail.xnb");
ModReanimDefinition customId = ModReanimRegistry.RegisterReanimFromXnbFile("Cattail.xnb", "my_cattail", dryRun: true);

// 扫描当前 owner 的 art/reanim/*.xnb（顶层、文件名序、先全部解析校验再注册）
ModReanimDefinition[] loaded = ModReanimRegistry.LoadReanimXnbFiles();
```

- 读取 `ContentTypeReader<ReanimatorDefinition>` / `ReanimReader` 的 XNB（XNB version 5，未压缩，无 shared resources）。
- 解析轨道名、优化帧（New / CopyPrevious / Placeholder）、变换、帧图像名、文本/字体名；`doScale` 与原生 Reader 同规则。
- 限制：单文件 ≤32 MB、轨道 1..256、每轨 1..32767 帧（受原生 `ReanimatorTrack.mTransformCount` 的 short 上限约束）、FPS 在 `(0,240]`；不再施加人为 60 秒时长上限；与 legacy 一样允许重复轨道名，原生 `Reanimation` 轨道实例数组按定义轨道数动态扩容（例如 109 轨也可实例化）。损坏、压缩、截断/声明帧数超出剩余字节、错误根类型会被拒绝。
- 默认本地 Id 为文件名（去 `.xnb`），也支持显式本地名/`owner:local`。
- 重复加载相同字节幂等；同一 Id 内容变化为冲突错误，需先 `UnregisterReanim` / `RemoveReanimsByOwner`（与 JSON 配方一致）。
- 帧资源解析：`IMAGE_*` 原版图集优先；也可使用 MOD `ModArtRegistry` 图像；`mFontName` 可引用 MOD 字体或原版字体。资源表尚未加载时会在后续实例化重试解析。
- 进入同一并行 Entry / 令牌 / 自动回收 / `ModReanimInfo` / 附件挂接 / `ModAnimTrackApi` 控制管线：

```csharp
int handle = ModReanimApi.AddReanimById("my_mod:Cattail", x, y, renderOrder);
ModReanimApi.AttachReanimToTrackById(parentEntity, "anim_arm_upper", "my_mod:Cattail", dx, dy);
```

## 2. 字体注册

新增 `ModFontRegistry`。`ModDrawApi.DrawText`、`DrawTextOutlined`、`DrawTextShadow`、`MeasureTextWidth/Height` 及 `ModReanimFrame.FontId` / 原生 XNB 帧的字体名会自动先查 MOD 字体，再回退原版内置字体。

### 路线 A：SpriteFont XNB

```csharp
ModFontDefinition f = ModFontRegistry.RegisterFontFromXnb("my_font.xnb"); // 默认 Id=my_font
```

- 文件位于 `Mods/<owner>/art/fonts/*.xnb`。
- 懒加载 MonoGame `SpriteFont`（首次实际解析/绘制时，需要 GraphicsDevice）；具备多字符/字距/行距。
- 支持预烘焙字体图集，可由内容管线从 TTF 生成；显示中文需字体 XNB 本身包含对应字符。

### 路线 B：TTF / OTF 运行时栅格化

```csharp
ModFontDefinition f = ModFontRegistry.RegisterFontFromTrueType("my_font.ttf", "title", sizePx: 36f);
ModDrawApi.DrawText("自定义字体文本", 20, 20, new Sexy.SexyColor(255,255,255),
    Sexy.TodLib.DrawStringJustification.DS_ALIGN_LEFT, 1f, "my_mod:title");
```

- 文件位于 `Mods/<owner>/art/fonts/*.ttf|*.otf`，`SizePx` 6..256，默认 32。
- 由 `StbTrueTypeSharp`（Unlicense OR MIT）解析 sfnt 轮廓，按 Unicode 码点懒栅格化到预乘 alpha 图集，支持任意 TTF/OTF 中的字符（包括中文/Unicode BMP），带水平字距、kerning、换行。
- 默认 1024×1024 图集页、最多 8 页（约可容纳大量动态字符）；超限安全忽略并记日志。
- 路线B 不依赖游戏内容管线生成 XNB，放下字体文件即可使用。

### 批量扫描与生命周期

```csharp
ModFontDefinition[] fonts = ModFontRegistry.LoadFontFiles(false, theTrueTypeSize: 28f);
ModFontRegistry.GetFontDefinition("my_mod:title");
ModFontRegistry.GetFontDefinitions();
ModFontRegistry.UnregisterFont("title");
ModFontRegistry.RemoveFontsByOwner("my_mod"); // 热重载/卸载自动调用
```

- 扫描 `art/fonts/` 顶层 `*.xnb` / `*.ttf` / `*.otf`，按文件名排序；TTF/OTF 共用 `theTrueTypeSize`。
- 注册期严格校验相对路径（不能逃逸 MOD 目录）、扩展名、文件大小/存在性、XNB/TTF/OTF 魔数与尺寸；解码/栅格失败只记日志不崩溃。
- 卸载释放图集纹理/ContentManager；已拿到的旧 `Font` 引用失效为空绘制/零尺寸，不影响后续注册。
- `ModDrawApi.GetRegisteredFontIds()` 现在同时返回原版可用字体 Id 与当前已注册 MOD 字体 Id。

## 3. 自检

- `原生 XNB 重动画并行加载自检`：**9 passed**（合成 XNB 解析/元数据、dry-run、注册、幂等、变更冲突、坏头/压缩拒绝、109 轨/重复轨道名/4100 帧且超 60 秒扩容回归、注销）。
- `MOD 字体注册表自检`：**7 passed**（dry-run、扩展与尺寸校验、目录扫描、真实 TTF 指标/缩放、owner 卸载清理）；无系统 TTF 的 CI 环境跳过真实指标项。
- PC 实机运行探针：真实 `Cattail.xnb`（14 轨 / 40 帧 / 12fps）解析为 `handle=1`；TTF Arial 与 SpriteFont XNB 同时加载并实际绘制（标题菜单可见 “Hello TTF” 与 “Hello XNB”）。
