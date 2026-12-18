namespace Pulsar.Engine.Protocol;

/// <summary>
/// Os comandos de tempo real da GRBL 1.1: um byte só, fora do buffer de linhas, atendido na hora.
/// </summary>
public static class Realtime
{
    public const byte StatusQuery = (byte)'?';
    public const byte FeedHold = (byte)'!';
    public const byte CycleStart = (byte)'~';
    public const byte SoftReset = 0x18;
    public const byte SafetyDoor = 0x84;
    public const byte JogCancel = 0x85;

    public const byte FeedOverrideReset = 0x90;
    public const byte FeedOverridePlus10 = 0x91;
    public const byte FeedOverrideMinus10 = 0x92;
    public const byte FeedOverridePlus1 = 0x93;
    public const byte FeedOverrideMinus1 = 0x94;

    public const byte RapidOverride100 = 0x95;
    public const byte RapidOverride50 = 0x96;
    public const byte RapidOverride25 = 0x97;

    public const byte SpindleOverrideReset = 0x99;

    /// <summary>
    /// Caracteres que a GRBL trata como tempo real mesmo dentro de uma linha: uma linha que os contém
    /// dispararia o comando no meio do envio.
    /// </summary>
    public static bool IsRealtimeChar(char c) => c is '?' or '!' or '~' || c >= (char)0x80 || c == (char)SoftReset;
}
