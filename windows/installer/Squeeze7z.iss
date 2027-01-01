; Inno Setup 6 (6.3 or later) script of the Squeeze7z installer. windows\scripts\build.ps1 compiles it:
;   ISCC /DAppVersion=1.2.3 /DNumericVersion=1.2.3 /DSourceDir=<staged folder> /O<output folder> Squeeze7z.iss
; It installs for the current user, without administrator rights.

#ifndef AppVersion
  #error AppVersion is not defined (use windows\scripts\build.ps1)
#endif
#ifndef NumericVersion
  #define NumericVersion AppVersion
#endif
#ifndef SourceDir
  #define SourceDir "..\..\build\windows\Squeeze7z"
#endif

[Setup]
; Never change AppId: updates find the installed copy with it.
AppId={{42A11B58-52E7-4902-A431-B50DC65CACD2}
AppName=Squeeze7z
AppVersion={#AppVersion}
AppVerName=Squeeze7z {#AppVersion}
AppPublisher=Zermat
AppPublisherURL=https://github.com/Camponotus-vagus/Squeeze7z
AppSupportURL=https://github.com/Camponotus-vagus/Squeeze7z/issues
AppUpdatesURL=https://github.com/Camponotus-vagus/Squeeze7z/releases
VersionInfoVersion={#NumericVersion}
; The app compares the product version of a downloaded Setup with the version in the feed.
; VersionInfoProductVersion takes numbers only; the text version is the full one.
VersionInfoProductVersion={#NumericVersion}
VersionInfoProductTextVersion={#AppVersion}
DefaultDirName={autopf}\Squeeze7z
DisableProgramGroupPage=yes
PrivilegesRequired=lowest
ArchitecturesAllowed=x64compatible
ArchitecturesInstallIn64BitMode=x64compatible
MinVersion=10.0.22000
LicenseFile=..\..\LICENSE
SetupIconFile=..\App\Assets\AppIcon.ico
UninstallDisplayIcon={app}\Squeeze7z.exe
UninstallDisplayName=Squeeze7z
WizardStyle=modern
Compression=lzma2/max
SolidCompression=yes
CloseApplications=yes
OutputBaseFilename=Squeeze7z-{#AppVersion}-Setup

[Languages]
Name: "english"; MessagesFile: "compiler:Default.isl"
Name: "italian"; MessagesFile: "compiler:Languages\Italian.isl"

[Tasks]
Name: "desktopicon"; Description: "{cm:CreateDesktopIcon}"; GroupDescription: "{cm:AdditionalIcons}"; Flags: unchecked

[Files]
Source: "{#SourceDir}\*"; DestDir: "{app}"; Flags: ignoreversion recursesubdirs createallsubdirs

[Icons]
Name: "{autoprograms}\Squeeze7z"; Filename: "{app}\Squeeze7z.exe"
Name: "{autodesktop}\Squeeze7z"; Filename: "{app}\Squeeze7z.exe"; Tasks: desktopicon
; "Send to" passes every selected file and folder to one Squeeze7z.
Name: "{usersendto}\Squeeze7z"; Filename: "{app}\Squeeze7z.exe"

[Run]
Filename: "{app}\Squeeze7z.exe"; Description: "{cm:LaunchProgram,Squeeze7z}"; Flags: nowait postinstall skipifsilent
; The app updates itself with a silent Setup and /RELAUNCH=1.
Filename: "{app}\Squeeze7z.exe"; Flags: nowait; Check: RelaunchRequested

; Uninstalling removes what was installed. The settings of the user are kept.

[Code]
function RelaunchRequested: Boolean;
begin
  Result := WizardSilent and (ExpandConstant('{param:RELAUNCH|0}') = '1');
end;

// An update is started by the running app, which then quits: give it up to 30 s to do so.
// The app holds the mutex Squeeze7zApp while it runs.
function InitializeSetup: Boolean;
var
  Waited: Integer;
begin
  if WizardSilent then
  begin
    Waited := 0;
    while CheckForMutexes('Squeeze7zApp') and (Waited < 30000) do
    begin
      Sleep(250);
      Waited := Waited + 250;
    end;
  end;
  // Still open (another window, maybe with a job running): change nothing.
  Result := not (WizardSilent and CheckForMutexes('Squeeze7zApp'));
end;
