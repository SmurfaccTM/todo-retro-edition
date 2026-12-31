using System.Windows;
using RetroTodo.App.QuickAdd;

namespace RetroTodo.App.Settings;

public partial class SettingsWindow : Window
{
    private readonly Preferences _preferences;
    private readonly QuickAddKey _key;

    public SettingsWindow(Preferences preferences, QuickAddKey key)
    {
        (_preferences, _key) = (preferences, key);
        InitializeComponent();
        DataContext = preferences;
        Share.Value = Math.Round(preferences.ScreenShare * 100);
        ShowShare();
        ShowKey();
        Loaded += async (_, _) =>
        {
            Activate();
            if (AppIdentity.IsInstalled) Startup.IsChecked = await AppIdentity.StartsWithWindowsAsync();
            else
            {
                Startup.IsEnabled = false;
                Explain("Only when the app is installed.");
            }
        };
    }

    private void Explain(string text)
    {
        StartupNote.Text = text;
        StartupNote.Visibility = Visibility.Visible;
    }

    private async void Startup_Click(object sender, RoutedEventArgs e)
    {
        var wanted = Startup.IsChecked == true;
        if (!await AppIdentity.SetStartWithWindowsAsync(wanted)) Explain("Windows is blocking this. Turn it on in Task Manager, under Startup apps.");
        Startup.IsChecked = await AppIdentity.StartsWithWindowsAsync();
    }

    private void Share_ValueChanged(object sender, RoutedPropertyChangedEventArgs<double> e)
    {
        if (!IsInitialized || e.OldValue == 0) return;
        _preferences.ScreenShare = Share.Value / 100;
        ShowShare();
    }

    private void ShowShare() => ShareText.Text = $"{Share.Value:0}% of the screen";

    private void Key_Click(object sender, RoutedEventArgs e)
    {
        new KeyWindow(_key) { Owner = this }.ShowDialog();
        ShowKey();
    }

    private void ShowKey() => KeyText.Text = _key.Current + (_key.IsWorking ? "" : " (used by another program)");

    private void Close_Click(object sender, RoutedEventArgs e) => Close();
}
