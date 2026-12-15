; 또또변환기 설치 파일 (Inno Setup 6)
; build.ps1 -Package 가 /DAppVersion(1.0.0-beta.1), /DFileVersion(1.0.0), /DSourceDir, /DOutputDir 를 넘겨서 만든다.
;
; - 사용자별 설치(%LOCALAPPDATA%\Programs\DdoddoConvert): 관리자 권한 창 없이 설치·업데이트된다.
; - .NET 런타임 포함(self-contained): 받는 PC에 아무것도 깔려 있지 않아도 실행된다.
; - 자동 업데이트는 "/SILENT /UPDATE"로 이 파일을 실행하고, 끝나면 프로그램을 다시 연다.

#ifndef AppVersion
  #define AppVersion "0.0.0"
#endif
#ifndef FileVersion
  #define FileVersion "0.0.0"
#endif
#ifndef SourceDir
  #error SourceDir is required
#endif
#ifndef OutputDir
  #define OutputDir "."
#endif

#define AppName "또또변환기"
#define AppExe "DdoddoConvert.exe"

[Setup]
; AppId must never change: it ties upgrades and uninstall to the same install.
AppId={{B3E5A7C2-4F19-4D8B-9C6E-F05A9A2D0901}
AppName={#AppName}
AppVersion={#AppVersion}
AppVerName={#AppName} {#AppVersion}
AppPublisher=Deokdo Kyle Kim
AppCopyright=Copyright (C) 2026 Deokdo Kyle Kim
AppPublisherURL=https://github.com/dukdo2/DdoddoConvert
VersionInfoVersion={#FileVersion}
VersionInfoProductName=DdoddoConvert
DefaultDirName={autopf}\DdoddoConvert
DefaultGroupName={#AppName}
DisableProgramGroupPage=yes
DisableDirPage=auto
PrivilegesRequired=lowest
ArchitecturesAllowed=x64compatible
ArchitecturesInstallIn64BitMode=x64compatible
MinVersion=10.0.19041
OutputDir={#OutputDir}
OutputBaseFilename=DdoddoConvert-{#AppVersion}-setup
SetupIconFile=..\src\DdoddoConvert.App\Assets\app.ico
UninstallDisplayIcon={app}\{#AppExe}
UninstallDisplayName={#AppName} (DdoddoConvert)
Compression=lzma2/max
SolidCompression=yes
WizardStyle=modern
CloseApplications=yes
CloseApplicationsFilter=*.exe
RestartApplications=no

[Languages]
Name: "korean"; MessagesFile: "compiler:Languages\Korean.isl"

[Tasks]
Name: "desktopicon"; Description: "바탕 화면에 바로 가기 만들기"; GroupDescription: "추가 작업:"; Flags: unchecked

[Files]
Source: "{#SourceDir}\*"; DestDir: "{app}"; Excludes: "*.pdb"; Flags: ignoreversion recursesubdirs createallsubdirs

[InstallDelete]
; Files of the previous version that this one no longer ships are left otherwise; the app folder is ours.
Type: filesandordirs; Name: "{app}\*.dll"
; Up to 1.0.1 the program was called 또또파일변환기: remove its shortcuts so they are not left beside the new ones.
Type: files; Name: "{autoprograms}\또또파일변환기.lnk"
Type: files; Name: "{autodesktop}\또또파일변환기.lnk"

[Icons]
Name: "{autoprograms}\{#AppName}"; Filename: "{app}\{#AppExe}"
Name: "{autodesktop}\{#AppName}"; Filename: "{app}\{#AppExe}"; Tasks: desktopicon

[Registry]
; The right-click menu entry the program writes itself (정보 창 > 탐색기): removed with the program. Not created here.
Root: HKCU; Subkey: "Software\Classes\*\shell\DdoddoConvert"; Flags: dontcreatekey uninsdeletekey

[Run]
Filename: "{app}\{#AppExe}"; Description: "또또변환기 실행"; Flags: nowait postinstall skipifsilent
; Started by the app's auto update ("/SILENT /UPDATE"): reopen it when done.
Filename: "{app}\{#AppExe}"; Flags: nowait; Check: IsAppUpdate

[Code]
function IsAppUpdate: Boolean;
var
  I: Integer;
begin
  Result := False;
  for I := 1 to ParamCount do
    if CompareText(ParamStr(I), '/UPDATE') = 0 then
      Result := True;
end;
