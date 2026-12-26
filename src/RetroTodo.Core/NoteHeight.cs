namespace RetroTodo.Core;

/// <summary>Decides how tall the note is and when it needs a scroll bar.</summary>
public static class NoteHeight
{
    public const double Minimum = 220;
    public const double DefaultScreenShare = 0.7;

    /// <param name="wanted">Height that would show every task.</param>
    /// <param name="workArea">Usable height of the monitor.</param>
    /// <param name="below">Space from the top of the note to the bottom of the work area.</param>
    public static (double Height, bool Scrolls) Fit(
        double wanted, double workArea, double below, double screenShare = DefaultScreenShare)
    {
        var limit = Math.Max(Minimum, Math.Min(workArea * screenShare, below));
        return (Math.Clamp(wanted, Minimum, limit), wanted > limit);
    }
}
