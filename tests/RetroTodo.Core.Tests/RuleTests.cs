using RetroTodo.Core;

namespace RetroTodo.Core.Tests;

public class RuleTests
{
    [Theory]
    [InlineData(0, "Today")]
    [InlineData(1, "Tomorrow")]
    [InlineData(-1, "Yesterday")]
    [InlineData(2, "Wednesday")]
    [InlineData(6, "Sunday")]
    [InlineData(7, "22 Jun")]
    [InlineData(-2, "13 Jun")]
    [InlineData(365, "15 Jun 2027")]
    public void Due_dates_read_naturally(int offset, string expected)
    {
        var today = new DateOnly(2026, 6, 15); // Monday
        Assert.Equal(expected, DueLabel.For(today.AddDays(offset), today));
    }

    [Theory]
    [InlineData(100, 1000, 900, 220, false)]  // nearly empty: minimum size
    [InlineData(500, 1000, 900, 500, false)]  // grows with content
    [InlineData(700, 1000, 900, 700, false)]  // exactly at the limit
    [InlineData(701, 1000, 900, 700, true)]   // past the limit: scroll
    [InlineData(600, 1000, 400, 400, true)]   // low on the screen: stop at the bottom edge
    [InlineData(600, 1000, 50, 220, true)]    // never smaller than the minimum
    public void Note_grows_then_scrolls(double wanted, double work, double below, double height, bool scrolls)
        => Assert.Equal((height, scrolls), NoteHeight.Fit(wanted, work, below));

    // Rows: a, a1 and a2 (subtasks of a), b
    [Theory]
    [InlineData(0, true, true, 0, null, null)] // nothing above to belong to
    [InlineData(1, false, true, 1, "a", null)] // above a's first subtask
    [InlineData(2, false, true, 2, "a", "a1")] // between subtasks
    [InlineData(3, false, true, 3, null, "a")] // below the family, held left
    [InlineData(3, true, true, 3, "a", "a2")] // below the family, held right
    [InlineData(4, true, true, 4, "b", null)]
    [InlineData(4, false, true, 4, null, "b")]
    [InlineData(1, true, false, 3, null, "a")] // a task with subtasks skips past the family
    public void Dropping_a_task(int gap, bool wantSub, bool canBeSub, int landsAt, string? parent, string? previous) =>
        Assert.Equal(new DropPlace(landsAt, parent, previous),
            TaskOrder.Drop([("a", null), ("a1", "a"), ("a2", "a"), ("b", null)], gap, wantSub, canBeSub));

    // Now: Thursday 31 December 2026, 10:00
    [Theory]
    [InlineData("Buy milk", "Buy milk", null, null)]
    [InlineData("Buy milk tomorrow", "Buy milk", "2027-01-01", null)]
    [InlineData("Buy milk TODAY ", "Buy milk", "2026-12-31", null)]
    [InlineData("Dentist fri", "Dentist", "2027-01-01", null)]
    [InlineData("Dentist on Thursday", "Dentist", "2027-01-07", null)] // today is Thursday, so the coming one
    [InlineData("Dentist next fri", "Dentist", "2027-01-08", null)]
    [InlineData("Dentist fri at 9", "Dentist", "2027-01-01", "2027-01-01 09:00")]
    [InlineData("Dentist 5pm tomorrow", "Dentist", "2027-01-01", "2027-01-01 17:00")]
    [InlineData("Call mum 17:30", "Call mum", "2026-12-31", "2026-12-31 17:30")]
    [InlineData("Call mum at 9", "Call mum", "2027-01-01", "2027-01-01 09:00")] // 9 has passed
    [InlineData("Call mum today at 9", "Call mum today at 9", null, null)] // impossible, so left alone
    [InlineData("Pay rent 5 Jan", "Pay rent", "2027-01-05", null)]
    [InlineData("Pay rent january 5", "Pay rent", "2027-01-05", null)]
    [InlineData("Pay rent 5.1.", "Pay rent", "2027-01-05", null)]
    [InlineData("Water plants in 2 weeks", "Water plants", "2027-01-14", null)]
    [InlineData("Party 31 feb", "Party 31 feb", null, null)]
    [InlineData("Friday", "Friday", null, null)]
    [InlineData("tomorrow at 9", "tomorrow", "2027-01-01", "2027-01-01 09:00")]
    [InlineData("Buy sun cream", "Buy sun cream", null, null)]
    [InlineData("Catch the moon", "Catch the moon", null, null)]
    [InlineData("Pay 12.50", "Pay 12.50", null, null)]
    [InlineData("Read chapter 7", "Read chapter 7", null, null)]
    [InlineData("Train 25:00", "Train 25:00", null, null)]
    public void Quick_add_understands_endings(string text, string title, string? due, string? remind) =>
        Assert.Equal(new QuickText(title, due is null ? null : DateOnly.Parse(due), remind is null ? null : DateTime.Parse(remind)),
            QuickText.Parse(text, new DateTime(2026, 12, 31, 10, 0, 0)));

    [Theory]
    [InlineData("9", "09:00")]
    [InlineData(" 17.45", "17:45")]
    [InlineData("930", "09:30")]
    [InlineData("24", null)]
    [InlineData("soon", null)]
    public void Times_as_people_type_them(string text, string? time) =>
        Assert.Equal(time is null ? null : TimeOnly.Parse(time), QuickText.ParseTime(text));

    [Theory]
    [InlineData("", 0, false)]
    [InlineData("31", 1, true)]
    [InlineData("29,30,31", 3, true)]
    [InlineData("28,29,30", 3, false)] // still alive until midnight
    [InlineData("28,29", 0, false)] // missed the 30th
    [InlineData("27,29,30,31", 3, true)]
    public void Streaks_count_days_in_a_row(string days, int expected, bool today) => Assert.Equal(new Streak(expected, today),
        Streak.Of(days.Split(',', StringSplitOptions.RemoveEmptyEntries).Select(d => new DateOnly(2026, 12, int.Parse(d))).ToHashSet(),
            new DateOnly(2026, 12, 31)));
}
