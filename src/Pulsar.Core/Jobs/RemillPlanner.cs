using System.Globalization;
using coppercli.Core.GCode;
using coppercli.Core.GCode.GCodeCommands;

namespace Pulsar.Core.Jobs;

/// <summary>Retângulo em coordenadas de trabalho (mm) onde a fresagem será repetida.</summary>
public readonly record struct RemillArea(double MinX, double MinY, double MaxX, double MaxY)
{
    public static RemillArea FromCorners(double x1, double y1, double x2, double y2) =>
        new(Math.Min(x1, x2), Math.Min(y1, y2), Math.Max(x1, x2), Math.Max(y1, y2));

    public double Width => MaxX - MinX;
    public double Height => MaxY - MinY;
    public bool IsValid => Width > 1e-6 && Height > 1e-6;

    public RemillArea Grow(double margin) =>
        new(MinX - margin, MinY - margin, MaxX + margin, MaxY + margin);

    public bool Contains(double x, double y) =>
        x >= MinX && x <= MaxX && y >= MinY && y <= MaxY;

    /// <summary>
    /// Whether the XY segment touches the rectangle. Either endpoint inside is enough; otherwise the
    /// segment must cross one of the four edges (Liang-Barsky against the expanded box).
    /// </summary>
    public bool Intersects(double x0, double y0, double x1, double y1)
    {
        if (Contains(x0, y0) || Contains(x1, y1)) return true;

        double t0 = 0, t1 = 1, dx = x1 - x0, dy = y1 - y0;

        if (!Clip(-dx, x0 - MinX, ref t0, ref t1)) return false;
        if (!Clip(dx, MaxX - x0, ref t0, ref t1)) return false;
        if (!Clip(-dy, y0 - MinY, ref t0, ref t1)) return false;
        if (!Clip(dy, MaxY - y0, ref t0, ref t1)) return false;

        return t1 - t0 > 1e-9;
    }

    private static bool Clip(double p, double q, ref double t0, ref double t1)
    {
        if (Math.Abs(p) < 1e-12) return q >= 0;

        double r = q / p;

        if (p < 0)
        {
            if (r > t1) return false;
            if (r > t0) t0 = r;
        }
        else
        {
            if (r < t0) return false;
            if (r < t1) t1 = r;
        }

        return true;
    }
}

/// <summary>Como repetir a fresagem: altura segura, profundidade extra e avanço de mergulho.</summary>
public sealed record RemillOptions(
    double SafeZ = 5,
    double ExtraDepth = 0,
    double PlungeFeed = 60,
    double SegmentLength = 0.5);

/// <summary>Programa pronto para enviar, com o que foi selecionado.</summary>
/// <param name="MinX">Bounds do movimento realmente emitido: um segmento que cruza a área sai
/// inteiro (com o G0 até um início fora dela), então o preflight valida estes — nunca só o
/// retângulo selecionado.</param>
public sealed record RemillPlan(
    IReadOnlyList<string> Lines,
    int Moves,
    double LengthMm,
    double DeepestZ,
    double MinX,
    double MinY,
    double MaxX,
    double MaxY,
    string? Problem)
{
    public bool CanRun => Problem is null && Moves > 0;

    public static RemillPlan Failed(string problem) =>
        new(Array.Empty<string>(), 0, 0, 0, 0, 0, 0, 0, problem);
}

/// <summary>
/// Gera um G-code só com os cortes que passam dentro de uma área da placa. É o "re-mill" do
/// OpenCNCPilot: refazer um trecho sem repetir o job inteiro, opcionalmente mais fundo.
/// </summary>
public static class RemillPlanner
{
    public static RemillPlan Plan(
        GCodeFile file,
        RemillArea area,
        RemillOptions options,
        Func<double, double, double>? surfaceOffset = null)
    {
        if (file is null) return RemillPlan.Failed("Nenhum G-code carregado.");
        if (!area.IsValid) return RemillPlan.Failed("A área de re-fresagem é degenerada (largura ou altura zero).");
        if (options.SafeZ <= 0) return RemillPlan.Failed("A altura segura precisa ser maior que zero.");
        if (options.ExtraDepth < 0) return RemillPlan.Failed("A profundidade extra não pode ser negativa.");

        var lines = new List<string>
        {
            "G21", "G90", "G17", "G94",
            $"G0 Z{N(options.SafeZ)}",
        };

        int moves = 0;
        double length = 0;
        double deepest = 0;
        double currentZ = options.SafeZ;

        // Onde o último movimento deixou a ferramenta. Segmentos encadeados (fim de um = início do
        // próximo, mesma profundidade) não podem retrair: senão o re-mill vira mil mergulhos.
        double? toolX = null, toolY = null;

        // Bounds do movimento que o programa gerado realmente executa (C1): um segmento que
        // cruza a área é emitido inteiro, então estes podem passar do retângulo selecionado —
        // e é isto que o preflight precisa validar.
        double? minX = null, minY = null, maxX = null, maxY = null;

        foreach (var command in file.Toolpath)
        {
            if (command is not Motion motion || !motion.CutsTheBoard || !motion.FullyKnown) continue;

            // Só arcos precisam ser fatiados; uma reta vira um único movimento, senão o programa
            // repete mergulho e retração a cada meio milímetro.
            IEnumerable<Motion> pieces = motion is Arc
                ? motion.Split(Math.Max(0.1, options.SegmentLength))
                : new[] { motion };

            foreach (var piece in pieces)
            {
                double ax = piece.Start.X, ay = piece.Start.Y;
                double bx = piece.End.X, by = piece.End.Y;

                if (!area.Intersects(ax, ay, bx, by)) continue;

                minX = Math.Min(minX ?? double.PositiveInfinity, Math.Min(ax, bx));
                minY = Math.Min(minY ?? double.PositiveInfinity, Math.Min(ay, by));
                maxX = Math.Max(maxX ?? double.NegativeInfinity, Math.Max(ax, bx));
                maxY = Math.Max(maxY ?? double.NegativeInfinity, Math.Max(ay, by));

                double startZ = piece.Start.Z - options.ExtraDepth + Offset(surfaceOffset, ax, ay);
                double endZ = piece.End.Z - options.ExtraDepth + Offset(surfaceOffset, bx, by);

                // Nunca corta mais fundo do que o planejado só porque o mapa empurrou o Z.
                deepest = Math.Min(deepest, Math.Min(startZ, endZ));

                bool atStart = toolX is { } px && toolY is { } py
                    && Math.Abs(px - ax) < 1e-4 && Math.Abs(py - ay) < 1e-4;
                bool sameDepth = Math.Abs(currentZ - startZ) < 1e-4;
                bool plungeOnly = Math.Abs(ax - bx) < 1e-6 && Math.Abs(ay - by) < 1e-6;

                if (!atStart)
                {
                    if (currentZ < options.SafeZ)
                    {
                        lines.Add($"G0 Z{N(options.SafeZ)}");
                        currentZ = options.SafeZ;
                    }

                    lines.Add($"G0 X{N(ax)} Y{N(ay)}");
                }

                if (plungeOnly)
                {
                    lines.Add($"G1 Z{N(endZ)} F{N(options.PlungeFeed)}");
                    currentZ = endZ;
                    toolX = bx;
                    toolY = by;
                    moves++;
                    continue;
                }

                if (!atStart || !sameDepth)
                {
                    lines.Add($"G1 Z{N(startZ)} F{N(options.PlungeFeed)}");
                    currentZ = startZ;
                }

                lines.Add($"G1 X{N(bx)} Y{N(by)} Z{N(endZ)} F{N(piece.Feed)}");

                length += piece.Length;
                moves++;
                currentZ = endZ;
                toolX = bx;
                toolY = by;
            }
        }

        if (moves == 0)
        {
            return RemillPlan.Failed("Nenhum corte do arquivo passa por essa área. Ajuste o retângulo.");
        }

        lines.Add($"G0 Z{N(options.SafeZ)}");
        lines.Add("M5");

        return new RemillPlan(
            lines, moves, length, deepest,
            minX ?? 0, minY ?? 0, maxX ?? 0, maxY ?? 0,
            null);
    }

    private static double Offset(Func<double, double, double>? surface, double x, double y) =>
        surface?.Invoke(x, y) ?? 0;

    private static string N(double value) => value.ToString("0.###", CultureInfo.InvariantCulture);
}
