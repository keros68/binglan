; Per-user setup for 冰蓝桌面. Built by installer\build.ps1, which publishes the app into
; installer\obj\publish and passes the version with /DAppVersion=x.y.z.

#ifndef AppVersion
  #define AppVersion "1.6.25"
#endif
#ifndef PublishDir
  #define PublishDir "obj\publish"
#endif
; build.ps1 -Online passes Online, RuntimeVersion, RuntimeUrl and RuntimeSha256: this setup
; carries the framework-dependent app and installs the pinned Windows Desktop Runtime if missing.

[Setup]
AppId={{6DCB614F-9EE3-4A65-AA58-B132F45F12F8}
AppName=冰蓝桌面
AppVersion={#AppVersion}
AppVerName=冰蓝桌面 {#AppVersion}
AppPublisher=BingLan
AppPublisherURL=https://binglan.win
AppSupportURL=https://github.com/keros68/binglan/issues
AppUpdatesURL=https://binglan.win
DefaultDirName={localappdata}\Programs\BingLan
DisableDirPage=auto
DisableProgramGroupPage=yes
PrivilegesRequired=lowest
ArchitecturesAllowed=x64compatible
ArchitecturesInstallIn64BitMode=x64compatible
MinVersion=10.0.19041
OutputDir=bin
; The online setup must not start with "BingLan-Setup-": released updaters pick that prefix.
#ifdef Online
OutputBaseFilename=BingLan-OnlineSetup-{#AppVersion}
#else
OutputBaseFilename=BingLan-Setup-{#AppVersion}
#endif
Compression=lzma2/ultra64
SolidCompression=yes
WizardStyle=modern
SetupIconFile=..\src\BingLan.App\Assets\Brand\BingLan.ico
UninstallDisplayIcon={app}\BingLan.exe
; Tells Explorer to refresh its icon cache, so a new app icon shows after an update.
ChangesAssociations=yes
UninstallDisplayName=冰蓝桌面
CreateUninstallRegKey=ArePackageFilesVerified
CloseApplications=no
RestartApplications=no
; Prevents per-user Setup from passing RedirectionGuard to BingLan and blocking NTFS junctions in launched apps.
#if Ver >= EncodeVer(6,7,0)
RedirectionGuard=no
#endif

[Languages]
Name: "zh"; MessagesFile: "compiler:Languages\ChineseSimplified.isl"

[Messages]
SelectDirBrowseLabel=建议使用默认位置。选择其他文件夹时，请确认当前用户可以写入。
ErrorCreatingDir=无法创建目录“%1”。请检查写入权限，或使用默认安装位置。
ErrorCreatingTemp=无法在目标目录创建文件。请检查写入权限和剩余空间。

[Tasks]
Name: "startup"; Description: "登录 Windows 时启动冰蓝桌面"
Name: "desktopicon"; Description: "创建桌面快捷方式"; Flags: unchecked

[Files]
Source: "{#PublishDir}\*"; DestDir: "{app}"; Flags: ignoreversion recursesubdirs
; Licences of the open fonts built into the app (SIL Open Font License 1.1).
Source: "..\src\BingLan.App\Assets\Fonts\LICENSE-*.txt"; DestDir: "{app}\字体许可"; Flags: ignoreversion
; The last payload entry verifies the files before Setup creates shortcuts or registers the new version.
Source: "..\docs\USER-GUIDE.md"; DestDir: "{app}"; DestName: "使用说明.md"; Flags: ignoreversion; AfterInstall: VerifyInstalledFiles

[Icons]
Name: "{autoprograms}\冰蓝桌面"; Filename: "{app}\BingLan.exe"; Check: ArePackageFilesVerified
Name: "{autoprograms}\冰蓝桌面使用说明"; Filename: "{app}\使用说明.md"; Check: ArePackageFilesVerified
Name: "{autoprograms}\卸载冰蓝桌面"; Filename: "{uninstallexe}"; Check: ArePackageFilesVerified
Name: "{autodesktop}\冰蓝桌面"; Filename: "{app}\BingLan.exe"; Tasks: desktopicon; Check: ArePackageFilesVerified

[Registry]
; The app's single startup entry; the app can switch it off. Uninstall removes it in
; CurUninstallStepChanged, only while it still starts this installation.
Root: HKCU; Subkey: "Software\Microsoft\Windows\CurrentVersion\Run"; ValueType: string; \
    ValueName: "BingLan"; ValueData: """{app}\BingLan.exe"" --startup"; Tasks: startup; Check: KeepsStartupChoice; Flags: noerror

[Run]
Filename: "{app}\BingLan.exe"; Description: "启动冰蓝桌面"; Flags: nowait postinstall skipifsilent; Check: IsVerifiedInstallation

[Code]
const
  RunKey = 'Software\Microsoft\Windows\CurrentVersion\Run';
  FileAttributeReparsePoint = $400;

var
  RestoreFailed: Boolean;
  IsUpdate: Boolean;
  UpdateBackupDir: String;
  FailedUninstallerName: String;
  PackageFiles: TArrayOfString;
  BundledRuntimeFiles: TArrayOfString;
  PrepareFailure: String;
  PackageFilesVerified: Boolean;
  InstallStarted: Boolean;
  InstallSucceeded: Boolean;
  UpdateStartupFailed: Boolean;
  UpdateSaveFailed: Boolean;
  InstallPreparationChangedFiles: Boolean;
  UpdateAttempted: Boolean;

function CreateEvent(SecurityAttributes: THandle; ManualReset, InitialState: Boolean; Name: String): THandle;
  external 'CreateEventW@kernel32.dll stdcall';
function WaitForSingleObject(Handle: THandle; Milliseconds: LongWord): LongWord;
  external 'WaitForSingleObject@kernel32.dll stdcall';
function CloseHandle(Handle: THandle): Boolean;
  external 'CloseHandle@kernel32.dll stdcall';

procedure WriteUpdateStatus(const Status: String);
var
  DataDir: String;
begin
  if ExpandConstant('{param:UPDATE|0}') <> '1' then exit;
  DataDir := ExpandConstant('{localappdata}\BingLanWidgets');
  if ForceDirectories(DataDir) then
    SaveStringToFile(DataDir + '\update-status.log', Status, False);
  Log('Update outcome: ' + Status);
end;

// Text as a single-quoted PowerShell string.
function PowerShellLiteral(const Value: String): String;
begin
  Result := Value;
  StringChangeEx(Result, '''', '''''', True);
  Result := '''' + Result + '''';
end;

function RunPowerShell(const Script: String): Boolean;
var
  ResultCode: Integer;
begin
  Result := Exec(
    ExpandConstant('{sys}\WindowsPowerShell\v1.0\powershell.exe'),
    '-NoProfile -NonInteractive -Command "' + Script + '"',
    '', SW_HIDE, ewWaitUntilTerminated, ResultCode) and (ResultCode = 0);
end;

function IsVerifiedInstallation(): Boolean;
begin
  Result := InstallSucceeded and (ExpandConstant('{param:UPDATE|0}') <> '1');
end;

function ArePackageFilesVerified(): Boolean;
begin
  Result := PackageFilesVerified;
end;

// FillPackageFiles is generated by build.ps1: one "hash  relative name" line per file.
#include "obj\package-manifest.iss"

// Compare characters one by one: Pos converts to the system code page first, where a
// Chinese file name becomes question marks on other locales.
function HasForbiddenCharacter(const Name: String): Boolean;
var
  I: Integer;
begin
  Result := False;
  for I := 1 to Length(Name) do
    if (Name[I] = ':') or (Name[I] = '/') or (Name[I] = '*') or (Name[I] = '?') then
      Result := True;
end;

procedure LoadPackageManifest();
var
  Entry, RelativeName, Segments: String;
  I: Integer;
begin
  FillPackageFiles();
  if GetArrayLength(PackageFiles) = 0 then
    RaiseException('The packaged file list is empty.');
  for I := 0 to GetArrayLength(PackageFiles) - 1 do
  begin
    Entry := PackageFiles[I];
    RelativeName := Copy(Entry, 67, Length(Entry));
    Segments := '\' + RelativeName + '\';
    if (Copy(Entry, 65, 2) <> '  ') or (Pos('\\', Segments) <> 0) or
      (Pos('\..\', Segments) <> 0) or (Pos('\.\', Segments) <> 0) or
      HasForbiddenCharacter(RelativeName) then
      RaiseException('Invalid packaged file hash entry: ' + Entry);
  end;
end;

procedure VerifyInstalledFile(const Name, Digest: String);
var
  Path: String;
begin
  Path := ExpandConstant('{app}\') + Name;
  if not FileExists(Path) then
    RaiseException('Missing installed file: ' + Name);
  if CompareText(GetSHA256OfFile(Path), Digest) <> 0 then
    RaiseException('Installed file hash mismatch: ' + Name);
end;

function RestoreFullHide(const AppDir: String): Boolean;
var
  GuardPath: String;
  ExePath: String;
  JournalPath: String;
  ResultCode: Integer;
begin
  GuardPath := AddBackslash(AppDir) + 'BingLan.TaskbarGuard.exe';
  ExePath := AddBackslash(AppDir) + 'BingLan.exe';
  JournalPath := ExpandConstant('{localappdata}\BingLanWidgets\taskbar-full-hide-recovery.json');
  if FileExists(JournalPath) and FileExists(GuardPath) then
    Exec(GuardPath, '--restore-taskbar', AppDir, SW_HIDE, ewWaitUntilTerminated, ResultCode);
  if FileExists(JournalPath) and FileExists(ExePath) then
    Exec(ExePath, '--restore-taskbar', AppDir, SW_HIDE, ewWaitUntilTerminated, ResultCode);
  Result := not FileExists(JournalPath);
  if not Result then exit;

  // Recovery signals the watcher after verifying the taskbar. Let it release the old files.
  Result := RunPowerShell(
    '$p = ' + PowerShellLiteral(GuardPath) + '; ' +
    'foreach ($g in @(Get-Process -Name BingLan.TaskbarGuard -ErrorAction SilentlyContinue | ' +
    'Where-Object { $_.Path -eq $p })) { ' +
    'try { if (-not $g.WaitForExit(5000)) { exit 1 } } catch { if (-not $g.HasExited) { exit 1 } } }; exit 0');
end;

procedure VerifyInstalledFiles();
var
  Entry: String;
  I: Integer;
begin
  try
    for I := 0 to GetArrayLength(PackageFiles) - 1 do
    begin
      Entry := PackageFiles[I];
      VerifyInstalledFile(Copy(Entry, 67, Length(Entry)), Copy(Entry, 1, 64));
    end;
    if not RestoreFullHide(ExpandConstant('{app}')) then
      RaiseException('未能确认 Windows 任务栏已恢复。');
    PackageFilesVerified := True;
  except
    Log(GetExceptionMessage);
  end;
end;

// Signals any running production BingLan instance via its documented exit event so it
// saves state, restores taskbar/desktop icons, and releases the single-instance mutex cleanly.
procedure SignalProductionExit();
begin
  RunPowerShell(
    '$ev = $null; ' +
    'if ([System.Threading.EventWaitHandle]::TryOpenExisting(''Local\BingLan.Desktop.Production.Exit'', [ref]$ev)) { ' +
    '  try { $null = $ev.Set() } finally { $ev.Dispose() } ' +
    '}');
end;

// Install and uninstall both respect a refused exit. An elevated helper may
// outlive its host briefly; an unreadable image path in this session is not proof of exit.
function WaitForInstallationExit(const ExePath: String): Boolean;
begin
  SignalProductionExit();
  Result := RunPowerShell(
    '$ErrorActionPreference = ''Stop''; ' +
    '$p = ' + PowerShellLiteral(ExePath) + '; ' +
    '$helperPath = Join-Path (Split-Path -Parent $p) ''BingLan.ElevatedWindowHelper.exe''; ' +
    '$sid = [System.Diagnostics.Process]::GetCurrentProcess().SessionId; ' +
    'for ($i = 0; $i -lt 60; $i++) { ' +
    '  $m = $null; ' +
    '  try { $held = [System.Threading.Mutex]::TryOpenExisting(''Local\BingLan.Desktop.Production'', [ref]$m) } ' +
    '  catch [System.UnauthorizedAccessException] { $held = $true } ' +
    '  if ($m) { $m.Dispose() } ' +
    '  $running = @(Get-Process -Name BingLan,BingLan.ElevatedWindowHelper -ErrorAction SilentlyContinue | Where-Object { ' +
    '    $image = $_.Path; ' +
    '    $image -eq $p -or $image -eq $helperPath -or (!$image -and $_.SessionId -eq $sid) ' +
    '  }); ' +
    '  if ((-not $held) -and ($running.Count -eq 0)) { exit 0 } ' +
    '  Start-Sleep -Milliseconds 250 ' +
    '}; exit 1');
end;

#include "PackageMaintenance.iss"

#ifdef Online
var
  RuntimeDownloadPage: TDownloadWizardPage;

// The Windows Desktop Runtime 10.x where the apphost looks for it: the registered x64
// install location, or Program Files\dotnet.
function HasDesktopRuntime(): Boolean;
var
  Location: String;
  FindRec: TFindRec;
begin
  if not RegQueryStringValue(HKLM64, 'SOFTWARE\dotnet\Setup\InstalledVersions\x64', 'InstallLocation', Location) then
    Location := ExpandConstant('{commonpf64}\dotnet');
  Result := FindFirst(AddBackslash(Location) + 'shared\Microsoft.WindowsDesktop.App\10.*', FindRec);
  if Result then
  begin
    Result := (FindRec.Attributes and FILE_ATTRIBUTE_DIRECTORY) <> 0;
    FindClose(FindRec);
  end;
end;

procedure InitializeWizard();
begin
  RuntimeDownloadPage := CreateDownloadPage('下载 .NET 桌面运行库',
    '正在从微软下载 .NET {#RuntimeVersion} 桌面运行库。', nil);
end;

// Downloads the pinned runtime, checks its SHA-256 and runs Microsoft's installer elevated.
// Never in silent mode: PrepareToInstall stops a silent online setup that lacks the runtime.
function NextButtonClick(CurPageID: Integer): Boolean;
var
  RuntimePath: String;
  ResultCode: Integer;
begin
  Result := True;
  // Silent setups call this too; there PrepareToInstall stops instead of asking.
  if WizardSilent() or (CurPageID <> wpReady) or HasDesktopRuntime() then exit;
  if MsgBox('冰蓝桌面需要微软 .NET 10 桌面运行库（约 55 MB）。安装程序将从微软下载并安装它，安装时 Windows 会请求管理员权限。' + #13#10#13#10 +
    '不想授予管理员权限，可以改用完整安装包 BingLan-Setup-{#AppVersion}.exe。' + #13#10#13#10 + '继续吗？',
    mbConfirmation, MB_YESNO) <> IDYES then
  begin
    Result := False;
    exit;
  end;
  RuntimeDownloadPage.Clear;
  RuntimeDownloadPage.Add('{#RuntimeUrl}', 'windowsdesktop-runtime-{#RuntimeVersion}-win-x64.exe', '{#RuntimeSha256}');
  RuntimeDownloadPage.Show;
  try
    try
      RuntimeDownloadPage.Download;
    except
      if not RuntimeDownloadPage.AbortedByUser then
        MsgBox('下载 .NET 桌面运行库失败：' + GetExceptionMessage + #13#10#13#10 +
          '请检查网络后重试，或改用完整安装包。', mbError, MB_OK);
      Result := False;
      exit;
    end;
  finally
    RuntimeDownloadPage.Hide;
  end;
  RuntimePath := ExpandConstant('{tmp}\windowsdesktop-runtime-{#RuntimeVersion}-win-x64.exe');
  if not ShellExec('runas', RuntimePath, '/install /passive /norestart', '', SW_SHOWNORMAL,
    ewWaitUntilTerminated, ResultCode) then
  begin
    MsgBox('没有获得管理员权限，.NET 桌面运行库未安装。可以改用完整安装包，它不需要管理员权限。', mbError, MB_OK);
    Result := False;
    exit;
  end;
  Log('Windows Desktop Runtime installer exit code: ' + IntToStr(ResultCode));
  if not HasDesktopRuntime() then
  begin
    MsgBox('.NET 桌面运行库没有装好（代码 ' + IntToStr(ResultCode) + '）。可以重试，或改用完整安装包。', mbError, MB_OK);
    Result := False;
  end;
end;
#endif

procedure RemoveBackupDir(const BackupDir: String);
begin
  if (BackupDir <> '') and DirExists(BackupDir) then
    RunPowerShell('Remove-Item -LiteralPath ' + PowerShellLiteral(BackupDir) + ' -Recurse -Force -ErrorAction SilentlyContinue');
end;

// The new process signals only after its coordinator and message loop have started.
// A timeout retains the binary backup. Data may already have migrated, so automatically
// putting older binaries over a launched new version would be unsafe.
function ReopenAndConfirmUpdate(): Boolean;
var
  EventName: String;
  ReadyEvent, SaveFailedEvent: THandle;
  ResultCode, I: Integer;
  Progress: TOutputProgressWizardPage;
begin
  Result := False;
  EventName := 'Local\BingLan.Update.Ready.' + GetSHA256OfString(ExpandConstant('{tmp}') + GetDateTimeString('yyyymmddhhnnsszzz', '-', ':'));
  ReadyEvent := CreateEvent(0, True, False, EventName);
  if ReadyEvent = 0 then
  begin
    Log('Could not create update startup event');
    exit;
  end;
  SaveFailedEvent := CreateEvent(0, True, False, EventName + '.SaveFailed');
  if SaveFailedEvent = 0 then
  begin
    CloseHandle(ReadyEvent);
    Log('Could not create update save result event');
    exit;
  end;
  try
    if not Exec(ExpandConstant('{app}\BingLan.exe'), '--wait-for-previous --update-ready-event=' + EventName,
      ExpandConstant('{app}'), SW_SHOWNORMAL, ewNoWait, ResultCode) then
    begin
      Log('Could not reopen BingLan: ' + SysErrorMessage(ResultCode));
      exit;
    end;
    Progress := CreateOutputProgressPage('正在启动冰蓝桌面', '正在等待新版确认启动，最长约一分钟。');
    Progress.Show();
    try
      for I := 1 to 600 do
      begin
        if WaitForSingleObject(SaveFailedEvent, 0) = 0 then
        begin
          UpdateSaveFailed := True;
          Log('BingLan started but could not save its initial state');
          exit;
        end;
        if WaitForSingleObject(ReadyEvent, 100) = 0 then
        begin
          Result := True;
          exit;
        end;
        Progress.SetProgress(I, 600);
      end;
    finally
      Progress.Hide();
    end;
    Log('BingLan startup confirmation timed out after 60 seconds');
  finally
    CloseHandle(SaveFailedEvent);
    CloseHandle(ReadyEvent);
  end;
end;

// Preserve the existing installation before stopping it or overwriting any files.
function PrepareToInstall(var NeedsRestart: Boolean): String;
var
  AppDir: String;
  ExePath: String;
  BackupDir: String;
  ResultCode: Integer;
begin
  // A failed preparation can be retried from the wizard. Keep the only rollback
  // snapshot and the list of saved files intact until DeinitializeSetup.
  if UpdateBackupDir <> '' then
  begin
    Result := '请先关闭安装程序，等待旧版恢复后再重新安装。';
    exit;
  end;
  Result := '';
  PackageFilesVerified := False;
  InstallStarted := False;
  InstallSucceeded := False;
  UpdateStartupFailed := False;
  UpdateSaveFailed := False;
  InstallPreparationChangedFiles := False;
  UpdateAttempted := ExpandConstant('{param:UPDATE|0}') = '1';
  PrepareFailure := '';
  UpdateBackupDir := '';
  FailedUninstallerName := '';
  WriteUpdateStatus('started');
#ifdef Online
  if not HasDesktopRuntime() then
  begin
    Result := '冰蓝桌面需要微软 .NET 10 桌面运行库。请改用完整安装包 BingLan-Setup-{#AppVersion}.exe。';
    exit;
  end;
#endif
  try
    LoadPackageManifest();
  except
    Log(GetExceptionMessage);
    Result := '无法读取安装包的文件校验清单。';
    exit;
  end;
  AppDir := ExpandConstant('{app}');
  ExePath := ExpandConstant('{app}\BingLan.exe');
  IsUpdate := FileExists(ExePath);
  try
    Result := CheckInstallTargets(AppDir);
  except
    Log(GetExceptionMessage);
    Result := '无法检查已有文件，程序文件尚未替换。请检查文件权限后重试。';
  end;
  if Result <> '' then
  begin
    PrepareFailure := Result;
    exit;
  end;
  if IsUpdate then
  begin
    // Setup cleans {tmp} on exit, so a backup needed after a failed restore lives outside it.
    BackupDir := ExpandConstant('{localappdata}\BingLan-Rollback-') + ExtractFileName(ExpandConstant('{tmp}'));
    if DirExists(BackupDir) or FileExists(BackupDir) then
    begin
      Result := '旧版本备份位置已被占用，安装已停止。';
      exit;
    end;
    if not CreateDir(BackupDir) then
    begin
      Result := '无法创建旧版本备份目录，安装已停止。';
      exit;
    end;
    if not BackupInstalledApp(AppDir, BackupDir) then
    begin
      RemoveBackupDir(BackupDir);
      Result := '无法备份旧版本，安装已停止。';
      exit;
    end;
    UpdateBackupDir := BackupDir;
  end;
  if not WaitForInstallationExit(ExePath) then
  begin
    Result := '冰蓝桌面或其助手仍在运行，程序文件尚未替换。请先保存修改并退出冰蓝，再重试安装。';
    PrepareFailure := Result;
    RemoveBackupDir(UpdateBackupDir);
    UpdateBackupDir := '';
    exit;
  end;
  if IsUpdate then
  begin
    Exec(ExePath, '--restore-taskbar', '', SW_HIDE, ewWaitUntilTerminated, ResultCode);
    if not RestoreFullHide(AppDir) then
    begin
      Result := '未能确认 Windows 任务栏已恢复，安装已停止。';
      PrepareFailure := Result;
      exit;
    end;
    try
      InstallPreparationChangedFiles := True;
      if not RetireVerifiedRuntime(AppDir, UpdateBackupDir) then
        Result := '无法安全移除旧运行库，安装已停止。';
    except
      Log(GetExceptionMessage);
      Result := '无法核对旧运行库，安装已停止。';
    end;
  end;
end;

procedure CurStepChanged(CurStep: TSetupStep);
var
  UninstallerPath, BackupHint: String;
begin
  if CurStep = ssInstall then InstallStarted := True;
  if CurStep <> ssPostInstall then exit;
  if not PackageFilesVerified then
  begin
    WriteUpdateStatus('files-invalid');
    // Inno can allocate a new uninstaller slot when updating a portable copy.
    UninstallerPath := ExpandConstant('{uninstallexe}');
    if CompareText(ExtractFileDir(UninstallerPath), ExpandConstant('{app}')) = 0 then
      FailedUninstallerName := ExtractFileName(UninstallerPath);
    exit;
  end;
  InstallSucceeded := True;
  // An exception in ssPostInstall must not turn an unconfirmed launch into a successful update.
  UpdateStartupFailed := UpdateAttempted;
  WriteUpdateStatus('files-verified');
  if UpdateAttempted then
  begin
    try
      UpdateStartupFailed := not ReopenAndConfirmUpdate();
    except
      Log('Update startup check failed: ' + GetExceptionMessage);
    end;
    if UpdateStartupFailed then
    begin
      if UpdateSaveFailed then WriteUpdateStatus('startup-save-failed')
      else WriteUpdateStatus('startup-unconfirmed');
      BackupHint := '';
      if UpdateBackupDir <> '' then
      begin
        Log('Previous program backup retained at: ' + UpdateBackupDir);
        BackupHint := '旧版本程序备份' + #13#10 + UpdateBackupDir + #13#10#13#10;
      end;
      // Show this failure even when update installations suppress routine installer messages.
      if UpdateSaveFailed then
      begin
        MsgBox('新版本已启动，但个人内容和设置尚未保存。请保留当前冰蓝窗口，并在保存成功后再退出。' + #13#10#13#10 +
          '旧版本程序备份已保留。请勿直接用旧版本覆盖已迁移的数据。' + #13#10#13#10 + BackupHint, mbError, MB_OK);
        exit;
      end;
      MsgBox('新版本文件已安装，但未能确认冰蓝桌面启动完成。' + #13#10#13#10 +
        '请从开始菜单重新打开冰蓝桌面。仍无法打开时，可从 binglan.win 下载完整安装包覆盖安装。个人数据保留。' + #13#10#13#10 +
        BackupHint +
        '诊断日志位于 %LOCALAPPDATA%\BingLanWidgets 的 update-install-*.log、startup.log 和 crash.log。',
        mbError, MB_OK);
      exit;
    end;
    WriteUpdateStatus('startup-confirmed');
  end;
  RemoveBackupDir(UpdateBackupDir);
  UpdateBackupDir := '';
end;

procedure CurPageChanged(CurPageID: Integer);
var
  StartupCommand: String;
begin
  if CurPageID <> wpFinished then exit;
  if PackageFilesVerified then
  begin
    if not IsUpdate and WizardIsTaskSelected('startup') and
       (not RegQueryStringValue(HKCU, RunKey, 'BingLan', StartupCommand) or
        (CompareText(StartupCommand, ExpandConstant('"{app}\BingLan.exe" --startup')) <> 0)) then
      WizardForm.FinishedLabel.Caption :=
        '冰蓝桌面已安装。未能确认开机启动设置，可在「通用设置 → 常规」中重试。';
    exit;
  end;
  WizardForm.FinishedHeadingLabel.Caption := '安装未完成';
  if IsUpdate then
    WizardForm.FinishedLabel.Caption := '程序文件校验失败。关闭安装程序后将恢复原版本。'
  else
    WizardForm.FinishedLabel.Caption := '程序文件校验失败。请重新运行安装程序。';
end;

function GetCustomSetupExitCode(): Integer;
begin
  if UpdateStartupFailed then Result := 11
  else if PackageFilesVerified then Result := 0 else Result := 10;
end;

// In-app updates use /SILENT /SUPPRESSMSGBOXES. Only /VERYSILENT is unattended.
function IsUnattendedUpdate(): Boolean;
var
  I: Integer;
begin
  Result := True;
  for I := 1 to ParamCount do
    if CompareText(ParamStr(I), '/VERYSILENT') = 0 then exit;
  Result := False;
end;

procedure DeinitializeSetup();
var
  AppDir, ExePath: String;
  ResultCode: Integer;
  RestoreError: String;
  Restored: Boolean;
begin
  if (not InstallStarted) and (not InstallPreparationChangedFiles) then
  begin
    if UpdateAttempted then
    begin
      WriteUpdateStatus('prepare-failed');
      if PrepareFailure = '' then PrepareFailure := '更新准备未完成，程序文件尚未替换。';
      if not IsUnattendedUpdate() then
      begin
        // A retained backup at this point means the old instance has already exited.
        ExePath := ExpandConstant('{app}\BingLan.exe');
        if (UpdateBackupDir <> '') and FileExists(ExePath) and
           Exec(ExePath, '', '', SW_SHOWNORMAL, ewNoWait, ResultCode) then
          MsgBox(PrepareFailure + #13#10 + '已请求重新打开原版本。', mbError, MB_OK)
        else
          MsgBox(PrepareFailure + #13#10 + '如冰蓝桌面已退出，请从开始菜单重新打开。', mbError, MB_OK);
      end;
    end;
    RemoveBackupDir(UpdateBackupDir);
    UpdateBackupDir := '';
    exit;
  end;
  if IsUpdate and (not InstallSucceeded) and (UpdateBackupDir <> '') and DirExists(UpdateBackupDir) then
  begin
    AppDir := ExpandConstant('{app}');
    Restored := RestoreBackupApp(UpdateBackupDir, AppDir);
    if Restored and InstallStarted then Restored := RemoveInstallAdditions(UpdateBackupDir, AppDir);
    if not Restored then
    begin
      WriteUpdateStatus('rollback-failed');
      RestoreError := '无法完整恢复旧版本。旧版本备份位置' + #13#10 + UpdateBackupDir;
      Log(RestoreError);
      if UpdateAttempted then MsgBox(RestoreError, mbError, MB_OK)
      else SuppressibleMsgBox(RestoreError, mbError, MB_OK, IDOK);
      exit;
    end;
    WriteUpdateStatus('rollback-restored');
    RemoveBackupDir(UpdateBackupDir);
    UpdateBackupDir := '';
    ExePath := ExpandConstant('{app}\BingLan.exe');
    if (ExpandConstant('{param:UPDATE|0}') = '1') and FileExists(ExePath) then
    begin
      Exec(ExePath, '', '', SW_SHOWNORMAL, ewNoWait, ResultCode);
    end;
  end;
end;

// An update keeps the startup choice made in the app: the entry is written again only
// while it is still there.
function KeepsStartupChoice(): Boolean;
begin
  Result := PackageFilesVerified and ((not IsUpdate) or RegValueExists(HKCU, RunKey, 'BingLan'));
end;

// Personal data is only removed on an explicit "Yes" (the default is "No"), and it goes
// to the Recycle Bin so an accidental answer can be undone.
function MoveToRecycleBin(const Path: String): Boolean;
begin
  Result := RunPowerShell(
    'Add-Type -AssemblyName Microsoft.VisualBasic; ' +
    '[Microsoft.VisualBasic.FileIO.FileSystem]::DeleteDirectory(' + PowerShellLiteral(Path) + ', ' +
    '''OnlyErrorDialogs'', ''SendToRecycleBin'')');
end;

function InitializeUninstall(): Boolean;
var
  AppDir: String;
  ExePath: String;
begin
  AppDir := ExpandConstant('{app}');
  ExePath := AddBackslash(AppDir) + 'BingLan.exe';
  Result := WaitForInstallationExit(ExePath);
  if not Result then
  begin
    Log('BingLan or its helper is still running. Uninstall cancelled.');
    if not UninstallSilent then
      MsgBox('冰蓝桌面或其助手仍在运行，卸载已停止。请先保存修改并退出冰蓝，再重试卸载。', mbError, MB_OK);
    exit;
  end;
  Result := RestoreFullHide(AppDir);
  if not Result then
  begin
    Log('Windows taskbar recovery could not be verified.');
    if not UninstallSilent then
      MsgBox('未能确认 Windows 任务栏已恢复，卸载已停止。可重启 Windows 资源管理器后重试。', mbError, MB_OK);
  end;
end;

procedure CurUninstallStepChanged(CurUninstallStep: TUninstallStep);
var
  DataDir: String;
  ExePath: String;
  StartupCommand: String;
  ResultCode: Integer;
begin
  if CurUninstallStep = usUninstall then
  begin
    ExePath := ExpandConstant('{app}\BingLan.exe');
    // Undo any taskbar or desktop icon change the app or a crashed run left behind.
    // A failed restore keeps its record, but the app is being removed, so say how to
    // put things back by hand.
    RestoreFailed := not Exec(ExePath, '--restore-taskbar', '', SW_HIDE, ewWaitUntilTerminated, ResultCode)
      or (ResultCode <> 0);
    if RestoreFailed and not UninstallSilent then
      MsgBox('没有能自动恢复任务栏或桌面图标。' #13#10 #13#10 +
             '任务栏：在 Windows 设置 > 个性化 > 任务栏中调整。' #13#10 +
             '桌面图标：在桌面右键菜单“查看”中勾选“显示桌面图标”。' #13#10 #13#10 +
             '个人数据会保留，其中的恢复记录可在重新安装后自动恢复。',
             mbError, MB_OK);

    // The app can add its startup entry itself, so the entry is removed whether or not
    // the installer created it, as long as it starts exactly this installation.
    if RegQueryStringValue(HKCU, RunKey, 'BingLan', StartupCommand) then
    begin
      StringChangeEx(StartupCommand, '"', '', True);
      if (CompareText(Trim(StartupCommand), ExePath) = 0)
         or (CompareText(Trim(StartupCommand), ExePath + ' --startup') = 0) then
        RegDeleteValue(HKCU, RunKey, 'BingLan');
    end;
  end;

  // After a failed restore the data folder holds the only record of what to undo, so
  // it is kept without asking.
  if (CurUninstallStep = usPostUninstall) and not UninstallSilent and not RestoreFailed then
  begin
    DataDir := ExpandConstant('{localappdata}\BingLanWidgets');
    if DirExists(DataDir) and
       (MsgBox('是否同时删除冰蓝桌面的个人数据？' #13#10 #13#10 +
               '包括桌面组件、待办、便签、文件映射、设置和备份，位于：' #13#10 + DataDir + #13#10 #13#10 +
               '选择“是”会把这些数据移到回收站；选择“否”会保留，重新安装后继续使用。',
               mbConfirmation, MB_YESNO or MB_DEFBUTTON2) = IDYES) and
       not MoveToRecycleBin(DataDir) then
      MsgBox('没有能把个人数据移到回收站，数据仍保留在：' #13#10 + DataDir, mbError, MB_OK);
  end;
end;
