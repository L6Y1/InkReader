; =============================================================
; 墨阅 InkReader v1.0 安装包脚本 (Inno Setup 6)
; 用法：安装 Inno Setup 6 后执行  build-installer.bat
; =============================================================

#define MyAppName "墨阅 InkReader"
#ifndef MyAppVersion
  #define MyAppVersion "1.0.0"
#endif
#define MyAppPublisher "InkReader"
#define MyAppExeName "InkReader.App.exe"

[Setup]
AppId={{8F3A2C71-4B1E-4D9A-9C6E-INKREADER10}
AppName={#MyAppName}
AppVersion={#MyAppVersion}
AppPublisher={#MyAppPublisher}
DefaultDirName={autopf}\InkReader
DefaultGroupName=墨阅 InkReader
DisableProgramGroupPage=yes
; 输出
OutputDir=..\artifacts\installer
OutputBaseFilename=InkReader-Setup-{#MyAppVersion}
Compression=lzma2/ultra64
SolidCompression=yes
; 界面
WizardStyle=modern
SetupIconFile=..\src\InkReader.App\Assets\app.ico
; 权限：为当前用户安装即可（数据库在 %LOCALAPPDATA%，无需管理员）
PrivilegesRequired=lowest
PrivilegesRequiredOverridesAllowed=dialog
; 架构
ArchitecturesAllowed=x64compatible
ArchitecturesInstallIn64BitMode=x64compatible
; 卸载
UninstallDisplayIcon={app}\{#MyAppExeName}

[Languages]
Name: "chinesesimplified"; MessagesFile: "compiler:Languages\ChineseSimplified.isl"

[Tasks]
Name: "desktopicon"; Description: "创建桌面快捷方式"; GroupDescription: "附加图标:"; Flags: unchecked

[Files]
; 发布产物（单文件 exe + pdb 不装，调试用）
Source: "..\artifacts\publish\{#MyAppExeName}"; DestDir: "{app}"; Flags: ignoreversion

[Icons]
Name: "{group}\墨阅 InkReader"; Filename: "{app}\{#MyAppExeName}"
Name: "{commondesktop}\墨阅 InkReader"; Filename: "{app}\{#MyAppExeName}"; Tasks: desktopicon

[Run]
Filename: "{app}\{#MyAppExeName}"; Description: "立即运行墨阅 InkReader"; Flags: nowait postinstall skipifsilent
