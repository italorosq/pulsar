using coppercli.Core.Util;
using Pulsar.Core.Jobs;
using Xunit;

namespace Pulsar.Core.Tests;

public class WorkZeroTests
{
    private static string TempPath() =>
        Path.Combine(Path.GetTempPath(), "pulsar-work-zero-" + Guid.NewGuid().ToString("N") + ".json");

    [Fact]
    public void SaveAndLoad_RoundTripsAllAxes()
    {
        string path = TempPath();

        try
        {
            var saved = new WorkZero(
                10.5, -2.25, -0.75, true, true, false, "2026-10-29T10:00:00.0000000-03:00");

            saved.Save(path);

            var loaded = WorkZero.Load(path);

            Assert.NotNull(loaded);
            Assert.Equal(saved.X, loaded!.X);
            Assert.Equal(saved.Y, loaded.Y);
            Assert.Equal(saved.Z, loaded.Z);
            Assert.True(loaded.XSet);
            Assert.True(loaded.YSet);
            Assert.False(loaded.ZSet);
            Assert.Equal(saved.SavedAt, loaded.SavedAt);
        }
        finally
        {
            WorkZero.Delete(path);
        }
    }

    [Fact]
    public void Load_MissingFile_ReturnsNull()
    {
        Assert.Null(WorkZero.Load(TempPath()));
    }

    [Fact]
    public void Load_CorruptFile_ReturnsNull()
    {
        string path = TempPath();
        File.WriteAllText(path, "{ not json");

        try
        {
            Assert.Null(WorkZero.Load(path));
        }
        finally
        {
            WorkZero.Delete(path);
        }
    }

    [Fact]
    public void Matches_IgnoresAxesThatWereNotSet()
    {
        var zero = new WorkZero(0, 0, 0, true, false, false, "");

        Assert.True(zero.Matches(new Vector3(0, 999, 999)));
    }

    [Fact]
    public void Matches_RejectsAnAxisOutsideTolerance()
    {
        var zero = new WorkZero(10, 20, 0, true, true, false, "");

        Assert.True(zero.Matches(new Vector3(10.0005, 19.9995, 999)));
        Assert.False(zero.Matches(new Vector3(10.002, 20, 0)));
    }

    [Fact]
    public void IsSane_RejectsAnAxisBeyondTheTravel()
    {
        Assert.False(new WorkZero(500, 20, 0, true, true, false, "").IsSane(450, 450, 80));
        Assert.True(new WorkZero(-450, 450, 0, true, true, false, "").IsSane(450, 450, 80));
        Assert.True(new WorkZero(0, 0, -80, false, false, true, "").IsSane(450, 450, 80));
    }
}
