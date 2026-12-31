# DotNETPvZ_Android — Android 适配说明

本项目是《植物大战僵尸 .NET》的 Android 端，已从旧版 Xamarin.Android 工程
（`monoandroid9.0` + `packages.config`）迁移为 **SDK 风格 .NET for Android 工程**
（`net10.0-android`），可直接用 .NET 10 SDK（含 Android 工作负载）在命令行构建 APK。

## 构建前置条件

1. **.NET 10 SDK**（含 android 工作负载；本工程目标 `net10.0-android`）：
   ```
   dotnet workload install android
   ```
2. **Android SDK**（含 platform-tools、platforms;android-36 或更高、build-tools）：
   - 设置环境变量 `ANDROID_HOME`（或 `ANDROID_SDK_ROOT`）指向 SDK 目录；
   - 或保持默认：工程文件内置回退，若存在 `D:\AndroidSDK` 且未设置环境变量则自动使用
     （见 `DotNETPvZ_Android.csproj` 中的条件属性，可在其他机器上安全忽略）。
3. **游戏内容资产**（一次性准备，资产不入库）：
   将仓库根目录的 `Assets.zip` 解压到本工程目录下，得到 `DotNETPvZ_Android\Assets\`
   （`.gitignore` 已忽略该目录）：
   ```powershell
   Expand-Archive ..\Assets.zip -DestinationPath Assets -Force
   ```

> **运行时注意：** Release 构建显式设置 `<RunAOTCompilation>false</RunAOTCompilation>`（替代已弃用的 `AotAssemblies`）并关闭 `AndroidEnableMarshalMethods`。.NET 10 MonoVM 的 LLVM marshal-method 优化在本工程继承 MonoGame Java Activity 时可能缺少 `n_onCreate` 回调，导致启动 `UnsatisfiedLinkError`；关闭后由运行时动态注册 JNI，已在本机安装验证可正常进入游戏。

## 构建

```powershell
# Release（产出经调试密钥签名的 APK）
dotnet build DotNETPvZ_Android\DotNETPvZ_Android.csproj -c Release

# 产物
DotNETPvZ_Android\bin\Release\net10.0-android\net.mnjs.pvzcsharp.mod-Signed.apk
```

- 应用名称：`植物大战僵尸MOD版`；应用标识：`net.mnjs.pvzcsharp.mod`；版本 2.0.2（versionCode 20002）；minSdk 21 / targetSdk 36。
- 魔法版发行使用独立身份：应用名称 `植物大战僵尸魔法版`、包名 `net.mnjs.pvzcsharp.magic`。通过 `tools\build_android_patched.ps1 -Flavor Magic` 构建，产出 `net.mnjs.pvzcsharp.magic-Signed.apk`，可与 MOD 版共存且使用各自的存档与外部目录。
- MOD 版使用独立包名，可与原版 `net.mnjs.pvzcsharp` 共存；其外部 MOD 目录为 `/sdcard/Android/data/net.mnjs.pvzcsharp.mod/files/Mods/`。
- 包含 arm64-v8a 与 x86_64 两套原生库；托管程序集以 `libassemblies.<abi>.blob.so`
  形式打包（.NET for Android 非 AOT 标准布局，运行时由 Mono JIT 执行）。
- 正式发布签名请另行配置 keystore（当前为默认调试签名，仅供侧载测试）。

## 安装运行

```powershell
# USB 调试开启后：
adb install -r DotNETPvZ_Android\bin\Release\net10.0-android\net.mnjs.pvzcsharp.mod-Signed.apk
```

或把 APK 传到手机上直接安装（需允许"未知来源"）。游戏竖/横屏随传感器旋转
（`sensorLandscape`），启动后自动加载 `Assets\Content\**` 资源。

## 与 PC 端的差异 / 已知限制

| 项 | 说明 |
| --- | --- |
| **MOD 系统** | 已启用：`Activity1.OnCreate` 先把 APK `Assets/Mods/` 中的内置 MOD（官方 6 个 + 魔法版，清单见 `tools\android_bundled_mods.txt`）解压到应用外部目录 `Mods/`，再调用 `ModLoader.ConfigureAndroidModLoading(...)` 与 `ModLoader.LoadMods(...)` 统一加载。首启/APK 升级自动同步，保留 `mod_config.ini`，外置同 id MOD 优先；事件型 MOD 直接可用，补丁型 MOD 走构建期 Cecil 预补丁（见 `tools\build_android_patched.ps1` 与根目录 README）。 |
| **输入法（IME）** | 已启用：`IMEHelper/` 内为适配 `net10.0-android` 的 vendored 源码（官方 NuGet 包仅支持旧 monoandroid9.0），点击输入框时弹出系统虚拟键盘并把提交文本回传游戏；MOD 文本控件同样接收 IME/软键盘提交。 |
| **存档路径** | 共享代码使用 `AppDomain.CurrentDomain.BaseDirectory`，Android 上对应用私有目录，读写权限正常。 |
| **真机验证** | 已在 MuMu 模拟器与 Android 16 实体手机验证完整管线构建、安装启动、MOD 加载、系统输入法弹出与主要 UI 修复；自行构建时如遇问题请附 `adb logcat`（`PVZ-MOD` / `PVZ-IME` / `DOTNET` 标签）。 |

## 迁移记录（旧 Xamarin → SDK 风格）

- `DotNETPvZ_Android.csproj`：重写为 `Microsoft.NET.Sdk` + `net10.0-android`；
  `MonoGame.Framework.Android` / `Newtonsoft.Json` 改为 PackageReference；
  继续通过 `DotNETPvZ_Shared.projitems` 引入共享游戏代码（与 DX_PC / GL_PC 相同）。
- `Properties\AndroidManifest.xml`：改为 manifest 合并模板，package/versionCode 等
  由 csproj 属性与 `[Activity]` 特性自动注入。
- `Resources\Drawable\Icon.png` → `icon.png`（aapt2 资源名区分大小写，
  `[Activity(Icon="@drawable/icon")]` 引用小写名）。
- `Main.cs`：`Game.Exiting` 事件适配 MonoGame 3.8 的 `ExitingEventArgs` 签名。
- `Resources\Resource.Designer.cs`、`Properties\AssemblyInfo.cs`：旧时代手写生成文件，
  已在 csproj 中排除编译（SDK 风格工程自动生成）。
