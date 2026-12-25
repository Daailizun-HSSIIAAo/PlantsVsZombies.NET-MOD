# 动画部件可视化调节器（官方 MOD `head_tuner`）

独立官方调试工具，不依赖示例 MOD；可与任何通过 `ModEntityAnimationApi` / `Animations` 注册自定义僵尸附件的 MOD 配合使用。

## 入口

主菜单 →「MOD 功能」→「动画部件可视化调节器（进入空白草坪）」。  
自动进入自定义沙盒关卡 `head_tuner.lab`（`ForceFrontLawn=true` 强制白天前院草坪、`SkipSeedSelection=true` 跳过选植物、`SuppressZombieWaves=true` 不产生任何自然波次），无需选卡直接打开调节面板和一只冻结预览僵尸。

## 面板功能

- **僵尸类型列表（基础原型归并）**：枚举带附件动画绑定的已注册自定义僵尸，并沿 `ParentArchetypeId` 归并到根基础原型；同一基础类型只显示一次（例如 `plant_zombie_plus` 只列寒冰射手/双发/卷心菜/玉米/西瓜/冰西瓜六种僵尸），不再把 36 个精英重复列为 42 项。
- **精英形态列表**：选中基础类型后，右侧第二个列表提供该类型的形态变体：`普通` 为基础原型，其后为继承它的精英（如 `·铁门`、`·铁桶`、`·铁门铁桶`），按基础优先、精英点数升序排列。点击形态会原地切换预览原型，不重建列表控件。顶部标题按形态只显示对应的单一点数：基础形态显示 `僵尸点`（ZombiePoints），精英形态只显示 `精英点`（ElitePoints）；精英不携带/不继承僵尸点数，两者不重复。
- **可调部位列表**：分两类：
  - `[附件]` 整体附件绑定（`ParentTrack` + `ReanimationId`，如植物头、武器、装饰）；调整整个附件的偏移/旋转/缩放；
  - `[身体]` 主体重动画的**每一个轨道**（如 `Zombie_body` 躯干、`anim_screendoor` 铁门、`anim_bucket` 铁桶、四肢/手/表情等）；可单独调整任意身体部位的偏移/旋转/缩放，不限于头部。
  点击某部位后进入**隔离高亮约3秒**：其余主体轨道/附件暂时隐藏，只留下选中的部位并着色为高饱和荧光品红（纯黑/普通染色在深色原图上不够显眼），3秒后自动恢复全部原状；`重新高亮` 再次触发，`恢复原色` 可提前结束。
- **步进精度按钮**：`0.01 / 0.05 / 0.10 / 1.00`，对 X、Y、旋转（度）、缩放（倍率）统一生效。
- **X - / X + / Y - / Y +**：按当前精度实时平移选中附件（支持小数像素）。
- **旋转 - / 旋转 +**：按当前精度实时旋转。
- **缩放 - / 缩放 +**：按当前精度等比缩放（保留原镜像符号，范围0.05~3.0）。例如原 ScaleX=-0.8、ScaleY=0.8 时左右镜像不变。
- **重置当前**：当前僵尸+部位的参数恢复为原型定义默认值。
- **重新高亮**：再次把当前部位黑色高亮3秒。
- **输出参数**：将当前参数写入 `Mods/head_tuner/head_tuner_log.txt` 并追加到 `Mods/head_tuner/head_tuner_values.txt`：

```text
[寒冰射手僵尸] REANIM_SNOWPEA @ anim_head1 => OffsetX = 49, OffsetY = -9, RotationDegrees = 11.46f, ScaleX = -1f, ScaleY = 1f  (ReanimationId="REANIM_SNOWPEA", ParentTrack="anim_head1")
```

- **自由拖动面板**：在面板标题栏、边框或控件之间的空白处按住鼠标/手指拖动，整个面板会跟随指针并自动夹紧在屏幕内，拖动时按钮与列表保持原有交互；不需要新建或改造控件，面板通过官方 `ModPanelSpec.Draggable` 启用。
- **左移 / 右移 / 上移 / 下移**：方向按钮仍可按每次24逻辑像素微调面板位置，自动夹紧在屏幕内并与拖动后的当前位置保持同步；不再使用可能缺字的箭头符号，而是中文文字按钮。
- **重新定位预览**：预览失效时重新生成；**关闭面板**：移除预览与面板（保留空白草坪）。

## 字体

界面所有文字（按钮、列表标题/行、标题、数值、状态）统一使用内置 **思源宋体 / Noto Serif SC Regular**（`art/fonts/NotoSerifSC-Regular.ttf`，14.8MB，22px 运行时栅格化）；若字体加载失败才回退默认字体并在日志记录。`ModUIApi` 的 `ModButtonSpec.FontId` / `ModListSpec.FontId` / `ModTextInputSpec.FontId` 支持指定任意已注册字体。移动按钮使用中文“左移/右移/上移/下移”，避免不同字体缺少箭头符号时出现“口”。

字体授权：Noto Serif SC 由 Adobe/Google 开发（与思源宋体同源），采用 **SIL Open Font License 1.1**，允许免费使用、修改、嵌入和再分发（包括商业用途）；许可全文随字体放在 `art/fonts/OFL.txt`，版权信息保留在字体 `name` 表中。此前测试用的方正仿宋字体已从项目当前版本中移除。

## 说明

- 调节直接作用于当前冻结的预览实例（`ModEntityAnimationApi.SetAttachmentTransform`），不会在运行时改写注册表定义；把「输出参数」的数值写回对应 MOD 源码中的 `Animations` 绑定（示例为 `NewZombieSpec` 的 `HeadOffsetX/Y/RotationDegrees/ScaleX/Y`）并重建后，对所有正常刷出的同类型僵尸及继承其 `Animations` 的精英生效。
- 输出参数每行也带有当前类型/形态与对应点数（基础原型标注僵尸点数，精英形态只标注精英点数），便于区分基础与精英的调参结果。
- 演示示例参见 `Mods/Samples/PlantZombiePlus`；官方工具自身只调用公开 API。
- 列表支持手指/鼠标按住上下拖动滑动；切换僵尸类型时通过 `ModUIApi.SetListItems` 原地更新部位列表内容与滚动位置，不重建控件，不再打断触摸拖动（修复列表无法滑动）。
