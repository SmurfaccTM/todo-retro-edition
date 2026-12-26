using System.Windows;
using System.Windows.Controls;
using System.Windows.Media;
using System.Windows.Media.Animation;

namespace RetroTodo.App.Note;

/// <summary>Strikes out every line of a text box with a slightly wobbly pen stroke.</summary>
public sealed class PenStrike : FrameworkElement
{
    public static readonly DependencyProperty TargetProperty = DependencyProperty.Register(
        nameof(Target), typeof(TextBox), typeof(PenStrike), new PropertyMetadata(null, OnTargetChanged));

    public static readonly DependencyProperty IsStruckProperty = DependencyProperty.Register(
        nameof(IsStruck), typeof(bool), typeof(PenStrike), new PropertyMetadata(false, OnStruckChanged));

    public static readonly DependencyProperty InkProperty = DependencyProperty.Register(
        nameof(Ink), typeof(Brush), typeof(PenStrike),
        new FrameworkPropertyMetadata(null, FrameworkPropertyMetadataOptions.AffectsRender));

    private static readonly DependencyProperty ProgressProperty = DependencyProperty.Register(
        "Progress", typeof(double), typeof(PenStrike),
        new FrameworkPropertyMetadata(0.0, FrameworkPropertyMetadataOptions.AffectsRender));

    public PenStrike() => IsHitTestVisible = false;

    public TextBox? Target { get => (TextBox?)GetValue(TargetProperty); set => SetValue(TargetProperty, value); }
    public bool IsStruck { get => (bool)GetValue(IsStruckProperty); set => SetValue(IsStruckProperty, value); }
    public Brush? Ink { get => (Brush?)GetValue(InkProperty); set => SetValue(InkProperty, value); }

    protected override void OnRender(DrawingContext dc)
    {
        var progress = (double)GetValue(ProgressProperty);
        if (progress <= 0 || Target is not { IsLoaded: true, LineCount: > 0 } box) return;

        var pen = new Pen(Ink, 1.6) { StartLineCap = PenLineCap.Round, EndLineCap = PenLineCap.Round };
        var origin = box.TranslatePoint(new Point(), this);
        var drawn = progress * box.LineCount;
        for (var line = 0; line < box.LineCount && drawn > line; line++)
        {
            var start = box.GetCharacterIndexFromLineIndex(line);
            var length = box.GetLineText(line).TrimEnd().Length;
            if (length == 0) continue;
            var a = box.GetRectFromCharacterIndex(start);
            var b = box.GetRectFromCharacterIndex(start + length - 1, true);
            if (a.IsEmpty || b.IsEmpty) continue;

            var y = origin.Y + a.Top + a.Height * 0.55;
            var x1 = origin.X + a.Left - 2;
            var x2 = x1 + (b.Right - a.Left + 5) * Math.Min(1, drawn - line);
            var stroke = new StreamGeometry();
            using (var g = stroke.Open())
            {
                g.BeginFigure(new Point(x1, y + 1), false, false);
                g.BezierTo(new Point(x1 + (x2 - x1) * 0.3, y - 2), new Point(x1 + (x2 - x1) * 0.65, y + 2.5),
                    new Point(x2, y - 0.5), true, true);
            }
            dc.DrawGeometry(null, pen, stroke);
        }
    }

    private static void OnTargetChanged(DependencyObject d, DependencyPropertyChangedEventArgs e)
    {
        var strike = (PenStrike)d;
        if (e.NewValue is not TextBox box) return;
        box.Loaded += (_, _) => strike.InvalidateVisual();
        box.SizeChanged += (_, _) => strike.InvalidateVisual();
        box.TextChanged += (_, _) => strike.InvalidateVisual();
    }

    private static void OnStruckChanged(DependencyObject d, DependencyPropertyChangedEventArgs e)
    {
        var strike = (PenStrike)d;
        var struck = (bool)e.NewValue;
        // Rows that are already done when they appear are struck out without the animation.
        if (struck && strike.IsLoaded && SystemParameters.ClientAreaAnimation)
        {
            strike.BeginAnimation(ProgressProperty, new DoubleAnimation(0, 1, TimeSpan.FromMilliseconds(450)));
            return;
        }
        strike.BeginAnimation(ProgressProperty, null);
        strike.SetValue(ProgressProperty, struck ? 1.0 : 0.0);
    }
}
