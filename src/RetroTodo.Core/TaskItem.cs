namespace RetroTodo.Core;

public sealed class TaskItem
{
    public required string Id { get; init; }
    public required string Title { get; set; }
    public string Notes { get; set; } = "";
    public DateOnly? Due { get; set; }
    public DateTimeOffset? CompletedAt { get; set; }
    public double SortOrder { get; set; }

    public bool IsCompleted => CompletedAt is not null;
}
