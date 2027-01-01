# MOD 视口 API（ModViewportApi / ModDisplayApi 宽屏扩展）

> 源码：`DotNETPvZ_Shared/Modding/Rendering/ModViewportApi.cs`、`ModDisplayApi.cs`、`Sexy/FreeScaling/ViewportState.cs`、`DisplayManager.cs`。
> 面向 `Lawn.Modding` 命名空间；`ViewportUiEdge` 位于 `Sexy` 命名空间。

## 1. 宿主开关

- `display_settings.json` 新增 `"wideScreen": false`（默认关闭，关闭时虚拟画布恒为 800×480，逐像素保持原版）。
- 原生「显示设置」对话框第 4 行左半新增「宽屏适配: 开/关」按钮。
- `ModDisplayApi.WideScreenEnabled` / `ModDisplayApi.SetWideScreen(bool, bool persist)` 由 MOD 读写同一设置（持久化会写入宿主配置）。
- `ModDisplayApi.RuntimeVirtualWidth` / `RuntimeVirtualHeight` 为当前运行时逻辑视口尺寸；基准常量 `ModDisplayApi.VirtualWidth = 800`、`VirtualHeight = 480` 保留。

## 2. ModViewportApi

所有覆盖状态按当前 MOD（`ModContext.CurrentOwnerId`）隔离；MOD 卸载时通过 `ModCleanupRegistry` 自动撤销。无覆盖时恢复宿主当前设置（宽屏关闭即 800×480 原版）。

| API | 说明 |
|---|---|
| `ExpandViewport(float minAspect = 5/3, maxAspect = 21/9)` | 请求扩展逻辑视口：窗口宽高比落在范围内时 `virtualWidth = round(480 * clamp(aspect, min, max))`；范围钳制到 5:4～4:1。`virtualHeight` 恒为 480 |
| `SetUiArea(int width, int height = 480)` | 指定 HUD/UI 区尺寸（逻辑像素）：右缘 HUD 元素按该区右缘对齐 |
| `UiAreaEdge(ViewportUiEdge edge)` | `Right` = 对齐 UI 区右缘（默认，16:9 上限 853）；`Left` = 对齐虚拟视口右缘（随宽屏延伸到 21:9） |
| `GetVisibleWorldRect()` | 返回 `ModViewportRect { X, Y, Width, Height }`（虚拟画布像素坐标，已应用 `SetWorldView` 的平移/缩放） |
| `SetWorldView(int shiftX, int shiftY, float scale = 1f)` | 世界层平移（逻辑像素）与缩放（0.25～4） |
| `Reset()` | 撤销当前 MOD 的全部视口覆盖 |
| 查询属性 | `VirtualWidth/VirtualHeight/ExpandActive/UiWidth/UiHeight/UiOffsetX/UiEdge/WorldShiftX/WorldShiftY/WorldScale` |

```csharp
using Lawn.Modding;
using Sexy;

public override void OnModLoaded()
{
    // 把逻辑视口扩展到 21:9，并让 HUD 右缘模块贴 UI 区右缘（16:9 上限）
    ModViewportApi.ExpandViewport(5f / 3f, 21f / 9f);
    ModViewportApi.SetUiArea(960, 480);
}
```

## 3. 与地图宽背景协同

`ModMapDefinition` 新增字段（`ModMapRegistry.Register` 校验）：

- `BackdropDrawMode`：`NativeRect`（默认，沿用原生背景展示矩形）/ `NativePixels`（原始像素 1:1 绘制 + 锚点，适合 1880×720 等宽素材，不压扁）/ `Cover`（等比铺满当前虚拟视口并裁切取景）。
- `BackdropOffsetX`（-4000..4000）、`BackdropOffsetY`（-2000..2000）、`WorldWidth`（0=按列数自动，1..4000）。
- 背景素材走 `ModMapRegistry` 的 `BackgroundArtId`（`pvz:image/...` 资源包覆盖同样生效）；解析失败回退原生背景。
- 10–12 列地图的世界右界与出怪基线按 `Columns` 自动扩展，9 列数值与原版一致。

## 4. 验收自检

`--mod-verify` 输出「宽屏适配自检: 通过 (57 passed, 0 failed)」，覆盖：宽高比矩阵、实体像素不变（同窗高 Fit 缩放一致）、默认关闭、设置 JSON 往返/容错、UI 区与贴边、ModViewportApi Owner 隔离与 Reset、宽背景地图字段校验、9/12 列出怪右边界公式。证据见 `artifacts/widescreen/`。
