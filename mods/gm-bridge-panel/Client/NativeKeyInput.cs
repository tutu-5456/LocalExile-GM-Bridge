using System.Runtime.InteropServices;

namespace LocalExile.Mods.GmBridgePanel;

/// <summary>
/// Real OS-level key hold (SendInput) for the game window, used by the client-native auto-cast hold.
/// <see cref="LocalExile.Client.Sdk.Engine.IOverlayService.SendSyntheticInput"/> only posts a window message for an
/// ordinary key (only Shift/Ctrl/Alt stay held), so the game's polled key state never sees W as held: a synthetic W
/// starts Cyclone once, but while the mouse button stays down the client keeps sending plain Move orders, and every
/// Move cancels the channelled skill. Holding the key through SendInput changes the system keyboard state
/// (GetAsyncKeyState) for this game process only (checked with GetForegroundWindow), so the client treats the skill
/// key as genuinely held and runs its own channel: the character keeps moving toward the cursor with the native
/// animation, costs and cadence, without touching the user's mouse button.
/// </summary>
internal static class NativeKeyInput
{
    const uint InputKeyboard = 1;
    const uint KeyEventKeyUp = 0x0002;
    const uint MapVkToVsc = 0;

    [StructLayout(LayoutKind.Sequential)]
    struct MouseInput
    {
        public int dx, dy;
        public uint mouseData, dwFlags, time;
        public IntPtr dwExtraInfo;
    }

    [StructLayout(LayoutKind.Sequential)]
    struct KeyboardInput
    {
        public ushort wVk, wScan;
        public uint dwFlags, time;
        public IntPtr dwExtraInfo;
    }

    [StructLayout(LayoutKind.Explicit)]
    struct InputUnion
    {
        [FieldOffset(0)] public MouseInput mi;
        [FieldOffset(0)] public KeyboardInput ki;
    }

    [StructLayout(LayoutKind.Sequential)]
    struct Input
    {
        public uint type;
        public InputUnion u;
    }

    [DllImport("user32.dll", SetLastError = true)]
    static extern uint SendInput(uint nInputs, [In] Input[] pInputs, int cbSize);

    [DllImport("user32.dll")]
    static extern uint MapVirtualKeyW(uint uCode, uint uMapType);

    [DllImport("user32.dll")]
    static extern IntPtr GetForegroundWindow();

    [DllImport("user32.dll")]
    static extern uint GetWindowThreadProcessId(IntPtr hWnd, out uint lpdwProcessId);

    /// <summary>True when the foreground window belongs to this game client process.</summary>
    internal static bool GameHasForeground()
    {
        try
        {
            IntPtr fg = GetForegroundWindow();
            if (fg == IntPtr.Zero) return false;
            GetWindowThreadProcessId(fg, out uint pid);
            return pid == (uint)Environment.ProcessId;
        }
        catch (Exception) { return false; }
    }

    static bool Send(uint vk, bool up)
    {
        try
        {
            var input = new Input[1];
            input[0].type = InputKeyboard;
            input[0].u.ki.wVk = (ushort)vk;
            input[0].u.ki.wScan = (ushort)(MapVirtualKeyW(vk, MapVkToVsc) & 0xFFFF);
            input[0].u.ki.dwFlags = up ? KeyEventKeyUp : 0;
            input[0].u.ki.time = 0;
            input[0].u.ki.dwExtraInfo = IntPtr.Zero;
            return SendInput(1, input, Marshal.SizeOf<Input>()) == 1;
        }
        catch (Exception) { return false; }
    }

    /// <summary>Presses the key for real (stays held until <see cref="Release"/>) only while the game has focus.</summary>
    internal static bool Hold(uint vk)
    {
        if (vk == 0 || !GameHasForeground()) return false;
        return Send(vk, false);
    }

    /// <summary>Releases a key pressed by <see cref="Hold"/> (always sent; KEYUP is harmless if not held).</summary>
    internal static void Release(uint vk)
    {
        if (vk == 0) return;
        Send(vk, true);
    }
}
