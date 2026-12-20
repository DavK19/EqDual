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
}
