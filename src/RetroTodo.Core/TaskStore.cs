using System.Globalization;
using Microsoft.Data.Sqlite;

namespace RetroTodo.Core;

/// <summary>Saves tasks and settings in a local SQLite file. Every change is written immediately.</summary>
public sealed class TaskStore : IDisposable
{
    private const int SchemaVersion = 1;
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
        using var cmd = Command(
            "SELECT id, title, notes, due, completed_at, sort_order FROM tasks WHERE deleted = 0 ORDER BY sort_order, rowid");
        using var r = cmd.ExecuteReader();
        var tasks = new List<TaskItem>();
        while (r.Read())
        {
            tasks.Add(new TaskItem
            {
                Id = r.GetString(0),
                Title = r.GetString(1),
                Notes = r.GetString(2),
                Due = r.IsDBNull(3) ? null : DateOnly.ParseExact(r.GetString(3), "yyyy-MM-dd", CultureInfo.InvariantCulture),
                CompletedAt = r.IsDBNull(4) ? null : DateTimeOffset.Parse(r.GetString(4), CultureInfo.InvariantCulture),
                SortOrder = r.GetDouble(5),
            });
        }
        return tasks;
    }

    /// <summary>Adds a task to the bottom of the note.</summary>
    public TaskItem Add(string title)
    {
        title = title.Trim();
        ArgumentException.ThrowIfNullOrEmpty(title);

        using var next = Command("SELECT COALESCE(MAX(sort_order), 0) + 1 FROM tasks");
        var task = new TaskItem
        {
            Id = Guid.NewGuid().ToString("N"),
            Title = title,
            SortOrder = Convert.ToDouble(next.ExecuteScalar(), CultureInfo.InvariantCulture),
        };
        using var cmd = Command("INSERT INTO tasks (id, title, sort_order) VALUES ($id, $title, $order)",
            ("$id", task.Id), ("$title", task.Title), ("$order", task.SortOrder));
        cmd.ExecuteNonQuery();
        return task;
    }

    public void Update(TaskItem task)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(task.Title);
        using var cmd = Command(
            """
            UPDATE tasks SET title = $title, notes = $notes, due = $due, completed_at = $done, sort_order = $order
            WHERE id = $id
            """,
            ("$id", task.Id), ("$title", task.Title), ("$notes", task.Notes),
            ("$due", task.Due?.ToString("yyyy-MM-dd", CultureInfo.InvariantCulture)),
            ("$done", task.CompletedAt?.ToString("O", CultureInfo.InvariantCulture)),
            ("$order", task.SortOrder));
        cmd.ExecuteNonQuery();
    }

    /// <summary>Hides a task but keeps it, so it can be restored.</summary>
    public void Delete(string id) => SetDeleted(id, true);

    public void Restore(string id) => SetDeleted(id, false);

    /// <summary>Permanently removes deleted tasks. Call at startup, when nothing can be undone any more.</summary>
    public int PurgeDeleted()
    {
        using var cmd = Command("DELETE FROM tasks WHERE deleted = 1");
        return cmd.ExecuteNonQuery();
    }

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

    private void SetDeleted(string id, bool deleted)
    {
        using var cmd = Command("UPDATE tasks SET deleted = $deleted WHERE id = $id",
            ("$id", id), ("$deleted", deleted ? 1 : 0));
        cmd.ExecuteNonQuery();
    }

    private void Migrate()
    {
        using var read = Command("PRAGMA user_version");
        var version = Convert.ToInt32(read.ExecuteScalar(), CultureInfo.InvariantCulture);
        if (version > SchemaVersion)
            throw new InvalidOperationException("These tasks were saved by a newer version of To Do - Retro Edition.");
        if (version == SchemaVersion)
            return;

        using var create = Command(
            $"""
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
            PRAGMA user_version = {SchemaVersion};
            COMMIT;
            """);
        create.ExecuteNonQuery();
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
