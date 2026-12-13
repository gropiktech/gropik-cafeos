using Gropik.Core;
using static Gropik.Launcher.RemoteNative;

namespace Gropik.Launcher;

/// <summary>Turns a validated RemoteInput into real mouse and keyboard input on the primary monitor.</summary>
static class InputInjector
{
    public static void Apply(RemoteInput i)
    {
        if (!RemoteRules.IsValid(i)) return;
        switch (i.T)
        {
            case "m": Mouse(MOVE | ABSOLUTE, i); break;
            case "d": Mouse(MOVE | ABSOLUTE, i); Mouse(i.Button switch { 1 => RDOWN, 2 => MDOWN, _ => LDOWN }, i, absolute: false); break;
            case "u": Mouse(MOVE | ABSOLUTE, i); Mouse(i.Button switch { 1 => RUP, 2 => MUP, _ => LUP }, i, absolute: false); break;
            case "w":
                if (i.Dy != 0) Mouse(WHEEL, i, absolute: false, data: unchecked((uint)(int)(-i.Dy * 120)));
                if (i.Dx != 0) Mouse(HWHEEL, i, absolute: false, data: unchecked((uint)(int)(i.Dx * 120)));
                break;
            case "k": Key(i); break;
        }
    }

    static void Mouse(uint flags, RemoteInput i, bool absolute = true, uint data = 0)
    {
        var input = new INPUT { type = INPUT_MOUSE };
        input.u.mi = new MOUSEINPUT { dx = absolute ? (int)(i.X * 65535) : 0, dy = absolute ? (int)(i.Y * 65535) : 0, mouseData = data, flags = flags };
        Send(input);
    }

    static void Key(RemoteInput i)
    {
        if (!KeyMap.TryGet(i.Code, out var vk, out var ext)) return;
        var input = new INPUT { type = INPUT_KEYBOARD };
        input.u.ki = new KEYBDINPUT { vk = vk, scan = (ushort)MapVirtualKey(vk, 0), flags = (ext ? KEY_EXT : 0) | (i.Down ? 0u : KEY_UP) };
        Send(input);
    }

    static void Send(INPUT input) =>
        SendInput(1, new[] { input }, System.Runtime.InteropServices.Marshal.SizeOf<INPUT>());
}
