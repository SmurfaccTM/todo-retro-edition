namespace RetroTodo.Core;

/// <summary>
/// Keeps the local tasks and Google's lists the same. For each task we remember what Google last had ("base").
/// Comparing both sides with it shows who changed what, so edits made in both places can be combined.
/// Not thread-safe: run it on the thread that owns the store.
/// </summary>
public sealed class SyncEngine(TaskStore store)
{
    private const string AccountKey = "google.list";
    private static readonly TimeSpan Overlap = TimeSpan.FromMinutes(5);
    private static readonly TimeSpan OldDone = TimeSpan.FromDays(30);

    /// <param name="mainListId">Google's id of the account's main list, which also tells accounts apart.</param>
    /// <param name="merged">Called as soon as Google's changes are saved here, before anything else can run.</param>
    /// <param name="only">Looks at just this list and those with unsent changes, to save requests.</param>
    /// <returns>How many changes Google refused.</returns>
    public async Task<int> SyncAsync(
        ITasksApi api, string mainListId, Action merged, string? only = null, CancellationToken ct = default)
    {
        UseAccount(mainListId);
        var remoteLists = await api.GetListsAsync(ct);
        store.InTransaction(() => MergeLists(remoteLists, mainListId));

        var found = new Dictionary<string, List<RemoteTask>>();
        await FetchAsync(api, found, id => only is null || id == only || HasUnsent(id), ct);
        // Something edited here is gone from its list. Make sure it was not just moved before sending it again.
        if (LostEdits(found)) await FetchAsync(api, found, _ => true, ct);

        store.InTransaction(() => Merge(found));
        merged();

        var refused = await PushAsync(api, ct);
        if (refused > 0) merged(); // refused moves were undone
        return refused;
    }

    private async Task FetchAsync(
        ITasksApi api, Dictionary<string, List<RemoteTask>> found, Predicate<string> wanted, CancellationToken ct)
    {
        foreach (var list in store.GetSyncLists())
        {
            if (list.RemoteId is null || list.Deleted || found.ContainsKey(list.Id) || !wanted(list.Id)) continue;
            var active = await api.GetActiveAsync(list.RemoteId, ct);
            var changes = await api.GetChangesAsync(list.RemoteId, list.Updated - Overlap, ct);
            // Changes were read last, so they win over the first answer.
            var tasks = active.ToDictionary(t => t.Id);
            foreach (var task in changes)
                tasks[task.Id] = task;
            found[list.Id] = tasks.Values.Select(t => t with { ListId = list.Id }).ToList();
        }
    }

    private bool LostEdits(Dictionary<string, List<RemoteTask>> found)
    {
        var alive = found.Values.SelectMany(t => t).Where(t => !t.Deleted).Select(t => t.Id).ToHashSet();
        return store.GetSyncRows().Any(r => r.RemoteId is not null && r.Changed && !r.Deleted
            && r.BaseList is { } list && found.ContainsKey(list) && !alive.Contains(r.RemoteId));
    }

    private bool HasUnsent(string listId) =>
        store.GetSyncRows().Any(r => (r.Task.ListId == listId || r.BaseList == listId) && r.Unsent);

    private void UseAccount(string mainListId)
    {
        if (store.GetSetting(AccountKey) == mainListId) return;
        store.InTransaction(() =>
        {
            // A different account: its predecessor's tasks are safe in Google, so only unsent work stays.
            foreach (var row in store.GetSyncRows().Where(r => r.RemoteId is not null))
                RemoteDeleted(row);
            foreach (var list in store.GetSyncLists().Where(l => l.RemoteId is not null))
                ListGone(list);
            store.SetSetting(AccountKey, mainListId);
        });
    }

    /// <summary>Keeps a list that is no longer in Google only if it still holds something Google never received.</summary>
    private void ListGone(SyncList list)
    {
        if (list.Id == TaskList.Default || (!list.Deleted && store.GetSyncRows().Any(r => r.Task.ListId == list.Id)))
            store.UnlinkList(list.Id);
        else store.RemoveList(list.Id);
    }

    private void MergeLists(IReadOnlyList<RemoteList> remote, string mainListId)
    {
        var lists = store.GetSyncLists();
        var free = lists.Where(l => l.RemoteId is null && l.Id != TaskList.Default).ToList();
        var order = 0;
        foreach (var theirs in remote)
        {
            order++;
            var mine = theirs.Id == mainListId
                ? lists.Single(l => l.Id == TaskList.Default)
                : lists.FirstOrDefault(l => l.RemoteId == theirs.Id);
            if (mine is null)
            {
                // A list with the same name is the same list. This also finds a create whose answer got lost.
                mine = free.Find(l => (l.CreateStarted ? l.BaseTitle : l.Title) == theirs.Title);
                if (mine is null)
                {
                    store.ImportList(theirs, order);
                    continue;
                }
                free.Remove(mine);
            }
            if (mine.BaseTitle is null || mine.Title == mine.BaseTitle)
                if (theirs.Title.Trim().Length > 0 && theirs.Title != mine.Title) store.RenameList(mine.Id, theirs.Title);
            store.LinkList(mine.Id, theirs.Id, theirs.Title);
            store.SetListOrder(mine.Id, order);
        }

        foreach (var list in free)
        {
            // It never reached Google after all.
            if (list.Deleted) store.RemoveList(list.Id);
            else if (list.CreateStarted) store.UnlinkList(list.Id);
            store.SetListOrder(list.Id, ++order);
        }

        var ids = remote.Select(l => l.Id).ToHashSet();
        foreach (var list in lists.Where(l => l.Id != TaskList.Default && l.RemoteId is not null && !ids.Contains(l.RemoteId)))
        {
            foreach (var row in store.GetSyncRows().Where(r => r.RemoteId is not null && r.BaseList == list.Id))
                RemoteDeleted(row);
            ListGone(list);
        }
    }

    private void Merge(Dictionary<string, List<RemoteTask>> found)
    {
        var rows = store.GetSyncRows();
        var known = rows.Where(r => r.RemoteId is not null).ToDictionary(r => r.RemoteId!);
        var unanswered = rows.Where(r => r.RemoteId is null && r.CreateStarted && found.ContainsKey(r.BaseList!)).ToList();
        var earlier = EarlierSiblings(rows);

        // A task that was moved shows up as deleted in its old list; the living one counts.
        var remote = new Dictionary<string, RemoteTask>();
        foreach (var task in found.Values.SelectMany(t => t))
            if (!remote.TryGetValue(task.Id, out var other) || other.Deleted)
                remote[task.Id] = task;

        foreach (var theirs in remote.Values)
        {
            if (known.TryGetValue(theirs.Id, out var mine))
            {
                if (!theirs.Deleted) MergeTask(mine, theirs);
                else if (mine.BaseList == theirs.ListId) RemoteDeleted(mine);
                continue;
            }
            if (theirs.Deleted) continue;

            // Our earlier create may have worked even though the answer got lost.
            var ours = unanswered.Find(r => r.Base == theirs.Fields && r.BaseList == theirs.ListId);
            if (ours is not null)
            {
                unanswered.Remove(ours);
                store.Link(ours.Task.Id, theirs.Id, theirs.Fields, theirs.ListId);
            }
            else if (!theirs.Fields.Done || theirs.CompletedAt > DateTimeOffset.Now - OldDone)
            {
                store.Import(theirs);
            }
        }

        // Unfinished tasks that Google no longer lists were deleted or moved to a list we did not look at.
        foreach (var row in known.Values)
            if (row.Base is { Done: false } && found.ContainsKey(row.BaseList!)
                && (!remote.TryGetValue(row.RemoteId!, out var theirs) || theirs.Deleted))
                RemoteDeleted(row);

        // Whatever is still unanswered never reached Google.
        foreach (var row in unanswered)
        {
            if (row.DeleteFinal) store.Remove(row.Task.Id);
            else store.Unlink(row.Task.Id);
        }

        MergeParents(remote);
        foreach (var (listId, tasks) in found)
        {
            Reorder(listId, tasks, earlier);
            if (tasks.Count == 0) continue;
            var newest = tasks.Max(t => t.Updated);
            if (store.GetSyncLists().Single(l => l.Id == listId).Updated is not { } last || newest > last)
                store.SetListUpdated(listId, newest);
        }
    }

    private void RemoteDeleted(SyncRow row)
    {
        if (row.Changed && !row.Deleted) store.Unlink(row.Task.Id); // edited here: send it again rather than lose it
        else store.Remove(row.Task.Id);
    }

    private void MergeTask(SyncRow mine, RemoteTask remote)
    {
        var (ours, was, theirs) = (mine.Fields, mine.Base!, remote.Fields);
        var task = mine.Task;
        if (!mine.ListChanged && task.ListId != remote.ListId) store.SetList(task.Id, remote.ListId);
        if (mine.Deleted)
        {
            // It is going away; just remember where to delete it.
            if (mine.BaseList != remote.ListId) store.Link(task.Id, remote.Id, was, remote.ListId);
            return;
        }

        if (ours.Title == was.Title) task.Title = theirs.Title;
        if (ours.Notes == was.Notes) task.Notes = theirs.Notes;
        if (ours.Due == was.Due) task.Due = theirs.Due;
        if (ours.Done == was.Done && ours.Done != theirs.Done)
            task.CompletedAt = theirs.Done ? remote.CompletedAt ?? DateTimeOffset.Now : null;

        if (TaskFields.Of(task) != ours) store.Update(task);
        if (theirs != was || mine.BaseList != remote.ListId) store.Link(task.Id, remote.Id, theirs, remote.ListId);
    }

    /// <summary>Takes over who is whose subtask, except for tasks that were moved here.</summary>
    private void MergeParents(Dictionary<string, RemoteTask> remote)
    {
        var rows = store.GetSyncRows();
        var byRemoteId = rows.Where(r => r.RemoteId is not null).ToDictionary(r => r.RemoteId!, r => r.Task.Id);
        var parents = rows.ToDictionary(r => r.Task.Id, r => r.Task.ParentId);
        foreach (var row in rows.Where(r => r.RemoteId is not null && r.Moved == 0))
            if (remote.TryGetValue(row.RemoteId!, out var theirs) && !theirs.Deleted)
                parents[row.Task.Id] = TopParent(theirs, remote) is { } id ? byRemoteId.GetValueOrDefault(id) : null;

        // Both sides together may ask for something impossible; then the task moved here stands on its own.
        var lists = rows.ToDictionary(r => r.Task.Id, r => r.Task.ListId);
        foreach (var row in rows.OrderBy(r => r.Moved == 0))
        {
            var id = row.Task.Id;
            if (parents[id] is { } parent
                && (parent == id || !parents.TryGetValue(parent, out var above) || above is not null || lists[parent] != lists[id]))
                parents[id] = null;
            if (parents[id] != row.Task.ParentId) store.SetParent(id, parents[id]);
        }
    }

    /// <summary>Google can hold deeper levels than the one we show, so those are joined to the topmost task.</summary>
    private static string? TopParent(RemoteTask task, Dictionary<string, RemoteTask> remote)
    {
        var parent = task.Parent;
        for (var depth = 0; depth < 100 && parent is not null
             && remote.TryGetValue(parent, out var above) && above.Parent is not null; depth++)
            parent = above.Parent;
        return parent;
    }

    /// <summary>For each task moved here: the siblings above it, nearest first.</summary>
    private static List<(string Id, List<string> Above)> EarlierSiblings(IReadOnlyList<SyncRow> rows)
    {
        var moved = rows.Where(r => r.Moved > 0).Select(r => r.Task.Id).ToHashSet();
        var result = new List<(string, List<string>)>();
        foreach (var list in rows.Where(r => !r.Task.IsCompleted).Select(r => r.Task).GroupBy(t => t.ListId))
        {
            var order = TaskOrder.Arrange(list);
            for (var i = 0; i < order.Count; i++)
                if (moved.Contains(order[i].Id))
                    result.Add((order[i].Id, order.Take(i).Where(t => t.ParentId == order[i].ParentId).Select(t => t.Id).Reverse().ToList()));
        }
        return result;
    }

    /// <summary>Google's order first, then tasks it has not received yet. Tasks moved here stay below the one they were put under.</summary>
    private void Reorder(string listId, List<RemoteTask> remote, List<(string Id, List<string> Above)> moved)
    {
        var place = InListOrder(remote).Select((t, i) => (t.Id, i)).ToDictionary(x => x.Id, x => x.i);
        var rows = store.GetSyncRows().Where(r => r.Task.ListId == listId).ToList();
        var movedIds = moved.Select(m => m.Id).ToHashSet();
        var order = rows.Where(r => !r.Task.IsCompleted && !movedIds.Contains(r.Task.Id))
            .OrderBy(r => r.RemoteId is not null && place.TryGetValue(r.RemoteId, out var i) ? i : int.MaxValue)
            .Select(r => r.Task).ToList();
        foreach (var (id, above) in moved)
        {
            if (rows.Find(r => r.Task.Id == id) is not { Task: { IsCompleted: false } task }) continue;
            var before = above.Select(a => order.FindIndex(t => t.Id == a)).FirstOrDefault(i => i >= 0, -1);
            order.Insert(before + 1, task);
        }

        var was = rows.ToDictionary(r => r.Task.Id, r => r.Task.SortOrder);
        for (var i = 0; i < order.Count; i++)
            order[i].SortOrder = i;
        var next = 1;
        foreach (var task in TaskOrder.Arrange(order).Concat(rows.Select(r => r.Task).Where(t => t.IsCompleted)))
        {
            if (was[task.Id] != next) store.SetSortOrder(task.Id, next);
            next++;
        }
    }

    private static List<RemoteTask> InListOrder(List<RemoteTask> all)
    {
        var tasks = all.Where(t => !t.Deleted && !t.Fields.Done).OrderBy(t => t.Position, StringComparer.Ordinal).ToList();
        var ids = tasks.Select(t => t.Id).ToHashSet();
        var children = tasks.ToLookup(t => t.Parent is not null && ids.Contains(t.Parent) ? t.Parent : "");
        var order = new List<RemoteTask>();
        void Walk(string parent)
        {
            foreach (var task in children[parent])
            {
                order.Add(task);
                Walk(task.Id);
            }
        }
        Walk("");
        return order;
    }

    // ---- Sending ----

    private async Task<int> PushAsync(ITasksApi api, CancellationToken ct)
    {
        var refused = await PushListsAsync(api, ct);
        // Read again each time: the person may have changed something while we waited for Google.
        string? Remote(string? listId) => store.GetSyncLists().FirstOrDefault(l => l.Id == listId)?.RemoteId;

        // To another list: subtasks first, so it does not matter whether Google takes them along with their parent.
        foreach (var id in store.GetSyncRows().Where(r => r.RemoteId is not null).OrderBy(r => r.Task.ParentId is null)
                     .Select(r => r.Task.Id).ToList())
        {
            if (store.GetSyncRow(id) is not { RemoteId: not null, Deleted: false, ListChanged: true } row) continue;
            if (Remote(row.BaseList) is not { } from || Remote(row.Task.ListId) is not { } to) continue;
            try
            {
                var newId = await api.MoveToListAsync(from, row.RemoteId, to, ct);
                store.Link(id, newId, row.Base!, row.Task.ListId);
            }
            catch (TasksApiException e) when (e.IsMissing)
            {
                // The next sync finds out where it went.
            }
            catch (TasksApiException e) when (e.IsRejected)
            {
                refused++;
                var oldList = store.GetSyncLists().First(l => l.Id == row.BaseList);
                if (oldList.Deleted) store.Unlink(id); // about to disappear there, so send it as new
                else store.ForgetMoves(id);
            }
        }

        // Top to bottom, so the task above is already in its place.
        foreach (var list in store.GetSyncLists().Where(l => !l.Deleted))
        {
            var rows = store.GetSyncRows().Where(r => r.Task.ListId == list.Id && !r.Deleted).Select(r => r.Task).ToList();
            foreach (var task in TaskOrder.Arrange(rows.Where(t => !t.IsCompleted)).Concat(rows.Where(t => t.IsCompleted)))
            {
                if (Remote(list.Id) is not { } listId) break;
                if (store.GetSyncRow(task.Id) is { Deleted: false } row && row.Task.ListId == list.Id && row.Unsent)
                    refused += await PushTaskAsync(api, listId, row, ct);
            }
        }

        // Deletes go last, so a new task is never placed after one that has just gone.
        foreach (var id in store.GetSyncRows().Where(r => r.DeleteFinal).OrderBy(r => r.Task.ParentId is null).Select(r => r.Task.Id).ToList())
        {
            if (store.GetSyncRow(id) is not { DeleteFinal: true } row) continue;
            try
            {
                if (row.RemoteId is not null && Remote(row.BaseList) is { } listId) await api.DeleteAsync(listId, row.RemoteId, ct);
                store.Remove(id);
            }
            catch (TasksApiException e) when (e.IsMissing)
            {
                store.Remove(id);
            }
            catch (TasksApiException e) when (e.IsRejected)
            {
                refused++;
            }
        }

        foreach (var list in store.GetSyncLists().Where(l => l.Deleted))
        {
            // Never delete a list while a task we still want is waiting to leave it.
            if (store.GetSyncRows().Any(r => r.BaseList == list.Id)) continue;
            try
            {
                if (list.RemoteId is not null) await api.DeleteListAsync(list.RemoteId, ct);
                store.RemoveList(list.Id);
            }
            catch (TasksApiException e) when (e.IsMissing)
            {
                store.RemoveList(list.Id);
            }
            catch (TasksApiException e) when (e.IsRejected)
            {
                refused++;
            }
        }
        return refused;
    }

    private async Task<int> PushListsAsync(ITasksApi api, CancellationToken ct)
    {
        var refused = 0;
        foreach (var id in store.GetSyncLists().Select(l => l.Id).ToList())
        {
            if (store.GetSyncLists().FirstOrDefault(l => l.Id == id) is not { Deleted: false } list) continue;
            try
            {
                if (list.RemoteId is null)
                {
                    store.StartCreateList(id, list.Title);
                    store.LinkList(id, await api.InsertListAsync(list.Title, ct), list.Title);
                }
                else if (list.Title != list.BaseTitle)
                {
                    await api.RenameListAsync(list.RemoteId, list.Title, ct);
                    store.LinkList(id, list.RemoteId, list.Title);
                }
            }
            catch (TasksApiException e)
            {
                if (list.RemoteId is null && (int)e.Status < 500) store.UnlinkList(id);
                if (e.IsRejected) refused++;
                else throw;
            }
        }
        return refused;
    }

    private async Task<int> PushTaskAsync(ITasksApi api, string listId, SyncRow row, CancellationToken ct)
    {
        var id = row.Task.Id;
        try
        {
            if (row.RemoteId is null)
            {
                var (parent, previous, waiting) = PlaceOf(row);
                store.StartCreate(id, row.Fields, row.Task.ListId);
                var newId = await api.InsertAsync(listId, row.Fields, row.Task.CompletedAt, parent, previous, ct);
                store.Link(id, newId, row.Fields, row.Task.ListId);
                store.MoveSent(id, row.Moved);
                if (waiting) store.MarkMoved(id); // nest it once the parent is there
                return 0;
            }
            if (row.Fields != row.Base)
            {
                await api.PatchAsync(listId, row.RemoteId, row.Base!, row.Fields, row.Task.CompletedAt, ct);
                store.Link(id, row.RemoteId, row.Fields, row.Task.ListId);
            }
        }
        catch (TasksApiException e)
        {
            // A clear "no" means nothing was created. After a server error we can't be sure.
            if (row.RemoteId is null && (int)e.Status < 500) store.Unlink(id);
            if (row.RemoteId is not null && e.IsMissing)
            {
                // The next sync finds out where it went, or that it is really gone. It can't tell for old finished tasks.
                if (row.Base!.Done) store.Unlink(id);
            }
            else if (e.IsRejected) return 1;
            else throw;
            return 0;
        }

        if (store.GetSyncRow(id) is not { Moved: > 0, RemoteId: not null, ListChanged: false } moved) return 0;
        var place = PlaceOf(moved);
        if (place.Waiting) return 0;
        try
        {
            await api.MoveAsync(listId, moved.RemoteId, place.Parent, place.Previous, ct);
            store.MoveSent(id, moved.Moved);
            return 0;
        }
        catch (TasksApiException e) when (e.IsRejected)
        {
            // For example, Google does not allow a repeating task to be a subtask.
            store.ForgetMoves(id);
            return e.IsMissing ? 0 : 1;
        }
    }

    /// <summary>The parent and the sibling above, as far as Google knows them. Waiting means the parent still has to arrive there.</summary>
    private (string? Parent, string? Previous, bool Waiting) PlaceOf(SyncRow row)
    {
        var rows = store.GetSyncRows().Where(r => r.Task.ListId == row.Task.ListId).ToDictionary(r => r.Task.Id);
        // Google may hide finished tasks, and refuses to put anything under a hidden one.
        var above = row.Task.ParentId is { } id && rows.TryGetValue(id, out var p) && !p.Task.IsCompleted ? p : null;
        if (above is not null && (above.RemoteId is null || above.ListChanged)) return (null, null, true);
        if (row.Task.IsCompleted) return (above?.RemoteId, null, false);

        string? previous = null;
        foreach (var task in TaskOrder.Arrange(rows.Values.Where(r => !r.Task.IsCompleted && !r.Deleted).Select(r => r.Task)))
        {
            if (task.Id == row.Task.Id) break;
            if (task.ParentId == above?.Task.Id && rows[task.Id] is { RemoteId: { } known, ListChanged: false }) previous = known;
        }
        return (above?.RemoteId, previous, false);
    }
}
