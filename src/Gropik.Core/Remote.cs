namespace Gropik.Core;

/// <summary>
/// One message from the dashboard viewer. t: m=mouse move, d=button down, u=button up, w=wheel, k=key, c=control on/off,
/// a="I drew frame seq" (flow control), q=quality mode in code (auto, low, balanced, high, max).
/// x and y are 0..1 across the whole captured screen. button: 0 left, 1 right, 2 middle. dx/dy are wheel notches.
/// code is a browser KeyboardEvent.code such as "KeyA" or "ArrowUp".
/// </summary>
public sealed record RemoteInput(string T, double X = 0, double Y = 0, int Button = 0, double Dx = 0, double Dy = 0, string? Code = null, bool Down = false, long Seq = 0);

/// <summary>Agent to Launcher over the local pipe. Action: start, stop, control, input.</summary>
public sealed record RemoteCmd(string Action, Guid SessionId, string? Staff = null, int MaxWidth = 1280, bool Control = false, RemoteInput? Input = null);

public static class RemoteRules
{
    public const int MaxFrameBytes = 2_000_000;

    /// <summary>Checked on the server, again on the agent, and again in the Launcher. Nothing unexpected reaches SendInput.</summary>
    public static bool IsValid(RemoteInput? i)
    {
        if (i is null) return false;
        static bool Unit(double v) => !double.IsNaN(v) && v >= 0 && v <= 1;
        static bool Notch(double v) => !double.IsNaN(v) && Math.Abs(v) <= 20;
        return i.T switch
        {
            "m" => Unit(i.X) && Unit(i.Y),
            "d" or "u" => Unit(i.X) && Unit(i.Y) && i.Button is >= 0 and <= 2,
            "w" => Notch(i.Dx) && Notch(i.Dy),
            "k" => KeyMap.TryGet(i.Code, out _, out _),
            "c" => true,
            "a" => i.Seq is >= 0 and <= uint.MaxValue,
            "q" => i.Code is "auto" or "low" or "balanced" or "high" or "max",
            _ => false,
        };
    }
}

/// <summary>Browser key codes to Windows virtual-key codes. Windows keys and Ctrl+Alt+Del are deliberately not forwarded.</summary>
public static class KeyMap
{
    static readonly Dictionary<string, (ushort vk, bool ext)> Map = Build();

    public static bool TryGet(string? code, out ushort vk, out bool extended)
    {
        vk = 0; extended = false;
        if (code is null || code.Length > 20 || !Map.TryGetValue(code, out var v)) return false;
        (vk, extended) = v;
        return true;
    }

    static Dictionary<string, (ushort, bool)> Build()
    {
        var d = new Dictionary<string, (ushort, bool)>();
        for (var c = 'A'; c <= 'Z'; c++) d["Key" + c] = ((ushort)c, false);
        for (var i = 0; i < 10; i++) { d["Digit" + i] = ((ushort)('0' + i), false); d["Numpad" + i] = ((ushort)(0x60 + i), false); }
        for (var i = 1; i <= 12; i++) d["F" + i] = ((ushort)(0x6F + i), false);
        void Add(string n, ushort vk, bool ext = false) => d[n] = (vk, ext);
        Add("Enter", 0x0D); Add("Escape", 0x1B); Add("Backspace", 0x08); Add("Tab", 0x09); Add("Space", 0x20); Add("CapsLock", 0x14);
        Add("ShiftLeft", 0xA0); Add("ShiftRight", 0xA1); Add("ControlLeft", 0xA2); Add("ControlRight", 0xA3, true);
        Add("AltLeft", 0xA4); Add("AltRight", 0xA5, true);
        Add("ArrowLeft", 0x25, true); Add("ArrowUp", 0x26, true); Add("ArrowRight", 0x27, true); Add("ArrowDown", 0x28, true);
        Add("Insert", 0x2D, true); Add("Delete", 0x2E, true); Add("Home", 0x24, true); Add("End", 0x23, true);
        Add("PageUp", 0x21, true); Add("PageDown", 0x22, true);
        Add("NumpadAdd", 0x6B); Add("NumpadSubtract", 0x6D); Add("NumpadMultiply", 0x6A); Add("NumpadDivide", 0x6F, true);
        Add("NumpadDecimal", 0x6E); Add("NumpadEnter", 0x0D, true);
        Add("Minus", 0xBD); Add("Equal", 0xBB); Add("BracketLeft", 0xDB); Add("BracketRight", 0xDD); Add("Backslash", 0xDC);
        Add("Semicolon", 0xBA); Add("Quote", 0xDE); Add("Comma", 0xBC); Add("Period", 0xBE); Add("Slash", 0xBF); Add("Backquote", 0xC0);
        return d;
    }
}
