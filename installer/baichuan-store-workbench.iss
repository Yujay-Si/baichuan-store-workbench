#ifndef AppVersion
  #error AppVersion must be supplied by scripts/build-release.ps1
#endif
#ifndef PublishDir
  #error PublishDir must be supplied by scripts/build-release.ps1
#endif
#ifndef ReleaseDir
  #error ReleaseDir must be supplied by scripts/build-release.ps1
#endif
#ifndef WebViewBootstrapper
  #error WebViewBootstrapper must be supplied by scripts/build-release.ps1
#endif
#ifndef Runtime
  #define Runtime "win-x64"
#endif
#ifndef SourceRoot
  #define SourceRoot ".."
#endif
#if Runtime == "win-arm64"
  #define AllowedArchitecture "arm64"
  #define MinimumWindows "10.0.22000"
#elif Runtime == "win-x64"
  #define AllowedArchitecture "x64compatible"
  #define MinimumWindows "10.0.17763"
#else
  #error Only native Windows x64 and Windows ARM64 packages are supported
#endif

[Setup]
AppId={{9B1CA8E5-0D58-48A1-A129-6AA866167C74}
AppName=百川汇
AppVersion={#AppVersion}
AppPublisher=百川汇
AppPublisherURL=https://github.com/Yujay-Si/baichuan-store-workbench
AppSupportURL=https://github.com/Yujay-Si/baichuan-store-workbench/issues
DefaultDirName={localappdata}\Programs\BaichuanStoreWorkbench
DefaultGroupName=百川汇
DisableProgramGroupPage=yes
PrivilegesRequired=lowest
ArchitecturesAllowed={#AllowedArchitecture}
ArchitecturesInstallIn64BitMode={#AllowedArchitecture}
MinVersion={#MinimumWindows}
OutputDir={#ReleaseDir}
OutputBaseFilename=Baichuan-Store-Workbench-{#AppVersion}-{#Runtime}-Setup
SetupIconFile={#SourceRoot}\src\StoreWorkbench\Assets\Brand\StoreWorkbench.ico
UninstallDisplayIcon={app}\百川汇.exe
LicenseFile={#SourceRoot}\LICENSE
#ifdef InstallerValidation
Compression=lzma2/fast
SolidCompression=no
#else
Compression=lzma2
SolidCompression=yes
#endif
WizardStyle=modern
CloseApplications=yes
RestartApplications=no
DisableWelcomePage=no
DisableDirPage=no
AppendDefaultDirName=no
UsePreviousAppDir=yes
UsePreviousTasks=yes
UsePreviousGroup=yes
AlwaysShowDirOnReadyPage=yes
AllowCancelDuringInstall=no
UninstallDisplayName=百川汇
VersionInfoVersion={#AppVersion}.0
VersionInfoProductName=百川汇
VersionInfoDescription=百川汇安装程序
ChangesAssociations=no

[Languages]
Name: "chinesesimp"; MessagesFile: "ChineseSimplified.isl"

[Tasks]
Name: "startmenuicon"; Description: "创建开始菜单快捷方式"
Name: "desktopicon"; Description: "创建桌面快捷方式"; Flags: unchecked

[Files]
#ifdef InstallerTestFailure
Source: "{#PublishDir}\*"; DestDir: "{app}"; Flags: ignoreversion recursesubdirs createallsubdirs; AfterInstall: InjectInstallFailure
#else
Source: "{#PublishDir}\*"; DestDir: "{app}"; Flags: ignoreversion recursesubdirs createallsubdirs
#endif
Source: "{#WebViewBootstrapper}"; Flags: dontcopy

[Icons]
Name: "{autoprograms}\百川汇"; Filename: "{app}\百川汇.exe"; Tasks: startmenuicon
Name: "{autodesktop}\百川汇"; Filename: "{app}\百川汇.exe"; Tasks: desktopicon

[Run]
Filename: "{app}\百川汇.exe"; Description: "运行百川汇"; Flags: nowait postinstall skipifsilent

[Code]
#include "InstallLocation.iss"

function WebView2Installed: Boolean;
var
  Version: String;
  ClientKey: String;
begin
  ClientKey := 'Software\Microsoft\EdgeUpdate\Clients\{F3017226-FE2A-4295-8BDF-00C3A9A7E4C5}';
  Result := (RegQueryStringValue(HKCU, ClientKey, 'pv', Version) and
    (Version <> '') and (Version <> '0.0.0.0')) or
    (RegQueryStringValue(HKLM32, ClientKey, 'pv', Version) and
    (Version <> '') and (Version <> '0.0.0.0'));
end;

function PrepareToInstall(var NeedsRestart: Boolean): String;
var
  ExitCode: Integer;
begin
  Result := CheckInstallLocation;
  if Result <> '' then Exit;
  if not WebView2Installed then
  begin
    ExtractTemporaryFile('MicrosoftEdgeWebview2Setup.exe');
    if not Exec(ExpandConstant('{tmp}\MicrosoftEdgeWebview2Setup.exe'),
      '/silent /install', '', SW_HIDE, ewWaitUntilTerminated, ExitCode) then
    begin
      Result := '无法启动 Microsoft WebView2 安装程序，请安装 Microsoft Edge WebView2 Runtime 后重试。';
      Exit;
    end;
    { A successful process launch is insufficient: do not install an unusable app. }
    if not WebView2Installed then
      Result := '需要 Microsoft Edge WebView2 Runtime。请连接网络安装该运行时后重试。';
  end;
end;

// User profiles and saved shop sessions are outside the installation directory.
