using System.Text;

namespace EqDual.Core.Util;

public static class AtomicFile
{
    private static readonly Encoding Utf8SinBom = new UTF8Encoding(false);

    /// <summary>
    /// Escribe a un archivo temporal en la misma carpeta y lo mueve encima del destino, para que
    /// quien lo lea (por ejemplo Equalizer APO) nunca vea un archivo a medio escribir.
    /// </summary>
    public static void WriteAllText(string path, string content)
    {
        Directory.CreateDirectory(Path.GetDirectoryName(path)!);
        var tmp = path + ".tmp";
        File.WriteAllText(tmp, content, Utf8SinBom);
        File.Move(tmp, path, overwrite: true);
    }

    /// <summary>Igual que <see cref="WriteAllText"/>, pero no toca el archivo si el contenido ya es el mismo.</summary>
    /// <returns><c>true</c> si se escribió.</returns>
    public static bool WriteIfChanged(string path, string content)
    {
        if (File.Exists(path) && File.ReadAllText(path) == content) return false;
        WriteAllText(path, content);
        return true;
    }
}
