namespace Oravo.Core;

/// <summary>Tracks held keys and reports when a hotkey combo becomes active or inactive.</summary>
public sealed class ComboTracker
{
    // Generic names accept either side's key.
    private static readonly Dictionary<string, string[]> Aliases = new()
    {
        ["ctrl"] = ["ctrl", "ctrl_l", "ctrl_r"],
        ["shift"] = ["shift", "shift_l", "shift_r"],
        ["alt"] = ["alt", "alt_l", "alt_r", "alt_gr"],
        ["alt_gr"] = ["alt_gr", "alt_r"],
        ["cmd"] = ["cmd", "cmd_l", "cmd_r"],
        ["win"] = ["cmd", "cmd_l", "cmd_r"],
    };

    private readonly List<HashSet<string>> _required;
    private readonly HashSet<string> _pressed = [];
    private bool _active;

    public ComboTracker(string spec)
    {
        var parts = spec.Split('+', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries)
            .Select(p => p.ToLowerInvariant()).ToList();
        if (parts.Count == 0) throw new ArgumentException("hotkey must not be empty");
        _required = [.. parts.Select(p => Aliases.TryGetValue(p, out var names) ? new HashSet<string>(names) : [p])];
    }

    public enum Change { None, Start, Stop }

    /// <summary>The names in a hotkey setting that no key on Windows would ever match.</summary>
    public static IReadOnlyList<string> UnknownKeys(string spec) =>
        [.. spec.Split('+', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries)
            .Where(p => !Aliases.ContainsKey(p.ToLowerInvariant()) && !KeyNames.IsKnown(p.ToLowerInvariant()))];

    private Change Update()
    {
        var now = _required.All(group => group.Overlaps(_pressed));
        if (now && !_active)
        {
            _active = true;
            return Change.Start;
        }

        if (!now && _active)
        {
            _active = false;
            return Change.Stop;
        }

        return Change.None;
    }

    public Change Press(string? name)
    {
        if (name is null) return Change.None;
        _pressed.Add(name.ToLowerInvariant());
        return Update();
    }

    public Change Release(string? name)
    {
        if (name is null) return Change.None;
        _pressed.Remove(name.ToLowerInvariant());
        return Update();
    }
}

/// <summary>Maps Windows virtual-key codes to the key names used in the hotkey setting.</summary>
public static class KeyNames
{
    private static readonly Dictionary<uint, string> Named = new()
    {
        [0x08] = "backspace", [0x09] = "tab", [0x0D] = "enter", [0x13] = "pause", [0x14] = "caps_lock",
        [0x1B] = "esc", [0x20] = "space", [0x21] = "page_up", [0x22] = "page_down", [0x23] = "end",
        [0x24] = "home", [0x25] = "left", [0x26] = "up", [0x27] = "right", [0x28] = "down",
        [0x2C] = "print_screen", [0x2D] = "insert", [0x2E] = "delete", [0x5B] = "cmd_l", [0x5C] = "cmd_r",
        [0x5D] = "menu", [0x90] = "num_lock", [0x91] = "scroll_lock",
        [0xA0] = "shift_l", [0xA1] = "shift_r", [0xA2] = "ctrl_l", [0xA3] = "ctrl_r", [0xA4] = "alt_l", [0xA5] = "alt_r",
    };

    private static readonly HashSet<string> All =
        [.. Enumerable.Range(0, 256).Select(vk => FromVirtualKey((uint)vk)).OfType<string>()];

    /// <summary>True if some key has this name.</summary>
    public static bool IsKnown(string name) => All.Contains(name);

    /// <summary>Name for a virtual-key code, or null for keys that cannot be used as a hotkey.</summary>
    public static string? FromVirtualKey(uint vk)
    {
        if (Named.TryGetValue(vk, out var name)) return name;
        if (vk is >= 0x70 and <= 0x87) return $"f{vk - 0x70 + 1}";
        if (vk is >= 0x30 and <= 0x39) return ((char)vk).ToString();
        if (vk is >= 0x41 and <= 0x5A) return char.ToLowerInvariant((char)vk).ToString();
        return null;
    }
}
