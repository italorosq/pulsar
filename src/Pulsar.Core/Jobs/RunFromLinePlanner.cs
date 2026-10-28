using Pulsar.Core.GCode;

namespace Pulsar.Core.Jobs;

/// <summary>
/// Retomada de um arquivo a partir de uma linha: o prólogo restaura os modais, sobe para a altura
/// segura e leva a ferramenta para a posição XY em que a linha anterior terminou — sem isso, o GRBL
/// continuaria o corte a partir de onde a máquina estiver parada.
/// </summary>
public sealed record RunFromPlan(
    int StartLine,
    double? EntryX,
    double? EntryY,
    IReadOnlyList<string> Prologue,
    string? Problem)
{
    public bool CanRun => Problem is null;

    /// <summary>Verdadeiro quando não há prólogo: começar da primeira linha é um Run normal.</summary>
    public bool IsPlainRun => CanRun && Prologue.Count == 0;
}

public static class RunFromLinePlanner
{
    /// <summary>
    /// Constrói o prólogo para entrar em <paramref name="startLine"/> (0-based). O ponto de entrada
    /// é o último X/Y absoluto visto antes dela — o arquivo é G90 (o sanitizador recusa G91).
    /// </summary>
    public static RunFromPlan Plan(IReadOnlyList<string> lines, int startLine, double safeZ)
    {
        ArgumentNullException.ThrowIfNull(lines);

        if (lines.Count == 0)
        {
            return new RunFromPlan(startLine, null, null, Array.Empty<string>(), "O arquivo está vazio.");
        }

        if (startLine < 0)
        {
            return new RunFromPlan(startLine, null, null, Array.Empty<string>(),
                $"A linha {startLine + 1} está fora do arquivo ({lines.Count} linhas).");
        }

        if (startLine < 0 || startLine >= lines.Count)
        {
            return new RunFromPlan(startLine, null, null, Array.Empty<string>(),
                $"A linha {startLine + 1} está fora do arquivo ({lines.Count} linhas).");
        }

        if (startLine == 0)
        {
            return new RunFromPlan(0, null, null, Array.Empty<string>(), null);
        }

        double? lastX = null;
        double? lastY = null;

        for (int i = 0; i < startLine; i++)
        {
            var words = GCodeText.Words(lines[i]);
            var x = GCodeText.ValueOf(words, 'X');
            var y = GCodeText.ValueOf(words, 'Y');

            if (x.HasValue) lastX = x;
            if (y.HasValue) lastY = y;
        }

        var prologue = new List<string>
        {
            "G90 G21 G94",
            "G0 Z" + GCodeText.Format(Math.Max(1, safeZ)),
        };

        if (lastX.HasValue && lastY.HasValue)
        {
            prologue.Add("G0 X" + GCodeText.Format(lastX.Value) + " Y" + GCodeText.Format(lastY.Value));
        }

        return new RunFromPlan(startLine, lastX, lastY, prologue, null);
    }
}
