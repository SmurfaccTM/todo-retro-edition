namespace RetroTodo.Core;

/// <summary>The parts of a task that are kept the same here and in Google Tasks.</summary>
public sealed record TaskFields(string Title, string Notes, DateOnly? Due, bool Done)
{
    public static TaskFields Of(TaskItem task) => new(task.Title, task.Notes, task.Due, task.IsCompleted);
}

/// <summary>A task as Google reports it.</summary>
public sealed record RemoteTask(string Id, TaskFields Fields)
{
    public DateTimeOffset? CompletedAt { get; init; }
    public DateTimeOffset Updated { get; init; }
    public bool Deleted { get; init; }
    public string Position { get; init; } = "";
    public string? Parent { get; init; }

    /// <summary>Our own id of the list it was found in; filled in while syncing.</summary>
    public string ListId { get; init; } = "";
}

/// <summary>A list as Google reports it.</summary>
public sealed record RemoteList(string Id, string Title);

/// <summary>A local task together with what is known about its copy in Google.</summary>
/// <param name="BaseList">The list it is in at Google (our own id of that list).</param>
/// <param name="Moved">Above zero when it was reordered or nested here and Google has not heard yet.</param>
public sealed record SyncRow(
    TaskItem Task, string? RemoteId, TaskFields? Base, string? BaseList, int Moved, bool CreateStarted, bool Deleted, bool DeleteFinal)
{
    public TaskFields Fields => TaskFields.Of(Task);
    public bool ListChanged => Task.ListId != BaseList;
    public bool Changed => Fields != Base || ListChanged;
    public bool Unsent => RemoteId is null || Changed || Moved > 0 || Deleted;
}

/// <summary>A local list together with what is known about its copy in Google.</summary>
public sealed record SyncList(
    string Id, string Title, string? RemoteId, string? BaseTitle, DateTimeOffset? Updated, bool CreateStarted, bool Deleted);
