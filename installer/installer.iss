; TOfont 安装程序 - Inno Setup 6
; 使用: ISCC.exe installer.iss /DMyAppVersion=1.0.3 /DBuildMode=full
; BuildMode: full=含 .NET 运行时 | nofx=不含 .NET 运行时（需用户自行安装）

#ifndef MyAppVersion
  #define MyAppVersion "1.0.0"
#endif

#ifndef BuildMode
  #define BuildMode "full"
#endif

#if BuildMode == "nofx"
  #define PublishDir "..\publish-fd"
  #define OutputSuffix "-nofx"
  #define DiskRequired 200
  #define AppDisplayName "TOfont"
  #define AppIdFull "{{7B4D0E31-1E4F-4A56-9C77-672DB3E2D5F6}"
  ; 与 AppIdFull 对应，供 [Code] 读取已安装版本
  #define AppRegKey "Software\Microsoft\Windows\CurrentVersion\Uninstall\{7B4D0E31-1E4F-4A56-9C77-672DB3E2D5F6}_is1"
#else
  #define PublishDir "..\publish"
  #define OutputSuffix ""
  #define DiskRequired 300
  #define AppDisplayName "TOfont"
  #define AppIdFull "{{90CBE8EC-BF35-4C77-90CB-672DB3E2D575}"
  ; 与 AppIdFull 对应，供 [Code] 读取已安装版本
  #define AppRegKey "Software\Microsoft\Windows\CurrentVersion\Uninstall\{90CBE8EC-BF35-4C77-90CB-672DB3E2D575}_is1"
#endif

#define MyAppName "TOfont"
#define MyAppPublisher "dongbeiboy"
#define MyAppExeName "TOfont.WinUI.exe"
#define MyAppAssocName MyAppName + " File"
#define MyAppAssocExt ".zm"

[Setup]
AppId={#AppIdFull}
AppName={#AppDisplayName}
AppVersion={#MyAppVersion}
AppPublisher={#MyAppPublisher}
DefaultDirName={autopf}\{#MyAppName}
; 升级时也显示「选择目标位置」页，允许修改安装位置（默认仍为原安装目录）
DisableDirPage=no
; 关闭自动追加默认目录名，目录浏览对话框才会显示「新建文件夹」按钮
AppendDefaultDirName=no
DefaultGroupName={#MyAppName}
DisableProgramGroupPage=yes
OutputDir=Output
OutputBaseFilename=TOfont-setup{#OutputSuffix}-{#MyAppVersion}
SetupIconFile=..\src\TOfont.WinUI\Assets\icon.ico
UninstallDisplayIcon={app}\{#MyAppExeName}
Compression=lzma2
SolidCompression=yes
WizardStyle=modern
ArchitecturesAllowed=x64compatible
ArchitecturesInstallIn64BitMode=x64compatible
PrivilegesRequired=admin
; 最低系统要求：Win10 1809（与 TargetPlatformMinVersion 一致，WinUI 3 需要）
MinVersion=10.0.17763
; 安装需要的最小磁盘空间（MB）
ExtraDiskSpaceRequired={#DiskRequired}
; 升级/卸载时自动关闭运行中的应用，避免文件占用
CloseApplications=yes
RestartApplications=no

[Languages]
Name: "chinesesimplified"; MessagesFile: "Languages\ChineseSimplified.isl"
Name: "english"; MessagesFile: "compiler:Default.isl"

[Tasks]
Name: "desktopicon"; Description: "{cm:CreateDesktopIcon}"; GroupDescription: "{cm:AdditionalIcons}"; Flags: unchecked

[Files]
Source: "{#PublishDir}\*"; DestDir: "{app}"; Flags: ignoreversion recursesubdirs createallsubdirs
Source: "{#PublishDir}\TOfont.WinUI.exe"; DestDir: "{app}"; Flags: ignoreversion

[Icons]
Name: "{group}\{#MyAppName}"; Filename: "{app}\{#MyAppExeName}"
Name: "{autodesktop}\{#MyAppName}"; Filename: "{app}\{#MyAppExeName}"; Tasks: desktopicon

[Run]
Filename: "{app}\{#MyAppExeName}"; Description: "{cm:LaunchProgram,{#StringChange(MyAppName, '&', '&&')}}"; Flags: nowait postinstall skipifsilent

[UninstallDelete]
Type: filesandordirs; Name: "{app}\LocalState"

[Code]
var
  PrevInstalledVersion: String;
  PrevInstallDir: String;
  PrevUninstallExe: String;

function QueryPrevInstallValue(const ValueName: String; var Value: String): Boolean;
begin
  Value := '';
  if RegQueryStringValue(HKLM64, '{#AppRegKey}', ValueName, Value) or
     RegQueryStringValue(HKLM32, '{#AppRegKey}', ValueName, Value) or
     RegQueryStringValue(HKCU64, '{#AppRegKey}', ValueName, Value) or
     RegQueryStringValue(HKCU32, '{#AppRegKey}', ValueName, Value) then
    Value := Trim(Value);
  Result := Value <> '';
end;

function InitializeSetup(): Boolean;
var
  MessageText: String;
begin
  Result := True;
  QueryPrevInstallValue('DisplayVersion', PrevInstalledVersion);
  QueryPrevInstallValue('Inno Setup: App Path', PrevInstallDir);
  QueryPrevInstallValue('UninstallString', PrevUninstallExe);

  if PrevInstalledVersion = '' then
    Exit;

  if PrevInstalledVersion = '{#MyAppVersion}' then
    MessageText := '检测到已安装 TOfont ' + PrevInstalledVersion + '（与当前安装包版本相同）。' + #13#10#13#10 +
      '继续将重新安装 TOfont，原有设置与配置会保留。' + #13#10 +
      '在「选择目标位置」页可以更改安装位置。'
  else
    MessageText := '检测到已安装 TOfont ' + PrevInstalledVersion + '。' + #13#10#13#10 +
      '接下来将升级到 TOfont {#MyAppVersion}，原有设置与配置会保留。' + #13#10 +
      '在「选择目标位置」页可以更改安装位置。';

  if SuppressibleMsgBox(MessageText + #13#10#13#10 + '是否继续？',
       mbConfirmation, MB_OKCANCEL, IDOK) <> IDOK then
    Result := False;
end;

function PrepareToInstall(var NeedsRestart: Boolean): String;
var
  NewDir: String;
  ResultCode: Integer;
begin
  Result := '';
  if (PrevInstallDir = '') or (PrevUninstallExe = '') then
    Exit;

  NewDir := RemoveBackslashUnlessRoot(ExpandConstant('{app}'));
  if CompareText(RemoveBackslashUnlessRoot(PrevInstallDir), NewDir) = 0 then
    Exit;

  PrevUninstallExe := RemoveQuotes(PrevUninstallExe);
  if not FileExists(PrevUninstallExe) then
    Exit;

  // 更换了安装位置：先静默卸载旧版本，避免旧目录残留
  if not Exec(PrevUninstallExe,
      '/VERYSILENT /SUPPRESSMSGBOXES /NORESTART', '', SW_HIDE,
      ewWaitUntilTerminated, ResultCode) then
  begin
    Result := '无法启动旧版本的卸载程序：' + PrevUninstallExe;
    Exit;
  end;
  if ResultCode <> 0 then
    Result := '旧版本卸载失败（退出代码 ' + IntToStr(ResultCode) + '），请先手动卸载旧版本后再安装。';
end;
