# 思源宋体界面字体资源包

- 包 Id：`noto_serif_sc_font`
- 默认启用：`enabledByDefault: true`
- 字体：Noto Serif SC Regular 2.003（与 Adobe 思源宋体同源；14,785,412 字节）
- 授权：SIL Open Font License 1.1，全文见 `OFL.txt`
- 覆盖范围：原版 9 个内置 `FONT_*` 逻辑字体 + 本地化主字体 `Yahei` / `Arial`
- 字号根据原版字体用途设置：12/14/15/16/18 的像素高度分别取接近原尺寸的 14/16/18px；本地化主字体取 30px。可修改 `pack.json` 的 `fontSizes` 后重新启用热切换调整。

目录中 11 个 TTF 文件名对应 11 个逻辑 Id，文件内容相同（硬链接/同一 Git blob），引擎按逻辑 Id 与各自像素高度分别动态栅格化。
