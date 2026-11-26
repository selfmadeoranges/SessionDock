using static SessionDock.Core.Tests.BoardHelper;
using static SessionDock.Core.Tests.ClaudeFiles;
using static SessionDock.Core.Tests.CodexFiles;

namespace SessionDock.Core.Tests;

/// <summary>
/// 세션 키 누르기와 확인(티켓 05).
/// </summary>
public class SessionBoardPressTests
{
    private const string ALink = "claude://claude.ai/epitaxy/local_a";

    /// <summary>
    /// 칸 하나에 데스크톱 앱 세션 A가 있고, 10초에 응답이 끝나 완료가 된 보드.
    /// </summary>
    private static SessionBoard BoardWithDoneA()
    {
        var board = BoardWithSlots(1);
        Apply(board,
            processes: new[] { Process("cli-a", "local_a", status: "busy") },
            metadata: new[] { Metadata("local_a", "A", lastActivityMinute: 0) },
            nowSecond: 1);
        Apply(board,
            processes: new[] { Process("cli-a", "local_a", status: "idle") },
            hooks: new[] { Hook("cli-a", "Stop", timeSecond: 10) },
            nowSecond: 10);
        Assert.Equal(SessionState.Done, board.Slots[0].State);
        return board;
    }

    [Fact]
    public void Pressing_a_done_desktop_session_acknowledges_it_and_opens_it()
    {
        var board = BoardWithDoneA();

        string? link = board.Press(1);

        Assert.Equal(ALink, link);
        Assert.Equal(SessionState.Idle, board.Slots[0].State);
    }

    [Fact]
    public void Pressing_a_working_session_opens_it_and_keeps_it_working()
    {
        var board = BoardWithSlots(1);
        Apply(board,
            processes: new[] { Process("cli-a", "local_a", status: "busy") },
            metadata: new[] { Metadata("local_a", "A", lastActivityMinute: 0) });

        string? link = board.Press(1);

        Assert.Equal(ALink, link);
        Assert.Equal(SessionState.Working, board.Slots[0].State);
    }

    [Fact]
    public void Pressing_a_terminal_session_only_acknowledges_it()
    {
        var board = BoardWithSlots(1);
        Apply(board, processes: new[] { Process("cli-term", hostSessionId: null, status: "busy", name: "터미널 세션") });
        Apply(board,
            processes: new[] { Process("cli-term", hostSessionId: null, status: "idle", name: "터미널 세션") },
            hooks: new[] { Hook("cli-term", "Stop", timeSecond: 10) });

        string? link = board.Press(1);

        Assert.Null(link);
        Assert.Equal(SessionState.Idle, board.Slots[0].State);
    }

    [Fact]
    public void Pressing_a_done_codex_session_acknowledges_it()
    {
        var board = BoardWithSlots(1);
        board.ApplyCodex(new[] { ReadFromStart("rollout-a.jsonl", SessionMeta("thread-a", 1)) }, Array.Empty<string>());
        board.ApplyCodex(new[] { ReadAppended("rollout-a.jsonl", TaskStarted(2), TaskComplete(3)) }, Array.Empty<string>());
        Assert.Equal(SessionState.Done, board.Slots[0].State);

        board.Press(1);

        Assert.Equal(SessionState.Idle, board.Slots[0].State);
    }

    [Theory]
    [InlineData(0)]
    [InlineData(2)]
    [InlineData(99)]
    public void Pressing_an_empty_or_missing_slot_does_nothing(int slotNumber)
    {
        var board = BoardWithSlots(2);
        Apply(board, metadata: new[] { Metadata("local_a", "A", lastActivityMinute: 0) });

        string? link = board.Press(slotNumber);

        Assert.Null(link);
        Assert.Equal(new[] { "A", null }, Titles(board));
    }

    [Fact]
    public void Opening_a_done_session_in_the_app_acknowledges_it()
    {
        var board = BoardWithDoneA();

        // 응답이 끝난(10초) 뒤 20초에 앱에서 그 세션으로 옮겨 갔다.
        Apply(board,
            processes: new[] { Process("cli-a", "local_a", status: "idle") },
            metadata: new[] { Metadata("local_a", "A", lastActivityMinute: 0, lastFocusedSecond: 20) },
            nowSecond: 20);

        Assert.Equal(SessionState.Idle, board.Slots[0].State);
    }

    [Fact]
    public void Having_opened_it_before_it_finished_does_not_acknowledge()
    {
        var board = BoardWithDoneA();

        // 메타데이터는 응답이 끝날 때도 다시 쓰이지만, 그 세션으로 옮겨 간 시각(5초)은 완료(10초)보다 앞이다.
        Apply(board,
            processes: new[] { Process("cli-a", "local_a", status: "idle") },
            metadata: new[] { Metadata("local_a", "A", lastActivityMinute: 0, lastFocusedSecond: 5) },
            nowSecond: 20);

        Assert.Equal(SessionState.Done, board.Slots[0].State);
    }
}
