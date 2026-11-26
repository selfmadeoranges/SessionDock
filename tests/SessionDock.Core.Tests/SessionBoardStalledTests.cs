using static SessionDock.Core.Tests.BoardHelper;
using static SessionDock.Core.Tests.ClaudeFiles;
using static SessionDock.Core.Tests.CodexFiles;

namespace SessionDock.Core.Tests;

/// <summary>
/// 30분 동안 기록이 없는 작업중 세션을 대기로 내리기(티켓 06).
/// </summary>
public class SessionBoardStalledTests
{
    private static long At(int seconds)
    {
        return BaseTime + seconds * 1000L;
    }

    private static int Minutes(int minutes)
    {
        return minutes * 60;
    }

    /// <summary>
    /// 프롬프트 제출 hook으로 작업중이 됐지만 세션 프로세스의 status는 busy가 된 적 없는 세션 A.
    /// hook 기록만 있고 status로 확인되지 않는 경우다.
    /// </summary>
    private static SessionBoard BoardWithUnconfirmedWorkingA(int promptSecond)
    {
        var board = BoardWithSlots(1);
        Apply(board,
            processes: new[] { Process("cli-a", "local_a", status: "idle") },
            metadata: new[] { Metadata("local_a", "A", lastActivityMinute: 0) });
        Apply(board,
            processes: new[] { Process("cli-a", "local_a", status: "idle") },
            hooks: new[] { Hook("cli-a", "UserPromptSubmit", timeSecond: promptSecond) },
            nowSecond: promptSecond);
        Assert.Equal(SessionState.Working, board.Slots[0].State);
        return board;
    }

    [Fact]
    public void Working_session_without_any_record_for_30_minutes_becomes_idle()
    {
        var board = BoardWithUnconfirmedWorkingA(promptSecond: 60);

        board.CheckStalledTurns(At(60 + Minutes(29)));
        Assert.Equal(SessionState.Working, board.Slots[0].State);

        board.CheckStalledTurns(At(60 + Minutes(31)));
        Assert.Equal(SessionState.Idle, board.Slots[0].State);
    }

    [Fact]
    public void A_new_record_restarts_the_30_minutes()
    {
        var board = BoardWithUnconfirmedWorkingA(promptSecond: 60);

        Apply(board,
            processes: new[] { Process("cli-a", "local_a", status: "idle") },
            hooks: new[] { Hook("cli-a", "PermissionRequest", "Bash", timeSecond: Minutes(20)) },
            nowSecond: Minutes(20));

        board.CheckStalledTurns(At(Minutes(20) + Minutes(29)));
        Assert.Equal(SessionState.NeedsInput, board.Slots[0].State);

        board.CheckStalledTurns(At(Minutes(20) + Minutes(31)));
        Assert.Equal(SessionState.Idle, board.Slots[0].State);
    }

    [Fact]
    public void Live_busy_process_is_never_timed_out()
    {
        // 서브에이전트가 오래 일하는 동안에도 부모 세션의 status는 busy다.
        var board = BoardWithSlots(1);
        Apply(board,
            processes: new[] { Process("cli-a", "local_a", status: "busy") },
            metadata: new[] { Metadata("local_a", "A", lastActivityMinute: 0) });

        board.CheckStalledTurns(At(Minutes(180)));

        Assert.Equal(SessionState.Working, board.Slots[0].State);
    }

    [Fact]
    public void Session_waiting_for_the_person_is_never_timed_out()
    {
        var board = BoardWithSlots(1);
        Apply(board,
            processes: new[] { Process("cli-a", "local_a", status: "waiting") },
            metadata: new[] { Metadata("local_a", "A", lastActivityMinute: 0) });

        board.CheckStalledTurns(At(Minutes(180)));

        Assert.Equal(SessionState.NeedsInput, board.Slots[0].State);
    }

    [Fact]
    public void Codex_working_session_is_not_timed_out_until_codex_records_every_line()
    {
        // Codex 쪽 기록 시각(모든 rollout 줄과 서브에이전트 기록)을 채우는 일은 Codex에 맡긴 C3다.
        // 그 전까지는 긴 Codex 작업이 잘못 대기로 내려가지 않도록 30분 기준에서 뺀다.
        var board = BoardWithSlots(1);
        board.ApplyCodex(new[] { ReadFromStart("rollout-a.jsonl", SessionMeta("thread-a", 1)) }, Array.Empty<string>());
        board.ApplyCodex(new[] { ReadAppended("rollout-a.jsonl", TaskStarted(2)) }, Array.Empty<string>());
        Assert.Equal(SessionState.Working, board.Slots[0].State);

        board.CheckStalledTurns(At(Minutes(180)));

        Assert.Equal(SessionState.Working, board.Slots[0].State);
    }
}
