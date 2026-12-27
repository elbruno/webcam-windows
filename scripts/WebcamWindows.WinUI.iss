[Setup]
AppId={{C27BA392-F293-4E08-8582-0E635E52074D}
AppName=Webcam Viewer (WinUI Preview)
AppVersion={#AppVersion}
VersionInfoVersion={#AppVersion}
AppPublisher=ElBruno
AppPublisherURL=https://github.com/elbruno/webcam-windows
AppSupportURL=https://github.com/elbruno/webcam-windows/issues
DefaultDirName={localappdata}\Programs\WebcamWindows.WinUI
DisableProgramGroupPage=yes
PrivilegesRequired=lowest
MinVersion=10.0.26100
#if TargetArchitecture == "arm64"
ArchitecturesAllowed=arm64
ArchitecturesInstallIn64BitMode=arm64
#else
ArchitecturesAllowed=x64os
ArchitecturesInstallIn64BitMode=x64os
#endif
OutputBaseFilename=WebcamWindows.WinUI-{#AppVersion}-win-{#TargetArchitecture}-setup
SetupIconFile={#PayloadDir}\webcam_78357.ico
UninstallDisplayName=Webcam Viewer (WinUI Preview)
UninstallDisplayIcon={app}\WebcamWindows.WinUI.exe
CloseApplications=yes
RestartApplications=no
Compression=lzma2
SolidCompression=yes
WizardStyle=modern

[Files]
Source: "{#PayloadDir}\*"; DestDir: "{app}"; Flags: ignoreversion recursesubdirs

[Icons]
Name: "{userprograms}\Webcam Viewer (WinUI Preview)"; Filename: "{app}\WebcamWindows.WinUI.exe"; WorkingDir: "{app}"
