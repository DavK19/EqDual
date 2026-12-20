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
}
