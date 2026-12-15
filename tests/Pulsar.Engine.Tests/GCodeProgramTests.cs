using Pulsar.Engine;
using Pulsar.Engine.GCode;

namespace Pulsar.Engine.Tests;

public class GCodeProgramTests
{
    private static GCodeProgram P(params string[] lines) => GCodeProgram.Parse(lines);

    private static void Refused(GCodeProgram program, string reason)
    {
        Assert.False(program.IsValid);
        Assert.Contains(program.Problems, p => p.Message.Contains(reason, StringComparison.OrdinalIgnoreCase));
    }

    [Fact]
    public void Leading_Dot_Numbers_Keep_Their_Value()
    {
        var program = P("G21 G90", "G0 X0 Y0 Z1", "G1 X.5 Y-.25 Z-.1 F100");
        Assert.True(program.IsValid);
        var cut = program.Moves[^1];
        Assert.Equal(new Point3(0.5, -0.25, -0.1), cut.End);
        Assert.True(cut.Cuts);
        Assert.Contains("G1 X0.5 Y-0.25 Z-0.1 F100", program.Normalized);
    }

    [Fact]
    public void Dwell_Needs_P_And_Is_Kept()
    {
        var program = P("G4 P0.5");
        Assert.Equal(0.5, Assert.Single(program.Dwells).Seconds, 6);
        Assert.Contains("G4 P0.5", program.Normalized);
        Refused(P("G4"), "G4 sem P");
    }

    [Fact]
    public void Inches_Are_Converted_And_Need_Confirmation()
    {
        var program = P("G20 G90", "G0 X0 Y0 Z0", "G1 X1 F10");
        Assert.True(program.IsValid);
        Assert.Equal(25.4, program.Moves[^1].End.X, 6);
        Assert.Equal(254, program.Moves[^1].Feed, 6);
        Assert.Contains(program.WarningsToConfirm, w => w.Contains("polegadas"));
        Assert.Contains("G1 X25.4 F254", program.Normalized);
        Assert.Equal(GCodeProgram.NormalizedHeader, program.Normalized[0]);
        Assert.DoesNotContain(program.Normalized.Skip(1), l => l.Contains("G20"));
    }

    [Fact]
    public void Relative_Moves_Become_Absolute()
    {
        var program = P("G90 G0 X10 Y10 Z5", "G91", "G0 X5", "G1 Z-6 F100");
        Assert.True(program.IsValid);
        Assert.Equal(new Point3(15, 10, -1), program.Moves[^1].End);
        Assert.Contains("G0 X15", program.Normalized);
        Assert.Contains("G1 Z-1 F100", program.Normalized);
        Assert.DoesNotContain(program.Normalized.Skip(1), l => l.Contains("G91"));
    }

    [Fact]
    public void Relative_Move_From_An_Unknown_Position_Is_Refused()
    {
        Refused(P("G91 G0 X5"), "posição desconhecida");
    }

    [Fact]
    public void Arc_With_IJ_Has_Its_Centre_And_Length()
    {
        var program = P("G90 G0 X0 Y0 Z-0.1", "G2 X10 Y0 I5 J0 F100");
        Assert.True(program.IsValid);
        var arc = program.Moves[^1];
        Assert.Equal(MoveKind.ArcCW, arc.Kind);
        Assert.Equal(new Point3(5, 0, -0.1), arc.Center);
        Assert.Equal(Math.PI * 5, arc.Length, 6);

        // G2 de (0,0) a (10,0) com centro em (5,0) passa por cima: Y positivo.
        var pieces = arc.Split(1).ToList();
        Assert.True(pieces.Count >= 16);
        Assert.True(pieces[pieces.Count / 2].End.Y > 4.9);
        Assert.Equal(arc.End, pieces[^1].End);
    }

    [Theory]
    [InlineData("G2", 10, -1)]   // horário, R positivo: arco curto com centro abaixo
    [InlineData("G3", 10, 1)]    // anti-horário: centro acima
    [InlineData("G2", -10, 1)]   // R negativo: arco longo, centro do outro lado
    public void Arc_With_R_Is_Converted_To_A_Centre(string code, double r, int side)
    {
        var program = P("G90 G0 X0 Y0 Z0", $"{code} X10 Y0 R{r} F100");
        Assert.True(program.IsValid, string.Join("; ", program.Problems));
        var c = program.Moves[^1].Center!.Value;
        Assert.Equal(5, c.X, 6);
        Assert.Equal(side * Math.Sqrt(75), c.Y, 6);
        Assert.Contains(program.Normalized, l => l.StartsWith(code + " X10 Y0 I5 J"));
    }

    [Fact]
    public void Arc_Whose_End_Is_Off_The_Radius_Is_Refused()
    {
        Refused(P("G90 G0 X0 Y0 Z0", "G2 X10 Y0 I4 J0 F100"), "fora do raio");
    }

    [Theory]
    [InlineData("G18", "G18")]
    [InlineData("G64", "não é suportado")]
    [InlineData("M98 P100", "M98")]
    [InlineData("G0 A10", "A10")]
    [InlineData("G0 X1 X2", "duas vezes")]
    [InlineData("G0 G1 X1", "mesmo grupo modal")]
    [InlineData("G93", "inverso do tempo")]
    [InlineData("G0 X1 Y1 (aberto", "parêntese")]
    [InlineData("$H", "'$'")]
    public void Words_Grbl_Would_Refuse_Are_Problems_Not_Silence(string line, string reason)
    {
        Refused(P("G90 G21", "G0 X0 Y0 Z1", line), reason);
    }

    [Fact]
    public void Unused_Words_And_Axes_Without_A_Motion_Mode_Are_Refused()
    {
        Refused(P("G90 G0 X0 Y0 Z0", "G1 X1 I2 F100"), "não é usada");
        Refused(P("X10 Y10"), "sem G0/G1");
        Refused(P("G90 G0 X0 Y0 Z0", "G1 X5"), "avanço (F)");
    }

    [Fact]
    public void Moves_Before_The_Position_Is_Known_Stay_Out_Of_The_Bounds()
    {
        var program = P("G90", "G0 Z5", "G0 X10 Y20", "G1 Z-0.2 F50", "G1 X30 F200");
        Assert.True(program.IsValid);
        Assert.False(program.Moves[0].Known);
        Assert.False(program.Moves[1].Known);
        Assert.Equal(new Point3(10, 20, -0.2), program.Min);
        Assert.Equal(new Point3(30, 20, 5), program.Max);
        Assert.Equal((new Point3(10, 20, -0.2), new Point3(30, 20, 5)), program.CuttingBounds);
        Assert.Contains(program.Warnings, w => w.Contains("fora da prévia"));
    }

    [Fact]
    public void Tool_Changes_Split_The_Program_Into_Phases()
    {
        var program = P("G90 G0 X0 Y0 Z1", "T1 M6", "G1 Z-0.1 F100", "G1 X5", "T2", "M6", "G0 Z1", "G0 X9");
        Assert.True(program.IsValid);
        Assert.Equal(new[] { 1, 2 }, program.Tools);
        // Nada conhecido foi cortado antes do T1 M6: ele nomeia a primeira fase em vez de abrir outra.
        Assert.Equal(2, program.Phases.Count);
        Assert.Equal(1, program.Phases[0].Tool);
        Assert.Equal(2, program.Phases[1].Tool);
        Assert.Equal(0, program.PhaseOf(1));
        Assert.Equal(1, program.PhaseOf(program.Moves.Count - 1));
        Assert.Contains("T1 M6", program.Normalized);
    }

    [Fact]
    public void Normalized_Output_Is_Stable_And_Keeps_The_Geometry()
    {
        var program = P("%", "(cabeçalho)", "N10 G21 G90 G94", "G0 X0 Y0 Z2 ; topo", "G1 Z-0.05 F80",
            "G2 X10 Y0 R5", "G3 X0 Y0 I-5 J0", "G0 Z2", "M30", "%");
        Assert.True(program.IsValid, string.Join("; ", program.Problems));

        var again = GCodeProgram.Parse(program.Normalized);
        Assert.True(again.IsValid);
        Assert.Equal(program.Normalized, again.Normalized);
        Assert.Equal(program.Moves.Select(m => (m.Kind, m.End)), again.Moves.Select(m => (m.Kind, m.End)));
        Assert.DoesNotContain(program.Normalized, l => l.Contains('(') || l.Contains(';') || l.StartsWith('N'));
    }

    [Fact]
    public void Machine_Coordinate_Moves_Leave_The_Work_Position_Unknown()
    {
        var program = P("G90 G0 X0 Y0 Z1", "G53 G0 Z-1", "G0 X5");
        Assert.True(program.IsValid);
        Assert.False(program.Moves[1].Known);
        Assert.False(program.Moves[2].Known); // Z desconhecido até um Z absoluto
        Assert.Contains("G53 G0 Z-1", program.Normalized);
        Refused(P("G90 G0 X0 Y0 Z1", "G53 G2 X1 Y1 I1 F10"), "G53");
    }

    [Fact]
    public void Offsets_And_Stored_Positions_Need_Confirmation()
    {
        var program = P("G90 G0 X0 Y0 Z0", "G92 X1", "G28");
        Assert.True(program.IsValid);
        Assert.Contains(program.WarningsToConfirm, w => w.Contains("G10/G92"));
        Assert.Contains(program.WarningsToConfirm, w => w.Contains("G28/G30"));
    }

    [Fact]
    public void Garbage_Never_Throws()
    {
        var random = new Random(7);
        const string alphabet = "GXYZIJRFMTPN0123456789.-+ ();%$#abc\t";
        for (int round = 0; round < 300; round++)
        {
            var lines = Enumerable.Range(0, 20).Select(_ =>
                new string(Enumerable.Range(0, random.Next(0, 30)).Select(_ => alphabet[random.Next(alphabet.Length)]).ToArray()));
            var program = GCodeProgram.Parse(lines);
            Assert.NotNull(program.Normalized);
        }
    }

    [Fact]
    public void Estimated_Time_Follows_The_Feed()
    {
        var program = P("G90 G0 X0 Y0 Z0", "G1 X60 F600"); // 60 mm a 600 mm/min = 6 s
        Assert.Equal(6, program.EstimatedTime.TotalSeconds, 3);
    }
}
