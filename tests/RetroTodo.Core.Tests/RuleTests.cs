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
}
