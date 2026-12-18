namespace Pulsar.Engine.GCode;

/// <summary>Onde o job está: a linha em execução e quanto dela (0–1) já passou.</summary>
public readonly record struct JobPosition(int Line, double Fraction);

/// <summary>
/// A linha do tempo de uma lista de G-code: quanto cada linha demora (avanço, rápido e pausas) e onde,
/// no caminho, fica uma posição da máquina. Serve ao progresso e ao tempo restante durante o job.
/// </summary>
/// <remarks>
/// Os tempos ignoram a aceleração: avanço = comprimento ÷ F; rápido = o eixo mais lento entre
/// |Δ| ÷ velocidade máxima do eixo ($110–$112). É uma estimativa, não uma simulação do planejador.
/// </remarks>
public sealed class JobTimeline
{
    /// <summary>Distância abaixo da qual a posição é considerada sobre o segmento.</summary>
    private const double OnPathMm = 0.02;

    /// <summary>Quantos segmentos à frente a busca olha, para custar pouco a cada status.</summary>
    private const int SearchWindow = 4000;

    private readonly double[] _feed;    // minutos de avanço por linha
    private readonly double[] _rapid;   // minutos de rápido por linha
    private readonly double[] _dwell;   // minutos de pausa por linha
    private readonly double[] _before;  // minutos (a 100%) antes da linha i; tamanho n + 1
    private readonly double[] _feedBefore;
    private readonly double[] _rapidBefore;
    private readonly double[] _dwellBefore;
    private readonly List<Segment> _segments = new();
    private readonly int[] _firstSegment;

    private JobTimeline(int lineCount, IReadOnlyList<Move> moves, IReadOnlyList<Dwell> dwells, Point3 rapids)
    {
        LineCount = lineCount;
        _feed = new double[lineCount];
        _rapid = new double[lineCount];
        _dwell = new double[lineCount];
        _firstSegment = Enumerable.Repeat(-1, lineCount).ToArray();

        foreach (var dwell in dwells)
        {
            if (dwell.LineIndex < lineCount) _dwell[dwell.LineIndex] += dwell.Seconds / 60.0;
        }

        // Primeiro os tempos de cada linha; depois os segmentos, com a fração dentro da linha.
        var perLine = new List<(Move Piece, double Minutes, bool Rapid)>[lineCount];
        foreach (var move in moves)
        {
            if (!move.Known || move.LineIndex >= lineCount) continue;
            foreach (var piece in move.IsArc ? move.Split(0.5) : new[] { move })
            {
                bool rapid = move.IsRapid || move.Feed <= 0;
                double minutes = rapid ? RapidMinutes(piece, rapids) : piece.Length / move.Feed;
                (perLine[move.LineIndex] ??= new()).Add((piece, minutes, rapid));
                if (rapid) _rapid[move.LineIndex] += minutes;
                else _feed[move.LineIndex] += minutes;
            }
        }

        _before = new double[lineCount + 1];
        _feedBefore = new double[lineCount + 1];
        _rapidBefore = new double[lineCount + 1];
        _dwellBefore = new double[lineCount + 1];
        for (int i = 0; i < lineCount; i++)
        {
            _feedBefore[i + 1] = _feedBefore[i] + _feed[i];
            _rapidBefore[i + 1] = _rapidBefore[i] + _rapid[i];
            _dwellBefore[i + 1] = _dwellBefore[i] + _dwell[i];
            _before[i + 1] = _feedBefore[i + 1] + _rapidBefore[i + 1] + _dwellBefore[i + 1];
        }

        for (int i = 0; i < lineCount; i++)
        {
            if (perLine[i] is not { } pieces) continue;
            double lineMinutes = Math.Max(1e-12, _feed[i] + _rapid[i]);
            double at = 0;
            _firstSegment[i] = _segments.Count;
            foreach (var (piece, minutes, _) in pieces)
            {
                double from = at / lineMinutes;
                at += minutes;
                _segments.Add(new Segment(i, piece.Start, piece.End, from, Math.Min(1, at / lineMinutes)));
            }
        }

        Total = TimeSpan.FromMinutes(_before[lineCount]);
    }

    /// <summary>A linha do tempo das linhas que vão à máquina.</summary>
    /// <param name="maxRates">Velocidades máximas $110–$112; nulas ou desconhecidas usam o padrão.</param>
    public static JobTimeline Of(IReadOnlyList<string> lines, Point3? maxRates = null) =>
        Of(GCodeProgram.Parse(lines), maxRates);

    public static JobTimeline Of(GCodeProgram program, Point3? maxRates = null)
    {
        var rapids = maxRates is { IsKnown: true } r && r.X > 0 && r.Y > 0 && r.Z > 0 ? r : GCodeProgram.DefaultRapids;
        return new JobTimeline(program.Source.Count, program.Moves, program.Dwells, rapids);
    }

    public int LineCount { get; }

    /// <summary>Tempo total a 100% de override.</summary>
    public TimeSpan Total { get; }

    /// <summary>
    /// A posição no caminho mais próxima de <paramref name="work"/>, procurando a partir de
    /// <paramref name="previous"/> (nunca volta) e só até as linhas já enviadas.
    /// </summary>
    /// <param name="linesSent">Linhas já enviadas à máquina; a execução não pode estar além delas.</param>
    public JobPosition Locate(Point3 work, JobPosition previous, int linesSent)
    {
        if (!work.IsKnown || _segments.Count == 0) return previous;

        int limitLine = linesSent > 0 ? Math.Min(linesSent, LineCount) : LineCount;
        int from = FirstSegmentAtOrAfter(Math.Max(0, previous.Line));
        if (from < 0) return previous;

        int bestSeg = -1;
        double bestDistance = double.MaxValue, bestT = 0;
        int end = Math.Min(_segments.Count, from + SearchWindow);

        for (int s = from; s < end; s++)
        {
            var seg = _segments[s];
            if (seg.Line >= limitLine) break;

            double t = Project(work, seg.Start, seg.End);
            double distance = work.DistanceTo(seg.Start.Lerp(seg.End, t));
            if (seg.Line == previous.Line
                && seg.FromFraction + t * (seg.ToFraction - seg.FromFraction) < previous.Fraction - 1e-9)
            {
                continue; // atrás da posição anterior
            }

            if (distance < bestDistance - 1e-9)
            {
                bestDistance = distance;
                bestSeg = s;
                bestT = t;
            }

            if (distance <= OnPathMm) break; // o primeiro segmento sob a ferramenta é o certo
        }

        if (bestSeg < 0) return previous;

        // Nada perto do caminho à frente: avançar seria um palpite. Fica onde estava, a não ser que o
        // ponto achado esteja mais perto da máquina do que a posição anterior.
        if (bestDistance > OnPathMm && PointAt(previous) is { } before && work.DistanceTo(before) <= bestDistance)
        {
            return previous;
        }

        var best = _segments[bestSeg];
        var found = new JobPosition(best.Line, best.FromFraction + bestT * (best.ToFraction - best.FromFraction));
        return found.Line < previous.Line || (found.Line == previous.Line && found.Fraction < previous.Fraction)
            ? previous
            : found;
    }

    /// <summary>Fração do tempo total já passada (0–1).</summary>
    public double FractionDone(JobPosition at)
    {
        double total = _before[LineCount];
        if (total <= 0) return 0;
        return Math.Clamp(MinutesBefore(at) / total, 0, 1);
    }

    /// <summary>Tempo restante com os overrides de avanço e de rápido em %.</summary>
    public TimeSpan TimeLeft(JobPosition at, int feedOverridePercent = 100, int rapidOverridePercent = 100)
    {
        int line = Math.Clamp(at.Line, 0, LineCount);
        double fraction = line < LineCount ? Math.Clamp(at.Fraction, 0, 1) : 0;

        double feedDone = _feedBefore[line] + (line < LineCount ? _feed[line] * fraction : 0);
        double rapidDone = _rapidBefore[line] + (line < LineCount ? _rapid[line] * fraction : 0);
        double dwellDone = _dwellBefore[line] + (line < LineCount ? _dwell[line] * fraction : 0);

        double feedLeft = Math.Max(0, _feedBefore[LineCount] - feedDone);
        double rapidLeft = Math.Max(0, _rapidBefore[LineCount] - rapidDone);
        double dwellLeft = Math.Max(0, _dwellBefore[LineCount] - dwellDone);

        double minutes = feedLeft / (Math.Max(1, feedOverridePercent) / 100.0)
                         + rapidLeft / (Math.Max(1, rapidOverridePercent) / 100.0)
                         + dwellLeft;
        return TimeSpan.FromMinutes(minutes);
    }

    private double MinutesBefore(JobPosition at)
    {
        int line = Math.Clamp(at.Line, 0, LineCount);
        if (line >= LineCount) return _before[LineCount];
        double lineMinutes = _feed[line] + _rapid[line] + _dwell[line];
        return _before[line] + lineMinutes * Math.Clamp(at.Fraction, 0, 1);
    }

    /// <summary>O ponto do caminho na posição, ou nulo se a linha não tem movimento conhecido.</summary>
    private Point3? PointAt(JobPosition at)
    {
        if (at.Line < 0 || at.Line >= LineCount || _firstSegment[at.Line] < 0) return null;
        for (int s = _firstSegment[at.Line]; s < _segments.Count && _segments[s].Line == at.Line; s++)
        {
            var seg = _segments[s];
            if (at.Fraction <= seg.ToFraction + 1e-12)
            {
                double span = seg.ToFraction - seg.FromFraction;
                double t = span <= 0 ? 1 : Math.Clamp((at.Fraction - seg.FromFraction) / span, 0, 1);
                return seg.Start.Lerp(seg.End, t);
            }
        }

        return _segments[_firstSegment[at.Line]].End;
    }

    private int FirstSegmentAtOrAfter(int line)
    {
        for (int i = line; i < LineCount; i++)
        {
            if (_firstSegment[i] >= 0) return _firstSegment[i];
        }

        return -1;
    }

    private static double RapidMinutes(Move piece, Point3 rapids)
    {
        var d = piece.End - piece.Start;
        return Math.Max(Math.Abs(d.X) / rapids.X, Math.Max(Math.Abs(d.Y) / rapids.Y, Math.Abs(d.Z) / rapids.Z));
    }

    private static double Project(Point3 p, Point3 a, Point3 b)
    {
        var ab = b - a;
        double len2 = ab.X * ab.X + ab.Y * ab.Y + ab.Z * ab.Z;
        if (len2 < 1e-18) return 0;
        var ap = p - a;
        return Math.Clamp((ap.X * ab.X + ap.Y * ab.Y + ap.Z * ab.Z) / len2, 0, 1);
    }

    private readonly record struct Segment(int Line, Point3 Start, Point3 End, double FromFraction, double ToFraction);
}
