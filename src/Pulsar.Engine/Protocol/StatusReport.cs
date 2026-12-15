namespace Pulsar.Engine.Protocol;

/// <summary>O estado que a GRBL informa no relatório <c>&lt;Estado|…&gt;</c>.</summary>
public enum GrblState
{
    Unknown,
    Idle,
    Run,
    Hold,
    Jog,
    Alarm,
    Door,
    Check,
    Home,
    Sleep,
}

/// <summary>Os pinos que a GRBL informa no campo <c>Pn:</c>.</summary>
[Flags]
public enum GrblPins
{
    None = 0,
    LimitX = 1 << 0,
    LimitY = 1 << 1,
    LimitZ = 1 << 2,
    Probe = 1 << 3,
    Door = 1 << 4,
    Hold = 1 << 5,
    SoftReset = 1 << 6,
    CycleStart = 1 << 7,
}

/// <summary>Overrides em porcentagem (avanço, rápido, spindle).</summary>
public readonly record struct Overrides(int Feed, int Rapid, int Spindle)
{
    public static readonly Overrides Default = new(100, 100, 100);
}

/// <summary>
/// Um relatório de status já lido. Campos que a GRBL não mandou nesta vez ficam nulos: WCO e Ov
/// chegam só de tempos em tempos, e o motor guarda o último valor.
/// </summary>
public sealed record StatusReport
{
    public GrblState State { get; init; }

    /// <summary>Subestado (Hold:0 = parada concluída, Hold:1 = desacelerando; Door:n).</summary>
    public int SubState { get; init; } = -1;

    public Point3? MPos { get; init; }

    public Point3? WPos { get; init; }

    public Point3? Wco { get; init; }

    public double? Feed { get; init; }

    public double? Spindle { get; init; }

    public Overrides? Overrides { get; init; }

    public GrblPins Pins { get; init; }

    /// <summary>Blocos livres no planejador (Bf), quando informado.</summary>
    public int? PlannerFree { get; init; }

    /// <summary>Bytes livres no buffer de recepção (Bf), quando informado.</summary>
    public int? RxFree { get; init; }

    /// <summary>Número de linha (Ln), quando informado.</summary>
    public int? LineNumber { get; init; }

    /// <summary>
    /// Lê <c>&lt;Idle|MPos:0.000,0.000,0.000|FS:0,0|Pn:P|WCO:…&gt;</c>. Campos desconhecidos são ignorados
    /// (versões novas da GRBL acrescentam campos); um campo conhecido mal formado recusa o relatório
    /// inteiro, para nunca publicar uma posição pela metade.
    /// </summary>
    public static bool TryParse(string line, out StatusReport report)
    {
        report = new StatusReport();
        if (line.Length < 3 || line[0] != '<' || line[^1] != '>') return false;

        string[] fields = line[1..^1].Split('|');
        if (fields.Length == 0 || fields[0].Length == 0) return false;

        var (state, sub) = ParseState(fields[0]);
        if (state == GrblState.Unknown) return false;

        var result = new StatusReport { State = state, SubState = sub };
        GrblPins pins = GrblPins.None;

        for (int i = 1; i < fields.Length; i++)
        {
            string field = fields[i];
            int colon = field.IndexOf(':');
            if (colon <= 0) continue;
            string name = field[..colon];
            ReadOnlySpan<char> value = field.AsSpan(colon + 1);

            switch (name)
            {
                case "MPos":
                    if (!Num.TryParseTriple(value, out var mpos)) return false;
                    result = result with { MPos = mpos };
                    break;
                case "WPos":
                    if (!Num.TryParseTriple(value, out var wpos)) return false;
                    result = result with { WPos = wpos };
                    break;
                case "WCO":
                    if (!Num.TryParseTriple(value, out var wco)) return false;
                    result = result with { Wco = wco };
                    break;
                case "FS":
                {
                    int comma = value.IndexOf(',');
                    if (comma < 0) return false;
                    if (!Num.TryParse(value[..comma], out double feed)) return false;
                    if (!Num.TryParse(value[(comma + 1)..], out double speed)) return false;
                    result = result with { Feed = feed, Spindle = speed };
                    break;
                }
                case "F":
                    if (!Num.TryParse(value, out double onlyFeed)) return false;
                    result = result with { Feed = onlyFeed };
                    break;
                case "Ov":
                {
                    var parts = value.ToString().Split(',');
                    if (parts.Length < 3
                        || !int.TryParse(parts[0], out int f)
                        || !int.TryParse(parts[1], out int r)
                        || !int.TryParse(parts[2], out int s))
                    {
                        return false;
                    }

                    result = result with { Overrides = new Overrides(f, r, s) };
                    break;
                }
                case "Bf":
                {
                    var parts = value.ToString().Split(',');
                    if (parts.Length < 2 || !int.TryParse(parts[0], out int blocks) || !int.TryParse(parts[1], out int bytes))
                    {
                        return false;
                    }

                    result = result with { PlannerFree = blocks, RxFree = bytes };
                    break;
                }
                case "Ln":
                    if (!int.TryParse(value, out int ln)) return false;
                    result = result with { LineNumber = ln };
                    break;
                case "Pn":
                    foreach (char c in value)
                    {
                        pins |= c switch
                        {
                            'X' => GrblPins.LimitX,
                            'Y' => GrblPins.LimitY,
                            'Z' => GrblPins.LimitZ,
                            'P' => GrblPins.Probe,
                            'D' => GrblPins.Door,
                            'H' => GrblPins.Hold,
                            'R' => GrblPins.SoftReset,
                            'S' => GrblPins.CycleStart,
                            _ => GrblPins.None,
                        };
                    }

                    break;
            }
        }

        if (result.MPos is null && result.WPos is null) return false;
        report = result with { Pins = pins };
        return true;
    }

    private static (GrblState State, int Sub) ParseState(string text)
    {
        int colon = text.IndexOf(':');
        string name = colon < 0 ? text : text[..colon];
        int sub = -1;
        if (colon >= 0 && !int.TryParse(text.AsSpan(colon + 1), out sub)) sub = -1;

        var state = name switch
        {
            "Idle" => GrblState.Idle,
            "Run" => GrblState.Run,
            "Hold" => GrblState.Hold,
            "Jog" => GrblState.Jog,
            "Alarm" => GrblState.Alarm,
            "Door" => GrblState.Door,
            "Check" => GrblState.Check,
            "Home" => GrblState.Home,
            "Sleep" => GrblState.Sleep,
            _ => GrblState.Unknown,
        };

        return (state, sub);
    }
}

/// <summary>O resultado de um ciclo G38: <c>[PRB:x,y,z:1]</c>, em coordenadas de máquina.</summary>
public readonly record struct ProbeReport(Point3 Position, bool Touched)
{
    public static bool TryParse(string line, out ProbeReport report)
    {
        report = default;
        if (!line.StartsWith("[PRB:", StringComparison.Ordinal) || !line.EndsWith(']')) return false;

        string body = line[5..^1];
        int colon = body.LastIndexOf(':');
        if (colon < 0) return false;

        if (!Num.TryParseTriple(body.AsSpan(0, colon), out var position)) return false;
        string flag = body[(colon + 1)..];
        if (flag is not ("0" or "1")) return false;

        report = new ProbeReport(position, flag == "1");
        return true;
    }
}
