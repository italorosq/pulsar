using Pulsar.App.ViewModels;
using Xunit;

namespace Pulsar.App.Tests;

public class PathTests
{
    [Fact]
    public void Each_path_shows_only_its_steps()
    {
        Assert.Equal(new[] { "import", "layers", "cam", "plate", "mill" }, MainViewModel.StepsFor(AppMode.Pcb).Select(s => s.Key));
        Assert.Equal(new[] { "connect", "files", "origin", "level", "mill" }, MainViewModel.StepsFor(AppMode.Sender).Select(s => s.Key));
        Assert.Equal(new[] { "import", "layers", "cam" }, MainViewModel.StepsFor(AppMode.Cam).Select(s => s.Key));
        Assert.Empty(MainViewModel.StepsFor(AppMode.Home));
    }
}
