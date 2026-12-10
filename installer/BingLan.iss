; Per-user setup for 冰蓝桌面. Built by installer\build.ps1, which publishes the app into
; installer\obj\publish and passes the version with /DAppVersion=x.y.z.

#ifndef AppVersion
  #define AppVersion "1.1.0"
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

[InstallDelete]
; SHA-256 of obsolete runtime files from the v0.2.63 and v0.2.64 portable packages.
; InstallDelete runs before [Files], so a dependency included again will be installed.
Type: files; Name: "{app}\Microsoft.VisualBasic.Forms.dll"; Check: IsObsoleteRuntimeFile('Microsoft.VisualBasic.Forms.dll', '640f7fc1fcd098e04f3f8d03668039719cfe799d2a12eda7a9c6a2e9bc1e2acf', '9ec2b355dc54744ad583b95301e7b98e16a7398fd73a91e09da141cd4338f235')
Type: files; Name: "{app}\Microsoft.Windows.SDK.NET.dll"; Check: IsObsoleteRuntimeFile('Microsoft.Windows.SDK.NET.dll', '0ec371d93798852e36461c8adddbeadce0f963a04752f0b64e54fe19c1c834a7', '')
Type: files; Name: "{app}\System.Design.dll"; Check: IsObsoleteRuntimeFile('System.Design.dll', '50250d023c53b39520dff62d7263e70cd432e2a2355b8b16320ced2dcf0fcd08', '38e1692b3a318305e414e1a90ddfc50c31f7e94b2f359507e95c8ee2ff865f31')
Type: files; Name: "{app}\System.Drawing.Design.dll"; Check: IsObsoleteRuntimeFile('System.Drawing.Design.dll', 'c2a5c1f2d68683bf2b2d5207f07cd73cc90bc8ea26d82691d8633fb6b10b1d9a', '2ea6eef09fef23d0ba0704c21b5a76c342006e4fb9cea9bdc948cc7927eb61af')
Type: files; Name: "{app}\System.Windows.Forms.Design.Editors.dll"; Check: IsObsoleteRuntimeFile('System.Windows.Forms.Design.Editors.dll', 'c2ae228226d9d83601722c8801260a3907f52d4176b87e40470677ec61ef0758', 'c6ce67b9a2e53c1abdd6791209e83be2ed72e34d52643ec55f96b23f6abb756f')
Type: files; Name: "{app}\System.Windows.Forms.Design.dll"; Check: IsObsoleteRuntimeFile('System.Windows.Forms.Design.dll', '4b96cf16ea44e11627be57f7ebd5580e7553547d83eb5dc61121ff0d84eff4b3', 'f15d79f9c205a8189a38c753caa5a2c556bf601099d889d96df4b6c9bc86d1ae')
Type: files; Name: "{app}\System.Windows.Forms.Primitives.dll"; Check: IsObsoleteRuntimeFile('System.Windows.Forms.Primitives.dll', '1ce7325bd95c3998fb34b158bd99c3b2105ec6627e4e878f2089c8b77e23cc96', 'dac7659c0440b15657f3500f17b7c54d97e7e40e43dd8563904090d43a93e947')
Type: files; Name: "{app}\System.Windows.Forms.dll"; Check: IsObsoleteRuntimeFile('System.Windows.Forms.dll', 'a178f2f0de086c30e743ce32b8bfbb150e802e1bab235ff14525b4a6e2227df9', 'e64a7d4cc4988dc78f8231c8b2a2a501d3464f70e461fc72253207b194b3901d')
Type: files; Name: "{app}\WinRT.Runtime.dll"; Check: IsObsoleteRuntimeFile('WinRT.Runtime.dll', 'bcf3a14e8712a90837fc5c0d8c8a24696af2bd7f74e9767597ec81ededfb23db', '')
Type: files; Name: "{app}\WindowsFormsIntegration.dll"; Check: IsObsoleteRuntimeFile('WindowsFormsIntegration.dll', '994cb84f5f46df57be5ea9ed3de1c6b703212b9985a28440806fc131c7d0119f', 'd2d133c35fe183f6924d8502d73ab3ee4d341a99d0b44dbfbb6af71af7b132d1')
Type: files; Name: "{app}\mscordaccore_amd64_amd64_10.0.1126.37416.dll"; Check: IsObsoleteRuntimeFile('mscordaccore_amd64_amd64_10.0.1126.37416.dll', 'c1b92da5356bb36f4ab55aa54b2d25a8a27518cf7a456eb4957ddfe94e2d428c', '')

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
  PackageFilesVerified: Boolean;
  InstallStarted: Boolean;
  InstallSucceeded: Boolean;

function IsObsoleteRuntimeFile(const Name, FirstHash, SecondHash: String): Boolean;
var
  Path, Digest: String;
begin
  Result := False;
  if not IsUpdate or (UpdateBackupDir = '') then exit;
  Path := ExpandConstant('{app}\') + Name;
  if not FileExists(Path) then exit;
  try
    Digest := GetSHA256OfFile(Path);
    Result := (CompareText(Digest, FirstHash) = 0) or
      ((SecondHash <> '') and (CompareText(Digest, SecondHash) = 0));
  except
    Log('Skipped unreadable runtime file: ' + Name);
  end;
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

// Keeps a full rollback snapshot of the existing installation before overwrite so an aborted
// or partially failed update never leaves the user with a missing BingLan.exe.
function BackupInstalledApp(const AppDir, BackupDir: String): Boolean;
begin
  Result := RunPowerShell(
    '$src = ' + PowerShellLiteral(AppDir) + '; ' +
    '$dst = ' + PowerShellLiteral(BackupDir) + '; ' +
    'Copy-Item -LiteralPath $src -Destination $dst -Recurse -Force -ErrorAction Stop; ' +
    'if (-not (Test-Path -LiteralPath (Join-Path $dst ''BingLan.exe''))) { exit 1 }');
end;

function RestoreBackupApp(const BackupDir, AppDir: String): Boolean;
begin
  Result := RunPowerShell(
    '$ErrorActionPreference = ''Stop''; ' +
    '$src = ' + PowerShellLiteral(BackupDir) + '; ' +
    '$dst = ' + PowerShellLiteral(AppDir) + '; ' +
    'if (-not (Test-Path -LiteralPath (Join-Path $src ''BingLan.exe''))) { exit 1 } ' +
    'New-Item -ItemType Directory -Path $dst -Force | Out-Null; ' +
    'Get-ChildItem -LiteralPath $src -Force | ForEach-Object { ' +
    '  Copy-Item -LiteralPath $_.FullName -Destination $dst -Recurse -Force ' +
    '}');
end;

function HasReparsePoint(const AppDir, RelativeName: String): Boolean;
var
  Name: String;
  Attributes: TFindRec;
  IsReparsePoint: Boolean;
begin
  Result := True;
  Name := AppDir + '\' + RelativeName;
  repeat
    if FindFirst(Name, Attributes) then
    begin
      IsReparsePoint := (Attributes.Attributes and FileAttributeReparsePoint) <> 0;
      FindClose(Attributes);
      if IsReparsePoint then exit;
    end;
    if CompareText(Name, AppDir) = 0 then break;
    Name := ExtractFileDir(Name);
  until Name = '';
  Result := False;
end;

function RemoveNewInstalledFile(const BackupDir, AppDir, Name: String): Boolean;
var
  Path: String;
begin
  Result := True;
  Path := AppDir + '\' + Name;
  if FileExists(Path) and not FileExists(BackupDir + '\' + Name) then
  begin
    if HasReparsePoint(AppDir, Name) then Result := False
    else Result := DeleteFile(Path);
    if not Result then Log('Could not remove the newly installed file: ' + Name);
  end;
end;

function RemoveInstallAdditions(const BackupDir, AppDir: String): Boolean;
var
  I: Integer;
  Entry: String;
begin
  Result := True;
  for I := 0 to GetArrayLength(PackageFiles) - 1 do
  begin
    Entry := PackageFiles[I];
    if not RemoveNewInstalledFile(BackupDir, AppDir, Copy(Entry, 67, Length(Entry))) then
      Result := False;
  end;
  if FailedUninstallerName = '' then exit;
  if not RemoveNewInstalledFile(BackupDir, AppDir, FailedUninstallerName) then Result := False;
  if not RemoveNewInstalledFile(BackupDir, AppDir, ChangeFileExt(FailedUninstallerName, '.dat')) then Result := False;
  if not RemoveNewInstalledFile(BackupDir, AppDir, ChangeFileExt(FailedUninstallerName, '.msg')) then Result := False;
end;

// Files of the installed copy that this package does not carry, such as the bundled .NET runtime
// when the framework-dependent build replaces the self-contained one. Left in place, a local
// hostfxr.dll would make the new BingLan.exe start on that stale runtime. Compares with "=" only:
// Pos and CompareText go through the system code page and garble Chinese names elsewhere.
function IsPackagedOrKept(const RelativeName: String): Boolean;
var
  I: Integer;
  Name, Entry: String;
begin
  Name := Lowercase(RelativeName);
  Result := (Copy(Name, 1, 5) = 'unins') or (Copy(Name, 1, 5) = '字体许可\') or (Name = '使用说明.md');
  if Result then exit;
  for I := 0 to GetArrayLength(PackageFiles) - 1 do
  begin
    Entry := PackageFiles[I];
    if Lowercase(Copy(Entry, 67, Length(Entry))) = Name then
    begin
      Result := True;
      exit;
    end;
  end;
end;

procedure RemoveUnpackagedFiles(const AppDir, Relative: String);
var
  FindRec: TFindRec;
  RelativeName: String;
begin
  if not FindFirst(AppDir + '\' + Relative + '*', FindRec) then exit;
  try
    repeat
      if (FindRec.Name <> '.') and (FindRec.Name <> '..') and
        ((FindRec.Attributes and FileAttributeReparsePoint) = 0) then
      begin
        RelativeName := Relative + FindRec.Name;
        if (FindRec.Attributes and FILE_ATTRIBUTE_DIRECTORY) <> 0 then
        begin
          RemoveUnpackagedFiles(AppDir, RelativeName + '\');
          RemoveDir(AppDir + '\' + RelativeName);
        end
        else if not IsPackagedOrKept(RelativeName) then
          if not DeleteFile(AppDir + '\' + RelativeName) then
            Log('Could not remove a file this package does not carry: ' + RelativeName);
      end;
    until not FindNext(FindRec);
  finally
    FindClose(FindRec);
  end;
end;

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

// Preserve the existing installation before stopping it or overwriting any files.
function PrepareToInstall(var NeedsRestart: Boolean): String;
var
  AppDir: String;
  ExePath: String;
  BackupDir: String;
  ResultCode: Integer;
begin
  Result := '';
  PackageFilesVerified := False;
  InstallStarted := False;
  InstallSucceeded := False;
  UpdateBackupDir := '';
  FailedUninstallerName := '';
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
  if IsUpdate then
  begin
    // Setup cleans {tmp} on exit, so a backup needed after a failed restore lives outside it.
    BackupDir := ExpandConstant('{localappdata}\BingLan-Rollback-') + ExtractFileName(ExpandConstant('{tmp}'));
    if DirExists(BackupDir) or FileExists(BackupDir) then
    begin
      Result := '旧版本备份位置已被占用，安装已停止。';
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
      Result := '未能确认 Windows 任务栏已恢复，安装已停止。';
  end;
end;

procedure CurStepChanged(CurStep: TSetupStep);
var
  ResultCode: Integer;
  UninstallerPath: String;
begin
  if CurStep = ssInstall then
  begin
    InstallStarted := True;
    // The old copy is backed up; RestoreBackupApp brings these files back if the update fails.
    if IsUpdate and (UpdateBackupDir <> '') then
      RemoveUnpackagedFiles(ExpandConstant('{app}'), '');
  end;
  if CurStep <> ssPostInstall then exit;
  if not PackageFilesVerified then
  begin
    // Inno can allocate a new uninstaller slot when updating a portable copy.
    UninstallerPath := ExpandConstant('{uninstallexe}');
    if CompareText(ExtractFileDir(UninstallerPath), ExpandConstant('{app}')) = 0 then
      FailedUninstallerName := ExtractFileName(UninstallerPath);
    exit;
  end;
  InstallSucceeded := True;
  RemoveBackupDir(UpdateBackupDir);
  UpdateBackupDir := '';
  if ExpandConstant('{param:UPDATE|0}') = '1' then
    if not Exec(ExpandConstant('{app}\BingLan.exe'), '', ExpandConstant('{app}'),
      SW_SHOWNORMAL, ewNoWait, ResultCode) then
      Log('Could not reopen BingLan: ' + SysErrorMessage(ResultCode));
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
  if PackageFilesVerified then Result := 0 else Result := 10;
end;

procedure DeinitializeSetup();
var
  AppDir, ExePath: String;
  ResultCode: Integer;
  RestoreError: String;
  Restored: Boolean;
begin
  if IsUpdate and (not InstallSucceeded) and (UpdateBackupDir <> '') and DirExists(UpdateBackupDir) then
  begin
    AppDir := ExpandConstant('{app}');
    Restored := RestoreBackupApp(UpdateBackupDir, AppDir);
    if Restored and InstallStarted then Restored := RemoveInstallAdditions(UpdateBackupDir, AppDir);
    if not Restored then
    begin
      RestoreError := '无法完整恢复旧版本。旧版本备份位置' + #13#10 + UpdateBackupDir;
      Log(RestoreError);
      SuppressibleMsgBox(RestoreError, mbError, MB_OK, IDOK);
      exit;
    end;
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
