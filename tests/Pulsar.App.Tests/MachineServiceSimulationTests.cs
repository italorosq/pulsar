using System.Net;
using coppercli.Core.Settings;
using coppercli.Core.Util;
using coppercli.Tests;
using coppercli.Tests.Fakes;
using Pulsar.App.Services;
using Xunit;

namespace Pulsar.App.Tests;

/// <summary>
/// T2 (artifacts/audit/08-click-path.md): o simulador não pode vazar para a conexão real
/// (conectar com o sim ativo criava uma máquina real invisível). O "Simular CNC" agora é um GRBL
/// simulado ao qual a Machine real conecta: homing, probe e stream passam pelo protocolo.
/// </summary>
public class MachineServiceSimulationTests : IDisposable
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

    [Fact]
    public async Task Connect_WhileTheSimulatorRuns_LeavesTheSimulationBehind()
    {
        _service.SimulatorTimeScale = 50;
        Assert.True(_service.ConnectSimulator());
        Assert.True((await _service.HomeAsync()).Success);
        Assert.True(_service.RunLines(SmallProgram()));
        Assert.True(_service.IsSimulation);
        var sim = _service.Simulator!;

        // A conexão real precisa assumir: nada de DRO/homing/zero seguindo um sim invisível.
        Assert.True(_service.Connect(Loopback()));

        Assert.False(_service.IsSimulation);
        Assert.Null(_service.Simulator);
        TestSupport.WaitUntil(
            () => _service.Machine!.Status == GrblProtocol.StatusIdle,
            "the real link to answer");
    }

    [Fact]
    public async Task Simulator_Is_A_Real_Grbl_Connection_The_Probe_Routine_Can_Drive()
    {
        _service.SimulatorTimeScale = 50;
        Assert.True(_service.ConnectSimulator());
        TestSupport.WaitUntil(() => _service.Machine!.StatusReportCount > 2, "the simulator to answer");

        // Starts alarmed and unhomed, like the DLC32 after power-up.
        Assert.False(_service.IsHomed);
        Assert.True((await _service.HomeAsync()).Success);
        Assert.True(_service.IsHomed);

        var routine = _service.CreateProbeRoutine();
        Assert.NotNull(routine);

        // Default simulated board: copper near machine Z -60 under a side probe 35 mm to +X.
        var result = await Pulsar.Core.Probing.ProbeGuard.RunAsync(
            routine!.Machine,
            ct => routine.ProbeSideAsync(-250, -215, -52, ct),
            default);

        Assert.True(result.Ok, result.Error);
        Assert.True(result.Value!.Touched, result.Value.Message);
        Assert.InRange(result.Value.Z, -58, -56.5);
        Assert.Empty(_service.Simulator!.Crashes);
    }

    [Fact]
    public void Disconnect_Disposes_The_Simulator()
    {
        Assert.True(_service.ConnectSimulator());
        _service.Disconnect();
        Assert.False(_service.IsSimulation);
        Assert.False(_service.IsConnected);
    }

    private static IReadOnlyList<string> SmallProgram() => new[]
    {
        "G21", "G90", "G0 Z5", "G0 X0 Y0", "G1 X5 Y0 Z-0.1 F100",
    };
}
