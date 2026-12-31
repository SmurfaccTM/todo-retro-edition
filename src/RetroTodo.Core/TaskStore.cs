using System.Globalization;
using Microsoft.Data.Sqlite;

namespace RetroTodo.Core;

/// <summary>Saves tasks and settings in a local SQLite file. Every change is written immediately.</summary>
public sealed partial class TaskStore : IDisposable
{
    private const int SchemaVersion = 5;
    private readonly SqliteConnection _db;

    public TaskStore(string path)
    {
        Directory.CreateDirectory(Path.GetDirectoryName(Path.GetFullPath(path))!);
        _db = new SqliteConnection(new SqliteConnectionStringBuilder { DataSource = path, Pooling = false }.ToString());
        try
        {
            _db.Open();
            Migrate();
        }
        catch
        {
            _db.Dispose();
            throw;
        }
    }

    public IReadOnlyList<TaskItem> GetTasks()
    {
        using var cmd = Command($"SELECT {TaskColumns} FROM tasks WHERE deleted = 0 ORDER BY sort_order, rowid");
        using var r = cmd.ExecuteReader();
        var tasks = new List<TaskItem>();
        while (r.Read())
            tasks.Add(ReadTask(r));
        return tasks;
    }

    /// <summary>Adds a task to the bottom of a list.</summary>
    public TaskItem Add(string title, string listId = TaskList.Default, DateOnly? due = null)
    {
        title = title.Trim();
        ArgumentException.ThrowIfNullOrEmpty(title);

        var task = new TaskItem
        {
            Id = Guid.NewGuid().ToString("N"),
            Title = title,
            Due = due,
            ListId = listId,
            SortOrder = NextSortOrder(),
        };
        Execute("INSERT INTO tasks (id, title, due, list_id, sort_order) VALUES ($id, $title, $due, $list, $order)",
            ("$id", task.Id), ("$title", task.Title), ("$due", FormatDate(due)), ("$list", listId), ("$order", task.SortOrder));
        return task;
    }

    /// <summary>Saves the text, date and tick. Moving a task is separate.</summary>
    public void Update(TaskItem task)
    {
        using var read = Command("SELECT completed_at FROM tasks WHERE id = $id", ("$id", task.Id));
        var before = read.ExecuteScalar() is string text ? DateTimeOffset.Parse(text, CultureInfo.InvariantCulture) : (DateTimeOffset?)null;
        Execute("UPDATE tasks SET title = $title, notes = $notes, due = $due, completed_at = $done WHERE id = $id",
            ("$id", task.Id), ("$title", task.Title), ("$notes", task.Notes), ("$due", FormatDate(task.Due)),
            ("$done", task.CompletedAt?.ToString("O", CultureInfo.InvariantCulture)));

        if (task.CompletedAt is { } done) AddDoneDay(done);
        // Unticked: the day only still counts if something else was finished on it.
        else if (before is { } was && !DaysOfFinishedTasks().Contains(LocalDay(was)))
            Execute("DELETE FROM done_days WHERE day = $day", ("$day", FormatDate(LocalDay(was))));
    }

    /// <summary>Every day on which a task was finished. Kept apart from the tasks, which may be deleted later.</summary>
    public IReadOnlySet<DateOnly> GetDoneDays()
    {
        using var cmd = Command("SELECT day FROM done_days");
        using var r = cmd.ExecuteReader();
        var days = new HashSet<DateOnly>();
        while (r.Read())
            days.Add(ParseDate(r.GetString(0)));
        return days;
    }

    private void AddDoneDay(DateTimeOffset at) =>
        Execute("INSERT OR IGNORE INTO done_days (day) VALUES ($day)", ("$day", FormatDate(LocalDay(at))));

    private HashSet<DateOnly> DaysOfFinishedTasks()
    {
        using var cmd = Command("SELECT completed_at FROM tasks WHERE completed_at IS NOT NULL");
        using var r = cmd.ExecuteReader();
        var days = new HashSet<DateOnly>();
        while (r.Read())
            days.Add(LocalDay(DateTimeOffset.Parse(r.GetString(0), CultureInfo.InvariantCulture)));
        return days;
    }

    private static DateOnly LocalDay(DateTimeOffset at) => DateOnly.FromDateTime(at.LocalDateTime);

    public void SetReminder(string id, DateTimeOffset? at) => Execute(
        "UPDATE tasks SET remind_at = $at, reminded = 0 WHERE id = $id", ("$id", id), ("$at", at?.ToUnixTimeSeconds()));

    /// <summary>Gives each reminder whose time has come exactly once.</summary>
    public IReadOnlyList<TaskItem> TakeDueReminders(DateTimeOffset now)
    {
        var due = new List<TaskItem>();
        var args = ("$now", (object?)now.ToUnixTimeSeconds());
        InTransaction(() =>
        {
            using (var cmd = Command(
                $"SELECT {TaskColumns} FROM tasks WHERE remind_at <= $now AND reminded = 0 AND deleted = 0 AND completed_at IS NULL ORDER BY remind_at", args))
            using (var r = cmd.ExecuteReader())
                while (r.Read())
                    due.Add(ReadTask(r));
            Execute("UPDATE tasks SET reminded = 1 WHERE remind_at <= $now AND reminded = 0", args);
        });
        return due;
    }

    /// <summary>Puts a task under a parent (or none), right after a sibling (or first). Its subtasks come along.</summary>
    public void Move(string id, string? parentId, string? previousId) => InTransaction(() =>
    {
        var tasks = GetTasks();
        var task = tasks.Single(t => t.Id == id);
        task.ParentId = parentId;
        task.SortOrder = previousId is null ? double.MinValue : tasks.Single(t => t.Id == previousId).SortOrder + 0.5;
        Execute("UPDATE tasks SET parent_id = $parent, moved = moved + 1 WHERE id = $id", ("$id", id), ("$parent", parentId));

        var next = 1;
        foreach (var t in TaskOrder.Arrange(tasks.Where(t => t.ListId == task.ListId && !t.IsCompleted)))
            SetSortOrder(t.Id, next++);
    });

    /// <summary>Moves a task and its subtasks to the bottom of another list.</summary>
    public void MoveToList(string id, string listId) => InTransaction(() =>
    {
        var order = NextSortOrder();
        Execute(
            """
            UPDATE tasks SET sort_order = $order + CASE WHEN id = $id THEN 0 ELSE sort_order END WHERE id = $id OR parent_id = $id;
            UPDATE tasks SET list_id = $list, moved = moved + 1 WHERE id = $id OR parent_id = $id;
            UPDATE tasks SET parent_id = NULL WHERE id = $id;
            """, ("$id", id), ("$list", listId), ("$order", order));
    });

    public IReadOnlyList<TaskList> GetLists() =>
        GetSyncLists().Where(l => !l.Deleted).Select(l => new TaskList(l.Id, l.Title)).ToList();

    public TaskList AddList(string title)
    {
        title = title.Trim();
        ArgumentException.ThrowIfNullOrEmpty(title);
        var list = new TaskList(Guid.NewGuid().ToString("N"), title);
        Execute("INSERT INTO lists (id, title, sort_order) SELECT $id, $title, MAX(sort_order) + 1 FROM lists",
            ("$id", list.Id), ("$title", title));
        return list;
    }

    public void RenameList(string id, string title)
    {
        title = title.Trim();
        ArgumentException.ThrowIfNullOrEmpty(title);
        Execute("UPDATE lists SET title = $title WHERE id = $id", ("$id", id), ("$title", title));
    }

    /// <summary>Deletes a list and every task in it. This cannot be undone.</summary>
    public void DeleteList(string id)
    {
        if (id == TaskList.Default) throw new InvalidOperationException("The main list cannot be deleted.");
        InTransaction(() => Execute(
            $"""
            -- Google still has these in the list they came from, so they must be deleted there.
            UPDATE tasks SET deleted = {Final}, list_id = base_list WHERE list_id = $id AND remote_id IS NOT NULL AND base_list <> $id;
            DELETE FROM tasks WHERE list_id = $id;
            UPDATE lists SET deleted = 1 WHERE id = $id;
            DELETE FROM lists WHERE id = $id AND remote_id IS NULL AND create_started = 0;
            """, ("$id", id)));
    }

    /// <summary>Hides a task but keeps it, so it can be restored.</summary>
    public void Delete(string id) => SetDeleted(id, Undoable);

    public void Restore(string id) => SetDeleted(id, 0);

    /// <summary>Ends the chance to undo. A task that Google knows about is kept, hidden, until it is deleted there too.</summary>
    public void FinishDelete(string id) => Execute(
        $"UPDATE tasks SET deleted = {Final} WHERE id = $id AND deleted = {Undoable}; {RemoveFinished}", ("$id", id));

    /// <summary>Finishes every delete left over from last time. Call at startup, when nothing can be undone any more.</summary>
    public void FinishAllDeletes() => Execute(
        $"UPDATE tasks SET deleted = {Final} WHERE deleted = {Undoable}; {RemoveFinished}");

    public string? GetSetting(string key)
    {
        using var cmd = Command("SELECT value FROM settings WHERE key = $key", ("$key", key));
        return cmd.ExecuteScalar() as string;
    }

    public void SetSetting(string key, string value)
    {
        using var cmd = Command(
            "INSERT INTO settings (key, value) VALUES ($key, $value) ON CONFLICT(key) DO UPDATE SET value = excluded.value",
            ("$key", key), ("$value", value));
        cmd.ExecuteNonQuery();
    }

    public void Dispose() => _db.Dispose();

    private void SetDeleted(string id, int deleted) =>
        Execute("UPDATE tasks SET deleted = $deleted WHERE id = $id", ("$id", id), ("$deleted", deleted));

    private void Execute(string sql, params (string Name, object? Value)[] args)
    {
        using var cmd = Command(sql, args);
        cmd.ExecuteNonQuery();
    }

    private double NextSortOrder()
    {
        using var cmd = Command("SELECT COALESCE(MAX(sort_order), 0) + 1 FROM tasks");
        return Convert.ToDouble(cmd.ExecuteScalar(), CultureInfo.InvariantCulture);
    }

    private const string TaskColumns = "id, title, notes, due, completed_at, sort_order, list_id, parent_id, remind_at";

    private static TaskItem ReadTask(SqliteDataReader r) => new()
    {
        Id = r.GetString(0),
        Title = r.GetString(1),
        Notes = r.GetString(2),
        Due = r.IsDBNull(3) ? null : ParseDate(r.GetString(3)),
        CompletedAt = r.IsDBNull(4) ? null : DateTimeOffset.Parse(r.GetString(4), CultureInfo.InvariantCulture),
        SortOrder = r.GetDouble(5),
        ListId = r.GetString(6),
        ParentId = Text(r, 7),
        RemindAt = r.IsDBNull(8) ? null : DateTimeOffset.FromUnixTimeSeconds(r.GetInt64(8)).ToLocalTime(),
    };

    private static string? Text(SqliteDataReader r, int column) => r.IsDBNull(column) ? null : r.GetString(column);

    private void Migrate()
    {
        using var read = Command("PRAGMA user_version");
        var version = Convert.ToInt32(read.ExecuteScalar(), CultureInfo.InvariantCulture);
        if (version > SchemaVersion)
            throw new InvalidOperationException("These tasks were saved by a newer version of To Do - Retro Edition.");
        if (version < 1)
            Execute(
                """
                BEGIN;
                CREATE TABLE tasks (
                    id TEXT PRIMARY KEY,
                    title TEXT NOT NULL,
                    notes TEXT NOT NULL DEFAULT '',
                    due TEXT,
                    completed_at TEXT,
                    sort_order REAL NOT NULL,
                    deleted INTEGER NOT NULL DEFAULT 0
                );
                CREATE TABLE settings (key TEXT PRIMARY KEY, value TEXT NOT NULL);
                PRAGMA user_version = 1;
                COMMIT;
                """);
        if (version < 2) // Google sync: what Google had for each task when we last agreed
            Execute(
                """
                BEGIN;
                ALTER TABLE tasks ADD COLUMN remote_id TEXT;
                ALTER TABLE tasks ADD COLUMN base_title TEXT;
                ALTER TABLE tasks ADD COLUMN base_notes TEXT;
                ALTER TABLE tasks ADD COLUMN base_due TEXT;
                ALTER TABLE tasks ADD COLUMN base_done INTEGER;
                ALTER TABLE tasks ADD COLUMN create_started INTEGER NOT NULL DEFAULT 0;
                CREATE UNIQUE INDEX tasks_remote_id ON tasks (remote_id);
                PRAGMA user_version = 2;
                COMMIT;
                """);
        if (version < 3) // several lists, subtasks and moving; everything so far belongs to the main list
            Execute(
                """
                BEGIN;
                CREATE TABLE lists (
                    id TEXT PRIMARY KEY,
                    title TEXT NOT NULL,
                    sort_order REAL NOT NULL,
                    remote_id TEXT UNIQUE,
                    base_title TEXT,
                    updated TEXT,
                    create_started INTEGER NOT NULL DEFAULT 0,
                    deleted INTEGER NOT NULL DEFAULT 0
                );
                INSERT INTO lists (id, title, sort_order, remote_id, updated) VALUES ('default', 'My Tasks', 0,
                    (SELECT value FROM settings WHERE key = 'google.list'),
                    (SELECT NULLIF(value, '') FROM settings WHERE key = 'google.updated'));
                DELETE FROM settings WHERE key = 'google.updated';
                ALTER TABLE tasks ADD COLUMN list_id TEXT NOT NULL DEFAULT 'default';
                ALTER TABLE tasks ADD COLUMN base_list TEXT;
                ALTER TABLE tasks ADD COLUMN parent_id TEXT;
                ALTER TABLE tasks ADD COLUMN moved INTEGER NOT NULL DEFAULT 0;
                UPDATE tasks SET base_list = 'default' WHERE remote_id IS NOT NULL OR create_started = 1;
                PRAGMA user_version = 3;
                COMMIT;
                """);
        if (version < 4) // reminders
            Execute(
                """
                BEGIN;
                ALTER TABLE tasks ADD COLUMN remind_at INTEGER;
                ALTER TABLE tasks ADD COLUMN reminded INTEGER NOT NULL DEFAULT 0;
                PRAGMA user_version = 4;
                COMMIT;
                """);
        if (version < 5) // streaks
            InTransaction(() =>
            {
                Execute("CREATE TABLE done_days (day TEXT PRIMARY KEY)");
                foreach (var day in DaysOfFinishedTasks())
                    Execute("INSERT INTO done_days (day) VALUES ($day)", ("$day", FormatDate(day)));
                Execute("PRAGMA user_version = 5");
            });
    }

    private SqliteCommand Command(string sql, params (string Name, object? Value)[] args)
    {
        var cmd = _db.CreateCommand();
        cmd.CommandText = sql;
        foreach (var (name, value) in args)
            cmd.Parameters.AddWithValue(name, value ?? DBNull.Value);
        return cmd;
    }
}
