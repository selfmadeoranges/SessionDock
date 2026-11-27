using static SessionDock.Core.Tests.CodexFiles;

namespace SessionDock.Core.Tests;

public class SessionBoardCodexTests
{
    public static TheoryData<string> ActivityRecords => new()
    {
        ToolCall(25),
        ToolResult(25),
        AgentMessage(25, "(가짜 응답)"),
        UserMessage(25, "가짜 다음 메시지"),
        TokenCount(25),
        ThreadSettingsApplied(25),
    };

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public void Codex_working_session_becomes_idle_after_thirty_minutes_without_records(bool fromHistory)
    {
        var board = BoardWithSlots(1);
        if (fromHistory)
        {
            board.ApplyCodex(new[] { ReadFromStart("rollout-a.jsonl", SessionMeta("thread-a", 1), TaskStarted(2)) }, NoIndex);
        }
        else
        {
            board.ApplyCodex(new[] { ReadFromStart("rollout-a.jsonl", SessionMeta("thread-a", 1)) }, NoIndex);
            board.ApplyCodex(new[] { ReadAppended("rollout-a.jsonl", TaskStarted(2)) }, NoIndex);
        }

        board.CheckStalledTurns(ClaudeFiles.Minutes(32) - 1);
        Assert.Equal(SessionState.Working, board.Slots[0].State);

        board.CheckStalledTurns(ClaudeFiles.Minutes(32));
        Assert.Equal(SessionState.Idle, board.Slots[0].State);
        Assert.Equal("codex://threads/thread-a", board.Press(1));
    }

    [Theory]
    [MemberData(nameof(ActivityRecords))]
    public void Every_kind_of_rollout_record_restarts_the_thirty_minutes(string activity)
    {
        var board = BoardWithSlots(1);
        board.ApplyCodex(new[] { ReadFromStart("rollout-a.jsonl", SessionMeta("thread-a", 1), TaskStarted(2)) }, NoIndex);

        board.ApplyCodex(new[] { ReadAppended("rollout-a.jsonl", activity) }, NoIndex);

        board.CheckStalledTurns(ClaudeFiles.Minutes(55) - 1);
        Assert.Equal(SessionState.Working, board.Slots[0].State);
        board.CheckStalledTurns(ClaudeFiles.Minutes(55));
        Assert.Equal(SessionState.Idle, board.Slots[0].State);
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public void Subagent_records_keep_the_parent_working_regardless_of_file_order(bool childFirst)
    {
        var parent = ReadFromStart("rollout-parent.jsonl", SessionMeta("parent", 1), TaskStarted(2));
        var child = ReadFromStart("rollout-child.jsonl", SubagentMeta("child", "parent", 3), TaskStarted(4), TaskComplete(60));
        var board = BoardWithSlots(2);
        // 부모 파일을 나중에 읽어도 앞서 본 서브에이전트의 시각을 반영한다.
        board.ApplyCodex(new[] { childFirst ? child : parent }, NoIndex);
        board.ApplyCodex(new[] { childFirst ? parent : child }, NoIndex);

        board.CheckStalledTurns(ClaudeFiles.Minutes(90) - 1);

        Assert.Equal(SessionState.Working, board.Slots[0].State);
        Assert.True(board.Slots[1].IsEmpty);

        board.CheckStalledTurns(ClaudeFiles.Minutes(90));
        Assert.Equal(SessionState.Idle, board.Slots[0].State);
    }

    [Fact]
    public void Nested_subagent_records_reach_the_root_without_affecting_an_unrelated_session()
    {
        var board = BoardWithSlots(3);
        board.ApplyCodex(new[]
        {
            ReadFromStart("rollout-a.jsonl", SessionMeta("thread-a", 1), TaskStarted(2)),
            ReadFromStart("rollout-b.jsonl", SessionMeta("thread-b", 2), TaskStarted(2)),
            ReadFromStart("rollout-grandchild.jsonl", SubagentMeta("grandchild", "child", 4), ToolCall(60)),
            ReadFromStart("rollout-child.jsonl", SubagentMeta("child", "thread-b", 3)),
        }, NoIndex);

        board.CheckStalledTurns(ClaudeFiles.Minutes(89));

        Assert.Equal(SessionState.Idle, board.Slots[0].State);
        Assert.Equal(SessionState.Working, board.Slots[1].State);
        Assert.True(board.Slots[2].IsEmpty);

        board.CheckStalledTurns(ClaudeFiles.Minutes(90));
        Assert.Equal(SessionState.Idle, board.Slots[1].State);
    }

    [Fact]
    public void Old_or_invalid_record_times_do_not_move_the_timeout_back_or_forward()
    {
        var board = BoardWithSlots(1);
        board.ApplyCodex(new[] { ReadFromStart("rollout-a.jsonl", SessionMeta("thread-a", 1), TaskStarted(2), TokenCount(25)) }, NoIndex);
        board.ApplyCodex(new[] { ReadAppended("rollout-a.jsonl",
            TokenCount(10),
            "{ 깨진 줄",
            "{\"timestamp\":\"잘못된 시각\",\"type\":\"event_msg\",\"payload\":{\"type\":\"token_count\"}}",
            "{\"type\":\"response_item\",\"payload\":{\"timestamp\":\"2099-01-01T00:00:00Z\"}}") }, NoIndex);

        board.CheckStalledTurns(ClaudeFiles.Minutes(55) - 1);
        Assert.Equal(SessionState.Working, board.Slots[0].State);
        board.CheckStalledTurns(ClaudeFiles.Minutes(55));
        Assert.Equal(SessionState.Idle, board.Slots[0].State);
    }

    [Fact]
    public void Grandchild_activity_still_reaches_the_parent_when_the_intermediate_rollout_disappears()
    {
        var board = BoardWithSlots(2);
        board.ApplyCodex(new[]
        {
            ReadFromStart("rollout-parent.jsonl", SessionMeta("parent", 1), TaskStarted(2)),
            ReadFromStart("rollout-child.jsonl", SubagentMeta("child", "parent", 3)),
            ReadFromStart("rollout-grandchild.jsonl", SubagentMeta("grandchild", "child", 4)),
        }, NoIndex);

        board.ApplyCodex(new[] { ReadAppended("rollout-grandchild.jsonl", ToolResult(60)) }, NoIndex,
            removedFiles: new[] { "rollout-child.jsonl" });
        board.CheckStalledTurns(ClaudeFiles.Minutes(89));

        Assert.Equal(SessionState.Working, board.Slots[0].State);
        Assert.True(board.Slots[1].IsEmpty);
        board.CheckStalledTurns(ClaudeFiles.Minutes(90));
        Assert.Equal(SessionState.Idle, board.Slots[0].State);
    }

    [Fact]
    public void Subagent_activity_does_not_recreate_an_archived_parent_or_change_a_completed_parent()
    {
        var board = BoardWithSlots(2);
        board.ApplyCodex(new[]
        {
            ReadFromStart("rollout-parent.jsonl", SessionMeta("parent", 1), TaskStarted(2)),
            ReadFromStart("rollout-child.jsonl", SubagentMeta("child", "parent", 3)),
        }, NoIndex);
        board.ApplyCodex(new[] { ReadAppended("rollout-parent.jsonl", TaskComplete(4)) }, NoIndex);

        board.ApplyCodex(new[] { ReadAppended("rollout-child.jsonl", ToolCall(60)) }, NoIndex);
        board.CheckStalledTurns(ClaudeFiles.Minutes(180));
        Assert.Equal(SessionState.Done, board.Slots[0].State);

        board.ApplyCodex(new[] { ReadAppended("rollout-child.jsonl", ToolResult(181)) }, NoIndex,
            removedFiles: new[] { "rollout-parent.jsonl" });

        Assert.All(board.Slots, slot => Assert.True(slot.IsEmpty));
    }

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

    [Theory]
    [InlineData("Codex Desktop")]
    [InlineData("codex_work_desktop")]
    public void Pressing_a_done_codex_desktop_session_opens_it_and_acknowledges_it(string originator)
    {
        var board = BoardWithSlots(1);
        board.ApplyCodex(
            new[] { ReadFromStart("rollout-a.jsonl", SessionMeta("thread-a", 1, originator: originator)) },
            NoIndex);
        board.ApplyCodex(new[] { ReadAppended("rollout-a.jsonl", TaskStarted(2), TaskComplete(3)) }, NoIndex);
        Assert.Equal(SessionState.Done, board.Slots[0].State);

        string? link = board.Press(1);

        Assert.Equal("codex://threads/thread-a", link);
        Assert.Equal(SessionState.Idle, board.Slots[0].State);
    }

    [Theory]
    [InlineData("Codex Desktop")]
    [InlineData("codex_work_desktop")]
    public void Pressing_a_working_codex_desktop_session_opens_it_and_keeps_it_working(string originator)
    {
        var board = BoardWithSlots(1);
        board.ApplyCodex(
            new[] { ReadFromStart("rollout-a.jsonl", SessionMeta("thread-a", 1, originator: originator), TaskStarted(2)) },
            NoIndex);

        string? link = board.Press(1);

        Assert.Equal("codex://threads/thread-a", link);
        Assert.Equal(SessionState.Working, board.Slots[0].State);
    }

    [Theory]
    [InlineData("codex_vscode", "vscode")]
    [InlineData("codex-tui", "cli")]
    [InlineData("unknown", "vscode")]
    [InlineData("codex desktop", "vscode")]
    [InlineData("", "vscode")]
    [InlineData(null, "vscode")]
    public void Pressing_other_codex_sessions_only_acknowledges_them(string? originator, string source)
    {
        var board = BoardWithSlots(1);
        board.ApplyCodex(
            new[] { ReadFromStart("rollout-a.jsonl", SessionMeta("thread-a", 1, source: source, originator: originator)) },
            NoIndex);
        board.ApplyCodex(new[] { ReadAppended("rollout-a.jsonl", TaskStarted(2), TaskComplete(3)) }, NoIndex);
        Assert.Equal(SessionState.Done, board.Slots[0].State);

        string? link = board.Press(1);

        Assert.Null(link);
        Assert.Equal(SessionState.Idle, board.Slots[0].State);
    }

    [Fact]
    public void Rereading_metadata_without_a_desktop_originator_clears_the_open_link()
    {
        var board = BoardWithSlots(1);
        board.ApplyCodex(new[] { ReadFromStart("rollout-a.jsonl", SessionMeta("thread-a", 1)) }, NoIndex);
        Assert.Equal("codex://threads/thread-a", board.Press(1));

        board.ApplyCodex(
            new[] { ReadFromStart("rollout-a.jsonl", SessionMeta("thread-a", 1, source: "cli", originator: "codex-tui")) },
            NoIndex);

        Assert.Null(board.Press(1));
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
    public void Thread_without_an_index_title_or_user_message_shows_new_session()
    {
        var board = BoardWithSlots(1);

        board.ApplyCodex(new[] { ReadFromStart("rollout-a.jsonl", SessionMeta("thread-a", 1)) }, NoIndex);

        Assert.False(board.Slots[0].HasTitle);
        Assert.Equal("새 세션", board.Slots[0].DisplayTitle);
    }

    [Fact]
    public void Thread_missing_from_the_title_index_uses_its_first_user_message()
    {
        var board = BoardWithSlots(1);

        board.ApplyCodex(
            new[]
            {
                ReadFromStart("rollout-a.jsonl", SessionMeta("thread-a", 1),
                    UserMessage(2, "가짜 첫 메시지"), UserMessage(3, "가짜 두 번째 메시지")),
            },
            NoIndex);

        Assert.True(board.Slots[0].HasTitle);
        Assert.Equal("가짜 첫 메시지", board.Slots[0].DisplayTitle);
    }

    [Fact]
    public void Index_title_takes_priority_over_the_first_user_message()
    {
        var board = BoardWithSlots(1);

        board.ApplyCodex(
            new[] { ReadFromStart("rollout-a.jsonl", SessionMeta("thread-a", 1), UserMessage(2, "가짜 첫 메시지")) },
            new[] { IndexLine("thread-a", "색인 제목", 3) });

        Assert.Equal("색인 제목", board.Slots[0].DisplayTitle);
    }

    [Fact]
    public void Index_updates_override_the_fallback_and_a_blank_name_restores_it()
    {
        var board = BoardWithSlots(1);
        board.ApplyCodex(
            new[] { ReadFromStart("rollout-a.jsonl", SessionMeta("thread-a", 1), UserMessage(2, "가짜 첫 메시지")) },
            NoIndex);

        board.ApplyCodex(Array.Empty<CodexRolloutLines>(), new[] { IndexLine("thread-a", "나중 색인 제목", 3) });
        Assert.Equal("나중 색인 제목", board.Slots[0].DisplayTitle);

        board.ApplyCodex(Array.Empty<CodexRolloutLines>(), new[] { IndexLine("thread-a", "  ", 4) });
        Assert.Equal("가짜 첫 메시지", board.Slots[0].DisplayTitle);
    }

    [Fact]
    public void First_user_message_appended_later_supplies_the_title_only_once()
    {
        var board = BoardWithSlots(1);
        board.ApplyCodex(new[] { ReadFromStart("rollout-a.jsonl", SessionMeta("thread-a", 1), TaskStarted(2)) }, NoIndex);

        board.ApplyCodex(new[] { ReadAppended("rollout-a.jsonl", UserMessage(3, "가짜 첫 메시지")) }, NoIndex);
        Assert.Equal("가짜 첫 메시지", board.Slots[0].DisplayTitle);

        board.ApplyCodex(new[] { ReadAppended("rollout-a.jsonl", UserMessage(4, "가짜 두 번째 메시지")) }, NoIndex);
        Assert.Equal("가짜 첫 메시지", board.Slots[0].DisplayTitle);
        Assert.Equal(SessionState.Working, board.Slots[0].State);
    }

    [Fact]
    public void Injected_context_and_agent_messages_do_not_supply_the_title()
    {
        var board = BoardWithSlots(1);

        board.ApplyCodex(
            new[]
            {
                ReadFromStart("rollout-a.jsonl", SessionMeta("thread-a", 1),
                    UserMessage(1, "(가짜 저장소 지시문)", provenance: "agents_md"),
                    UserMessage(1, "(가짜 환경 정보)", provenance: "harness"),
                    UserMessage(1, "(가짜 스킬 안내)", provenance: "skills"),
                    AgentMessage(2, "(가짜 에이전트 응답)")),
            },
            NoIndex);
        Assert.False(board.Slots[0].HasTitle);

        board.ApplyCodex(new[] { ReadAppended("rollout-a.jsonl", UserMessage(3, "가짜 첫 메시지")) }, NoIndex);

        Assert.Equal("가짜 첫 메시지", board.Slots[0].DisplayTitle);
    }

    [Fact]
    public void Older_user_messages_skip_repository_instructions_and_environment_context()
    {
        var board = BoardWithSlots(1);

        board.ApplyCodex(
            new[]
            {
                ReadFromStart("rollout-a.jsonl", SessionMeta("thread-a", 1),
                    UserMessage(1, "# AGENTS.md instructions for C:\\fake\n(가짜 지시문)", provenance: null),
                    UserMessage(1, "<environment_context>\n(가짜 환경 정보)\n</environment_context>", provenance: null),
                    UserMessage(2, "가짜 첫 메시지", provenance: null)),
            },
            NoIndex);

        Assert.Equal("가짜 첫 메시지", board.Slots[0].DisplayTitle);
    }

    [Theory]
    [InlineData("  가짜 첫 줄\n가짜 다음 줄", "가짜 첫 줄")]
    [InlineData("\r\n  가짜 첫 줄  \r\n가짜 다음 줄", "가짜 첫 줄")]
    [InlineData("가짜 첫 줄\r가짜 다음 줄", "가짜 첫 줄")]
    [InlineData(" \t\r\n", "새 세션")]
    public void Fallback_title_uses_only_the_first_nonblank_line(string message, string expected)
    {
        var board = BoardWithSlots(1);

        board.ApplyCodex(
            new[] { ReadFromStart("rollout-a.jsonl", SessionMeta("thread-a", 1), UserMessage(2, message)) },
            NoIndex);

        Assert.Equal(expected, board.Slots[0].DisplayTitle);
    }

    [Fact]
    public void Multipart_user_message_uses_the_text_with_user_provenance()
    {
        var board = BoardWithSlots(1);
        const string message = """
            {"type":"response_item","payload":{"type":"message","role":"user","content":[
              {"type":"input_text","text":"(가짜 환경 정보)"},
              {"type":"input_image","image_url":"(가짜 이미지)"},
              {"type":"input_text","text":"가짜 첫 메시지\n가짜 다음 줄"}
            ],"internal_chat_message_metadata_passthrough":{"content_item_metadata":[
              {"provenance":{"type":"harness"}},
              {"provenance":{"type":"user"}},
              {"provenance":{"type":"user"}}
            ]}}}
            """;

        board.ApplyCodex(
            new[] { ReadFromStart("rollout-a.jsonl", SessionMeta("thread-a", 1), message) },
            NoIndex);

        Assert.Equal("가짜 첫 메시지", board.Slots[0].DisplayTitle);
    }

    [Fact]
    public void Fallback_title_keeps_at_most_eighty_characters_without_splitting_a_surrogate_pair()
    {
        var board = BoardWithSlots(2);
        string prefix = new string('가', 79);

        board.ApplyCodex(
            new[]
            {
                ReadFromStart("rollout-a.jsonl", SessionMeta("thread-a", 2), UserMessage(2, prefix + "나다라마")),
                ReadFromStart("rollout-b.jsonl", SessionMeta("thread-b", 1), UserMessage(1, prefix + "😀가짜 끝")),
            },
            NoIndex);

        Assert.Equal(new[] { prefix, prefix + "나" }, Titles(board));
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
                ReadFromStart("rollout-finished.jsonl", SessionMeta("thread-finished", 2), TaskStarted(2), TaskComplete(10)),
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

        Assert.Equal(new[] { "ChatGPT에서 넘김", "예전 앱", "VS Code", "터미널" }, Titles(board));
    }

    [Fact]
    public void When_slots_are_full_a_working_thread_replaces_the_least_recent_idle_session_but_not_a_done_one()
    {
        var board = BoardWithSlots(2);
        board.ApplyCodex(
            new[]
            {
                ReadFromStart("rollout-done.jsonl", SessionMeta("thread-done", 1), TaskStarted(2)),
                ReadFromStart("rollout-idle.jsonl", SessionMeta("thread-idle", 2), TaskStarted(10), TaskComplete(11)),
            },
            new[] { IndexLine("thread-done", "완료 스레드", 1), IndexLine("thread-idle", "대기 스레드", 2) });
        Assert.Equal(new[] { "완료 스레드", "대기 스레드" }, Titles(board));

        // 완료 스레드는 대기 스레드보다 활동이 오래됐지만 밀려나지 않는다.
        board.ApplyCodex(new[] { ReadAppended("rollout-done.jsonl", TaskComplete(3)) }, NoIndex);
        board.ApplyCodex(
            new[] { ReadFromStart("rollout-new.jsonl", SessionMeta("thread-new", 20), TaskStarted(20)) },
            new[] { IndexLine("thread-new", "새 스레드", 20) });

        Assert.Equal(new[] { "완료 스레드", "새 스레드" }, Titles(board));
        Assert.Equal(new[] { SessionState.Done, SessionState.Working }, States(board));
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
        board.ApplyClaude(new ClaudeRecordBatch
        {
            ChangedMetadataFiles = new[]
            {
                ClaudeFiles.Metadata("local_recent", "Claude 최근", lastActivityMinute: 30),
                ClaudeFiles.Metadata("local_old", "Claude 오래됨", lastActivityMinute: 5),
            },
        });
        board.ApplyCodex(
            new[] { ReadFromStart("rollout-a.jsonl", SessionMeta("thread-a", 10), TaskStarted(10), TaskComplete(20)) },
            new[] { IndexLine("thread-a", "Codex 중간", 10) });

        board.SetSlotCount(3);

        // 에이전트별로 나누지 않고 시작한 순서로 섞어서 놓는다.
        Assert.Equal(new[] { "Claude 오래됨", "Codex 중간", "Claude 최근" }, Titles(board));
        Assert.Equal(
            new[] { AgentKind.Claude, AgentKind.Codex, AgentKind.Claude },
            board.Slots.Select(slot => slot.Agent));
    }

    [Fact]
    public void Archived_or_deleted_thread_leaves_its_slot_and_later_threads_move_forward()
    {
        var board = BoardWithSlots(2);
        board.ApplyCodex(
            new[]
            {
                ReadFromStart("rollout-a.jsonl", SessionMeta("thread-a", 1), TaskStarted(2), TaskComplete(3)),
                ReadFromStart("rollout-b.jsonl", SessionMeta("thread-b", 2)),
            },
            new[] { IndexLine("thread-a", "보관할 스레드", 1), IndexLine("thread-b", "남는 스레드", 2) });
        Assert.Equal(new[] { "보관할 스레드", "남는 스레드" }, Titles(board));

        // 보관하면 rollout 파일이 archived_sessions 폴더로 옮겨지고, 삭제하면 사라진다. 수집기는 둘 다 사라진 파일로 알린다.
        board.ApplyCodex(Array.Empty<CodexRolloutLines>(), NoIndex, removedFiles: new[] { "rollout-a.jsonl" });

        Assert.Equal(new[] { "남는 스레드", null }, Titles(board));
    }

    [Fact]
    public void Archived_thread_comes_back_when_its_rollout_file_reappears()
    {
        var board = BoardWithSlots(1);
        board.ApplyCodex(
            new[] { ReadFromStart("rollout-a.jsonl", SessionMeta("thread-a", 1)) },
            new[] { IndexLine("thread-a", "스레드", 1) });
        board.ApplyCodex(Array.Empty<CodexRolloutLines>(), NoIndex, removedFiles: new[] { "rollout-a.jsonl" });
        Assert.Equal(new string?[] { null }, Titles(board));

        // 보관을 풀면 파일이 sessions 폴더로 돌아오고, 수집기는 처음부터 다시 읽는다.
        board.ApplyCodex(new[] { ReadFromStart("rollout-a.jsonl", SessionMeta("thread-a", 1)) }, NoIndex);

        Assert.Equal(new[] { "스레드" }, Titles(board));
    }
}
