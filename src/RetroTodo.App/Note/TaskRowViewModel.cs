using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using RetroTodo.Core;

namespace RetroTodo.App.Note;

public sealed partial class TaskRowViewModel(TaskItem task, NoteViewModel note) : ObservableObject
{
    private bool _isEditing;

    public TaskItem Task { get; private set; } = task;

    /// <summary>Set while the person is typing in this row, so a sync does not replace the text under them.</summary>
    public bool IsEditing
    {
        get => _isEditing;
        set
        {
            _isEditing = value;
            if (!value) RefreshText();
        }
    }

    /// <summary>Takes over the saved version of this task after a sync.</summary>
    public void Apply(TaskItem saved)
    {
        Task = saved;
        if (!IsEditing) RefreshText();
        OnPropertyChanged(nameof(IsDone));
        RefreshDue();
    }

    private void RefreshText()
    {
        OnPropertyChanged(nameof(Title));
        OnPropertyChanged(nameof(Notes));
        OnPropertyChanged(nameof(HasNotes));
    }

    [ObservableProperty]
    public partial bool IsExpanded { get; set; }

    /// <summary>Shown indented below its parent.</summary>
    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(NestText))]
    public partial bool IsSubtask { get; set; }

    /// <summary>It can become a subtask, or stop being one.</summary>
    [ObservableProperty]
    public partial bool CanNest { get; set; }

    /// <summary>In the Done section. Follows <see cref="IsDone"/> once the pen has struck it out.</summary>
    public bool IsPutAway { get; set; } = task.IsCompleted;

    /// <summary>Which list it is in, when the view mixes several.</summary>
    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(Caption), nameof(HasCaption))]
    public partial string ListName { get; set; } = "";

    /// <summary>The small line below the title.</summary>
    public string Caption => string.Join(" \u00B7 ", new[] { DueText, ListName }.Where(t => t.Length > 0));

    public bool HasCaption => Caption.Length > 0;

    public string NestText => IsSubtask ? "Make it a main task" : "Make it a subtask";

    public string Title
    {
        get => Task.Title;
        set
        {
            var title = value.Trim();
            // An emptied title goes back to what it was; deleting is a separate, undoable action.
            if (title.Length > 0 && title != Task.Title)
            {
                Task.Title = title;
                note.Save(Task);
            }
            OnPropertyChanged();
        }
    }

    public string Notes
    {
        get => Task.Notes;
        set
        {
            if (value == Task.Notes) return;
            Task.Notes = value;
            note.Save(Task);
            OnPropertyChanged();
            OnPropertyChanged(nameof(HasNotes));
        }
    }

    public DateTime? Due
    {
        get => Task.Due?.ToDateTime(TimeOnly.MinValue);
        set
        {
            DateOnly? due = value is { } d ? DateOnly.FromDateTime(d) : null;
            if (due == Task.Due) return;
            Task.Due = due;
            note.Save(Task);
            RefreshDue();
            note.Show(); // it may enter or leave the Today view
        }
    }

    public bool IsDone
    {
        get => Task.IsCompleted;
        set
        {
            if (value == Task.IsCompleted) return;
            Task.CompletedAt = value ? DateTimeOffset.Now : null;
            note.Save(Task);
            RefreshDue();
            OnPropertyChanged();
            note.OnDoneChanged(this);
        }
    }

    public bool HasNotes => Task.Notes.Trim().Length > 0;

    public bool HasDue => Task.Due is not null;

    public string DueText => Task.Due is { } due ? DueLabel.For(due, Today) : "";

    public bool IsUrgent => !IsDone && Task.Due <= Today;

    private static DateOnly Today => DateOnly.FromDateTime(DateTime.Now);

    public void RefreshDue()
    {
        OnPropertyChanged(nameof(Due));
        OnPropertyChanged(nameof(HasDue));
        OnPropertyChanged(nameof(DueText));
        OnPropertyChanged(nameof(Caption));
        OnPropertyChanged(nameof(HasCaption));
        OnPropertyChanged(nameof(IsUrgent));
    }

    [RelayCommand]
    private void SetToday() => Due = DateTime.Today;

    [RelayCommand]
    private void SetTomorrow() => Due = DateTime.Today.AddDays(1);

    [RelayCommand]
    private void ClearDue() => Due = null;

    [RelayCommand]
    private void Delete() => note.Delete(this);

    [RelayCommand]
    private void ToggleNesting()
    {
        if (!note.Outdent(this)) note.Indent(this);
    }
}
