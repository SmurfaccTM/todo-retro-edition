using System.Collections.ObjectModel;
using System.Windows.Threading;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using RetroTodo.Core;

namespace RetroTodo.App.Note;

public sealed partial class NoteViewModel : ObservableObject
{
    private static readonly TimeSpan StrikeTime = TimeSpan.FromMilliseconds(800);
    private readonly TaskStore _store;
    private readonly DispatcherTimer _undoTimer = new() { Interval = TimeSpan.FromSeconds(5) };
    private readonly DispatcherTimer _midnightTimer = new() { Interval = TimeSpan.FromMinutes(1) };
    private DateTime _today = DateTime.Today;
    private TaskRowViewModel? _deleted;

    public NoteViewModel(TaskStore store)
    {
        _store = store;
        foreach (var task in store.GetTasks())
            Insert(new TaskRowViewModel(task, this));

        _undoTimer.Tick += (_, _) => ForgetDeleted();
        _midnightTimer.Tick += (_, _) => RefreshAfterMidnight();
        _midnightTimer.Start();
    }

    public ObservableCollection<TaskRowViewModel> Active { get; } = [];

    public ObservableCollection<TaskRowViewModel> Done { get; } = [];

    [ObservableProperty]
    public partial string NewTitle { get; set; } = "";

    [ObservableProperty]
    public partial bool IsDoneExpanded { get; set; }

    public bool HasDone => Done.Count > 0;

    public string DoneHeader => $"Done ({Done.Count})";

    public bool CanUndo => _deleted is not null;

    public string UndoText => _deleted is null ? "" : $"Threw away \u201C{_deleted.Title}\u201D";

    public event Action<TaskRowViewModel>? Added;

    public void Save(TaskItem task) => _store.Update(task);

    [RelayCommand]
    private void Add()
    {
        if (string.IsNullOrWhiteSpace(NewTitle)) return;
        var row = new TaskRowViewModel(_store.Add(NewTitle), this);
        NewTitle = "";
        Insert(row);
        Added?.Invoke(row);
    }

    [RelayCommand]
    private void ToggleDone() => IsDoneExpanded = !IsDoneExpanded;

    public void Delete(TaskRowViewModel row)
    {
        _store.Delete(row.Task.Id);
        Remove(row);
        _deleted = row;
        _undoTimer.Stop();
        _undoTimer.Start();
        NotifyUndo();
    }

    [RelayCommand]
    private void Undo()
    {
        if (_deleted is not { } row) return;
        _store.Restore(row.Task.Id);
        Insert(row);
        ForgetDeleted();
    }

    public async void OnDoneChanged(TaskRowViewModel row)
    {
        if (row.IsDone)
            await Task.Delay(StrikeTime); // let the pen finish striking it out
        var belongs = row.IsDone ? Done : Active;
        // It may have been unticked, moved or deleted during the wait.
        if (belongs.Contains(row) || !(Active.Contains(row) || Done.Contains(row))) return;
        Remove(row);
        row.IsExpanded = false;
        Insert(row);
    }

    private void Insert(TaskRowViewModel row)
    {
        var list = row.IsDone ? Done : Active;
        var index = 0;
        while (index < list.Count && list[index].Task.SortOrder <= row.Task.SortOrder)
            index++;
        list.Insert(index, row);
        NotifyDone();
    }

    private void Remove(TaskRowViewModel row)
    {
        if (!Active.Remove(row)) Done.Remove(row);
        NotifyDone();
    }

    private void ForgetDeleted()
    {
        _undoTimer.Stop();
        _deleted = null;
        NotifyUndo();
    }

    private void RefreshAfterMidnight()
    {
        if (_today == DateTime.Today) return;
        _today = DateTime.Today;
        foreach (var row in Active.Concat(Done))
            row.RefreshDue();
    }

    private void NotifyDone()
    {
        OnPropertyChanged(nameof(HasDone));
        OnPropertyChanged(nameof(DoneHeader));
    }

    private void NotifyUndo()
    {
        OnPropertyChanged(nameof(CanUndo));
        OnPropertyChanged(nameof(UndoText));
    }
}
