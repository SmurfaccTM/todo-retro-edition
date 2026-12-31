using RetroTodo.Core;

namespace RetroTodo.App.Sync;

public interface IGoogleAccount
{
    /// <summary>Whether the Google client file has been chosen.</summary>
    bool HasClient { get; }

    void UseClientFile(string path);

    /// <summary>Signs in silently with the saved token.</summary>
    /// <returns>Null when the person has to sign in.</returns>
    Task<ITasksApi?> ResumeAsync(CancellationToken ct);

    /// <summary>Opens the browser and waits for the person to sign in.</summary>
    Task<ITasksApi> SignInAsync(CancellationToken ct);

    Task SignOutAsync();
}
