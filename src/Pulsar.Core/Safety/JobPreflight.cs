using System.Globalization;
using System.Text.RegularExpressions;
using Pulsar.Core.GCode;

namespace Pulsar.Core.Safety;

/// <summary>What the machine reports right now. Built by the app from the engine snapshot.</summary>
public sealed record MachineFacts(
    bool Connected,
    bool Idle,
    bool Homed,
    bool ZeroX,
    bool ZeroY,
    bool ZeroZ,
    bool HeightMapApplied,
    bool HeightMapComplete,
    bool StoppedWhileCutting = false,
    bool MapRequired = true);

/// <summary>What the job will do, measured from the file that is about to be sent.</summary>
public sealed record JobExtents(
    bool HasMotion,
    double MinX,
    double MinY,
    double MinZ,
    double MaxX,
    double MaxY,
    double MaxZ,
    IReadOnlyList<string> ConfirmableWarnings,
    IReadOnlyList<string> Lines);

/// <summary>
/// The outcome of the checks. <see cref="Blocks"/> stop the job outright. <see cref="Confirmations"/>
/// need the operator to accept them explicitly before the job starts.
/// </summary>
public sealed class PreflightResult
{
    public List<string> Blocks { get; } = new();
    public List<string> Confirmations { get; } = new();

    public bool CanRun => Blocks.Count == 0;

    /// <summary>The job can run only after the operator accepts <see cref="Confirmations"/>.</summary>
    public bool NeedsConfirmation => CanRun && Confirmations.Count > 0;
}

/// <summary>
/// Checks run before any G-code reaches the machine. A job that fails a block never starts; a job
/// with confirmations starts only after the operator accepts them.
/// </summary>
public static class JobPreflight
{
    public static PreflightResult Check(MachineFacts machine, MachineLimits limits, JobExtents job)
    {
        var result = new PreflightResult();

        CheckMachine(machine, result);
        CheckLimits(limits, result);
        CheckJob(job, limits, result);
        CheckText(job.Lines, result);
        CheckMotion(job.Lines, limits, result);

        return result;
    }

    private static void CheckMachine(MachineFacts machine, PreflightResult result)
    {
        if (!machine.Connected)
        {
            result.Blocks.Add("Máquina desconectada.");
            return;
        }

        if (!machine.Idle)
        {
            result.Blocks.Add("A máquina não está parada. Aguarde o movimento terminar ou resolva o estado.");
        }

        if (!machine.Homed)
        {
            result.Blocks.Add("Faça o homing antes de executar.");
        }

        if (machine.StoppedWhileCutting)
        {
            result.Blocks.Add("O último job parou durante o corte. Faça o homing antes de executar outro.");
        }

        var missing = new List<string>();
        if (!machine.ZeroX) missing.Add("X");
        if (!machine.ZeroY) missing.Add("Y");
        if (!machine.ZeroZ) missing.Add("Z");

        if (missing.Count > 0)
        {
            result.Blocks.Add($"Defina o zero de trabalho em {string.Join(", ", missing)} (aba Origem).");
        }

        if (!machine.HeightMapApplied && !machine.MapRequired)
        {
            // Caminho "só enviar": o operador decide, mas decide explicitamente (ADR 0004).
            result.Confirmations.Add(
                "Nenhum mapa de altura aplicado: a profundidade vai variar com o empenamento da placa.");
        }
        else if (!machine.HeightMapApplied)
        {
            result.Blocks.Add("Nenhum mapa de altura aplicado. Faça o probe e aplique o mapa antes de executar.");
        }
        else if (!machine.HeightMapComplete)
        {
            result.Blocks.Add("O mapa de altura aplicado está incompleto. Refaça o probe.");
        }
    }

    private static void CheckLimits(MachineLimits limits, PreflightResult result)
    {
        if (!limits.IsUsable)
        {
            result.Blocks.Add("O perfil da máquina tem curso ou origem inválidos (aba Configurações).");
        }
    }

    private static void CheckJob(JobExtents job, MachineLimits limits, PreflightResult result)
    {
        if (!job.HasMotion || job.Lines.Count == 0)
        {
            result.Blocks.Add("O G-code não tem movimento para executar.");
            return;
        }

        if (job.MinX < limits.MinX - MachineLimits.ToleranceMm || job.MaxX > limits.MaxX + MachineLimits.ToleranceMm)
        {
            result.Blocks.Add(
                $"X de {job.MinX:0.###} a {job.MaxX:0.###} mm sai da área da máquina " +
                $"({limits.MinX:0.###} a {limits.MaxX:0.###} mm).");
        }

        if (job.MinY < limits.MinY - MachineLimits.ToleranceMm || job.MaxY > limits.MaxY + MachineLimits.ToleranceMm)
        {
            result.Blocks.Add(
                $"Y de {job.MinY:0.###} a {job.MaxY:0.###} mm sai da área da máquina " +
                $"({limits.MinY:0.###} a {limits.MaxY:0.###} mm).");
        }

        if (job.MinZ < -limits.MaxDepthMm - MachineLimits.ToleranceMm)
        {
            result.Blocks.Add(
                $"Profundidade Z{job.MinZ:0.###} mm passa do limite de {-limits.MaxDepthMm:0.###} mm.");
        }

        if (job.MaxZ > limits.ZMm + MachineLimits.ToleranceMm)
        {
            result.Blocks.Add($"Z{job.MaxZ:0.###} mm passa do curso Z ({limits.ZMm:0.###} mm).");
        }

        // A job that never rises above the surface has no safe height to move between cuts.
        if (job.MaxZ <= 0)
        {
            result.Blocks.Add("O arquivo nunca sobe acima da superfície: não há altura segura entre os cortes.");
        }

        // The parser's own list of warnings that can put the tool somewhere it should not be (origin
        // past work zero, inches). They need the operator's acceptance; the app filters them.
        foreach (var warning in job.ConfirmableWarnings)
        {
            result.Confirmations.Add(warning);
        }
    }

    /// <summary>
    /// Reads the text that will be sent. Units and mode are modal, so they are read from the lines
    /// themselves: PassThrough blocks are sent as the file wrote them. Frame-of-reference codes
    /// (G53, G10, G43.1, G38.x) block outright (S1/S2 in
    /// <c>artifacts/audit/07-safety-security.md</c>): the validated zero and bounds must survive
    /// the whole stream.
    /// </summary>
    private static void CheckText(IReadOnlyList<string> lines, PreflightResult result)
    {
        var scan = GCodeWordScan.Scan(lines);

        if (scan.Incremental)
        {
            result.Blocks.Add("O arquivo usa modo incremental (G91). O job só roda em absoluto (G90).");
        }

        if (scan.Inches)
        {
            result.Confirmations.Add("O G-code usa polegadas (G20). Confirme que a placa e o arquivo estão nessa unidade.");
        }

        if (scan.Offset)
        {
            result.Confirmations.Add("O G-code muda o sistema de coordenadas (G92). Confirme que o zero do arquivo está certo.");
        }

        if (scan.MachineCoords)
        {
            result.Blocks.Add(
                "O arquivo usa coordenadas de máquina (G53): o movimento ignoraria o zero de trabalho validado.");
        }

        if (scan.OffsetWrite)
        {
            result.Blocks.Add(
                "O arquivo escreve offsets (G10): reescreveria o zero de trabalho no meio do job.");
        }

        if (scan.ToolLength)
        {
            result.Blocks.Add(
                "O arquivo muda o comprimento de ferramenta (G43.1): deslocaria todos os cortes validados.");
        }

        if (scan.ProbeCycle)
        {
            result.Blocks.Add(
                "O arquivo comanda um ciclo de probe (G38): a sonda não pode ser comandada pelo arquivo.");
        }

        if (scan.InverseTime)
        {
            result.Blocks.Add(
                "O arquivo usa avanço por tempo inverso (G93): o F deixa de ser mm/min e o Pulsar não consegue validar os avanços.");
        }
    }

    /// <summary>
    /// Moves that break the bit even inside the work area: a rapid into the copper, a feed move
    /// GRBL would refuse halfway through the job, and feeds no PCB bit survives.
    /// </summary>
    private static void CheckMotion(IReadOnlyList<string> lines, MachineLimits limits, PreflightResult result)
    {
        var scan = MotionScan.Scan(lines, limits);

        if (scan.RapidBelowSurface.Count > 0)
        {
            result.Blocks.Add(
                $"Deslocamento rápido (G0) abaixo da superfície {Where(scan.RapidBelowSurface)}, até Z{scan.RapidBelowSurface.Worst:0.###} mm: " +
                "um deslocamento rápido dentro do cobre quebra a fresa. Gere o arquivo com o mergulho em G1.");
        }

        if (scan.NoFeed.Count > 0)
        {
            result.Blocks.Add(
                $"Corte (G1/G2/G3) sem avanço F definido {Where(scan.NoFeed)}: a GRBL recusa (erro 22) e o job " +
                "pararia no meio, com a fresa na placa.");
        }

        if (scan.FastPlunge.Count > 0)
        {
            result.Confirmations.Add(
                $"Mergulho a até F{scan.FastPlunge.Worst:0.#} mm/min {Where(scan.FastPlunge)}, acima de " +
                $"{limits.MaxPlungeFeedMmMin:0.#} mm/min: avanço de mergulho alto quebra fresa V e broca fina.");
        }

        if (scan.FastCut.Count > 0)
        {
            result.Confirmations.Add(
                $"Corte a até F{scan.FastCut.Worst:0.#} mm/min {Where(scan.FastCut)}, acima de " +
                $"{limits.MaxCutFeedMmMin:0.#} mm/min: confirme que a fresa aguenta esse avanço.");
        }
    }

    private static string Where(MotionScan.Finding finding) =>
        finding.Count == 1
            ? $"na linha {finding.FirstLine}"
            : $"em {finding.Count} linhas (a primeira é a {finding.FirstLine})";
}

/// <summary>
/// Follows the modal state of the lines that will be sent (motion mode, Z, feed) and finds the
/// moves that break a bit: a rapid that ends below the surface (a plunge or a travel through the
/// copper at full speed), a feed move with no feed rate (GRBL refuses it with error 22 and the job
/// stops in the middle, with the tool in the board), and cuts or plunges far faster than any PCB
/// bit takes.
/// </summary>
internal static class MotionScan
{
    public readonly record struct Finding(int Count, int FirstLine, double Worst);

    public readonly record struct Result(Finding RapidBelowSurface, Finding NoFeed, Finding FastCut, Finding FastPlunge);

    public static Result Scan(IReadOnlyList<string> lines, MachineLimits limits)
    {
        Finding rapid = default, noFeed = default, fastCut = default, fastPlunge = default;
        int motion = -1;
        double? x = null, y = null, z = null, feed = null;
        bool inches = false;

        for (int index = 0; index < lines.Count; index++)
        {
            var words = GCodeText.Words(lines[index] ?? string.Empty);
            if (words.Count == 0) continue;

            int? explicitMotion = null;
            bool otherCode = false, homeReturn = false;
            foreach (var word in words)
            {
                if (!word.Is('G')) continue;
                double g = word.Value;
                if (GCodeText.Nearly(g, 20)) inches = true;
                else if (GCodeText.Nearly(g, 21)) inches = false;
                else if (g is >= -0.5 and < 3.5 && GCodeText.Nearly(g, Math.Round(g)))
                    explicitMotion = (int)Math.Round(g);
                else if (GCodeText.Nearly(g, 80)) motion = -1;
                else if (GCodeText.Nearly(g, 28) || GCodeText.Nearly(g, 30)) homeReturn = true;
                else if (!IsModalOnly(g)) otherCode = true;
            }

            // G28/G30 levam a uma posição guardada na GRBL: dali em diante o Z não é conhecido.
            if (homeReturn)
            {
                x = y = z = null;
                continue;
            }

            // Os eixos de um G92, G4, ciclo fixo etc. não são um destino de G0/G1: o bloqueio
            // diria "G0" de uma linha que não é. As regras de texto já tratam esses códigos.
            if (otherCode) continue;

            if (GCodeText.ValueOf(words, 'F') is double f) feed = f;
            if (explicitMotion is int m) motion = m;

            double? lineX = GCodeText.ValueOf(words, 'X');
            double? lineY = GCodeText.ValueOf(words, 'Y');
            double? lineZ = GCodeText.ValueOf(words, 'Z');
            bool namesAxis = lineX is not null || lineY is not null || lineZ is not null;
            bool arc = motion is 2 or 3;

            if (namesAxis || (arc && explicitMotion is not null))
            {
                double? endZ = lineZ ?? z;
                bool movesXY = arc
                    || (lineX is double nx && (x is not double ox || !GCodeText.Nearly(nx, ox)))
                    || (lineY is double ny && (y is not double oy || !GCodeText.Nearly(ny, oy)));
                // Em polegadas os números não são mm: a profundidade e o avanço não se comparam.
                double toMm = inches ? 25.4 : 1;
                bool belowSurface = endZ is double ez && ez * toMm < -MachineLimits.ToleranceMm;
                int number = index + 1;

                if (motion == 0 && belowSurface)
                {
                    rapid = Add(rapid, number, endZ!.Value * toMm, keepMax: false);
                }
                else if (motion is 1 or 2 or 3)
                {
                    if (feed is not double rate || rate <= 0)
                    {
                        noFeed = Add(noFeed, number, 0, keepMax: true);
                    }
                    else if (belowSurface)
                    {
                        double mmMin = rate * toMm;
                        bool plunge = !movesXY && lineZ is double down && (z is not double from || down < from);

                        if (plunge && mmMin > limits.MaxPlungeFeedMmMin + MachineLimits.ToleranceMm)
                            fastPlunge = Add(fastPlunge, number, mmMin, keepMax: true);
                        else if (movesXY && mmMin > limits.MaxCutFeedMmMin + MachineLimits.ToleranceMm)
                            fastCut = Add(fastCut, number, mmMin, keepMax: true);
                    }
                }
            }

            if (motion is 0 or 1 or 2 or 3)
            {
                if (lineX is double newX) x = newX;
                if (lineY is double newY) y = newY;
                if (lineZ is double newZ) z = newZ;
            }
        }

        return new Result(rapid, noFeed, fastCut, fastPlunge);
    }

    /// <summary>Códigos que só mudam um modal (plano, unidade, modo, compensação, sistema de coordenadas).</summary>
    private static bool IsModalOnly(double g) =>
        g is 17 or 18 or 19 or 40 or 49 or 54 or 55 or 56 or 57 or 58 or 59 or 61 or 64
            or 90 or 91 or 94
        || GCodeText.Nearly(g, 91.1) || GCodeText.Nearly(g, 61.1);

    /// <summary>Counts one more offending line; <see cref="Finding.Worst"/> keeps the extreme value.</summary>
    private static Finding Add(Finding finding, int line, double value, bool keepMax) =>
        finding.Count == 0
            ? new Finding(1, line, value)
            : finding with
            {
                Count = finding.Count + 1,
                Worst = keepMax ? Math.Max(finding.Worst, value) : Math.Min(finding.Worst, value),
            };
}

/// <summary>Finds the G-codes that change units, mode or the coordinate system in a list of lines.</summary>
internal static class GCodeWordScan
{
    public readonly record struct Result(
        bool Inches,
        bool Incremental,
        bool Offset,
        bool MachineCoords,
        bool OffsetWrite,
        bool ToolLength,
        bool ProbeCycle,
        bool InverseTime);

    private static readonly Regex Word = new(@"([A-Za-z])\s*([+-]?(?:\d+\.?\d*|\.\d+))", RegexOptions.Compiled);
    private static readonly Regex ParenComment = new(@"\([^)]*\)", RegexOptions.Compiled);

    public static Result Scan(IEnumerable<string> lines)
    {
        bool inches = false, incremental = false, offset = false,
            machineCoords = false, offsetWrite = false, toolLength = false, probeCycle = false,
            inverseTime = false;

        foreach (var raw in lines)
        {
            int semicolon = raw.IndexOf(';');
            string code = semicolon >= 0 ? raw[..semicolon] : raw;
            code = ParenComment.Replace(code, " ");

            foreach (Match match in Word.Matches(code))
            {
                if (char.ToUpperInvariant(match.Groups[1].Value[0]) != 'G') continue;

                double value = double.Parse(match.Groups[2].Value, CultureInfo.InvariantCulture);

                if (Math.Abs(value - 20) < 1e-9) inches = true;
                else if (Math.Abs(value - 91) < 1e-9) incremental = true;
                else if (Math.Abs(value - 92) < 1e-9) offset = true;
                else if (Math.Abs(value - 53) < 1e-9) machineCoords = true;
                else if (Math.Abs(value - 10) < 1e-9) offsetWrite = true;
                else if (Math.Abs(value - 43.1) < 1e-9) toolLength = true;
                else if (value > 37.9 && value < 38.6) probeCycle = true;
                else if (Math.Abs(value - 93) < 1e-9) inverseTime = true;
            }
        }

        return new Result(inches, incremental, offset, machineCoords, offsetWrite, toolLength, probeCycle, inverseTime);
    }
}
