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
    public void Purge_removes_only_deleted_tasks()
    {
        _store.Add("keep");
        var gone = _store.Add("gone");
        _store.Delete(gone.Id);
        Assert.Equal(1, _store.PurgeDeleted());
        _store.Restore(gone.Id);
        Assert.Equal("keep", Assert.Single(_store.GetTasks()).Title);
    }

    [Fact]
    public void Blank_titles_are_rejected()
    {
        Assert.ThrowsAny<ArgumentException>(() => _store.Add("   "));
        var task = _store.Add("ok");
        task.Title = " ";
        Assert.ThrowsAny<ArgumentException>(() => _store.Update(task));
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
}
