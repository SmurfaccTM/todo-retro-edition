using System.Media;
using System.Windows;
using RetroTodo.App.Note;
using RetroTodo.App.Settings;

namespace RetroTodo.App.Sounds;

/// <summary>A pen scratch when a task is ticked, crumpling paper when one is thrown away. Off unless the person turns it on.</summary>
public sealed class NoteSounds
{
    private readonly SoundPlayer _pen = Load("pen"), _paper = Load("paper");
    private readonly Preferences _preferences;

    public NoteSounds(NoteViewModel note, Preferences preferences)
    {
        _preferences = preferences;
        note.Ticked += () => Play(_pen);
        note.ThrownAway += () => Play(_paper);
        preferences.PropertyChanged += (_, e) =>
        {
            if (e.PropertyName == nameof(Preferences.Sounds)) Play(_pen); // so it is clear what was turned on
        };
    }

    private void Play(SoundPlayer sound)
    {
        if (_preferences.Sounds) sound.Play();
    }

    private static SoundPlayer Load(string name)
    {
        var player = new SoundPlayer(Application.GetResourceStream(
            new Uri($"pack://application:,,,/RetroTodo;component/Sounds/{name}.wav")).Stream);
        player.Load();
        return player;
    }
}
