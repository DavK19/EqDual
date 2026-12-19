using EqDual.Core.Presets;

namespace EqDual.Core.Tests;

public class ProfileResolverTests
{
    private static readonly Dictionary<string, string> Rules = new(StringComparer.OrdinalIgnoreCase)
    {
        ["cs2.exe"] = "Pasos",
        ["chrome.exe"] = "Voces",
    };

    [Theory]
    [InlineData("app con regla", "cs2.exe", "Música", false, "Pasos")]
    [InlineData("la regla no distingue mayúsculas", "CS2.EXE", "Música", false, "Pasos")]
    [InlineData("app sin regla: preset por defecto", "notepad.exe", "Pasos", false, "Plano")]
    [InlineData("app sin regla con 'mantener el último'", "notepad.exe", "Pasos", true, "Pasos")]
    [InlineData("no se pudo leer la app: se mantiene el actual", null, "Pasos", false, "Pasos")]
    public void Resolve(string caso, string? exe, string previous, bool keepLast, string expected)
    {
        var preset = ProfileResolver.Resolve(exe, Rules, "Plano", previous, keepLast);
        Assert.True(expected == preset, $"{caso}: se obtuvo {preset}");
    }
}
