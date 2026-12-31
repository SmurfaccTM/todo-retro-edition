using System.Windows;
using System.Windows.Input;

namespace RetroTodo.App.QuickAdd;

/// <summary>Listens for a new quick-add shortcut and uses it right away.</summary>
public partial class KeyWindow : Window
{
    private readonly QuickAddKey _key;

    public KeyWindow(QuickAddKey key)
    {
        _key = key;
        InitializeComponent();
        Keys.Text = key.Current.ToString();
        Message.Text = key.IsWorking ? "Works from any program." : "Another program uses this shortcut. Choose a different one.";
        Loaded += (_, _) => Activate();
    }

    protected override void OnPreviewKeyDown(KeyEventArgs e)
    {
        e.Handled = true;
        var key = e.Key == Key.System ? e.SystemKey : e.Key;
        if (key == Key.Escape)
        {
            Close();
            return;
        }
        if (key is Key.LeftCtrl or Key.RightCtrl or Key.LeftAlt or Key.RightAlt or Key.LeftShift or Key.RightShift or Key.LWin or Key.RWin) return;

        var modifiers = Keyboard.Modifiers;
        if (Keyboard.IsKeyDown(Key.LWin) || Keyboard.IsKeyDown(Key.RWin)) modifiers |= ModifierKeys.Windows;
        Try(new KeyCombo(modifiers, key));
    }

    public void Try(KeyCombo combo)
    {
        if (!combo.IsSafe)
            Message.Text = "Use a letter, number or F-key together with Ctrl+Shift, Win+Alt or similar. Ctrl+Alt alone is AltGr, which types characters.";
        else if (_key.Change(combo))
            Message.Text = "Saved. It works from any program.";
        else
            Message.Text = $"{combo} is already used by Windows or another program.";
        Keys.Text = _key.Current.ToString();
    }

    private void Close_Click(object sender, RoutedEventArgs e) => Close();
}
