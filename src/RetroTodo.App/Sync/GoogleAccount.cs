using System.IO;
using System.Net.Http;
using Google.Apis.Auth.OAuth2;
using Google.Apis.Auth.OAuth2.Flows;
using Google.Apis.Auth.OAuth2.Responses;
using RetroTodo.Core;

namespace RetroTodo.App.Sync;

/// <summary>Google sign-in for desktop apps: the person's own browser, a loopback address and PKCE.</summary>
public sealed class GoogleAccount(string folder) : IGoogleAccount
{
    private const string TasksScope = "https://www.googleapis.com/auth/tasks";
    private const string User = "user";
    private const string DonePage =
        """
        <!DOCTYPE html><html lang="en"><head><meta charset="utf-8"><title>To Do - Retro Edition</title></head>
        <body style="background:#3a6ea5;font:18px 'Segoe Print',cursive;color:#1f2f6b">
        <p style="max-width:420px;margin:80px auto;padding:32px;background:#fbee84;box-shadow:3px 8px 20px #0007">
        All done! You can close this page and go back to your sticky note.</p></body></html>
        """;

    private static readonly HttpClient Http = new() { Timeout = TimeSpan.FromSeconds(30) };
    private readonly string _clientFile = Path.Combine(folder, "google-client.json");
    private readonly EncryptedTokenStore _tokens = new(Path.Combine(folder, "google-token.bin"));
    private UserCredential? _credential;

    public bool HasClient => File.Exists(_clientFile);

    public void UseClientFile(string path)
    {
        using (var stream = File.OpenRead(path))
        {
            var secrets = GoogleClientSecrets.FromStream(stream).Secrets;
            if (string.IsNullOrEmpty(secrets?.ClientId) || string.IsNullOrEmpty(secrets.ClientSecret))
                throw new InvalidDataException("It has no client ID.");
        }
        File.Copy(path, _clientFile, true);
    }

    public async Task<ITasksApi?> ResumeAsync(CancellationToken ct)
    {
        if (!HasClient) return null;
        var flow = CreateFlow();
        var token = await flow.LoadTokenAsync(User, ct);
        return string.IsNullOrEmpty(token?.RefreshToken) ? null : Connect(new UserCredential(flow, User, token));
    }

    public async Task<ITasksApi> SignInAsync(CancellationToken ct)
    {
        await _tokens.ClearAsync();
        var app = new AuthorizationCodeInstalledApp(CreateFlow(), new LocalServerCodeReceiver(DonePage));
        return Connect(await app.AuthorizeAsync(User, ct));
    }

    public async Task SignOutAsync()
    {
        try
        {
            if (_credential is not null) await _credential.RevokeTokenAsync(CancellationToken.None);
        }
        catch (Exception e) when (e is TokenResponseException or HttpRequestException or TaskCanceledException)
        {
            // Offline or already revoked. Forgetting the token below still signs this PC out.
        }
        _credential = null;
        await _tokens.ClearAsync();
    }

    private PkceGoogleAuthorizationCodeFlow CreateFlow()
    {
        using var stream = File.OpenRead(_clientFile);
        return new PkceGoogleAuthorizationCodeFlow(new GoogleAuthorizationCodeFlow.Initializer
        {
            ClientSecrets = GoogleClientSecrets.FromStream(stream).Secrets,
            Scopes = [TasksScope],
            DataStore = _tokens,
        });
    }

    private GoogleTasksApi Connect(UserCredential credential)
    {
        _credential = credential;
        return new GoogleTasksApi(Http, async (fresh, ct) =>
        {
            if (fresh) await credential.RefreshTokenAsync(ct);
            return await credential.GetAccessTokenForRequestAsync(cancellationToken: ct);
        });
    }
}
