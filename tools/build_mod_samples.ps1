# ============================================================================
# 构建示例 MOD 并部署到游戏执行目录的 Mods\ 下。
#
# 用法（仓库根目录执行）：
#   pwsh -File tools\build_mod_samples.ps1
#
# 部署目标（存在才部署）：
#   DotNETPvZ_DX_PC\bin\Release\netcoreapp3.1\Mods\<modId>\{<dll>, mod.json}
#   DotNETPvZ_GL_PC\bin\Release\netcoreapp3.1\Mods\<modId>\{<dll>, mod.json}
#
# 部署后自检：
#   .\DotNETPvZ_DX_PC\bin\Release\netcoreapp3.1\LAWN.exe --mod-verify
#   报告见同目录 mod_verify_report.txt / mods_log.txt
# ============================================================================
param([switch]$IncludeSamples)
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
    @{ Id = 'elite_forms';       Proj = 'Mods\Samples\EliteFormsDemo\EliteFormsMod.csproj';     Dll = 'EliteFormsMod.dll' },
    @{ Id = 'elite_waves';       Proj = 'Mods\Official\Tools\elite_waves\EliteWavesMod.csproj'; Dll = 'EliteWavesMod.dll' },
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
    @{ Id = 'spell_ui_demo'; Proj = 'Mods\Samples\SpellUIDemo\SpellUIDemoMod.csproj'; Dll = 'SpellUIDemoMod.dll' }
)

$targets = @(
    (Join-Path $root 'DotNETPvZ_DX_PC\bin\Release\netcoreapp3.1'),
    (Join-Path $root 'DotNETPvZ_GL_PC\bin\Release\netcoreapp3.1')
) | Where-Object { Test-Path $_ }
if (-not $targets) {
    $targets = @((Join-Path $root 'DotNETPvZ_DX_PC\bin\Release\netcoreapp3.1'))
}

$sampleIds = @('add_all_demo','armor_demo','auto_hooks_demo','content_pack_demo','elite_forms','hot_hooks_demo','optional_api_demo','p0_selftest','prepatch_probe','sunflower_boost','zombie_damage_log','formpool_demo_local','plant_status_demo','art_fx_demo','anim_track_demo','plant_zombie_plus','custom_world_demo','custom_map_demo','seed_packet_style_demo','spell_ui_demo','extra_levels')
if (-not $IncludeSamples) {
    foreach ($t in $targets) {
        foreach ($id in $sampleIds) {
            $stale = Join-Path $t ('Mods\' + $id)
            if (Test-Path $stale) { Remove-Item $stale -Recurse -Force }
        }
    }
}
foreach ($m in $mods) {
    $isSample = $m.Proj.StartsWith('Mods\Samples\')
    if ($isSample -and -not $IncludeSamples) { continue }
    Write-Host "=== 构建 $($m.Proj) ===" -ForegroundColor Cyan
    # Keep nested project-reference evaluation on one node. Some SDK/terminal
    # combinations fail silently when restore and reference discovery fan out.
    dotnet build (Join-Path $root $m.Proj) -c Release -v q -m:1 -p:UseSharedCompilation=false
    if ($LASTEXITCODE -ne 0) { throw "构建失败: $($m.Proj)" }

    $projDir = Split-Path (Join-Path $root $m.Proj) -Parent
    $srcDll = Join-Path (Join-Path $projDir 'bin\Release') $m.Dll
    $srcJson = Join-Path $projDir 'mod.json'
    if (-not (Test-Path $srcDll)) { throw "未找到产物: $srcDll" }

    foreach ($t in $targets) {
        $modsRoot = Join-Path $t 'Mods'
        $dest = Join-Path $modsRoot $m.Id
        # 已手工安装到与 mod.json id 不同大小写/名称的目录时更新原目录，避免产生重复 id 的第二份副本。
        if (-not (Test-Path (Join-Path $dest 'mod.json')) -and (Test-Path $modsRoot)) {
            $existing = Get-ChildItem $modsRoot -Directory | Where-Object {
                $candidateManifest = Join-Path $_.FullName 'mod.json'
                if (-not (Test-Path $candidateManifest)) { return $false }
                try { $manifest = Get-Content $candidateManifest -Raw -Encoding UTF8 | ConvertFrom-Json; return ($manifest.id -eq $m.Id) } catch { return $false }
            } | Select-Object -First 1
            if ($null -ne $existing) { $dest = $existing.FullName }
        }
        New-Item -ItemType Directory -Path $dest -Force | Out-Null
        Copy-Item $srcDll $dest -Force
        Copy-Item $srcJson $dest -Force
        # 非 shared 的编译期工具库（如 add_all_kit）：随依赖它的 MOD 目录一起部署。
        Get-ChildItem (Join-Path $projDir 'bin\Release') -Filter '*.dll' -File | Where-Object { $_.Name -ne $m.Dll -and $_.Name -notmatch '^LAWN\.dll$' } | ForEach-Object {
            Copy-Item $_.FullName $dest -Force
        }
        # 数据驱动内容包（例如 content_pack.json）属于内容 MOD 自身，随 mod.json 一同部署。
        Get-ChildItem $projDir -Filter '*.json' -File | Where-Object { $_.Name -ne 'mod.json' } | ForEach-Object {
            Copy-Item $_.FullName $dest -Force
        }
        # MOD-owned art/audio resources use the same relative layout as in the source project.
        $artDir = Join-Path $projDir 'art'
        if (Test-Path $artDir) {
            $destArt = Join-Path $dest 'art'
            if (Test-Path $destArt) { Remove-Item $destArt -Recurse -Force }
            Copy-Item $artDir $destArt -Recurse -Force
        }
        # MOD 内置原版资源覆盖（与资源包相同的 assets/<namespace>/<type>/... 布局）。
        $assetsDir = Join-Path $projDir 'assets'
        if (Test-Path $assetsDir) {
            $destAssets = Join-Path $dest 'assets'
            if (Test-Path $destAssets) { Remove-Item $destAssets -Recurse -Force }
            Copy-Item $assetsDir $destAssets -Recurse -Force
        }
        Write-Host "已部署 -> $dest" -ForegroundColor Green
    }
}

if ($IncludeSamples) { Write-Host "`n官方 MOD + 示例 MOD 构建部署完成。自检命令：" -ForegroundColor Cyan }
else { Write-Host "`n官方运行 MOD 构建部署完成（示例/演示 MOD 默认不部署，源码仍保留在 Mods\Samples 供 GitHub 阅读；开发时追加 -IncludeSamples 才部署样本）。自检命令：" -ForegroundColor Cyan }
Write-Host "  .\DotNETPvZ_DX_PC\bin\Release\netcoreapp3.1\LAWN.exe --mod-verify"
