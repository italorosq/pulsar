using coppercli.Core.GCode;
using coppercli.Core.GCode.GCodeCommands;
using coppercli.Core.Util;
using Xunit;

namespace Pulsar.Core.Tests;

/// <summary>
/// Auditoria da matemática do height map: interpolação do ProbeGrid e a aplicação ao G-code
/// em <see cref="GCodeFile.ApplyProbeGrid"/>. Como no arquivo do parser, os testes fixam o
/// comportamento atual (inclusive o perigoso) e apontam o defeito no comentário.
/// </summary>
public class HeightMapAuditTests
{
    /// <summary>Grade 3x3 de 0 a 20 mm, passo de 10 mm, com alturas dadas por uma função.</summary>
    private static ProbeGrid Grid(Func<double, double, double> height)
    {
        var grid = new ProbeGrid(10, new Vector2(0, 0), new Vector2(20, 20));

        for (int x = 0; x < grid.SizeX; x++)
        {
            for (int y = 0; y < grid.SizeY; y++)
            {
                var point = grid.GetCoordinates(x, y);
                grid.RecordMeasurement(x, y, height(point.X, point.Y));
            }
        }

        return grid;
    }

    private static GCodeFile Job(params string[] lines) => GCodeFile.FromList(lines);

    private static readonly string[] OneCut =
    {
        "G21 G90",
        "G0 X0 Y0 Z5",
        "G1 Z-0.1 F60",
        "G1 X20 Y0 F200",
        "G0 Z5",
    };

    [Fact]
    public void BilinearInterpolation_IsExactOnAPlane()
    {
        var grid = Grid((x, y) => 0.05 * x - 0.02 * y);

        Assert.Equal(3, grid.SizeX);
        Assert.Equal(3, grid.SizeY);
        Assert.Equal(10, grid.GridX, 6);
        Assert.Equal(0.15, grid.InterpolateZ(5, 5), 6);
        Assert.Equal(0.30, grid.InterpolateZ(10, 10), 6);
        Assert.Equal(0.60, grid.InterpolateZ(20, 20), 6);
    }

    /// <summary>
    /// Fora da grade o mapa é prorrogado pela borda mais próxima (clamp), não extrapolado nem
    /// descartado. Documentado no código; aqui fica fixado, porque a borda é onde ficam as
    /// trilhas mais externas.
    /// </summary>
    [Fact]
    public void OutsideTheGrid_ClampsToTheNearestEdge()
    {
        var grid = Grid((x, y) => 0.05 * x - 0.02 * y);

        Assert.Equal(grid.InterpolateZ(0, 0), grid.InterpolateZ(-5, -5), 9);
        Assert.Equal(grid.InterpolateZ(20, 20), grid.InterpolateZ(25, 25), 9);
        Assert.Equal(grid.InterpolateZ(0, 20), grid.InterpolateZ(-3, 40), 9);
    }

    [Fact]
    public void IncompleteGrid_RefusesToInterpolate()
    {
        var grid = new ProbeGrid(10, new Vector2(0, 0), new Vector2(20, 20));
        grid.RecordMeasurement(0, 0, 0.1);

        var error = Assert.Throws<InvalidOperationException>(() => grid.InterpolateZ(1, 1));
        Assert.Contains("unmeasured points", error.Message);
    }

    /// <summary>Z da grade soma-se ao Z do arquivo; o G0 sobe pelo maior Z medido.</summary>
    [Fact]
    public void FlatMap_ShiftsCutsAndLiftsRapidsByTheMaximum()
    {
        var mapped = Job(OneCut).ApplyProbeGrid(Grid((_, _) => 0.2));

        var cut = mapped.Toolpath.OfType<Line>().First(l => !l.Rapid);
        Assert.Equal(0.1, cut.End.Z, 6);          // -0.1 + 0.2

        var rapid = mapped.Toolpath.OfType<Line>().First(l => l.Rapid && l.End.Z > 1);
        Assert.Equal(5.2, rapid.End.Z, 6);        // 5 + 0.2
    }

    /// <summary>
    /// DEFEITO H1: o mapa é aplicado a TODO movimento de avanço, inclusive os que não cortam.
    /// Um "G1 Z0.5" de deslocamento sobre uma região medida a -1,0 mm vira Z-0,5: o tool
    /// mergulha 0,5 mm na placa durante um movimento que o arquivo escreveu como seguro.
    /// </summary>
    [Fact]
    public void FeedTravelAboveTheSurface_IsDraggedBelowIt_CurrentBehavior()
    {
        var travel = Job(
            "G21 G90",
            "G0 X0 Y0 Z5",
            "G1 Z0.5 F200",
            "G1 X20 Y0 F200",
            "G0 Z5");

        var mapped = travel.ApplyProbeGrid(Grid((_, _) => -1.0));
        var across = mapped.Toolpath.OfType<Line>().First(l => l.End.X == 20);

        Assert.Equal(-0.5, across.End.Z, 6);
        Assert.True(across.CutsTheBoard, "o deslocamento passou a ser classificado como corte");
    }

    /// <summary>
    /// DEFEITO H2: um G0 que não nomeia Z não é elevado acima da superfície: ele só ganha o
    /// lift global (aqui 0). Saindo de um corte a Z-1, o G0 X30 atravessa 20 mm de placa a 1 mm
    /// de profundidade. O comentário de AddTravel promete subir em Z antes de andar em X/Y, mas
    /// só sobe até o Z do próprio G0.
    /// </summary>
    [Fact]
    public void RapidWithoutZ_CrossesTheBoardAtCuttingDepth_CurrentBehavior()
    {
        var file = Job(
            "G21 G90",
            "G0 X0 Y0 Z5",
            "G1 Z-1 F60",
            "G1 X10 Y0 F200",
            "G0 X30 Y0");

        var mapped = file.ApplyProbeGrid(Grid((_, _) => 0));
        var rapid = mapped.Toolpath.OfType<Line>().Last();

        Assert.True(rapid.Rapid);
        Assert.Equal(-1, rapid.End.Z, 6);
        Assert.True(rapid.MovesAcrossTheBoard);
    }

    /// <summary>
    /// DEFEITO H3 (cosmético/geométrico): o G0 termina em Z5 (frame do arquivo) e o primeiro
    /// segmento de avanço começa em Z4,5 (frame da superfície). O G-code emitido pula o vão
    /// (o GRBL parte da posição real), mas o caminho modelado fica descontínuo — e as fases,
    /// os limites e as seções são calculados sobre ele.
    /// </summary>
    [Fact]
    public void RapidEndAndFeedStartDisagreeByTheMapHeight_CurrentBehavior()
    {
        var mapped = Job(OneCut).ApplyProbeGrid(Grid((_, _) => -0.5));
        var lines = mapped.Toolpath.OfType<Line>().ToArray();

        Assert.Equal(5, lines[0].End.Z, 6);       // G0 X0 Y0 Z5, sem lift (máximo < 0)
        Assert.Equal(4.5, lines[1].Start.Z, 6);   // o mergulho começa 0,5 mm abaixo
    }

    /// <summary>
    /// Arcos no plano XY são divididos em sub-arcos de no máximo um passo da grade, mantendo
    /// centro e plano (não viram cordas).
    /// </summary>
    [Fact]
    public void ArcIsSplitKeepingItsCenter()
    {
        var mapped = Job(
            "G21 G90",
            "G0 X0 Y0 Z5",
            "G1 Z-0.1 F60",
            "G2 X10 Y0 I5 J0 F200").ApplyProbeGrid(Grid((_, _) => 0.2));

        var arcs = mapped.Toolpath.OfType<Arc>().ToArray();
        Assert.Equal(2, arcs.Length);
        Assert.All(arcs, a => Assert.Equal(5, a.U, 6));
        Assert.All(arcs, a => Assert.Equal(0, a.V, 6));
        Assert.All(arcs, a => Assert.Equal(0.1, a.Start.Z, 6));
    }

    /// <summary>
    /// DEFEITO H4: um arquivo com arco em G18/G19 faz ApplyProbeGrid lançar
    /// InvalidOperationException. ProbeViewModel.ApplyMap não trata a exceção, então o botão
    /// "aplicar mapa" derruba o app em vez de recusar com uma mensagem.
    /// </summary>
    [Fact]
    public void ArcOutsideXY_RefusesTheMap()
    {
        var file = Job("G21 G90", "G0 X0 Y0 Z0", "G18", "G2 X0 Z10 I0 K5 F100");

        Assert.Throws<InvalidOperationException>(() => file.ApplyProbeGrid(Grid((_, _) => 0.1)));
        Assert.True(file.HasArcsOutsideXYPlane);
    }

    /// <summary>Um movimento sem início conhecido (depois de M6) só é corrigido no fim.</summary>
    [Fact]
    public void MoveWithUnknownStart_IsFittedOnlyAtItsEnd()
    {
        var mapped = Job(
            "G21 G90",
            "G0 X0 Y0 Z5",
            "M6",
            "G1 X10 Y10 Z-0.1 F100").ApplyProbeGrid(Grid((_, _) => 0.2));

        var cut = mapped.Toolpath.OfType<Line>().Last();

        Assert.False(cut.StartValid);
        Assert.Equal(0.1, cut.End.Z, 6);
    }

    /// <summary>
    /// A grade é construída com passo menor ou igual ao pedido; a interpolação usa o passo
    /// real, não o nominal (senão a altura sairia deslocada nas bordas).
    /// </summary>
    [Fact]
    public void GridSpacingIsAtMostTheRequestedStep()
    {
        var grid = ProbeGrid.ForJob(new Vector2(0, 0), new Vector2(25, 15), 0, 10);

        Assert.True(grid.GridX <= 10 + 1e-9);
        Assert.True(grid.GridY <= 10 + 1e-9);
        Assert.Equal(grid.Max.X, grid.GetCoordinates(grid.SizeX - 1, grid.SizeY - 1).X, 9);
    }

    /// <summary>
    /// O mapa é gravado e lido com separador decimal invariante, mesmo com a cultura da
    /// interface em pt-BR (é o arquivo que define o Z de cada corte).
    /// </summary>
    [Fact]
    public void HeightMapRoundTripsThroughDiskUnderPtBr()
    {
        var previous = Thread.CurrentThread.CurrentCulture;
        Thread.CurrentThread.CurrentCulture = new System.Globalization.CultureInfo("pt-BR");

        var path = Path.Combine(Path.GetTempPath(), "pulsar-audit-" + Guid.NewGuid().ToString("N") + ".pgrid");

        try
        {
            var grid = Grid((x, y) => 0.1 + 0.001 * x - 0.002 * y);
            grid.Save(path);

            var loaded = ProbeGrid.Load(path);

            Assert.True(loaded.HasCompleteData);
            Assert.Equal(3, loaded.SizeX);
            Assert.Equal(grid.InterpolateZ(7.5, 12.5), loaded.InterpolateZ(7.5, 12.5), 6);
        }
        finally
        {
            Thread.CurrentThread.CurrentCulture = previous;
            if (File.Exists(path)) File.Delete(path);
        }
    }
}
