# PVZ 动画系统审查报告

> 审查范围：`DotNETPvZ_Shared` 动画引擎核心（`Sexy.TodLib`）、实体驱动层（`Zombie`/`Plant`/`Projectile`）、效果系统、MOD 扩展层（`Modding`）及配套文档/示例。
> 审查方式：只读审查，未改动任何代码。
> 关联文档：[ANIM_TRACK_API.md](ANIM_TRACK_API.md)、[ART_FX_AUDIO_API.md](ART_FX_AUDIO_API.md)

---

## 一、总体架构：五层管线

本项目的动画系统是经典的**骨骼式重动画（Reanimation）系统**，源自 PopCap 原版 Sexy App Framework 的移植，共五层：

| 层 | 核心类 | 职责 |
|---|---|---|
| ① 资源/定义层 | `Sexy.TodLib/ReanimatorDefinition.cs`、`ReanimatorTrack.cs`、`ReanimatorTransform.cs`、`ReanimReader.cs` | 从 XNB `.reanim` 文件反序列化动画"定义"（只读、共享、全局注册） |
| ② 运行时实例层 | `Sexy.TodLib/Reanimation.cs`、`ReanimatorTrackInstance.cs` | 每个实体持有的动画"实例"：播放时间、循环状态、每轨道运行时状态 |
| ③ 托管/效果系统层 | `Sexy.TodLib/EffectSystem.cs`、`ReanimationHolder.cs`、`Attachment.cs` | 顶层动画的分配/更新/回收；附件（挂件）树 |
| ④ 实体驱动层 | `Lawn/System/Objects/Zombie/Zombie.cs`、`Lawn/System/Objects/Plant/Plant.cs`、`Lawn/UI/ReanimationWidget.cs` | 游戏逻辑每 tick 驱动动画播放、按渲染组绘制 |
| ⑤ MOD 扩展层 | `Modding/ModReanimRegistry.cs`、`ModEntityAnimationApi.cs`、`ModAnimTrackApi.cs` | 自定义重动画注册（JSON/XNB/legacy）、实体动画绑定、轨道运行时控制 |

**核心思想**：动画不是逐像素的序列帧图片，而是"**多条轨道（骨骼）× 每轨道多帧关键姿态**"。每帧只记录一张图片的**变换矩阵参数**（位移/缩放/斜切/透明度）+ 用哪张图。播放时在相邻关键帧之间线性插值，组合成矩阵后绘制。这就是为什么原版几百个动画资源只有几十 MB——图片是共享的图集部件。

---

## 二、具体机制

### 2.1 数据结构：定义 vs 实例

**定义层（全局共享，按 `ReanimationType` 枚举索引）**

```
ReanimatorDefinition
 ├─ mFPS: float              // 原生帧率，通常 12
 ├─ mTrackCount: short       // 轨道数
 ├─ mTracks: ReanimatorTrack[]
 │    ├─ mName: string       // 轨道名，如 "anim_idle"、"anim_cone"、"zombie_flaghand"
 │    ├─ IsAttacher: bool    // 名字以 "attacher__" 开头 → 纯挂点轨道（不绘制图像，只作附件锚点）
 │    └─ mTransforms: ReanimatorTransform[]   // 该轨道的逐帧关键姿态
 │         ├─ mTransX/mTransY      // 位移（逻辑像素）
 │         ├─ mScaleX/mScaleY      // 缩放（可负值镜像）
 │         ├─ mSkewX/mSkewY        // 斜切（度）→ 预计算 mSkewXCos/Sin、mSkewYCos/Sin
 │         ├─ mAlpha               // 透明度 0~1
 │         ├─ mFrame               // 序列帧索引（图集内帧号；<0 表示该帧隐藏）
 │         ├─ mImage/mImageName    // 绘制的图片（从图集解析）
 │         ├─ mFont/mFontName/mText // 文字帧（如伤害数字）
 │         └─（占位符 -99999 = "继承上一帧"，加载时由 ReanimationFillInMissingData 填充）
 └─ mReanimAtlas             // 私有图集（ReanimAtlas）
```

加载流程：

1. `ResourceManager.LoadReanimation` → XNB `ContentTypeReader`（`ReanimReader`）反序列化；
2. `ReanimatorXnaHelpers.ReanimationFillInMissingData` 把 `-99999`（`DEFAULT_FIELD_PLACEHOLDER`）占位符逐轨道"向前填充"（缺省字段沿用上一帧值，大幅压缩文件体积）；
3. 预计算斜切三角函数（cos/sin）；
4. `ExtractImages()` 按名字从 `AtlasResources` 图集解析出 `Image` 引用；
5. 存入全局数组 `gReanimatorDefArray`（按 `ReanimationType` 枚举下标，共 119 槽）。

**实例层（每个实体一份，对象池复用）**

```
Reanimation（一次播放会话）
 ├─ mDefinition              // 指向共享定义
 ├─ mTrackInstances: 固定100槽数组   // 与定义轨道一一对应的运行时状态
 ├─ mAnimTime: float         // 当前播放时间（秒），每 tick +1/100 × mAnimRate
 ├─ mAnimRate: float         // 播放速率（帧/秒），默认取定义 FPS
 ├─ mLoopType / mLoopCount   // 循环模式与已循环次数
 ├─ mFrameStart/mFrameCount  // 当前播放的轨道帧区间
 ├─ mFrameBasePose: short    // 基础姿态帧（附件对齐用，-1=无，-2=NO_BASE_POSE）
 ├─ mClip / 裁剪矩形          // 裁剪（水生植物入水、僵尸下水等）
 ├─ mColorOverride / mExtraAdditiveColor / mExtraOverlayColor  // 三条颜色通道
 ├─ mIsAttachment            // true=不作为顶层独立更新（由父附件树驱动）
 ├─ mRenderOrder / mDead / mActive / mReanimationHolder
 └─ mModToken                // MOD 自定义重动画令牌（对象池复用身份校验）

ReanimatorTrackInstance（每轨道运行时状态，固定100槽）
 ├─ mRenderGroup: int        // -1=隐藏，0=普通，4~8=Boss 分层（见 2.4）
 ├─ mBlendCounter/mBlendTime/mBlendTransform  // 动画切换混合
 ├─ mShakeOverride/mShakeX/mShakeY            // 轨道抖动偏移
 ├─ mAttachmentID: Attachment  // 该轨道挂的附件树
 ├─ mImageOverride: Image    // 运行时换图（防具受损换图等）
 ├─ mTrackColor: SexyColor   // 单轨道着色
 ├─ mIgnoreClipRect / mTruncateDisappearingFrames（默认 true）
 ├─ mIgnoreColorOverride / mIgnoreExtraAdditiveColor  // 轨道级颜色豁免
 └─ mModHasTransformOverride + mModOffsetX/Y、mModRotationDegrees、mModScaleX/Y
                                                 // MOD 运行时轨道变换调节（不入存档，池复用自动清除）
```

### 2.2 时间推进与帧插值

- 引擎更新率固定 `SECONDS_PER_UPDATE = 1/100` 秒/tick（`ReanimatorXnaHelpers`）。
- `Reanimation.Update()` 每 tick：`UpdateBlend()` → `mAnimTime += 0.01 × mAnimRate` → 按循环类型处理越界 → `SetFramesForLayer` 已设定区间内循环。
- `GetFrameTime()` 把秒换算成 `mAnimFrameBeforeInt` / `mAnimFrameAfterInt` / `mFraction`（0~1 插值系数）。
- `GetTransformAtTime()` 对前后两个关键帧的 X/Y/Scale/Skew/Alpha/Frame **逐字段线性插值**，合成当前姿态；`GetCurrentTransform` 再经 `ReanimatorTrackInstance` 的抖动、MOD 变换叠加后返回。
- 斜切在加载期已预计算 cos/sin，绘制时 `MatrixFromTransform` 组装 2D 矩阵（位移×缩放×斜切），配合 `SexyTransform2D`/`Matrix` 完成变换绘制。

### 2.3 循环类型（`ReanimLoopType`）

| 枚举值 | 行为 |
|---|---|
| `REANIM_LOOP` | 无限循环（`mLoopCount` 累加） |
| `REANIM_LOOP_FULL_LAST_FRAME` | 循环，但播放到最后一帧才回头（首帧不重播） |
| `REANIM_PLAY_ONCE` | 播一次后死亡（`mDead=true`，如爆炸特效） |
| `REANIM_PLAY_ONCE_AND_HOLD` | 播一次后**停在最后一帧**（僵尸死亡、豌豆射手发射后保持） |
| `REANIM_PLAY_ONCE_FULL_LAST_FRAME` | 播一次（含完整末帧）后死亡 |
| `REANIM_PLAY_ONCE_FULL_LAST_FRAME_AND_HOLD` | 播一次（含完整末帧）后保持 |

`PlayReanim(trackName, loopType, blendTicks, animRate)` 是组合入口：可带混合时间（tick）与速率覆盖，然后 `SetFramesForLayer` 切轨。

### 2.4 渲染组与绘制顺序

- **轨道显隐/分层全靠 `mRenderGroup`**：`-1`（`RENDER_GROUP_HIDDEN`）= 不绘制；`0` = 普通层；Boss 僵尸用 `4~8`（`RENDER_GROUP_BOSS_BACK_LEG` 等）实现前后腿/手臂分层。
- `Zombie.SetupReanimLayers` 按僵尸类型批量设组：默认隐藏 `anim_cone`/`anim_bucket`/`anim_screendoor`/`Zombie_flaghand`/`anim_tongue` 等防具/配件轨道，路障僵尸只开 `anim_cone`，铁桶只开 `anim_bucket`，撑杆/小鬼各有专门处理。**防具受损换图**则是 `SetImageOverride`（如 catapult 木杆换受损图）。
- 实体间顺序由 `mRenderOrder` 决定（植物按行列算 `CalcRenderOrder`，僵尸按 y 排序），同实体内按 RenderGroup 分组绘制：`Zombie.DrawReanim(g, drawPos, baseRenderGroup)` 逐轨道取当前矩阵绘制。
- **裁剪**：`mClip` + 裁剪矩形 + `mIgnoreClipRect`；`mTruncateDisappearingFrames`（默认开）让轨道在"消失帧"（`mFrame<0`）处截断——典型场景是水生植物入水时只画水面以上部分。
- `Constants.S = 0.8f` / `IS = 1.25f` 是逻辑像素（800×600 设计分辨率）与引擎像素的换算因子，`AllocReanimation` 时坐标乘 `S`，MOD API 读轨道局部偏移时乘 `IS` 还原。

### 2.5 附件（挂件）系统

这是 PVZ 动画的精髓——**部件树**：

- 一个 `Attachment` 最多挂 16 个 `AttachEffect`，类型四种：`EFFECT_REANIM`（子重动画）、`EFFECT_PARTICLE`（粒子）、`EFFECT_TRAIL`（拖尾）、`EFFECT_ATTACHMENT`（附件嵌套附件）。
- 挂接口：`Reanimation.AttachToAnotherReanimation(ref parent, trackName)` —— 在父重动画的指定轨道上创建附件，把子重动画标为 `mIsAttachment=true` 加入父的轨道实例（`mAttachmentID`）。
- 跟随机制：父轨道每帧的姿态矩阵经 `Attachment.SetMatrix` 合成到子重动画的 `mOverlayMatrix`（父轨道矩阵 × 附件偏移矩阵）。子重动画**只推进自己的动画时间**，位置/缩放/旋转完全跟随挂点轨道——所以豌豆射手的"头"挂在茎轨道 `anim_stem` 上，茎摇摆时头自动跟着摆。
- 典型用例（`Plant.cs` 初始化）：豌豆/寒冰/双发射手 = 主体（茎+叶）+ 独立头部重动画挂在 `anim_stem`；三发射手 = 主体 + 三个头分别挂 `anim_head1/2/3`；分裂射手挂 `anim_idle`。僵尸侧：普通防具（锥桶/铁桶）是**主体内的轨道**（用渲染组切换），而旗帜手、特殊头（`mSpecialHeadReanimID`）、植物头僵尸（`Zombie_head` 附件）是**附件**。
- 更新驱动：顶层附件由 `EffectSystem.Update()` 更新；挂在实体上的附件树由实体每帧调 `Attachment.Update()` 驱动（子节点死亡自动从数组移除并回收）。

### 2.6 颜色与特效通道

| 通道 | 字段 | 说明 |
|---|---|---|
| 整体着色 | `mColorOverride` | 逐像素乘色（冰冻发蓝、魅惑发紫、植物受击闪红都走这里；注意：植物每帧重套状态着色，`SetColorOverride` 可能被下一帧覆盖） |
| 加色混合 | `mExtraAdditiveColor` + `mEnableExtraAdditiveDraw` | 发光/叠加效果 |
| 叠加混合 | `mExtraOverlayColor` + `mEnableExtraOverlayDraw` | overlay 模式着色 |
| 单轨道色 | `ReanimatorTrackInstance.mTrackColor` | 只染某条轨道（如单独给路障上色） |
| 轨道豁免 | `mIgnoreColorOverride` / `mIgnoreExtraAdditiveColor` | 某轨道不受整体色影响 |
| 滤镜 | `mFilterEffect`（`FilterEffectType`） | 整体滤镜效果 |
| 抖动 | `mShakeOverride/mShakeX/mShakeY` | 轨道级随机抖动（僵尸受伤/投石车震动，见 `UpdateReanim` 里 `RandRangeFloat`） |

### 2.7 对象池与生命周期

所有热点对象都走静态栈池，零 GC 压力：

- `Reanimation.PreallocateMemory()` 预分配 1000 个；`ReanimatorTrackInstance` 10000 个；`ReanimatorTransform` 1000 个；`Attachment` 500 个。
- 获取：`GetNewReanimation()` 弹栈；归还：`PrepareForReuse()` → `Reset()`（清全部字段、回收子对象）→ 压栈。
- 死亡流程：`LawnApp.RemoveReanimation(ref id)` → `ReanimationDie()` → `mDead=true` → 下一个 `EffectSystem.ProcessDeleteQueue()` 统一回收。
- 实体侧用 `ReanimationTryToGet`（带 `mActive` 校验）防悬空引用；`ReanimationGet` 用于确定存活的绘制路径。

### 2.8 实体如何驱动动画（以僵尸为例）

`Zombie.Update()` 每 tick：

1. `UpdateReanim()`：取主体重动画 → 按状态机切轨（`PlayZombieReanim(ref trackId, loopType, blendTicks, animRate)`）：行走 `anim_walk`、进食 `anim_eat`、死亡 `anim_dying`（`REANIM_PLAY_ONCE_AND_HOLD`）、被拽倒 `anim_arm_pull` 等；同时处理投石车换图、震屏抖动、黄油轨道显隐（`zombie_butter` 被黄油命中时显示）。
2. 相位（`ZombiePhase`）驱动：如蹦极僵尸 `PHASE_BUNGEE_AT_BOTTOM` → 播 `anim_idle` 并把 `mAnimTime` 直接设到 0.5s 跳To动画中段。
3. 绘制：`DrawReanim` 按渲染组逐轨绘制；`GetTrackPosition(ref trackName, ...)` 可取任意轨道当前屏幕坐标——用于在头部位置生成黄油/子弹/伤害数字等。

植物侧（`Plant.cs`）：种下时 `AddReanimation` 创建主体（`REANIM_LOOP`、随机 `mAnimRate` 10~15 防同步、切到 `anim_idle`），按品种再挂头部/闪烁/光照/睡眠等附加重动画；`mBlinkCountdown` 到时切 `anim_blink` 轨道。

---

## 三、动画类的参数与方法速查

### 3.1 `Reanimation` 关键方法（`Sexy.TodLib/Reanimation.cs`，1634 行）

**初始化/生命周期**

| 方法 | 说明 |
|---|---|
| `ReanimationInitialize(x, y, definitionIndex)` | 按全局定义数组下标初始化，建 100 轨道实例 |
| `ReanimationInitializeType(x, y, ReanimationType)` | 按枚举初始化（先 `ReanimationFillArray` 填充 `gReanimationParamArray`） |
| `ReanimationInitializeMod(x, y, definition, modToken)` | MOD 自定义定义初始化（带令牌，池复用防串号） |
| `ReanimationDie()` / `ReanimationDelete()` | 标记死亡 / 彻底释放轨道实例引用 |
| `PrepareForReuse()` / `GetNewReanimation()` | 池归还 / 池获取 |

**播放控制**

| 方法 | 说明 |
|---|---|
| `PlayReanim(trackName, loopType, blendTicks, animRate)` | 组合入口：可选混合+变速+切轨 |
| `SetFramesForLayer(trackName)` / `SetFramesForLayerName(name)` | 切到指定轨道播放；轨道不存在则回退首轨 |
| `SetFrames(frameStart, frameCount)` | 直接设帧区间 |
| `SetFrameBasePose(pose)` | 设基础姿态帧（附件对齐基准） |
| `StartBlend(blendTime)` | 开始混合过渡（tick 为单位） |
| `SetAnimRate` / `mLoopType` / `mLoopCount`（公开字段） | 变速/循环模式 |

**查询**

| 方法 | 说明 |
|---|---|
| `TrackExists(name)` / `FindTrackIndex(name)` / `GetTrackNames()` | 轨道存在性/下标/全部轨道名（大小写不敏感） |
| `IsTrackShowing(name)` | 该轨道当前帧是否可见（`mFrame >= 0`） |
| `GetCurrentTransform(trackIndex, out transform, free)` | 取某轨道当前插值姿态（记得 `PrepareForReuse` 归还） |
| `GetCurrentTrackImage(trackName)` | 取轨道当前图片 |
| `GetTrackPosition(ref trackName, out x, out y)` | 轨道当前屏幕坐标（生成特效/子弹用） |
| `GetFramesForLayer(name, out start, out count)` | 轨道有效帧区间（跳过隐藏帧） |
| `GetX()/GetY()/SetPosition()/SetY()` | 位置 |

**渲染/外观**

| 方法 | 说明 |
|---|---|
| `AssignRenderGroupToTrack(name, group)` / `AssignRenderGroupToPrefix(prefix, group)` | 单轨/前缀批量设渲染组（-1 隐藏） |
| `SetImageOverride(trackName, image)` / `GetImageOverride` | 运行时换图 |
| `SetTruncateDisappearingFrames(name, bool)` | 消失帧截断开关（空名=全部轨道） |
| `SetColorOverride(color)` / `ResetColorOverride()` | 整体着色 |
| `EnableExtraAdditiveColor()` / `EnableExtraOverlayColor()` 等 | 加色/叠加通道 |
| `SetClipRect(rect)` / `RemoveClipRect()` / `mClip` | 裁剪 |
| `Draw(g)` / `GetCurrentMatrix()` | 绘制 / 取当前合成矩阵 |

**附件**

| 方法 | 说明 |
|---|---|
| `AttachToAnotherReanimation(ref parent, trackName)` | 把自己挂到父重动画的指定轨道 |
| `DetachFromParentReanimation()` / `RemoveAttachment(trackName)` | 解除挂接 / 移除轨道附件 |
| `ResetAttachmentTransforms()` | 复位附件变换 |

### 3.2 `ReanimatorTrackInstance` 参数

见 2.1 表格：`mRenderGroup`、混合三件套、抖动、`mAttachmentID`、`mImageOverride`、`mTrackColor`、`mIgnoreClipRect`、`mTruncateDisappearingFrames`、颜色豁免位、MOD 变换五件套（`mModOffsetX/Y`、`mModRotationDegrees`、`mModScaleX/Y` + `mModHasTransformOverride`）。

### 3.3 MOD 扩展层参数

**`ModEntityAnimationBinding`**（`Modding/ModEntityAnimationApi.cs`）：`ReanimationId`（自定义 Id 或原版 `REANIM_*` 名）、`ParentTrack`（空=换主体，非空=挂附件）、`OffsetX/Y`、`ScaleX/Y`（负值镜像）、`RotationDegrees`、`PlayTrack`、`LoopType`、`AnimRate`（0=原生 FPS）。

**`ModTrackRule`**（`Modding/ModAnimTrackApi.cs`）：声明式轨道规则——`TrackName`/`TrackPrefix`（二选一，大小写不敏感）、`Hide`、`RenderGroup`、`ImageOverrideId`、`PlayLoopType`、`BlendTicks`、`AnimRate`、`TrackColor`。在刷出/种植/变形/读档恢复时自动施加。

**`ModReanimDefinition` / `ModReanimTrackDef` / `ModReanimFrame`**（`Modding/ModReanimRegistry.cs`）：自定义重动画配方——`Id/Name/Fps/Tracks`；帧含 `Duration`（秒，0=1/Fps）、`X/Y/ScaleX/Y/SkewX/Y/Alpha/Frame/ImageId/Text/FontId`。

---

## 四、如何制作一个新动画

### 路线 A：JSON 配方（推荐，纯数据、可热载）

**第 1 步 — 写 JSON**（放 `Mods/<你的mod>/art/reanim/xxx.json`，或在 `OnModLoaded` 里调 `RegisterReanimFromJson`）。结构白名单（详见 [ART_FX_AUDIO_API.md](ART_FX_AUDIO_API.md)「重动画 JSON 配方」节）：

```json
{
  "id": "frost_knight_body",
  "name": "霜甲僵尸主体",
  "fps": 12,
  "tracks": [
    { "name": "anim_idle", "frames": [
        { "image": "zombie_body", "x": 0, "y": 0, "duration": 0.1 },
        { "image": "zombie_body", "x": 1, "y": -2, "duration": 0.1 } ] },
    { "name": "anim_head_socket", "frames": [
        { "x": 0, "y": -40, "duration": 0.1 } ] }
  ]
}
```

要点：

- `image` 先查本 MOD `RegisterArt` 注册的美术 Id（支持帧切图），再回退原版图集名（不带 `IMAGE_` 前缀会自动补）；**图片必须先注册再播放**。
- 帧字段只允许 `image/text/font/x/y/scaleX/scaleY/skewX/skewY/alpha/duration`，未知字段报错；`duration` 为秒，0 = `1/fps`。
- 轨道名是语义约定：想要被实体状态机自动识别，用 `anim_idle`/`anim_walk`/`anim_eat`；想当附件挂点，用 `attacher__` 前缀或自定义名（如 `anim_head_socket`）。
- 批处理：根对象 `{"reanims": [...]}`；目录加载用 `LoadReanimFiles()`（全有或全无，需在 MOD 所有权上下文内显式调用）。
- 支持 `//` 与 `/* */` 注释；同 Id 内容相同=幂等复用，内容不同=报错（需先 `UnregisterReanim`）。

**第 2 步 — 绑定到实体**。定义级（僵尸/植物原型）：

```csharp
ModZombieArchetypeDefinition def = new ModZombieArchetypeDefinition
{
    Id = "frost_knight", Name = "霜甲僵尸", BaseZombieType = 0,
    Animations = new List<ModEntityAnimationBinding>
    {
        // ParentTrack 为空 → 替换主体（保留存活对象/位置/渲染顺序）
        new ModEntityAnimationBinding { ReanimationId = "frost_knight_body", PlayTrack = "anim_idle" },
        // ParentTrack 非空 → 作为附件挂到主体轨道（可引用原版 REANIM_SNOWPEA 等）
        new ModEntityAnimationBinding
        {
            ParentTrack = "anim_head_socket", ReanimationId = "REANIM_SNOWPEA",
            OffsetX = 65, OffsetY = -8, ScaleX = -1f, PlayTrack = "anim_head_idle"
        }
    },
    TrackRules = new List<ModTrackRule>   // 可选：声明式轨道规则
    {
        new ModTrackRule { TrackName = "anim_hair", Hide = true }
    }
};
ModContentRegistry.RegisterZombieArchetype(def);
```

植物用 `ModPlantDefinition.Animations` 同理。也可运行时直接调：

```csharp
ModEntityAnimationApi.SetBodyAnimation(zombie, "frost_knight_body", "anim_idle");
ModEntityAnimationApi.AttachAnimation(zombie, "anim_head_socket", "REANIM_SNOWPEA",
    dx: 65, dy: -8, playTrack: "anim_head_idle", scaleX: -1f);
```

**第 3 步 — 运行时控制**（`ModAnimTrackApi`，完整清单见 [ANIM_TRACK_API.md](ANIM_TRACK_API.md)）：

```csharp
ModAnimTrackApi.HideTrack(entity, "anim_cone");            // 渲染组 -1
ModAnimTrackApi.ShowTrack(entity, "anim_cone");
ModAnimTrackApi.SetTrackImageOverride(entity, "anim_cone", "IMAGE_REANIM_ZOMBIE_CONE2");
ModAnimTrackApi.PlayTrackAnimation(entity, "anim_eat", ReanimLoopType.REANIM_PLAY_ONCE_AND_HOLD, 5, 20f);
ModAnimTrackApi.SetTrackColor(entity, "anim_cone", new SexyColor(255, 120, 80));
ModEntityAnimationApi.PlayAttachmentAnimation(zombie, "anim_head_socket", "anim_shooting",
    ReanimLoopType.REANIM_PLAY_ONCE_AND_HOLD, 20, 35f);     // 只操作挂点附件层
```

### 路线 B / C：现成动画文件

- **XNB 编译产物**：`ModReanimRegistry.RegisterReanimFromXnbFile("xxx.xnb", "my_id")` —— 用原版工具链编译的 `.reanim` 直接喂进来。
- **legacy `.reanim` 原始文件**：`RegisterReanimFromFile("RawAnim.reanim")`（支持 dry-run 预检）。
- **直接复用原版**：`ReanimationId` 写原版枚举名即可，如 `REANIM_CABBAGEPULT`、`REANIM_SNOWPEA`，无需任何注册。

### 路线 D：只改现有动画的表现（不换定义）

用 `TrackRules` + `ModAnimTrackApi` 组合：换图（`ImageOverrideId`）、显隐（`Hide`/`RenderGroup`）、着色（`TrackColor`）、变速（`AnimRate`）、附件挂接（`AttachReanimToTrack`）。参考示例 `Mods/Samples/AnimTrackDemo/AnimTrackDemoMod.cs`（裂甲路障：一刷出即换受损路障图 + 隐藏头发轨）。

### 制作新动画的注意事项

1. **轨道名即契约**：实体状态机按名字找轨道（`anim_walk`、`anim_eat`、`anim_dying`、`zombie_butter`…），自定义主体想被现有逻辑驱动就要遵守这些名字；纯装饰轨道随意。
2. **挂点轨道**：附件要挂在"会动的轨道"上（如头的摆动轨道），挂点帧的位移就是附件的跟随基准；`attacher__` 前缀轨道不绘制图像。
3. **镜像**：`ScaleX = -1` 是原版植物头的常规操作（朝左）；MOD 层有 `EnforceAttachmentTransforms` 每帧写回防读档丢失。
4. **图片解析时机**：重动画的图片在首次实例化/附着时才解析，确保 `RegisterArt`（或 addAll `art[]`）先完成。
5. **播放速率**：`AnimRate=0` 用定义原生 FPS；实体初始化会随机化速率（10~15）防全场同步，自制动画别假设固定节奏。
6. **失败安全**：所有 MOD API 失败返回 `false` 并写 `mods_log.txt`（`[AnimTrack]`/`[EntityAnim]` 前缀），不抛异常、不破坏原版渲染——调试先看日志。

---

## 五、审查观察（未改动代码）

整体评价：这套系统是**移植级的高保真实现 + 稳健的 MOD 扩展层**，质量很好。几点观察：

1. **优点**：全链路对象池（零分配热路径）、定义/实例分离、`mModToken` 防池复用串号、`ModReanimRegistry` 的指纹幂等 + dry-run + 全有或全无回滚设计、五套自检测试（`ModReanimSelfTest`/`ModEntityAnimationSelfTest`/`ModAnimTrackSelfTest`/`ModLegacyReanimSelfTest`/`ModReanimXnbSelfTest`）覆盖充分；文档（`ANIM_TRACK_API.md`、`ART_FX_AUDIO_API.md`）与代码行为一致。
2. **固定 100 槽轨道结构**：`mTrackInstances` 固定 100（`EnsureTrackCapacity` 只扩不缩），MOD 文档明确"不修改固定 100 槽结构"——自定义重动画超过 100 轨道会走扩容路径，属有意设计。
3. **历史残留**：`ReanimatorXnaHelpers.ReanimationLoadDefinition` 里有一段 `zombie_butter` 的空 `if` 块，是移植遗留的死代码，无功能影响。
4. **`ReanimatorTrackInstance.ToString()`** 未覆写（基类 `Reanimation.ToString` 有覆写），调试时信息量略少——仅观察，不建议为此改动。
5. **颜色通道优先级**是隐式契约（植物每帧重套状态色会覆盖整体着色），文档已明示"需要稳定单轨色优先 `SetTrackColor`"，使用时注意即可。