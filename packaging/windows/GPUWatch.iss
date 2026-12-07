#ifndef AppVersion
  #define AppVersion "0.3.2"
#endif
#ifndef AppSourceDir
  #error AppSourceDir is required
#endif
#ifndef OutputDir
  #define OutputDir "..\..\dist"
#endif

[Setup]
AppId={{B968F133-B0AC-4AF6-BB97-61F79CB828D9}
AppName=GPU Watch
AppVersion={#AppVersion}
AppPublisher=stellablack528
AppPublisherURL=https://github.com/stellablack528/GPU-Watch
AppSupportURL=https://github.com/stellablack528/GPU-Watch/issues
AppUpdatesURL=https://github.com/stellablack528/GPU-Watch/releases
DefaultDirName={localappdata}\Programs\GPU Watch
DefaultGroupName={param:StartMenuFolder|GPU Watch}
UsePreviousGroup=no
DisableProgramGroupPage=yes
LicenseFile=..\..\LICENSE
OutputDir={#OutputDir}
OutputBaseFilename=GPUWatch-v{#AppVersion}-Windows-x64-Setup
SetupIconFile=..\..\src\GpuWatch.App\Assets\gpu-watch.ico
UninstallDisplayName=GPU Watch
UninstallDisplayIcon={app}\GPUWatch.exe
PrivilegesRequired=lowest
ArchitecturesAllowed=x64compatible
ArchitecturesInstallIn64BitMode=x64compatible
MinVersion=10.0.22000
Compression=lzma2/normal
SolidCompression=yes
WizardStyle=modern
CloseApplications=yes
RestartApplications=no
AppMutex=Local\GPUWatch-0.1
VersionInfoVersion={#AppVersion}.0
VersionInfoDescription=GPU Watch Windows Installer
VersionInfoProductName=GPU Watch

[Languages]
Name: "chinesesimplified"; MessagesFile: "Languages\ChineseSimplified.isl"
Name: "english"; MessagesFile: "compiler:Default.isl"

[Tasks]
Name: "desktopicon"; Description: "{cm:CreateDesktopIcon}"; GroupDescription: "{cm:AdditionalIcons}"; Flags: checkedonce

[Files]
Source: "{#AppSourceDir}\*"; DestDir: "{app}"; Flags: ignoreversion recursesubdirs createallsubdirs

[Icons]
Name: "{group}\GPU Watch"; Filename: "{app}\GPUWatch.exe"; WorkingDir: "{app}"; AppUserModelID: "stellablack528.GPUWatch"
Name: "{autodesktop}\GPU Watch"; Filename: "{app}\GPUWatch.exe"; WorkingDir: "{app}"; Tasks: desktopicon; AppUserModelID: "stellablack528.GPUWatch"

[Run]
Filename: "{app}\GPUWatch.exe"; Description: "{cm:LaunchProgram,GPU Watch}"; WorkingDir: "{app}"; Flags: nowait postinstall skipifsilent

; Recording data lives outside {app}, in %LOCALAPPDATA%\GPUWatch.
; No [UninstallDelete] entry: upgrade/uninstall never removes those recordings.
