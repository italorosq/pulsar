using System.Text;
using Pulsar.Engine.Protocol;

namespace Pulsar.Engine.GCode;

/// <summary>Uma linha que o parser recusou, com o motivo em português.</summary>
/// <param name="LineIndex">Índice (base 0) da linha na lista lida.</param>
public sealed record ParseProblem(int LineIndex, string Line, string Message)
{
    public override string ToString() => $"Linha {LineIndex + 1}: {Message} ({Line.Trim()})";
}

/// <summary>Uma parte do programa entre trocas de ferramenta (M6).</summary>
/// <param name="FirstLine">Primeira linha da fase.</param>
/// <param name="Tool">A ferramenta pedida (T) na troca que abriu a fase, quando houver.</param>
public sealed record ProgramPhase(int Index, int FirstLine, int? Tool)
{
    public string Name => Tool is int t ? $"T{t}" : $"Fase {Index + 1}";
}

/// <summary>Uma pausa G4.</summary>
public sealed record Dwell(int LineIndex, double Seconds);

/// <summary>
/// Um programa G-code lido com as regras da GRBL 1.1: modos modais, unidades, coordenadas absolutas e
/// relativas, arcos no plano XY (I/J ou R). Nada é descartado em silêncio: uma palavra que a GRBL não
/// aceitaria vira um <see cref="ParseProblem"/> com o motivo, e o programa deixa de ser válido.
/// </summary>
public sealed class GCodeProgram
{
    /// <summary>O cabeçalho de toda lista normalizada: absoluto, I/J relativos, milímetros, plano XY.</summary>
    public const string NormalizedHeader = "G90 G91.1 G21 G17";

    /// <summary>Velocidades de rápido assumidas quando a máquina não informou $110–$112 (mm/min).</summary>
    public static readonly Point3 DefaultRapids = new(3000, 3000, 1000);

    private readonly List<int> _movePhase;

    private GCodeProgram(Parser parser)
    {
        Source = parser.Source;
        Moves = parser.Moves;
        Problems = parser.Problems;
        Warnings = parser.Warnings;
        WarningsToConfirm = parser.Confirm;
        Tools = parser.Tools.Distinct().OrderBy(t => t).ToArray();
        Dwells = parser.Dwells;
        StatementCount = parser.Statements;
        Phases = parser.Phases;
        _movePhase = parser.MovePhase;
        Normalized = parser.Output;

        var known = Moves.Where(m => m.Known).ToList();
        if (known.Count == 0)
        {
            Min = Max = Point3.Zero;
        }
        else
        {
            (Min, Max) = Extent(known);
        }

        var cuts = known.Where(m => !m.IsRapid && m.Kind != MoveKind.Probe).ToList();
        CuttingBounds = cuts.Count > 0 ? Extent(cuts) : (Min, Max);
        EstimatedTime = JobTimeline.Of(this).Total;
    }

    /// <summary>Lê as linhas. Nunca lança por conteúdo: os problemas ficam em <see cref="Problems"/>.</summary>
    public static GCodeProgram Parse(IEnumerable<string> lines)
    {
        ArgumentNullException.ThrowIfNull(lines);
        var parser = new Parser(lines.ToList());
        parser.Run();
        return new GCodeProgram(parser);
    }

    public static GCodeProgram Load(string path)
    {
        var program = Parse(File.ReadAllLines(path));
        program.FileName = Path.GetFileName(path);
        program.FilePath = Path.GetFullPath(path);
        return program;
    }

    public string FileName { get; set; } = "";

    public string? FilePath { get; set; }

    /// <summary>As linhas como foram lidas.</summary>
    public IReadOnlyList<string> Source { get; }

    public IReadOnlyList<Move> Moves { get; }

    public IReadOnlyList<ParseProblem> Problems { get; }

    /// <summary>Sem nenhum problema: a GRBL aceitaria todas as linhas.</summary>
    public bool IsValid => Problems.Count == 0;

    /// <summary>Observações para a ficha do arquivo.</summary>
    public IReadOnlyList<string> Warnings { get; }

    /// <summary>Situações que o operador precisa confirmar antes do job (polegadas, G92, G28…).</summary>
    public IReadOnlyList<string> WarningsToConfirm { get; }

    /// <summary>As ferramentas (T) citadas, em ordem.</summary>
    public IReadOnlyList<int> Tools { get; }

    public IReadOnlyList<Dwell> Dwells { get; }

    /// <summary>Linhas com alguma palavra (fora comentários e vazias).</summary>
    public int StatementCount { get; }

    /// <summary>Menor ponto dos movimentos conhecidos (zero sem movimento).</summary>
    public Point3 Min { get; }

    public Point3 Max { get; }

    /// <summary>Limites só dos avanços (sem os rápidos); os limites gerais quando não há avanço.</summary>
    public (Point3 Min, Point3 Max) CuttingBounds { get; }

    public bool HasMotion => Moves.Any(m => m.Known);

    public IReadOnlyList<ProgramPhase> Phases { get; }

    /// <summary>A fase do movimento <paramref name="moveIndex"/>.</summary>
    public int PhaseOf(int moveIndex) =>
        moveIndex >= 0 && moveIndex < _movePhase.Count ? _movePhase[moveIndex] : 0;

    /// <summary>Tempo estimado com as velocidades de rápido padrão.</summary>
    public TimeSpan EstimatedTime { get; }

    /// <summary>
    /// O programa reescrito em milímetros e coordenadas absolutas, com o movimento explícito em cada
    /// linha, sem comentários e com <see cref="NormalizedHeader"/> no topo. É esta lista que vai à máquina.
    /// </summary>
    public IReadOnlyList<string> Normalized { get; }

    private static (Point3 Min, Point3 Max) Extent(IEnumerable<Move> moves)
    {
        double minX = double.MaxValue, minY = double.MaxValue, minZ = double.MaxValue;
        double maxX = double.MinValue, maxY = double.MinValue, maxZ = double.MinValue;

        foreach (var move in moves)
        {
            foreach (var piece in move.IsArc ? move.Split(0.5) : new[] { move })
            {
                foreach (var p in new[] { piece.Start, piece.End })
                {
                    minX = Math.Min(minX, p.X); minY = Math.Min(minY, p.Y); minZ = Math.Min(minZ, p.Z);
                    maxX = Math.Max(maxX, p.X); maxY = Math.Max(maxY, p.Y); maxZ = Math.Max(maxZ, p.Z);
                }
            }
        }

        return (new Point3(minX, minY, minZ), new Point3(maxX, maxY, maxZ));
    }

    // ===================================================================== parser

    private sealed class Parser
    {
        private const double Inch = 25.4;

        private bool _inches;
        private bool _absolute = true;
        private bool _arcAbsolute;
        private int? _motion;              // código ×10: 0, 10, 20, 30, 382…
        private double _feed;
        private Point3 _pos = Point3.Unknown;
        private int? _lastTool;
        private bool _phaseHasMoves;
        private bool _warnedInches;
        private bool _warnedOffsets;
        private bool _warnedStored;
        private readonly List<GWord> _words = new();

        public Parser(List<string> source) => Source = source;

        public List<string> Source { get; }

        public List<Move> Moves { get; } = new();

        public List<int> MovePhase { get; } = new();

        public List<ParseProblem> Problems { get; } = new();

        public List<string> Warnings { get; } = new();

        public List<string> Confirm { get; } = new();

        public List<int> Tools { get; } = new();

        public List<Dwell> Dwells { get; } = new();

        public List<ProgramPhase> Phases { get; } = new() { new ProgramPhase(0, 0, null) };

        public List<string> Output { get; } = new() { NormalizedHeader };

        public int Statements { get; private set; }

        private int _unknownMoves;

        public void Run()
        {
            for (int i = 0; i < Source.Count; i++) Line(i, Source[i] ?? string.Empty);

            if (_unknownMoves > 0)
            {
                Warnings.Add($"{_unknownMoves} movimento(s) antes de a posição ser conhecida nos três eixos ficam fora da prévia.");
            }
        }

        private void Problem(int index, string raw, string message) => Problems.Add(new ParseProblem(index, raw, message));

        private void Line(int index, string raw)
        {
            string code = GCodeLexer.StripComments(raw, out string? commentProblem);
            if (commentProblem is not null) { Problem(index, raw, commentProblem); return; }
            if (code.Length == 0 || code == "%") return;
            if (code[0] == '$') { Problem(index, raw, "comandos '$' não fazem parte de um programa"); return; }
            if (!GCodeLexer.TryTokenize(code, _words, out string? tokenProblem)) { Problem(index, raw, tokenProblem!); return; }

            Statements++;
            int problemsBefore = Problems.Count;

            // ---- classificação das palavras
            var gs = new List<(int Code, GWord Word)>();
            var ms = new List<int>();
            var v = new Dictionary<char, GWord>();
            var used = new HashSet<char> { 'N', 'F', 'S', 'T' };

            foreach (var w in _words)
            {
                switch (w.Letter)
                {
                    case 'G':
                        gs.Add(((int)Math.Round(w.Value * 10), w));
                        break;
                    case 'M':
                        if (w.IntValue is not int mc) { Problem(index, raw, $"{w} não é um código M inteiro"); break; }
                        ms.Add(mc);
                        break;
                    case 'N':
                        if (w.IntValue is null || w.Value < 0) Problem(index, raw, $"número de linha {w} inválido");
                        break;
                    case 'X' or 'Y' or 'Z' or 'I' or 'J' or 'K' or 'R' or 'F' or 'S' or 'T' or 'P' or 'L':
                        if (!v.TryAdd(w.Letter, w)) Problem(index, raw, $"a palavra {w.Letter} aparece duas vezes");
                        break;
                    default:
                        Problem(index, raw, $"a palavra {w} não é usada pela GRBL desta máquina (três eixos)");
                        break;
                }
            }

            // ---- códigos G por grupo modal
            int? motion = null, plane = null, distance = null, arcDistance = null, feedMode = null,
                units = null, wcs = null, nonModal = null, toolLength = null, other = null;
            bool g53 = false;

            foreach (var (c, w) in gs)
            {
                ref int? slot = ref other;
                switch (c)
                {
                    case 0 or 10 or 20 or 30 or 382 or 383 or 384 or 385 or 800: slot = ref motion; break;
                    case 170 or 180 or 190: slot = ref plane; break;
                    case 900 or 910: slot = ref distance; break;
                    case 901 or 911: slot = ref arcDistance; break;
                    case 930 or 940: slot = ref feedMode; break;
                    case 200 or 210: slot = ref units; break;
                    case 540 or 550 or 560 or 570 or 580 or 590: slot = ref wcs; break;
                    case 40 or 100 or 280 or 281 or 300 or 301 or 920 or 921: slot = ref nonModal; break;
                    case 431 or 490: slot = ref toolLength; break;
                    case 400 or 610: slot = ref other; break;
                    case 530:
                        if (g53) Problem(index, raw, "G53 repetido");
                        g53 = true;
                        continue;
                    default:
                        Problem(index, raw, $"{w} não é suportado pela GRBL");
                        continue;
                }

                if (slot is not null && c is not (400 or 610))
                {
                    Problem(index, raw, $"G{slot.Value / 10.0:0.#} e {w} são do mesmo grupo modal");
                    continue;
                }

                slot = c;
            }

            int stops = ms.Count(m => m is 0 or 1 or 2 or 30);
            int spindle = ms.Count(m => m is 3 or 4 or 5);
            foreach (int m in ms.Where(m => m is not (0 or 1 or 2 or 30 or 3 or 4 or 5 or 6 or 7 or 8 or 9)))
            {
                Problem(index, raw, $"M{m} não é suportado pela GRBL");
            }

            if (stops > 1) Problem(index, raw, "duas paradas de programa (M0/M1/M2/M30) na mesma linha");
            if (spindle > 1) Problem(index, raw, "dois comandos de spindle na mesma linha");
            if (ms.Count(m => m == 6) > 1) Problem(index, raw, "M6 repetido");

            // ---- modais na ordem da GRBL
            if (feedMode == 930) Problem(index, raw, "avanço por inverso do tempo (G93) não é suportado");

            if (units is int u)
            {
                _inches = u == 200;
                if (_inches && !_warnedInches)
                {
                    _warnedInches = true;
                    Confirm.Add("O programa usa polegadas (G20); o Pulsar converteu para milímetros.");
                }
            }

            double scale = _inches ? Inch : 1;

            if (v.TryGetValue('F', out var fw))
            {
                if (fw.Value < 0) Problem(index, raw, "avanço negativo");
                _feed = fw.Value * scale;
            }

            if (v.TryGetValue('T', out var tw))
            {
                if (tw.IntValue is not int tool || tool < 0) Problem(index, raw, $"{tw} não é um número de ferramenta");
                else
                {
                    Tools.Add(tool);
                    _lastTool = tool;
                }
            }

            if (ms.Contains(6))
            {
                if (_phaseHasMoves)
                {
                    Phases.Add(new ProgramPhase(Phases.Count, index, _lastTool));
                    _phaseHasMoves = false;
                }
                else
                {
                    Phases[^1] = Phases[^1] with { Tool = _lastTool ?? Phases[^1].Tool };
                }
            }

            if (plane is 180 or 190) Problem(index, raw, "planos G18/G19 não são suportados: só arcos no plano XY (G17)");
            if (distance is int d) _absolute = d == 900;
            if (arcDistance is int ad) _arcAbsolute = ad == 901;
            if (motion is int mo) _motion = mo == 800 ? null : mo;

            var emitted = new List<string>();
            if (wcs is int ws) emitted.Add($"G{ws / 10}");
            if (toolLength is int tl) emitted.Add(tl == 431 ? "G43.1" : "G49");
            if (other is int ot) emitted.Add(ot == 400 ? "G40" : "G61");

            bool hasAxes = v.ContainsKey('X') || v.ContainsKey('Y') || v.ContainsKey('Z');
            bool axesConsumed = false;

            // ---- não modais
            switch (nonModal)
            {
                case 40:
                    if (v.TryGetValue('P', out var pw) && pw.Value >= 0)
                    {
                        used.Add('P');
                        Dwells.Add(new Dwell(index, pw.Value));
                        emitted.Add("G4");
                        emitted.Add("P" + Num.F4(pw.Value));
                    }
                    else
                    {
                        Problem(index, raw, "G4 sem P (segundos) ou com P negativo");
                    }

                    break;
                case 100:
                    axesConsumed = true;
                    used.Add('L');
                    used.Add('P');
                    if (!v.TryGetValue('L', out var lw) || lw.IntValue is not (2 or 20))
                    {
                        Problem(index, raw, "G10 precisa de L2 ou L20");
                        break;
                    }

                    if (!v.TryGetValue('P', out var gp) || gp.IntValue is not (>= 0 and <= 6))
                    {
                        Problem(index, raw, "G10 precisa de P0 a P6");
                        break;
                    }

                    WarnOffsets();
                    emitted.Add("G10");
                    emitted.Add("L" + lw.IntValue);
                    emitted.Add("P" + gp.IntValue);
                    _pos = ApplyNamed(_pos, v, scale, lw.IntValue == 20, out var g10Words);
                    emitted.AddRange(g10Words);
                    break;
                case 280 or 300:
                    axesConsumed = true;
                    if (!_warnedStored)
                    {
                        _warnedStored = true;
                        Confirm.Add("O programa usa G28/G30: a máquina vai a uma posição guardada nela, fora do controle do arquivo.");
                    }

                    emitted.Add(nonModal == 280 ? "G28" : "G30");
                    emitted.AddRange(AxisWords(v, scale));
                    _pos = Point3.Unknown;
                    break;
                case 281 or 301:
                    emitted.Add(nonModal == 281 ? "G28.1" : "G30.1");
                    break;
                case 920:
                    axesConsumed = true;
                    if (!hasAxes) { Problem(index, raw, "G92 sem eixo"); break; }
                    WarnOffsets();
                    emitted.Add("G92");
                    _pos = ApplyNamed(_pos, v, scale, setKnown: true, out var g92Words);
                    emitted.AddRange(g92Words);
                    break;
                case 921:
                    WarnOffsets();
                    emitted.Add("G92.1");
                    _pos = Point3.Unknown;
                    break;
            }

            // ---- movimento
            if (g53 && (motion ?? _motion) is not (0 or 10))
            {
                Problem(index, raw, "G53 só é permitido com G0 ou G1");
            }

            bool wantsMotion = !axesConsumed && (hasAxes || motion is 20 or 30 or 382 or 383 or 384 or 385);
            if (wantsMotion)
            {
                if (_motion is not int mode)
                {
                    Problem(index, raw, "palavras de eixo sem G0/G1/G2/G3 definido antes no programa");
                }
                else
                {
                    Motion(index, raw, mode, v, scale, g53, used, emitted);
                }
            }
            else if (motion is int explicitMotion && !axesConsumed)
            {
                // Só troca o modo (ex.: "G1 F200").
                emitted.Add(MotionWord(explicitMotion));
            }

            if (v.TryGetValue('F', out var feedWord)) emitted.Add("F" + Num.F(feedWord.Value * scale));
            if (v.TryGetValue('S', out var sw)) emitted.Add("S" + Num.F(sw.Value));
            if (v.TryGetValue('T', out var toolWord) && toolWord.IntValue is int t2) emitted.Add("T" + t2);
            foreach (int m in ms) emitted.Add("M" + m);

            foreach (char letter in v.Keys)
            {
                if (!used.Contains(letter) && !(letter is 'X' or 'Y' or 'Z' && (axesConsumed || wantsMotion)))
                {
                    Problem(index, raw, $"a palavra {v[letter]} não é usada por nenhum comando da linha");
                }
            }

            if (Problems.Count > problemsBefore)
            {
                Output.Add(code); // o programa já é inválido; a linha fica como estava para a mensagem
                return;
            }

            if (emitted.Count > 0) Output.Add(string.Join(' ', emitted));
        }

        private void Motion(int index, string raw, int mode, Dictionary<char, GWord> v, double scale, bool g53,
            HashSet<char> used, List<string> emitted)
        {
            var start = _pos;
            var target = start;
            var axisText = new StringBuilder();

            foreach (char axis in "XYZ")
            {
                if (!v.TryGetValue(axis, out var w)) continue;
                double value = w.Value * scale;
                double next;

                if (g53) next = double.NaN; // coordenadas de máquina: o zero de trabalho não é conhecido aqui
                else if (_absolute) next = value;
                else
                {
                    double from = Get(start, axis);
                    if (!double.IsFinite(from))
                    {
                        Problem(index, raw, $"movimento relativo (G91) em {axis} com a posição desconhecida");
                        return;
                    }

                    next = from + value;
                }

                target = Set(target, axis, next);
                if (axisText.Length > 0) axisText.Append(' ');
                axisText.Append(axis).Append(Num.F(g53 ? value : next));
            }

            bool feedNeeded = mode is not 0;
            if (feedNeeded && _feed <= 0)
            {
                Problem(index, raw, "avanço (F) não definido antes do movimento");
                return;
            }

            if (g53) emitted.Add("G53");
            emitted.Add(MotionWord(mode));
            if (axisText.Length > 0) emitted.Add(axisText.ToString());

            switch (mode)
            {
                case 0 or 10:
                    Add(new Move(mode == 0 ? MoveKind.Rapid : MoveKind.Feed, start, target, mode == 0 ? 0 : _feed, index));
                    break;

                case 20 or 30:
                {
                    used.Add('I'); used.Add('J'); used.Add('R'); used.Add('K');
                    if (v.ContainsKey('K')) { Problem(index, raw, "K não se aplica a arcos no plano XY"); return; }
                    if (!v.ContainsKey('X') && !v.ContainsKey('Y')) { Problem(index, raw, "arco sem X nem Y"); return; }

                    Point3? center = null;
                    if (v.TryGetValue('R', out var rw))
                    {
                        if (v.ContainsKey('I') || v.ContainsKey('J')) { Problem(index, raw, "arco com R e I/J ao mesmo tempo"); return; }
                        if (start.IsKnown && target.IsKnown)
                        {
                            center = CenterFromRadius(index, raw, start, target, rw.Value * scale, mode == 20);
                            if (center is null) return;
                        }
                    }
                    else if (v.ContainsKey('I') || v.ContainsKey('J'))
                    {
                        double i = v.TryGetValue('I', out var iw) ? iw.Value * scale : 0;
                        double j = v.TryGetValue('J', out var jw) ? jw.Value * scale : 0;
                        if (_arcAbsolute) center = new Point3(i, j, start.Z);
                        else if (start.IsKnown) center = new Point3(start.X + i, start.Y + j, start.Z);

                        if (center is { } c && start.IsKnown && target.IsKnown)
                        {
                            double r0 = Math.Sqrt(Sq(start.X - c.X) + Sq(start.Y - c.Y));
                            double r1 = Math.Sqrt(Sq(target.X - c.X) + Sq(target.Y - c.Y));
                            if (r0 < 1e-9) { Problem(index, raw, "arco com raio zero"); return; }
                            if (Math.Abs(r0 - r1) > 0.005 && Math.Abs(r0 - r1) > 0.001 * r0)
                            {
                                Problem(index, raw, $"o fim do arco está fora do raio ({Num.F(r0)} × {Num.F(r1)} mm)");
                                return;
                            }
                        }
                    }
                    else
                    {
                        Problem(index, raw, "arco sem I/J nem R");
                        return;
                    }

                    if (center is { } cc && start.IsKnown)
                    {
                        emitted.Add($"I{Num.F(cc.X - start.X)} J{Num.F(cc.Y - start.Y)}");
                    }
                    else if (v.TryGetValue('R', out var rOnly))
                    {
                        emitted.Add("R" + Num.F(rOnly.Value * scale));
                    }
                    else
                    {
                        Problem(index, raw, "arco com centro desconhecido (posição inicial desconhecida)");
                        return;
                    }

                    Add(new Move(mode == 20 ? MoveKind.ArcCW : MoveKind.ArcCCW, start, target, _feed, index, center));
                    break;
                }

                default: // G38.x
                    if (axisText.Length == 0) { Problem(index, raw, "G38 sem eixo"); return; }
                    Add(new Move(MoveKind.Probe, start, target, _feed, index));
                    foreach (char axis in "XYZ")
                    {
                        if (v.ContainsKey(axis)) target = Set(target, axis, double.NaN); // para no contato
                    }

                    break;
            }

            _pos = target;
        }

        private Point3? CenterFromRadius(int index, string raw, Point3 s, Point3 e, double r, bool clockwise)
        {
            double dx = e.X - s.X, dy = e.Y - s.Y;
            double d = Math.Sqrt(dx * dx + dy * dy);
            if (d < 1e-9) { Problem(index, raw, "arco por R com início igual ao fim"); return null; }

            double half = d / 2;
            double radius = Math.Abs(r);
            double h2 = radius * radius - half * half;
            if (h2 < 0)
            {
                if (h2 < -1e-6 * radius * radius - 1e-6)
                {
                    Problem(index, raw, $"raio {Num.F(radius)} pequeno demais para a distância {Num.F(d)}");
                    return null;
                }

                h2 = 0;
            }

            double h = Math.Sqrt(h2);

            // Normal à esquerda da corda. O arco curto horário tem o centro à direita; R negativo pede o
            // arco longo, com o centro do outro lado.
            double nx = -dy / d, ny = dx / d;
            double side = clockwise ? -1 : 1;
            if (r < 0) side = -side;
            return new Point3(s.X + dx / 2 + nx * h * side, s.Y + dy / 2 + ny * h * side, s.Z);
        }

        private void Add(Move move)
        {
            Moves.Add(move);
            MovePhase.Add(Phases.Count - 1);
            if (move.Known) _phaseHasMoves = true;
            else _unknownMoves++;
        }

        private void WarnOffsets()
        {
            if (_warnedOffsets) return;
            _warnedOffsets = true;
            Confirm.Add("O programa muda o zero de trabalho (G10/G92) durante a execução.");
        }

        private static Point3 ApplyNamed(Point3 pos, Dictionary<char, GWord> v, double scale, bool setKnown, out List<string> words)
        {
            words = AxisWords(v, scale);
            foreach (char axis in "XYZ")
            {
                if (v.TryGetValue(axis, out var w)) pos = Set(pos, axis, setKnown ? w.Value * scale : double.NaN);
            }

            return pos;
        }

        private static List<string> AxisWords(Dictionary<char, GWord> v, double scale)
        {
            var words = new List<string>();
            foreach (char axis in "XYZ")
            {
                if (v.TryGetValue(axis, out var w)) words.Add(axis + Num.F(w.Value * scale));
            }

            return words;
        }

        private static string MotionWord(int code) => code switch
        {
            0 => "G0",
            10 => "G1",
            20 => "G2",
            30 => "G3",
            800 => "G80",
            _ => "G" + Num.F(code / 10.0),
        };

        private static double Get(Point3 p, char axis) => axis switch { 'X' => p.X, 'Y' => p.Y, _ => p.Z };

        private static Point3 Set(Point3 p, char axis, double value) => axis switch
        {
            'X' => p with { X = value },
            'Y' => p with { Y = value },
            _ => p with { Z = value },
        };

        private static double Sq(double x) => x * x;
    }
}
