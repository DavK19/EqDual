using EqDual.Core.Notices;

namespace EqDual.Core.Tests;

public class PresetNoticeTests
{
    private static readonly string[] NotGames = ["Discord.exe", "chrome.exe", "explorer.exe"];

    [Theory]
    [InlineData("con regla: siempre, aunque no sea pantalla completa", "cs2.exe", true, false, true, null, PresetNoticeKind.Configured)]
    [InlineData("juego nuevo en pantalla completa", "eldenring.exe", false, true, true, null, PresetNoticeKind.NewGame)]
    [InlineData("app nueva en ventana: no es un juego", "notepad.exe", false, false, true, null, PresetNoticeKind.None)]
    [InlineData("navegador en pantalla completa (video): no es un juego", "CHROME.exe", false, true, true, null, PresetNoticeKind.None)]
    [InlineData("chat con regla: tampoco", "Discord.exe", true, false, true, null, PresetNoticeKind.None)]
    [InlineData("silenciada, sin distinguir mayúsculas", "cs2.exe", true, true, true, "CS2.exe", PresetNoticeKind.None)]
    [InlineData("avisos desactivados", "cs2.exe", true, true, false, null, PresetNoticeKind.None)]
    public void Decide(string caso, string exe, bool hasRule, bool fullscreen, bool enabled, string? muted, PresetNoticeKind expected)
    {
        var kind = PresetNoticePolicy.Decide(exe, hasRule, fullscreen, enabled, muted is null ? [] : [muted], NotGames);
        Assert.True(expected == kind, caso);
    }
}
