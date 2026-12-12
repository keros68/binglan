; Per-user setup for 冰蓝桌面. Built by installer\build.ps1, which publishes the app into
; installer\obj\publish and passes the version with /DAppVersion=x.y.z.

#ifndef AppVersion
  #define AppVersion "1.3.0"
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
    ValueName: "BingLan"; ValueData: """{app}\BingLan.exe"" --startup"; Tasks: startup; Check: KeepsStartupChoice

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

// Stops only the copy of the app installed here, not other programs with the same name.
// Signals graceful exit first, waits briefly, then forces and waits out WER on this exact path.
procedure StopInstalledApp(const ExePath: String; WaitGraceful: Boolean);
var
  GraceLoops: Integer;
begin
  if WaitGraceful then GraceLoops := 24 else GraceLoops := 16;
  SignalProductionExit();
  RunPowerShell(
    '$p = ' + PowerShellLiteral(ExePath) + '; ' +
    '$helperPath = Join-Path (Split-Path -Parent $p) ''BingLan.ElevatedWindowHelper.exe''; ' +
    '$graceLoops = ' + IntToStr(GraceLoops) + '; ' +
    'for ($i = 0; $i -lt $graceLoops; $i++) { ' +
    '  $r = @(Get-Process -Name BingLan -ErrorAction SilentlyContinue | Where-Object { $_.Path -eq $p }); ' +
    '  if ($r.Count -eq 0) { break } ' +
    '  Start-Sleep -Milliseconds 250 ' +
    '} ' +
    'for ($i = 0; $i -lt 48; $i++) { ' +
    '  $r = @(Get-Process -Name BingLan -ErrorAction SilentlyContinue | Where-Object { $_.Path -eq $p }); ' +
    '  if ($r.Count -eq 0) { break } ' +
    '  $r | Stop-Process -Force -ErrorAction SilentlyContinue; ' +
    '  Start-Sleep -Milliseconds 250 ' +
    '} ' +
    '$sid = [System.Diagnostics.Process]::GetCurrentProcess().SessionId; ' +
    'Add-Type -Namespace BingLanSetup -Name ProcQuery -MemberDefinition ''' +
    '[System.Runtime.InteropServices.DllImport("kernel32.dll", SetLastError=true)] public static extern System.IntPtr OpenProcess(uint access, bool inherit, int pid); ' +
    '[System.Runtime.InteropServices.DllImport("kernel32.dll", CharSet=System.Runtime.InteropServices.CharSet.Unicode, SetLastError=true)] public static extern bool QueryFullProcessImageNameW(System.IntPtr h, uint flags, System.Text.StringBuilder buf, ref uint size); ' +
    '[System.Runtime.InteropServices.DllImport("kernel32.dll", SetLastError=true)] public static extern bool CloseHandle(System.IntPtr h);''; ' +
    'function Get-ProcImagePath([int]$pid) { ' +
    '  $h = [BingLanSetup.ProcQuery]::OpenProcess(0x1000, $false, $pid); ' +
    '  if ($h -eq [System.IntPtr]::Zero) { return $null } ' +
    '  try { $sb = New-Object System.Text.StringBuilder 1024; [uint32]$sz = $sb.Capacity; ' +
    '    if ([BingLanSetup.ProcQuery]::QueryFullProcessImageNameW($h, 0, $sb, [ref]$sz)) { return $sb.ToString() } return $null ' +
    '  } finally { [void][BingLanSetup.ProcQuery]::CloseHandle($h) } ' +
    '}; ' +
    'for ($i = 0; $i -lt 20; $i++) { ' +
    '  $h = @(Get-Process -Name BingLan.ElevatedWindowHelper -ErrorAction SilentlyContinue | Where-Object { ' +
    '    if ($_.SessionId -ne $sid) { return $false } ' +
    '    $img = Get-ProcImagePath $_.Id; ' +
    '    return ([string]::IsNullOrEmpty($img) -or $img -ieq $helperPath) ' +
    '  }); ' +
    '  if ($h.Count -eq 0) { exit 0 } ' +
    '  Start-Sleep -Milliseconds 250 ' +
    '}; ' +
    'exit 1');
end;

// Stops another production BingLan copy running under the current user from a different path
// only if it still holds the production single-instance mutex after the graceful exit signal.
// Interactive QA / test copies use a separate mutex and are never terminated.
procedure StopOtherCopies(const ExePath: String);
begin
  SignalProductionExit();
  RunPowerShell(
    '$p = ' + PowerShellLiteral(ExePath) + '; ' +
    '$held = $false; ' +
    'for ($i = 0; $i -lt 20; $i++) { ' +
    '  $m = $null; ' +
    '  if (-not [System.Threading.Mutex]::TryOpenExisting(''Local\BingLan.Desktop.Production'', [ref]$m)) { exit 0 } ' +
    '  $m.Dispose(); $held = $true; Start-Sleep -Milliseconds 250 ' +
    '} ' +
    'if (-not $held) { exit 0 } ' +
    '$sid = [System.Diagnostics.Process]::GetCurrentProcess().SessionId; ' +
    '$me = [System.Security.Principal.WindowsIdentity]::GetCurrent().User.Value; ' +
    '$others = @(Get-Process -Name BingLan -ErrorAction SilentlyContinue | ' +
    '  Where-Object { $_.SessionId -eq $sid -and $_.Path -ne $p }); ' +
    'foreach ($proc in $others) { ' +
    '  $w = Get-CimInstance Win32_Process -Filter (''ProcessId = '' + $proc.Id) -ErrorAction SilentlyContinue; ' +
    '  if (-not $w) { continue } ' +
    '  $cmd = [string]$w.CommandLine; ' +
    '  if ($cmd -match ''--interactive-qa'' -or ([string]$proc.Path) -match ''\\tests\\'') { continue } ' +
    '  $o = Invoke-CimMethod -InputObject $w -MethodName GetOwnerSid -ErrorAction SilentlyContinue; ' +
    '  if (-not $o -or $o.Sid -ne $me) { continue } ' +
    '  try { $null = $proc.CloseMainWindow(); if ($proc.WaitForExit(3000)) { continue } } catch {} ' +
    '  Stop-Process -Id $proc.Id -Force -ErrorAction SilentlyContinue; ' +
    '  try { $null = $proc.WaitForExit(12000) } catch {} ' +
    '}');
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
  ReadyEvent: THandle;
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
    StopInstalledApp(ExePath, ExpandConstant('{param:UPDATE|0}') = '1');
  end;
  StopOtherCopies(ExePath);
  if IsUpdate then
  begin
    Exec(ExePath, '--restore-taskbar', '', SW_HIDE, ewWaitUntilTerminated, ResultCode);
    if not RestoreFullHide(AppDir) then
    begin
      Result := '未能确认 Windows 任务栏已恢复，安装已停止。';
      exit;
    end;
    try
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
      WriteUpdateStatus('startup-unconfirmed');
      BackupHint := '';
      if UpdateBackupDir <> '' then
      begin
        Log('Previous program backup retained at: ' + UpdateBackupDir);
        BackupHint := '旧版本程序备份' + #13#10 + UpdateBackupDir + #13#10#13#10;
      end;
      // Show this failure even when update installations suppress routine installer messages.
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
begin
  if (CurPageID <> wpFinished) or PackageFilesVerified then exit;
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

procedure DeinitializeSetup();
var
  AppDir, ExePath: String;
  ResultCode: Integer;
  RestoreError: String;
  Restored: Boolean;
begin
  if UpdateAttempted and (not InstallStarted) and (UpdateBackupDir = '') then
  begin
    WriteUpdateStatus('prepare-failed');
    if PrepareFailure = '' then PrepareFailure := '更新准备未完成，程序文件尚未替换。';
    MsgBox(PrepareFailure + #13#10 + '请从开始菜单重新打开冰蓝桌面，或从 binglan.win 下载完整安装包。', mbError, MB_OK);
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
  StopInstalledApp(ExePath, False);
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
