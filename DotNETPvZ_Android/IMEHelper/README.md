# IMEHelper（vendored 源码）

本目录源码来自 [ryancheung/MonoGame.IMEHelper](https://github.com/ryancheung/MonoGame.IMEHelper)
（MIT 协议，见 `LICENSE.txt`），为 MonoGame 官方 NuGet 包 `MonoGame.IMEHelper.Common` /
`MonoGame.IMEHelper.Android`（最高 0.10.0）的源码。

## 为什么 vendored 而不是引用 NuGet 包

官方包只带 `monoandroid9.0` 资产，与本工程的目标框架 `net10.0-android`（.NET for Android）
不兼容（NuGet 会报 NU1202），因此把源码复制进来直接参与编译：

- `MonoGame.IMEHelper.Common\*` → 本目录（IMEHandler 基类、TextInputEventArgs、
  TextCompositionEventArgs、KeyboardUtil、CandidateList、CompositionAttributes）
- `MonoGame.IMEHelper.Android\AndroidIMEHandler.cs` → 本目录（含
  `AndroidGameActivityIME` 活动基类与 EditText 虚拟键盘实现）

源码逻辑未做功能性改动，仅两处移植适配：
1. 视图创建与 IMM 显隐/焦点操作改为经 `Activity.RunOnUiThread`  marshal 到 UI 线程
   （.NET for Android 下游戏循环运行于独立线程，原版直接在调用线程操作视图会导致
   焦点与软键盘失效）；
2. `CurrentFocus` 增加空引用保护。

共享代码（`SexyAppBase` / `EditWidget`）与 Android 端 `Main.cs` / `Activity1.cs`
按原包 API 使用即可。

## 工作方式

`Activity1` 继承 `AndroidGameActivityIME`；`Sexy.Main.Initialize()` 创建
`AndroidIMEHandler` 后，用户点击输入框（`EditWidget.GotFocus`）时
`StartTextComposition()` 弹出系统虚拟键盘，隐藏 EditText 收到输入后经
`TextInput` 事件回传字符给游戏（`SexyAppBase.KeyChar`）。