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
}
