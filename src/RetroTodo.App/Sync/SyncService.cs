using System.Net.Http;
using System.Net.NetworkInformation;
using System.Text.Json;
using System.Windows.Threading;
using CommunityToolkit.Mvvm.ComponentModel;
using Google.Apis.Auth.OAuth2.Responses;
using RetroTodo.App.Note;
using RetroTodo.Core;

namespace RetroTodo.App.Sync;

/// <summary>Decides when to sync and tells the note how it is going. Runs entirely on the UI thread.</summary>
public sealed partial class SyncService : ObservableObject, IDisposable
{
    private static readonly TimeSpan AfterEdit = TimeSpan.FromSeconds(2);
    private static readonly TimeSpan AllLists = TimeSpan.FromMinutes(5);
    private static readonly TimeSpan SignInTime = TimeSpan.FromMinutes(5);

    private readonly IGoogleAccount _account;
    private readonly NoteViewModel _note;
    private readonly SyncEngine _engine;
    private readonly Dispatcher _dispatcher = Dispatcher.CurrentDispatcher;
    private readonly DispatcherTimer _timer = new();
    private readonly CancellationTokenSource _closing = new();
    private CancellationTokenSource? _signingIn;
    private ITasksApi? _api;
    private string? _listId;
    private int _failures;
    private DateTime _allListsAt;
    private bool _running, _again;

    public SyncService(IGoogleAccount account, TaskStore store, NoteViewModel note)
    {
        _account = account;
        _note = note;
        _engine = new SyncEngine(store);
        _timer.Tick += (_, _) => Sync();
        note.Changed += OnNoteChanged;
        note.ViewChanged += OnNoteChanged;
        NetworkChange.NetworkAvailabilityChanged += OnNetworkChanged;
    }

    /// <summary>Sync less often while nobody can see the note.</summary>
    public bool IsNoteVisible { get; set; } = true;

    public bool HasClient => _account.HasClient;

    [ObservableProperty]
    public partial bool IsSignedIn { get; private set; }

    [ObservableProperty]
    public partial bool IsSigningIn { get; private set; }

    [ObservableProperty]
    public partial bool IsSyncing { get; private set; }

    [ObservableProperty]
    public partial string Status { get; private set; } = "Sign in with Google";

    /// <summary>More about a problem, shown as a tooltip.</summary>
    [ObservableProperty]
    public partial string? Detail { get; private set; }

    public void UseClientFile(string path) => _account.UseClientFile(path);

    public async Task StartAsync()
    {
        _api = await _account.ResumeAsync(_closing.Token);
        IsSignedIn = _api is not null;
        SyncNow();
    }

    public async Task SignInAsync()
    {
        if (IsSigningIn) return;
        IsSigningIn = true;
        Report("Waiting for your browser\u2026 (click to cancel)");
        _signingIn = CancellationTokenSource.CreateLinkedTokenSource(_closing.Token);
        _signingIn.CancelAfter(SignInTime);
        try
        {
            _api = await _account.SignInAsync(_signingIn.Token);
            _listId = null;
            _failures = 0;
            IsSignedIn = true;
        }
        catch (OperationCanceledException)
        {
            Report("Sign in with Google");
        }
        catch (TokenResponseException e)
        {
            Report(e.Error?.Error == "access_denied" ? "Access not given. Sign in again" : "Sign-in failed. Try again", e.Message);
        }
        catch (HttpRequestException e)
        {
            Report("Can\u2019t reach Google. Try again", e.Message);
        }
        finally
        {
            _signingIn.Dispose();
            _signingIn = null;
            IsSigningIn = false;
        }
        SyncNow();
    }

    public void CancelSignIn() => _signingIn?.Cancel();

    public async Task SignOutAsync()
    {
        Forget("Sign in with Google");
        await _account.SignOutAsync();
    }

    /// <summary>Syncs every list right away.</summary>
    public void SyncNow()
    {
        _allListsAt = default;
        Sync();
    }

    private async void Sync()
    {
        if (_api is not { } api) return;
        if (_running)
        {
            _again = true;
            return;
        }
        _running = IsSyncing = true;
        _timer.Stop();
        Report("Syncing\u2026");
        try
        {
            _listId ??= await api.GetDefaultListIdAsync(_closing.Token);
            // Lists that are out of sight are checked less often, to stay far below Google's daily limit.
            var started = DateTime.UtcNow;
            var all = started - _allListsAt >= AllLists;
            var refused = await _engine.SyncAsync(api, _listId, _note.Reload, all ? null : _note.View.ListId, _closing.Token);
            if (_api != api) return; // signed out meanwhile
            if (all) _allListsAt = started;
            _failures = 0;
            var time = DateTime.Now.ToString("HH:mm");
            if (refused == 0) Report($"Synced {time}");
            else Report($"Synced {time}, except {refused}", $"Google did not accept {refused} change(s). Repeating tasks, for example, can\u2019t be subtasks or change lists.");
        }
        catch (Exception e) when (_api != api || _closing.IsCancellationRequested)
        {
            _ = e; // signed out or closing: the result no longer matters
        }
        catch (TokenResponseException e) when (e.Error?.Error == "invalid_grant")
        {
            Forget("Sign in with Google again", "Google ended the sign-in. Your tasks are still saved here.");
        }
        catch (Exception e) when (e is HttpRequestException or TaskCanceledException)
        {
            _failures++;
            Report("Offline, will retry", "Your changes are saved here and will be sent later.");
        }
        catch (Exception e) when (e is TasksApiException or TokenResponseException or JsonException)
        {
            _failures++;
            Report("Sync problem, will retry", e.Message);
        }
        finally
        {
            _running = IsSyncing = false;
            if (_api is not null && !_closing.IsCancellationRequested)
                Schedule(_again && _failures == 0 ? AfterEdit : NextRegularSync());
            _again = false;
        }
    }

    public void Dispose()
    {
        _closing.Cancel();
        _timer.Stop();
        _note.Changed -= OnNoteChanged;
        _note.ViewChanged -= OnNoteChanged;
        NetworkChange.NetworkAvailabilityChanged -= OnNetworkChanged;
    }

    private TimeSpan NextRegularSync() => _failures > 0
        ? TimeSpan.FromSeconds(Math.Min(300, 10 * Math.Pow(2, _failures)))
        : TimeSpan.FromMinutes(IsNoteVisible ? 1 : 5);

    private void OnNoteChanged()
    {
        if (_running) _again = true;
        else if (_api is not null && _failures == 0) Schedule(AfterEdit);
    }

    private void OnNetworkChanged(object? sender, NetworkAvailabilityEventArgs e)
    {
        if (e.IsAvailable) _dispatcher.BeginInvoke(SyncNow);
    }

    private void Schedule(TimeSpan delay)
    {
        _timer.Stop();
        _timer.Interval = delay;
        _timer.Start();
    }

    private void Forget(string status, string? detail = null)
    {
        _timer.Stop();
        _api = null;
        _listId = null;
        IsSignedIn = false;
        Report(status, detail);
    }

    private void Report(string status, string? detail = null) => (Status, Detail) = (status, detail);
}
