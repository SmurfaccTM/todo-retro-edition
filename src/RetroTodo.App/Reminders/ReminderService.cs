using System.Security.Cryptography;
using System.Text;
using System.Windows.Threading;
using System.Xml.Linq;
using RetroTodo.App.Note;
using RetroTodo.Core;
using Windows.Data.Xml.Dom;
using Windows.UI.Notifications;

namespace RetroTodo.App.Reminders;

/// <summary>
/// Hands reminders to Windows ahead of time, so they appear even when the app is closed. A copy that is not installed can't
/// do that; it shows a message from the tray icon instead, while it runs.
/// </summary>
public sealed class ReminderService : IDisposable
{
    private static readonly TimeSpan CheckEvery = TimeSpan.FromSeconds(20), MissedAfter = TimeSpan.FromMinutes(1);
    private readonly NoteViewModel _note;
    private readonly TaskStore _store;
    private readonly Action<TaskItem> _showBalloon;
    private readonly ToastNotifier? _windows = AppIdentity.IsInstalled ? ToastNotificationManager.CreateToastNotifier() : null;
    private readonly DispatcherTimer _refresh = new() { Interval = TimeSpan.FromMilliseconds(300) };
    private readonly DispatcherTimer _check = new() { Interval = CheckEvery };

    public ReminderService(NoteViewModel note, TaskStore store, Action<TaskItem> showBalloon)
    {
        (_note, _store, _showBalloon) = (note, store, showBalloon);
        _refresh.Tick += (_, _) => Refresh();
        _check.Tick += (_, _) => Check();
        note.Refreshed += RefreshSoon;
        note.Changed += RefreshSoon;
        _check.Start();
        Refresh();
        Check();
    }

    private void RefreshSoon()
    {
        _refresh.Stop();
        _refresh.Start();
    }

    /// <summary>Makes what Windows has planned match the tasks.</summary>
    public void Refresh()
    {
        _refresh.Stop();
        if (_windows is null) return;
        var now = DateTimeOffset.Now;
        var tasks = _store.GetTasks().Where(t => !t.IsCompleted).ToList();
        var wanted = tasks.Where(t => t.RemindAt > now.AddSeconds(2)).ToDictionary(t => t.Id);
        foreach (var planned in _windows.GetScheduledToastNotifications())
        {
            if (wanted.TryGetValue(planned.Tag, out var task) && planned.Group == Version(task)) wanted.Remove(task.Id);
            else _windows.RemoveFromSchedule(planned);
        }
        foreach (var task in wanted.Values)
            _windows.AddToSchedule(new ScheduledToastNotification(Content(task), task.RemindAt!.Value) { Tag = task.Id, Group = Version(task) });

        // A reminder still on screen for something that is done, gone or put off.
        var current = tasks.Where(t => t.RemindAt <= now.AddSeconds(2)).Select(t => t.Id).ToHashSet();
        foreach (var shown in ToastNotificationManager.History.GetHistory())
            if (!current.Contains(shown.Tag))
                ToastNotificationManager.History.Remove(shown.Tag, shown.Group);
    }

    /// <summary>Windows drops a reminder if the PC was off or asleep at that moment. Those are shown now.</summary>
    private void Check()
    {
        var now = DateTimeOffset.Now;
        foreach (var task in _store.TakeDueReminders(now))
        {
            if (_windows is null) _showBalloon(task);
            else if (now - task.RemindAt > MissedAfter && ToastNotificationManager.History.GetHistory().All(t => t.Tag != task.Id))
                _windows.Show(new ToastNotification(Content(task)) { Tag = task.Id, Group = Version(task) });
        }
    }

    private XmlDocument Content(TaskItem task)
    {
        XElement Button(string text, string command) => new("action",
            new XAttribute("content", text), new XAttribute("activationType", "protocol"), new XAttribute("arguments", ReminderLink.For(command, task.Id)));
        var toast = new XElement("toast",
            new XAttribute("scenario", "reminder"), new XAttribute("activationType", "protocol"), new XAttribute("launch", ReminderLink.For("open", task.Id)),
            new XElement("visual", new XElement("binding", new XAttribute("template", "ToastGeneric"),
                new XElement("text", Printable(task.Title)), new XElement("text", $"{task.RemindAt:HH:mm} \u00B7 {Printable(_note.ListTitle(task.ListId))}"))),
            new XElement("actions", Button("Done", "done"), Button("10 minutes", "snooze10"), Button("1 hour", "snooze60")),
            new XElement("audio", new XAttribute("src", "ms-winsoundevent:Notification.Reminder")));
        var xml = new XmlDocument();
        xml.LoadXml(toast.ToString(SaveOptions.DisableFormatting));
        return xml;
    }

    private static string Printable(string text) => new(text.Where(System.Xml.XmlConvert.IsXmlChar).ToArray());

    /// <summary>Changes when the reminder has to be planned again.</summary>
    private string Version(TaskItem task) => Convert.ToHexString(SHA256.HashData(Encoding.UTF8.GetBytes(
        $"{task.RemindAt?.ToUnixTimeSeconds()}|{task.Title}|{_note.ListTitle(task.ListId)}")))[..16];

    public void Dispose()
    {
        _refresh.Stop();
        _check.Stop();
        _note.Refreshed -= RefreshSoon;
        _note.Changed -= RefreshSoon;
        Refresh(); // the last change may have been a moment ago
    }
}

/// <summary>The links behind a reminder and its buttons.</summary>
public static class ReminderLink
{
    private const string Scheme = "retrotodo:";

    public static string For(string command, string taskId) => $"{Scheme}{command}/{taskId}";

    public static (string Command, string TaskId)? Parse(string text) =>
        text.StartsWith(Scheme, StringComparison.OrdinalIgnoreCase) && text[Scheme.Length..].Trim('/').Split('/') is [var command, var id]
            ? (command, id) : null;
}
