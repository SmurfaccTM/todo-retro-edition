using System.Globalization;
using System.Text.Encodings.Web;
using System.Text.Json;
using System.Text.Json.Nodes;

namespace RetroTodo.Core;

public enum CardSize { Small, Medium, Large }

public sealed record CardTask(string Id, string Title, string Caption, bool IsUrgent, bool IsDone, bool IsSubtask, string Notes = "");

/// <param name="Tasks">The unfinished tasks in view, in order.</param>
/// <param name="CanAdd">False in views where a new task would not show up.</param>
public sealed record CardContent(string Title, IReadOnlyList<CardTask> Tasks, bool CanAdd);

/// <summary>Pictures as data links. The dark ones are for when Windows is in dark mode, where the board writes in white.</summary>
public sealed record CardPictures(string PaperLight, string PaperDark, string BoxLight, string BoxDark, string TickLight, string TickDark);

/// <summary>
/// Draws the card for the Windows Widgets Board as an Adaptive Card. Everything people typed travels in the separate data
/// part, because the board would run "${...}" in the template as an expression.
/// </summary>
public sealed class BoardCard
{
    public const string Done = "done", Open = "open", Add = "add", QuickAdd = "quickadd", Page = "page", NewTaskInput = "newTask",
        Back = "back", AddNote = "addnote", OpenNote = "opennote", NotesInput = "notes";
    private static readonly JsonSerializerOptions Json = new() { Encoder = JavaScriptEncoder.UnsafeRelaxedJsonEscaping };
    private readonly JsonObject _data = [];
    private readonly CardPictures _pictures;

    private BoardCard(CardPictures pictures) => _pictures = pictures;

    public static int PerPage(CardSize size) => size switch { CardSize.Small => 1, CardSize.Medium => 4, _ => 8 };

    /// <summary>The page closest to the wanted one that exists.</summary>
    public static int ValidPage(CardSize size, int tasks, int page) =>
        size == CardSize.Small ? 0 : Math.Clamp(page, 0, Math.Max(0, (tasks - 1) / PerPage(size)));

    /// <summary>The list of tasks.</summary>
    public static (string Template, string Data) Draw(CardContent content, CardSize size, int page, CardPictures pictures)
    {
        var card = new BoardCard(pictures);
        return card.Finish(card.Body(content, size, ValidPage(size, content.Tasks.Count, page)));
    }

    /// <summary>One task with its notes, which can be added to. The small card has no room for this.</summary>
    public static (string Template, string Data) DrawTask(CardTask task, CardSize size, CardPictures pictures)
    {
        var card = new BoardCard(pictures);
        return card.Finish(card.TaskBody(task, size));
    }

    private (string Template, string Data) Finish(JsonArray body)
    {
        var template = new JsonObject
        {
            ["type"] = "AdaptiveCard",
            ["$schema"] = "http://adaptivecards.io/schemas/adaptive-card.json",
            ["version"] = "1.5",
            ["backgroundImage"] = new JsonObject { ["url"] = ByTheme(_pictures.PaperLight, _pictures.PaperDark), ["fillMode"] = "Cover" },
            ["body"] = body,
        };
        return (template.ToJsonString(Json), _data.ToJsonString(Json));
    }

    private JsonArray Body(CardContent content, CardSize size, int page)
    {
        var tasks = content.Tasks;
        var open = tasks.Count(t => !t.IsDone);
        var body = new JsonArray { Header(content.Title, open, size, page, tasks.Count) };
        if (tasks.Count == 0)
            body.Add(new JsonObject { ["type"] = "TextBlock", ["text"] = "Nothing to do here", ["isSubtle"] = true, ["spacing"] = "Small" });
        foreach (var task in tasks.Skip(page * PerPage(size)).Take(PerPage(size)))
            body.Add(Row(task));
        if (size != CardSize.Small && content.CanAdd) body.Add(AddLine());
        return body;
    }

    private JsonArray TaskBody(CardTask task, CardSize size)
    {
        var back = Arrow("\u2039", true, "ExtraLarge", "36px");
        var words = Column("stretch", Written(Shorten(task.Title, 70), bold: true));
        if (task.Caption.Length > 0) words["items"]!.AsArray().Add(Written(task.Caption, small: true, subtle: !task.IsUrgent, urgent: task.IsUrgent));
        var notes = task.Notes.Trim().Length == 0 ? Written("No notes yet", subtle: true)
            : Written(FitLines(task.Notes.Trim(), size == CardSize.Large ? 12 : 5));
        notes["height"] = "stretch";
        return
        [
            // The whole row goes back, not just the arrow.
            new JsonObject
            {
                ["type"] = "ColumnSet", ["columns"] = new JsonArray { back, words }, ["selectAction"] = Action(Back, "Back to the list", []),
            },
            notes,
            // One line only. A box with several lines grows while typing, and the board then drops it from the card.
            new JsonObject
            {
                ["type"] = "Input.Text", ["id"] = NotesInput, ["placeholder"] = "add to the notes\u2026", ["maxLength"] = 1024,
                ["inlineAction"] = Action(AddNote, "Add", new JsonObject { ["id"] = task.Id }),
            },
            new JsonObject
            {
                ["type"] = "ActionSet",
                ["actions"] = new JsonArray { Action(OpenNote, "Open on the note", new JsonObject { ["id"] = task.Id }) },
            },
        ];
    }

    private JsonObject Header(string title, int open, CardSize size, int page, int tasks)
    {
        var columns = new JsonArray
        {
            Column("stretch", Written(Shorten(title, 24), bold: true)),
        };
        var last = Math.Max(0, (tasks - 1) / PerPage(size));
        if (size != CardSize.Small && last > 0)
        {
            columns.Add(PageButton("\u2039", "Previous tasks", page - 1, page > 0));
            columns.Add(Column("auto", Subtle($"{page + 1}/{last + 1}")));
            columns.Add(PageButton("\u203A", "Next tasks", page + 1, page < last));
        }
        else columns.Add(Column("auto", Subtle(open == 1 ? "1 task" : string.Create(CultureInfo.InvariantCulture, $"{open} tasks"))));
        return new JsonObject { ["type"] = "ColumnSet", ["columns"] = columns };
    }

    private JsonObject PageButton(string sign, string name, int page, bool enabled)
    {
        var column = Arrow(sign, enabled, "Large", "24px"); // any taller, and a full list no longer fits
        if (enabled) column["selectAction"] = Action(Page, name, new JsonObject { ["page"] = page });
        return column;
    }

    /// <summary>An arrow with enough room around it to be easy to click.</summary>
    private static JsonObject Arrow(string sign, bool enabled, string size, string height)
    {
        var column = Column("36px", new JsonObject
        {
            ["type"] = "TextBlock", ["text"] = sign, ["size"] = size, ["weight"] = "Bolder", ["isSubtle"] = !enabled,
            ["horizontalAlignment"] = "Center",
        });
        column["minHeight"] = height;
        column["spacing"] = "None";
        return column;
    }

    private JsonObject Row(CardTask task)
    {
        var box = Column("auto", new JsonObject
        {
            ["type"] = "Image",
            ["url"] = task.IsDone ? ByTheme(_pictures.TickLight, _pictures.TickDark) : ByTheme(_pictures.BoxLight, _pictures.BoxDark),
            ["width"] = "22px", ["height"] = "22px", ["altText"] = task.IsDone ? "Done" : "Not done",
        });
        if (!task.IsDone) box["selectAction"] = Action(Done, Text("Done: " + task.Title), new JsonObject { ["id"] = task.Id });

        var words = Column("stretch", Written(Shorten(task.Title, task.IsSubtask ? 30 : 34), subtle: task.IsDone, struck: task.IsDone));
        // The start of the notes goes on the same line as the date, so eight tasks still fit.
        var caption = string.Join(" \u00B7 ", new[] { task.Caption, task.Notes.Trim() }.Where(t => t.Length > 0));
        if (caption.Length > 0) words["items"]!.AsArray().Add(Written(Shorten(caption, 40), small: true, subtle: !task.IsUrgent, urgent: task.IsUrgent));
        words["selectAction"] = Action(Open, Text("Open: " + task.Title), new JsonObject { ["id"] = task.Id });

        var columns = new JsonArray();
        if (task.IsSubtask)
            columns.Add(new JsonObject { ["type"] = "Column", ["width"] = "14px", ["items"] = new JsonArray() });
        columns.Add(box);
        columns.Add(words);
        return new JsonObject { ["type"] = "ColumnSet", ["spacing"] = "Small", ["columns"] = columns };
    }

    private static JsonObject AddLine() => new()
    {
        ["type"] = "Input.Text", ["id"] = NewTaskInput, ["placeholder"] = "write something\u2026", ["maxLength"] = 1024,
        ["spacing"] = "Small", ["inlineAction"] = Action(Add, "Add", []),
    };

    /// <summary>Text shown exactly as it was written; a text block would turn "*" or "- " into formatting.</summary>
    private JsonObject Written(string text, bool bold = false, bool small = false, bool subtle = false, bool urgent = false, bool struck = false) => new()
    {
        ["type"] = "RichTextBlock",
        ["spacing"] = small ? "None" : "Default",
        ["inlines"] = new JsonArray
        {
            new JsonObject
            {
                ["type"] = "TextRun", ["text"] = Text(text), ["weight"] = bold ? "Bolder" : "Default", ["size"] = small ? "Small" : bold ? "Medium" : "Default",
                ["isSubtle"] = subtle, ["color"] = urgent ? "Attention" : "Default", ["strikethrough"] = struck,
            },
        },
    };

    private static JsonObject Subtle(string text) => new()
    {
        ["type"] = "TextBlock", ["text"] = text, ["isSubtle"] = true, ["size"] = "Small",
    };

    private static JsonObject Column(string width, JsonObject item) => new()
    {
        ["type"] = "Column", ["width"] = width, ["verticalContentAlignment"] = "Center", ["items"] = new JsonArray { item },
    };

    private static JsonObject Action(string verb, string title, JsonObject data) => new()
    {
        ["type"] = "Action.Execute", ["verb"] = verb, ["title"] = title, ["data"] = data,
    };

    private string Text(string text)
    {
        var name = $"t{_data.Count}";
        _data[name] = text;
        return $"${{{name}}}";
    }

    private string ByTheme(string light, string dark)
    {
        // Pictures are long, so each is sent only once.
        string Name(string picture)
        {
            var name = "p" + (uint)StableHash(picture);
            _data[name] = picture;
            return name;
        }
        return $"${{if($host.hostTheme == 'dark', {Name(dark)}, {Name(light)})}}";
    }

    private static int StableHash(string text)
    {
        var hash = 17;
        foreach (var c in text) hash = unchecked(hash * 31 + c);
        return hash;
    }

    /// <summary>The first lines of a text, counting long lines as several. The board drops whatever does not fit.</summary>
    private static string FitLines(string text, int lines)
    {
        const int Width = 34;
        var kept = new List<string>();
        foreach (var line in text.ReplaceLineEndings("\n").Split('\n'))
        {
            if (lines <= 0)
            {
                kept[^1] = kept[^1].TrimEnd() + "\u2026";
                break;
            }
            var letters = new StringInfo(line);
            var needed = Math.Max(1, (letters.LengthInTextElements + Width - 1) / Width);
            if (needed > lines)
            {
                kept.Add(letters.SubstringByTextElements(0, lines * Width - 1).TrimEnd() + "\u2026");
                break;
            }
            kept.Add(line);
            lines -= needed;
        }
        return string.Join('\n', kept);
    }

    private static string Shorten(string text, int length)
    {
        var line = string.Join(' ', text.Split((char[]?)null, StringSplitOptions.RemoveEmptyEntries));
        var letters = new StringInfo(line); // whole letters, so an emoji is never cut in half
        return letters.LengthInTextElements <= length ? line : letters.SubstringByTextElements(0, length - 1).TrimEnd() + "\u2026";
    }
}
