using System.IO.Compression;
using Pulsar.Core.Import;
using Xunit;

namespace Pulsar.Core.Tests;

public class LayerRecognitionTests
{
    [Theory]
    // KiCad
    [InlineData("placa-F_Cu.gbr", BoardLayer.CopperTop)]
    [InlineData("placa-B_Cu.gbr", BoardLayer.CopperBottom)]
    [InlineData("placa-Edge_Cuts.gbr", BoardLayer.EdgeCuts)]
    [InlineData("placa-PTH.drl", BoardLayer.DrillPlated)]
    [InlineData("placa-NPTH.drl", BoardLayer.DrillNonPlated)]
    [InlineData("placa.drl", BoardLayer.DrillPlated)]
    [InlineData("placa-F_Mask.gbr", BoardLayer.MaskTop)]
    [InlineData("placa-F_Silkscreen.gbr", BoardLayer.SilkTop)]
    [InlineData("placa-F_Paste.gbr", BoardLayer.Unknown)]
    // EasyEDA
    [InlineData("Gerber_TopLayer.GTL", BoardLayer.CopperTop)]
    [InlineData("Gerber_BottomLayer.GBL", BoardLayer.CopperBottom)]
    [InlineData("Gerber_BoardOutlineLayer.GKO", BoardLayer.EdgeCuts)]
    [InlineData("Gerber_BoardOutline.GKO", BoardLayer.EdgeCuts)]
    [InlineData("Drill_PTH_Through.DRL", BoardLayer.DrillPlated)]
    [InlineData("Drill_NPTH_Through.DRL", BoardLayer.DrillNonPlated)]
    [InlineData("Gerber_TopSolderMaskLayer.GTS", BoardLayer.MaskTop)]
    [InlineData("Gerber_TopSilkscreenLayer.GTO", BoardLayer.SilkTop)]
    // Altium / Protel
    [InlineData("Projeto.GTL", BoardLayer.CopperTop)]
    [InlineData("Projeto.GBL", BoardLayer.CopperBottom)]
    [InlineData("Projeto.GKO", BoardLayer.EdgeCuts)]
    [InlineData("Projeto.GM1", BoardLayer.EdgeCuts)]
    [InlineData("Projeto.GTS", BoardLayer.MaskTop)]
    [InlineData("Projeto.GBS", BoardLayer.MaskBottom)]
    [InlineData("Projeto.GTO", BoardLayer.SilkTop)]
    [InlineData("Projeto.GTP", BoardLayer.Unknown)]
    [InlineData("Projeto-RoundHoles.TXT", BoardLayer.DrillPlated)]
    [InlineData("Projeto.DRL", BoardLayer.DrillPlated)]
    public void Recognises_Common_Exporters(string fileName, BoardLayer expected)
    {
        Assert.Equal(expected, LayerClassifier.FromFileName(fileName));
    }

    [Theory]
    [InlineData(BoardLayer.CopperTop, LayerRole.Isolation)]
    [InlineData(BoardLayer.CopperBottom, LayerRole.IsolationBottom)]
    [InlineData(BoardLayer.EdgeCuts, LayerRole.Cutout)]
    [InlineData(BoardLayer.DrillPlated, LayerRole.Drilling)]
    [InlineData(BoardLayer.DrillNonPlated, LayerRole.Drilling)]
    [InlineData(BoardLayer.SilkTop, LayerRole.Ignore)]
    [InlineData(BoardLayer.Unknown, LayerRole.Ignore)]
    public void Suggests_A_Role(BoardLayer layer, LayerRole role)
    {
        Assert.Equal(role, LayerClassifier.SuggestRole(layer));
    }

    [Fact]
    public void Excellon_Text_Is_Sniffed_By_Content()
    {
        Assert.True(LayerClassifier.LooksLikeExcellon(new[] { "M48", "METRIC,TZ", "T01C0.800" }));
        Assert.True(LayerClassifier.LooksLikeExcellon(new[] { ";comentário", "T1C1.000" }));
        Assert.False(LayerClassifier.LooksLikeExcellon(new[] { "Leia-me", "Placa feita no KiCad" }));
    }

    [Fact]
    public void Imports_A_Zip_With_A_Subfolder_And_Suggests_Roles()
    {
        string folder = Path.Combine(AppContext.BaseDirectory, "fixtures", "teste-trilhas");
        string zip = Path.Combine(Path.GetTempPath(), $"pulsar-{Guid.NewGuid():N}.zip");
        try
        {
            using (var archive = ZipFile.Open(zip, ZipArchiveMode.Create))
            {
                foreach (var file in Directory.EnumerateFiles(folder))
                    archive.CreateEntryFromFile(file, "gerbers/" + Path.GetFileName(file));
                archive.CreateEntry("gerbers/leia-me.txt").Open().Dispose();
            }

            var board = BoardImport.FromZip(zip);
            Assert.Equal(Path.GetFileNameWithoutExtension(zip), board.Name);
            Assert.Contains(board.Layers, l => l.Role == LayerRole.Isolation);
            Assert.Contains(board.Layers, l => l.Role == LayerRole.Cutout);
            Assert.Contains(board.Layers, l => l.Role == LayerRole.Drilling);
            Assert.DoesNotContain(board.Layers, l => l.FileName == "leia-me.txt");
        }
        finally
        {
            File.Delete(zip);
        }
    }
}
