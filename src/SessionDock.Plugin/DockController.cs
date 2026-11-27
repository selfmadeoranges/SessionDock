using System.ComponentModel;
using System.Diagnostics;
using SessionDock.Core;

namespace SessionDock.Plugin;

/// <summary>
/// 세션 키가 놓인 키의 위치. 칸 번호는 위치를 행, 열 순서로 정렬한 순서다.
/// </summary>
internal readonly record struct KeyPosition(int Row, int Column) : IComparable<KeyPosition>
{
    public int CompareTo(KeyPosition other)
    {
        if (Row != other.Row)
        {
            return Row.CompareTo(other.Row);
        }

        return Column.CompareTo(other.Column);
    }
}

/// <summary>
/// Stream Dock의 세션 키와 핵심 로직을 잇는다. 0.1초마다 깜빡임 박자를 보고, 1초마다 세션 파일을 읽어서
/// 모습이 바뀐 키에만 이미지를 보낸다. 모든 키가 같은 시계로 깜빡여서 박자가 맞는다.
/// </summary>
internal sealed class DockController
{
    private const int RefreshEveryTicks = 10;

    // 작업중은 1초 주기로 천천히, 입력 필요는 0.4초 주기로 빠르게 깜빡인다(켜짐과 꺼짐이 반씩).
    private const int WorkingBlinkHalfPeriodMs = 500;
    private const int NeedsInputBlinkHalfPeriodMs = 200;
    private static readonly TimeSpan TickInterval = TimeSpan.FromMilliseconds(100);

    private readonly object _gate = new();
    private readonly SessionBoard _board = new();
    private readonly ClaudeCollector _claude = new();
    private readonly CodexCollector _codex = new();
    private readonly KeyRenderer _renderer = new();

    // 이 실행 동안 세션 키가 한 번이라도 놓였던 위치. 페이지를 넘기면 키가 사라졌다가(willDisappear) 다시 나타나므로,
    // 사라졌다고 칸을 줄이지 않는다. 그래야 페이지를 오가도 세션이 자리를 지킨다.
    private readonly SortedSet<KeyPosition> _knownPositions = new();
    private readonly Dictionary<string, KeyPosition> _visibleKeys = new();

    // 키마다 마지막으로 보낸 모습. 같은 모습이면 다시 보내지 않는다.
    private readonly Dictionary<string, string> _lastFrames = new();

    // 이 파일이 있으면 세션이 있는 모든 칸을 작업중으로 깜빡인다. 기기가 여러 키를 한꺼번에 바꿔도 버티는지 볼 때 쓴다.
    private static readonly string BlinkTestFlagPath = Path.Combine(
        Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "SessionDock", "blink-test");

    private bool _loggedFirstRefresh;
    private bool _loggedFirstCodexRead;
    private bool _blinkTest;

    // 칸 수는 첫 기록을 반영한 뒤에 핵심 로직에 넘긴다. Claude와 Codex 세션을 모두 읽은 다음에 칸을 채워야
    // 두 에이전트의 세션이 최근 활동 순으로 섞인다. 먼저 읽은 쪽이 칸을 다 채우면 나중 쪽은 들어갈 자리가 없다.
    private bool _hasAppliedFirstRecords;

    public void KeyAppeared(string context, KeyPosition position)
    {
        lock (_gate)
        {
            _visibleKeys[context] = position;
            _lastFrames.Remove(context);
            if (_knownPositions.Add(position) && _hasAppliedFirstRecords)
            {
                _board.SetSlotCount(_knownPositions.Count);
            }
        }
    }

    public void KeyDisappeared(string context)
    {
        lock (_gate)
        {
            _visibleKeys.Remove(context);
            _lastFrames.Remove(context);
        }
    }

    /// <summary>
    /// 세션 키를 눌렀을 때. 완료 세션은 확인 처리되고, 데스크톱 앱 세션이면 그 세션을 앱에서 연다.
    /// 바뀐 모습은 다음 박자에 다시 그린다.
    /// </summary>
    public void KeyPressed(string context)
    {
        int slotNumber;
        string? link;
        lock (_gate)
        {
            if (!_visibleKeys.TryGetValue(context, out KeyPosition position))
            {
                return;
            }

            slotNumber = _knownPositions.ToList().IndexOf(position) + 1;
            if (slotNumber <= 0)
            {
                return;
            }

            link = _board.Press(slotNumber);
        }

        if (link == null)
        {
            Log.Write($"키 누름: 칸 {slotNumber}, 확인만");
            return;
        }

        Log.Write($"키 누름: 칸 {slotNumber}, 세션 열기 {link}");
        OpenLink(link);
    }

    private static void OpenLink(string link)
    {
        try
        {
            using Process? process = Process.Start(new ProcessStartInfo(link) { UseShellExecute = true });
        }
        catch (Exception ex) when (ex is Win32Exception or InvalidOperationException)
        {
            Log.Write("세션을 열지 못함: " + ex.Message);
        }
    }

    public async Task RunAsync(StreamDockConnection connection, CancellationToken cancellationToken)
    {
        var clock = Stopwatch.StartNew();
        using var timer = new PeriodicTimer(TickInterval);
        long tick = 0;

        do
        {
            if (tick % RefreshEveryTicks == 0)
            {
                RefreshSessions();
            }

            tick++;

            foreach ((string context, byte[] png) in CollectChangedFrames(clock.ElapsedMilliseconds))
            {
                await connection.SetImageAsync(context, png, cancellationToken);
            }
        }
        while (await timer.WaitForNextTickAsync(cancellationToken));
    }

    private void RefreshSessions()
    {
        ClaudeRecordBatch batch;
        try
        {
            batch = _claude.Collect(DateTimeOffset.UtcNow.ToUnixTimeMilliseconds());
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            Log.Write("Claude 파일을 읽지 못함: " + ex.Message);
            return;
        }

        CodexChanges? codex = null;
        var codexClock = Stopwatch.StartNew();
        try
        {
            codex = _codex.Collect();
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            Log.Write("Codex 파일을 읽지 못함: " + ex.Message);
        }

        if (codex != null && !_loggedFirstCodexRead)
        {
            _loggedFirstCodexRead = true;
            Log.Write($"Codex 첫 읽기: rollout 파일 {codex.Rollouts.Count}개, 제목 색인 {codex.IndexLines.Count}줄, {codexClock.ElapsedMilliseconds}ms");
        }

        lock (_gate)
        {
            _board.ApplyClaude(batch);
            if (codex != null)
            {
                _board.ApplyCodex(codex.Rollouts, codex.IndexLines, codex.RemovedFiles);
            }

            _board.CheckStalledTurns(batch.Now);

            if (!_hasAppliedFirstRecords)
            {
                _hasAppliedFirstRecords = true;
                _board.SetSlotCount(_knownPositions.Count);
            }
        }

        if (!_loggedFirstRefresh)
        {
            _loggedFirstRefresh = true;
            Log.Write($"Claude 첫 읽기: 살아 있는 프로세스 {batch.LiveProcessFiles.Count}개, 메타데이터 {batch.ChangedMetadataFiles.Count}개");
        }

        bool blinkTest = File.Exists(BlinkTestFlagPath);
        if (blinkTest != _blinkTest)
        {
            Log.Write(blinkTest ? "깜빡임 시험 켬: 모든 칸을 작업중으로 보여줌" : "깜빡임 시험 끔");
        }

        lock (_gate)
        {
            _blinkTest = blinkTest;
        }
    }

    private List<(string Context, byte[] Png)> CollectChangedFrames(long elapsedMs)
    {
        bool workingLit = (elapsedMs / WorkingBlinkHalfPeriodMs) % 2 == 0;
        bool needsInputLit = (elapsedMs / NeedsInputBlinkHalfPeriodMs) % 2 == 0;
        var frames = new List<(string Context, byte[] Png)>();

        lock (_gate)
        {
            IReadOnlyList<SlotView> slots = _board.Slots;
            List<KeyPosition> positions = _knownPositions.ToList();

            foreach ((string context, KeyPosition position) in _visibleKeys)
            {
                int index = positions.IndexOf(position);
                if (index < 0 || index >= slots.Count)
                {
                    continue;
                }

                SlotView view = slots[index];
                if (_blinkTest && !view.IsEmpty)
                {
                    view = view with { State = SessionState.Working };
                }

                bool lit = true;
                if (view.State == SessionState.Working)
                {
                    lit = workingLit;
                }
                else if (view.State == SessionState.NeedsInput)
                {
                    lit = needsInputLit;
                }
                string frame = view + "|" + lit;
                if (_lastFrames.TryGetValue(context, out string? last) && last == frame)
                {
                    continue;
                }

                _lastFrames[context] = frame;
                frames.Add((context, _renderer.Render(view, lit)));
            }
        }

        return frames;
    }
}
