using System.Windows;
using System.Windows.Controls;
using System.Windows.Controls.Primitives;
using System.Windows.Input;
using System.Windows.Media;
using System.Windows.Threading;
using RetroTodo.Core;

namespace RetroTodo.App.Note;

/// <summary>
/// Lets the person drag tasks up and down, and to the right to make subtasks. A row can be grabbed anywhere, also by its
/// text: the text only takes the mouse for itself once it is being edited.
/// </summary>
public sealed class RowDragger
{
    private const double SubtaskShift = 22, EdgeZone = 24;
    private readonly ItemsControl _list;
    private readonly ScrollViewer _scroller;
    private readonly FrameworkElement _line;
    private readonly NoteViewModel _model;
    private readonly Action _commitText;
    private readonly DispatcherTimer _edgeTimer = new() { Interval = TimeSpan.FromMilliseconds(30) };
    private TaskRowViewModel? _row;
    private TextBox? _text;
    private Point _start;
    private DropPlace? _place;

    /// <param name="line">Shows where the task would land. Moved with its margin inside the scroller's grid cell.</param>
    public RowDragger(ItemsControl list, ScrollViewer scroller, FrameworkElement line, NoteViewModel model, Action commitText)
    {
        (_list, _scroller, _line, _model, _commitText) = (list, scroller, line, model, commitText);
        list.PreviewMouseLeftButtonDown += OnDown;
        list.PreviewMouseMove += (_, e) => MoveTo(e.GetPosition(_list));
        list.PreviewMouseLeftButtonUp += OnUp;
        list.LostMouseCapture += (_, _) => Cancel();
        _edgeTimer.Tick += (_, _) => ScrollNearEdge();
    }

    public bool IsDragging { get; private set; }

    public void Cancel()
    {
        _edgeTimer.Stop();
        if (_row is { } row && Container(row) is { } container) container.Opacity = 1;
        foreach (var item in Family())
            if (Container(item) is { } c) c.Opacity = 1;
        (_row, _text, _place, IsDragging) = (null, null, null, false);
        _line.Visibility = Visibility.Collapsed;
        if (_list.IsMouseCaptured) _list.ReleaseMouseCapture();
    }

    private void OnDown(object sender, MouseButtonEventArgs e)
    {
        for (var at = e.OriginalSource as DependencyObject; at is not null && at != _list; at = Parent(at))
        {
            if (at is ButtonBase or DatePicker or ScrollBar || at is TextBox { IsKeyboardFocused: true } or TextBox { Name: not "TitleBox" }) return;
            if (at is TextBox box) _text = box;
            if (at is not FrameworkElement { Name: "Row", DataContext: TaskRowViewModel row }) continue;
            _row = row;
            _start = e.GetPosition(_list);
            e.Handled = _list.CaptureMouse();
            if (!e.Handled) (_row, _text) = (null, null);
            return;
        }
        _text = null;
    }

    private void OnUp(object sender, MouseButtonEventArgs e)
    {
        if (_row is not { } row) return;
        var (text, place, dragged) = (_text, _place, IsDragging);
        Cancel();
        e.Handled = true;
        if (!dragged)
        {
            _commitText();
            if (text is null) Keyboard.ClearFocus();
            else StartEditing(text, e.GetPosition(text));
        }
        else if (place is { } target && _model.CanReorder && _model.Active.Contains(row))
        {
            _model.Drop(row, _model.DropAt(row, target.Gap, target.ParentId is not null));
        }
    }

    /// <summary>What a click normally does, which was put off to see whether it was the start of a drag.</summary>
    private static void StartEditing(TextBox text, Point at)
    {
        text.Focus();
        var index = text.GetCharacterIndexFromPoint(at, true);
        if (index < 0) return;
        var (left, right) = (text.GetRectFromCharacterIndex(index), text.GetRectFromCharacterIndex(index, true));
        text.CaretIndex = at.X > (left.X + right.X) / 2 ? index + 1 : index;
    }

    /// <param name="at">The mouse, relative to the list.</param>
    private void MoveTo(Point at)
    {
        if (_row is not { } row) return;
        if (!IsDragging)
        {
            var moved = at - _start;
            if (!_model.CanReorder || (Math.Abs(moved.X) < SystemParameters.MinimumHorizontalDragDistance
                    && Math.Abs(moved.Y) < SystemParameters.MinimumVerticalDragDistance)) return;
            IsDragging = true;
            _commitText();
            Keyboard.ClearFocus();
            _edgeTimer.Start();
        }
        if (!_model.Active.Contains(row))
        {
            Cancel(); // a sync took it away
            return;
        }

        foreach (var item in Family().Append(row))
            if (Container(item) is { } container) container.Opacity = 0.35;

        var rows = _model.DropRows(row);
        var gap = rows.TakeWhile(r => Container(r) is { } c && at.Y > Top(c) + c.ActualHeight / 2).Count();
        var shift = at.X - _start.X;
        var wantSub = row.IsSubtask ? shift > -SubtaskShift : shift > SubtaskShift;
        var place = _model.DropAt(row, gap, wantSub);
        _place = place;

        var y = place.Gap < rows.Count ? Top(Container(rows[place.Gap])!)
            : rows.Count > 0 && Container(rows[^1]) is { } last ? Top(last) + last.ActualHeight : 0;
        // The rows being dragged still take up room; the line belongs above them if they are right there.
        var inView = _list.TranslatePoint(new Point(0, y), _scroller).Y;
        _line.Margin = new Thickness(
            _scroller.Margin.Left + (place.ParentId is null ? 0 : SubtaskShift), Math.Clamp(inView - 2, 0, Math.Max(0, _scroller.ActualHeight - 4)), 14, 0);
        _line.Visibility = Visibility.Visible;
    }

    private void ScrollNearEdge()
    {
        var y = Mouse.GetPosition(_scroller).Y;
        var step = y < EdgeZone ? -8 : y > _scroller.ActualHeight - EdgeZone ? 8 : 0;
        if (step == 0 || _scroller.ScrollableHeight <= 0) return;
        _scroller.ScrollToVerticalOffset(_scroller.VerticalOffset + step);
        MoveTo(Mouse.GetPosition(_list));
    }

    private IEnumerable<TaskRowViewModel> Family() => _row is { } row
        ? _model.Active.Where(r => r.IsSubtask && r.Task.ParentId == row.Task.Id) : [];

    private FrameworkElement? Container(TaskRowViewModel row) =>
        _list.ItemContainerGenerator.ContainerFromItem(row) as FrameworkElement;

    private double Top(FrameworkElement container) => container.TranslatePoint(default, _list).Y;

    private static DependencyObject? Parent(DependencyObject at) =>
        at is Visual ? VisualTreeHelper.GetParent(at) : LogicalTreeHelper.GetParent(at);
}
