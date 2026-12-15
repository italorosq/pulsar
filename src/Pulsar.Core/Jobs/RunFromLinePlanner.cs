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
    /// Avanço da descida de volta à profundidade na retomada, em mm/min: o menor mergulho do
    /// catálogo (fresa V 0,1 mm 20°). O avanço do arquivo só vale se for ainda menor.
    /// </summary>
    public const double ResumePlungeMmMin = 30;

    /// <summary>
    /// Constrói o prólogo para entrar em <paramref name="startLine"/> (0-based). O ponto de entrada
    /// é o último X/Y absoluto visto antes dela — o arquivo é G90 (o sanitizador recusa G91).
    /// </summary>
    /// <param name="descend">
    /// Falso depois de uma troca de ferramenta ou de um M0: a fresa ou a placa podem ter mudado e o
    /// Z antigo não vale às cegas; o arquivo desce sozinho no próximo mergulho.
    /// </param>
    public static RunFromPlan Plan(IReadOnlyList<string> lines, int startLine, double safeZ, bool descend = true)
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
        double? lastZ = null;
        double? lastF = null;

        for (int i = 0; i < startLine; i++)
        {
            var words = GCodeText.Words(lines[i]);
            var x = GCodeText.ValueOf(words, 'X');
            var y = GCodeText.ValueOf(words, 'Y');
            var z = GCodeText.ValueOf(words, 'Z');
            var f = GCodeText.ValueOf(words, 'F');

            if (x.HasValue) lastX = x;
            if (y.HasValue) lastY = y;
            if (z.HasValue) lastZ = z;
            if (f is > 0) lastF = f;
        }

        double travelZ = Math.Max(1, safeZ);
        var prologue = new List<string>
        {
            "G90 G21 G94",
            "G0 Z" + GCodeText.Format(travelZ),
        };

        if (lastX.HasValue && lastY.HasValue)
        {
            prologue.Add("G0 X" + GCodeText.Format(lastX.Value) + " Y" + GCodeText.Format(lastY.Value));

            // A linha de entrada continua de onde a anterior terminou, inclusive em Z. Sem descer,
            // um trecho no meio do corte (G1 X Y sem Z) seria fresado no ar; com um Z, desceria na
            // diagonal no avanço de corte. Dentro do cobre a descida é em G1, devagar.
            if (descend && lastZ is double depth && depth < travelZ && ContinuesWithoutZ(lines, startLine))
            {
                if (depth < 0)
                {
                    double plunge = Math.Min(ResumePlungeMmMin, lastF ?? ResumePlungeMmMin);
                    prologue.Add("G1 Z" + GCodeText.Format(depth) + " F" + GCodeText.Format(plunge));
                }
                else
                {
                    prologue.Add("G0 Z" + GCodeText.Format(depth));
                }
            }
        }

        // O F é modal e a GRBL o zera no reset: um G1 sem F na retomada é recusado (erro 22) e o
        // job para no meio, com a fresa na placa.
        if (lastF is double feed)
        {
            prologue.Add("F" + GCodeText.Format(feed));
        }

        return new RunFromPlan(startLine, lastX, lastY, prologue, null);
    }

    /// <summary>
    /// A primeira linha com movimento a partir de <paramref name="startLine"/> é um G1/G2/G3 (ou
    /// um bloco modal sem G) que não diz Z: ela continuaria na altura em que a anterior terminou.
    /// Um G0, ou um movimento com Z, leva a fresa sozinho para onde precisa.
    /// </summary>
    private static bool ContinuesWithoutZ(IReadOnlyList<string> lines, int startLine)
    {
        for (int i = startLine; i < lines.Count; i++)
        {
            var words = GCodeText.Words(lines[i]);
            bool hasAxis = words.Any(w => w.Is('X') || w.Is('Y') || w.Is('Z'));
            bool rapid = words.Any(w => w.Is('G') && GCodeText.Nearly(w.Value, 0));
            if (!hasAxis && !rapid) continue;

            return !rapid && !words.Any(w => w.Is('Z'));
        }

        return false;
    }
}
