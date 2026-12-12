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

$old = Join-Path $env:RUNNER_TEMP 'BingLan-Setup-1.2.0.exe'
Invoke-WebRequest 'https://github.com/keros68/binglan/releases/download/v1.2.0/BingLan-Setup-1.2.0.exe' -OutFile $old
if ((Get-FileHash -LiteralPath $old).Hash -ne '4f187fad7d091cfad232d76bfd21128964a06f8c68f6b9b75e93e384002561c9') {
    throw '旧版安装包与正式发布的 SHA-256 不符。'
}
$setup = Start-Process -FilePath $old -WindowStyle Hidden -Wait -PassThru -ArgumentList '/VERYSILENT /SUPPRESSMSGBOXES /NORESTART /TASKS=""'
if ($setup.ExitCode -ne 0 -or !(Test-Path -LiteralPath $exe)) { throw '无法安装 v1.2.0。' }
$document = Join-Path $appDir '个人资料\验收.txt'
New-Item -ItemType Directory -Path (Split-Path $document) | Out-Null
Set-Content -LiteralPath $document -Value 'BingLan upgrade check'
$digest = (Get-FileHash -LiteralPath $document).Hash
New-Item -ItemType Directory -Force -Path $data | Out-Null
@{
    SchemaVersion = 80
    OnboardingCompleted = $true
    Updates = @{ AutoCheck = $false }
    NoteWidgets = @(@{ Content = '保留这条便签' })
    FileBoxes = @(@{ Title = '升级验收'; Items = @(@{ Path = $document }) })
    FocusAssistant = @{ Reminders = @(@{ Name = '起身'; IntervalMinutes = 35; Paused = $true }) }
} | ConvertTo-Json -Depth 8 | Set-Content -LiteralPath $statePath -Encoding utf8
Start-Process -FilePath $exe -WindowStyle Hidden
$previous = Wait-BingLanDesktop
Start-Sleep -Seconds 4

# Use the same arguments and normal exit as AppUpdater. The new app keeps running after Setup exits.
$installer = Join-Path $PSScriptRoot "..\bin\BingLan-Setup-$version.exe"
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
if ($state.SchemaVersion -lt 81 -or !$state.OnboardingCompleted -or $state.Updates.AutoCheck) { throw '升级后设置校验失败。' }
if ('保留这条便签' -notin $state.NoteWidgets.Content) { throw '升级后便签校验失败。' }
if ($document -notin $state.FileBoxes.Items.Path) { throw '升级后文件映射校验失败。' }
if (($state.FocusAssistant.Reminders | Where-Object Name -eq '起身').IntervalMinutes -ne 35) { throw '升级后循环提醒校验失败。' }
if ((Get-FileHash -LiteralPath $document).Hash -ne $digest) { throw '升级后源文件哈希变化。' }
Write-Host "PASS v1.2.0 -> $version, startup confirmation, restart, migration and original document"
