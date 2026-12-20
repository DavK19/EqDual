using System.Runtime.InteropServices;
using System.Text;

namespace EqDual.Core.Util;

internal static class ProcessInfo
{
    private const uint ProcessQueryLimitedInformation = 0x1000;

    /// <summary>
    /// Ruta completa del ejecutable de un proceso, o <c>null</c> si no se puede leer.
    /// Usa el acceso mínimo: funciona también con procesos elevados; uno protegido puede negarlo.
    /// </summary>
    public static string? ExePath(uint pid)
    {
        if (pid == 0) return null;
        var handle = OpenProcess(ProcessQueryLimitedInformation, false, pid);
        if (handle == IntPtr.Zero) return null;
        try
        {
            var buffer = new StringBuilder(1024);
            var size = (uint)buffer.Capacity;
            return QueryFullProcessImageName(handle, 0, buffer, ref size) ? buffer.ToString() : null;
        }
        finally
        {
            CloseHandle(handle);
        }
    }

    /// <summary>Nombre del ejecutable (<c>Discord.exe</c>) de un proceso, o <c>null</c>.</summary>
    public static string? ExeName(uint pid) => ExePath(pid) is { } path ? Path.GetFileName(path) : null;

    [DllImport("kernel32.dll", SetLastError = true)]
    private static extern IntPtr OpenProcess(uint access, bool inheritHandle, uint processId);

    [DllImport("kernel32.dll", CharSet = CharSet.Unicode, SetLastError = true)]
    private static extern bool QueryFullProcessImageName(IntPtr process, uint flags, StringBuilder exeName, ref uint size);

    [DllImport("kernel32.dll")]
    private static extern bool CloseHandle(IntPtr handle);
}
