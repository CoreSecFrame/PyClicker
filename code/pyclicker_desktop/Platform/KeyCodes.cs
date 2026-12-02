namespace PyClickerRecorder;

// The saved macro format uses Windows virtual-key codes, independent of the host OS.
internal static class KeyCodes
{
    public const int Shift = 0x10;
    public const int Control = 0x11;
    public const int Alt = 0x12;
    public const int Meta = 0x5B;
    public const int AltGr = 0x100;
    public const int F6 = 0x75;
    public const int F7 = 0x76;

    public static bool IsModifier(int key) => key is Shift or Control or Alt or Meta or AltGr or 0x5C or >= 0xA0 and <= 0xA5;

    public static int Modifier(string name) => name switch
    {
        "Shift" => Shift,
        "Control" => Control,
        "Alt" => Alt,
        "AltGr" => AltGr,
        "Meta" => Meta,
        _ => 0
    };

    public static List<string> Modifiers(bool shift, bool control, bool alt, bool meta)
    {
        var names = new List<string>(4);
        if (control) names.Add("Control");
        if (shift) names.Add("Shift");
        if (alt) names.Add("Alt");
        if (meta) names.Add("Meta");
        return names;
    }

    public static string Name(int key) => key switch
    {
        >= 0x41 and <= 0x5A or >= 0x30 and <= 0x39 => ((char)key).ToString(),
        >= 0x70 and <= 0x87 => $"F{key - 0x6F}",
        >= 0x60 and <= 0x69 => $"Numpad {key - 0x60}",
        0x08 => "Backspace",
        0x09 => "Tab",
        0x0D => "Enter",
        0x1B => "Escape",
        0x20 => "Space",
        0x21 => "Page Up",
        0x22 => "Page Down",
        0x23 => "End",
        0x24 => "Home",
        0x25 => "Left",
        0x26 => "Up",
        0x27 => "Right",
        0x28 => "Down",
        0x2D => "Insert",
        0x2E => "Delete",
        _ => $"Key 0x{key:X2}"
    };
}
