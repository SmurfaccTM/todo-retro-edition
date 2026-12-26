using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using RetroTodo.Core;

namespace RetroTodo.App.Note;

public sealed partial class TaskRowViewModel(TaskItem task, NoteViewModel note) : ObservableObject
{
    public TaskItem Task { get; } = task;

    [ObservableProperty]
    public partial bool IsExpanded { get; set; }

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
}
