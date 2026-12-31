using System.Runtime.InteropServices;
using System.Windows.Input;
using System.Windows.Interop;
using RetroTodo.Core;

namespace RetroTodo.App.QuickAdd;

public readonly record struct KeyCombo(ModifierKeys Modifiers, Key Key)
{
    // Not Ctrl+Alt+N: on many European keyboards that is AltGr+N, which types a character.
    public static readonly KeyCombo Default = new(ModifierKeys.Windows | ModifierKeys.Alt, Key.N);

    /// <summary>Ctrl+Alt is AltGr, and Shift alone is a capital letter; both are needed for writing.</summary>
    public bool IsSafe => Key is >= Key.A and <= Key.Z or >= Key.D0 and <= Key.D9 or >= Key.F1 and <= Key.F24 or Key.Space
        && Modifiers is not (ModifierKeys.None or ModifierKeys.Shift or (ModifierKeys.Control | ModifierKeys.Alt));

    public override string ToString()
    {
        var parts = new List<string>();
        if (Modifiers.HasFlag(ModifierKeys.Windows)) parts.Add("Win");
        if (Modifiers.HasFlag(ModifierKeys.Control)) parts.Add("Ctrl");
        if (Modifiers.HasFlag(ModifierKeys.Alt)) parts.Add("Alt");
        if (Modifiers.HasFlag(ModifierKeys.Shift)) parts.Add("Shift");
        parts.Add(Key is >= Key.D0 and <= Key.D9 ? Key.ToString()[1..] : Key.ToString());
        return string.Join('+', parts);
    }

    public static KeyCombo? Parse(string? saved) => saved?.Split(',') is [var modifiers, var key]
        && Enum.TryParse(modifiers.Replace('|', ','), out ModifierKeys m) && Enum.TryParse(key, out Key k) && new KeyCombo(m, k) is { IsSafe: true } combo
        ? combo : null;

    public string Save() => $"{Modifiers.ToString().Replace(", ", "|")},{Key}";
}

/// <summary>The shortcut that opens quick add from any program.</summary>
public sealed partial class QuickAddKey : IDisposable
{
    private const string SettingKey = "quickadd.key";
    private const int Id = 1, HotKeyMessage = 0x0312;
    private const uint NoRepeat = 0x4000;
    private readonly HwndSource _window = new(new HwndSourceParameters("RetroTodo shortcut") { ParentWindow = -3 }); // message-only
    private readonly TaskStore _store;

    public QuickAddKey(TaskStore store, Action pressed)
    {
        _store = store;
        _window.AddHook((nint _, int message, nint _, nint _, ref bool handled) =>
        {
            if (message != HotKeyMessage) return 0;
            handled = true;
            pressed();
            return 0;
        });
        Current = KeyCombo.Parse(store.GetSetting(SettingKey)) ?? KeyCombo.Default;
        IsWorking = Register(Current);
    }

    public KeyCombo Current { get; private set; }

    /// <summary>False when another program already uses the same shortcut.</summary>
    public bool IsWorking { get; private set; }

    public bool Change(KeyCombo combo)
    {
        UnregisterHotKey(_window.Handle, Id);
        if (!Register(combo))
        {
            IsWorking = Register(Current);
            return false;
        }
        (Current, IsWorking) = (combo, true);
        _store.SetSetting(SettingKey, combo.Save());
        return true;
    }

    // WPF's modifier values are the same as Windows' own.
    private bool Register(KeyCombo combo) =>
        RegisterHotKey(_window.Handle, Id, (uint)combo.Modifiers | NoRepeat, (uint)KeyInterop.VirtualKeyFromKey(combo.Key));

    public void Dispose()
    {
        UnregisterHotKey(_window.Handle, Id);
        _window.Dispose();
    }

    [LibraryImport("user32.dll")]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static partial bool RegisterHotKey(nint window, int id, uint modifiers, uint key);

    [LibraryImport("user32.dll")]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static partial bool UnregisterHotKey(nint window, int id);
}
