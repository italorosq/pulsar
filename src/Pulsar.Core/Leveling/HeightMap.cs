using System.Globalization;
using System.Text;
using System.Text.Json;
using coppercli.Core.GCode;
using coppercli.Core.Util;
using Pulsar.Core.Probing;

namespace Pulsar.Core.Leveling;

/// <summary>
/// A height map in MACHINE coordinates, relative to a reference point.
/// </summary>
/// <remarks>
/// <para>Node XY is the position of the workpiece point (the side-probe tip), not of the spindle.
/// Node Z is the machine Z of the spindle when the side probe touched there.</para>
/// <para>What the cuts need is <c>dz(x, y) = z(x, y) − z(ref)</c>: the tool is zeroed with the touch
/// plate at the reference point, so dz is exactly how much higher (or lower) the copper is at (x, y)
/// than where Z0 was set — independent of how far the probe tip hangs below the spindle.</para>
/// </remarks>
public sealed class HeightMap
{
    public const int MaxNodesPerAxis = 200;

    private readonly double?[,] _z;

    private HeightMap(double minX, double minY, double step, int cols, int rows)
    {
        MinX = minX;
        MinY = minY;
        Step = step;
        Columns = cols;
        Rows = rows;
        _z = new double?[cols, rows];
    }

    public double MinX { get; }
    public double MinY { get; }

    /// <summary>Spacing between nodes, the same on both axes.</summary>
    public double Step { get; }

    public int Columns { get; }
    public int Rows { get; }
    public double MaxX => MinX + (Columns - 1) * Step;
    public double MaxY => MinY + (Rows - 1) * Step;
    public int TotalPoints => Columns * Rows;

    /// <summary>Reference point (machine XY of the workpiece point), chosen by the operator.</summary>
    public double ReferenceX { get; private set; }
    public double ReferenceY { get; private set; }

    /// <summary>Spindle machine Z at the reference contact; null until measured.</summary>
    public double? ReferenceZ { get; private set; }

    /// <summary>Second reading of the reference after the grid, to show drift.</summary>
    public double? ReferenceZAfter { get; private set; }

    public string? Note { get; set; }

    /// <summary>What touched the copper (ADR 0005). With <see cref="MapProbe.Tool"/> the reference
    /// contact is also the tool's Z zero; node XY is then the tool position itself (offset 0).</summary>
    public MapProbe Probe { get; set; } = MapProbe.SideProbe;

    /// <summary>Work zero (G54, machine XY) active when the map was measured; lets the map be applied
    /// to a G-code later, with no machine connected.</summary>
    public double? WorkOffsetX { get; set; }
    public double? WorkOffsetY { get; set; }

    public int MeasuredCount
    {
        get
        {
            int n = 0;
            foreach (var z in _z) if (z.HasValue) n++;
            return n;
        }
    }

    public bool IsComplete => ReferenceZ.HasValue && MeasuredCount == TotalPoints;

    /// <summary>
    /// A grid covering [minX, maxX] × [minY, maxY] with nodes no further apart than
    /// <paramref name="maxStep"/>. The area grows to a whole number of steps.
    /// </summary>
    public static HeightMap Create(double minX, double minY, double maxX, double maxY, double maxStep,
                                   double referenceX, double referenceY)
    {
        if (!double.IsFinite(minX) || !double.IsFinite(minY) || !double.IsFinite(maxX) || !double.IsFinite(maxY))
            throw new ArgumentException("Área do mapa inválida.");
        if (maxX < minX) (minX, maxX) = (maxX, minX);
        if (maxY < minY) (minY, maxY) = (maxY, minY);
        if (!(maxStep > 0.5)) throw new ArgumentException("O espaçamento da grade deve ser maior que 0,5 mm.");

        double width = maxX - minX, height = maxY - minY;
        if (width < 1 || height < 1) throw new ArgumentException("A área do mapa precisa ter pelo menos 1 × 1 mm.");

        int cols = Math.Max(2, (int)Math.Ceiling(width / maxStep - 1e-9) + 1);
        int rows = Math.Max(2, (int)Math.Ceiling(height / maxStep - 1e-9) + 1);
        double step = Math.Max(width / (cols - 1), height / (rows - 1));

        // The longer axis sets the step; recount the shorter one with it.
        cols = Math.Max(2, (int)Math.Ceiling(width / step - 1e-9) + 1);
        rows = Math.Max(2, (int)Math.Ceiling(height / step - 1e-9) + 1);
        if (cols > MaxNodesPerAxis || rows > MaxNodesPerAxis)
            throw new ArgumentException($"Grade grande demais ({cols} × {rows}); aumente o espaçamento.");

        // Centre the (possibly larger) grid on the requested area.
        double cx = (minX + maxX) / 2, cy = (minY + maxY) / 2;
        var map = new HeightMap(cx - (cols - 1) * step / 2, cy - (rows - 1) * step / 2, step, cols, rows);
        map.SetReference(referenceX, referenceY);
        return map;
    }

    /// <summary>A grid with a fixed number of nodes per axis over the area.</summary>
    public static HeightMap CreateByCount(double minX, double minY, double maxX, double maxY, int columns, int rows,
                                          double referenceX, double referenceY)
    {
        columns = Math.Max(2, columns);
        rows = Math.Max(2, rows);
        double step = Math.Max(Math.Abs(maxX - minX) / (columns - 1), Math.Abs(maxY - minY) / (rows - 1));
        return Create(minX, minY, maxX, maxY, Math.Max(step, 0.51), referenceX, referenceY);
    }

    public void SetReference(double x, double y)
    {
        if (!Contains(x, y))
            throw new ArgumentException("O ponto de referência precisa ficar dentro da área mapeada.");
        ReferenceX = x;
        ReferenceY = y;
        ReferenceZ = null;
        ReferenceZAfter = null;
    }

    public bool Contains(double x, double y) =>
        x >= MinX - 1e-6 && x <= MaxX + 1e-6 && y >= MinY - 1e-6 && y <= MaxY + 1e-6;

    public (double X, double Y) NodePosition(int i, int j) => (MinX + i * Step, MinY + j * Step);

    public double? RawZ(int i, int j) => _z[i, j];

    public void Record(int i, int j, double machineZ)
    {
        if (!double.IsFinite(machineZ)) throw new ArgumentException("Z inválido.");
        _z[i, j] = machineZ;
    }

    public void RecordReference(double machineZ) => ReferenceZ = machineZ;

    public void RecordReferenceAfter(double machineZ) => ReferenceZAfter = machineZ;

    /// <summary>Reference drift between the first and the second reading, if both exist.</summary>
    public double? ReferenceDrift => ReferenceZ is double a && ReferenceZAfter is double b ? b - a : null;

    /// <summary>
    /// Boustrophedon order: rows bottom to top, alternating direction, so the probe never jumps back
    /// across the board. Nodes already measured are skipped (resume after a failure).
    /// </summary>
    public IEnumerable<(int I, int J)> ZigZagOrder(bool unmeasuredOnly = true)
    {
        for (int j = 0; j < Rows; j++)
        {
            bool forward = j % 2 == 0;
            for (int k = 0; k < Columns; k++)
            {
                int i = forward ? k : Columns - 1 - k;
                if (!unmeasuredOnly || !_z[i, j].HasValue) yield return (i, j);
            }
        }
    }

    /// <summary>dz at a node; requires the node and the reference to be measured.</summary>
    public double Dz(int i, int j) =>
        (_z[i, j] ?? throw new InvalidOperationException("Ponto não medido."))
        - (ReferenceZ ?? throw new InvalidOperationException("Referência não medida."));

    public double[,] DzGrid()
    {
        RequireComplete();
        var grid = new double[Columns, Rows];
        for (int i = 0; i < Columns; i++)
            for (int j = 0; j < Rows; j++)
                grid[i, j] = Dz(i, j);
        return grid;
    }

    /// <summary>Bilinear dz at a machine (workpiece) point, clamped to the edges.</summary>
    public double DzAt(double x, double y, out bool outside) =>
        Bilinear.Interpolate(DzGrid(), MinX, MinY, Step, Step, x, y, out outside);

    public (double Min, double Max) DzRange()
    {
        var g = DzGrid();
        double min = double.MaxValue, max = double.MinValue;
        foreach (double v in g) { min = Math.Min(min, v); max = Math.Max(max, v); }
        return (min, max);
    }

    /// <summary>Largest height difference across the board ("desnível máximo").</summary>
    public double MaxDeviation
    {
        get { var (min, max) = DzRange(); return max - min; }
    }

    /// <summary>
    /// The map as a field over WORK coordinates, given the current G54 offset: a work point (x, y)
    /// is the machine point (x + g54X, y + g54Y).
    /// </summary>
    public IHeightField InWorkCoordinates(double g54X, double g54Y)
    {
        RequireComplete();
        return new WorkField(DzGrid(), MinX - g54X, MinY - g54Y, Step);
    }

    /// <summary>
    /// The same values as a vendored <see cref="ProbeGrid"/> in work coordinates, for the existing
    /// viewport surface, the 2D map and the remill offset.
    /// </summary>
    public ProbeGrid ToProbeGrid(double g54X, double g54Y)
    {
        // A step a hair larger than the real one makes the vendored constructor count exactly
        // Columns × Rows nodes; its GridX then comes back as the true step.
        var grid = new ProbeGrid(
            Step * (1 + 1e-9),
            new Vector2(MinX - g54X, MinY - g54Y),
            new Vector2(MaxX - g54X, MaxY - g54Y));

        for (int i = 0; i < Columns; i++)
            for (int j = 0; j < Rows; j++)
                if (_z[i, j].HasValue && ReferenceZ.HasValue)
                    grid.RecordMeasurement(i, j, Dz(i, j));

        return grid;
    }

    private void RequireComplete()
    {
        if (!IsComplete)
            throw new InvalidOperationException(
                "O mapa de altura está incompleto: meça a referência e todos os pontos antes de usá-lo.");
    }

    // ------------------------------------------------------------------ files

    private sealed record Dto(
        int Version, double MinX, double MinY, double Step, int Columns, int Rows,
        double ReferenceX, double ReferenceY, double? ReferenceZ, double? ReferenceZAfter,
        string? Note, double?[][] Z, double? WorkOffsetX = null, double? WorkOffsetY = null,
        string? Probe = null);

    public void Save(string path)
    {
        var z = new double?[Columns][];
        for (int i = 0; i < Columns; i++)
        {
            z[i] = new double?[Rows];
            for (int j = 0; j < Rows; j++) z[i][j] = _z[i, j];
        }

        var dto = new Dto(1, MinX, MinY, Step, Columns, Rows, ReferenceX, ReferenceY, ReferenceZ, ReferenceZAfter, Note, z, WorkOffsetX, WorkOffsetY,
            Probe == MapProbe.Tool ? "tool" : "side");
        File.WriteAllText(path, JsonSerializer.Serialize(dto, new JsonSerializerOptions { WriteIndented = true }));
    }

    public static HeightMap Load(string path)
    {
        Dto? dto;
        try
        {
            dto = JsonSerializer.Deserialize<Dto>(File.ReadAllText(path));
        }
        catch (JsonException ex)
        {
            throw new InvalidDataException("Este arquivo não é um mapa de altura do Pulsar (.pmap).", ex);
        }

        if (dto is null || dto.Version != 1 || dto.Columns < 2 || dto.Rows < 2
            || dto.Columns > MaxNodesPerAxis || dto.Rows > MaxNodesPerAxis
            || !(dto.Step > 0) || !double.IsFinite(dto.MinX) || !double.IsFinite(dto.MinY)
            || dto.Z is null || dto.Z.Length != dto.Columns || dto.Z.Any(c => c is null || c.Length != dto.Rows))
        {
            throw new InvalidDataException("Este arquivo não é um mapa de altura do Pulsar (.pmap).");
        }

        var map = new HeightMap(dto.MinX, dto.MinY, dto.Step, dto.Columns, dto.Rows);
        map.SetReference(dto.ReferenceX, dto.ReferenceY);
        if (dto.ReferenceZ is double rz) map.RecordReference(rz);
        if (dto.ReferenceZAfter is double rza) map.RecordReferenceAfter(rza);
        map.Note = dto.Note;
        map.WorkOffsetX = dto.WorkOffsetX;
        map.WorkOffsetY = dto.WorkOffsetY;
        map.Probe = string.Equals(dto.Probe, "tool", StringComparison.OrdinalIgnoreCase) ? MapProbe.Tool : MapProbe.SideProbe;
        for (int i = 0; i < dto.Columns; i++)
            for (int j = 0; j < dto.Rows; j++)
                if (dto.Z[i][j] is double v && double.IsFinite(v)) map.Record(i, j, v);
        return map;
    }

    /// <summary>
    /// Plain text, one node per line: <c>X Y Z</c> with Z = dz (G-Code Ripper's probe data format),
    /// in machine coordinates of the workpiece point.
    /// </summary>
    public string ToXyzText()
    {
        RequireComplete();
        var sb = new StringBuilder();
        foreach (var (i, j) in ZigZagOrder(unmeasuredOnly: false))
        {
            var (x, y) = NodePosition(i, j);
            sb.Append(x.ToString("0.0000", CultureInfo.InvariantCulture)).Append(' ')
              .Append(y.ToString("0.0000", CultureInfo.InvariantCulture)).Append(' ')
              .Append(Dz(i, j).ToString("0.0000", CultureInfo.InvariantCulture)).Append('\n');
        }

        return sb.ToString();
    }

    public void ExportXyz(string path) => File.WriteAllText(path, ToXyzText());

    private sealed class WorkField : IHeightField
    {
        private readonly double[,] _dz;
        private readonly double _minX, _minY, _step;

        public WorkField(double[,] dz, double minX, double minY, double step)
        {
            _dz = dz;
            _minX = minX;
            _minY = minY;
            _step = step;
        }

        public double CorrectionAt(double x, double y, out bool outside) =>
            Bilinear.Interpolate(_dz, _minX, _minY, _step, _step, x, y, out outside);
    }
}
