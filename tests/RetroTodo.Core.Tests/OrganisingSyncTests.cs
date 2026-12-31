using RetroTodo.Core;

namespace RetroTodo.Core.Tests;

/// <summary>Sync of lists, subtasks and order.</summary>
public sealed class OrganisingSyncTests : IDisposable
{
    private readonly string _dir = Path.Combine(Path.GetTempPath(), "retrotodo-" + Guid.NewGuid().ToString("N"));
    private readonly TaskStore _store;
    private readonly FakeGoogle _google = new();

    public OrganisingSyncTests() => _store = new TaskStore(Path.Combine(_dir, "tasks.db"));

    public void Dispose()
    {
        _store.Dispose();
        Directory.Delete(_dir, true);
    }

    private Task<int> Sync(string? only = null) => new SyncEngine(_store).SyncAsync(_google, "list", () => { }, only);

    private string[] Tree(string list = TaskList.Default) =>
        TaskOrder.Arrange(_store.GetTasks().Where(t => t.ListId == list && !t.IsCompleted))
            .Select(t => (t.ParentId is null ? "" : "-") + t.Title).ToArray();

    private string Id(string title) => _store.GetTasks().Single(t => t.Title == title).Id;
    private string ListId(string title) => _store.GetLists().Single(l => l.Title == title).Id;
    private string RemoteListId(string title) => _google.Lists.Single(l => l.Title == title).Id;
    private void Move(string title, string? parent, string? after) =>
        _store.Move(Id(title), parent is null ? null : Id(parent), after is null ? null : Id(after));

    /// <summary>Both sides agree, and stay that way without any more traffic.</summary>
    private async Task Settled(string[] expected, string list = "My Tasks")
    {
        Assert.Equal(expected, Tree(ListId(list)));
        Assert.Equal(expected, _google.Tree(RemoteListId(list)));
        Assert.DoesNotContain(_store.GetSyncRows(), r => r.Unsent);
        var before = (_google.Inserts, _google.Patches, _google.Moves);
        await Sync();
        Assert.Equal(before, (_google.Inserts, _google.Patches, _google.Moves));
        Assert.Equal(expected, Tree(ListId(list)));
    }

    [Fact]
    public async Task Moves_made_here_reach_google()
    {
        foreach (var t in new[] { "a", "b", "c", "d" }) _google.Add(t);
        await Sync();
        Move("d", null, null);
        Move("c", "a", null);
        await Sync();
        Assert.Equal(2, _google.Moves);
        await Settled(["d", "a", "-c", "b"]);
        Move("c", null, "b");
        Move("b", "d", null);
        await Sync();
        await Settled(["d", "-b", "a", "c"]);
    }

    [Fact]
    public async Task Unsent_tasks_arrive_nested_and_in_order()
    {
        foreach (var t in new[] { "a", "b", "c", "d" }) _store.Add(t);
        Move("d", "b", null);
        Move("c", null, null);
        await Sync();
        await Settled(["c", "a", "b", "-d"]);
    }

    [Fact]
    public async Task Moves_made_in_google_reach_the_note()
    {
        foreach (var t in new[] { "a", "b", "c" }) _google.Add(t);
        await Sync();
        _google.Put("c", parent: "a");
        _google.Put("b");
        await Sync();
        await Settled(["b", "a", "-c"]);
    }

    [Fact]
    public async Task Moves_on_both_sides_are_combined()
    {
        foreach (var t in new[] { "a", "b", "c", "d" }) _google.Add(t);
        await Sync();
        Move("a", null, "c"); // b c a d
        _google.Put("d");     // d a b c
        _google.Edit("a", f => f with { Title = "A" });
        await Sync();
        await Settled(["d", "b", "c", "A"]);
    }

    [Fact]
    public async Task Nesting_each_under_the_other_does_not_lose_tasks()
    {
        _google.Add("a");
        _google.Add("b");
        await Sync();
        Move("a", "b", null);
        _google.Put("b", parent: "a");
        await Sync();
        await Sync();
        Assert.Equal(["a", "b"], Tree().Select(t => t.TrimStart('-')).Order());
        await Settled(Tree());
    }

    [Fact]
    public async Task Deeper_levels_from_google_become_one_level()
    {
        var a = _google.Add("a");
        _google.Add("a11", _google.Add("a1", a));
        _google.Add("b");
        await Sync();
        Assert.Equal(["a", "-a1", "-a11", "b"], Tree());
    }

    [Fact]
    public async Task Google_refusing_to_nest_a_repeating_task_puts_it_back()
    {
        _google.Add("a");
        _google.Add("weekly");
        _google.Repeating = "weekly";
        await Sync();
        Move("weekly", "a", null);
        Assert.Equal(1, await Sync());
        await Sync();
        await Settled(["a", "weekly"]);
    }

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public async Task Deleting_a_task_with_subtasks(bool googleDeletesThemToo)
    {
        _google.DeleteTakesSubtasks = googleDeletesThemToo;
        _google.Add("sub", _google.Add("a"));
        _google.Add("b");
        await Sync();
        foreach (var id in new[] { Id("a"), Id("sub") })
        {
            _store.Delete(id);
            _store.FinishDelete(id);
        }
        Assert.Equal(0, await Sync());
        await Settled(["b"]);
    }

    [Fact]
    public async Task Lists_from_google_appear_with_their_tasks()
    {
        _google.Lists[0] = new("list", "Moji zadaci");
        _google.Lists.Add(new("w", "Work"));
        _google.Add("at home");
        _google.Add("at work", null, "w");
        await Sync();
        Assert.Equal(["Moji zadaci", "Work"], _store.GetLists().Select(l => l.Title));
        await Settled(["at home"], "Moji zadaci");
        await Settled(["at work"], "Work");
    }

    [Fact]
    public async Task Lists_made_renamed_and_deleted_here_reach_google()
    {
        await Sync();
        var list = _store.AddList("Shopping");
        _store.Add("milk", list.Id);
        await Sync();
        await Settled(["milk"], "Shopping");
        _store.RenameList(list.Id, "Food");
        await Sync();
        await Settled(["milk"], "Food");
        _store.DeleteList(list.Id);
        await Sync();
        Assert.Single(_google.Lists);
        Assert.Single(_store.GetSyncLists());
        Assert.Empty(_google.Live);
    }

    [Fact]
    public async Task Lists_renamed_or_deleted_in_google_follow()
    {
        _google.Lists.Add(new("w", "Work"));
        _google.Lists.Add(new("x", "Old"));
        _google.Add("t", null, "w");
        _google.Add("gone", null, "x");
        _google.Add("edited", null, "x");
        await Sync();
        _google.Lists[1] = new("w", "Job");
        await _google.DeleteListAsync("x", default);
        var task = _store.GetTasks().Single(t => t.Title == "edited");
        task.Notes = "important";
        _store.Update(task);
        await Sync();
        await Settled(["t"], "Job");
        await Settled(["edited"], "Old"); // kept, because Google never received the edit
    }

    [Fact]
    public async Task Same_list_made_on_both_sides_is_one_list()
    {
        _store.Add("mine", _store.AddList("Shopping").Id);
        _google.Lists.Add(new("s", "Shopping"));
        _google.Add("theirs", null, "s");
        await Sync();
        Assert.Equal(2, _google.Lists.Count);
        await Settled(["theirs", "mine"], "Shopping");
    }

    [Theory]
    [InlineData(false, false, false)]
    [InlineData(true, false, false)]
    [InlineData(false, true, false)]
    [InlineData(true, true, false)]
    [InlineData(true, false, true)]
    [InlineData(false, false, true)]
    public async Task Moving_a_family_to_another_list(bool takesSubtasks, bool changesId, bool answerLost)
    {
        (_google.ListMoveTakesSubtasks, _google.ListMoveChangesId) = (takesSubtasks, changesId);
        _google.Lists.Add(new("w", "Work"));
        _google.Add("there", null, "w");
        var a = _google.Add("a");
        _google.Add("a1", a);
        _google.Add("a2", a);
        _google.Add("b");
        await Sync();
        _store.MoveToList(Id("a"), ListId("Work"));
        _google.Edit("a", f => f with { Notes = "added in Google" });
        if (answerLost)
        {
            _google.LoseNextListMoveAnswer = true;
            await Assert.ThrowsAsync<HttpRequestException>(() => Sync());
        }
        Assert.Equal(0, await Sync());
        await Settled(["there", "a", "-a1", "-a2"], "Work");
        await Settled(["b"]);
        Assert.Equal("added in Google", _store.GetTasks().Single(t => t.Title == "a").Notes);
        Assert.Equal(5, _google.Live.Length);
    }

    [Fact]
    public async Task Moved_to_another_list_in_google_follows()
    {
        _google.Lists.Add(new("w", "Work"));
        _google.Add("a");
        await Sync();
        _google.Put("a", list: "w");
        await Sync();
        await Settled(["a"], "Work");
        await Settled([]);
    }

    [Fact]
    public async Task Refused_list_move_is_undone()
    {
        _google.Lists.Add(new("w", "Work"));
        _google.Add("weekly");
        _google.Repeating = "weekly";
        await Sync();
        _store.MoveToList(Id("weekly"), ListId("Work"));
        Assert.Equal(1, await Sync());
        await Settled(["weekly"]);
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task Task_rescued_from_a_deleted_list_survives(bool refused)
    {
        _google.Lists.Add(new("w", "Work"));
        _google.Add("keep", null, "w");
        _google.Add("lose", null, "w");
        await Sync();
        if (refused) _google.Repeating = "keep";
        var work = ListId("Work");
        _store.MoveToList(Id("keep"), TaskList.Default);
        _store.DeleteList(work);
        await Sync();
        _google.Repeating = null;
        await Sync();
        await Settled(["keep"]);
        Assert.Single(_google.Lists);
    }

    [Fact]
    public async Task Task_moved_into_a_list_that_is_then_deleted_goes_too()
    {
        _google.Lists.Add(new("w", "Work"));
        _google.Add("a");
        await Sync();
        _store.MoveToList(Id("a"), ListId("Work"));
        _store.DeleteList(ListId("Work"));
        await Sync();
        Assert.Empty(_google.Live);
        await Settled([]);
    }

    [Fact]
    public async Task Looking_at_one_list_saves_requests_but_sends_every_change()
    {
        foreach (var name in new[] { "w", "x", "y" })
        {
            _google.Lists.Add(new(name, name));
            _google.Add("in " + name, null, name);
        }
        await Sync();
        _google.Reads = 0;
        await Sync(ListId("w"));
        Assert.Equal(2, _google.Reads);
        _google.Reads = 0;
        _store.MoveToList(Id("in x"), ListId("y"));
        await Sync(ListId("w"));
        Assert.Equal(6, _google.Reads);
        await Settled(["in y", "in x"], "y");
    }

    [Fact]
    public async Task Move_made_while_waiting_for_google_is_sent_next_time()
    {
        _store.Add("a");
        _store.Add("b");
        _google.DuringInsert = () => Move("a", null, "b");
        await Sync();
        await Sync();
        await Settled(["b", "a"]);
    }

    [Fact]
    public async Task Any_mix_of_changes_on_both_sides_ends_up_the_same()
    {
        // RETROTODO_SEEDS=first,count tries others.
        var seeds = Environment.GetEnvironmentVariable("RETROTODO_SEEDS")?.Split(',').Select(int.Parse).ToArray() ?? [0, 40];
        await Parallel.ForEachAsync(Enumerable.Range(seeds[0], seeds[1]), new ParallelOptions { MaxDegreeOfParallelism = 6 }, async (seed, _) =>
        {
            var random = new Random(seed);
            using var store = new TaskStore(Path.Combine(_dir, $"mix{seed}.db"));
            var google = new FakeGoogle
            {
                ListMoveTakesSubtasks = seed % 2 == 0, ListMoveChangesId = seed % 3 == 0, DeleteTakesSubtasks = seed % 5 < 2,
            };
            google.Lists.Add(new("w", "Work"));
            var engine = new SyncEngine(store);
            var name = 0;
            T? Any<T>(IReadOnlyList<T> from) => from.Count == 0 ? default : from[random.Next(from.Count)];

            void ChangeHere()
            {
                var tasks = store.GetTasks().Where(t => !t.IsCompleted).ToList();
                var lists = store.GetLists();
                if (Any(tasks) is not { } task || random.Next(4) == 0)
                {
                    store.Add("here " + name++, Any(lists)!.Id);
                    return;
                }
                var children = tasks.Where(t => t.ParentId == task.Id).ToList();
                switch (random.Next(6))
                {
                    case 0:
                        task.Title += "!";
                        store.Update(task);
                        break;
                    case 1:
                        foreach (var t in children.Append(task))
                        {
                            t.CompletedAt = DateTimeOffset.Now;
                            store.Update(t);
                        }
                        break;
                    case 2:
                        foreach (var t in store.GetTasks().Where(t => t.ParentId == task.Id).Append(task).ToList())
                        {
                            store.Delete(t.Id);
                            store.FinishDelete(t.Id);
                        }
                        break;
                    case 3:
                        store.MoveToList(task.Id, Any(lists)!.Id);
                        break;
                    default:
                        var rows = TaskOrder.Arrange(tasks.Where(t => t.ListId == task.ListId))
                            .Where(t => t != task && t.ParentId != task.Id).Select(t => (t.Id, t.ParentId)).ToList();
                        var place = TaskOrder.Drop(rows, random.Next(rows.Count + 1), random.Next(2) == 0,
                            store.GetTasks().All(t => t.ParentId != task.Id));
                        store.Move(task.Id, place.ParentId, place.PreviousId);
                        break;
                }
            }

            void ChangeThere()
            {
                var tasks = google.Live.Where(t => !t.Fields.Done).ToList();
                if (Any(tasks) is not { } task || random.Next(4) == 0)
                {
                    google.Add("there " + name++, null, Any(google.Lists)!.Id);
                    return;
                }
                var title = task.Fields.Title;
                var siblings = tasks.Where(t => t.ListId == task.ListId && t != task && t.Parent is null).ToList();
                var free = google.Live.All(t => t.Parent != task.Id);
                switch (random.Next(5))
                {
                    case 0: google.Edit(title, f => f with { Notes = f.Notes + "n" }); break;
                    case 1 when free: google.Edit(title, f => f with { Done = true }); break;
                    case 2 when free: google.Delete(title); break;
                    case 3 when free && Any(siblings) is { } parent: google.Put(title, parent.Fields.Title); break;
                    default: google.Put(title, null, Any(siblings)?.Fields.Title); break;
                }
            }

            void AssertNoDuplicates() => Assert.True(google.Live.GroupBy(t => t.Fields.Title.TrimEnd('!')).All(g => g.Count() == 1),
                $"seed {seed}: {string.Join(" | ", google.Live.Select(t => t.Fields.Title))}\n{string.Join("\n", google.Log.TakeLast(30))}");

            for (var round = 0; round < 12; round++)
            {
                for (var i = random.Next(4); i > 0; i--) ChangeHere();
                for (var i = random.Next(4); i > 0; i--) ChangeThere();
                if (random.Next(3) == 0) google.DuringInsert = ChangeHere;
                await engine.SyncAsync(google, "list", () => { }, random.Next(2) == 0 ? TaskList.Default : null);
                AssertNoDuplicates();
            }
            google.DuringInsert = null;
            for (var i = 0; i < 3; i++) await engine.SyncAsync(google, "list", () => { });

            foreach (var list in store.GetSyncLists())
            {
                var tasks = TaskOrder.Arrange(store.GetTasks().Where(t => t.ListId == list.Id && !t.IsCompleted));
                var here = tasks.Select(t => (tasks.Any(p => p.Id == t.ParentId) ? "-" : "") + t.Title);
                Assert.True(google.Tree(list.RemoteId!).SequenceEqual(here),
                    $"seed {seed}, {list.Title}\nhere:  {string.Join(" | ", here)}\nthere: {string.Join(" | ", google.Tree(list.RemoteId!))}\n"
                    + string.Join("\n", store.GetSyncRows().Select(r => $"{r.Fields} base {r.Base} {r.RemoteId} in {r.BaseList} moved {r.Moved}")) + "\n"
                    + string.Join("\n", google.Log.TakeLast(60)));
            }
            Assert.True(store.GetSyncRows().All(r => !r.Unsent), $"seed {seed} unsent: " + string.Join(" | ", store.GetSyncRows()
                .Where(r => r.Unsent).Select(r => $"{r.Fields} base {r.Base} {r.RemoteId} moved {r.Moved} list {r.Task.ListId}/{r.BaseList} del {r.Deleted}"))
                + "\n" + string.Join("\n", google.Log.TakeLast(16)));
            AssertNoDuplicates();
        });
    }
}
