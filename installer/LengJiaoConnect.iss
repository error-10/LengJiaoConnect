#ifndef MyAppVersion
  #define MyAppVersion "3.4.0"
#endif
#ifndef PublishDir
  #define PublishDir "..\publish"
#endif
#ifndef OutputDir
  #define OutputDir "..\dist"
#endif

[Setup]
AppId={{B7D2B1F4-8F3E-4B1C-9D5E-1A6C8E2F4B90}
AppName=棱角互联
AppVerName=棱角互联 v{#MyAppVersion}
AppVersion={#MyAppVersion}
AppPublisher=一条橙鱼
AppPublisherURL=https://miqwq.com
AppSupportURL=https://github.com/error-10/LengJiaoConnect/issues
AppUpdatesURL=https://github.com/error-10/LengJiaoConnect/releases
DefaultDirName={autopf}\LengJiaoConnect
UsePreviousAppDir=yes
DefaultGroupName=棱角互联
AllowNoIcons=yes
PrivilegesRequired=lowest
PrivilegesRequiredOverridesAllowed=dialog
ArchitecturesAllowed=x64compatible
ArchitecturesInstallIn64BitMode=x64compatible
OutputDir={#OutputDir}
OutputBaseFilename=LengJiaoConnect-Setup-{#MyAppVersion}
SetupIconFile=..\Assets\app.ico
UninstallDisplayIcon={app}\LengJiaoConnect.exe
UninstallDisplayName=棱角互联
Compression=lzma2/max
SolidCompression=yes
WizardStyle=modern
DisableProgramGroupPage=yes
CloseApplications=yes
CloseApplicationsFilter=*.exe,*.dll
RestartApplications=no

[Languages]
Name: "en"; MessagesFile: "compiler:Default.isl"

[Messages]
SetupAppTitle=安装 - 棱角互联
SetupWindowTitle=安装 - 棱角互联 v{#MyAppVersion}
ButtonNext=下一步(&N) >
ButtonBack=< 上一步(&B)
ButtonInstall=立即安装(&I)
ButtonFinish=完成(&F)
ButtonCancel=取消
ButtonBrowse=浏览(&R)...
WelcomeLabel1=欢迎使用 棱角互联 安装向导
WelcomeLabel2=即将安装 棱角互联 v{#MyAppVersion} 到你的电脑。%n%n安装后，未来有新版本时可在软件内直接点击「立即一键更新」自动完成升级，所有配置与缓存均无损保留。
WizardSelectDir=选择安装位置
SelectDirDesc=选择 棱角互联 的安装目录。
SelectDirLabel3=安装程序将把 棱角互联 安装到以下文件夹中。
WizardSelectTasks=选择附加任务
SelectTasksDesc=请选择需要执行的附加任务。
SelectTasksLabel2=选择安装 棱角互联 时希望执行的附加操作：
WizardReady=准备就绪
ReadyLabel1=安装程序已准备好将 棱角互联 安装到你的电脑。
WizardInstalling=正在安装
InstallingLabel=正在安装 棱角互联，请稍候...
FinishedHeadingLabel=棱角互联 安装完成
FinishedLabelNoIcons=棱角互联 已成功安装到你的电脑。
FinishedLabel=棱角互联 已成功安装到你的电脑。你可以点击「完成」立即启动程序。
ClickFinish=点击「完成」退出安装向导。

[Tasks]
Name: "desktopicon"; Description: "创建桌面快捷方式"; GroupDescription: "附加快捷方式："

[Files]
Source: "{#PublishDir}\*"; DestDir: "{app}"; Flags: ignoreversion recursesubdirs createallsubdirs

[Icons]
Name: "{autoprograms}\棱角互联"; Filename: "{app}\LengJiaoConnect.exe"
Name: "{autodesktop}\棱角互联"; Filename: "{app}\LengJiaoConnect.exe"; Tasks: desktopicon

[Run]
Filename: "{app}\LengJiaoConnect.exe"; Description: "立即启动 棱角互联"; Flags: nowait postinstall skipifsilent
Filename: "{app}\LengJiaoConnect.exe"; Parameters: "--updated"; Flags: nowait skipifnotsilent

[Code]
function PrepareToInstall(var NeedsRestart: Boolean): String;
var
  ResultCode: Integer;
  AdbExe: String;
begin
  Result := '';
  // 确保正在退出或后台驻留的旧版主程序与同目录 adb 进程释放文件锁
  Exec(ExpandConstant('{sys}\taskkill.exe'), '/F /IM LengJiaoConnect.exe', '', SW_HIDE, ewWaitUntilTerminated, ResultCode);
  AdbExe := ExpandConstant('{app}\Tools\adb.exe');
  if FileExists(AdbExe) then
    Exec(AdbExe, 'kill-server', ExpandConstant('{app}\Tools'), SW_HIDE, ewWaitUntilTerminated, ResultCode);
  Sleep(400);
end;