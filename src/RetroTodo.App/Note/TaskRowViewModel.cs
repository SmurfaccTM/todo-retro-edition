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
        OnPropertyChanged(nameof(NotesPreview));
        OnPropertyChanged(nameof(HasSummary));
    }

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(NotesPreview), nameof(HasSummary))]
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
    [NotifyPropertyChangedFor(nameof(Caption), nameof(NotesPreview), nameof(HasSummary))]
    public partial string ListName { get; set; } = "";

    /// <summary>The first part of the small line below the title.</summary>
    public string Caption => string.Join(" \u00B7 ", new[] { DueText, RemindText, ListName }.Where(t => t.Length > 0));

    /// <summary>The start of the notes, after the date. The open details show all of them.</summary>
    public string NotesPreview => IsExpanded || !HasNotes ? ""
        : (Caption.Length > 0 ? " \u00B7 " : "") + string.Join(' ', Task.Notes.Split((char[]?)null, 30, StringSplitOptions.RemoveEmptyEntries));

    public bool HasSummary => Caption.Length > 0 || NotesPreview.Length > 0;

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
            OnPropertyChanged(nameof(NotesPreview));
            OnPropertyChanged(nameof(HasSummary));
        }
    }

    public DateTime? Due
    {
        get => Task.Due?.ToDateTime(TimeOnly.MinValue);
        set
        {
            DateOnly? due = value is { } d ? DateOnly.FromDateTime(d) : null;
            if (due == Task.Due) return;
            var before = Task.Due;
            Task.Due = due;
            note.Save(Task);
            // A reminder on the day itself moves along.
            if (due is { } day && Remind is { } at && DateOnly.FromDateTime(at) == before) Remind = day.ToDateTime(TimeOnly.FromDateTime(at));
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

    // ---- Reminder ----

    public DateTime? Remind
    {
        get => Task.RemindAt?.LocalDateTime;
        set => note.SetReminder(Task.Id, value is { } at ? new DateTimeOffset(at) : null);
    }

    public bool HasRemind => Task.RemindAt is not null;

    public DateTime? RemindDate
    {
        get => Remind?.Date;
        set
        {
            if (value is { } day && Remind is { } at) Remind = day.Date + at.TimeOfDay;
        }
    }

    public string RemindTime
    {
        get => Remind?.ToString("HH:mm", System.Globalization.CultureInfo.InvariantCulture) ?? "";
        set
        {
            if (QuickText.ParseTime(value) is { } time && Remind is { } at) Remind = at.Date + time.ToTimeSpan();
            OnPropertyChanged(); // anything else goes back to what it was
        }
    }

    private string RemindText
    {
        get
        {
            if (IsDone || Task.RemindAt is not { } at || at <= DateTimeOffset.Now) return "";
            var day = DateOnly.FromDateTime(at.LocalDateTime);
            return $"\u23F0 {(day == Task.Due ? "" : DueLabel.For(day, Today) + " ")}{RemindTime}";
        }
    }

    public string RemindNote => Task.RemindAt <= DateTimeOffset.Now ? "This time has passed" : "";

    /// <summary>Starts with 9:00 on the day it is due, or the next whole hour if that has passed.</summary>
    [RelayCommand]
    private void AddRemind()
    {
        var at = (Task.Due ?? Today).ToDateTime(new TimeOnly(9, 0));
        var now = DateTime.Now;
        Remind = at > now ? at : now.Date.AddHours(now.Hour + 1);
    }

    [RelayCommand]
    private void ClearRemind() => Remind = null;

    private static DateOnly Today => DateOnly.FromDateTime(DateTime.Now);

    public void RefreshDue()
    {
        OnPropertyChanged(nameof(Due));
        OnPropertyChanged(nameof(HasDue));
        OnPropertyChanged(nameof(DueText));
        OnPropertyChanged(nameof(Caption));
        OnPropertyChanged(nameof(NotesPreview));
        OnPropertyChanged(nameof(HasSummary));
        OnPropertyChanged(nameof(HasRemind));
        OnPropertyChanged(nameof(RemindDate));
        OnPropertyChanged(nameof(RemindTime));
        OnPropertyChanged(nameof(RemindNote));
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
