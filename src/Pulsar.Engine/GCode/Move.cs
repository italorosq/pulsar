namespace Pulsar.Engine.GCode;

public enum MoveKind
{
    /// <summary>G0.</summary>
    Rapid,

    /// <summary>G1.</summary>
    Feed,

    /// <summary>G2 (horário, visto de +Z).</summary>
    ArcCW,

    /// <summary>G3 (anti-horário).</summary>
    ArcCCW,

    /// <summary>G38.x: termina no contato, num ponto que só a máquina conhece.</summary>
    Probe,
}

/// <summary>
/// Um movimento do programa, em milímetros e coordenadas de trabalho. Imutável.
/// </summary>
/// <param name="LineIndex">Índice (base 0) da linha de origem na lista lida.</param>
/// <param name="Feed">Avanço em mm/min (0 nos rápidos).</param>
/// <param name="Center">Centro do arco (só G2/G3).</param>
public sealed record Move(MoveKind Kind, Point3 Start, Point3 End, double Feed, int LineIndex, Point3? Center = null)
{
    /// <summary>Início e fim conhecidos nos três eixos. Movimentos desconhecidos ficam fora da prévia e dos limites.</summary>
    public bool Known => Start.IsKnown && End.IsKnown;

    public bool IsArc => Kind is MoveKind.ArcCW or MoveKind.ArcCCW;

    public bool IsRapid => Kind == MoveKind.Rapid;

    /// <summary>Um avanço (não rápido) que desce abaixo do zero de trabalho: corta a placa.</summary>
    public bool Cuts => Kind is not (MoveKind.Rapid or MoveKind.Probe) && Known && Math.Min(Start.Z, End.Z) < -1e-9;

    /// <summary>Comprimento percorrido (o arco é medido sobre a hélice).</summary>
    public double Length
    {
        get
        {
            if (!Known) return 0;
            if (!IsArc || Center is not { } c) return Start.DistanceTo(End);

            double radius = Math.Sqrt(Sq(Start.X - c.X) + Sq(Start.Y - c.Y));
            double sweep = Math.Abs(Sweep());
            double planar = radius * sweep;
            return Math.Sqrt(planar * planar + Sq(End.Z - Start.Z));
        }
    }

    /// <summary>
    /// O ângulo varrido em radianos: positivo no anti-horário (G3), negativo no horário (G2). Início igual
    /// ao fim é uma volta inteira.
    /// </summary>
    public double Sweep()
    {
        if (Center is not { } c) return 0;
        double a0 = Math.Atan2(Start.Y - c.Y, Start.X - c.X);
        double a1 = Math.Atan2(End.Y - c.Y, End.X - c.X);
        double sweep = a1 - a0;

        if (Kind == MoveKind.ArcCCW)
        {
            if (sweep <= 1e-12) sweep += 2 * Math.PI;
        }
        else
        {
            if (sweep >= -1e-12) sweep -= 2 * Math.PI;
        }

        return sweep;
    }

    /// <summary>
    /// O movimento em retas de no máximo <paramref name="maxLength"/> mm. Uma reta volta inteira; um arco
    /// vira cordas com o mesmo avanço e a mesma linha de origem.
    /// </summary>
    public IEnumerable<Move> Split(double maxLength)
    {
        if (maxLength <= 0) throw new ArgumentOutOfRangeException(nameof(maxLength));
        if (!IsArc || !Known || Center is not { } c)
        {
            yield return this;
            yield break;
        }

        double radius = Math.Sqrt(Sq(Start.X - c.X) + Sq(Start.Y - c.Y));
        double sweep = Sweep();
        int pieces = Math.Max(1, (int)Math.Ceiling(Math.Abs(sweep) * radius / maxLength));
        double a0 = Math.Atan2(Start.Y - c.Y, Start.X - c.X);
        var from = Start;

        for (int i = 1; i <= pieces; i++)
        {
            double t = (double)i / pieces;
            Point3 to = i == pieces
                ? End
                : new Point3(
                    c.X + radius * Math.Cos(a0 + sweep * t),
                    c.Y + radius * Math.Sin(a0 + sweep * t),
                    Start.Z + (End.Z - Start.Z) * t);
            yield return new Move(MoveKind.Feed, from, to, Feed, LineIndex);
            from = to;
        }
    }

    private static double Sq(double v) => v * v;
}
