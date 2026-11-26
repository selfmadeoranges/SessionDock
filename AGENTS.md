# AGENTS.md

SessionDock은 Mirabox StreamDock 293S에 Claude Code와 Codex 세션을 띄우고, 세션 상태를 키 색으로 보여주는 Stream Dock 플러그인이다(C# .NET 8). 이 파일은 이 저장소에서 일하는 코딩 에이전트(Codex 등)를 위한 안내다.

## 먼저 읽을 것

1. [README.md](README.md): 빌드, 설치, hook 설정, 지금 동작
2. [GLOSSARY.md](GLOSSARY.md): 용어. 문서, 주석, 커밋 메시지에 이 용어를 쓴다(세션, 턴, 하위 세션, 칸, 확인, 밀려남 등).
3. [docs/design.md](docs/design.md): 확정한 설계와 "구현하면서 확인할 것"의 실제 결과
4. [docs/adr](docs/adr): 되돌리기 어려운 결정. 특히 ADR 0002(세션 상태를 어디서 읽는지)
5. [.scratch/sessiondock/spec.md](.scratch/sessiondock/spec.md)와 [.scratch/sessiondock/issues](.scratch/sessiondock/issues): 스펙과 티켓
6. 다른 에이전트가 넘긴 일이 있으면 `.scratch/sessiondock/handoff-*.md`

## 빌드와 테스트

```powershell
dotnet build SessionDock.sln
dotnet test SessionDock.sln
```

## 작업 규칙

- 사용자와는 한국어로 소통한다. 문서와 주석도 한국어로 쓴다.
- 테스트 경계는 핵심 로직 `SessionBoard` 하나다. 앱이 남긴 파일 내용(원본)을 그대로 넣고, 칸 모습(`Slots`)과 키를 눌렀을 때 할 일만 확인한다. 내부 필드는 검사하지 않는다.
- 테스트 샘플은 실제 파일 구조를 본뜨되 값은 가짜로 쓴다. 프롬프트나 대화 내용은 넣지 않는다.
- 사용자의 세션 파일(`~/.claude`, `~/.codex`, Claude 앱 데이터)을 조사할 때는 필드 이름, 값의 종류, 개수만 본다. 대화 내용은 출력하지 않는다.
- Codex 내부 SQLite(`state_5.sqlite`, `thread_history_1.sqlite` 등)는 쓰지 않는다(ADR 0002).
- 코드는 읽기 쉽게 쓴다. 명시적인 if/for를 쓰고, 복잡한 LINQ 체인과 불필요한 추상화는 피한다. 주변 파일의 스타일을 따른다.
- 요청받은 범위만 고친다. 관계없는 코드를 리팩터링하지 않는다.
- 동작이 바뀌는 수정은 실패하는 테스트를 먼저 만들고 고친다.

## 하지 말 것 (사용자 확인 없이)

- `scripts/install-plugin.ps1` 실행: Stream Dock을 껐다 켜서 사용자의 기기 화면과 다른 에이전트의 확인 작업을 방해한다.
- `~/.claude/settings.json` 수정: SessionDock hook 5개가 들어 있다. 바꿀 일이 있으면 내용을 보여주고 승인을 받는다.
- `git commit`, `git push`, `git rebase`, 브랜치 삭제: 사용자가 요청할 때만 한다.

## 커밋 메시지 형식

기존 커밋을 따른다: gitmoji + `type(scope): 한국어 설명`. 본문에는 바뀐 내용과 이유를 적는다.

예: `✨ feat(codex): Codex 세션을 GPT 칸에 띄우고 턴 이벤트로 상태 바꾸기`

## 다른 에이전트와 함께 일할 때

Claude Code와 Codex가 이 저장소를 동시에 고칠 수 있다. 같은 파일을 동시에 고치지 않도록 자기 worktree(브랜치)에서 작업하고, `.scratch/sessiondock/handoff-*.md`에 적힌 파일 담당을 지킨다. master에 합치는 일은 사용자가 정한다.
