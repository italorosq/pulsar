using System.Net;
using coppercli.Core.Communication;
using coppercli.Core.Settings;
using coppercli.Core.Util;
using coppercli.Tests;
using coppercli.Tests.Fakes;
using Pulsar.App.Services;
using Pulsar.Core.Jobs;
using Xunit;

namespace Pulsar.App.Tests;

/// <summary>
/// T6 (artifacts/audit/08-click-path.md): o gate "parou durante o corte ⇒ homing obrigatório"
/// existia no preflight, mas nada no app armava <c>NoteStoppedWhileCutting</c> — abortar no meio
/// do corte permitia re-zero e re-execução sem homing. Esta suíte nasceu com o gate armado.
/// </summary>
public class MachineServiceStopTests : IDisposable
{
    private readonly FakeGrbl _grbl = new();
    private readonly MachineService _service = new();

    public void Dispose()
    {
        _service.Dispose();
        _grbl.Dispose();
    }

    private MachineSettings Loopback() => new()
    {
        ConnectionType = ConnectionType.Ethernet,
        EthernetIP = IPAddress.Loopback.ToString(),
        EthernetPort = _grbl.Port,
    };

    /// <summary>
    /// Um programa de corte longo: o stream precisa estar visivelmente em curso quando o Stop
    /// chegar. O <c>FileStart</c> marca o modo SendFile de imediato e o stream demora muito mais
    /// que a chamada seguinte do que o mesmo fio leva para chegar ao Stop.
    /// </summary>
    private static IReadOnlyList<string> LongCutProgram(int moves = 2000)
    {
        var lines = new List<string> { "G21 G90", "G0 Z1" };
        for (int i = 0; i < moves; i++)
        {
            lines.Add($"G1 X{i % 10} Y0 Z-0.1 F100");
        }

        return lines;
    }

    [Fact]
    public async Task Stop_WhileTheFileIsStreaming_ArmsTheHomingGate()
    {
        Assert.True(_service.Connect(Loopback()));
        var received = new List<string>();
        _service.Machine!.LineReceived += line => { lock (received) { received.Add(line); } };

        // O banner de boas-vindas chega assíncrono depois do Connect retornar; sem esperar a
        // máquina reportar Idle, o banner pode ser processado DEPOIS do $H e abandoná-lo.
        // É o mesmo padrão do upstream em FakeGrbl.ConnectedMachine().
        TestSupport.WaitUntil(
            () => _service.Machine!.Status == GrblProtocol.StatusIdle,
            "the simulated machine to report Idle");

        var homing = await _service.HomeAsync();
        Assert.True(homing.Success,
            "homing falhou: " + homing.FailureMessage + " || recebido: " +
            string.Join(" || ", received.TakeLast(15)));

        Assert.True(_service.RunLines(LongCutProgram()));
        Assert.Equal(Machine.OperatingMode.SendFile, _service.Machine!.Mode);

        // Feed hold antes do soft reset: de Hold:0 o reset NÃO alarme (Run alarmaria, e o
        // alarme já força homing por IsHomed=false). O aborto sem alarme é exatamente o
        // buraco do gate: sem ele, o operador re-zero e re-executa sem homing. Os bytes
        // chegam ao fake em ordem, então o reset é avaliado já em Hold:0.
        _service.Pause();
        _service.Stop();

        // O reset viaja, o fake reinicia e o banner volta ao Machine no próximo poll de
        // status (~100 ms): o gate tem de sobreviver ao ciclo inteiro, porque é esse o
        // estado que o preflight lê quando o operador tentar executar de novo.
        TestSupport.WaitUntil(() => _grbl.SoftResetCount >= 1, "the soft reset to reach the fake");
        await Task.Delay(300);

        Assert.True(_service.Machine!.StoppedWhileCutting, "o gate foi armado");
        Assert.True(_service.Machine.IsHomed, "o restart sem alarme preservou o homing");

        var facts = _service.Facts(heightMapApplied: false, heightMapComplete: false);
        Assert.True(facts.StoppedWhileCutting);
    }

    [Fact]
    public async Task Stop_OnAnIdleHomedMachine_DoesNotArmTheGate()
    {
        Assert.True(_service.Connect(Loopback()));
        TestSupport.WaitUntil(
            () => _service.Machine!.Status == GrblProtocol.StatusIdle,
            "the simulated machine to report Idle");
        Assert.True((await _service.HomeAsync()).Success);

        _service.Stop();

        var facts = _service.Facts(heightMapApplied: false, heightMapComplete: false);
        Assert.False(facts.StoppedWhileCutting);
    }

    [Fact]
    public async Task Stop_InTheSimulator_MidRun_ArmsTheGate_AndHomingClearsIt()
    {
        _service.ConnectSimulator();
        Assert.True((await _service.HomeAsync()).Success);

        Assert.True(_service.RunLines(LongCutProgram(400)));
        TestSupport.WaitUntil(() => _service.SimFilePosition > 0, "the simulated job to start");

        _service.Stop();
        Assert.True(_service.Facts(heightMapApplied: false, heightMapComplete: false).StoppedWhileCutting);

        // Como no caminho real, homing devolve o gate ao estado limpo.
        Assert.True((await _service.HomeAsync()).Success);
        Assert.False(_service.Facts(heightMapApplied: false, heightMapComplete: false).StoppedWhileCutting);
    }

    [Fact]
    public async Task Stop_TurnsTheSpindleOffBestEffort()
    {
        Assert.True(_service.Connect(Loopback()));
        TestSupport.WaitUntil(
            () => _service.Machine!.Status == GrblProtocol.StatusIdle,
            "the simulated machine to report Idle");
        Assert.True((await _service.HomeAsync()).Success);

        Assert.Null(await _service.SpindleAsync(true, 12000));
        Assert.Contains("M3 S12000", _grbl.Received);

        _service.Stop();

        // T15/V11: o soft reset mata o spindle na GRBL de verdade, mas o M5 best-effort
        // garante o eixo parado mesmo se o byte do reset se perder na USB. A linha fica
        // retida até a GRBL voltar do restart, então é preciso esperar ela chegar.
        TestSupport.WaitUntil(
            () => _grbl.Received.Any(line => line == "M5"),
            "the M5 to reach the fake after the restart");
        Assert.False(_service.SpindleIsOn);
    }

    [Fact]
    public async Task RunFrom_TheLineAfterAnM6_DoesNotRaiseAPhantomPause()
    {
        Assert.True(_service.Connect(Loopback()));
        TestSupport.WaitUntil(
            () => _service.Machine!.Status == GrblProtocol.StatusIdle,
            "the simulated machine to report Idle");
        Assert.True((await _service.HomeAsync()).Success);

        // M6 na linha 5 (índice 4); a retomada começa exatamente na linha seguinte — o caso
        // canônico depois de uma troca abortada.
        var lines = new List<string>
        {
            "G21", "G90", "G0 Z5", "G0 X0 Y0",
            "M6 T1",
            "G1 X5 Y0 Z-0.1 F100",
        };

        var plan = RunFromLinePlanner.Plan(lines, startLine: 5, safeZ: 5);
        Assert.True(plan.CanRun, plan.Problem);

        bool phantomPause = false;
        _service.ToolChangePaused += _ => phantomPause = true;
        _service.ProgramPauseDetected += (_, _) => phantomPause = true;

        string? error = await _service.RunFromAsync(lines, plan, rpm: 12000, spindleAuto: true);

        // V4 (artifacts/audit/06-vm-review.md): sem o flag de carregamento, o
        // FilePositionChanged sintético do SetFile classificava o M6 da linha anterior como
        // pausa real — banner fantasma e M5 no instante em que o spindle acabara de ligar.
        Assert.Null(error);
        Assert.False(phantomPause, "o carregamento sintético não pode virar banner de pausa");
        Assert.True(_service.SpindleIsOn);
        Assert.DoesNotContain(_grbl.Received, line => line == "M5");

        _service.Stop();
    }
}
