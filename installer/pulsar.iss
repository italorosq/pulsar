; Inno Setup script for Pulsar
#define MyAppName "Pulsar"
#define MyAppVersion "0.1.0"
#define MyAppPublisher "Pulsar"
#define MyAppExeName "Pulsar.App.exe"

[Setup]
AppId={{6C1B7A52-3C1E-4F86-9F2A-8E71D4C0B913}
AppName={#MyAppName}
AppVersion={#MyAppVersion}
AppPublisher={#MyAppPublisher}
DefaultDirName={autopf}\Pulsar
DefaultGroupName=Pulsar
DisableProgramGroupPage=yes
OutputDir=..\artifacts
OutputBaseFilename=pulsar-{#MyAppVersion}-setup
Compression=lzma2
SolidCompression=yes
WizardStyle=modern
MinVersion=10.0
ArchitecturesInstallIn64BitMode=x64compatible

[Files]
Source: "..\artifacts\publish\*"; DestDir: "{app}"; Flags: ignoreversion recursesubdirs createallsubdirs

[Icons]
Name: "{group}\Pulsar"; Filename: "{app}\{#MyAppExeName}"
Name: "{autodesktop}\Pulsar"; Filename: "{app}\{#MyAppExeName}"; Tasks: desktopicon

[Tasks]
Name: "desktopicon"; Description: "Criar atalho na area de trabalho"; Flags: unchecked

[Run]
Filename: "{app}\{#MyAppExeName}"; Description: "Abrir o Pulsar"; Flags: nowait postinstall skipifsilent
