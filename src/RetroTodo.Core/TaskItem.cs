namespace RetroTodo.Core;

public sealed class TaskItem
{
    public required string Id { get; init; }
    public required string Title { get; set; }
    public string Notes { get; set; } = "";
    public DateOnly? Due { get; set; }
    public DateTimeOffset? CompletedAt { get; set; }
    public double SortOrder { get; set; }
    public string ListId { get; init; } = TaskList.Default;

    /// <summary>The task this is a subtask of. There is only one level of subtasks.</summary>
    public string? ParentId { get; set; }

    /// <summary>When to remind the person. Google has no place for this, so it stays on this PC.</summary>
    public DateTimeOffset? RemindAt { get; set; }

    public bool IsCompleted => CompletedAt is not null;
}

public sealed record TaskList(string Id, string Title)
{
    /// <summary>The list that always exists. In Google it is the account's main list.</summary>
    public const string Default = "default";
}
