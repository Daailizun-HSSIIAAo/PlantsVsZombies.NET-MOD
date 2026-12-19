# 动画轨道控制 API（`ModAnimTrackApi` / `ModTrackRule`）

面向僵尸原型（含精英）、植物、带附件重动画的子弹等实体的通用 Reanimation 轨道门面。  
隐藏通过将 `ReanimatorTrackInstance.mRenderGroup` 置为 `-1` 实现（与原版锥桶/断臂显隐同构）；不删除轨道、不修改固定 100 槽结构。

## 实体与轨道解析

- `Zombie`：`mBodyReanimID`、`mSpecialHeadReanimID`、`mMoweredReanimID` 及其附件链。
- `Plant`：`mBodyReanimID`、`mHeadReanimID/2/3`、`mBlinkReanimID`、`mLightReanimID`、`mSleepingReanimID` 及附件链。
- `Projectile`：自身挂接的附件链（如火焰挂件）。
- 精确轨道名在首个命中的重动画操作；前缀轨道名在所有命中的重动画/轨道操作。轨道名大小写不敏感。
- 所有方法失败返回 `false`（或查询返回 `null/-1/false`），并在 `mods_log.txt` 写 `[AnimTrack]` 日志，不向 MOD 抛异常。

## 运行时 API

```csharp
// 查询
ModAnimTrackApi.TrackExists(entity, "anim_cone");
ModAnimTrackApi.IsTrackShowing(entity, "anim_cone");
ModAnimTrackApi.GetTrackRenderGroup(entity, "anim_cone"); // -1=隐藏/未知，其他=组号

// 显隐
ModAnimTrackApi.HideTrack(entity, "anim_hair");
ModAnimTrackApi.ShowTrack(entity, "anim_hair");
ModAnimTrackApi.HideTrackPrefix(entity, "anim_hair");
ModAnimTrackApi.ShowTrackPrefix(entity, "anim_hair");
ModAnimTrackApi.ShowOnlyTrack(entity, "anim_cone");

// 分层（实体实际绘制的组号取决于实体 Draw：普通僵尸常用 0/1/3，Boss 另有 4-8）
ModAnimTrackApi.SetTrackRenderGroup(entity, "anim_cone", 1);
ModAnimTrackApi.SetTrackRenderGroupPrefix(entity, "anim_", 3);

// 图像更换：artId 可为本 MOD 注册美术 Id，或原版图集 Id 如 "IMAGE_REANIM_ZOMBIE_CONE2"
ModAnimTrackApi.SetTrackImageOverride(entity, "anim_cone", "IMAGE_REANIM_ZOMBIE_CONE2");
ModAnimTrackApi.GetTrackImageOverride(entity, "anim_cone"); // MOD 美术返回 Id；原版图集覆写不可反查返回 null
ModAnimTrackApi.SetTrackImageOverride(entity, "anim_cone", null); // 清除覆写

// 播放控制
ModAnimTrackApi.PlayTrackAnimation(entity, "anim_cone", ReanimLoopType.REANIM_LOOP, blendTicks: 5, animRate: 20f);
ModAnimTrackApi.SetTrackFrames(entity, "anim_cone");
ModAnimTrackApi.SetTrackTruncateDisappearingFrames(entity, "anim_cone", false);
ModAnimTrackApi.SetAnimRate(entity, 18f);
ModAnimTrackApi.SetLoopType(entity, ReanimLoopType.REANIM_LOOP);

// 颜色通道（不提供单轨 alpha；可用颜色/整体着色替代）
ModAnimTrackApi.SetTrackColor(entity, "anim_cone", new SexyColor(255, 120, 80));
ModAnimTrackApi.SetColorOverride(entity, new SexyColor(200, 220, 255));

// 附件：把 childEntity 的主重动画挂到 parentEntity 指定轨道；Detach 只解除挂接
ModAnimTrackApi.AttachReanimToTrack(parentEntity, "zombie_flaghand", childEntity, dx: 0, dy: 0);
ModAnimTrackApi.DetachReanimFromTrack(parentEntity, "zombie_flaghand");
```

说明：

- `HideTrack` = 渲染组 `-1`；`ShowTrack` = 渲染组 `0`。
- 植物每帧会重套形态/状态着色，`SetColorOverride` 对植物可能被下一帧覆盖；需要稳定单轨色时优先 `SetTrackColor`。
- 运行时单体覆盖是临时状态，不入存档；MOD 可在 Behaviour 回调或 `UIDraw` 中重施加。
- 图像覆写优先查 `ModArtRegistry`，其次原版 `AtlasResources` 图集字符串；均失败时不修改现有覆写并记日志。
- 附件挂接要求父轨道尚无附件、子重动画未是附件且不是父重动画本身；解除后子重动画不再标为附件，实体自身更新/生命周期仍由其所有者管理。

## 定义级规则 `ModTrackRule`

```csharp
def.TrackRules = new List<ModTrackRule>
{
    new ModTrackRule { TrackName = "anim_hair", Hide = true },
    new ModTrackRule { TrackName = "anim_cone", RenderGroup = 1, HasTrackColor = true, TrackColorR = 220, TrackColorG = 180, TrackColorB = 140 },
    new ModTrackRule { TrackName = "anim_cone", ImageOverrideId = "IMAGE_REANIM_ZOMBIE_CONE2" },
    new ModTrackRule { TrackPrefix = "anim_eye", Hide = false },
    new ModTrackRule { TrackName = "anim_arm", PlayLoopType = ReanimLoopType.REANIM_LOOP, BlendTicks = 5, AnimRate = 18f }
};
```

- 字段：`TrackName` / `TrackPrefix`（二选一）、`Hide`、`RenderGroup`（非空优先于 Hide）、`ImageOverrideId`、`PlayLoopType`、`BlendTicks`、`AnimRate`、`HasTrackColor` 与 `TrackColorR/G/B`。
- `ModZombieArchetypeDefinition.TrackRules`：刷出/敌人在 `ApplyZombieArchetype` 时施加（在 `Behaviour.OnSpawn` 前，Behaviour 可再覆盖）；`TransformZombie` 走同一施加路径；读档恢复后重施加。
- `ModPlantDefinition.TrackRules`：植物初始化/种下时施加；形态切换不销毁重动画，规则持续有效；读档恢复后重施加。
- 同一轨道被多条规则命中时按列表顺序后者生效；未配置规则的路径零额外开销。
- 定义注销后既有实体保持已施加视觉，新刷出不再施加；运行时重载可重新注册。

## 示例 MOD

`Mods/Samples/AnimTrackDemo`（id `anim_track_demo`，仅 GitHub 示例，默认不部署）：

- 注册「裂甲路障」僵尸原型：`anim_cone` 图像替换为 `IMAGE_REANIM_ZOMBIE_CONE2`，隐藏 `anim_hair`。
- 若加载 `modmenu`，MOD 菜单内提供生成与切换路障轨显隐的调试入口。

## 自检

`LAWN.exe --mod-verify` 内置「动画轨道控制 API 自检」：**30 passed**，覆盖查询、单轨/前缀显隐、渲染组与 ShowOnly、图像缺失降级、单轨/整体色、变速/循环/播放/帧层、定义级规则、僵尸与植物施加、载档重施加、附件挂接脱离、卸载保持。
