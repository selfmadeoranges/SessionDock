namespace SessionDock.Core;

/// <summary>
/// 세션과 칸을 관리하는 핵심 로직. 앱이 남긴 파일 내용을 그대로 받아 해석하고,
/// 칸마다 어떤 세션을 어떤 상태로 보여줄지 정한다. 파일, 소켓, 시계는 직접 다루지 않는다.
/// </summary>
public sealed class SessionBoard
{
    // 비동기 hook은 프로그램이 뜨는 시간만큼(이 PC에서 약 0.5초) 늦게 기록된다. 그래서 응답 끝 hook 없이
    // status가 idle이 돼도 이만큼은 응답 끝 기록을 기다린 뒤에 중단으로 본다.
    private const long InterruptGraceMs = 3000;

    // 작업중인데 이만큼 기록이 없으면 앱이 비정상 종료된 것으로 보고 대기로 내린다.
    private const long StalledTurnMs = 30 * 60 * 1000;

    private readonly Dictionary<string, TrackedSession> _sessions = new();

    // hook 이벤트는 CLI 세션 id로 온다. 데스크톱 앱 세션은 local_ id로 묶으므로 둘을 잇는다.
    private readonly Dictionary<string, string> _keyByCliSessionId = new();

    // 칸을 차지한 세션의 키. 칸에 보이는 순서는 이 목록의 순서가 아니라 세션이 시작한 순서다(PlacedInStartOrder).
    private readonly List<string> _placed = new();

    private int _slotCount;

    // 첫 기록을 받은 뒤부터 새로 보이는 세션을 "새 세션"으로 본다.
    private bool _hasReceivedRecords;

    // Codex 첫 기록(플러그인을 시작할 때 읽은 지난 기록)을 반영했는지. 그 뒤로 칸 밖에서 작업을 시작한 Codex 세션만 칸을 원한다.
    private bool _hasReceivedCodexRecords;

    // rollout 파일마다 스레드 id. 서브에이전트도 시각을 부모에게 전달하려고 기억하며, 일회성 실행은 null이다.
    private readonly Dictionary<string, string?> _codexThreadByFile = new(StringComparer.OrdinalIgnoreCase);

    // 서브에이전트의 부모와 스레드별 마지막 기록 시각. 부모 파일을 나중에 읽어도 시각을 잃지 않는다.
    // 중간 서브에이전트의 파일이 사라져도 그 아래에서 계속 일하는 서브에이전트를 위해 부모 연결은 남긴다.
    private readonly Dictionary<string, string> _codexParentByThread = new();
    private readonly Dictionary<string, long> _codexLastRecordAtByThread = new();

    // Codex 스레드 id마다 제목 색인의 thread_name. 같은 id가 여러 번 나오면 나중 줄이 이긴다.
    private readonly Dictionary<string, string?> _codexTitles = new();

    // 제목 색인에 이름이 없을 때 쓰는 첫 사용자 메시지의 첫 줄. 최대 80자만 메모리에 둔다.
    private readonly Dictionary<string, string> _codexFirstUserTitles = new();

    public IReadOnlyList<SlotView> Slots
    {
        get
        {
            List<TrackedSession> ordered = PlacedInStartOrder();
            var views = new List<SlotView>(_slotCount);
            for (int i = 0; i < _slotCount; i++)
            {
                if (i >= ordered.Count)
                {
                    views.Add(SlotView.Empty(i + 1));
                    continue;
                }

                TrackedSession session = ordered[i];
                views.Add(new SlotView(i + 1, session.Agent, session.Title, session.State, session.ProjectName));
            }

            return views;
        }
    }

    /// <summary>
    /// 세션 키가 놓인 키 수가 바뀌었을 때 부른다. 늘어난 칸은 최근 세션으로 채우고,
    /// 칸이 줄면 마지막 활동이 가장 오래된 세션부터 칸을 잃는다.
    /// </summary>
    public void SetSlotCount(int count)
    {
        _slotCount = count;
        while (_placed.Count > _slotCount)
        {
            string leaving = LeastRecentPlaced(idleOnly: false)!;
            _placed.Remove(leaving);
        }

        Arrange();
    }

    /// <summary>
    /// 앱이 비정상 종료돼 응답 끝 신호가 오지 않은 작업중(입력 필요 포함) 세션을, 30분 동안 기록이 없으면 대기로 내린다.
    /// 플러그인이 기록을 반영한 뒤 1초마다 부른다.
    /// - 살아 있는 Claude 프로세스가 busy나 waiting이면 정말 일하거나 기다리는 중이라 내리지 않는다.
    ///   서브에이전트가 오래 일하는 동안에도 부모 세션은 busy다. 프로세스가 죽으면 이미 대기가 되므로,
    ///   Claude 쪽에서 여기서 내리는 건 hook 기록만 있고 status로 확인되지 않는 경우다.
    /// - 기록 시각을 모르는 세션(LastRecordAt이 0)은 내리지 않는다. Codex 쪽은 모든 rollout 줄과 서브에이전트 기록으로
    ///   기록 시각을 채워야 긴 작업을 잘못 내리지 않는데, 그 일은 Codex에 맡겼다(handoff-codex.md의 C3).
    /// </summary>
    public void CheckStalledTurns(long now)
    {
        foreach (TrackedSession session in _sessions.Values)
        {
            if (session.State != SessionState.Working && session.State != SessionState.NeedsInput)
            {
                continue;
            }

            if (session.LastRecordAt == 0)
            {
                continue;
            }

            bool confirmedByProcess = session.IsLive
                && (session.ProcessStatus == ClaudeProcessRecord.BusyStatus || session.ProcessStatus == ClaudeProcessRecord.WaitingStatus);
            if (confirmedByProcess)
            {
                continue;
            }

            if (now - session.LastRecordAt >= StalledTurnMs)
            {
                ChangeState(session, SessionState.Idle);
            }
        }
    }

    /// <summary>
    /// 세션 키를 눌렀을 때 부른다. 완료 세션은 사람이 본 것으로 치고 대기로 바꾼다(확인).
    /// </summary>
    /// <returns>열어야 할 세션 링크. 빈 칸이거나 앱에서 열 수 없는 세션(터미널, VS Code)이면 null이고, 확인만 한다.</returns>
    public string? Press(int slotNumber)
    {
        List<TrackedSession> ordered = PlacedInStartOrder();
        int index = slotNumber - 1;
        if (index < 0 || index >= ordered.Count)
        {
            return null;
        }

        TrackedSession session = ordered[index];
        if (session.State == SessionState.Done)
        {
            ChangeState(session, SessionState.Idle);
        }

        return session.OpenLink;
    }

    /// <summary>
    /// Codex 쪽 기록을 반영한다. 세션 상태는 rollout의 턴 이벤트로 정한다:
    /// task_started는 작업중, task_complete는 완료, turn_aborted(중단)는 대기다. 입력 필요는 알 수 없어서 표시하지 않는다.
    /// </summary>
    /// <param name="rollouts">rollout 파일마다 지난번 이후 새로 읽은 줄.</param>
    /// <param name="indexLines">제목 색인(session_index.jsonl)에서 지난번 이후 새로 읽은 줄.</param>
    /// <param name="removedFiles">지난번 이후 사라진 rollout 파일 경로.</param>
    public void ApplyCodex(
        IReadOnlyList<CodexRolloutLines> rollouts,
        IReadOnlyList<string> indexLines,
        IReadOnlyList<string>? removedFiles = null)
    {
        // 스레드를 보관하면 rollout 파일이 archived_sessions 폴더로 옮겨지고, 삭제하면 사라진다. 어느 쪽이든 칸에서 바로 뺀다.
        // 7일 넘게 쓰지 않아 압축된 스레드도 평문 파일이 사라져서 같이 빠진다. 앱에서 다시 열거나 보관을 풀면
        // 파일이 돌아오고, 수집기가 처음부터 다시 읽어서 세션으로 다시 올라온다.
        if (removedFiles != null)
        {
            foreach (string file in removedFiles)
            {
                if (_codexThreadByFile.TryGetValue(file, out string? removedThreadId))
                {
                    _codexThreadByFile.Remove(file);
                    if (removedThreadId != null)
                    {
                        Forget(removedThreadId);
                        _codexLastRecordAtByThread.Remove(removedThreadId);
                    }
                }
            }
        }

        foreach (string line in indexLines)
        {
            CodexIndexRecord? index = CodexIndexRecord.Parse(line);
            if (index != null)
            {
                _codexTitles[index.ThreadId] = index.ThreadName;
            }
        }

        foreach (CodexRolloutLines rollout in rollouts)
        {
            ApplyCodexRollout(rollout);
        }

        UpdateCodexRecordTimes();

        foreach (TrackedSession session in _sessions.Values)
        {
            if (session.Agent != AgentKind.Codex)
            {
                continue;
            }

            // 제목 색인의 이름을 우선하고, 없으면 첫 사용자 메시지로 대신한다.
            _codexTitles.TryGetValue(session.Key, out string? title);
            if (string.IsNullOrWhiteSpace(title))
            {
                _codexFirstUserTitles.TryGetValue(session.Key, out title);
            }

            session.MetadataTitle = title;
        }

        _hasReceivedCodexRecords = true;
        Arrange();
    }

    private void ApplyCodexRollout(CodexRolloutLines rollout)
    {
        if (rollout.FromStart)
        {
            _codexThreadByFile[rollout.FilePath] = AddCodexThread(rollout.Lines);
        }

        // session_meta를 아직 보지 못한 파일이나 일회성 실행은 건너뛴다.
        if (!_codexThreadByFile.TryGetValue(rollout.FilePath, out string? threadId)
            || threadId == null)
        {
            return;
        }

        long lastRecordAt = rollout.LastRecordAt;
        foreach (string line in rollout.Lines)
        {
            using System.Text.Json.JsonDocument? record = JsonFields.ParseObject(line);
            if (record != null)
            {
                lastRecordAt = Math.Max(lastRecordAt, CodexRollout.TimeOf(record.RootElement));
            }
        }

        _codexLastRecordAtByThread.TryGetValue(threadId, out long previousTime);
        _codexLastRecordAtByThread[threadId] = Math.Max(previousTime, lastRecordAt);

        // 서브에이전트는 자체 칸이나 상태를 만들지 않고 기록 시각만 부모에게 전달한다.
        if (!_sessions.TryGetValue(threadId, out TrackedSession? session))
        {
            return;
        }

        // 처음부터 읽은 줄은 파일이 생긴 뒤로 쌓인 지난 기록이다. 그 사이에 끝난 턴은 사람이 이미 봤는지 알 수 없으므로
        // 완료로 표시하지 않고, 마지막 턴이 아직 진행 중인지만 본다.
        bool isHistory = rollout.FromStart;
        SessionState state = isHistory ? SessionState.Idle : session.State;
        foreach (string line in rollout.Lines)
        {
            if (!_codexFirstUserTitles.ContainsKey(threadId))
            {
                string? title = CodexRollout.ReadUserTitle(line);
                if (title != null)
                {
                    _codexFirstUserTitles.Add(threadId, title);
                }
            }

            if (!CodexRollout.MayBeUseful(line))
            {
                continue;
            }

            CodexTurnRecord? turn = CodexTurnRecord.Parse(line);
            if (turn == null)
            {
                continue;
            }

            session.LastActivity = Math.Max(session.LastActivity, turn.Time);
            switch (turn.Event)
            {
                case CodexTurnEvent.Started:
                    state = SessionState.Working;
                    break;
                case CodexTurnEvent.Completed:
                    state = isHistory ? SessionState.Idle : SessionState.Done;
                    break;
                case CodexTurnEvent.Aborted:
                    state = SessionState.Idle;
                    break;
            }
        }

        session.State = state;

        // 칸 밖에 있던 세션이 대기가 아닌 상태가 되면 칸을 원한다. 시작할 때 읽은 기록은 최근 활동 순 칸 채우기에 맡긴다.
        if (_hasReceivedCodexRecords && state != SessionState.Idle && !IsPlaced(session.Key))
        {
            session.WantsSlot = true;
        }
    }

    private void UpdateCodexRecordTimes()
    {
        foreach ((string threadId, long time) in _codexLastRecordAtByThread)
        {
            string currentId = threadId;
            var visited = new HashSet<string>();
            while (visited.Add(currentId))
            {
                if (_sessions.TryGetValue(currentId, out TrackedSession? session) && session.Agent == AgentKind.Codex)
                {
                    session.LastRecordAt = Math.Max(session.LastRecordAt, time);
                }

                if (!_codexParentByThread.TryGetValue(currentId, out string? parentId))
                {
                    break;
                }

                currentId = parentId;
            }
        }
    }

    /// <summary>
    /// 처음부터 읽은 rollout 줄에서 session_meta를 찾아 그 스레드를 세션으로 올리고, 스레드 id를 돌려준다.
    /// 서브에이전트는 부모만 기억하고 자체 세션을 만들지 않는다. 일회성 실행이거나 session_meta가 없으면 null이다.
    /// </summary>
    private string? AddCodexThread(IReadOnlyList<string> lines)
    {
        foreach (string line in lines)
        {
            if (!CodexRollout.MayBeUseful(line))
            {
                continue;
            }

            CodexSessionMeta? meta = CodexSessionMeta.Parse(line);
            if (meta == null)
            {
                continue;
            }

            if (meta.ParentThreadId != null)
            {
                _codexParentByThread[meta.ThreadId] = meta.ParentThreadId;
            }
            else
            {
                _codexParentByThread.Remove(meta.ThreadId);
            }

            if (!meta.IsConversation)
            {
                return meta.ParentThreadId != null ? meta.ThreadId : null;
            }

            // GetOrAdd를 쓰지 않는다. Codex 세션은 처음 보였다고 칸을 원하지 않고, 작업을 시작해야 원한다.
            // 오래된 스레드를 앱에서 다시 열면 압축이 풀린 기록이 새 파일로 나타나는데, 이때 다른 세션의 칸을 빼앗지 않게 하려는 것이다.
            if (!_sessions.TryGetValue(meta.ThreadId, out TrackedSession? session))
            {
                session = new TrackedSession(meta.ThreadId, AgentKind.Codex);
                _sessions.Add(meta.ThreadId, session);
            }

            if (meta.Originator == "Codex Desktop" || meta.Originator == "codex_work_desktop")
            {
                session.OpenLink = "codex://threads/" + meta.ThreadId;
            }
            else
            {
                session.OpenLink = null;
            }

            session.ProjectName = ProjectFolder.NameOf(meta.Cwd);
            session.StartedAt = meta.Time;
            session.LastActivity = Math.Max(session.LastActivity, meta.Time);
            return meta.ThreadId;
        }

        return null;
    }

    /// <summary>
    /// Claude 쪽 기록을 반영한다. 메타데이터와 프로세스로 세션을 알아본 뒤, hook 이벤트를 시각 순으로 적용하고,
    /// 마지막으로 프로세스 status의 변화를 본다. hook을 먼저 봐야 응답 끝(Stop) 없이 idle이 된 턴을 중단으로 가려낼 수 있다.
    /// </summary>
    public void ApplyClaude(ClaudeRecordBatch batch)
    {
        foreach (string sessionId in batch.RemovedMetadataSessionIds)
        {
            Forget(sessionId);
        }

        foreach (string file in batch.ChangedMetadataFiles)
        {
            ClaudeMetadataRecord? metadata = ClaudeMetadataRecord.Parse(file);
            if (metadata == null)
            {
                continue;
            }

            TrackedSession session = GetOrAdd(metadata.SessionId, AgentKind.Claude);
            session.MetadataTitle = metadata.Title;
            session.ProjectName = ProjectFolder.NameOf(metadata.OriginCwd ?? metadata.Cwd);
            session.HasMetadata = true;
            session.IsArchived = metadata.IsArchived;
            session.StartedAt = metadata.CreatedAt;
            session.OpenLink = ClaudeMetadataRecord.AppLinkFor(metadata.SessionId);
            session.LastActivity = Math.Max(session.LastActivity, metadata.LastActivityAt);
            session.LastRecordAt = Math.Max(session.LastRecordAt, metadata.LastActivityAt);
            if (!string.IsNullOrEmpty(metadata.CliSessionId))
            {
                _keyByCliSessionId[metadata.CliSessionId] = session.Key;
            }

            // 완료된 뒤 앱에서 그 세션으로 옮겨 갔으면 사람이 본 것이다(확인). lastFocusedAt은 세션으로 옮겨 간 순간의 시각이라,
            // 보고 있는 중에 끝난 세션은 여기서 확인되지 않는다. 그때는 키를 누르거나 다른 세션에 갔다 오면 된다.
            if (session.State == SessionState.Done && metadata.LastFocusedAt > session.DoneSince)
            {
                ChangeState(session, SessionState.Idle);
            }
        }

        var processes = new List<(TrackedSession Session, ClaudeProcessRecord Process)>();
        foreach (string file in batch.LiveProcessFiles)
        {
            ClaudeProcessRecord? process = ClaudeProcessRecord.Parse(file);
            if (process == null || !process.IsInteractive)
            {
                continue;
            }

            TrackedSession session = GetOrAdd(process.SessionKey, AgentKind.Claude);
            _keyByCliSessionId[process.CliSessionId] = session.Key;
            session.ProcessName = process.Name;

            // 데스크톱 앱 세션만 앱에서 열 수 있다. 터미널 세션은 링크가 없어서 키를 누르면 확인만 한다.
            if (process.HostSessionId != null)
            {
                session.OpenLink = ClaudeMetadataRecord.AppLinkFor(process.HostSessionId);
            }
            // 데스크톱 앱 세션의 프로세스는 앱을 다시 켜면 새로 뜨므로, 시작 시각은 메타데이터가 없는 터미널 세션에만 쓴다.
            if (!session.HasMetadata)
            {
                session.ProjectName = ProjectFolder.NameOf(process.Cwd);
                session.StartedAt = process.StartedAt;
            }

            session.LastActivity = Math.Max(session.LastActivity, process.UpdatedAt);
            session.LastRecordAt = Math.Max(session.LastRecordAt, Math.Max(process.UpdatedAt, process.StatusUpdatedAt));
            processes.Add((session, process));
        }

        ApplyHookEvents(batch.HookEvents);
        ApplyProcessStatus(processes, batch.Now);
        EndInterruptedTurns(batch.Now);

        _hasReceivedRecords = true;
        Arrange();
    }

    /// <summary>
    /// 입력 필요에서 다시 작업중이 되는 건 hook이 아니라 status가 알려준다(waiting에서 busy). 그래서 도구가 끝날 때마다
    /// 뜨는 PostToolUse hook은 걸지 않는다.
    /// </summary>
    private void ApplyHookEvents(IReadOnlyList<string> lines)
    {
        // 비동기 hook이라 파일의 줄 순서가 실제 순서와 다를 수 있다. 기록기가 적은 시각으로 다시 정렬한다.
        // 시각이 같으면 파일에 쓰인 순서를 지킨다.
        var events = new List<(ClaudeHookEvent Event, int Order)>();
        for (int i = 0; i < lines.Count; i++)
        {
            ClaudeHookEvent? hookEvent = ClaudeHookEvent.Parse(lines[i]);
            if (hookEvent != null)
            {
                events.Add((hookEvent, i));
            }
        }

        events.Sort((a, b) =>
        {
            int byTime = a.Event.Time.CompareTo(b.Event.Time);
            return byTime != 0 ? byTime : a.Order.CompareTo(b.Order);
        });

        foreach ((ClaudeHookEvent hookEvent, _) in events)
        {
            if (!_keyByCliSessionId.TryGetValue(hookEvent.CliSessionId, out string? key)
                || !_sessions.TryGetValue(key, out TrackedSession? session))
            {
                continue;
            }

            session.LastActivity = Math.Max(session.LastActivity, hookEvent.Time);
            session.LastRecordAt = Math.Max(session.LastRecordAt, hookEvent.Time);

            switch (hookEvent.EventName)
            {
                case "UserPromptSubmit":
                    ChangeState(session, SessionState.Working);
                    break;
                case "PermissionRequest":
                    StartNeedingInput(session, hookEvent.Time);
                    break;
                case "PreToolUse":
                    // 사람에게 질문하는 도구는 답을 받을 때까지 사람을 기다린다.
                    if (hookEvent.ToolName == "AskUserQuestion")
                    {
                        StartNeedingInput(session, hookEvent.Time);
                    }

                    break;
                case "Stop":
                case "StopFailure":
                    // API 오류로 끝난 턴(StopFailure)도 사람이 봐야 하므로 완료로 본다.
                    session.DoneSince = hookEvent.Time;
                    ChangeState(session, SessionState.Done);
                    break;
            }
        }
    }

    /// <summary>
    /// 프로세스 status의 변화로 hook이 알려주지 않거나 늦게 알려주는 경우를 잡는다.
    /// - busy가 됨: 프롬프트 없이 스스로 시작한 턴(백그라운드 서브에이전트, 하위 세션의 보고 등)이면 작업중.
    ///   waiting에서 busy가 됐으면 사람이 승인하거나 답한 순간이라 바로 작업중.
    /// - waiting: 사람을 기다린다. hook 기록이 늦게 와도 입력 필요다.
    /// - busy나 waiting에서 idle이 됐는데 응답 끝 hook이 없었음: 사람이 Esc로 중단한 턴. 늦게 오는 응답 끝 기록을
    ///   기다려야 해서 여기서는 idle이 된 시각만 적고, 판단은 <see cref="EndInterruptedTurns"/>에서 한다.
    /// 프로세스가 사라지면 세션이 끝난 것이라 대기가 된다.
    /// </summary>
    private void ApplyProcessStatus(List<(TrackedSession Session, ClaudeProcessRecord Process)> processes, long now)
    {
        var liveKeys = new HashSet<string>();
        foreach ((TrackedSession session, ClaudeProcessRecord process) in processes)
        {
            string status = process.Status;
            liveKeys.Add(session.Key);
            string previous = session.ProcessStatus;
            session.ProcessStatus = status;
            session.IsLive = true;

            if (status == ClaudeProcessRecord.BusyStatus)
            {
                session.IdleSince = null;
                bool turnStarted = previous != ClaudeProcessRecord.BusyStatus
                    && (session.State == SessionState.Idle || session.State == SessionState.Done);

                // 승인이나 답이 너무 빨라 waiting을 못 봤어도, 입력 필요가 된 뒤에 busy로 바뀌었으면 이미 답한 것이다.
                bool personAnswered = session.State == SessionState.NeedsInput
                    && (previous == ClaudeProcessRecord.WaitingStatus || process.StatusUpdatedAt > session.NeedsInputSince);
                if (turnStarted || personAnswered)
                {
                    ChangeState(session, SessionState.Working);
                }
            }
            else if (status == ClaudeProcessRecord.WaitingStatus)
            {
                session.IdleSince = null;
                if (session.State != SessionState.NeedsInput)
                {
                    StartNeedingInput(session, process.StatusUpdatedAt);
                }
            }
            else
            {
                bool wasInTurn = previous == ClaudeProcessRecord.BusyStatus || previous == ClaudeProcessRecord.WaitingStatus;
                if (wasInTurn && (session.State == SessionState.Working || session.State == SessionState.NeedsInput))
                {
                    session.IdleSince = now;
                }
            }
        }

        foreach (TrackedSession session in _sessions.Values)
        {
            if (session.IsLive && !liveKeys.Contains(session.Key))
            {
                session.IsLive = false;
                session.ProcessStatus = "";
                session.IdleSince = null;
                ChangeState(session, SessionState.Idle);
            }
        }
    }

    /// <summary>
    /// status가 idle이 된 뒤 유예 시간이 지나도록 응답 끝 기록이 없으면 사람이 중단한 턴으로 보고 대기로 바꾼다.
    /// </summary>
    private void EndInterruptedTurns(long now)
    {
        foreach (TrackedSession session in _sessions.Values)
        {
            if (session.IdleSince == null)
            {
                continue;
            }

            bool stillWaiting = session.State == SessionState.Working || session.State == SessionState.NeedsInput;
            if (!stillWaiting)
            {
                session.IdleSince = null;
            }
            else if (now - session.IdleSince.Value >= InterruptGraceMs)
            {
                session.IdleSince = null;
                ChangeState(session, SessionState.Idle);
            }
        }
    }

    /// <summary>
    /// 입력 필요로 바꾸고 그 시각을 적어 둔다. 이 시각보다 뒤에 status가 busy로 바뀌면 사람이 답한 것이다.
    /// </summary>
    private void StartNeedingInput(TrackedSession session, long since)
    {
        session.NeedsInputSince = since;
        ChangeState(session, SessionState.NeedsInput);
    }

    /// <summary>
    /// 칸 밖에 있던 세션이 대기가 아닌 상태가 되면 칸을 원한다.
    /// </summary>
    private void ChangeState(TrackedSession session, SessionState state)
    {
        session.State = state;
        if (_hasReceivedRecords && state != SessionState.Idle && !IsPlaced(session.Key))
        {
            session.WantsSlot = true;
        }
    }

    private TrackedSession GetOrAdd(string key, AgentKind agent)
    {
        if (_sessions.TryGetValue(key, out TrackedSession? existing))
        {
            return existing;
        }

        var session = new TrackedSession(key, agent);
        if (_hasReceivedRecords)
        {
            session.WantsSlot = true;
        }

        _sessions.Add(key, session);
        return session;
    }

    private void Forget(string key)
    {
        _sessions.Remove(key);

        var staleCliIds = new List<string>();
        foreach (KeyValuePair<string, string> pair in _keyByCliSessionId)
        {
            if (pair.Value == key)
            {
                staleCliIds.Add(pair.Key);
            }
        }

        foreach (string cliId in staleCliIds)
        {
            _keyByCliSessionId.Remove(cliId);
        }

        _placed.Remove(key);
    }

    private bool IsPlaced(string key)
    {
        return _placed.Contains(key);
    }

    /// <summary>
    /// 칸 배정 규칙:
    /// 1. 보관한 세션은 상태와 상관없이 바로 칸에서 뺀다.
    /// 2. 칸을 원하는 세션(처음 기록을 받은 뒤 새로 생겼거나, 칸 밖에서 대기가 아닌 상태가 된 세션)은 빈 칸에 들어간다.
    ///    빈 칸이 없으면 마지막 활동이 가장 오래된 대기 세션을 밀어낸다. 밀어낼 대기 세션도 없으면 기다린다.
    /// 3. 그래도 남은 빈 칸은 보관하지 않은 세션으로 최근 활동 순으로 채운다.
    /// 칸에 보이는 순서는 세션이 시작한 순서라서, 키는 세션이 들어오거나 빠질 때만 움직인다.
    /// </summary>
    private void Arrange()
    {
        for (int i = _placed.Count - 1; i >= 0; i--)
        {
            if (_sessions[_placed[i]].IsArchived)
            {
                _placed.RemoveAt(i);
            }
        }

        foreach (TrackedSession session in UnplacedByRecentActivity(wantingOnly: true))
        {
            if (_placed.Count >= _slotCount)
            {
                string? evicted = LeastRecentPlaced(idleOnly: true);
                if (evicted == null)
                {
                    break;
                }

                _placed.Remove(evicted);
            }

            _placed.Add(session.Key);
            session.WantsSlot = false;
        }

        foreach (TrackedSession session in UnplacedByRecentActivity(wantingOnly: false))
        {
            if (_placed.Count >= _slotCount)
            {
                break;
            }

            _placed.Add(session.Key);
            session.WantsSlot = false;
        }
    }

    /// <summary>
    /// 칸을 차지한 세션을 시작한 순서로 돌려준다. 시작 시각이 같으면 키 순서로 정해서 순서가 흔들리지 않게 한다.
    /// </summary>
    private List<TrackedSession> PlacedInStartOrder()
    {
        var result = new List<TrackedSession>(_placed.Count);
        foreach (string key in _placed)
        {
            result.Add(_sessions[key]);
        }

        result.Sort((a, b) =>
        {
            int byStart = a.StartedAt.CompareTo(b.StartedAt);
            return byStart != 0 ? byStart : string.CompareOrdinal(a.Key, b.Key);
        });
        return result;
    }

    private List<TrackedSession> UnplacedByRecentActivity(bool wantingOnly)
    {
        var result = new List<TrackedSession>();
        foreach (TrackedSession session in _sessions.Values)
        {
            if (IsPlaced(session.Key))
            {
                continue;
            }

            if (wantingOnly && !session.WantsSlot)
            {
                continue;
            }

            if (session.IsArchived)
            {
                continue;
            }

            result.Add(session);
        }

        result.Sort((a, b) => b.LastActivity.CompareTo(a.LastActivity));
        return result;
    }

    /// <summary>
    /// 칸을 차지한 세션 가운데 마지막 활동이 가장 오래된 세션의 키. <paramref name="idleOnly"/>가 참이면 대기 세션만 본다.
    /// </summary>
    private string? LeastRecentPlaced(bool idleOnly)
    {
        string? found = null;
        long oldest = long.MaxValue;
        foreach (string key in _placed)
        {
            TrackedSession session = _sessions[key];
            if (idleOnly && session.State != SessionState.Idle)
            {
                continue;
            }

            if (session.LastActivity < oldest)
            {
                oldest = session.LastActivity;
                found = key;
            }
        }

        return found;
    }

    private sealed class TrackedSession
    {
        public TrackedSession(string key, AgentKind agent)
        {
            Key = key;
            Agent = agent;
        }

        public string Key { get; }

        public AgentKind Agent { get; }

        public string? MetadataTitle { get; set; }

        public string? ProcessName { get; set; }

        /// <summary>
        /// 앱 사이드바 제목. 메타데이터가 없는 터미널 세션은 프로세스 이름을 쓴다.
        /// </summary>
        public string? Title => string.IsNullOrWhiteSpace(MetadataTitle) ? ProcessName : MetadataTitle;

        public string ProjectName { get; set; } = "";

        public bool HasMetadata { get; set; }

        public bool IsArchived { get; set; }

        /// <summary>
        /// 세션이 시작된 시각(밀리초). 칸에 보이는 순서에 쓴다. 모르면 0이라 맨 앞에 온다.
        /// </summary>
        public long StartedAt { get; set; }

        public SessionState State { get; set; } = SessionState.Idle;

        /// <summary>
        /// 키를 누르면 여는 앱 링크. 앱에서 열 수 없는 세션은 null이다. 에이전트별 반영 코드가 채운다.
        /// </summary>
        public string? OpenLink { get; set; }

        /// <summary>
        /// 완료가 된 시각(밀리초). 이 시각보다 뒤에 앱에서 그 세션으로 옮겨 가면 확인으로 친다.
        /// </summary>
        public long DoneSince { get; set; }

        /// <summary>
        /// 세션 프로세스가 지금 살아 있는지.
        /// </summary>
        public bool IsLive { get; set; }

        /// <summary>
        /// 지난번에 본 세션 프로세스의 status. 프로세스가 없으면 빈 문자열이다.
        /// </summary>
        public string ProcessStatus { get; set; } = "";

        /// <summary>
        /// 입력 필요가 된 시각(밀리초). 권한 요청 hook의 시각이나 status가 waiting이 된 시각이다.
        /// </summary>
        public long NeedsInputSince { get; set; }

        /// <summary>
        /// 턴이 진행 중인데 status가 idle이 된 시각. 응답 끝 기록을 기다리는 동안만 값이 있다.
        /// </summary>
        public long? IdleSince { get; set; }

        /// <summary>
        /// 마지막 활동 시각(밀리초). 칸 채우기와 밀어내기 순서에 쓴다.
        /// </summary>
        public long LastActivity { get; set; }

        /// <summary>
        /// 이 세션에 대한 기록이 마지막으로 생긴 시각(밀리초). 30분 기준에 쓴다. 0이면 모른다.
        /// </summary>
        public long LastRecordAt { get; set; }

        public bool WantsSlot { get; set; }
    }
}
