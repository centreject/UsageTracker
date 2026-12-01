# 진행 상황 (작업 이어받기용)

마지막 갱신: 2026-11-30 오후. 대화 맥락을 압축한 뒤에도 이 문서만 보고 이어서 진행할 수 있게 정리한다.

## 프로젝트 한눈에

- Windows 프로그램 사용 시간 기록 앱. C# / .NET Framework 4.8, 내장 `csc.exe`로 빌드 (`.\build.ps1` → `bin\UsageTracker.exe`)
- 하나의 exe, 두 모드: **기록 모드**(트레이 상주, WinForms 미로드, 메모리 목표 6MB 이하) / **화면 모드** `--ui`(통계 창, 닫으면 프로세스 종료)
- 저장소: https://github.com/centreject/UsageTracker (Public). 버전 규칙: SemVer `0.<단계>.<수정>`, 단계마다 태그 + GitHub 사전 릴리스(zip 첨부), CHANGELOG.md·VERSION 갱신
- 기획 문서(설계·결정 기록): https://claude.ai/artifact/41et4rPaTYw789oRgPpZNt
- 수동 테스트 목록: [manual-tests.md](manual-tests.md)
- 데이터: `%LOCALAPPDATA%\UsageTracker\` (sessions-YYYY-MM.tsv, appinfo.tsv, apps.tsv, groups.tsv, settings.ini, ui.ini, health.tsv, error.log)
- 범위 밖(사용자 결정): 카테고리 분류, 목표·알림, 이전 기간 비교, CSV 내보내기, 창 제목 저장, 여러 계정 통합

## 현재 상태 (2026-12-01 오전, v0.9.11 릴리스 후)

- 최신 릴리스 **v0.9.11** (2026-12-01, 사전 릴리스, CI 통과, 서명 .sig 포함·내장 공개키로 확인함): PR #4(v0.9.10 검토 반영: 기록 삭제 경합, 확인 타이머 10초 제한·제외 앱 제외, 미래 달 파일 복구, 화면 꺼짐=잠금, 2초 미만 시각 보정 무시, 일시정지 재개, 설정 모르는 키 보존, 업데이트 서명) 병합. 검토 중 "메모리 정리 저장 때만"은 되돌림(가속 시험에서 작업 메모리 6~7MB 유지 vs 매분 정리 1.5MB, CPU 차이 1분 약 2ms). main 변경 함께: 통계 창도 활성으로 셈(`AppResolver`에서 IsSelf 제외 해제, CLI 판정만 유지), 실행 시간 열 기본 숨김(`showRunning`), 선택 줄 다시 누르면 해제(`AppListView`), 1분 새로 고침 깜빡임 제거(이중 버퍼·제자리 갱신·`Redraw.Run`), 가속 시험 기본 12분. 가속 시험(12분) 통과: 핸들 +4.0, 메모리 -0.13MB. 자체 시험 52개·266개
- v0.9.10 (2026-11-30): PR #3(Antigravity, v0.9.8 검토 반영) 병합 — 상세 패널 컨트롤 해제 누수, 일 보기 "24:00", 그래프 문구 겹침·타임라인 확대 아이콘, 체크 상자 너비, 색 배정 기준 팔레트 고정(`Theme.ReferencePalette`)·새 앱 있을 때만 재계산, `FirstRecord` 캐시. v0.9.9와 충돌(시험 번호)은 PR 시험을 T49로 바꿔 해결. 통계 창만 변경이라 가속 시험 없음, 자체 시험 49개·234개, 화면 비교(설치본 0.9.8 대비 체크 상자 줄만 다름). 원격 브랜치 fix/v098-review 삭제함
- v0.9.9 (2026-11-30): 활성 시간 누락 수정. 창 바뀜 알림(EVENT_SYSTEM_FOREGROUND, 비동기)이 늦게 와서 이미 닫힌 창·셸 창으로 "앱 없음"이 되면 다음 전환까지 비던 문제. `OnWinEvent`에서 `GetForegroundWindow()`를 쓰고, `Tracker.NeedsForegroundPoll`인 동안만 1초 타이머(`TimerForegroundId`)로 `PollForeground`. 진단(맨 앞 창 1초 표본 vs 기록, 16:28~16:40): 입력 있던 715초 중 262초 누락, 그중 실제 앱 창 203초·통계 창 31초(설계상 제외)·셸 창 28초. 가속 시험 통과(0.9.8 대비 핸들 -2.0, 메모리 -0.14MB). 자체 시험 48개·227개
- v0.9.8 (2026-11-30): 통계 창 UI/UX 정리 — 외부 AI 평가 두 건을 검토해 맞는 지적만 반영 (CHANGELOG [0.9.8] 참고)
  - 기록 꺼짐 경고 띠 + [기록 시작], 상태 표시줄 "● 기록 중 / ○ 기록 꺼짐"
  - 앱 색: 기록 순서대로 고정(`BuildColorIndex`), 덜 쓰인 팔레트 색 중 아이콘 주된 색(`IconCache.DominantHue`)에 가장 가까운 것. 타임라인 칸 안에 아이콘(`TimelineControl.IconOf`), 범례 확장, 조작 안내는 마우스 올릴 때만
  - 상세 패널: 실행 파일 이름 + 경로 툴팁, 비율 줄 뺌, 다크 스크롤바, 사용한 날은 첫 기록부터(`UsageReader.FirstRecord`). 빈 패널에 처음·마지막 사용, 많이 쓴 앱 3개
  - 그래프 제목·세로축 여백, 첫 기록 전 칸 "기록 전"(`HourlyChart.DimBefore`), 일 보기 시간대 그래프 130px
  - 머리글 툴팁(`HeaderTips`), `Themer.ThemedCheckBox`, 검색창 얇은 테두리·처음 포커스 목록, 선택 줄 강조 띠, 목록 빈 아래쪽 덮기(`ListFiller`), 다크 머리글 흰 막대 제거
  - 확인: 자체 시험 47개·219개 통과, 시험 데이터 캡처(다크·라이트, 일·월·년, 설정 창). 미확인: 마우스 올려야 보이는 툴팁들, 실제 기록(앱 많음)에서의 색 배정
  - 평가 중 반영 안 한 것과 이유: 실행 시간 열 제거(핵심 기능, 시험 데이터라 모두 200시간으로 보였을 뿐), 같은 숫자 숨기기(시험 데이터 탓), "어제 대비"(이전 기간 비교는 범위 밖), 바탕화면 분리(숨기기로 가능)
- v0.9.7 (2026-11-30, 사전 릴리스): 목록 비율 막대(앱 색), 상세 패널 전체 기록·최근 2주·사용한 날·최장 연속 (스팀·스크린 타임 조사에서 고른 ①②)
- v0.9.6 (2026-11-30): PR #2(v0.9.4·0.9.5 검토 반영) 병합 — 업데이트 다운로드 주소 제한·시간 제한·버전 정확 비교·실패 복구, 보조 모니터 시청 되감기 하한, 게임패드 24시간 만료, 고배율 크기 반영, 툴팁 정각 "2시간". 가속 시험 통과(설치본 0.9.5 대비 핸들 -2, 메모리 +0.44MB 이하). 원격 브랜치 fix/v094-review는 남아 있음
- v0.9.5: 통계 창은 지금이 든 기간을 볼 때만 저장 요청 (지난 기간 넘김에 디스크 쓰기 없음). 기록 손실 위험 변화 없음 (기록 모드가 5분마다·절전·종료 때 저장하는 것은 그대로)
- v0.9.4 (2026-11-27): 통계 창 ◀ ▶ 기간 이동 때 버튼 위치 고정 (날짜 칸 기간 종류별 고정 너비)
- v0.9.3: 앱 전체 문구를 합니다체로 통일 (사용자 결정, 앞으로 새 문구도 합니다체). 화면 문구만 바뀜
- v0.9.2: 트레이 "업데이트 확인..." 메뉴, 트레이에서 창 열 때 ShellExecute 대신 CreateProcess(핸들 +75·작업 집합 약 15MB 증가 제거), 옛 exe 정리 재시도. 가속 시험 통과(설치본 0.9.1 대비 핸들 -0.3, 메모리 +0.10MB)
- v0.9.1: 트레이로 연 설정 창의 닫기·Esc 수정. 실제 설치본 0.9.0 → 0.9.1 앱 업데이트(N6) 통과. 그 전 **v0.9.0**: 업데이트 알림·기록 제외·보조 모니터 시청·게임패드·모니터별 배율·코드 정리, 릴리스 전 가속 시험 통과(0.8.5 대비 핸들 +0.7, 메모리 +0.29MB)
- **설치본**: v0.9.10 (2026-11-30 17:17부터, 사용자가 앱 업데이트로). 11-27 0.9.0 설치 뒤 모두 앱 자체 업데이트로 올림. 11-30 09:48 재부팅 → 로그온 09:49:25, 자동 시작 09:49:45 (M6 두 번째 통과)
- **2026-11-30 확인**: 로그인 자동 시작(M6) 통과 (로그온 09:25:34 → 시작 09:25:51). 11-27 16:58 로그오프 정상 종료, 주말 동안 PC 꺼짐. 0.9.3 깨어 있던 1.1시간: 메모리 최대 4.2MB, CPU 0.027%, 오류 0. 디스크 쓰기 63.5회/시간은 통계 창을 여닫고 ◀▶ 시험하던 시간이라 높음 (통계 창은 새로 고칠 때마다 기록 모드에 저장을 요청, 그 뒤 45분은 약 17회/시간). 핸들 약 476으로 0.8.5(약 372)보다 100개쯤 많지만 늘지 않음 (평탄). 예약 작업 판정은 11-30 09:27에 실행됨
- 0.8.5 설치 정보: `%LOCALAPPDATA%\Programs\UsageTracker\UsageTracker.exe`, 2026-11-27 09:39:53부터 (사용자가 Claude 밖에서 설치)
  - 자동 시작: HKCU Run + Explorer\StartupApproved\Run 등록, 작업 관리자 시작 앱에 "사용"으로 보임. 시작 메뉴 바로가기 "사용 시간 기록"(--ui)
- **v0.8.5 측정 결과 (3.4시간, 2026-11-27 사용자 결정으로 여기서 마침)**: 메모리 최대 4.7MB, CPU 0.03%, 디스크 쓰기 18.1회/시간, 오류 0, 비정상 재시작 0, 절전·복귀 5회 정상, 핸들 375→372(늘지 않음). 모두 통과
- **측정 방식 바꿈 (2026-11-27)**: 버전마다 24시간 전용 측정을 하지 않는다. 기록 모드는 평소에도 `health.tsv`에 1시간마다·시작/종료/절전/복귀 때 자원을 적으므로, 설치 뒤 평소처럼 쓰고 나중에 `.\tools\health-report.ps1`(버전별로 나눠 판정)로 본다. 측정 중이라고 설치본을 못 건드리는 제약 없음. 오래 켜 둘 때 누수는 릴리스 전 가속 시험(`tools\soak.ps1`)으로 본다 → 아래 "릴리스 전 확인 기준"
- 자체 시험: `.\tools\selftest.ps1` → 48개 시험·226개 확인 모두 통과. CI(GitHub Actions)도 빌드+자체 시험 통과
- 맥 버전: 사용자에게 맥이 없어 보류 (2026-11-30). 하게 되면 Swift 메뉴 막대 앱으로 새로 만들고 기록 형식·규칙·시험 시나리오를 가져가는 방향

## ⚠ 2026-11-27 발견: Claude 앱 안에서 실행한 프로세스는 가상화된다

- Claude 데스크톱 앱(MSIX 패키지 Claude_pzs8sxrjxfjjc)의 셸에서 띄운 프로세스는 샌드박스를 꺼도 `%LOCALAPPDATA%`·`%APPDATA%` 쓰기가 `%LOCALAPPDATA%\Packages\Claude_pzs8sxrjxfjjc\LocalCache\...`로, HKCU 쓰기가 `...\SystemAppData\Helium\User.dat`로 가고, Claude 앱이 꺼지면 함께 종료된다 (job 객체)
- 그래서 Claude가 install.ps1로 설치·실행한 기록 프로그램은 자동 시작 등록이 Windows에 안 보였고(작업 관리자 시작 앱에 없음, 로그인 때 실행 안 됨), 2026-11-26 16:32 Claude 앱 종료 때 같이 꺼졌다 → **24시간 측정 무효, v0.8.3 자동 시작 수정도 검증 안 됨**
- 11-25 이후 기록 데이터는 `...\Packages\Claude_pzs8sxrjxfjjc\LocalCache\Local\UsageTracker\`에 있다 → 사용자가 Claude 밖에서 실제 폴더로 옮김
- 2026-11-27 09:29 사용자가 Claude 밖에서 데이터 복사(robocopy) 후 기록 프로그램 직접 실행 (pid 17932, job 밖). 작업 관리자 시작 앱에 UsageTracker.exe "사용"으로 보임. 가상 사본은 `...\LocalCache\Local\UsageTracker.claude-virtual-backup-20261127`로 이름 바꿔 보관 (Claude 쪽 읽기가 실제 폴더를 보도록)
- 사용자 결정: 측정은 v0.8.5 설치 뒤에. 2026-11-27 v0.8.4·v0.8.5 릴리스, PR #1 병합 완료. **설치는 사용자가 Claude 밖 PowerShell에서** `powershell -ExecutionPolicy Bypass -File .\tools\install.ps1 -NoBuild`
- Claude 세션에서 `%LOCALAPPDATA%\UsageTracker`에 쓰면 가상 사본이 다시 생겨 읽기가 틀어진다 → 읽기만
- **규칙: 실제 기록 프로그램 설치·실행은 사용자가 Claude 밖 PowerShell/탐색기에서 한다.** Claude는 `--data=<저장소 폴더>` 시험만 한다 (저장소 폴더는 가상화되지 않음)

## 남은 일 (순서대로)

1. **설치본을 0.9.11로 올리기** (트레이 → 업데이트 확인..., 0.9.10은 서명 확인 전이라 해시만으로 올라감). 올린 뒤 하루 써 보고 사용 대비 활성 비율(수정 전 60~76%, 0.9.9 이후 33분 표본 97%), 깜빡임 사라짐, 실제 절전·화면 꺼짐 1회 확인. **서명 비밀키 백업** (사용자)
2. **1.0.0 정식 릴리스 결정**: 설치본으로 하루쯤 쓴 뒤 사용자가 "상태 확인"하면 `health-report.ps1`로 판정 → 문제없으면 1.0.0 (--prerelease 빼기)
3. 사용자 손이 필요한 남은 수동 테스트 (장비 필요, 급하지 않음): M8(원격 데스크톱), U8·N5(배율 다른 모니터), N2(실제 보조 모니터 시청), N3(물리 게임패드). M4·M6·M7·L5·L8·U1·I4·N4·N6은 통과
4. 남은 UI 후보 (사용자가 원하면): ④ 년 화면 달력 히트맵 (스팀 Replay 조사에서 나온 것)
5. ~~지난 일~~: 0.9.0~0.9.11 릴리스, PR #2·#3·#4 병합, 리팩토링, 가속 시험 도구, 문구 합니다체 통일 모두 완료

화면 조작 시험 방법(재시험 때): 설치본 exe + `--data=<저장소>\testdata-demo`, 시험 창은 화면 왼쪽(Claude 창이 오른쪽을 덮음), 트레이 메뉴 "종료"·설정 변경 금지.
## 릴리스 전 확인 기준 (2026-11-27, 버전마다 24시간 측정 대신)

| 바뀐 곳 | 확인 |
|---|---|
| 통계 창·설정 창만 (src\ui) | 자체 시험 + 같은 시각대 화면 캡처 비교 (창을 닫으면 프로세스가 끝나 장시간 문제 없음) |
| 기록 모드 (Tracker, Env, Program, Audio, AppResolver, Native 등) | 위 + **가속 시험** `.\tools\soak.ps1` (기본 12분 = 1분 주기 약 12시간 분량 (2026-12-01: 하루 켜 두는 시간이 많아야 12시간가량이라 24시간 가정을 줄임. 지금까지 기록 프로그램 한 프로세스의 최장 실행 6시간), 1분마다 일시정지·절전·잠금·설정 다시 읽기·저장·시각 변경 이벤트. 설치된 릴리스를 비교용으로 동시에 돌려 PC 쪽 변화(새 창·소리 장치로 두 프로세스 모두 핸들이 느는 계단)를 빼고, 워밍업 뒤 비교용보다 더 는 양이 핸들 +15·예약 메모리 +1.5MB 이하, 오류 없음, 정상 종료) |
| 절전·잠금·로그인·자동 시작·설치 처리 | 위 + 실제로 한 번씩 (절전 1회, 재부팅 1회) |

- 가속 시험은 시험 폴더(%TEMP%)에서 돌아 설치본과 무관. Claude 안에서 돌려도 된다 (데이터 폴더가 %LOCALAPPDATA% 밖이고 자동 시작을 건드리지 않음)
- 설치 뒤에는 평소 사용 중 쌓이는 health.tsv를 `health-report.ps1`로 버전별 판정 (전용 측정 기간 없음)

## 릴리스 절차 (자동 업데이트 때문에 바뀜, 2026-11-27)

- VERSION·CHANGELOG 갱신 → `.\tools\package.ps1 -RequireSignature` → 커밋·주석 태그·push → `gh release create v<ver> dist\UsageTracker-v<ver>.zip dist\UsageTracker-v<ver>.zip.sha256 dist\UsageTracker-v<ver>.zip.sha256.sig --prerelease ...` (1.0.0부터는 --prerelease 빼기: 1.0 이후 앱은 정식 릴리스만 알림)
- **.sha256 또는 서명(.sha256.sig)이 없으면 앱이 자동 업데이트하지 않고 릴리스 페이지만 연다** (0.9.11부터)
- 서명 비밀키: `%USERPROFILE%\.usagetracker\update-signing-key.xml` (2026-12-01 `tools\make-signing-key.ps1`로 만듦, 저장소 밖, **백업 필요**). 공개키는 `src\UpdateKey.cs`. 키를 잃으면 새 키를 만들어 공개키를 바꾼 버전을 한 번 수동 설치로 배포해야 한다
- 0.9.10 이하 설치본은 서명을 확인하지 않으므로 0.9.11로는 기존 방식(해시만)으로 올라간다. 서명 확인은 0.9.11 설치 뒤의 업데이트부터 적용
- 업데이트 확인 상태: 데이터 폴더 update.ini (lastCheck, skip). 시험: `--ui --update-check --manual --yes --data=<시험 폴더>` (--yes는 시험 폴더에서만 팝업 없이 진행)

## 작업 규칙·주의 (지금까지 겪은 것)

- PowerShell 5.1: 한글이 든 .ps1은 UTF-8 **BOM**으로 저장. 커밋 메시지는 BOM 없이 파일로 써서 `git commit -F`
- PowerShell에서 함수 이름 `R` 금지 (Invoke-History 별칭). `FindWindow(..., $null)`은 ""로 넘어가니 `[NullString]::Value`
- git·gh는 PATH 갱신 필요: `$env:Path = [Environment]::GetEnvironmentVariable('Path','Machine') + ';' + [Environment]::GetEnvironmentVariable('Path','User')`
- 커밋 메시지 끝: `Co-Authored-By: Claude Opus 5.5 <noreply@anthropic.com>`
- 화면 확인: `.\tools\snap.ps1 -Title '사용 시간 기록' -Out <png>` (DPI 인식 캡처), 통계 창 시험 옵션 `--view=0..3 --select=<앱ID> --theme=dark|light --favonly --search=`
- 화면 캡처 스크립트 (UI 변경 확인용, 화면 조작 권한 없이 PrintWindow): `tools\ui-shots.ps1`(월 다크·라이트, 일, 년) · `tools\ui-day-shot.ps1`(일 보기에서 ◀ N번 → 타임라인). 시험 데이터 `testdata-demo`는 11-07~11-26 기록, 오늘 날짜에는 기록 없음. 캡처는 사용자 화면에 창이 잠깐 뜬다
- 화면 조작(computer-use)으로는 트레이 오른쪽 클릭 불가 (탐색기는 클릭 등급). 트레이 메뉴 시험은 사용자에게 부탁
- 통계 창은 `AutoScaleMode.Dpi`지만 크기는 직접 `ScalePx`로 정한다. 이 PC는 125%(DPI 120) 모니터 하나
- 리팩토링 검증(2026-11-27에 쓴 방법): 바꾸기 전 exe를 따로 복사해 두고, 같은 시험 데이터 사본으로 `--ui --view=N` 창을 PrintWindow로 캡처해 해시 비교(같은 시각대에 찍어야 함) + 시험 폴더 기록 모드에 WM_COMMAND·WM_COPYDATA·WM_CLOSE를 보내 옛·새 결과 비교
- 코드 지도: 기록 파일 형식 `SessionFormat`, 기록 모드 연락 `RecorderLink`, key=value 파일 `IniFile`(AtomicFile.cs), 자체 시험은 `SelfTest.cs`(실행·도우미) + `SelfTest.Tracker/Data/Apps.cs`
- 시험 스크립트: `tools\test-run.ps1`, `tools\test-events.ps1`(일시정지·절전·잠금·시각 변경 메시지), `tools\selftest.ps1`, 진단 `--probe=<파일>`
- 로그인 사용자 GitHub 계정: centreject (gh 로그인은 외부 Chrome으로, 터미널에서 Enter 먼저 누르고 브라우저에서 승인)
