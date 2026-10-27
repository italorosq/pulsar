using System.Reflection;
using Pulsar.Cli;

string version = Assembly.GetExecutingAssembly().GetName().Version?.ToString(3) ?? "0.1.0";

if (args.Length > 0 && args[0].Equals("import", StringComparison.OrdinalIgnoreCase))
{
    return ImportCommand.Run(args);
}

if (args.Contains("--version") || args.Contains("-v"))
{
    Console.WriteLine($"pulsar {version}");
    return 0;
}

Console.WriteLine($"Pulsar {version} — fresagem de PCB em CNC GRBL");
Console.WriteLine();
Console.WriteLine("Uso: pulsar <comando> [opções]");
Console.WriteLine();
Console.WriteLine("Comandos (em construção):");
Console.WriteLine("  import <pasta|arquivo.kicad_pcb> [--out projeto.pulsar]");
Console.WriteLine("                           Importa Gerber/Excellon ou exporta do KiCad");
Console.WriteLine("  cam <projeto.pulsar>     Gera isolamento, furação e contorno (Fase 2)");
Console.WriteLine("  validate <arquivo.nc>    Valida bounds, Z, spindle e pré-condições (Fase 2)");
Console.WriteLine();
Console.WriteLine("Opções:");
Console.WriteLine("  -h, --help               Mostra esta ajuda");
Console.WriteLine("  -v, --version            Mostra a versão");
Console.WriteLine();
Console.WriteLine("Documentação: docs/HANDOFF.md");

return args.Length == 0 || args.Contains("--help") || args.Contains("-h") ? 0 : 1;
