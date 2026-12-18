using System.Globalization;
using System.Text.RegularExpressions;
using Pulsar.Engine;
using Pulsar.Engine.GCode;
using Pulsar.Core.GCode;
using Xunit;

namespace Pulsar.Core.Tests;

/// <summary>
/// Regras do <see cref="LevelingTransform"/>: o mapa de altura só desloca o que corta (H1), o
/// rápido nunca recebe o mapa e sobe antes de atravessar (H2), e o que não pode ser nivelado é
/// recusado com mensagem exibível.
/// </summary>
public class LevelingTransformTests
{
    /// <summary>Grade 3x3 de 0 a 20 mm com a altura dada por uma função.</summary>
    private static ProbeGrid Map(Func<double, double, double> height)
    {
        var grid = new ProbeGrid(new Point2(0, 0), new Point2(20, 20), 3, 3);

        for (int x = 0; x < grid.SizeX; x++)
        {
            for (int y = 0; y < grid.SizeY; y++)
            {
                var point = grid.Node(x, y);
                grid.Record(x, y, height(point.X, point.Y));
            }
        }

        return grid;
    }

    private static ProbeGrid FlatMap(double height) => Map((_, _) => height);

    private static double? ZOf(string line)
    {
        var match = Regex.Match(line, @"Z(-?\d+(?:\.\d+)?)");

        return match.Success
            ? double.Parse(match.Groups[1].Value, CultureInfo.InvariantCulture)
            : null;
    }

    [Fact]
    public void Cut_FollowsTheMapHeight()
    {
        var lines = new[]
        {
            "G90",
            "G21",
            "G0 X0 Y0 Z5",
            "G1 Z-0.1 F60",
            "G1 X20 Y0 F200",
        };

        var result = LevelingTransform.Apply(lines, FlatMap(0.02));

        Assert.Equal(-0.08, ZOf(result[3]));
        Assert.Equal(-0.08, ZOf(result[4]));
    }

    /// <summary>
    /// H1: é o defeito que afundava a fresa. Um G1 em Z0.5 é deslocamento e não pode receber o
    /// mapa, por mais baixa que seja a região medida.
    /// </summary>
    [Fact]
    public void FeedMoveAboveTheSurface_IsNotMapped()
    {
        var lines = new[]
        {
            "G90",
            "G21",
            "G0 Z5",
            "G1 Z0.5 F200",
            "G1 X10 Y0",
        };

        var result = LevelingTransform.Apply(lines, FlatMap(-1.0));

        Assert.Equal(0.5, ZOf(result[3]));
        Assert.Equal("G1 X10 Y0", result[4]);
    }

    /// <summary>Com o mapa a -1,0 mm e nada cortando, o arquivo tem de sair idêntico.</summary>
    [Fact]
    public void ANegativeMap_DoesNotTurnATravelIntoACut()
    {
        var lines = new[]
        {
            "G90",
            "G21",
            "G0 X0 Y0 Z5",
            "G1 Z0.5",
            "G1 X10 Y0",
            "G0 Z5",
        };

        var result = LevelingTransform.Apply(lines, FlatMap(-1.0));

        Assert.Equal(lines, result);
    }

    [Fact]
    public void ACutOnALowRegion_FollowsTheMapDownwards()
    {
        var result = LevelingTransform.Apply(
            new[] { "G90", "G21", "G0 X0 Y0 Z5", "G1 Z-0.1 F60" },
            FlatMap(-1.0));

        Assert.Equal(-1.1, ZOf(result[3]));
    }

    /// <summary>
    /// O mapa é aplicado uma vez por ponto: o segundo G1, sem Z, recalcula a partir do Z nominal
    /// do arquivo (-0,1) e da altura do mapa naquele XY, não a partir do Z já corrigido.
    /// </summary>
    [Fact]
    public void ConsecutiveCuts_DoNotAddTheMapTwice()
    {
        var map = Map((x, _) => 0.05 * x);

        var result = LevelingTransform.Apply(
            new[] { "G90", "G21", "G0 X0 Y0 Z5", "G1 Z-0.1 F60", "G1 X10 Y0 F200" },
            map);

        Assert.Equal(-0.1, ZOf(result[3])!.Value, 6);
        Assert.Equal(0.4, ZOf(result[4])!.Value, 6);
    }

    [Fact]
    public void RapidAcrossTheBoard_RisesToTheClearanceFirst()
    {
        var lines = new[]
        {
            "G90",
            "G21",
            "G0 X0 Y0 Z1",
            "G1 Z-0.1 F60",
            "G1 X5 Y0 F200",
            "G0 X10 Y0",
        };

        var result = LevelingTransform.Apply(lines, FlatMap(0));

        Assert.Equal(lines.Length + 1, result.Count);
        Assert.Equal("G0 Z5", result[^2]);
        Assert.Equal("G0 X10 Y0", result[^1]);
    }

    [Fact]
    public void RapidThatOnlyChangesZ_IsNotLifted()
    {
        var lines = new[] { "G90", "G21", "G0 X0 Y0 Z1", "G1 Z-1 F60", "G0 Z5" };

        var result = LevelingTransform.Apply(lines, FlatMap(0));

        Assert.Equal(lines, result);
    }

    [Fact]
    public void NonMotionLines_AreKeptVerbatim()
    {
        var lines = new[]
        {
            "(cabeçalho do CAM)",
            "G90 G21 G17",
            "G91.1",
            "F200",
            "M3 S1000",
            "G4 P0.2",
            "G0 X0 Y0 Z5",
            "G1 Z-0.1 F60",
        };

        var result = LevelingTransform.Apply(lines, FlatMap(0));

        for (int i = 0; i < 7; i++)
        {
            Assert.Equal(lines[i], result[i]);
        }
    }

    [Theory]
    [InlineData("G2 X10 Y0 I5 J0 F100", "G2")]
    [InlineData("G03 X10 Y0 I5 J0 F100", "G3")]
    [InlineData("G91", "G91")]
    [InlineData("G18", "G18")]
    [InlineData("G19", "G19")]
    [InlineData("G20", "G20")]
    public void FilesThatCannotBeLevelled_AreRefusedWithADisplayableMessage(string line, string token)
    {
        var exception = Assert.Throws<InvalidOperationException>(() =>
            LevelingTransform.Apply(new[] { "G90", "G21", "G0 Z5", line }, FlatMap(0)));

        Assert.Contains("mapa de altura", exception.Message);
        Assert.Contains(token, exception.Message);
        Assert.Contains("linha 4", exception.Message);
    }

    [Fact]
    public void AnIncompleteMap_IsRefusedBeforeTouchingTheFile()
    {
        var grid = new ProbeGrid(new Point2(0, 0), new Point2(20, 20), 3, 3);

        var exception = Assert.Throws<InvalidOperationException>(() =>
            LevelingTransform.Apply(new[] { "G90", "G0 Z5" }, grid));

        Assert.Contains("incompleto", exception.Message);
    }

    /// <summary>Nenhuma linha gerada pode ter vírgula decimal, mesmo com a cultura da UI em pt-BR.</summary>
    [Fact]
    public void UnderPtBrCulture_NoGeneratedLineCarriesADecimalComma()
    {
        var previous = CultureInfo.CurrentCulture;
        CultureInfo.CurrentCulture = new CultureInfo("pt-BR");

        try
        {
            var lines = new[]
            {
                "G21 G90",
                "G0 X0 Y0 Z5",
                "G1 Z-0.1 F60",
                "G1 X10.5 Y0 F200",
                "G0 X0 Y0",
            };

            var result = LevelingTransform.Apply(lines, Map((x, _) => 0.05 * x));

            Assert.All(result, line => Assert.DoesNotMatch(@"\d,\d", line));
            Assert.Contains("G1 Z-0.1 F60", result);
        }
        finally
        {
            CultureInfo.CurrentCulture = previous;
        }
    }

    /// <summary>
    /// Caminho real: sanitizador e depois mapa. O G1 em Z0.5 vira G0 antes de o mapa ser aplicado,
    /// então nem o mapa negativo nem a correção de folga podem levá-lo para baixo de zero.
    /// </summary>
    [Fact]
    public void SanitizedTravelOverADeepRegion_StaysAboveTheSurface()
    {
        var sanitized = GCodeSanitizer.Apply(new[]
        {
            "G21 G90",
            "G0 Z5",
            "G1 Z0.5 F200",
            "G1 X10 Y0",
        });

        var leveled = LevelingTransform.Apply(sanitized.Lines, FlatMap(-1.0));

        Assert.Contains(leveled, line => line.StartsWith("G0 Z0.5", StringComparison.Ordinal));
        Assert.All(leveled, line => Assert.True(ZOf(line) is not double z || z > 0, line));
    }

    /// <summary>
    /// Um job de isolamento de verdade (CAM externo, Z de corte -0,05 mm, rápidos em Z5): nada é
    /// bloqueado, nenhum movimento se perde e todo corte sai com o Z do arquivo mais o mapa.
    /// </summary>
    [Fact]
    public void ARealIsolationJob_IsLevelledWithoutLosingMoves()
    {
        string path = Path.Combine(AppContext.BaseDirectory, "fixtures", "cam-externo-exemplo.nc");
        var program = GCodeProgram.Load(path);
        Assert.True(program.IsValid, string.Join("; ", program.Problems));
        var normalized = program.Normalized;

        var sanitized = GCodeSanitizer.Apply(normalized);

        Assert.Empty(sanitized.Blocks);

        var leveled = LevelingTransform.Apply(sanitized.Lines, Map((x, y) => 0.001 * x - 0.001 * y));

        Assert.Equal(sanitized.Lines.Count, leveled.Count);

        foreach (string line in leveled)
        {
            double? z = ZOf(line);

            if (line.StartsWith("G1 ", StringComparison.Ordinal) && z is double cut)
            {
                // Nominal -0,05 mm plus a map that stays within +-0,02 mm.
                Assert.InRange(cut, -0.07, -0.03);
            }

            if (line.StartsWith("G0 ", StringComparison.Ordinal))
            {
                Assert.True(z is not double rapid || rapid >= 0, line);
            }
        }

        var before = GCodeProgram.Parse(sanitized.Lines);
        var after = GCodeProgram.Parse(leveled);

        Assert.True(after.IsValid, string.Join("; ", after.Problems));
        Assert.Equal(before.Moves.Count, after.Moves.Count);
    }
}
