using System.Diagnostics;

namespace Pulsar.Core.Import;

/// <summary>Runs the KiCad 10 command line to export Gerbers and drill files.</summary>
public static class KiCadCli
{
    /// <summary>The first kicad-cli found: a versioned install under Program Files, then PATH.</summary>
    public static string? Find()
    {
        foreach (var root in new[]
                 {
                     Environment.GetFolderPath(Environment.SpecialFolder.ProgramFiles),
                     Environment.GetFolderPath(Environment.SpecialFolder.ProgramFilesX86),
                 })
        {
            if (string.IsNullOrEmpty(root)) continue;

            string kicad = Path.Combine(root, "KiCad");
            if (!Directory.Exists(kicad)) continue;

            foreach (var version in Directory.EnumerateDirectories(kicad).OrderByDescending(Path.GetFileName, StringComparer.OrdinalIgnoreCase))
            {
                string candidate = Path.Combine(version, "bin", "kicad-cli.exe");
                if (File.Exists(candidate)) return candidate;
            }
        }

        string? path = Environment.GetEnvironmentVariable("PATH");
        if (path is not null)
        {
            foreach (var folder in path.Split(Path.PathSeparator, StringSplitOptions.RemoveEmptyEntries))
            {
                try
                {
                    string candidate = Path.Combine(folder.Trim('"'), "kicad-cli.exe");
                    if (File.Exists(candidate)) return candidate;
                }
                catch (ArgumentException)
                {
                    // A PATH entry with invalid characters is not worth failing over.
                }
            }
        }

        return null;
    }

    /// <summary>
    /// Exports the copper and edge layers plus the drill files of a .kicad_pcb into
    /// <paramref name="outputFolder"/>, then imports them.
    /// </summary>
    public static BoardImport ExportAndImport(string boardPath, string outputFolder)
    {
        Export(boardPath, outputFolder);
        return BoardImport.FromFolder(outputFolder);
    }

    public static void Export(string boardPath, string outputFolder)
    {
        if (!File.Exists(boardPath))
        {
            throw new FileNotFoundException("The KiCad board was not found.", boardPath);
        }

        string cli = Find() ?? throw new InvalidOperationException(
            "kicad-cli was not found. Install KiCad 8 or newer, or export the Gerbers by hand.");

        Directory.CreateDirectory(outputFolder);

        Run(cli, new[]
        {
            "pcb", "export", "gerbers",
            "-o", outputFolder,
            "--layers", "F.Cu,B.Cu,Edge.Cuts",
            "--no-protel-ext",
            boardPath,
        });

        Run(cli, new[]
        {
            "pcb", "export", "drill",
            "-o", outputFolder,
            "--format", "excellon",
            "--excellon-units", "mm",
            "--excellon-separate-th",
            boardPath,
        });
    }

    private static void Run(string executable, IReadOnlyList<string> arguments)
    {
        var startInfo = new ProcessStartInfo
        {
            FileName = executable,
            RedirectStandardOutput = true,
            RedirectStandardError = true,
            UseShellExecute = false,
            CreateNoWindow = true,
        };

        foreach (var argument in arguments) startInfo.ArgumentList.Add(argument);

        using var process = Process.Start(startInfo)
                            ?? throw new InvalidOperationException($"Could not start {executable}.");

        string output = process.StandardOutput.ReadToEnd();
        string error = process.StandardError.ReadToEnd();
        process.WaitForExit();

        if (process.ExitCode != 0)
        {
            throw new InvalidOperationException(
                $"kicad-cli failed with exit code {process.ExitCode}: {error.Trim()} {output.Trim()}".Trim());
        }
    }
}
