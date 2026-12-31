using System.Net;
using RetroTodo.Core;

namespace RetroTodo.Core.Tests;

public sealed class SyncTests : IDisposable
{
    private readonly string _dir = Path.Combine(Path.GetTempPath(), "retrotodo-" + Guid.NewGuid().ToString("N"));
    private readonly TaskStore _store;
    private readonly FakeGoogle _google = new();
    private string _list = "list";

    public SyncTests() => _store = new TaskStore(Path.Combine(_dir, "tasks.db"));

    public void Dispose()
    {
        _store.Dispose();
        Directory.Delete(_dir, true);
    }

    private Task<int> Sync(Action? merged = null) => new SyncEngine(_store).SyncAsync(_google, _list, merged ?? (() => { }));

    private string[] Local => _store.GetTasks().Select(t => t.Title).ToArray();
    private string[] Remote => _google.Live.Select(t => t.Fields.Title).ToArray();


    private TaskItem Edit(string title, Action<TaskItem> change)
    {
        var task = _store.GetTasks().Single(t => t.Title == title);
        change(task);
        _store.Update(task);
        return task;
    }

    [Fact]
    public async Task First_sync_combines_both_sides_in_order()
    {
        _google.Add("g1");
        _google.Add("g2");
        _store.Add("mine 1");
        _store.Add("mine 2");
        await Sync();
        Assert.Equal(["g1", "g2", "mine 1", "mine 2"], Local);
        Assert.Equal(Local, Remote);
        await Sync();
        Assert.Equal(Local, Remote);
        Assert.Equal(2, _google.Inserts);
        Assert.Equal(0, _google.Patches);
    }

    [Fact]
    public async Task Local_changes_reach_google()
    {
        _store.Add("a");
        _store.Add("b");
        await Sync();
        Edit("a", t => { t.Title = "A"; t.Notes = "n"; t.Due = new DateOnly(2027, 1, 2); t.CompletedAt = DateTimeOffset.Now; });
        var b = _store.GetTasks().Single(t => t.Title == "b");
        _store.Delete(b.Id);
        await Sync();
        Assert.Equal(new TaskFields("A", "n", new DateOnly(2027, 1, 2), true), _google.Live[0].Fields);
        Assert.Equal(["A", "b"], Remote); // can still be undone
        _store.FinishDelete(b.Id);
        await Sync();
        Assert.Equal(["A"], Remote);
        Assert.Single(_store.GetSyncRows());
    }

    [Fact]
    public async Task Google_changes_reach_the_note()
    {
        _google.Add("a");
        _google.Add("b");
        await Sync();
        _google.Edit("a", f => f with { Title = "A", Done = true });
        _google.Delete("b");
        _google.Add("c");
        await Sync();
        Assert.Equal(["A", "c"], Local.Order(StringComparer.Ordinal));
        Assert.True(_store.GetTasks().Single(t => t.Title == "A").IsCompleted);
        _google.Edit("A", f => f with { Done = false });
        await Sync();
        Assert.False(_store.GetTasks().Single(t => t.Title == "A").IsCompleted);
    }

    [Fact]
    public async Task Edits_on_both_sides_are_combined_and_ours_wins_the_same_field()
    {
        _google.Add("a");
        await Sync();
        Edit("a", t => { t.Title = "ours"; t.Due = new DateOnly(2027, 1, 2); });
        _google.Edit("a", f => f with { Title = "theirs", Notes = "their note" });
        await Sync();
        var expected = new TaskFields("ours", "their note", new DateOnly(2027, 1, 2), false);
        Assert.Equal(expected, TaskFields.Of(Assert.Single(_store.GetTasks())));
        Assert.Equal(expected, Assert.Single(_google.Live).Fields);
    }

    [Fact]
    public async Task Edited_here_but_deleted_in_google_is_sent_again()
    {
        _google.Add("a");
        _google.Add("b");
        await Sync();
        Edit("a", t => t.Notes = "important");
        _google.Delete("a");
        _google.Delete("b");
        await Sync();
        Assert.Equal(["a"], Local);
        Assert.Equal("important", Assert.Single(_google.Live).Fields.Notes);
    }

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public async Task Lost_answer_never_duplicates_a_new_task(bool arrived)
    {
        _store.Add("a");
        _google.LoseNextInsertAnswer = true;
        _google.LostInsertArrives = arrived;
        await Assert.ThrowsAsync<HttpRequestException>(() => Sync());
        Edit("a", t => t.Title = "a, edited meanwhile");
        await Sync();
        Assert.Equal(["a, edited meanwhile"], Local);
        Assert.Equal(Local, Remote);
    }

    [Fact]
    public async Task Task_deleted_after_a_lost_answer_does_not_come_back()
    {
        var a = _store.Add("a");
        _google.LoseNextInsertAnswer = _google.LostInsertArrives = true;
        await Assert.ThrowsAsync<HttpRequestException>(() => Sync());
        _store.Delete(a.Id);
        _store.FinishDelete(a.Id);
        await Sync();
        Assert.Empty(Local);
        Assert.Empty(Remote);
    }

    [Fact]
    public async Task Edit_made_while_waiting_for_google_is_not_lost()
    {
        _store.Add("a");
        _google.DuringInsert = () => Edit("a", t => t.Title = "newer");
        await Sync();
        Assert.Equal(["newer"], Local);
        await Sync();
        Assert.Equal(["newer"], Remote);
    }

    [Fact]
    public async Task One_refused_task_does_not_block_the_rest()
    {
        _store.Add("bad");
        _store.Add("good");
        _google.Refuse = "bad";
        Assert.Equal(1, await Sync());
        Assert.Equal(["good"], Remote);
        Assert.Contains("bad", Local);
        _google.Refuse = null;
        Assert.Equal(0, await Sync());
        Assert.Contains("bad", Remote);
    }

    [Fact]
    public async Task Moved_to_another_list_disappears_and_order_follows_google()
    {
        _google.Add("a");
        _google.Add("b");
        _google.Add("c");
        await Sync();
        _google.Vanish("b");
        _google.Put("c");
        await Sync();
        Assert.Equal(["c", "a"], Local);
    }

    [Fact]
    public async Task Subtasks_follow_their_parent()
    {
        var parent = _google.Add("parent");
        _google.Add("next");
        _google.Add("child", parent);
        await Sync();
        Assert.Equal(["parent", "child", "next"], Local);
    }

    [Fact]
    public async Task Long_finished_tasks_are_not_imported()
    {
        _google.Add("old");
        _google.Add("recent");
        _google.Edit("old", f => f with { Done = true }, DateTimeOffset.Now.AddDays(-90));
        _google.Edit("recent", f => f with { Done = true }, DateTimeOffset.Now.AddDays(-2));
        await Sync();
        Assert.Equal(["recent"], Local);
    }

    [Fact]
    public async Task Another_account_never_receives_the_first_ones_tasks()
    {
        _google.Add("private");
        await Sync();
        _google.Clear();
        _list = "other list";
        _google.Lists = [new(_list, "Moji zadaci")];
        _google.Add("other account", null, _list);
        _store.Add("unsent");
        await Sync();
        Assert.Equal(["other account", "unsent"], Local);
        Assert.Equal(Local, Remote);
    }

    [Fact]
    public async Task Untitled_google_tasks_are_accepted()
    {
        _google.Add("");
        await Sync();
        Assert.Equal([""], Local);
    }
}
