# Modding 源码目录约定

物理目录只负责归类，所有公开类型仍保持原命名空间 `Lawn.Modding`，外部 MOD 的 `using Lawn.Modding` 与二进制 API 不受影响。共享项目清单 `DotNETPvZ_Shared.projitems` 显式列出每个源文件，新增/移动文件后需同步更新。

## 目录总览

```text
DotNETPvZ_Shared/Modding/
├─ Core/                  MOD 生命周期与基础设施
│  └─ Hooks/              动态/预编译 Hook 基础设施
├─ Diagnostics/           诊断日志与桌面统一验证
├─ Board/                 直接操作棋盘/棋盘实体的 API（内部按职责细分）
│  ├─ World/              棋盘场景查询、原版世界门面、地图/坡度、调试状态
│  ├─ Level/              关卡注册、关卡事件/特性/流程、波次与出怪编排
│  ├─ Spawn/              出怪注入、格子属性出怪、水路出怪、定制召唤选项
│  ├─ Entities/           行为类、原版对象绑定、多形态切换
│  ├─ Combat/             防具、状态/事件、僵尸与植物伤害
│  ├─ Visuals/            实体重动画/轨道、视觉边界、棋盘世界渲染顺序
│  └─ Persistence/        棋盘存档 API、存档事件、运行态持久化
├─ Content/               自定义内容与原版内容扩展注册
│  └─ Reanim/             重动画注册、XNB/legacy 原生格式解析
├─ UI/                    MOD UI 框架、弹出菜单、原生对话框、菜单注册
├─ Rendering/             MOD 绘制门面、帧缓冲渲染、UI 特效、显示设置
└─ SelfTests/             宿主内 MOD API 自检（*SelfTest.cs）
```

## 归类原则

- **`Board/`**：API 的主要操作对象是棋盘、棋盘上的实体/格位/关卡流程。按 World（棋盘世界状态）、Level（关卡与波次）、Spawn（生成/出怪）、Entities（实体行为与形态）、Combat（战斗数值）、Visuals（棋盘内表现）、Persistence（存取）继续分组。
- **`Content/`**：注册型数据与资源：自定义植物/僵尸/子弹原型、美术、字体、粒子、音效/音乐、种子包样式；重动画解析单独放 `Content/Reanim/`。
- **`UI/`**：与棋盘逻辑解耦的 MOD 界面基础设施、菜单项/选项按钮注册、输入对话框。
- **`Rendering/`**：MOD 通用绘制门面与缓冲实现、屏幕空间 UI 特效、显示设置。棋盘内按 z 排序的对象绘制仍归 `Board/Visuals/`。
- **`Core/`**：加载器、热重载、Owner 上下文、事件、配置/服务、资源路径守卫、按键映射/布局、Profile 生命周期事件；Hook 相关放 `Core/Hooks/`。
- **`Diagnostics/`**：诊断输出、桌面无头验证入口（由 DX/GL csproj 显式链接编译）。
- **`SelfTests/`**：所有 `*SelfTest.cs` 宿主自检集中存放，避免干扰运行时代码浏览。

## 新增文件应该放哪里

| 文件类型 | 推荐目录 |
|---|---|
| 新的棋盘实体/格位/关卡操作 API | `Board/` 下对应子目录，必要时新建子域 |
| 新内容类型注册表、资源加载器 | `Content/` |
| 新 MOD UI 控件、菜单/弹窗 API | `UI/` |
| 新绘制后端、屏幕空间特效 | `Rendering/` |
| 加载/热重载/事件/通用基础设施 | `Core/` |
| 对应 API 的自检 | `SelfTests/` |

移动文件不会改变类型全名，但会改变仓库路径；文档或工具若硬编码旧路径需同步更新。DX/GL 对 `DesktopVerification.cs` 的显式 `<Compile Include>` 也应随移动调整。
