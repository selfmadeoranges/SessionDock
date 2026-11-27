# Codex 인계 (2026-11-26)

Claude Code 세션에서 설계하고 티켓 01~04를 끝낸 뒤, Codex 쪽 일을 Codex에 넘기려고 쓴 문서다. 먼저 [AGENTS.md](../../AGENTS.md)를 읽는다.

## 지금 상태

- master `4f09066`: 티켓 01~04가 끝났다. 실제 기기에서 확인한 것은 이렇다.
  - Claude Code 세션과 Codex 세션이 최근 활동 순으로 섞여 칸을 받고, 하위 세션도 각자 칸을 받는다.
  - Claude: 작업중(분홍, 1초 주기), 입력 필요(노랑, 0.4초 주기), 완료(초록), 중단 3초 뒤 대기가 모두 동작한다. 승인하는 순간 바로 작업중으로 돌아간다.
  - Codex: GPT 배지로 칸에 들어오고 작업중, 완료, 대기가 동작한다. 입력 필요는 표시하지 않는다(승인 대기 신호가 없음).
- 남은 티켓: 05(키 누르기와 확인), 06(30분 기준과 전체 점검).

## 티켓 05 (Claude 쪽과 공통 뼈대): 끝남

아래 공통 뼈대는 Claude가 만들어 실제 기기에서 확인했다. Codex의 C2는 이 작업이 master에 커밋된 뒤에 시작한다. 커밋 해시는 사용자가 알려준다.

C2에서 쓸 곳:

- `SessionBoard.cs`의 `TrackedSession.OpenLink`(string?): 키를 누르면 여는 링크. null이면 확인만 한다. Claude 쪽은 `ApplyClaude`가 채운다. Codex 쪽은 `AddCodexThread`에서 채우면 된다.
- `SessionBoard.Press(int slotNumber)`: 이미 Codex 세션에도 동작한다(완료 → 대기, `OpenLink` 반환). 고칠 필요가 없다.
- 테스트 예: `tests/SessionDock.Core.Tests/SessionBoardPressTests.cs`의 `Pressing_a_done_codex_session_acknowledges_it`. C2의 테스트는 `SessionBoardCodexTests.cs`에 더한다.

뼈대의 내용:

- `SessionBoard.Press(int slotNumber)`: 키를 눌렀을 때 부른다. 완료 세션은 대기로 바꾸고(확인), 열어야 할 링크를 돌려준다. 빈 칸이거나 링크가 없는 세션이면 `null`이다(확인만 한다).
- 세션마다 여는 링크(`TrackedSession`의 링크 속성)를 에이전트별 반영 코드가 채운다.
  - Claude 데스크톱 앱 세션: `claude://claude.ai/epitaxy/<local_세션id>`
  - Claude 터미널 세션: 링크 없음(확인만)
  - Codex 스레드: C2에서 Codex가 채운다.
- Claude 세션은 완료된 뒤 앱에서 그 세션으로 옮겨 가면(Code 탭 메타데이터의 `lastFocusedAt`이 완료 시각보다 뒤) 확인으로 친다.
- 플러그인은 Stream Dock의 `keyDown`을 받아 `Press`를 부르고, 링크가 있으면 연다.

05를 조사하며 확인한 사실:

- `claude://claude.ai/epitaxy/<local_세션id>`는 Claude 앱이 자기 세션 링크로 내놓는 형식이다.
- `codex://threads/<스레드id>`는 ChatGPT 앱(`OpenAI.Codex` 패키지)의 `app.asar` 안에서 스레드를 여는 경로로 여러 번 쓰인다. 직접 열어 보는 확인은 아직 안 했다.
- 이 PC의 평문 rollout 첫 줄(`session_meta`)에서 본 `originator`와 `source`:
  - `originator=Codex Desktop, source=vscode, thread_source=user` 7개
  - `originator=codex_work_desktop, source=vscode, thread_source=user` 2개
  - `originator=Codex Desktop, source={subagent 객체}, thread_source=subagent` 2개
  - VS Code 확장이나 터미널(`codex` CLI)에서 만든 스레드는 기록에 없어서 그 `originator` 값은 모른다.
- `lastFocusedAt`은 앱에서 그 세션으로 옮겨 간 순간의 시각이고, 보고 있는 동안에는 바뀌지 않는다.

## Codex에 맡기는 일

### C1. 제목 없는 Codex 스레드의 제목 (사용자 결정 필요)

지금은 제목 색인(`~/.codex/session_index.jsonl`)에 이름이 없는 스레드가 "새 세션"으로 보인다(이 PC에서 9개 중 2개). 앱은 이런 스레드에 첫 프롬프트를 제목으로 보여주는 것으로 보인다. 맞추려면 rollout에서 첫 사용자 메시지를 읽어야 한다.

- 시작 전에 사용자에게 할지 말지 묻는다. 대화 내용을 읽는 일이라서다. 하기로 하면 제목으로 쓸 만큼만(예: 첫 줄, 일정 길이) 메모리에 두고, 로그나 파일에 남기지 않는다.
- 어느 rollout 줄이 첫 사용자 메시지인지는 실제 파일의 `type`과 `payload.type`, `role` 같은 필드 이름으로 확인한다. 내용은 출력하지 않는다.
- 테스트: 색인에 이름이 있으면 그 이름, 없으면 첫 사용자 메시지, 둘 다 없으면 "새 세션".
- 이 일은 C2와 상관없이 바로 시작할 수 있다.

### C2. Codex 키 누르기 링크 (Claude의 05 뼈대가 master에 들어간 뒤)

- `CodexSessionMeta`에 `originator`를 읽게 한다.
- 데스크톱 앱 스레드(`originator`가 `Codex Desktop`이나 `codex_work_desktop`)는 링크를 `codex://threads/<스레드id>`로 채운다. 그 밖의 값(VS Code 확장, 터미널, 모르는 값)은 링크를 비워서 확인만 하게 한다.
- 테스트: 데스크톱 앱 스레드 키를 누르면 링크가 나오고 완료가 대기로 바뀐다. 그 밖의 스레드는 링크 없이 대기로만 바뀐다.
- 실제로 `codex://threads/<id>`가 그 스레드를 여는지는 사용자에게 확인을 부탁한다. 열리지 않으면 `codex://`(앱만 앞으로)로 바꾸는 것을 제안한다.

### C3. Codex 쪽 기록 시각 채우기 (티켓 06의 30분 기준)

Claude가 공통 부분 `SessionBoard.CheckStalledTurns(now)`를 만들었다. 작업중(입력 필요 포함)인 세션의 `TrackedSession.LastRecordAt`이 30분 넘게 지나면 대기로 내린다. `LastRecordAt`이 0인 세션은 건너뛰어서, 지금은 Codex 세션에 30분 기준이 걸리지 않는다. Codex는 프로세스 확인이 없어서 앱이 비정상 종료되면 `task_complete`가 오지 않아 작업중으로 계속 남는다. 그래서 Codex에 꼭 필요한 기준이다.

- `ApplyCodexRollout`에서 rollout의 모든 줄(턴 이벤트뿐 아니라 도구 호출, 메시지 등)의 시각으로 `LastRecordAt`을 갱신한다. 지금 `LastActivity`는 턴 시작과 끝에서만 갱신돼서, 그대로 쓰면 30분 넘게 걸리는 긴 Codex 작업이 중간에 대기로 잘못 내려간다.
- 서브에이전트 스레드의 rollout(`source`가 부모를 가리키는 객체)에 줄이 생기면 부모 스레드의 `LastRecordAt`도 갱신한다. 부모가 서브에이전트를 기다리는 동안 부모 rollout은 조용할 수 있다.
- `CheckStalledTurns`는 고칠 필요가 없다. `LastRecordAt`만 채우면 Codex 세션에도 30분 기준이 걸린다.
- 테스트: `tests/SessionDock.Core.Tests/SessionBoardStalledTests.cs`의 `Codex_working_session_is_not_timed_out_until_codex_records_every_line`는 이 일이 끝나면 바뀌어야 한다. Codex 테스트 파일로 옮겨서 "30분 동안 rollout 줄이 없으면 대기", "서브에이전트 rollout 줄이 생기면 유지"로 바꾼다.
- C3는 C1, C2와 상관없이 시작할 수 있다. 공통 부분은 이 작업이 master에 커밋된 뒤에 보인다.

### 참고: 칸 순서와 보관 처리 (2026-11-27, Claude가 고침)

사용자 승인을 받아 Claude가 Codex 담당 파일도 함께 고쳤다. C3는 이 변경이 들어간 master 위에서 시작한다.

- 칸 순서: 칸을 얻은 세션은 시작한 순서(`TrackedSession.StartedAt`)대로 보인다. Codex 스레드의 시작 시각은 `AddCodexThread`가 `session_meta` 시각으로 채운다.
- 보관·삭제: `CodexCollector`가 사라진 rollout 파일 경로를 `CodexChanges.RemovedFiles`로 넘기고, `SessionBoard.ApplyCodex`의 세 번째 매개변수 `removedFiles`로 받아 그 스레드를 잊는다(칸에서 바로 빠짐). 파일이 다시 나타나면 처음부터 읽혀서 다시 올라온다.
- 테스트: `SessionBoardCodexTests.cs`에 보관·삭제 테스트 2개를 더했다. 시작 순서에 맞춰 몇몇 테스트의 기대값과 `session_meta` 시각을 고쳤다.

### 참고: 공개 저장소에 올리며 기록을 다시 씀 (2026-11-27)

GitHub 공개 저장소(selfmadeoranges/SessionDock)에 올리기 전에, 사용자 결정으로 master 기록 전체를 다시 썼다. 커밋 작성자 메일을 GitHub noreply 주소로 바꾸고, 테스트 샘플의 회사 프로젝트 폴더 이름을 `SampleApp`으로 바꿨다. 그래서 모든 커밋 해시가 바뀌었다.

- Codex worktree(`SessionDock-codex-c1`, `-c2`, `-codex-title`)는 옛 커밋을 가리킨다. 새 작업은 지금 master에서 새로 시작한다. 옛 커밋 위에서 만든 브랜치를 그대로 합치면 같은 내용의 커밋이 두 벌 생긴다.
- 이 저장소에서 커밋할 때는 noreply 주소를 쓴다(저장소 설정 `user.email`에 들어 있다). 회사 메일을 쓰지 않는다.

## 파일 담당

같은 파일을 동시에 고치지 않도록 나눈다.

| 담당 | 파일 |
|---|---|
| Codex | `src/SessionDock.Core/CodexRecords.cs`, `src/SessionDock.Plugin/CodexCollector.cs`, `tests/SessionDock.Core.Tests/CodexFiles.cs`, `tests/SessionDock.Core.Tests/SessionBoardCodexTests.cs`, 그리고 `SessionBoard.cs` 안의 Codex 부분(`ApplyCodex`, `ApplyCodexRollout`, `AddCodexThread`, Codex 전용 필드) |
| Claude | 그 밖의 모든 파일. `SessionBoard.cs`의 Claude 부분과 공통 부분(`Press`, `Arrange`, `TrackedSession` 공통 속성), `DockController`, `StreamDockConnection`, `KeyRenderer`, hook 기록기, 설치 스크립트, 설계 문서와 ADR |

`SessionBoard.cs`의 공통 부분을 바꿔야 하면 사용자를 통해 Claude 쪽에 알린다. 티켓 파일(`.scratch/sessiondock/issues/05-*.md`)의 Comments에는 Codex 쪽 결과를 덧붙여도 된다.

## 작업 방식

- Codex 자기 worktree(브랜치)에서 작업한다. master로 합치는 일과 충돌 해결은 사용자가 정한다.
- `scripts/install-plugin.ps1`은 실행하지 않는다. 기기 확인은 master에 합친 뒤 한 번에 한다.
- `dotnet test SessionDock.sln`이 통과해야 끝난 것이다.
- 끝나면 바뀐 파일, 테스트 결과, 확인하지 못한 것을 사용자에게 보고한다.
