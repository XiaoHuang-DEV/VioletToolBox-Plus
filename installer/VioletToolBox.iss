; VioletToolBox installer (Inno Setup 6)
; Build with installer\build-installer.ps1, which runs dotnet publish first.

#define AppName "紫罗兰工具箱"
#define AppVersion "3.2.321"
#define AppExe "VioletToolBox.exe"

[Setup]
AppId={{7E3B9C0A-6F4D-4A6E-9C2D-2B1F9B4C7A10}
AppName={#AppName}
AppVersion={#AppVersion}
AppVerName={#AppName} {#AppVersion}
AppPublisher={#AppName}
DefaultGroupName={#AppName}
DefaultDirName={code:GetDefaultInstallDir}
UsePreviousAppDir=yes
AllowNoIcons=yes
DisableProgramGroupPage=yes
OutputDir=..\dist\installer
OutputBaseFilename=VioletToolBox-{#AppVersion}-x64-Setup
SetupIconFile=..\assets\logo2.ico
UninstallDisplayIcon={app}\{#AppExe}
WizardStyle=modern
PrivilegesRequired=lowest
ArchitecturesAllowed=x64compatible
ArchitecturesInstallIn64BitMode=x64compatible
MinVersion=10.0
Compression=lzma2/max
SolidCompression=yes
LZMAUseSeparateProcess=yes
SetupLogging=yes
CloseApplications=yes
RestartApplications=no
AppMutex=VioletToolBox.SingleInstance
VersionInfoVersion=3.2.321.0
VersionInfoProductVersion=3.2.321
VersionInfoDescription={#AppName} 安装程序
VersionInfoCompany={#AppName}

[Languages]
Name: "chs"; MessagesFile: "ChineseSimplified.isl"

[Tasks]
Name: "desktopicon"; Description: "创建桌面快捷方式"; GroupDescription: "附加任务:"

[Files]
Source: "..\dist\publish\*"; DestDir: "{app}"; Flags: ignoreversion recursesubdirs createallsubdirs; Excludes: "*.pdb,*.xml,*.cs,*.csproj,*.sln,*.map,*.lib,*.exp,*.ilk,*.md,runtimes\win-x86\*,runtimes\win-arm64\*,runtimes\win-arm\*"
Source: "..\LICENSE"; DestDir: "{app}"; DestName: "LICENSE.txt"; Flags: ignoreversion
Source: "..\THIRD_PARTY_NOTICES.md"; DestDir: "{app}"; Flags: ignoreversion

[Icons]
Name: "{autoprograms}\{#AppName}"; Filename: "{app}\{#AppExe}"; WorkingDir: "{app}"; IconFilename: "{app}\{#AppExe}"
Name: "{autodesktop}\{#AppName}"; Filename: "{app}\{#AppExe}"; WorkingDir: "{app}"; IconFilename: "{app}\{#AppExe}"; Tasks: desktopicon

[Run]
Filename: "{app}\{#AppExe}"; Description: "启动 {#AppName}"; Flags: nowait postinstall skipifsilent

[UninstallDelete]
Type: filesandordirs; Name: "{app}\WebView2Cache"

[Code]
const
  WebView2Key = 'Microsoft\EdgeUpdate\Clients\{F3017226-FE2A-4295-8BDF-00C3A9A7E4C5}';

function HasWebView2(RootKey: Integer; const SubKey: String): Boolean;
var
  Version: String;
begin
  Version := '';
  Result := RegQueryStringValue(RootKey, SubKey, 'pv', Version) and
            (Version <> '') and (Version <> '0.0.0.0');
end;

function IsWebView2Installed: Boolean;
begin
  Result :=
    HasWebView2(HKLM, 'SOFTWARE\WOW6432Node\' + WebView2Key) or
    HasWebView2(HKLM, 'SOFTWARE\' + WebView2Key) or
    HasWebView2(HKCU, 'Software\' + WebView2Key);
end;

function InitializeSetup: Boolean;
begin
  Result := IsWebView2Installed;
  if not Result then
    MsgBox('未检测到 Microsoft Edge WebView2 运行时。' + #13#10 +
           '请先安装 WebView2 Runtime，再运行本安装程序。' + #13#10 +
           '下载地址：https://developer.microsoft.com/microsoft-edge/webview2/',
           mbError, MB_OK);
end;

function GetDefaultInstallDir(Param: String): String;
begin
  // Keep the large runtime/tool payload off the system drive by default.
  if DirExists('D:\') then
    Result := 'D:\VioletToolBox'
  else
    Result := ExpandConstant('{localappdata}\Programs\VioletToolBox');
end;
