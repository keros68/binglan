; Run after building the full and then the online package. Only {tmp} is modified.
[Setup]
AppName=BingLan package maintenance checks
AppVersion=1
CreateAppDir=no
Uninstallable=no
PrivilegesRequired=lowest
CloseApplications=no
RestartApplications=no
OutputBaseFilename=PackageMaintenanceTests

[Code]
const
  FileAttributeReparsePoint = $400;
var
  PackageFiles, BundledRuntimeFiles: TArrayOfString;
  IsUpdate, InstallStarted, Passed: Boolean;
  FailedUninstallerName: String;

#include "..\obj\package-manifest.iss"
#include "..\PackageMaintenance.iss"

procedure Require(const Success: Boolean; const LabelText: String);
begin
  if not Success then RaiseException('FAILED ' + LabelText);
  Log('PASS ' + LabelText);
end;

procedure VerifyUpgrade();
var
  Full, App, Backup, Host, Note, Other, AppExe, Entry, Name: String;
  OldHostHash, OldAppHash, NoteHash, OtherHash: String;
  I: Integer;
begin
  FillPackageFiles();
  Require(GetArrayLength(BundledRuntimeFiles) > 0, 'online runtime inventory');
  Full := ExpandConstant('{param:FullDir|}');
  Require(FileExists(Full + '\BingLan.exe'), 'self-contained publish available');
  App := ExpandConstant('{tmp}\application');
  Backup := ExpandConstant('{tmp}\backup');
  Require(ForceDirectories(App + '\资料') and CreateDir(Backup), 'private test directories');
  AppExe := App + '\BingLan.exe';
  Host := App + '\hostfxr.dll';
  Note := App + '\个人笔记.md';
  Other := App + '\资料\文档.txt';
  Require(CopyFile(Full + '\BingLan.exe', AppExe, True) and
    CopyFile(Full + '\第三方组件说明.md', Note, True) and
    CopyFile(Full + '\BingLan.runtimeconfig.json', Other, True), 'stage real files');
  OldAppHash := GetSHA256OfFile(AppExe);
  NoteHash := GetSHA256OfFile(Note);
  OtherHash := GetSHA256OfFile(Other);
  IsUpdate := True;
  Require(CopyFile(AppExe, Host, True), 'stage conflicting runtime');
  Require((CheckInstallTargets(App) <> '') and (GetSHA256OfFile(Host) = OldAppHash),
    'unknown local host blocks conversion without deletion');
  for I := 0 to GetArrayLength(BundledRuntimeFiles) - 1 do
  begin
    Entry := BundledRuntimeFiles[I];
    Name := Copy(Entry, 67, MaxInt);
    if not CopyFile(Full + '\' + Name, App + '\' + Name, False) then
      RaiseException('Could not stage runtime file ' + Name);
  end;
  OldHostHash := GetSHA256OfFile(Host);
  Require(CheckInstallTargets(App) = '', 'verified runtime accepted');
  Require(BackupInstalledApp(App, Backup), 'backup succeeds');
  Require(not FileExists(Backup + '\个人笔记.md') and not DirExists(Backup + '\资料'),
    'unrelated content stays out of rollback');
  Require(CopyFile(AppExe, Host, False) and not RetireVerifiedRuntime(App, Backup)
    and (GetSHA256OfFile(Host) = OldAppHash), 'changed runtime survives revalidation');
  Require(RestoreBackupApp(Backup, App) and (GetSHA256OfFile(Host) = OldAppHash),
    'interrupted preparation restores only missing files');
  Require(CopyFile(Backup + '\hostfxr.dll', Host, False) and RetireVerifiedRuntime(App, Backup)
    and not FileExists(Host), 'verified local runtime retired');
  Require((GetSHA256OfFile(Note) = NoteHash) and (GetSHA256OfFile(Other) = OtherHash),
    'root and nested documents survive conversion');
  InstallStarted := True;
  Require(CopyFile(Full + '\BingLan.Core.dll', App + '\BingLan.Core.dll', True)
    and CopyFile(Full + '\BingLan.Core.dll', AppExe, False), 'simulate interrupted payload replacement');
  Require(RestoreBackupApp(Backup, App) and RemoveInstallAdditions(Backup, App),
    'rollback completes');
  Require((GetSHA256OfFile(Host) = OldHostHash) and (GetSHA256OfFile(AppExe) = OldAppHash)
    and not FileExists(App + '\BingLan.Core.dll'), 'old program restored and new payload removed');
  for I := 0 to GetArrayLength(BundledRuntimeFiles) - 1 do
  begin
    Entry := BundledRuntimeFiles[I];
    Name := Copy(Entry, 67, MaxInt);
    if CompareText(GetSHA256OfFile(App + '\' + Name), Copy(Entry, 1, 64)) <> 0 then
      RaiseException('Bad restored runtime hash ' + Name);
  end;
  Require((GetSHA256OfFile(Note) = NoteHash) and (GetSHA256OfFile(Other) = OtherHash),
    'all runtime hashes verified and user documents preserved');
end;

procedure CurStepChanged(CurStep: TSetupStep);
begin
  if CurStep <> ssInstall then exit;
  try
    VerifyUpgrade();
    Passed := True;
  except
    Log('FAILED ' + GetExceptionMessage);
  end;
end;

function GetCustomSetupExitCode(): Integer;
begin
  if Passed then Result := 0 else Result := 1;
end;
