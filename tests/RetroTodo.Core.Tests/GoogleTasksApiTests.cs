using System.Net;
using RetroTodo.Core;

namespace RetroTodo.Core.Tests;

public sealed class GoogleTasksApiTests
{
    private sealed class Server(params (HttpStatusCode Status, string Body)[] answers) : HttpMessageHandler
    {
        private int _next;
        public List<string> Requests { get; } = [];

        protected override async Task<HttpResponseMessage> SendAsync(HttpRequestMessage r, CancellationToken ct)
        {
            Requests.Add($"{r.Method} {r.RequestUri!.PathAndQuery} [{r.Headers.Authorization}] "
                         + (r.Content is null ? "" : await r.Content.ReadAsStringAsync(ct)));
            var (status, body) = answers[_next++];
            return new HttpResponseMessage(status) { Content = new StringContent(body) };
        }
    }

    private static GoogleTasksApi Api(Server server) =>
        new(new HttpClient(server), (fresh, _) => Task.FromResult(fresh ? "new" : "old"));

    [Fact]
    public async Task Reads_every_page()
    {
        var server = new Server(
            (HttpStatusCode.OK, """{"items":[{"id":"1","title":"Čaj","due":"2027-01-02T00:00:00.000Z","status":"needsAction","updated":"2026-12-26T10:00:00.000Z","position":"01"}],"nextPageToken":"p/2"}"""),
            (HttpStatusCode.OK, """{"items":[{"id":"2","status":"completed","completed":"2026-12-25T10:00:00.000Z","updated":"2026-12-26T10:00:00.000Z","deleted":true,"parent":"1"}]}"""));
        var tasks = await Api(server).GetChangesAsync("L", new DateTimeOffset(2026, 12, 1, 1, 0, 0, TimeSpan.FromHours(1)), default);

        Assert.Equal(new TaskFields("Čaj", "", new DateOnly(2027, 1, 2), false), tasks[0].Fields);
        Assert.Equal((true, true, "1", ""), (tasks[1].Deleted, tasks[1].Fields.Done, tasks[1].Parent, tasks[1].Fields.Title));
        Assert.Contains("updatedMin=2026-12-01T00%3A00%3A00.000Z", server.Requests[0]);
        Assert.Contains("showHidden=true", server.Requests[0]);
        Assert.Contains("pageToken=p%2F2", server.Requests[1]);
    }

    [Fact]
    public async Task Patch_sends_only_changes_and_clears_with_null()
    {
        var server = new Server((HttpStatusCode.OK, "{}"));
        await Api(server).PatchAsync("L", "7", new("t", "n", new DateOnly(2027, 1, 2), true), new("t", "n", null, false), null, default);
        Assert.StartsWith("PATCH /tasks/v1/lists/L/tasks/7 ", server.Requests[0]);
        Assert.EndsWith("""{"due":null,"status":"needsAction","completed":null}""", server.Requests[0]);
    }

    [Fact]
    public async Task Expired_token_is_refreshed_once()
    {
        var server = new Server((HttpStatusCode.Unauthorized, ""), (HttpStatusCode.OK, """{"id":"new-id"}"""));
        Assert.Equal("new-id", await Api(server).InsertAsync("L", new("t", "", new DateOnly(2027, 1, 2), false), null, "par", "prev", default));
        Assert.Contains("[Bearer new]", server.Requests[1]);
        Assert.Contains("?parent=par&previous=prev", server.Requests[1]);
        Assert.Contains("\"due\":\"2027-01-02T00:00:00.000Z\"", server.Requests[1]);
    }

    [Fact]
    public async Task Errors_carry_googles_message()
    {
        var server = new Server((HttpStatusCode.Forbidden, """{"error":{"message":"API not enabled"}}"""));
        var e = await Assert.ThrowsAsync<TasksApiException>(() => Api(server).DeleteAsync("L", "1", default));
        Assert.Equal("API not enabled", e.Message);
        Assert.False(e.IsRejected);
    }

    [Fact]
    public async Task Moves_and_lists_use_the_right_requests()
    {
        var server = new Server((HttpStatusCode.OK, "{}"), (HttpStatusCode.OK, """{"id":"9"}"""),
            (HttpStatusCode.OK, """{"items":[{"id":"L1","title":"Posao"}]}"""), (HttpStatusCode.OK, """{"id":"L2"}"""),
            (HttpStatusCode.OK, "{}"), (HttpStatusCode.NoContent, ""));
        var api = Api(server);
        await api.MoveAsync("L", "7", null, "p&1", default);
        Assert.Equal("9", await api.MoveToListAsync("L", "7", "M", default));
        Assert.Equal([new RemoteList("L1", "Posao")], await api.GetListsAsync(default));
        Assert.Equal("L2", await api.InsertListAsync("New", default));
        await api.RenameListAsync("L2", "Newer", default);
        await api.DeleteListAsync("L2", default);
        Assert.Equal(
        [
            "POST /tasks/v1/lists/L/tasks/7/move?previous=p%261",
            "POST /tasks/v1/lists/L/tasks/7/move?destinationTasklist=M",
            "GET /tasks/v1/users/@me/lists?maxResults=100",
            "POST /tasks/v1/users/@me/lists",
            "PATCH /tasks/v1/users/@me/lists/L2",
            "DELETE /tasks/v1/users/@me/lists/L2",
        ], server.Requests.Select(r => r[..r.IndexOf(" [", StringComparison.Ordinal)]));
    }
}
