# ============================================================================
# 打包独立无头主机目录（MP-21）：把 LAWN.exe / LAWN.dll / 依赖 / 必要运行时 /
# 选定的联机示例 MOD 复制到独立目录，并生成 HEADLESS_HOST_README.txt（可选 zip）。
# 产物无需构建树即可运行 --mp-headless-host / --mp-headless-client。
#
# 用法（仓库根目录）：
#   pwsh -NoProfile -File tools\package_headless_host.ps1
#   pwsh -NoProfile -File tools\package_headless_host.ps1 -Backend DX
#   pwsh -NoProfile -File tools\package_headless_host.ps1 -Exe DotNETPvZ_GL_PC\bin\Release\net10.0\LAWN.exe -OutputDir artifacts\headless-host
#   pwsh -NoProfile -File tools\package_headless_host.ps1 -IncludeMods mp_pvp_demo,mp_zvz_demo
#   pwsh -NoProfile -File tools\package_headless_host.ps1 -IncludeContent -IncludeAssets
#
# 说明：默认只带可无头运行的 Multiplayer 示例 MOD（mp_pvp_demo / mp_zvz_demo）；
# 合作模式已改为真实 Board 联机，需要图形进程，不随无头主机打包。默认不带 Content/Assets.zip（无头模式不需要，实测可运行）；
# 若包含需要美术/资源的第三方 MOD，请加 -IncludeContent / -IncludeAssets。
# ============================================================================
param(
    [string]$SourceDir = '',
    [string]$OutputDir = 'artifacts\headless-host',
    [ValidateSet('GL', 'DX')]
    [string]$Backend = 'GL',
    [string]$Exe = '',
    [string[]]$IncludeMods = @('mp_pvp_demo', 'mp_zvz_demo'),
    [switch]$IncludeContent,
    [switch]$IncludeAssets,
    [switch]$NoZip
)
$ErrorActionPreference = 'Stop'
$root = Split-Path $PSScriptRoot -Parent

function Resolve-Rooted([string]$p) {
    if ([IO.Path]::IsPathRooted($p)) { return [IO.Path]::GetFullPath($p) }
    return [IO.Path]::GetFullPath((Join-Path $root $p))
}

if ($Exe) {
    $exeFull = Resolve-Rooted $Exe
    if (!(Test-Path -LiteralPath $exeFull -PathType Leaf)) { throw "找不到 -Exe 指定的可执行文件: $exeFull" }
    $srcFull = Split-Path $exeFull -Parent
    if (-not $PSBoundParameters.ContainsKey('Backend') -and ($srcFull -match '\\DotNETPvZ_DX_PC\\|net10\.0-windows')) { $Backend = 'DX' }
} else {
    if ($SourceDir) { $srcFull = Resolve-Rooted $SourceDir }
    elseif ($Backend -eq 'DX') { $srcFull = Join-Path $root 'DotNETPvZ_DX_PC\bin\Release\net10.0-windows' }
    else { $srcFull = Join-Path $root 'DotNETPvZ_GL_PC\bin\Release\net10.0' }
    $exeFull = Join-Path $srcFull 'LAWN.exe'
    if (!(Test-Path -LiteralPath $exeFull -PathType Leaf)) { throw "找不到 $exeFull（先编译 $Backend Release，或用 -SourceDir/-Exe 指定产物目录）" }
}
if (!(Test-Path -LiteralPath $exeFull -PathType Leaf)) { throw "找不到可执行文件: $exeFull" }
$exeLeaf = Split-Path $exeFull -Leaf
$outFull = Resolve-Rooted $OutputDir
if ($outFull -eq $root -or (Split-Path $outFull -Parent) -eq $outFull) { throw "-OutputDir 不能是仓库根或磁盘根: $outFull" }
if ($outFull.StartsWith($srcFull, [StringComparison]::OrdinalIgnoreCase)) { throw "-OutputDir 不能位于源目录内部: $outFull" }

Write-Host "== 打包无头主机 =="
Write-Host "源目录: $srcFull"
Write-Host "可执行: $exeFull"
Write-Host "输出目录: $outFull"
Write-Host "后端: $Backend"

if (Test-Path -LiteralPath $outFull) {
    Remove-Item -LiteralPath $outFull -Recurse -Force
}
[void][IO.Directory]::CreateDirectory($outFull)

$copied = New-Object System.Collections.Generic.List[string]
function Copy-Top([string]$name) {
    $src = Join-Path $srcFull $name
    if (Test-Path -LiteralPath $src -PathType Leaf) {
        Copy-Item -LiteralPath $src -Destination (Join-Path $outFull $name) -Force
        $script:copied.Add($name)
    }
}

# 1) 可执行文件 + 主程序集 + 依赖程序集 + 运行时配置（不复制 pdh/日志/诊断输出）
Copy-Top $exeLeaf
Get-ChildItem -LiteralPath $srcFull -File | Where-Object {
    $_.Name -ne $exeLeaf -and ($_.Extension -ieq '.dll' -or $_.Name -like '*.deps.json' -or $_.Name -like '*.runtimeconfig.json')
} | Sort-Object Name | ForEach-Object { Copy-Top $_.Name }

# 2) 运行时原生依赖（GL 的 SDL 等；DX 的 native 运行库）
$runtimesSrc = Join-Path $srcFull 'runtimes'
if (Test-Path -LiteralPath $runtimesSrc -PathType Container) {
    Copy-Item -LiteralPath $runtimesSrc -Destination (Join-Path $outFull 'runtimes') -Recurse -Force
    $rtSize = (Get-ChildItem -LiteralPath $runtimesSrc -Recurse -File | Measure-Object Length -Sum).Sum
    Write-Host ("已复制 runtimes/ ({0:N1} MB)" -f ($rtSize / 1MB))
} else {
    Write-Host '提示: 源目录没有 runtimes/（部分后端可能不需要原生运行库）'
}

# 3) 可选资源（默认不复制；无头模式不初始化图形/音频，联机示例 MOD 不需要）
if ($IncludeContent) {
    $contentSrc = Join-Path $srcFull 'Content'
    if (Test-Path -LiteralPath $contentSrc -PathType Container) {
        Copy-Item -LiteralPath $contentSrc -Destination (Join-Path $outFull 'Content') -Recurse -Force
        Write-Host '已复制 Content/（-IncludeContent）'
    } else { Write-Host '提示: 源目录没有 Content/' }
}
if ($IncludeAssets) {
    $assetsSrc = Join-Path $srcFull 'Assets.zip'
    if (Test-Path -LiteralPath $assetsSrc -PathType Leaf) {
        Copy-Item -LiteralPath $assetsSrc -Destination (Join-Path $outFull 'Assets.zip') -Force
        Write-Host '已复制 Assets.zip（-IncludeAssets）'
    } else { Write-Host '提示: 源目录没有 Assets.zip' }
}

# 4) 联机示例 MOD（部署布局：Mods\<modId>\mod.json + 程序集，LoadMods 直接识别）
$modsRoot = Join-Path $outFull 'Mods'
[void][IO.Directory]::CreateDirectory($modsRoot)
$modsCopied = @()
$modsMissing = @()
foreach ($rawId in @($IncludeMods)) {
    if ([string]::IsNullOrWhiteSpace($rawId)) { continue }
    $id = $rawId.Trim()
    $srcMod = Join-Path $srcFull "Mods\$id"
    $manifest = Join-Path $srcMod 'mod.json'
    if (!(Test-Path -LiteralPath $manifest -PathType Leaf)) { $modsMissing += $id; continue }
    try {
        $info = Get-Content -LiteralPath $manifest -Raw -Encoding UTF8 | ConvertFrom-Json
        if ($info.id -ne $id) {
            Write-Host "警告: $id 的 mod.json id=$($info.id) 与目录名不一致（MOD 加载器允许，仍复制）"
        }
    } catch { Write-Host "警告: 解析 $manifest 失败: $($_.Exception.Message)" }
    Copy-Item -LiteralPath $srcMod -Destination $modsRoot -Recurse -Force
    $modsCopied += $id
}
if ($modsCopied.Count -eq 0) {
    throw "未找到任何可打包的 MOD（源目录 $srcFull\Mods 下缺少: $($modsMissing -join ', ')）。请先部署联机示例 MOD（tools\build_mod_samples.ps1）。"
}
if ($modsMissing.Count -gt 0) {
    Write-Host "提示: 以下 MOD 在源目录中不存在，已跳过: $($modsMissing -join ', ')"
}

# 5) 清单 + README
$stamp = Get-Date -Format 'yyyy-MM-dd HH:mm:ss'
$modLines = @()
foreach ($id in $modsCopied) {
    $modLines += "  - $id"
    $m = Join-Path (Join-Path $srcFull "Mods\$id") 'mod.json'
    if (Test-Path -LiteralPath $m) {
        try {
            $info = Get-Content -LiteralPath $m -Raw -Encoding UTF8 | ConvertFrom-Json
            $modLines += "      name=$($info.name) version=$($info.version) assembly=$($info.assembly)"
        } catch { }
    }
}

$readme = New-Object System.Collections.Generic.List[string]
$readme.Add('============================================================================')
$readme.Add(' 植物大战僵尸.NET 联机无头主机（Dedicated / Headless Host）运行目录  [MP-21]')
$readme.Add('============================================================================')
$readme.Add("生成时间: $stamp")
$readme.Add("后端: $Backend    源目录: $srcFull")
$readme.Add('本目录可独立运行（无需仓库/构建树），仅需 .NET 10 桌面运行时；不创建窗口、')
$readme.Add('不初始化图形与音频，通过公开联机 SDK（ModMultiplayer）驱动任意已注册联机模式。')
$readme.Add('')
$readme.Add('一、目录内容')
$readme.Add('  LAWN.exe / LAWN.dll / *.deps.json / LAWN.runtimeconfig.json')
$readme.Add('  0Harmony.dll、MonoGame*.dll、Newtonsoft.Json.dll、StbTrueTypeSharp.dll 等依赖')
if (Test-Path -LiteralPath (Join-Path $outFull 'runtimes') -PathType Container) { $readme.Add('  runtimes/           原生运行库（GL 的 SDL 等）') }
if ($IncludeContent) { $readme.Add('  Content/            游戏资源（-IncludeContent 附带）') }
if ($IncludeAssets) { $readme.Add('  Assets.zip          资源包（-IncludeAssets 附带）') }
$readme.Add('  Mods/               联机 MOD（部署布局：Mods\<modId>\mod.json + 程序集）')
foreach ($l in $modLines) { $readme.Add("  $l") }
$readme.Add('  HEADLESS_HOST_README.txt  本说明')
$readme.Add('')
$readme.Add('  * 默认不附带 Content/ 与 Assets.zip：无头模式不加载画面/音频/关卡资源，')
$readme.Add('    官方联机示例模式（PvP/ZvZ）实测无需它们即可完整对局；若你的第三方 MOD')
$readme.Add('    在加载或对局中读取资源，请在打包时加 -IncludeContent / -IncludeAssets 重新生成。')
$readme.Add('')
$readme.Add('二、启动无头主机（专用主机，默认占观战槽 spec，p1/p2 留给两名客户端）')
$readme.Add('  LAWN.exe --mp-headless-host --mode=mp_pvp_demo:pvp_plants --port=27015 \')
$readme.Add('           --preferred-slot=spec --seed=20260101 --timeout=120 --name=DedicatedHost \')
$readme.Add('           --out=logs\host.txt')
$readme.Add('')
$readme.Add('  主机参数:')
$readme.Add('    --mode=<modeId>         已注册模式 Id；默认 mp_pvp_demo:pvp_plants')
$readme.Add('    --port=<n>              TCP 监听端口；默认 27015（0=自动分配，端口见输出/控制台）')
$readme.Add('    --out=<path>            键值结果文件（UTF-8，无 BOM）；脚本以该文件为准')
$readme.Add('    --name=<displayName>    大厅显示名；默认 HeadlessHost')
$readme.Add('    --timeout=<sec>         最长运行秒数；默认 120；超时退出码 2')
$readme.Add('    --seed=<long>           对局种子；默认 20260101（0 表示由宿主随机生成）')
$readme.Add('    --preferred-slot=<id>   主机首选槽位；默认 spec（观战/专用主机）')
$readme.Add('    --join-as-player        主机占用玩家槽（等价于 --preferred-slot= 留空）；')
$readme.Add('                            此时客户端数应为 MinPlayers-1（PvP/ZvZ 为 1 个客户端）')
$readme.Add('    --sync-model=<id>       覆盖同步模型（需模式支持且已注册）；默认沿用模式默认')
$readme.Add('                            （当前内置 host_ordered_replicated）')
$readme.Add('')
$readme.Add('  主机行为: 加载 MOD -> 监听 TCP -> 自动 Ready -> CanStartMatch 时自动 StartMatch ->')
$readme.Add('  固定 50Hz tick 驱动直至模式 EndMatch/Ended -> 保留约 1 秒收尾广播 MatchEnded -> 退出。')
$readme.Add('')
$readme.Add('三、启动无头客户端（每个客户端一个进程；PvP/ZvZ 用 2 个）')
$readme.Add('  LAWN.exe --mp-headless-client --mode=mp_pvp_demo:pvp_plants \')
$readme.Add('           --address=127.0.0.1 --port=27015 --auto=enemy:strike \')
$readme.Add('           --auto-interval=10 --timeout=120 --name=HeadlessClient1 \')
$readme.Add('           --out=logs\client1.txt')
$readme.Add('  LAWN.exe --mp-headless-client --mode=mp_pvp_demo:pvp_plants \')
$readme.Add('           --address=127.0.0.1 --port=27015 --auto=enemy:strike \')
$readme.Add('           --auto-interval=10 --timeout=120 --name=HeadlessClient2 \')
$readme.Add('           --out=logs\client2.txt')
$readme.Add('')
$readme.Add('  客户端参数:')
$readme.Add('    --mode=<modeId>         同主机')
$readme.Add('    --address=<ip>          主机地址；默认 127.0.0.1')
$readme.Add('    --port=<n>              主机 TCP 端口；默认 27015')
$readme.Add('    --out=<path> / --name=<displayName> / --timeout=<sec>  同主机')
$readme.Add('    --preferred-slot=<id>   可选；默认留空 = 自动分配空闲玩家槽（先到 p1，后到 p2）')
$readme.Add('    --sync-model=<id>       可选；须与主机/模式一致')
$readme.Add('    --auto=<spec>           自动命令（默认 none）:')
$readme.Add('        none                只 Ready，不提交命令（用于观察/仅开局）')
$readme.Add('        ping                每 interval tick 提交 {"type":"ping","payload":{}}')
$readme.Add('        cell:<command>      每 interval tick 提交 {"row":(bucket/5)%5,"col":bucket%9}')
$readme.Add('                            其中 bucket=CurrentTick/interval，row 0..4、col 0..8 合法；')
$readme.Add('                            例如 PvP 的 deploy、ZvZ 的 spawn')
$readme.Add('        enemy:<command>     查找非观战、Active 且 TeamId 与本机不同的参与者，提交')
$readme.Add('                            {"targetSlot":"<slotId>"}；找不到敌方则本次不发；')
$readme.Add('                            例如 enemy:strike（PvP）、enemy:rush（ZvZ）')
$readme.Add('    --auto-interval=<n>     自动提交间隔（tick），默认 10；50Hz 下约 5 条/秒，')
$readme.Add('                            远低于默认限流 30 条/秒，默认 interval 下不会触发 rate_limited')
$readme.Add('')
$readme.Add('  客户端行为: 加载 MOD -> 连接主机（不可达时在超时窗口内重试）-> 自动 Ready ->')
$readme.Add('  等待房主 StartMatch -> Running 时按 --auto 通过公开 SubmitCommand 提交命令')
$readme.Add('  （始终经过宿主校验与模式 ValidateCommand，不绕过任何规则）-> Ended -> 输出并退出。')
$readme.Add('')
$readme.Add('四、输出键值（--out 文件 / 控制台；每行 KEY=VALUE，脚本读取首行）')
$readme.Add('  ROLE=HOST|CLIENT      MODE=<modeId>          PORT=<n>')
$readme.Add('  STATE=<最终状态，正常为 Ended>')
$readme.Add('  RESULT=<模式结果 JSON>   RESULT_REASON=<原因>')
$readme.Add('  FINAL_TICK=<tick>   FINAL_HASH=<sha256>   SEED_MATCH=<long>')
$readme.Add('  LOCAL_PLAYER=<playerId>   LOCAL_SLOT=<slotId>')
$readme.Add('  PARTICIPANTS=<pid:slot=..,team=..,spec=0|1,host=0|1,connected=0|1,ready=0|1;...>')
$readme.Add('  ACCEPTED=<已接受命令数>   REJECTED_COUNT=<被拒绝命令数>   SUBMIT_FAILED_COUNT=<本地提交失败数>')
$readme.Add('  DIVERGED_COUNT=<分歧次数>   RESYNCED_COUNT=<重同步次数>')
$readme.Add('  ENVELOPES_SENT / ENVELOPES_RECEIVED / ISOLATED_EXCEPTIONS（引擎/异常计数）')
$readme.Add('  SYNC_MODEL=<同步模型 Id>   CURRENT_TICK=<结束 tick>')
$readme.Add('  ERROR=<失败原因，仅失败时> / LAST_ERROR=<会话 LastError，非空时>')
$readme.Add('  EXIT=0|2（主机：Ended 且无错误/分歧/拒绝=0；客户端：Ended 且无分歧/拒绝/提交失败=0；')
$readme.Add('            超时、Closed、异常、分歧、拒绝均退出 2）')
$readme.Add('  过程行: STATE_CHANGE=/SUBMITTED=/COMMAND_ACCEPTED=/COMMAND_REJECTED=/DIVERGED=/RESYNCED=/')
$readme.Add('          AUTO_SKIP=/START_FAILED=/READY_SEND_FAILED=（仅诊断，不参与脚本判定）')
$readme.Add('')
$readme.Add('五、退出码与自动化')
$readme.Add('  LAWN.exe 进程退出码与输出 EXIT= 一致（0 成功 / 2 失败）。')
$readme.Add('  回归脚本（仓库内）：pwsh -NoProfile -File tools\mp_headless.ps1 \')
$readme.Add('      -Mode mp_pvp_demo:pvp_plants -Auto enemy:strike -Port 27100 -TimeoutSeconds 90 \')
$readme.Add('      -Exe .\LAWN.exe            # 用本目录作为主机和客户端的可执行文件')
$readme.Add('  脚本会比对三端 FINAL_HASH / RESULT / SEED_MATCH / FINAL_TICK 一致、')
$readme.Add('  STATE=Ended、EXIT=0、DIVERGED_COUNT=0、REJECTED_COUNT=0，并写')
$readme.Add('  artifacts\mp_headless_summary.txt。')
$readme.Add('')
$readme.Add('六、已知限制与注意事项')
$readme.Add('  * MOD 是受信任的本地代码（无沙箱）；只运行你信任的 MOD。')
$readme.Add('  * 无头模式不创建窗口、不初始化图形/音频、不加载棋盘/关卡资源；不能用于手动游玩，')
$readme.Add('    仅用于专用主机/联机自动化/CI 回归。')
$readme.Add('  * 专用主机默认占观战槽（--preferred-slot=spec）；需要主机参战时用 --join-as-player')
$readme.Add('    或 --preferred-slot=，并相应减少客户端数量。模式无观战槽时主机自动回退到空闲玩家槽。')
$readme.Add('  * 同步模型由模式声明支持；默认 host_ordered_replicated。透传 --sync-model=<id> 时')
$readme.Add('    必须是已注册且该模式支持的模型，否则启动失败（ERROR=sync_model_not_registered /')
$readme.Add('    sync_model_not_supported，退出码 2）。host_authoritative 当前未内置。')
$readme.Add('  * 内容握手：同一局所有端必须加载完全相同的 MOD 集合与版本，否则握手被拒绝')
$readme.Add('    （content_mismatch）。因此用本目录当主机时，客户端也应使用本目录（或把相同的 Mods 集合')
$readme.Add('    部署到客户端）；不要用加载了额外 MOD 的完整游戏目录去连本目录主机。')
$readme.Add('  * 帧/命令安全限制沿用会话配置：命令载荷≤2KB、限流 30 条/秒、待确认命令≤128；')
$readme.Add('    --auto 按 interval 提交并遵守模式 ValidateCommand，超限会被拒绝并计入 REJECTED_COUNT。')
$readme.Add('  * 仅面向可信局域网/朋友局：无 NAT 穿透、无中继/TLS、无匹配服；公网暴露端口需自担风险。')
$readme.Add('  * WinExe 进程在重定向/无控制台时可能没有可见 stdout；以 --out 文件为准。')
$readme.Add('  * 默认不含 Content/ 与 Assets.zip（见“一、目录内容”说明）；第三方 MOD 若依赖资源请自行附带。')
$readme.Add('')
$readme.Add('七、已验证组合（仓库 tools\mp_headless.ps1）')
$readme.Add('  mp_pvp_demo:pvp_plants      --auto enemy:strike   2 客户端，~2 秒结束，三端哈希/结果一致')
$readme.Add('  mp_zvz_demo:zvz_zombies     --auto enemy:rush     2 客户端，~50 秒（1443 tick）结束，三端一致')
$readme.Add('============================================================================')

$readmePath = Join-Path $outFull 'HEADLESS_HOST_README.txt'
$readme | Set-Content -LiteralPath $readmePath -Encoding UTF8

# 6) 可选 zip（与本目录同级：artifacts\headless-host.zip）
$zipPath = $null
if (-not $NoZip) {
    $zipPath = ($outFull.TrimEnd('\', '/')) + '.zip'
    if (Test-Path -LiteralPath $zipPath) { Remove-Item -LiteralPath $zipPath -Force }
    Compress-Archive -Path (Join-Path $outFull '*') -DestinationPath $zipPath -CompressionLevel Optimal
}

$outSize = (Get-ChildItem -LiteralPath $outFull -Recurse -File | Measure-Object Length -Sum).Sum
$topFiles = Get-ChildItem -LiteralPath $outFull -File | Measure-Object Length -Sum
Write-Host ''
Write-Host "打包完成: $outFull"
Write-Host ("  文件数: {0}  总大小: {1:N1} MB" -f (Get-ChildItem -LiteralPath $outFull -Recurse -File).Count, ($outSize / 1MB))
Write-Host ("  顶层文件: {0}  ({1:N1} MB)" -f (Get-ChildItem -LiteralPath $outFull -File).Count, ($topFiles.Sum / 1MB))
Write-Host "  MOD: $($modsCopied -join ', ')"
if ($modsMissing.Count -gt 0) { Write-Host "  跳过的 MOD: $($modsMissing -join ', ')" }
if ($zipPath) { Write-Host ("  ZIP: $zipPath ({0:N1} MB)" -f ((Get-Item -LiteralPath $zipPath).Length / 1MB)) }
Write-Host "  README: $readmePath"
exit 0
