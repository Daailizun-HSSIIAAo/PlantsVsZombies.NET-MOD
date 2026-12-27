# CustomMapDemo：自定义地图注册表示例

`CustomMapDemoMod.cs` 只通过公开 API 注册两张地图，并在 MOD 功能菜单中添加入口。

| 地图本地 Id | 尺寸 | 格子与主题 | 说明 |
| --- | --- | --- | --- |
| `lantern_pool` | 9×6 | 上两行草地、中间两行泳池、下两行草地；`Backdrop = Pool` | 标准泳池布局，原生背景与地形规则匹配 |
| `roof_garden` | 7×5 | 全部 `Roof`；`Backdrop = Roof` | 演示小于原版宽度的地图；仅前 7 列可种植/操作，右侧剩余背景不可交互 |
| `slope_garden` | 9×5 | 全部 `Grass`；`Backdrop = Day`；`Slope = ModMapSlope.FromColumns(...)` | 显式每列垂直偏移（40/30/20/10/0…）形成左低右高的缓坡，演示地图坡度与坐标/移动自动适配 |

构建后可执行：

```powershell
pwsh -NoProfile -File tools\build_mod_samples.ps1 -IncludeSamples
```

部署目标为 `DotNETPvZ_DX_PC\bin\Release\net10.0-windows\Mods\custom_map_demo\`。启动游戏后在 MOD 功能菜单选择其中一张地图即可。

完整字段、限制（整幅主题背景不会按格拼接、混合水陆行的原版行级移动规则）见 [MOD_MAP_API.md](../../../docs/MOD_MAP_API.md)。
