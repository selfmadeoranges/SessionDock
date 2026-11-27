# SessionDock

Mirabox StreamDock 293S에 Claude Code와 Codex 세션을 띄우고, 세션 상태를 키 색으로 보여주는 Stream Dock 플러그인이다.

- 설계: [docs/design.md](docs/design.md)
- 용어: [GLOSSARY.md](GLOSSARY.md)
- 결정 기록: [docs/adr](docs/adr)

## 빌드와 테스트

```powershell
dotnet build SessionDock.sln
dotnet test SessionDock.sln
```

## 설치

플러그인을 빌드해서 Stream Dock 플러그인 폴더에 설치한다. 실행 중인 플러그인 파일이 잠겨 있어서 Stream Dock을 껐다가 다시 켠다.

```powershell
powershell -ExecutionPolicy Bypass -File scripts\install-plugin.ps1
```

설치한 뒤 Stream Dock의 동작 목록에서 SessionDock 분류의 "세션 키"를 키에 끌어다 놓는다.

설치 스크립트는 Claude Code hook 기록기도 `%LOCALAPPDATA%\SessionDock\hook`에 설치한다. Stream Dock 플러그인 폴더와 따로 두어서 플러그인을 다시 설치해도 hook이 깨지지 않는다.

## Claude Code hook 설정

완료와 중단을 가리려면 `~/.claude/settings.json`에 기록기 hook을 걸어야 한다. 아래 묶음을 각 이벤트 배열에 덧붙인다. 기존 항목은 그대로 둔다.

| 이벤트 | matcher |
|---|---|
| `UserPromptSubmit` | 없음 |
| `PermissionRequest` | `*` |
| `PreToolUse` | `AskUserQuestion` |
| `Stop` | 없음 |
| `StopFailure` | 없음 |

```json
{
  "type": "command",
  "command": "C:/Users/<사용자>/AppData/Local/SessionDock/hook/SessionDock.Hook.exe",
  "args": [],
  "async": true,
  "timeout": 10
}
```

기록기는 `%LOCALAPPDATA%\SessionDock\claude-hook-events.jsonl`에 시각, 세션 id, 이벤트 이름, 도구 이름만 남긴다. 도구가 끝날 때마다 뜨는 hook(`PostToolUse`)은 걸지 않는다. 이유는 ADR 0002에 있다.

## 세션 전용 페이지 만들기

1. Stream Dock에서 세션을 띄울 새 페이지를 하나 만든다.
2. 오른쪽 아래 키 하나를 남기고, 나머지 17개 키에 "세션 키"를 끌어다 놓는다. 세션 키 하나가 칸 하나다.
3. 남긴 키에는 Stream Dock 기본 동작의 페이지 이동 동작을 놓고, 원래 쓰던 페이지로 돌아가게 설정한다.

칸 번호는 세션 키를 놓은 키를 왼쪽 위부터 오른쪽으로 센 순서다. 세션 키는 원하는 만큼만 놓아도 된다.

## 키에 보이는 세션

- 지금 열려 있거나 최근에 쓴 Claude Code 세션(데스크톱 앱 Code 탭, 터미널)과 Codex 세션(ChatGPT 앱, VS Code 확장, 터미널)이 칸마다 하나씩 보인다. 하위 세션도 각자 칸을 받고, 서브에이전트와 예약 작업은 칸을 받지 않는다.
- Codex 제목은 앱의 로컬 표시 제목 캐시를 1초마다 읽어 맞춘다. 새 세션의 제목과 앱에서 바꾼 이름도 다음 갱신에 반영한다. 캐시를 읽지 못하면 제목 색인과 첫 사용자 메시지의 첫 줄을 대신 쓴다.
- 플러그인이 시작될 때 빈 칸은 보관하지 않은 세션으로 최근 활동 순으로 채운다.
- 새 세션이 생기거나 칸 밖의 세션이 작업을 시작하면 빈 칸에 들어간다. 빈 칸이 없으면 마지막 활동이 가장 오래된 대기 세션을 밀어낸다.
- 칸에는 세션이 시작한 순서대로 놓인다. 왼쪽 위가 가장 먼저 시작한 세션이고, 새 세션은 맨 뒤에 붙는다. Claude와 Codex 세션은 나누지 않고 섞는다. 키는 세션이 들어오거나 빠질 때만 움직인다.
- 세션 프로세스가 끝나도 대기로 남는다. 앱에서 보관하거나 삭제한 세션은 상태와 상관없이 바로 빠지고, 뒤의 키가 한 칸씩 당겨진다. 빈 칸은 보관하지 않은 다음 최근 세션이 채운다.
- 턴이 진행되는 동안 분홍으로 1초 주기로 깜빡이고(작업중), 응답이 끝나면 초록으로 켜진다(완료).
- Claude 세션이 권한 승인이나 질문의 답을 기다리면 노랑으로 0.4초 주기로 빠르게 깜빡인다(입력 필요). 승인하거나 답하면 바로 분홍으로 돌아간다. Codex 세션은 입력 필요를 표시하지 않는다.
- Esc로 작업을 중단하면 3초쯤 뒤 어두운 대기로 바뀐다.
- 세션 키를 누르면 완료 표시가 꺼진다(확인). 데스크톱 앱 Claude 세션은 앱에서 그 세션이 열리고, 터미널 세션은 확인만 한다. Codex 세션은 아직 확인만 한다.
- Claude 세션은 완료된 뒤 앱에서 그 세션으로 옮겨 가도 확인된다. 보고 있는 중에 끝난 세션은 키를 누르거나 다른 세션에 갔다 오면 꺼진다.

## 기기 없이 키 모습 보기

예시 세션 네 개를 키 이미지(PNG)로 그려서 폴더에 저장한다.

```powershell
src\SessionDock.Plugin\bin\Debug\net8.0-windows\SessionDock.Plugin.exe --render-samples <폴더>
```

## 깜빡임 시험

`%LOCALAPPDATA%\SessionDock\blink-test` 파일이 있으면 세션이 있는 모든 칸을 작업중으로 깜빡인다. 기기가 여러 키를 한꺼번에 바꿔도 버티는지 볼 때 쓴다. 1초 안에 켜지고, 파일을 지우면 꺼진다.

```powershell
New-Item -ItemType File -Force "$env:LOCALAPPDATA\SessionDock\blink-test"
Remove-Item "$env:LOCALAPPDATA\SessionDock\blink-test"
```

## 로그

플러그인은 창 없이 돌기 때문에 `%LOCALAPPDATA%\SessionDock\plugin.log`에 로그를 남긴다. 플러그인이 시작될 때마다 새로 쓴다.
