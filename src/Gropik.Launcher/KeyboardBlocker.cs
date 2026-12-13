using System.Diagnostics;
using System.Runtime.InteropServices;

namespace Gropik.Launcher;

/// <summary>
/// While the PC is locked, swallows the keys that would let someone leave the lock screen: Windows keys, Alt+Tab, Alt+Esc,
/// Ctrl+Esc, Alt+F4. Ctrl+Alt+Del cannot be blocked by any program. See docs/CLIENT-SETUP.md for the Windows policies that cover it.
/// </summary>
sealed class KeyboardBlocker : IDisposable
{
    const int WH_KEYBOARD_LL = 13;
    const uint VK_TAB = 0x09, VK_ESCAPE = 0x1B, VK_F4 = 0x73, VK_LWIN = 0x5B, VK_RWIN = 0x5C, VK_APPS = 0x5D;
    readonly Native.HookProc _proc;   // kept in a field so the garbage collector cannot free the callback
    IntPtr _hook;
    public volatile bool Active;

    public KeyboardBlocker()
    {
        _proc = Callback;
        using var p = Process.GetCurrentProcess();
        using var m = p.MainModule!;
        _hook = Native.SetWindowsHookEx(WH_KEYBOARD_LL, _proc, Native.GetModuleHandle(m.ModuleName), 0);
    }

    IntPtr Callback(int n, IntPtr w, IntPtr l)
    {
        if (n >= 0 && Active)
        {
            var k = Marshal.PtrToStructure<Native.KBDLLHOOKSTRUCT>(l);
            var alt = (k.flags & 0x20) != 0;
            var ctrl = (Native.GetAsyncKeyState(0x11) & 0x8000) != 0;
            if (k.vkCode is VK_LWIN or VK_RWIN or VK_APPS
                || (alt && k.vkCode is VK_TAB or VK_ESCAPE or VK_F4)
                || (ctrl && k.vkCode == VK_ESCAPE))
                return (IntPtr)1;
        }
        return Native.CallNextHookEx(_hook, n, w, l);
    }

    public void Dispose() { if (_hook != IntPtr.Zero) { Native.UnhookWindowsHookEx(_hook); _hook = IntPtr.Zero; } }
}
