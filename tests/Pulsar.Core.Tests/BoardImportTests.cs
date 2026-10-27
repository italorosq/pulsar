using Pulsar.Core.Import;
using Pulsar.Core.Jobs;
using Xunit;

namespace Pulsar.Core.Tests;

public class BoardImportTests
{
    private static string FixtureFolder() =>
        Path.Combine(AppContext.BaseDirectory, "fixtures", "teste-trilhas");

    [Fact]
    public void FolderImport_ClassifiesEveryLayer()
    {
        var import = BoardImport.FromFolder(FixtureFolder());

        Assert.Equal(4, import.Layers.Count);
        Assert.NotNull(import.TopCopper);
        Assert.NotNull(import.EdgeCuts);
        Assert.NotNull(import.PlatedDrill);
        Assert.NotNull(import.NonPlatedDrill);

        Assert.Equal(107.31, import.BoardBounds.MinX, 3);
        Assert.Equal(147.31, import.BoardBounds.MaxX, 3);
        Assert.Equal(-115.47, import.BoardBounds.MinY, 3);
        Assert.Equal(-65.47, import.BoardBounds.MaxY, 3);

        Assert.True(import.Diagnostics.Count == 0, string.Join(" | ", import.Diagnostics));
    }

    [Fact]
    public void Classifier_PrefersTheFileFunction()
    {
        Assert.Equal(BoardLayer.CopperTop, LayerClassifier.Classify("whatever.gbr", "Copper,L1,Top"));
        Assert.Equal(BoardLayer.CopperBottom, LayerClassifier.Classify("whatever.gbr", "Copper,L2,Bot"));
        Assert.Equal(BoardLayer.EdgeCuts, LayerClassifier.Classify("whatever.gbr", "Profile,NP"));
        Assert.Equal(BoardLayer.DrillNonPlated, LayerClassifier.Classify("whatever.drl", "NonPlated,1,2,NPTH"));
    }

    [Fact]
    public void Classifier_FallsBackToTheFileName()
    {
        Assert.Equal(BoardLayer.CopperTop, LayerClassifier.Classify("board-F_Cu.gbr", null));
        Assert.Equal(BoardLayer.CopperBottom, LayerClassifier.Classify("board-B_Cu.gbr", null));
        Assert.Equal(BoardLayer.EdgeCuts, LayerClassifier.Classify("board-Edge_Cuts.gbr", null));
        Assert.Equal(BoardLayer.DrillNonPlated, LayerClassifier.Classify("board-NPTH.drl", null));
        Assert.Equal(BoardLayer.DrillPlated, LayerClassifier.Classify("board-PTH.drl", null));
        Assert.Equal(BoardLayer.Unknown, LayerClassifier.Classify("mystery.gbr", null));
    }

    [Fact]
    public void Project_SurvivesASaveAndOpenRoundTrip()
    {
        var import = BoardImport.FromFolder(FixtureFolder());
        string folder = Path.Combine(Path.GetTempPath(), "pulsar-test-" + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(folder);

        try
        {
            string zip = Path.Combine(folder, "board.pulsar");
            var saved = PulsarProject.Save(zip, "teste trilhas", import);

            Assert.True(File.Exists(zip));
            Assert.Equal(4, saved.Layers.Count);
            Assert.Equal(PulsarProject.CurrentSchemaVersion, saved.SchemaVersion);

            string extract = Path.Combine(folder, "extracted");
            var opened = PulsarProject.Open(zip, extract);

            Assert.Equal("teste trilhas", opened.Name);
            Assert.Equal(saved.Bounds.MinX, opened.Bounds.MinX, 6);
            Assert.Equal(saved.Bounds.MaxY, opened.Bounds.MaxY, 6);
            Assert.Equal(4, opened.Layers.Count);

            var sources = Directory.GetFiles(PulsarProject.SourcesOf(extract));
            Assert.Equal(4, sources.Length);
        }
        finally
        {
            Directory.Delete(folder, recursive: true);
        }
    }

    [Fact]
    public void KiCadCli_FindReturnsAnExistingPathWhenFound()
    {
        string? path = KiCadCli.Find();

        if (path is not null)
        {
            Assert.True(File.Exists(path), $"kicad-cli reported at {path} but the file is missing.");
        }
    }
}
