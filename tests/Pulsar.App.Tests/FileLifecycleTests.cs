using System.Net;
using coppercli.Core.Settings;
using coppercli.Core.Util;
using coppercli.Tests;
using coppercli.Tests.Fakes;
using Pulsar.App.Services;
using Pulsar.App.ViewModels;
using Xunit;

namespace Pulsar.App.Tests;

/// <summary>
/// T3/V12 (artifacts/audit/08-click-path.md): trocar o arquivo sob o stream em curso corrompe
/// o job ativo — FilePosition passa a casar com a lista nova. S12 (06): quando a carga falha, o
/// Mill esquece o anterior; antes, Executar rodava o arquivo velho com a ficha dizendo "não há
/// arquivo".
/// </summary>
public class FileLifecycleTests : IDisposable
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

    private static IReadOnlyList<string> LongCutProgram(int moves = 2000)
    {
        var lines = new List<string> { "G21", "G90", "G0 Z5" };
        for (int i = 0; i < moves; i++)
        {
            lines.Add($"G1 X{i % 10} Y0 Z-0.1 F100");
        }

        return lines;
    }

    [Fact]
    public async Task RunLines_WhileAFileIsStreaming_IsRefused()
    {
        Assert.True(_service.Connect(Loopback()));
        TestSupport.WaitUntil(
            () => _service.Machine!.Status == GrblProtocol.StatusIdle,
            "the simulated machine to report Idle");
        Assert.True((await _service.HomeAsync()).Success);

        Assert.True(_service.RunLines(LongCutProgram()));
        Assert.True(_service.IsStreaming);

        // O segundo stream sobre o ativo é recusado; o primeiro continua intocado.
        Assert.False(_service.RunLines(LongCutProgram(50)));
        Assert.True(_service.IsStreaming);
    }

    [Fact]
    public void LoadGuard_RefusesWithoutTouchingTheState()
    {
        var vm = new FileViewModel { LoadGuard = () => "Pare o job antes de trocar o arquivo." };

        vm.LoadPath("fixtures\\ttc450-test-coupon.nc");

        Assert.Equal("Pare o job antes de trocar o arquivo.", vm.Info);
        Assert.False(vm.HasFile);
        Assert.Null(vm.File);
    }

    [Fact]
    public async Task LoadPathAsync_LoadsTheFixtureOffTheUiThread()
    {
        var vm = new FileViewModel();

        // SP2: o pipeline pesado roda no pool; a aplicação volta para a thread de quem chamou.
        await vm.LoadPathAsync("fixtures\\ttc450-test-coupon.nc");

        Assert.True(vm.HasFile);
        Assert.NotNull(vm.File);
        Assert.NotEmpty(vm.Segments);
        Assert.Contains("comandos", vm.Info);
    }

    [Fact]
    public void AFailingLoad_ClearsTheStateAndWarns()
    {
        string? failedName = null;
        string? failedReason = null;
        var vm = new FileViewModel();
        vm.LoadFailed += (name, reason) =>
        {
            failedName = name;
            failedReason = reason;
        };

        vm.LoadPath("fixtures\\ttc450-test-coupon.nc");
        Assert.True(vm.HasFile, "o fixture precisa carregar para o teste ser válido");

        vm.LoadPath("fixtures\\arquivo-que-nao-existe.nc");

        Assert.False(vm.HasFile);
        Assert.Null(vm.File);
        Assert.Empty(vm.Segments);
        Assert.StartsWith("Falha ao abrir", vm.Info);
        Assert.Equal("arquivo-que-nao-existe.nc", failedName);
        Assert.NotNull(failedReason);
    }
}
