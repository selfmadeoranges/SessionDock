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
