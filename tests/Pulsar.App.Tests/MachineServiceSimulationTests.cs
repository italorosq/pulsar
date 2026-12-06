using System.Net;
using coppercli.Core.Settings;
using coppercli.Core.Util;
using coppercli.Tests;
using coppercli.Tests.Fakes;
using Pulsar.App.Services;
using Xunit;

namespace Pulsar.App.Tests;

/// <summary>
/// T2/T5 (artifacts/audit/08-click-path.md): o simulador não pode vazar para a conexão real
/// (conectar com o sim ativo criava uma máquina real invisível), e o spindle precisa funcionar
/// sem máquina — Executar, Trocar-e-continuar e Re-fresar com "ligar ao executar" falhavam no
/// simulador com a mensagem mentirosa "Máquina desconectada.".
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
        _service.ConnectSimulator();
        Assert.True((await _service.HomeAsync()).Success);
        Assert.True(_service.RunLines(SmallProgram()));
        Assert.True(_service.IsSimulation);

        // A conexão real precisa assumir: nada de DRO/homing/zero seguindo um sim invisível.
        Assert.True(_service.Connect(Loopback()));

        Assert.False(_service.IsSimulation);
        TestSupport.WaitUntil(
            () => _service.Machine!.Status == GrblProtocol.StatusIdle,
            "the real link to answer");
    }

    [Fact]
    public async Task Spindle_InTheSimulator_TurnsOnAndOffWithoutAMachine()
    {
        _service.ConnectSimulator();
        Assert.True((await _service.HomeAsync()).Success);

        Assert.Null(await _service.SpindleAsync(true, 12000));
        Assert.True(_service.SpindleIsOn);

        Assert.Null(await _service.SpindleAsync(false, 0));
        Assert.False(_service.SpindleIsOn);
    }

    [Fact]
    public async Task Spindle_InTheSimulator_StillValidatesTheRpm()
    {
        _service.ConnectSimulator();
        Assert.True((await _service.HomeAsync()).Success);

        Assert.NotNull(await _service.SpindleAsync(true, 0));
        Assert.False(_service.SpindleIsOn);
    }

    private static IReadOnlyList<string> SmallProgram() => new[]
    {
        "G21", "G90", "G0 Z5", "G0 X0 Y0", "G1 X5 Y0 Z-0.1 F100",
    };
}
