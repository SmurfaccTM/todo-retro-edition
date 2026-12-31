using System.Runtime.InteropServices;

namespace RetroTodo.App.Note;

internal static partial class NativeWindow
{
    public const int WmWindowPosChanging = 0x0046, WmSysCommand = 0x0112, ScClose = 0xF060;
    public const uint NoSize = 0x0001, NoMove = 0x0002, NoZOrder = 0x0004, NoActivate = 0x0010;
    public static readonly nint Bottom = 1;
    private const uint NearestMonitor = 2;

    [StructLayout(LayoutKind.Sequential)]
    public struct Rect { public int Left, Top, Right, Bottom; }

    [StructLayout(LayoutKind.Sequential)]
    public struct WindowPos { public nint Window, After; public int X, Y, Width, Height; public uint Flags; }

    [StructLayout(LayoutKind.Sequential)]
    private struct MonitorInfo { public int Size; public Rect Monitor, Work; public uint Flags; }

    [LibraryImport("user32.dll")]
    [return: MarshalAs(UnmanagedType.Bool)]
    public static partial bool GetWindowRect(nint window, out Rect rect);

    [LibraryImport("user32.dll")]
    [return: MarshalAs(UnmanagedType.Bool)]
    public static partial bool SetWindowPos(nint window, nint after, int x, int y, int width, int height, uint flags);

    [LibraryImport("user32.dll")]
    private static partial nint MonitorFromRect(in Rect rect, uint flags);

    [LibraryImport("user32.dll", EntryPoint = "GetMonitorInfoW")]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static partial bool GetMonitorInfo(nint monitor, ref MonitorInfo info);

    [StructLayout(LayoutKind.Sequential)]
    private struct Point { public int X, Y; }

    [LibraryImport("user32.dll")]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static partial bool GetCursorPos(out Point point);

    public static Rect WorkAreaAtMouse()
    {
        GetCursorPos(out var p);
        return WorkArea(new Rect { Left = p.X, Top = p.Y, Right = p.X + 1, Bottom = p.Y + 1 });
    }

    /// <summary>Usable area, in pixels, of the monitor nearest to a rectangle.</summary>
    public static Rect WorkArea(in Rect near)
    {
        var info = new MonitorInfo { Size = Marshal.SizeOf<MonitorInfo>() };
        GetMonitorInfo(MonitorFromRect(near, NearestMonitor), ref info);
        return info.Work;
    }
}
