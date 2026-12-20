using EqDual.Core.ChatMix;

namespace EqDual.Core.Tests;

public class ChatMixCurveTests
{
    [Theory]
    [InlineData(0, 1.0f, 1.0f)]      // centro: ambos al 100 %
    [InlineData(30, 1.0f, 0.7f)]     // hacia el juego: solo baja el chat
    [InlineData(-30, 0.7f, 1.0f)]    // hacia el chat: solo baja el juego
    [InlineData(100, 1.0f, 0.0f)]    // extremo: el otro lado en silencio
    [InlineData(250, 1.0f, 0.0f)]    // fuera de rango: se limita a ±100
    [InlineData(-250, 0.0f, 1.0f)]
    public void Factores_de_volumen(int value, float game, float chat)
    {
        var f = ChatMixCurve.Factors(value);
        Assert.Equal(game, f.Game, 3);
        Assert.Equal(chat, f.Chat, 3);
    }

    [Theory]
    [InlineData(null, -1f, 1f, 0.8f, 0.5f, 0.8f, 0.4f)]   // app nueva: su volumen actual es la base
    [InlineData(1.0f, 0.5f, 0.5f, 0.5f, 0.5f, 1.0f, 0.5f)] // reabierta con el volumen atenuado que recordó Windows: no se atenúa otra vez
    [InlineData(1.0f, 0.5f, 0.5f, 0.4f, 0.4f, 0.8f, 0.32f)] // bajada en el mezclador con factor 0.5: se deshace ese factor, no el nuevo
    [InlineData(1.0f, 1.0f, 1.0f, 0.4f, 0.5f, 0.4f, 0.2f)] // bajada con EqDual cerrado (restaurada a factor 1): esa es la base
    [InlineData(1.0f, 0.0f, 0.0f, 0.3f, 0.0f, 1.0f, 0.0f)] // con factor 0 se conserva la base conocida
    [InlineData(1.0f, 0.5f, -1f, 0.45f, 0.5f, 1.0f, 0.5f)] // factor desconocido: se conserva la base conocida
    public void Nivel_base_sin_atenuacion_acumulada(float? knownBase, float lastSet, float lastFactor, float current,
        float factor, float expectedBase, float expectedTarget)
    {
        var (b, t) = ChatMixCurve.Resolve(knownBase, lastSet, lastFactor, current, factor);
        Assert.Equal(expectedBase, b, 3);
        Assert.Equal(expectedTarget, t, 3);
    }
}
