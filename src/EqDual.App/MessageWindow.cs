using System.Runtime.InteropServices;
using System.Windows.Input;
using System.Windows.Interop;
using EqDual.Core.Util;

namespace EqDual.App;

/// <summary>
/// Ventana invisible que recibe mensajes de Windows: atajos globales (<c>RegisterHotKey</c>) y la rueda
/// del mouse (Raw Input, solo mientras se activa). Ninguna de las dos técnicas usa hooks globales.
/// </summary>
internal sealed class MessageWindow : IDisposable
{
    private const int WmHotkey = 0x0312;
    private const int WmInput = 0x00FF;

    private readonly HwndSource _source;
    private readonly Dictionary<int, Action> _hotkeys = [];
    private int _nextHotkeyId = 1;
    private bool _rawInputOn;

    /// <summary>Delta de la rueda (múltiplos de 120 por "clic") mientras Raw Input está activo.</summary>
    public event Action<int>? MouseWheel;

    public MessageWindow()
    {
        // Ventana normal pero nunca visible (Raw Input con INPUTSINK necesita una ventana de verdad)
        _source = new HwndSource(new HwndSourceParameters("EqDualMessages") { Width = 0, Height = 0, WindowStyle = 0 });
        _source.AddHook(WndProc);
    }

    /// <summary>Registra un atajo como "Ctrl+Alt+PageUp" o "Ctrl+VolumeUp". Devuelve false si no es válido o ya está en uso.</summary>
    public bool RegisterHotkey(string combo, Action action)
    {
        if (!TryParse(combo, out var modifiers, out var vk))
        {
            Log.Error($"Atajo no válido: '{combo}'");
            return false;
        }
        var id = _nextHotkeyId++;
        if (!Native.RegisterHotKey(_source.Handle, id, modifiers, vk))
        {
            Log.Error($"No se pudo registrar el atajo '{combo}' (¿lo usa otra app?)");
            return false;
        }
        _hotkeys[id] = action;
        Log.Info($"Atajo registrado: {combo}");
        return true;
    }

    /// <summary>Activa o desactiva la recepción de la rueda del mouse.</summary>
    public void SetRawInput(bool on)
    {
        if (on == _rawInputOn) return;
        var device = new Native.RawInputDevice
        {
            UsagePage = 0x01, // genérico de escritorio
            Usage = 0x02,     // mouse
            Flags = on ? Native.RidevInputSink : Native.RidevRemove,
            Target = on ? _source.Handle : IntPtr.Zero,
        };
        if (Native.RegisterRawInputDevices([device], 1, (uint)Marshal.SizeOf<Native.RawInputDevice>()))
            _rawInputOn = on;
        else
            Log.Error($"No se pudo {(on ? "activar" : "desactivar")} Raw Input");
    }

    private IntPtr WndProc(IntPtr hwnd, int msg, IntPtr wParam, IntPtr lParam, ref bool handled)
    {
        if (msg == WmHotkey && _hotkeys.TryGetValue(wParam.ToInt32(), out var action))
        {
            action();
            handled = true;
        }
        else if (msg == WmInput && _rawInputOn && ReadWheelDelta(lParam) is { } delta)
        {
            MouseWheel?.Invoke(delta);
        }
        return IntPtr.Zero;
    }

    private static int? ReadWheelDelta(IntPtr rawInput)
    {
        var headerSize = (uint)Marshal.SizeOf<Native.RawInputHeader>();
        uint size = 0;
        Native.GetRawInputData(rawInput, Native.RidInput, IntPtr.Zero, ref size, headerSize);
        if (size == 0) return null;
        var buffer = Marshal.AllocHGlobal((int)size);
        try
        {
            if (Native.GetRawInputData(rawInput, Native.RidInput, buffer, ref size, headerSize) != size) return null;
            var header = Marshal.PtrToStructure<Native.RawInputHeader>(buffer);
            if (header.Type != Native.RimTypeMouse) return null;
            // RAWMOUSE: usFlags (2) + relleno (2) + usButtonFlags (2) + usButtonData (2) ...
            var buttonFlags = (ushort)Marshal.ReadInt16(buffer, (int)headerSize + 4);
            if ((buttonFlags & Native.RiMouseWheel) == 0) return null;
            return Marshal.ReadInt16(buffer, (int)headerSize + 6);
        }
        finally
        {
            Marshal.FreeHGlobal(buffer);
        }
    }

    /// <summary>"Ctrl+Alt+PageUp" → modificadores + tecla virtual. Nombres de tecla de <see cref="Key"/>.</summary>
    private static bool TryParse(string combo, out uint modifiers, out uint vk)
    {
        modifiers = 0; // sin MOD_NOREPEAT: mantener pulsado un atajo repite el paso
        vk = 0;
        var parts = combo.Split('+', StringSplitOptions.TrimEntries | StringSplitOptions.RemoveEmptyEntries);
        if (parts.Length == 0) return false;
        foreach (var part in parts[..^1])
        {
            switch (part.ToLowerInvariant())
            {
                case "ctrl" or "control": modifiers |= Native.ModControl; break;
                case "alt": modifiers |= Native.ModAlt; break;
                case "shift": modifiers |= Native.ModShift; break;
                case "win": modifiers |= Native.ModWin; break;
                default: return false;
            }
        }
        if (!Enum.TryParse<Key>(parts[^1], ignoreCase: true, out var key) || key == Key.None) return false;
        vk = (uint)KeyInterop.VirtualKeyFromKey(key);
        return vk != 0;
    }

    public void Dispose()
    {
        SetRawInput(false);
        foreach (var id in _hotkeys.Keys) Native.UnregisterHotKey(_source.Handle, id);
        _source.Dispose();
    }

    private static class Native
    {
        public const uint ModAlt = 0x1, ModControl = 0x2, ModShift = 0x4, ModWin = 0x8;
        public const uint RidevRemove = 0x1, RidevInputSink = 0x100;
        public const uint RidInput = 0x10000003;
        public const uint RimTypeMouse = 0;
        public const ushort RiMouseWheel = 0x0400;

        [StructLayout(LayoutKind.Sequential)]
        public struct RawInputDevice
        {
            public ushort UsagePage;
            public ushort Usage;
            public uint Flags;
            public IntPtr Target;
        }

        [StructLayout(LayoutKind.Sequential)]
        public struct RawInputHeader
        {
            public uint Type;
            public uint Size;
            public IntPtr Device;
            public IntPtr WParam;
        }

        [DllImport("user32.dll", SetLastError = true)]
        public static extern bool RegisterHotKey(IntPtr hwnd, int id, uint modifiers, uint vk);

        [DllImport("user32.dll")]
        public static extern bool UnregisterHotKey(IntPtr hwnd, int id);

        [DllImport("user32.dll", SetLastError = true)]
        public static extern bool RegisterRawInputDevices(RawInputDevice[] devices, uint count, uint size);

        [DllImport("user32.dll")]
        public static extern uint GetRawInputData(IntPtr rawInput, uint command, IntPtr data, ref uint size, uint headerSize);
    }
}
