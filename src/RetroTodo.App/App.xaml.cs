using System.IO;
using System.Windows;
using RetroTodo.App.Note;
using RetroTodo.App.QuickAdd;
using RetroTodo.App.Reminders;
using RetroTodo.App.Sync;
using RetroTodo.App.Tray;
using RetroTodo.Core;

namespace RetroTodo.App;

public partial class App : Application
{
    public const string Title = "To Do - Retro Edition";
    private const string HiddenKey = "note.hidden", ShowCommand = "show", QuitCommand = "quit";
    private SingleInstance? _instance;
    private TaskStore? _store;
    private NoteViewModel? _model;
    private NoteWindow? _note;
    private SyncService? _sync;
    private QuickAddWindow? _quickAdd;
    private QuickAddKey? _key;
    private TrayIcon? _tray;
    private ReminderService? _reminders;

    protected override void OnStartup(StartupEventArgs e)
    {
        base.OnStartup(e);

        // RETROTODO_DATA points the app at a different folder, for trying things without touching real tasks.
        var custom = Environment.GetEnvironmentVariable("RETROTODO_DATA");
        var folder = Path.GetFullPath(string.IsNullOrWhiteSpace(custom)
            ? Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), AppIdentity.DataFolderName)
            : custom);

        var command = e.Args.FirstOrDefault() ?? ShowCommand;
        _instance = new SingleInstance(folder);
        if (!_instance.IsFirst)
        {
            if (!AppIdentity.StartedByWindows) _instance.HandOver(command);
            Shutdown();
            return;
        }
        if (command == QuitCommand)
        {
            Shutdown(); // nothing was running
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

        _model = new NoteViewModel(_store);
        _sync = new SyncService(new GoogleAccount(folder), _store, _model);
        _note = new NoteWindow(_model, _store, _sync);
        MainWindow = _note;
        _note.Closed += (_, _) => Shutdown();
        _key = new QuickAddKey(_store, OpenQuickAdd);
        _tray = new TrayIcon(_note, _store, _sync, _key, OpenQuickAdd, Quit);
        _reminders = new ReminderService(_model, _store, ShowReminderBalloon);
        _instance.Listen(Run);

        // Started by Windows: as it was left. Otherwise somebody asked for something.
        if (!AppIdentity.StartedByWindows) Run(command);
        else if (_store.GetSetting(HiddenKey) != "yes") _note.Show();
        _sync.IsNoteVisible = _note.IsVisible;
        _ = StartSyncAsync(_sync);
    }

    /// <summary>Does what this or a later copy of the app was started for.</summary>
    private void Run(string command)
    {
        if (command == QuitCommand)
        {
            Quit();
            return;
        }
        if (ReminderLink.Parse(command) is not var (action, taskId))
        {
            _note!.BringForward();
            return;
        }
        switch (action)
        {
            case "done": _model!.Complete(taskId); break;
            case "snooze10": _model!.SetReminder(taskId, DateTimeOffset.Now.AddMinutes(10)); break;
            case "snooze60": _model!.SetReminder(taskId, DateTimeOffset.Now.AddMinutes(60)); break;
            default: _note!.BringForward(taskId); break;
        }
    }

    private void OpenQuickAdd() => (_quickAdd ??= new QuickAddWindow(_model!)).Open();

    private void ShowReminderBalloon(TaskItem task) =>
        _tray?.ShowBalloon(task.Title, $"Reminder for {task.RemindAt:HH:mm}", () => _note!.BringForward(task.Id));

    private void Quit() => _note!.Close();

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
        _reminders?.Dispose();
        _tray?.Dispose();
        _key?.Dispose();
        _sync?.Dispose();
        _store?.Dispose();
        _instance?.Dispose();
        base.OnExit(e);
    }
}
