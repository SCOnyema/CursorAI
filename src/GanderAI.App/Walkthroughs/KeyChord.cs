using System.Globalization;

namespace GanderAI.App.Walkthroughs;

/// <summary>
/// A key, with any modifiers, that Gander AI may press for the user: "Enter", "Ctrl+S",
/// "Ctrl+Shift+N". Unlike a global hotkey, a bare key is allowed.
/// </summary>
/// <param name="Modifiers">Virtual-key codes of the modifiers, in the order to press them.</param>
/// <param name="Key">Virtual-key code of the main key.</param>
/// <param name="DisplayName">Canonical text, e.g. "Ctrl + Shift + N".</param>
internal sealed record KeyChord(IReadOnlyList<ushort> Modifiers, ushort Key, string DisplayName)
{
    internal const ushort Control = 0x11;
    internal const ushort Alt = 0x12;
    internal const ushort Shift = 0x10;
    internal const ushort Windows = 0x5B;

    private static readonly Dictionary<string, (ushort Key, string Name)> ModifierKeys = new(StringComparer.OrdinalIgnoreCase)
    {
        ["ctrl"] = (Control, "Ctrl"),
        ["control"] = (Control, "Ctrl"),
        ["alt"] = (Alt, "Alt"),
        ["shift"] = (Shift, "Shift"),
        ["win"] = (Windows, "Win"),
        ["windows"] = (Windows, "Win"),
    };

    private static readonly Dictionary<string, (ushort Key, string Name)> NamedKeys = new(StringComparer.OrdinalIgnoreCase)
    {
        ["space"] = (0x20, "Space"),
        ["enter"] = (0x0D, "Enter"),
        ["return"] = (0x0D, "Enter"),
        ["tab"] = (0x09, "Tab"),
        ["escape"] = (0x1B, "Escape"),
        ["esc"] = (0x1B, "Escape"),
        ["backspace"] = (0x08, "Backspace"),
        ["insert"] = (0x2D, "Insert"),
        ["delete"] = (0x2E, "Delete"),
        ["del"] = (0x2E, "Delete"),
        ["home"] = (0x24, "Home"),
        ["end"] = (0x23, "End"),
        ["pageup"] = (0x21, "PageUp"),
        ["pgup"] = (0x21, "PageUp"),
        ["pagedown"] = (0x22, "PageDown"),
        ["pgdn"] = (0x22, "PageDown"),
        ["left"] = (0x25, "Left"),
        ["up"] = (0x26, "Up"),
        ["right"] = (0x27, "Right"),
        ["down"] = (0x28, "Down"),
    };

    /// <summary>Keys Windows needs flagged as extended when injected, or it reads them as keypad keys.</summary>
    private static readonly HashSet<ushort> ExtendedKeys = [0x2D, 0x2E, 0x24, 0x23, 0x21, 0x22, 0x25, 0x26, 0x27, 0x28];

    internal bool IsExtended => ExtendedKeys.Contains(Key);

    internal bool HasModifier(ushort modifier) => Modifiers.Contains(modifier);

    /// <summary>Parses keys as a model writes them. Returns null for anything it does not recognise.</summary>
    internal static KeyChord? TryParse(string? text)
    {
        if (string.IsNullOrWhiteSpace(text))
        {
            return null;
        }

        string[] tokens = text.Split(['+', '-'], StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries);
        if (tokens.Length == 0)
        {
            return null;
        }

        List<ushort> modifiers = [];
        List<string> names = [];
        (ushort Key, string Name)? key = null;

        foreach (string token in tokens)
        {
            if (ModifierKeys.TryGetValue(token, out var modifier))
            {
                if (key is not null || modifiers.Contains(modifier.Key))
                {
                    return null;
                }

                modifiers.Add(modifier.Key);
                names.Add(modifier.Name);
                continue;
            }

            if (key is not null || ResolveKey(token) is not { } resolved)
            {
                return null;
            }

            key = resolved;
            names.Add(resolved.Name);
        }

        return key is { } main ? new KeyChord(modifiers, main.Key, string.Join(" + ", names)) : null;
    }

    private static (ushort Key, string Name)? ResolveKey(string token)
    {
        if (NamedKeys.TryGetValue(token, out var named))
        {
            return named;
        }

        if (token.Length == 1)
        {
            char c = char.ToUpperInvariant(token[0]);
            if (c is >= 'A' and <= 'Z' or >= '0' and <= '9')
            {
                return (c, c.ToString());
            }
        }

        if (token.Length >= 2
            && token[0] is 'f' or 'F'
            && ushort.TryParse(token.AsSpan(1), NumberStyles.None, CultureInfo.InvariantCulture, out ushort number)
            && number is >= 1 and <= 24)
        {
            return ((ushort)(0x6F + number), $"F{number}");
        }

        return null;
    }
}
