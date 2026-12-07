; 사용 시간 기록 (UsageTracker) 설치 프로그램 — Inno Setup 6
; 만들기: .\tools\package.ps1 (ISCC에 /DAppVersion=<VERSION> 을 넘긴다) → dist\UsageTracker-v<버전>-setup.exe
;
; - 현재 사용자용 설치: %LOCALAPPDATA%\Programs\UsageTracker (관리자 권한 없음, 폴더 고르기 없음)
; - 자동 시작·시작 메뉴 바로가기는 앱이 처음 실행될 때 스스로 등록한다 (zip으로 쓰던 때와 같음)
; - 자동 업데이트는 앱이 서명된 zip으로 exe만 바꾼다. 앱 목록의 버전은 앱이 시작할 때 맞춘다 (InstallInfo.SyncVersion)
; - 제거: 앱(--uninstall-cleanup)이 자동 시작·바로가기를 지우고 기록 프로그램을 저장 후 종료시킨 뒤 파일을 지우고,
;   기록 데이터(%LOCALAPPDATA%\UsageTracker)를 지울지 묻는다 (기본: 남김)

#ifndef AppVersion
  #error AppVersion을 넘겨야 합니다 (예: ISCC /DAppVersion=0.9.22 installer\UsageTracker.iss)
#endif
#define Root ".."

[Setup]
; AppId는 바꾸지 않는다 (src\InstallInfo.cs의 AppId와 같아야 함)
AppId={{8369FD7B-4D18-43DA-828B-40A7D6973883}
AppName=사용 시간 기록
AppVersion={#AppVersion}
AppVerName=사용 시간 기록 {#AppVersion}
AppPublisher=centreject
AppPublisherURL=https://github.com/centreject/UsageTracker
AppSupportURL=https://github.com/centreject/UsageTracker/issues
AppUpdatesURL=https://github.com/centreject/UsageTracker/releases
UninstallDisplayName=사용 시간 기록 (UsageTracker)
UninstallDisplayIcon={app}\UsageTracker.exe
VersionInfoVersion={#AppVersion}.0
VersionInfoProductName=UsageTracker
PrivilegesRequired=lowest
DefaultDirName={userpf}\UsageTracker
DisableDirPage=yes
DisableProgramGroupPage=yes
MinVersion=10.0
ArchitecturesAllowed=x64compatible
ArchitecturesInstallIn64BitMode=x64compatible
SourceDir={#Root}
OutputDir=dist
OutputBaseFilename=UsageTracker-v{#AppVersion}-setup
SetupIconFile=src\app.ico
WizardStyle=modern
Compression=lzma2/max
SolidCompression=yes
CloseApplications=yes
RestartApplications=no

[Languages]
Name: "korean"; MessagesFile: "compiler:Languages\Korean.isl"

[Files]
Source: "bin\UsageTracker.exe"; DestDir: "{app}"; Flags: ignoreversion
Source: "bin\UsageTracker.exe.config"; DestDir: "{app}"; Flags: ignoreversion

[Run]
; 설치·덮어 설치 뒤 기록 프로그램을 시작한다 (조용한 설치에서도)
Filename: "{app}\UsageTracker.exe"; Description: "사용 시간 기록 시작"; Flags: nowait postinstall

[UninstallRun]
Filename: "{app}\UsageTracker.exe"; Parameters: "--uninstall-cleanup"; Flags: runhidden waituntilterminated; RunOnceId: "UsageTrackerCleanup"

[UninstallDelete]
; 자동 업데이트가 남긴 이전 exe를 지운 뒤 비어 있으면 설치 폴더까지 정리
Type: files; Name: "{app}\UsageTracker.exe*.old"
Type: dirifempty; Name: "{app}"

[Code]
const
  WM_CLOSE = $0010;

function LowerInvariant(S: String): String;
var
  i: Integer;
begin
  // ASCII A-Z를 먼저 소문자로 바꿔 터키어 로캘(I -> ı) 등에서도 .NET ToLowerInvariant()와 일치시킨다
  for i := 1 to Length(S) do
    if (S[i] >= 'A') and (S[i] <= 'Z') then
      S[i] := Chr(Ord(S[i]) + 32);
  Result := AnsiLowercase(S);
end;

function RecorderTitle: String;
begin
  // src\RecorderLink.cs Title(): 클래스 이름 + "|" + 소문자 데이터 폴더
  Result := 'UsageTracker.Recorder|' + LowerInvariant(RemoveBackslashUnlessRoot(ExpandConstant('{localappdata}\UsageTracker')));
end;

// 덮어 설치 전에 실행 중인 기록 프로그램을 저장 후 종료시킨다 (exe가 잠겨 있으면 바꿀 수 없음)
function PrepareToInstall(var NeedsRestart: Boolean): String;
var
  h: HWND;
  i: Integer;
begin
  Result := '';
  h := FindWindowByWindowName(RecorderTitle);
  if h <> 0 then
  begin
    PostMessage(h, WM_CLOSE, 0, 0);
    i := 0;
    while (i < 100) and (FindWindowByWindowName(RecorderTitle) <> 0) do
    begin
      Sleep(100);
      i := i + 1;
    end;
    if FindWindowByWindowName(RecorderTitle) <> 0 then
    begin
      Result := '실행 중인 사용 시간 기록 프로그램을 종료하지 못했습니다. 트레이에서 종료한 뒤 다시 설치해 주십시오.';
      Exit;
    end;
    // 창이 닫힌 직후 프로세스가 exe 잠금을 완전히 놓을 때까지 잠시 대기
    Sleep(250);
  end;
end;

procedure CurUninstallStepChanged(CurUninstallStep: TUninstallStep);
var
  dataDir: String;
  i: Integer;
begin
  if CurUninstallStep = usPostUninstall then
  begin
    dataDir := ExpandConstant('{localappdata}\UsageTracker');
    if DirExists(dataDir) and
       (SuppressibleMsgBox('기록 데이터도 지우시겠습니까?' + #13#10 + dataDir + #13#10#13#10 +
         '''아니요''를 고르면 데이터를 남겨 두고, 다시 설치하면 이어서 기록합니다.',
         mbConfirmation, MB_YESNO or MB_DEFBUTTON2, IDNO) = IDYES) then
    begin
      if not DelTree(dataDir, True, True, True) then
        SuppressibleMsgBox('일부 기록 데이터 파일을 지우지 못했습니다. 폴더를 직접 확인해 주십시오.' + #13#10 + dataDir,
          mbError, MB_OK, IDOK);
    end;
    // 통계 창 → 설정 → 제거 경로에서 빈 설치 폴더가 남은 적이 있어(원인 미확인) 잠시 다시 시도한다.
    // RemoveDir는 비어 있을 때만 지우므로, 파일이 남아 있으면 아무것도 지우지 않는다 (최대 약 3초)
    i := 0;
    while DirExists(ExpandConstant('{app}')) and (i < 15) do
    begin
      if RemoveDir(ExpandConstant('{app}')) then Break;
      Sleep(200);
      i := i + 1;
    end;
  end;
end;
