using Pulsar.Core.Import;
using Pulsar.Core.Jobs;

namespace Pulsar.Cli;

internal static class ImportCommand
{
    public static int Run(string[] args)
    {
        if (args.Length < 2 || args[1] is "-h" or "--help")
        {
            Console.WriteLine("Uso: pulsar import <pasta-gerber|arquivo.kicad_pcb> [--out projeto.pulsar]");
            return args.Length < 2 ? 1 : 0;
        }

        string input = args[1];
        string? output = null;

        for (int i = 2; i < args.Length; i++)
        {
            if (args[i] == "--out" && i + 1 < args.Length) output = args[++i];
        }

        BoardImport import;
        string? temporaryFolder = null;

        try
        {
            if (Directory.Exists(input))
            {
                import = BoardImport.FromFolder(input);
                import.Name = new DirectoryInfo(input).Name;
            }
            else if (input.EndsWith(".kicad_pcb", StringComparison.OrdinalIgnoreCase))
            {
                temporaryFolder = Path.Combine(Path.GetTempPath(), "pulsar-export-" + Guid.NewGuid().ToString("N"));
                import = KiCadCli.ExportAndImport(input, temporaryFolder);
                import.Name = Path.GetFileNameWithoutExtension(input);
            }
            else
            {
                Console.Error.WriteLine($"Entrada não reconhecida: {input}");
                return 1;
            }
        }
        catch (Exception ex)
        {
            Console.Error.WriteLine($"Falha ao importar: {ex.Message}");
            return 1;
        }
        finally
        {
            if (temporaryFolder is not null)
            {
                try { Directory.Delete(temporaryFolder, recursive: true); } catch (IOException) { /* best effort */ }
            }
        }

        print(import);

        if (output is not null)
        {
            var manifest = PulsarProject.Save(output, import.Name, import);
            Console.WriteLine();
            Console.WriteLine($"Projeto salvo em {output} ({manifest.Layers.Count} camadas).");
        }

        return import.Diagnostics.Count == 0 ? 0 : 2;

        static void print(BoardImport import)
        {
            Console.WriteLine($"Placa: {import.Name}");
            Console.WriteLine($"Tamanho: {import.BoardBounds.Width:0.###} x {import.BoardBounds.Height:0.###} mm");
            Console.WriteLine($"Origem: ({import.BoardBounds.MinX:0.###}, {import.BoardBounds.MinY:0.###})");
            Console.WriteLine();
            Console.WriteLine("Camadas:");
            foreach (var layer in import.Layers)
            {
                int count = layer.Gerber?.Objects.Count ?? (layer.Drill?.Hits.Count ?? 0) + (layer.Drill?.Slots.Count ?? 0);
                Console.WriteLine($"  {layer.Layer,-16} {layer.FileName,-24} {count} objetos");
            }

            if (import.Diagnostics.Count > 0)
            {
                Console.WriteLine();
                Console.WriteLine("Avisos:");
                foreach (var diagnostic in import.Diagnostics) Console.WriteLine($"  - {diagnostic}");
            }
        }
    }
}
