using System.Net;

namespace RetroTodo.Core;

public interface ITasksApi
{
    /// <summary>Finds the real id of the account's main list.</summary>
    Task<string> GetDefaultListIdAsync(CancellationToken ct);

    Task<IReadOnlyList<RemoteList>> GetListsAsync(CancellationToken ct);

    /// <returns>The id Google gave the new list.</returns>
    Task<string> InsertListAsync(string title, CancellationToken ct);

    Task RenameListAsync(string listId, string title, CancellationToken ct);

    Task DeleteListAsync(string listId, CancellationToken ct);

    /// <summary>Every unfinished task in a list.</summary>
    Task<IReadOnlyList<RemoteTask>> GetActiveAsync(string listId, CancellationToken ct);

    /// <summary>Everything changed since a moment, including finished, hidden and deleted tasks.</summary>
    Task<IReadOnlyList<RemoteTask>> GetChangesAsync(string listId, DateTimeOffset? since, CancellationToken ct);

    /// <returns>The id Google gave the new task.</returns>
    Task<string> InsertAsync(
        string listId, TaskFields task, DateTimeOffset? completedAt, string? parentId, string? afterId, CancellationToken ct);

    /// <summary>Sends only the fields that differ from <paramref name="old"/>.</summary>
    Task PatchAsync(string listId, string id, TaskFields old, TaskFields now, DateTimeOffset? completedAt, CancellationToken ct);

    /// <summary>Puts a task under a parent (or none), right after a sibling (or first).</summary>
    Task MoveAsync(string listId, string id, string? parentId, string? afterId, CancellationToken ct);

    /// <summary>Moves a task to the top level of another list.</summary>
    /// <returns>The task's id in that list.</returns>
    Task<string> MoveToListAsync(string listId, string id, string newListId, CancellationToken ct);

    Task DeleteAsync(string listId, string id, CancellationToken ct);
}

/// <summary>Google answered, but refused the request.</summary>
public sealed class TasksApiException(HttpStatusCode status, string message) : Exception(message)
{
    public HttpStatusCode Status { get; } = status;

    /// <summary>The request itself is the problem, so sending it again will not help.</summary>
    public bool IsRejected => (int)Status is >= 400 and < 500 and not (401 or 403 or 408 or 429);

    public bool IsMissing => Status is HttpStatusCode.NotFound or HttpStatusCode.Gone;
}
