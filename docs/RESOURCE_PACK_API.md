# 资源包系统（Resource Packs）

资源包系统与 MOD 系统分离：MOD 在 `Mods/`，资源包在兄弟目录 `ResourcePacks/`；资源包只替换资源，不执行代码，也不要求有代码程序集。此外，已加载的 MOD 可在自己的根目录携带 `assets/` 内置资源覆盖（自动随 MOD 生命周期启用/失效，不需要 `pack.json`）。

## 目录与打包格式

```text
ResourcePacks/
├── enabled.json                 启用顺序（高优先级在前；由管理器保存）
├── 我的材质包/                  目录型资源包
│   ├── pack.json
│   └── assets/
│       ├── pvz/                 覆盖原版命名空间
│       │   ├── image/           图片 PNG/JPG/JPEG
│       │   ├── font/            字体 TTF/OTF/SpriteFont XNB
│       │   ├── reanim/          重动画 JSON 配方 或 原生 XNB
│       │   ├── sound/           音效 WAV/MP3/WMA
│       │   └── text/            文本资源 TXT/JSON
│       └── my_mod/              覆盖 MOD 命名空间（图片/字体/音效/重动画）
└── 某整合包.zip                  ZIP 资源包（根 pack.json，或唯一顶层文件夹内 pack.json）
```

Android 设备根同样是 `files/ResourcePacks/`（与 `files/Mods/` 同级），由 `Activity1` 首次启动创建；`tools/deploy_mods_android.ps1` 会把工作区根目录 `ResourcePacks/` 中的目录/zip 单独推送到该目录，不混入 `Mods/`。

### MOD 内置 `assets/` 覆盖

MOD 根目录下的 `assets/` 直接复用上述资源包目录结构：

```text
Mods/plant_zombie_plus/
├── PlantZombiePlus.dll
├── mod.json
└── assets/
    └── pvz/reanim/zombie.reanim   # 逻辑 Id: pvz:reanim/zombie → 原版 REANIM_ZOMBIE
```

- 无需 `pack.json`，文件大小/路径校验与资源包一致；空目录或没有可识别资源的目录不注册。
- MOD 在 `ModLoader` 中提交成功后才加入解析器；`OnModLoaded` 执行期间该 MOD 的内置资源尚未生效，运行时/关卡/后续回调中已可用。热重载替换、卸载、依赖级联卸载或提交失败回滚时会重建解析器并撤销旧资源。
- 资源包管理器中条目 Id 为 `mod:<modId>`，`ResourcePackInfo.IsModPack=true`、`ModId=<modId>`；随 MOD 自动启用，`SetPackEnabled`/`MovePack` 对其返回 `false`，也不会写入 `enabled.json`。
- 优先级：已启用外部资源包（按 `enabled.json` 顺序高→低）高于全部 MOD 内置资源；MOD 内置资源之间按 `mod.json` 的 `order` 大者优先，其次按 MOD id 忽略大小写字典序靠前者优先。`GetConflicts` 会同时列出外部包与 MOD 内置包的候选链。
- `tools/build_mod_samples.ps1` 部署示例 MOD 的 `assets/`；Android 部署脚本同步 MOD 子目录时同样包含 `assets/`。

`pack.json` 例：

```json
{
  "id": "my_style_pack",
  "name": "我的材质包",
  "version": "1.0.0",
  "description": "示例",
  "enabledByDefault": false,
  "fontSize": 32,
  "fontSizes": { "pvz:font/Yahei": 30, "my_mod:font/body": 24 }
}
```

- `id` 字母数字/短横线建议；仅文件系统安全字符。
- `fontSize`：本包 TTF/OTF 缺省像素高度（6..256，默认 32）；`fontSizes` 可按完整逻辑 Id 覆盖单个字体。
- zip 中资源路径限制在 `assets/` 下，拒绝 `..`/绝对路径；单文件 ≤32 MB；目录型资源包文件 ≤8192；仅顶层读取（目录包 `assets/` 递归、资源包管理器只扫描 `ResourcePacks/` 直接子目录与直接 `.zip`）。
- 单个损坏资源/缺图/解码失败回退下一层并记 `[ResourcePack]` 日志，不使整个游戏崩溃；无效清单的包在管理器显示错误且不可启用。

## 逻辑资源 Id

统一格式：`<namespace>:<type>/<path>`，大小写不敏感。文件名去掉扩展名；同包同逻辑 Id 多扩展以扫描结果为准（建议每 Id 只放一种格式）。

| 类型 type | 目录 | 逻辑 Id 示例 | 说明 |
|---|---|---|---|
| image | `assets/<ns>/image/` | `pvz:image/IMAGE_REANIM_ZOMBIE_CONE2` | 原版图集字段同名图片；或 `my_mod:image/fx_star` 覆盖 MOD 美术 |
| font | `assets/<ns>/font/` | `pvz:font/FONT_CONTINUUMBOLD14OUTLINE`、`pvz:font/Yahei`、`pvz:font/Arial`、`my_mod:font/body` | `FONT_*` 对应内置 Font 字段；`Yahei/Arial` 对应本地化主字体；`my_mod:font/body` 覆盖 `ModFontRegistry` 字体 |
| reanim | `assets/<ns>/reanim/` | `pvz:reanim/REANIM_CATTAIL`（也可用去掉 `REANIM_` 名如 `CATTAIL`）、`my_mod:reanim/wave` | 文件可为 MOD JSON 配方、原生 XNB、社区原始 XML `.reanim` 或 PC `.reanim.compiled`；替换原版重动画或 MOD `ModReanimRegistry` 的 `my_mod:wave` |
| sound | `assets/<ns>/sound/` | `pvz:sound/SOUND_TAP`、`pvz:sound/FOLEY_ZOMBIE_ATTACK`、`my_mod:sound/freeze` | 原版采样层替换（`SOUND_*` 精确到变体，`FOLEY_*` 为槽位别名）；MOD `ModAudioApi` / `ModSoundRegistry` 的 `my_mod:freeze` |
| text | `assets/<ns>/text/` | `pvz:text/msg`、`my_mod:text/intro` | 通过 `ResourcePackManager.TryResolveFile` 读取的通用文本/JSON；MOD 可自由使用 |

## 解析与优先级

1. 原版/MOD 默认资源。
2. 已启用资源包按优先级高→低；其后是已加载 MOD 的内置 `assets/`（按 `order` 降序、MOD id 升序）；第一个提供该逻辑 Id 的包生效。
3. MOD 的运行时实体级覆盖（如 `ModAnimTrackApi` 对单体显式调用、`SetTrackImageOverride`）优先于资源包静态替换；未显式运行时覆盖时资源包替换 MOD 默认美术/字体/音效/重动画。
4. `Remap MOD reanim`：资源包覆盖 `my_mod:reanim/<id>` 时，`ModReanimRegistry` 实例使用资源包构建的引擎定义；资源包切换会清理受影响的旧实例（下次播放生效）。
5. 原版重动画：`ReanimationEnsureDefinitionLoaded` 先查资源包 `pvz:reanim/<枚举名或去REANIM_名>`；命中写入该原版实例定义，未启用/移除后重新加载原版 XNB。
6. 原版图片：资源包 `pvz:image/IMAGE_*` 在引擎加载图集后覆盖 `AtlasResources.IMAGE_*` 静态字段，支持图集字段直读与 `GetImageInAtlasById`；热切换恢复原图后按新优先级重套。
7. 原版字体：`Resources.FONT_*` 字段由资源包包装字体替换；`pvz:font/Yahei`/`Arial` 覆盖本地化整段文字渲染（含 `StringWidth`/`StringHeight` 新度量）；`ModRendering.ResolveFont` 与重动画文字帧自动使用资源包字体。替换内置 `FONT_*` 时，包装器会继承被替换原字体的 `mAscent` / `mAscentPadding` / `mLineSpacingOffset` / `characterOffsetMagic` 遗留布局度量（例如 `FONT_DWARVENTODCRAFT15` 原始 `mAscent=-55`），在 `Font_Scale` 缩放与 `GameButton.DrawStoneButton` 的 `(高度 + GetAscent())/2` 居中公式下保持与原字体一致的文字垂直位置；TTF 自身字形上升高度只用于内部基线计算，不能直接充当这个负的布局偏移。
8. MOD 图片：`ModArtRegistry.ResolveImage/AcquireParticleImage/AcquireImageForOwner` 在返回注册图之前先查资源包 `owner:image/<local>`。
9. MOD 字体：`ModFontRegistry.ResolveFont` 在返回注册字体前查资源包 `owner:font/<local>`；TTF/OTF 按包 `fontSize/fontSizes` 动态栅格化，XNB 走 SpriteFont。资源包 TTF/XNB 渲染使用与原版 `Font.DrawString` 相同的 `Graphics.HardwareClip()`/`EndHardwareClip()` 裁剪路径并跳过 `alpha==0` 文本，禁止把界面可见区域外/被遮挡的隐藏文本泄漏绘制。
9A. 字体热切换生命周期：同一逻辑字体在资源包重新启用/换包时复用**稳定包装器 Font 对象**，只把新渲染器换入并释放旧渲染器；热禁用时已创建的按钮/控件可能仍持有旧包装器引用，因此不会立即释放其渲染器（否则旧控件文字消失、`StringWidth=0` 或 `Graphics.WriteWordWrapped` 空引用）。重新启用后旧控件也自动使用新字体。原版 `FONT_*` 字段在替换前为 `null` 时跳过覆盖，绝不在禁用时把 `null` 写回。
10. MOD 音效：`ModAudioApi.Play` / `ModAudioApi.PlayLoop`（及暂停/恢复/实时音量音高声道/停止）在创建声部时按 `owner:sound/<local>` 选择有效 `SoundEffect`：优先资源包替换采样，否则解码 MOD 原文件。MOD 循环仍由 `ModSoundRegistry` 的循环句柄池独立管理（32 总声部/每音效 8，循环不被一次性回收），资源包热切换后旧循环保持到被停止、新建循环使用新优先级采样。
11. 原版音效（采样层）：`XNASoundManager.GetSoundInstance` 与 `TodFoley.PlayFoleyPitch` 仍由原版逻辑选择变体、计算防重复、循环标记、音高/音量、Foley 实例与引用计数；只把最终选中的采样创建成资源包替换音频的 `SoundEffectInstance`，并交给同一个 `XNASoundInstance`。因此：
    - `pvz:sound/SOUND_*` 精确替换某一个原版采样变体：原版照常随机选择、防重复；若多个变体各自都有覆盖文件，每个变体保留自己的替换音频；
    - `pvz:sound/FOLEY_*` 是该 Foley 类型所有变体的兜底别名（仅当被选中的 `SOUND_*` 没有精确覆盖时生效）：所有变体播同一份替换文件，但变体选择/防重复/循环/停止仍由原版执行；
    - 循环 Foley 保持循环、暂停恢复（`IsLooped`/`Stop`/再次 `Play`），不再是一次性直放；
    - 热切换资源包时旧采样 `SoundEffect` 会延迟到进程退出才释放，仍在播放/被引用的旧实例不会提前失效；新实例使用新优先级资源。

运行时清单/开关/重排保存到 `ResourcePacks/enabled.json`（`{"enabled":["最高","次高",...]}`），不写玩家存档，不影响游戏进度隔离。

## 公开 API（`Lawn.ResourcePacks.ResourcePackManager`）

```csharp
ResourcePackManager.ReloadAndApply();                 // 全量重新扫描（目录+zip）并热切换
ResourcePackManager.GetPacks();                      // 启用高优先在前，其余按 id
ResourcePackManager.SetPackEnabled("pack_id", true); // 启用置顶；false 停用；立即热重载
ResourcePackManager.MovePack("pack_id", -1);         // 上移提高优先级（-1 上移，+1 下移）
ResourcePackManager.GetConflicts();                  // 每个被多包覆盖逻辑 Id 的生效包+候选链
ResourcePackManager.GetResolvedLogicalIds();
ResourcePackManager.TryResolveFile("pvz:text/msg", out bytes, out winnerPackId, out relativePath);
// 原版采样/Foley 与 MOD 音效均已自动替换，无需手调。TryPlaySoundOverride 仅保留为显式一次性直放辅助，不参与 MOD 循环句柄池。

// 原生/字体/动画资源包的解析由各既有注册表自动接入，无需 MOD 手动调用。
```

## 游戏内管理器与冲突查看

- 入口：modMenu 官方 MOD 菜单新增 `资源包管理 / 冲突查看 / 热切换`，调用 `Lawn.ResourcePacks.ResourcePackManagerUI.Open()`。
- 管理器列出全部发现资源包（含无效包错误原因），顶部为已启用高优先级包；点击行选中，再点 `启用/停用`；`上移(提高优先级)`/`下移` 立即热切换并保存 `enabled.json`；`重新扫描`重新读取目录/zip。
- `查看冲突` 显示每个被多包覆盖的逻辑 Id、生效包与覆盖链（候选按高→低）；无冲突时明确提示。
- 列表分页；资源包系统完全在 `ResourcePacks/` 与 `Lawn.ResourcePacks` 命名空间，不读取/不写入 MOD 目录。

## 支持范围与已知边界

- 支持图片（PNG/JPG/JPEG，≤32MB/文件，运行时解码需 GraphicsDevice）、字体（TTF/OTF/SpriteFont XNB）、重动画（JSON/XNB）、音效（WAV/MP3/WMA，经 `SoundEffect.FromStream`）、通用文本。
- 不执行资源包内脚本/程序集；不改变碰撞、AI、伤害或关卡数值。
- 原版 `PlaySample` 与 Foley 走采样层替换，完整保留原版循环/变体/防重复/引用计数/停止；MOD 自己的 `ModAudioApi` 使用独立池：`Play` 为一次性，`PlayLoop` 返回显式循环句柄并支持暂停/恢复/音量/音高/声道/停止，两者创建声部时都采用资源包替换采样，但不接入原版枚举 Foley 表。音乐/粒子图像覆盖仍走既有 `ModMusicApi`/`ModParticleRegistry` 逻辑，未虚拟化整个音乐系统。
- 由 `Art/效果` 的 MOD 运行时单体轨道覆写保持显式优先；静态定义级 `ModTrackRule` 与资源包 reanim 替换次序为资源包提供定义 → MOD 规则/回调再作用。
- 重动画支持原始 XML `.reanim` 与 PC `.reanim.compiled`（复合后缀整体去掉作为逻辑文件名）；仅接受 PC 经典 `0xB393B4C0` DefMap，含 RPLS 增强扩展或 TV/手机/WP 布局的 compiled 会被明确拒绝。不提供其他拼写后缀别名。

## 自检

`LAWN.exe --mod-verify` 新增「资源包系统自检」**26 passed**：目录与 zip 发现、大小写不敏感逻辑 Id、优先级热切换/持久化、冲突候选链、路径逃逸拒绝、MOD 重动画替换、MOD 字体 TTF 替换+字号、原版重动画类型映射、内置/Yahei 字体映射、Foley 选中采样 `SOUND_*` 精确映射/`FOLEY_*` 别名兜底/重排后优先级热跟随、资源包原始 `.reanim` 与 `.reanim.compiled` 复合后缀解析，以及 **MOD 内置 `assets/` 发现、原版/重动画覆盖、外部资源包优先、只读随 MOD 生命周期卸载恢复**；测试结束恢复原环境根目录。另有「原生 reanim / reanim.compiled 格式自检」**19 passed**（含真实原版数据的重复轨道名/超过100轨道回归）。
