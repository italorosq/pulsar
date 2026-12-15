using System.Globalization;
using System.Xml.Linq;

namespace Pulsar.Engine.GCode;

/// <summary>
/// Uma grade de alturas em coordenadas de trabalho: <see cref="SizeX"/> × <see cref="SizeY"/> nós
/// igualmente espaçados entre <see cref="Min"/> e <see cref="Max"/>. É o formato da tela (superfície 3D,
/// mapa 2D) e dos mapas antigos <c>.pgrid</c>.
/// </summary>
public sealed class ProbeGrid
{
    private readonly double?[,] _heights;

    public ProbeGrid(Point2 min, Point2 max, int sizeX, int sizeY)
    {
        if (sizeX < 2 || sizeY < 2) throw new ArgumentOutOfRangeException(nameof(sizeX), "A grade precisa de pelo menos 2 × 2 nós.");
        if (!(max.X > min.X) || !(max.Y > min.Y)) throw new ArgumentException("A área da grade é vazia ou invertida.");
        if (!double.IsFinite(min.X) || !double.IsFinite(min.Y) || !double.IsFinite(max.X) || !double.IsFinite(max.Y))
        {
            throw new ArgumentException("Limites da grade inválidos.");
        }

        Min = min;
        Max = max;
        SizeX = sizeX;
        SizeY = sizeY;
        _heights = new double?[sizeX, sizeY];
    }

    /// <summary>
    /// Uma grade sobre a área do job, com nós a no máximo <paramref name="maxStep"/> mm e a
    /// <paramref name="margin"/> mm além dos limites.
    /// </summary>
    public static ProbeGrid Cover(Point2 min, Point2 max, double margin, double maxStep)
    {
        if (!(maxStep > 0)) throw new ArgumentOutOfRangeException(nameof(maxStep));
        var lo = new Point2(min.X - margin, min.Y - margin);
        var hi = new Point2(max.X + margin, max.Y + margin);
        int nx = Math.Max(2, (int)Math.Ceiling((hi.X - lo.X) / maxStep - 1e-9) + 1);
        int ny = Math.Max(2, (int)Math.Ceiling((hi.Y - lo.Y) / maxStep - 1e-9) + 1);
        return new ProbeGrid(lo, hi, nx, ny);
    }

    public Point2 Min { get; }

    public Point2 Max { get; }

    public int SizeX { get; }

    public int SizeY { get; }

    public double StepX => (Max.X - Min.X) / (SizeX - 1);

    public double StepY => (Max.Y - Min.Y) / (SizeY - 1);

    /// <summary>A altura medida no nó, ou nula se ainda não medida.</summary>
    public double? this[int x, int y] => _heights[x, y];

    /// <summary>Coordenadas XY do nó.</summary>
    public Point2 Node(int x, int y) => new(Min.X + StepX * x, Min.Y + StepY * y);

    public void Record(int x, int y, double height)
    {
        if (!double.IsFinite(height)) throw new ArgumentOutOfRangeException(nameof(height), "Altura inválida.");
        _heights[x, y] = height;
    }

    public int MeasuredCount
    {
        get
        {
            int n = 0;
            foreach (var h in _heights) if (h.HasValue) n++;
            return n;
        }
    }

    /// <summary>Algum nó medido: há alturas para mostrar.</summary>
    public bool HasHeights => MeasuredCount > 0;

    /// <summary>Todos os nós medidos.</summary>
    public bool IsComplete => MeasuredCount == SizeX * SizeY;

    public double MinHeight => Heights().DefaultIfEmpty(0).Min();

    public double MaxHeight => Heights().DefaultIfEmpty(0).Max();

    /// <summary>
    /// Altura interpolada (bilinear) em (x, y). Fora da grade usa a borda mais próxima. Exige a grade
    /// completa.
    /// </summary>
    public double InterpolateZ(double x, double y)
    {
        if (!IsComplete) throw new InvalidOperationException("A grade está incompleta.");

        double fx = Math.Clamp((x - Min.X) / StepX, 0, SizeX - 1);
        double fy = Math.Clamp((y - Min.Y) / StepY, 0, SizeY - 1);
        int ix = Math.Min((int)Math.Floor(fx), SizeX - 2);
        int iy = Math.Min((int)Math.Floor(fy), SizeY - 2);
        double tx = fx - ix, ty = fy - iy;

        double a = _heights[ix, iy]!.Value, b = _heights[ix + 1, iy]!.Value;
        double c = _heights[ix, iy + 1]!.Value, d = _heights[ix + 1, iy + 1]!.Value;
        return (a * (1 - tx) + b * tx) * (1 - ty) + (c * (1 - tx) + d * tx) * ty;
    }

    /// <summary>Lê um mapa <c>&lt;heightmap MinX=… SizeX=…&gt;&lt;point X= Y=&gt;z&lt;/point&gt;…</c>.</summary>
    public static ProbeGrid Load(string path)
    {
        var root = XDocument.Load(path).Root ?? throw new InvalidDataException("Arquivo de mapa vazio.");
        if (root.Name.LocalName != "heightmap") throw new InvalidDataException("O arquivo não é um mapa de altura.");

        var grid = new ProbeGrid(
            new Point2(Attr(root, "MinX"), Attr(root, "MinY")),
            new Point2(Attr(root, "MaxX"), Attr(root, "MaxY")),
            (int)Attr(root, "SizeX"),
            (int)Attr(root, "SizeY"));

        foreach (var point in root.Elements("point"))
        {
            int x = (int)Attr(point, "X");
            int y = (int)Attr(point, "Y");
            if (x < 0 || y < 0 || x >= grid.SizeX || y >= grid.SizeY) throw new InvalidDataException($"Nó fora da grade: {x}, {y}.");
            if (!double.TryParse(point.Value, NumberStyles.Float, CultureInfo.InvariantCulture, out double z) || !double.IsFinite(z))
            {
                throw new InvalidDataException($"Altura inválida no nó {x}, {y}.");
            }

            grid.Record(x, y, z);
        }

        return grid;
    }

    public void Save(string path)
    {
        var root = new XElement("heightmap",
            new XAttribute("MinX", Inv(Min.X)), new XAttribute("MinY", Inv(Min.Y)),
            new XAttribute("MaxX", Inv(Max.X)), new XAttribute("MaxY", Inv(Max.Y)),
            new XAttribute("SizeX", SizeX), new XAttribute("SizeY", SizeY));

        for (int x = 0; x < SizeX; x++)
        {
            for (int y = 0; y < SizeY; y++)
            {
                if (_heights[x, y] is double z)
                {
                    root.Add(new XElement("point", new XAttribute("X", x), new XAttribute("Y", y), Inv(z)));
                }
            }
        }

        string temp = path + ".tmp";
        new XDocument(new XDeclaration("1.0", "utf-8", null), root).Save(temp);
        File.Move(temp, path, overwrite: true);
    }

    private IEnumerable<double> Heights()
    {
        foreach (var h in _heights) if (h is double v) yield return v;
    }

    private static double Attr(XElement element, string name)
    {
        string? text = element.Attribute(name)?.Value;
        if (text is null || !double.TryParse(text, NumberStyles.Float, CultureInfo.InvariantCulture, out double value) || !double.IsFinite(value))
        {
            throw new InvalidDataException($"Atributo {name} ausente ou inválido.");
        }

        return value;
    }

    private static string Inv(double value) => value.ToString("0.######", CultureInfo.InvariantCulture);
}
