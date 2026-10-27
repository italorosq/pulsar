using coppercli.Core.GCode;
using coppercli.Core.GCode.GCodeCommands;
using coppercli.Core.Util;
using Xunit;

namespace Pulsar.Core.Tests;

/// <summary>
/// Auditoria do parser de G-code do coppercli.Core (vendorizado, não editável) contra o
/// comportamento do GRBL/Candle. Cada teste abaixo FIXA o comportamento atual — inclusive o
/// errado — para que uma correção futura quebre o teste e obrigue a atualizar a auditoria.
/// Onde o comportamento correto é o que deveria existir, isso está dito no comentário
/// "DEFEITO Pn" e no teste de Skip correspondente.
/// Ver artifacts/audit/04-parser-heightmap.md.
/// </summary>
public class GCodeParserAuditTests
{
    private static GCodeFile Parse(params string[] lines) => GCodeFile.FromList(lines);

    private static IReadOnlyList<Line> Lines(params string[] lines) =>
        Parse(lines).Toolpath.OfType<Line>().ToArray();

    private static IReadOnlyList<Arc> Arcs(params string[] lines) =>
        Parse(lines).Toolpath.OfType<Arc>().ToArray();

    // ---------------------------------------------------------------- números

    /// <summary>
    /// DEFEITO P1: "X.5" (sem dígito antes do ponto) não casa com
    /// ([A-Z])\s*(-?\d+\.?\d*) e o word inteiro some sem aviso. GRBL e Candle aceitam ".5".
    /// Aqui a linha G1 inteira desaparece: sobra só o G0 do preâmbulo.
    /// </summary>
    [Fact]
    public void LeadingDotNumber_IsSilentlyDropped_CurrentBehavior()
    {
        var file = Parse("G21 G90", "G0 X0 Y0 Z0", "G1 X.5 Y.5 F100");

        Assert.Single(file.Toolpath);
        Assert.Empty(file.Warnings);
    }

    /// <summary>DEFEITO P2: "X+1.5" também é descartado — a regex só aceita '-'.</summary>
    [Fact]
    public void PlusSignedNumber_IsSilentlyDropped_CurrentBehavior()
    {
        var file = Parse("G21 G90", "G0 X0 Y0 Z0", "G1 X+1.5 Y+2 F100");

        Assert.Single(file.Toolpath);
        Assert.Empty(file.Warnings);
    }

    /// <summary>O comportamento correto que falta: "G1 X.5" deveria mover para X0.5.</summary>
    [Fact(Skip = "DEFEITO P1/P2: o parser descarta X.5 e X+1.5 sem aviso; nenhuma correção em coppercli.Core (vendorizado), ver 04-parser-heightmap.md.")]
    public void LeadingDotAndPlusSign_ShouldBeAccepted()
    {
        var line = Lines("G21 G90", "G0 X0 Y0 Z0", "G1 X.5 Y+1.5 F100").Last();

        Assert.Equal(0.5, line.End.X, 6);
        Assert.Equal(1.5, line.End.Y, 6);
    }

    [Fact]
    public void LowercaseWithoutSpaces_IsParsed()
    {
        var line = Lines("g21g90", "g0x0y0z0", "g1x5y5f100").Last();

        Assert.Equal(5, line.End.X, 6);
        Assert.Equal(5, line.End.Y, 6);
    }

    [Fact]
    public void LineNumbersAndChecksum_AreIgnored()
    {
        var line = Lines("N1 G21 G90*33", "N2 G0 X0 Y0 Z0*10", "N3 G1 X5 F100*44").Last();

        Assert.Equal(5, line.End.X, 6);
    }

    [Fact]
    public void PtBrCulture_StillParsesDotDecimals()
    {
        var previous = Thread.CurrentThread.CurrentCulture;
        Thread.CurrentThread.CurrentCulture = new System.Globalization.CultureInfo("pt-BR");

        try
        {
            var line = Lines("G21 G90", "G0 X0 Y0 Z0", "G1 X1.5 Y-2.25 F100").Last();
            Assert.Equal(1.5, line.End.X, 6);
            Assert.Equal(-2.25, line.End.Y, 6);
        }
        finally
        {
            Thread.CurrentThread.CurrentCulture = previous;
        }
    }

    // ---------------------------------------------------------------- unidades

    [Fact]
    public void G20_ConvertsCoordinatesAndFeedToMillimetres()
    {
        var file = Parse("G20", "G90", "G0 X1 Y1", "G1 X2 Y0 F10");
        var move = file.Toolpath.OfType<Line>().Last();

        Assert.Equal(25.4, move.Start.X, 4);
        Assert.Equal(50.8, move.End.X, 4);
        Assert.Equal(254, move.Feed, 4);
    }

    /// <summary>
    /// DEFEITO P3: a palavra F é lida no primeiro passe, antes de o G20 do mesmo bloco ser
    /// aplicado no segundo passe. "G20 F10" grava 10 mm/min (deveria ser 254).
    /// </summary>
    [Fact]
    public void G20AndFSameLine_FeedIsNotConverted_CurrentBehavior()
    {
        var move = Lines("G21", "G90", "G0 X0 Y0", "G20 F10", "G1 X1 Y0").Last();

        Assert.Equal(25.4, move.End.X, 4);   // a coordenada foi convertida
        Assert.Equal(10, move.Feed, 4);      // ... e o feed não
    }

    /// <summary>
    /// DEFEITO P4: blocos preservados (G92/G53/G38.2/G10) saem na unidade do arquivo, mas o
    /// G-code emitido começa sempre com G21. Num arquivo em polegadas o G92 vira milímetros.
    /// </summary>
    [Fact]
    public void G20WithG92Passthrough_MixesInchesAndMillimetres_CurrentBehavior()
    {
        var output = Parse("G20", "G90", "G0 X0 Y0", "G92 X1", "G1 X2 Y0 F10").GetGCode();

        Assert.Contains("G21", output);
        Assert.Contains("G92 X1", output);        // 1 polegada, lido como 1 mm pela máquina
        Assert.Contains(output, l => l.StartsWith("G1 X") && l.Contains("50.8"));
    }

    // ---------------------------------------------------------------- modais

    [Fact]
    public void G91_IsModalAndAccumulates()
    {
        var lines = Lines(
            "G21", "G90", "G0 X0 Y0 Z5",
            "G91", "G1 X10 Y0 F100", "G1 X10 Y0",
            "G90", "G1 X5 Y0");

        Assert.Equal(new[] { 0.0, 10.0, 20.0, 5.0 }, lines.Select(l => l.End.X).ToArray());
    }

    /// <summary>
    /// DEFEITO P5: StartValid exige que X, Y e Z estejam todos definidos. Um preâmbulo
    /// "G90 G0 X0 Y0" (sem Z) deixa Z desconhecido e o primeiro G91 seguinte aborta o
    /// carregamento do arquivo inteiro, embora o GRBL executasse o mesmo arquivo.
    /// </summary>
    [Fact]
    public void G91_WithoutAZ_AbortsTheWholeFile_CurrentBehavior()
    {
        var error = Assert.Throws<ParseException>(() =>
            Parse("G21", "G90", "G0 X0 Y0", "G91", "G1 X10 Y0 F100"));

        Assert.Contains("incremental motion", error.Message);
    }

    /// <summary>DEFEITO P6: sem nenhum Z no arquivo, nenhum movimento é FullyKnown.</summary>
    [Fact]
    public void FileWithoutZ_HasNoKnownMotion_CurrentBehavior()
    {
        var file = Parse("G21 G90", "G0 X0 Y0", "G1 X10 Y10 F100");

        Assert.False(file.ContainsMotion);
        Assert.DoesNotContain(file.Toolpath.OfType<Line>(), l => l.FullyKnown);
    }

    // ---------------------------------------------------------------- arcos

    [Fact]
    public void ArcWithIJ_HasTheRightCenterDirectionAndMidpoint()
    {
        var ccw = Assert.Single(Arcs("G21 G90", "G0 X0 Y0 Z0", "G3 X10 Y0 I5 J0 F100"));
        Assert.Equal(5, ccw.U, 6);
        Assert.Equal(0, ccw.V, 6);
        Assert.Equal(ArcDirection.CCW, ccw.Direction);
        Assert.Equal(-5, ccw.Interpolate(0.5).Y, 6);   // G3, centro (5,0): meia volta por (5,-5)

        var cw = Assert.Single(Arcs("G21 G90", "G0 X0 Y0 Z0", "G2 X10 Y0 I5 J0 F100"));
        Assert.Equal(ArcDirection.CW, cw.Direction);
        Assert.Equal(5, cw.Interpolate(0.5).Y, 6);     // G2: meia volta por (5,+5)
    }

    [Fact]
    public void ArcWithR_ChoosesTheCenterFromTheSign()
    {
        // Semicírculo: os dois centros coincidem, o sinal não muda nada.
        var semicircle = Assert.Single(Arcs("G21 G90", "G0 X0 Y0 Z0", "G2 X10 Y0 R-5 F100"));
        Assert.Equal(5, semicircle.U, 6);
        Assert.Equal(0, semicircle.V, 6);

        // Quarto de círculo: R>0 dá o arco menor, R<0 o maior (convenção do GRBL).
        var minor = Assert.Single(Arcs("G21 G90", "G0 X0 Y0 Z0", "G2 X10 Y10 R10 F100"));
        Assert.Equal(10, minor.U, 6);
        Assert.Equal(0, minor.V, 6);
        Assert.Equal(-Math.PI / 2, minor.AngleSpan, 6);

        var major = Assert.Single(Arcs("G21 G90", "G0 X0 Y0 Z0", "G2 X10 Y10 R-10 F100"));
        Assert.Equal(0, major.U, 6);
        Assert.Equal(10, major.V, 6);
        Assert.Equal(-3 * Math.PI / 2, major.AngleSpan, 6);
    }

    [Fact]
    public void ArcWithBothIJAndR_IsRejected()
    {
        var error = Assert.Throws<ParseException>(() =>
            Parse("G21 G90", "G0 X0 Y0 Z0", "G2 X10 Y10 I5 J5 R5 F100"));

        Assert.Contains("both IJK and R", error.Message);
    }

    /// <summary>
    /// DEFEITO P7: G2/G3 sem I/J/K nem R não é rejeitado. O centro fica no ponto de partida
    /// e o parser inventa um arco de raio 7,07 varrendo 315° para fora da placa — o caminho
    /// gerado passa por (-6,5,-2,7), que a prévia e o pré-voo passam a considerar.
    /// </summary>
    [Fact]
    public void ArcWithoutCenterOrRadius_InventsAnArc_CurrentBehavior()
    {
        var arc = Assert.Single(Arcs("G21 G90", "G0 X0 Y0 Z0", "G2 X10 Y10 F100"));

        Assert.Equal(0, arc.U, 6);
        Assert.Equal(0, arc.V, 6);
        Assert.Equal(Math.Sqrt(200) / 2, arc.Radius, 6);
        Assert.True(Math.Abs(arc.AngleSpan) > Math.PI, "o arco inventado varre mais de meia volta");
        Assert.True(arc.Interpolate(0.5).X < 0, "e sai para fora da placa");
    }

    /// <summary>
    /// DEFEITO P8: G18/G19 são aceitos e reemitidos, mas o GRBL 1.1 só suporta arcos no plano
    /// XY (error:20). Além disso ApplyProbeGrid recusa o arquivo depois.
    /// </summary>
    [Fact]
    public void ArcInZXPlane_IsAcceptedAndReEmitted_CurrentBehavior()
    {
        var file = Parse("G21 G90", "G0 X0 Y0 Z0", "G18", "G2 X0 Z10 I0 K5 F100");
        var arc = Assert.Single(file.Toolpath.OfType<Arc>());

        Assert.Equal(ArcPlane.ZX, arc.Plane);
        Assert.Contains("G18", file.GetGCode());
    }

    [Fact]
    public void FullCircleArc_IsKeptAndReEmittedWithItsEndpoint()
    {
        var arc = Assert.Single(Arcs("G21 G90", "G0 X10 Y0 Z-0.1", "G2 X10 Y0 I-10 J0 F100"));

        Assert.Equal(-2 * Math.PI, arc.AngleSpan, 6);
        Assert.Equal(10, arc.Radius, 6);
        Assert.Contains(Parse("G21 G90", "G0 X10 Y0 Z-0.1", "G2 X10 Y0 I-10 J0 F100").GetGCode(),
            g => g.StartsWith("G2 X10 Y0"));
    }

    // ---------------------------------------------------------------- desconhecidos

    /// <summary>
    /// DEFEITO P9: um G4 no fim da linha sem P depois estoura ArgumentOutOfRangeException
    /// (Words[i + 1] fora do intervalo) em vez de ParseException. O arquivo inteiro não abre.
    /// </summary>
    [Fact]
    public void DwellAtTheEndOfALine_CrashesTheParser_CurrentBehavior()
    {
        Assert.Throws<ArgumentOutOfRangeException>(() =>
            Parse("G21 G90", "G0 X0 Y0 Z0", "G1 X5 F100 G4"));
    }

    [Fact]
    public void DwellWithP_IsEmitted()
    {
        var file = Parse("G21 G90", "G0 X0 Y0 Z0", "G4 P0.5", "G1 X5 F100");

        Assert.Equal(0.5, Assert.Single(file.Toolpath.OfType<Dwell>()).Seconds, 6);
        Assert.Contains("G4 P0.5", file.GetGCode());
    }

    /// <summary>DEFEITO P10: "G4" sem P vira "comando desconhecido" e é descartado.</summary>
    [Fact]
    public void DwellWithoutP_IsWarnedAsUnknown_CurrentBehavior()
    {
        var file = Parse("G21 G90", "G0 X0 Y0 Z0", "G4");

        Assert.Empty(file.Toolpath.OfType<Dwell>());
        Assert.Contains(file.Warnings, w => w.Contains("ignoring unknown command G4"));
    }

    [Fact]
    public void UnknownGCodeWithoutAxes_IsWarnedAndDropped()
    {
        var file = Parse("G21 G90", "G64 P0.01", "G0 X0 Y0 Z0");

        Assert.Contains(file.Warnings, w => w.Contains("ignoring unknown command G64"));
        Assert.DoesNotContain(file.Toolpath, c => c is Line l && l.End.X == 0.01);
    }

    /// <summary>
    /// DEFEITO P11: um código desconhecido com palavras de eixo é executado como movimento no
    /// modo modal anterior. "G64 P0.01 X5 Y5" (tolerância de caminho do pcb2gcode) virou um G0
    /// para (5,5); uma spline G5 (que o Candle suporta) viraria uma reta.
    /// </summary>
    [Fact]
    public void UnknownGCodeWithAxes_BecomesAMove_CurrentBehavior()
    {
        var line = Lines("G21 G90", "G0 X0 Y0 Z0", "G64 P0.01 X5 Y5").Last();

        Assert.True(line.Rapid);
        Assert.Equal(5, line.End.X, 6);
    }

    [Fact]
    public void G28_IsRefusedWithADangerWarning()
    {
        var file = Parse("G21 G90", "G0 X0 Y0 Z5", "G28", "G0 X10 Y10");
        var after = file.Toolpath.OfType<Line>().Last();

        Assert.Contains(file.Warnings, w => w.StartsWith("DANGER") && w.Contains("G28"));
        Assert.False(after.StartValid);
    }

    /// <summary>DEFEITO P12: M98/M99 (subprograma) e outros M sem sentido para o GRBL são
    /// reemitidos literalmente; o GRBL responde error:20 e a linha é pulada.</summary>
    [Fact]
    public void SubroutineMcodesArePassedToTheMachine_CurrentBehavior()
    {
        var output = Parse("G21 G90", "G0 X0 Y0 Z0", "M98 P1000", "M99").GetGCode();

        Assert.Contains("M98", output);
        Assert.Contains("M99", output);
    }

    /// <summary>
    /// DEFEITO P13: o número de ferramenta é extraído da linha crua, comentário incluído.
    /// Um comentário "(Tool T3 - 0.8mm)" cria um TCode e o G-code emitido ganha um "T3".
    /// </summary>
    [Fact]
    public void ToolNumberInsideAComment_BecomesAToolChange_CurrentBehavior()
    {
        var file = Parse("G21 G90", "(Tool T3 - 0.8mm)", "G0 X0 Y0 Z0");

        Assert.Equal(3, Assert.Single(file.Toolpath.OfType<TCode>()).ToolNumber);
        Assert.Contains(file.GetGCode(), g => g.StartsWith("T3"));
    }

    /// <summary>DEFEITO P14: parêntese sem fechar aborta o carregamento (o Candle só ignora).</summary>
    [Fact]
    public void UnbalancedParenthesis_AbortsTheLoad_CurrentBehavior()
    {
        var error = Assert.Throws<ParseException>(() =>
            Parse("G21 G90", "G0 X0 Y0 Z0 (oops", "G1 X5 F100"));

        Assert.Contains("mismatched parentheses", error.Message);
    }

    [Fact]
    public void OProgramAndPercentAreIgnored()
    {
        var file = Parse("%", "O1000", "G21 G90", "G0 X0 Y0 Z0", "M30", "%");

        Assert.Contains(file.Warnings, w => w.Contains("O1000"));
        Assert.DoesNotContain(file.Warnings, w => w.Contains("%"));
    }

    /// <summary>DEFEITO P15 (menor): M3 e S são emitidos em linhas separadas, S depois de M3,
    /// então o spindle parte antes de a rotação ser escrita.</summary>
    [Fact]
    public void SpindleAndSpeedAreSplit_SpeedComesAfterM3_CurrentBehavior()
    {
        var output = Parse("G21 G90", "G0 X0 Y0 Z0", "M3 S1000", "G1 X5 F100").GetGCode();

        Assert.True(output.IndexOf("M3") < output.IndexOf("S1000"));
    }

    // ---------------------------------------------------------------- prévia / sentinelas

    [Fact]
    public void FirstMove_HasTheSentinelStart()
    {
        var first = Lines("G21 G90", "G0 Z5").Single();

        Assert.False(first.StartValid);
        Assert.Equal(Vector3.MinValue, first.Start);
    }

    /// <summary>
    /// DEFEITO P16: Min/Max (que alimentam pré-voo e prévia) ignoram movimentos com início
    /// desconhecido — o primeiro do arquivo e os que vêm depois de M6/G53/G92. O G0 para
    /// X100 depois do M6 não entra nos limites, então o pré-voo não vê que o job sai da área.
    /// </summary>
    [Fact]
    public void BoundsIgnoreMovesAfterAToolChange_CurrentBehavior()
    {
        var file = Parse(
            "G21 G90",
            "G0 X0 Y0 Z5",
            "G1 X1 Y1 F100",
            "M6",
            "G0 X100 Y100");

        Assert.Equal(1, file.Max.X, 6);
        Assert.Contains(file.Toolpath, c => c is Line l && l.Rapid && l.End.X == 100);
    }

    /// <summary>
    /// DEFEITO P16, ponta a ponta: os limites que o pré-voo usa vêm de GCodeFile.Min/Max, que
    /// ignora movimentos com início desconhecido. O G0 X400 depois do M6 é enviado à máquina
    /// (está nas linhas do job) mas não entra na checagem de área: o pré-voo libera o job.
    /// </summary>
    [Fact]
    public void PreflightDoesNotSeeAJumpAfterAToolChange_CurrentBehavior()
    {
        var file = Parse("G21 G90", "G0 X0 Y0 Z5", "G1 X1 Y1 F100", "M6", "G0 X400 Y400");
        var lines = file.GetGCode();

        var job = new Pulsar.Core.Safety.JobExtents(
            HasMotion: file.ContainsMotion,
            MinX: file.Min.X, MinY: file.Min.Y, MinZ: file.Min.Z,
            MaxX: file.Max.X, MaxY: file.Max.Y, MaxZ: file.Max.Z,
            ConfirmableWarnings: file.WarningsToConfirm,
            Lines: lines);

        var machine = new Pulsar.Core.Safety.MachineFacts(
            Connected: true, Idle: true, Homed: true,
            ZeroX: true, ZeroY: true, ZeroZ: true,
            HeightMapApplied: true, HeightMapComplete: true);

        var result = Pulsar.Core.Safety.JobPreflight.Check(
            machine, new Pulsar.Core.Safety.MachineLimits(450, 450, 80, 5, 5, 3), job);

        Assert.Contains(lines, l => l.Contains("X400"));
        Assert.True(file.Max.X < 2, "os limites param no primeiro corte");
        Assert.True(result.CanRun, string.Join(" | ", result.Blocks));
    }
}
