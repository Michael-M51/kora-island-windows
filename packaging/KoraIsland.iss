; Kora Island installer (Inno Setup 6). One per-user install with the Kora Voice engine included; no admin rights.
; Build: powershell -File scripts\build-installer.ps1  (runs Build.cmd first, then ISCC).
#ifndef MyVersion
  #define MyVersion "0.3.3"
#endif
#ifndef MyPublishDir
  #define MyPublishDir "..\artifacts\win-x64"
#endif

[Setup]
AppId={{6C1E2B7A-4F0D-4E7B-9C35-8A6B3F2D1E90}
AppName=Kora Island
AppVersion={#MyVersion}
AppVerName=Kora Island {#MyVersion}
AppPublisher=Kora Island contributors
DefaultDirName={localappdata}\Programs\Kora Island
DefaultGroupName=Kora Island
DisableProgramGroupPage=yes
PrivilegesRequired=lowest
ArchitecturesAllowed=x64compatible
ArchitecturesInstallIn64BitMode=x64compatible
MinVersion=10.0.19041
OutputDir=..\artifacts
OutputBaseFilename=KoraIsland-Setup-{#MyVersion}
SetupIconFile=..\src\KoraIsland.App\Assets\KoraIsland.ico
UninstallDisplayIcon={app}\KoraIsland.exe
UninstallDisplayName=Kora Island
LicenseFile=..\LICENSE
Compression=lzma2/ultra64
SolidCompression=yes
WizardStyle=modern
; Restart Manager closes Kora before its files are replaced; PrepareToInstall below also stops Kora Voice.
CloseApplications=force
RestartApplications=no

[Tasks]
Name: "desktopicon"; Description: "Create a desktop shortcut"; Flags: unchecked
Name: "startup"; Description: "Start Kora Island when I sign in"

[InstallDelete]
; Before 0.3 the voice engine lived in a folder named after the project it was forked from.
Type: filesandordirs; Name: "{app}\handy"

[Files]
Source: "{#MyPublishDir}\*"; DestDir: "{app}"; Excludes: "*.pdb"; Flags: ignoreversion recursesubdirs createallsubdirs

[Icons]
Name: "{autoprograms}\Kora Island"; Filename: "{app}\KoraIsland.exe"
Name: "{userdesktop}\Kora Island"; Filename: "{app}\KoraIsland.exe"; Tasks: desktopicon

[Registry]
; The same value Kora's own "Start with Windows" setting writes, so the two stay in agreement.
Root: HKCU; Subkey: "Software\Microsoft\Windows\CurrentVersion\Run"; ValueType: string; ValueName: "KoraIsland"; ValueData: """{app}\KoraIsland.exe"""; Tasks: startup

[Run]
Filename: "{app}\KoraIsland.exe"; Description: "Start Kora Island"; Flags: nowait postinstall skipifsilent

[UninstallDelete]
; The translator's separate download (several GB) goes with the app; settings and other data stay.
Type: filesandordirs; Name: "{localappdata}\Kora\Island\translator"

[UninstallRun]
; Kora Island and Kora Voice, and only the copies running from this install.
Filename: "{sys}\WindowsPowerShell\v1.0\powershell.exe"; Parameters: "-NoProfile -Command ""Get-Process | Where-Object {{ $_.ProcessName -in 'KoraIsland', 'KoraVoice' -and $_.Path -like '{app}\*' } | Stop-Process -Force"""; Flags: runhidden; RunOnceId: "StopKora"

[Code]
// Kora Voice keeps running after Kora closes, and Restart Manager only closes programs whose own files are
// being replaced, so stop everything running from this install before its files change.
function PrepareToInstall(var NeedsRestart: Boolean): String;
var
  ResultCode: Integer;
begin
  Exec(ExpandConstant('{sys}\WindowsPowerShell\v1.0\powershell.exe'),
    '-NoProfile -Command "Get-Process | Where-Object { $_.Path -like ''' + ExpandConstant('{app}') + '\*'' } | Stop-Process -Force"',
    '', SW_HIDE, ewWaitUntilTerminated, ResultCode);
  Result := '';
end;

procedure CurUninstallStepChanged(CurUninstallStep: TUninstallStep);
begin
  if CurUninstallStep = usPostUninstall then
    // Startup may have been turned on from inside Kora rather than by this installer.
    RegDeleteValue(HKEY_CURRENT_USER, 'Software\Microsoft\Windows\CurrentVersion\Run', 'KoraIsland');
end;
