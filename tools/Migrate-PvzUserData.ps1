#requires -Version 7.6
<#
.SYNOPSIS
将桌面版 LAWN 的旧存档复制到空的新存档目录。

.DESCRIPTION
先关闭游戏。请在 Windows 上使用 PowerShell 7.6 或更高版本（.NET 10+）。
默认按未签名的 LAWN.dll 的实际完整路径计算应用标识。只询问运行时已存在的
当前用户隔离存储容器，不创建或遍历 Url.* 存储区。可用 -StoreRoot 明确指定容器
（两层随机目录之后、Url.* 之前）。同一路径原地升级通常无须迁移。

单文件发布、强签名、旧 DLL 已移动、运行时布局不同，或旧存档属于另一容器时，
直接传入两个确定的 docs\userdata 完整路径。脚本不猜测哪个存档属于哪个版本。
目标目录必须为空或不存在。拒绝链接，不合并、不覆盖、不删除。先在同级
.userdata-staging-<GUID> 中复制并逐文件校验，全部成功后整体改名。已有的
空目标会改名保留为 .userdata-empty-<GUID>。中断时原文件保留，未完成的
副本留在临时目录中，游戏不会将它们当作新存档读取。

.EXAMPLE
.\Migrate-PvzUserData.ps1 -OldLawnDll 'D:\旧版\LAWN.dll' -NewLawnDll 'D:\新版\LAWN.dll' -WhatIf

.EXAMPLE
.\Migrate-PvzUserData.ps1 -OldUserData 'D:\备份\docs\userdata' -NewUserData 'D:\新容器\AppFiles\docs\userdata' -WhatIf

去掉 -WhatIf 才会开始复制。
#>
[CmdletBinding(DefaultParameterSetName = 'Assembly', SupportsShouldProcess)]
param(
    [Parameter(Mandatory, ParameterSetName = 'Assembly')]
    [string] $OldLawnDll,
    [Parameter(Mandatory, ParameterSetName = 'Assembly')]
    [string] $NewLawnDll,
    [Parameter(ParameterSetName = 'Assembly')]
    [string] $StoreRoot,

    [Parameter(Mandatory, ParameterSetName = 'Directory')]
    [string] $OldUserData,
    [Parameter(Mandatory, ParameterSetName = 'Directory')]
    [string] $NewUserData
)

Set-StrictMode -Version Latest
$ErrorActionPreference = 'Stop'
if (-not $IsWindows -or [Environment]::Version.Major -lt 10) {
    throw '需要 Windows 上的 PowerShell 7.6+ 和 .NET 10+。'
}

# Check each component before descending. Never follow a junction into another store.
function Resolve-PvzLocalPath {
    param([string] $Path, [switch] $File, [switch] $AllowMissing)
    if ($Path -notmatch '^[A-Za-z]:[\\/]' -or $Path.Substring(2).Contains(':')) {
        throw "请提供本地磁盘完整路径，不能使用设备路径、网络路径或数据流：$Path"
    }
    $full = [IO.Path]::TrimEndingDirectorySeparator([IO.Path]::GetFullPath($Path))
    $current = [IO.Path]::GetPathRoot($full)
    foreach ($part in $full.Substring($current.Length).Split('\', [StringSplitOptions]::RemoveEmptyEntries)) {
        if ($part.EndsWith('.') -or $part.EndsWith(' ')) { throw "路径段末尾含点或空格：$part" }
        $current = [IO.Path]::Combine($current, $part)
        try { $attrs = [IO.File]::GetAttributes($current) }
        catch [IO.FileNotFoundException], [IO.DirectoryNotFoundException] {
            if ($AllowMissing) { continue }
            throw "找不到路径：$current"
        }
        if (($attrs -band [IO.FileAttributes]::ReparsePoint) -ne 0) {
            throw "拒绝链接或重分析点：$current"
        }
        if ($File -and $current -eq $full) {
            $info = Get-Item -LiteralPath $current -Force
            if ($info.PSIsContainer -or $info.LinkType) { throw "需要普通文件，拒绝链接：$current" }
        }
        elseif (($attrs -band [IO.FileAttributes]::Directory) -eq 0) {
            throw "需要目录：$current"
        }
    }
    return $full
}

function Get-PvzExistingStoreRoot {
    # GetRootDirectory and GetUserStoreForApplication can create storage, even in a preview.
    $local = [Environment]::GetFolderPath('LocalApplicationData', 'DoNotVerify')
    $base = Resolve-PvzLocalPath ([IO.Path]::Combine($local, 'IsolatedStorage'))
    $helper = [IO.IsolatedStorage.IsolatedStorageFile].Assembly.GetType('System.IO.IsolatedStorage.Helper')
    $find = ${helper}?.GetMethod('GetExistingRandomDirectory', [Reflection.BindingFlags]'Static,NonPublic,Public')
    if ($null -eq $find) { throw '当前运行时无法解析现有容器，请明确指定 -StoreRoot。' }
    $existing = $find.Invoke($null, @($base))
    if ([string]::IsNullOrEmpty($existing)) { throw '找不到已存在的隔离存储容器，请指定 -StoreRoot。' }
    return Resolve-PvzLocalPath $existing
}

function Get-PvzUserDataPath {
    param([string] $Dll, [string] $Root)
    $entry = Resolve-PvzLocalPath $Dll -File
    $name = [Reflection.AssemblyName]::GetAssemblyName($entry)
    if ([IO.Path]::GetFileName($entry) -ne 'LAWN.dll' -or $name.Name -ne 'LAWN' -or $name.GetPublicKeyToken()) {
        throw "需要未签名的 LAWN.dll。其他发布方式请明确指定两个 userdata 目录：$entry"
    }
    $helper = [IO.IsolatedStorage.IsolatedStorageFile].Assembly.GetType('System.Security.IdentityHelper')
    $hash = ${helper}?.GetMethod('GetNormalizedUriHash', [Reflection.BindingFlags]'Static,NonPublic,Public')
    if ($null -eq $hash) { throw '当前运行时无法推导应用标识，请明确指定两个 userdata 目录。' }
    $id = $hash.Invoke($null, @([Uri]::new($entry)))
    if ($id -notmatch '^[a-z0-9]{32}$') { throw '应用标识格式未知，请明确指定两个 userdata 目录。' }
    return [IO.Path]::Combine($Root, "Url.$id", 'AppFiles', 'docs', 'userdata')
}

function Assert-PvzEmptyDestination {
    param([string] $Path)
    $null = Resolve-PvzLocalPath $Path -AllowMissing
    if ([IO.Directory]::Exists($Path) -and [IO.Directory]::GetFileSystemEntries($Path).Length -ne 0) {
        throw "目标目录非空，不会合并或覆盖：$Path"
    }
}

function Get-PvzFileDigest {
    param([string] $Path)
    $file = Resolve-PvzLocalPath $Path -File
    $stream = [IO.File]::OpenRead($file)
    try { return [Convert]::ToHexString([Security.Cryptography.SHA256]::HashData($stream)) }
    finally { $stream.Dispose() }
}

if ($PSCmdlet.ParameterSetName -eq 'Assembly') {
    $root = if ($PSBoundParameters.ContainsKey('StoreRoot')) {
        Resolve-PvzLocalPath $StoreRoot
    } else { Get-PvzExistingStoreRoot }
    $OldUserData = Get-PvzUserDataPath $OldLawnDll $root
    $NewUserData = Get-PvzUserDataPath $NewLawnDll $root
}

$source = Resolve-PvzLocalPath $OldUserData
$target = Resolve-PvzLocalPath $NewUserData -AllowMissing
foreach ($dir in $source, $target) {
    if (-not $dir.EndsWith('\docs\userdata', [StringComparison]::OrdinalIgnoreCase)) {
        throw "只允许 docs\userdata 目录：$dir"
    }
}
if (("$source\").StartsWith("$target\", [StringComparison]::OrdinalIgnoreCase) -or
    ("$target\").StartsWith("$source\", [StringComparison]::OrdinalIgnoreCase)) {
    throw '新旧存档路径相同或互相包含，已停止。'
}
Assert-PvzEmptyDestination $target

# Inspect only this exact userdata subtree. Check all entries before creating any files.
$pending = [Collections.Generic.Queue[string]]::new()
$dirs = [Collections.Generic.List[string]]::new()
$files = [Collections.Generic.List[string]]::new()
$pending.Enqueue($source)
while ($pending.Count -gt 0) {
    $dir = Resolve-PvzLocalPath $pending.Dequeue()
    $dirs.Add([IO.Path]::GetRelativePath($source, $dir))
    foreach ($item in [IO.Directory]::EnumerateFileSystemEntries($dir)) {
        if ([IO.File]::GetAttributes($item) -band [IO.FileAttributes]::Directory) {
            $pending.Enqueue((Resolve-PvzLocalPath $item))
        } else {
            $file = Resolve-PvzLocalPath $item -File
            $files.Add([IO.Path]::GetRelativePath($source, $file))
        }
    }
}
if ($files.Count -eq 0) { throw "源目录没有存档文件：$source" }
if (-not $PSCmdlet.ShouldProcess($target, "从 $source 复制并校验 $($files.Count) 个文件后整体迁入，保留原档及已有空目录")) { return }

Assert-PvzEmptyDestination $target
$parent = [IO.Path]::GetDirectoryName($target)
$null = [IO.Directory]::CreateDirectory($parent)
$null = Resolve-PvzLocalPath $parent
$id = [Guid]::NewGuid().ToString('N')
$stage = [IO.Path]::Combine($parent, ".userdata-staging-$id")
$preserved = $null
$null = New-Item -ItemType Directory -Path $stage
try {
    foreach ($relative in $dirs) {
        $dest = Resolve-PvzLocalPath ([IO.Path]::Combine($stage, $relative)) -AllowMissing
        $null = [IO.Directory]::CreateDirectory($dest)
    }
    foreach ($relative in $files) {
        $from = Resolve-PvzLocalPath ([IO.Path]::Combine($source, $relative)) -File
        $to = [IO.Path]::Combine($stage, $relative)
        $null = Resolve-PvzLocalPath ([IO.Path]::GetDirectoryName($to))
        [IO.File]::Copy($from, $to, $false)
    }
    foreach ($relative in $files) {
        $expected = Get-PvzFileDigest ([IO.Path]::Combine($source, $relative))
        $actual = Get-PvzFileDigest ([IO.Path]::Combine($stage, $relative))
        if ($expected -ne $actual) { throw "文件校验失败：$relative" }
    }

    # Directory.Move never merges directories or replaces an existing target.
    Assert-PvzEmptyDestination $target
    if ([IO.Directory]::Exists($target)) {
        $backup = [IO.Path]::Combine($parent, ".userdata-empty-$id")
        [IO.Directory]::Move($target, $backup)
        $preserved = $backup
        Assert-PvzEmptyDestination $preserved
    }
    $null = Resolve-PvzLocalPath $stage
    [IO.Directory]::Move($stage, $target)
}
catch {
    $reason = $_.Exception.Message
    if ($preserved) {
        try { [IO.Directory]::Move($preserved, $target) }
        catch { Write-Warning "无法复位原目录，已保留在 $preserved" }
    }
    throw "迁移未完成，原档未改动。临时目录为 $stage。$reason"
}
[pscustomobject]@{ Source = $source; Destination = $target; FilesCopied = $files.Count; PreservedEmptyDirectory = $preserved }
