using System.Text.Json.Nodes;
using RetroTodo.Core;

namespace RetroTodo.Core.Tests;

public sealed class BoardCardTests
{
    private static readonly CardPictures Pictures = new("data:a", "data:b", "data:c", "data:d", "data:e", "data:f");

    private static CardTask Task(int i) => new("id" + i, "task " + i, "", false, false, false);

    private static (JsonNode Card, JsonNode Data) Draw(CardSize size, int count, int page = 0, bool canAdd = true)
    {
        var (template, data) = BoardCard.Draw(new("My Tasks", Enumerable.Range(1, count).Select(Task).ToList(), canAdd), size, page, Pictures);
        return (JsonNode.Parse(template)!, JsonNode.Parse(data)!);
    }

    private static string[] Ids((JsonNode Card, JsonNode Data) card) => card.Card["body"]!.AsArray().Skip(1)
        .Where(b => (string?)b!["type"] == "ColumnSet").Select(b => (string)b!["columns"]![0]!["selectAction"]!["data"]!["id"]!).ToArray();

    [Theory]
    [InlineData(CardSize.Small, 5, 0, "id1")]
    [InlineData(CardSize.Medium, 5, 0, "id1,id2,id3,id4")]
    [InlineData(CardSize.Medium, 5, 1, "id5")]
    [InlineData(CardSize.Medium, 4, 1, "id1,id2,id3,id4")] // the page is gone, so the last one that exists
    [InlineData(CardSize.Large, 20, 2, "id17,id18,id19,id20")]
    [InlineData(CardSize.Large, 0, 3, "")]
    public void Each_size_shows_its_tasks(CardSize size, int count, int page, string expected) =>
        Assert.Equal(expected, string.Join(',', Ids(Draw(size, count, page))));

    [Theory]
    [InlineData(CardSize.Small, true, false)]
    [InlineData(CardSize.Medium, true, true)]
    [InlineData(CardSize.Large, false, false)]
    public void Tasks_can_be_added_where_they_would_show(CardSize size, bool canAdd, bool expected) =>
        Assert.Equal(expected, Draw(size, 2, 0, canAdd).Card.ToJsonString().Contains(BoardCard.NewTaskInput));

    [Fact]
    public void Typed_text_never_reaches_the_template()
    {
        const string Nasty = "${$host.hostTheme} \"quotes\" \\ **bold** šećer ☕";
        var (template, data) = BoardCard.Draw(new(Nasty, [new("1", Nasty, Nasty, true, true, true)], true), CardSize.Large, 0, Pictures);
        Assert.DoesNotContain("quotes", template);
        Assert.Equal(3, JsonNode.Parse(data)!.AsObject().Count(p => (string?)p.Value == Nasty || ((string?)p.Value)!.StartsWith("${$host")));
        Assert.NotNull(JsonNode.Parse(template));
    }

    [Fact]
    public void Long_titles_are_cut_between_letters()
    {
        var title = string.Concat(Enumerable.Repeat("👨‍👩‍👧", 40));
        var (_, data) = BoardCard.Draw(new("L", [new("1", title, "", false, false, false)], true), CardSize.Small, 0, Pictures);
        Assert.Contains(string.Concat(Enumerable.Repeat("👨‍👩‍👧", 33)) + "…", JsonNode.Parse(data)!.AsObject().Select(p => (string?)p.Value));
    }

    [Fact]
    public void Notes_show_in_the_list_and_on_their_own_page()
    {
        var task = new CardTask("7", "Dentist", "Today", true, false, false, "ask about\nthe *left* tooth");
        var (_, list) = BoardCard.Draw(new("L", [task], true), CardSize.Medium, 0, Pictures);
        Assert.Contains("Today \u00B7 ask about the *left* tooth", JsonNode.Parse(list)!.AsObject().Select(p => (string?)p.Value));

        var (template, data) = BoardCard.DrawTask(task, CardSize.Medium, Pictures);
        var input = JsonNode.Parse(template)!["body"]!.AsArray().Single(b => (string?)b!["type"] == "Input.Text")!;
        Assert.Equal(BoardCard.NotesInput, (string?)input["id"]);
        Assert.Equal(BoardCard.AddNote, (string?)input["inlineAction"]!["verb"]);
        Assert.Contains("ask about\nthe *left* tooth", Texts(data));
        Assert.DoesNotContain("tooth", template);
        Assert.Equal(BoardCard.Back, (string?)JsonNode.Parse(template)!["body"]![0]!["selectAction"]!["verb"]); // the whole top row
    }

    [Theory]
    [InlineData("1\n2\n3\n4\n5", "1\n2\n3\n4\n5")]
    [InlineData("1\r\n2\r\n3\r\n4\r\n5\r\n6", "1\n2\n3\n4\n5\u2026")]
    public void Long_notes_are_cut_so_the_card_never_overflows(string notes, string shown)
    {
        var (_, data) = BoardCard.DrawTask(new("7", "T", "", false, false, false, notes), CardSize.Medium, Pictures);
        Assert.Contains(shown, Texts(data));
        (_, data) = BoardCard.DrawTask(new("7", "T", "", false, false, false, "a\n" + new string('x', 5000)), CardSize.Medium, Pictures);
        Assert.Contains(Texts(data), t => t!.StartsWith("a\nx") && t.Length < 5 * 34 + 2 && t.EndsWith('\u2026'));
    }

    private static string?[] Texts(string data) => JsonNode.Parse(data)!.AsObject().Select(p => (string?)p.Value).ToArray();
}
