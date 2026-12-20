namespace EqDual.Core.Notices;

/// <summary>Qué aviso corresponde al abrir una app.</summary>
public enum PresetNoticeKind
{
    /// <summary>No se avisa.</summary>
    None,
    /// <summary>App con regla guardada: se avisa del preset aplicado.</summary>
    Configured,
    /// <summary>Posible juego nuevo, sin regla: se ofrece elegir preset.</summary>
    NewGame,
}

/// <summary>Aviso de preset listo para mostrar.</summary>
public sealed record PresetNotice(Foreground.ForegroundApp App, string Preset, PresetNoticeKind Kind);

/// <summary>
/// Decide si se avisa del preset al pasar una app a primer plano. Solo para juegos: nunca en apps de chat, música,
/// navegadores ni del sistema (aunque tengan regla). Con regla se avisa siempre; sin regla, solo si ocupa toda la
/// pantalla (en la práctica, un juego nuevo).
/// </summary>
public static class PresetNoticePolicy
{
    public static PresetNoticeKind Decide(
        string exe, bool hasRule, bool fullscreen, bool enabled, IEnumerable<string> muted, IEnumerable<string> notGames)
    {
        if (!enabled || Contains(muted, exe) || Contains(notGames, exe)) return PresetNoticeKind.None;
        if (hasRule) return PresetNoticeKind.Configured;
        return fullscreen ? PresetNoticeKind.NewGame : PresetNoticeKind.None;
    }

    private static bool Contains(IEnumerable<string> list, string exe) =>
        list.Contains(exe, StringComparer.OrdinalIgnoreCase);
}

/// <summary>
/// Recuerda a qué procesos ya se avisó: el aviso sale una vez por inicio de la app (nuevo PID), no en cada cambio de
/// foco ni al volver con Alt+Tab. Los procesos cerrados se olvidan de a poco.
/// </summary>
public sealed class PresetNoticeTracker(Func<uint, bool> isAlive)
{
    private readonly HashSet<(string Exe, uint Pid)> _notified = [];

    public bool WasNotified(string exe, uint pid) => _notified.Contains((exe.ToLowerInvariant(), pid));

    public void MarkNotified(string exe, uint pid)
    {
        if (_notified.Count >= 64) _notified.RemoveWhere(n => !isAlive(n.Pid));
        _notified.Add((exe.ToLowerInvariant(), pid));
    }
}
