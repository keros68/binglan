// Only files that Setup replaces or explicitly retires belong to the rollback set.
// PackageFiles and BundledRuntimeFiles are embedded at build time, never read from {app}.
var
  RetiredRuntime, SavedFiles: TArrayOfString;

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
    if (CompareText(Name, AppDir) = 0) or (ExtractFileDir(Name) = Name) then break;
    Name := ExtractFileDir(Name);
  until Name = '';
  Result := False;
end;

procedure AppendEntry(var Entries: TArrayOfString; const Entry: String);
var
  N: Integer;
begin
  N := GetArrayLength(Entries);
  SetArrayLength(Entries, N + 1);
  Entries[N] := Entry;
end;

procedure IncludeLegacyRuntime(const AppDir, Name, FirstHash, SecondHash: String);
var
  Path, Digest: String;
begin
  Path := AddBackslash(AppDir) + Name;
  if not FileExists(Path) or HasReparsePoint(AppDir, Name) then exit;
  Digest := GetSHA256OfFile(Path);
  if (CompareText(Digest, FirstHash) = 0) or
    ((SecondHash <> '') and (CompareText(Digest, SecondHash) = 0)) then
    AppendEntry(RetiredRuntime, Digest + '  ' + Name);
end;

function CheckInstallTargets(const AppDir: String): String;
var
  I: Integer;
  Entry, Name, Path: String;
begin
  Result := '';
  SetArrayLength(RetiredRuntime, 0);
  SetArrayLength(SavedFiles, 0);
  for I := 0 to GetArrayLength(PackageFiles) - 1 do
  begin
    Name := Copy(PackageFiles[I], 67, MaxInt);
    Path := AddBackslash(AppDir) + Name;
    if HasReparsePoint(AppDir, Name) or DirExists(Path) then
    begin
      Result := '安装目标包含链接或同名目录，请选择其他安装位置。' + #13#10 + Name;
      exit;
    end;
  end;
  // A framework-dependent app must not start with a stale app-local hostfxr.
  for I := 0 to GetArrayLength(BundledRuntimeFiles) - 1 do
  begin
    Entry := BundledRuntimeFiles[I];
    Name := Copy(Entry, 67, MaxInt);
    Path := AddBackslash(AppDir) + Name;
    if not FileExists(Path) and not DirExists(Path) then continue;
    if not IsUpdate or HasReparsePoint(AppDir, Name) or DirExists(Path) or
      (CompareText(GetSHA256OfFile(Path), Copy(Entry, 1, 64)) <> 0) then
    begin
      Result := '无法确认现有运行库的来源，文件已保留。请改用完整安装包。' + #13#10 + Name;
      exit;
    end;
    AppendEntry(RetiredRuntime, Entry);
  end;
  if not IsUpdate then exit;
  // Known hashes from v0.2.63 and v0.2.64.
  IncludeLegacyRuntime(AppDir, 'Microsoft.VisualBasic.Forms.dll', '640f7fc1fcd098e04f3f8d03668039719cfe799d2a12eda7a9c6a2e9bc1e2acf', '9ec2b355dc54744ad583b95301e7b98e16a7398fd73a91e09da141cd4338f235');
  IncludeLegacyRuntime(AppDir, 'Microsoft.Windows.SDK.NET.dll', '0ec371d93798852e36461c8adddbeadce0f963a04752f0b64e54fe19c1c834a7', '');
  IncludeLegacyRuntime(AppDir, 'System.Design.dll', '50250d023c53b39520dff62d7263e70cd432e2a2355b8b16320ced2dcf0fcd08', '38e1692b3a318305e414e1a90ddfc50c31f7e94b2f359507e95c8ee2ff865f31');
  IncludeLegacyRuntime(AppDir, 'System.Drawing.Design.dll', 'c2a5c1f2d68683bf2b2d5207f07cd73cc90bc8ea26d82691d8633fb6b10b1d9a', '2ea6eef09fef23d0ba0704c21b5a76c342006e4fb9cea9bdc948cc7927eb61af');
  IncludeLegacyRuntime(AppDir, 'System.Windows.Forms.Design.Editors.dll', 'c2ae228226d9d83601722c8801260a3907f52d4176b87e40470677ec61ef0758', 'c6ce67b9a2e53c1abdd6791209e83be2ed72e34d52643ec55f96b23f6abb756f');
  IncludeLegacyRuntime(AppDir, 'System.Windows.Forms.Design.dll', '4b96cf16ea44e11627be57f7ebd5580e7553547d83eb5dc61121ff0d84eff4b3', 'f15d79f9c205a8189a38c753caa5a2c556bf601099d889d96df4b6c9bc86d1ae');
  IncludeLegacyRuntime(AppDir, 'System.Windows.Forms.Primitives.dll', '1ce7325bd95c3998fb34b158bd99c3b2105ec6627e4e878f2089c8b77e23cc96', 'dac7659c0440b15657f3500f17b7c54d97e7e40e43dd8563904090d43a93e947');
  IncludeLegacyRuntime(AppDir, 'System.Windows.Forms.dll', 'a178f2f0de086c30e743ce32b8bfbb150e802e1bab235ff14525b4a6e2227df9', 'e64a7d4cc4988dc78f8231c8b2a2a501d3464f70e461fc72253207b194b3901d');
  IncludeLegacyRuntime(AppDir, 'WinRT.Runtime.dll', 'bcf3a14e8712a90837fc5c0d8c8a24696af2bd7f74e9767597ec81ededfb23db', '');
  IncludeLegacyRuntime(AppDir, 'WindowsFormsIntegration.dll', '994cb84f5f46df57be5ea9ed3de1c6b703212b9985a28440806fc131c7d0119f', 'd2d133c35fe183f6924d8502d73ab3ee4d341a99d0b44dbfbb6af71af7b132d1');
  IncludeLegacyRuntime(AppDir, 'mscordaccore_amd64_amd64_10.0.1126.37416.dll', 'c1b92da5356bb36f4ab55aa54b2d25a8a27518cf7a456eb4957ddfe94e2d428c', '');
end;

function SaveInstalledFile(const AppDir, BackupDir, Name: String): Boolean;
var
  Source, Target: String;
begin
  Source := AddBackslash(AppDir) + Name;
  Target := AddBackslash(BackupDir) + Name;
  Result := True;
  if not FileExists(Source) or FileExists(Target) then exit;
  Result := not HasReparsePoint(AppDir, Name) and ForceDirectories(ExtractFileDir(Target))
    and CopyFile(Source, Target, True);
  if Result then AppendEntry(SavedFiles, Name);
end;

function BackupInstalledApp(const AppDir, BackupDir: String): Boolean;
var
  I: Integer;
  FindRec: TFindRec;
  Ext: String;
begin
  Result := False;
  for I := 0 to GetArrayLength(PackageFiles) - 1 do
    if not SaveInstalledFile(AppDir, BackupDir, Copy(PackageFiles[I], 67, MaxInt)) then exit;
  for I := 0 to GetArrayLength(RetiredRuntime) - 1 do
    if not SaveInstalledFile(AppDir, BackupDir, Copy(RetiredRuntime[I], 67, MaxInt)) then exit;
  if FindFirst(AddBackslash(AppDir) + 'unins???.*', FindRec) then
  try
    repeat
      Ext := Lowercase(ExtractFileExt(FindRec.Name));
      if (Ext = '.exe') or (Ext = '.dat') or (Ext = '.msg') then
        if not SaveInstalledFile(AppDir, BackupDir, FindRec.Name) then exit;
    until not FindNext(FindRec);
  finally
    FindClose(FindRec);
  end;
  Result := FileExists(AddBackslash(BackupDir) + 'BingLan.exe');
end;

function RetireVerifiedRuntime(const AppDir, BackupDir: String): Boolean;
var
  I: Integer;
  Name, Entry, Digest, Path: String;
begin
  Result := False;
  for I := 0 to GetArrayLength(RetiredRuntime) - 1 do
  begin
    Entry := RetiredRuntime[I];
    Name := Copy(Entry, 67, MaxInt);
    Digest := Copy(Entry, 1, 64);
    Path := AddBackslash(AppDir) + Name;
    if not FileExists(Path) then continue;
    if HasReparsePoint(AppDir, Name) or
      (CompareText(GetSHA256OfFile(AddBackslash(BackupDir) + Name), Digest) <> 0) or
      (CompareText(GetSHA256OfFile(Path), Digest) <> 0) or not DeleteFile(Path) then exit;
  end;
  Result := True;
end;

function RestoreBackupApp(const BackupDir, AppDir: String): Boolean;
var
  I: Integer;
  Name, Target: String;
begin
  Result := True;
  for I := 0 to GetArrayLength(SavedFiles) - 1 do
  begin
    Name := SavedFiles[I];
    Target := AddBackslash(AppDir) + Name;
    // Before ssInstall only verified runtime files could have been removed.
    if not InstallStarted and FileExists(Target) then continue;
    if HasReparsePoint(AppDir, Name) or HasReparsePoint(BackupDir, Name) or
      not ForceDirectories(ExtractFileDir(Target)) or
      not CopyFile(AddBackslash(BackupDir) + Name, Target, False) then Result := False;
  end;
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
