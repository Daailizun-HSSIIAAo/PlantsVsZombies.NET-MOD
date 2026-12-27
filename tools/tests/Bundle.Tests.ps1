#requires -Version 7.2
# pwsh -NoProfile -File tools/tests/Bundle.Tests.ps1 [-Stage <StageOnly output> [-IncludeSamples]]
# All writes go to a fresh temporary tree. The stage, if supplied, is read-only input.
param([string]$Stage, [switch]$IncludeSamples)
$ErrorActionPreference = 'Stop'
$root = Split-Path (Split-Path $PSScriptRoot -Parent) -Parent
$installer = Join-Path $root 'DotNETPvZ_Android/PvZBundleInstaller.cs'
$checks = 0
function Assert-Bundle([bool]$Condition, [string]$Description) {
    if (!$Condition) { throw "FAIL: $Description" }
    $script:checks++
}
function Write-Fixture([string]$Dir, [string]$Name, [string]$Text) {
    $path = Join-Path $Dir $Name
    [void][IO.Directory]::CreateDirectory([IO.Path]::GetDirectoryName($path))
    [IO.File]::WriteAllText($path, $Text)
}
function Assert-Text([string]$Dir, [string]$Name, [string]$Text) {
    Assert-Bundle ([IO.File]::ReadAllText((Join-Path $Dir $Name)) -ceq $Text) "$Name has expected content"
}
function New-Fixture([string]$Dir, [string]$Version) {
    Write-Fixture $Dir 'mod.json' '{"id":"bundle_test","assembly":"Test.dll"}'
    foreach ($file in 'Test.dll','Helper.dll','spells.json','loc.json','art/icons/icon.png','mod_config.ini') {
        Write-Fixture $Dir $file $Version
    }
}
function Assert-InstallFails([string]$Source, [string]$Target, [string]$Entry) {
    $failed = $false
    try { [PvZBundleInstaller]::Install($Source,$Target,$Entry) }
    catch { $failed = $true }
    Assert-Bundle $failed "reject incomplete or unstageable package $Entry"
}
function Test-Installer {
    $first = Join-Path $scratch 'release 1'
    $next = Join-Path $scratch 'release 2'
    $target = Join-Path $scratch 'app/Mods/中文测试'
    $work = Join-Path $scratch 'app/.pvz-update'
    New-Fixture $first 'factory-1'
    New-Fixture $next 'factory-2'
    Write-Fixture $first 'obsolete.txt' 'factory-1'
    Write-Fixture $first 'removed-but-edited.txt' 'factory-1'
    [PvZBundleInstaller]::Install($first,$target,'Test.dll')
    Assert-Bundle ([PvZBundleInstaller]::Complete($target)) 'first install has a complete receipt'
    Assert-Text $target 'Test.dll' 'factory-1'
    foreach ($name in 'spells.json','art/icons/icon.png','removed-but-edited.txt','custom/extra.dat') {
        Write-Fixture $target $name 'player'
    }
    Assert-Bundle ([PvZBundleInstaller]::Complete($target)) 'edited non-binaries are allowed'
    [PvZBundleInstaller]::Install($next,$target,'Test.dll')
    [PvZBundleInstaller]::Install($next,$target,'Test.dll')
    foreach ($name in 'spells.json','art/icons/icon.png','removed-but-edited.txt','custom/extra.dat') {
        Assert-Text $target $name 'player'
    }
    foreach ($name in 'Test.dll','Helper.dll','loc.json') { Assert-Text $target $name 'factory-2' }
    Assert-Text $target 'mod_config.ini' 'factory-1'
    Assert-Bundle (!(Test-Path -LiteralPath (Join-Path $target 'obsolete.txt'))) 'untouched obsolete files retired'
    Assert-Bundle ([PvZBundleInstaller]::Complete($target)) 'multiple upgrades retain factory hashes'

    # Missing or corrupt binaries and deleted assets must force a retry even at the same version.
    foreach ($name in 'Test.dll','Helper.dll','loc.json','.pvz-installed','mod.json') {
        if ($name -like '*.dll') { Write-Fixture $target $name 'corrupted' }
        else { Remove-Item -LiteralPath (Join-Path $target $name) -Force }
        Assert-Bundle (![PvZBundleInstaller]::Complete($target)) "detect corruption or loss of $name"
        [PvZBundleInstaller]::Install($next,$target,'Test.dll')
        Assert-Bundle ([PvZBundleInstaller]::Complete($target)) "same version repairs $name"
        Assert-Text $target 'spells.json' 'player'
    }
    $legacy = Join-Path $scratch 'legacy/Mods/test'
    New-Fixture $legacy 'unknown-origin'
    [PvZBundleInstaller]::Install($next,$legacy,'Test.dll')
    Assert-Text $legacy 'Test.dll' 'factory-2'
    Assert-Text $legacy 'loc.json' 'unknown-origin'
    Assert-Text $legacy 'art/icons/icon.png' 'unknown-origin'

    $receipt = [IO.File]::ReadAllText((Join-Path $target '.pvz-installed'))
    Assert-InstallFails $next $target 'Missing.dll'
    $invalid = Join-Path $scratch 'empty release'
    New-Fixture $invalid 'bad'
    Write-Fixture $invalid 'Test.dll' ''
    Assert-InstallFails $invalid $target 'Test.dll'
    Write-Fixture $invalid 'Test.dll' 'nonempty'
    Write-Fixture $invalid 'Helper.dll' ''
    Assert-InstallFails $invalid $target 'Test.dll'
    Write-Fixture $invalid 'Helper.dll' 'nonempty'
    Write-Fixture $invalid 'mod.json' '{"id":"bundle_test","assembly":"Helper.dll"}'
    Assert-InstallFails $invalid $target 'Test.dll'
    Write-Fixture $invalid 'mod.json' '{broken'
    Assert-InstallFails $invalid $target 'Test.dll'
    Assert-Text $target 'Test.dll' 'factory-2'
    Assert-Text $target '.pvz-installed' $receipt

    $renamed = Join-Path $scratch 'new entry'
    $entryTarget = Join-Path $scratch 'renamed/Mods/local'
    [PvZBundleInstaller]::Install($first,$entryTarget,'Test.dll')
    $customManifest = '{"id":"bundle_test","assembly":"Test.dll","enabled":false,"order":33,"custom":"extra"}'
    Write-Fixture $entryTarget 'mod.json' $customManifest
    Write-Fixture $entryTarget 'mod_config.ini' 'player-settings'
    Write-Fixture $entryTarget 'loc.json' 'translation'
    Write-Fixture $renamed 'mod.json' '{"id":"bundle_test","assembly":"New.dll","enabled":true,"version":"2"}'
    Write-Fixture $renamed 'New.dll' 'newcode'
    [PvZBundleInstaller]::Install($renamed,$entryTarget,'New.dll')
    $updated = Get-Content -LiteralPath (Join-Path $entryTarget 'mod.json') -Raw | ConvertFrom-Json
    Assert-Bundle ($updated.assembly -ceq 'New.dll' -and $updated.version -eq '2' -and !$updated.enabled -and $updated.order -eq 33) 'new entry plus local enabled/order'
    Assert-Text $entryTarget 'New.dll' 'newcode'
    Assert-Text $entryTarget 'mod_config.ini' 'player-settings'
    Assert-Text $entryTarget 'loc.json' 'translation'
    $saved = @(Get-ChildItem -LiteralPath (Join-Path $scratch 'renamed/.pvz-update') -File -Filter '*.mod.json.bak')
    Assert-Bundle ($saved.Count -eq 1 -and [IO.File]::ReadAllText($saved[0].FullName) -ceq $customManifest) 'preserve incompatible original manifest outside Mods'
    Assert-Bundle ([PvZBundleInstaller]::Complete($entryTarget)) 'renamed entry passes receipt check'
    Write-Fixture $entryTarget 'mod.json' $customManifest
    Assert-Bundle (![PvZBundleInstaller]::Complete($entryTarget)) 'stale manifest entry invalidates current install'
    Write-Fixture $entryTarget 'mod.json' '{broken'
    Assert-Bundle (![PvZBundleInstaller]::Complete($entryTarget)) 'invalid JSON triggers repair'
    [PvZBundleInstaller]::Install($renamed,$entryTarget,'New.dll')
    Assert-Bundle ([PvZBundleInstaller]::Complete($entryTarget)) 'malformed local manifest repaired'
    Write-Fixture $entryTarget 'mod.json' '{"id":"foreign","assembly":"New.dll"}'
    Assert-InstallFails $renamed $entryTarget 'New.dll'
    Assert-Text $entryTarget 'mod.json' '{"id":"foreign","assembly":"New.dll"}'
    # A user file conflicts with a directory required by the update. Abort without publishing.
    $bad = Join-Path $scratch 'broken release'
    New-Fixture $bad 'factory-3'
    Write-Fixture $bad 'collision/new.txt' 'new'
    Write-Fixture $target 'collision' 'player'
    Assert-InstallFails $bad $target 'Test.dll'
    Assert-Text $target 'Test.dll' 'factory-2'
    Assert-Text $target '.pvz-installed' $receipt
    Assert-Text $target 'collision' 'player'
    Assert-Bundle (@(Get-ChildItem -LiteralPath $work -Force).Count -eq 0) 'failed staging leaves no active scratch data'

    # Simulate a process interruption after moving the old folder but before activating the new one.
    $backup = Join-Path $work '中文测试.previous'
    [IO.Directory]::Move($target,$backup)
    Assert-InstallFails $bad $target 'Test.dll'
    Assert-Text $target '.pvz-installed' $receipt
    Assert-Text $target 'collision' 'player'
    Assert-Bundle ([PvZBundleInstaller]::Complete($target)) 'interrupted install restores previous working copy'
    # If the process died after activation, a further update must keep the leftover backup out of Mods.
    Write-Fixture $backup 'old.dat' 'saved'
    [PvZBundleInstaller]::Install($next,$target,'Test.dll')
    $retained = @(Get-ChildItem -LiteralPath $work -Recurse -File -Filter 'old.dat')
    Assert-Bundle ($retained.Count -eq 1 -and [IO.File]::ReadAllText($retained[0].FullName) -eq 'saved') 'previous backup retained outside loader'
    Assert-Bundle (@(Get-ChildItem (Split-Path $target -Parent) -Directory -Force).Count -eq 1) 'only the active installation is visible'
    Write-Output 'PASS B02/B03 install, merge, interrupted swap, rollback and same-version repair'
}

function Test-DesktopBuild {
    $sandbox = Join-Path $scratch 'desktop'
    $build = Join-Path $sandbox 'tools/build_mod_samples.ps1'
    $targets = @('DotNETPvZ_DX_PC/bin/Release/net10.0-windows/Mods','DotNETPvZ_GL_PC/bin/Release/net10.0/Mods')
    [void][IO.Directory]::CreateDirectory((Split-Path $build -Parent))
    Copy-Item -LiteralPath (Join-Path $root 'tools/build_mod_samples.ps1') -Destination $build
    foreach ($base in $targets) {
        $dest = Join-Path $sandbox $base
        Write-Fixture $dest 'formpool_demo_local/my-save.json' 'local'
        Write-Fixture $dest 'prepatch_probe/user.dll' 'local'
        Write-Fixture $dest 'modmenu/mod.json' '{"id":"modmenu","assembly":"modMenu.dll"}'
        Write-Fixture $dest 'modmenu/modMenu.dll' 'old'
    }
    $official = Join-Path $root 'Mods/Official'
    foreach ($json in Get-ChildItem -LiteralPath $official -Recurse -File -Filter mod.json) {
        $manifest = Get-Content -Raw -LiteralPath $json.FullName | ConvertFrom-Json
        $project = Join-Path $sandbox ([IO.Path]::GetRelativePath($root,$json.DirectoryName))
        Write-Fixture $project ('bin/Release/' + $manifest.assembly) 'fresh'
        Write-Fixture $project 'bin/Release/AddAllKit.dll' 'kit'
        Copy-Item -LiteralPath $json.FullName -Destination $project
        Get-ChildItem -LiteralPath $json.DirectoryName -File -Filter '*.csproj' | Copy-Item -Destination $project
    }
    # Simulate a failed build, then a good build. The real toolchain is never invoked.
    function dotnet { $global:LASTEXITCODE = $fakeExit }
    $fakeExit = 9
    $failed = $false
    try { & $build *> $null } catch { $failed = $_.Exception.Message -match '构建失败' }
    Assert-Bundle $failed 'simulated compiler failure stops desktop installation'
    foreach ($base in $targets) {
        $dest = Join-Path $sandbox $base
        Assert-Text $dest 'modmenu/modMenu.dll' 'old'
        Assert-Text $dest 'formpool_demo_local/my-save.json' 'local'
    }
    $fakeExit = 0
    & $build *> $null
    foreach ($base in $targets) {
        $dest = Join-Path $sandbox $base
        Assert-Text $dest 'modmenu/modMenu.dll' 'fresh'
        Assert-Text $dest 'formpool_demo_local/my-save.json' 'local'
        Assert-Text $dest 'prepatch_probe/user.dll' 'local'
    }
    Write-Output 'PASS B01 default desktop build preserves local sample directories on failure and success'
}

function Test-FakeAdb {
    $sandbox = Join-Path $scratch 'device simulation'
    $tools = Join-Path $sandbox 'tools'
    $source = Join-Path $sandbox 'fake mods'
    $empty = Join-Path $sandbox 'empty'
    $log = Join-Path $sandbox 'calls.txt'
    $fake = Join-Path $sandbox 'mock-adb.ps1'
    $deploy = Join-Path $tools 'deploy_mods_android.ps1'
    foreach ($path in $tools,$empty) { [void][IO.Directory]::CreateDirectory($path) }
    foreach ($file in 'deploy_mods_android.ps1','android_bundled_mods.txt') {
        Copy-Item -LiteralPath (Join-Path $root "tools/$file") -Destination $tools
    }
    Write-Fixture $sandbox 'Mods/Samples/probe/mod.json' '{"id":"prepatch_probe"}'
    Write-Fixture $source '内置/mod.json' '{"id":"magic_edition"}'
    Write-Fixture $source '示例/mod.json' '{"id":"prepatch_probe"}'
    $mod = Join-Path $source '本地 mod'
    New-Fixture $mod 'release'
    for ($i = 0; $i -lt 9; $i++) { Write-Fixture $mod "art/extra $i.dat" "blob$i" }
    @'
if ($args[0] -ne '-s' -or $args[1] -ne 'isolated-test-only') { exit 99 }
$cmd = $args[2..($args.Count - 1)] -join ' '
[IO.File]::AppendAllText((Join-Path $PSScriptRoot 'calls.txt'), $cmd + [Environment]::NewLine)
$pattern = [IO.File]::ReadAllText((Join-Path $PSScriptRoot 'failure.txt'))
if ($pattern -and $cmd -match $pattern) { exit 23 }
exit 0
'@ | Set-Content -LiteralPath $fake -Encoding utf8
    function Invoke-Deployment([string]$InputDir, [string]$FailPattern) {
        Write-Fixture $sandbox 'calls.txt' ''
        Write-Fixture $sandbox 'failure.txt' $FailPattern
        $output = & pwsh -NoProfile -NonInteractive -File $deploy -Adb $fake -Device 'isolated-test-only' -SourceMods $InputDir 2>&1 | Out-String
        $status = $LASTEXITCODE
        $commands = [IO.File]::ReadAllText($log)
        Assert-Bundle ($commands.StartsWith('get-state')) 'only fake device selected'
        Assert-Bundle ($commands -notmatch 'rm -rf [^\r\n]*/sdcard/') 'no live directory removal'
        if ($FailPattern) {
            Assert-Bundle ($status -ne 0 -and $commands -match $FailPattern -and $output -match '23') "report failure at $FailPattern"
            Assert-Bundle ($output -notmatch '已验证并部署' -and $commands -notmatch 'force-stop|monkey') 'failed push never claims success or restarts'
            if ($FailPattern -ne '(?m)^shell if ') {
                Assert-Bundle ($commands -notmatch '(?m)^shell if ') 'never activate before successful verification'
            }
        } else {
            Assert-Bundle ($status -eq 0 -and $output -match '已验证并部署') "successful deployment reported ($output)"
            Assert-Bundle ($commands -match '(?s)get-state.*push .*cp .*sha256sum.*shell if .*previous.*rm -rf .*/data/local/tmp/pvz-.*force-stop.*monkey') 'push, stage, verify, switch, clean, stop and launch in order'
            $commits = @($commands -split '\r?\n' | Where-Object { $_ -like 'shell if *' })
            foreach ($line in $commits) {
                Assert-Bundle ($line -match "mv '([^']+)' '([^']+/previous)' .*if ! mv '[^']+/next' '\1';.*mv '\2' '\1' .*exit 2;.*exit 1") 'switch first backs up live path and restores it on failure'
            }
        }
        return $commands
    }
    $failures = @('(?m)^push ','(?m)^shell set -e; (mkdir|cp) ','sha256sum','(?m)^shell if ')
    foreach ($failure in $failures) { [void](Invoke-Deployment $source $failure) }
    $success = Invoke-Deployment $source ''
    Assert-Bundle ($success -notmatch '示例|内置' -and $success.Contains($mod)) 'use explicit source, skip built-ins and disabled samples'
    $fileCount = @(Get-ChildItem -LiteralPath $mod -File -Recurse).Count
    Assert-Bundle ([regex]::Matches($success,'sha256sum').Count -eq ($fileCount + 2)) 'verify all uploaded files plus two staged DLLs across check batches'
    Assert-Bundle ($success -match 'cp -Rn' -and $success -match 'cp -f' -and $success -match 'test -s .*Test.dll') 'merge assets without overwriting user edits and refresh DLLs'
    Write-Fixture $sandbox 'ResourcePacks/test.zip' 'payload'
    Write-Fixture $sandbox 'ResourcePacks/enabled.json' 'local'
    foreach ($failure in $failures) { [void](Invoke-Deployment $empty $failure) }
    Write-Fixture $sandbox 'ResourcePacks/loose pack/icon.png' 'loose'
    $success = Invoke-Deployment $empty ''
    Assert-Bundle ($success -match 'test.zip' -and $success -match 'loose pack' -and $success -notmatch 'enabled.json') 'pack file and pack directory, preserve enabled list'
    Assert-Bundle ([regex]::Matches($success,'(?m)^shell if ').Count -eq 2 -and [regex]::Matches($success,'monkey').Count -eq 1) 'one restart after both commits'
    Write-Output 'PASS B04 mock adb push, copy, checksum, activation, backup and restart for MODs and resource packs'
}

function Test-AndroidStage {
    $bundled = Join-Path $Stage 'bundled'
    $patch = Join-Path $Stage 'prepatch'
    $source = Join-Path $Stage 'source'
    $packages = @(Get-ChildItem -LiteralPath $bundled -Directory)
    $patched = @(Get-ChildItem -LiteralPath $patch -Directory)
    $built = @(Get-ChildItem -LiteralPath $source -Directory)
    $samples = if ($IncludeSamples) { 20 } else { 0 }
    Assert-Bundle ($packages.Count -eq 6 -and $patched.Count -eq 6 + $samples -and $built.Count -eq 5 + $samples) 'exact release and prepatch package counts'
    Assert-Bundle ((Get-Content -LiteralPath (Join-Path $bundled 'bundled_version.txt') -Raw) -match '^[a-f0-9]{32}$') 'bundle stamp'
    foreach ($dir in $packages + $built) {
        $manifest = Get-Content -LiteralPath (Join-Path $dir.FullName 'mod.json') -Raw | ConvertFrom-Json
        $entry = Join-Path $dir.FullName $manifest.assembly
        $inPatch = Join-Path $patch "$($dir.Name)/$($manifest.assembly)"
        Assert-Bundle ($manifest.id -eq $dir.Name -and (Get-Item -LiteralPath $entry).Length -gt 0 -and
            (Get-FileHash -LiteralPath $entry).Hash -eq (Get-FileHash -LiteralPath $inPatch).Hash) "prepatch receives current $($dir.Name)"
        Assert-Bundle (!(Test-Path -LiteralPath (Join-Path $dir.FullName '.pvz-installed'))) 'no local receipt in staging'
    }
    foreach ($file in 'mod.json','MagicEdition.dll','MagicLib.dll','spells.json','loc.json') {
        $original = Get-FileHash -LiteralPath (Join-Path $Stage "magic/$file")
        $copy = Get-FileHash -LiteralPath (Join-Path $bundled "magic_edition/$file")
        Assert-Bundle ($original.Hash -eq $copy.Hash) "fresh standalone magic $file in bundle"
    }
    Assert-Bundle (@(Get-ChildItem -LiteralPath (Join-Path $bundled 'magic_edition/art') -File -Recurse).Count -gt 0) 'magic art included'
    Assert-Bundle (!(Test-Path -LiteralPath (Join-Path $bundled 'prepatch_probe'))) 'probe never part of built-in release'
    Assert-Bundle ((Test-Path -LiteralPath (Join-Path $patch 'prepatch_probe/PrepatchProbe.dll')) -eq $IncludeSamples.IsPresent) 'prepatch probe follows IncludeSamples'
    Write-Output "PASS B05/B06 stage $($packages.Count) bundled, $($patched.Count) prepatch inputs, $($built.Count) desktop outputs"
}

$previousTemp = $env:TEMP
$previousTmp = $env:TMP
$base = [IO.Path]::TrimEndingDirectorySeparator([IO.Path]::GetFullPath([IO.Path]::GetTempPath()))
$scratch = Join-Path $base ('pvz-bundle-tests-' + [guid]::NewGuid().ToString('N'))
[void][IO.Directory]::CreateDirectory($scratch)
try {
    $env:TEMP = $env:TMP = $scratch
    Add-Type -Path $installer
    Test-Installer
    Test-DesktopBuild
    Test-FakeAdb
    if ($Stage) { Test-AndroidStage }
    Write-Output "PASS $checks checks"
} finally {
    $env:TEMP = $previousTemp
    $env:TMP = $previousTmp
    $path = (Resolve-Path -LiteralPath $scratch).Path
    if ([IO.Path]::GetDirectoryName($path) -eq $base -and [IO.Path]::GetFileName($path) -match '^pvz-bundle-tests-[a-f0-9]{32}$') {
        Remove-Item -LiteralPath $path -Recurse -Force
    }
}
