using static SessionDock.Core.Tests.BoardHelper;
using static SessionDock.Core.Tests.ClaudeFiles;

namespace SessionDock.Core.Tests;

public class SessionBoardClaudeTests
{
    [Fact]
    public void Slots_without_sessions_are_empty_and_numbered_from_one()
    {
        var board = BoardWithSlots(3);

        Assert.All(board.Slots, slot => Assert.True(slot.IsEmpty));
        Assert.Equal(new[] { 1, 2, 3 }, board.Slots.Select(slot => slot.SlotNumber));
    }

    [Fact]
    public void At_start_slots_are_filled_with_the_most_recently_active_sessions()
    {
        var board = BoardWithSlots(2);

        Apply(board, metadata: new[]
        {
            Metadata("local_old", "오래된 세션", lastActivityMinute: 1),
            Metadata("local_newest", "가장 최근 세션", lastActivityMinute: 30),
            Metadata("local_middle", "중간 세션", lastActivityMinute: 10),
        });

        // 칸에 들어갈 세션은 최근 활동 순으로 고르고, 보여주는 순서는 시작한 순서다.
        Assert.Equal(new[] { "중간 세션", "가장 최근 세션" }, Titles(board));
    }

    [Fact]
    public void Slots_show_sessions_in_the_order_they_started()
    {
        var board = BoardWithSlots(3);

        Apply(board, metadata: new[]
        {
            Metadata("local_a", "먼저 시작", lastActivityMinute: 10, createdMinute: 1),
            Metadata("local_b", "나중 시작", lastActivityMinute: 30, createdMinute: 20),
            Metadata("local_c", "중간 시작", lastActivityMinute: 5, createdMinute: 3),
        });

        Assert.Equal(new[] { "먼저 시작", "중간 시작", "나중 시작" }, Titles(board));
    }

    [Fact]
    public void Terminal_session_is_ordered_by_its_process_start()
    {
        var board = BoardWithSlots(3);

        Apply(board,
            processes: new[] { Process("cli-term", hostSessionId: null, name: "터미널", startedMinute: 5) },
            metadata: new[]
            {
                Metadata("local_early", "앱 먼저", lastActivityMinute: 10, createdMinute: 2),
                Metadata("local_late", "앱 나중", lastActivityMinute: 10, createdMinute: 8),
            });

        Assert.Equal(new[] { "앱 먼저", "터미널", "앱 나중" }, Titles(board));
    }

    [Fact]
    public void Archived_sessions_are_not_used_to_fill_slots()
    {
        var board = BoardWithSlots(2);

        Apply(board, metadata: new[]
        {
            Metadata("local_archived", "보관한 세션", lastActivityMinute: 30, isArchived: true),
            Metadata("local_open", "열린 세션", lastActivityMinute: 10),
        });

        Assert.Equal(new[] { "열린 세션", null }, Titles(board));
    }

    [Fact]
    public void Busy_session_is_working_and_idle_or_stopped_session_is_idle()
    {
        var board = BoardWithSlots(3);

        Apply(board,
            processes: new[]
            {
                Process("cli-busy", "local_busy", status: "busy"),
                Process("cli-idle", "local_idle", status: "idle"),
            },
            metadata: new[]
            {
                Metadata("local_busy", "도는 세션", lastActivityMinute: 30),
                Metadata("local_idle", "쉬는 세션", lastActivityMinute: 20),
                Metadata("local_stopped", "꺼진 세션", lastActivityMinute: 10),
            });

        Assert.Equal(new[] { SessionState.Idle, SessionState.Idle, SessionState.Working }, States(board));
    }

    [Fact]
    public void Session_without_title_shows_new_session()
    {
        var board = BoardWithSlots(1);

        Apply(board, metadata: new[] { Metadata("local_new", title: null, lastActivityMinute: 1) });

        SlotView slot = board.Slots[0];
        Assert.False(slot.HasTitle);
        Assert.Equal("새 세션", slot.DisplayTitle);
        Assert.Equal(AgentKind.Claude, slot.Agent);
    }

    [Fact]
    public void Project_is_the_original_folder_even_for_worktree_sessions()
    {
        var board = BoardWithSlots(1);

        Apply(board, metadata: new[]
        {
            Metadata("local_wt", "worktree 세션", lastActivityMinute: 1,
                originCwd: @"C:\git\SampleApp",
                cwd: @"C:\git\SampleApp\.claude\worktrees\nervous-elion-7464ff"),
        });

        Assert.Equal("SampleApp", board.Slots[0].ProjectName);
    }

    [Fact]
    public void Terminal_session_uses_its_process_name_and_folder()
    {
        var board = BoardWithSlots(1);

        Apply(board, processes: new[]
        {
            Process("cli-term", hostSessionId: null, status: "busy", cwd: @"D:\work\CodecQualityTest", name: "코덱 품질 측정"),
        });

        SlotView slot = board.Slots[0];
        Assert.Equal("코덱 품질 측정", slot.DisplayTitle);
        Assert.Equal("CodecQualityTest", slot.ProjectName);
        Assert.Equal(SessionState.Working, slot.State);
    }

    [Fact]
    public void One_off_runs_do_not_get_a_slot()
    {
        var board = BoardWithSlots(2);

        Apply(board, processes: new[]
        {
            Process("cli-print", hostSessionId: null, status: "busy", kind: "print", name: "일회성 실행"),
        });

        Assert.All(board.Slots, slot => Assert.True(slot.IsEmpty));
    }

    [Fact]
    public void Side_session_gets_its_own_slot_next_to_its_parent()
    {
        var board = BoardWithSlots(2);

        Apply(board, metadata: new[]
        {
            Metadata("local_parent", "부모 세션", lastActivityMinute: 10),
            Metadata("local_side", "하위 세션", lastActivityMinute: 20, spawnedFromSessionId: "local_parent"),
        });

        Assert.Equal(new[] { "부모 세션", "하위 세션" }, Titles(board));
    }

    [Fact]
    public void New_session_is_added_after_the_sessions_that_started_earlier()
    {
        var board = BoardWithSlots(3);
        Apply(board, metadata: new[] { Metadata("local_a", "A", lastActivityMinute: 10) });

        Apply(board,
            processes: new[] { Process("cli-b", "local_b", status: "busy", updatedMinute: 40) },
            metadata: new[] { Metadata("local_b", "B", lastActivityMinute: 40) });

        Assert.Equal(new[] { "A", "B", null }, Titles(board));
    }

    [Fact]
    public void When_slots_are_full_a_new_session_replaces_the_least_recent_idle_session()
    {
        var board = BoardWithSlots(3);
        Apply(board,
            processes: new[] { Process("cli-working", "local_working", status: "busy", updatedMinute: 5) },
            metadata: new[]
            {
                Metadata("local_working", "작업중 세션", lastActivityMinute: 5),
                Metadata("local_recent", "최근 대기", lastActivityMinute: 20),
                Metadata("local_oldest", "오래된 대기", lastActivityMinute: 1),
            });
        Assert.Equal(new[] { "오래된 대기", "작업중 세션", "최근 대기" }, Titles(board));

        Apply(board,
            processes: new[]
            {
                Process("cli-working", "local_working", status: "busy", updatedMinute: 5),
                Process("cli-new", "local_new", status: "busy", updatedMinute: 50),
            },
            metadata: new[] { Metadata("local_new", "새로 띄운 세션", lastActivityMinute: 50) });

        Assert.Equal(new[] { "작업중 세션", "최근 대기", "새로 띄운 세션" }, Titles(board));
    }

    [Fact]
    public void Session_outside_the_slots_gets_a_slot_when_it_starts_working()
    {
        var board = BoardWithSlots(1);
        Apply(board, metadata: new[]
        {
            Metadata("local_shown", "보이는 세션", lastActivityMinute: 20),
            Metadata("local_hidden", "칸 밖 세션", lastActivityMinute: 10),
        });
        Assert.Equal(new[] { "보이는 세션" }, Titles(board));

        Apply(board, processes: new[] { Process("cli-hidden", "local_hidden", status: "busy", updatedMinute: 60) });

        Assert.Equal(new[] { "칸 밖 세션" }, Titles(board));
        Assert.Equal(SessionState.Working, board.Slots[0].State);
    }

    [Fact]
    public void Session_whose_process_ends_stays_in_its_slot_as_idle()
    {
        var board = BoardWithSlots(1);
        Apply(board,
            processes: new[] { Process("cli-a", "local_a", status: "busy") },
            metadata: new[] { Metadata("local_a", "A", lastActivityMinute: 10) });

        Apply(board);

        Assert.Equal(new[] { "A" }, Titles(board));
        Assert.Equal(SessionState.Idle, board.Slots[0].State);
    }

    [Fact]
    public void Deleted_session_leaves_its_slot_to_the_next_recent_session()
    {
        var board = BoardWithSlots(1);
        Apply(board, metadata: new[]
        {
            Metadata("local_deleted", "지울 세션", lastActivityMinute: 20),
            Metadata("local_next", "다음 세션", lastActivityMinute: 10),
        });

        Apply(board, removed: new[] { "local_deleted" });

        Assert.Equal(new[] { "다음 세션" }, Titles(board));
    }

    [Fact]
    public void Sessions_after_a_deleted_one_move_forward()
    {
        var board = BoardWithSlots(3);
        Apply(board, metadata: new[]
        {
            Metadata("local_a", "A", lastActivityMinute: 10, createdMinute: 1),
            Metadata("local_b", "B", lastActivityMinute: 10, createdMinute: 2),
            Metadata("local_c", "C", lastActivityMinute: 10, createdMinute: 3),
        });

        Apply(board, removed: new[] { "local_b" });

        Assert.Equal(new[] { "A", "C", null }, Titles(board));
    }

    [Fact]
    public void Archived_session_leaves_its_slot_right_away_even_when_done()
    {
        var board = BoardWithSlots(2);
        Apply(board,
            processes: new[] { Process("cli-a", "local_a", status: "busy") },
            metadata: new[]
            {
                Metadata("local_a", "보관할 세션", lastActivityMinute: 30, createdMinute: 1),
                Metadata("local_b", "남는 세션", lastActivityMinute: 20, createdMinute: 2),
                Metadata("local_c", "칸 밖 세션", lastActivityMinute: 10, createdMinute: 3),
            });
        Apply(board,
            processes: new[] { Process("cli-a", "local_a") },
            hooks: new[] { Hook("cli-a", "Stop", timeSecond: 1) });
        Assert.Equal(new[] { SessionState.Done, SessionState.Idle }, States(board));

        Apply(board,
            processes: new[] { Process("cli-a", "local_a") },
            metadata: new[] { Metadata("local_a", "보관할 세션", lastActivityMinute: 30, createdMinute: 1, isArchived: true) });

        // 밀려날 때까지 기다리지 않고 바로 빠지며, 빈 칸은 보관하지 않은 다음 최근 세션이 채운다.
        Assert.Equal(new[] { "남는 세션", "칸 밖 세션" }, Titles(board));
    }

    [Fact]
    public void Added_slots_are_filled_and_the_least_recent_sessions_leave_when_slots_shrink()
    {
        var board = BoardWithSlots(1);
        Apply(board, metadata: new[]
        {
            Metadata("local_a", "A", lastActivityMinute: 30),
            Metadata("local_b", "B", lastActivityMinute: 20),
            Metadata("local_c", "C", lastActivityMinute: 10),
        });

        board.SetSlotCount(3);
        Assert.Equal(new[] { "C", "B", "A" }, Titles(board));

        board.SetSlotCount(2);
        Assert.Equal(new[] { "B", "A" }, Titles(board));
    }

    [Fact]
    public void Broken_file_is_skipped_and_the_rest_still_work()
    {
        var board = BoardWithSlots(2);

        Apply(board,
            processes: new[] { "{ 깨진 파일", Process("cli-a", "local_a", status: "busy") },
            metadata: new[] { "not json", Metadata("local_a", "A", lastActivityMinute: 10) },
            hooks: new[] { "깨진 줄" });

        Assert.Equal(new[] { "A", null }, Titles(board));
        Assert.Equal(SessionState.Working, board.Slots[0].State);
    }
}
