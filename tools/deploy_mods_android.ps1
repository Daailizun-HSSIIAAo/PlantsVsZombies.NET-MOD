# ============================================================================
# 部署已构建 MOD 到 Android 设备（MuMu 等）：推送到应用外部文件目录。
#
# 用法（仓库根目录执行）：
#   pwsh -File tools\deploy_mods_android.ps1 [-Device 127.0.0.1:16384]
#
# 前置：
#   * 先运行 tools\build_mod_samples.ps1 构建 MOD（产物取自 PC 游戏目录 Mods\）；
#   * 设备已 adb connect（MuMu 12 默认 127.0.0.1:16384）。
#
# 设备侧 MOD 目录：
#   /sdcard/Android/data/net.mnjs.pvzcsharp.mod/files/Mods/<modId>/
#   （游戏侧 Activity1 以 ExternalFilesDir 为 MOD 根目录，回落内部目录）
#
# 适用性：
#   * 官方 MOD 与魔法版已随 APK 内置（清单见 tools\android_bundled_mods.txt），
#     首启自动解压，本脚本自动跳过这些内置 MOD，避免同 id 重复拒载；
#     本脚本用于推送示例 MOD 或自行替换/追加外置 MOD。
#   * 事件型 MOD（如 modMenu）：本脚本热推送即可生效。
#   * 补丁型 MOD（Harmony 补丁）：Android 经构建期 Cecil 预补丁注入 LAWN.dll（见
#     tools\build_android_patched.ps1 与 Mods\README.md）；新增/修改补丁型 MOD 后
#     必须重跑该管线重出 APK，本脚本只负责把产物推送到设备。
#   * adb push 直写应用目录在 Android 12+ 会因 fchown 被拒，脚本经 /data/local/tmp staging 中转。
#
# 部署后自动重启应用生效；加载日志见 logcat（tag: PVZ-MOD）与
#   设备侧 Mods\mods_log.txt。
# ============================================================================
param(
    [string]$Device = '127.0.0.1:16384',
    [string]$Adb = 'D:\AndroidSDK\platform-tools\adb.exe',
    [switch]$IncludeSamples
)
$ErrorActionPreference = 'Stop'
$root = Split-Path $PSScriptRoot -Parent
$pkg = 'net.mnjs.pvzcsharp.mod'
$srcMods = Join-Path $root 'DotNETPvZ_DX_PC\bin\Release\netcoreapp3.1\Mods'
$remoteRoot = "/sdcard/Android/data/$pkg/files/Mods"

if (-not (Test-Path $srcMods)) {
    throw "未找到 MOD 产物，请先运行 tools\build_mod_samples.ps1：$srcMods"
}
& $Adb -s $Device get-state | Out-Null

$manifestFile = Join-Path $root 'tools\android_bundled_mods.txt'
$magicSource = [string][char]0x9B54 + [char]0x6CD5 + [char]0x7248
$bundledSources = @()
if (Test-Path $manifestFile) {
    foreach ($line in Get-Content $manifestFile -Encoding UTF8) {
        $t = $line.Trim()
        if ($t.Length -eq 0 -or $t.StartsWith('#')) { continue }
        $key = $t.Split('=')[0].Trim()
        $bundledSources += $(if ($key -eq 'magic') { $magicSource } else { $key })
    }
}
$dirs = Get-ChildItem $srcMods -Directory | Where-Object { $bundledSources -notcontains $_.Name }
Write-Host "已排除 APK 内置 MOD 源目录：$($bundledSources -join ', ')" -ForegroundColor DarkGray
if (-not $dirs) { Write-Host '没有需要外置推送的 MOD（内置 MOD 已随 APK）。' -ForegroundColor Yellow }
$sampleIds = @('add_all_demo','armor_demo','auto_hooks_demo','content_pack_demo','elite_forms','hot_hooks_demo','optional_api_demo','p0_selftest','prepatch_probe','sunflower_boost','zombie_damage_log','formpool_demo_local','plant_status_demo','anim_track_demo','plant_zombie_plus','custom_world_demo','spell_ui_demo','extra_levels')
if (-not $IncludeSamples) {
    # 默认只部署官方运行 MOD；清理设备上旧版本遗留的示例/演示 MOD（不影响玩家自行安装的其它 MOD）。
    foreach ($id in $sampleIds) { & $Adb -s $Device shell "rm -rf '$remoteRoot/$id'" | Out-Null }
}
foreach ($dir in $dirs) {
    if (-not $IncludeSamples -and ($sampleIds -contains $dir.Name)) { continue }
    $remote = "$remoteRoot/$($dir.Name)"
    & $Adb -s $Device shell "mkdir -p '$remote'"
    Get-ChildItem $dir.FullName -File | Where-Object { $_.Name -notmatch '_log\.txt$' } | ForEach-Object {
        # adb push 直接写应用目录会因 fchown 被拒（Android 12+ 限制）：
        # 先推 /data/local/tmp staging，再 shell cp 到目标（umask 宽松环境）
        $staged = "/data/local/tmp/pvzmods_deploy/$($_.Name)"
        & $Adb -s $Device shell "mkdir -p '/data/local/tmp/pvzmods_deploy'" | Out-Null
        & $Adb -s $Device push $_.FullName "$staged" | Out-Null
        & $Adb -s $Device shell "cp '$staged' '$remote/' && rm -f '$staged'" | Out-Null
        Write-Host "已推送 $($_.Name) -> $remote" -ForegroundColor Green
    }
    # 同步 MOD 自有资源子目录（art/fonts、art/images、config 等；不部署源码 bin/obj）
    Get-ChildItem $dir.FullName -Directory | Where-Object { $_.Name -notin @('bin','obj','src') } | ForEach-Object {
        $sub = $_.Name
        $stageRoot = '/data/local/tmp/pvzmods_deploy_sub'
        & $Adb -s $Device shell "rm -rf '$stageRoot'; mkdir -p '$stageRoot'" | Out-Null
        & $Adb -s $Device push $_.FullName "$stageRoot/" | Out-Null
        & $Adb -s $Device shell "rm -rf '$remote/$sub'; cp -R '$stageRoot/$sub' '$remote/$sub'; rm -rf '$stageRoot'" | Out-Null
        Write-Host "已推送目录 $sub -> $remote/$sub" -ForegroundColor Green
    }
}

# adb(shell) 创建的目录/文件权限受 umask 影响可能过严，应用进程读不到；统一放开
& $Adb -s $Device shell "chmod -R 777 '$remoteRoot'" 2>&1 | Out-Null

# 资源包系统独立于 MOD：同步工作区 ResourcePacks/ 到设备 files/ResourcePacks/（不放入 Mods/，不覆盖 enabled.json）
$packSrc = Join-Path $root 'ResourcePacks'
$remotePacks = "/sdcard/Android/data/$pkg/files/ResourcePacks"
if (Test-Path $packSrc) {
    & $Adb -s $Device shell "mkdir -p '$remotePacks'" | Out-Null
    Get-ChildItem $packSrc -Force | Where-Object { $_.Name -notmatch '^\.' -and $_.Name -ne 'enabled.json' -and $_.Name -ne 'README.md' } | ForEach-Object {
        $stageRoot = '/data/local/tmp/pvzrps_deploy'
        & $Adb -s $Device shell "rm -rf '$stageRoot'; mkdir -p '$stageRoot'" | Out-Null
        & $Adb -s $Device push $_.FullName "$stageRoot/" | Out-Null
        $staged = "$stageRoot/$($_.Name)"
        & $Adb -s $Device shell "rm -rf '$remotePacks/$($_.Name)'; cp -R '$staged' '$remotePacks/' && rm -rf '$stageRoot'" | Out-Null
        Write-Host "已推送资源包 $($_.Name) -> $remotePacks" -ForegroundColor Green
    }
    & $Adb -s $Device shell "chmod -R 777 '$remotePacks'" 2>&1 | Out-Null
}

Write-Host "`n重启应用使 MOD 生效..." -ForegroundColor Cyan
& $Adb -s $Device shell am force-stop $pkg
& $Adb -s $Device shell monkey -p $pkg -c android.intent.category.LAUNCHER 1 | Out-Null
Write-Host "完成。验证加载日志：`n  & $Adb -s $Device logcat -d | Select-String PVZ-MOD" -ForegroundColor Cyan
