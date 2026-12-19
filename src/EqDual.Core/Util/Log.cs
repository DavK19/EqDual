namespace EqDual.Core.Util;

/// <summary>
/// Registro mínimo en <c>%LocalAppData%\EqDual\eqdual.log</c>. Al pasar de 256 KB se renombra a
/// <c>eqdual.old.log</c>, así nunca ocupa más de ~512 KB.
/// </summary>
public static class Log
{
    private const long MaxBytes = 256 * 1024;
    private static readonly object Gate = new();

    public static string FilePath { get; } = Path.Combine(
        Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "EqDual", "eqdual.log");

    public static void Info(string message) => Write("INFO", message);
    public static void Error(string message) => Write("ERROR", message);

    private static void Write(string level, string message)
    {
        try
        {
            lock (Gate)
            {
                Directory.CreateDirectory(Path.GetDirectoryName(FilePath)!);
                var info = new FileInfo(FilePath);
                if (info.Exists && info.Length > MaxBytes)
                    File.Move(FilePath, Path.ChangeExtension(FilePath, ".old.log"), overwrite: true);
                File.AppendAllText(FilePath, $"{DateTime.Now:yyyy-MM-dd HH:mm:ss} [{level}] {message}{Environment.NewLine}");
            }
        }
        catch (Exception)
        {
            // El registro nunca debe tumbar la app (archivo bloqueado, solo lectura, sin permisos...)
        }
    }
}
