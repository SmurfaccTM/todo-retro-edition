namespace RetroTodo.Core;

/// <summary>Days in a row on which at least one task was finished.</summary>
/// <param name="Today">False when nothing has been finished yet today, so the streak still needs saving.</param>
public readonly record struct Streak(int Days, bool Today)
{
    public static Streak Of(IReadOnlySet<DateOnly> days, DateOnly today)
    {
        var done = days.Contains(today);
        var day = done ? today : today.AddDays(-1);
        var count = 0;
        for (; days.Contains(day); day = day.AddDays(-1))
            count++;
        return new Streak(count, done);
    }
}
