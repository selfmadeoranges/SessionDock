using static SessionDock.Core.Tests.BoardHelper;
using static SessionDock.Core.Tests.ClaudeFiles;

namespace SessionDock.Core.Tests;

/// <summary>
/// hook 이벤트와 세션 프로세스의 status로 정하는 Claude 세션 상태(티켓 03).
/// </summary>
public class SessionBoardClaudeHookTests
{
    private static readonly string[] AMetadata = { Metadata("local_a", "A", lastActivityMinute: 10) };

    private static string ABusy => Process("cli-a", "local_a", status: "busy");

    private static string AIdle => Process("cli-a", "local_a", status: "idle");

    /// <summary>
    /// 칸 하나에 세션 A가 대기 상태로 있는 보드.
    /// </summary>
    private static SessionBoard BoardWithIdleA()
    {
        var board = BoardWithSlots(1);
        Apply(board, processes: new[] { AIdle }, metadata: AMetadata);
        return board;
    }

    private static SessionState StateOfA(SessionBoard board)
    {
        return board.Slots[0].State;
    }

    [Fact]
    public void Prompt_starts_working_and_stop_marks_done()
    {
        var board = BoardWithIdleA();

        Apply(board, processes: new[] { ABusy }, hooks: new[] { Hook("cli-a", "UserPromptSubmit", timeSecond: 1) });
        Assert.Equal(SessionState.Working, StateOfA(board));

        Apply(board, processes: new[] { AIdle }, hooks: new[] { Hook("cli-a", "Stop", timeSecond: 2) });
        Assert.Equal(SessionState.Done, StateOfA(board));
    }

    [Fact]
    public void Done_stays_done_while_the_process_is_idle()
    {
        var board = BoardWithIdleA();
        Apply(board, processes: new[] { ABusy }, hooks: new[] { Hook("cli-a", "UserPromptSubmit", timeSecond: 1) });
        Apply(board, processes: new[] { AIdle }, hooks: new[] { Hook("cli-a", "Stop", timeSecond: 2) });

        Apply(board, processes: new[] { AIdle });
        Apply(board, processes: new[] { AIdle }, hooks: new[] { Hook("cli-a", "SubagentStop", timeSecond: 3) });

        Assert.Equal(SessionState.Done, StateOfA(board));
    }

    [Fact]
    public void Permission_request_needs_input_until_the_person_approves()
    {
        var board = BoardWithIdleA();
        Apply(board, processes: new[] { ABusy }, hooks: new[] { Hook("cli-a", "UserPromptSubmit", timeSecond: 1) });

        // hook 기록이 status보다 먼저 보여도 입력 필요다.
        Apply(board, processes: new[] { ABusy }, hooks: new[] { Hook("cli-a", "PermissionRequest", "Bash", timeSecond: 2) });
        Assert.Equal(SessionState.NeedsInput, StateOfA(board));

        Apply(board, processes: new[] { AWaiting });
        Apply(board, processes: new[] { ABusy });
        Assert.Equal(SessionState.Working, StateOfA(board));
    }

    [Fact]
    public void Denied_permission_also_returns_to_working()
    {
        var board = BoardWithIdleA();
        Apply(board, processes: new[] { ABusy }, hooks: new[] { Hook("cli-a", "UserPromptSubmit", timeSecond: 1) });
        Apply(board, processes: new[] { AWaiting }, hooks: new[] { Hook("cli-a", "PermissionRequest", "Bash", timeSecond: 2) });

        // 거부해도 Claude는 이어서 일한다. status가 busy로 돌아온다.
        Apply(board, processes: new[] { ABusy });

        Assert.Equal(SessionState.Working, StateOfA(board));
    }

    [Fact]
    public void Quick_approval_that_skips_the_waiting_status_returns_to_working()
    {
        var board = BoardWithIdleA();
        Apply(board, processes: new[] { ABusy }, hooks: new[] { Hook("cli-a", "UserPromptSubmit", timeSecond: 1) });

        // 권한 창이 뜨자마자 승인해서 플러그인이 waiting을 한 번도 보지 못했고, 권한 요청 기록은 늦게 도착했다.
        // status가 권한 요청 뒤에 busy로 바뀌었으니(statusUpdatedAt) 이미 승인한 것이다.
        Apply(board,
            processes: new[] { Process("cli-a", "local_a", status: "busy", statusSecond: 3) },
            hooks: new[] { Hook("cli-a", "PermissionRequest", "Bash", timeSecond: 2) });

        Assert.Equal(SessionState.Working, StateOfA(board));
    }

    // 실제 기록(2026-11-26 13:34): 질문 도구를 쓰면 PreToolUse(AskUserQuestion)와 PermissionRequest(AskUserQuestion)가 오고,
    // 사람이 답할 때까지 세션 프로세스의 status는 "waiting"으로 남는다.
    private static string AWaiting => Process("cli-a", "local_a", status: "waiting");

    [Fact]
    public void Waiting_for_the_person_stays_needs_input_however_long_it_takes()
    {
        var board = BoardWithIdleA();
        Apply(board, processes: new[] { ABusy }, hooks: new[] { Hook("cli-a", "UserPromptSubmit", timeSecond: 1) }, nowSecond: 1);

        Apply(board, processes: new[] { AWaiting }, hooks: new[]
        {
            Hook("cli-a", "PreToolUse", "AskUserQuestion", timeSecond: 2),
            Hook("cli-a", "PermissionRequest", "AskUserQuestion", timeSecond: 3),
        }, nowSecond: 3);
        Apply(board, processes: new[] { AWaiting }, nowSecond: 10);
        Apply(board, processes: new[] { AWaiting }, nowSecond: 120);

        Assert.Equal(SessionState.NeedsInput, StateOfA(board));
    }

    [Fact]
    public void Waiting_status_alone_means_needs_input()
    {
        var board = BoardWithIdleA();
        Apply(board, processes: new[] { ABusy }, nowSecond: 1);

        // 권한 요청 hook 기록이 아직 도착하지 않았어도 status만으로 사람을 기다리는 걸 안다.
        Apply(board, processes: new[] { AWaiting }, nowSecond: 2);

        Assert.Equal(SessionState.NeedsInput, StateOfA(board));
    }

    [Fact]
    public void Answering_returns_to_working_right_away()
    {
        var board = BoardWithIdleA();
        Apply(board, processes: new[] { ABusy }, hooks: new[] { Hook("cli-a", "UserPromptSubmit", timeSecond: 1) }, nowSecond: 1);
        Apply(board, processes: new[] { AWaiting }, hooks: new[] { Hook("cli-a", "PermissionRequest", "Bash", timeSecond: 2) }, nowSecond: 2);

        // 승인하면 도구가 끝나기 전이라도 status가 바로 busy로 돌아온다.
        Apply(board, processes: new[] { ABusy }, nowSecond: 5);

        Assert.Equal(SessionState.Working, StateOfA(board));
    }

    [Fact]
    public void Escape_at_the_prompt_becomes_idle()
    {
        var board = BoardWithIdleA();
        Apply(board, processes: new[] { ABusy }, hooks: new[] { Hook("cli-a", "UserPromptSubmit", timeSecond: 1) }, nowSecond: 1);
        Apply(board, processes: new[] { AWaiting }, hooks: new[] { Hook("cli-a", "PermissionRequest", "Bash", timeSecond: 2) }, nowSecond: 2);

        Apply(board, processes: new[] { AIdle }, nowSecond: 10);
        Apply(board, processes: new[] { AIdle }, nowSecond: 13);

        Assert.Equal(SessionState.Idle, StateOfA(board));
    }

    [Fact]
    public void Question_to_the_person_needs_input_until_answered()
    {
        var board = BoardWithIdleA();
        Apply(board, processes: new[] { ABusy }, hooks: new[] { Hook("cli-a", "UserPromptSubmit", timeSecond: 1) });

        Apply(board, processes: new[] { AWaiting }, hooks: new[] { Hook("cli-a", "PreToolUse", "AskUserQuestion", timeSecond: 2) });
        Assert.Equal(SessionState.NeedsInput, StateOfA(board));

        Apply(board, processes: new[] { ABusy });
        Assert.Equal(SessionState.Working, StateOfA(board));
    }

    [Fact]
    public void Other_tools_keep_the_session_working()
    {
        var board = BoardWithIdleA();

        Apply(board, processes: new[] { ABusy }, hooks: new[]
        {
            Hook("cli-a", "UserPromptSubmit", timeSecond: 1),
            Hook("cli-a", "PreToolUse", "Bash", timeSecond: 2),
        });

        Assert.Equal(SessionState.Working, StateOfA(board));
    }

    [Fact]
    public void Interrupted_turn_without_stop_becomes_idle_after_waiting_for_a_late_stop()
    {
        var board = BoardWithIdleA();
        Apply(board, processes: new[] { ABusy }, hooks: new[] { Hook("cli-a", "UserPromptSubmit", timeSecond: 1) }, nowSecond: 1);

        Apply(board, processes: new[] { AIdle }, nowSecond: 10);
        Assert.Equal(SessionState.Working, StateOfA(board));

        Apply(board, processes: new[] { AIdle }, nowSecond: 13);
        Assert.Equal(SessionState.Idle, StateOfA(board));
    }

    [Fact]
    public void Stop_that_arrives_after_the_process_goes_idle_still_marks_done()
    {
        var board = BoardWithIdleA();
        Apply(board, processes: new[] { ABusy }, hooks: new[] { Hook("cli-a", "UserPromptSubmit", timeSecond: 1) }, nowSecond: 1);

        // 비동기 hook이라 응답 끝 기록이 status보다 늦게 도착한다. 그 사이 대기로 깜빡이지 않는다.
        Apply(board, processes: new[] { AIdle }, nowSecond: 10);
        Assert.Equal(SessionState.Working, StateOfA(board));

        Apply(board, processes: new[] { AIdle }, hooks: new[] { Hook("cli-a", "Stop", timeSecond: 10) }, nowSecond: 11);
        Assert.Equal(SessionState.Done, StateOfA(board));
    }

    [Fact]
    public void Interrupted_while_waiting_for_permission_becomes_idle()
    {
        var board = BoardWithIdleA();
        Apply(board, processes: new[] { ABusy }, hooks: new[]
        {
            Hook("cli-a", "UserPromptSubmit", timeSecond: 1),
            Hook("cli-a", "PermissionRequest", "Bash", timeSecond: 2),
        }, nowSecond: 2);

        Apply(board, processes: new[] { AIdle }, nowSecond: 10);
        Apply(board, processes: new[] { AIdle }, nowSecond: 13);

        Assert.Equal(SessionState.Idle, StateOfA(board));
    }

    [Fact]
    public void Turn_ended_by_an_api_error_is_done()
    {
        var board = BoardWithIdleA();
        Apply(board, processes: new[] { ABusy }, hooks: new[] { Hook("cli-a", "UserPromptSubmit", timeSecond: 1) });

        Apply(board, processes: new[] { AIdle }, hooks: new[] { Hook("cli-a", "StopFailure", timeSecond: 2) });

        Assert.Equal(SessionState.Done, StateOfA(board));
    }

    [Fact]
    public void Done_session_works_again_when_it_resumes_on_its_own()
    {
        var board = BoardWithIdleA();
        Apply(board, processes: new[] { ABusy }, hooks: new[] { Hook("cli-a", "UserPromptSubmit", timeSecond: 1) });
        Apply(board, processes: new[] { AIdle }, hooks: new[] { Hook("cli-a", "Stop", timeSecond: 2) });

        // 백그라운드 서브에이전트가 끝나 부모가 스스로 다시 일한다. 프롬프트 제출 hook은 없다.
        Apply(board, processes: new[] { ABusy });

        Assert.Equal(SessionState.Working, StateOfA(board));
    }

    [Fact]
    public void Session_end_turns_done_into_idle()
    {
        var board = BoardWithIdleA();
        Apply(board, processes: new[] { ABusy }, hooks: new[] { Hook("cli-a", "UserPromptSubmit", timeSecond: 1) });
        Apply(board, processes: new[] { AIdle }, hooks: new[] { Hook("cli-a", "Stop", timeSecond: 2) });

        Apply(board);

        Assert.Equal(SessionState.Idle, StateOfA(board));
    }

    [Fact]
    public void Hook_events_are_applied_in_time_order()
    {
        var board = BoardWithIdleA();

        // 비동기 hook이라 Stop 줄이 먼저 쓰였어도 시각은 프롬프트 제출보다 뒤다.
        Apply(board, processes: new[] { AIdle }, hooks: new[]
        {
            Hook("cli-a", "Stop", timeSecond: 5),
            Hook("cli-a", "UserPromptSubmit", timeSecond: 4),
        });

        Assert.Equal(SessionState.Done, StateOfA(board));
    }

    [Fact]
    public void Hook_for_an_unknown_session_is_ignored()
    {
        var board = BoardWithIdleA();

        Apply(board, processes: new[] { AIdle }, hooks: new[] { Hook("cli-unknown", "UserPromptSubmit", timeSecond: 1) });

        Assert.Equal(SessionState.Idle, StateOfA(board));
        Assert.Equal(new[] { "A" }, Titles(board));
    }

    [Fact]
    public void Hook_reaches_a_desktop_session_through_its_metadata()
    {
        var board = BoardWithSlots(1);
        Apply(board, metadata: new[] { Metadata("local_d", "데스크톱 세션", lastActivityMinute: 10) });

        // ClaudeFiles.Metadata는 cliSessionId를 "cli-" + sessionId로 만든다.
        Apply(board, hooks: new[] { Hook("cli-local_d", "Stop", timeSecond: 1) });

        Assert.Equal(SessionState.Done, board.Slots[0].State);
    }

    [Fact]
    public void Done_session_is_not_replaced_when_slots_are_full()
    {
        var board = BoardWithSlots(2);
        Apply(board,
            processes: new[] { Process("cli-done", "local_done", status: "busy"), Process("cli-idle", "local_idle") },
            metadata: new[]
            {
                Metadata("local_done", "완료될 세션", lastActivityMinute: 1),
                Metadata("local_idle", "대기 세션", lastActivityMinute: 20),
            });
        Apply(board,
            processes: new[] { Process("cli-done", "local_done"), Process("cli-idle", "local_idle") },
            hooks: new[] { Hook("cli-done", "Stop", timeSecond: 1) });

        Apply(board,
            processes: new[]
            {
                Process("cli-done", "local_done"),
                Process("cli-idle", "local_idle"),
                Process("cli-new", "local_new", status: "busy", updatedMinute: 50),
            },
            metadata: new[] { Metadata("local_new", "새 작업", lastActivityMinute: 50) });

        // 완료 세션이 더 오래됐어도 밀려나는 건 대기 세션이다.
        Assert.Equal(new[] { "완료될 세션", "새 작업" }, Titles(board));
    }

    [Fact]
    public void New_session_waits_when_every_slot_is_working_or_done()
    {
        var board = BoardWithSlots(1);
        Apply(board,
            processes: new[] { Process("cli-a", "local_a", status: "busy") },
            metadata: new[] { Metadata("local_a", "A", lastActivityMinute: 10) });
        Apply(board,
            processes: new[] { Process("cli-a", "local_a") },
            hooks: new[] { Hook("cli-a", "Stop", timeSecond: 1) });

        Apply(board,
            processes: new[] { Process("cli-a", "local_a"), Process("cli-b", "local_b", status: "busy", updatedMinute: 50) },
            metadata: new[] { Metadata("local_b", "B", lastActivityMinute: 50) });
        Assert.Equal(new[] { "A" }, Titles(board));

        // A가 끝나면(세션 종료) 대기가 되어 밀려나고, 기다리던 B가 들어간다.
        Apply(board,
            processes: new[] { Process("cli-b", "local_b", status: "busy", updatedMinute: 50) });
        Assert.Equal(new[] { "B" }, Titles(board));
    }
}
