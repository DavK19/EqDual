namespace EqDual.Core.ChatMix;

/// <summary>
/// Curva del ChatMix, igual que el slider de SteelSeries GG: en el centro ambos lados al 100 %;
/// al mover hacia un lado, solo baja el contrario (de forma lineal hasta 0 en el extremo).
/// </summary>
public static class ChatMixCurve
{
    public const int Min = -100; // todo chat
    public const int Max = 100;  // todo juego

    public static int Clamp(int value) => Math.Clamp(value, Min, Max);

    /// <summary>Factores de volumen (0–1) para el lado juego y el lado chat.</summary>
    public static (float Game, float Chat) Factors(int value)
    {
        value = Clamp(value);
        return value >= 0
            ? (1f, 1f - value / 100f)
            : (1f + value / 100f, 1f);
    }

    /// <summary>
    /// Calcula el nivel base de una app (el del usuario, sin ChatMix) y el volumen que debe tener.
    /// </summary>
    /// <param name="knownBase">Nivel base conocido, o <c>null</c> si la app es nueva.</param>
    /// <param name="lastSet">Último volumen que puso EqDual (negativo si nunca).</param>
    /// <param name="current">Volumen actual de la sesión.</param>
    /// <param name="factor">Factor del ChatMix para su lado.</param>
    public static (float Base, float Target) Resolve(float? knownBase, float lastSet, float current, float factor)
    {
        float baseVolume;
        if (knownBase is not { } known)
            baseVolume = current; // app nueva: su volumen actual es el del usuario
        else if (lastSet >= 0 && Math.Abs(current - lastSet) > 0.01f)
            // No es el volumen que puso EqDual: el usuario lo cambió. Se deshace el factor actual
            // (con factor 0 no se puede saber su nivel y se mantiene el conocido)
            baseVolume = factor > 0.01f ? Math.Clamp(current / factor, 0f, 1f) : known;
        else
            // Es el que puso EqDual (o una sesión nueva que Windows abrió con ese volumen recordado)
            baseVolume = known;
        return (baseVolume, Math.Clamp(baseVolume * factor, 0f, 1f));
    }
}
