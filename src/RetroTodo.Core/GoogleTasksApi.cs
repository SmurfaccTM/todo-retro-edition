using System.Globalization;
using System.Net;
using System.Net.Http.Headers;
using System.Text;
using System.Text.Json.Nodes;

namespace RetroTodo.Core;

/// <summary>Talks to the Google Tasks web service.</summary>
/// <param name="getToken">Gives an access token; the argument asks for a fresh one.</param>
public sealed class GoogleTasksApi(HttpClient http, Func<bool, CancellationToken, Task<string>> getToken) : ITasksApi
{
    private const string Root = "https://tasks.googleapis.com/tasks/v1/";
    private const string Lists = "users/@me/lists";

    public async Task<string> GetDefaultListIdAsync(CancellationToken ct) =>
        (string)(await SendAsync(HttpMethod.Get, "users/@me/lists/@default", null, ct))!["id"]!;

    public async Task<IReadOnlyList<RemoteList>> GetListsAsync(CancellationToken ct) =>
        (await PagesAsync(Lists + "?maxResults=100", ct))
            .Select(l => new RemoteList((string)l["id"]!, (string?)l["title"] ?? "")).ToList();

    public async Task<string> InsertListAsync(string title, CancellationToken ct) =>
        (string)(await SendAsync(HttpMethod.Post, Lists, new JsonObject { ["title"] = title }, ct))!["id"]!;

    public Task RenameListAsync(string listId, string title, CancellationToken ct) =>
        SendAsync(HttpMethod.Patch, $"{Lists}/{Uri.EscapeDataString(listId)}", new JsonObject { ["title"] = title }, ct);

    public Task DeleteListAsync(string listId, CancellationToken ct) =>
        SendAsync(HttpMethod.Delete, $"{Lists}/{Uri.EscapeDataString(listId)}", null, ct);

    public Task<IReadOnlyList<RemoteTask>> GetActiveAsync(string listId, CancellationToken ct) =>
        ListAsync(listId, "showCompleted=false", ct);

    public Task<IReadOnlyList<RemoteTask>> GetChangesAsync(string listId, DateTimeOffset? since, CancellationToken ct) =>
        ListAsync(listId, "showCompleted=true&showHidden=true&showDeleted=true"
            + (since is { } s ? "&updatedMin=" + Uri.EscapeDataString(Time(s)) : ""), ct);

    public async Task<string> InsertAsync(
        string listId, TaskFields task, DateTimeOffset? completedAt, string? parentId, string? afterId, CancellationToken ct)
    {
        var body = new JsonObject { ["title"] = task.Title, ["notes"] = task.Notes };
        if (task.Due is not null) body["due"] = Date(task.Due);
        if (task.Done) SetDone(body, true, completedAt);
        return (string)(await SendAsync(HttpMethod.Post, Tasks(listId) + Place(parentId, afterId), body, ct))!["id"]!;
    }

    public Task PatchAsync(
        string listId, string id, TaskFields old, TaskFields now, DateTimeOffset? completedAt, CancellationToken ct)
    {
        var body = new JsonObject();
        if (now.Title != old.Title) body["title"] = now.Title;
        if (now.Notes != old.Notes) body["notes"] = now.Notes;
        if (now.Due != old.Due) body["due"] = Date(now.Due);
        if (now.Done != old.Done) SetDone(body, now.Done, completedAt);
        return SendAsync(HttpMethod.Patch, $"{Tasks(listId)}/{Uri.EscapeDataString(id)}", body, ct);
    }

    public Task MoveAsync(string listId, string id, string? parentId, string? afterId, CancellationToken ct) =>
        SendAsync(HttpMethod.Post, $"{Tasks(listId)}/{Uri.EscapeDataString(id)}/move{Place(parentId, afterId)}", null, ct);

    public async Task<string> MoveToListAsync(string listId, string id, string newListId, CancellationToken ct) =>
        (string)(await SendAsync(HttpMethod.Post,
            $"{Tasks(listId)}/{Uri.EscapeDataString(id)}/move?destinationTasklist={Uri.EscapeDataString(newListId)}", null, ct))!["id"]!;

    public Task DeleteAsync(string listId, string id, CancellationToken ct) =>
        SendAsync(HttpMethod.Delete, $"{Tasks(listId)}/{Uri.EscapeDataString(id)}", null, ct);

    private async Task<IReadOnlyList<RemoteTask>> ListAsync(string listId, string filter, CancellationToken ct) =>
        (await PagesAsync($"{Tasks(listId)}?maxResults=100&{filter}", ct)).Select(Read).ToList();

    private async Task<List<JsonNode>> PagesAsync(string path, CancellationToken ct)
    {
        var items = new List<JsonNode>();
        string? page = null;
        do
        {
            var answer = (await SendAsync(HttpMethod.Get,
                path + (page is null ? "" : "&pageToken=" + Uri.EscapeDataString(page)), null, ct))!;
            items.AddRange((answer["items"]?.AsArray() ?? []).Select(t => t!));
            page = (string?)answer["nextPageToken"];
        } while (!string.IsNullOrEmpty(page));
        return items;
    }

    private static string Place(string? parentId, string? afterId)
    {
        var parts = new List<string>();
        if (parentId is not null) parts.Add("parent=" + Uri.EscapeDataString(parentId));
        if (afterId is not null) parts.Add("previous=" + Uri.EscapeDataString(afterId));
        return parts.Count == 0 ? "" : "?" + string.Join('&', parts);
    }

    private static RemoteTask Read(JsonNode t) => new((string)t["id"]!, new TaskFields(
        (string?)t["title"] ?? "",
        (string?)t["notes"] ?? "",
        // Google only keeps the date; the time part is always midnight UTC.
        (string?)t["due"] is { Length: >= 10 } due
            ? DateOnly.ParseExact(due[..10], "yyyy-MM-dd", CultureInfo.InvariantCulture) : null,
        (string?)t["status"] == "completed"))
    {
        CompletedAt = ReadTime(t["completed"]),
        Updated = ReadTime(t["updated"]) ?? DateTimeOffset.MinValue,
        Deleted = (bool?)t["deleted"] ?? false,
        Position = (string?)t["position"] ?? "",
        Parent = (string?)t["parent"],
    };

    private static DateTimeOffset? ReadTime(JsonNode? node) =>
        (string?)node is { } text ? DateTimeOffset.Parse(text, CultureInfo.InvariantCulture) : null;

    private static void SetDone(JsonObject body, bool done, DateTimeOffset? at)
    {
        body["status"] = done ? "completed" : "needsAction";
        body["completed"] = done && at is { } time ? Time(time) : null;
    }

    private static string? Date(DateOnly? date) =>
        date?.ToString("yyyy-MM-dd'T00:00:00.000Z'", CultureInfo.InvariantCulture);

    private static string Time(DateTimeOffset time) =>
        time.UtcDateTime.ToString("yyyy-MM-dd'T'HH:mm:ss.fff'Z'", CultureInfo.InvariantCulture);

    private static string Tasks(string listId) => $"lists/{Uri.EscapeDataString(listId)}/tasks";

    private async Task<JsonNode?> SendAsync(HttpMethod method, string path, JsonObject? body, CancellationToken ct)
    {
        for (var retry = false; ; retry = true)
        {
            using var request = new HttpRequestMessage(method, Root + path);
            request.Headers.Authorization = new AuthenticationHeaderValue("Bearer", await getToken(retry, ct));
            if (body is not null)
                request.Content = new StringContent(body.ToJsonString(), Encoding.UTF8, "application/json");

            using var response = await http.SendAsync(request, ct);
            if (response.StatusCode == HttpStatusCode.Unauthorized && !retry) continue;
            var text = await response.Content.ReadAsStringAsync(ct);
            if (!response.IsSuccessStatusCode) throw new TasksApiException(response.StatusCode, Message(text, response));
            return text.Length == 0 ? null : JsonNode.Parse(text);
        }
    }

    private static string Message(string text, HttpResponseMessage response)
    {
        try
        {
            if ((string?)JsonNode.Parse(text)?["error"]?["message"] is { Length: > 0 } message) return message;
        }
        catch (Exception e) when (e is System.Text.Json.JsonException or InvalidOperationException)
        {
            // Not Google's usual error format; fall through to the status.
        }
        return $"Google answered {(int)response.StatusCode} {response.ReasonPhrase}";
    }
}
