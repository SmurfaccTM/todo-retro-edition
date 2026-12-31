using System.Net;
using System.Net.Http;
using RetroTodo.Core;

namespace RetroTodo.Core.Tests;

/// <summary>Google Tasks in memory, as strict about positions as the real one.</summary>
internal sealed class FakeGoogle : ITasksApi
{
    // Siblings are kept in their order; Position is worked out when asked for.
    private readonly List<RemoteTask> _tasks = [];
    private DateTimeOffset _clock = DateTimeOffset.UtcNow.AddHours(-1);
    private int _next = 1;

    public List<RemoteList> Lists = [new("list", "My Tasks")];
    public int Inserts, Patches, Moves, Reads;
    public bool LoseNextInsertAnswer, LostInsertArrives, LoseNextListMoveAnswer;
    public string? Refuse;
    public Action? DuringInsert;
    public List<string> Log = [];

    // Google does not document these, so sync must cope with either.
    public bool ListMoveTakesSubtasks, ListMoveChangesId, DeleteTakesSubtasks;

    /// <summary>The title of a repeating task: it can't be nested or moved to another list.</summary>
    public string? Repeating;

    public RemoteTask[] Live => _tasks.Where(t => !t.Deleted).ToArray();

    public string[] Tree(string list = "list")
    {
        var tasks = Live.Where(t => t.ListId == list && !t.Fields.Done).ToList();
        IEnumerable<string> Walk(string? parent, string indent) => tasks
            .Where(t => (tasks.Any(p => p.Id == t.Parent) ? t.Parent : null) == parent) // a finished parent does not show
            .SelectMany(t => Walk(t.Id, indent + "-").Prepend(indent + t.Fields.Title));
        return Walk(null, "").ToArray();
    }

    public void Clear() => _tasks.Clear();

    public string Add(string title, string? parent = null, string list = "list") =>
        Add(new TaskFields(title, "", null, false), parent, list, _tasks.Count);

    private string Add(TaskFields fields, string? parent, string list, int at)
    {
        var id = "r" + _next++;
        _tasks.Insert(at, new RemoteTask(id, fields)
        {
            Updated = Tick(), Parent = parent, ListId = list, CompletedAt = fields.Done ? _clock : null,
        });
        return id;
    }

    public void Edit(string title, Func<TaskFields, TaskFields> change, DateTimeOffset? completed = null) =>
        Replace(t => t.Fields.Title == title, t => t with { Fields = change(t.Fields), CompletedAt = completed ?? DateTimeOffset.Now });

    public void Delete(string title) => Replace(t => t.Fields.Title == title, t => t with { Deleted = true });

    public void Vanish(string title) => _tasks.RemoveAll(t => t.Fields.Title == title);

    /// <summary>A move made on the phone. Like Google, without a new "updated" time.</summary>
    public void Put(string title, string? parent = null, string? after = null, string? list = null)
    {
        string? Id(string? name) => name is null ? null : Live.Single(t => t.Fields.Title == name).Id;
        var task = Live.Single(t => t.Fields.Title == title);
        Place(task with { Parent = Id(parent), ListId = list ?? task.ListId }, Id(after));
    }

    private void Place(RemoteTask task, string? after)
    {
        _tasks.RemoveAll(t => t.Id == task.Id);
        _tasks.Insert(At(after), task);
    }

    private int At(string? after) => after is null ? 0 : _tasks.FindIndex(t => t.Id == after) + 1;

    private DateTimeOffset Tick() => _clock = _clock.AddMinutes(6);

    private void Replace(Predicate<RemoteTask> which, Func<RemoteTask, RemoteTask> change)
    {
        var i = _tasks.FindIndex(t => !t.Deleted && which(t));
        if (i < 0) throw new TasksApiException(HttpStatusCode.NotFound, "missing");
        _tasks[i] = change(_tasks[i]) with { Updated = Tick() };
    }

    private RemoteTask Find(string listId, string id) =>
        Live.FirstOrDefault(t => t.Id == id && t.ListId == listId) ?? throw new TasksApiException(HttpStatusCode.NotFound, "missing");

    private void Check(string listId, string? parentId, string? afterId)
    {
        if (Lists.All(l => l.Id != listId)) throw new TasksApiException(HttpStatusCode.NotFound, "no such list");
        if ((parentId is not null && Live.All(t => t.Id != parentId || t.ListId != listId || t.Fields.Done))
            || (afterId is not null && Live.All(t => t.Id != afterId || t.ListId != listId || t.Parent != parentId)))
            throw new TasksApiException(HttpStatusCode.BadRequest, "invalid place");
    }

    public Task<string> GetDefaultListIdAsync(CancellationToken ct) => Task.FromResult(Lists[0].Id);

    public Task<IReadOnlyList<RemoteList>> GetListsAsync(CancellationToken ct) =>
        Task.FromResult<IReadOnlyList<RemoteList>>(Lists.ToList());

    public Task<string> InsertListAsync(string title, CancellationToken ct)
    {
        Lists.Add(new RemoteList("l" + _next++, title));
        return Task.FromResult(Lists[^1].Id);
    }

    public Task RenameListAsync(string listId, string title, CancellationToken ct)
    {
        Lists[Lists.FindIndex(l => l.Id == listId)] = new RemoteList(listId, title);
        return Task.CompletedTask;
    }

    public Task DeleteListAsync(string listId, CancellationToken ct)
    {
        Lists.RemoveAll(l => l.Id == listId);
        _tasks.RemoveAll(t => t.ListId == listId);
        return Task.CompletedTask;
    }

    private IReadOnlyList<RemoteTask> Read(string listId, Func<RemoteTask, bool> which)
    {
        Log.Add($"read {listId}: {string.Join(", ", Live.Where(t => t.ListId == listId).Select(t => $"{t.Id}={t.Fields.Title}<{t.Parent}"))}");
        Reads++;
        return _tasks.Select((t, i) => t with { Position = i.ToString("D20") })
            .Where(t => t.ListId == listId && which(t)).Reverse().ToList();
    }

    public Task<IReadOnlyList<RemoteTask>> GetActiveAsync(string listId, CancellationToken ct) =>
        Task.FromResult(Read(listId, t => !t.Deleted && !t.Fields.Done));

    public Task<IReadOnlyList<RemoteTask>> GetChangesAsync(string listId, DateTimeOffset? since, CancellationToken ct) =>
        Task.FromResult(Read(listId, t => since is null || t.Updated >= since));

    public Task<string> InsertAsync(
        string listId, TaskFields task, DateTimeOffset? completedAt, string? parentId, string? afterId, CancellationToken ct)
    {
        Log.Add($"Insert {task.Title} in {listId} under {parentId} after {afterId}");
        if (task.Title == Refuse) throw new TasksApiException(HttpStatusCode.BadRequest, "no");
        Check(listId, parentId, afterId);
        Inserts++;
        DuringInsert?.Invoke();
        DuringInsert = null;
        if (LoseNextInsertAnswer)
        {
            LoseNextInsertAnswer = false;
            if (LostInsertArrives) Add(task, parentId, listId, At(afterId));
            throw new HttpRequestException("connection lost");
        }
        return Task.FromResult(Add(task, parentId, listId, At(afterId)));
    }

    public Task PatchAsync(string listId, string id, TaskFields old, TaskFields now, DateTimeOffset? completedAt, CancellationToken ct)
    {
        Log.Add($"Patch {id} in {listId}: {now}");
        Find(listId, id);
        Patches++;
        Replace(t => t.Id == id, t => t with
        {
            Fields = new TaskFields(
                now.Title != old.Title ? now.Title : t.Fields.Title, now.Notes != old.Notes ? now.Notes : t.Fields.Notes,
                now.Due != old.Due ? now.Due : t.Fields.Due, now.Done != old.Done ? now.Done : t.Fields.Done),
        });
        return Task.CompletedTask;
    }

    public Task MoveAsync(string listId, string id, string? parentId, string? afterId, CancellationToken ct)
    {
        Log.Add($"Move {id} in {listId} under {parentId} after {afterId}");
        var task = Find(listId, id);
        Check(listId, parentId, afterId);
        if (parentId is not null && task.Fields.Title == Repeating) throw new TasksApiException(HttpStatusCode.BadRequest, "repeating");
        if (parentId is not null && (Find(listId, parentId).Parent is not null || Live.Any(t => t.Parent == id)))
            throw new TasksApiException(HttpStatusCode.BadRequest, "too deep");
        Moves++;
        Place(task with { Parent = parentId }, afterId);
        return Task.CompletedTask;
    }

    public Task<string> MoveToListAsync(string listId, string id, string newListId, CancellationToken ct)
    {
        Log.Add($"MoveToList {id} {listId} -> {newListId}");
        var task = Find(listId, id);
        Check(newListId, null, null);
        if (task.Fields.Title == Repeating) throw new TasksApiException(HttpStatusCode.BadRequest, "repeating");
        Moves++;
        var newId = ListMoveChangesId ? "r" + _next++ : id;
        Place(task with { Id = newId, Parent = null, ListId = newListId, Updated = Tick() }, null);
        _tasks.RemoveAll(t => t.Id == id && ListMoveChangesId);
        if (ListMoveChangesId) _tasks.Add(task with { Deleted = true, Updated = Tick() });
        foreach (var child in Live.Where(t => t.Parent == id).ToList())
            Place(ListMoveTakesSubtasks ? child with { ListId = newListId, Parent = newId } : child with { Parent = null }, null);
        if (LoseNextListMoveAnswer)
        {
            LoseNextListMoveAnswer = false;
            throw new HttpRequestException("connection lost");
        }
        return Task.FromResult(newId);
    }

    public Task DeleteAsync(string listId, string id, CancellationToken ct)
    {
        Log.Add($"Delete {id} in {listId}");
        Find(listId, id);
        Replace(t => t.Id == id, t => t with { Deleted = true });
        if (DeleteTakesSubtasks)
            foreach (var child in Live.Where(t => t.Parent == id).ToList())
                Replace(t => t.Id == child.Id, t => t with { Deleted = true });
        return Task.CompletedTask;
    }
}
