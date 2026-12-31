using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Interop;
using System.Windows.Media;
using RetroTodo.App.Note;
using RetroTodo.Core;

namespace RetroTodo.App.QuickAdd;

/// <summary>A tiny blank note for writing down one task from anywhere.</summary>
public partial class QuickAddWindow : Window
{
    private readonly NoteViewModel _model;
    private bool _literal;

    public QuickAddWindow(NoteViewModel model)
    {
        _model = model;
        InitializeComponent();
        Deactivated += (_, _) => Hide(); // unfinished text is still there next time
    }

    public void Open()
    {
        var handle = new WindowInteropHelper(this).EnsureHandle();
        UpdatePreview();
        // On the screen where the mouse is, a bit above the middle.
        var work = NativeWindow.WorkAreaAtMouse();
        NativeWindow.SetWindowPos(handle, 0, work.Left, work.Top, 0, 0, NativeWindow.NoSize | NativeWindow.NoZOrder | NativeWindow.NoActivate);
        var width = (int)(Width * VisualTreeHelper.GetDpi(this).DpiScaleX);
        NativeWindow.SetWindowPos(handle, 0, (work.Left + work.Right - width) / 2, work.Top + (work.Bottom - work.Top) / 4, 0, 0,
            NativeWindow.NoSize | NativeWindow.NoZOrder | NativeWindow.NoActivate);
        Show();
        Activate();
        Entry.Focus();
        Entry.SelectAll();
    }

    private QuickText Read() => _literal ? new QuickText(Entry.Text.Trim(), null, null) : QuickText.Parse(Entry.Text, DateTime.Now);

    private void UpdatePreview()
    {
        var read = Read();
        Hint.Visibility = Entry.Text.Length == 0 ? Visibility.Visible : Visibility.Collapsed;
        KeepText.Visibility = read.Due is null ? Visibility.Collapsed : Visibility.Visible;
        var due = read.Due is { } day ? DueLabel.For(day, DateOnly.FromDateTime(DateTime.Now)) : null;
        var remind = read.RemindAt is { } at ? $"\u23F0 {at:HH:mm}" : null;
        Preview.Text = string.Join(" \u00B7 ", new[] { due, remind, _model.QuickAddList.Title }.Where(t => t is not null));
    }

    private void Entry_TextChanged(object sender, TextChangedEventArgs e)
    {
        if (Entry.Text.Length == 0) _literal = false;
        UpdatePreview();
    }

    private void KeepText_Click(object sender, RoutedEventArgs e)
    {
        _literal = true;
        UpdatePreview();
        Entry.Focus();
    }

    private void Entry_KeyDown(object sender, KeyEventArgs e)
    {
        if (e.Key == Key.Escape)
        {
            Entry.Clear();
            Hide();
        }
        else if (e.Key == Key.Enter)
        {
            var read = Read();
            if (read.Title.Length == 0) return;
            _model.QuickAdd(read);
            Entry.Clear();
            Hide();
        }
        else return;
        e.Handled = true;
    }
}
