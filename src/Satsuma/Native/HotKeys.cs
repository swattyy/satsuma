using System.Runtime.InteropServices;
using System.Windows.Input;
using System.Windows.Interop;
using Satsuma.Core;

namespace Satsuma.Native;

/// <summary>System-wide shortcuts (RegisterHotKey) for snipping and the shelf. Specs look like "Ctrl+Alt+S".</summary>
public sealed class HotKeys : IDisposable
{
    const int WM_HOTKEY = 0x0312;
    const uint MOD_ALT = 0x1, MOD_CONTROL = 0x2, MOD_SHIFT = 0x4, MOD_WIN = 0x8, MOD_NOREPEAT = 0x4000;

    [DllImport("user32.dll", SetLastError = true)] static extern bool RegisterHotKey(IntPtr hwnd, int id, uint mods, uint vk);
    [DllImport("user32.dll")] static extern bool UnregisterHotKey(IntPtr hwnd, int id);

    readonly HwndSource _source;
    readonly Dictionary<int, Action> _actions = new();
    int _nextId = 1;

    /// <summary>Shortcuts that another app already owns, so they couldn't be registered.</summary>
    public List<string> Failed { get; } = new();

    public HotKeys()
    {
        _source = new HwndSource(new HwndSourceParameters("Satsuma hotkeys") { Width = 0, Height = 0, WindowStyle = 0 });
        _source.AddHook(WndProc);
    }

    /// <summary>Re-registers every shortcut from the current settings.</summary>
    public void Apply(IEnumerable<(string? spec, Action action)> bindings)
    {
        foreach (var id in _actions.Keys) UnregisterHotKey(_source.Handle, id);
        _actions.Clear();
        Failed.Clear();
        foreach (var (spec, action) in bindings)
        {
            if (string.IsNullOrWhiteSpace(spec)) continue;
            if (!TryParse(spec, out uint mods, out uint vk)) { Log.Warn($"Unrecognized shortcut '{spec}'"); Failed.Add(spec); continue; }
            int id = _nextId++;
            if (RegisterHotKey(_source.Handle, id, mods | MOD_NOREPEAT, vk)) _actions[id] = action;
            else
            {
                Log.Warn($"Shortcut {spec} is taken by another app (error {Marshal.GetLastWin32Error()})");
                Failed.Add(spec);
            }
        }
    }

    IntPtr WndProc(IntPtr hwnd, int msg, IntPtr wParam, IntPtr lParam, ref bool handled)
    {
        if (msg == WM_HOTKEY && _actions.TryGetValue(wParam.ToInt32(), out var action))
        {
            handled = true;
            try { action(); } catch (Exception ex) { Log.Error("Shortcut action failed", ex); }
        }
        return IntPtr.Zero;
    }

    public static bool TryParse(string spec, out uint mods, out uint vk)
    {
        mods = 0; vk = 0;
        foreach (var raw in spec.Split('+', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries))
        {
            switch (raw.ToLowerInvariant())
            {
                case "ctrl" or "control": mods |= MOD_CONTROL; continue;
                case "alt": mods |= MOD_ALT; continue;
                case "shift": mods |= MOD_SHIFT; continue;
                case "win" or "windows": mods |= MOD_WIN; continue;
            }
            if (vk != 0) return false; // two non-modifier keys
            string token = raw.Length == 1 && char.IsDigit(raw[0]) ? "D" + raw : raw;
            if (!Enum.TryParse<Key>(token, true, out var key)) return false;
            vk = (uint)KeyInterop.VirtualKeyFromKey(key);
        }
        // A bare key would swallow normal typing system-wide.
        return vk != 0 && (mods & (MOD_CONTROL | MOD_ALT | MOD_WIN)) != 0;
    }

    /// <summary>Formats a WPF key press as a spec ("Ctrl+Alt+S"), or null if it's only modifiers.</summary>
    public static string? Format(ModifierKeys mods, Key key)
    {
        if (key is Key.LeftCtrl or Key.RightCtrl or Key.LeftAlt or Key.RightAlt or Key.LeftShift or Key.RightShift or Key.LWin or Key.RWin or Key.System) return null;
        var parts = new List<string>();
        if (mods.HasFlag(ModifierKeys.Control)) parts.Add("Ctrl");
        if (mods.HasFlag(ModifierKeys.Alt)) parts.Add("Alt");
        if (mods.HasFlag(ModifierKeys.Shift)) parts.Add("Shift");
        if (mods.HasFlag(ModifierKeys.Windows)) parts.Add("Win");
        string name = key is >= Key.D0 and <= Key.D9 ? ((int)(key - Key.D0)).ToString() : key.ToString();
        parts.Add(name);
        return string.Join("+", parts);
    }

    public void Dispose()
    {
        foreach (var id in _actions.Keys) UnregisterHotKey(_source.Handle, id);
        _source.Dispose();
    }
}
