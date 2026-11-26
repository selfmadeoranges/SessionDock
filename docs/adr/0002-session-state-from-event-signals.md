# 세션 상태를 읽는 곳: Claude는 hook과 세션 프로세스 파일, Codex는 rollout 기록

Claude Code 세션 상태는 두 신호가 나눠 맡는다. hook(프롬프트 제출, 권한 요청, 질문, 도구 끝, 응답 끝)은 입력 필요와 완료를 구분한다. `~/.claude/sessions/<pid>.json`의 `status`는 턴의 시작(`busy`)과 끝(`idle`)을 알린다. 이걸로 사람의 프롬프트 없이 시작된 턴과 사람이 중단한 턴을 잡는다. 이 파일은 살아 있는 세션을 찾고 프로세스가 죽었는지 확인하는 데도 쓴다. Codex 세션 상태는 rollout 기록 파일의 이벤트(`task_started`, `task_complete`, `turn_aborted`)에서 읽는다.

처음에는 문서가 있는 hook만 쓰려고 했다. 하지만 hook만으로는 두 가지를 놓친다. 하나는 백그라운드 서브에이전트가 끝나거나 하위 세션이 보고해서 부모가 스스로 다시 시작한 턴인데, 이때는 프롬프트 제출 hook이 오지 않는다. 다른 하나는 사람이 Esc로 중단한 턴인데, 이때는 응답 끝 hook이 오지 않는다(둘 다 구현할 때 확인한다). 반대로 `status`만 쓰면 값이 `busy`와 `idle`뿐이라 입력 필요를 구분할 수 없다.

Codex에는 턴 상태와 읽음 표시를 담은 SQLite(`state_5.sqlite`, `thread_history_1.sqlite`)도 있다. 하지만 문서가 없고, 파일 이름에 스키마 버전이 붙어 있어서 앱이 업데이트되면 형식이 바뀔 수 있다. 그래서 쓰지 않는다.

## Consequences

- `~/.claude/settings.json`에 SessionDock용 hook을 추가해야 한다.
- `sessions/<pid>.json`은 문서가 없는 내부 파일이다. 형식이 바뀌면 프롬프트 없이 시작된 턴과 중단을 놓친다. 그때도 프롬프트 제출, 권한 요청, 응답 끝은 hook으로 동작하고, 멈춘 작업중은 30분 기준으로 대기로 내려간다.
- Codex에서는 승인 대기를 알리는 이벤트를 찾지 못했다. 그래서 Codex 세션은 입력 필요를 표시하지 않고, 승인을 기다리는 동안에도 작업중으로 보인다.
- 세션 제목은 내부 파일(Claude `local_*.json`, Codex `session_index.jsonl`)에서 가져온다. 이 형식이 바뀌면 제목만 깨지고 세션 상태는 영향을 받지 않는다.
