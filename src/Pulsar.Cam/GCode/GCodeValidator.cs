using Pulsar.Core.Cam;

namespace Pulsar.Core.GCode;

public sealed record ValidationContext
{
    public double MachineWidthMm { get; init; } = 450;
    public double MachineHeightMm { get; init; } = 450;
    public double WorkOriginXMm { get; init; } = 5;
    public double WorkOriginYMm { get; init; } = 5;
    public double MaxDepthMm { get; init; } = 3.0;
    public double MaxZMm { get; init; } = 80;
}

public enum ValidationSeverity
{
    Warning,
    Error,
}

public sealed record ValidationIssue(ValidationSeverity Severity, string Message);

public sealed class ValidationResult
{
    public List<ValidationIssue> Issues { get; } = new();

    public bool IsValid => Issues.All(i => i.Severity != ValidationSeverity.Error);

    public IEnumerable<ValidationIssue> Errors => Issues.Where(i => i.Severity == ValidationSeverity.Error);
    public IEnumerable<ValidationIssue> Warnings => Issues.Where(i => i.Severity == ValidationSeverity.Warning);

    public void Add(ValidationSeverity severity, string message) => Issues.Add(new ValidationIssue(severity, message));
}

/// <summary>
/// The last check before the machine: every cut must fit the work area, the depth must be sane,
/// and each path must have a feed. A job that fails here is not sent.
/// </summary>
public static class GCodeValidator
{
    public static ValidationResult Validate(IReadOnlyList<Operation> operations, ValidationContext context)
    {
        var result = new ValidationResult();

        if (operations.Count == 0)
        {
            result.Add(ValidationSeverity.Error, "O job não tem nenhuma operação.");
            return result;
        }

        double minX = -context.WorkOriginXMm;
        double maxX = context.MachineWidthMm - context.WorkOriginXMm;
        double minY = -context.WorkOriginYMm;
        double maxY = context.MachineHeightMm - context.WorkOriginYMm;

        foreach (var operation in operations)
        {
            if (operation.Tool.DiameterMm <= 0)
            {
                result.Add(ValidationSeverity.Error, $"{operation.Name}: a ferramenta tem diâmetro zero.");
            }

            if (operation.Tool.FeedMmMin <= 0)
            {
                result.Add(ValidationSeverity.Error, $"{operation.Name}: feed inválido.");
            }

            if (operation.Tool.Rpm <= 0)
            {
                result.Add(ValidationSeverity.Warning, $"{operation.Name}: RPM zero; o spindle não vai girar.");
            }

            foreach (var path in operation.Paths)
            {
                if (path.DepthMm < -context.MaxDepthMm)
                {
                    result.Add(ValidationSeverity.Error,
                        $"{operation.Name}: profundidade {path.DepthMm:0.###} mm passa do limite de {-context.MaxDepthMm:0.###} mm.");
                }

                if (path.SafeZMm <= 0)
                {
                    result.Add(ValidationSeverity.Error, $"{operation.Name}: altura segura Z{path.SafeZMm:0.###} não é positiva.");
                }
                else if (path.SafeZMm > context.MaxZMm)
                {
                    result.Add(ValidationSeverity.Error,
                        $"{operation.Name}: altura segura Z{path.SafeZMm:0.###} passa do curso Z ({context.MaxZMm:0.###} mm).");
                }

                if (path.Kind != ToolpathKind.Drill && path.Points.Count < 2)
                {
                    result.Add(ValidationSeverity.Warning, $"{operation.Name}: um caminho tem menos de dois pontos.");
                }

                foreach (var point in path.Points)
                {
                    if (point.X < minX || point.X > maxX || point.Y < minY || point.Y > maxY)
                    {
                        result.Add(ValidationSeverity.Error,
                            $"{operation.Name}: o ponto ({point.X:0.###}, {point.Y:0.###}) cai fora da área da máquina.");
                        break;
                    }
                }
            }
        }

        return result;
    }
}
