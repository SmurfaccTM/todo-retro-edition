using System.Diagnostics;
using System.Text.Json;
using System.Text.Json.Nodes;
using System.Windows.Threading;
using Microsoft.Windows.Widgets;
using Microsoft.Windows.Widgets.Providers;
using RetroTodo.App.Note;
using RetroTodo.App.Settings;
using RetroTodo.Core;

namespace RetroTodo.App.BoardWidget;

/// <summary>Keeps the card on the Widgets Board the same as the note. Only for an installed app. Runs on the UI thread.</summary>
public sealed class BoardService : IDisposable
{
    private sealed class Card
    {
        public CardSize Size;
        public int Page;
        public string? OpenTask;
        public (string Template, string Data) Sent;
    }

    private readonly Dictionary<string, Card> _cards = [];
    private readonly NoteViewModel _note;
    private readonly Action<string> _openTask;
    private readonly Action _quickAdd;
    private readonly Dispatcher _dispatcher = Dispatcher.CurrentDispatcher;
    private readonly DispatcherTimer _refresh = new() { Interval = TimeSpan.FromMilliseconds(150) };
    private readonly BoardRegistration _registration;
    private readonly Preferences _preferences;
    private CardPictures _pictures;
    private Task _sending = Task.CompletedTask;

    public BoardService(NoteViewModel note, Preferences preferences, Action<string> openTask, Action quickAdd)
    {
        (_note, _preferences, _openTask, _quickAdd) = (note, preferences, openTask, quickAdd);
        _pictures = Pictures();
        preferences.PropertyChanged += OnPreferenceChanged;
        _refresh.Tick += (_, _) => Refresh();
        note.Refreshed += RefreshSoon;
        note.Changed += RefreshSoon;
        _registration = new BoardRegistration(this);
        FindPinned();
    }

    private CardPictures Pictures() => new(
        Link(_preferences.Paper.CardPicture(false)), Link(_preferences.Paper.CardPicture(true)),
        Picture("box-light"), Picture("box-dark"), Picture("tick-light"), Picture("tick-dark"));

    private void OnPreferenceChanged(object? sender, System.ComponentModel.PropertyChangedEventArgs e)
    {
        if (e.PropertyName != nameof(Preferences.Paper)) return;
        _pictures = Pictures();
        Refresh();
    }

    /// <summary>Runs something on the UI thread, where the tasks live.</summary>
    public void Post(Action action) => _dispatcher.BeginInvoke(action);

    public void Show(string id, WidgetSize size)
    {
        if (!_cards.TryGetValue(id, out var card)) _cards.Add(id, card = new Card());
        card.Size = SizeOf(size);
        card.Sent = default; // the board asks because it has nothing, or something old
        Refresh();
    }

    public void Forget(string id) => _cards.Remove(id);

    public void Do(string id, string verb, string data)
    {
        JsonNode? values = null;
        try
        {
            values = JsonNode.Parse(data);
        }
        catch (JsonException)
        {
            // Some buttons come without any data.
        }
        var task = (string?)values?["id"];
        var notes = (string?)values?[BoardCard.NotesInput];
        var typed = (string?)values?[BoardCard.NewTaskInput];
        switch (verb)
        {
            case BoardCard.Done when task is not null:
                _note.Complete(task);
                break;
            case BoardCard.Open when task is not null && _cards.TryGetValue(id, out var opened) && opened.Size != CardSize.Small:
                opened.OpenTask = task;
                Refresh();
                break;
            case BoardCard.Open or BoardCard.OpenNote when task is not null:
                _openTask(task);
                break;
            case BoardCard.AddNote when task is not null && !string.IsNullOrWhiteSpace(notes):
                _note.AddNote(task, notes);
                Refresh();
                break;
            case BoardCard.Back:
                Close(id);
                break;
            case BoardCard.Add when !string.IsNullOrWhiteSpace(typed):
                _note.QuickAdd(QuickText.Parse(typed, DateTime.Now));
                break;
            case BoardCard.Add or BoardCard.QuickAdd:
                _quickAdd();
                break;
            case BoardCard.Page when _cards.TryGetValue(id, out var card):
                card.Page = (int?)values?["page"] ?? 0;
                Refresh();
                break;
        }
    }

    /// <summary>Goes from one task back to the list.</summary>
    private void Close(string id)
    {
        if (_cards.TryGetValue(id, out var card)) card.OpenTask = null;
        Refresh();
    }

    private void RefreshSoon()
    {
        _refresh.Stop();
        _refresh.Start();
    }

    private void Refresh()
    {
        _refresh.Stop();
        if (_cards.Count == 0) return;
        var content = _note.ForCard();
        foreach (var (id, card) in _cards)
        {
            card.Page = BoardCard.ValidPage(card.Size, content.Tasks.Count, card.Page);
            var open = card.Size == CardSize.Small ? null : content.Tasks.FirstOrDefault(t => t.Id == card.OpenTask && !t.IsDone);
            if (open is null) card.OpenTask = null; // finished, deleted or moved out of view
            var drawn = open is null ? BoardCard.Draw(content, card.Size, card.Page, _pictures) : BoardCard.DrawTask(open, card.Size, _pictures);
            if (drawn == card.Sent) continue;
            card.Sent = drawn;
            Send(manager => manager.UpdateWidget(new WidgetUpdateRequestOptions(id) { Template = drawn.Template, Data = drawn.Data }),
                failed: () => card.Sent = default); // so the next change or visit tries again
        }
    }

    /// <summary>Cards that were pinned before the app started.</summary>
    private void FindPinned() => Send(manager =>
    {
        foreach (var info in manager.GetWidgetInfos() ?? [])
        {
            var (id, size) = (info.WidgetContext.Id, info.WidgetContext.Size);
            Post(() => Show(id, size));
        }
    });

    /// <summary>Talks to the board in the background, one thing at a time, so a slow answer never holds up the note.</summary>
    private void Send(Action<WidgetManager> action, Action? failed = null) => _sending = _sending.ContinueWith(_ =>
    {
        try
        {
            action(WidgetManager.GetDefault());
        }
        catch (Exception e)
        {
            // The board may be missing, switched off or updating itself. The note works without it.
            Trace.TraceWarning("Widgets Board: " + e.Message);
            if (failed is not null) Post(failed);
        }
    }, TaskScheduler.Default);

    private static CardSize SizeOf(WidgetSize size) => size switch
    {
        WidgetSize.Small => CardSize.Small,
        WidgetSize.Medium => CardSize.Medium,
        _ => CardSize.Large,
    };

    private static string Picture(string name)
    {
        using var stream = System.Windows.Application.GetResourceStream(
            new Uri($"pack://application:,,,/RetroTodo;component/BoardWidget/{name}.png")).Stream;
        var bytes = new byte[stream.Length];
        stream.ReadExactly(bytes);
        return Link(bytes);
    }

    private static string Link(byte[] png) => "data:image/png;base64," + Convert.ToBase64String(png);

    public void Dispose()
    {
        _preferences.PropertyChanged -= OnPreferenceChanged;
        _refresh.Stop();
        _note.Refreshed -= RefreshSoon;
        _note.Changed -= RefreshSoon;
        _registration.Dispose();
        _sending.Wait(TimeSpan.FromSeconds(2));
    }
}
