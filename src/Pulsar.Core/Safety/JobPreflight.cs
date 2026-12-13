using System.Globalization;
using System.Text.RegularExpressions;

namespace Pulsar.Core.Safety;

/// <summary>What the machine reports right now. Built by the app from the vendored core.</summary>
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
    }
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
        bool ProbeCycle);

    private static readonly Regex Word = new(@"([A-Za-z])\s*([+-]?(?:\d+\.?\d*|\.\d+))", RegexOptions.Compiled);
    private static readonly Regex ParenComment = new(@"\([^)]*\)", RegexOptions.Compiled);

    public static Result Scan(IEnumerable<string> lines)
    {
        bool inches = false, incremental = false, offset = false,
            machineCoords = false, offsetWrite = false, toolLength = false, probeCycle = false;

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
            }
        }

        return new Result(inches, incremental, offset, machineCoords, offsetWrite, toolLength, probeCycle);
    }
}
