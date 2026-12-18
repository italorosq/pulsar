using System.Globalization;
using Pulsar.Engine;
using Pulsar.Engine.Protocol;

namespace Pulsar.Engine.Tests;

public class ProtocolTests
{
    [Fact]
    public void Status_With_Every_Field_Is_Read()
    {
        Assert.True(StatusReport.TryParse(
            "<Hold:0|MPos:-10.500,-20.000,-3.250|Bf:15,127|Ln:42|FS:250.5,0|Ov:110,100,100|Pn:PXZ|WCO:-100.000,-50.000,-30.000>",
            out var r));

        Assert.Equal(GrblState.Hold, r.State);
        Assert.Equal(0, r.SubState);
        Assert.Equal(new Point3(-10.5, -20, -3.25), r.MPos);
        Assert.Equal(new Point3(-100, -50, -30), r.Wco);
        Assert.Equal(250.5, r.Feed);
        Assert.Equal(new Overrides(110, 100, 100), r.Overrides);
        Assert.Equal(GrblPins.Probe | GrblPins.LimitX | GrblPins.LimitZ, r.Pins);
        Assert.Equal(15, r.PlannerFree);
        Assert.Equal(127, r.RxFree);
        Assert.Equal(42, r.LineNumber);
    }

    [Fact]
    public void Status_With_Only_WPos_Is_Read()
    {
        Assert.True(StatusReport.TryParse("<Idle|WPos:1.000,2.000,3.000|FS:0,0>", out var r));
        Assert.Null(r.MPos);
        Assert.Equal(new Point3(1, 2, 3), r.WPos);
    }

    [Theory]
    [InlineData("<Idle|MPos:1.000,2.000|FS:0,0>")]          // um eixo faltando
    [InlineData("<Idle|MPos:1.000,x,3.000>")]               // número ruim
    [InlineData("<Bogus|MPos:0,0,0>")]                     // estado desconhecido
    [InlineData("<Idle|FS:0,0>")]                           // sem posição
    [InlineData("Idle|MPos:0,0,0>")]                        // sem abertura
    public void Malformed_Status_Is_Refused_Whole(string line)
    {
        Assert.False(StatusReport.TryParse(line, out _));
    }

    [Fact]
    public void Unknown_Status_Fields_Are_Ignored()
    {
        Assert.True(StatusReport.TryParse("<Run|MPos:0.000,0.000,0.000|Xyz:1,2|A:SF>", out var r));
        Assert.Equal(GrblState.Run, r.State);
    }

    [Fact]
    public void Probe_Report_Is_Read_In_Machine_Coordinates()
    {
        Assert.True(ProbeReport.TryParse("[PRB:-100.000,-50.500,-61.234:1]", out var p));
        Assert.True(p.Touched);
        Assert.Equal(-61.234, p.Position.Z, 6);

        Assert.True(ProbeReport.TryParse("[PRB:0.000,0.000,-10.000:0]", out var miss));
        Assert.False(miss.Touched);
        Assert.False(ProbeReport.TryParse("[PRB:0.000,0.000:1]", out _));
    }

    [Fact]
    public void Error_And_Alarm_Codes_Are_Explained_In_Portuguese()
    {
        Assert.True(GrblCodes.TryParseError("error:22", out int e));
        Assert.Equal(22, e);
        Assert.Contains("Avanço (F) não definido", GrblCodes.DescribeError(22));
        Assert.True(GrblCodes.TryParseAlarm("ALARM:1", out int a));
        Assert.Contains("limite", GrblCodes.DescribeAlarm(a));
        Assert.Contains("desconhecido", GrblCodes.DescribeError(99));
        Assert.True(GrblCodes.IsBanner("Grbl 1.1h ['$' for help]"));
        Assert.True(GrblCodes.IsLockMessage("[MSG:'$H'|'$X' to unlock]"));
    }

    [Fact]
    public void Numbers_Ignore_The_Portuguese_Culture()
    {
        var before = CultureInfo.CurrentCulture;
        try
        {
            CultureInfo.CurrentCulture = new CultureInfo("pt-BR");
            Assert.Equal("1.5", Num.F(1.5));
            Assert.Equal("-0.001", Num.F(-0.001));
            Assert.Equal("0", Num.F(-0.0001));
            Assert.True(Num.TryParse("-12.5", out double v));
            Assert.Equal(-12.5, v);
            Assert.False(Num.TryParse("1,5", out _));
            Assert.Throws<ArgumentOutOfRangeException>(() => Num.F(double.NaN));
        }
        finally
        {
            CultureInfo.CurrentCulture = before;
        }
    }

    [Fact]
    public void Lexer_Reads_Like_Grbl()
    {
        var words = new List<GWord>();
        Assert.True(GCodeLexer.TryTokenize("G1 X.5 Y-2 F 100", words, out _));
        Assert.Equal(new[] { "G1", "X.5", "Y-2", "F100" }, words.Select(w => w.ToString()));
        Assert.Equal(0.5, words[1].Value);

        // A GRBL tira os espaços antes de ler: "X1 .5" é X1.5.
        Assert.True(GCodeLexer.TryTokenize("x1 .5", words, out _));
        Assert.Equal(1.5, words[0].Value);

        Assert.False(GCodeLexer.TryTokenize("G1 X", words, out var problem));
        Assert.Contains("sem número", problem);
        Assert.False(GCodeLexer.TryTokenize("G1 X1 #2", words, out problem));
        Assert.Contains("inesperado", problem);
    }

    [Fact]
    public void Comments_Are_Removed_And_An_Open_Paren_Is_A_Problem()
    {
        Assert.Equal("G0 X1", GCodeLexer.StripComments("G0 X1 (rápido) ; fim", out var problem));
        Assert.Null(problem);
        GCodeLexer.StripComments("G0 X1 (sem fim", out problem);
        Assert.NotNull(problem);
        Assert.Equal("M3", GCodeLexer.StripComments("M3 (PWM ($30=10000). ajuste)", out problem));
        Assert.Null(problem);
    }

    [Theory]
    [InlineData("M6", PauseKind.ToolChange)]
    [InlineData("T2 M06", PauseKind.ToolChange)]
    [InlineData("M6T1", PauseKind.ToolChange)]
    [InlineData("M0", PauseKind.ProgramStop)]
    [InlineData("M1 (opcional)", PauseKind.OptionalStop)]
    [InlineData("M30", PauseKind.ProgramEnd)]
    [InlineData("M2", PauseKind.ProgramEnd)]
    [InlineData("G1 X1 (M6 no comentário)", PauseKind.None)]
    [InlineData("M60", PauseKind.None)]
    public void Pauses_Are_Classified(string line, PauseKind expected)
    {
        Assert.Equal(expected, JobLines.ClassifyPause(line));
    }

    [Theory]
    [InlineData("G0 Z5 M6", "divide a linha")]
    [InlineData("G1 X1 F100 ?", "tempo real")]
    [InlineData("$H", "'$'")]
    [InlineData("G1 X1 (aberto", "parêntese")]
    [InlineData("G1 X", "sem número")]
    [InlineData("G1 X1.000000000 Y2.000000000 Z3.000000000 F100.000000000 I1.00000000000 J2.000000000000", "caracteres")]
    public void Job_Lines_Grbl_Could_Not_Take_Are_Refused_With_A_Reason(string line, string reason)
    {
        var prepared = JobLines.Prepare(line, JobLines.DefaultMaxLineChars, 127);
        Assert.NotNull(prepared.Problem);
        Assert.Contains(reason, prepared.Problem);
    }

    [Fact]
    public void Comment_Only_Lines_Prepare_To_Nothing()
    {
        Assert.True(JobLines.Prepare("(só comentário)", 78, 127).IsEmpty);
        Assert.True(JobLines.Prepare("%", 78, 127).IsEmpty);
        Assert.Equal("G1 X1", JobLines.Prepare("  G1 X1  ; corte", 78, 127).Text);
    }
}
