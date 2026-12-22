# SeedPacketStyleDemo：官方内置卡槽样式演示

原示例的三套自定义样式已并入官方内置 `ModOfficialSeedPacketStyles`，无需 MOD 注册即可生效：

| 官方主题 / 样式 Id | 匹配 | 外观 |
| --- | --- | --- |
| `Blue` / `pvz:official_blue` | 非紫卡、非产阳光的普通卡，以及模仿普通植物的 Imitater | 晴空蓝纵向渐变 |
| `Purple` / `pvz:official_purple` | 紫卡/升级卡，以及模仿它们的 Imitater；原 `violet_premium` 已并入 | 紫色纵向渐变 |
| `Gold` / `pvz:official_gold_sun` | 向日葵、双子向日葵、阳光菇、`ProducesSun` 或产阳光形态的 MOD 植物，以及模仿它们的 Imitater | 鎏金纵向渐变 |

三套主题都用 `FillFramedRoundedGradient` 实时绘制，不使用固定图片；外沿保留渐变底色、黑框内缩，灰色内框紧贴黑框。Imitater 还会由原生流程叠加绿色半透明标识。

本示例 MOD 保留加载入口和文档示例，但不再注册覆盖，因此可以直接观察官方默认效果。

## MOD 如何替换官方样式

官方样式 owner 为保留值 `pvz`，优先级很低，任何普通 MOD 注册的匹配样式（默认 `Priority = 0`）都会优先于官方兜底：

```csharp
ModSeedPacketStyleRegistry.Register(new ModSeedPacketStyle
{
    Id = "my_purple",
    Priority = 10,
    Match = ctx => ctx.IsPurpleCard,
    Draw = (canvas, ctx) =>
    {
        canvas.FillFramedRoundedGradient(0f, 0f, canvas.Width, canvas.Height, 9f,
            new Color((byte)54, (byte)24, (byte)97, (byte)255),
            new Color((byte)139, (byte)82, (byte)211, (byte)255),
            new Color((byte)24, (byte)11, (byte)46, (byte)255),
            frameInset: 1.25f, frameThickness: 2,
            innerHighlight: new Color((byte)168, (byte)172, (byte)180, (byte)190),
            innerHighlightThickness: 1, innerHighlightGap: 0f);
    }
});
```

以上只是替换示例，画面与官方紫卡主题相同；实际写 MOD 时可以换成自己的颜色/图案。调用 `Unregister` 或卸载 MOD 后自动回落到官方样式。

多个 MOD 同时匹配同一张卡：`Priority` 降序，优先级相同后注册者胜出；只绘制第一个匹配项，不叠加。详见 [MOD_SEED_PACKET_STYLE_API.md](../../../docs/MOD_SEED_PACKET_STYLE_API.md)。
