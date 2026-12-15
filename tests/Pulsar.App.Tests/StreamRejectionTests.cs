using coppercli.Core.Util;
using Pulsar.App.Services;
using Xunit;

namespace Pulsar.App.Tests;

/// <summary>
/// Uma recusa da GRBL no meio do job segura a máquina e exige homing; ruído na serial não pode
/// fazer o mesmo, ou cada status embaralhado pelo CH340 pararia o job.
/// </summary>
public class StreamRejectionTests
{
    [Theory]
    [InlineData("Undefined feed rate: G1 X10")]
    [InlineData("Hard limit triggered")]
    [InlineData("Fatal Error in Work Loop: boom")]
    [InlineData("error:22: G1 X10")]
    public void GrblRefusalsAndAlarms_HoldTheMachine(string message) =>
        Assert.True(MachineService.IsRejection(message));

    [Theory]
    [InlineData("Received Bad Status: '<Idle|MPos:'")]
    [InlineData("Received Bad Probe: '[PRB:'")]
    [InlineData("Error while Parsing Status Message")]
    [InlineData("could not open logfile: denied")]
    [InlineData("Refused a command containing control characters.")]
    [InlineData("Cannot open COM3: busy")]
    [InlineData("Serial connection failed: timeout")]
    [InlineData(Constants.ErrorLineOutsideFile)]
    public void SerialNoiseAndHousekeeping_DoNotStopTheJob(string message) =>
        Assert.False(MachineService.IsRejection(message));
}
