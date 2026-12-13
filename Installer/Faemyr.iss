#ifndef AppVersion
  #error AppVersion must be supplied by build-installer.ps1
#endif
#ifndef PayloadDir
  #error PayloadDir must be supplied by build-installer.ps1
#endif
#ifndef ReleaseDir
  #error ReleaseDir must be supplied by build-installer.ps1
#endif

[Setup]
AppId={{143BE633-E847-4713-BCF1-23517D58B46E}
AppName=Faemyr
AppVersion={#AppVersion}
AppPublisher=Faemyr
AppPublisherURL=https://github.com/berkcankara/FAEMYR
AppSupportURL=https://github.com/berkcankara/FAEMYR/issues
AppCopyright=© 2026 Berkcan Kara. All rights reserved.
LicenseFile={#PayloadDir}\LICENSE.txt
DefaultDirName={localappdata}\Programs\Faemyr
DefaultGroupName=Faemyr
PrivilegesRequired=lowest
ArchitecturesAllowed=x64compatible
ArchitecturesInstallIn64BitMode=x64compatible
MinVersion=10.0.17763
DisableWelcomePage=yes
DisableDirPage=no
DisableProgramGroupPage=yes
DisableReadyPage=yes
ShowLanguageDialog=no
LanguageDetectionMethod=uilanguage
WizardStyle=modern
SetupIconFile=..\Source\Assets\Faemyr.ico
UninstallDisplayIcon={app}\Faemyr-brand-v2.ico
OutputDir={#ReleaseDir}
#ifdef TestBuild
; Not a release asset: no updater looks for this name.
OutputBaseFilename=Faemyr-{#AppVersion}-Windows-x64-Setup-TEST
#else
OutputBaseFilename=Faemyr-{#AppVersion}-Windows-x64-Setup
#endif
Compression=lzma2/fast
SolidCompression=yes
CloseApplications=yes
CloseApplicationsFilter=Faemyr.exe,Lyra.exe
RestartApplications=no
UsePreviousTasks=yes
SetupLogging=yes
#ifdef TestBuild
CreateUninstallRegKey=no
#else
SetupMutex=Faemyr.Setup
#endif
#ifdef Sign
SignTool=faemyrsign
SignedUninstaller=yes
#endif

[Languages]
Name: "english"; MessagesFile: "compiler:Default.isl"
Name: "turkish"; MessagesFile: "compiler:Languages\Turkish.isl"

[CustomMessages]
english.Shortcuts=Shortcuts:
english.StartMenuShortcut=Create a Start menu shortcut
english.DesktopShortcut=Create a desktop shortcut
english.Launch=Open Faemyr
turkish.Shortcuts=Kısayollar:
turkish.StartMenuShortcut=Başlat menüsü kısayolu oluştur
turkish.DesktopShortcut=Masaüstü kısayolu oluştur
turkish.Launch=Faemyr'i aç
english.UpdateDirectoryMismatch=The update must use the registered Faemyr installation directory.
turkish.UpdateDirectoryMismatch=Güncelleme, Faemyr'in kayıtlı kurulum klasörünü kullanmalıdır.

[Tasks]
Name: "startmenu"; Description: "{cm:StartMenuShortcut}"; GroupDescription: "{cm:Shortcuts}"
Name: "desktopicon"; Description: "{cm:DesktopShortcut}"; GroupDescription: "{cm:Shortcuts}"

[Files]
Source: "{#PayloadDir}\*"; DestDir: "{app}"; Flags: ignoreversion recursesubdirs createallsubdirs
; Keep existing shortcuts/pins working on upgrades without shipping the old application.
Source: "{#PayloadDir}\Faemyr.exe"; DestDir: "{app}"; DestName: "Lyra.exe"; Flags: ignoreversion; Check: IsLegacyInstall

[InstallDelete]
Type: files; Name: "{app}\Lyra.dll"; Check: IsLegacyInstall
Type: files; Name: "{app}\Lyra.deps.json"; Check: IsLegacyInstall
Type: files; Name: "{app}\Lyra.runtimeconfig.json"; Check: IsLegacyInstall
Type: files; Name: "{app}\Lyra.pdb"; Check: IsLegacyInstall
; Up to 0.10.55 the bundled FFmpeg was a GPLv3 build; its licence text no longer applies.
Type: files; Name: "{app}\licenses\FFmpeg-LICENSE.txt"

[Icons]
#ifndef TestBuild
Name: "{userprograms}\Faemyr\Faemyr"; Filename: "{app}\Faemyr.exe"; WorkingDir: "{app}"; IconFilename: "{app}\Faemyr-brand-v2.ico"; Tasks: startmenu
Name: "{userdesktop}\Faemyr"; Filename: "{app}\Faemyr.exe"; WorkingDir: "{app}"; IconFilename: "{app}\Faemyr-brand-v2.ico"; Tasks: desktopicon
#endif

[Run]
Filename: "{app}\Faemyr.exe"; Description: "{cm:Launch}"; Flags: nowait postinstall skipifsilent
; An update started from inside Faemyr runs this setup silently with /RELAUNCH
; and opens Faemyr again when it has finished.
Filename: "{app}\Faemyr.exe"; Flags: nowait; Check: RelaunchAfterUpdate

; There is deliberately no recursive uninstall-delete rule: the data folder
; is created by Faemyr, never shipped here, and retained on upgrade/uninstall.

[Code]
function IsLegacyInstall: Boolean;
begin
  Result := FileExists(ExpandConstant('{app}\Lyra.exe'));
end;

function RelaunchAfterUpdate: Boolean;
var
  I: Integer;
begin
  Result := False;
  if not WizardSilent then Exit;
  for I := 1 to ParamCount do
    if CompareText(ParamStr(I), '/RELAUNCH') = 0 then Result := True;
end;

function SupervisedUpdate: Boolean;
var
  I: Integer;
begin
  Result := False;
  for I := 1 to ParamCount do
    if CompareText(ParamStr(I), '/FAEMYRUPDATE=1') = 0 then Result := True;
end;

function PrepareToInstall(var NeedsRestart: Boolean): String;
var
  TargetDir: String;
#ifndef TestBuild
  RegisteredDir: String;
#endif
begin
  Result := '';
  if not (SupervisedUpdate or RelaunchAfterUpdate) then Exit;
  TargetDir := RemoveBackslashUnlessRoot(ExpandConstant('{app}'));
  if not FileExists(TargetDir + '\Faemyr.exe') or
     not FileExists(TargetDir + '\Faemyr.dll') or
     not FileExists(TargetDir + '\unins000.exe') then begin
    Result := CustomMessage('UpdateDirectoryMismatch');
    Exit;
  end;
#ifndef TestBuild
  if (not RegQueryStringValue(HKCU, 'Software\Microsoft\Windows\CurrentVersion\Uninstall\{143BE633-E847-4713-BCF1-23517D58B46E}_is1',
      'InstallLocation', RegisteredDir)) or
      (CompareText(RemoveBackslashUnlessRoot(RegisteredDir), TargetDir) <> 0) then
    Result := CustomMessage('UpdateDirectoryMismatch');
#endif
end;

#ifdef TestBuild
function InitializeSetup: Boolean;
begin
  Result := GetEnv('FAEMYR_UPDATE_TEST_CANCEL_SETUP') <> '1';
end;
#endif
