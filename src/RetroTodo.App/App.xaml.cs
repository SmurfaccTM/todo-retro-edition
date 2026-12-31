using System.IO;
using System.Windows;
using RetroTodo.App.Note;
using RetroTodo.App.Sync;
using RetroTodo.Core;

namespace RetroTodo.App;

public partial class App : Application
{
    private const string Title = "To Do - Retro Edition";
    private Mutex? _instance;
    private EventWaitHandle? _showRequest;
    private RegisteredWaitHandle? _showWait;
    private TaskStore? _store;
    private SyncService? _sync;

    protected override void OnStartup(StartupEventArgs e)
    {
        base.OnStartup(e);

        // RETROTODO_DATA points the app at a different folder, for trying things without touching real tasks.
        var custom = Environment.GetEnvironmentVariable("RETROTODO_DATA");
        var folder = Path.GetFullPath(string.IsNullOrWhiteSpace(custom)
            ? Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "RetroTodo")
            : custom);

        // One running copy per data folder; starting it again brings the note forward.
        var name = @"Local\RetroTodo-" + Convert.ToHexString(
            System.Security.Cryptography.SHA256.HashData(System.Text.Encoding.UTF8.GetBytes(folder.ToUpperInvariant())))[..16];
        _showRequest = new EventWaitHandle(false, EventResetMode.AutoReset, name + "-show");
        _instance = new Mutex(false, name, out var first);
        if (!first)
        {
            _showRequest.Set();
            Shutdown();
            return;
        }

        try
        {
            _store = new TaskStore(Path.Combine(folder, "tasks.db"));
            _store.FinishAllDeletes();
        }
        catch (Exception ex)
        {
            MessageBox.Show($"Your tasks could not be opened.\n\n{ex.Message}\n\nFolder: {folder}", Title,
                MessageBoxButton.OK, MessageBoxImage.Error);
            Shutdown(1);
            return;
        }

        DispatcherUnhandledException += (_, args) =>
        {
            args.Handled = true;
            MessageBox.Show($"Something went wrong, and the last change may not have been saved.\n\n{args.Exception.Message}",
                Title, MessageBoxButton.OK, MessageBoxImage.Warning);
        };

        var model = new NoteViewModel(_store);
        _sync = new SyncService(new GoogleAccount(folder), _store, model);
        var note = new NoteWindow(model, _store, _sync);
        MainWindow = note;
        _showWait = ThreadPool.RegisterWaitForSingleObject(_showRequest,
            (_, _) => Dispatcher.BeginInvoke(note.BringForward), null, Timeout.Infinite, false);
        note.Show();
        _ = StartSyncAsync(_sync);
    }

    private async Task StartSyncAsync(SyncService sync)
    {
        try
        {
            await sync.StartAsync();
        }
        catch (Exception ex)
        {
            MessageBox.Show($"Google sync could not start. Your tasks still work on this PC.\n\n{ex.Message}", Title,
                MessageBoxButton.OK, MessageBoxImage.Warning);
        }
    }

    protected override void OnExit(ExitEventArgs e)
    {
        _showWait?.Unregister(null);
        _showRequest?.Dispose();
        _sync?.Dispose();
        _store?.Dispose();
        _instance?.Dispose();
        base.OnExit(e);
    }
}
