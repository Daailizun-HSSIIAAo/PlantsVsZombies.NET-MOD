# 美术 / 特效 / 音频 API 参考

本文覆盖 MOD 自定义美术与绘制、原生粒子配方、轻量粒子与拖尾、音效与音乐、重动画（Reanimation）、MOD 界面，以及声明式 JSON 资源（重动画配方与 addAll 内容包）。API 位于 `DotNETPvZ_Shared/Modding`，外部 MOD 只需引用游戏项目，不需要直接引用 MonoGame 或 Harmony。运行时通过当前 MOD 上下文自动归属；卸载或热重载时由 MOD 加载器按归属清理。

文档以当前源码为准，只描述已经存在的公开类型、字段与行为。

## 可运行示例

- 源码：[`Mods/Samples/ArtFxDemo/ArtFxDemoMod.cs`](../Mods/Samples/ArtFxDemo/ArtFxDemoMod.cs)
- 工程：[`Mods/Samples/ArtFxDemo/ArtFxDemo.csproj`](../Mods/Samples/ArtFxDemo/ArtFxDemo.csproj)
- 资源：[`art/images/fx/star.png`](../Mods/Samples/ArtFxDemo/art/images/fx/star.png)

示例完全由公开 API 写成：注册自有美术、注册原生引擎粒子配方、注册软件粒子爆发、在关卡开始时播放，并在 `UIDraw` 中绘制图片、色块和文字。工程可离线还原和构建：

```powershell
dotnet restore .\Mods\Samples\ArtFxDemo\ArtFxDemo.csproj --source $feed --packages $packages
dotnet build .\Mods\Samples\ArtFxDemo\ArtFxDemo.csproj -c Release --no-restore -p:SkipContentBuild=true -p:EnableMGCBItems=false
```

将 `mod.json`、整个 `art/` 目录与生成的 `ArtFxDemo.dll` 放入游戏目录的 `Mods/art_fx_demo/`。示例已实际部署到 Release 输出做加载与热重载自检。示例源码里的 `Path = "fx/star.png"` 是相对 `art/images/` 的路径。

## 目录与归属约定

MOD 自有的声明式资源都放在 `Mods/<modId>/art/` 下，由注册/加载时的当前 MOD 上下文（`ModContext.CurrentOwnerId`）自动归属。注册表内统一用 `owner:本地id` 作为命名空间键：本地 ID 只在当前 MOD 上下文中有意义，跨 MOD 引用请写 `owner:id`。

| 目录 | 内容 | 注册 / 加载入口 |
| --- | --- | --- |
| `Mods/<id>/art/images/` | PNG/JPEG 图集；`path` 相对此目录 | `ModArtRegistry.RegisterArt`；addAll 内容包 `art[]` |
| `Mods/<id>/art/sounds/` | 短音效 `.wav` / `.mp3` / `.wma`；`path` 相对此目录 | `ModSoundRegistry.RegisterSound`；addAll 内容包 `sounds[]` |
| `Mods/<id>/art/music/` | 短音乐 `.wav` / `.mp3` / `.wma`；`path` 相对此目录 | `ModMusicApi.LoadMusic(id, path)` |
| `Mods/<id>/art/reanim/` | 重动画 JSON 配方（顶层 `*.json`）或原生编译重动画（顶层 `*.xnb`） | `ModReanimRegistry.RegisterReanimFromJson` / `LoadReanimFiles`（JSON）；`RegisterReanimFromXnbFile` / `LoadReanimXnbFiles`（XNB）；addAll 内容包**不含**重动画 |
| `Mods/<id>/art/fonts/` | 字体文件：SpriteFont `.xnb` 或 TrueType/OpenType `.ttf` / `.otf` | `ModFontRegistry.RegisterFontFromXnb` / `RegisterFontFromTrueType` / `LoadFontFiles`；详见 [FONT_XNB_API.md](FONT_XNB_API.md) |

- 试图逃出上述资源目录的路径（`..`、绝对路径等）由资源守卫拒绝。`art/images`、`art/sounds`、`art/music` 不会在启动时被扫描，必须由 MOD 显式注册或加载；`art/reanim/*.json` 提供了批量加载入口，但同样必须由 MOD 在 `OnModLoaded` 中显式调用。
- 重动画的 JSON 配方与原生 XNB 都走独立并行注册表，不放进 addAll 内容包；详见下文「重动画」、「资源 JSON 与 addAll 内容包」以及 [FONT_XNB_API.md](FONT_XNB_API.md)。

## 美术

`ModArtRegistry.RegisterArt(ModArtDefinition)` 注册位于 `Mods/<id>/art/images/` 下的 PNG/JPEG 图集。注册期会严格校验：`Id` 非空且不含非法路径/命名空间字符；`Path` 必须是该目录内相对路径且文件已存在；扩展名只接受 `.png`、`.jpg`、`.jpeg`，文件头必须是可读取的 PNG/JPEG；图片宽高均不超过 2048；设置 `FrameWidth`/`FrameHeight` 时两者必须同时为正并整除图片宽高，`FrameCount` 不得为 0 或超过图集格数。失败抛出 `ArgumentException`，不会留下半注册项。省略帧尺寸时整张图为单帧。重复注册同一 ID 会替换旧定义、让旧句柄失效；旧图在仍被渲染引用时延迟释放。

`UnregisterArt(id)`、`GetArtById(id)`、`TryGetArtById(id, out def)` 用于注销与查询；查询同时接受本地 ID 和 `owner:id`。`RegisterArt` 返回的 `ModArtDefinition` 具有 `OwnerId`、`Id`、`NamespacedId`、`IsActive` 与归一化 `Path`。

```csharp
ModArtRegistry.RegisterArt(new ModArtDefinition
{
    Id = "star", Name = "Star", Path = "fx/star.png",
    FrameWidth = 32, FrameHeight = 32, FrameCount = 4
});
```

绘制前无需手动加载；首次绘制才解码图片。注册后文件被删除、损坏或超出预算时只降级为不绘制并记录日志，不抛出到游戏帧。帧尺寸必须整除整张图，否则注册时即拒绝。

## 绘制

`ModDrawApi` 提供以下接口，坐标是游戏逻辑像素，颜色为 `Sexy.SexyColor`：

- 形状：`FillRect`、`DrawRect`、`DrawOutlineRect`、`DrawLine`、`DrawThickLine`。
- 图片：`DrawImage(artId,x,y,frameIndex)`；需要旋转时使用 `DrawImageRotated`；带色调使用 `DrawImageTinted`；以及 `DrawImageStretched`、`DrawImageCentered`。内置原版 `IMAGE_*` 图集（包含只存在于 `AtlasResources` 的 `IMAGE_RAIN` 等常驻图集）可用 `DrawAtlasImageStretched(imageId,x,y,w,h,tint)` 直接拉伸/着色；`tint` 为预乘 alpha 颜色。
- 程序化软雾：`DrawSoftFog(centerX,centerY,width,height,rotation,tint,variant)` 提交一个由域扭曲 fBm 噪声与椭圆软遮罩生成的云团（4 种变体），没有硬边或圆形轮廓；中心定位、可旋转/非等比缩放，低 alpha 多层漂移叠加可组成雾带，适合血雾、蒸汽、烟尘等。
- 文字：`DrawText` 支持左对齐、描边、阴影；`MeasureTextWidth` / `MeasureTextHeight` 用于布局。
- 状态：`SetAdditiveBlend(bool)`、`SetClipRect(x,y,w,h)`、`ClearClipRect()`、`PushTransform()` / `PopTransform()`、`Translate(dx,dy)` / `TranslateTransform(dx,dy)`、`Scale(sx,sy)` / `ScaleTransform(sx,sy)`。需要单独图片旋转时用 `DrawImageRotated`。

混合、裁剪与变换仅在当前绘制帧有效，每帧结束自动复位。自有美术 ID 自动按当前 MOD 归属解析，也可传 `owner:id`。`DrawImage` 返回是否成功绘制。文字保持引擎本地化字体且不受局部矩阵/裁剪影响；需要旋转或裁剪文字时请使用普通 UI 控件或自行布局。

## 原生粒子配方

`ModParticleRegistry.RegisterParticle(ModParticleDefinition)` 将公开配方装配成游戏自身 `TodParticleDefinition`，所以沿用原版粒子更新与绘制管线。配方包含一个或多个 `ModParticleEmitter`，至少一个有效发射器；`ImageId` 可为自有美术本地 ID，也可为原版 `IMAGE_*` 资源名。`ImageRow`、`ImageCol`、`ImageFrames`、`Animated`、`EmitterType`、各 keyframe 曲线以及 `SpawnMinActive`、`SpawnMaxActive`、`SpawnMaxLaunched`、`EmitterOffsetX/Y`、`EmitterBoxX/Y`、`LaunchSpeed`、`LaunchAngle` 等字段对应引擎发射器设置。

曲线用 `List<ModKeyframe>` 表示，每项含 `Time` 和 `Value`，引擎时间单位为 1/100 秒。注册时会排序并校验非有限数；非法配方抛出 `ArgumentException`/`ArgumentNullException`，失败不会留下半注册项。重复 ID 会停掉旧配方的活跃粒子并替换；注销或卸载会回收其粒子与图片引用。

`ModParticleApi.SpawnParticle(particleId, x, y, renderOrder = 0)` 返回正整数句柄；无可用引擎、配方/图片不可用等情况返回 `0`。`KillParticle(handle)` 与 `IsParticleAlive(handle)` 检查和控制单个实例。**这些调用须在主线程/游戏回调内进行。**

`ModParticleRegistry` 另提供 `UnregisterParticle(id)`、`GetParticleById(id)`、`RemoveParticlesByOwner(ownerId)`。

## 轻量粒子与拖尾

`ModEffects` 保留固定软件粒子实现，适合简单爆发/拖尾，不需要引擎纹理资源。`ModParticleEffectDefinition` 包含 `ImageId`、`FrameIndex`、时长与数量、速度/角度、重力、阻尼、起止尺寸、起止颜色、`EmissionRatePerSecond`、`EmitDurationMs`、`Additive`、`MatchVelocityAngle` 和旋转速度。`EmissionRatePerSecond == 0` 表示爆发；大于 0 表示连续发射。

- `ModEffects.RegisterParticleEffect(def)` / `UnregisterParticleEffect(id)` / `GetParticleEffect(id)` / `GetParticleEffectIds(ownerId)`
- `PlayParticleEffect(id,x,y)`：返回正整数句柄；无对应效果、全空或参数非法则返回 0。
- `StartTrailEffect(id,x,y)`、`UpdateTrailEffect(handle,x,y)`、`StopTrailEffect(handle)`
- `StopEffect(handle)`、`UpdateEffectPosition(handle,x,y)`、`IsEffectAlive(handle)`、`DoesEffectExist(id)`

### 两种粒子 API 如何选

- 需要原版的发射器形状、生命周期曲线、多发射器与与游戏一致的粒子物理：用 `ModParticleRegistry` + `ModParticleApi`。
- 只需要少量有尺寸渐变的星火、拖尾或柔光圆点：用 `ModEffects`，它不依赖游戏内部粒子纹理。

## 音效与音乐

`ModSoundRegistry.RegisterSound(ModSoundDefinition)` 注册位于 `Mods/<id>/art/sounds/` 下的短音效，接受 `.wav`、`.mp3`、`.wma`；路径必须留在该目录内且文件已存在，否则抛 `ArgumentException`。`DefaultVolume` 会被钳制到 `[0,1]` 并拒绝 NaN/Infinity。`Id` 命名规则与美术相同，支持重复注册替换、`UnregisterSound(id)`、`GetSoundById(id)`、`TryGetSoundById(id,out def)`。首次播放才解码，注册后缺失/坏文件只记录日志并保持静默。

`ModAudioApi.Play(soundId, pitch = 1f, volume = 1f)` 走池化播放；`StopAll(soundId = null)` 停止指定音效或全部 MOD 音效（不含音乐）；`IsPlaying(soundId)` 查询是否有该音效的活跃声部。没有可用音频设备时这些调用应安全降级，不破坏 MOD 加载或游戏帧。

### MOD 自定义循环音效（`PlayLoop`）

`ModAudioApi.PlayLoop(soundId, pitch = 1f, volume = 1f)` 用已注册的 MOD 音效（同样支持资源包对 `owner:sound/<local>` 的替换）启动循环播放，返回唯一 `int` 句柄：

- 成功返回大于 `0` 的句柄；未注册、解码失败、无可用音频设备或池已满时返回 `0` 并安全静默（写 `[Sound]` 日志）。
- `ModAudioApi.StopLoop(handle)`：只停止这个循环；首次成功返回 `true`，重复或过期句柄返回 `false`。
- `ModAudioApi.StopLoops(soundId = null)`：停止指定音效的全部循环，`soundId` 为 `null` 时停止全部 MOD 循环；不影响一次性声部。
- `ModAudioApi.PauseLoop(handle)` / `ResumeLoop(handle)`：暂停并保留声部和句柄，恢复后继续循环；无效或已停止句柄返回 `false`。
- `ModAudioApi.IsLoopAlive(handle)`：句柄仍注册（含暂停）时为 `true`；`IsLoopPlaying(handle)`：仅实际正在播放时为 `true`；`IsLoopPaused(handle)`：仅暂停时为 `true`。
- `ModAudioApi.SetLoopVolume(handle, volume)`：实时设置 `0..1` 音量倍率（乘 `DefaultVolume` 与游戏 SFX 音量；NaN/Infinity 按 `0`）。
- `ModAudioApi.SetLoopPitch(handle, pitch)`：实时设置频率倍率，钳制 `0.5..2.0`（NaN/Infinity 按 `1.0`）。
- `ModAudioApi.SetLoopPan(handle, pan)`：实时设置声道平衡 `-1.0`（左）..`1.0`（右），越界钳制，NaN/Infinity 居中。

句柄控制示例：

```csharp
int rainLoop = ModAudioApi.PlayLoop("my_mod:rain_loop", pitch: 1f, volume: 0.6f);
if (rainLoop != 0)
{
    ModAudioApi.SetLoopVolume(rainLoop, 0.3f);
    ModAudioApi.PauseLoop(rainLoop);
    ModAudioApi.ResumeLoop(rainLoop);
    ModAudioApi.StopLoop(rainLoop);
}
```

池与生命周期：循环声部与一次性声部分享总上限 32、每个音效上限 8；循环声部由调用方显式持有，`Play` 等一次性播放只会回收最旧的一次性声部，不会挤掉循环；池满时新循环返回 `0`。`StopAll(...)` 会停止一次性与循环声部；重复 `RegisterSound` 替换、`UnregisterSound`、`RemoveSoundsByOwner`（含卸载/热重载）会停止并失效该音效的循环句柄。`ModAudioApi.Tick` 清理自然结束的一次性声部，暂停中的循环不会被清理。资源包覆盖在创建声部时生效；资源包热切换后旧循环可持续到被停止，新建循环使用新优先级采样。

`ModMusicApi.LoadMusic(id, path)`、`PlayMusic(id, loop = true, fadeInSeconds = 0f)`、`StopMusic(fadeOutSeconds = 0f)`、`PauseMusic()`、`ResumeMusic()`、`SetMusicVolume(volume)`、`UnloadMusic(id)`、`IsMusicPlaying(id)` 提供带淡入/淡出的短音乐循环。`path` 相对 `Mods/<id>/art/music/`，同样接受 `.wav`/`.mp3`/`.wma`；`LoadMusic` 在路径非法、文件不存在或解码失败时返回 `false`。需要切换时先 `StopMusic(...)` 再播放新曲目。

## 重动画（Reanimation）

MOD 重动画复用游戏原生 `Reanimation` / `ReanimationHolder` 管线播放，但定义完全来自 MOD：不修改原版 `ReanimationType` 枚举，也不写入固定长度的 `ReanimatorXnaHelpers.gReanimatorDefArray`。命名空间 `Lawn.Modding`。

定义有两种等价来源：C# 的 `ModReanimRegistry.RegisterReanim(ModReanimDefinition)`，或独立 JSON 配方（`RegisterReanimFromJson` / `LoadReanimFiles`，见「资源 JSON 与 addAll 内容包」）。两者最终走同一套校验、注册表、时间线与原生管线。

### 社区原始 `.reanim` 与 PC `.reanim.compiled`

除 JSON 配方和原生 XNB 外，`ModReanimRegistry` 还支持社区动画工具产出的两种经典格式，并统一进入同一并行原生管线：

| 文件格式 | 内容 | 解析规则 |
| --- | --- | --- |
| `*.reanim` | PopStudio/LibrePvZ 风格的原始 XML 文本（无根包装或带 `<root>` 均可）：`<doScale>`、`<fps>`、`<track><name>…</name><t>…</t></track>`；帧字段 `<x><y><kx><ky><sx><sy><f><a><i><font><text>` | 省略的数值/字符串继承上一帧，首帧默认 `x=0,y=0,kx=0,ky=0,sx=1,sy=1,f=0,a=1`；文本允许裸 `&`；`doScale` 非 0 时对 x/y 按原版比例换算；TV 专有资源路径字段不支持；若扩展为 `.reanim` 但内容是二进制 PC 压缩载荷则自动按编译格式识别 |
| `*.reanim.compiled` | PC 经典 `DefMap` 二进制：`0xDEADFED4` + 声明长度 + zlib + `0xB393B4C0` schema（也接受未压缩裸 `0xB393B4C0` payload） | 12 字节轨道头、44 字节变换（8 个 float：x,y,kx,ky,sx,sy,f,alpha + 12 字节保留）、每帧 image/font/text UTF-8 字符串；缺失哨兵 `-10000`/空字符串按原版规则继承上一帧，`f=-1` 明确隐藏；校验 zlib 头/声明大小/Adler-32/尾随数据/结构尺寸/轨道与帧限制/非有限值 |

`f` 是帧/图集 cel 索引，写入原生 `ReanimatorTransform.mFrame`（`ModReanimFrame.Frame` 可读取；JSON 默认 0；无有效图像/文字的帧仍是 -1）。`image` 保持原版图集 ID（如 `IMAGE_REANIM_*`）或 MOD 美术 ID，可被资源包图片/字体覆盖。经典格式按真实原版数据保真：允许重复轨道名（原版多个 `attacher__` 或叠层部件同名，查找轨道时仍按引擎原规则），允许超过 100 条轨道（最多 256 条；原生 `Reanimation` 的轨道实例数组会按定义轨道数动态扩容，例如 `TreeOfWisdom` 109 条轨道），每轨最多 32767 帧，不施加 60 秒人为总时长上限（长演出如 `Zombie_boss` 可正常加载）；FPS `(0,240]`、文件 ≤32 MB。**不支持 RPLS 增强编译尾随扩展、TV/手机/WP 布局**，此类输入会明确报格式/校验错误。使用真实原版 compiled 文件夹 143 个文件实测全部解析并注册成功。

加载入口（相对 `Mods/<owner>/art/reanim/`）：

```csharp
// 单文件按扩展自动选择：.json / .xnb / .reanim / .reanim.compiled
ModReanimDefinition one = ModReanimRegistry.RegisterReanimFromFile("MyAnim.reanim", "my_anim", dryRun: true);
ModReanimDefinition bin = ModReanimRegistry.RegisterReanimFromFile("MyAnim.reanim.compiled");

// 批量注册所有原生格式（*.xnb、*.reanim、*.reanim.compiled），整批原子校验
ModReanimDefinition[] natives = ModReanimRegistry.LoadNativeReanimFiles();

// JSON 配方仍由既有入口加载，可与上面同时使用
ModReanimDefinition[] json = ModReanimRegistry.LoadReanimFiles();
```

默认本地 ID 会去掉完整后缀：`MyAnim.reanim.compiled` → `MyAnim`（而不是 `MyAnim.reanim`）。资源包中同样自动支持：`assets/<ns>/reanim/MyAnim.reanim`、`MyAnim.reanim.compiled` 都映射到 `<ns>:reanim/MyAnim`；原版替换可用 `pvz:reanim/REANIM_CATTAIL.reanim.compiled` 等。重复加载字节相同幂等，同 ID 内容变化为冲突错误，需先注销/移除旧定义。

### 公共类型

| 类型 | 公开成员 | 说明 |
| --- | --- | --- |
| `ModReanimFrame` | `float Duration`（秒）、`float X, Y`、`float ScaleX = 1f`、`float ScaleY = 1f`、`float SkewX, SkewY`、`float Alpha = 1f`、`float Frame`（原生格式 cel 索引）、`string ImageId`、`string Text`、`string FontId` | 时间线的一帧。`Duration` 为 0 时使用 `1 / Fps`；负数非法（注册/JSON 校验拒绝） |
| `ModReanimTrackDef` | `string Name = ""`、`List<ModReanimFrame> Frames` | 一条具名轨道；多轨道并行播放，以最长者为总时长 |
| `ModReanimDefinition` | `string OwnerId = ""`、`bool IsActive { get; internal set; }`、`string Id = ""`、`string NamespacedId = ""`、`string Name = ""`、`int Fps = 12`、`List<ModReanimTrackDef> Tracks`、`string JsonPath` | 传给 `RegisterReanim` 的定义。`JsonPath` 由 JSON 加载器填写（文件加载时形如 `art/reanim/<file>.json`），用于幂等/冲突判断；C# 注册可留空 |
| `ModReanimInfo` | `int Handle`、`string OwnerId`、`string ReanimId`、`string NamespacedId`、`bool IsAlive`、`bool IsAttachment`、`int RenderOrder`、`float AnimTime` | `TryGetReanim` 返回的存活快照。`ReanimId` 为本地 ID，`AnimTime` 为已播放秒数 |

### 注册、查询与校验

- `ModReanimRegistry.RegisterReanim(ModReanimDefinition)`：校验并注册。`null` 抛 `ArgumentNullException`，非法定义抛 `ArgumentException`，失败不会留下半注册项。返回同一个定义实例；归一化后的 `OwnerId`、`Id`、`NamespacedId`、`IsActive = true` 会回写到该对象。
- `Id` 写本地名（归属当前 MOD 上下文，即 `ModContext.CurrentOwnerId`）或 `owner:本地名`。`fps` / `Fps` 必须是 `(0, 240]` 的整数。
- 注册期只做校验与快照：不要求原生 `ReanimationHolder` 就绪，不解码图片、不构建原生引擎。
- 校验规则：`Fps` ∈ (0, 240]；轨道 1..100 条；轨道名非空且不区分大小写唯一；每条轨道 1..4096 帧；`X/Y/ScaleX/ScaleY/SkewX/SkewY/Alpha/Duration` 必须为有限数；`Duration ≥ 0`；单帧与单轨累计时长均不超过 60 秒；采样后的时间线帧数不超过 4096。
- 注册时深拷贝轨道与帧。注册后修改原 `ModReanimDefinition.Tracks` 或帧对象**不会**影响已注册的重动画；要改内容请重新 `RegisterReanim`（同 ID 显式替换），或先注销再注册。
- 重复注册同一命名空间 ID：旧定义 `IsActive = false`，旧定义的存活实例（含其附着的子重动画）全部结束，旧图片引用释放，然后替换为新定义。
- 查询与注销：`GetReanimById(id)`（不存在返回 `null`）、`TryGetReanimById(id, out def)`、`UnregisterReanim(id)`（不存在返回 `false`）、`RemoveReanimsByOwner(ownerId)`。查询接受本地 ID 或 `owner:id`；注销会结束该定义的存活实例并释放图片引用。

### 时间线语义

- **等长模式**（所有帧 `Duration == 0`）：源帧一一映射到原生时间线，引擎帧率 = `Fps`；多轨道以最长轨道为准，较短轨道播完后保持最后一帧。
- **可变时长模式**（任意一帧 `Duration > 0`）：`Duration == 0` 的帧按 `1 / Fps` 计。采样率 = `max(60, ceil(Fps * 2), ceil(1 / 最短帧时长))`，总帧数 = `ceil(最长轨道总时长 * 采样率)`；采样率或总帧数超过 4096 时注册抛 `ArgumentException`。第 i 帧取 `(i + 0.5) / 总帧数 * 最长总时长` 处所属的源帧；引擎帧率 = 总帧数 / 最长总时长。单帧时长不要小于约 1/60 秒，或缩短总时长，以免超出 4096 帧预算。
- 每帧的 `X/Y` 是逻辑像素位移，`ScaleX/ScaleY`、`SkewX/SkewY`、`Alpha` 原样进入原生 `ReanimatorTransform`。
- 帧内容：`ImageId` 非空时写入图片（已注册美术的 ID——本地 ID 或 `owner:id`——或原版图集资源名，未带 `IMAGE_` 前缀时会自动尝试补上）；`Text` 非空时用 `FontId` 解析引擎字体（缺省 `FONT_CONTINUUMBOLD14OUTLINE`，可用 `FONT_HOUSEOFTERROR16` 等引擎已注册字体 ID）并写入文字。`ImageId` 与 `Text` 可在同一帧同时给出，两者都会写入该帧的变换；只有两者都未解析成功时该帧才不显示内容（`mFrame = -1`）。
- 图片与字体在**首次实例化 / 附着**构建原生引擎时解析。请先注册美术再首次播放。图片解析失败不报错、不阻止注册或播放：该帧保持无图（有 `Text` 仍画文字），且不会自动重试解析，直到定义被重新注册替换。未知字体 ID 同样不报错，但文字帧不显示。
- MOD 实例默认按原生 `REANIM_PLAY_ONCE` 播放一次；公开 API 不提供循环开关。

### 播放实例：AddReanimById / TryGetReanim / KillReanim

- `int ModReanimApi.AddReanimById(string reanimId, int x, int y, int renderOrder = 0)`：在逻辑坐标 `(x, y)` 创建实例，返回正整数句柄；`renderOrder` 透传给原生重动画的绘制顺序。以下情况返回 `0`：定义未注册（静默返回 `0`）、原生 `ReanimationHolder` 尚未就绪（记 `[Reanim] native reanimation holder is not ready`）、原生引擎构建失败或实例化异常（记 `[Reanim]` 日志）。
- `bool ModReanimApi.TryGetReanim(int handle, out ModReanimInfo info)`：仅当实例存在、令牌匹配、仍激活且未死亡时返回 `true` 并给出快照。未知句柄、已 `KillReanim`、已随父级清理、或已自然播放完的句柄返回 `false`。
- `bool ModReanimApi.KillReanim(int handle)`：提前结束。首次成功返回 `true`；未知句柄或已结束（含自然播完）返回 `false`。结束会同时结束附着在该实例上的子重动画；原生 holder 在后续删除队列中回收对象。
- 句柄是正整数递增令牌，极长会话可能回绕复用；不要把它当永久 ID 持久化，用 `TryGetReanim` 确认存活。`PLAY_ONCE` 播完后无需手动 `KillReanim`，句柄自然失效。注册替换、注销、owner 清理或 MOD 卸载后，旧句柄同样失效。

### 轨道附着：AttachReanimToTrackById

`bool ModReanimApi.AttachReanimToTrackById(object parentEntity, string trackName, string reanimId, int dx = 0, int dy = 0)` 把子重动画挂到父实体的某条轨道上，作为附件跟随父重动画播放。

- `parentEntity`：原生 `Reanimation` 实例，或任何暴露 `mBodyReanimID` 字段/属性（public 或 non-public，含基类）的实体对象；原版 `Plant`、`Zombie` 的 `mBodyReanimID` 即为其原生重动画。
- `trackName`：父重动画定义中真实存在的轨道名，大小写敏感精确匹配。
- `reanimId`：要附着播放的子重动画（本地 ID 或 `owner:id`），必须已注册。
- `dx` / `dy`：相对父轨道原点的逻辑像素偏移。
- 子附件继承父实例的 `RenderOrder`，由父重动画驱动与绘制，不进入 `EffectSystem` 的独立更新，也没有可查询句柄（不出现在 `TryGetReanim` 中）。父实例死亡、被 `KillReanim`、被替换/注销或其 MOD 卸载时，子附件随之结束。
- 返回 `false` 的情况：`parentEntity` 为 `null`、`trackName` 为空、父重动画为空或已死亡（没有定义/轨道实例）、轨道名不存在、子定义未注册或构建失败、原生附着失败，或发生异常（记录 `[Reanim] attach failed: ...`）。

### C# 最小示例

下面示例假定同一 MOD 已按「美术」一节的 `RegisterArt` 注册了本地 ID 为 `star` 的美术（未注册也能运行，只是图片帧不显示）。`OnModLoaded` 是 MOD 入口（见 `Mods/README.md`），`OnLevelStarted` 在每关开始时触发。

```csharp
using System.Collections.Generic;
using Lawn.Modding;

public static class SparkReanimDemo
{
    public static void OnModLoaded(ModInfo theInfo)
    {
        ModReanimRegistry.RegisterReanim(new ModReanimDefinition
        {
            Id = "spark", Name = "星火", Fps = 12,
            Tracks = new List<ModReanimTrackDef>
            {
                new ModReanimTrackDef
                {
                    Name = "body",
                    Frames = new List<ModReanimFrame>
                    {
                        new ModReanimFrame { ImageId = "star", X = 0, Y = 0, ScaleX = 1f, ScaleY = 1f, Alpha = 1f, Duration = 0.1f },
                        new ModReanimFrame { ImageId = "star", X = 0, Y = -6f, ScaleX = 1.3f, ScaleY = 1.3f, Alpha = 0.5f, Duration = 0.1f }
                    }
                }
            }
        });
        ModEvents.LevelStarted += OnLevelStarted;
    }

    private static void OnLevelStarted(object theSender, ModBoardEventArgs theArgs)
    {
        int handle = ModReanimApi.AddReanimById("spark", 420, 260, 5);
        ModReanimInfo info;
        if (handle > 0 && ModReanimApi.TryGetReanim(handle, out info))
        {
            // info.OwnerId / info.ReanimId / info.NamespacedId / info.RenderOrder / info.AnimTime
        }
    }
}
```

JSON 配方的最小用法（资源放在 `Mods/<id>/art/reanim/` 下，详见下一节）：

```csharp
public static void OnModLoaded(ModInfo theInfo)
{
    // 校验并注册当前 MOD 的 art/reanim/*.json；单个文件有问题会抛 ArgumentException。
    ModReanimRegistry.LoadReanimFiles();
}
```

### 原生管线边界与线程

- 只新增运行时定义入口：不改原版 `ReanimationType` 枚举，不改变原版 `gReanimatorDefArray` 与原版重动画定义。MOD 重动画没有 `ReanimationType` 数值，原版按类型查表的逻辑看不到它们；请使用 `ModReanimRegistry` / `ModReanimApi`。
- 原生引擎仍负责实例分配（`ReanimationHolder`）、时间推进、变换/附着计算、排序绘制与删除队列回收。MOD 定义按需装配为 `ReanimatorDefinition`（轨道 + 变换帧）后，就是普通的 `Reanimation` 实例。
- 线程：注册、实例化、附着、查询、结束、JSON 加载都必须在主线程 / 游戏回调（`OnModLoaded`、`LevelStarted`、`UIDraw` 等）中调用；不要把引擎 `Reanimation` 对象带到后台线程。
- 卸载与热重载：`ModLoader` 按归属清理，调用 `ModReanimRegistry.RemoveReanimsByOwner(ownerId)`，结束该 MOD 全部重动画实例（含附着子实例）并释放图片引用；该 MOD 的 JSON 配方也需重新加载。

### 重动画自检

给游戏进程加命令行参数 `--mod-verify`：加载全部 MOD 后运行内置自检（无窗口/图形设备也可运行），在输出目录写出 `mod_verify_report.txt` 并在控制台打印结果；全部通过时退出码为 `0`，否则为 `2`。重动画对应报告行：

```
重动画 API 自检: 通过 (N passed, 0 failed)（...）
```

自检覆盖：定义校验与快照隔离、等长与可变时长时间线、原生 holder 成员与推进、句柄/令牌回收与自然播完、替换/注销/owner 清理、轨道附着与父级清理；以及 JSON 配方的 schema 映射、白名单、校验、幂等、dry-run、文件加载与卸载清理。注意自检是无头逻辑验证，不替代实机窗口下的肉眼观感检查。

## 资源 JSON 与 addAll 内容包

MOD 的声明式资源有两套互相独立的 JSON 入口，字段都按白名单校验：

| 用途 | 位置 | 加载入口 | 包含 |
| --- | --- | --- | --- |
| 重动画配方 | `Mods/<id>/art/reanim/*.json`（仅顶层） | `ModReanimRegistry.RegisterReanimFromJson` / `LoadReanimFiles` | 仅重动画定义 |
| addAll 内容包 | 所属 MOD 目录 `Mods/<id>/` 内任意 `.json`（示例：`Mods/Samples/ContentPackDemo/content_pack.json`） | `AddAllKit.ContentPacks.LoadFromFile` / `LoadFromString`（命名空间 `PvZ.Modding.AddAllKit`） | v1：子弹/植物/僵尸；v2 另加 `art` / `particles` / `sounds`；**不含重动画** |

### 重动画 JSON 配方

**入口**

- `ModReanimRegistry.RegisterReanimFromJson(string json)` / `RegisterReanimFromJson(string json, bool dryRun)`：解析并注册一段 JSON（单配方或 `reanims` 批处理），返回**活跃定义**（按负载顺序；已活跃且内容相同的定义返回原对象）。`json == null` 抛 `ArgumentNullException`；其余任何 JSON 语法 / schema / 校验 / 活跃 ID 冲突错误都抛 `ArgumentException`，注册表与活跃实例保持不变。错误消息带 JSON 路径，例如 `Reanim JSON: $.tracks[0].frames[1].x: expected a finite number`、`Reanim JSON: $.tracks[0].frames[0]: unknown field 'foo' (allowed: image, text, font, x, y, scaleX, scaleY, skewX, skewY, alpha, duration)`、`Reanim JSON: $ (id 'foo'): Reanim Fps must be in (0, 240]`。整段负载先全部解析、校验并检查冲突，再统一注册；失败时不会注册任何一项。
- `ModReanimRegistry.LoadReanimFiles(bool dryRun = false)`：加载当前 owner 的 `Mods/<id>/art/reanim/` 下全部顶层 `*.json`（子目录与非 `.json` 忽略；按文件名不区分大小写升序；每个文件上限 4 MiB；按 UTF-8 读取）。文件里的 `JsonPath` 记为 `art/reanim/<file>.json`。整个目录**全有或全无**：任一文件失败（含读文件 / 列目录 IO 失败、文件过大、语法或校验错误）则本次调用一个都不注册并抛 `ArgumentException`，消息形如 `Reanim JSON file 'art/reanim/50_bad.json': JSON syntax error at line 1, position 19: ...`；目录不存在返回空数组。
- `LoadReanimFiles` **不会自动调用**：请在 `OnModLoaded`（或其它处于本 MOD 所有权上下文内的回调）中显式调用。归属取当前 `ModContext`，读取目录为 `Mods/<当前 owner>/art/reanim/`。
- 大小与语法：单个文件 ≤ 4 MiB（4,194,304 字节 / 字符）；负载必须是 JSON 对象；嵌套深度 ≤ 16；允许 `//` 与 `/* */` 注释；同一对象内重复属性名报错；根对象之后只允许空白与注释。

**结构白名单**

单配方根对象：

| 字段 | 类型 | 必填 | 默认 | 说明 |
| --- | --- | --- | --- | --- |
| `id` | string | 是 | — | 本地 ID，非空、不含 `:`；在同一负载/同一批加载中按 `owner:id` 不区分大小写唯一 |
| `name` | string | 否 | 同 `id` | 显示名；省略、`null` 或纯空白时用 `id` |
| `fps` | integer | 否 | `12` | `(0, 240]`；必须是整数（`12.0` 这类整值浮点也接受） |
| `tracks` | array | 是 | — | 1..100 条轨道 |

批处理根对象：`{"reanims": [ 配方, ... ]}`，只允许 `reanims` 一个字段（至少 1 条），不能与配方字段混写。

轨道对象（只允许 `name`、`frames`）：

| 字段 | 类型 | 必填 | 默认 | 说明 |
| --- | --- | --- | --- | --- |
| `name` | string | 是 | — | 非空（首尾空白裁剪）；同一重动画内不区分大小写唯一 |
| `frames` | array | 是 | — | 1..4096 帧 |

帧对象（只允许以下字段）：

| 字段 | 类型 | 必填 | 默认 | 说明 |
| --- | --- | --- | --- | --- |
| `image` | string | 否 | — | 写入 `ImageId`。已注册美术的本地 ID / `owner:id`，或原版图集资源名（不带 `IMAGE_` 前缀时会自动尝试补上） |
| `text` | string | 否 | — | 写入 `Text`；可与 `image` 同时给出（两者都写入同一帧） |
| `font` | string | 否 | 引擎缺省字体 | 写入 `FontId`；省略时构建期用 `FONT_CONTINUUMBOLD14OUTLINE` |
| `x` / `y` | number | 否 | `0` | 逻辑像素位移，写入 `X` / `Y` |
| `scaleX` / `scaleY` | number | 否 | `1` | 写入 `ScaleX` / `ScaleY` |
| `skewX` / `skewY` | number | 否 | `0` | 写入 `SkewX` / `SkewY` |
| `alpha` | number | 否 | `1` | 写入 `Alpha` |
| `duration` | number | 否 | `0` | 写入 `Duration`（秒）；`0` 表示 `1 / fps`，负数报错 |

- 类型严格要求：数值字段必须是 JSON number（不能是字符串），且有限、在 float 范围内；字符串字段必须是 string 或省略/`null`；未知字段报错并列出允许字段。
- `id` 会去除首尾空白；`name` 纯空白视为省略；`image`/`text`/`font` 为空串或 `null` 视为未设置（`image` 在构建期会 Trim，`text` 原样保留；轨道名在快照时 Trim）。

**引用规则**

- `image`：先查美术注册表（本地 ID 归属当前 owner；也可写 `owner:id`），找不到再按原版资源名解析（未带 `IMAGE_` 前缀时自动尝试补上 `IMAGE_`）。图片在首次实例化 / 附着时才解析，因此需先完成 `RegisterArt` 或 addAll `art[]` 的注册，再首次播放该重动画。
- `text` + `font`：字体 ID 为引擎已注册字体；未知名不报错，但文字不显示（同一帧有可用图片时仍显示图片）。
- 重动画之间不互相引用（没有嵌套配方或片段引用）；`reanimId` 只在 `AddReanimById` / `AttachReanimToTrackById` 的调用参数中出现。

**幂等、冲突与 dry-run**

- 同一批（单文件或一次 `LoadReanimFiles` 的多个文件）内出现重复的 `id` 视为错误，整批不注册。
- 同一 `owner:id` 已存在活跃定义时：
  - 内容完全相同（`fps`、`name`、轨道数量与名称、各帧数量以及全部变换/时长/`image`/`text`/`font` 相等），且 `JsonPath` 相同（或任一为空）：视为幂等重复加载，保留现有定义与存活实例，返回现有定义。
  - 内容不同：抛 `ArgumentException`，要求先显式 `UnregisterReanim` / `RemoveReanimsByOwner`（或 C# `RegisterReanim` 显式替换）再加载。JSON 加载不会静默覆盖已有重动画。
  - 内容相同但来自不同文件（两个 `JsonPath` 都非空且不同）：报错，请先注销旧文件定义再换文件加载。
- `dryRun = true`：完整执行语法、白名单、字段校验、引用检查与冲突检查，但不注册任何新定义、不触碰存活实例；通过后新候选返回 `IsActive == false` 的定义（`OwnerId` / `Id` / `NamespacedId` / `JsonPath` 与轨道内容均已填好，可直接检查），已活跃且内容相同的定义按原对象返回；dry-run 返回的候选对象之后真注册时不会被复用（真注册会新建定义）。错误同样以 `ArgumentException` 抛出。
- 回滚：解析/校验/冲突失败的负载不会注册任何新定义；通过校验后的注册是显式替换语义（同 ID 已存在且内容相同则复用，内容不同则预先报错），不会留下半注册状态。

**最小配方**

```json
{
  "id": "spark",
  "name": "星火",
  "fps": 12,
  "tracks": [
    {
      "name": "body",
      "frames": [
        { "image": "star", "x": 0, "y": 0, "scaleX": 1, "scaleY": 1, "alpha": 1, "duration": 0.1 },
        { "image": "star", "x": 0, "y": -6, "scaleX": 1.3, "scaleY": 1.3, "alpha": 0.5, "duration": 0.1 }
      ]
    }
  ]
}
```

**重动画 JSON 自检**：`--mod-verify` 的报告行 `重动画 API 自检: 通过 (N passed, 0 failed)（...）` 中已包含 JSON 配方相关项；目前没有内置的 JSON 配方示例 MOD，可参考 `Mods/Samples/ArtFxDemo`（C# 版）与 `Mods/Samples/ContentPackDemo`（内容包）。

### addAll 内容包（v1 与 v2）

`AddAllKit.ContentPacks.LoadFromFile(path, dryRun = false)` 与 `AddAllKit.ContentPacks.LoadFromString(json, dryRun = false, sourceName = "<string>")` 返回 `ContentPackResult`：

| 成员 | 说明 |
| --- | --- |
| `bool Ok` | `Errors.Count == 0` |
| `bool DryRun` | 是否为 dry-run |
| `List<string> Errors` / `Warnings` | `at` 形式的定位信息，如 `art[0].path: ...` |
| `int Projectiles, Plants, Zombies, Art, Particles, Sounds` | 各数组项数（dry-run 与成功时） |
| `string Summary` | `PASS\|FAIL [dry-run] (projectiles=N, plants=N, zombies=N, errors=N, warnings=N, art=N, particles=N, sounds=N)` |

加载规则：

- 必须在 MOD 自己的程序集里调用（owner 由调用方程序集解析），文件必须位于 `Mods/<id>/` 内，拒绝 `..` 路径段；空路径、越界、不存在、超过 1 MiB 的文件直接返回失败结果（不抛异常）。
- 顶层白名单：`schemaVersion`、`projectiles`、`plants`、`zombies`；仅当 `schemaVersion == 2` 时额外允许 `art`、`particles`、`sounds`。出现其它字段（v1 下写 `art` 等也算未知顶层字段）报 `未知顶层字段: ...`。仅顶层允许以 `_` 开头的注释字段，且会被忽略；嵌套对象里的 `_` 字段同样按未知字段报错。v1 与 v2 的 `projectiles/plants/zombies` 字段完全兼容。
- `schemaVersion` 必填整数，仅接受 `1` 或 `2`。
- `id`：必填非空字符串，≤ 96 字符，只允许字母、数字、`_`、`.`、`-`；在**同一个内容包内所有数组之间**按不区分大小写唯一（例如 `art` 与 `particles` 不能共用同一个 `id`）。
- 嵌套对象未知字段报错 `at: 未知字段 <key>`。数值必须是 JSON number（整数字段要求整值且在 int32 范围）；字符串、布尔类型严格校验。`null` 对可选字段等价于省略，对必填字段报错。
- `dryRun = true`：执行完整语法、白名单、字段校验、引用检查与“已有活跃注册”冲突检查，但不注册任何内容、不改动任何注册表；结果中 `Art/Particles/Sounds` 等计数为“将要注册”的数量。
- 实际加载的注册顺序固定为：`projectiles → plants → zombies → art → particles → sounds`。因此 `art[]` 中声明的美术在同包的 `particles[].emitters[].imageId` 引用时已可用。
- 冲突：任何 `art` / `particles` / `sounds`（以及原有 v1 类别）的 `id` 若已存在活跃注册，整包失败（`已存在活跃注册: <id>`），不会覆盖或热替换；请先注销旧项或换新 ID。
- 回滚：全部校验通过后才开始注册；若注册期间抛出异常（例如某条 `Register*` 抛错），按注册顺序把本次已成功的条目逐项注销（从 `projectiles` 起，用对应的 `Unregister*`；不触碰此前已存在的资源），计数清零并追加 `注册失败并回滚: <msg>`。校验/冲突失败发生在注册前，不会留下半注册状态。

#### `art[]`

| 字段 | 类型 | 必填 | 默认 | 说明 |
| --- | --- | --- | --- | --- |
| `id` | string | 是 | — | 包内唯一 |
| `name` | string | 否 | 同 `id` | 显示名 |
| `path` | string | 是 | — | 相对本 MOD `art/images/` 的路径；校验规则同 `ModArtRegistry.RegisterArt`（存在、PNG/JPEG、≤2048×2048、帧尺寸整除等） |
| `frameWidth` | int | 否 | `0` | 帧宽（像素）；与 `frameHeight` 必须同时为 `0`（不切图）或同时为正；非 0 时须整除图片宽高 |
| `frameHeight` | int | 否 | `0` | 帧高（像素）；非 0 时须整除图片高 |
| `frameCount` | int | 否 | `1` | 帧数（≥ 1）；切图时不得超过 `(图宽/帧宽) × (图高/帧高)` |
| `premultiplyAlpha` | bool | 否 | `true` | 是否预乘 alpha |

#### `particles[]`

| 字段 | 类型 | 必填 | 默认 | 说明 |
| --- | --- | --- | --- | --- |
| `id` | string | 是 | — | 包内唯一 |
| `name` | string | 否 | 同 `id` | 显示名 |
| `emitters` | array | 是 | — | 至少 1 个发射器；每个元素对应一个 `ModParticleEmitter` |

发射器对象字段（全部可选，除 `imageId`；默认值即 `new ModParticleEmitter()` 的初始值）：

| 字段 | 类型 | 默认 | 说明 |
| --- | --- | --- | --- |
| `name` | string | `""` | 发射器名（日志定位用） |
| `imageId` | string | 必填 | 图片 ID：本包 `art[]`、本 MOD 已注册美术（本地 ID 或 `owner:id`），或原版粒子纹理资源名 |
| `imageRow` / `imageCol` | int | `0` / `0` | 图集起始行 / 列 |
| `imageFrames` | int | `1` | 图集动画帧数 |
| `animated` | bool | `false` | 是否按帧动画播放 |
| `emitterType` | string | `"box"` | 白名单：`box`、`circle`、`boxPath`、`circlePath`、`circleEvenSpacing` |
| `spawnMinActive` / `spawnMaxActive` | int | `1` / `64` | 同时活跃粒子数下限 / 上限 |
| `spawnMaxLaunched` | int | `0` | 最大发射总数（0 表示不限，沿用引擎语义） |
| `emitterOffsetX` / `emitterOffsetY` | number | `0` / `0` | 发射器偏移（逻辑像素） |
| `emitterBoxX` / `emitterBoxY` | number | `16` / `16` | 发射区域尺寸（逻辑像素） |
| `launchSpeed` | number | `1` | 初速度系数 |
| `launchAngle` | number | `0` | 发射角度（度） |

关键帧曲线字段（均可省略；值为 `[{ "time": number, "value": number }, ...]` 数组，`time` 为引擎时间单位 1/100 秒，构建时按 `time` 排序，线性插值；空数组时使用引擎默认值）：

| 字段 | 空曲线时的引擎默认值 | 说明 |
| --- | --- | --- |
| `systemDuration` | `0` | 粒子系统持续时长 |
| `crossFadeDuration` | `0` | 淡出时长 |
| `spawnRate` | `0` | 发射速率 |
| `emitterRadius` | `0` | 圆形发射半径 |
| `particleDuration` | `100` | 单粒子存活时长 |
| `systemRed` / `systemGreen` / `systemBlue` / `systemAlpha` | `1` | 颜色与 alpha 乘数 |
| `systemBrightness` | `1` | 亮度乘数 |

- 曲线数组的每一项只允许 `time`、`value` 两个字段，且都必须是有限数值（不能是字符串，拒绝 `NaN` / `Infinity` / 绝对值超过 `1e9`）；未知字段、类型错误或不合法的项都会记录错误并使整个内容包失败，不会静默跳过。`emitterType` 不在白名单、`imageId` 缺失/为空、`emitters` 为空同样使整个内容包失败。
- `imageId` 引用规则：允许本包有效的 `art[]`（同 ID）、本 MOD 已注册的 art、原版资源名（如 `IMAGE_STAR` 或 `STAR`，运行时解析）；**不能**引用其它 owner 的 art（报 `imageId 不能引用其它 owner 的 art: <id>`，但原版资源名不在检查范围）。运行时若图片仍无法解析，构建引擎会记录 `[Particle] image resolution failed for ...` 并跳过该发射器（整条粒子仍注册成功）。
- 完整字段说明与 C# 写法见上文「原生粒子配方」。

#### `sounds[]`

| 字段 | 类型 | 必填 | 默认 | 说明 |
| --- | --- | --- | --- | --- |
| `id` | string | 是 | — | 包内唯一 |
| `name` | string | 否 | 同 `id` | 显示名 |
| `path` | string | 是 | — | 相对本 MOD `art/sounds/` 的路径；接受 `.wav` / `.mp3` / `.wma`，校验同 `ModSoundRegistry.RegisterSound` |
| `defaultVolume` | number | 否 | `1` | 默认音量；解析时拒绝非有限或绝对值超过 `1e9` 的数值，注册时钳制到 `[0,1]` |

#### 内容包示例与 dry-run

```csharp
using Lawn.Modding;
using PvZ.Modding.AddAllKit;

public static void OnModLoaded(ModInfo theInfo)
{
    string json = "{ \"schemaVersion\": 2, \"art\": [ { \"id\": \"star\", \"path\": \"fx/star.png\" } ] }";
    ContentPackResult check = AddAllKit.ContentPacks.LoadFromString(json, dryRun: true, sourceName: "demo.json");
    if (!check.Ok)
    {
        System.Console.WriteLine(check.ToString()); // 逐条打印 [ERROR] / [WARN]
        return;
    }
    ContentPackResult result = AddAllKit.ContentPacks.LoadFromString(json, dryRun: false, sourceName: "demo.json");
    System.Console.WriteLine(result.Summary);    // PASS (projectiles=0, plants=0, zombies=0, errors=0, warnings=0, art=1, particles=0, sounds=0)
    if (!result.Ok)
    {
        System.Console.WriteLine(result.ToString());
    }
}
```

`ContentPackResult.ToString()`（含 `Summary` 与逐条 `[ERROR]` / `[WARN]` 行）适合直接写入日志；`Lawn.Modding.ModDiagnostics` 是内部诊断类，MOD 侧请用 `Console.WriteLine` 或 `AddAllKit.Log.Create("tag")`。可运行参考：`Mods/Samples/ContentPackDemo/`（v1 示例：1 种子弹、2 种植物、1 种僵尸）与 `Mods/Samples/AddAllDemo/`；资源类字段的完整写法见上表，示例内容包尚未加入 `art/particles/sounds`。

## 界面：MOD 叠加 UI、原生对话框与输入接缝

MOD 界面有两套并存的对话框/控件方案，另有一条引擎级触控拖动接缝把原生控件（含原生 MOD 对话框的拖动）接到触摸移动事件上：

| 层 | API | 形态 | 输入优先级 |
| --- | --- | --- | --- |
| 叠加控件 | `ModUIApi` | 自绘控件，画在 `UIDraw` 帧之上，不进入原版控件树 | 最高：先于原生控件与游戏接收触摸/键盘 |
| 叠加模态框 | `ModDialogApi` | 自绘模态对话框（同一时间一个），不进入 `mDialogMap` | 打开时独占触摸与全部按键 |
| 原生对话框 | `ModNativeDialogApi` | 真正的原版 `LawnDialog` + 原生按钮，走 `LawnApp.AddDialog` / 模态栈 / 焦点 | 叠加层未消费时，按原版 `WidgetManager` 规则接收 |

### 叠加 UI 与模态框（ModUIApi / ModDialogApi）

`ModUIApi` 是依附于 `ModEvents.UIDraw` 帧的轻量控件层，不修改原版界面，所有控件与回调都按当前 MOD 自动归属；不调用 `UIDraw` 订阅也能注册控件，但需要游戏帧存在 `UIDraw` 才能显示。输入路由：`WidgetManager.TouchBegan/TouchMoved/TouchEnded` 先交给 `ModUIApi.HandleTouch*`，未消费才继续原生控件；键盘在 `ModEvents.RaiseKeyPressed` 中先交给 `ModUIApi.HandleKey`。命中控件或存在叠加模态框时不会穿透到原版 UI 或原生对话框。

```csharp
int button = ModUIApi.AddButton(new ModButtonSpec
{
    X = 40, Y = 40, Width = 120, Height = 36, Text = "开始",
    OnClick = delegate { ModAudioApi.Play("click"); }
});
int input = ModUIApi.AddTextInput(new ModTextInputSpec
{
    X = 40, Y = 90, Width = 240, Height = 34,
    Placeholder = "输入名字", InitialText = "",
    OnSubmit = delegate(string text) { return text.Length > 0; }
});
ModUIApi.SetWidgetVisible(input, false);
```

- `AddButton(ModButtonSpec)`：`X/Y/Width/Height/Text`、可选 `NormalColor` / `PressedColor`、`OnClick`、`WantsFocus`（默认 `false`）。点击在按下时派发；`WantsFocus = true` 时聚焦后按 `Enter` 也可触发。
- `AddTextInput(ModTextInputSpec)`：`X/Y/Width/Height/Placeholder/InitialText/OnSubmit`；`OnSubmit(string)` 返回 `false` 时保持焦点、返回 `true` 时提交并失焦。用 `FocusOnOpen = true` 指定创建后立即聚焦。
- `AddList(ModListSpec)`：`Title`、`Items`、`RowHeight`、`SelectedIndex`、`OnSelect(int)`；支持触控点击与拖动滚动。
- `RemoveWidget(handle)`、`SetWidgetVisible(handle, visible)`、`ClearWidgetsByOwner(ownerId)` 用于移除与批量清理；不存在/已移除的句柄返回 `false`。
- 控件句柄是正整数；请保存 `Add*` 的返回值用于后续移除或显隐。

叠加模态对话框由 `ModDialogApi` 提供，同一时间只显示一个。`OpenDialog(ModDialogSpec)` 返回正整数句柄，打开新对话框会先清除旧的叠加对话框；`ModDialogSpec` 支持 `Title`、`Width`（默认 480）、`Height`（默认 320，最小 80×70）、`Centered`（默认 `true`）、可选 `ButtonLabels`、`OnButton(int)` 与 `OnDraw(ModDialogContext)`；`CloseDialog(handle)`、`CloseAllByOwner(ownerId)` 可关闭。打开期间触摸与键盘全部由它消费：`Escape` 关闭；按钮点击后先关闭再回调 `OnButton(index)`。`OnDraw` 中的坐标是已经叠加对话框位置（`X + 16, Y + 50`）后的全局坐标，可直接调用 `ModDrawApi` 绘制自定义内容。内置按钮与文本输入使用引擎字体；文本输入聚焦时同时支持键盘（ASCII 可打印字符、退格、Delete、方向键、Home/End、Enter、Escape）与宿主 IME/软键盘提交文本（`ModTextInputApi.HandleCommittedText`），并支持选区、Ctrl+A/C/X/V 剪贴板、多行内部滚动与只读/密码/最大长度约束；需要完整自绘交互时可直接使用 `ModPanel` 与 `ModUIWidgets.AddTextInput`。

### 原生对话框（ModNativeDialogApi）

`ModNativeDialogApi` 打开真正的原版 `LawnDialog`（内部宿主 `ModNativeDialogHost` 不公开），拥有原版贴图、按钮、模态与焦点语义；它与叠加层并存，互不替代。`ModNativeDialogSpec`：

| 字段 | 类型 | 默认 | 说明 |
| --- | --- | --- | --- |
| `Title` | string | `""` | 对话框标题 |
| `Message` | string | `""` | 正文 |
| `ButtonLabels` | string[] | `null` | `null` 或空数组表示无按钮（仅 ESC / 返回关闭）；否则 1..4 个非空白文字 |
| `OnButton` | `Action<int>` | `null` | 按钮回调，参数为按钮下标（0 起） |
| `Width` / `Height` | int | `380` / `180` | 期望尺寸；实际被限制到 `[240, 屏宽 - 16]` × `[150, 屏高 - 16]` 并居中 |
| `Draggable` | bool | `true` | 允许原生拖动（依赖 `WidgetManager.TouchDrag`） |

C# 最小示例：

```csharp
int dialog = ModNativeDialogApi.Open(new ModNativeDialogSpec
{
    Title = "提示", Message = "是否重新开始本关？",
    ButtonLabels = new[] { "确定", "取消" },
    OnButton = delegate(int index) { if (index == 0) { /* 执行操作 */ } }
});
if (dialog == 0)
{
    // 无游戏 App（--mod-verify 无头环境）、无空闲槽位或创建失败
}
// 只允许关闭栈顶：ModNativeDialogApi.Close(dialog);
```

- `ModNativeDialogApi.Open(spec)` 返回正整数句柄，或 `0`（无游戏 App、6 个槽位已满、创建失败；失败记 `[UI] native dialog open failed: ...`）。`null` 抛 `ArgumentNullException`；`Width/Height ≤ 0`、按钮超过 4 个或任一按钮文字为空白抛 `ArgumentException`；缺少真实 MOD 所有权（既非 MOD 程序集调用、也无当前 `ModContext` owner）抛 `InvalidOperationException`。
- 槽位与栈：占用 `Dialogs` 枚举中 `DIALOG_MOD_FIRST..DIALOG_MOD_LAST` 的 6 个保留槽位（`ModNativeDialogApi.SlotCount`），同一时间最多 6 个原生 MOD 对话框，严格后进先出。`OpenCount`、`IsOpen(handle)` 查询状态。
- 关闭：`Close(handle)` 仅当该句柄是当前最上层（模态栈栈顶）的原生 MOD 对话框时成功，否则返回 `false` 且不改变状态；未知或重复关闭返回 `false`。`CloseAllByOwner(ownerId)` 从栈顶连续关闭属于该 owner 的对话框，遇到其他 owner 或非 MOD 模态即停止，返回实际关闭数量。
- 交互：按钮点击**先关闭本对话框，再调用 `OnButton(index)`**；每个对话框的回调至多触发一次，异常被隔离并记入 `[UI]`。`Escape` / 返回键 / `N` 直接关闭且不触发 `OnButton`；`Enter` / `Space` / `Y` 等价于 0 号按钮（仅在存在按钮时）。拖动范围沿用原版对话框边界规则。
- 与人机顺序相关的边界：`LawnApp.KillDialog` 钩子会先自顶向下关闭压在目标之上的原生 MOD 对话框，使 `LawnApp.Shutdown` 的升序关闭循环和任意关闭调用都能安全清理；存在非 MOD 的原生模态对话框压在上面时，拒绝关闭其下的原生 MOD 对话框。
- 卸载 / 热重载：`ModLoader` 调用 `ModNativeDialogApi.CloseAllByOwner(ownerId)`，从栈顶连续关闭该 MOD 的原生对话框。

### 输入接缝：TouchDrag 与键盘路由

- `WidgetManager.TouchBegan` / `TouchMoved` / `TouchEnded` 的入口都先交给 `ModUIApi.HandleTouchBegan/HandleTouchMoved/HandleTouchEnded(x, y)`；返回 `true` 表示叠加层已消费该次触摸，原生控件树不再收到（**overlay 始终优先**）。
- 叠加层未消费时，`TouchMoved` 更新原生鼠标位置后调用新的公开方法 `public bool TouchDrag(_Touch touch)`。它是原生控件唯一的拖动入口：`mLastDownWidget == null` 时返回 `false`；否则把屏幕坐标**一次性**转换为按下控件的局部坐标（按 `GetAbsPos` 平移 `touch.location` 与 `touch.previousLocation`），调用该控件的 `TouchMoved(touch)`；再按指针是否仍在按下控件上维护 `mOverWidget` 的 `MouseEnter` / `MouseLeave`，最后返回 `true`。
- `TouchDrag` 只投递给**原生**控件（原生按钮/滑块/列表以及可拖动的原生 MOD 对话框）；不会投递给叠加 `ModUIApi` 控件——叠加层自己的按下/移动/抬起由 `HandleTouch*` 跟踪，并在命中时于入口消费。
- 键盘：`ModEvents.RaiseKeyPressed` 先交给 `ModUIApi.HandleKey`。叠加模态框打开时吞掉全部按键（`Escape` 关闭）；否则聚焦的叠加输入框消费可打印 ASCII、Backspace、Enter、Escape，聚焦的 `WantsFocus` 按钮消费 Enter；未被消费的按键才继续走原版键盘链（原生模态对话框在获得焦点时处理 ESC/Enter/Space/Y/N 与返回键）。因此叠加层打开时原生对话框收不到这些按键。
- 绘制顺序：`ModEvents.RaiseUIDraw` 每帧先推进音效淡出与清理、重置绘制状态、推进并绘制轻量特效，随后调用 MOD 的 `UIDraw` 订阅回调，最后调用 `ModUIApi.DrawAll`（含叠加模态框）。因此叠加控件画在 MOD 自绘内容之上、原版界面之上。

### 卸载与热重载清理

若 MOD 卸载时未自行清理，加载器 `UnregisterState` 会按归属依次执行（每项独立 try/catch，失败只记 `[ModCleanup] ...` 日志并继续）：`ModUIApi.ClearWidgetsByOwner` → `ModDialogApi.CloseAllByOwner` → `ModNativeDialogApi.CloseAllByOwner` → `ModReanimRegistry.RemoveReanimsByOwner` → `ModParticleRegistry.RemoveParticlesByOwner` → `ModArtRegistry.RemoveArtsByOwner` → `ModEffects.RemoveByOwner` → `ModSoundRegistry.RemoveSoundsByOwner` → `ModMusicApi.UnloadAllByOwner`。

## 诊断日志

严格注册失败会直接抛出参数异常；运行期的资源缺失、坏文件、未注册 ID、播放/绘制失败会写入执行目录的 `mods_log.txt`，类别前缀为 `[Art]`、`[Particle]`、`[Sound]`、`[Music]`、`[Draw]`、`[UI]`、`[Reanim]`。相同类别和相同消息只记录第一次，每类最多 96 条，避免缺失资源时刷屏。Debug 构建同时保留 `Debug.WriteLine` 实时输出。建议的总量预算（图片 32MB/64 个定义、音效 128、音乐 8、原生粒子 64）仅记警告不阻断。`ModDiagnostics` 是内部诊断类；MOD 自己的日志可用 `AddAllKit.Log.Create("tag")`，写到 `Mods/<owner>/<tag>_log.txt` 并在控制台输出。

## 生命周期与线程

- 注册、播放、注销、打开/关闭对话框、加载 JSON 都在主线程调用；不要同时保留并使用旧定义句柄或已失效句柄。
- 热替换语义因入口而异：`RegisterArt` / `RegisterParticle` / `RegisterSound` / `RegisterReanim` 同 ID 为显式替换（旧实例/句柄失效）；`ModReanimRegistry.RegisterReanimFromJson` / `LoadReanimFiles` 对活跃同 ID 采用“内容相同幂等复用、内容不同拒绝”；addAll 内容包对任何已活跃 ID 一律整包拒绝。更新前先注销旧项或换新 ID。
- 通过当前上下文确定的本地 ID 在卸载后失效；跨 MOD 查询请使用 `owner:id`。
- 所有公开注册表与渲染桥在异常边界做了隔离。回调抛异常不会破坏后续渲染或游戏主循环，但 MOD 仍应处理自身的资源缺失。
- 引擎卸载旧版程序集时按「卸载与热重载清理」一节的顺序清理旧归属的叠加控件、叠加模态框、原生对话框、重动画、原生粒子、美术、轻量特效、音效、音乐；自定义画布的旧注册也会随程序集卸载被清理。重动画的 JSON 配方、原生对话框句柄和 addAll 已注册内容都不会跨重载保留，重载后需重新加载。
