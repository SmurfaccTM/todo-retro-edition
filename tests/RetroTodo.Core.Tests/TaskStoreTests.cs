using RetroTodo.Core;

namespace RetroTodo.Core.Tests;

public sealed class TaskStoreTests : IDisposable
{
    private readonly string _dir = Path.Combine(Path.GetTempPath(), "retrotodo-" + Guid.NewGuid().ToString("N"));
    private TaskStore _store;

    public TaskStoreTests() => _store = new TaskStore(DbPath);

    private string DbPath => Path.Combine(_dir, "tasks.db");

    private void Reopen()
    {
        _store.Dispose();
        _store = new TaskStore(DbPath);
    }

    public void Dispose()
    {
        _store.Dispose();
        Directory.Delete(_dir, true);
    }

    [Fact]
    public void Tasks_survive_reopening_in_the_order_added()
    {
        _store.Add("  Čaj & šećer ☕ ");
        _store.Add("'; DROP TABLE tasks; --");
        Reopen();
        Assert.Equal(["Čaj & šećer ☕", "'; DROP TABLE tasks; --"], _store.GetTasks().Select(t => t.Title));
    }

    [Fact]
    public void Every_edited_field_is_saved()
    {
        var task = _store.Add("Dentist");
        var done = new DateTimeOffset(2026, 12, 26, 9, 30, 0, TimeSpan.FromHours(1));
        task.Title = "Call dentist";
        task.Notes = "line 1\nline 2";
        task.Due = new DateOnly(2027, 1, 5);
        task.CompletedAt = done;
        _store.Update(task);
        Reopen();

        var saved = Assert.Single(_store.GetTasks());
        Assert.Equal("Call dentist", saved.Title);
        Assert.Equal("line 1\nline 2", saved.Notes);
        Assert.Equal(new DateOnly(2027, 1, 5), saved.Due);
        Assert.Equal(done, saved.CompletedAt);

        saved.Due = null;
        saved.CompletedAt = null;
        _store.Update(saved);
        saved = Assert.Single(_store.GetTasks());
        Assert.Null(saved.Due);
        Assert.False(saved.IsCompleted);
    }

    [Fact]
    public void Deleted_task_can_be_restored_to_its_old_place()
    {
        _store.Add("one");
        var two = _store.Add("two");
        _store.Add("three");
        _store.Delete(two.Id);
        Assert.Equal(["one", "three"], _store.GetTasks().Select(t => t.Title));
        _store.Restore(two.Id);
        Assert.Equal(["one", "two", "three"], _store.GetTasks().Select(t => t.Title));
    }

    [Fact]
    public void Finished_deletes_cannot_be_restored()
    {
        _store.Add("keep");
        var gone = _store.Add("gone");
        _store.Delete(gone.Id);
        _store.FinishAllDeletes();
        _store.Restore(gone.Id);
        Assert.Equal("keep", Assert.Single(_store.GetTasks()).Title);
    }

    [Fact]
    public void Blank_titles_are_rejected() => Assert.ThrowsAny<ArgumentException>(() => _store.Add("   "));

    [Fact]
    public void Tasks_from_the_first_version_are_kept()
    {
        var path = Path.Combine(_dir, "old.db");
        using (var db = new Microsoft.Data.Sqlite.SqliteConnection($"Data Source={path};Pooling=False"))
        {
            db.Open();
            using var cmd = db.CreateCommand();
            cmd.CommandText = """
                CREATE TABLE tasks (id TEXT PRIMARY KEY, title TEXT NOT NULL, notes TEXT NOT NULL DEFAULT '', due TEXT,
                    completed_at TEXT, sort_order REAL NOT NULL, deleted INTEGER NOT NULL DEFAULT 0);
                CREATE TABLE settings (key TEXT PRIMARY KEY, value TEXT NOT NULL);
                INSERT INTO tasks (id, title, sort_order, completed_at) VALUES ('a', 'old task', 1, '2026-12-26T12:00:00.0000000+01:00');
                PRAGMA user_version = 1;
                """;
            cmd.ExecuteNonQuery();
        }
        using var store = new TaskStore(path);
        Assert.Equal("old task", Assert.Single(store.GetTasks()).Title);
        Assert.Null(Assert.Single(store.GetSyncRows()).RemoteId);
        Assert.Equal([new DateOnly(2026, 12, 26)], store.GetDoneDays());
    }

    [Fact]
    public void Settings_are_overwritten_and_kept()
    {
        Assert.Null(_store.GetSetting("width"));
        _store.SetSetting("width", "300");
        _store.SetSetting("width", "320");
        Reopen();
        Assert.Equal("320", _store.GetSetting("width"));
    }

    private string[] Tree(string list = TaskList.Default) =>
        TaskOrder.Arrange(_store.GetTasks().Where(t => t.ListId == list && !t.IsCompleted))
            .Select(t => (t.ParentId is null ? "" : "-") + t.Title).ToArray();

    [Fact]
    public void Reminders_are_given_once_and_only_for_open_tasks()
    {
        var now = DateTimeOffset.Now;
        var (a, b, c, d) = (_store.Add("a"), _store.Add("b"), _store.Add("done"), _store.Add("deleted"));
        foreach (var t in new[] { a, c, d }) _store.SetReminder(t.Id, now.AddMinutes(-1));
        _store.SetReminder(b.Id, now.AddMinutes(10));
        c.CompletedAt = now;
        _store.Update(c);
        _store.Delete(d.Id);
        Reopen();
        Assert.Equal(["a"], _store.TakeDueReminders(now).Select(t => t.Title));
        Assert.Empty(_store.TakeDueReminders(now));
        _store.SetReminder(a.Id, now.AddMinutes(5)); // snoozed
        Assert.Equal(["a", "b"], _store.TakeDueReminders(now.AddMinutes(11)).Select(t => t.Title));
        _store.SetReminder(a.Id, null);
        Assert.Null(_store.GetTasks().Single(t => t.Title == "a").RemindAt);
    }

    [Fact]
    public void Tasks_can_be_moved_and_nested()
    {
        var (a, b, c, d) = (_store.Add("a"), _store.Add("b"), _store.Add("c"), _store.Add("d"));
        _store.Move(c.Id, a.Id, null);
        _store.Move(d.Id, a.Id, c.Id);
        Assert.Equal(["a", "-c", "-d", "b"], Tree());
        _store.Move(a.Id, null, b.Id);
        Assert.Equal(["b", "a", "-c", "-d"], Tree());
        _store.Move(d.Id, null, null);
        Reopen();
        Assert.Equal(["d", "b", "a", "-c"], Tree());
    }

    [Fact]
    public void Moving_to_another_list_takes_subtasks_along()
    {
        var (a, b, c) = (_store.Add("a"), _store.Add("b"), _store.Add("c"));
        _store.Move(b.Id, a.Id, null);
        _store.Move(c.Id, a.Id, b.Id);
        var work = _store.AddList(" Work ");
        _store.Add("there", work.Id);
        _store.MoveToList(a.Id, work.Id);
        Assert.Empty(Tree());
        Assert.Equal(["there", "a", "-b", "-c"], Tree(work.Id));
        _store.MoveToList(b.Id, TaskList.Default);
        Assert.Equal(["b"], Tree());
    }

    [Fact]
    public void Lists_can_be_added_renamed_and_deleted_but_not_the_main_one()
    {
        var work = _store.AddList("Work");
        _store.Add("t", work.Id);
        _store.RenameList(work.Id, "Job");
        Reopen();
        Assert.Equal(["My Tasks", "Job"], _store.GetLists().Select(l => l.Title));
        _store.DeleteList(work.Id);
        Assert.Empty(_store.GetTasks());
        Assert.Single(_store.GetLists());
        Assert.Throws<InvalidOperationException>(() => _store.DeleteList(TaskList.Default));
    }

    [Fact]
    public void Synced_tasks_from_the_second_version_stay_linked()
    {
        var path = Path.Combine(_dir, "old2.db");
        using (var db = new Microsoft.Data.Sqlite.SqliteConnection($"Data Source={path};Pooling=False"))
        {
            db.Open();
            using var cmd = db.CreateCommand();
            cmd.CommandText = """
                CREATE TABLE tasks (id TEXT PRIMARY KEY, title TEXT NOT NULL, notes TEXT NOT NULL DEFAULT '', due TEXT,
                    completed_at TEXT, sort_order REAL NOT NULL, deleted INTEGER NOT NULL DEFAULT 0, remote_id TEXT, base_title TEXT,
                    base_notes TEXT, base_due TEXT, base_done INTEGER, create_started INTEGER NOT NULL DEFAULT 0);
                CREATE UNIQUE INDEX tasks_remote_id ON tasks (remote_id);
                CREATE TABLE settings (key TEXT PRIMARY KEY, value TEXT NOT NULL);
                INSERT INTO tasks VALUES ('a', 'synced', '', NULL, NULL, 1, 0, 'r1', 'synced', '', NULL, 0, 0);
                INSERT INTO settings VALUES ('google.list', 'L'), ('google.updated', '2026-12-26T10:00:00.0000000+00:00');
                PRAGMA user_version = 2;
                """;
            cmd.ExecuteNonQuery();
        }
        using var store = new TaskStore(path);
        Assert.False(Assert.Single(store.GetSyncRows()).Unsent);
        var list = Assert.Single(store.GetSyncLists());
        Assert.Equal(("L", new DateTimeOffset(2026, 12, 26, 10, 0, 0, TimeSpan.Zero)), (list.RemoteId, list.Updated));
    }

    [Fact]
    public void Days_with_a_finished_task_are_remembered()
    {
        var (a, b) = (_store.Add("a"), _store.Add("b"));
        var now = new DateTimeOffset(DateTime.Today.AddHours(12));
        void Finish(TaskItem task, DateTimeOffset? at)
        {
            task.CompletedAt = at;
            _store.Update(task);
        }
        Finish(a, now);
        Finish(b, now);
        Finish(b, null);
        Assert.Equal([DateOnly.FromDateTime(DateTime.Today)], _store.GetDoneDays()); // a still counts
        Finish(a, null);
        Assert.Empty(_store.GetDoneDays());
        Finish(a, now.AddDays(-1));
        _store.Delete(a.Id);
        _store.FinishDelete(a.Id);
        Reopen();
        Assert.Equal([DateOnly.FromDateTime(DateTime.Today.AddDays(-1))], _store.GetDoneDays()); // also after it is deleted
    }
}
