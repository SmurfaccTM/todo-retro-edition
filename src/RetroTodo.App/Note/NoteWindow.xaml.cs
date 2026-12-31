using System.ComponentModel;
using System.Globalization;
using System.Runtime.InteropServices;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Controls.Primitives;
using System.Windows.Data;
using System.Windows.Input;
using System.Windows.Interop;
using System.Windows.Media;
using System.Windows.Media.Animation;
using System.Windows.Threading;
using Microsoft.Win32;
using RetroTodo.App.Settings;
using RetroTodo.App.Sync;
using RetroTodo.Core;

namespace RetroTodo.App.Note;

public partial class NoteWindow : Window
{
    private const double MinPaper = 250, MaxPaper = 560;
    private enum Placement { Normal, Top, Desktop }

    private readonly NoteViewModel _model;
    private readonly TaskStore _store;
    private readonly SyncService _sync;
    private readonly Preferences _preferences;
    private readonly RowDragger _dragger;
    private TextBox? _tabbedInto;
    private nint _handle;
    private Placement _placement;
    private double _workArea = 800, _below = 800, _target = NoteHeight.Minimum;

    public NoteWindow(NoteViewModel model, TaskStore store, SyncService sync, Preferences preferences)
    {
        _model = model;
        _store = store;
        _sync = sync;
        _preferences = preferences;
        InitializeComponent();
        DataContext = model;
        SyncButton.DataContext = SyncMenu.DataContext = SignOutMenu.DataContext = sync;
        StateChanged += (_, _) => sync.IsNoteVisible = IsVisible && WindowState != WindowState.Minimized;
        IsVisibleChanged += (_, _) => sync.IsNoteVisible = IsVisible && WindowState != WindowState.Minimized;
        if (double.TryParse(store.GetSetting("note.width"), CultureInfo.InvariantCulture, out var width))
            Width = Math.Clamp(width, MinPaper, MaxPaper) + SideMargins;

        Tasks.LayoutUpdated += (_, _) => FitHeight();
        model.Added += row => Dispatcher.BeginInvoke(DispatcherPriority.Background, () =>
            (ActiveList.ItemContainerGenerator.ContainerFromItem(row) as FrameworkElement)?.BringIntoView());
        model.ViewChanged += () => Scroller.ScrollToTop();
        _dragger = new RowDragger(ActiveList, Scroller, DropLine, model, CommitText);
        Deactivated += (_, _) => CommitText();
        DpiChanged += (_, _) => Dispatcher.BeginInvoke(KeepOnScreen);
        SystemEvents.DisplaySettingsChanged += OnDisplayChanged;
        preferences.PropertyChanged += (_, e) =>
        {
            if (e.PropertyName == nameof(Preferences.ScreenShare)) KeepOnScreen();
            if (e.PropertyName == nameof(Preferences.ShowStreak)) ShowStamp();
        };
        model.PropertyChanged += (_, e) =>
        {
            if (e.PropertyName == nameof(NoteViewModel.Streak)) ShowStamp();
        };
        ShowStamp();
    }

    private double SideMargins => NoteRoot.Margin.Left + NoteRoot.Margin.Right;

    /// <summary>The person wants to change the settings.</summary>
    public event Action? SettingsWanted;

    /// <summary>The person put the note away; the app keeps running next to the clock.</summary>
    public event Action? Hidden;

    /// <param name="taskId">A task to show.</param>
    public void BringForward(string? taskId)
    {
        Show();
        if (WindowState == WindowState.Minimized) WindowState = WindowState.Normal;
        KeepOnScreen();
        Activate();
        NewTask.Focus();
        if (taskId is null || _model.Find(taskId) is not { } row) return;
        Dispatcher.BeginInvoke(DispatcherPriority.Background, () =>
            (ActiveList.ItemContainerGenerator.ContainerFromItem(row) as FrameworkElement)?.BringIntoView());
    }

    public void BringForward() => BringForward(null);

    public void HideToTray()
    {
        CommitText();
        SavePosition();
        Hide();
        Hidden?.Invoke();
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
        if (_handle != 0) _store.SetSetting("note.hidden", IsVisible ? "no" : "yes");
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
        else if (e.Key == Key.Escape && _dragger.IsDragging)
        {
            _dragger.Cancel();
            e.Handled = true;
        }
        else if (e.Key == Key.F && Keyboard.Modifiers == ModifierKeys.Control)
        {
            CommitText();
            _model.IsSearching = true;
            SearchBox.Focus();
            e.Handled = true;
        }
        base.OnPreviewKeyDown(e);
    }

    // ---- Size ----

    private void FitHeight()
    {
        var content = Tasks.DesiredSize.Height;
        var chrome = Header.DesiredSize.Height + UndoBar.DesiredSize.Height + AddLine.DesiredSize.Height + 26;
        var (height, scrolls) = NoteHeight.Fit(content + chrome, _workArea, _below, _preferences.ScreenShare);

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
        Height = Math.Max(NoteHeight.Minimum, _workArea * _preferences.ScreenShare)
                 + NoteRoot.Margin.Top + NoteRoot.Margin.Bottom;
        FitHeight();
    }

    private void Move(int x, int y) => NativeWindow.SetWindowPos(_handle, 0, x, y, 0, 0,
        NativeWindow.NoSize | NativeWindow.NoZOrder | NativeWindow.NoActivate);

    private void OnDisplayChanged(object? sender, EventArgs e) => Dispatcher.BeginInvoke(KeepOnScreen);

    private void ShowStamp()
    {
        var streak = _model.Streak;
        // One day is not a row yet.
        Stamp.Visibility = _preferences.ShowStreak && streak.Days > 1 ? Visibility.Visible : Visibility.Collapsed;
        StampText.Text = $"{streak.Days} DAYS";
        Stamp.Opacity = streak.Today ? 0.9 : 0.45;
        Stamp.ToolTip = streak.Today ? $"You finished something {streak.Days} days in a row"
            : $"Finish a task today to keep your {streak.Days} days in a row";
        System.Windows.Automation.AutomationProperties.SetName(StampText, (string)Stamp.ToolTip);
    }

    private void Settings_Click(object sender, RoutedEventArgs e) => SettingsWanted?.Invoke();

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
        // Alt+F4 and Close on the taskbar put the note away too. Quit is in the menus.
        if (message == NativeWindow.WmSysCommand && (wParam & 0xFFF0) == NativeWindow.ScClose)
        {
            HideToTray();
            handled = true;
        }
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
        // Someone walking through the note with Tab only passes by; after typing or clicking, Tab indents.
        if (e.Key == Key.Tab && box == _tabbedInto && box.GetBindingExpression(TextBox.TextProperty) is not { IsDirty: true }) return;
        if (e.Key == Key.Tab && box.Name == "TitleBox" && box.DataContext is TaskRowViewModel row)
        {
            // Where a row can't go further in or out, Tab moves the focus as usual.
            CommitText();
            e.Handled = Keyboard.Modifiers switch
            {
                ModifierKeys.None => KeepFocus(() => _model.Indent(row)),
                ModifierKeys.Shift => KeepFocus(() => _model.Outdent(row)),
                _ => false,
            };
            return;
        }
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
        if ((sender as FrameworkElement)?.DataContext is not TaskRowViewModel row) return;
        if (e.Key == Key.System && e.SystemKey is Key.Up or Key.Down or Key.Left or Key.Right && Keyboard.Modifiers == ModifierKeys.Alt)
        {
            CommitText();
            KeepFocus(() => e.SystemKey switch
            {
                Key.Right => _model.Indent(row),
                Key.Left => _model.Outdent(row),
                _ => _model.Shift(row, e.SystemKey == Key.Up),
            });
            e.Handled = true;
        }
        else if (e.Key == Key.Delete && e.OriginalSource is not TextBoxBase)
        {
            row.DeleteCommand.Execute(null);
            e.Handled = true;
        }
    }

    /// <summary>Moving a row takes the focus away from it for a moment; this gives it back.</summary>
    private static bool KeepFocus(Func<bool> move)
    {
        var focused = Keyboard.FocusedElement as FrameworkElement;
        var caret = (focused as TextBox)?.CaretIndex ?? 0;
        if (!move()) return false;
        if (focused is null) return true;
        focused.Focus();
        if (focused is TextBox text) text.CaretIndex = caret;
        focused.Dispatcher.BeginInvoke(DispatcherPriority.Background, () => focused.BringIntoView());
        return true;
    }

    private void Text_GotFocus(object sender, KeyboardFocusChangedEventArgs e)
    {
        _tabbedInto = Keyboard.IsKeyDown(Key.Tab) ? (TextBox)sender : null;
        if (((FrameworkElement)sender).DataContext is TaskRowViewModel row) row.IsEditing = true;
    }

    private void Text_LostFocus(object sender, KeyboardFocusChangedEventArgs e)
    {
        Commit((TextBox)sender);
        if (((FrameworkElement)sender).DataContext is TaskRowViewModel row) row.IsEditing = false;
    }

    /// <summary>Saves text that is still being edited, which otherwise only happens when focus moves on.</summary>
    private static void CommitText() => Commit(Keyboard.FocusedElement as TextBox);

    private static void Commit(TextBox? box)
    {
        // Unchanged text is left alone: a sync may have brought in something newer meanwhile.
        if (box?.GetBindingExpression(TextBox.TextProperty) is { IsDirty: true } text) text.UpdateSource();
    }

    // ---- Lists and search ----

    private void View_Click(object sender, RoutedEventArgs e)
    {
        var menu = new ContextMenu { PlacementTarget = ViewButton, Placement = PlacementMode.Bottom };
        void Item(string text, Action action, bool isChecked = false, bool isEnabled = true)
        {
            // A TextBlock, because plain text would turn "_" into a shortcut letter.
            var item = new MenuItem { Header = new TextBlock { Text = text }, IsChecked = isChecked, IsEnabled = isEnabled };
            item.Click += (_, _) => action();
            menu.Items.Add(item);
        }
        void Selection(string text, NoteView view) =>
            Item(_model.Count(view) is > 0 and var count ? $"{text} ({count})" : text, () => _model.Open(view), _model.View == view);

        CommitText();
        Selection("Today", NoteView.Today);
        Selection("Overdue", NoteView.Overdue);
        menu.Items.Add(new Separator());
        foreach (var list in _model.Lists)
            Item(list.Title, () => _model.Open(NoteView.Of(list.Id)), _model.View == NoteView.Of(list.Id));
        menu.Items.Add(new Separator());
        var isList = _model.View.Kind == ViewKind.List;
        Item("New list\u2026", _model.StartNewList);
        Item("Rename this list\u2026", _model.StartRenameList, isEnabled: isList);
        Item("Delete this list\u2026", DeleteList, isEnabled: isList && _model.View.ListId != TaskList.Default);
        menu.IsOpen = true;
    }

    private void DeleteList()
    {
        var google = _sync.IsSignedIn ? " here and in Google Tasks" : "";
        if (MessageBox.Show(this, $"Delete the list \u201C{_model.ViewTitle}\u201D and every task in it{google}?\n\nThis can\u2019t be undone.",
                Title, MessageBoxButton.YesNo, MessageBoxImage.Warning, MessageBoxResult.No) == MessageBoxResult.Yes)
            _model.DeleteList();
    }

    private void MoveToList_Click(object sender, RoutedEventArgs e)
    {
        var button = (Button)sender;
        if (button.DataContext is not TaskRowViewModel row) return;
        var menu = new ContextMenu { PlacementTarget = button, Placement = PlacementMode.Bottom };
        foreach (var list in _model.Lists)
        {
            var item = new MenuItem { Header = new TextBlock { Text = list.Title }, IsChecked = list.Id == row.Task.ListId };
            item.Click += (_, _) => _model.MoveToList(row, list.Id);
            menu.Items.Add(item);
        }
        menu.IsOpen = true;
    }

    private void NameBox_IsVisibleChanged(object sender, DependencyPropertyChangedEventArgs e)
    {
        if (e.NewValue is not true) return;
        // Once the menu it came from has closed and handed the focus back.
        Dispatcher.BeginInvoke(DispatcherPriority.Input, () =>
        {
            NameBox.Focus();
            NameBox.SelectAll();
        });
    }

    private void NameBox_KeyDown(object sender, KeyEventArgs e)
    {
        if (e.Key is not (Key.Enter or Key.Escape)) return;
        _model.FinishNaming(e.Key == Key.Enter);
        NewTask.Focus();
        e.Handled = true;
    }

    private void NameBox_LostFocus(object sender, KeyboardFocusChangedEventArgs e) => _model.FinishNaming(true);

    private void SearchBox_IsVisibleChanged(object sender, DependencyPropertyChangedEventArgs e)
    {
        if (e.NewValue is true) Dispatcher.BeginInvoke(DispatcherPriority.Input, () => SearchBox.Focus());
    }

    private void SearchBox_KeyDown(object sender, KeyEventArgs e)
    {
        if (e.Key != Key.Escape) return;
        _model.IsSearching = false;
        NewTask.Focus();
        e.Handled = true;
    }

    // ---- Google ----

    private async void Sync_Click(object sender, RoutedEventArgs e)
    {
        if (_sync.IsSigningIn) _sync.CancelSignIn();
        else if (_sync.IsSignedIn) _sync.SyncNow();
        else if (_sync.HasClient || ChooseClientFile())
        {
            await _sync.SignInAsync();
            Activate();
        }
    }

    private async void SignOut_Click(object sender, RoutedEventArgs e) => await _sync.SignOutAsync();

    private bool ChooseClientFile()
    {
        var dialog = new OpenFileDialog
        {
            Title = "Choose the Google client file you downloaded",
            Filter = "Google client file (*.json)|*.json",
        };
        if (dialog.ShowDialog(this) != true) return false;
        try
        {
            _sync.UseClientFile(dialog.FileName);
            return true;
        }
        catch (Exception ex)
        {
            MessageBox.Show(this, $"That doesn't look like a Google client file for a desktop app.\n\n{ex.Message}", Title,
                MessageBoxButton.OK, MessageBoxImage.Warning);
            return false;
        }
    }

    private void Minimize_Click(object sender, RoutedEventArgs e) => WindowState = WindowState.Minimized;

    private void Hide_Click(object sender, RoutedEventArgs e) => HideToTray();

    private void Quit_Click(object sender, RoutedEventArgs e) => Close();
}

public sealed class HiddenWhenTrue : IValueConverter
{
    public object Convert(object value, Type targetType, object parameter, CultureInfo culture) =>
        value is true ? Visibility.Collapsed : Visibility.Visible;

    public object ConvertBack(object value, Type targetType, object parameter, CultureInfo culture) => throw new NotSupportedException();
}
