using System.Windows.Input;
using RetroTodo.App.Note;
using RetroTodo.App.QuickAdd;
using RetroTodo.App.Sync;
using RetroTodo.Core;
using Forms = System.Windows.Forms;

namespace RetroTodo.App.Tray;

/// <summary>The icon next to the clock. It keeps the app reachable while the note is hidden.</summary>
public sealed class TrayIcon : IDisposable
{
    private const string HintKey = "tray.hint";
    private readonly Forms.NotifyIcon _icon;
    private readonly NoteWindow _note;
    private readonly TaskStore _store;
    private readonly SyncService _sync;
    private readonly QuickAddKey _key;
    private readonly Action _quickAdd, _settings, _quit;
    private Action? _balloonClicked;

    public TrayIcon(NoteWindow note, TaskStore store, SyncService sync, QuickAddKey key, Action quickAdd, Action settings, Action quit)
    {
        (_note, _store, _sync, _key, _quickAdd, _settings, _quit) = (note, store, sync, key, quickAdd, settings, quit);
        using var stream = System.Windows.Application.GetResourceStream(new Uri("pack://application:,,,/RetroTodo;component/Assets/RetroTodo.ico")).Stream;
        _icon = new Forms.NotifyIcon
        {
            Icon = new System.Drawing.Icon(stream, Forms.SystemInformation.SmallIconSize),
            Text = App.Title,
            ContextMenuStrip = new Forms.ContextMenuStrip(),
            Visible = true,
        };
        _icon.ContextMenuStrip.Opening += async (_, e) =>
        {
            e.Cancel = false; // it starts out cancelled while the menu is empty
            await FillMenuAsync(_icon.ContextMenuStrip.Items);
        };
        _icon.MouseClick += (_, e) =>
        {
            if (e.Button == Forms.MouseButtons.Left) _note.BringForward();
        };
        _icon.BalloonTipClicked += (_, _) => _balloonClicked?.Invoke();
        note.Hidden += ShowHint;
    }

    public void ShowBalloon(string title, string text, Action clicked)
    {
        _balloonClicked = clicked;
        _icon.ShowBalloonTip(10_000, title, text, Forms.ToolTipIcon.None);
    }

    private void ShowHint()
    {
        if (_store.GetSetting(HintKey) is not null) return;
        _store.SetSetting(HintKey, "shown");
        ShowBalloon("The note is still here", "Click this icon to bring it back. Right-click it to quit.", _note.BringForward);
    }

    private async Task FillMenuAsync(Forms.ToolStripItemCollection items)
    {
        items.Clear();
        Forms.ToolStripMenuItem Item(string text, Action action, bool enabled = true)
        {
            var item = new Forms.ToolStripMenuItem(text.Replace("&", "&&")) { Enabled = enabled };
            item.Click += (_, _) => action();
            items.Add(item);
            return item;
        }

        Item(_note.IsVisible ? "Hide note" : "Show note", _note.IsVisible ? _note.HideToTray : _note.BringForward);
        Item("Quick add", _quickAdd).ShortcutKeyDisplayString = _key.IsWorking ? _key.Current.ToString() : "shortcut in use elsewhere";
        Item("Sync now", _sync.SyncNow, _sync.IsSignedIn);
        items.Add(new Forms.ToolStripSeparator());
        Item("Settings\u2026", _settings);
        var startup = Item("Start with Windows", ToggleStartup, false);
        items.Add(new Forms.ToolStripSeparator());
        Item("Quit", _quit);

        if (!AppIdentity.IsInstalled) startup.ToolTipText = "Only when the app is installed";
        else
        {
            startup.Checked = await AppIdentity.StartsWithWindowsAsync();
            startup.Enabled = true;
        }
    }

    private async void ToggleStartup()
    {
        if (!await AppIdentity.SetStartWithWindowsAsync(!await AppIdentity.StartsWithWindowsAsync()))
            ShowBalloon("Windows is blocking this", "Turn it on in Task Manager, under Startup apps.", _note.BringForward);
    }

    public void Dispose()
    {
        _note.Hidden -= ShowHint;
        _icon.Visible = false;
        _icon.ContextMenuStrip?.Dispose();
        _icon.Dispose();
    }
}
