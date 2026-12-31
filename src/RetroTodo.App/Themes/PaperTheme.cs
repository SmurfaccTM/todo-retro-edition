using System.IO;
using System.Windows;
using System.Windows.Media;
using System.Windows.Media.Imaging;

namespace RetroTodo.App.Themes;

/// <summary>The colours of one kind of paper. All pens stay readable on it (contrast of at least 4.5 to 1).</summary>
public sealed record PaperTheme(string Name, string Top, string Middle, string Bottom, string Edge, string CurlLight, string CurlDark,
    string FadedInk, string RedPen, string Rule)
{
    private const string DarkRed = "#9A1410";

    public static readonly IReadOnlyList<PaperTheme> All =
    [
        new("Yellow", "#FDF6A6", "#FBEE84", "#F3DF6A", "#DCC75A", "#FFFBD0", "#C7AE42", "#5F5A35", "#B3201B", "#6689AECF"),
        new("Pink", "#FFDDE8", "#FFC4D6", "#F7A8C1", "#E08BA8", "#FFF0F5", "#C9708E", "#6B2F45", DarkRed, "#66A07FA8"),
        new("Blue", "#DDF0FF", "#BFE0FB", "#A3CDF0", "#7FB0D8", "#F0F9FF", "#6C9CC4", "#2F4C63", DarkRed, "#66507CA8"),
        new("Green", "#E4F8CF", "#CDEFAE", "#B3DF8E", "#93C46C", "#F4FDE9", "#7FAF58", "#3E522B", DarkRed, "#667FA0B8"),
    ];

    public static PaperTheme Named(string? name) => All.FirstOrDefault(p => p.Name == name) ?? All[0];

    public Brush Swatch => Solid(Middle);

    public Brush SwatchEdge => Solid(CurlDark);

    /// <summary>Puts these colours in place everywhere, or Windows' own colours in high contrast.</summary>
    public void Apply(ResourceDictionary resources, bool plainFont, bool highContrast)
    {
        resources["HandFont"] = new FontFamily(plainFont ? "Segoe UI" : "Segoe Print, Segoe UI");
        if (highContrast)
        {
            foreach (var key in new[] { "InkBrush", "FadedInkBrush", "RedPenBrush", "RuleBrush", "PaperEdgeBrush" })
                resources[key] = SystemColors.WindowTextBrush;
            foreach (var key in new[] { "PaperBrush", "PaperCurlBrush", "FieldBrush", "HoverBrush", "TapeBrush" })
                resources[key] = SystemColors.WindowBrush;
            return;
        }
        resources["PaperBrush"] = Gradient(new Point(0.25, 1), (Top, 0), (Middle, 0.75), (Bottom, 1));
        resources["PaperEdgeBrush"] = Solid(Edge);
        resources["PaperCurlBrush"] = Gradient(new Point(1, 1), (CurlLight, 0), (Bottom, 0.45), (CurlDark, 0.55));
        resources["RuleBrush"] = Solid(Rule);
        resources["InkBrush"] = Solid("#1F2F6B");
        resources["FadedInkBrush"] = Solid(FadedInk);
        resources["RedPenBrush"] = Solid(RedPen);
        resources["HoverBrush"] = Solid("#40" + CurlDark[1..]);
        resources["FieldBrush"] = Solid("#66FFFFFF");
        resources["TapeBrush"] = Solid("#A8F4F0DC");
    }

    /// <summary>The background of the Widgets Board card as a PNG. Dark mode gets a dark sheet, because the board writes in white there.</summary>
    public byte[] CardPicture(bool dark)
    {
        static string Darken(string color, double amount)
        {
            var c = (Color)ColorConverter.ConvertFromString(color);
            return Color.FromRgb((byte)(c.R * amount), (byte)(c.G * amount), (byte)(c.B * amount)).ToString();
        }
        var visual = new DrawingVisual();
        using (var dc = visual.RenderOpen())
            dc.DrawRectangle(dark ? Gradient(new Point(0.3, 1), (Darken(Bottom, 0.3), 0), (Darken(Bottom, 0.21), 1))
                : Gradient(new Point(0.3, 1), (Top, 0), (Bottom, 1)), null, new Rect(0, 0, 60, 92));
        var bitmap = new RenderTargetBitmap(60, 92, 96, 96, PixelFormats.Pbgra32);
        bitmap.Render(visual);
        var png = new PngBitmapEncoder { Frames = { BitmapFrame.Create(bitmap) } };
        using var stream = new MemoryStream();
        png.Save(stream);
        return stream.ToArray();
    }

    private static SolidColorBrush Solid(string color)
    {
        var brush = new SolidColorBrush((Color)ColorConverter.ConvertFromString(color));
        brush.Freeze();
        return brush;
    }

    private static LinearGradientBrush Gradient(Point end, params (string Color, double Offset)[] stops)
    {
        var brush = new LinearGradientBrush(
            new GradientStopCollection(stops.Select(s => new GradientStop((Color)ColorConverter.ConvertFromString(s.Color), s.Offset))), new Point(0, 0), end);
        brush.Freeze();
        return brush;
    }
}
