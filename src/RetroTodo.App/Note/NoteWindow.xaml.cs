using System.ComponentModel;
using System.Globalization;
using System.Runtime.InteropServices;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Controls.Primitives;
using System.Windows.Input;
using System.Windows.Interop;
using System.Windows.Media;
using System.Windows.Media.Animation;
using System.Windows.Threading;
using Microsoft.Win32;
using RetroTodo.Core;

namespace RetroTodo.App.Note;

public partial class NoteWindow : Window
{
    private const double MinPaper = 250, MaxPaper = 560;
    private enum Placement { Normal, Top, Desktop }

    private readonly NoteViewModel _model;
    private readonly TaskStore _store;
    private nint _handle;
    private Placement _placement;
    private double _workArea = 800, _below = 800, _target = NoteHeight.Minimum;

    public NoteWindow(NoteViewModel model, TaskStore store)
    {
        _model = model;
        _store = store;
        InitializeComponent();
        DataContext = model;
        if (double.TryParse(store.GetSetting("note.width"), CultureInfo.InvariantCulture, out var width))
            Width = Math.Clamp(width, MinPaper, MaxPaper) + SideMargins;

        Tasks.LayoutUpdated += (_, _) => FitHeight();
        model.Added += _ => Dispatcher.BeginInvoke(DispatcherPriority.Background, () =>
            (ActiveList.ItemContainerGenerator.ContainerFromIndex(model.Active.Count - 1) as FrameworkElement)?.BringIntoView());
        Deactivated += (_, _) => CommitText();
        DpiChanged += (_, _) => Dispatcher.BeginInvoke(KeepOnScreen);
        SystemEvents.DisplaySettingsChanged += OnDisplayChanged;
    }

    private double SideMargins => NoteRoot.Margin.Left + NoteRoot.Margin.Right;

    public void BringForward()
    {
        if (WindowState == WindowState.Minimized) WindowState = WindowState.Normal;
        KeepOnScreen();
        Activate();
        NewTask.Focus();
    }

    protected override void OnSourceInitialized(EventArgs e)
    {
        base.OnSourceInitialized(e);
        _handle = new WindowInteropHelper(this).Handle;
        HwndSource.FromHwnd(_handle).AddHook(OnMessage);

        RestorePosition();
        Enum.TryParse(_store.GetSetting("note.placement"), out Placement placement);
        SetPlacement(placement);
        NewTask.Focus();
    }

    protected override void OnClosing(CancelEventArgs e)
    {
        CommitText();
        SavePosition();
        base.OnClosing(e);
    }

    protected override void OnClosed(EventArgs e)
    {
        SystemEvents.DisplaySettingsChanged -= OnDisplayChanged;
        base.OnClosed(e);
    }

    protected override void OnPreviewKeyDown(KeyEventArgs e)
    {
        if (e.Key == Key.Z && Keyboard.Modifiers == ModifierKeys.Control && _model.CanUndo
            && e.OriginalSource is not TextBox { CanUndo: true })
        {
            _model.UndoCommand.Execute(null);
            e.Handled = true;
        }
        base.OnPreviewKeyDown(e);
    }

    // ---- Size ----

    private void FitHeight()
    {
        var content = Tasks.DesiredSize.Height;
        var chrome = Header.DesiredSize.Height + UndoBar.DesiredSize.Height + AddLine.DesiredSize.Height + 22;
        var (height, scrolls) = NoteHeight.Fit(content + chrome, _workArea, _below);

        BlankLines.Margin = new Thickness(14, Math.Min(content, 10_000), 10, 0);
        var bar = scrolls ? ScrollBarVisibility.Visible : ScrollBarVisibility.Hidden;
        if (Scroller.VerticalScrollBarVisibility != bar) Scroller.VerticalScrollBarVisibility = bar;

        if (Math.Abs(height - _target) < 0.5) return;
        _target = height;
        var time = SystemParameters.ClientAreaAnimation && IsLoaded ? 180 : 0;
        NoteRoot.BeginAnimation(HeightProperty, new DoubleAnimation(height, TimeSpan.FromMilliseconds(time))
        {
            EasingFunction = new QuadraticEase { EasingMode = EasingMode.EaseOut },
        });
    }

    private void WidthGrip_DragDelta(object sender, DragDeltaEventArgs e) =>
        Width = Math.Clamp(Width - SideMargins + e.HorizontalChange, MinPaper, MaxPaper) + SideMargins;

    private void WidthGrip_DragCompleted(object sender, DragCompletedEventArgs e) => SavePosition();

    // ---- Position (kept in real pixels, so it is right on monitors with different scaling) ----

    private void RestorePosition()
    {
        var saved = _store.GetSetting("note.position")?.Split(',');
        if (saved is [var left, var top]
            && int.TryParse(left, CultureInfo.InvariantCulture, out var x)
            && int.TryParse(top, CultureInfo.InvariantCulture, out var y))
        {
            Move(x, y);
        }
        else
        {
            var work = NativeWindow.WorkArea(default);
            NativeWindow.GetWindowRect(_handle, out var me);
            Move(work.Right - (me.Right - me.Left) - 20, work.Top + 20);
        }
        KeepOnScreen();
    }

    private void SavePosition()
    {
        _store.SetSetting("note.width", (Width - SideMargins).ToString(CultureInfo.InvariantCulture));
        if (WindowState == WindowState.Minimized || !NativeWindow.GetWindowRect(_handle, out var r)) return;
        _store.SetSetting("note.position", string.Create(CultureInfo.InvariantCulture, $"{r.Left},{r.Top}"));
    }

    private void KeepOnScreen()
    {
        if (_handle == 0 || WindowState == WindowState.Minimized || !NativeWindow.GetWindowRect(_handle, out var window)) return;
        var scale = VisualTreeHelper.GetDpi(this).DpiScaleX;
        int Px(double dip) => (int)Math.Round(dip * scale);

        // Only the paper counts, not the see-through area around and below it.
        var paper = new NativeWindow.Rect
        {
            Left = window.Left + Px(NoteRoot.Margin.Left),
            Top = window.Top + Px(NoteRoot.Margin.Top),
            Right = window.Right - Px(NoteRoot.Margin.Right),
            Bottom = window.Top + Px(NoteRoot.Margin.Top + NoteHeight.Minimum),
        };
        var work = NativeWindow.WorkArea(paper);
        var grab = Px(80);
        var x = Math.Clamp(paper.Left, work.Left - (paper.Right - paper.Left) + grab, work.Right - grab);
        var y = Math.Clamp(paper.Top, work.Top, Math.Max(work.Top, work.Bottom - Px(NoteHeight.Minimum)));
        if (x != paper.Left || y != paper.Top)
            Move(window.Left + x - paper.Left, window.Top + y - paper.Top);

        _workArea = (work.Bottom - work.Top) / scale;
        _below = (work.Bottom - y) / scale;
        Height = Math.Max(NoteHeight.Minimum, _workArea * NoteHeight.DefaultScreenShare)
                 + NoteRoot.Margin.Top + NoteRoot.Margin.Bottom;
        FitHeight();
    }

    private void Move(int x, int y) => NativeWindow.SetWindowPos(_handle, 0, x, y, 0, 0,
        NativeWindow.NoSize | NativeWindow.NoZOrder | NativeWindow.NoActivate);

    private void OnDisplayChanged(object? sender, EventArgs e) => Dispatcher.BeginInvoke(KeepOnScreen);

    // ---- Placement ----

    private void Placement_Click(object sender, RoutedEventArgs e)
    {
        SetPlacement(Enum.Parse<Placement>((string)((MenuItem)sender).Tag));
        _store.SetSetting("note.placement", _placement.ToString());
    }

    private void SetPlacement(Placement placement)
    {
        _placement = placement;
        Topmost = placement == Placement.Top;
        PlaceNormal.IsChecked = placement == Placement.Normal;
        PlaceTop.IsChecked = placement == Placement.Top;
        PlaceDesktop.IsChecked = placement == Placement.Desktop;
        if (placement == Placement.Desktop)
            NativeWindow.SetWindowPos(_handle, NativeWindow.Bottom, 0, 0, 0, 0,
                NativeWindow.NoSize | NativeWindow.NoMove | NativeWindow.NoActivate);
    }

    private nint OnMessage(nint window, int message, nint wParam, nint lParam, ref bool handled)
    {
        // In desktop placement, clicking the note must not lift it above other windows.
        if (message == NativeWindow.WmWindowPosChanging && _placement == Placement.Desktop)
        {
            var pos = Marshal.PtrToStructure<NativeWindow.WindowPos>(lParam);
            pos.After = NativeWindow.Bottom;
            pos.Flags &= ~NativeWindow.NoZOrder;
            Marshal.StructureToPtr(pos, lParam, false);
        }
        return 0;
    }

    // ---- Input ----

    private void Paper_MouseDown(object sender, MouseButtonEventArgs e)
    {
        CommitText();
        Keyboard.ClearFocus();
        if (e.ButtonState != MouseButtonState.Pressed) return;
        DragMove();
        KeepOnScreen();
        SavePosition();
    }

    private void Title_KeyDown(object sender, KeyEventArgs e)
    {
        var box = (TextBox)sender;
        if (e.Key == Key.Escape)
            box.GetBindingExpression(TextBox.TextProperty)?.UpdateTarget();
        else if (e.Key != Key.Enter)
            return;
        CommitText();
        box.MoveFocus(new TraversalRequest(FocusNavigationDirection.Previous)); // to the row's check box
        e.Handled = true;
    }

    private void Row_PreviewKeyDown(object sender, KeyEventArgs e)
    {
        if (e.Key != Key.Delete || e.OriginalSource is TextBoxBase) return;
        ((sender as FrameworkElement)?.DataContext as TaskRowViewModel)?.DeleteCommand.Execute(null);
        e.Handled = true;
    }

    /// <summary>Saves text that is still being edited, which otherwise only happens when focus moves on.</summary>
    private static void CommitText() =>
        (Keyboard.FocusedElement as TextBox)?.GetBindingExpression(TextBox.TextProperty)?.UpdateSource();

    private void Minimize_Click(object sender, RoutedEventArgs e) => WindowState = WindowState.Minimized;

    private void Close_Click(object sender, RoutedEventArgs e) => Close();
}
