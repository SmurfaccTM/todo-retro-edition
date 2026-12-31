using System.Globalization;

namespace RetroTodo.Core;

public sealed partial class TaskStore
{
    private const int Undoable = 1, Final = 2;

    // A create that may have reached Google is kept until the next sync finds out.
    private const string RemoveFinished = "DELETE FROM tasks WHERE deleted = 2 AND remote_id IS NULL AND create_started = 0";

    public IReadOnlyList<SyncRow> GetSyncRows() => ReadSyncRows("ORDER BY sort_order, rowid");

    public SyncRow? GetSyncRow(string id) => ReadSyncRows("WHERE id = $id", ("$id", id)).SingleOrDefault();

    public void InTransaction(Action action)
    {
        Execute("BEGIN");
        try
        {
            action();
            Execute("COMMIT");
        }
        catch
        {
            Execute("ROLLBACK");
            throw;
        }
    }

    public void Import(RemoteTask remote)
    {
        var id = Guid.NewGuid().ToString("N");
        Execute("INSERT INTO tasks (id, title, list_id, sort_order) VALUES ($id, $title, $list, $order)",
            ("$id", id), ("$title", remote.Fields.Title), ("$list", remote.ListId), ("$order", NextSortOrder()));
        Update(new TaskItem
        {
            Id = id,
            Title = remote.Fields.Title,
            Notes = remote.Fields.Notes,
            Due = remote.Fields.Due,
            CompletedAt = remote.Fields.Done ? remote.CompletedAt ?? DateTimeOffset.Now : null,
        });
        Link(id, remote.Id, remote.Fields, remote.ListId);
    }

    /// <summary>Records which Google task this is, and what Google has for it.</summary>
    public void Link(string id, string remoteId, TaskFields agreed, string listId) => Execute(
        """
        UPDATE tasks SET remote_id = $remote, create_started = 0,
            base_title = $title, base_notes = $notes, base_due = $due, base_done = $done, base_list = $list
        WHERE id = $id
        """, [("$remote", remoteId), .. FieldArgs(id, agreed, listId)]);

    /// <summary>Records that a create is being sent, in case the answer never arrives.</summary>
    public void StartCreate(string id, TaskFields sent, string listId) => Execute(
        """
        UPDATE tasks SET create_started = 1,
            base_title = $title, base_notes = $notes, base_due = $due, base_done = $done, base_list = $list
        WHERE id = $id
        """, FieldArgs(id, sent, listId));

    public void Unlink(string id) => Execute(
        "UPDATE tasks SET remote_id = NULL, create_started = 0, base_title = NULL, base_list = NULL WHERE id = $id", ("$id", id));

    /// <summary>Permanently removes a task from this PC.</summary>
    public void Remove(string id) => Execute("DELETE FROM tasks WHERE id = $id", ("$id", id));

    public void SetSortOrder(string id, double order) =>
        Execute("UPDATE tasks SET sort_order = $order WHERE id = $id", ("$id", id), ("$order", order));

    public void SetParent(string id, string? parentId) =>
        Execute("UPDATE tasks SET parent_id = $parent WHERE id = $id", ("$id", id), ("$parent", parentId));

    /// <summary>Follows a move between lists that was made in Google.</summary>
    public void SetList(string id, string listId) =>
        Execute("UPDATE tasks SET list_id = $list WHERE id = $id", ("$id", id), ("$list", listId));

    /// <summary>Gives up on moves Google refused. The next sync takes over Google's order.</summary>
    public void ForgetMoves(string id) => Execute(
        "UPDATE tasks SET moved = 0, list_id = COALESCE(base_list, list_id) WHERE id = $id", ("$id", id));

    /// <summary>Google has heard about the moves up to <paramref name="seen"/>; later ones still have to be sent.</summary>
    public void MoveSent(string id, int seen) =>
        Execute("UPDATE tasks SET moved = 0 WHERE id = $id AND moved = $seen", ("$id", id), ("$seen", seen));

    public void MarkMoved(string id) => Execute("UPDATE tasks SET moved = moved + 1 WHERE id = $id", ("$id", id));

    // ---- Lists ----

    public IReadOnlyList<SyncList> GetSyncLists()
    {
        using var cmd = Command(
            "SELECT id, title, remote_id, base_title, updated, create_started, deleted FROM lists ORDER BY sort_order, rowid");
        using var r = cmd.ExecuteReader();
        var lists = new List<SyncList>();
        while (r.Read())
        {
            lists.Add(new SyncList(r.GetString(0), r.GetString(1), Text(r, 2), Text(r, 3),
                Text(r, 4) is { } updated ? DateTimeOffset.Parse(updated, CultureInfo.InvariantCulture) : null,
                r.GetInt32(5) == 1, r.GetInt32(6) == 1));
        }
        return lists;
    }

    public void ImportList(RemoteList remote, double order) => Execute(
        "INSERT INTO lists (id, title, sort_order, remote_id, base_title) VALUES ($id, $title, $order, $remote, $title)",
        ("$id", Guid.NewGuid().ToString("N")), ("$title", remote.Title), ("$order", order), ("$remote", remote.Id));

    public void LinkList(string id, string remoteId, string agreedTitle) => Execute(
        "UPDATE lists SET remote_id = $remote, base_title = $title, create_started = 0 WHERE id = $id",
        ("$id", id), ("$remote", remoteId), ("$title", agreedTitle));

    public void StartCreateList(string id, string title) => Execute(
        "UPDATE lists SET create_started = 1, base_title = $title WHERE id = $id", ("$id", id), ("$title", title));

    public void UnlinkList(string id) => Execute(
        "UPDATE lists SET remote_id = NULL, base_title = NULL, updated = NULL, create_started = 0 WHERE id = $id", ("$id", id));

    public void RemoveList(string id) => Execute("DELETE FROM lists WHERE id = $id", ("$id", id));

    public void SetListOrder(string id, double order) =>
        Execute("UPDATE lists SET sort_order = $order WHERE id = $id", ("$id", id), ("$order", order));

    public void SetListUpdated(string id, DateTimeOffset updated) =>
        Execute("UPDATE lists SET updated = $updated WHERE id = $id",
            ("$id", id), ("$updated", updated.ToString("O", CultureInfo.InvariantCulture)));

    private static (string, object?)[] FieldArgs(string id, TaskFields f, string listId) =>
    [
        ("$id", id), ("$title", f.Title), ("$notes", f.Notes), ("$due", FormatDate(f.Due)), ("$done", f.Done ? 1 : 0),
        ("$list", listId),
    ];

    private List<SyncRow> ReadSyncRows(string clause, params (string, object?)[] args)
    {
        using var cmd = Command(
            $"""
            SELECT {TaskColumns}, remote_id, base_title, base_notes, base_due, base_done, base_list, moved, create_started, deleted
            FROM tasks {clause}
            """, args);
        using var r = cmd.ExecuteReader();
        var rows = new List<SyncRow>();
        while (r.Read())
        {
            var agreed = r.IsDBNull(10) ? null
                : new TaskFields(r.GetString(10), r.GetString(11), r.IsDBNull(12) ? null : ParseDate(r.GetString(12)), r.GetInt32(13) == 1);
            rows.Add(new SyncRow(ReadTask(r), Text(r, 9), agreed, Text(r, 14), r.GetInt32(15),
                r.GetInt32(16) == 1, r.GetInt32(17) != 0, r.GetInt32(17) == Final));
        }
        return rows;
    }

    private static DateOnly ParseDate(string text) => DateOnly.ParseExact(text, "yyyy-MM-dd", CultureInfo.InvariantCulture);

    private static string? FormatDate(DateOnly? date) => date?.ToString("yyyy-MM-dd", CultureInfo.InvariantCulture);
}
