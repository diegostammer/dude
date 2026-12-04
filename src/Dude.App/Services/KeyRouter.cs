using Avalonia.Input;
using Dude.Core.Commands;

namespace Dude.App.Services;

/// <summary>
/// Turns key presses into keymap gestures and runs the bound command. Supports two-step chords
/// ("Ctrl+X Ctrl+C") and double-tapped modifiers ("Shift Shift").
/// </summary>
public sealed class KeyRouter(Func<Keymap> keymap, CommandRegistry commands, TimeProvider? clock = null)
{
    private static readonly TimeSpan DoubleTapWindow = TimeSpan.FromMilliseconds(400);
    private readonly TimeProvider _clock = clock ?? TimeProvider.System;
    private string? _pendingChord;
    private (Key Key, DateTimeOffset At)? _lastModifierTap;

    /// <summary>Handles a key press. Returns true when it ran a command or started a chord.</summary>
    public bool Handle(Key key, KeyModifiers modifiers)
    {
        if (IsModifier(key))
        {
            return HandleModifierTap(key, modifiers);
        }

        _lastModifierTap = null;
        var chord = ToChord(key, modifiers);
        var map = keymap();
        if (_pendingChord is { } prefix)
        {
            _pendingChord = null;
            return Run(map, $"{prefix} {chord}");
        }

        if (Run(map, chord))
        {
            return true;
        }

        // Start a chord when some binding begins with this gesture.
        if (map.Bindings().Any(b => b.Gesture.StartsWith(chord + " ", StringComparison.Ordinal)))
        {
            _pendingChord = chord;
            return true;
        }

        return false;
    }

    public static string ToChord(Key key, KeyModifiers modifiers)
    {
        var parts = new List<string>();
        if (modifiers.HasFlag(KeyModifiers.Control)) parts.Add("Ctrl");
        if (modifiers.HasFlag(KeyModifiers.Alt)) parts.Add("Alt");
        if (modifiers.HasFlag(KeyModifiers.Shift)) parts.Add("Shift");
        if (modifiers.HasFlag(KeyModifiers.Meta)) parts.Add("Meta");
        parts.Add(KeyName(key));
        return Keymap.Normalize(string.Join('+', parts));
    }

    internal static string KeyName(Key key) => key switch
    {
        Key.OemComma => "Comma",
        Key.OemPlus => "Plus",
        Key.OemMinus => "Minus",
        Key.OemPeriod => "Period",
        Key.OemPipe => "Backslash",
        Key.OemQuestion => "Slash",
        Key.Back => "Backspace",
        Key.Return => "Enter",
        _ => key.ToString(),
    };

    private bool Run(Keymap map, string gesture)
    {
        var ids = map.CommandsFor(gesture);
        return ids.Count > 0 && commands.TryExecute(ids[0]);
    }

    private bool HandleModifierTap(Key key, KeyModifiers modifiers)
    {
        var now = _clock.GetUtcNow();
        var name = key is Key.LeftShift or Key.RightShift ? "Shift"
            : key is Key.LeftCtrl or Key.RightCtrl ? "Ctrl"
            : "Alt";
        var onlyThisModifier = modifiers == KeyModifiers.None || modifiers == ModifierFor(name);
        if (onlyThisModifier && _lastModifierTap is { } last && KeyName(last.Key) == KeyName(key) && now - last.At <= DoubleTapWindow)
        {
            _lastModifierTap = null;
            return Run(keymap(), $"{name} {name}");
        }

        _lastModifierTap = onlyThisModifier ? (key, now) : null;
        return false;
    }

    private static KeyModifiers ModifierFor(string name) => name switch
    {
        "Shift" => KeyModifiers.Shift,
        "Ctrl" => KeyModifiers.Control,
        _ => KeyModifiers.Alt,
    };

    private static bool IsModifier(Key key) =>
        key is Key.LeftShift or Key.RightShift or Key.LeftCtrl or Key.RightCtrl or Key.LeftAlt or Key.RightAlt;
}
