using System.IO;
using System.Windows;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using Microsoft.Win32;
using coppercli.Core.GCode;
using coppercli.Core.GCode.GCodeCommands;
using coppercli.Core.Util;

namespace Pulsar.App.ViewModels;

public sealed record MotionLine(Point A, Point B, bool Cut);

public partial class FileViewModel : ObservableObject
{
    public GCodeFile? File { get; private set; }

    public event EventHandler<GCodeFile>? FileChanged;

    [ObservableProperty] private string fileName = "Nenhum arquivo aberto.";
    [ObservableProperty] private string info = "Abra um .nc gerado pelo FlatCAM.";
    [ObservableProperty] private string warnings = "";
    [ObservableProperty] private bool hasFile;
    [ObservableProperty] private IReadOnlyList<MotionLine> segments = Array.Empty<MotionLine>();

    [RelayCommand]
    private void Open()
    {
        var dialog = new OpenFileDialog
        {
            Title = "Abrir G-code",
            Filter = "G-code (*.nc;*.ngc;*.tap;*.gcode)|*.nc;*.ngc;*.tap;*.gcode|Todos os arquivos (*.*)|*.*",
        };

        if (dialog.ShowDialog() == true) LoadPath(dialog.FileName);
    }

    public void LoadPath(string path)
    {
        try
        {
            var file = GCodeFile.Load(path);
            File = file;
            FileName = Path.GetFileName(path);

            var (min, max) = file.CuttingBounds;
            Info = $"{max.X - min.X:0.##} Ã— {max.Y - min.Y:0.##} mm Â· " +
                   $"{file.Toolpath.Count} comandos Â· {file.TotalTime:hh\\:mm} Â· " +
                   $"{file.Phases.Count} fase(s)";

            Warnings = string.Join(" Â· ", file.Warnings);
            Segments = BuildSegments(file);
            HasFile = true;

            FileChanged?.Invoke(this, file);
        }
        catch (Exception ex)
        {
            Info = "Falha ao abrir: " + ex.Message;
            HasFile = false;
        }
    }

    private static IReadOnlyList<MotionLine> BuildSegments(GCodeFile file)
    {
        var lines = new List<MotionLine>();

        foreach (var command in file.Toolpath)
        {
            if (command is not Motion motion) continue;

            if (motion is Arc { FullyKnown: true })
            {
                foreach (var part in motion.Split(0.4))
                {
                    if (part.Start.X == part.End.X && part.Start.Y == part.End.Y) continue;
                    lines.Add(new MotionLine(ToPoint(part.Start), ToPoint(part.End), part.CutsTheBoard));
                }

                continue;
            }

            if (motion.Start.X == motion.End.X && motion.Start.Y == motion.End.Y) continue;

            lines.Add(new MotionLine(ToPoint(motion.Start), ToPoint(motion.End), motion.CutsTheBoard));
        }

        return lines;
    }
    private static Point ToPoint(Vector3 v) => new(v.X, v.Y);
}

