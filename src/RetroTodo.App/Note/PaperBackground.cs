using System.Windows;
using System.Windows.Media;

namespace RetroTodo.App.Note;

/// <summary>Draws the sheet of paper with a slightly bowed bottom edge and a curled corner.</summary>
public sealed class PaperBackground : FrameworkElement
{
    private const double Curl = 24;

    public static readonly DependencyProperty PaperProperty = Brush(nameof(Paper));
    public static readonly DependencyProperty EdgeProperty = Brush(nameof(Edge));
    public static readonly DependencyProperty CurlBrushProperty = Brush(nameof(CurlBrush));

    public Brush? Paper { get => (Brush?)GetValue(PaperProperty); set => SetValue(PaperProperty, value); }
    public Brush? Edge { get => (Brush?)GetValue(EdgeProperty); set => SetValue(EdgeProperty, value); }
    public Brush? CurlBrush { get => (Brush?)GetValue(CurlBrushProperty); set => SetValue(CurlBrushProperty, value); }

    protected override void OnRender(DrawingContext dc)
    {
        double w = ActualWidth, h = ActualHeight;
        if (w < Curl * 2 || h < Curl * 2) return;
        var pen = new Pen(Edge, 0.8);

        var sheet = new StreamGeometry();
        using (var g = sheet.Open())
        {
            g.BeginFigure(new Point(0, 0), true, true);
            g.LineTo(new Point(w, 0), true, false);
            g.LineTo(new Point(w, h - Curl), true, false);
            g.LineTo(new Point(w - Curl, h - 2), true, false);
            g.QuadraticBezierTo(new Point(w * 0.45, h - 5), new Point(0, h), true, false);
        }
        dc.DrawGeometry(Paper, pen, sheet);

        var fold = new StreamGeometry();
        using (var g = fold.Open())
        {
            g.BeginFigure(new Point(w, h - Curl), true, true);
            g.QuadraticBezierTo(new Point(w - Curl * 0.55, h - Curl * 0.8), new Point(w - Curl * 0.85, h - Curl * 0.95), true, false);
            g.QuadraticBezierTo(new Point(w - Curl * 0.75, h - Curl * 0.5), new Point(w - Curl, h - 2), true, false);
        }
        dc.DrawGeometry(CurlBrush, pen, fold);
    }

    private static DependencyProperty Brush(string name) => DependencyProperty.Register(
        name, typeof(Brush), typeof(PaperBackground),
        new FrameworkPropertyMetadata(null, FrameworkPropertyMetadataOptions.AffectsRender));
}
