; Built by Package-Windows.ps1, which passes AppVersion, SourceDir and OutputDir.
[Setup]
; Never change AppId. Windows uses it to recognize an update.
AppId={{6B0C1A57-2E0B-4C1B-9E0D-6A1F4D0C7B21}
AppName=Blackjack Simulator
AppVersion={#AppVersion}
AppVerName=Blackjack Simulator {#AppVersion}
AppPublisher=the-coder-joe
AppPublisherURL=https://github.com/the-coder-joe/Blackjack-Simulator
VersionInfoVersion={#AppVersion}
; Installs for the current user only, so no administrator password is needed.
; Saved results live elsewhere, in %LOCALAPPDATA%\BlackjackSimulator, and uninstalling leaves them.
PrivilegesRequired=lowest
DefaultDirName={autopf}\Blackjack Simulator
DisableProgramGroupPage=yes
DisableDirPage=yes
ArchitecturesAllowed=x64compatible
ArchitecturesInstallIn64BitMode=x64compatible
MinVersion=10.0
WizardStyle=modern
SetupIconFile=..\src\Blackjack.Desktop\Assets\app.ico
UninstallDisplayIcon={app}\Blackjack.Desktop.exe
Compression=lzma2/max
SolidCompression=yes
CloseApplications=yes
OutputDir={#OutputDir}
OutputBaseFilename=BlackjackSimulator-Setup

[Tasks]
Name: desktopicon; Description: "Add a desktop shortcut"

[InstallDelete]
; Clear the previous version's libraries so none are left behind.
Type: files; Name: "{app}\*.dll"

[Files]
Source: "{#SourceDir}\*"; DestDir: "{app}"; Flags: ignoreversion recursesubdirs

[Icons]
Name: "{autoprograms}\Blackjack Simulator"; Filename: "{app}\Blackjack.Desktop.exe"
Name: "{autodesktop}\Blackjack Simulator"; Filename: "{app}\Blackjack.Desktop.exe"; Tasks: desktopicon

[Run]
Filename: "{app}\Blackjack.Desktop.exe"; Description: "Open Blackjack Simulator"; Flags: nowait postinstall skipifsilent
