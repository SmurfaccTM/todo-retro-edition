using System.Globalization;
using System.Text.RegularExpressions;

namespace RetroTodo.Core;

/// <summary>A task typed in one line, with the day and time it ended in taken out of the title.</summary>
public sealed partial record QuickText(string Title, DateOnly? Due, DateTime? RemindAt)
{
    private const string Days = "mon(?:day)?|tue(?:s(?:day)?)?|wed(?:nesday)?|thu(?:r(?:s(?:day)?)?)?|fri(?:day)?|sat(?:urday)?|sun(?:day)?";
    private const string Months = "jan(?:uary)?|feb(?:ruary)?|mar(?:ch)?|apr(?:il)?|may|june?|july?|aug(?:ust)?|sep(?:t(?:ember)?)?|oct(?:ober)?|nov(?:ember)?|dec(?:ember)?";

    // Each needs some text in front of it, so a task called just "Friday" keeps its name.
    [GeneratedRegex(@"(?<=\S)\s+(?:(?:at\s+)?(?<h>\d{1,2}):(?<m>\d{2})(?:\s*(?<ap>am|pm))?|(?:at\s+)?(?<h>\d{1,2})\s*(?<ap>am|pm)|at\s+(?<h>\d{1,2}))$",
        RegexOptions.IgnoreCase | RegexOptions.CultureInvariant)]
    private static partial Regex TimeAtEnd();

    [GeneratedRegex(@"(?<=\S)\s+(?:(?<today>today)|(?<tomorrow>tomorrow)|in\s+(?<n>\d{1,3})\s+(?<unit>day|week)s?|(?:(?<next>next)\s+|on\s+)?(?<day>" + Days
        + @")|(?:on\s+)?(?<d>\d{1,2})\.?\s+(?<mon>" + Months + @")|(?:on\s+)?(?<mon>" + Months + @")\s+(?<d>\d{1,2})|(?<d>\d{1,2})\.\s?(?<mm>\d{1,2})\.)$",
        RegexOptions.IgnoreCase | RegexOptions.CultureInvariant)]
    private static partial Regex DateAtEnd();

    public static QuickText Parse(string text, DateTime now)
    {
        text = text.Trim();
        var rest = text;
        TimeOnly? time = null;
        DateOnly? date = null;
        for (var i = 0; i < 2; i++) // "fri at 9" and "at 9 fri"
        {
            if (time is null && TimeAtEnd().Match(rest) is { Success: true } t && ReadTime(t) is { } foundTime)
                (time, rest) = (foundTime, rest[..t.Index]);
            if (date is null && DateAtEnd().Match(rest) is { Success: true } d && ReadDate(d, DateOnly.FromDateTime(now)) is { } foundDate)
                (date, rest) = (foundDate, rest[..d.Index]);
        }
        if (time is not { } at) return new QuickText(rest, date, null);

        var day = date ?? DateOnly.FromDateTime(now).AddDays(at > TimeOnly.FromDateTime(now) ? 0 : 1);
        var remind = day.ToDateTime(at);
        return remind > now ? new QuickText(rest, day, remind) : new QuickText(text, null, null);
    }

    /// <summary>Reads a time as people type it: "9", "9:30", "17.45" or "930".</summary>
    public static TimeOnly? ParseTime(string text)
    {
        var match = Regex.Match(text.Trim(), @"^(\d{1,2})(?:[:.]?(\d{2}))?$", RegexOptions.CultureInvariant);
        return match.Success ? Time(match.Groups[1].Value, match.Groups[2].Value, "") : null;
    }

    private static TimeOnly? ReadTime(Match t) => Time(t.Groups["h"].Value, t.Groups["m"].Value, t.Groups["ap"].Value);

    private static TimeOnly? Time(string hours, string minutes, string half)
    {
        var h = int.Parse(hours, CultureInfo.InvariantCulture);
        var m = minutes.Length == 0 ? 0 : int.Parse(minutes, CultureInfo.InvariantCulture);
        if (half.Length > 0)
        {
            if (h is < 1 or > 12) return null;
            h = h % 12 + (half.Equals("pm", StringComparison.OrdinalIgnoreCase) ? 12 : 0);
        }
        return h < 24 && m < 60 ? new TimeOnly(h, m) : null;
    }

    private static DateOnly? ReadDate(Match match, DateOnly today)
    {
        int Number(string group) => int.Parse(match.Groups[group].Value, CultureInfo.InvariantCulture);
        string Start(string group) => match.Groups[group].Value[..3].ToLowerInvariant();

        if (match.Groups["today"].Success) return today;
        if (match.Groups["tomorrow"].Success) return today.AddDays(1);
        if (match.Groups["n"].Success)
            return today.AddDays(Number("n") * (Start("unit") == "day" ? 1 : 7));
        if (match.Groups["day"].Success)
        {
            var wanted = Array.IndexOf(["mon", "tue", "wed", "thu", "fri", "sat", "sun"], Start("day"));
            var now = ((int)today.DayOfWeek + 6) % 7;
            // "fri" is the coming Friday; "next fri" is the one in the next calendar week.
            return match.Groups["next"].Success ? today.AddDays(7 - now + wanted) : today.AddDays((wanted - now + 6) % 7 + 1);
        }

        var month = match.Groups["mm"].Success ? Number("mm")
            : Array.IndexOf(["jan", "feb", "mar", "apr", "may", "jun", "jul", "aug", "sep", "oct", "nov", "dec"], Start("mon")) + 1;
        var day = Number("d");
        if (month is < 1 or > 12 || day < 1) return null;
        foreach (var year in new[] { today.Year, today.Year + 1 })
            if (day <= DateTime.DaysInMonth(year, month) && new DateOnly(year, month, day) is var date && date >= today)
                return date;
        return null;
    }
}
