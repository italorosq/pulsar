using System.Globalization;
using Pulsar.Core.Cam;
using Pulsar.Core.GCode;
using Pulsar.Core.Import;
using Pulsar.Core.Jobs;

namespace Pulsar.Cam;

internal static class CamCommand
{
    public static int Run(string[] args)
    {
        if (args.Length < 2 || args[1] is "-h" or "--help")
        {
            Console.WriteLine("Uso: pulsar cam <pasta-gerber|arquivo.kicad_pcb> [opções]");
            Console.WriteLine();
            Console.WriteLine("  --out <arquivo.nc>    saída (padrão: <placa>.nc)");
            Console.WriteLine("  --thickness <mm>      espessura da placa (padrão 1.6)");
            Console.WriteLine("  --depth <mm>          profundidade do isolamento (padrão 0.05)");
            Console.WriteLine("  --passes <n>          passadas de isolamento (padrão 1)");
            Console.WriteLine("  --diameter <mm>       ponta da V-bit (padrão 0.1)");
            Console.WriteLine("  --angle <graus>       ângulo da V-bit (padrão 30)");
            Console.WriteLine("  --extra <mm>          folga do isolamento (padrão 0)");
            return args.Length < 2 ? 1 : 0;
        }

        string input = args[1];
        string? output = null;
        double thickness = 1.6, depth = 0.05, diameter = 0.1, angle = 30, extra = 0;
        int passes = 1;

        for (int i = 2; i < args.Length; i++)
        {
            string name = args[i];
            string? value = i + 1 < args.Length ? args[i + 1] : null;

            switch (name)
            {
                case "--out": output = value; i++; break;
                case "--thickness": thickness = Number(value, thickness); i++; break;
                case "--depth": depth = Number(value, depth); i++; break;
                case "--passes": passes = (int)Number(value, passes); i++; break;
                case "--diameter": diameter = Number(value, diameter); i++; break;
                case "--angle": angle = Number(value, angle); i++; break;
                case "--extra": extra = Number(value, extra); i++; break;
            }
        }

        BoardImport board;

        try
        {
            if (Directory.Exists(input))
            {
                board = BoardImport.FromFolder(input);
                board.Name = new DirectoryInfo(input).Name;
            }
            else if (input.EndsWith(".kicad_pcb", StringComparison.OrdinalIgnoreCase))
            {
                string temporary = Path.Combine(Path.GetTempPath(), "pulsar-export-" + Guid.NewGuid().ToString("N"));
                try
                {
                    board = KiCadCli.ExportAndImport(input, temporary);
                }
                finally
                {
                    try { Directory.Delete(temporary, recursive: true); } catch (IOException) { /* best effort */ }
                }

                board.Name = Path.GetFileNameWithoutExtension(input);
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

        var tool = ToolLibrary.VBit01 with
        {
            DiameterMm = diameter,
            AngleDeg = angle,
            Name = $"V-bit {diameter:0.###}/{angle:0.#}",
        };

        var settings = new CamSettings
        {
            IsolationTool = tool,
            Isolation = new IsolationOptions
            {
                DepthMm = -Math.Abs(depth),
                Passes = Math.Max(1, passes),
                ClearanceMm = extra,
            },
        }.ForThickness(thickness);

        var job = CamJob.Build(board, settings);

        foreach (var diagnostic in job.Diagnostics) Console.WriteLine($"Aviso: {diagnostic}");

        Console.WriteLine($"Placa: {board.Name} ({job.BoardBounds.Width:0.###} x {job.BoardBounds.Height:0.###} mm)");
        Console.WriteLine();

        foreach (var operation in job.Operations)
        {
            Console.WriteLine($"  {operation.Name,-24} T{operation.Tool.Number} {operation.Tool.Name,-22} " +
                              $"{operation.Paths.Count,4} caminhos  {operation.LengthMm,8:0.0} mm  Z{operation.DepthMm:0.###}");
        }

        if (job.Operations.Count == 0)
        {
            Console.Error.WriteLine("Nenhuma operação gerada.");
            return 2;
        }

        var validation = job.Validate(new ValidationContext());
        foreach (var warning in validation.Warnings) Console.WriteLine($"  aviso: {warning.Message}");
        foreach (var error in validation.Errors) Console.Error.WriteLine($"  ERRO: {error.Message}");

        if (!validation.IsValid)
        {
            Console.Error.WriteLine("Job recusado pelo validador; nenhum arquivo foi escrito.");
            return 3;
        }

        string gcode = job.ToGCode();
        output ??= Path.Combine(Directory.GetCurrentDirectory(),
            Path.GetFileNameWithoutExtension(input) + ".nc");

        File.WriteAllText(output, gcode);

        Console.WriteLine();
        Console.WriteLine($"G-code: {output} ({gcode.Length} bytes, {operations(job)} operações)");
        return 0;

        static string operations(CamJob job) => job.Operations.Count.ToString(CultureInfo.InvariantCulture);
    }

    private static double Number(string? text, double fallback) =>
        text is not null && double.TryParse(text, NumberStyles.Float, CultureInfo.InvariantCulture, out double value)
            ? value
            : fallback;
}
