using EqDual.Core.Util;
using Microsoft.Win32;

namespace EqDual.App;

internal enum AutostartState
{
    /// <summary>No hay ninguna entrada de arranque.</summary>
    Off,
    /// <summary>La entrada apunta a este mismo ejecutable.</summary>
    On,
    /// <summary>La entrada apunta a otra copia (por ejemplo, la instalada mientras se ejecuta una de desarrollo).</summary>
    OtherCopy,
}

/// <summary>Arranque con Windows mediante <c>HKCU\...\Run</c> (solo el usuario actual, sin admin).</summary>
internal static class Autostart
{
    private const string RunKey = @"Software\Microsoft\Windows\CurrentVersion\Run";
    private const string ValueName = "EqDual";

    private static string Command => $"\"{Environment.ProcessPath}\"";

    public static AutostartState State
    {
        get
        {
            using var key = Registry.CurrentUser.OpenSubKey(RunKey);
            var value = key?.GetValue(ValueName) as string;
            if (string.IsNullOrEmpty(value)) return AutostartState.Off;
            return string.Equals(value, Command, StringComparison.OrdinalIgnoreCase) ? AutostartState.On : AutostartState.OtherCopy;
        }
    }

    /// <summary>
    /// Activa o desactiva el arranque de esta copia. Nunca toca una entrada que pertenece a otra copia,
    /// para que una versión de desarrollo no deje sin arranque a la instalada.
    /// </summary>
    public static void Set(bool enabled)
    {
        try
        {
            if (State == AutostartState.OtherCopy) return;
            using var key = Registry.CurrentUser.CreateSubKey(RunKey);
            if (enabled) key.SetValue(ValueName, Command);
            else key.DeleteValue(ValueName, throwOnMissingValue: false);
            Log.Info(enabled ? $"Arranque con Windows activado: {Command}" : "Arranque con Windows desactivado");
        }
        catch (Exception ex)
        {
            Log.Error($"No se pudo cambiar el arranque con Windows: {ex.Message}");
        }
    }
}
