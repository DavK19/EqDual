using EqDual.Core.Util;
using Microsoft.Win32;

namespace EqDual.App;

/// <summary>Arranque con Windows mediante <c>HKCU\...\Run</c> (solo el usuario actual, sin admin).</summary>
internal static class Autostart
{
    private const string RunKey = @"Software\Microsoft\Windows\CurrentVersion\Run";
    private const string ValueName = "EqDual";

    private static string Command => $"\"{Environment.ProcessPath}\"";

    /// <summary>Activo solo si apunta a este mismo ejecutable (una copia de desarrollo no cuenta como activa).</summary>
    public static bool IsEnabled
    {
        get
        {
            using var key = Registry.CurrentUser.OpenSubKey(RunKey);
            return string.Equals(key?.GetValue(ValueName) as string, Command, StringComparison.OrdinalIgnoreCase);
        }
    }

    public static void Set(bool enabled)
    {
        try
        {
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
