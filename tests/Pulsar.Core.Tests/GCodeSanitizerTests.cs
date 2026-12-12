using System.Globalization;
using System.Text.RegularExpressions;
using coppercli.Core.GCode;
using coppercli.Core.GCode.GCodeCommands;
using Pulsar.Core.GCode;
using Xunit;

namespace Pulsar.Core.Tests;

/// <summary>
/// Regras do <see cref="GCodeSanitizer"/>: cada teste fixa um defeito do parser vendorizado
/// (P1, P2, P8, P9, P10, P11, P12, P13, P14) ou uma regra de segurança do mapa de altura (H1/H2),
/// conforme <c>artifacts/audit/04-parser-heightmap.md</c>.
/// </summary>
public class GCodeSanitizerTests
{
    private static string All(IEnumerable<string> lines) => string.Join("\n", lines);

    [Fact]
    public void LeadingDotAndPlusSign_AreNormalized()
    {
        // P1/P2: "G1 X.5 Y+1.5" perdia a linha inteira sem aviso.
        var result = GCodeSanitizer.Apply(new[] { "G1 X.5 Y+1.5" });

        Assert.Equal("G1 X0.5 Y1.5", Assert.Single(result.Lines));
        Assert.Empty(result.Blocks);
        Assert.NotEmpty(result.Fixes);
    }

    [Fact]
    public void NegativelySignedNumberWithoutADigit_IsNormalizedWithItsSign()
    {
        var result = GCodeSanitizer.Apply(new[] { "G1 Z-.1 F60" });

        Assert.Equal("G1 Z-0.1 F60", Assert.Single(result.Lines));
    }

    /// <summary>
    /// O contorno do P1 só vale se a geometria voltar a existir depois do parse: antes o arquivo
    /// tinha um único movimento (o G0 do preâmbulo).
    /// </summary>
    [Fact]
    public void SanitizedLeadingDot_MakesTheCutReachTheToolpath()
    {
        var result = GCodeSanitizer.Apply(new[]
        {
            "G21 G90",
            "G0 X0 Y0 Z-1",
            "G1 X.5 Y.5 F100",
        });

        var file = GCodeFile.FromList(result.Lines);
        var cut = Assert.Single(file.Toolpath.OfType<Line>(), line => !line.Rapid);

        Assert.Equal(0.5, cut.End.X, 6);
        Assert.Equal(0.5, cut.End.Y, 6);
    }

    [Fact]
    public void DwellAtTheEndOfTheLine_DoesNotCrashAndGetsP0()
    {
        // P9: o parser acessava Words[i + 1] fora do intervalo e derrubava o carregamento.
        var result = GCodeSanitizer.Apply(new[] { "G1 X5 F100 G4" });

        Assert.Equal("G1 X5 F100 G4 P0", Assert.Single(result.Lines));

        var file = GCodeFile.FromList(result.Lines);
        Assert.Contains(file.Toolpath, command => command is Dwell);
    }

    [Fact]
    public void DwellWithThePBeforeTheCode_KeepsItsTimeAndDoesNotCrash()
    {
        var result = GCodeSanitizer.Apply(new[] { "P2 G4" });

        Assert.Equal("G4 P2", Assert.Single(result.Lines).Trim());

        var file = GCodeFile.FromList(result.Lines);
        Assert.Contains(file.Toolpath, command => command is Dwell dwell && dwell.Seconds == 2);
    }

    [Fact]
    public void FeedMoveAboveTheSurface_BecomesARapid()
    {
        // H1: um G1 em Z0.5 é deslocamento; como G0 o mapa nunca o empurra para baixo.
        var result = GCodeSanitizer.Apply(new[] { "G0 Z5", "G1 Z0.5", "G1 X10 Y0" });

        Assert.Contains("G0 Z0.5", result.Lines);
        Assert.DoesNotContain(result.Lines, line => line.StartsWith("G1", StringComparison.Ordinal));
    }

    [Fact]
    public void FeedMoveBelowTheSurface_StaysAFeedMove()
    {
        var result = GCodeSanitizer.Apply(new[] { "G0 Z5", "G1 Z-0.1 F60", "G1 X10 Y0 F200" });

        Assert.Equal("G1 Z-0.1 F60", result.Lines[1]);
        Assert.Equal("G1 X10 Y0 F200", result.Lines[2]);
    }

    [Fact]
    public void RapidThatChangesXYBelowZero_IsLiftedFirst()
    {
        // H2: G0 X10 Y0 com Z modal -1 atravessava a placa.
        var result = GCodeSanitizer.Apply(new[] { "G21 G90", "G0 X0 Y0 Z-1", "G0 X10 Y0" });

        Assert.Equal(new[] { "G21 G90", "G0 X0 Y0 Z-1", "G0 Z5", "G0 X10 Y0" }, result.Lines);
        Assert.Contains(result.Fixes, fix => fix.Contains("G0 Z5"));
    }

    [Fact]
    public void RapidThatChangesNothingInXY_IsNotLifted()
    {
        var result = GCodeSanitizer.Apply(new[] { "G0 X0 Y0 Z-1", "G0 Z-2", "G1 Z-3 F60" });

        Assert.Equal(new[] { "G0 X0 Y0 Z-1", "G0 Z-2", "G1 Z-3 F60" }, result.Lines);
    }

    [Theory]
    [InlineData("G91", "G91")]
    [InlineData("G 91", "G91")]
    [InlineData("G05", "G5")]
    [InlineData("G5 X10 Y10 I2 J2 P3 Q3 F100", "G5")]
    [InlineData("G5.1 X0 Y0", "G5.1")]
    [InlineData("G64 P0.01 X5 Y5", "G64")]
    [InlineData("G18", "G18")]
    [InlineData("G19", "G19")]
    [InlineData("M98 P1000", "M98")]
    [InlineData("M99", "M99")]
    public void UnsupportedCommands_AreDroppedAndReported(string line, string token)
    {
        var result = GCodeSanitizer.Apply(new[] { "G21 G90", line, "G1 X1 Y1 F100" });

        Assert.DoesNotContain(result.Lines, kept => kept.Trim() == line.Trim());
        Assert.Single(result.Blocks);
        Assert.Contains(token, result.Blocks[0], StringComparison.Ordinal);
        Assert.True(result.HasBlocks);
    }

    /// <summary>
    /// G91.1 (centros de arco incrementais) está no cabeçalho de todo arquivo emitido: bloquear
    /// essa linha derrubaria todos os jobs.
    /// </summary>
    [Fact]
    public void ArcCenterModeIncremental_IsNotBlocked()
    {
        var result = GCodeSanitizer.Apply(new[] { "G90", "G91.1", "G21", "G17" });

        Assert.Empty(result.Blocks);
        Assert.Equal(new[] { "G90", "G91.1", "G21", "G17" }, result.Lines);
    }

    /// <summary>
    /// Descartar o G18 e deixar o G2 seguinte seria pior: o arco seria reemitido no plano XY e
    /// viraria outra curva. O arco do plano descartado também sai.
    /// </summary>
    [Fact]
    public void ArcInADroppedPlane_IsDroppedToo()
    {
        var result = GCodeSanitizer.Apply(new[] { "G18", "G2 X0 Z10 I0 K5", "G17", "G2 X10 Y0 I5 J0" });

        Assert.Equal(2, result.Blocks.Count);
        Assert.Equal(new[] { "G17", "G2 X10 Y0 I5 J0" }, result.Lines);
    }

    [Fact]
    public void ToolNumberInsideAComment_IsRemoved()
    {
        // P13: o comentário virava uma troca de ferramenta de verdade.
        var result = GCodeSanitizer.Apply(new[]
        {
            "G0 X0 Y0 (Tool T3 - 0.8mm)",
            "M3 S1000",
            "G1 X10 Y10 F100 ; troca T7 depois",
        });

        Assert.DoesNotContain("T3", All(result.Lines));
        Assert.DoesNotContain("T7", All(result.Lines));

        var file = GCodeFile.FromList(result.Lines);
        Assert.DoesNotContain(file.Toolpath, command => command is TCode);
    }

    [Fact]
    public void UnclosedParenthesis_IsClosedInsteadOfAbortingTheLoad()
    {
        // P14: um parêntese sem fechar impedia abrir o arquivo.
        var result = GCodeSanitizer.Apply(new[] { "G0 X0 Y0 (oops" });

        Assert.Equal("G0 X0 Y0 (oops)", Assert.Single(result.Lines));

        var file = GCodeFile.FromList(result.Lines);
        Assert.NotEmpty(file.Toolpath);
    }

    [Fact]
    public void StrayClosingParenthesis_IsRemoved()
    {
        var result = GCodeSanitizer.Apply(new[] { "G0 X0 Y0 ) (nota" });

        Assert.Equal("G0 X0 Y0  (nota)", Assert.Single(result.Lines));

        var file = GCodeFile.FromList(result.Lines);
        Assert.NotEmpty(file.Toolpath);
    }

    [Fact]
    public void LinesAlreadySafe_AreKeptVerbatim()
    {
        var lines = new[]
        {
            "G90",
            "G91.1",
            "G21",
            "G17",
            "F200",
            "G0 X0 Y0 Z5",
            // M3/M5 saem do stream (spindle manual): ver GCodeSanitizerSpindleTests.
            "G4 P0.2",
            "G1 Z-0.1 F60",
            "G1 X10 Y0 F200",
        };

        var result = GCodeSanitizer.Apply(lines);

        Assert.Equal(lines, result.Lines);
        Assert.Empty(result.Fixes);
        Assert.Empty(result.Blocks);
    }

    /// <summary>Nenhuma linha gerada pode ter vírgula decimal, mesmo com a cultura da UI em pt-BR.</summary>
    [Fact]
    public void UnderPtBrCulture_NoGeneratedLineCarriesADecimalComma()
    {
        var previous = CultureInfo.CurrentCulture;
        CultureInfo.CurrentCulture = new CultureInfo("pt-BR");

        try
        {
            var result = GCodeSanitizer.Apply(new[]
            {
                "G21 G90",
                "G0 X0 Y0 Z-1.5",
                "G1 Z-.1 F60",
                "G1 X.5 Y+1.5 F100.25",
                "G0 X10.5 Y0",
            });

            Assert.All(result.Lines, line => Assert.DoesNotMatch(@"\d,\d", line));
            Assert.Contains("G1 X0.5 Y1.5 F100.25", result.Lines);
        }
        finally
        {
            CultureInfo.CurrentCulture = previous;
        }
    }

    [Fact]
    public void ClearanceIsWrittenWithTheInvariantSeparator()
    {
        var result = GCodeSanitizer.Apply(new[] { "G0 X0 Y0 Z-1", "G0 X10 Y0" }, clearanceMm: 5.5);

        Assert.Contains("G0 Z5.5", result.Lines);
        Assert.All(result.Lines, line => Assert.DoesNotMatch(@"\d,\d", line));
    }

    /// <summary>
    /// S1/S2 (artifacts/audit/07-safety-security.md): G53, G10, G43.1 e G38.x mudam o quadro de
    /// referência ou comandam a sonda no meio do job — nenhum pode chegar à máquina pelo stream do
    /// arquivo. O zero do Pulsar usa G10 gerado pelo serviço, nunca essas linhas.
    /// </summary>
    [Fact]
    public void MachineCoordinates_G53_IsBlockedWithItsNeighborsIntact()
    {
        var result = GCodeSanitizer.Apply(new[] { "G0 Z5", "G53 G0 X400", "G0 Z-1", "G1 X5 F100" });

        Assert.Contains(result.Lines, l => l.StartsWith("G0 Z5"));
        Assert.Contains(result.Lines, l => l.StartsWith("G0 Z-1"));
        Assert.Contains(result.Lines, l => l.StartsWith("G1 X5"));
        Assert.DoesNotContain(result.Lines, l => l.Contains("G53"));
        Assert.Contains(result.Blocks, b => b.Contains("G53"));
    }

    [Fact]
    public void OffsetWrite_G10_IsBlocked()
    {
        var result = GCodeSanitizer.Apply(new[] { "G10 L20 P1 X5 Y5", "G1 X10 F100" });

        Assert.DoesNotContain(result.Lines, l => l.Contains("G10"));
        Assert.Contains(result.Blocks, b => b.Contains("G10"));
    }

    [Fact]
    public void ToolLengthOffset_G43_1_IsBlocked()
    {
        var result = GCodeSanitizer.Apply(new[] { "G43.1 Z5", "G1 X10 F100" });

        Assert.DoesNotContain(result.Lines, l => l.Contains("G43.1"));
        Assert.Contains(result.Blocks, b => b.Contains("G43.1"));
    }

    [Theory]
    [InlineData("G38.2 Z-5 F50")]
    [InlineData("G38.3 Z-5 F50")]
    [InlineData("G38.4 Z5 F50")]
    [InlineData("G38")]
    public void ProbeCycle_G38_IsBlocked(string probeLine)
    {
        var result = GCodeSanitizer.Apply(new[] { probeLine, "G1 X10 F100" });

        Assert.DoesNotContain(result.Lines, l => l.Contains("G38"));
        Assert.Contains(result.Blocks, b => b.Contains("G38"));
    }
}
