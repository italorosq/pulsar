using System.Text;
using System.Text.RegularExpressions;

namespace Pulsar.Core.GCode;

/// <summary>
/// The lines to send, the repairs made to them, and the lines that had to be dropped.
/// </summary>
/// <param name="Lines">The lines to hand to the parser, in order.</param>
/// <param name="Fixes">One description per repair, in pt-BR, for the operator log.</param>
/// <param name="Blocks">One description per dropped line, in pt-BR. A non-empty list means the
/// file, as written, must not run; the caller shows these instead of sending the job.</param>
public sealed record SanitizeResult(
    IReadOnlyList<string> Lines,
    IReadOnlyList<string> Fixes,
    IReadOnlyList<string> Blocks)
{
    public bool HasBlocks => Blocks.Count > 0;
}

/// <summary>
/// Repairs, before the parser sees them, the G-code lines it would refuse but that have one safe
/// reading (bare decimal points, <c>G4</c> without <c>P</c>, a tool number in a comment, an open
/// parenthesis…; the P-defects in <c>artifacts/audit/04-parser-heightmap.md</c>), and turns a feed move written above the surface
/// into a rapid so the height map can never drag it below the board (H1), lifting a rapid that
/// would cross the board at a negative Z (H2).
/// </summary>
/// <remarks>
/// <para>
/// The input is the normalised list a <c>GCodeProgram</c> emits (<see cref="Apply"/> expects
/// millimetres and absolute coordinates, as <c>GCodeProgram.Normalized</c> always is: its header
/// is <c>G90 G91.1 G21 G17</c>). The output is safe to hand to <c>GCodeProgram.Parse</c> and then
/// to the machine.
/// </para>
/// <para>
/// Dropping a line that changes the frame of reference cannot be made safe on its own: a
/// <c>G91</c> that disappears leaves the moves after it reading as absolute. That is why every
/// dropped line goes to <see cref="SanitizeResult.Blocks"/> and why callers must refuse the file
/// when that list is not empty - the drop keeps the parser from crashing, the block keeps the job
/// from running.
/// </para>
/// </remarks>
public static class GCodeSanitizer
{
    /// <summary>A tool number inside a comment, which the parser reads as a real tool change (P13).</summary>
    private static readonly Regex ToolNumberInComment = new(@"[Tt]\d+", RegexOptions.Compiled);

    /// <summary>A parenthesized comment or a semicolon comment, for rewriting only the comment text.</summary>
    private static readonly Regex CommentSpan = new(@"\([^)]*\)|;[^\r\n]*", RegexOptions.Compiled);

    /// <summary>An explicit plus sign after a word letter, which the parser does not accept (P2).</summary>
    private static readonly Regex PlusSign = new(@"(?<=[A-Za-z])\s*\+", RegexOptions.Compiled);

    /// <summary>A number with no digit before the dot, which the parser does not accept (P1).</summary>
    private static readonly Regex BareDot = new(@"(?<=[A-Za-z])\s*(?<sign>-?)\.(?=\d)", RegexOptions.Compiled);

    /// <summary>
    /// Codes the parser cannot model and the machine cannot run. Leading zeros are legal G-code
    /// (<c>G05</c> is <c>G5</c>). <c>G91.1</c> (incremental arc centres) is deliberately not here:
    /// it is in every normalised header. The frame-of-reference codes
    /// (<c>G53</c>, <c>G10</c>, <c>G43.1</c>, <c>G38.x</c>) are blocked as S1/S2 in
    /// <c>artifacts/audit/07-safety-security.md</c>: a file may not rewrite the validated zero,
    /// bypass it with machine coordinates, shift every cut through the tool length, or command
    /// the probe mid-job.
    /// </summary>
    private static readonly Regex BlockedCode = new(
        @"(?<![A-Za-z0-9.])G\s*0*(?:5(?:\.1)?|64|18|19|91|53|10|43\.1|38(?:\.[1-5])?)(?![\d.])|(?<![A-Za-z0-9.])M\s*0*(?:98|99)(?![\d.])",
        RegexOptions.Compiled | RegexOptions.IgnoreCase);

    /// <summary>
    /// Spindle words. The spindle of this machine is switched by hand and Pulsar never drives it,
    /// so <c>M3</c>/<c>M4</c>/<c>M5</c> and every <c>S</c> word are taken out of the stream.
    /// </summary>
    private static readonly Regex SpindleWord = new(
        @"(?<![A-Za-z])(?:M\s*0*[345](?![\d.])|S\s*[-+]?(?:\d+\.?\d*|\.\d+))",
        RegexOptions.Compiled | RegexOptions.IgnoreCase);

    /// <summary>The zero padding of a code, so G05 is reported as G5.</summary>
    private static readonly Regex ZeroPadding = new(@"(?<=[GM])0+", RegexOptions.Compiled);

    /// <summary>
    /// Applies every safety rule to <paramref name="lines"/> and reports what changed.
    /// </summary>
    /// <param name="lines">Normalised G-code lines, in millimetres and absolute mode.</param>
    /// <param name="clearanceMm">Height above the surface a rapid must reach before crossing, in mm.</param>
    public static SanitizeResult Apply(IReadOnlyList<string> lines, double clearanceMm = 5)
    {
        ArgumentNullException.ThrowIfNull(lines);

        if (!double.IsFinite(clearanceMm) || clearanceMm < 0)
        {
            throw new ArgumentOutOfRangeException(
                nameof(clearanceMm), clearanceMm, "A folga (clearance) tem de ser um número finito e não negativo.");
        }

        var output = new List<string>(lines.Count + 8);
        var fixes = new List<string>();
        var blocks = new List<string>();

        // Modal position of the file as it will be sent, in mm and absolute.
        double? x = null;
        double? y = null;
        double? z = null;
        int lastMotion = -1;

        // False while a G18/G19 that we dropped still governs the arcs that follow it.
        bool arcsAreInXY = true;

        for (int index = 0; index < lines.Count; index++)
        {
            int number = index + 1;
            string line = lines[index] ?? string.Empty;

            // (d) A comment that is not closed aborts the whole load (P14); a stray ')' before an
            // '(' aborts it too. Balance them before anything else reads the line.
            line = BalanceParentheses(line, number, fixes);

            var words = GCodeText.Words(line);

            // (e) Commands the parser would turn into the wrong geometry, or that GRBL refuses.
            Match blocked = BlockedCode.Match(GCodeText.MaskComments(line));

            if (blocked.Success)
            {
                string token = ZeroPadding.Replace(
                    blocked.Value.ToUpperInvariant().Replace(" ", string.Empty),
                    string.Empty);
                blocks.Add($"linha {number}: {token} descartado — {BlockReason(token)}");

                if (token is "G18" or "G19")
                {
                    arcsAreInXY = false;
                }

                continue;
            }

            if (GCodeText.AnyCode(words, 'G', 17))
            {
                arcsAreInXY = true;
            }

            // An arc whose plane word was dropped cannot be re-emitted in XY: it would become a
            // different, far larger curve. Drop it as well and say why.
            if (!arcsAreInXY && ArcToken(words) is string arcToken)
            {
                blocks.Add(
                    $"linha {number}: {arcToken} descartado — arco no plano ZX/YZ, cujo G18/G19 foi descartado antes; " +
                    "reemitido em XY ele viraria outra curva.");
                continue;
            }

            // (c) A tool number inside a comment becomes a tool change for the parser (P13).
            line = RemoveToolNumbersFromComments(line, number, fixes);

            // (a) Numbers with a leading dot or an explicit plus sign (P1/P2).
            line = NormalizeNumbers(line, number, fixes);

            // (b) A G4 that is not followed by P crashes the parser or loses the dwell (P9/P10).
            line = EnsureDwellHasP(line, number, fixes);

            // (h) The spindle is manual: M3/M4/M5 and S words never reach the machine.
            string beforeSpindle = line;
            line = RemoveSpindleWords(line, number, fixes);
            if (line.Length == 0 && beforeSpindle.Length != 0) continue;

            words = GCodeText.Words(line);

            int? explicitMotion = null;

            foreach (var word in words)
            {
                if (!word.Is('G'))
                {
                    continue;
                }

                if (GCodeText.Nearly(word.Value, 0) || GCodeText.Nearly(word.Value, 1)
                    || GCodeText.Nearly(word.Value, 2) || GCodeText.Nearly(word.Value, 3))
                {
                    explicitMotion = (int)Math.Round(word.Value);
                }
            }

            bool namesAxis = words.Any(word => word.Is('X') || word.Is('Y') || word.Is('Z'));

            // A block with no G word continues the motion mode the file set before it.
            int motion = explicitMotion ?? (namesAxis ? lastMotion : -1);

            double? lineX = GCodeText.ValueOf(words, 'X');
            double? lineY = GCodeText.ValueOf(words, 'Y');
            double? lineZ = GCodeText.ValueOf(words, 'Z');

            // (f) A G1 at or above the surface is a travel written as a feed move. As a rapid the
            // height map can never push it below the board (H1).
            if (motion == 1 && namesAxis)
            {
                double? endZ = lineZ ?? z;

                if (endZ is double travelZ && travelZ >= 0)
                {
                    if (explicitMotion == 1)
                    {
                        var gWord = words.First(word => word.Is('G') && GCodeText.Nearly(word.Value, 1));
                        line = GCodeText.Replace(line, gWord, "G0");
                    }
                    else
                    {
                        line = "G0 " + line.TrimStart();
                    }

                    fixes.Add(
                        $"linha {number}: G1 com Z{GCodeText.Format(travelZ)} virou G0 (deslocamento), " +
                        "para o mapa de altura não o transformar em corte.");

                    motion = 0;
                    words = GCodeText.Words(line);
                }
            }

            // (g) A rapid that crosses in X/Y from below the surface has to rise first (H2).
            if (motion == 0 && z is double below && below < 0 && MovesXY(lineX, lineY, x, y))
            {
                output.Add("G0 Z" + GCodeText.Format(clearanceMm));

                fixes.Add(
                    $"linha {number}: G0 ia andar em X/Y com a fresa em Z{GCodeText.Format(below)}; " +
                    $"inserido G0 Z{GCodeText.Format(clearanceMm)} antes.");

                z = clearanceMm;
            }

            output.Add(line);

            if (motion is 0 or 1 or 2 or 3)
            {
                if (lineX is double newX) x = newX;
                if (lineY is double newY) y = newY;
                if (lineZ is double newZ) z = newZ;
                lastMotion = motion;
            }
        }

        return new SanitizeResult(output, fixes, blocks);
    }

    /// <summary>Why a command is dropped, in pt-BR, naming the damage it would do.</summary>
    private static string BlockReason(string token) => token switch
    {
        "G5" or "G5.1" =>
            "spline: o parser não a modela e trataria os eixos como uma reta em rápido.",
        "G64" =>
            "controle de tolerância: o parser não o modela e trataria os eixos como movimento.",
        "G18" =>
            "arco no plano ZX: o GRBL 1.1 não aceita esse plano (error:20).",
        "G19" =>
            "arco no plano YZ: o GRBL 1.1 não aceita esse plano (error:20).",
        "M98" =>
            "chamada de subprograma: o GRBL 1.1 não executa subprogramas (error:20).",
        "M99" =>
            "retorno de subprograma: o GRBL 1.1 não executa subprogramas (error:20).",
        "G91" =>
            "modo incremental: as coordenadas seguintes ficariam relativas; converta o arquivo para G90 antes de rodar.",
        "G53" =>
            "coordenadas de máquina: o movimento ignora o G54 e a checagem de área do preflight.",
        "G10" =>
            "escrita de offset (G54/TLO): o arquivo reescreveria o zero validado no meio do job.",
        "G43.1" =>
            "comprimento de ferramenta (TLO): desloca todos os cortes validados.",
        "G38" or "G38.1" or "G38.2" or "G38.3" or "G38.4" or "G38.5" =>
            "ciclo de probe: o arquivo não pode comandar a sonda no meio do job.",
        _ => "comando não suportado.",
    };

    /// <summary>Removes a ')' that has no '(' and closes an unclosed comment at the end of the line.</summary>
    private static string BalanceParentheses(string line, int number, List<string> fixes)
    {
        var text = new StringBuilder(line.Length + 2);
        int depth = 0;
        bool removedStray = false;

        foreach (char c in line)
        {
            if (c == '(')
            {
                depth++;
            }
            else if (c == ')')
            {
                if (depth == 0)
                {
                    removedStray = true;
                    continue;
                }

                depth--;
            }

            text.Append(c);
        }

        if (depth > 0)
        {
            text.Append(')', depth);
        }

        if (removedStray || depth > 0)
        {
            fixes.Add(
                $"linha {number}: parêntese de comentário desbalanceado corrigido " +
                "(o parser abortava o carregamento do arquivo).");
        }

        return text.ToString();
    }

    /// <summary>Deletes T-numbers from the comment text only; a real tool change is left alone.</summary>
    private static string RemoveToolNumbersFromComments(string line, int number, List<string> fixes)
    {
        bool changed = false;

        string result = CommentSpan.Replace(line, comment =>
        {
            string stripped = ToolNumberInComment.Replace(comment.Value, string.Empty);

            if (stripped != comment.Value)
            {
                changed = true;
            }

            return stripped;
        });

        if (changed)
        {
            fixes.Add(
                $"linha {number}: número de ferramenta removido de dentro do comentário " +
                "(o parser o lia como uma troca de ferramenta de verdade).");
        }

        return result;
    }

    /// <summary>Rewrites <c>X.5</c> as <c>X0.5</c> and <c>X+1.5</c> as <c>X1.5</c>, for every letter.</summary>
    private static string NormalizeNumbers(string line, int number, List<string> fixes)
    {
        string normalized = PlusSign.Replace(line, string.Empty);
        normalized = BareDot.Replace(normalized, "${sign}0.");

        if (normalized != line)
        {
            fixes.Add(
                $"linha {number}: número sem dígito antes do ponto ou com sinal + normalizado " +
                "(o parser descartava a palavra em silêncio, perdendo a geometria).");
        }

        return normalized;
    }

    /// <summary>
    /// Makes sure a <c>G4</c> is followed by its <c>P</c>. The parser reads only the word right
    /// after the code and indexes past the end when there is none, which aborts the load (P9);
    /// with no P at all it loses the dwell and warns (P10).
    /// </summary>
    private static string RemoveSpindleWords(string line, int number, List<string> fixes)
    {
        var matches = SpindleWord.Matches(GCodeText.MaskComments(line));
        if (matches.Count == 0) return line;

        var removed = new List<string>(matches.Count);
        var builder = new StringBuilder(line);
        for (int i = matches.Count - 1; i >= 0; i--)
        {
            var match = matches[i];
            removed.Insert(0, line.Substring(match.Index, match.Length).Replace(" ", string.Empty).ToUpperInvariant());
            builder.Remove(match.Index, match.Length);
        }

        string cleaned = Regex.Replace(builder.ToString(), @"\s{2,}", " ").Trim();

        // Nothing but a comment left: keep no line at all rather than a bare comment the parser
        // would still count.
        if (string.IsNullOrWhiteSpace(GCodeText.MaskComments(cleaned))) cleaned = string.Empty;

        fixes.Add(
            $"linha {number}: {string.Join(" ", removed)} removido — o spindle é ligado à mão e o Pulsar não o comanda.");
        return cleaned;
    }

    private static string EnsureDwellHasP(string line, int number, List<string> fixes)
    {
        var words = GCodeText.Words(line);
        int dwell = -1;

        for (int i = 0; i < words.Count; i++)
        {
            if (words[i].Is('G') && GCodeText.Nearly(words[i].Value, 4))
            {
                dwell = i;
                break;
            }
        }

        if (dwell < 0)
        {
            return line;
        }

        if (dwell + 1 < words.Count && words[dwell + 1].Is('P'))
        {
            return line;
        }

        // A P somewhere else on the line still describes the dwell, so move it instead of
        // replacing it with zero. This also covers the "P2 G4" form, which crashes the parser.
        int stray = -1;

        for (int i = 0; i < words.Count; i++)
        {
            if (words[i].Is('P'))
            {
                stray = i;
                break;
            }
        }

        string seconds = stray >= 0 ? GCodeText.Format(words[stray].Value) : "0";

        if (stray >= 0)
        {
            line = line.Remove(words[stray].Start, words[stray].Length);
            words = GCodeText.Words(line);
            dwell = -1;

            for (int i = 0; i < words.Count; i++)
            {
                if (words[i].Is('G') && GCodeText.Nearly(words[i].Value, 4))
                {
                    dwell = i;
                    break;
                }
            }

            if (dwell < 0)
            {
                return line;
            }
        }

        var g4 = words[dwell];
        line = line.Insert(g4.Start + g4.Length, " P" + seconds);

        fixes.Add(
            $"linha {number}: G4 sem P logo depois recebeu P{seconds} " +
            "(sem isso o parser estourava ou descartava a pausa).");

        return line;
    }

    /// <summary>The G2/G3 token of a block, or null when it has none.</summary>
    private static string? ArcToken(IReadOnlyList<GCodeWord> words)
    {
        if (GCodeText.AnyCode(words, 'G', 2))
        {
            return "G2";
        }

        return GCodeText.AnyCode(words, 'G', 3) ? "G3" : null;
    }

    /// <summary>True when the block moves in X or Y: a named axis that differs from where the tool
    /// is, or an axis named while the position is not known yet.</summary>
    private static bool MovesXY(double? lineX, double? lineY, double? x, double? y)
    {
        if (lineX is double newX && (x is not double currentX || Math.Abs(newX - currentX) > 1e-9))
        {
            return true;
        }

        return lineY is double newY && (y is not double currentY || Math.Abs(newY - currentY) > 1e-9);
    }
}
