# ChatGPT 代理助手 —— 单元测试 + 冒烟测试
# 用法（在仓库根目录）：
#   pwsh -NoProfile -ExecutionPolicy Bypass -File test.ps1
#   pwsh -NoProfile -ExecutionPolicy Bypass -File test.ps1 -SkipLaunch     # 不启动/关闭 ChatGPT
#   pwsh -NoProfile -ExecutionPolicy Bypass -File test.ps1 -SkipAutostart  # 不动注册表
param(
    [switch]$SkipLaunch,
    [switch]$SkipAutostart
)

$ErrorActionPreference = 'Stop'
$root = Split-Path -Parent $MyInvocation.MyCommand.Path
$exe = Join-Path $root 'dist\ChatGptProxyTray.exe'
$distConfig = Join-Path $root 'dist\config.ini'
$lastResult = Join-Path $root 'dist\last-result.txt'
$logFile = Join-Path $root 'dist\logs\app.log'
$runKey = 'HKCU:\Software\Microsoft\Windows\CurrentVersion\Run'
$runValue = 'ChatGptProxyTray'
$script:passed = 0
$script:failed = 0

function Assert-True {
    param([string]$Name, [bool]$Condition, [string]$Detail = '')
    if ($Condition) {
        Write-Host ("  [PASS] " + $Name) -ForegroundColor Green
        $script:passed++
    }
    else {
        $suffix = ''
        if ($Detail) { $suffix = ' — ' + $Detail }
        Write-Host ("  [FAIL] " + $Name + $suffix) -ForegroundColor Red
        $script:failed++
    }
}

function Invoke-Cli {
    param([string[]]$Arguments)
    if (Test-Path $lastResult) { Remove-Item $lastResult -Force }
    $process = Start-Process -FilePath $exe -ArgumentList $Arguments -Wait -PassThru
    $text = ''
    if (Test-Path $lastResult) { $text = Get-Content $lastResult -Encoding UTF8 -Raw }
    return [pscustomobject]@{ ExitCode = $process.ExitCode; Text = $text }
}

function Get-IniValue {
    param([string]$Path, [string]$Section, [string]$Key)
    $current = ''
    foreach ($line in (Get-Content $Path -Encoding UTF8)) {
        $trimmed = $line.Trim()
        if ($trimmed -match '^\[(.+)\]$') { $current = $Matches[1]; continue }
        if ($current -ne $Section) { continue }
        $eq = $trimmed.IndexOf('=')
        if ($eq -le 0) { continue }
        if ($trimmed.Substring(0, $eq).Trim() -eq $Key) { return $trimmed.Substring($eq + 1).Trim() }
    }
    return $null
}

Write-Host ''
Write-Host '== 1/10 编译 ==' -ForegroundColor Cyan
& (Join-Path $root 'build.ps1') | Out-Host
Assert-True '生成 dist\ChatGptProxyTray.exe' (Test-Path $exe)
Assert-True 'dist\config.ini 含 [guard] 段' ((Get-Content $distConfig -Encoding UTF8 -Raw) -match '\[guard\]')

Write-Host ''
Write-Host '== 2/10 单元测试 ==' -ForegroundColor Cyan
& (Join-Path $root 'test-unit.ps1')
$unitExit = $LASTEXITCODE
Assert-True 'test-unit.ps1 全部通过' ($unitExit -eq 0) ('exit=' + $unitExit)

$r = Invoke-Cli @('-h')
Assert-True '-h 帮助 exit=0' ($r.ExitCode -eq 0 -and $r.Text -match '用法:') ('exit=' + $r.ExitCode)
$r = Invoke-Cli @('/?')
Assert-True '/? 帮助 exit=0' ($r.ExitCode -eq 0 -and $r.Text -match '用法:') ('exit=' + $r.ExitCode)
$r = Invoke-Cli @('--clash-tun', 'invalid')
Assert-True '--clash-tun 非法参数返回 2' ($r.ExitCode -eq 2) ('exit=' + $r.ExitCode)
$r = Invoke-Cli @('--clash-auto', 'invalid')
Assert-True '--clash-auto 非法参数返回 2' ($r.ExitCode -eq 2) ('exit=' + $r.ExitCode)

Write-Host ''
Write-Host '== 3/10 自检 ==' -ForegroundColor Cyan
$r = Invoke-Cli @('--selftest')
Assert-True '--selftest exit=0' ($r.ExitCode -eq 0) ('exit=' + $r.ExitCode)
Assert-True '自检结果通过' ($r.Text -match '结果: 通过')
Assert-True '报告含守护/开机自启信息' (($r.Text -match '守护模式') -and ($r.Text -match '开机自启'))

Write-Host ''
Write-Host '== 4/10 状态与诊断报告 ==' -ForegroundColor Cyan
$r = Invoke-Cli @('--status')
Assert-True '--status exit=0' ($r.ExitCode -eq 0) ('exit=' + $r.ExitCode)
Assert-True '状态报告含 ChatGPT 行' ($r.Text -match 'ChatGPT:')

$r = Invoke-Cli @('--connections')
Assert-True '--connections exit=0' ($r.ExitCode -eq 0) ('exit=' + $r.ExitCode)
Assert-True '连接报告含进程连接与命中段' (($r.Text -match '进程 ESTABLISHED 连接') -and ($r.Text -match 'Clash /connections 命中'))

$r = Invoke-Cli @('--diag')
Assert-True '--diag exit=0' ($r.ExitCode -eq 0) ('exit=' + $r.ExitCode)
$diagFile = $null
if ($r.Text -match '诊断报告已生成: (.+\.txt)') { $diagFile = $Matches[1].Trim() }
Assert-True '诊断文件存在' (($null -ne $diagFile) -and (Test-Path $diagFile)) $diagFile
if ($diagFile -and (Test-Path $diagFile)) {
    $diagText = Get-Content $diagFile -Encoding UTF8 -Raw
    Assert-True '诊断含配置/状态/日志段' (($diagText -match '== 配置 ==') -and ($diagText -match '== 代理与状态 ==') -and ($diagText -match '== 日志尾部'))
    Assert-True '诊断含未归类子进程段' ($diagText -match '== 未归类子进程（\d+ 个） ==')
}

Write-Host ''
Write-Host '== 5/10 守护模式配置 ==' -ForegroundColor Cyan
$r = Invoke-Cli @('--guard', 'on')
Assert-True '--guard on exit=0' ($r.ExitCode -eq 0)
Assert-True 'guard.enabled=true 已写入' ((Get-IniValue $distConfig 'guard' 'enabled') -eq 'true')
$r = Invoke-Cli @('--guard', 'off')
Assert-True '--guard off exit=0' ($r.ExitCode -eq 0)
Assert-True 'guard.enabled=false 已写入' ((Get-IniValue $distConfig 'guard' 'enabled') -eq 'false')
$r = Invoke-Cli @('--guard', 'on')
Assert-True '守护模式已还原为开启' ((Get-IniValue $distConfig 'guard' 'enabled') -eq 'true')

$r = Invoke-Cli @('--guard-auto', 'on')
Assert-True '--guard-auto on exit=0' ($r.ExitCode -eq 0)
Assert-True 'guard.auto_takeover=true 已写入' ((Get-IniValue $distConfig 'guard' 'auto_takeover') -eq 'true')
$r = Invoke-Cli @('--guard-auto', 'off')
Assert-True '--guard-auto off exit=0' ($r.ExitCode -eq 0)
Assert-True 'guard.auto_takeover=false 已写入' ((Get-IniValue $distConfig 'guard' 'auto_takeover') -eq 'false')
$guardSectionCount = ([regex]::Matches((Get-Content $distConfig -Encoding UTF8 -Raw), '(?m)^\[guard\]\s*$')).Count
Assert-True 'config.ini 未出现重复 [guard] 节' ($guardSectionCount -eq 1) ('count=' + $guardSectionCount)
Assert-True '--guard 保存后生成 config.ini.bak' (Test-Path ($distConfig + '.bak'))
Assert-True '配置备份保留 [guard] 段' ((Get-Content ($distConfig + '.bak') -Encoding UTF8 -Raw) -match '\[guard\]')

$configBeforeFailure = [System.IO.File]::ReadAllText($distConfig, [System.Text.Encoding]::UTF8)
$backupBeforeFailure = [System.IO.File]::ReadAllText($distConfig + '.bak', [System.Text.Encoding]::UTF8)
$configLock = New-Object System.IO.FileStream($distConfig, [System.IO.FileMode]::Open, [System.IO.FileAccess]::ReadWrite, [System.IO.FileShare]::None)
try {
    $r = Invoke-Cli @('--guard', 'off')
}
finally {
    $configLock.Dispose()
}
Assert-True '--guard 保存失败 exit=1' ($r.ExitCode -eq 1) ('exit=' + $r.ExitCode + ' text=' + $r.Text)
Assert-True '--guard 保存失败提示写入配置文件失败' ($r.Text -match '写入配置文件失败')
Assert-True '--guard 保存失败不破坏原配置' ([System.IO.File]::ReadAllText($distConfig, [System.Text.Encoding]::UTF8) -eq $configBeforeFailure)
Assert-True '--guard 保存失败不破坏配置备份' ([System.IO.File]::ReadAllText($distConfig + '.bak', [System.Text.Encoding]::UTF8) -eq $backupBeforeFailure)

Write-Host ''
Write-Host '== 6/10 开机自启（HKCU Run） ==' -ForegroundColor Cyan
if ($SkipAutostart) {
    Write-Host '  [SKIP] 已指定 -SkipAutostart' -ForegroundColor DarkYellow
}
else {
    $prior = $null
    $priorItem = Get-ItemProperty -Path $runKey -Name $runValue -ErrorAction SilentlyContinue
    if ($null -ne $priorItem) { $prior = $priorItem.$runValue }

    $r = Invoke-Cli @('--autostart', 'on')
    Assert-True '--autostart on exit=0' ($r.ExitCode -eq 0)
    $value = (Get-ItemProperty -Path $runKey -Name $runValue -ErrorAction SilentlyContinue).$runValue
    Assert-True '注册表写入当前程序路径' ($value -eq ('"' + $exe + '"')) $value

    $r = Invoke-Cli @('--autostart', 'off')
    Assert-True '--autostart off exit=0' ($r.ExitCode -eq 0)
    $value = (Get-ItemProperty -Path $runKey -Name $runValue -ErrorAction SilentlyContinue).$runValue
    Assert-True '注册表值已删除' ($null -eq $value)

    if ($prior) {
        Set-ItemProperty -Path $runKey -Name $runValue -Value $prior
        Write-Host '  （已还原测试前的开机自启项）' -ForegroundColor DarkYellow
    }
}

Write-Host ''
Write-Host '== 7/10 托盘与单实例 ==' -ForegroundColor Cyan
Get-Process ChatGptProxyTray -ErrorAction SilentlyContinue | Stop-Process -Force
Start-Sleep -Milliseconds 800
$tray = Start-Process -FilePath $exe -PassThru
Start-Sleep -Seconds 5
Assert-True '托盘进程存活' (-not $tray.HasExited)
$logText = ''
if (Test-Path $logFile) { $logText = Get-Content $logFile -Encoding UTF8 -Raw }
Assert-True '日志记录托盘已启动' ($logText -match '托盘已启动')
$second = Start-Process -FilePath $exe -PassThru
Start-Sleep -Seconds 3
Assert-True '第二个实例静默退出（无模态框）' ($second.HasExited)
$wake = Invoke-Cli @('--panel')
Assert-True '托盘运行时 --panel 唤醒已有面板并返回 0' ($wake.ExitCode -eq 0 -and $wake.Text -match '已唤醒') ('exit=' + $wake.ExitCode + ' text=' + $wake.Text)
Get-Process ChatGptProxyTray -ErrorAction SilentlyContinue | Stop-Process -Force

Write-Host ''
Write-Host '== 8/10 启动 / 代理生效 / 关闭 ==' -ForegroundColor Cyan
if ($SkipLaunch) {
    Write-Host '  [SKIP] 已指定 -SkipLaunch' -ForegroundColor DarkYellow
}
else {
    $r = Invoke-Cli @('--launch')
    if ($r.ExitCode -eq 3) {
        Write-Host '  ChatGPT 已在运行，改用 --launch --restart' -ForegroundColor DarkYellow
        $r = Invoke-Cli @('--launch', '--restart')
    }
    Assert-True '--launch exit=0' ($r.ExitCode -eq 0) ('exit=' + $r.ExitCode)
    Assert-True '启动后状态为 Proxied' ($r.Text -match 'ChatGPT: Proxied')
    Assert-True '无外部直连（疑似直连: 无）' ($r.Text -match '疑似直连: 无')

    $r = Invoke-Cli @('--connections')
    Assert-True '--connections 有经代理连接' ($r.Text -match '\[经代理\]') $r.Text

    $r = Invoke-Cli @('--status')
    Assert-True '--status 显示 Proxied' ($r.Text -match 'ChatGPT: Proxied')

    $r = Invoke-Cli @('--close')
    Assert-True '--close exit=0' ($r.ExitCode -eq 0)
    $r = Invoke-Cli @('--status')
    Assert-True '关闭后状态为 NotRunning' ($r.Text -match 'ChatGPT: NotRunning')
}

Write-Host ''
Write-Host '== 9/10 独立进程与 Skydive 归属实测 ==' -ForegroundColor Cyan
if ($SkipLaunch) {
    Write-Host '  [SKIP] 已指定 -SkipLaunch，跳过需要 ChatGPT 处于关闭状态的夹具测试' -ForegroundColor DarkYellow
}
else {
    $fixtureDir = Join-Path $env:TEMP ('ChatGptProxyTray-test-' + $PID)
    $ping = Join-Path $env:WINDIR 'System32\ping.exe'
    $fixtureProcs = @()
    $extraPids = @()
    try {
        New-Item -ItemType Directory -Force -Path $fixtureDir | Out-Null
        foreach ($fixtureName in @('codex.exe', 'node.exe', 'skydive.exe')) {
            Copy-Item -Path $ping -Destination (Join-Path $fixtureDir $fixtureName) -Force
        }

        $fakeCodex = Start-Process -FilePath (Join-Path $fixtureDir 'codex.exe') -ArgumentList @('-n', '120', '127.0.0.1') -WindowStyle Hidden -PassThru
        $fakeNode = Start-Process -FilePath (Join-Path $fixtureDir 'node.exe') -ArgumentList @('-n', '120', '127.0.0.1') -WindowStyle Hidden -PassThru
        $fixtureProcs += $fakeCodex
        $fixtureProcs += $fakeNode
        Start-Sleep -Seconds 1
        Assert-True '测试夹具 codex.exe / node.exe 存活' ((-not $fakeCodex.HasExited) -and (-not $fakeNode.HasExited))

        $r = Invoke-Cli @('--status')
        Assert-True '独立 codex/node 不计入 ChatGPT 状态' ($r.Text -match 'ChatGPT: NotRunning（0 个相关进程）') $r.Text
        $r = Invoke-Cli @('--diag')
        $diagFile = $null
        if ($r.Text -match '诊断报告已生成: (.+\.txt)') { $diagFile = $Matches[1].Trim() }
        Assert-True '独立进程诊断报告已生成' (($null -ne $diagFile) -and (Test-Path $diagFile)) $diagFile
        if ($diagFile -and (Test-Path $diagFile)) {
            $diagText = Get-Content $diagFile -Encoding UTF8 -Raw
            $showsFakeCodex = $diagText -match ('(?m)^- pid=' + $fakeCodex.Id + ' ')
            $showsFakeNode = $diagText -match ('(?m)^- pid=' + $fakeNode.Id + ' ')
            Assert-True '诊断进程表不含独立 codex/node 夹具' ((-not $showsFakeCodex) -and (-not $showsFakeNode))
        }

        $fakeSky = Start-Process -FilePath (Join-Path $fixtureDir 'skydive.exe') -ArgumentList @('-n', '120', '127.0.0.1') -WindowStyle Hidden -PassThru
        $fixtureProcs += $fakeSky
        Start-Sleep -Seconds 1
        Assert-True '测试夹具 skydive.exe 存活' (-not $fakeSky.HasExited)

        $r = Invoke-Cli @('--status')
        Assert-True 'Skydive 运行被单独报告' ($r.Text -match 'Skydive: 运行中（\d+ 个进程）') $r.Text
        Assert-True 'Skydive 不改变 ChatGPT NotRunning 状态' ($r.Text -match 'ChatGPT: NotRunning（0 个相关进程）') $r.Text
        $r = Invoke-Cli @('--diag')
        $diagFile = $null
        if ($r.Text -match '诊断报告已生成: (.+\.txt)') { $diagFile = $Matches[1].Trim() }
        if ($diagFile -and (Test-Path $diagFile)) {
            $diagText = Get-Content $diagFile -Encoding UTF8 -Raw
            Assert-True '诊断报告含 Skydive 段和夹具 PID' (($diagText -match '== Skydive（\d+ 个进程） ==') -and ($diagText -match ('- pid=' + $fakeSky.Id + ' '))) $diagFile
            Assert-True '诊断报告提示 Skydive 流量可能绕过代理' ($diagText -match 'WebRTC/STUN/TURN') $diagFile
        }

        $r = Invoke-Cli @('--close')
        Assert-True '--close 不关闭 Skydive 夹具' ($r.ExitCode -eq 0 -and (-not $fakeSky.HasExited)) $r.Text
        Assert-True '--close 无 ChatGPT 时安全返回且不涉及 Skydive' ($r.Text -match 'ChatGPT 未运行|剩余相关进程 0 个') $r.Text
        $r = Invoke-Cli @('--status')
        Assert-True '夹具测试后 ChatGPT 仍为 NotRunning' ($r.Text -match 'ChatGPT: NotRunning（0 个相关进程）') $r.Text

        Copy-Item -Path (Join-Path $env:WINDIR 'System32\cmd.exe') -Destination (Join-Path $fixtureDir 'ChatGPT.exe') -Force
        $fakeChat = Start-Process -FilePath (Join-Path $fixtureDir 'ChatGPT.exe') -ArgumentList @('/c', 'ping', '-n', '120', '127.0.0.1') -WindowStyle Hidden -PassThru
        $fixtureProcs += $fakeChat
        Start-Sleep -Seconds 2
        $unknownChild = Get-CimInstance Win32_Process -Filter ('ParentProcessId = ' + $fakeChat.Id) | Where-Object { $_.Name -eq 'PING.EXE' } | Select-Object -First 1
        if ($unknownChild) { $extraPids += [int]$unknownChild.ProcessId }
        Assert-True '伪装 ChatGPT 主进程存活' (-not $fakeChat.HasExited)
        $r = Invoke-Cli @('--status')
        Assert-True '伪装 ChatGPT 主进程被识别为 Unproxied' ($r.Text -match 'ChatGPT: Unproxied') $r.Text
        Assert-True '状态报告提示未归类子进程数量' ($r.Text -match '未归类子进程: [1-9]\d* 个') $r.Text
        $r = Invoke-Cli @('--diag')
        $diagFile = $null
        if ($r.Text -match '诊断报告已生成: (.+\.txt)') { $diagFile = $Matches[1].Trim() }
        if ($diagFile -and (Test-Path $diagFile)) {
            $diagText = Get-Content $diagFile -Encoding UTF8 -Raw
            $unknownListed = ($null -ne $unknownChild) -and ($diagText -match ('(?m)^- pid=' + $unknownChild.ProcessId + ' ppid=' + $fakeChat.Id + ' PING\.EXE\s*$'))
            Assert-True '诊断报告列出未归类子进程段与命中' (($diagText -match '== 未归类子进程（[1-9]\d* 个） ==') -and $unknownListed) $diagFile
            Assert-True '诊断报告含未归类进程命令行与提示' (($diagText -match 'cmd: ping\s+-n 120 127\.0\.0\.1') -and ($diagText -match '未纳入本工具的走代理/泄漏统计')) $diagFile
        }
    }
    finally {
        foreach ($extraPid in $extraPids) {
            try { Stop-Process -Id $extraPid -Force -ErrorAction SilentlyContinue } catch { }
        }
        foreach ($fixtureProc in $fixtureProcs) {
            try {
                if (-not $fixtureProc.HasExited) { Stop-Process -Id $fixtureProc.Id -Force -ErrorAction SilentlyContinue }
            }
            catch {
            }
        }
        Start-Sleep -Milliseconds 300
        if (Test-Path $fixtureDir) { Remove-Item -Path $fixtureDir -Recurse -Force -ErrorAction SilentlyContinue }
    }
}

Write-Host ''
Write-Host '== 10/10 状态面板与配置热重载 ==' -ForegroundColor Cyan
Get-Process ChatGptProxyTray -ErrorAction SilentlyContinue | Stop-Process -Force
Start-Sleep -Milliseconds 800

$lineBefore = 0
if (Test-Path $logFile) { $lineBefore = (Get-Content $logFile -Encoding UTF8).Count }
$panel = Start-Process -FilePath $exe -ArgumentList @('--panel') -PassThru
Start-Sleep -Seconds 5
Assert-True '状态面板进程存活' (-not $panel.HasExited)
$newLog = ''
if (Test-Path $logFile) { $newLog = ((Get-Content $logFile -Encoding UTF8 | Select-Object -Skip $lineBefore) -join "`n") }
Assert-True '日志记录状态面板已打开' ($newLog -match '状态面板已打开')
Assert-True '面板已拉取连接列表' ($newLog -match '面板连接已更新')
Stop-Process -Id $panel.Id -Force -ErrorAction SilentlyContinue
Start-Sleep -Milliseconds 800
Get-Process ChatGptProxyTray -ErrorAction SilentlyContinue | Stop-Process -Force
Start-Sleep -Milliseconds 800

$original = Get-Content $distConfig -Encoding UTF8 -Raw
$lineBefore = 0
if (Test-Path $logFile) { $lineBefore = (Get-Content $logFile -Encoding UTF8).Count }
$tray = Start-Process -FilePath $exe -PassThru
Start-Sleep -Seconds 4
$utf8 = New-Object System.Text.UTF8Encoding($false)
[System.IO.File]::WriteAllText($distConfig, $original.Replace('refresh_seconds=3', 'refresh_seconds=6'), $utf8)
Start-Sleep -Seconds 6
$newLog = ''
if (Test-Path $logFile) { $newLog = ((Get-Content $logFile -Encoding UTF8 | Select-Object -Skip $lineBefore) -join "`n") }
Assert-True '修改 config.ini 后自动热重载' ($newLog -match '配置已重新加载')
[System.IO.File]::WriteAllText($distConfig, $original, $utf8)
Start-Sleep -Seconds 3
Get-Process ChatGptProxyTray -ErrorAction SilentlyContinue | Stop-Process -Force
Start-Sleep -Milliseconds 500

Write-Host ''
Write-Host ('== 结果: 通过 ' + $script:passed + ' 项，失败 ' + $script:failed + ' 项 ==') -ForegroundColor Cyan
if ($script:failed -gt 0) { exit 1 }
exit 0
