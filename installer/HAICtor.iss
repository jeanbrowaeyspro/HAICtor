; Installeur Windows de HAICtor (Inno Setup 6.3 ou plus).
;
; Compilation (publier.cmd à la racine, qui appelle build\Construire.ps1 à chaque version) :
;   ISCC.exe /DAppVersion=0.0.1 /DSourceDir=..\publish installer\HAICtor.iss
;   AppVersion : numéro de Versions.props, X.Y.n (essai) ou X.Y.0 (livraison).
;
; - Installation par utilisateur, sans droits administrateur (%LOCALAPPDATA%\Programs\HAICtor).
; - .NET 10 Desktop Runtime téléchargé et installé avant HAICtor s'il manque (Windows demande alors
;   l'autorisation administrateur, propre à l'installeur de Microsoft).
; - Claude Code recherché : s'il manque, la dernière page l'indique (HAICtor propose de l'installer
;   depuis son écran des prérequis).
; - Mise à jour lancée par HAICtor, sans question mais avec la fenêtre de progression : HAICtor-Setup-x.y.z.exe
;   /SILENT /SUPPRESSMSGBOXES /NORESTART /LAUNCH=1 (relance HAICtor à la fin).
; - Icône du bureau : jamais recréée par une mise à jour si l'utilisateur l'a supprimée (DesktopIconWanted,
;   case décochée sur une installation existante sans icône).
; - Remplace l'ancien HAIC (OldAppGuid) : désinstallé avant l'installation, ses dossiers de données gardés,
;   puis déplacés vers ceux de HAICtor par HAICtor lui-même au premier démarrage (LegacyDataMigration).
; - Le dossier publié contient aussi HAICtor.Relay.exe (.NET normal), appelé par Claude Code dans les sessions
;   lancées par HAICtor (barre d'état, hooks) : installé avec le reste par la ligne [Files].

#ifndef AppVersion
  #define AppVersion "0.0.0"
#endif
#ifndef AppVersionNumeric
  #define AppVersionNumeric AppVersion
#endif
#ifndef SourceDir
  #define SourceDir "..\publish"
#endif
#ifndef OutputDir
  #define OutputDir "..\dist\installer"
#endif

#define AppName "HAICtor"
#define AppExe "HAICtor.exe"
#define AppGuid "{3A7ED961-E422-4D3A-8D6F-B98B3243C23E}"
; Ancien HAIC (versions 1.x), désinstallé par cet installeur : réglages et données gardés (%APPDATA%\HAIC,
; %LOCALAPPDATA%\HAIC) et repris par HAICtor au premier démarrage, démarrage avec Windows et icône du bureau repris.
#define OldAppGuid "{EF15AEF4-FA8D-47AD-9A26-C3CEC58AC972}"
#define DotNetUrl "https://aka.ms/dotnet/10.0/windowsdesktop-runtime-win-x64.exe"
#define DotNetSetup "windowsdesktop-runtime-10-win-x64.exe"

[Setup]
AppId={{#AppGuid}
AppName={#AppName}
AppVersion={#AppVersion}
AppVerName={#AppName} {#AppVersion}
AppPublisher=Jean Browaeys
VersionInfoVersion={#AppVersionNumeric}
VersionInfoProductName={#AppName}
DefaultDirName={autopf}\{#AppName}
DefaultGroupName={#AppName}
DisableProgramGroupPage=yes
DisableDirPage=auto
PrivilegesRequired=lowest
ArchitecturesAllowed=x64compatible
ArchitecturesInstallIn64BitMode=x64compatible
MinVersion=10.0
SetupIconFile=..\src\HAICtor\Ressources\HAICtor.ico
UninstallDisplayIcon={app}\{#AppExe}
UninstallDisplayName={#AppName}
OutputDir={#OutputDir}
OutputBaseFilename=HAICtor-Setup-{#AppVersion}
Compression=lzma2/max
SolidCompression=yes
WizardStyle=modern
ShowLanguageDialog=auto
CloseApplications=yes
; Verrous d'instance unique de HAICtor (SingleInstance.cs) et de l'ancien HAIC : application ouverte détectée.
AppMutex=Local\HAICtor-3A7ED961-E422-4D3A-8D6F-B98B3243C23E,Local\HAIC-EF15AEF4-FA8D-47AD-9A26-C3CEC58AC972
RestartApplications=no

[Languages]
Name: "fr"; MessagesFile: "compiler:Languages\French.isl"
Name: "en"; MessagesFile: "compiler:Default.isl"

[CustomMessages]
fr.DotNetReady=Microsoft .NET 10 Desktop Runtime sera téléchargé et installé (nécessaire à HAICtor).
en.DotNetReady=Microsoft .NET 10 Desktop Runtime will be downloaded and installed (required by HAICtor).
fr.DotNetInstalling=Installation de Microsoft .NET 10 Desktop Runtime...
en.DotNetInstalling=Installing Microsoft .NET 10 Desktop Runtime...
fr.DotNetDownloadFailed=Le téléchargement de .NET 10 Desktop Runtime a échoué : %1%n%nVérifiez la connexion à Internet, ou installez-le depuis https://dotnet.microsoft.com/download/dotnet/10.0 puis relancez cet installeur.
en.DotNetDownloadFailed=Downloading .NET 10 Desktop Runtime failed: %1%n%nCheck the Internet connection, or install it from https://dotnet.microsoft.com/download/dotnet/10.0 and run this setup again.
fr.DotNetInstallFailed=L'installation de .NET 10 Desktop Runtime a échoué (code %1). Installez-le depuis https://dotnet.microsoft.com/download/dotnet/10.0 puis relancez cet installeur.
en.DotNetInstallFailed=Installing .NET 10 Desktop Runtime failed (code %1). Install it from https://dotnet.microsoft.com/download/dotnet/10.0 and run this setup again.
fr.OldHaicUninstalling=Désinstallation de HAIC (remplacé par HAICtor)...
en.OldHaicUninstalling=Uninstalling HAIC (replaced by HAICtor)...
fr.OpenInHaictor=Ouvrir une session HAICtor ici
en.OpenInHaictor=Open a HAICtor session here
fr.ClaudeCodeMissing=Claude Code n'a pas été trouvé sur cet ordinateur. HAICtor proposera de l'installer au premier lancement, depuis l'écran des prérequis.
en.ClaudeCodeMissing=Claude Code was not found on this computer. HAICtor will offer to install it on first launch, from the prerequisites screen.

[Tasks]
Name: "desktopicon"; Description: "{cm:CreateDesktopIcon}"; GroupDescription: "{cm:AdditionalIcons}"; Flags: unchecked

[Files]
Source: "{#SourceDir}\*"; DestDir: "{app}"; Flags: ignoreversion recursesubdirs createallsubdirs

[Icons]
Name: "{autoprograms}\{#AppName}"; Filename: "{app}\{#AppExe}"
Name: "{autodesktop}\{#AppName}"; Filename: "{app}\{#AppExe}"; Tasks: desktopicon; Check: DesktopIconWanted
Name: "{autodesktop}\{#AppName}"; Filename: "{app}\{#AppExe}"; Check: OldDesktopIconFound

[Registry]
; Démarrage avec Windows : réglé par HAICtor (valeur "HAICtor"), seulement retiré à la désinstallation.
Root: HKCU; Subkey: "Software\Microsoft\Windows\CurrentVersion\Run"; ValueName: "{#AppName}"; ValueType: none; Flags: uninsdeletevalue dontcreatekey
; Menu contextuel de l'Explorateur, sur un dossier et dans le fond d'un dossier : session HAICtor dans ce dossier
; (HAICtor.exe --dossier, FolderRequests.cs). Sous Windows 11, dans "Afficher d'autres options".
Root: HKCU; Subkey: "Software\Classes\Directory\shell\{#AppName}"; ValueType: string; ValueName: ""; ValueData: "{cm:OpenInHaictor}"; Flags: uninsdeletekey
Root: HKCU; Subkey: "Software\Classes\Directory\shell\{#AppName}"; ValueType: string; ValueName: "Icon"; ValueData: """{app}\{#AppExe}"",0"
Root: HKCU; Subkey: "Software\Classes\Directory\shell\{#AppName}\command"; ValueType: string; ValueName: ""; ValueData: """{app}\{#AppExe}"" --dossier ""%V"""
Root: HKCU; Subkey: "Software\Classes\Directory\Background\shell\{#AppName}"; ValueType: string; ValueName: ""; ValueData: "{cm:OpenInHaictor}"; Flags: uninsdeletekey
Root: HKCU; Subkey: "Software\Classes\Directory\Background\shell\{#AppName}"; ValueType: string; ValueName: "Icon"; ValueData: """{app}\{#AppExe}"",0"
Root: HKCU; Subkey: "Software\Classes\Directory\Background\shell\{#AppName}\command"; ValueType: string; ValueName: ""; ValueData: """{app}\{#AppExe}"" --dossier ""%V"""

[Run]
Filename: "{app}\{#AppExe}"; Description: "{cm:LaunchProgram,{#AppName}}"; Flags: nowait postinstall skipifsilent
Filename: "{app}\{#AppExe}"; Flags: nowait skipifnotsilent; Check: LaunchRequested

[UninstallDelete]
Type: filesandordirs; Name: "{app}"

[Code]
var
  DownloadPage: TDownloadWizardPage;
  DotNetNeeded: Boolean;
  TasksPageSeen: Boolean;
  OldStartup: Boolean;
  OldDesktopIcon: Boolean;

const
  RunKey = 'Software\Microsoft\Windows\CurrentVersion\Run';
  OldUninstallKey = 'Software\Microsoft\Windows\CurrentVersion\Uninstall\{#OldAppGuid}_is1';

{ HAICtor déjà installé (clé de désinstallation de l'AppId, avec une seule accolade ouvrante). }
function AlreadyInstalled: Boolean;
begin
  Result := RegKeyExists(HKA, 'Software\Microsoft\Windows\CurrentVersion\Uninstall\{#AppGuid}_is1');
end;

function DesktopIconExists: Boolean;
begin
  Result := FileExists(ExpandConstant('{autodesktop}\{#AppName}.lnk'));
end;

{ Mise à jour silencieuse : l'icône du bureau n'est refaite que si elle est encore là (la tâche retenue de
  l'installation précédente la recréerait sinon). }
function DesktopIconWanted: Boolean;
begin
  Result := (not WizardSilent) or (not AlreadyInstalled) or DesktopIconExists;
end;

function DirectoryMatches(const Pattern: String): Boolean;
var
  FindRec: TFindRec;
begin
  Result := FindFirst(Pattern, FindRec);
  if Result then
    FindClose(FindRec);
end;

{ .NET 10 Desktop Runtime x64 : dossier standard, ou sous-dossier x64 sur Windows ARM64. }
function DotNetDesktop10Installed: Boolean;
begin
  Result := DirectoryMatches(ExpandConstant('{commonpf64}\dotnet\shared\Microsoft.WindowsDesktop.App\10.*'))
    or DirectoryMatches(ExpandConstant('{commonpf64}\dotnet\x64\shared\Microsoft.WindowsDesktop.App\10.*'));
end;

{ Claude Code : dans le PATH de l'utilisateur, ou aux emplacements des installeurs officiels. }
function ClaudeCodeFound: Boolean;
var
  Paths, Dir: String;
  P: Integer;
begin
  Result := FileExists(ExpandConstant('{%USERPROFILE}\.local\bin\claude.exe'))
    or FileExists(ExpandConstant('{userappdata}\npm\claude.cmd'));
  Paths := GetEnv('PATH') + ';';
  while (not Result) and (Paths <> '') do
  begin
    P := Pos(';', Paths);
    Dir := Trim(Copy(Paths, 1, P - 1));
    Delete(Paths, 1, P);
    if Dir <> '' then
      Result := FileExists(AddBackslash(Dir) + 'claude.exe')
        or FileExists(AddBackslash(Dir) + 'claude.cmd');
  end;
end;

function OldDesktopIconFound: Boolean;
begin
  Result := OldDesktopIcon;
end;

{ Ancien HAIC installé : démarrage avec Windows et icône du bureau notés, puis désinstallation silencieuse (le
  désinstalleur se recopie dans %TEMP% et peut rendre la main tout de suite : attente de la disparition de sa clé). }
procedure UninstallOldHaic;
var
  Command: String;
  ResultCode, Waited: Integer;
begin
  if not RegQueryStringValue(HKA, OldUninstallKey, 'UninstallString', Command) then
    Exit;
  OldStartup := RegValueExists(HKCU, RunKey, 'HAIC');
  OldDesktopIcon := FileExists(ExpandConstant('{autodesktop}\HAIC.lnk'));
  WizardForm.StatusLabel.Caption := CustomMessage('OldHaicUninstalling');
  Exec(RemoveQuotes(Command), '/VERYSILENT /SUPPRESSMSGBOXES /NORESTART', '', SW_HIDE, ewWaitUntilTerminated,
    ResultCode);
  Waited := 0;
  while RegKeyExists(HKA, OldUninstallKey) and (Waited < 30000) do
  begin
    Sleep(500);
    Waited := Waited + 500;
  end;
end;

procedure CurStepChanged(CurStep: TSetupStep);
begin
  if (CurStep = ssPostInstall) and OldStartup then
    RegWriteStringValue(HKCU, RunKey, '{#AppName}', '"' + ExpandConstant('{app}\{#AppExe}') + '"');
end;

function LaunchRequested: Boolean;
begin
  Result := ExpandConstant('{param:LAUNCH|0}') = '1';
end;

procedure InitializeWizard;
begin
  DotNetNeeded := not DotNetDesktop10Installed;
  DownloadPage := CreateDownloadPage(SetupMessage(msgWizardPreparing), SetupMessage(msgPreparingDesc), nil);
end;

function UpdateReadyMemo(Space, NewLine, MemoUserInfoInfo, MemoDirInfo, MemoTypeInfo,
  MemoComponentsInfo, MemoGroupInfo, MemoTasksInfo: String): String;
begin
  Result := MemoDirInfo;
  if MemoGroupInfo <> '' then
    Result := Result + NewLine + NewLine + MemoGroupInfo;
  if MemoTasksInfo <> '' then
    Result := Result + NewLine + NewLine + MemoTasksInfo;
  if DotNetNeeded then
    Result := Result + NewLine + NewLine + CustomMessage('DotNetReady');
end;

function NextButtonClick(CurPageID: Integer): Boolean;
begin
  Result := True;
  if (CurPageID = wpReady) and DotNetNeeded then
  begin
    DownloadPage.Clear;
    DownloadPage.Add('{#DotNetUrl}', '{#DotNetSetup}', '');
    DownloadPage.Show;
    try
      try
        DownloadPage.Download;
      except
        SuppressibleMsgBox(FmtMessage(CustomMessage('DotNetDownloadFailed'), [GetExceptionMessage]),
          mbCriticalError, MB_OK, IDOK);
        Result := False;
      end;
    finally
      DownloadPage.Hide;
    end;
  end;
end;

function PrepareToInstall(var NeedsRestart: Boolean): String;
var
  ResultCode: Integer;
  Verb: String;
begin
  Result := '';
  UninstallOldHaic;
  if not DotNetNeeded then
    Exit;
  WizardForm.StatusLabel.Caption := CustomMessage('DotNetInstalling');
  if IsAdmin then
    Verb := ''
  else
    Verb := 'runas';
  if not ShellExec(Verb, ExpandConstant('{tmp}\{#DotNetSetup}'), '/install /quiet /norestart', '',
    SW_HIDE, ewWaitUntilTerminated, ResultCode) then
    Result := FmtMessage(CustomMessage('DotNetInstallFailed'), [IntToStr(ResultCode)])
  else if (ResultCode = 1641) or (ResultCode = 3010) then
    NeedsRestart := True
  else if ResultCode <> 0 then
    Result := FmtMessage(CustomMessage('DotNetInstallFailed'), [IntToStr(ResultCode)]);
end;

procedure CurPageChanged(CurPageID: Integer);
begin
  { Installation existante sans icône du bureau : case décochée au premier passage, l'utilisateur peut la recocher. }
  if (CurPageID = wpSelectTasks) and (not TasksPageSeen) then
  begin
    TasksPageSeen := True;
    if AlreadyInstalled and (not DesktopIconExists) then
      WizardSelectTasks('!desktopicon');
  end;
  if (CurPageID = wpFinished) and (not ClaudeCodeFound) then
    WizardForm.FinishedLabel.Caption := WizardForm.FinishedLabel.Caption + #13#10#13#10
      + CustomMessage('ClaudeCodeMissing');
end;
