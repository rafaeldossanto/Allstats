; The Mystats installer: build it with build.ps1, which first publishes the app to out\app.

#define AppName "Mystats"
#define AppExe "Mystats.App.exe"
; The version comes from the build (the release tag) and never lives in this file: build.ps1 passes it in.
#ifndef AppVersion
  #error Build with build.ps1, which passes the version with /DAppVersion=.
#endif
#ifndef AppPublisher
  #define AppPublisher "Mystats"
#endif

[Setup]
; The AppId of the installer from when the app was called Cockpit, kept by Allstats: installing Mystats upgrades an
; Allstats or Cockpit install in place (one entry in Apps). The code below moves it to the new folder and replaces the old
; shortcuts.
AppId={{E88AFA5F-4456-47D3-8A12-0A92141BA2B1}
AppName={#AppName}
AppVersion={#AppVersion}
AppPublisher={#AppPublisher}
AppComments={cm:AppDescription}
; Per user, no administrator: %LOCALAPPDATA%\Programs\Mystats.
PrivilegesRequired=lowest
DefaultDirName={autopf}\{#AppName}
; Never reuse the folder of an earlier install: an Allstats install lived in {autopf}\Allstats, a Cockpit one in
; {autopf}\Cockpit.
UsePreviousAppDir=no
DisableDirPage=yes
DisableProgramGroupPage=yes
OutputDir=dist
OutputBaseFilename=Mystats-Setup
UninstallDisplayIcon={app}\{#AppExe}
UninstallDisplayName={#AppName}
ArchitecturesAllowed=x64compatible
ArchitecturesInstallIn64BitMode=x64compatible
Compression=lzma2/max
SolidCompression=yes
WizardStyle=modern
; The window only hides in the tray on close; the code below ends the process instead.
CloseApplications=no
LanguageDetectionMethod=uilanguage
ShowLanguageDialog=no
UsePreviousLanguage=no

[Languages]
Name: "en"; MessagesFile: "compiler:Default.isl"
Name: "ptbr"; MessagesFile: "compiler:Languages\BrazilianPortuguese.isl"

[CustomMessages]
en.AppDescription=Finance, AI usage, sites and health in one panel
ptbr.AppDescription=Finanças, uso de IA, sites e saúde num painel só
en.StartWithWindows=Open with Windows (starts hidden in the tray)
ptbr.StartWithWindows=Abrir com o Windows (inicia escondido na bandeja)
en.OpenNow=Open Mystats now
ptbr.OpenNow=Abrir o Mystats agora
en.AskRemoveData=Also delete the local Mystats settings and files in:%n%n%1%n%nThe database (MongoDB) and the credentials in the Windows Credential Manager are not touched. Delete the local files?
ptbr.AskRemoveData=Apagar também as configurações e os arquivos locais do Mystats em:%n%n%1%n%nO banco (MongoDB) e as credenciais do Gerenciador de Credenciais do Windows não são mexidos. Apagar os arquivos locais?

[Tasks]
; Off unless ticked. It makes the same shortcut the app's own "open with Windows" switch makes.
Name: "startup"; Description: "{cm:StartWithWindows}"; Flags: unchecked

[Files]
Source: "out\app\*"; DestDir: "{app}"; Flags: ignoreversion recursesubdirs createallsubdirs

[Icons]
Name: "{userprograms}\{#AppName}"; Filename: "{app}\{#AppExe}"; Comment: "{cm:AppDescription}"
; The very shortcut the app creates (Startup\Mystats.lnk, started with --tray), so the switch in Settings sees it.
Name: "{userstartup}\{#AppName}"; Filename: "{app}\{#AppExe}"; Parameters: "--tray"; Tasks: startup

[Run]
Filename: "{app}\{#AppExe}"; Description: "{cm:OpenNow}"; Flags: nowait postinstall skipifsilent
; An update from the app runs silently with /RELAUNCH=1: the new version opens when it is done.
Filename: "{app}\{#AppExe}"; Flags: nowait; Check: IsRelaunch

[InstallDelete]
; The Start menu shortcuts from when the app was called Allstats or Cockpit.
Type: files; Name: "{userprograms}\Allstats.lnk"
Type: files; Name: "{userprograms}\Cockpit.lnk"

[UninstallDelete]
; The startup shortcut, also when the app made it rather than this installer.
Type: files; Name: "{userstartup}\{#AppName}.lnk"

[Code]
// The app's own update asks for the new version to open at the end (see Updater.InstallerArguments).
function IsRelaunch(): Boolean;
begin
  Result := ExpandConstant('{param:RELAUNCH|0}') = '1';
end;

// The names the app had before, the newest first. Their installs are replaced by this one.
const
  FormerNameCount = 2;

function FormerName(Index: Integer): String;
begin
  case Index of
    0: Result := 'Allstats';
  else
    Result := 'Cockpit';
  end;
end;

// The window only hides on close, so end the process to let its files be replaced.
procedure QuitRunningApp();
var
  Code: Integer;
  I: Integer;
begin
  Exec(ExpandConstant('{sys}\taskkill.exe'), '/F /IM {#AppExe}', '', SW_HIDE, ewWaitUntilTerminated, Code);
  // The same app under its former names, when this install replaces it.
  for I := 0 to FormerNameCount - 1 do
    Exec(ExpandConstant('{sys}\taskkill.exe'), '/F /IM ' + FormerName(I) + '.App.exe', '', SW_HIDE, ewWaitUntilTerminated, Code);
  Sleep(500);
end;

function PrepareToInstall(var NeedsRestart: Boolean): String;
begin
  QuitRunningApp();
  Result := '';
end;

// After installing over an Allstats or Cockpit install: keep "open with Windows" on under the new name and remove the old
// program folders (only when they hold the old app). The settings, data and vault entries are carried over by the app
// itself on its first start, which copies them and leaves the originals.
procedure CurStepChanged(CurStep: TSetupStep);
var
  I: Integer;
  Former: String;
  OldStartup: String;
  OldApp: String;
begin
  if CurStep = ssPostInstall then
  begin
    for I := 0 to FormerNameCount - 1 do
    begin
      Former := FormerName(I);
      OldStartup := ExpandConstant('{userstartup}\') + Former + '.lnk';
      if FileExists(OldStartup) then
      begin
        CreateShellLink(ExpandConstant('{userstartup}\{#AppName}.lnk'), '{#AppName}', ExpandConstant('{app}\{#AppExe}'), '--tray', ExpandConstant('{app}'), '', 0, SW_SHOWNORMAL);
        DeleteFile(OldStartup);
      end;

      OldApp := ExpandConstant('{autopf}\') + Former;
      if FileExists(OldApp + '\' + Former + '.App.exe') then
        DelTree(OldApp, True, True, True);
    end;
  end;
end;

procedure CurUninstallStepChanged(CurUninstallStep: TUninstallStep);
var
  Data: String;
begin
  if CurUninstallStep = usUninstall then
    QuitRunningApp();

  // Uninstalling never deletes the user's data by itself. A silent uninstall keeps everything; an interactive one asks,
  // and "No" (keep) is the default button. The database and the credential vault are never touched.
  if (CurUninstallStep = usPostUninstall) and (not UninstallSilent()) then
  begin
    Data := ExpandConstant('{localappdata}\Mystats');
    if DirExists(Data) then
      if MsgBox(FmtMessage(CustomMessage('AskRemoveData'), [Data]), mbConfirmation, MB_YESNO or MB_DEFBUTTON2) = IDYES then
        DelTree(Data, True, True, True);
  end;
end;
