namespace SessionDock.Core;

/// <summary>
/// 세션과 칸을 관리하는 핵심 로직. 앱이 남긴 파일 내용을 그대로 받아 해석하고,
/// 칸마다 어떤 세션을 어떤 상태로 보여줄지 정한다. 파일, 소켓, 시계는 직접 다루지 않는다.
/// </summary>
public sealed class SessionBoard
{
    private readonly Dictionary<string, TrackedSession> _sessions = new();

    // 칸 번호 - 1 위치에 그 칸을 차지한 세션의 키가 있다. null이면 빈 칸이다.
    private readonly List<string?> _slots = new();

    // 첫 기록을 받은 뒤부터 새로 보이는 세션을 "새 세션"으로 본다.
    private bool _hasReceivedRecords;

    // Codex 첫 기록(플러그인을 시작할 때 읽은 지난 기록)을 반영했는지. 그 뒤로 칸 밖에서 작업을 시작한 Codex 세션만 칸을 원한다.
    private bool _hasReceivedCodexRecords;

    // rollout 파일 경로마다 그 파일이 기록하는 Codex 스레드 id. 칸을 받지 않는 스레드(서브에이전트, 일회성 실행)의 파일은 null이다.
    private readonly Dictionary<string, string?> _codexThreadByFile = new(StringComparer.OrdinalIgnoreCase);

    // Codex 스레드 id마다 제목 색인의 thread_name. 같은 id가 여러 번 나오면 나중 줄이 이긴다.
    private readonly Dictionary<string, string?> _codexTitles = new();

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
                views.Add(new SlotView(i + 1, session.Agent, session.Title, StateOf(session), session.ProjectName));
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
    /// Codex 쪽 기록을 반영한다. 세션 상태는 rollout의 턴 이벤트로 정한다:
    /// task_started는 작업중, task_complete는 완료, turn_aborted(중단)는 대기다. 입력 필요는 알 수 없어서 표시하지 않는다.
    /// </summary>
    /// <param name="rollouts">rollout 파일마다 지난번 이후 새로 읽은 줄.</param>
    /// <param name="indexLines">제목 색인(session_index.jsonl)에서 지난번 이후 새로 읽은 줄.</param>
    public void ApplyCodex(IReadOnlyList<CodexRolloutLines> rollouts, IReadOnlyList<string> indexLines)
    {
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

        foreach (TrackedSession session in _sessions.Values)
        {
            // Codex 세션은 제목 색인의 thread_name이 앱 사이드바 제목이다.
            if (session.Agent == AgentKind.Codex && _codexTitles.TryGetValue(session.Key, out string? title))
            {
                session.MetadataTitle = title;
            }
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

        // session_meta를 아직 보지 못한 파일이거나, 칸을 받지 않는 스레드의 파일이면 건너뛴다.
        if (!_codexThreadByFile.TryGetValue(rollout.FilePath, out string? threadId)
            || threadId == null
            || !_sessions.TryGetValue(threadId, out TrackedSession? session))
        {
            return;
        }

        // 처음부터 읽은 줄은 파일이 생긴 뒤로 쌓인 지난 기록이다. 그 사이에 끝난 턴은 사람이 이미 봤는지 알 수 없으므로
        // 완료로 표시하지 않고, 마지막 턴이 아직 진행 중인지만 본다.
        bool isHistory = rollout.FromStart;
        SessionState state = isHistory ? SessionState.Idle : session.CodexState;
        foreach (string line in rollout.Lines)
        {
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

        session.CodexState = state;

        // 칸 밖에 있던 세션이 대기가 아닌 상태가 되면 칸을 원한다. 시작할 때 읽은 기록은 최근 활동 순 칸 채우기에 맡긴다.
        if (_hasReceivedCodexRecords && state != SessionState.Idle && !IsPlaced(session.Key))
        {
            session.WantsSlot = true;
        }
    }

    /// <summary>
    /// 처음부터 읽은 rollout 줄에서 session_meta를 찾아 그 스레드를 세션으로 올리고, 스레드 id를 돌려준다.
    /// 칸을 받지 않는 스레드(서브에이전트, 일회성 실행)이거나 session_meta가 없으면 null이다.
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

            if (!meta.IsConversation)
            {
                return null;
            }

            // GetOrAdd를 쓰지 않는다. Codex 세션은 처음 보였다고 칸을 원하지 않고, 작업을 시작해야 원한다.
            // 오래된 스레드를 앱에서 다시 열면 압축이 풀린 기록이 새 파일로 나타나는데, 이때 다른 세션의 칸을 빼앗지 않게 하려는 것이다.
            if (!_sessions.TryGetValue(meta.ThreadId, out TrackedSession? session))
            {
                session = new TrackedSession(meta.ThreadId, AgentKind.Codex);
                _sessions.Add(meta.ThreadId, session);
            }

            session.ProjectName = ProjectFolder.NameOf(meta.Cwd);
            session.LastActivity = Math.Max(session.LastActivity, meta.Time);
            return meta.ThreadId;
        }

        return null;
    }

    /// <summary>
    /// Claude 쪽 기록을 반영한다.
    /// </summary>
    /// <param name="liveProcessFiles">살아 있는 프로세스의 세션 프로세스 파일 내용 전부. 여기 없는 세션은 프로세스가 끝난 것으로 본다.</param>
    /// <param name="changedMetadataFiles">지난번 이후 새로 생기거나 바뀐 Code 탭 메타데이터 파일 내용.</param>
    /// <param name="removedMetadataSessionIds">사라진(삭제된) 메타데이터 파일의 세션 id(local_...).</param>
    public void ApplyClaude(
        IReadOnlyList<string> liveProcessFiles,
        IReadOnlyList<string> changedMetadataFiles,
        IReadOnlyList<string> removedMetadataSessionIds)
    {
        foreach (string sessionId in removedMetadataSessionIds)
        {
            Forget(sessionId);
        }

        foreach (string file in changedMetadataFiles)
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
        }

        var liveKeys = new HashSet<string>();
        foreach (string file in liveProcessFiles)
        {
            ClaudeProcessRecord? process = ClaudeProcessRecord.Parse(file);
            if (process == null || !process.IsInteractive)
            {
                continue;
            }

            TrackedSession session = GetOrAdd(process.SessionKey, AgentKind.Claude);
            session.ProcessName = process.Name;
            if (!session.HasMetadata)
            {
                session.ProjectName = ProjectFolder.NameOf(process.Cwd);
            }

            session.LastActivity = Math.Max(session.LastActivity, process.UpdatedAt);

            if (_hasReceivedRecords && process.IsBusy && !session.IsBusy && !IsPlaced(session.Key))
            {
                session.WantsSlot = true;
            }

            session.IsBusy = process.IsBusy;
            liveKeys.Add(session.Key);
        }

        foreach (TrackedSession session in _sessions.Values)
        {
            if (!liveKeys.Contains(session.Key))
            {
                session.IsBusy = false;
            }
        }

        _hasReceivedRecords = true;
        Arrange();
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

    private static SessionState StateOf(TrackedSession session)
    {
        if (session.Agent == AgentKind.Codex)
        {
            return session.CodexState;
        }

        if (session.IsBusy)
        {
            return SessionState.Working;
        }

        return SessionState.Idle;
    }

    /// <summary>
    /// 칸 배정 규칙:
    /// 1. 칸을 원하는 세션(처음 기록을 받은 뒤 새로 생겼거나, 칸 밖에서 작업을 시작한 세션)은 빈 칸에 들어간다.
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
            if (StateOf(session) == SessionState.Idle && session.LastActivity < oldest)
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

        /// <summary>
        /// Codex 세션의 상태(rollout의 턴 이벤트로 정함). Claude 세션은 쓰지 않는다.
        /// </summary>
        public SessionState CodexState { get; set; } = SessionState.Idle;

        public string? MetadataTitle { get; set; }

        public string? ProcessName { get; set; }

        /// <summary>
        /// 앱 사이드바 제목. 메타데이터가 없는 터미널 세션은 프로세스 이름을 쓴다.
        /// </summary>
        public string? Title => string.IsNullOrWhiteSpace(MetadataTitle) ? ProcessName : MetadataTitle;

        public string ProjectName { get; set; } = "";

        public bool HasMetadata { get; set; }

        public bool IsArchived { get; set; }

        public bool IsBusy { get; set; }

        /// <summary>
        /// 마지막 활동 시각(밀리초). 칸 채우기와 밀어내기 순서에 쓴다.
        /// </summary>
        public long LastActivity { get; set; }

        public bool WantsSlot { get; set; }
    }
}
