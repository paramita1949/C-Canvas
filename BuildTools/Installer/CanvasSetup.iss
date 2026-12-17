#ifndef AppVersion
  #define AppVersion "6.1.7.7"
#endif
#ifndef SourceDir
  #error SourceDir must be the protected program payload directory
#endif
#ifndef OutputDir
  #error OutputDir must be an external delivery directory
#endif
#ifndef CleanupFile
  #error CleanupFile must be generated from old/new package manifests
#endif
[Setup]
AppId={{E204C1C6-7C3F-4BB3-9BF8-744F70BCEAA4}
AppName=咏慕投影
AppVersion={#AppVersion}
DefaultDirName={localappdata}\Programs\CanvasCast
UsePreviousAppDir=yes
PrivilegesRequired=lowest
PrivilegesRequiredOverridesAllowed=dialog
OutputDir={#OutputDir}
OutputBaseFilename=V{#AppVersion}
Compression=lzma2
SolidCompression=yes
WizardStyle=modern
CloseApplications=yes
RestartApplications=no
Uninstallable=yes
[Files]
Source: "{#SourceDir}\*"; DestDir: "{app}"; Flags: ignoreversion recursesubdirs createallsubdirs; Excludes: "data\*,*.db,*.db-wal,*.db-shm,*.sqlite,*.sqlite3,*.hdp,*.ym,*.ymproj,*.nrproj,config.json,appsettings.json,license.json,.auth*"
Source: "{#CleanupFile}"; DestName: "obsolete-program-files.txt"; Flags: dontcopy
[Icons]
Name: "{autoprograms}\咏慕投影"; Filename: "{app}\CanvasCast.exe"; WorkingDir: "{app}"
[Code]
function WinGetFileAttributes(Name: String): LongWord; external 'GetFileAttributesW@kernel32.dll stdcall';
function HasLinkPath(Name: String): Boolean;
var Attr: LongWord; Parent: String;
begin
  Result := False;
  while Name <> '' do begin
    Attr := WinGetFileAttributes(Name);
    if (Attr <> $FFFFFFFF) and ((Attr and $400) <> 0) then begin Result := True; Exit; end;
    Parent := ExtractFileDir(Name);
    if Parent = Name then Exit;
    Name := Parent;
  end;
end;
function SafeProgramPath(const Relative: String): Boolean;
var Ext: String;
begin
  Ext := Lowercase(ExtractFileExt(Relative));
  Result := (Relative <> '') and (Pos('..', Relative) = 0) and (Pos(':', Relative) = 0) and
    (Relative[1] <> '\') and (Relative[1] <> '/') and (Pos('/', Relative) = 0) and
    (Pos('data\', Lowercase(Relative)) <> 1) and (Pos('.git\', Lowercase(Relative)) <> 1) and
    ((Ext = '.dll') or (Ext = '.exe') or (Ext = '.pak'));
end;
procedure CurStepChanged(CurStep: TSetupStep);
var Lines: TArrayOfString; I, SplitAt: Integer; Expected, Relative, Target, Backup: String;
begin
  if CurStep <> ssPostInstall then Exit;
  ExtractTemporaryFile('obsolete-program-files.txt');
  if not LoadStringsFromFile(ExpandConstant('{tmp}\obsolete-program-files.txt'), Lines) then
    RaiseException('无法读取旧程序文件清理规则');
  for I := 0 to GetArrayLength(Lines)-1 do begin
    if Trim(Lines[I]) = '' then Continue;
    SplitAt := Pos('|', Lines[I]);
    if SplitAt <> 65 then RaiseException('旧程序文件清理规则无效');
    Expected := Lowercase(Copy(Lines[I],1,64)); Relative := Copy(Lines[I],66,Length(Lines[I]));
    if not SafeProgramPath(Relative) then RaiseException('拒绝清理用户资料或越界路径');
    Target := ExpandConstant('{app}\') + Relative;
    if HasLinkPath(Target) then RaiseException('拒绝通过链接目录删除文件');
    if FileExists(Target) and (Lowercase(GetSHA256OfFile(Target)) = Expected) then begin
      Backup := ExpandConstant('{localappdata}\CanvasCast\InstallerBackup\{#AppVersion}\') + Relative;
      if HasLinkPath(Backup) then RaiseException('备份路径不能经过链接目录');
      if not ForceDirectories(ExtractFileDir(Backup)) or not CopyFile(Target,Backup,False) then
        RaiseException('无法备份旧程序文件，已停止清理');
      if not DeleteFile(Target) then RaiseException('无法删除旧程序文件，请关闭占用程序后重试');
    end;
  end;
end;
