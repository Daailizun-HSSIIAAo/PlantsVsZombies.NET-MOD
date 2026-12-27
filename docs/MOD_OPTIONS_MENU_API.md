# 原版选项附加按钮 API（ModOptionsMenuApi）

`Lawn.Modding.ModOptionsMenuApi` 允许 MOD 在原版选项面板（主菜单选项 / 关卡开场选项 / 游戏内暂停选项）贡献自己的石头按钮。

宿主不再内置「MOD 菜单」按钮，也不引用任何具体菜单 MOD 的名称；没安装提供按钮的 MOD 时，原版选项面板保持原版布局。官方 `Mods/Official/Tools/modMenu` 在加载时通过此 API 注册自己的 `MOD 菜单` 入口，卸载/热重载时自动注销。

## 注册

```csharp
using Lawn;
using Lawn.Modding;
using Sexy;

public static void OnModLoaded(ModInfo theInfo)
{
    ModOptionsMenuApi.RegisterButton(
        "my_mod.open_panel",                 // 全局唯一 Id；同 Owner 重复注册覆盖，不同 Owner 冲突抛异常
        "我的面板",                           // 按钮文字
        delegate
        {
            LawnApp app = GlobalStaticVars.gSexyAppBase as LawnApp;
            if (app == null) return;
            app.KillNewOptionsDialog();      // 是否关闭选项由 MOD 回调自行决定
            // 打开自定义面板，例如 ModDialogApi.OpenDialog(...)
        },
        ModOptionsButtonScope.All,           // All / MainMenu / InGame
        100);                                // Priority 越大越靠前，同优先级按注册顺序
}
```

`Scope`：

- `All`：主菜单选项、关卡开场选项、游戏内暂停选项均显示
- `MainMenu`：仅主菜单（关卡选择界面打开的选项）
- `InGame`：仅关卡开场 / 游戏内暂停选项

回调执行时会自动进入注册该按钮的 `ModOwner` 上下文；回调异常会被隔离并写入 `ModDiagnostics`。

## 注销与清理

```csharp
ModOptionsMenuApi.UnregisterButton("my_mod.open_panel");
ModOptionsMenuApi.RemoveButtonsByOwner("my_mod"); // 通常由 MOD 卸载/热重载自动调用
```

新建的原版选项面板只获取当前可见范围内的快照；按钮数量变化在下次打开面板时生效。按钮按实际数量自动布局：单个沿用原版预留的 MOD 入口位置，多个则均匀分布，不会在未安装相关 MOD 时留下空按钮或空位。

## 其他菜单 APIs

- `ModMenuRegistry`：MOD 菜单面板内部的功能条目注册表，由外置 `modMenu` MOD 绘制与消费，与“原版选项面板上的入口按钮”分离。
- 资源包管理是宿主原生主菜单功能，不再注册为 `modMenu` 的功能条目，也不在游戏内暂停菜单出现。
