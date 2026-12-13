# Installs into a disposable GitHub-hosted Windows profile. Never use a developer's desktop.
$ErrorActionPreference = 'Stop'
if ($env:GITHUB_ACTIONS -ne 'true' -or $env:BINGLAN_TEST_RUNNER -ne 'github-hosted' -or !$IsWindows) {
    throw '此测试仅在 GitHub 托管的 Windows 运行器执行。'
}
$version = $env:BINGLAN_RELEASE_VERSION
if ($version -notmatch '^\d+\.\d+\.\d+$') { throw '缺少候选版本号。' }
$appDir = Join-Path $env:LOCALAPPDATA 'Programs\BingLan'
$exe = Join-Path $appDir 'BingLan.exe'
$data = Join-Path $env:LOCALAPPDATA 'BingLanWidgets'
$statePath = Join-Path $data 'widgets.json'
if ((Test-Path -LiteralPath $appDir) -or (Test-Path -LiteralPath $statePath) -or
    (Get-Process -Name BingLan -ErrorAction SilentlyContinue)) { throw '需要空白的 Windows 测试环境。' }

function Wait-BingLanDesktop {
    for ($attempt = 0; $attempt -lt 60; $attempt++) {
        Start-Sleep -Milliseconds 500
        $app = @(Get-Process -Name BingLan -ErrorAction SilentlyContinue | Where-Object Path -eq $exe)
        if ($app.Count -eq 1 -and $app[0].Responding) {
            $event = $null
            if ([Threading.EventWaitHandle]::TryOpenExisting('Local\BingLan.Desktop.Production.Exit', [ref]$event)) {
                $event.Dispose()
                return $app[0]
            }
        }
    }
    throw '未找到已完成初始化的冰蓝进程。'
}

function Stop-BingLanDesktop($App) {
    $event = [Threading.EventWaitHandle]::OpenExisting('Local\BingLan.Desktop.Production.Exit')
    try { $null = $event.Set() } finally { $event.Dispose() }
    if (!$App.WaitForExit(20000)) { throw '冰蓝未能正常退出。' }
}

# Hold the production lock outside the installed process and ignore its exit signal.
function Test-BingLanInstallWaitsForExit($Installer) {
    $token = [guid]::NewGuid().ToString('N')
    $readyName = "Local\BingLan.UpgradeTest.Ready.$token"
    $releaseName = "Local\BingLan.UpgradeTest.Release.$token"
    $ready = [Threading.EventWaitHandle]::new($false, 'ManualReset', $readyName)
    $release = [Threading.EventWaitHandle]::new($false, 'ManualReset', $releaseName)
    $hashes = @(Get-ChildItem -LiteralPath $appDir -File -Recurse | Get-FileHash)
    $fixture = Join-Path $env:RUNNER_TEMP "upgrade-holder-$token.ps1"
    $script = @'
param($ReadyName, $ReleaseName)
$mutex = [Threading.Mutex]::new($true, 'Local\BingLan.Desktop.Production')
$exitEvent = [Threading.EventWaitHandle]::new($false, 'AutoReset', 'Local\BingLan.Desktop.Production.Exit')
$ready = [Threading.EventWaitHandle]::OpenExisting($ReadyName)
$release = [Threading.EventWaitHandle]::OpenExisting($ReleaseName)
try { [void]$ready.Set(); [void]$release.WaitOne(90000) }
finally { $release.Dispose(); $ready.Dispose(); $exitEvent.Dispose(); $mutex.ReleaseMutex(); $mutex.Dispose() }
'@
    Set-Content -LiteralPath $fixture -Value $script -Encoding utf8
    $holder = Start-Process -FilePath (Join-Path $PSHOME 'pwsh.exe') -WindowStyle Hidden -PassThru -ArgumentList @('-NoProfile', '-File', ('"' + $fixture + '"'), $readyName, $releaseName)
    try {
        if (!$ready.WaitOne(15000)) { throw '生产实例退出保护测试未就绪。' }
        $attempt = Start-Process -FilePath $Installer -WindowStyle Hidden -PassThru -ArgumentList '/VERYSILENT /SUPPRESSMSGBOXES /NORESTART /NOCLOSEAPPLICATIONS /UPDATE=1'
        if (!$attempt.WaitForExit(45000) -or $attempt.ExitCode -eq 0) { throw '实例未退出时安装应停止。' }
        if ($holder.HasExited) { throw '安装器不应强制结束拒绝退出的实例。' }
        foreach ($before in $hashes) {
            if ((Get-FileHash -LiteralPath $before.Path).Hash -ne $before.Hash) { throw '准备失败时修改了已有文件。' }
        }
        if (Get-ChildItem -LiteralPath $env:LOCALAPPDATA -Directory -Filter 'BingLan-Rollback-*') { throw '未修改安装文件时不应留下回滚目录。' }
        $status = (Get-Content -LiteralPath (Join-Path $data 'update-status.log') -Raw).Trim()
        if ($status -ne 'prepare-failed') { throw '准备失败状态错误。' }
        Write-Host 'PASS live production instance blocks install without termination or replacement'
    }
    finally {
        [void]$release.Set()
        $exited = $holder.WaitForExit(15000)
        $ready.Dispose()
        $release.Dispose()
        Remove-Item -LiteralPath $fixture
        if (!$exited) { throw '测试实例未退出。' }
    }
}

$old = Join-Path $env:RUNNER_TEMP 'BingLan-Setup-1.3.1.exe'
Invoke-WebRequest 'https://github.com/keros68/binglan/releases/download/v1.3.1/BingLan-Setup-1.3.1.exe' -OutFile $old
if ((Get-FileHash -LiteralPath $old).Hash -ne '8d77c7810aeeb263ebd21ebe38a4dc4754f1f064c1c1d1f15daa1e06b75d42c7') {
    throw '旧版安装包与正式发布的 SHA-256 不符。'
}
$setup = Start-Process -FilePath $old -WindowStyle Hidden -Wait -PassThru -ArgumentList '/VERYSILENT /SUPPRESSMSGBOXES /NORESTART /TASKS=""'
if ($setup.ExitCode -ne 0 -or !(Test-Path -LiteralPath $exe)) { throw '无法安装 v1.3.1。' }
$installer = Join-Path $PSScriptRoot "..\bin\BingLan-Setup-$version.exe"
Test-BingLanInstallWaitsForExit $installer
$document = Join-Path $appDir '个人资料\验收.txt'
New-Item -ItemType Directory -Path (Split-Path $document) | Out-Null
Set-Content -LiteralPath $document -Value 'BingLan upgrade check'
$digest = (Get-FileHash -LiteralPath $document).Hash
New-Item -ItemType Directory -Force -Path $data | Out-Null
@{
    SchemaVersion = 80
    OnboardingCompleted = $true
    Updates = @{ AutoCheck = $false }
    TopBar = @{ ShowAppMenuButton = $false; AppMenuIndex = 1 }
    NoteWidgets = @(@{ Content = '保留这条便签' })
    FileBoxes = @(@{ Title = '升级验收'; Items = @(@{ Path = $document }) })
    FocusAssistant = @{ Reminders = @(@{ Name = '起身'; IntervalMinutes = 35; Paused = $true }) }
} | ConvertTo-Json -Depth 8 | Set-Content -LiteralPath $statePath -Encoding utf8
Start-Process -FilePath $exe -WindowStyle Hidden
$previous = Wait-BingLanDesktop
Start-Sleep -Seconds 4
$oldSaved = Get-Content -LiteralPath $statePath -Raw | ConvertFrom-Json
if ($oldSaved.SchemaVersion -lt 82 -or '保留这条便签' -notin $oldSaved.NoteWidgets.Content) {
    throw '旧版首次启动未把迁移后的用户内容写入主文件。'
}
Write-Host 'PASS old version initial save before upgrade'

# Use the same arguments and normal exit as AppUpdater. The new app keeps running after Setup exits.
$log = Join-Path $env:RUNNER_TEMP 'upgrade-install.log'
$setup = Start-Process -FilePath $installer -WindowStyle Hidden -PassThru -ArgumentList "/SILENT /SUPPRESSMSGBOXES /NORESTART /NOCLOSEAPPLICATIONS /UPDATE=1 /LOG=`"$log`""
Stop-BingLanDesktop $previous
if (!$setup.WaitForExit(120000) -or $setup.ExitCode -ne 0) {
    if (Test-Path -LiteralPath $log) { Get-Content -LiteralPath $log -Tail 25 }
    throw "升级未完成，安装程序退出码 $($setup.ExitCode)。"
}
$status = (Get-Content -LiteralPath (Join-Path $data 'update-status.log') -Raw).Trim()
if ($status -ne 'startup-confirmed') {
    Select-String -LiteralPath $log -Pattern 'Update outcome|startup|Exception|Error:'
    throw "未收到新版启动确认，安装状态为 $status。"
}
$current = Wait-BingLanDesktop
$firstSaved = Get-Content -LiteralPath $statePath -Raw | ConvertFrom-Json
if ($firstSaved.SchemaVersion -lt 82 -or '保留这条便签' -notin $firstSaved.NoteWidgets.Content) {
    throw '新版确认前未完成首次保存。'
}
Write-Host 'PASS new version initial save before normal exit'
if (((Get-Item -LiteralPath $exe).VersionInfo.ProductVersion -split '\+')[0] -ne $version -or
    (Get-ChildItem -LiteralPath $env:LOCALAPPDATA -Directory -Filter 'BingLan-Rollback-*')) {
    throw '版本或升级备份清理异常。'
}
Stop-BingLanDesktop $current
Start-Process -FilePath $exe -WindowStyle Hidden
$reopened = Wait-BingLanDesktop
Start-Sleep -Seconds 4
Stop-BingLanDesktop $reopened
$state = Get-Content -LiteralPath $statePath -Raw | ConvertFrom-Json
if ($state.SchemaVersion -lt 82 -or !$state.OnboardingCompleted -or $state.Updates.AutoCheck) { throw '升级后设置校验失败。' }
if ($state.TopBar.ShowAppMenuButton -ne $false -or $state.TopBar.AppMenuIndex -ne 1) { throw '升级后菜单显隐或位置变化。' }
if ('保留这条便签' -notin $state.NoteWidgets.Content) { throw '升级后便签校验失败。' }
if ($document -notin $state.FileBoxes.Items.Path) { throw '升级后文件映射校验失败。' }
if (($state.FocusAssistant.Reminders | Where-Object Name -eq '起身').IntervalMinutes -ne 35) { throw '升级后循环提醒校验失败。' }
if ((Get-FileHash -LiteralPath $document).Hash -ne $digest) { throw '升级后源文件哈希变化。' }
Write-Host "PASS v1.3.1 -> $version, startup confirmation, restart, migration and original document"
