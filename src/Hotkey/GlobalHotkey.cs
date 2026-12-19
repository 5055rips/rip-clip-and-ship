using System.Runtime.InteropServices;
using System.Windows.Input;
using System.Windows.Interop;

namespace RipClipShip.Hotkey;

public sealed class GlobalHotkey : IDisposable
{
    private const int WmHotkey = 0x0312;
    private const uint ModAlt = 0x0001;
    private const uint ModControl = 0x0002;
    private const uint ModShift = 0x0004;
    private const uint ModWin = 0x0008;
    private const uint ModNorepeat = 0x4000;
    private HwndSource? _source;
    private int _id;
    private (uint Modifiers, uint Key) _binding;
    public bool IsRegistered => _id != 0;

    public event Action? Pressed;

    public bool Register(string gesture)
    {
        if (!TryParse(gesture, out var modifiers, out var virtualKey))
            return false;
        if (IsRegistered && _binding == (modifiers, virtualKey))
            return true;
        _source ??= Create();
        // Keep the previous binding until Windows accepts the replacement.
        var next = _id == 1 ? 2 : 1;
        if (!RegisterHotKey(_source.Handle, next, modifiers | ModNorepeat, virtualKey))
            return false;
        Unregister();
        _id = next;
        _binding = (modifiers, virtualKey);
        return true;
    }

    public void Dispose()
    {
        Unregister();
        _source?.Dispose();
        _source = null;
    }

    public static bool TryParse(string gesture, out uint modifiers, out uint virtualKey)
    {
        modifiers = 0;
        virtualKey = 0;
        if (string.IsNullOrWhiteSpace(gesture))
            return false;

        Key? key = null;
        foreach (var part in gesture.Split('+', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries))
        {
            switch (part.ToLowerInvariant())
            {
                case "ctrl":
                case "control":
                    modifiers |= ModControl;
                    break;
                case "alt":
                    modifiers |= ModAlt;
                    break;
                case "shift":
                    modifiers |= ModShift;
                    break;
                case "win":
                case "windows":
                    modifiers |= ModWin;
                    break;
                default:
                    if (Enum.TryParse<Key>(part, ignoreCase: true, out var parsed))
                        key = parsed;
                    break;
            }
        }

        if (key is null || modifiers == 0)
            return false;
        virtualKey = (uint)KeyInterop.VirtualKeyFromKey(key.Value);
        return virtualKey != 0;
    }

    public static bool TryCapture(KeyEventArgs e, out string gesture)
    {
        gesture = "";
        var key = e.Key == Key.System ? e.SystemKey : e.Key;
        if (key is Key.LeftCtrl or Key.RightCtrl or Key.LeftAlt or Key.RightAlt or Key.LeftShift or Key.RightShift or Key.LWin or Key.RWin or Key.None or Key.System)
            return false;
        if (Keyboard.Modifiers == ModifierKeys.None)
            return false;
        var parts = new List<string>();
        if (Keyboard.Modifiers.HasFlag(ModifierKeys.Control))
            parts.Add("Ctrl");
        if (Keyboard.Modifiers.HasFlag(ModifierKeys.Alt))
            parts.Add("Alt");
        if (Keyboard.Modifiers.HasFlag(ModifierKeys.Shift))
            parts.Add("Shift");
        if (Keyboard.Modifiers.HasFlag(ModifierKeys.Windows))
            parts.Add("Win");
        parts.Add(key.ToString());
        gesture = string.Join('+', parts);
        return true;
    }

    private HwndSource Create()
    {
        var source = new HwndSource(new HwndSourceParameters("RipClipShip")
        {
            Width = 0,
            Height = 0,
            ParentWindow = new IntPtr(-3),
            WindowStyle = 0,
        });
        source.AddHook(WndProc);
        return source;
    }

    private void Unregister()
    {
        if (IsRegistered && _source != null)
            UnregisterHotKey(_source.Handle, _id);
        _id = 0;
    }

    private IntPtr WndProc(IntPtr hwnd, int msg, IntPtr wParam, IntPtr lParam, ref bool handled)
    {
        if (msg == WmHotkey && wParam == _id)
        {
            Pressed?.Invoke();
            handled = true;
        }

        return IntPtr.Zero;
    }

    [DllImport("user32.dll", SetLastError = true)]
    private static extern bool RegisterHotKey(IntPtr hWnd, int id, uint fsModifiers, uint vk);

    [DllImport("user32.dll")]
    private static extern bool UnregisterHotKey(IntPtr hWnd, int id);
}
