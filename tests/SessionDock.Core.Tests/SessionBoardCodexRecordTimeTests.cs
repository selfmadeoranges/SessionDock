using System.Text;
using SessionDock.Plugin;
using static SessionDock.Core.Tests.CodexFiles;

namespace SessionDock.Core.Tests;

public class SessionBoardCodexRecordTimeTests
{
    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public void Collector_keeps_the_last_time_of_discarded_records_for_the_session_or_its_parent(bool subagent)
    {
        using var home = new RolloutHome();
        home.Append("parent", SessionMeta("parent", 1), TaskStarted(2), UserMessage(2, "가짜 첫 제목"));
        if (subagent)
        {
            home.Append("child", SubagentMeta("child", "parent", 3), UserMessage(3, "가짜 서브에이전트 제목"));
        }

        var collector = new CodexCollector(home.Path);
        var board = new SessionBoard();
        board.SetSlotCount(2);
        Refresh(board, collector);

        string activeThread = subagent ? "child" : "parent";
        // 본문은 버려지는 줄뿐이다. 큰 UTF-8 줄도 버퍼 경계에서 시각을 잃지 않아야 한다.
        home.Append(activeThread, ToolCall(25, new string('가', 70_000)), UserMessage(26, "가짜 다음 메시지"));
        Refresh(board, collector);
        Refresh(board, collector);

        board.CheckStalledTurns(ClaudeFiles.Minutes(56) - 1);
        Assert.Equal(SessionState.Working, board.Slots[0].State);
        Assert.Equal("가짜 첫 제목", board.Slots[0].DisplayTitle);
        Assert.True(board.Slots[1].IsEmpty);

        board.CheckStalledTurns(ClaudeFiles.Minutes(56));
        Assert.Equal(SessionState.Idle, board.Slots[0].State);
    }

    [Fact]
    public void Collector_counts_only_complete_lines_and_can_read_a_late_timestamp_property()
    {
        using var home = new RolloutHome();
        home.Append("parent", SessionMeta("parent", 1), TaskStarted(2));
        var collector = new CodexCollector(home.Path);
        var board = new SessionBoard();
        board.SetSlotCount(1);
        Refresh(board, collector);

        string file = System.IO.Path.Combine(home.Path, "sessions", "rollout-parent.jsonl");
        string line = "{\"type\":\"response_item\",\"payload\":{\"type\":\"function_call_output\",\"output\":\"(가짜 결과)\"},\"timestamp\":\"" + Timestamp(25) + "\"}";
        File.AppendAllText(file, line, new UTF8Encoding(false));
        Refresh(board, collector);
        board.CheckStalledTurns(ClaudeFiles.Minutes(32));
        Assert.Equal(SessionState.Idle, board.Slots[0].State);

        File.AppendAllText(file, "\r\n" + TaskStarted(33, "turn-2") + "\n", new UTF8Encoding(false));
        Refresh(board, collector);
        Assert.Equal(SessionState.Working, board.Slots[0].State);

        string lateTimestamp = "{\"type\":\"response_item\",\"payload\":{\"timestamp\":\"2099-01-01T00:00:00Z\",\"type\":\"function_call_output\",\"output\":\"(가짜 결과)\"},\"timestamp\":\"" + Timestamp(55) + "\"}";
        File.AppendAllText(file, lateTimestamp + "\n", new UTF8Encoding(false));
        Refresh(board, collector);
        board.CheckStalledTurns(ClaudeFiles.Minutes(85) - 1);
        Assert.Equal(SessionState.Working, board.Slots[0].State);
        board.CheckStalledTurns(ClaudeFiles.Minutes(85));
        Assert.Equal(SessionState.Idle, board.Slots[0].State);
    }

    private static void Refresh(SessionBoard board, CodexCollector collector)
    {
        CodexChanges changes = collector.Collect();
        board.ApplyCodex(changes.Rollouts, changes.IndexLines, changes.RemovedFiles);
    }

    private sealed class RolloutHome : IDisposable
    {
        public string Path { get; } = System.IO.Path.Combine(
            System.IO.Path.GetTempPath(), "SessionDock-record-time-tests", Guid.NewGuid().ToString("N"));

        public RolloutHome()
        {
            Directory.CreateDirectory(System.IO.Path.Combine(Path, "sessions"));
        }

        public void Append(string threadId, params string[] lines)
        {
            File.AppendAllText(System.IO.Path.Combine(Path, "sessions", $"rollout-{threadId}.jsonl"),
                string.Join('\n', lines) + "\n", new UTF8Encoding(false));
        }

        public void Dispose()
        {
            Directory.Delete(Path, recursive: true);
        }
    }
}
