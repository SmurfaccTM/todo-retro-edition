using System.Runtime.InteropServices;
using Windows.ApplicationModel;
using Windows.ApplicationModel.Activation;

namespace RetroTodo.App;

/// <summary>Whether this copy was installed as a Windows app, and how Windows started it.</summary>
public static partial class AppIdentity
{
    private const string InstalledName = "RetroTodo.StickyNote", StartupId = "RetroTodoStartup";
    private const int NoPackage = 15700;

    [LibraryImport("kernel32.dll")]
    private static partial int GetCurrentPackageFullName(ref int length, nint name);

    public static bool IsInstalled { get; } = HasPackage();

    /// <summary>A test package under another name keeps its tasks apart from the real ones.</summary>
    public static string DataFolderName =>
        IsInstalled && Package.Current.Id.Name is var name && name != InstalledName ? name : "RetroTodo";

    private static bool HasPackage()
    {
        var length = 0;
        return GetCurrentPackageFullName(ref length, 0) != NoPackage;
    }

    public static bool StartedByWindows =>
        IsInstalled && AppInstance.GetActivatedEventArgs()?.Kind == ActivationKind.StartupTask;

    public static async Task<bool> StartsWithWindowsAsync() => IsInstalled
        && (await StartupTask.GetAsync(StartupId)).State is StartupTaskState.Enabled or StartupTaskState.EnabledByPolicy;

    /// <returns>False if Windows did not allow it, for example because it was turned off in Task Manager.</returns>
    public static async Task<bool> SetStartWithWindowsAsync(bool on)
    {
        var task = await StartupTask.GetAsync(StartupId);
        if (on) return await task.RequestEnableAsync() is StartupTaskState.Enabled or StartupTaskState.EnabledByPolicy;
        task.Disable();
        return true;
    }
}
