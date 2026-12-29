{ Included in [Code]. AppId/default directory remain compatible with v0.1.0. }
#ifndef PayloadBytes
  #define PayloadBytes 536870912
#endif

const
  UninstallKey = 'Software\Microsoft\Windows\CurrentVersion\Uninstall\{#RegistryIdentity}_is1';
var
  ExistingInstallDir, BackupDir, InstallDir: String;
  SnapshotComplete, InstallationComplete: Boolean;
  HadDesktopLink, HadStartLink: Boolean;
  OriginalDirectoryBrowse: TNotifyEvent;

function CheckInstallLocation: String; forward;
#ifdef InstallerTestFailure
procedure InjectInstallFailure; forward;
#endif

procedure BrowseInstallDirectory(Sender: TObject);
var
  Before, Selected, Error: String;
begin
  Before := WizardForm.DirEdit.Text;
  OriginalDirectoryBrowse(Sender);
  Selected := WizardForm.DirEdit.Text;
  { The native tree creates a proposed node. Materialize it only after OK,
    with the same protection checks as installation, never when Browse is cancelled. }
  if (CompareText(Before, Selected) <> 0) and not DirExists(Selected) then
  begin
    Error := CheckInstallLocation;
    if Error = '' then
      if not ForceDirectories(Selected) then Error := '无法创建所选文件夹，请检查权限或选择其他位置。';
    if Error <> '' then
    begin
      SuppressibleMsgBox(Error, mbError, MB_OK, IDOK);
      WizardForm.DirEdit.Text := Before;
    end;
  end;
end;

function GetFileAttributesW(Name: String): LongWord;
  external 'GetFileAttributesW@kernel32.dll stdcall';

function GetTempFileNameW(Path, Prefix: String; Unique: LongWord; Buffer: String): LongWord;
  external 'GetTempFileNameW@kernel32.dll stdcall';

function WideLength(Value: String): Integer;
  external 'lstrlenW@kernel32.dll stdcall';

function CompareOrdinal(Left: String; LeftLength: Integer; Right: String; RightLength, IgnoreCase: Integer): Integer;
  external 'CompareStringOrdinal@kernel32.dll stdcall';

function NewProbeFile(Directory: String): String;
begin
  Result := StringOfChar(#0, 32768);
  if GetTempFileNameW(Directory, 'bch', 0, Result) = 0 then Result := ''
  else SetLength(Result, WideLength(Result));
end;

function NormalPath(Value: String): String;
begin
  Result := RemoveBackslashUnlessRoot(ExpandFileName(Value));
end;

function WithinPath(Path, Parent: String): Boolean;
begin
  Parent := AddBackslash(NormalPath(Parent));
  Path := AddBackslash(NormalPath(Path));
  Result := (WideLength(Path) >= WideLength(Parent)) and
    (CompareOrdinal(Parent, WideLength(Parent), Path, WideLength(Parent), 1) = 2);
end;

function ReadExistingDirectory: String;
begin
  Result := '';
  if not RegQueryStringValue(HKCU64, UninstallKey, 'Inno Setup: App Path', Result) then
    RegQueryStringValue(HKCU32, UninstallKey, 'Inno Setup: App Path', Result);
  if Result = '' then
    if not RegQueryStringValue(HKCU64, UninstallKey, 'InstallLocation', Result) then
      RegQueryStringValue(HKCU32, UninstallKey, 'InstallLocation', Result);
  if Result <> '' then Result := NormalPath(Result);
end;

procedure InitializeWizard;
begin
  WizardForm.LicenseAcceptedRadio.Checked := True;
  OriginalDirectoryBrowse := WizardForm.DirBrowseButton.OnClick;
  WizardForm.DirBrowseButton.OnClick := @BrowseInstallDirectory;
  ExistingInstallDir := ReadExistingDirectory;
  if ExistingInstallDir <> '' then
  begin
    { /DIR must not create a second installation for an already registered AppId. }
    WizardForm.DirEdit.Text := ExistingInstallDir;
    WizardForm.DirEdit.Enabled := False;
    WizardForm.DirBrowseButton.Enabled := False;
    WizardForm.SelectDirLabel.Caption := '已检测到现有版本，将在以下位置原位升级。若需迁移，请先卸载程序（保留店铺资料）后重新安装。';
  end;
  WizardForm.SelectDirBrowseLabel.Caption := '程序文件、资源及卸载程序安装在此目录。店铺和登录资料始终保存在当前用户的 StoreWorkbench 数据目录，卸载默认保留。';
end;

function TreeSize(Directory: String): Int64;
var
  Item: TFindRec;
begin
  Result := 0;
  if FindFirst(AddBackslash(Directory) + '*', Item) then
  try
    repeat
      if (Item.Name <> '.') and (Item.Name <> '..') then
      begin
        if (Item.Attributes and FILE_ATTRIBUTE_REPARSE_POINT) <> 0 then
          RaiseException('安装目录包含链接或重解析点，请改用普通文件夹：' + Directory);
        if (Item.Attributes and FILE_ATTRIBUTE_DIRECTORY) <> 0 then
          Result := Result + TreeSize(AddBackslash(Directory) + Item.Name)
        else Result := Result + Int64(Item.SizeHigh) * 4294967296 + Item.SizeLow;
      end;
    until not FindNext(Item);
  finally
    FindClose(Item);
  end;
end;

function NonEmptyDirectory(Directory: String): Boolean;
var
  Item: TFindRec;
begin
  Result := False;
  if FindFirst(AddBackslash(Directory) + '*', Item) then
  try
    repeat
      if (Item.Name <> '.') and (Item.Name <> '..') then
      begin
        Result := True;
        Exit;
      end;
    until not FindNext(Item);
  finally
    FindClose(Item);
  end;
end;

function CheckInstallLocation: String;
var
  Target, DataDir, Parent, Anchor, Probe, ItemName: String;
  FreeBytes, TotalBytes, RequiredBytes: Int64;
begin
  Result := '';
  if ExistingInstallDir <> '' then WizardForm.DirEdit.Text := ExistingInstallDir;
  Target := WizardDirValue;
  if (Length(Target) < 4) or (Target[2] <> ':') or (Target[3] <> '\') then
  begin
    Result := '请选择本机磁盘上的完整文件夹路径，例如 D:\应用\百川汇。不能安装到磁盘根目录。';
    Exit;
  end;
  { Inno's destination page performs Unicode-aware invalid-character validation.
    Do not rescan Unicode path components through Pascal Script's character coercions. }
  Target := NormalPath(Target);
  Log('Validating install directory: ' + Target);
  if Length(Target) <= 3 then
  begin
    Result := '不能安装到磁盘根目录，请选择独立的程序文件夹。';
    Exit;
  end;
  DataDir := ExpandConstant('{localappdata}\StoreWorkbench');
  if WithinPath(Target, DataDir) or WithinPath(DataDir, Target) or
     WithinPath(Target, ExpandConstant('{win}')) then
  begin
    Result := '不能使用店铺数据目录、其父目录或 Windows 系统目录。请选择独立程序目录，避免影响店铺和登录资料。';
    Exit;
  end;
  Parent := Target;
  while Length(Parent) > 3 do
  begin
    ItemName := ExtractFileName(Parent);
    if (CompareStr(ItemName, TrimRight(ItemName)) <> 0) or (ExtractFileExt(ItemName) = '.') then
    begin
      Result := '文件夹名称不能以空格或句点结尾，请返回修改路径。';
      Exit;
    end;
    if (GetFileAttributesW(Parent) <> $FFFFFFFF) and
       ((GetFileAttributesW(Parent) and FILE_ATTRIBUTE_REPARSE_POINT) <> 0) then
    begin
      Result := '安装路径经过目录链接或重解析点，请选择普通本地文件夹。';
      Exit;
    end;
    Parent := ExtractFileDir(Parent);
  end;
  if FileExists(Target) then
  begin
    Result := '安装路径已经是一个文件，请选择文件夹。';
    Exit;
  end;
  if (ExistingInstallDir = '') and NonEmptyDirectory(Target) then
  begin
    Result := '首次安装请选择空文件夹，以免覆盖已有文件。';
    Exit;
  end;
  Anchor := Target;
  while (not DirExists(Anchor)) and (Length(Anchor) > 3) do Anchor := ExtractFileDir(Anchor);
  if not DirExists(Anchor) then
  begin
    Result := '目标磁盘不存在或不可用，请返回重新选择安装位置。';
    Exit;
  end;
  RequiredBytes := {#PayloadBytes} + 67108864;
  try
    if ExistingInstallDir <> '' then RequiredBytes := RequiredBytes + TreeSize(Target);
  except
    Result := GetExceptionMessage;
    Exit;
  end;
  if not GetSpaceOnDisk64(Anchor, FreeBytes, TotalBytes) then
  begin
    Result := '无法读取目标磁盘的可用空间，请检查磁盘连接和权限。';
    Exit;
  end;
  if FreeBytes < RequiredBytes then
  begin
    Result := '目标磁盘空间不足，程序文件及升级备份至少需要 ' +
      IntToStr((RequiredBytes div 1048576) + 1) + ' MB 可用空间。请清理空间或返回选择其他磁盘。';
    Exit;
  end;
  if not ForceDirectories(Target) then
  begin
    Result := '无法创建安装目录：路径无效或没有写入权限，请返回修改路径或选择其他文件夹。';
    Exit;
  end;
  Probe := NewProbeFile(Target);
  if (Probe = '') or not SaveStringToFile(Probe, 'Baichuan directory write check', False) then
    Result := '安装目录不可写，请检查文件夹权限或返回选择其他位置。'
  else if not DeleteFile(Probe) then
    Result := '无法删除目录测试文件，请检查文件夹的修改权限。';
  { Remove only empty directories created by this probe, never existing folders. }
  Parent := Target;
  while CompareText(Parent, Anchor) <> 0 do
  begin
    if not RemoveDir(Parent) then Break;
    Parent := ExtractFileDir(Parent);
  end;
end;

function NextButtonClick(CurPageID: Integer): Boolean;
var
  Error: String;
begin
  Result := True;
  if CurPageID = wpSelectDir then
  begin
    Error := CheckInstallLocation;
    Result := Error = '';
    if not Result then SuppressibleMsgBox(Error, mbError, MB_OK, IDOK);
  end;
end;

procedure CopyTree(Source, Destination: String);
var
  Item: TFindRec;
  SourceName, DestinationName: String;
begin
  if not ForceDirectories(Destination) then RaiseException('无法创建升级备份或恢复目录：' + Destination);
  if FindFirst(AddBackslash(Source) + '*', Item) then
  try
    repeat
      if (Item.Name <> '.') and (Item.Name <> '..') then
      begin
        if (Item.Attributes and FILE_ATTRIBUTE_REPARSE_POINT) <> 0 then
          RaiseException('升级目录包含链接，无法安全备份：' + Source);
        SourceName := AddBackslash(Source) + Item.Name;
        DestinationName := AddBackslash(Destination) + Item.Name;
        if (Item.Attributes and FILE_ATTRIBUTE_DIRECTORY) <> 0 then CopyTree(SourceName, DestinationName)
        else if not FileCopy(SourceName, DestinationName, False) then
          RaiseException('无法备份或恢复文件，请检查权限和剩余空间：' + SourceName);
      end;
    until not FindNext(Item);
  finally
    FindClose(Item);
  end;
end;

function RunRegistryTool(Arguments: String): Boolean;
var
  ExitCode: Integer;
begin
  Result := Exec(ExpandConstant('{sys}\reg.exe'), Arguments, '', SW_HIDE, ewWaitUntilTerminated, ExitCode);
  if Result then Result := ExitCode = 0;
end;

procedure CopyLinkIfPresent(Source, Name: String; var WasPresent: Boolean);
begin
  WasPresent := FileExists(Source);
  if WasPresent and not FileCopy(Source, BackupDir + '\' + Name, False) then
    RaiseException('无法备份原快捷方式，升级尚未开始。');
end;

procedure CurStepChanged(CurStep: TSetupStep);
begin
  if (CurStep = ssInstall) and (ExistingInstallDir <> '') then
  begin
    InstallDir := NormalPath(ExpandConstant('{app}'));
    BackupDir := NewProbeFile(ExtractFileDir(InstallDir));
    if (BackupDir = '') or not DeleteFile(BackupDir) or not ForceDirectories(BackupDir) then
      RaiseException('无法创建升级备份，原版本尚未修改。请检查安装目录上级文件夹的写入权限。');
    CopyTree(InstallDir, BackupDir + '\files');
    if not RunRegistryTool('export "HKCU\' + UninstallKey + '" "' + BackupDir + '\uninstall.reg" /y /reg:64') then
      RaiseException('无法备份原卸载入口，升级尚未开始。');
    CopyLinkIfPresent(ExpandConstant('{autodesktop}\{#ShortcutName}.lnk'), 'desktop.lnk', HadDesktopLink);
    CopyLinkIfPresent(ExpandConstant('{autoprograms}\{#ShortcutName}.lnk'), 'start.lnk', HadStartLink);
    SnapshotComplete := True;
    Log('Upgrade snapshot completed: ' + BackupDir);
  end;
#ifdef InstallerTestFailure
  { ssInstall exceptions are fatal; per-file AfterInstall exceptions are merely
    displayed by Inno and must not be used to simulate an aborted transaction. }
  if CurStep = ssInstall then InjectInstallFailure;
#endif
  if CurStep = ssDone then InstallationComplete := True;
end;

#ifdef InstallerTestFailure
procedure InjectInstallFailure;
begin
  if SnapshotComplete then
  begin
    { Test-only package: prove a partially replaced DLL is restored, not merely that
      an untouched old installation survives a preflight failure. }
    if not SaveStringToFile(ExpandConstant('{app}\百川汇.dll'), 'injected incomplete file', False) then
      RaiseException('隔离测试无法准备文件写入故障。');
    Log('Injected failure after replacing application DLL.');
    RaiseException('隔离测试：模拟文件写入失败，正在回滚并恢复原版本。');
  end;
end;
#endif

procedure RestoreLink(Path, Name: String; WasPresent: Boolean);
begin
  if WasPresent then
  begin
    ForceDirectories(ExtractFileDir(Path));
    if not FileCopy(BackupDir + '\' + Name, Path, False) then RaiseException('无法恢复原快捷方式：' + Path);
  end
  else if FileExists(Path) and not DeleteFile(Path) then RaiseException('无法移除本次新增的快捷方式：' + Path);
end;

procedure DeinitializeSetup;
begin
  if SnapshotComplete and not InstallationComplete then
  begin
    try
      CopyTree(BackupDir + '\files', InstallDir);
      if not RunRegistryTool('import "' + BackupDir + '\uninstall.reg" /reg:64') then
        RaiseException('无法恢复原卸载入口。');
      RestoreLink(ExpandConstant('{autodesktop}\{#ShortcutName}.lnk'), 'desktop.lnk', HadDesktopLink);
      RestoreLink(ExpandConstant('{autoprograms}\{#ShortcutName}.lnk'), 'start.lnk', HadStartLink);
      Log('Previous installation restored after failed upgrade.');
    except
      SuppressibleMsgBox('升级未完成，自动恢复遇到问题。原版本备份保留在：' + BackupDir + #13#10 +
        GetExceptionMessage + #13#10 + '店铺和登录资料未删除。请保留备份并联系支持。', mbError, MB_OK, IDOK);
      Exit;
    end;
  end;
  if (BackupDir <> '') and DirExists(BackupDir) then DelTree(BackupDir, True, True, True);
end;

function InitializeUninstall: Boolean;
begin
  Result := True;
  if not UninstallSilent then
    Result := MsgBox('卸载仅移除百川汇程序文件及其快捷方式。店铺清单、浏览器资料、登录会话、头像、备注、标记、分组、排序和窗口布局将保留在：' + #13#10 +
      ExpandConstant('{localappdata}\StoreWorkbench') + #13#10 + '是否继续卸载？', mbConfirmation, MB_YESNO) = IDYES;
end;
