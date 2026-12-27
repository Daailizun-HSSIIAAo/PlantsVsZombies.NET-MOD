# ============================================================================
# Sync shared Magic Edition sources: host workspace -> standalone GitHub repo.
#
# The host copy (Mods/<magic>) compiles against DotNETPvZ_DX_PC.csproj, while
# the standalone repo (D:\MagicEdition) compiles against refs\LAWN.dll and
# carries its own .git / LICENSE / .gitignore / .gitattributes / install.ps1.
# Only shared source/data files are copied; repo-specific files and build
# outputs are never overwritten.
#
# Usage:
#   pwsh -NoProfile -File tools\sync_magic_edition.ps1 [-RepoRoot D:\MagicEdition]
# ============================================================================
param(
    [string]$RepoRoot = 'D:\MagicEdition'
)
$ErrorActionPreference = 'Stop'

$magicName = -join ([char]0x9B54, [char]0x6CD5, [char]0x7248) # 魔法版
$src = Join-Path (Split-Path $PSScriptRoot -Parent) (Join-Path 'Mods' $magicName)
if (-not (Test-Path -LiteralPath $src)) { throw "Host magic mod not found: $src" }
if (-not (Test-Path -LiteralPath $RepoRoot)) { throw "Standalone repo not found: $RepoRoot" }

$excludeDirs = @('bin', 'obj', '.git', 'refs')
$excludeFiles = @('PlantsVsZombies.NET-MagicEdition.csproj', 'MagicEdition.csproj', 'install.ps1', '.gitattributes', '.gitignore', 'LICENSE')

$copied = 0
$skipped = 0
Get-ChildItem -LiteralPath $src -Recurse -File | ForEach-Object {
    $rel = $_.FullName.Substring($src.Length + 1)
    $parts = $rel -split '[\\/]'
    $dirs = if ($parts.Count -gt 1) { $parts[0..($parts.Count - 2)] } else { @() }
    $hitDir = $false
    foreach ($d in $dirs) { if ($excludeDirs -contains $d) { $hitDir = $true; break } }
    if ($hitDir -or ($excludeFiles -contains $parts[-1])) { $skipped++; return }

    $dst = Join-Path $RepoRoot $rel
    $dstDir = Split-Path $dst -Parent
    if (-not (Test-Path -LiteralPath $dstDir)) { New-Item -ItemType Directory -Path $dstDir -Force | Out-Null }
    Copy-Item -LiteralPath $_.FullName -Destination $dst -Force
    $copied++
}
Write-Host "Synced $copied files -> $RepoRoot (skipped $skipped excluded)."
