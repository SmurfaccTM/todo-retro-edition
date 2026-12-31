using System.Collections.ObjectModel;
using System.Globalization;
using System.Windows.Threading;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using RetroTodo.Core;

namespace RetroTodo.App.Note;

public enum ViewKind { List, Today, Overdue }

/// <summary>What the note shows: one list, or a selection from all of them.</summary>
public readonly record struct NoteView(ViewKind Kind, string ListId)
{
    public static NoteView Of(string listId) => new(ViewKind.List, listId);
    public static readonly NoteView Today = new(ViewKind.Today, TaskList.Default);
    public static readonly NoteView Overdue = new(ViewKind.Overdue, TaskList.Default);
}

public sealed partial class NoteViewModel : ObservableObject
{
    private const string ViewKey = "note.view";
    private static readonly TimeSpan StrikeTime = TimeSpan.FromMilliseconds(800);
    private readonly TaskStore _store;
    private readonly DispatcherTimer _undoTimer = new() { Interval = TimeSpan.FromSeconds(5) };
    private readonly DispatcherTimer _midnightTimer = new() { Interval = TimeSpan.FromMinutes(1) };
    private readonly Dictionary<string, TaskRowViewModel> _rows = [];
    private DateTime _today = DateTime.Today;
    private List<TaskRowViewModel> _deleted = [];
    private string? _renaming;

    public NoteViewModel(TaskStore store)
    {
        _store = store;
        View = store.GetSetting(ViewKey) switch
        {
            "today" => NoteView.Today,
            "overdue" => NoteView.Overdue,
            { Length: > 0 } listId => NoteView.Of(listId),
            _ => NoteView.Of(TaskList.Default),
        };
        Reload();

        _undoTimer.Tick += (_, _) => ForgetDeleted();
        _midnightTimer.Tick += (_, _) => RefreshAfterMidnight();
        _midnightTimer.Start();
    }

    /// <summary>The unfinished tasks in view.</summary>
    public ObservableCollection<TaskRowViewModel> Active { get; } = [];

    public ObservableCollection<TaskRowViewModel> Done { get; } = [];

    public IReadOnlyList<TaskList> Lists { get; private set; } = [];

    public NoteView View { get; private set; }

    public string ViewTitle => View.Kind switch
    {
        ViewKind.Today => "Today",
        ViewKind.Overdue => "Overdue",
        _ => ListTitle(View.ListId),
    };

    [ObservableProperty]
    public partial string NewTitle { get; set; } = "";

    [ObservableProperty]
    public partial bool IsDoneExpanded { get; set; }

    [ObservableProperty]
    public partial bool IsSearching { get; set; }

    [ObservableProperty]
    public partial string SearchText { get; set; } = "";

    /// <summary>The list's name is being written in the header.</summary>
    [ObservableProperty]
    public partial bool IsNaming { get; private set; }

    [ObservableProperty]
    public partial string NameText { get; set; } = "";

    /// <summary>Tasks only have an order of their own inside a list.</summary>
    public bool CanReorder => View.Kind == ViewKind.List && !IsSearching;

    /// <summary>A new task would not show up among overdue tasks or search results.</summary>
    public bool CanAdd => View.Kind != ViewKind.Overdue && !IsSearching;

    public bool HasDone => Done.Count > 0;

    public string DoneHeader => $"Done ({Done.Count})";

    public string EmptyText => Active.Count + Done.Count > 0 || CanReorder ? ""
        : IsSearching ? (SearchText.Trim().Length == 0 ? "" : "No match in any list")
        : View.Kind == ViewKind.Today ? "Nothing due today" : "Nothing overdue";

    public bool CanUndo => _deleted.Count > 0;

    public string UndoText => _deleted switch
    {
        [] => "",
        [var one] => $"Threw away \u201C{one.Title}\u201D",
        [var first, .. var rest] => $"Threw away \u201C{first.Title}\u201D and {rest.Count} subtask{(rest.Count == 1 ? "" : "s")}",
    };

    public event Action<TaskRowViewModel>? Added;

    /// <summary>The person changed something that Google should hear about.</summary>
    public event Action? Changed;

    /// <summary>The person switched to another view.</summary>
    public event Action? ViewChanged;

    /// <summary>The person finished a task.</summary>
    public event Action? Ticked;

    public event Action? ThrownAway;

    /// <summary>The rows were worked out again.</summary>
    public event Action? Refreshed;

    public void Save(TaskItem task)
    {
        _store.Update(task);
        RefreshStreak();
        Changed?.Invoke();
    }

    /// <summary>Shows what is in the store after a sync, keeping the rows that are already there.</summary>
    public void Reload()
    {
        Lists = _store.GetLists();
        if (Lists.All(l => l.Id != View.ListId)) View = NoteView.Of(TaskList.Default);
        var tasks = _store.GetTasks();
        foreach (var gone in _rows.Keys.Except(tasks.Select(t => t.Id)).ToList())
            _rows.Remove(gone);
        foreach (var task in tasks)
        {
            if (!_rows.TryGetValue(task.Id, out var row))
            {
                _rows.Add(task.Id, new TaskRowViewModel(task, this));
                continue;
            }
            var wasDone = row.IsDone;
            row.Apply(task);
            if (row.IsDone != wasDone) row.IsPutAway = row.IsDone; // a row still being struck out moves by itself
        }
        Show();
        RefreshStreak();
        OnPropertyChanged(nameof(Lists));
        OnPropertyChanged(nameof(ViewTitle));
    }

    [ObservableProperty]
    public partial Streak Streak { get; private set; }

    private void RefreshStreak() => Streak = Streak.Of(_store.GetDoneDays(), Today);

    // ---- What is in view ----

    /// <summary>Works out the rows for this view, reusing the ones already on the paper.</summary>
    public void Show()
    {
        var query = SearchText.Trim();
        var visible = _rows.Values.Where(r => IsSearching ? Matches(r, query) : InView(r)).ToList();
        var active = visible.Where(r => !r.IsPutAway);
        var ordered = CanReorder
            ? TaskOrder.Arrange(active.Select(r => r.Task)).Select(t => _rows[t.Id]).ToList()
            : ByDate(active);
        foreach (var row in ordered)
            row.IsSubtask = CanReorder && row.Task.ParentId is { } parent && ordered.Any(r => r.Task.Id == parent);
        foreach (var row in ordered)
            row.CanNest = CanReorder && (row.IsSubtask || (row != ordered[0] && CanBeSubtask(row)));
        Fill(Active, ordered);

        var done = visible.Where(r => r.IsPutAway).OrderBy(r => r.Task.SortOrder).ToList();
        foreach (var row in done)
            row.IsSubtask = row.CanNest = false;
        Fill(Done, done);

        foreach (var row in visible)
            row.ListName = CanReorder ? "" : ListTitle(row.Task.ListId);
        OnPropertyChanged(nameof(HasDone));
        OnPropertyChanged(nameof(DoneHeader));
        OnPropertyChanged(nameof(EmptyText));
        Refreshed?.Invoke();
    }

    private List<TaskRowViewModel> ByDate(IEnumerable<TaskRowViewModel> rows) => rows.OrderBy(r => r.Task.Due ?? DateOnly.MaxValue)
        .ThenBy(r => ListIndex(r.Task.ListId)).ThenBy(r => r.Task.SortOrder).ToList();

    private bool InView(TaskRowViewModel row) => View.Kind switch
    {
        ViewKind.Today => row.Task.Due == Today,
        ViewKind.Overdue => IsOverdue(row),
        _ => row.Task.ListId == View.ListId,
    };

    private static bool IsOverdue(TaskRowViewModel row) => row.Task.Due < Today && !row.IsPutAway;

    private bool Matches(TaskRowViewModel row, string query)
    {
        if (row.IsEditing && (Active.Contains(row) || Done.Contains(row))) return true;
        const CompareOptions Loose = CompareOptions.IgnoreCase | CompareOptions.IgnoreNonSpace; // "secer" finds "šećer"
        var compare = CultureInfo.InvariantCulture.CompareInfo; // in Croatian, š is a letter of its own
        return query.Length > 0
            && (compare.IndexOf(row.Task.Title, query, Loose) >= 0 || compare.IndexOf(row.Task.Notes, query, Loose) >= 0);
    }

    private static void Fill(ObservableCollection<TaskRowViewModel> shown, List<TaskRowViewModel> wanted)
    {
        for (var i = shown.Count - 1; i >= 0; i--)
        {
            if (wanted.Contains(shown[i])) continue;
            shown[i].IsEditing = false; // its text box disappears without saying goodbye
            shown.RemoveAt(i);
        }
        for (var i = 0; i < wanted.Count; i++)
        {
            if (i < shown.Count && shown[i] == wanted[i]) continue;
            var at = shown.IndexOf(wanted[i]);
            if (at < 0) shown.Insert(i, wanted[i]);
            else shown.Move(at, i);
        }
    }

    private static DateOnly Today => DateOnly.FromDateTime(DateTime.Now);

    public string ListTitle(string id) => Lists.FirstOrDefault(l => l.Id == id)?.Title ?? "";

    private int ListIndex(string id) => Lists.TakeWhile(l => l.Id != id).Count();

    /// <summary>How many unfinished tasks are due today or overdue, for the menu.</summary>
    public int Count(NoteView view) =>
        _rows.Values.Count(r => !r.IsDone && (view.Kind == ViewKind.Today ? r.Task.Due == Today : IsOverdue(r)));

    public void Open(NoteView view)
    {
        IsSearching = false;
        View = view;
        _store.SetSetting(ViewKey, view.Kind switch { ViewKind.Today => "today", ViewKind.Overdue => "overdue", _ => view.ListId });
        NotifyView();
        ViewChanged?.Invoke();
    }

    partial void OnIsSearchingChanged(bool value)
    {
        SearchText = "";
        NotifyView();
    }

    partial void OnSearchTextChanged(string value) => Show();

    private void NotifyView()
    {
        Show();
        OnPropertyChanged(nameof(ViewTitle));
        OnPropertyChanged(nameof(CanAdd));
        OnPropertyChanged(nameof(CanReorder));
    }

    // ---- Lists ----

    public void StartNewList() => StartNaming(null);

    public void StartRenameList() => StartNaming(View.ListId);

    private void StartNaming(string? listId)
    {
        _renaming = listId;
        NameText = listId is null ? "" : ListTitle(listId);
        IsNaming = true;
    }

    public void FinishNaming(bool save)
    {
        if (!IsNaming) return;
        IsNaming = false;
        var name = NameText.Trim();
        if (!save || name.Length == 0) return;
        if (_renaming is null)
        {
            var list = _store.AddList(name);
            Reload();
            Open(NoteView.Of(list.Id));
        }
        else
        {
            if (name == ListTitle(_renaming)) return;
            _store.RenameList(_renaming, name);
            Reload();
        }
        Changed?.Invoke();
    }

    /// <summary>Deletes the list in view with everything in it.</summary>
    public void DeleteList()
    {
        ForgetDeleted();
        _store.DeleteList(View.ListId);
        Open(NoteView.Of(TaskList.Default));
        Reload();
        Changed?.Invoke();
    }

    public void MoveToList(TaskRowViewModel row, string listId)
    {
        if (row.Task.ListId == listId) return;
        _store.MoveToList(row.Task.Id, listId);
        Reload();
        Changed?.Invoke();
    }

    // ---- Tasks ----

    [RelayCommand]
    private void Add()
    {
        if (!CanAdd || string.IsNullOrWhiteSpace(NewTitle)) return;
        var task = _store.Add(NewTitle, View.ListId, View.Kind == ViewKind.Today ? Today : null);
        var row = new TaskRowViewModel(task, this);
        NewTitle = "";
        _rows.Add(task.Id, row);
        Show();
        Added?.Invoke(row);
        Changed?.Invoke();
    }

    /// <summary>Where quick add writes: the list in view, or the main one.</summary>
    public TaskList QuickAddList => Lists.First(l => l.Id == View.ListId);

    public void QuickAdd(QuickText text)
    {
        var task = _store.Add(text.Title, View.ListId, text.Due ?? (View.Kind == ViewKind.Today ? Today : null));
        if (text.RemindAt is { } at) _store.SetReminder(task.Id, new DateTimeOffset(at));
        Reload();
        Changed?.Invoke();
    }

    /// <summary>Reminders stay on this PC, so Google does not have to hear about this.</summary>
    public void SetReminder(string taskId, DateTimeOffset? at)
    {
        if (!_rows.TryGetValue(taskId, out var row)) return;
        _store.SetReminder(taskId, at);
        row.Task.RemindAt = at;
        row.RefreshDue();
        Show();
    }

    /// <summary>What the card on the Widgets Board shows: the same list or view as the note, also while searching here.</summary>
    public CardContent ForCard()
    {
        var active = _rows.Values.Where(r => InView(r) && !r.IsPutAway);
        var ordered = View.Kind == ViewKind.List
            ? TaskOrder.Arrange(active.Select(r => r.Task)).Select(t => _rows[t.Id]).ToList()
            : ByDate(active);
        var ids = ordered.Select(r => r.Task.Id).ToHashSet();
        return new CardContent(ViewTitle, ordered.Select(r => new CardTask(
            r.Task.Id, r.Title, r.Caption, r.IsUrgent, r.IsDone,
            View.Kind == ViewKind.List && r.Task.ParentId is { } parent && ids.Contains(parent), r.Task.Notes)).ToList(), View.Kind != ViewKind.Overdue);
    }

    /// <summary>Adds a line to a task's notes.</summary>
    public void AddNote(string taskId, string line)
    {
        if (!_rows.TryGetValue(taskId, out var row)) return;
        var notes = row.Task.Notes.TrimEnd();
        row.Notes = notes.Length == 0 ? line.Trim() : notes + "\n" + line.Trim();
    }

    public void Complete(string taskId)
    {
        if (_rows.TryGetValue(taskId, out var row)) row.IsDone = true;
    }

    /// <summary>Makes sure a task is in view.</summary>
    public TaskRowViewModel? Find(string taskId)
    {
        if (!_rows.TryGetValue(taskId, out var row)) return null;
        if (!Active.Contains(row) && !Done.Contains(row)) Open(NoteView.Of(row.Task.ListId));
        return row;
    }

    [RelayCommand]
    private void ToggleDone() => IsDoneExpanded = !IsDoneExpanded;

    private List<TaskRowViewModel> Subtasks(TaskRowViewModel row) =>
        _rows.Values.Where(r => r.Task.ParentId == row.Task.Id).OrderBy(r => r.Task.SortOrder).ToList();

    /// <summary>Deletes a task together with its subtasks.</summary>
    public void Delete(TaskRowViewModel row)
    {
        ForgetDeleted();
        _deleted = [row, .. Subtasks(row)];
        _store.InTransaction(() => _deleted.ForEach(r => _store.Delete(r.Task.Id)));
        _deleted.ForEach(r => _rows.Remove(r.Task.Id));
        Show();
        _undoTimer.Stop();
        _undoTimer.Start();
        NotifyUndo();
        ThrownAway?.Invoke();
    }

    [RelayCommand]
    private void Undo()
    {
        if (!CanUndo) return;
        _undoTimer.Stop();
        foreach (var row in _deleted)
        {
            _store.Restore(row.Task.Id);
            row.IsPutAway = row.IsDone;
            _rows[row.Task.Id] = row;
        }
        _deleted = [];
        NotifyUndo();
        Reload(); // a sync may have changed or removed it since
    }

    public async void OnDoneChanged(TaskRowViewModel row)
    {
        if (row.IsDone)
        {
            Ticked?.Invoke();
            foreach (var subtask in Subtasks(row))
                subtask.IsDone = true;
            await Task.Delay(StrikeTime); // let the pen finish striking it out
        }
        // It may have been unticked or deleted during the wait.
        if (_rows.GetValueOrDefault(row.Task.Id) != row || row.IsPutAway == row.IsDone) return;
        row.IsPutAway = row.IsDone;
        row.IsExpanded = false;
        Show();
    }

    private void ForgetDeleted()
    {
        if (!CanUndo) return;
        _undoTimer.Stop();
        _deleted.ForEach(r => _store.FinishDelete(r.Task.Id));
        _deleted = [];
        NotifyUndo();
        Changed?.Invoke();
    }

    // ---- Order and subtasks ----

    /// <summary>Only one level: a task with subtasks cannot become one itself.</summary>
    public bool CanBeSubtask(TaskRowViewModel row) => Subtasks(row).Count == 0;

    /// <summary>Makes a task the last subtask of the one above it.</summary>
    public bool Indent(TaskRowViewModel row)
    {
        var at = Active.IndexOf(row);
        if (!CanReorder || at < 1 || row.IsSubtask || !CanBeSubtask(row)) return false;
        var above = Active[at - 1];
        var parent = above.IsSubtask ? _rows[above.Task.ParentId!] : above;
        if (parent.IsDone) return false;
        MoveTo(row, parent.Task.Id, above.IsSubtask ? above.Task.Id : null);
        return true;
    }

    /// <summary>Makes a subtask stand on its own, below the task it belonged to.</summary>
    public bool Outdent(TaskRowViewModel row)
    {
        if (!CanReorder || !row.IsSubtask) return false;
        MoveTo(row, null, row.Task.ParentId);
        return true;
    }

    /// <summary>Swaps a task with the one above or below it on the same level.</summary>
    public bool Shift(TaskRowViewModel row, bool up)
    {
        if (!CanReorder) return false;
        var siblings = Active.Where(r => r.IsSubtask == row.IsSubtask && (!row.IsSubtask || r.Task.ParentId == row.Task.ParentId)).ToList();
        var at = siblings.IndexOf(row);
        if (at < 0 || (up ? at == 0 : at == siblings.Count - 1)) return false;
        var previous = up ? siblings.ElementAtOrDefault(at - 2) : siblings[at + 1];
        MoveTo(row, row.IsSubtask ? row.Task.ParentId : null, previous?.Task.Id);
        return true;
    }

    /// <summary>The rows a dragged task can land between: all but itself and its subtasks.</summary>
    public List<TaskRowViewModel> DropRows(TaskRowViewModel dragged) =>
        Active.Where(r => r != dragged && !(r.IsSubtask && r.Task.ParentId == dragged.Task.Id)).ToList();

    public DropPlace DropAt(TaskRowViewModel dragged, int gap, bool wantSub) => TaskOrder.Drop(
        DropRows(dragged).Select(r => (r.Task.Id, r.IsSubtask ? r.Task.ParentId : null)).ToList(), gap, wantSub, CanBeSubtask(dragged));

    public void Drop(TaskRowViewModel dragged, DropPlace place)
    {
        var rows = DropRows(dragged);
        var nowAt = Active.IndexOf(dragged);
        // Dropped where it already was: nothing to tell Google.
        if (rows.Take(place.Gap).SequenceEqual(Active.Take(nowAt)) && place.ParentId == (dragged.IsSubtask ? dragged.Task.ParentId : null)) return;
        MoveTo(dragged, place.ParentId, place.PreviousId);
    }

    private void MoveTo(TaskRowViewModel row, string? parentId, string? previousId)
    {
        _store.Move(row.Task.Id, parentId, previousId);
        Reload();
        Changed?.Invoke();
    }

    private void RefreshAfterMidnight()
    {
        foreach (var row in _rows.Values.Where(r => r.Task.RemindAt is not null))
            row.RefreshDue(); // a reminder that has passed is no longer shown
        if (_today == DateTime.Today) return;
        _today = DateTime.Today;
        foreach (var row in _rows.Values)
            row.RefreshDue();
        Show();
        RefreshStreak();
    }

    private void NotifyUndo()
    {
        OnPropertyChanged(nameof(CanUndo));
        OnPropertyChanged(nameof(UndoText));
    }
}
