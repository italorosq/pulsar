using Pulsar.Core.Jobs;
using Xunit;

namespace Pulsar.Core.Tests;

/// <summary>
/// O core vendorizado interrompe o stream num M6 sem avisar a tela: a linha não vai para a GRBL e
/// o job fica parado para sempre. Estes testes fixam o mapa que o app usa para descobrir onde
/// parou e qual ferramenta pedir — perder um M6 é perder o job inteiro.
/// </summary>
public class ToolChangeMapTests
{
    [Fact]
    public void FileWithoutToolChangeHasNoStops()
    {
        var lines = new[]
        {
            "G21", "G90", "G0 Z5", "G0 X0 Y0", "G1 Z-0.1 F100", "G1 X10 Y0 F300", "M5",
        };

        Assert.Empty(ToolChangeMap.Scan(lines));
        Assert.Empty(ToolChangeMap.Scan(Array.Empty<string>()));
    }

    [Fact]
    public void ToolOnTheSameLineAsTheM6()
    {
        var lines = new[] { "G21", "G90", "G0 X0 Y0", "M6 T1", "G1 Z-0.1 F100" };

        var stop = Assert.Single(ToolChangeMap.Scan(lines));

        Assert.Equal(3, stop.LineIndex);
        Assert.Equal(1, stop.ToolNumber);
        Assert.Equal("M6 T1", stop.Line);
    }

    [Fact]
    public void ToolOnThePreviousLine()
    {
        var lines = new[] { "G21", "T7", "M6", "G0 Z5" };

        var stop = Assert.Single(ToolChangeMap.Scan(lines));

        Assert.Equal(2, stop.LineIndex);
        Assert.Equal(7, stop.ToolNumber);
        Assert.Equal("M6", stop.Line);
    }

    [Fact]
    public void ToolThreeLinesBeforeTheM6()
    {
        var lines = new[] { "T3", "G0 Z5", "G0 X0 Y0", "M6", "G1 Z-0.1 F100" };

        var stop = Assert.Single(ToolChangeMap.Scan(lines));

        Assert.Equal(3, stop.LineIndex);
        Assert.Equal(3, stop.ToolNumber);
    }

    [Fact]
    public void TheLastToolBeforeTheM6Wins()
    {
        var lines = new[] { "T1", "T2", "G4 P1", "M6" };

        Assert.Equal(2, Assert.Single(ToolChangeMap.Scan(lines)).ToolNumber);
    }

    [Fact]
    public void ToolInsideACommentDoesNotCount()
    {
        // (T2) é só o nome da fresa no comentário do FlatCAM; ; T9 idem. Nenhum troca de verdade.
        var lines = new[]
        {
            "(T2)",
            "(Tool for isolation)",
            "; T9",
            "G0 Z5",
            "M6",
        };

        var stop = Assert.Single(ToolChangeMap.Scan(lines));

        // Sem T real no arquivo, a ferramenta é 0 (desconhecida) — nunca herdar o comentário.
        Assert.Equal(0, stop.ToolNumber);
        Assert.Equal(4, stop.LineIndex);
    }

    [Fact]
    public void M06IsAToolChange()
    {
        var lines = new[] { "T1", "M06", "G0 Z5" };

        var stop = Assert.Single(ToolChangeMap.Scan(lines));

        Assert.Equal(1, stop.LineIndex);
        Assert.Equal(1, stop.ToolNumber);
        Assert.True(ToolChangeMap.IsToolChangeLine("M06"));
    }

    [Fact]
    public void TwoDistinctM6AreTwoStops()
    {
        var lines = new[]
        {
            "T1", "M6",
            "G0 Z5", "G0 X10 Y10", "G1 Z-0.1 F100", "G1 X20 Y10 F300",
            "T2", "M6",
            "G0 Z5",
        };

        var stops = ToolChangeMap.Scan(lines);

        Assert.Equal(2, stops.Count);
        Assert.Equal(new[] { 1, 7 }, stops.Select(stop => stop.LineIndex));
        Assert.Equal(new[] { 1, 2 }, stops.Select(stop => stop.ToolNumber));
    }

    [Fact]
    public void DuplicateM6OnAdjacentLinesIsOneStop()
    {
        // FlatCAM repete o M6 logo depois do primeiro; pedir a ferramenta duas vezes trava o
        // operador num diálogo que não faz sentido.
        var lines = new[] { "T1", "M6", "M6", "G0 Z5" };

        var stop = Assert.Single(ToolChangeMap.Scan(lines));

        Assert.Equal(1, stop.LineIndex);
        Assert.Equal(1, stop.ToolNumber);
    }

    [Fact]
    public void ThreeAdjacentM6WithTheSameToolAreStillOneStop()
    {
        // A regra do FlatCAM vale em cadeia: o 3º M6 não é adjacente ao 1º que sobrou na lista.
        var lines = new[] { "T1", "M6", "M6", "M6", "G0 Z5" };

        var stop = Assert.Single(ToolChangeMap.Scan(lines));

        Assert.Equal(1, stop.LineIndex);
        Assert.Equal(1, stop.ToolNumber);
    }

    [Fact]
    public void TwoAdjacentM6WithDifferentToolsAreTwoStops()
    {
        var lines = new[] { "T1", "M6", "M6 T2", "G0 Z5" };

        var stops = ToolChangeMap.Scan(lines);

        Assert.Equal(2, stops.Count);
        Assert.Equal(new[] { 1, 2 }, stops.Select(stop => stop.LineIndex));
        Assert.Equal(new[] { 1, 2 }, stops.Select(stop => stop.ToolNumber));
    }

    [Fact]
    public void M6WithoutAnyToolIsToolZero()
    {
        var lines = new[] { "G21", "G0 Z5", "M6" };

        var stop = Assert.Single(ToolChangeMap.Scan(lines));

        Assert.Equal(0, stop.ToolNumber);
        Assert.Equal(2, stop.LineIndex);
    }

    [Fact]
    public void ToolWordTouchingTheM6IsNotAToolChangeForTheCore()
    {
        // O core classifica com \bM0*6\b: em "M6T1" não há fronteira entre 6 e T, então a linha
        // seria enviada à GRBL e voltaria como error:20. O scanner segue a mesma regra.
        // (O carregador do app normaliza "M6T1" para "M6 T1" antes de chegar aqui.)
        Assert.Empty(ToolChangeMap.Scan(new[] { "M6T1" }));
        Assert.False(ToolChangeMap.IsToolChangeLine("M6T1"));

        // "M 6" também não é pausa para o core.
        Assert.Empty(ToolChangeMap.Scan(new[] { "T2", "M 6" }));
        Assert.False(ToolChangeMap.IsToolChangeLine("M 6"));
    }

    [Fact]
    public void CommentedOutToolChangeIsIgnored()
    {
        var lines = new[] { "(M6)", "; M6", "(pause before M6)", "M6" };

        var stop = Assert.Single(ToolChangeMap.Scan(lines));

        Assert.Equal(3, stop.LineIndex);
        Assert.False(ToolChangeMap.IsToolChangeLine("(M6)"));
        Assert.False(ToolChangeMap.IsToolChangeLine("; M6"));
        Assert.False(ToolChangeMap.IsToolChangeLine("G1 X10 M60"));
        Assert.False(ToolChangeMap.IsToolChangeLine("G0 X0 Y0"));
    }

    [Fact]
    public void PausedAtReportsTheLineTheStreamStoppedOn()
    {
        // O core incrementa FilePosition antes de virar Manual: a linha do M6 é FilePosition - 1.
        var lines = new[] { "G21", "T4", "G0 Z5", "M6", "G1 Z-0.1 F100" };

        var stop = ToolChangeMap.PausedAt(lines, 4);

        Assert.NotNull(stop);
        Assert.Equal(3, stop!.LineIndex);
        Assert.Equal(4, stop.ToolNumber);
        Assert.Equal("M6", stop.Line);
    }

    [Fact]
    public void PausedAtPrefersTheToolOnTheM6Line()
    {
        var lines = new[] { "T1", "M6 T2" };

        Assert.Equal(2, ToolChangeMap.PausedAt(lines, 2)!.ToolNumber);
    }

    [Fact]
    public void PausedAtIsNullOutsideTheFile()
    {
        var lines = new[] { "T1", "M6" };

        Assert.Null(ToolChangeMap.PausedAt(lines, 0));
        Assert.Null(ToolChangeMap.PausedAt(lines, -1));
        Assert.Null(ToolChangeMap.PausedAt(lines, 3));
        Assert.Null(ToolChangeMap.PausedAt(Array.Empty<string>(), 1));
    }

    [Fact]
    public void PausedAtIsNullOnAnOrdinaryLine()
    {
        // Pausa por outro motivo (M0, porta aberta): o app não pode pedir troca de ferramenta.
        var lines = new[] { "T1", "M6", "G1 X10 Y0 F300", "(T2)", "; M6" };

        Assert.Null(ToolChangeMap.PausedAt(lines, 3));
        Assert.Null(ToolChangeMap.PausedAt(lines, 4));
        Assert.Null(ToolChangeMap.PausedAt(lines, 5));
    }

    [Fact]
    public void PausedAtStillReportsTheSecondOfTwoAdjacentM6()
    {
        // Mesmo com o mapa deduplicado, parar na segunda linha precisa devolver alguma coisa:
        // devolver null aqui congela o job, que é exatamente o bug que estamos consertando.
        var lines = new[] { "T1", "M6", "M6", "G0 Z5" };

        var stop = ToolChangeMap.PausedAt(lines, 3);

        Assert.NotNull(stop);
        Assert.Equal(2, stop!.LineIndex);
        Assert.Equal(1, stop.ToolNumber);
    }

    [Fact]
    public void AFlatCamProgramMapsEveryToolChange()
    {
        var lines = new[]
        {
            "G21",
            "G90",
            "(T1: 0.2mm isolation)",
            "T1",
            "M6",
            "G0 Z5.000",
            "G0 X10.000 Y10.000",
            "G1 Z-0.100 F100",
            "G1 X20.000 Y10.000 F300",
            "T2",
            "M6",
            "M6",
            "G0 Z5.000",
            "G0 X30.000 Y10.000",
            "M5",
        };

        var stops = ToolChangeMap.Scan(lines);

        Assert.Equal(2, stops.Count);
        Assert.Equal(4, stops[0].LineIndex);
        Assert.Equal(1, stops[0].ToolNumber);
        Assert.Equal(10, stops[1].LineIndex);
        Assert.Equal(2, stops[1].ToolNumber);
    }

    [Fact]
    public void Normalize_SplitsToolWordOffTheM6()
    {
        var result = ToolChangeMap.Normalize(new[] { "T1", "M6T1", "G0 X0" });

        Assert.Equal(new[] { "T1", "M6 T1", "G0 X0" }, result);
    }

    [Fact]
    public void Normalize_FixesSpaceBetweenMAnd6AndKeepsLineCount()
    {
        var lines = new[] { "M 6", "M06", "G1 X1" };
        var result = ToolChangeMap.Normalize(lines);

        Assert.Equal(lines.Length, result.Count);
        Assert.Equal("M6", result[0]);
        Assert.True(ToolChangeMap.IsToolChangeLine(result[0]));
    }
}
