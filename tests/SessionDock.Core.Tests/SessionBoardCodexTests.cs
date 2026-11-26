using static SessionDock.Core.Tests.CodexFiles;

namespace SessionDock.Core.Tests;

public class SessionBoardCodexTests
{
    private static readonly string[] NoIndex = Array.Empty<string>();

    private static SessionBoard BoardWithSlots(int slotCount)
    {
        var board = new SessionBoard();
        board.SetSlotCount(slotCount);
        return board;
    }

    private static string?[] Titles(SessionBoard board)
    {
        return board.Slots.Select(slot => slot.IsEmpty ? null : slot.DisplayTitle).ToArray();
    }

    private static SessionState[] States(SessionBoard board)
    {
        return board.Slots.Select(slot => slot.State).ToArray();
    }

    [Fact]
    public void Codex_session_shows_the_gpt_badge_its_title_and_its_project()
    {
        var board = BoardWithSlots(1);

        board.ApplyCodex(
            new[] { ReadFromStart("rollout-a.jsonl", SessionMeta("thread-a", 1, cwd: @"D:\git\SampleApp"), TaskStarted(2), TaskComplete(3)) },
            new[] { IndexLine("thread-a", "코덱 설정 정리", 2) });

        SlotView slot = board.Slots[0];
        Assert.Equal(AgentKind.Codex, slot.Agent);
        Assert.Equal("코덱 설정 정리", slot.DisplayTitle);
        Assert.Equal("SampleApp", slot.ProjectName);
    }

    [Fact]
    public void Thread_missing_from_the_title_index_shows_new_session()
    {
        var board = BoardWithSlots(1);

        board.ApplyCodex(new[] { ReadFromStart("rollout-a.jsonl", SessionMeta("thread-a", 1)) }, NoIndex);

        Assert.False(board.Slots[0].HasTitle);
        Assert.Equal("새 세션", board.Slots[0].DisplayTitle);
    }

    [Fact]
    public void Renamed_thread_shows_its_latest_name()
    {
        var board = BoardWithSlots(1);
        board.ApplyCodex(
            new[] { ReadFromStart("rollout-a.jsonl", SessionMeta("thread-a", 1)) },
            new[] { IndexLine("thread-a", "처음 이름", 1) });

        board.ApplyCodex(Array.Empty<CodexRolloutLines>(), new[] { IndexLine("thread-a", "바꾼 이름", 5) });

        Assert.Equal(new[] { "바꾼 이름" }, Titles(board));
    }

    [Fact]
    public void Turn_events_move_the_session_through_working_done_and_idle()
    {
        var board = BoardWithSlots(1);
        board.ApplyCodex(new[] { ReadFromStart("rollout-a.jsonl", SessionMeta("thread-a", 1)) }, NoIndex);
        Assert.Equal(SessionState.Idle, board.Slots[0].State);

        board.ApplyCodex(new[] { ReadAppended("rollout-a.jsonl", TaskStarted(2)) }, NoIndex);
        Assert.Equal(SessionState.Working, board.Slots[0].State);

        board.ApplyCodex(new[] { ReadAppended("rollout-a.jsonl", TokenCount(3), TaskComplete(4)) }, NoIndex);
        Assert.Equal(SessionState.Done, board.Slots[0].State);

        board.ApplyCodex(new[] { ReadAppended("rollout-a.jsonl", TaskStarted(5, turnId: "turn-2")) }, NoIndex);
        Assert.Equal(SessionState.Working, board.Slots[0].State);

        // 사람이 중단하면 대기로 돌아간다.
        board.ApplyCodex(new[] { ReadAppended("rollout-a.jsonl", TurnAborted(6, turnId: "turn-2")) }, NoIndex);
        Assert.Equal(SessionState.Idle, board.Slots[0].State);
    }

    [Fact]
    public void At_start_a_running_turn_is_working_and_a_finished_turn_is_idle_not_done()
    {
        var board = BoardWithSlots(2);

        board.ApplyCodex(
            new[]
            {
                ReadFromStart("rollout-running.jsonl", SessionMeta("thread-running", 1), TaskStarted(2), TaskComplete(3), TaskStarted(20, turnId: "turn-2")),
                ReadFromStart("rollout-finished.jsonl", SessionMeta("thread-finished", 1), TaskStarted(2), TaskComplete(10)),
            },
            new[] { IndexLine("thread-running", "도는 스레드", 2), IndexLine("thread-finished", "끝난 스레드", 2) });

        Assert.Equal(new[] { "도는 스레드", "끝난 스레드" }, Titles(board));
        Assert.Equal(new[] { SessionState.Working, SessionState.Idle }, States(board));
    }

    [Fact]
    public void Lines_other_than_turn_events_do_not_change_the_state()
    {
        var board = BoardWithSlots(1);
        board.ApplyCodex(new[] { ReadFromStart("rollout-a.jsonl", SessionMeta("thread-a", 1), TaskStarted(2)) }, NoIndex);

        board.ApplyCodex(
            new[]
            {
                ReadAppended(
                    "rollout-a.jsonl",
                    TokenCount(3),
                    ThreadSettingsApplied(4),
                    AgentMessage(5, "\"task_complete\"와 \"turn_aborted\" 이벤트를 설명하는 응답"),
                    "{ 깨진 줄"),
            },
            NoIndex);

        Assert.Equal(SessionState.Working, board.Slots[0].State);
    }

    [Fact]
    public void Subagent_threads_and_one_off_runs_get_no_slot()
    {
        var board = BoardWithSlots(4);
        var guardianSource = new Dictionary<string, object?>
        {
            ["subagent"] = new Dictionary<string, object?> { ["other"] = "guardian" },
        };

        board.ApplyCodex(
            new[]
            {
                ReadFromStart("rollout-subagent.jsonl", SubagentMeta("thread-sub", "thread-parent", 5), TaskStarted(6)),
                ReadFromStart("rollout-guardian.jsonl", SessionMeta("thread-guardian", 5, source: guardianSource, threadSource: "guardian_review"), TaskStarted(6)),
                ReadFromStart("rollout-exec.jsonl", SessionMeta("thread-exec", 5, source: "exec", originator: "codex_exec"), TaskStarted(6)),
                ReadFromStart("rollout-automation.jsonl", SessionMeta("thread-automation", 5, threadSource: "automation"), TaskStarted(6)),
            },
            NoIndex);

        // 같은 파일에 나중에 붙는 줄도 칸을 만들지 않는다.
        board.ApplyCodex(new[] { ReadAppended("rollout-subagent.jsonl", TaskComplete(7)) }, NoIndex);

        Assert.All(board.Slots, slot => Assert.True(slot.IsEmpty));
    }

    [Fact]
    public void Terminal_extension_older_and_handed_off_threads_get_slots()
    {
        var board = BoardWithSlots(4);

        board.ApplyCodex(
            new[]
            {
                ReadFromStart("rollout-cli.jsonl", SessionMeta("thread-cli", 4, source: "cli", originator: "codex-tui")),
                ReadFromStart("rollout-vscode.jsonl", SessionMeta("thread-vscode", 3, threadSource: null, originator: "codex_vscode")),
                ReadFromStart("rollout-old.jsonl", SessionMeta("thread-old", 2, threadSource: null)),
                ReadFromStart("rollout-handoff.jsonl", SessionMeta("thread-handoff", 1, threadSource: "chatgpt_handoff", originator: "codex_work_desktop")),
            },
            new[]
            {
                IndexLine("thread-cli", "터미널", 4),
                IndexLine("thread-vscode", "VS Code", 3),
                IndexLine("thread-old", "예전 앱", 2),
                IndexLine("thread-handoff", "ChatGPT에서 넘김", 1),
            });

        Assert.Equal(new[] { "터미널", "VS Code", "예전 앱", "ChatGPT에서 넘김" }, Titles(board));
    }

    [Fact]
    public void When_slots_are_full_a_working_thread_replaces_the_least_recent_idle_session_but_not_a_done_one()
    {
        var board = BoardWithSlots(2);
        board.ApplyCodex(
            new[]
            {
                ReadFromStart("rollout-done.jsonl", SessionMeta("thread-done", 1), TaskStarted(2)),
                ReadFromStart("rollout-idle.jsonl", SessionMeta("thread-idle", 1), TaskStarted(10), TaskComplete(11)),
            },
            new[] { IndexLine("thread-done", "완료 스레드", 1), IndexLine("thread-idle", "대기 스레드", 1) });
        Assert.Equal(new[] { "대기 스레드", "완료 스레드" }, Titles(board));

        // 완료 스레드는 대기 스레드보다 활동이 오래됐지만 밀려나지 않는다.
        board.ApplyCodex(new[] { ReadAppended("rollout-done.jsonl", TaskComplete(3)) }, NoIndex);
        board.ApplyCodex(
            new[] { ReadFromStart("rollout-new.jsonl", SessionMeta("thread-new", 20), TaskStarted(20)) },
            new[] { IndexLine("thread-new", "새 스레드", 20) });

        Assert.Equal(new[] { "새 스레드", "완료 스레드" }, Titles(board));
        Assert.Equal(new[] { SessionState.Working, SessionState.Done }, States(board));
    }

    [Fact]
    public void Reopened_old_thread_does_not_take_a_slot_until_it_starts_working()
    {
        var board = BoardWithSlots(1);
        board.ApplyCodex(
            new[] { ReadFromStart("rollout-shown.jsonl", SessionMeta("thread-shown", 30), TaskStarted(30), TaskComplete(31)) },
            new[] { IndexLine("thread-shown", "보이던 스레드", 30), IndexLine("thread-old", "다시 연 스레드", 1) });

        // 오래된 스레드를 앱에서 열면 압축이 풀린 기록이 새 파일로 나타난다. 지난 턴 뒤에 스레드를 열 때 붙는 줄이 있다.
        board.ApplyCodex(
            new[] { ReadFromStart("rollout-old.jsonl", SessionMeta("thread-old", 1), TaskStarted(2), TaskComplete(3), ThreadSettingsApplied(40)) },
            NoIndex);
        Assert.Equal(new[] { "보이던 스레드" }, Titles(board));

        board.ApplyCodex(new[] { ReadAppended("rollout-old.jsonl", TaskStarted(41, turnId: "turn-2")) }, NoIndex);

        Assert.Equal(new[] { "다시 연 스레드" }, Titles(board));
        Assert.Equal(SessionState.Working, board.Slots[0].State);
    }

    [Fact]
    public void Thread_read_again_from_start_after_reopening_shows_old_turns_as_history()
    {
        var board = BoardWithSlots(1);
        board.ApplyCodex(new[] { ReadFromStart("rollout-a.jsonl", SessionMeta("thread-a", 1), TaskStarted(2)) }, NoIndex);
        board.ApplyCodex(new[] { ReadAppended("rollout-a.jsonl", TaskComplete(3)) }, NoIndex);
        Assert.Equal(SessionState.Done, board.Slots[0].State);

        // 앱이 기록을 압축했다가 스레드를 열어 다시 풀면, 수집기는 그 파일을 처음부터 다시 읽는다.
        board.ApplyCodex(
            new[] { ReadFromStart("rollout-a.jsonl", SessionMeta("thread-a", 1), TaskStarted(2), TaskComplete(3), ThreadSettingsApplied(50)) },
            NoIndex);

        Assert.Equal(SessionState.Idle, board.Slots[0].State);
    }

    [Fact]
    public void Claude_and_Codex_sessions_fill_the_slots_together_by_recent_activity()
    {
        // 플러그인은 Claude와 Codex 기록을 모두 반영한 뒤에 칸 수를 넘긴다.
        var board = new SessionBoard();
        board.ApplyClaude(
            Array.Empty<string>(),
            new[]
            {
                ClaudeFiles.Metadata("local_recent", "Claude 최근", lastActivityMinute: 30),
                ClaudeFiles.Metadata("local_old", "Claude 오래됨", lastActivityMinute: 5),
            },
            Array.Empty<string>());
        board.ApplyCodex(
            new[] { ReadFromStart("rollout-a.jsonl", SessionMeta("thread-a", 10), TaskStarted(10), TaskComplete(20)) },
            new[] { IndexLine("thread-a", "Codex 중간", 10) });

        board.SetSlotCount(3);

        Assert.Equal(new[] { "Claude 최근", "Codex 중간", "Claude 오래됨" }, Titles(board));
        Assert.Equal(
            new[] { AgentKind.Claude, AgentKind.Codex, AgentKind.Claude },
            board.Slots.Select(slot => slot.Agent));
    }
}
