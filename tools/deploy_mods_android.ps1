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
    [switch]$IncludeSamples,
    [string]$SourceMods
)
$ErrorActionPreference = 'Stop'
$root = Split-Path $PSScriptRoot -Parent
$pkg = 'net.mnjs.pvzcsharp.mod'
if (!$SourceMods) { $SourceMods = Join-Path $root 'DotNETPvZ_DX_PC\bin\Release\net10.0-windows\Mods' }
if (!(Test-Path -LiteralPath $SourceMods -PathType Container)) { throw "找不到 MOD 产物 $SourceMods" }

function Invoke-CheckedAdb {
    & $Adb -s $Device @args
    if ($LASTEXITCODE -ne 0) { throw "adb $($args[0]) failed ($LASTEXITCODE). Deployment stopped." }
}
function Send-PvzTree([IO.FileSystemInfo]$Item, [string]$Category) {
    $name = $Item.Name
    if ($name -match "['\r\n/\\]" -or $name.StartsWith('.')) { throw "Unsupported install name $name" }
    $files = "/sdcard/Android/data/$pkg/files"
    $token = [guid]::NewGuid().ToString('N')
    $temp = "/data/local/tmp/pvz-$token"
    $swap = "$files/.pvz-update/$token"
    $old = "$swap/previous"
    $next = "$swap/next"
    $target = "$files/$Category/$name"
    Invoke-CheckedAdb shell "mkdir -p '$temp' '$swap' '$files/$Category'" | Out-Null
    try {
        Invoke-CheckedAdb push $Item.FullName "$temp/" | Out-Null
        $inputPath = "$temp/$name"
        if ($Item.PSIsContainer) {
            # Preserve extra files and edits. Refresh binaries separately. A complete previous
            # version remains outside the loader's search path even after successful activation.
            $prepare = "set -e; mkdir '$next'; if [ -d '$target' ]; then cp -R '$target/.' '$next/'; fi; cp -Rn '$inputPath/.' '$next/'"
            if ($Category -eq 'Mods') {
                $manifest = Get-Content -LiteralPath (Join-Path $Item.FullName 'mod.json') -Raw | ConvertFrom-Json
                $entry = $manifest.assembly
                if (!$entry -or $entry -match "['\r\n/\\]" -or $entry -notlike '*.dll') { throw "Invalid entry DLL $entry" }
                $localDll = Join-Path $Item.FullName $entry
                if (!(Test-Path -LiteralPath $localDll -PathType Leaf) -or (Get-Item -LiteralPath $localDll).Length -eq 0) { throw "Missing entry DLL $entry" }
                # An edited live manifest wins when its entry still exists. Changing the entry name
                # needs a matching new manifest. Never keep launching a stale DLL after a successful push.
                $prior = Invoke-CheckedAdb shell "set -e; if [ -f '$target/mod.json' ]; then cat '$target/mod.json'; fi"
                if ($prior) {
                    $installed = ($prior -join [Environment]::NewLine) | ConvertFrom-Json
                    if ($installed.id -ne $manifest.id) { throw "Unrelated MOD already installed at $target" }
                    if ($installed.assembly -cne $entry) { $prepare += "; cp -f '$inputPath/mod.json' '$next/mod.json'" }
                }
                $prepare += "; for f in '$inputPath'/*.dll; do test -f ""`$f"" && cp -f ""`$f"" '$next/'; done; test -s '$next/$entry'; test -s '$next/mod.json'"
            }
        } else {
            $prepare = "set -e; cp '$inputPath' '$next'; test -f '$next'"
        }
        Invoke-CheckedAdb shell $prepare | Out-Null
        $children = if ($Item.PSIsContainer) { @(Get-ChildItem -LiteralPath $Item.FullName -File -Recurse -Force) } else { @($Item) }
        # Verify every uploaded file, and the staged launch binaries, before touching the live path.
        $checks = [Collections.Generic.List[string]]::new()
        foreach ($file in $children) {
            $suffix = if ($Item.PSIsContainer) { '/' + [IO.Path]::GetRelativePath($Item.FullName, $file.FullName).Replace('\','/') } else { '' }
            if ($suffix -match "['\r\n]") { throw "Unsupported asset name $suffix" }
            $sum = (Get-FileHash -LiteralPath $file.FullName -Algorithm SHA256).Hash.ToLowerInvariant()
            $checks.Add("echo '$sum  $inputPath$suffix' | sha256sum -c - >/dev/null")
            if (!$Item.PSIsContainer -or ($Category -eq 'Mods' -and $suffix -match '^/[^/]+\.dll$')) {
                $checks.Add("echo '$sum  $next$suffix' | sha256sum -c - >/dev/null")
            } else { $checks.Add("test -f '$next$suffix'") }
            if ($checks.Count -ge 12) { Invoke-CheckedAdb shell ('set -e; ' + ($checks -join '; ')) | Out-Null; $checks.Clear() }
        }
        if ($checks.Count) { Invoke-CheckedAdb shell ('set -e; ' + ($checks -join '; ')) | Out-Null }
        $commit = "if [ -e '$target' ]; then mv '$target' '$old' || exit 1; fi; if ! mv '$next' '$target'; then if [ -e '$old' ]; then mv '$old' '$target' || exit 2; fi; exit 1; fi"
        Invoke-CheckedAdb shell $commit | Out-Null
        Write-Host "已验证并部署 $target，原版本如存在则保存在 $old"
    } finally {
        # Only the uniquely named scratch upload is disposable.
        try { Invoke-CheckedAdb shell "rm -rf '$temp'" | Out-Null } catch { Write-Warning "临时上传未清理 $temp" }
    }
}
Invoke-CheckedAdb get-state | Out-Null
$bundled = @{}
foreach ($line in Get-Content -LiteralPath (Join-Path $root 'tools\android_bundled_mods.txt')) {
    if ($line.Trim() -match '^[\w.-]+=([\w.-]+)$') { $bundled[$Matches[1]] = $true }
}
$samples = @{}
foreach ($json in Get-ChildItem -LiteralPath (Join-Path $root 'Mods\Samples') -Recurse -Filter 'mod.json' -File) {
    $samples[(Get-Content -LiteralPath $json.FullName -Raw | ConvertFrom-Json).id] = $true
}
foreach ($dir in Get-ChildItem -LiteralPath $SourceMods -Directory) {
    $json = Join-Path $dir.FullName 'mod.json'
    if (!(Test-Path -LiteralPath $json -PathType Leaf)) { continue }
    $id = (Get-Content -LiteralPath $json -Raw | ConvertFrom-Json).id
    if (!$id -or $bundled.ContainsKey($id) -or (!$IncludeSamples -and $samples.ContainsKey($id))) { continue }
    Send-PvzTree $dir 'Mods'
}
$packSrc = Join-Path $root 'ResourcePacks'
if (Test-Path -LiteralPath $packSrc) {
    foreach ($item in Get-ChildItem -LiteralPath $packSrc -Force) {
        if ($item.Name -notmatch '^\.' -and $item.Name -notin 'enabled.json','README.md') { Send-PvzTree $item 'ResourcePacks' }
    }
}
Invoke-CheckedAdb shell am force-stop $pkg
Invoke-CheckedAdb shell monkey -p $pkg -c android.intent.category.LAUNCHER 1 | Out-Null
