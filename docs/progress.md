# 진행 상황 (작업 이어받기용)

마지막 갱신: 2026-12-07. 대화 맥락을 압축한 뒤에도 이 문서만 보고 이어서 진행할 수 있게 정리한다.

## 프로젝트 한눈에

- Windows 프로그램 사용 시간 기록 앱. C# / .NET Framework 4.8, 내장 `csc.exe`로 빌드 (`.\build.ps1` → `bin\UsageTracker.exe`)
- 하나의 exe, 두 모드: **기록 모드**(트레이 상주, WinForms 미로드, 메모리 목표 6MB 이하) / **화면 모드** `--ui`(통계 창, 닫으면 프로세스 종료)
- 저장소: https://github.com/centreject/UsageTracker (Public). 버전 규칙: SemVer `0.<단계>.<수정>`, 단계마다 태그 + GitHub 사전 릴리스(zip 첨부), CHANGELOG.md·VERSION 갱신
- 기획 문서(설계·결정 기록): https://claude.ai/artifact/41et4rPaTYw789oRgPpZNt
- 수동 테스트 목록: [manual-tests.md](manual-tests.md)
- 데이터: `%LOCALAPPDATA%\UsageTracker\` (sessions-YYYY-MM.tsv, appinfo.tsv, apps.tsv, groups.tsv, settings.ini, ui.ini, health.tsv, error.log, appid-collisions.tsv — 같은 exe 이름의 다른 앱이 보일 때만 생김. 1.0 뒤 앱 ID 규칙을 바꿀지 이 파일로 판단)
- 범위 밖(사용자 결정): 카테고리 분류, 목표·알림, 이전 기간 비교, CSV 내보내기, 창 제목 저장, 여러 계정 통합

## 현재 상태 (2026-12-07, v0.9.24 릴리스 후)

- 최신 릴리스 **v0.9.24** (2026-12-07, 사전 릴리스, CI 통과, 서명·해시 확인함): PR #12(Antigravity, 1.0.0 전 마감 정리) 병합 — 제거 끝에 빈 설치 폴더를 0.2초 간격 최대 약 3초 다시 RemoveDir(+ `dirifempty`), 기록 삭제·전체 초기화 때 AudioMemory 비움, AtomicFile.WriteAllText를 Flush(true) + MoveFileEx(REPLACE_EXISTING)·읽는 중이면 옛 파일을 옮겨 두고 교체하는 폴백, 고DPI 아이콘·별 여백 ScalePx, SettingsForm 아이콘·글꼴 Dispose, HourlyChart 클릭 위치로 막대 판정·SetBars 때 툴팁 숨김, FormatEdge InvariantCulture. 자체 시험 T61 (61개·377개). 리뷰 중 추가(3ccf083): RemoveDir 재시도, 효과 없는 150ms 대기 제거, Dispose 순서. 가속 시험(12분, 기준 설치본 0.9.23) 핸들 -2.3·메모리 +0.06MB 통과(이번 변경은 반복 경로가 아니라 꼭 필요하진 않았음). 사용자 확인: PR 시험 setup으로 덮어 설치 → 통계 창→설정→제거 뒤 **설치 폴더까지 지워짐** → 다시 설치. 빈 폴더가 남던 원인 자체는 끝내 확인하지 못함(재시도로 해결)
- v0.9.23 (2026-12-07, 사전 릴리스, CI 통과, 서명·해시 확인함): PR #11(Antigravity, v0.9.22 검토) 병합 — 제거 정리에서 모달(소유된) 창부터 WM_CLOSE·창 없으면 강제 종료, 기록 프로그램을 먼저 끄고 등록 삭제, 설정 창 "제거..."는 제거 프로그램을 띄운 뒤 창을 닫음, DPI 이동 시 ratioColWidth 보존·열 수동 조정 뒤 FitNameColumn, iss 로캘 무관 소문자·종료 10초 초과 시 설치 중단·DelTree 실패 안내, package.ps1 릴리스 빌드 -NoTests(exe 295→221KB)·VERSION/ProductVersion 일치·.sig 자체 검증, CI 태그=VERSION·스크립트 구문/BOM·NoTests 가드 검사. 사용자 확인: 덮어 설치·통계 창→설정→제거(데이터 남김)·다시 설치 정상. **미해결(작음)**: 설정 창 경로로 제거하면 빈 `%LOCALAPPDATA%\Programs\UsageTracker` 폴더가 남음(탐색기로 열어 두지 않음, 앱 목록에서 제거한 0.9.22 시험 때는 지워짐) — 원인 미확인
- v0.9.22 (2026-12-07, 사전 릴리스, CI 통과, 서명·해시 확인함): **설치 프로그램 추가** — Inno Setup 6(`installer/UsageTracker.iss`, AppId {8369FD7B-4D18-43DA-828B-40A7D6973883}, `src/InstallInfo.cs`와 같아야 함). 현재 사용자용 `%LOCALAPPDATA%\Programs\UsageTracker`(관리자 권한·폴더 선택 없음), 앱 목록 "사용 시간 기록 (UsageTracker)" 등록, 덮어 설치 전 기록 프로그램 WM_CLOSE, 설치 뒤 시작(통계 창은 안 염). 제거: `--uninstall-cleanup`(자동 시작·바로가기 삭제, 기록 프로그램·통계 창 종료) → 파일 삭제 → 데이터 삭제 여부 질문(기본 남김). 설치본 설정 창 "제거..."는 제거 프로그램 실행. 기록 프로그램 시작 때 앱 목록 DisplayVersion 맞춤(자체 업데이트는 여전히 서명 zip으로 exe 교체). 자체 시험 T60. 사용자가 실제 설치·앱 목록·제거(데이터 남김)·다시 설치 확인. 앱 목록 크기 약 4.4MB는 Inno 제거 프로그램(unins000.exe) 몫. 이 PC에 Inno Setup 6.7.3(사용자 범위, winget) 설치함, CI 이미지에는 기본 포함
- v0.9.21 (2026-12-07, 사전 릴리스, CI 통과, 서명 확인함): PR #9(타임라인 휠 확대 뒤 되돌리기로 처음 상태 복귀, 20단계 넘어도 홈 유지)·PR #10(Antigravity 전수 검토 높음 12건: 년 보기 열린 구간 now 연장, RDP용 GUID_SESSION_DISPLAY_STATUS 우선 구독, lastAliveTs 기반 절전 누락 공백 절단(CutMissedGap·CloseBefore), 일시정지·잠금 중 앱 판별·appinfo 기록 중단, O 뒤 F만으로 복구, NormalizeDataDir·QuoteArg, NO_SELFTEST --selftest 종료 코드 2, 업데이트 RetryAfter 분리 등) 병합. 리뷰 중 추가: 좁은 창에서 이름 열 80px까지 줄여도 모자라면 비율 열을 숫자 자리만 남기고 줄임(8e139b9). 검증: 자체 시험 59개·360개, 가속 시험(12분, 기준 설치본 0.9.20) 핸들 +2.5·메모리 +0.03MB·CPU 0.0385%(기준 0.0400%), 사용자가 시험 창에서 휠 되돌리기·좁은 창 열 확인. RDP·모던 스탠바이 실환경은 미확인(M8)
- v0.9.20 (2026-12-02, 사전 릴리스, CI 통과, 서명 확인함): PR #8(Antigravity, v0.9.19 점검 버그 수정) 병합 — 복구 시 월 파일별 LastFlush, 64비트 IntPtr.ToInt32 제거, 월말 자정 직후 Flush 전 자정 분할, [recover]는 트레이 오류 수에서 제외, --view=0 적용, 타임라인 막대 밖에서 시작한 끌기 무시·캡처 상실 정리·FillRounded 경계 가드. 검증: 자체 시험 57개·322개, 가속 시험(12분, 기준 설치본 0.9.19) 핸들 +1·메모리 -0.04MB, 사용자가 시험 창에서 조작 확인
- v0.9.19 (2026-12-01, 사전 릴리스, CI 통과, 서명 확인함): PR #7(Antigravity, v0.9.18 전체 점검) 병합 — 지난달 미복구 O 구간을 그 파일 LastFlush로 자름, 절전 누락 뒤 WM_TIMECHANGE 선도착 공백 절단, UWP 내부 PID 반영, Charts.cs·UiSupport.cs를 TimelineViewState·TimelineControl·HourlyChart·Theme·IconCache·UiUtil·ListViewSupport·MainViewModel로 분리, build.ps1 -NoTests(NO_SELFTEST), 같은 앱 새로 고침 때 상세 패널 스크롤 유지. 검증: 자체 시험 56개·309개, 정지 화면 5종(시험 데이터 월 다크·라이트·일·년 + 실제 기록 사본 일)이 0.9.18과 픽셀 동일, 가속 시험(12분) 핸들 -0.5·메모리 -0.23MB, 사용자가 시험 창에서 조작 확인(변화 없음). 원격 브랜치 refactor/v0918-full-audit 삭제함
- v0.9.18 (2026-12-01): 통계 창만 — 타임라인에서 이미 선택된 앱 구간을 다시 누르면 선택 해제(SegmentClicked 처리에서 선택이 그 앱 하나면 목록 선택을 지움). 사용자가 시험 창에서 확인
- v0.9.17 (2026-12-01): 통계 창만 — 일 보기 검색·체크 상자 줄 오른쪽 끝 "되돌리기" 단추(TimelineControl.Undo, CanUndo·UndoChanged로 켜고 끔, 주·월·년 숨김). 둘째 줄을 별도 TableLayoutPanel로 묶어 첫 줄 오늘·설정이 밀리지 않게, 단추는 AutoSize(켜진 상태 기본 그리기 여백 때문에 고정 폭이면 "되돌리"로 잘림). 사용자가 시험 창에서 확인
- v0.9.16 (2026-12-01): PR #6(v0.9.15 성능·비효율 개선·죽은 코드 정리: 타임라인 기본 범위 캐시, AppStats 1회 읽기·캐시, Summarize 중복 제거, 비일 보기 타임라인 데이터 생략, 실행기 명령줄 PID+생성 시각 캐시, 프로세스 스냅숏 1회 공유, Audio 세션 열거 통합, 구 monitor 스크립트 삭제) 병합. 가속 시험(12분) 통과: 핸들 -1.5, 메모리 -0.06MB (첫 시도는 PC가 시험 중 70분 절전해 표본 부족으로 중단, 재시험 통과). 화면 비교: 년 화면 아이콘 픽셀 차이만. 자체 시험 55개·290개
- v0.9.15 (2026-12-01): 통계 창만 — 다크 스크롤바(앱 목록은 DarkMode_Explorer·머리글은 DarkMode_ItemsView, 설정 창 ListBox·업데이트 창 여러 줄 TextBox도), 앱 목록 가로 스크롤바 없앰(AppListView가 WM_NCCALCSIZE에서 WS_HSCROLL 제거: 세로 스크롤바가 생긴 뒤 목록이 가로 막대를 다시 계산하지 않아 남았음), 이름 열은 배치 뒤·ClientSizeChanged 때 한 번 더 맞춤
- v0.9.14 (2026-12-01): 통계 창만 — 일 보기 타임라인(친구 피드백): 끌어서 구간 확대(Drag.Select), 확대 시 막대 아래 가로 스크롤바(손잡이 끌기·빈 곳 누르기·Shift+휠, 범위 = 기본 범위 ∪ 지금 보기), "전체 보기" 단추, Z·Ctrl+Z 한 단계 되돌리기(끌기·시간대 막대·전체 보기 때 쌓음, 휠은 안 쌓음, 최대 20). 손잡이 색은 평소에도 보이게(처음엔 다크에서 끌 때만 보인다는 피드백). 끌기·스크롤은 메시지로 흉내 불가라 사용자가 시험 창에서 확인
- v0.9.13 (2026-12-01): 통계 창만 — 목록에서 선택 줄 다시 누르면 즉시 해제(누름을 기본 처리에 넘기지 않고 바로 해제, WM_LBUTTONDBLCLK에서 같은 줄이면 되살려 이름 바꾸기), 일 보기 기간 요약 맨 아래 안내 문구 잘림(많이 쓴 앱이 있으면 안내 생략). 자체 시험 278개, 메시지 클릭 시험으로 즉시 해제·더블클릭 이름 바꾸기 확인
- v0.9.12 (2026-12-01): PR #5(v0.9.10 후속 검토: Tick에서 fgApp이 있어도 실제 맨 앞 창과 대조, 느린 UWP 재판별, 상태 변경 직후 타이머·툴팁 동기화, 삭제·제외 앱 툴팁 잔류 제거, 월말 LastUsed, SlotOf 오버플로, WM_TIMER 무조건 툴팁 갱신 제거, 모달 닫을 때 중복 새로 고침 방지, --data 뮤텍스 분리) 병합. PR #5는 PR #4 브랜치 기준이라 그 브랜치 삭제 때 자동으로 닫혔다가 다시 열고 기준을 main으로 바꿈. 변경 이력 줄이 [0.9.11]에 섞여 [미출시]로 옮김. 가속 시험(12분) 통과: 핸들 +1.0, 메모리 -0.18MB, CPU 0.022%(0.9.10 0.026%). 자체 시험 54개·278개
- v0.9.11 (2026-12-01, 서명 .sig 포함·내장 공개키로 확인함): PR #4(v0.9.10 검토 반영: 기록 삭제 경합, 확인 타이머 10초 제한·제외 앱 제외, 미래 달 파일 복구, 화면 꺼짐=잠금, 2초 미만 시각 보정 무시, 일시정지 재개, 설정 모르는 키 보존, 업데이트 서명) 병합. 검토 중 "메모리 정리 저장 때만"은 되돌림(가속 시험에서 작업 메모리 6~7MB 유지 vs 매분 정리 1.5MB, CPU 차이 1분 약 2ms). main 변경 함께: 통계 창도 활성으로 셈(`AppResolver`에서 IsSelf 제외 해제, CLI 판정만 유지), 실행 시간 열 기본 숨김(`showRunning`), 선택 줄 다시 누르면 해제(`AppListView`), 1분 새로 고침 깜빡임 제거(이중 버퍼·제자리 갱신·`Redraw.Run`), 가속 시험 기본 12분. 가속 시험(12분) 통과: 핸들 +4.0, 메모리 -0.13MB. 자체 시험 52개·266개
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
- **설치본**: PR #12 setup 시험판(표시 0.9.23, 2026-12-07 설치) → 0.9.24로 올릴 것. 그 전 PR #11 setup 시험판(표시 0.9.22). 그 전 v0.9.22 (setup 시험판으로 설치·제거·재설치 뒤 앱 업데이트로 올림. 앱 목록 버전도 0.9.22로 맞춰짐을 사용자가 확인 = InstallInfo.SyncVersion 실사용 확인). 12-01에 0.9.12 → 0.9.14 → 0.9.15 → 0.9.17을 서명 확인 업데이트로 올림(서명 방식 실사용 확인). 11-27 0.9.0 설치 뒤 모두 앱 자체 업데이트로 올림. 11-30 09:48 재부팅 → 로그온 09:49:25, 자동 시작 09:49:45 (M6 두 번째 통과)
- **2026-11-30 확인**: 로그인 자동 시작(M6) 통과 (로그온 09:25:34 → 시작 09:25:51). 11-27 16:58 로그오프 정상 종료, 주말 동안 PC 꺼짐. 0.9.3 깨어 있던 1.1시간: 메모리 최대 4.2MB, CPU 0.027%, 오류 0. 디스크 쓰기 63.5회/시간은 통계 창을 여닫고 ◀▶ 시험하던 시간이라 높음 (통계 창은 새로 고칠 때마다 기록 모드에 저장을 요청, 그 뒤 45분은 약 17회/시간). 핸들 약 476으로 0.8.5(약 372)보다 100개쯤 많지만 늘지 않음 (평탄). 예약 작업 판정은 11-30 09:27에 실행됨
- 0.8.5 설치 정보: `%LOCALAPPDATA%\Programs\UsageTracker\UsageTracker.exe`, 2026-11-27 09:39:53부터 (사용자가 Claude 밖에서 설치)
  - 자동 시작: HKCU Run + Explorer\StartupApproved\Run 등록, 작업 관리자 시작 앱에 "사용"으로 보임. 시작 메뉴 바로가기 "사용 시간 기록"(--ui)
- **v0.8.5 측정 결과 (3.4시간, 2026-11-27 사용자 결정으로 여기서 마침)**: 메모리 최대 4.7MB, CPU 0.03%, 디스크 쓰기 18.1회/시간, 오류 0, 비정상 재시작 0, 절전·복귀 5회 정상, 핸들 375→372(늘지 않음). 모두 통과
- **측정 방식 바꿈 (2026-11-27)**: 버전마다 24시간 전용 측정을 하지 않는다. 기록 모드는 평소에도 `health.tsv`에 1시간마다·시작/종료/절전/복귀 때 자원을 적으므로, 설치 뒤 평소처럼 쓰고 나중에 `.\tools\health-report.ps1`(버전별로 나눠 판정)로 본다. 측정 중이라고 설치본을 못 건드리는 제약 없음. 오래 켜 둘 때 누수는 릴리스 전 가속 시험(`tools\soak.ps1`)으로 본다 → 아래 "릴리스 전 확인 기준"
- 자체 시험: `.\tools\selftest.ps1` → 60개 시험·369개 확인 모두 통과. CI(GitHub Actions)도 빌드+자체 시험 통과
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

1. ~~설치본을 0.9.22로 올리기~~ (12-07 완료). 하루 써 보고 사용 대비 활성 비율 확인: 수정 전(0.9.8 이하) 날마다 24~40% 누락, 0.9.9·0.9.10 33분 표본 3%, 12-01 닫힌 구간 177분 중 7.4%(아침 0.9.10 + 시험용 통계 창 시간 포함). **서명 비밀키 백업** (사용자)
2. **1.0.0 정식 릴리스 결정**: 설치본으로 하루쯤 쓴 뒤 사용자가 "상태 확인"하면 `health-report.ps1`로 판정 → 문제없으면 1.0.0 (--prerelease 빼기)
3. 사용자 손이 필요한 남은 수동 테스트 (장비 필요, 급하지 않음): M8(원격 데스크톱 — 0.9.21에서 세션 화면 알림으로 바뀐 동작 확인 포함), U8·N5(배율 다른 모니터), N2(실제 보조 모니터 시청), N3(물리 게임패드). M4·M6·M7·L5·L8·U1·I4·N4·N6은 통과
4. ~~설정 창 경로 제거 뒤 빈 설치 폴더~~ (0.9.24에서 재시도로 해결, 사용자 확인)
5. 남은 UI 후보 (사용자가 원하면): ④ 년 화면 달력 히트맵 (스팀 Replay 조사에서 나온 것)
6. ~~지난 일~~: 0.9.0~0.9.24 릴리스, PR #2~#12 병합, 설치 프로그램, 리팩토링, 가속 시험 도구, 문구 합니다체 통일 모두 완료
7. ~~원격 브랜치 `refactor/v0918-full-audit` 삭제~~ (12-01 완료)

작업 방식 메모 (2026-12-01): 다른 도구(Antigravity)가 같은 폴더에서 브랜치를 바꾸거나 파일을 고칠 수 있다 → 내 변경은 git worktree(스크래치패드)에서 빌드·커밋하고, PR은 review/prN 로컬 브랜치 worktree에서 main을 합쳐 시험한 뒤 PR 브랜치에 push해 병합. 브랜치를 지우기 전 그 브랜치를 base로 한 PR을 확인. 마우스 조작 확인은 시험 창을 띄워 사용자에게 부탁(메시지로 끌기를 흉내 낼 수 없음). 가속 시험 중 PC가 절전하면 표본 부족으로 실패하니 재시험

화면 조작 시험 방법(재시험 때): 설치본 exe + `--data=<저장소>\testdata-demo`, 시험 창은 화면 왼쪽(Claude 창이 오른쪽을 덮음), 트레이 메뉴 "종료"·설정 변경 금지.
## 릴리스 전 확인 기준 (2026-11-27, 버전마다 24시간 측정 대신)

| 바뀐 곳 | 확인 |
|---|---|
| 통계 창·설정 창만 (src\ui) | 자체 시험 + 같은 시각대 화면 캡처 비교 (창을 닫으면 프로세스가 끝나 장시간 문제 없음) |
| 기록 모드 (Tracker, Env, Program, Audio, AppResolver, Native 등) | 위 + **가속 시험** `.\tools\soak.ps1` (기본 12분 = 1분 주기 약 12시간 분량 (2026-12-01: 하루 켜 두는 시간이 많아야 12시간가량이라 24시간 가정을 줄임. 지금까지 기록 프로그램 한 프로세스의 최장 실행 6시간), 1분마다 일시정지·절전·잠금·설정 다시 읽기·저장·시각 변경 이벤트. 설치된 릴리스를 비교용으로 동시에 돌려 PC 쪽 변화(새 창·소리 장치로 두 프로세스 모두 핸들이 느는 계단)를 빼고, 워밍업 뒤 비교용보다 더 는 양이 핸들 +15·예약 메모리 +1.5MB 이하, 오류 없음, 정상 종료) |
| 절전·잠금·로그인·자동 시작·설치 처리 | 위 + 실제로 한 번씩 (절전 1회, 재부팅 1회) |

- 가속 시험은 시험 폴더(%TEMP%)에서 돌아 설치본과 무관. Claude 안에서 돌려도 된다 (데이터 폴더가 %LOCALAPPDATA% 밖이고 자동 시작을 건드리지 않음)
- 시험 결과 보관: 원격 `test-results` 브랜치(main과 이력 분리)의 `soak/<시각>/candidate.csv·reference.csv`, `selftest/v<버전>.txt`. 시험 데이터 폴더(`data-*`)는 실제 앱 이름·경로가 들어 있어 올리지 않는다
- 설치 뒤에는 평소 사용 중 쌓이는 health.tsv를 `health-report.ps1`로 버전별 판정 (전용 측정 기간 없음)

## 릴리스 절차 (자동 업데이트 때문에 바뀜, 2026-11-27)

- VERSION·CHANGELOG 갱신 → `.\tools\package.ps1 -RequireSignature` (Inno Setup 필수, setup.exe도 만듦) → 커밋·주석 태그·push → `gh release create v<ver> dist\UsageTracker-v<ver>-setup.exe dist\UsageTracker-v<ver>-setup.exe.sha256 dist\UsageTracker-v<ver>.zip dist\UsageTracker-v<ver>.zip.sha256 dist\UsageTracker-v<ver>.zip.sha256.sig --prerelease ...` (파일 5개) (1.0.0부터는 --prerelease 빼기: 1.0 이후 앱은 정식 릴리스만 알림)
- **.sha256 또는 서명(.sha256.sig)이 없으면 앱이 자동 업데이트하지 않고 릴리스 페이지만 연다** (0.9.11부터)
- 서명 비밀키: `%USERPROFILE%\.usagetracker\update-signing-key.xml` (2026-12-01 `tools\make-signing-key.ps1`로 만듦, 저장소 밖, **백업 필요**). 공개키는 `src\UpdateKey.cs`. 예비 키(2026-12-07): 비밀키는 **이 PC가 아닌 다른 컴퓨터에서 만들어 그쪽에 보관** (사용자, 두 키를 한곳에서 함께 잃지 않게. 이 PC에는 없음), 공개키 `UpdateKey.BackupPublicKeyXml`. 주 키를 잃으면 `package.ps1 -KeyPath <예비 키>`로 서명해 릴리스하고, 그 릴리스에서 새 예비 키를 넣는다 (예비 키가 든 0.9.25 이상 설치본에만 통함)
- 0.9.10 이하 설치본은 서명을 확인하지 않으므로 0.9.11로는 기존 방식(해시만)으로 올라간다. 서명 확인은 0.9.11 설치 뒤의 업데이트부터 적용
- 업데이트 확인 상태: 데이터 폴더 update.ini (lastCheck, retryAfter, skip). 시험: `--ui --update-check --manual --yes --data=<시험 폴더>` (--yes는 시험 폴더에서만 팝업 없이 진행)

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
