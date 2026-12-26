using System.Globalization;

namespace RetroTodo.Core;

public static class DueLabel
{
    public static string For(DateOnly due, DateOnly today)
    {
        var culture = CultureInfo.InvariantCulture; // English, like the rest of the app
        return (due.DayNumber - today.DayNumber) switch
        {
            0 => "Today",
            1 => "Tomorrow",
            -1 => "Yesterday",
            > 1 and < 7 => due.ToString("dddd", culture),
            _ when due.Year == today.Year => due.ToString("d MMM", culture),
            _ => due.ToString("d MMM yyyy", culture),
        };
    }
}
