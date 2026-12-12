using System.Runtime.InteropServices;

namespace Cove;

internal static class ShellGestures
{
    [DllImport("user32")] internal static extern bool GetCursorPos(out Point position);
    [DllImport("user32")] private static extern short GetAsyncKeyState(int key);
    [DllImport("user32")] private static extern uint SendInput(uint count, [In] KeyInput[] inputs, int size);

    private static bool Down(Keys key) => GetAsyncKeyState((int)key) < 0;
    internal static bool Busy => Down(Keys.LButton) || Down(Keys.RButton) || Down(Keys.MButton) ||
        Down(Keys.XButton1) || Down(Keys.XButton2) || Down(Keys.ShiftKey) || Down(Keys.ControlKey) ||
        Down(Keys.Menu) || Down(Keys.LWin) || Down(Keys.RWin);

    // Shell.Application can return success with no effect while Cove hosts
    // Shell_TrayWnd. Use the system shortcuts directly, never both paths.
    internal static bool? ToggleDesktop() => Shortcut(Keys.D);
    internal static bool? TaskView() => Shortcut(Keys.Tab);

    // Win64 INPUT includes a 32-byte union even for KEYBDINPUT. Zero the
    // unused scan code, timestamp and extra information.
    [StructLayout(LayoutKind.Explicit, Size = 40)]
    internal struct KeyInput
    {
        [FieldOffset(0)] internal uint Type;
        [FieldOffset(8)] internal ushort Key;
        [FieldOffset(12)] internal uint Flags;

        internal KeyInput(Keys key, bool up = false)
        {
            Type = 1; // INPUT_KEYBOARD
            Key = (ushort)key;
            Flags = up ? 2u : 0u; // KEYEVENTF_KEYUP
        }
    }

    private static bool? Shortcut(Keys key)
    {
        // A held key cancels the gesture. Only report an actual send failure.
        if (Busy || Down(key)) return null;
        return SendShortcut(key, inputs => SendInput((uint)inputs.Length, inputs, Marshal.SizeOf<KeyInput>()));
    }

    internal static bool SendShortcut(Keys key, Func<KeyInput[], uint> send)
    {
        KeyInput[] chord = [new(Keys.LWin), new(key), new(key, true), new(Keys.LWin, true)];
        uint sent = send(chord);
        if (sent == chord.Length) return true;
        // If only part of the batch was accepted, release only our own
        // outstanding keys. Retrying the action could undo a successful toggle.
        if (sent == 2) send([chord[2], chord[3]]);
        else if (sent is 1 or 3) send([chord[3]]);
        return false;
    }
}
