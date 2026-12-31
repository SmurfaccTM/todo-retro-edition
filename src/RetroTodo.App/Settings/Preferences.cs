using System.Globalization;
using System.Runtime.CompilerServices;
using CommunityToolkit.Mvvm.ComponentModel;
using RetroTodo.App.Themes;
using RetroTodo.Core;

namespace RetroTodo.App.Settings;

/// <summary>How the person likes the note. Every change is saved and used right away.</summary>
public sealed class Preferences(TaskStore store) : ObservableObject
{
    public const double LowestShare = 0.3, HighestShare = 1;

    public PaperTheme Paper
    {
        get => PaperTheme.Named(store.GetSetting("look.paper"));
        set => Save("look.paper", value.Name);
    }

    public bool PlainFont
    {
        get => IsOn("look.plainfont", false);
        set => Save("look.plainfont", value);
    }

    /// <summary>How much of the screen's height the note may take before it scrolls.</summary>
    public double ScreenShare
    {
        get => double.TryParse(store.GetSetting("note.share"), CultureInfo.InvariantCulture, out var share)
            ? Math.Clamp(share, LowestShare, HighestShare) : NoteHeight.DefaultScreenShare;
        set => Save("note.share", value.ToString(CultureInfo.InvariantCulture));
    }

    public bool Sounds
    {
        get => IsOn("sounds", false);
        set => Save("sounds", value);
    }

    public bool ShowStreak
    {
        get => IsOn("streak", true);
        set => Save("streak", value);
    }

    private bool IsOn(string key, bool otherwise) => store.GetSetting(key) switch { "on" => true, "off" => false, _ => otherwise };

    private void Save(string key, bool on, [CallerMemberName] string property = "") => Save(key, on ? "on" : "off", property);

    private void Save(string key, string value, [CallerMemberName] string property = "")
    {
        if (store.GetSetting(key) == value) return;
        store.SetSetting(key, value);
        OnPropertyChanged(property);
    }
}
