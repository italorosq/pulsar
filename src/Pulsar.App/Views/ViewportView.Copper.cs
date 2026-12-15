using System.Windows.Media;
using System.Windows.Media.Media3D;
using Pulsar.App.ViewModels;

namespace Pulsar.App.Views;

/// <summary>
/// A placa como material: cobre inteiro e, por onde a fresa passa, o sulco que expõe o laminado. O
/// que sobra são as trilhas, para qualquer G-code, sem precisar dos Gerbers. A largura do sulco é
/// aproximada (o arquivo não diz qual é a fresa): é leitura, não medida.
/// </summary>
public partial class ViewportView
{
    // Cores do material, não do tema.
    private static readonly Color Copper = Color.FromRgb(0xA8, 0x66, 0x36);
    private static readonly Color Laminate = Color.FromRgb(0x2B, 0x1A, 0x12);

    private const double IsolationKerfMm = 0.45;
    private const double ThroughKerfMm = 1.6;
    private const double ThroughDepthMm = 0.5;
    private const double HoleRadiusMm = 0.45;

    private ModelVisual3D? _toolStar;

    private static Material Flat(Color color) => new MaterialGroup
    {
        Children =
        {
            new DiffuseMaterial(Brushes.Black),
            new EmissiveMaterial(new SolidColorBrush(color)),
        },
    };

    /// <summary>Com programa aberto ou placa localizada a base é cobre; vazia, é o fundo do tema.</summary>
    private bool HasStock => _segments.Count > 0 || _viewModel?.Probe.LocatedBoardWork is not null;

    private Material BoardMaterial() =>
        HasStock
            ? Flat(Copper)
            : new DiffuseMaterial(new SolidColorBrush(ThemeColor("Color.Bg0", Color.FromRgb(0x0E, 0x0F, 0x10))));

    private void AddKerfVisual(Color color)
    {
        var mesh = new MeshGeometry3D();
        Point3D? last = null;

        foreach (var segment in _segments)
        {
            if (!segment.IsCut || segment.Kind == MotionSegmentKind.Rapid) continue;

            var a = OnSurface(segment.Start);
            var b = OnSurface(segment.End);

            if (Math.Abs(segment.Start.X - segment.End.X) < 1e-7 && Math.Abs(segment.Start.Y - segment.End.Y) < 1e-7)
            {
                if (IsHole(segment)) AddDisc(mesh, a, HoleRadiusMm, 20);
                continue;
            }

            double depth = Math.Max(Math.Abs(segment.Start.Z), Math.Abs(segment.End.Z));
            double half = (depth > ThroughDepthMm ? ThroughKerfMm : IsolationKerfMm) / 2;

            var direction = new Vector3D(b.X - a.X, b.Y - a.Y, 0);
            if (direction.Length < 1e-9) continue;
            direction.Normalize();
            var side = new Vector3D(-direction.Y, direction.X, 0) * half;

            AddQuad(mesh, a - side, b - side, b + side, a + side);

            // Juntas redondas: um disco no começo de cada corrente e em cada fim de segmento.
            if (last is not { } previous || (previous - a).Length > 1e-6) AddDisc(mesh, a, half, 10);
            AddDisc(mesh, b, half, 10);
            last = b;
        }

        if (mesh.Positions.Count == 0) return;

        mesh.Freeze();

        // Difuso, não emissivo: o emissivo é somado, e onde os discos das juntas se sobrepõem (curvas)
        // o sulco acumulava até ficar branco. O difuso vence pelo teste de profundidade.
        var material = new DiffuseMaterial(new SolidColorBrush(color));
        AddVisual("cuts", new ModelVisual3D
        {
            Content = new GeometryModel3D(mesh, material) { BackMaterial = material },
        });
    }

    /// <summary>
    /// Um mergulho só é furo se passa do cobre; no isolamento cada entrada da fresa também é um
    /// movimento só em Z, e desenhá-las como furos enchia a placa de quadradinhos.
    /// </summary>
    private static bool IsHole(MotionSegment segment) =>
        -Math.Min(segment.Start.Z, segment.End.Z) > ThroughDepthMm; // o mergulho vem de cima: conta o fundo

    /// <summary>Na superfície da placa (ou do mapa), logo abaixo das linhas do percurso.</summary>
    private Point3D OnSurface(Point3D point)
    {
        double z = TryMapZ(point.X, point.Y, out double surface) ? surface + MapTraceClearance * 0.6 : 0.014;
        return new Point3D(point.X - _sceneMinX, point.Y - _sceneMinY, z);
    }

    private static void AddQuad(MeshGeometry3D mesh, Point3D a, Point3D b, Point3D c, Point3D d)
    {
        int at = mesh.Positions.Count;
        mesh.Positions.Add(a);
        mesh.Positions.Add(b);
        mesh.Positions.Add(c);
        mesh.Positions.Add(d);
        foreach (int i in (int[])[0, 1, 2, 0, 2, 3]) mesh.TriangleIndices.Add(at + i);
    }

    private static void AddDisc(MeshGeometry3D mesh, Point3D center, double radius, int sides)
    {
        int at = mesh.Positions.Count;
        mesh.Positions.Add(center);
        for (int i = 0; i < sides; i++)
        {
            double angle = i * Math.PI * 2 / sides;
            mesh.Positions.Add(new Point3D(center.X + radius * Math.Cos(angle), center.Y + radius * Math.Sin(angle), center.Z));
        }

        for (int i = 0; i < sides; i++)
        {
            mesh.TriangleIndices.Add(at);
            mesh.TriangleIndices.Add(at + 1 + i);
            mesh.TriangleIndices.Add(at + 1 + (i + 1) % sides);
        }
    }

    /// <summary>A fresa como a estrela de pulso, nas cores da marca, deitada sobre a placa.</summary>
    private ModelVisual3D ToolStar()
    {
        double s = Math.Clamp(Math.Max(_width, _height) * 0.035, 1.6, 6);

        GeometryModel3D Half(double mirror, Color color)
        {
            var mesh = new MeshGeometry3D();
            mesh.Positions.Add(new Point3D(0, 0, 0));
            foreach (var (x, y) in (ReadOnlySpan<(double, double)>)
                     [(0, 1), (0.14, 0.08), (0.62, 0), (0.14, -0.1), (0, -1)])
            {
                mesh.Positions.Add(new Point3D(mirror * x * s, y * s, 0));
            }

            for (int i = 1; i < 5; i++)
            {
                mesh.TriangleIndices.Add(0);
                mesh.TriangleIndices.Add(i);
                mesh.TriangleIndices.Add(i + 1);
            }

            var material = Flat(color);
            return new GeometryModel3D(mesh, material) { BackMaterial = material };
        }

        var group = new Model3DGroup();
        group.Children.Add(Half(1, Color.FromRgb(0xF7, 0xB2, 0x2B)));
        group.Children.Add(Half(-1, Color.FromRgb(0x3B, 0x6F, 0xD4)));

        // Escondida até haver posição.
        return new ModelVisual3D { Content = group, Transform = new ScaleTransform3D(0, 0, 0) };
    }
}
