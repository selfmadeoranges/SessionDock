using static SessionDock.Core.Tests.ClaudeFiles;

namespace SessionDock.Core.Tests;

public class SessionBoardClaudeTests
{
    private static readonly string[] None = Array.Empty<string>();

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

        board.ApplyClaude(None, new[]
        {
            Metadata("local_old", "오래된 세션", lastActivityMinute: 1),
            Metadata("local_newest", "가장 최근 세션", lastActivityMinute: 30),
            Metadata("local_middle", "중간 세션", lastActivityMinute: 10),
        }, None);

        Assert.Equal(new[] { "가장 최근 세션", "중간 세션" }, Titles(board));
    }

    [Fact]
    public void Archived_sessions_are_not_used_to_fill_slots()
    {
        var board = BoardWithSlots(2);

        board.ApplyClaude(None, new[]
        {
            Metadata("local_archived", "보관한 세션", lastActivityMinute: 30, isArchived: true),
            Metadata("local_open", "열린 세션", lastActivityMinute: 10),
        }, None);

        Assert.Equal(new[] { "열린 세션", null }, Titles(board));
    }

    [Fact]
    public void Busy_session_is_working_and_idle_or_stopped_session_is_idle()
    {
        var board = BoardWithSlots(3);

        board.ApplyClaude(
            new[]
            {
                Process("cli-busy", "local_busy", status: "busy"),
                Process("cli-idle", "local_idle", status: "idle"),
            },
            new[]
            {
                Metadata("local_busy", "도는 세션", lastActivityMinute: 30),
                Metadata("local_idle", "쉬는 세션", lastActivityMinute: 20),
                Metadata("local_stopped", "꺼진 세션", lastActivityMinute: 10),
            },
            None);

        Assert.Equal(
            new[] { SessionState.Working, SessionState.Idle, SessionState.Idle },
            board.Slots.Select(slot => slot.State));
    }

    [Fact]
    public void Session_without_title_shows_new_session()
    {
        var board = BoardWithSlots(1);

        board.ApplyClaude(None, new[] { Metadata("local_new", title: null, lastActivityMinute: 1) }, None);

        SlotView slot = board.Slots[0];
        Assert.False(slot.HasTitle);
        Assert.Equal("새 세션", slot.DisplayTitle);
        Assert.Equal(AgentKind.Claude, slot.Agent);
    }

    [Fact]
    public void Project_is_the_original_folder_even_for_worktree_sessions()
    {
        var board = BoardWithSlots(1);

        board.ApplyClaude(None, new[]
        {
            Metadata("local_wt", "worktree 세션", lastActivityMinute: 1,
                originCwd: @"C:\git\SampleApp",
                cwd: @"C:\git\SampleApp\.claude\worktrees\nervous-elion-7464ff"),
        }, None);

        Assert.Equal("SampleApp", board.Slots[0].ProjectName);
    }

    [Fact]
    public void Terminal_session_uses_its_process_name_and_folder()
    {
        var board = BoardWithSlots(1);

        board.ApplyClaude(
            new[] { Process("cli-term", hostSessionId: null, status: "busy", cwd: @"D:\work\CodecQualityTest", name: "코덱 품질 측정") },
            None,
            None);

        SlotView slot = board.Slots[0];
        Assert.Equal("코덱 품질 측정", slot.DisplayTitle);
        Assert.Equal("CodecQualityTest", slot.ProjectName);
        Assert.Equal(SessionState.Working, slot.State);
    }

    [Fact]
    public void One_off_runs_do_not_get_a_slot()
    {
        var board = BoardWithSlots(2);

        board.ApplyClaude(
            new[] { Process("cli-print", hostSessionId: null, status: "busy", kind: "print", name: "일회성 실행") },
            None,
            None);

        Assert.All(board.Slots, slot => Assert.True(slot.IsEmpty));
    }

    [Fact]
    public void Side_session_gets_its_own_slot_next_to_its_parent()
    {
        var board = BoardWithSlots(2);

        board.ApplyClaude(None, new[]
        {
            Metadata("local_parent", "부모 세션", lastActivityMinute: 10),
            Metadata("local_side", "하위 세션", lastActivityMinute: 20, spawnedFromSessionId: "local_parent"),
        }, None);

        Assert.Equal(new[] { "하위 세션", "부모 세션" }, Titles(board));
    }

    [Fact]
    public void New_session_takes_the_first_empty_slot_and_others_keep_theirs()
    {
        var board = BoardWithSlots(3);
        board.ApplyClaude(None, new[] { Metadata("local_a", "A", lastActivityMinute: 10) }, None);

        board.ApplyClaude(
            new[] { Process("cli-b", "local_b", status: "busy", updatedMinute: 40) },
            new[] { Metadata("local_b", "B", lastActivityMinute: 40) },
            None);

        Assert.Equal(new[] { "A", "B", null }, Titles(board));
    }

    [Fact]
    public void When_slots_are_full_a_new_session_replaces_the_least_recent_idle_session()
    {
        var board = BoardWithSlots(3);
        board.ApplyClaude(
            new[] { Process("cli-working", "local_working", status: "busy", updatedMinute: 5) },
            new[]
            {
                Metadata("local_working", "작업중 세션", lastActivityMinute: 5),
                Metadata("local_recent", "최근 대기", lastActivityMinute: 20),
                Metadata("local_oldest", "오래된 대기", lastActivityMinute: 1),
            },
            None);
        Assert.Equal(new[] { "최근 대기", "작업중 세션", "오래된 대기" }, Titles(board));

        board.ApplyClaude(
            new[]
            {
                Process("cli-working", "local_working", status: "busy", updatedMinute: 5),
                Process("cli-new", "local_new", status: "busy", updatedMinute: 50),
            },
            new[] { Metadata("local_new", "새로 띄운 세션", lastActivityMinute: 50) },
            None);

        Assert.Equal(new[] { "최근 대기", "작업중 세션", "새로 띄운 세션" }, Titles(board));
    }

    [Fact]
    public void Session_outside_the_slots_gets_a_slot_when_it_starts_working()
    {
        var board = BoardWithSlots(1);
        board.ApplyClaude(None, new[]
        {
            Metadata("local_shown", "보이는 세션", lastActivityMinute: 20),
            Metadata("local_hidden", "칸 밖 세션", lastActivityMinute: 10),
        }, None);
        Assert.Equal(new[] { "보이는 세션" }, Titles(board));

        board.ApplyClaude(new[] { Process("cli-hidden", "local_hidden", status: "busy", updatedMinute: 60) }, None, None);

        Assert.Equal(new[] { "칸 밖 세션" }, Titles(board));
        Assert.Equal(SessionState.Working, board.Slots[0].State);
    }

    [Fact]
    public void Session_whose_process_ends_stays_in_its_slot_as_idle()
    {
        var board = BoardWithSlots(1);
        board.ApplyClaude(
            new[] { Process("cli-a", "local_a", status: "busy") },
            new[] { Metadata("local_a", "A", lastActivityMinute: 10) },
            None);

        board.ApplyClaude(None, None, None);

        Assert.Equal(new[] { "A" }, Titles(board));
        Assert.Equal(SessionState.Idle, board.Slots[0].State);
    }

    [Fact]
    public void Deleted_session_leaves_its_slot_to_the_next_recent_session()
    {
        var board = BoardWithSlots(1);
        board.ApplyClaude(None, new[]
        {
            Metadata("local_deleted", "지울 세션", lastActivityMinute: 20),
            Metadata("local_next", "다음 세션", lastActivityMinute: 10),
        }, None);

        board.ApplyClaude(None, None, new[] { "local_deleted" });

        Assert.Equal(new[] { "다음 세션" }, Titles(board));
    }

    [Fact]
    public void Added_slots_are_filled_and_sessions_in_removed_slots_leave()
    {
        var board = BoardWithSlots(1);
        board.ApplyClaude(None, new[]
        {
            Metadata("local_a", "A", lastActivityMinute: 30),
            Metadata("local_b", "B", lastActivityMinute: 20),
            Metadata("local_c", "C", lastActivityMinute: 10),
        }, None);

        board.SetSlotCount(3);
        Assert.Equal(new[] { "A", "B", "C" }, Titles(board));

        board.SetSlotCount(2);
        Assert.Equal(new[] { "A", "B" }, Titles(board));
    }

    [Fact]
    public void Broken_file_is_skipped_and_the_rest_still_work()
    {
        var board = BoardWithSlots(2);

        board.ApplyClaude(
            new[] { "{ 깨진 파일", Process("cli-a", "local_a", status: "busy") },
            new[] { "not json", Metadata("local_a", "A", lastActivityMinute: 10) },
            None);

        Assert.Equal(new[] { "A", null }, Titles(board));
        Assert.Equal(SessionState.Working, board.Slots[0].State);
    }
}
