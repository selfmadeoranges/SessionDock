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

    private readonly Dictionary<string, TrackedSession> _sessions = new();

    // hook 이벤트는 CLI 세션 id로 온다. 데스크톱 앱 세션은 local_ id로 묶으므로 둘을 잇는다.
    private readonly Dictionary<string, string> _keyByCliSessionId = new();

    // 칸 번호 - 1 위치에 그 칸을 차지한 세션의 키가 있다. null이면 빈 칸이다.
    private readonly List<string?> _slots = new();

    // 첫 기록을 받은 뒤부터 새로 보이는 세션을 "새 세션"으로 본다.
    private bool _hasReceivedRecords;

    public IReadOnlyList<SlotView> Slots
    {
        get
        {
            var views = new List<SlotView>(_slots.Count);
            for (int i = 0; i < _slots.Count; i++)
            {
                string? key = _slots[i];
                if (key == null)
                {
                    views.Add(SlotView.Empty(i + 1));
                    continue;
                }

                TrackedSession session = _sessions[key];
                views.Add(new SlotView(i + 1, session.Agent, session.Title, session.State, session.ProjectName));
            }

            return views;
        }
    }

    /// <summary>
    /// 세션 키가 놓인 키 수가 바뀌었을 때 부른다. 늘어난 칸은 최근 세션으로 채우고, 줄어든 칸의 세션은 칸을 잃는다.
    /// </summary>
    public void SetSlotCount(int count)
    {
        while (_slots.Count < count)
        {
            _slots.Add(null);
        }

        if (_slots.Count > count)
        {
            _slots.RemoveRange(count, _slots.Count - count);
        }

        Arrange();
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
            session.LastActivity = Math.Max(session.LastActivity, metadata.LastActivityAt);
            if (!string.IsNullOrEmpty(metadata.CliSessionId))
            {
                _keyByCliSessionId[metadata.CliSessionId] = session.Key;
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
            if (!session.HasMetadata)
            {
                session.ProjectName = ProjectFolder.NameOf(process.Cwd);
            }

            session.LastActivity = Math.Max(session.LastActivity, process.UpdatedAt);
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

        int slot = _slots.IndexOf(key);
        if (slot >= 0)
        {
            _slots[slot] = null;
        }
    }

    private bool IsPlaced(string key)
    {
        return _slots.Contains(key);
    }

    /// <summary>
    /// 칸 배정 규칙:
    /// 1. 칸을 원하는 세션(처음 기록을 받은 뒤 새로 생겼거나, 칸 밖에서 대기가 아닌 상태가 된 세션)은 빈 칸에 들어간다.
    ///    빈 칸이 없으면 마지막 활동이 가장 오래된 대기 세션을 밀어낸다. 밀어낼 대기 세션도 없으면 기다린다.
    /// 2. 그래도 남은 빈 칸은 보관하지 않은 세션으로 최근 활동 순으로 채운다.
    /// 한번 칸을 얻은 세션은 밀려나거나 삭제되기 전까지 자리를 옮기지 않는다.
    /// </summary>
    private void Arrange()
    {
        foreach (TrackedSession session in UnplacedByRecentActivity(wantingOnly: true))
        {
            int slot = _slots.IndexOf(null);
            if (slot < 0)
            {
                slot = LeastRecentIdleSlot();
            }

            if (slot < 0)
            {
                break;
            }

            _slots[slot] = session.Key;
            session.WantsSlot = false;
        }

        List<TrackedSession> candidates = UnplacedByRecentActivity(wantingOnly: false);
        int next = 0;
        for (int i = 0; i < _slots.Count && next < candidates.Count; i++)
        {
            if (_slots[i] != null)
            {
                continue;
            }

            _slots[i] = candidates[next].Key;
            candidates[next].WantsSlot = false;
            next++;
        }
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

            if (!wantingOnly && session.IsArchived)
            {
                continue;
            }

            result.Add(session);
        }

        result.Sort((a, b) => b.LastActivity.CompareTo(a.LastActivity));
        return result;
    }

    private int LeastRecentIdleSlot()
    {
        int found = -1;
        long oldest = long.MaxValue;
        for (int i = 0; i < _slots.Count; i++)
        {
            string? key = _slots[i];
            if (key == null)
            {
                continue;
            }

            TrackedSession session = _sessions[key];
            if (session.State == SessionState.Idle && session.LastActivity < oldest)
            {
                oldest = session.LastActivity;
                found = i;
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

        public SessionState State { get; set; } = SessionState.Idle;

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

        public bool WantsSlot { get; set; }
    }
}
