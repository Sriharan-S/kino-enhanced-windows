; Kino installer (Inno Setup 6). Built by tools\Build-Release.ps1, one per architecture:
;   ISCC /DAppVersion=0.1.0 /DNumericVersion=0.1.0 /DArch=x64 /DSourceDir=<publish folder> /DOutputDir=<dist> Kino.iss
;
; Installs per user by default (no admin rights; %LOCALAPPDATA%\Programs\Kino). Admins can choose "all users".
; Registers kino:// invite links and Kino as a video and audio player (Open with, Default apps; never the default by
; itself), adds a Start menu entry and an uninstaller in Settings > Apps.
; A newer version installs over an older one (same AppId). User data (%LOCALAPPDATA%\Kino) is kept unless the
; uninstaller is asked to remove it.

#ifndef AppVersion
  #define AppVersion "0.0.0"
#endif
#ifndef NumericVersion
  #define NumericVersion "0.0.0"
#endif
#ifndef Arch
  #define Arch "x64"
#endif
#ifndef SourceDir
  #error SourceDir (the published app folder) is required
#endif
#ifndef OutputDir
  #define OutputDir "..\dist"
#endif

[Setup]
AppId={{79988B3E-4E6E-41A8-A872-1EB17989BCF1}
AppName=Kino
AppVersion={#AppVersion}
AppVerName=Kino {#AppVersion}
AppPublisher=Kino
AppPublisherURL=https://github.com/Sriharan-S/kino-enhanced
AppSupportURL=https://github.com/Sriharan-S/kino-enhanced-windows/issues
AppUpdatesURL=https://github.com/Sriharan-S/kino-enhanced-windows/releases/latest
AppCopyright=Copyright (C) 2026 Sriharan-S
VersionInfoVersion={#NumericVersion}
VersionInfoProductVersion={#NumericVersion}
VersionInfoDescription=Kino setup ({#Arch})
DefaultDirName={autopf}\Kino
DefaultGroupName=Kino
DisableProgramGroupPage=yes
PrivilegesRequired=lowest
PrivilegesRequiredOverridesAllowed=dialog
OutputDir={#OutputDir}
OutputBaseFilename=Kino-Setup-{#Arch}
SetupIconFile=..\src\Kino.App\Assets\Kino.ico
UninstallDisplayIcon={app}\Kino.exe
UninstallDisplayName=Kino
; "max" rather than "ultra64": the compiler is a 32-bit process and runs out of memory on ultra64 with this many files.
Compression=lzma2/max
SolidCompression=yes
WizardStyle=modern
; Open with Kino: Explorer and Default apps read the associations again after install and uninstall (SHChangeNotify).
ChangesAssociations=yes
CloseApplications=yes
RestartApplications=no
MinVersion=10.0.19041
#if Arch == "x64"
ArchitecturesAllowed=x64compatible
ArchitecturesInstallIn64BitMode=x64compatible
#elif Arch == "arm64"
ArchitecturesAllowed=arm64
ArchitecturesInstallIn64BitMode=arm64
#else
ArchitecturesAllowed=x86compatible
#endif

[Languages]
Name: "english"; MessagesFile: "compiler:Default.isl"

[Tasks]
Name: "desktopicon"; Description: "{cm:CreateDesktopIcon}"; GroupDescription: "{cm:AdditionalIcons}"; Flags: unchecked

[Files]
Source: "{#SourceDir}\*"; DestDir: "{app}"; Flags: ignoreversion recursesubdirs createallsubdirs

[Icons]
Name: "{autoprograms}\Kino"; Filename: "{app}\Kino.exe"; Comment: "Watch together, in sync"
Name: "{autodesktop}\Kino"; Filename: "{app}\Kino.exe"; Tasks: desktopicon

; ---- Open with Kino (0.7.1, docs §13.9, C-13.23) --------------------------------------------------------------------
; Kino as a video and audio player, in Explorer's Open with and in Settings > Default apps. It never makes itself the
; default (Windows asks the user; nothing here touches UserChoice). The same keys as Kino.Core's OpenWithRegistration,
; which the portable copy writes from About; a unit test (OpenWithTests) checks these lists match its own. HKA: the
; current user for a per-user install (the default, no admin rights), all users for an admin install.
#define VideoTypes "mkv mp4 m4v mov avi webm ts m2ts mts wmv flv mpg mpeg ogv 3gp"
#define AudioTypes "mp3 flac m4a aac ogg opus wav wma mka"
#define Rest ""
#define Ext ""
#define ProgId ""
#define TypeName ""

; The ProgID of a type family: its name, the icon and the open verb ("...\Kino.exe" "%1").
#sub EmitOpenWithProgId
Root: HKA; Subkey: "Software\Classes\{#ProgId}"; ValueType: string; ValueName: ""; ValueData: "{#TypeName}"; Flags: uninsdeletekey
Root: HKA; Subkey: "Software\Classes\{#ProgId}\DefaultIcon"; ValueType: string; ValueName: ""; ValueData: """{app}\Kino.exe"",0"
Root: HKA; Subkey: "Software\Classes\{#ProgId}\shell"; ValueType: string; ValueName: ""; ValueData: "open"
Root: HKA; Subkey: "Software\Classes\{#ProgId}\shell\open\command"; ValueType: string; ValueName: ""; ValueData: """{app}\Kino.exe"" ""%1"""
#endsub

; One extension: the first word of Rest.
#sub EmitOpenWithType
#expr Ext = Copy(Rest, 1, Pos(" ", Rest) - 1)
Root: HKA; Subkey: "Software\Classes\.{#Ext}\OpenWithProgids"; ValueType: none; ValueName: "{#ProgId}"; Flags: uninsdeletevalue uninsdeletekeyifempty
Root: HKA; Subkey: "Software\Classes\Applications\Kino.exe\SupportedTypes"; ValueType: string; ValueName: ".{#Ext}"; ValueData: ""
Root: HKA; Subkey: "Software\Kino\Capabilities\FileAssociations"; ValueType: string; ValueName: ".{#Ext}"; ValueData: "{#ProgId}"
#endsub

[Registry]
; kino://join/<theatre>/<code> invite links
Root: HKA; Subkey: "Software\Classes\kino"; ValueType: string; ValueName: ""; ValueData: "URL:Kino invite link"; Flags: uninsdeletekey
Root: HKA; Subkey: "Software\Classes\kino"; ValueType: string; ValueName: "URL Protocol"; ValueData: ""
Root: HKA; Subkey: "Software\Classes\kino\DefaultIcon"; ValueType: string; ValueName: ""; ValueData: """{app}\Kino.exe"",0"
Root: HKA; Subkey: "Software\Classes\kino\shell\open\command"; ValueType: string; ValueName: ""; ValueData: """{app}\Kino.exe"" ""%1"""

; Open with Kino (above): the ProgIDs, Kino.exe in Open with, the Default apps entry, then each extension.
#expr ProgId = "Kino.Video", TypeName = "Video file (Kino)"
#call EmitOpenWithProgId
#expr ProgId = "Kino.Audio", TypeName = "Audio file (Kino)"
#call EmitOpenWithProgId
Root: HKA; Subkey: "Software\Classes\Applications\Kino.exe"; ValueType: string; ValueName: "FriendlyAppName"; ValueData: "Kino"; Flags: uninsdeletekey
Root: HKA; Subkey: "Software\Classes\Applications\Kino.exe\DefaultIcon"; ValueType: string; ValueName: ""; ValueData: """{app}\Kino.exe"",0"
Root: HKA; Subkey: "Software\Classes\Applications\Kino.exe\shell\open\command"; ValueType: string; ValueName: ""; ValueData: """{app}\Kino.exe"" ""%1"""
Root: HKA; Subkey: "Software\Kino"; Flags: uninsdeletekeyifempty
Root: HKA; Subkey: "Software\Kino\Capabilities"; ValueType: string; ValueName: "ApplicationName"; ValueData: "Kino"; Flags: uninsdeletekey
Root: HKA; Subkey: "Software\Kino\Capabilities"; ValueType: string; ValueName: "ApplicationDescription"; ValueData: "Plays video and audio files, alone or watching together in sync in a screen."
Root: HKA; Subkey: "Software\Kino\Capabilities"; ValueType: string; ValueName: "ApplicationIcon"; ValueData: """{app}\Kino.exe"",0"
Root: HKA; Subkey: "Software\RegisteredApplications"; ValueType: string; ValueName: "Kino"; ValueData: "Software\Kino\Capabilities"; Flags: uninsdeletevalue
#expr ProgId = "Kino.Video"
#for {Rest = VideoTypes + " "; Pos(" ", Rest) > 1; Rest = Copy(Rest, Pos(" ", Rest) + 1)} EmitOpenWithType
#expr ProgId = "Kino.Audio"
#for {Rest = AudioTypes + " "; Pos(" ", Rest) > 1; Rest = Copy(Rest, Pos(" ", Rest) + 1)} EmitOpenWithType

[Run]
Filename: "{app}\Kino.exe"; Description: "{cm:LaunchProgram,Kino}"; Flags: nowait postinstall skipifsilent
; After an in-app update (silent), start Kino again, as the user who ran it.
Filename: "{app}\Kino.exe"; Flags: nowait runasoriginaluser; Check: IsInAppUpdate

[UninstallDelete]
; Only the folder itself, if empty: never anything the user put there (the uninstaller removes what it installed).
Type: dirifempty; Name: "{app}"

[Code]
{ The in-app updater runs this installer with /SILENT /UPDATE=1 after closing Kino. }
function IsInAppUpdate: Boolean;
begin
  Result := WizardSilent and (ExpandConstant('{param:update|0}') = '1');
end;

procedure CurUninstallStepChanged(CurUninstallStep: TUninstallStep);
begin
  if CurUninstallStep = usPostUninstall then
  begin
    { The app also registers kino:// for the current user when it runs; remove that too. }
    RegDeleteKeyIncludingSubkeys(HKCU, 'Software\Classes\kino');
    if not UninstallSilent then
      if MsgBox('Also delete your Kino settings, preferences and device identity?' #13#10#13#10 +
                'Keep them if you plan to reinstall: your identity is how screens recognise you (host status, roles).',
                mbConfirmation, MB_YESNO or MB_DEFBUTTON2) = IDYES then
        DelTree(ExpandConstant('{localappdata}\Kino'), True, True, True);
  end;
end;
