# ============================================================================
# Android 补丁型 MOD 一键构建：构建 MOD → 收集内置 MOD 到 APK Assets →
# 构建 APK → 构建期预补丁 LAWN.dll → 重打包 APK → 安装（可选热推送外置 MOD）。
#
# 背景：.NET for Android 运行时不支持 Reflection.Emit，Harmony 运行时补丁抛
# NotImplementedException；补丁型 MOD 改由 tools\ModPrepatch（Mono.Cecil）在
# 构建期把补丁 IL 注入 LAWN.dll，APK 携带已补丁程序集；运行时 ModLoader 跳过
# Harmony 阶段（见 ModLoader 的 #if ANDROID 分支）。
#
# 内置 MOD：清单见 tools\android_bundled_mods.txt；脚本把对应 MOD 产物打包进
# DotNETPvZ_Android\Assets\Mods，APK 安装后首启由 Activity1 自动解压到应用外部
# 目录并加载，无需逐个 adb push。新增/更换内置 MOD 需重跑本脚本重出 APK。
#
# 用法（仓库根目录执行）：
#   pwsh -File tools\build_android_patched.ps1 [-Device 127.0.0.1:16384] [-SkipInstall]
#
# 注意：
#   * 预补丁同时覆写 bin 与 obj 下的 LAWN.dll，随后重跑 dotnet build 使打包
#     目标用已补丁程序集重生成 blob 与签名 APK。
#   * 基线构建前强制删除旧 LAWN.dll：增量构建在源码未变时可能不重新生成它，
#     而预补丁幂等标记会跳过已补丁文件，导致新增 MOD 的补丁静默漏注入。
# ============================================================================
param(
    [string]$Device = '127.0.0.1:16384',
    [string]$Adb = 'D:\AndroidSDK\platform-tools\adb.exe',
    [switch]$SkipInstall,
    [switch]$IncludeSamples,
    [string]$MagicRoot,
    [string]$Feed,
    [switch]$StageOnly,
    # Android 发行身份：Mod = MOD 版（.mod / 2.0.2）；Magic = 魔法版（独立 .magic 包名与标题）。
    [ValidateSet('Mod','Magic')]
    [string]$Flavor = 'Mod'
)
$ErrorActionPreference = 'Stop'
$root = Split-Path $PSScriptRoot -Parent
$pkg = if ($Flavor -eq 'Magic') { 'net.mnjs.pvzcsharp.magic' } else { 'net.mnjs.pvzcsharp.mod' }

# A new tree per build excludes stale binaries, user overrides and private data.
if (!$MagicRoot) { $MagicRoot = Join-Path (Split-Path $root -Parent) 'PlantsVsZombies.NET-MagicEdition' }
$magicProject = Join-Path $MagicRoot 'PlantsVsZombies.NET-MagicEdition.sln'
if (!(Test-Path -LiteralPath $magicProject)) { throw "请用 -MagicRoot 指向 MagicEdition 源码 $magicProject" }
$work = Join-Path $root ('artifacts\android-stage\' + [guid]::NewGuid().ToString('N'))
$modsDir = Join-Path $work 'source'
$stageMods = Join-Path $work 'bundled'
$patchMods = Join-Path $work 'prepatch'
$apkAssetsMods = Join-Path $root 'DotNETPvZ_Android\Assets\Mods'
$androidProj = Join-Path $root 'DotNETPvZ_Android\DotNETPvZ_Android.csproj'
$binDll = Join-Path $root 'DotNETPvZ_Android\bin\Release\net10.0-android\LAWN.dll'
$objDll = Join-Path $root 'DotNETPvZ_Android\obj\Release\net10.0-android\LAWN.dll'
$manifestFile = Join-Path $root 'tools\android_bundled_mods.txt'
Write-Host '=== 1/6 独立构建官方、魔法版和选定示例 ==='
& (Join-Path $root 'tools\build_mod_samples.ps1') -StageRoot $modsDir -IncludeSamples:$IncludeSamples -Feed $Feed
$reference = Join-Path $root 'DotNETPvZ_GL_PC\bin\Release\net10.0\LAWN.dll'
$restoreArgs = @()
if ($Feed) { $restoreArgs = @('--source', $Feed, '-p:NuGetAudit=false') }
dotnet build $magicProject -m:1 -c Release -p:UseSharedCompilation=false "-p:LawnReference=$reference" -v:q @restoreArgs
if ($LASTEXITCODE -ne 0) { throw 'MagicEdition 构建失败' }
$magicSource = Join-Path $work 'magic'
[void][IO.Directory]::CreateDirectory($magicSource)
foreach ($dll in @('MagicLib.dll','MagicEdition.dll')) {
    Copy-Item -LiteralPath (Join-Path $MagicRoot "bin\Release\$dll") -Destination $magicSource
}
foreach ($asset in @('mod.json','spells.json','loc.json','art')) {
    Copy-Item -LiteralPath (Join-Path $MagicRoot $asset) -Destination $magicSource -Recurse
}
Write-Host '=== 2/6 生成打包和补丁清单 ==='
[void][IO.Directory]::CreateDirectory($stageMods)
[void][IO.Directory]::CreateDirectory($patchMods)
$builtIn = @{}
foreach ($line in Get-Content -LiteralPath $manifestFile -Encoding UTF8) {
    $t = $line.Trim()
    if (!$t -or $t.StartsWith('#')) { continue }
    if ($t -notmatch '^([\w.-]+)=([\w.-]+)$' -or $Matches[2] -in '.','..') { throw "无效的内置 MOD 清单行 $t" }
    $key = $Matches[1]
    $name = $Matches[2]
    $src = if ($key -eq 'magic') { $magicSource } else { Join-Path $modsDir $key }
    $json = Get-Content -LiteralPath (Join-Path $src 'mod.json') -Raw | ConvertFrom-Json
    if (!$json.id -or !$json.assembly -or $builtIn.ContainsKey($json.id) -or
        !(Test-Path -LiteralPath (Join-Path $src $json.assembly) -PathType Leaf)) { throw "缺失或重复 $key" }
    $builtIn[$json.id] = $name
    Copy-Item -LiteralPath $src -Destination (Join-Path $stageMods $name) -Recurse
}
# Only the bundle and the exact external samples to be pushed participate in Cecil injection.
Get-ChildItem -LiteralPath $stageMods -Directory | Copy-Item -Destination $patchMods -Recurse
if ($IncludeSamples) {
    foreach ($dir in Get-ChildItem -LiteralPath $modsDir -Directory) {
        $id = (Get-Content -LiteralPath (Join-Path $dir.FullName 'mod.json') -Raw | ConvertFrom-Json).id
        if (!$builtIn.ContainsKey($id)) { Copy-Item -LiteralPath $dir.FullName -Destination $patchMods -Recurse }
    }
}
$stamp = [guid]::NewGuid().ToString('N')
Set-Content -LiteralPath (Join-Path $stageMods 'bundled_version.txt') -Value $stamp -Encoding ASCII -NoNewline
Write-Host "Stage: $work"
if ($StageOnly) { return }
# Back up any previous generated tree instead of recursively deleting Assets.
if (Test-Path -LiteralPath $apkAssetsMods) { Move-Item -LiteralPath $apkAssetsMods -Destination (Join-Path $work 'previous-assets') }
Copy-Item -LiteralPath $stageMods -Destination $apkAssetsMods -Recurse

# 强制基线构建产出未补丁的 LAWN.dll（见头注释：增量构建 + 幂等标记会漏注入新 MOD）
Remove-Item $binDll, $objDll -Force -ErrorAction SilentlyContinue

Write-Host '=== 3/6 基线构建 Android APK ===' -ForegroundColor Cyan
dotnet build $androidProj -c Release -v q -nologo -m:1 -p:UseSharedCompilation=false "-p:PvzFlavor=$Flavor" @restoreArgs
if ($LASTEXITCODE -ne 0) { throw 'Android 基线构建失败' }
if (-not (Test-Path $binDll)) { throw "未找到 $binDll" }

Write-Host '=== 4/6 构建期预补丁 LAWN.dll ===' -ForegroundColor Cyan
# 游戏依赖（MonoGame.Framework / Newtonsoft.Json 等）不在 Android 构建输出目录（打包进 blob），
# 预补丁工具反射解析游戏类型时需要它们在场：从 NuGet 缓存取 lib 目录传入
$nugetCache = if ($env:NUGET_PACKAGES) { $env:NUGET_PACKAGES } else { (dotnet nuget locals global-packages --list) -replace '^.*?:\s+', '' }
$depsDirs = @()
$androidReferences = ([xml](Get-Content -LiteralPath $androidProj -Raw)).Project.ItemGroup.PackageReference
foreach ($pkgName in @('monogame.framework.android', 'newtonsoft.json')) {
    $version = ($androidReferences | Where-Object { $_.Include -eq $pkgName }).Version
    $pkgDir = Join-Path $nugetCache "$pkgName\$version"
    if (-not (Test-Path $pkgDir)) { throw "Missing restored package $pkgDir" }
    # Resolve a compatible asset, never the first directory (Newtonsoft.Json also contains net20).
    $lib = Get-ChildItem (Join-Path $pkgDir 'lib') -Directory -ErrorAction Stop |
        Where-Object { $_.Name -like 'net*-android*' -or $_.Name -eq 'netstandard2.0' } |
        Sort-Object Name -Descending | Select-Object -First 1
    if (!$lib) { throw "No compatible asset found for $pkgName $version" }
    $depsDirs += $lib.FullName
}
$depsArg = $depsDirs -join ';'

$prepatchProj = Join-Path $root 'tools\ModPrepatch\ModPrepatch.csproj'
$prepatchDll = Join-Path $root 'tools\ModPrepatch\bin\Release\net10.0\ModPrepatch.dll'
dotnet build $prepatchProj -c Release -v q -nologo -m:1 -p:UseSharedCompilation=false @restoreArgs
if ($LASTEXITCODE -ne 0) { throw 'ModPrepatch 构建失败' }



foreach ($dll in @($binDll, $objDll) | Where-Object { Test-Path $_ }) {
    Write-Host "预补丁: $dll" -ForegroundColor Cyan
    dotnet $prepatchDll $dll $patchMods --in-place --deps $depsArg
    if ($LASTEXITCODE -ne 0) { throw "预补丁失败: $dll" }
}

# 自动全量 Hook（方案 A 扩展）：扫描 LAWN.dll 所有安全可注入方法，在入口/出口注入
# ModDynamicHooks 通用桥调用，并生成方法签名目录 artifacts\mod_hooks_catalog.json。
Write-Host '自动全量 Hook 注入（ModHooksGen）...' -ForegroundColor Cyan
$hooksGenProj = Join-Path $root 'tools\ModHooksGen\ModHooksGen.csproj'
$hooksGenDll = Join-Path $root 'tools\ModHooksGen\bin\Release\net10.0\ModHooksGen.dll'
dotnet build $hooksGenProj -c Release -v q -nologo -m:1 -p:UseSharedCompilation=false @restoreArgs
if ($LASTEXITCODE -ne 0) { throw 'ModHooksGen 构建失败' }

$hooksCatalog = Join-Path $root 'artifacts\mod_hooks_catalog.json'
foreach ($dll in @($binDll, $objDll) | Where-Object { Test-Path $_ }) {
    dotnet $hooksGenDll $dll --in-place --catalog $hooksCatalog --deps $depsArg
    if ($LASTEXITCODE -ne 0) { throw "自动 Hook 注入失败: $dll" }
}

Write-Host '=== 5/6 重打包 APK（使用已补丁 LAWN.dll）===' -ForegroundColor Cyan
dotnet build $androidProj -c Release -v q -nologo -m:1 -p:UseSharedCompilation=false "-p:PvzFlavor=$Flavor" @restoreArgs
if ($LASTEXITCODE -ne 0) { throw 'Android 重打包构建失败' }

if ($SkipInstall) {
    Write-Host '已跳过安装（-SkipInstall）。' -ForegroundColor Yellow
    return
}

Write-Host '=== 6/6 安装 APK（内置 MOD 随包生效）===' -ForegroundColor Cyan
$apk = Join-Path $root "DotNETPvZ_Android\bin\Release\net10.0-android\${pkg}-Signed.apk"
& $Adb -s $Device install -r $apk
if ($LASTEXITCODE -ne 0) { throw 'APK 安装失败' }
if ($IncludeSamples) {
    pwsh -NoProfile -File (Join-Path $root 'tools\deploy_mods_android.ps1') -Device $Device -Adb $Adb -IncludeSamples -SourceMods $modsDir
    if ($LASTEXITCODE -ne 0) { throw '示例 MOD 推送失败' }
}

Write-Host '完成。验证：' -ForegroundColor Cyan
Write-Host "  & $Adb -s $Device logcat -d | Select-String 'PVZ-MOD|PREPATCH-PROBE'" -ForegroundColor Cyan
