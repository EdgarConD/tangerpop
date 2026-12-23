; Installer of Tangerpop, for Inno Setup 7 or 6 (tested with 6.7.3). Build it with build.ps1.
; Installs for the current user, without administrator rights.

#ifndef SourceDir
  #define SourceDir "..\publish\app"
#endif
#ifndef OutputDir
  #define OutputDir "..\publish"
#endif
#define AppName "Tangerpop"
#define AppExe "ChineseView.exe"
#define AppVersion GetVersionNumbersString(SourceDir + "\" + AppExe)
#define AppVersion Copy(AppVersion, 1, RPos(".", AppVersion) - 1)

[Setup]
; The identifier must never change: new versions use it to replace the installed one.
AppId={{7B0C1E52-6E0B-4C0B-9B53-2F5D2B8E4A17}
AppName={#AppName}
AppVersion={#AppVersion}
AppVerName={#AppName} {#AppVersion}
AppCopyright=Copyright (C) 2026 EdgarConD
AppPublisher=EdgarConD
VersionInfoVersion={#AppVersion}
DefaultDirName={autopf}\{#AppName}
DisableProgramGroupPage=yes
DisableDirPage=yes
PrivilegesRequired=lowest
ArchitecturesAllowed=x64compatible
ArchitecturesInstallIn64BitMode=x64compatible
MinVersion=10.0.19041
Compression=lzma2/max
SolidCompression=yes
WizardStyle=modern
SetupIconFile=..\Assets\app.ico
UninstallDisplayIcon={app}\{#AppExe}
UninstallDisplayName={#AppName}
OutputDir={#OutputDir}
OutputBaseFilename={#AppName}-{#AppVersion}-setup
; Setup asks the user to exit Tangerpop, instead of closing it.
CloseApplications=no

[Languages]
Name: "en"; MessagesFile: "compiler:Default.isl"
Name: "es"; MessagesFile: "compiler:Languages\Spanish.isl"
Name: "ko"; MessagesFile: "compiler:Languages\Korean.isl"
Name: "th"; MessagesFile: "compiler:Languages\Thai.isl"
; Inno Setup does not install this one. It is the unofficial translation of its repository, unmodified.
Name: "vi"; MessagesFile: "Vietnamese.isl"

[CustomMessages]
en.Running=Tangerpop is open. Exit it from its icon next to the clock and press Retry.
es.Running=Tangerpop está abierta. Sal desde su icono junto al reloj y pulsa Reintentar.
ko.Running=Tangerpop이 실행 중입니다. 시계 옆의 아이콘에서 종료한 다음 다시 시도를 누르세요.
th.Running=Tangerpop กำลังเปิดอยู่ ออกจากโปรแกรมที่ไอคอนข้างนาฬิกา แล้วกดลองใหม่
vi.Running=Tangerpop đang mở. Hãy thoát từ biểu tượng cạnh đồng hồ rồi nhấn Thử lại.
en.DeleteData=Do you also want to delete your saved words, settings and downloaded dictionaries?
es.DeleteData=¿Quieres borrar también tus palabras guardadas, tu configuración y los diccionarios descargados?
ko.DeleteData=저장한 단어, 설정, 다운로드한 사전도 삭제하시겠습니까?
th.DeleteData=ต้องการลบคำศัพท์ที่บันทึกไว้ การตั้งค่า และพจนานุกรมที่ดาวน์โหลดด้วยหรือไม่
vi.DeleteData=Bạn có muốn xóa cả các từ đã lưu, cài đặt và từ điển đã tải xuống không?

[Tasks]
Name: "desktopicon"; Description: "{cm:CreateDesktopIcon}"; Flags: unchecked

[InstallDelete]
; Files of the previous version that the new one may not have.
Type: files; Name: "{app}\*.dll"
Type: files; Name: "{app}\Data\*"
Type: files; Name: "{app}\Languages\*"

[Files]
Source: "{#SourceDir}\*"; DestDir: "{app}"; Flags: ignoreversion recursesubdirs createallsubdirs

[Icons]
Name: "{autoprograms}\{#AppName}"; Filename: "{app}\{#AppExe}"
Name: "{autodesktop}\{#AppName}"; Filename: "{app}\{#AppExe}"; Tasks: desktopicon

[Run]
Filename: "{app}\{#AppExe}"; Description: "{cm:LaunchProgram,{#AppName}}"; Flags: nowait postinstall skipifsilent

[Code]
const
  // The names that the program uses.
  InstanceMutex = 'Local\ChineseView.SingleInstance';
  RunKey = 'Software\Microsoft\Windows\CurrentVersion\Run';
  RunValue = 'ChineseView';

function WaitUntilClosed: Boolean;
begin
  Result := True;
  while CheckForMutexes(InstanceMutex) do
    if SuppressibleMsgBox(CustomMessage('Running'), mbInformation, MB_RETRYCANCEL, IDCANCEL) <> IDRETRY then
    begin
      Result := False;
      Exit;
    end;
end;

function PrepareToInstall(var NeedsRestart: Boolean): String;
begin
  if not WaitUntilClosed then Result := CustomMessage('Running');
end;

function InitializeUninstall: Boolean;
begin
  Result := WaitUntilClosed;
end;

procedure CurUninstallStepChanged(CurUninstallStep: TUninstallStep);
var
  Command: String;
  DataDir: String;
begin
  if CurUninstallStep <> usPostUninstall then Exit;

  // The program adds this value when it starts with Windows. A copy in another folder keeps its own.
  if RegQueryStringValue(HKCU, RunKey, RunValue, Command) and
    (CompareText(RemoveQuotes(Command), ExpandConstant('{app}\{#AppExe}')) = 0) then
    RegDeleteValue(HKCU, RunKey, RunValue);

  DataDir := ExpandConstant('{localappdata}\ChineseView');
  if DirExists(DataDir) and
    (SuppressibleMsgBox(CustomMessage('DeleteData'), mbConfirmation, MB_YESNO or MB_DEFBUTTON2, IDNO) = IDYES) then
    DelTree(DataDir, True, True, True);
end;
