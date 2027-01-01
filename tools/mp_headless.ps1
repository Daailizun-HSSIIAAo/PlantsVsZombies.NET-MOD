# ============================================================================
# 联机无头对局自动化（MP-21）：启动 1 个 --mp-headless-host（默认观战/专用主机）
# 与 N 个 --mp-headless-client，跑完一局后比对三端 FINAL_HASH / RESULT / SEED_MATCH /
# FINAL_TICK 是否一致，以及 EXIT=0、DIVERGED_COUNT=0、REJECTED_COUNT=0。
#
# 用法（仓库根目录；先构建 Release，并部署联机示例 MOD）：
#   pwsh -NoProfile -File tools\mp_headless.ps1
#   pwsh -NoProfile -File tools\mp_headless.ps1 -Mode mp_zvz_demo:zvz_zombies -Auto enemy:rush -Port 27101 -TimeoutSeconds 120
#   （合作模式已改为真实 Board 联机 coop_board，需图形进程，不能用本无头脚本；见 docs/MULTIPLAYER_API.md）
#   pwsh -NoProfile -File tools\mp_headless.ps1 -Exe artifacts\headless-host\LAWN.exe -Port 27103
#
# 产物：
#   artifacts\mp_headless_<tag>_host.txt、mp_headless_<tag>_client1.txt、...
#   artifacts\mp_headless_summary.txt（最近一次）+ artifacts\mp_headless_summary_<tag>.txt
# 退出码：0=PASS，2=FAIL。
# ============================================================================
param(
    [string]$Mode = 'mp_pvp_demo:pvp_plants',
    [string]$Auto = 'enemy:strike',
    [int]$Port = 27100,
    [string]$Exe = 'DotNETPvZ_GL_PC\bin\Release\net10.0\LAWN.exe',
    [int]$TimeoutSeconds = 120,
    [int]$Clients = 2,
    [string]$SyncModel = '',
    [string]$Name = 'Headless',
    [string]$PreferredSlot = 'spec',
    [switch]$JoinAsPlayer,
    [int]$AutoInterval = 10,
    [long]$Seed = 20260101,
    [string]$OutDir = 'artifacts',
    [int]$LaunchDelayMs = 1000
)
$ErrorActionPreference = 'Stop'
$root = Split-Path $PSScriptRoot -Parent
if ([IO.Path]::IsPathRooted($Exe)) { $exeFull = $Exe } else { $exeFull = Join-Path $root $Exe }
$exeFull = [IO.Path]::GetFullPath($exeFull)
if (!(Test-Path -LiteralPath $exeFull -PathType Leaf)) {
    Write-Host "找不到可执行文件: $exeFull（请先构建 Release，或用 -Exe 指向打包目录/其他产物）"
    exit 2
}
if ($Clients -lt 1 -or $Clients -gt 8) { Write-Host '-Clients 必须在 1..8 之间'; exit 2 }
if ($TimeoutSeconds -lt 5) { $TimeoutSeconds = 5 }
$work = Split-Path $exeFull -Parent
if ([IO.Path]::IsPathRooted($OutDir)) { $outDirFull = $OutDir } else { $outDirFull = Join-Path $root $OutDir }
[void][IO.Directory]::CreateDirectory($outDirFull)

$short = if ($Mode.Contains(':')) { $Mode.Substring($Mode.IndexOf(':') + 1) } else { $Mode }
$tag = ($short -replace '[^A-Za-z0-9_]+', '_').Trim('_')
if ([string]::IsNullOrEmpty($tag)) { $tag = 'mode' }
if (-not [string]::IsNullOrEmpty($SyncModel)) { $tag += '_' + (($SyncModel -replace '[^A-Za-z0-9_]+', '_').Trim('_')) }

$hostOut = Join-Path $outDirFull "mp_headless_${tag}_host.txt"
$clientOuts = @()
for ($i = 1; $i -le $Clients; $i++) { $clientOuts += (Join-Path $outDirFull "mp_headless_${tag}_client$i.txt") }
$summaryPath = Join-Path $outDirFull 'mp_headless_summary.txt'
$archivePath = Join-Path $outDirFull "mp_headless_summary_${tag}.txt"
Remove-Item -LiteralPath $hostOut, $summaryPath, $archivePath -ErrorAction SilentlyContinue
foreach ($p in $clientOuts) { Remove-Item -LiteralPath $p -ErrorAction SilentlyContinue }

$procs = @()
$lines = @()
$passed = $false
$failReasons = @()

function Quote-Arg([string]$a) {
    if ($null -eq $a) { return '""' }
    if ($a -match '[\s"]') { return '"' + ($a -replace '"', '\"') + '"' }
    return $a
}

function Read-Key([string]$path, [string]$key) {
    if (!(Test-Path -LiteralPath $path)) { return $null }
    $prefix = $key + '='
    foreach ($line in Get-Content -LiteralPath $path -Encoding UTF8) {
        if ($line.StartsWith($prefix, [StringComparison]::Ordinal)) { return $line.Substring($prefix.Length) }
    }
    return $null
}

function Start-Headless([string]$label, [string[]]$argList) {
    $quoted = @($argList | ForEach-Object { Quote-Arg $_ })
    $p = Start-Process -FilePath $exeFull -WorkingDirectory $work -ArgumentList $quoted -PassThru -WindowStyle Hidden
    return $p
}

try {
    $hostArgs = @('--mp-headless-host', "--mode=$Mode", "--port=$Port", "--out=$hostOut", "--name=$Name-Host", "--timeout=$TimeoutSeconds", "--seed=$Seed")
    if ($JoinAsPlayer) { $hostArgs += '--join-as-player' } else { $hostArgs += "--preferred-slot=$PreferredSlot" }
    if ($SyncModel) { $hostArgs += "--sync-model=$SyncModel" }
    $pHost = Start-Headless 'host' $hostArgs
    $procs += $pHost
    Start-Sleep -Milliseconds $LaunchDelayMs

    $pClients = @()
    for ($i = 1; $i -le $Clients; $i++) {
        $cArgs = @('--mp-headless-client', "--mode=$Mode", '--address=127.0.0.1', "--port=$Port", "--out=$($clientOuts[$i - 1])", "--name=$Name-Client$i", "--timeout=$TimeoutSeconds", "--auto=$Auto", "--auto-interval=$AutoInterval")
        if ($SyncModel) { $cArgs += "--sync-model=$SyncModel" }
        $pc = Start-Headless "client$i" $cArgs
        $pClients += $pc
        $procs += $pc
        Start-Sleep -Milliseconds 120
    }

    $deadline = (Get-Date).AddSeconds($TimeoutSeconds + 20)
    while ((Get-Date) -lt $deadline) {
        $running = @($procs | Where-Object { -not $_.HasExited })
        if ($running.Count -eq 0) { break }
        Start-Sleep -Milliseconds 200
    }
    $killed = @()
    foreach ($p in $procs) {
        if (-not $p.HasExited) {
            try { $p.Kill() } catch { }
            try { [void]$p.WaitForExit(3000) } catch { }
            $killed += $p.Id
        }
    }
    Start-Sleep -Milliseconds 300

    $entries = @()
    $entries += @{ Label = 'host'; Role = 'HOST'; Path = $hostOut; Proc = $pHost }
    for ($i = 1; $i -le $Clients; $i++) {
        $entries += @{ Label = "client$i"; Role = 'CLIENT'; Path = $clientOuts[$i - 1]; Proc = $pClients[$i - 1] }
    }

    foreach ($e in $entries) {
        $p = $e.Proc
        $e.Exited = $p.HasExited
        $e.ProcessExitCode = if ($p.HasExited) { $p.ExitCode } else { $null }
        $e.Killed = ($killed -contains $p.Id)
        $e.HasOut = Test-Path -LiteralPath $e.Path
        $e.OutExit = Read-Key $e.Path 'EXIT'
        $e.State = Read-Key $e.Path 'STATE'
        $e.Result = Read-Key $e.Path 'RESULT'
        $e.Reason = Read-Key $e.Path 'RESULT_REASON'
        $e.FinalTick = Read-Key $e.Path 'FINAL_TICK'
        $e.FinalHash = Read-Key $e.Path 'FINAL_HASH'
        $e.SeedMatch = Read-Key $e.Path 'SEED_MATCH'
        $e.LocalPlayer = Read-Key $e.Path 'LOCAL_PLAYER'
        $e.LocalSlot = Read-Key $e.Path 'LOCAL_SLOT'
        $e.Accepted = Read-Key $e.Path 'ACCEPTED'
        $e.Rejected = Read-Key $e.Path 'REJECTED_COUNT'
        $e.SubmitFailed = Read-Key $e.Path 'SUBMIT_FAILED_COUNT'
        $e.Diverged = Read-Key $e.Path 'DIVERGED_COUNT'
        $e.Resynced = Read-Key $e.Path 'RESYNCED_COUNT'
        $e.Participants = Read-Key $e.Path 'PARTICIPANTS'
        $e.LastError = Read-Key $e.Path 'LAST_ERROR'
        $e.Error = Read-Key $e.Path 'ERROR'
    }

    $lines += '== 联机无头主机/客户端对局（MP-21） =='
    $lines += "时间: $(Get-Date -Format 'yyyy-MM-dd HH:mm:ss')"
    $lines += "模式: $Mode   自动命令: $Auto   AutoInterval: $AutoInterval   同步模型: $(if ($SyncModel) { $SyncModel } else { '(模式默认)' })"
    $lines += "后端: $exeFull"
    $lines += "端口: $Port   主机槽位: $(if ($JoinAsPlayer) { '(join-as-player)' } else { $PreferredSlot })   种子: $Seed   超时: ${TimeoutSeconds}s"
    $lines += "客户端数: $Clients   日志目录: $outDirFull"
    $lines += ''
    $lines += '--- 进程 ---'
    foreach ($e in $entries) {
        $lines += ("{0,-8} exited={1} code={2} killed={3} EXIT={4} ROLE={5}" -f $e.Label, $e.Exited, $(if ($null -ne $e.ProcessExitCode) { $e.ProcessExitCode } else { 'NA' }), $e.Killed, $e.OutExit, $e.Role)
    }
    $lines += ''
    $lines += '--- 汇总 ---'

    foreach ($e in $entries) {
        if (-not $e.HasOut) { $failReasons += "$($e.Label): 无输出文件 $($e.Path)" ; continue }
        if (-not $e.Exited) { $failReasons += "$($e.Label): 超时未退出（已 kill）" }
        elseif ($e.ProcessExitCode -ne 0) { $failReasons += "$($e.Label): 进程退出码 $($e.ProcessExitCode)" }
        if ("$($e.OutExit)" -ne '0') { $failReasons += "$($e.Label): EXIT=$($e.OutExit)（期望 0）" }
        if ("$($e.State)" -ne 'Ended') { $failReasons += "$($e.Label): STATE=$($e.State)（期望 Ended）" }
        if ([string]::IsNullOrEmpty($e.FinalHash)) { $failReasons += "$($e.Label): FINAL_HASH 为空" }
        if ([string]::IsNullOrEmpty($e.Result)) { $failReasons += "$($e.Label): RESULT 为空" }
        if ([string]::IsNullOrEmpty($e.SeedMatch)) { $failReasons += "$($e.Label): SEED_MATCH 为空" }
        if ("$($e.Diverged)" -ne '0') { $failReasons += "$($e.Label): DIVERGED_COUNT=$($e.Diverged)（期望 0）" }
        # 宿主默认观战/无本地命令，可能没有 REJECTED 字段；存在则必须为 0。
        if ($null -ne $e.Rejected -and "$($e.Rejected)" -ne '0') { $failReasons += "$($e.Label): REJECTED_COUNT=$($e.Rejected)（期望 0）" }
        if ($null -ne $e.SubmitFailed -and "$($e.SubmitFailed)" -ne '0') { $failReasons += "$($e.Label): SUBMIT_FAILED_COUNT=$($e.SubmitFailed)（期望 0）" }
        if ($null -ne $e.Resynced -and "$($e.Resynced)" -ne '0') { $failReasons += "$($e.Label): RESYNCED_COUNT=$($e.Resynced)（期望 0）" }
        if (-not [string]::IsNullOrEmpty($e.Error)) { $failReasons += "$($e.Label): ERROR=$($e.Error)" }
        if (-not [string]::IsNullOrEmpty($e.LastError)) { $failReasons += "$($e.Label): LAST_ERROR=$($e.LastError)" }
    }

    function Compare-All([string]$key, [string]$label) {
        $vals = @()
        foreach ($e in $entries) { if ($e.HasOut) { $vals += [string]$e.$key } }
        $allPresent = ($entries.Count -gt 0 -and $vals.Count -eq $entries.Count -and (@($vals | Where-Object { [string]::IsNullOrEmpty($_) }).Count -eq 0))
        $unique = @($vals | Select-Object -Unique)
        $same = $allPresent -and $unique.Count -eq 1
        $text = ($entries | ForEach-Object { if ($_.HasOut) { "$($_.Label)=$([string]$_[$key])" } else { "$($_.Label)=<missing>" } }) -join ' '
        $script:lines += "${label} 一致: $same ($text)"
        return $same
    }

    $hashSame = Compare-All 'FinalHash' 'FINAL_HASH'
    $resultSame = Compare-All 'Result' 'RESULT'
    $seedSame = Compare-All 'SeedMatch' 'SEED_MATCH'
    $tickSame = Compare-All 'FinalTick' 'FINAL_TICK'
    $stateSame = Compare-All 'State' 'STATE'
    if (-not $hashSame) { $failReasons += 'FINAL_HASH 三端不一致/缺失' }
    if (-not $resultSame) { $failReasons += 'RESULT 三端不一致/缺失' }
    if (-not $seedSame) { $failReasons += 'SEED_MATCH 三端不一致/缺失' }
    if (-not $tickSame) { $failReasons += 'FINAL_TICK 三端不一致/缺失' }
    if (-not $stateSame) { $failReasons += 'STATE 三端不一致' }

    $divText = ($entries | ForEach-Object { "$($_.Label)=$(if ($null -ne $_.Diverged) { $_.Diverged } else { '<none>' })" }) -join ' '
    $rejText = ($entries | ForEach-Object { "$($_.Label)=$(if ($null -ne $_.Rejected) { $_.Rejected } else { '<none>' })" }) -join ' '
    $accText = ($entries | ForEach-Object { "$($_.Label)=$(if ($null -ne $_.Accepted) { $_.Accepted } else { '<none>' })" }) -join ' '
    $lines += "DIVERGED_COUNT: $divText"
    $lines += "REJECTED_COUNT: $rejText"
    $lines += "ACCEPTED: $accText"

    $passed = ($failReasons.Count -eq 0)

    foreach ($e in $entries) {
        $lines += ''
        $lines += "--- $($e.Label) 日志 ($($e.Path)) ---"
        if ($e.HasOut) { $lines += Get-Content -LiteralPath $e.Path -Encoding UTF8 } else { $lines += '<missing>' }
    }
    $lines += ''
    if ($passed) {
        $lines += '结果: PASS'
    } else {
        $lines += '结果: FAIL'
        foreach ($r in $failReasons) { $lines += "  - $r" }
    }
}
catch {
    $passed = $false
    if ($lines.Count -eq 0) {
        $lines += '== 联机无头主机/客户端对局（MP-21） =='
        $lines += "时间: $(Get-Date -Format 'yyyy-MM-dd HH:mm:ss')"
        $lines += "模式: $Mode   自动命令: $Auto   端口: $Port   后端: $exeFull"
    }
    $lines += "结果: FAIL"
    $lines += "  - 脚本异常: $($_.Exception.Message)"
    foreach ($p in $procs) { if (-not $p.HasExited) { try { $p.Kill() } catch { } } }
}

$lines | Set-Content -LiteralPath $summaryPath -Encoding UTF8
$lines | Set-Content -LiteralPath $archivePath -Encoding UTF8
$lines | ForEach-Object { Write-Host $_ }
if ($passed) { exit 0 } else { exit 2 }
