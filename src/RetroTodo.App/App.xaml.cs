using System.IO;
using System.Windows;
using RetroTodo.App.BoardWidget;
using RetroTodo.App.Note;
using RetroTodo.App.QuickAdd;
using RetroTodo.App.Reminders;
using RetroTodo.App.Settings;
using RetroTodo.App.Sounds;
using RetroTodo.App.Sync;
using RetroTodo.App.Tray;
using RetroTodo.Core;

namespace RetroTodo.App;

public partial class App : Application
{
    public const string Title = "To Do - Retro Edition";
    private const string HiddenKey = "note.hidden", ShowCommand = "show", QuitCommand = "quit", StartupCommand = "startup";
    private const string BoardCommand = "-Board"; // Windows starts the app with this for the Widgets Board; see AppxManifest.xml
    private SingleInstance? _instance;
    private TaskStore? _store;
    private NoteViewModel? _model;
    private NoteWindow? _note;
    private SyncService? _sync;
    private QuickAddWindow? _quickAdd;
    private QuickAddKey? _key;
    private TrayIcon? _tray;
    private ReminderService? _reminders;
    private BoardService? _board;
    private Preferences? _preferences;
    private SettingsWindow? _settings;

    protected override void OnStartup(StartupEventArgs e)
    {
        base.OnStartup(e);

        // RETROTODO_DATA points the app at a different folder, for trying things without touching real tasks.
        var custom = Environment.GetEnvironmentVariable("RETROTODO_DATA");
        var folder = Path.GetFullPath(string.IsNullOrWhiteSpace(custom)
            ? Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), AppIdentity.DataFolderName)
            : custom);

        var command = AppIdentity.StartedByWindows ? StartupCommand : e.Args.FirstOrDefault() ?? ShowCommand;
        _instance = new SingleInstance(folder);
        if (!_instance.IsFirst)
        {
            _instance.HandOver(command);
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

        _preferences = new Preferences(_store);
        ApplyLook();
        _preferences.PropertyChanged += (_, args) =>
        {
            if (args.PropertyName is nameof(Preferences.Paper) or nameof(Preferences.PlainFont)) ApplyLook();
        };
        SystemParameters.StaticPropertyChanged += OnWindowsLookChanged;

        _model = new NoteViewModel(_store);
        _ = new NoteSounds(_model, _preferences);
        _sync = new SyncService(new GoogleAccount(folder), _store, _model);
        _note = new NoteWindow(_model, _store, _sync, _preferences);
        _note.SettingsWanted += OpenSettings;
        MainWindow = _note;
        _note.Closed += (_, _) => Shutdown();
        _key = new QuickAddKey(_store, OpenQuickAdd);
        _tray = new TrayIcon(_note, _store, _sync, _key, OpenQuickAdd, OpenSettings, Quit);
        _reminders = new ReminderService(_model, _store, ShowReminderBalloon);
        _instance.Listen(Run);

        if (AppIdentity.IsInstalled) StartBoard();
        Run(command);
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
        if (command == BoardCommand) return; // only the card is wanted
        if (command == StartupCommand)
        {
            if (_store!.GetSetting(HiddenKey) != "yes") _note!.Show(); // as it was left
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

    private void StartBoard()
    {
        try
        {
            _board = new BoardService(_model!, _preferences!, OpenDetails, OpenQuickAdd);
        }
        catch (Exception e)
        {
            // Without the Widgets Board everything else still works.
            System.Diagnostics.Trace.TraceWarning("Widgets Board: " + e.Message);
        }
    }

    private void ApplyLook() => _preferences!.Paper.Apply(Resources, _preferences.PlainFont, SystemParameters.HighContrast);

    private void OnWindowsLookChanged(object? sender, System.ComponentModel.PropertyChangedEventArgs e)
    {
        if (e.PropertyName == nameof(SystemParameters.HighContrast)) ApplyLook();
    }

    private void OpenSettings()
    {
        if (_settings is null)
        {
            _settings = new SettingsWindow(_preferences!, _key!);
            _settings.Closed += (_, _) => _settings = null;
        }
        _settings.Show();
        _settings.Activate();
    }

    private void OpenDetails(string taskId)
    {
        if (_model!.Find(taskId) is { } row) row.IsExpanded = true;
        _note!.BringForward(taskId);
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
        SystemParameters.StaticPropertyChanged -= OnWindowsLookChanged;
        _board?.Dispose();
        _reminders?.Dispose();
        _tray?.Dispose();
        _key?.Dispose();
        _sync?.Dispose();
        _store?.Dispose();
        _instance?.Dispose();
        base.OnExit(e);
    }
}
