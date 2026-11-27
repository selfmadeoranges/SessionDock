using System.Text;
using Microsoft.Data.Sqlite;
using SessionDock.Plugin;
using static SessionDock.Core.Tests.CodexFiles;

namespace SessionDock.Core.Tests;

public class SessionBoardCodexTitleCacheTests
{
    [Fact]
    public void App_display_title_replaces_a_stale_index_title_and_first_message()
    {
        using var home = new CodexHome();
        home.WriteSession("thread-a", 1);
        home.AppendIndex("thread-a", "예전 이름");
        home.SetTitle("thread-a", "앱 표시 이름");
        home.SetTitle("thread-a", "원격 세션 이름", hostId: "remote");
        var collector = new CodexCollector(home.Path);
        var board = BoardWithSlots(1);

        Refresh(board, collector);

        Assert.Equal("앱 표시 이름", board.Slots[0].DisplayTitle);
        Assert.Equal("codex://threads/thread-a", board.Press(1));
    }

    [Fact]
    public void Running_collector_follows_app_renames_without_new_rollout_or_index_lines()
    {
        using var home = new CodexHome();
        home.WriteSession("thread-a", 1);
        home.SetTitle("thread-a", "처음 앱 이름");
        var collector = new CodexCollector(home.Path);
        var board = BoardWithSlots(1);
        Refresh(board, collector);

        home.SetTitle("thread-a", "바뀐 앱 이름");
        Refresh(board, collector);
        Refresh(board, collector);

        Assert.Equal("바뀐 앱 이름", board.Slots[0].DisplayTitle);
        Assert.Equal(SessionState.Idle, board.Slots[0].State);
    }

    [Fact]
    public void New_session_gets_its_app_title_when_the_cache_appears_later()
    {
        using var home = new CodexHome(createCache: false);
        var collector = new CodexCollector(home.Path);
        var board = BoardWithSlots(1);
        Refresh(board, collector);

        home.WriteSession("thread-new", 2);
        Refresh(board, collector);
        Assert.Equal("가짜 첫 메시지", board.Slots[0].DisplayTitle);

        home.CreateCache();
        home.SetTitle("thread-new", "새 세션의 앱 이름");
        Refresh(board, collector);

        Assert.Equal("새 세션의 앱 이름", board.Slots[0].DisplayTitle);

        var restartedBoard = BoardWithSlots(1);
        Refresh(restartedBoard, new CodexCollector(home.Path));
        Assert.Equal("새 세션의 앱 이름", restartedBoard.Slots[0].DisplayTitle);
    }

    [Fact]
    public void Fresh_index_rename_is_not_replaced_by_an_unchanged_cache()
    {
        using var home = new CodexHome();
        home.WriteSession("thread-a", 1);
        home.SetTitle("thread-a", "이전 앱 이름");
        var collector = new CodexCollector(home.Path);
        var board = BoardWithSlots(1);
        Refresh(board, collector);

        home.AppendIndex("thread-a", "방금 바꾼 이름");
        Refresh(board, collector);
        Refresh(board, collector);

        Assert.Equal("방금 바꾼 이름", board.Slots[0].DisplayTitle);
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public void Missing_or_incompatible_cache_keeps_index_titles_and_rollout_states(bool incompatible)
    {
        using var home = new CodexHome(createCache: false);
        home.WriteSession("thread-a", 1);
        home.AppendIndex("thread-a", "색인 이름");
        if (incompatible)
        {
            home.CreateCache(compatible: false);
        }

        var collector = new CodexCollector(home.Path);
        var board = BoardWithSlots(1);
        Refresh(board, collector);

        Assert.Equal("색인 이름", board.Slots[0].DisplayTitle);
        Assert.Equal(SessionState.Idle, board.Slots[0].State);

        home.AppendRollout("thread-a", TaskStarted(2));
        Refresh(board, collector);

        Assert.Equal("색인 이름", board.Slots[0].DisplayTitle);
        Assert.Equal(SessionState.Working, board.Slots[0].State);
    }

    [Fact]
    public void Blank_cache_titles_do_not_replace_the_index_title()
    {
        using var home = new CodexHome();
        home.WriteSession("thread-a", 1);
        home.AppendIndex("thread-a", "색인 이름");
        home.SetTitle("thread-a", "  ");
        var board = BoardWithSlots(1);

        Refresh(board, new CodexCollector(home.Path));

        Assert.Equal("색인 이름", board.Slots[0].DisplayTitle);
    }

    private static SessionBoard BoardWithSlots(int count)
    {
        var board = new SessionBoard();
        board.SetSlotCount(count);
        return board;
    }

    private static void Refresh(SessionBoard board, CodexCollector collector)
    {
        CodexChanges changes = collector.Collect();
        board.ApplyCodex(changes.Rollouts, changes.IndexLines, changes.RemovedFiles);
    }

    private sealed class CodexHome : IDisposable
    {
        public string Path { get; } = System.IO.Path.Combine(
            System.IO.Path.GetTempPath(), "SessionDock-title-tests", Guid.NewGuid().ToString("N"));

        private SqliteConnection? _writer;

        public CodexHome(bool createCache = true)
        {
            Directory.CreateDirectory(System.IO.Path.Combine(Path, "sessions"));
            if (createCache)
            {
                CreateCache();
            }
        }

        public void CreateCache(bool compatible = true)
        {
            string folder = System.IO.Path.Combine(Path, "sqlite");
            Directory.CreateDirectory(folder);
            _writer = new SqliteConnection(new SqliteConnectionStringBuilder
            {
                DataSource = System.IO.Path.Combine(folder, "codex.db"),
                Pooling = false,
            }.ToString());
            _writer.Open();
            using var command = _writer.CreateCommand();
            // 앱처럼 WAL에 커밋된 제목을 읽어야 한다. 대화 테이블은 만들지 않는다.
            command.CommandText = compatible
                ? "PRAGMA journal_mode=WAL; CREATE TABLE local_thread_catalog (host_id TEXT, thread_id TEXT, display_title TEXT, PRIMARY KEY(host_id, thread_id));"
                : "CREATE TABLE changed_schema (id TEXT);";
            command.ExecuteNonQuery();
        }

        public void SetTitle(string threadId, string title, string hostId = "local")
        {
            using var command = _writer!.CreateCommand();
            command.CommandText = "INSERT OR REPLACE INTO local_thread_catalog (host_id, thread_id, display_title) VALUES ($host, $id, $title)";
            command.Parameters.AddWithValue("$host", hostId);
            command.Parameters.AddWithValue("$id", threadId);
            command.Parameters.AddWithValue("$title", title);
            command.ExecuteNonQuery();
        }

        public void WriteSession(string threadId, int minute)
        {
            AppendRollout(threadId, SessionMeta(threadId, minute), UserMessage(minute, "가짜 첫 메시지"));
        }

        public void AppendRollout(string threadId, params string[] lines)
        {
            string file = System.IO.Path.Combine(Path, "sessions", $"rollout-{threadId}.jsonl");
            File.AppendAllText(file, string.Join('\n', lines) + "\n", new UTF8Encoding(false));
        }

        public void AppendIndex(string threadId, string title)
        {
            File.AppendAllText(System.IO.Path.Combine(Path, "session_index.jsonl"),
                IndexLine(threadId, title, 1) + "\n", new UTF8Encoding(false));
        }

        public void Dispose()
        {
            _writer?.Dispose();
            Directory.Delete(Path, recursive: true);
        }
    }
}
