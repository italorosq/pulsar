using System.Collections.ObjectModel;
using System.IO;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using Microsoft.Win32;
using Pulsar.Core.Import;

namespace Pulsar.App.ViewModels;

public sealed record LayerRow(string Layer, string File, int Count);

public partial class ImportViewModel : ObservableObject
{
    private readonly Action<string> _status;

    public BoardImport? Board { get; private set; }

    public event EventHandler? Imported;

    [ObservableProperty] private string sourcePath = "Nenhuma placa carregada.";
    [ObservableProperty] private string boardSize = "â€”";
    [ObservableProperty] private string layerCount = "";
    [ObservableProperty] private bool hasBoard;

    public ObservableCollection<LayerRow> Layers { get; } = new();

    public ImportViewModel(Action<string> status) => _status = status;

    [RelayCommand]
    private void ImportFolder()
    {
        var dialog = new OpenFolderDialog { Title = "Pasta com os Gerbers" };
        if (dialog.ShowDialog() != true) return;

        try
        {
            Load(BoardImport.FromFolder(dialog.FolderName), dialog.FolderName);
        }
        catch (Exception ex)
        {
            _status("Falha ao importar: " + ex.Message);
        }
    }

    [RelayCommand]
    private void ImportKiCad()
    {
        var dialog = new OpenFileDialog
        {
            Title = "Projeto do KiCad",
            Filter = "KiCad PCB (*.kicad_pcb)|*.kicad_pcb",
        };

        if (dialog.ShowDialog() != true) return;

        string temporary = Path.Combine(Path.GetTempPath(), "pulsar-export-" + Guid.NewGuid().ToString("N"));

        try
        {
            Load(KiCadCli.ExportAndImport(dialog.FileName, temporary), dialog.FileName);
        }
        catch (Exception ex)
        {
            _status("Falha ao exportar do KiCad: " + ex.Message);
        }
        finally
        {
            try { Directory.Delete(temporary, recursive: true); } catch (IOException) { /* best effort */ }
        }
    }

    /// <summary>Imports a folder without a dialog, used by the command line and by tests.</summary>
    public void LoadFolder(string folder) => Load(BoardImport.FromFolder(folder), folder);

    private void Load(BoardImport board, string path)
    {
        Board = board;
        SourcePath = path;
        BoardSize = $"{board.BoardBounds.Width:0.###} Ã— {board.BoardBounds.Height:0.###} mm";

        Layers.Clear();
        foreach (var layer in board.Layers)
        {
            int count = layer.Gerber?.Objects.Count
                        ?? (layer.Drill?.Hits.Count ?? 0) + (layer.Drill?.Slots.Count ?? 0);

            Layers.Add(new LayerRow(layer.Layer.ToString(), layer.FileName, count));
        }

        LayerCount = $"{board.Layers.Count} camadas";
        HasBoard = true;

        _status(board.Diagnostics.Count == 0
            ? $"Placa importada: {BoardSize}."
            : string.Join(" Â· ", board.Diagnostics));

        Imported?.Invoke(this, EventArgs.Empty);
    }
}

