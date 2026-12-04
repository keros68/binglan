param(
    [string]$FromVersion = '0.9.10',
    [string]$ToVersion = '0.9.13',
    [string]$CandidateBuildRun
)

$ErrorActionPreference = 'Stop'
$ProgressPreference = 'SilentlyContinue'
if ($env:GITHUB_ACTIONS -ne 'true' -or $env:RUNNER_OS -ne 'Windows' -or -not $env:RUNNER_TEMP) {
    throw 'Package upgrade validation requires a disposable GitHub Windows runner.'
}
foreach ($version in @($FromVersion, $ToVersion)) {
    if ($version -notmatch '^\d+\.\d+\.\d+$') { throw 'Invalid release version.' }
}
$qaRoot = Join-Path $env:RUNNER_TEMP 'BingLan-Verify\PackageUpgrade'
$dataRoot = Join-Path $env:LOCALAPPDATA 'BingLanWidgets'
$installRoot = Join-Path $qaRoot 'installed'
$portableRoot = Join-Path $qaRoot 'portable'
$report = [Collections.Generic.List[string]]::new()

function Assert-ScopedPath([string]$Path, [string]$Root = $qaRoot) {
    $absolute = [IO.Path]::GetFullPath($Path)
    $prefix = [IO.Path]::GetFullPath($Root).TrimEnd('\') + '\'
    if (-not $absolute.StartsWith($prefix, [StringComparison]::OrdinalIgnoreCase)) {
        throw "Path lies outside the disposable validation directory: $Path"
    }
}

function Record-Pass([string]$Message) {
    $report.Add("- PASS $Message")
    Write-Output "PASS $Message"
}

function Get-OfficialPackages([string]$Version) {
    $destination = Join-Path $qaRoot "assets-$Version"
    Assert-ScopedPath $destination
    [void][IO.Directory]::CreateDirectory($destination)
    if ($Version -eq $ToVersion -and $CandidateBuildRun) {
        if ($CandidateBuildRun -notmatch '^\d+$') { throw 'Invalid candidate build run ID.' }
        $candidate = gh run view $CandidateBuildRun --repo keros68/binglan --json name,headBranch,event,conclusion | ConvertFrom-Json
        if ($LASTEXITCODE -ne 0 -or $candidate.name -ne '发布' -or $candidate.event -ne 'push' -or
            $candidate.conclusion -ne 'success' -or $candidate.headBranch -ne "v$Version") {
            throw 'The selected run does not match the successful candidate tag build.'
        }
        gh run download $CandidateBuildRun --repo keros68/binglan --dir $destination --pattern "binglan-$Version-*"
        $source = 'tag build'
    }
    else {
        gh release download "v$Version" --repo keros68/binglan --dir $destination --pattern 'SHA256SUMS.txt' --pattern "BingLan-Setup-$Version.exe" --pattern "BingLan-$Version-portable.zip"
        $source = 'release'
    }
    if ($LASTEXITCODE -ne 0) { throw "Could not download official v$Version packages." }
    $manifests = @(Get-ChildItem -LiteralPath $destination -Recurse -File -Filter 'SHA256SUMS.txt')
    if ($manifests.Count -ne 1) { throw "Expected one package checksum manifest for v$Version." }
    $destination = $manifests[0].DirectoryName
    $checksums = Get-Content -LiteralPath $manifests[0].FullName
    foreach ($name in @("BingLan-Setup-$Version.exe", "BingLan-$Version-portable.zip")) {
        $entry = @($checksums | Where-Object { $_ -match ('^[0-9a-fA-F]{64}\s+' + [regex]::Escape($name) + '$') })
        if ($entry.Count -ne 1) { throw "Missing checksum for $name" }
        $expected = ($entry[0] -split '\s+')[0]
        if ((Get-FileHash -LiteralPath (Join-Path $destination $name) -Algorithm SHA256).Hash -ne $expected) {
            throw "Checksum mismatch for $name"
        }
    }
    Record-Pass "Official v$Version $source installer and portable SHA-256 checksums"
    return $destination
}

function Invoke-Setup([string]$Installer, [string]$Label, [switch]$AllowFailure) {
    Assert-ScopedPath $Installer
    $log = Join-Path $qaRoot "$Label.log"
    $arguments = @('/VERYSILENT', '/SUPPRESSMSGBOXES', '/NORESTART', '/SP-', '/TASKS=""', "/DIR=`"$installRoot`"", "/LOG=`"$log`"")
    $setup = Start-Process -FilePath $Installer -ArgumentList $arguments -PassThru -WindowStyle Hidden
    if (-not $setup.WaitForExit(120000)) { throw "$Label installer timed out (PID $($setup.Id))." }
    if (-not $AllowFailure -and $setup.ExitCode -ne 0) { throw "$Label failed with $($setup.ExitCode). See $log" }
    return $setup.ExitCode
}

function Start-ThenExitApp([string]$Directory, [string]$Version, [string]$Label) {
    Assert-ScopedPath $Directory
    $exe = Join-Path $Directory 'BingLan.exe'
    $binaryVersion = [Diagnostics.FileVersionInfo]::GetVersionInfo((Join-Path $Directory 'BingLan.dll')).FileVersion
    if ($binaryVersion -notmatch ('^' + [regex]::Escape($Version) + '(\.|$)')) { throw "$Label contains version $binaryVersion." }
    $app = Start-Process -FilePath $exe -WorkingDirectory $Directory -PassThru -WindowStyle Hidden
    $exitSignal = $null
    $deadline = [DateTime]::UtcNow.AddSeconds(30)
    while ([DateTime]::UtcNow -lt $deadline) {
        if ($app.HasExited) { throw "$Label exited during startup with $($app.ExitCode)." }
        try { $exitSignal = [Threading.EventWaitHandle]::OpenExisting('Local\BingLan.Desktop.Production.Exit') } catch [Threading.WaitHandleCannotBeOpenedException] { }
        if ($exitSignal) { break }
        Start-Sleep -Milliseconds 100
    }
    if (-not $exitSignal) { throw "$Label did not finish startup." }
    try {
        Start-Sleep -Seconds 2
        [void]$exitSignal.Set()
        if (-not $app.WaitForExit(30000) -or $app.ExitCode -ne 0) { throw "$Label did not exit normally." }
    }
    finally { $exitSignal.Dispose() }
    Record-Pass "$Label normal application startup and saved exit"
}

function Write-Fixture {
    [void][IO.Directory]::CreateDirectory($dataRoot)
    $mappedPath = Join-Path $qaRoot 'mapped-file.txt'
    [IO.File]::WriteAllText($mappedPath, 'Mapped original must survive package operations.')
    $today = Get-Date -Format 'yyyy-MM-dd'
    $state = @{
        SchemaVersion = 76
        OnboardingCompleted = $true
        CleanDesktopEnabled = $false
        UnclaimedDesktopEnabled = $false
        FileBoxAutomationEnabled = $false
        FileBoxAutoCollectHintShown = $true
        Taskbar = @{ Mode = 0; FullHide = $false }
        Dock = @{ IsEnabled = $false }
        TopBar = @{ IsEnabled = $false }
        DesktopExperience = @{ Components = @() }
        InformationWidgets = @()
        NoteWidgets = @(@{ Id = '84fa998d-4262-49da-aed9-f6ca8712d050'; Title = 'Package QA note'; Content = 'Keep note across upgrade'; Placement = @{ Left = 60; Top = 60; Width = 286; Height = 336 } })
        TodoWidgets = @(@{ Id = 'c840a926-0955-4dcc-8a16-a6bbe5e7491e'; Title = 'Package QA todo'; CarryOverIncomplete = $false; Placement = @{ Left = 380; Top = 60; Width = 286; Height = 336 }; Items = @(@{ Id = 'f9c9d1a6-f7b1-483c-a0e3-ece551bacf62'; Text = 'Keep todo across upgrade'; Date = $today; IsCompleted = $false }) })
        FileBoxes = @(@{ Id = '3fe442e0-c3a3-4428-9748-2cb9616d2c06'; Title = 'Package QA files'; Placement = @{ Left = 60; Top = 430; Width = 286; Height = 200 }; Items = @(@{ Id = 'f30b5d07-112d-43c6-98c9-e06efcb46d34'; Path = $mappedPath; Order = 0 }) })
    }
    [IO.File]::WriteAllText((Join-Path $dataRoot 'widgets.json'), ($state | ConvertTo-Json -Depth 20))
    [IO.File]::WriteAllText((Join-Path $dataRoot 'widgets.json.bak'), ($state | ConvertTo-Json -Depth 20))
}

function Read-ContentSnapshot([string]$Path) {
    $state = Get-Content -LiteralPath $Path -Raw | ConvertFrom-Json
    $note = @($state.NoteWidgets | Where-Object Id -EQ '84fa998d-4262-49da-aed9-f6ca8712d050')
    $todo = @($state.TodoWidgets | Where-Object Id -EQ 'c840a926-0955-4dcc-8a16-a6bbe5e7491e')
    $box = @($state.FileBoxes | Where-Object Id -EQ '3fe442e0-c3a3-4428-9748-2cb9616d2c06')
    if ($note.Count -ne 1 -or $todo.Count -ne 1 -or $box.Count -ne 1) { throw "Missing user card in $Path" }
    if ($note[0].Content -ne 'Keep note across upgrade' -or $todo[0].Items[0].Text -ne 'Keep todo across upgrade' -or $todo[0].Items[0].IsCompleted) { throw "User text or todo state changed in $Path" }
    $mappedPath = Join-Path $qaRoot 'mapped-file.txt'
    if ($box[0].Items[0].Path -ne $mappedPath -or (Get-Content -LiteralPath $mappedPath -Raw) -ne 'Mapped original must survive package operations.') { throw 'File mapping or original changed.' }
    return @($note[0].Placement, $todo[0].Placement, $box[0].Placement) | ForEach-Object {
        '{0},{1},{2},{3}' -f $_.Left, $_.Top, $_.Width, $_.Height
    }
}

function Assert-UserData([string]$Label, [string[]]$ExpectedLayout) {
    $layout = @(Read-ContentSnapshot (Join-Path $dataRoot 'widgets.json'))
    if ($ExpectedLayout -and (Compare-Object $layout $ExpectedLayout)) { throw "$Label changed saved layout." }
    $null = Read-ContentSnapshot (Join-Path $dataRoot 'widgets.json.bak')
    Record-Pass "$Label note, todo, layout, file mapping, original file and readable backup"
}

if (Test-Path -LiteralPath $qaRoot) { throw 'Disposable package validation directory already exists.' }
if (Test-Path -LiteralPath $dataRoot) { throw 'Runner already contains BingLan personal data.' }
if (Get-Process -Name BingLan -ErrorAction SilentlyContinue) { throw 'A BingLan instance is already running.' }
[void][IO.Directory]::CreateDirectory($qaRoot)
try {
    $oldAssets = Get-OfficialPackages $FromVersion | Select-Object -Last 1
    $newAssets = Get-OfficialPackages $ToVersion | Select-Object -Last 1
    $oldInstaller = Join-Path $oldAssets "BingLan-Setup-$FromVersion.exe"
    $newInstaller = Join-Path $newAssets "BingLan-Setup-$ToVersion.exe"
    $null = Invoke-Setup $oldInstaller 'install-old'
    Write-Fixture
    Start-ThenExitApp $installRoot $FromVersion "Installed v$FromVersion"
    $baselineLayout = @(Read-ContentSnapshot (Join-Path $dataRoot 'widgets.json'))
    Assert-UserData 'Before installed upgrade' $baselineLayout
    $null = Invoke-Setup $newInstaller 'upgrade-normal'
    Start-ThenExitApp $installRoot $ToVersion "Installed v$ToVersion"
    Start-ThenExitApp $installRoot $ToVersion "Installed v$ToVersion restart"
    Assert-UserData 'Normal installed upgrade and restart' $baselineLayout

    $null = Invoke-Setup $oldInstaller 'restore-old-package'
    $oldInstallHashes = @{}
    Get-ChildItem -LiteralPath $installRoot -Recurse -File | ForEach-Object {
        $relativeName = [IO.Path]::GetRelativePath($installRoot, $_.FullName)
        $oldInstallHashes[$relativeName] = (Get-FileHash -LiteralPath $_.FullName -Algorithm SHA256).Hash
    }
    $beforeBackups = @(Get-ChildItem -LiteralPath $env:LOCALAPPDATA -Directory -Filter 'BingLan-Rollback-*' | ForEach-Object FullName)
    $lockedFile = Join-Path $installRoot 'BingLan.dll'
    $fileLock = [IO.File]::Open($lockedFile, [IO.FileMode]::Open, [IO.FileAccess]::Read, [IO.FileShare]::Read)
    try { $failedExit = Invoke-Setup $newInstaller 'upgrade-locked-file' -AllowFailure }
    finally { $fileLock.Dispose() }
    if ($failedExit -eq 0) { throw 'Locked-file update unexpectedly reported success.' }
    $rollback = @(Get-ChildItem -LiteralPath $env:LOCALAPPDATA -Directory -Filter 'BingLan-Rollback-*' | Where-Object FullName -NotIn $beforeBackups)
    $recoverableInstallation = @(@($installRoot) + @($rollback | ForEach-Object FullName) | Where-Object {
        $savedRoot = $_
        $missingOrDifferent = @($oldInstallHashes.Keys | Where-Object {
            $savedPath = Join-Path $savedRoot $_
            -not (Test-Path -LiteralPath $savedPath) -or
                (Get-FileHash -LiteralPath $savedPath -Algorithm SHA256).Hash -ne $oldInstallHashes[$_]
        })
        $missingOrDifferent.Count -eq 0
    })
    if ($recoverableInstallation.Count -eq 0) { throw 'Locked-file failure neither restored the previous installation nor kept a complete backup.' }
    Assert-UserData 'Locked-file update failure' $baselineLayout
    $null = Invoke-Setup $newInstaller 'upgrade-retry'
    Start-ThenExitApp $installRoot $ToVersion "Installed v$ToVersion after retry"
    Assert-UserData 'Retry after locked-file update failure' $baselineLayout
    Record-Pass 'Locked-file interruption preserves a verifiable rollback and personal data, and succeeds after retry'

    $uninstaller = @(Get-ChildItem -LiteralPath $installRoot -Filter 'unins*.exe')
    if ($uninstaller.Count -ne 1) { throw 'Expected exactly one package uninstaller.' }
    $uninstall = Start-Process -FilePath $uninstaller[0].FullName -ArgumentList @('/VERYSILENT', '/SUPPRESSMSGBOXES', '/NORESTART') -PassThru -WindowStyle Hidden
    if (-not $uninstall.WaitForExit(90000) -or $uninstall.ExitCode -ne 0) { throw 'Silent uninstall failed.' }
    Assert-UserData 'Silent uninstall preserves personal data' $baselineLayout

    Expand-Archive -LiteralPath (Join-Path $oldAssets "BingLan-$FromVersion-portable.zip") -DestinationPath $portableRoot
    $portableExecutables = @(Get-ChildItem -LiteralPath $portableRoot -Recurse -File -Filter 'BingLan.exe')
    if ($portableExecutables.Count -ne 1) { throw 'Expected exactly one portable BingLan executable.' }
    $portableApp = $portableExecutables[0].DirectoryName
    Start-ThenExitApp $portableApp $FromVersion "Portable v$FromVersion"
    Assert-UserData 'Portable old version uses retained personal data' $baselineLayout
    Expand-Archive -LiteralPath (Join-Path $newAssets "BingLan-$ToVersion-portable.zip") -DestinationPath $portableRoot -Force
    Start-ThenExitApp $portableApp $ToVersion "Portable v$ToVersion same-directory upgrade"
    Start-ThenExitApp $portableApp $ToVersion "Portable v$ToVersion restart"
    Assert-UserData 'Portable same-directory upgrade and restart' $baselineLayout
}
finally {
    $report.Add('')
    $report.Add('Coverage uses official release packages on a disposable Windows runner. Interruption is a locked-file replacement failure followed by retry. Power loss, a killed installer process, Explorer failure and multi-monitor behavior require separate checks.')
    $report | Set-Content -LiteralPath (Join-Path $qaRoot 'results.md') -Encoding utf8
    if ($env:GITHUB_STEP_SUMMARY) { $report | Add-Content -LiteralPath $env:GITHUB_STEP_SUMMARY -Encoding utf8 }
}
