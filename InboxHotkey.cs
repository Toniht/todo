using System.Runtime.InteropServices;
using System.Windows.Input;
using System.Windows.Interop;

namespace PersonalPlanner;

internal sealed class InboxHotkey : IDisposable
{
    private const int HotkeyMessage = 0x0312;
    private const uint Alt = 0x0001;
    private const uint Control = 0x0002;
    private const uint Shift = 0x0004;
    private const uint NoRepeat = 0x4000;
    private readonly HwndSource source;
    private readonly Action capture;
    private CaptureShortcut registered = CaptureShortcut.Disabled;

    internal InboxHotkey(HwndSource source, Action capture)
    {
        this.source = source;
        this.capture = capture;
        source.AddHook(HandleMessage);
    }

    internal bool TrySet(CaptureShortcut shortcut)
    {
        if (shortcut == registered) return true;
        if (shortcut != CaptureShortcut.Disabled)
        {
            var (modifiers, key) = shortcut switch
            {
                CaptureShortcut.ControlAltN => (Control | Alt, Key.N),
                CaptureShortcut.ControlShiftF9 => (Control | Shift, Key.F9),
                _ => (0u, Key.None)
            };
            if (key == Key.None || !RegisterHotKey(source.Handle, HotkeyId(shortcut), modifiers | NoRepeat, KeyInterop.VirtualKeyFromKey(key)))
                return false;
        }
        if (registered != CaptureShortcut.Disabled) UnregisterHotKey(source.Handle, HotkeyId(registered));
        registered = shortcut;
        return true;
    }

    private static int HotkeyId(CaptureShortcut shortcut) => 0x2040 + (int)shortcut;

    private IntPtr HandleMessage(IntPtr hwnd, int message, IntPtr wParam, IntPtr lParam, ref bool handled)
    {
        if (message == HotkeyMessage && registered != CaptureShortcut.Disabled && wParam.ToInt64() == HotkeyId(registered))
        {
            handled = true;
            source.Dispatcher.InvokeAsync(capture);
        }
        return IntPtr.Zero;
    }

    public void Dispose()
    {
        if (source.IsDisposed) return;
        TrySet(CaptureShortcut.Disabled);
        source.RemoveHook(HandleMessage);
    }

    [DllImport("user32.dll", ExactSpelling = true)]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool RegisterHotKey(IntPtr window, int id, uint modifiers, int virtualKey);

    [DllImport("user32.dll", ExactSpelling = true)]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool UnregisterHotKey(IntPtr window, int id);
}
