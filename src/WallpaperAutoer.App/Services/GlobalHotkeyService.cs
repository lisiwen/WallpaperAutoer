using System.Runtime.InteropServices;
using System.Windows.Interop;

namespace WallpaperAutoer.App.Services;

public sealed class GlobalHotkeyService : IDisposable
{
    private const int WM_HOTKEY = 0x0312;
    private readonly HwndSource _source;
    private readonly Dictionary<int, Action> _handlers = new();
    private int _nextId = 100;

    public GlobalHotkeyService()
    {
        var p = new HwndSourceParameters("WallpaperAutoerHotkeySink")
        {
            Width = 0,
            Height = 0,
            WindowStyle = 0
        };
        _source = new HwndSource(p);
        _source.AddHook(WndProc);
    }

    public void ClearAll()
    {
        foreach (int id in _handlers.Keys)
        {
            UnregisterHotKey(_source.Handle, id);
        }
        _handlers.Clear();
    }

    public bool TryRegister(string? hotkeyText, Action callback)
    {
        if (string.IsNullOrWhiteSpace(hotkeyText)) return false;
        if (!TryParseHotkey(hotkeyText, out uint modifiers, out uint vk)) return false;

        int id = _nextId++;
        if (RegisterHotKey(_source.Handle, id, modifiers, vk))
        {
            _handlers[id] = callback;
            return true;
        }
        return false;
    }

    private IntPtr WndProc(IntPtr hwnd, int msg, IntPtr wParam, IntPtr lParam, ref bool handled)
    {
        if (msg == WM_HOTKEY)
        {
            int id = wParam.ToInt32();
            if (_handlers.TryGetValue(id, out var cb))
            {
                cb.Invoke();
                handled = true;
            }
        }
        return IntPtr.Zero;
    }

    private static bool TryParseHotkey(string text, out uint modifiers, out uint vk)
    {
        modifiers = 0x4000; // MOD_NOREPEAT
        vk = 0;

        foreach (string raw in text.Split('+', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries))
        {
            switch (raw.ToUpperInvariant())
            {
                case "CTRL":
                case "CONTROL":
                    modifiers |= 0x0002;
                    break;
                case "ALT":
                    modifiers |= 0x0001;
                    break;
                case "SHIFT":
                    modifiers |= 0x0004;
                    break;
                case "WIN":
                    modifiers |= 0x0008;
                    break;
                default:
                    if (raw.Length == 1 && char.IsLetterOrDigit(raw[0]))
                    {
                        vk = char.ToUpperInvariant(raw[0]);
                    }
                    else if (Enum.TryParse<System.Windows.Forms.Keys>(raw, true, out var key))
                    {
                        vk = (uint)key;
                    }
                    break;
            }
        }

        return vk != 0;
    }

    public void Dispose()
    {
        ClearAll();
        _source.RemoveHook(WndProc);
        _source.Dispose();
    }

    [DllImport("user32.dll")]
    private static extern bool RegisterHotKey(IntPtr hWnd, int id, uint fsModifiers, uint vk);

    [DllImport("user32.dll")]
    private static extern bool UnregisterHotKey(IntPtr hWnd, int id);
}
