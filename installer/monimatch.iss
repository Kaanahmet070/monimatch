; The Windows installer. Build it with installer\build.ps1 (Inno Setup 6). Per user, no administrator: the app itself
; never needs one to start, and what it changes on a screen is per user too.
#define AppName "Monimatch"
#ifndef AppVersion
  #error Build with installer\build.ps1, which passes the version from Directory.Build.props.
#endif
#define AppExe "SoftColorCalibrator.exe"

[Setup]
; Never change AppId: it is how an update finds the version before it.
AppId={{0C3C0C52-6E0B-4B0B-9C5E-5B7A3C1E7D21}
AppName={#AppName}
AppVersion={#AppVersion}
AppVerName={#AppName} {#AppVersion}
AppPublisher={#AppName}
VersionInfoVersion={#AppVersion}
DefaultDirName={localappdata}\Programs\Monimatch
DisableProgramGroupPage=yes
DisableWelcomePage=no
PrivilegesRequired=lowest
ArchitecturesAllowed=x64compatible
ArchitecturesInstallIn64BitMode=x64compatible
MinVersion=10.0.22000
AppMutex=SoftColorCalibrator.App
CloseApplications=no
; Files that were already replaced are not brought back, so a cancelled copy would leave a mix of two versions.
AllowCancelDuringInstall=no
WizardStyle=modern
SetupIconFile=..\src\SoftCal.App\Assets\logo.ico
UninstallDisplayIcon={app}\{#AppExe}
OutputDir=..\artifacts\installer
OutputBaseFilename=Monimatch-Kurulum-{#AppVersion}
Compression=lzma2/max
SolidCompression=yes

[Languages]
; The languages the app speaks. Windows' own language is preselected.
Name: "tr"; MessagesFile: "compiler:Languages\Turkish.isl"
Name: "en"; MessagesFile: "compiler:Default.isl"
Name: "de"; MessagesFile: "compiler:Languages\German.isl"
Name: "es"; MessagesFile: "compiler:Languages\Spanish.isl"

[CustomMessages]
tr.Remains=Renk düzeltmesi yüklü bir ekran şu anda bağlı değil ya da kaydı okunamıyor.%n%nKaldırma şimdi sürerse o ekrandaki düzeltme kalır. Ekranı bağlayıp yeniden denemek için Hayır de. Yine de kaldırılsın mı?
en.Remains=A corrected screen is not connected now, or its record cannot be read.%n%nIf you go on, that screen keeps its correction. To connect it and try again, answer No. Uninstall anyway?
de.Remains=Ein korrigierter Bildschirm ist gerade nicht angeschlossen oder sein Eintrag ist nicht lesbar.%n%nWenn du fortfährst, behält dieser Bildschirm seine Korrektur. Um ihn anzuschließen und es erneut zu versuchen, antworte mit Nein. Trotzdem deinstallieren?
es.Remains=Una pantalla corregida no está conectada ahora o no se puede leer su registro.%n%nSi continúas, esa pantalla conservará su corrección. Para conectarla e intentarlo de nuevo, responde No. ¿Desinstalar de todos modos?
tr.NotAll=Bir ekranın renk düzeltmesi tamamen geri alınamadı. Renkler farklı kalırsa oturumu kapatıp aç; olmazsa Windows ayarlarında Renk yönetimi bölümünden profili kaldır.
en.NotAll=The color correction of a screen could not be taken back completely. If its colors stay different, sign out and in; if that does not help, remove the profile under Color management in Windows settings.
de.NotAll=Die Farbkorrektur eines Bildschirms konnte nicht vollständig zurückgenommen werden. Wenn die Farben anders bleiben, melde dich ab und wieder an; hilft das nicht, entferne das Profil in den Windows-Einstellungen unter Farbverwaltung.
es.NotAll=No se pudo deshacer por completo la corrección de color de una pantalla. Si los colores siguen distintos, cierra la sesión y vuelve a entrar; si no basta, quita el perfil en Administración del color, en la configuración de Windows.
tr.Busy=Monimatch'in arka plandaki parçası kapanmadı. Bilgisayarı yeniden başlatıp kurulumu tekrar aç.
en.Busy=Monimatch's background part did not close. Restart the PC and open this installer again.
de.Busy=Der Hintergrundteil von Monimatch wurde nicht beendet. Starte den PC neu und öffne diese Installation noch einmal.
es.Busy=La parte de Monimatch que funciona en segundo plano no se cerró. Reinicia el PC y vuelve a abrir este instalador.

[Tasks]
Name: "desktopicon"; Description: "{cm:CreateDesktopIcon}"

[InstallDelete]
; Shortcuts of the trial build that carried an earlier name.
Type: files; Name: "{autodesktop}\Renkdaş.lnk"
Type: files; Name: "{autoprograms}\Renkdaş.lnk"
; The app's own files are not deleted first: if the copy then failed, nothing would be left to run. A file a newer
; version dropped stays behind unused (the app loads only what its .deps.json names).

[Files]
Source: "..\artifacts\app\*"; DestDir: "{app}"; Excludes: "*.pdb,createdump.exe"; Flags: ignoreversion recursesubdirs
Source: "..\LICENSE"; DestDir: "{app}"; DestName: "LICENSE.txt"; Flags: ignoreversion
Source: "..\THIRD-PARTY-NOTICES.md"; DestDir: "{app}"; Flags: ignoreversion

[Icons]
Name: "{autoprograms}\{#AppName}"; Filename: "{app}\{#AppExe}"
Name: "{autodesktop}\{#AppName}"; Filename: "{app}\{#AppExe}"; Tasks: desktopicon

[Run]
Filename: "{app}\{#AppExe}"; Description: "{cm:LaunchProgram,{#AppName}}"; Flags: nowait postinstall skipifsilent

[Code]
var
  LoaderStopped: Boolean;

// The loader runs from the program folder and keeps its files in use. Only 1 means "still running": an app that cannot
// even start (a damaged one) must not keep the installer that would repair it from running.
function PrepareToInstall(var NeedsRestart: Boolean): String;
var
  Code: Integer;
begin
  Result := '';
  if FileExists(ExpandConstant('{app}\{#AppExe}')) then
  begin
    LoaderStopped := True;
    if Exec(ExpandConstant('{app}\{#AppExe}'), '--stop-loader', '', SW_HIDE, ewWaitUntilTerminated, Code) and (Code = 1) then
      Result := CustomMessage('Busy');
  end;
end;

// However this ends (done, failed, silent, "launch" unticked), the corrections stay loaded. What is started is what the
// app put in the startup list, as Windows does at sign-in: that can be another copy, whose loader was stopped as well.
// A second loader, or one with nothing to load, ends by itself.
procedure DeinitializeSetup();
var
  Command, LoaderExe: String;
  Code: Integer;
begin
  if not LoaderStopped or not RegQueryStringValue(HKCU, 'Software\Microsoft\Windows\CurrentVersion\Run', 'SoftColorCalibrator.Loader', Command) then
    Exit;
  Code := Pos('" --load-calibrations', Command);
  if (Code < 3) or (Command[1] <> '"') then
    Exit;
  LoaderExe := Copy(Command, 2, Code - 2);
  if FileExists(LoaderExe) then
    Exec(LoaderExe, '--load-calibrations', '', SW_HIDE, ewNoWait, Code);
end;

// The app opens in the language chosen here, unless one was chosen before.
procedure CurStepChanged(CurStep: TSetupStep);
var
  Folder: String;
begin
  if CurStep = ssPostInstall then
  begin
    Folder := ExpandConstant('{localappdata}\SoftColorCalibrator');
    if not FileExists(Folder + '\language.txt') and ForceDirectories(Folder) then
      SaveStringToFile(Folder + '\language.txt', ActiveLanguage(), False);
  end;
end;

function App(Verb: String): Boolean;
var
  Code: Integer;
begin
  Result := Exec(ExpandConstant('{app}\{#AppExe}'), Verb, '', SW_HIDE, ewWaitUntilTerminated, Code) and (Code = 0);
end;

// Nothing is changed yet here: Windows' own "are you sure" question comes after this one.
function InitializeUninstall(): Boolean;
begin
  Result := App('--can-remove-calibrations') or
    (SuppressibleMsgBox(CustomMessage('Remains'), mbConfirmation, MB_YESNO or MB_DEFBUTTON2, IDYES) = IDYES);
end;

// Takes the corrections back after the user said yes, while the app that can do it is still here.
procedure CurUninstallStepChanged(CurUninstallStep: TUninstallStep);
begin
  if (CurUninstallStep = usUninstall) and not App('--remove-calibrations') then
    SuppressibleMsgBox(CustomMessage('NotAll'), mbInformation, MB_OK, IDOK);
end;
