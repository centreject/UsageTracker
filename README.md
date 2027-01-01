# UsageTracker

[![build](https://github.com/centreject/UsageTracker/actions/workflows/build.yml/badge.svg)](https://github.com/centreject/UsageTracker/actions/workflows/build.yml)

Windows 데스크탑용 프로그램 사용 시간 기록 앱. 백그라운드에 상주하면서 프로그램별 사용 시간을 기록하고, 일·주·월·년 단위로 보여 준다. CPU와 메모리 점유를 최소화하는 것이 최우선 목표다.

## 상태

정식 버전 1.0을 냈고, 백그라운드 프로세스 기록(1.1, [계획](docs/update-plan.md))을 준비하고 있다. 트레이 아이콘을 더블클릭하면 통계 창이 열린다. 변경 내용은 [CHANGELOG.md](CHANGELOG.md), 사람이 확인할 항목은 [docs/manual-tests.md](docs/manual-tests.md) 참고.

## 시험

```powershell
.\tools\selftest.ps1      # 집계 로직 자체 시험 (가짜 시계·창·입력)
.\tools\test-events.ps1   # 실제 실행 + 일시정지·절전·잠금·시각 변경 메시지
```

## 설치

1. [Releases](https://github.com/centreject/UsageTracker/releases)에서 `UsageTracker-v*-setup.exe`를 받아 실행한다. 현재 사용자용으로 `%LOCALAPPDATA%\Programs\UsageTracker`에 설치되며 관리자 권한은 필요 없다. 코드 서명을 하지 않은 파일이라 Windows SmartScreen 경고가 나올 수 있다 ("추가 정보" → "실행").
2. 설치가 끝나면 트레이에 상주하고, Windows 시작 시 자동 실행과 시작 메뉴 바로가기("사용 시간 기록")가 등록된다 (자동 시작은 트레이 메뉴·설정에서 끌 수 있다).
3. 업데이트는 앱이 스스로 확인한다 (트레이 → 업데이트 확인...). 새 설치 파일을 받아 덮어 설치해도 된다.
4. 지울 때는 Windows 설정 → 앱에서 "사용 시간 기록 (UsageTracker)"을 제거한다 (앱 설정 창의 "제거..."도 같다). 기록 데이터(`%LOCALAPPDATA%\UsageTracker`)를 지울지는 제거할 때 묻는다.

릴리스의 `UsageTracker-v*.zip`(+ `.sha256`, `.sha256.sig`)은 앱 자동 업데이트용이다. zip을 풀어 그대로 실행해도 되지만 그때는 앱 목록에 나타나지 않고, 지울 때는 설정 → "제거 준비"를 누른 뒤 폴더를 지운다.

소스에서 설치하려면 `.\tools\install.ps1`을 실행한다 (빌드 → 설치 파일 생성 → 조용히 설치·실행, [Inno Setup 6](https://jrsoftware.org/isinfo.php) 필요).

## 주요 기능

- 파일명이 아닌 알아볼 수 있는 이름으로 표시 (예: `chrome.exe` → Google Chrome), 실행기(Java·Python·Node 등)·터미널 CLI 도구 구분, 사용자가 이름 변경 가능
- 활성 시간(맨 앞 창)과 실행 시간(켜져 있던 시간)을 일·주·월·년 단위로 조회, 정렬, 검색, 즐겨찾기
- 하루 타임라인(확대·이동), 시간대별·추이 그래프, 숨기기, 여러 exe 합치기, 기록 제외
- 프로세스 기록(1.1, 기본 꺼짐): 창이 없는 프로그램까지 언제 CPU·메모리를 썼는지, 무엇이 띄웠는지, PC 전체 CPU·GPU. 자리를 비운 동안 낯선 프로그램이 돌지 않았는지 볼 때
- 소리·전체 화면·맨 앞이 아닌 창의 영상 시청·게임패드 입력을 반영한 자리 비움 판정, 모니터별 배율(Per-Monitor V2) 및 다크 모드 지원
- 기록은 네트워크로 보내지 않음, 창 제목 미저장. 업데이트 확인(일주일에 한 번, 설정에서 끌 수 있음) 때만 GitHub에서 버전 정보를 받음

## 빌드

64비트(x64) Windows에 내장된 .NET Framework 4.8 C# 컴파일러만 있으면 된다.

```powershell
.\build.ps1
```

PowerShell 실행 정책 때문에 `.ps1`이 차단되면 `powershell -ExecutionPolicy Bypass -File .\build.ps1`처럼 실행한다.

결과물은 `bin\UsageTracker.exe`와 `bin\UsageTracker.exe.config`다. 실행하면 트레이에 상주하며 `%LOCALAPPDATA%\UsageTracker\`에 기록한다.

시험할 때는 실제 데이터와 자동 시작을 건드리지 않도록 데이터 폴더를 따로 지정한다.

```powershell
.\tools\test-run.ps1 -Seconds 60 -Extra '--tick=5 --flush=10 --idle=0'
```

| 옵션 | 뜻 |
| --- | --- |
| `--data=폴더` | 데이터 폴더 지정. 지정하면 자동 시작을 등록하지 않는다 |
| `--tick=초` | 주기 작업 간격 (기본 60) |
| `--flush=초` | 저장 간격 (기본 300) |
| `--idle=초` | 자리 비움 기준 (기본: 설정값 5분, 0 = 끔) |

`prototype/`은 1단계 실측용 코드로, 기록용으로 남겨 두었다.

## 버전 관리

[유의적 버전](https://semver.org/lang/ko/)을 따르며, 현재 버전은 [VERSION](VERSION) 파일에 있다. 1.0.0부터는 정식 릴리스만 만들고(설치된 앱은 정식 릴리스만 업데이트로 알린다), 고침은 셋째 자리(예: 1.0.1), 기능 추가는 둘째 자리(예: 1.1.0)를 올린다. 1.0.0 전에는 `0.<단계>.<수정>` 형식의 사전 릴리스였다.
