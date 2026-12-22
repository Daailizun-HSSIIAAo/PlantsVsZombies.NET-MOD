# ============================================================================
# Android 补丁型 MOD 一键构建：构建 MOD → 构建 APK → 构建期预补丁 LAWN.dll
# → 重打包 APK → 安装 → 推送 MOD。
#
# 背景：.NET for Android 运行时不支持 Reflection.Emit，Harmony 运行时补丁抛
# NotImplementedException；补丁型 MOD 改由 tools\ModPrepatch（Mono.Cecil）在
# 构建期把补丁 IL 注入 LAWN.dll，APK 携带已补丁程序集；运行时 ModLoader 跳过
# Harmony 阶段（见 ModLoader 的 #if ANDROID 分支）。
#
# 用法（仓库根目录执行）：
#   pwsh -File tools\build_android_patched.ps1 [-Device 127.0.0.1:16384] [-SkipInstall]
#
# 注意：
#   * 补丁集合在 APK 构建期固定：新增补丁型 MOD 需重跑本脚本；事件型 MOD 仍可
#     单独用 tools\deploy_mods_android.ps1 热推送；
#   * 预补丁同时覆写 bin 与 obj 下的 LAWN.dll，随后重跑 dotnet build 使打包
#     目标用已补丁程序集重生成 blob 与签名 APK。
#   * 基线构建前强制删除旧 LAWN.dll：增量构建在源码未变时可能不重新生成它，
#     而预补丁幂等标记会跳过已补丁文件，导致新增 MOD 的补丁静默漏注入。
# ============================================================================
param(
    [string]$Device = '127.0.0.1:16384',
    [string]$Adb = 'D:\AndroidSDK\platform-tools\adb.exe',
    [switch]$SkipInstall,
    [switch]$IncludeSamples
)
$ErrorActionPreference = 'Stop'
$root = Split-Path $PSScriptRoot -Parent
$pkg = 'net.mnjs.pvzcsharp.mod'

Write-Host '=== 1/5 构建 MOD 示例 ===' -ForegroundColor Cyan
if ($IncludeSamples) { pwsh -NoProfile -File (Join-Path $root 'tools\build_mod_samples.ps1') -IncludeSamples }
else { pwsh -NoProfile -File (Join-Path $root 'tools\build_mod_samples.ps1') }
if ($LASTEXITCODE -ne 0) { throw 'MOD 构建失败' }

$androidProj = Join-Path $root 'DotNETPvZ_Android\DotNETPvZ_Android.csproj'
$binDll = Join-Path $root 'DotNETPvZ_Android\bin\Release\net10.0-android\LAWN.dll'
$objDll = Join-Path $root 'DotNETPvZ_Android\obj\Release\net10.0-android\LAWN.dll'
$modsDir = Join-Path $root 'DotNETPvZ_DX_PC\bin\Release\netcoreapp3.1\Mods'

# 强制基线构建产出未补丁的 LAWN.dll（见头注释：增量构建 + 幂等标记会漏注入新 MOD）
Remove-Item $binDll, $objDll -Force -ErrorAction SilentlyContinue

Write-Host '=== 2/5 基线构建 Android APK ===' -ForegroundColor Cyan
dotnet build $androidProj -c Release -v q -nologo
if ($LASTEXITCODE -ne 0) { throw 'Android 基线构建失败' }
if (-not (Test-Path $binDll)) { throw "未找到 $binDll" }

Write-Host '=== 3/5 构建期预补丁 LAWN.dll ===' -ForegroundColor Cyan
# 游戏依赖（MonoGame.Framework / Newtonsoft.Json 等）不在 Android 构建输出目录（打包进 blob），
# 预补丁工具反射解析游戏类型时需要它们在场：从 NuGet 缓存取 lib 目录传入
$nugetCache = Join-Path $env:USERPROFILE '.nuget\packages'
$depsDirs = @()
foreach ($pkgName in @('monogame.framework.android', 'newtonsoft.json')) {
    $pkgDir = Join-Path $nugetCache $pkgName
    if (-not (Test-Path $pkgDir)) { continue }
    $ver = Get-ChildItem $pkgDir -Directory | Select-Object -First 1
    if (-not $ver) { continue }
    $lib = Get-ChildItem (Join-Path $ver.FullName 'lib') -Directory -ErrorAction SilentlyContinue | Select-Object -First 1
    if ($lib) { $depsDirs += $lib.FullName }
}
$depsArg = $depsDirs -join ';'

$prepatchProj = Join-Path $root 'tools\ModPrepatch\ModPrepatch.csproj'
$prepatchDll = Join-Path $root 'tools\ModPrepatch\bin\Release\net9.0\ModPrepatch.dll'
dotnet build $prepatchProj -c Release -v q -nologo
if ($LASTEXITCODE -ne 0) { throw 'ModPrepatch 构建失败' }
# 关闭常驻 MSBuild/编译器服务器，降低构建产物文件句柄占用导致的覆写冲突
dotnet build-server shutdown 2>&1 | Out-Null

foreach ($dll in @($binDll, $objDll) | Where-Object { Test-Path $_ }) {
    Write-Host "预补丁: $dll" -ForegroundColor Cyan
    dotnet $prepatchDll $dll $modsDir --in-place --deps $depsArg
    if ($LASTEXITCODE -ne 0) { throw "预补丁失败: $dll" }
}

# 自动全量 Hook（方案 A 扩展）：扫描 LAWN.dll 所有安全可注入方法，在入口/出口注入
# ModDynamicHooks 通用桥调用，并生成方法签名目录 artifacts\mod_hooks_catalog.json。
Write-Host '自动全量 Hook 注入（ModHooksGen）...' -ForegroundColor Cyan
$hooksGenProj = Join-Path $root 'tools\ModHooksGen\ModHooksGen.csproj'
$hooksGenDll = Join-Path $root 'tools\ModHooksGen\bin\Release\net9.0\ModHooksGen.dll'
dotnet build $hooksGenProj -c Release -v q -nologo
if ($LASTEXITCODE -ne 0) { throw 'ModHooksGen 构建失败' }
dotnet build-server shutdown 2>&1 | Out-Null
$hooksCatalog = Join-Path $root 'artifacts\mod_hooks_catalog.json'
foreach ($dll in @($binDll, $objDll) | Where-Object { Test-Path $_ }) {
    dotnet $hooksGenDll $dll --in-place --catalog $hooksCatalog --deps $depsArg
    if ($LASTEXITCODE -ne 0) { throw "自动 Hook 注入失败: $dll" }
}

Write-Host '=== 4/5 重打包 APK（使用已补丁 LAWN.dll）===' -ForegroundColor Cyan
dotnet build $androidProj -c Release -v q -nologo
if ($LASTEXITCODE -ne 0) { throw 'Android 重打包构建失败' }

if ($SkipInstall) {
    Write-Host '已跳过安装/推送（-SkipInstall）。' -ForegroundColor Yellow
    return
}

Write-Host '=== 5/5 安装并推送 MOD ===' -ForegroundColor Cyan
$apk = Join-Path $root 'DotNETPvZ_Android\bin\Release\net10.0-android\net.mnjs.pvzcsharp.mod-Signed.apk'
& $Adb -s $Device install -r $apk
if ($LASTEXITCODE -ne 0) { throw 'APK 安装失败' }
if ($IncludeSamples) { pwsh -NoProfile -File (Join-Path $root 'tools\deploy_mods_android.ps1') -Device $Device -Adb $Adb -IncludeSamples }
else { pwsh -NoProfile -File (Join-Path $root 'tools\deploy_mods_android.ps1') -Device $Device -Adb $Adb }
if ($LASTEXITCODE -ne 0) { throw 'MOD 推送失败' }

Write-Host '完成。验证：' -ForegroundColor Cyan
Write-Host "  & $Adb -s $Device logcat -d | Select-String 'PVZ-MOD|PREPATCH-PROBE'" -ForegroundColor Cyan
