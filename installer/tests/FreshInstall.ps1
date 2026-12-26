# Uses the disposable profile and Explorer of a GitHub-hosted Windows runner.
$ErrorActionPreference = 'Stop'
if ($env:GITHUB_ACTIONS -ne 'true' -or $env:BINGLAN_TEST_RUNNER -ne 'github-hosted' -or !$IsWindows) {
    throw '此测试仅在 GitHub 托管的 Windows 运行器执行。'
}
$version = $env:BINGLAN_RELEASE_VERSION
if ($version -notmatch '^\d+\.\d+\.\d+$') { throw '缺少候选版本号。' }
$locale = (Get-WinSystemLocale).Name
$ansi = (Get-ItemProperty 'HKLM:\SYSTEM\CurrentControlSet\Control\Nls\CodePage').ACP
Write-Host "systemLocale=$locale ansi=$ansi culture=$([Globalization.CultureInfo]::CurrentCulture.Name)"
if ($locale -ne 'en-US' -or $ansi -ne '1252') { throw '安装检查需要 en-US 系统区域与 ANSI 1252。' }
$appDir = Join-Path $env:LOCALAPPDATA 'Programs\BingLan'
$data = Join-Path $env:LOCALAPPDATA 'BingLanWidgets'
$exe = Join-Path $appDir 'BingLan.exe'
$statePath = Join-Path $data 'widgets.json'
$journal = Join-Path $data 'taskbar-full-hide-recovery.json'
$runKey = 'HKEY_CURRENT_USER\Software\Microsoft\Windows\CurrentVersion\Run'
if ((Test-Path -LiteralPath $appDir) -or (Test-Path -LiteralPath $data) -or
    $null -ne [Microsoft.Win32.Registry]::GetValue($runKey, 'BingLan', $null) -or
    (Get-Process -Name BingLan,BingLan.TaskbarGuard -ErrorAction SilentlyContinue)) {
    throw '需要空白的 Windows 测试环境。'
}
$logs = Join-Path $env:RUNNER_TEMP 'BingLan-Verify\FreshInstall'
New-Item -ItemType Directory -Force -Path $logs | Out-Null
$installer = (Resolve-Path (Join-Path $PSScriptRoot "..\bin\BingLan-Setup-$version.exe")).Path
$expected = @(Get-Content -LiteralPath (Join-Path $PSScriptRoot '..\bin\SHA256SUMS.txt') |
    Where-Object { $_ -match "^[a-fA-F0-9]{64}  BingLan-Setup-$([regex]::Escape($version))\.exe$" })
if ($expected.Count -ne 1 -or (Get-FileHash -LiteralPath $installer).Hash -ne $expected[0].Substring(0, 64)) {
    throw '候选安装包与 SHA256SUMS.txt 不符。'
}

Add-Type -Namespace BingLanInstallCheck -Name NativeMethods -MemberDefinition @'
[DllImport("user32.dll", CharSet=CharSet.Unicode)] public static extern IntPtr FindWindow(string className, string title);
[DllImport("user32.dll")] public static extern bool IsWindowVisible(IntPtr window);
[DllImport("user32.dll")] public static extern bool IsWindowEnabled(IntPtr window);
'@
function Get-BingLanTestTaskbar {
    $window = [BingLanInstallCheck.NativeMethods]::FindWindow('Shell_TrayWnd', $null)
    if ($window -eq [IntPtr]::Zero) { throw '运行器没有 Windows 任务栏。' }
    [pscustomobject]@{
        Visible = [BingLanInstallCheck.NativeMethods]::IsWindowVisible($window)
        Enabled = [BingLanInstallCheck.NativeMethods]::IsWindowEnabled($window)
    }
}
function Wait-BingLanTestCondition([scriptblock]$Condition, [string]$Failure) {
    for ($attempt = 0; $attempt -lt 120; $attempt++) {
        if (& $Condition) { return }
        Start-Sleep -Milliseconds 500
    }
    throw $Failure
}
function Invoke-BingLanTestSetup([string]$File, [string]$Arguments) {
    $process = Start-Process -FilePath $File -WindowStyle Hidden -PassThru -ArgumentList $Arguments
    if (!$process.WaitForExit(180000)) { throw '安装或卸载超时。' }
    if ($process.ExitCode -ne 0) { throw "安装或卸载退出码为 $($process.ExitCode)。" }
}
function Wait-BingLanTestDesktop {
    Wait-BingLanTestCondition {
        $apps = @(Get-Process -Name BingLan -ErrorAction SilentlyContinue | Where-Object Path -eq $exe)
        if ($apps.Count -ne 1 -or !$apps[0].Responding) { return $false }
        $event = $null
        if (![Threading.EventWaitHandle]::TryOpenExisting('Local\BingLan.Desktop.Production.Exit', [ref]$event)) { return $false }
        $event.Dispose()
        return Test-Path -LiteralPath $statePath
    } '冰蓝未完成启动。'
}
function Stop-BingLanTestDesktop {
    $app = Get-Process -Name BingLan | Where-Object Path -eq $exe
    $event = [Threading.EventWaitHandle]::OpenExisting('Local\BingLan.Desktop.Production.Exit')
    try { $null = $event.Set() } finally { $event.Dispose() }
    if (!$app.WaitForExit(20000)) { throw '冰蓝未能正常退出。' }
}
function Wait-BingLanTestFullHide {
    Wait-BingLanTestCondition {
        $bar = Get-BingLanTestTaskbar
        !$bar.Visible -and !$bar.Enabled -and (Test-Path -LiteralPath $journal) -and
            (Get-Process -Name BingLan.TaskbarGuard -ErrorAction SilentlyContinue | Where-Object Path -eq $guardExe)
    } '未确认完全隐藏、恢复记录和安装目录中的守护程序。'
}

$originalTaskbar = Get-BingLanTestTaskbar
if (!$originalTaskbar.Visible -or !$originalTaskbar.Enabled) { throw '测试前任务栏必须可见且可交互。' }
try {
    $installLog = Join-Path $logs 'install.log'
    Invoke-BingLanTestSetup $installer "/VERYSILENT /SUPPRESSMSGBOXES /NORESTART /LOG=`"$installLog`""
    if (!(Test-Path -LiteralPath $exe) -or
        ((Get-Item -LiteralPath $exe).VersionInfo.ProductVersion -split '\+')[0] -ne $version) {
        throw '全新安装未生成候选版本。'
    }
    $startCommand = [Microsoft.Win32.Registry]::GetValue($runKey, 'BingLan', $null)
    if ($startCommand -ne "`"$exe`" --startup") { throw '默认启动项未指向本次安装。' }
    if (!(Test-Path -LiteralPath (Join-Path $appDir '使用说明.md'))) { throw '中文文件名的安装文件缺失。' }
    Write-Host 'PASS fresh install, version, Chinese file names and startup entry on en-US ANSI 1252'

    # Skip the interactive onboarding and use the current schema without migrating a fixture.
    $model = Get-Content -LiteralPath (Join-Path $PSScriptRoot '..\..\src\BingLan.Core\Models\AppState.cs') -Raw
    if ($model -notmatch 'CurrentSchemaVersion = (\d+);') { throw '无法读取当前配置版本。' }
    New-Item -ItemType Directory -Path $data | Out-Null
    @{
        SchemaVersion = [int]$Matches[1]
        OnboardingCompleted = $true
        AutomaticGameModeEnabled = $false
        Updates = @{ AutoCheck = $false }
        NoteWidgets = @(@{ Content = '卸载保留这条便签' })
        TopBar = @{ IsEnabled = $true; Modules = @{ TrayOverflow = $true } }
        Taskbar = @{ FullHide = $false }
    } | ConvertTo-Json -Depth 8 | Set-Content -LiteralPath $statePath -Encoding utf8
    Start-Process -FilePath $exe -WindowStyle Hidden
    Wait-BingLanTestDesktop
    Wait-BingLanTestCondition {
        $saved = Get-Content -LiteralPath $statePath -Raw | ConvertFrom-Json
        $saved.TopBar.Height -gt 0 -and $saved.NoteWidgets[0].Id
    } '首次启动未完成配置保存。'
    Stop-BingLanTestDesktop
    $state = Get-Content -LiteralPath $statePath -Raw | ConvertFrom-Json
    if ('卸载保留这条便签' -notin $state.NoteWidgets.Content) { throw '首次启动未保存便签。' }
    $state.Taskbar.FullHide = $true
    $state | ConvertTo-Json -Depth 64 | Set-Content -LiteralPath $statePath -Encoding utf8
    $guardExe = Join-Path $appDir 'BingLan.TaskbarGuard.exe'
    Start-Process -FilePath $exe -WindowStyle Hidden
    Wait-BingLanTestDesktop
    Wait-BingLanTestFullHide
    Write-Host 'PASS installed app full hide, recovery journal and guard'

    # Only the candidate guard in this disposable installation may be interrupted.
    $desktop = Get-Process -Name BingLan | Where-Object Path -eq $exe
    $runs = [Collections.Generic.HashSet[guid]]::new()
    foreach ($attempt in 1..3) {
        $record = Get-Content -LiteralPath $journal -Raw | ConvertFrom-Json
        $guards = @(Get-Process -Name BingLan.TaskbarGuard | Where-Object Path -eq $guardExe)
        if ($desktop.HasExited -or $record.HostPid -ne $desktop.Id -or !$runs.Add([guid]$record.RunId) -or
            $guards.Count -ne 1) { throw '宿主、守护或恢复会话不符合预期。' }
        Stop-Process -InputObject $guards[0] -Force
        Wait-BingLanTestCondition {
            $bar = Get-BingLanTestTaskbar
            $bar.Visible -and $bar.Enabled -and !(Test-Path -LiteralPath $journal)
        } '守护退出后没有先恢复可交互的 Windows 任务栏并清理旧记录。'
        if ($attempt -le 2) {
            Wait-BingLanTestFullHide
            Write-Host "PASS guard exit $attempt, native taskbar restored before automatic full hide"
        }
    }
    # Stay past the two-second backoff. A successful start must not reset the exit budget.
    foreach ($sample in 1..10) {
        Start-Sleep -Milliseconds 500
        $bar = Get-BingLanTestTaskbar
        if ($desktop.HasExited -or !$bar.Visible -or !$bar.Enabled -or (Test-Path -LiteralPath $journal) -or
            (Get-Process -Name BingLan.TaskbarGuard -ErrorAction SilentlyContinue)) {
            throw '守护连续退出后应停止重启并保留可交互的 Windows 任务栏。'
        }
    }
    Write-Host 'PASS guard restart limit, original host alive and native taskbar available'
    Stop-BingLanTestDesktop
    Start-Process -FilePath $exe -WindowStyle Hidden
    Wait-BingLanTestDesktop
    Wait-BingLanTestFullHide
    Write-Host 'PASS full hide restored in a new desktop session'

    $uninstallLog = Join-Path $logs 'uninstall.log'
    Invoke-BingLanTestSetup (Join-Path $appDir 'unins000.exe') "/VERYSILENT /SUPPRESSMSGBOXES /NORESTART /LOG=`"$uninstallLog`""
    Wait-BingLanTestCondition {
        $bar = Get-BingLanTestTaskbar
        $bar.Visible -and $bar.Enabled -and !(Test-Path -LiteralPath $exe) -and
            !(Get-Process -Name BingLan,BingLan.TaskbarGuard -ErrorAction SilentlyContinue)
    } '卸载未移除程序、结束进程并恢复任务栏。'
    if (Test-Path -LiteralPath $journal) { throw '卸载后仍有完全隐藏恢复记录。' }
    if ($null -ne [Microsoft.Win32.Registry]::GetValue($runKey, 'BingLan', $null)) { throw '卸载后启动项仍存在。' }
    $saved = Get-Content -LiteralPath $statePath -Raw | ConvertFrom-Json
    if ('卸载保留这条便签' -notin $saved.NoteWidgets.Content) { throw '静默卸载未保留个人数据。' }
    Write-Host 'PASS running uninstall, taskbar restoration, startup removal and personal data retained'
}
finally {
    # The job owns this disposable profile. Let the app use its recovery protocol on failure.
    if (Test-Path -LiteralPath $exe) {
        $restore = Start-Process -FilePath $exe -WindowStyle Hidden -PassThru -ArgumentList '--restore-taskbar'
        if (!$restore.WaitForExit(30000) -or $restore.ExitCode -ne 0) { Write-Warning '测试结束时未确认任务栏恢复。' }
    }
}
