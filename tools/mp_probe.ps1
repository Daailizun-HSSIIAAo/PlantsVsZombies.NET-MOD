# ============================================================================
# 联机框架双进程 TCP 探针：启动两个独立 LAWN.exe 进程（host / join），
# 验证 握手→大厅→准备→开局→命令→固定 tick 同步→哈希一致→模式结束 全链路；
# 随后以 --mp-probe examples 验证官方 HUD 示例 MOD（PvP / ZvZ）与回放。
# 合作模式已改为真实 Board（mp_coop_demo:coop_board），由 artifacts/board_probe_coop.py 双进程 GUI 验证。
#
# 用法（仓库根目录）：pwsh -NoProfile -File tools\mp_probe.ps1
# 产物：artifacts\mp_probe_host.txt / mp_probe_summary.txt（GL 后端）
# ============================================================================
param(
    [string]$Exe = 'DotNETPvZ_GL_PC\bin\Release\net10.0\LAWN.exe',
    [int]$Port = 27991,
    [int]$TimeoutSeconds = 60
)
$ErrorActionPreference = 'Stop'
$root = Split-Path $PSScriptRoot -Parent
$exe = Join-Path $root $Exe
if (!(Test-Path -LiteralPath $exe)) { throw "找不到 $exe（先编译 Release）" }
$work = Join-Path $exe '..' | Resolve-Path | Select-Object -ExpandProperty Path
$outDir = Join-Path $root 'artifacts'
[void][IO.Directory]::CreateDirectory($outDir)
$hostOut = Join-Path $outDir 'mp_probe_host.txt'
$joinOut = Join-Path $outDir 'mp_probe_join.txt'
$summary = Join-Path $outDir 'mp_probe_summary.txt'
Remove-Item -LiteralPath $hostOut, $joinOut, $summary -ErrorAction SilentlyContinue

$hostArgs = @('--mp-probe', 'host', "--port=$Port", "--out=$hostOut")
$joinArgs = @('--mp-probe', 'join', "--port=$Port", "--out=$joinOut")
$pHost = Start-Process -FilePath $exe -WorkingDirectory $work -ArgumentList $hostArgs -PassThru -WindowStyle Hidden
Start-Sleep -Milliseconds 1200
$pJoin = Start-Process -FilePath $exe -WorkingDirectory $work -ArgumentList $joinArgs -PassThru -WindowStyle Hidden

$deadline = (Get-Date).AddSeconds($TimeoutSeconds)
while ((Get-Date) -lt $deadline -and (-not $pHost.HasExited -or -not $pJoin.HasExited)) { Start-Sleep -Milliseconds 200 }
$hostExited = $pHost.HasExited
$joinExited = $pJoin.HasExited
if (!$hostExited) { try { $pHost.Kill() } catch { } }
if (!$joinExited) { try { $pJoin.Kill() } catch { } }
Start-Sleep -Milliseconds 300

function Read-Key([string]$path, [string]$key) {
    if (!(Test-Path -LiteralPath $path)) { return $null }
    foreach ($line in Get-Content -LiteralPath $path -Encoding UTF8) {
        if ($line.StartsWith("$key=")) { return $line.Substring($key.Length + 1) }
    }
    return $null
}
$hostLines = if (Test-Path -LiteralPath $hostOut) { Get-Content -LiteralPath $hostOut -Encoding UTF8 } else { @() }
$joinLines = if (Test-Path -LiteralPath $joinOut) { Get-Content -LiteralPath $joinOut -Encoding UTF8 } else { @() }
$lines = @()
$lines += "== 联机双进程 TCP 探针 =="
$lines += "时间: $(Get-Date -Format 'yyyy-MM-dd HH:mm:ss')"
$lines += "后端: $Exe  端口: $Port"
$lines += "host 退出: $hostExited  代码: $(if ($hostExited) { $pHost.ExitCode } else { 'TIMEOUT' })"
$lines += "join 退出: $joinExited  代码: $(if ($joinExited) { $pJoin.ExitCode } else { 'TIMEOUT' })"
$lines += "--- host ---"
$lines += $hostLines
$lines += "--- join ---"
$lines += $joinLines

$ok = ($hostExited -and $joinExited -and $pHost.ExitCode -eq 0 -and $pJoin.ExitCode -eq 0)
$hHash = Read-Key $hostOut 'FINAL_HASH'
$jHash = Read-Key $joinOut 'FINAL_HASH'
$hResult = Read-Key $hostOut 'RESULT'
$jResult = Read-Key $joinOut 'RESULT'
$hSeed = Read-Key $hostOut 'SEED_MATCH'
$jSeed = Read-Key $joinOut 'SEED_MATCH'
$hDiv = Read-Key $hostOut 'DIVERGED_COUNT'
$jDiv = Read-Key $joinOut 'DIVERGED_COUNT'
$hashMatch = ($hHash -and $jHash -and $hHash -eq $jHash)
$resultMatch = ($hResult -and $jResult -and $hResult -eq $jResult)
$seedMatch = ($hSeed -and $jSeed -and $hSeed -eq $jSeed)
$noDivergence = ("$hDiv" -eq '0' -and "$jDiv" -eq '0')
$lines += ""
$lines += "FINAL_HASH 一致: $hashMatch ($hHash / $jHash)"
$lines += "RESULT 一致: $resultMatch ($hResult / $jResult)"
$lines += "SEED 一致: $seedMatch ($hSeed / $jSeed)"
$lines += "无分歧: $noDivergence (host=$hDiv join=$jDiv)"
$passed = $ok -and $hashMatch -and $resultMatch -and $seedMatch -and $noDivergence

# 示例模式（mp_pvp_demo / mp_zvz_demo）经宿主框架 Loopback 对局 + 记录回放验证
$exOut = Join-Path $outDir 'mp_examples.txt'
Remove-Item -LiteralPath $exOut -ErrorAction SilentlyContinue
$exArgs = @('--mp-probe', 'examples', "--out=$exOut")
$pEx = Start-Process -FilePath $exe -WorkingDirectory $work -ArgumentList $exArgs -PassThru -WindowStyle Hidden
$exDeadline = (Get-Date).AddSeconds($TimeoutSeconds + 60)
while ((Get-Date) -lt $exDeadline -and -not $pEx.HasExited) { Start-Sleep -Milliseconds 200 }
$exExited = $pEx.HasExited
if (!$exExited) { try { $pEx.Kill() } catch { } }
Start-Sleep -Milliseconds 200
$exLines = if (Test-Path -LiteralPath $exOut) { Get-Content -LiteralPath $exOut -Encoding UTF8 } else { @() }
$exPassed = $exExited -and $pEx.ExitCode -eq 0 -and ($exLines -contains 'EXAMPLES_RESULT=PASS')
$lines += ""
$lines += "--- examples (mp_pvp_demo / mp_zvz_demo) ---"
$lines += "退出: $exExited  代码: $(if ($exExited) { $pEx.ExitCode } else { 'TIMEOUT' })"
$lines += $exLines
$passed = $passed -and $exPassed
$lines += "结果: $(if ($passed) { 'PASS' } else { 'FAIL' })"
$lines | Set-Content -LiteralPath $summary -Encoding UTF8
$lines | ForEach-Object { Write-Host $_ }
if (!$passed) { exit 1 }
