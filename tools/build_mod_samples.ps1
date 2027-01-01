# ============================================================================
# 构建示例 MOD 并部署到游戏执行目录的 Mods\ 下。
#
# 用法（仓库根目录执行）：
#   pwsh -File tools\build_mod_samples.ps1
#
# 部署目标（存在才部署）：
#   DotNETPvZ_DX_PC\bin\Release\net10.0-windows\Mods\<modId>\{<dll>, mod.json}
#   DotNETPvZ_GL_PC\bin\Release\net10.0\Mods\<modId>\{<dll>, mod.json}
#
# 部署后自检：
#   .\DotNETPvZ_DX_PC\bin\Release\net10.0-windows\LAWN.exe --mod-verify
#   报告见同目录 mod_verify_report.txt / mods_log.txt
# ============================================================================
param([switch]$IncludeSamples, [string]$StageRoot, [string]$Feed)
$ErrorActionPreference = 'Stop'
$root = Split-Path $PSScriptRoot -Parent

$mods = @(
    @{ Id = 'modmenu';            Proj = 'Mods\Official\Tools\modMenu\modMenu.csproj';     Dll = 'modMenu.dll' },
    @{ Id = 'add_all';            Proj = 'Mods\Official\API\addAll\addAll.csproj';         Dll = 'AddAllMod.dll' },
    @{ Id = 'sunflower_boost';   Proj = 'Mods\Samples\SunflowerBoost\SunflowerBoost.csproj';   Dll = 'SunflowerBoost.dll' },
    @{ Id = 'zombie_damage_log'; Proj = 'Mods\Samples\ZombieDamageLog\ZombieDamageLog.csproj'; Dll = 'ZombieDamageLog.dll' },
    @{ Id = 'prepatch_probe';    Proj = 'Mods\Samples\PrepatchProbe\PrepatchProbe.csproj';    Dll = 'PrepatchProbe.dll' },
    @{ Id = 'hot_hooks_demo';    Proj = 'Mods\Samples\HotHooksDemo\HotHooksDemo.csproj';    Dll = 'HotHooksDemo.dll' },
    @{ Id = 'auto_hooks_demo';   Proj = 'Mods\Samples\AutoHooksDemo\AutoHooksDemo.csproj';   Dll = 'AutoHooksDemo.dll' },
    @{ Id = 'add_all_demo';      Proj = 'Mods\Samples\AddAllDemo\AddAllDemoMod.csproj';      Dll = 'AddAllDemoMod.dll' },
    @{ Id = 'optional_api_demo'; Proj = 'Mods\Samples\OptionalApiDemo\OptionalApiDemoMod.csproj'; Dll = 'OptionalApiDemoMod.dll' },
    @{ Id = 'graph_service_demo'; Proj = 'Mods\Samples\GraphServiceDemo\GraphServiceDemo.csproj'; Dll = 'GraphServiceDemoMod.dll' },
    @{ Id = 'elite_forms';       Proj = 'Mods\Samples\EliteFormsDemo\EliteFormsMod.csproj';     Dll = 'EliteFormsMod.dll' },
    @{ Id = 'elite_waves';       Proj = 'Mods\Official\Tools\elite_waves\EliteWavesMod.csproj'; Dll = 'EliteWavesMod.dll' },
    @{ Id = 'stage_debug';       Proj = 'Mods\Official\Tools\stageDebug\StageDebugMod.csproj';   Dll = 'StageDebugMod.dll' },
    @{ Id = 'head_tuner';        Proj = 'Mods\Official\Tools\headTuner\HeadTunerMod.csproj';  Dll = 'HeadTunerMod.dll' },
    @{ Id = 'cheat_debug';       Proj = 'Mods\Official\Tools\cheatDebug\CheatDebugMod.csproj'; Dll = 'CheatDebugMod.dll' },
    @{ Id = 'extra_levels';      Proj = 'Mods\Samples\ExtraLevels\ExtraLevelsMod.csproj';     Dll = 'ExtraLevelsMod.dll' },
    @{ Id = 'p0_selftest';       Proj = 'Mods\Samples\AddAllP0SelfTest\P0SelfTestMod.csproj'; Dll = 'P0SelfTestMod.dll' },
    @{ Id = 'content_pack_demo'; Proj = 'Mods\Samples\ContentPackDemo\ContentPackDemo.csproj'; Dll = 'ContentPackDemoMod.dll' },
    @{ Id = 'plant_status_demo'; Proj = 'Mods\Samples\PlantStatusDemo\PlantStatusDemo.csproj'; Dll = 'PlantStatusDemo.dll' },
    @{ Id = 'art_fx_demo';       Proj = 'Mods\Samples\ArtFxDemo\ArtFxDemo.csproj';           Dll = 'ArtFxDemo.dll' },
    @{ Id = 'armor_demo';        Proj = 'Mods\Samples\ArmorDemo\ArmorDemoMod.csproj';       Dll = 'ArmorDemoMod.dll' },
    @{ Id = 'anim_track_demo';   Proj = 'Mods\Samples\AnimTrackDemo\AnimTrackDemo.csproj';   Dll = 'AnimTrackDemo.dll' },
    @{ Id = 'plant_zombie_plus'; Proj = 'Mods\Samples\PlantZombiePlus\PlantZombiePlus.csproj'; Dll = 'PlantZombiePlus.dll' },
    @{ Id = 'custom_world_demo'; Proj = 'Mods\Samples\CustomWorldDemo\CustomWorldDemoMod.csproj'; Dll = 'CustomWorldDemoMod.dll' },
    @{ Id = 'custom_map_demo'; Proj = 'Mods\Samples\CustomMapDemo\CustomMapDemoMod.csproj'; Dll = 'CustomMapDemoMod.dll' },
    @{ Id = 'seed_packet_style_demo'; Proj = 'Mods\Samples\SeedPacketStyleDemo\SeedPacketStyleDemoMod.csproj'; Dll = 'SeedPacketStyleDemoMod.dll' },
    @{ Id = 'spell_ui_demo'; Proj = 'Mods\Samples\SpellUIDemo\SpellUIDemoMod.csproj'; Dll = 'SpellUIDemoMod.dll' },
    @{ Id = 'mp_pvp_demo'; Proj = 'Mods\Official\Multiplayer\PvpDemo\MpPvpDemo.csproj'; Dll = 'MpPvpDemo.dll' },
    @{ Id = 'mp_zvz_demo'; Proj = 'Mods\Official\Multiplayer\ZvzDemo\MpZvzDemo.csproj'; Dll = 'MpZvzDemo.dll' },
    @{ Id = 'mp_coop_demo'; Proj = 'Mods\Official\Multiplayer\CoopDemo\MpCoopDemo.csproj'; Dll = 'MpCoopDemo.dll' }
)


# First build and validate the entire selected set. A failed build must never clean an installed MOD.
$selected = @($mods | Where-Object { $IncludeSamples -or -not $_.Proj.StartsWith('Mods\Samples\') })
$pack = Join-Path ([IO.Path]::GetTempPath()) ('PvZ-build-' + [guid]::NewGuid().ToString('N'))
[void][IO.Directory]::CreateDirectory($pack)
$solution = Join-Path $pack 'desktop.slnx'
$projects = @('DotNETPvZ_DX_PC\DotNETPvZ_DX_PC.csproj', 'DotNETPvZ_GL_PC\DotNETPvZ_GL_PC.csproj') + $selected.Proj
$entries = foreach ($p in $projects) {
    '<Project Path="' + [Security.SecurityElement]::Escape((Join-Path $root $p)) + '" />'
}
@('<Solution>') + $entries + @('</Solution>') | Set-Content -LiteralPath $solution -Encoding utf8
$restoreArgs = @()
if ($Feed) { $restoreArgs = @('--source', $Feed, '-p:NuGetAudit=false') }
dotnet build $solution -c Release -m:1 -p:UseSharedCompilation=false -v:q @restoreArgs
if ($LASTEXITCODE -ne 0) { throw '构建失败，原有 MOD 未更改' }

foreach ($m in $selected) {
    $project = Split-Path (Join-Path $root $m.Proj) -Parent
    $binary = Join-Path $project 'bin\Release'
    $dst = Join-Path $pack $m.Id
    [void][IO.Directory]::CreateDirectory($dst)
    $manifest = Get-Content -LiteralPath (Join-Path $project 'mod.json') -Raw -Encoding UTF8 | ConvertFrom-Json
    if ($manifest.id -ne $m.Id -or $manifest.assembly -ne $m.Dll -or
        !(Test-Path -LiteralPath (Join-Path $binary $m.Dll) -PathType Leaf)) { throw "无效的 MOD 产物 $($m.Id)" }
    # Only ship the entry assembly and private kit libraries, never a second LAWN/Harmony.
    Copy-Item -LiteralPath (Join-Path $binary $m.Dll) -Destination $dst
    if ((Get-Content -Raw -LiteralPath (Join-Path $root $m.Proj)) -match 'addAllKit[\\/]') {
        Copy-Item -LiteralPath (Join-Path $binary 'AddAllKit.dll') -Destination $dst
    }
    Get-ChildItem -LiteralPath $project -Filter '*.json' -File | Copy-Item -Destination $dst
    foreach ($sub in @('art','assets')) {
        $dir = Join-Path $project $sub
        if (Test-Path -LiteralPath $dir -PathType Container) { Copy-Item -LiteralPath $dir -Destination $dst -Recurse }
    }
}

if ($StageRoot) {
    # Android packaging uses an empty release tree, not a player's Mods directory.
    if ((Test-Path -LiteralPath $StageRoot) -and (Get-ChildItem -Force -LiteralPath $StageRoot)) { throw 'StageRoot 必须是空目录' }
    [void][IO.Directory]::CreateDirectory($StageRoot)
    foreach ($m in $selected) { Copy-Item -LiteralPath (Join-Path $pack $m.Id) -Destination $StageRoot -Recurse }
} else {
    if (-not ('PvZBundleInstaller' -as [type])) { Add-Type -Path (Join-Path $root 'DotNETPvZ_Android\PvZBundleInstaller.cs') }
    $targets = @('DotNETPvZ_DX_PC\bin\Release\net10.0-windows\Mods', 'DotNETPvZ_GL_PC\bin\Release\net10.0\Mods')
    foreach ($target in $targets) {
        $modsRoot = Join-Path $root $target
        [void][IO.Directory]::CreateDirectory($modsRoot)
        $installed = @{}
        foreach ($folder in Get-ChildItem -LiteralPath $modsRoot -Directory) {
            $json = Join-Path $folder.FullName 'mod.json'
            if (Test-Path -LiteralPath $json) {
                try { $existing = Get-Content -Raw -LiteralPath $json | ConvertFrom-Json } catch { continue }
                if ($existing.id) { $installed[$existing.id] = $folder.FullName }
            }
        }
        foreach ($m in $selected) {
            $dest = $installed[$m.Id]
            if (!$dest) {
                $dest = Join-Path $modsRoot $m.Id
                if ((Test-Path -LiteralPath $dest) -and (Get-ChildItem -LiteralPath $dest -Force)) {
                    throw "同名目录不属于此 MOD，保留原有内容 $dest"
                }
            }
            [PvZBundleInstaller]::Install((Join-Path $pack $m.Id), $dest, $m.Dll)
            Write-Host "已部署 $dest"
        }
        # 无 DLL 示例（纯数据/纯资源）：不经过 PvZBundleInstaller，直接复制清单/content.json/art/assets。
        foreach ($sampleRel in @('Mods\Samples\DataContentDemo')) {
            $sample = Join-Path $root $sampleRel
            if (!(Test-Path -LiteralPath (Join-Path $sample 'mod.json') -PathType Leaf)) { continue }
            $sampleManifest = Get-Content -Raw -LiteralPath (Join-Path $sample 'mod.json') -Encoding UTF8 | ConvertFrom-Json
            if ($sampleManifest.assembly) { throw "无 DLL 示例不应声明 assembly: $sampleRel" }
            $dest = Join-Path $modsRoot $sampleManifest.id
            [void][IO.Directory]::CreateDirectory($dest)
            Get-ChildItem -LiteralPath $sample -Filter '*.json' -File | Copy-Item -Destination $dest -Force
            foreach ($sub in @('art','assets')) {
                $dir = Join-Path $sample $sub
                if (Test-Path -LiteralPath $dir -PathType Container) {
                    Copy-Item -LiteralPath $dir -Destination $dest -Recurse -Force
                }
            }
            Write-Host "已部署（纯数据示例）$dest"
        }
    }
}
# Only remove the fresh, generated staging directory, never a destination directory.
if ([IO.Path]::GetDirectoryName($pack) -eq [IO.Path]::TrimEndingDirectorySeparator([IO.Path]::GetTempPath()) -and
    [IO.Path]::GetFileName($pack) -match '^PvZ-build-[a-f0-9]{32}$') { Remove-Item -LiteralPath $pack -Force -Recurse }
