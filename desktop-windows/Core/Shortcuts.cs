using System.Text.Json.Serialization;

namespace Saathi.Windows.Core;

[Flags]
public enum ShortcutMods
{
    None = 0,
    Ctrl = 1,
    Alt = 2,
    Shift = 4,
    Win = 8
}

/// <summary>
/// A Windows global keyboard shortcut using Win32 virtual-key codes.
/// </summary>
public sealed record Shortcut
{
    public uint VkCode { get; init; }
    public ShortcutMods Mods { get; init; }

    [JsonConstructor]
    public Shortcut(uint vkCode, ShortcutMods mods)
    {
        VkCode = vkCode;
        Mods = mods;
    }

    public const uint VkSpace = 0x20;
    public const uint VkEscape = 0x1B;

    public static readonly Shortcut DefaultTalk = new(VkSpace, ShortcutMods.Ctrl);
    public static readonly Shortcut DefaultOpen = new(VkSpace, ShortcutMods.Ctrl | ShortcutMods.Shift);

    [JsonIgnore]
    public bool IsFunctionKey => VkCode is >= 0x70 and <= 0x87;

    [JsonIgnore]
    public string Display
    {
        get
        {
            var parts = new List<string>();
            if (Mods.HasFlag(ShortcutMods.Ctrl)) parts.Add("Ctrl");
            if (Mods.HasFlag(ShortcutMods.Alt)) parts.Add("Alt");
            if (Mods.HasFlag(ShortcutMods.Shift)) parts.Add("Shift");
            if (Mods.HasFlag(ShortcutMods.Win)) parts.Add("Win");
            parts.Add(VkName(VkCode));
            return string.Join("+", parts);
        }
    }

    public static string VkName(uint vk) => vk switch
    {
        0x20 => "Space",
        0x0D => "Enter",
        0x09 => "Tab",
        0x08 => "Backspace",
        0x1B => "Esc",
        0x2E => "Delete",
        0x2D => "Insert",
        0x24 => "Home",
        0x23 => "End",
        0x21 => "PgUp",
        0x22 => "PgDn",
        0x25 => "Left",
        0x26 => "Up",
        0x27 => "Right",
        0x28 => "Down",
        >= 0x70 and <= 0x87 => $"F{vk - 0x6F}",
        >= 0x30 and <= 0x39 => ((char)vk).ToString(),
        >= 0x41 and <= 0x5A => ((char)vk).ToString(),
        0xC0 => "`",
        0xBD => "-",
        0xBB => "=",
        0xDB => "[",
        0xDD => "]",
        0xDC => "\\",
        0xBA => ";",
        0xDE => "'",
        0xBC => ",",
        0xBE => ".",
        0xBF => "/",
        _ => $"Key {vk}"
    };

    public static (string Message, bool Blocking)? CheckConflict(Shortcut s, IEnumerable<Shortcut> others)
    {
        if (s.VkCode == VkEscape)
            return ("Esc is reserved for stopping: Esc twice always stops everything.", true);
        if (others.Any(o => o == s))
            return ($"{s.Display} is already used by another Saathi shortcut.", true);
        var strong = s.Mods & ~ShortcutMods.Shift;
        if (strong == ShortcutMods.None && !s.IsFunctionKey)
            return ("Add Ctrl, Alt or Win so normal typing never triggers it.", true);

        // Windows reserved / ubiquitous conflicts
        if (s.Mods == (ShortcutMods.Ctrl | ShortcutMods.Alt) && s.VkCode == 0x2E)
            return ("Ctrl+Alt+Delete is reserved by Windows.", true);
        if (s.Mods == ShortcutMods.Win && s.VkCode == 'L')
            return ("Win+L locks Windows.", true);
        if (s.Mods == ShortcutMods.Alt && s.VkCode == 0x09)
            return ("Alt+Tab switches windows.", true);
        if (s.Mods == ShortcutMods.Alt && s.VkCode == 0x73)
            return ("Alt+F4 closes windows.", true);
        if (s.Mods == ShortcutMods.Ctrl && s.VkCode is 'C' or 'V' or 'X' or 'Z' or 'A' or 'S' or 'P' or 'N' or 'O' or 'F' or 'W' or 'Q' or 'T')
            return ($"{s.Display} is a standard Windows shortcut.", true);

        return null;
    }
}
