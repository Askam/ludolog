; Installateur de Ludolog. Compilé par tools/release.cs, qui fournit AppVersion, Source et Output.
#ifndef AppName
  #define AppName "Ludolog"
#endif
#define RunKey "Software\Microsoft\Windows\CurrentVersion\Run"

[Setup]
; AppId ne doit jamais changer : c'est lui qui relie une mise à jour à l'installation existante.
AppId={#AppName}
AppName={#AppName}
AppVersion={#AppVersion}
AppVerName={#AppName} {#AppVersion}
AppPublisher=needaname
AppPublisherURL=https://needaname.fr/apps/ludolog/
VersionInfoVersion={#AppVersion}
PrivilegesRequired=lowest
DefaultDirName={localappdata}\Programs\{#AppName}
DisableDirPage=yes
DisableProgramGroupPage=yes
ArchitecturesAllowed=x64compatible
ArchitecturesInstallIn64BitMode=x64compatible
MinVersion=10.0.17763
CloseApplications=no
Compression=lzma2/max
SolidCompression=yes
WizardStyle=modern
SetupIconFile=..\assets\ludolog.ico
UninstallDisplayIcon={app}\Ludolog.exe
OutputDir={#Output}
OutputBaseFilename=LudologSetup-{#AppVersion}

[Languages]
Name: "fr"; MessagesFile: "compiler:Languages\French.isl"

[Tasks]
Name: "autostart"; Description: "Démarrer {#AppName} avec Windows (recommandé, pour ne manquer aucune partie)"; Check: not IsUpgrade
Name: "desktop"; Description: "Créer un raccourci sur le Bureau"; Flags: unchecked; Check: not IsUpgrade
Name: "idle"; Description: "Détecter l'inactivité : ne pas compter le temps où un jeu reste ouvert sans que tu y joues"; Flags: unchecked; Check: not IsUpgrade

[InstallDelete]
; Les fichiers d'une ancienne version devenus inutiles ne doivent pas rester.
Type: files; Name: "{app}\*.dll"
Type: files; Name: "{app}\*.json"

[Files]
Source: "{#Source}\*"; DestDir: "{app}"; Flags: recursesubdirs ignoreversion

[Icons]
Name: "{autoprograms}\{#AppName}"; Filename: "{app}\Ludolog.exe"
Name: "{autodesktop}\{#AppName}"; Filename: "{app}\Ludolog.exe"; Tasks: desktop

[Registry]
Root: HKCU; Subkey: "{#RunKey}"; ValueType: string; ValueName: "{#AppName}"; ValueData: """{app}\Ludolog.exe"" --background"; Tasks: autostart
; L'option peut aussi être activée depuis l'application : toujours la retirer à la désinstallation.
Root: HKCU; Subkey: "{#RunKey}"; ValueType: none; ValueName: "{#AppName}"; Flags: dontcreatekey uninsdeletevalue

[Run]
; Ferme un Ludolog lancé depuis un autre dossier, qui empêcherait celui-ci de démarrer.
Filename: "{app}\Ludolog.exe"; Parameters: "--quit"; StatusMsg: "Fermeture de l'ancienne version…"
; Case décochée : on ne touche à rien, l'option a pu être activée lors d'une installation précédente.
Filename: "{app}\Ludolog.exe"; Parameters: "--enable-idle"; Tasks: idle
Filename: "{app}\Ludolog.exe"; Description: "Ouvrir {#AppName}"; Flags: nowait postinstall skipifsilent
Filename: "{app}\Ludolog.exe"; Flags: nowait skipifnotsilent

[UninstallRun]
Filename: "{app}\Ludolog.exe"; Parameters: "--quit"; RunOnceId: "Quit"

[Code]
var
  Upgrade: Boolean;

function IsUpgrade: Boolean;
begin
  Result := Upgrade;
end;

function InitializeSetup: Boolean;
begin
  Upgrade := RegKeyExists(HKCU, 'Software\Microsoft\Windows\CurrentVersion\Uninstall\{#AppName}_is1');
  Result := True;
end;

function PrepareToInstall(var NeedsRestart: Boolean): String;
var
  Code: Integer;
  Exe: String;
begin
  Result := '';
  Exe := ExpandConstant('{app}\Ludolog.exe');
  if FileExists(Exe) then
    if not Exec(Exe, '--quit', '', SW_HIDE, ewWaitUntilTerminated, Code) or (Code <> 0) then
      Result := 'Ludolog est encore ouvert. Ferme-le (clic droit sur son icône près de l''horloge, puis Quitter) et relance l''installation.';
end;
