using System.IO;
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
            if (string.Equals(value, Command, StringComparison.OrdinalIgnoreCase)) return AutostartState.On;
            // Una entrada que apunta a una copia movida o borrada cuenta como desactivada (y se puede reemplazar)
            return File.Exists(ExePath(value)) ? AutostartState.OtherCopy : AutostartState.Off;
        }
    }

    /// <summary>Ruta del ejecutable de una entrada de Run: <c>"C:\ruta\app.exe" --args</c> o <c>C:\ruta\app.exe</c>.</summary>
    private static string ExePath(string command)
    {
        var c = command.Trim();
        if (!c.StartsWith('"')) return c;
        var end = c.IndexOf('"', 1);
        return end > 0 ? c[1..end] : c.Trim('"');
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

    /// <summary>
    /// Al instalar esta copia en otra carpeta: si el arranque apuntaba a ella, pasa a apuntar a la nueva (si no, la
    /// copia instalada lo vería como «de otra copia» y no lo tocaría).
    /// </summary>
    public static void MoveTo(string exePath)
    {
        try
        {
            if (State != AutostartState.On) return;
            using var key = Registry.CurrentUser.CreateSubKey(RunKey);
            key.SetValue(ValueName, $"\"{exePath}\"");
            Log.Info($"Arranque con Windows movido a {exePath}");
        }
        catch (Exception ex)
        {
            Log.Error($"No se pudo mover el arranque con Windows: {ex.Message}");
        }
    }
}
