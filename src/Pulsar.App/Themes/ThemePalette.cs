using System.ComponentModel;
using System.IO;
using System.Windows;
using System.Windows.Input;
using System.Windows.Media;
using CommunityToolkit.Mvvm.Input;

namespace Pulsar.App.Themes;

public sealed record ThemeInfo(string Id, string Name);

/// <summary>
/// As cores do app, por tema. Um tema troca só cores: os pincéis de Tokens.xaml estão ligados ao
/// indexador daqui, então a troca vale na hora, sem recarregar telas (e sem mexer na máquina).
/// Quem lê um <c>Color.*</c> por código recebe o valor novo nos recursos da aplicação e redesenha
/// ao ouvir <see cref="Changed"/>. O vermelho continua reservado a alarme e parada em todos.
/// </summary>
public sealed class ThemePalette : INotifyPropertyChanged
{
    public const string DefaultId = "sodio";

    public static IReadOnlyList<ThemeInfo> Themes { get; } =
    [
        new("sodio", "Sódio"),
        new("neon", "Neon"),
        new("cometa", "Cometa"),
        new("claro", "Claro"),
    ];

    // Ordem das colunas: Sódio, Neon, Cometa, Claro.
    private static readonly (string Key, string Sodio, string Neon, string Cometa, string Claro)[] Table =
    [
        ("Bg0", "#0B0E18", "#070A14", "#171B24", "#E9E6DC"),
        ("Bg1", "#121728", "#0D1324", "#1B2230", "#F4F2EA"),
        ("Bg2", "#1A2036", "#121A30", "#202836", "#FAF8F2"),
        ("Rail", "#070912", "#04060D", "#0E1724", "#DCD8CA"),
        ("Line", "#27304A", "#22305A", "#2A303C", "#C4C0B0"),
        ("LineHi", "#3E5A80", "#2F8FA8", "#4A5468", "#4A5560"),
        ("Text", "#E8E4DA", "#D6E6F5", "#E6EAF2", "#1B242D"),
        ("Strong", "#FAF6EC", "#F2FBFF", "#F5F7FA", "#0C1218"),
        ("TextDim", "#9AA6C0", "#8FA6C4", "#98A1B2", "#4F5963"),
        ("TextLow", "#A6B0C6", "#9FB3CE", "#A4ADBE", "#47505A"),
        ("Accent", "#F7B22B", "#FF4FA8", "#F7B22B", "#A93600"),
        ("AccentHi", "#FFC65C", "#FF80C2", "#FFC65C", "#862B00"),
        ("AccentLo", "#6B4E12", "#5E1A47", "#6B4E12", "#F0C4AC"),
        ("OnAccent", "#14100A", "#16040D", "#131722", "#FFFFFF"),
        ("Cyan", "#2DE2E6", "#2DE2E6", "#6E9BF0", "#005A84"),
        ("Violet", "#8FA3C8", "#7D8FB8", "#7A8AA3", "#546878"),
        ("Ok", "#5CD68D", "#3DF5B0", "#3FCB7C", "#14603A"),
        ("Warn", "#FFA92E", "#FFC857", "#FFA92E", "#735200"),
        ("Danger", "#FF4D4D", "#FF4D4D", "#FF5D5D", "#9C0F27"),
        ("DangerHi", "#FF7070", "#FF7070", "#FF7F7F", "#B3132F"),
        ("DangerLo", "#C93434", "#C93434", "#C94444", "#7A0B1E"),
        ("Isolation", "#F7B22B", "#FF4FA8", "#F7B22B", "#A93600"),
        ("Drill", "#FAF6EC", "#F2FBFF", "#F5F7FA", "#0C1218"),
        ("Contour", "#2DE2E6", "#2DE2E6", "#6E9BF0", "#005A84"),
        ("Map.Low", "#2DE2E6", "#2DE2E6", "#6E9BF0", "#005A84"),
        ("Map.Mid", "#FAF6EC", "#F2FBFF", "#F5F7FA", "#D9D2C5"),
        ("Map.High", "#F7B22B", "#FF4FA8", "#F7B22B", "#A93600"),
        ("State.Idle", "#5CD68D", "#3DF5B0", "#3FCB7C", "#14603A"),
        ("State.Running", "#2DE2E6", "#2DE2E6", "#6E9BF0", "#005A84"),
        ("State.Hold", "#FFA92E", "#FFC857", "#FFA92E", "#735200"),
        ("State.Alarm", "#FF4D4D", "#FF4D4D", "#FF5D5D", "#9C0F27"),
        ("State.Disconnected", "#3E5A80", "#2F8FA8", "#4A5468", "#8C8878"),

        // Só a tela inicial: céu, névoa, cidade, neon e chuva.
        ("Neon", "#FF4FA8", "#2DE2E6", "#F7B22B", "#A93600"),
        ("Haze", "#FF7A29", "#C23AA8", "#3B6FD4", "#E8A56A"),
        ("Sky0", "#05060D", "#03040A", "#10131B", "#DDE3E8"),
        ("Sky1", "#141226", "#101033", "#171B24", "#E9E6DC"),
        ("Sky2", "#5A2A2E", "#3A1450", "#1D2740", "#F0D9C0"),
        ("Sky3", "#8A3D22", "#5E1A63", "#243456", "#EBC29E"),
        ("City1", "#1B1526", "#15122E", "#1B2230", "#CFC6B6"),
        ("City2", "#0A0C16", "#070814", "#0E1724", "#B9B2A3"),
        ("Wave", "#CFE9F5", "#CFF8FF", "#C9D4EA", "#3A4550"),
        ("Rain", "#BFE6FF", "#9FE8FF", "#8FA0C0", "#4A5560"),
    ];

    private static readonly string SavedPath = Path.Combine(
        Environment.GetFolderPath(Environment.SpecialFolder.ApplicationData), "Pulsar", "theme.txt");

    private readonly Dictionary<string, Color> _colors = new(StringComparer.Ordinal);

    private ThemePalette()
    {
        Id = DefaultId;
        Fill(DefaultId);
        SelectCommand = new RelayCommand<string>(id => Select(id));
        CycleCommand = new RelayCommand(() => Select(Next(Id)));
    }

    public static ThemePalette Current { get; } = new();

    public event PropertyChangedEventHandler? PropertyChanged;

    /// <summary>Depois que as cores mudaram; para o que é desenhado por código.</summary>
    public event EventHandler? Changed;

    public string Id { get; private set; }

    public string Name => Themes.First(t => t.Id == Id).Name;

    public ICommand SelectCommand { get; }

    public ICommand CycleCommand { get; }

    public Color this[string key] => _colors[key];

    public static IEnumerable<string> Keys => Table.Select(r => r.Key);

    public static string Normalize(string? id) =>
        Themes.FirstOrDefault(t => string.Equals(t.Id, id?.Trim(), StringComparison.OrdinalIgnoreCase))?.Id
        ?? DefaultId;

    public static string Next(string id)
    {
        int index = Themes.Select(t => t.Id).ToList().IndexOf(Normalize(id));
        return Themes[(index + 1) % Themes.Count].Id;
    }

    /// <summary>Aplica sem persistir.</summary>
    public void Apply(string? id)
    {
        Id = Normalize(id);
        Fill(Id);

        if (Application.Current is { } app)
        {
            foreach (var (key, color) in _colors) app.Resources["Color." + key] = color;
        }

        PropertyChanged?.Invoke(this, new PropertyChangedEventArgs("Item[]"));
        PropertyChanged?.Invoke(this, new PropertyChangedEventArgs(nameof(Id)));
        PropertyChanged?.Invoke(this, new PropertyChangedEventArgs(nameof(Name)));
        Changed?.Invoke(this, EventArgs.Empty);
    }

    /// <summary>O tema salvo; <c>PULSAR_THEME</c> vence (capturas de tela).</summary>
    public static string LoadSaved()
    {
        string? forced = Environment.GetEnvironmentVariable("PULSAR_THEME");
        if (!string.IsNullOrWhiteSpace(forced)) return Normalize(forced);

        try
        {
            return File.Exists(SavedPath) ? Normalize(File.ReadAllText(SavedPath)) : DefaultId;
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException)
        {
            return DefaultId;
        }
    }

    private void Select(string? id)
    {
        Apply(id);

        try
        {
            Directory.CreateDirectory(Path.GetDirectoryName(SavedPath)!);
            File.WriteAllText(SavedPath, Id);
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException)
        {
            // Preferência estética: sem disco, vale só nesta sessão.
        }
    }

    private void Fill(string id)
    {
        foreach (var row in Table)
        {
            string hex = id switch
            {
                "neon" => row.Neon,
                "cometa" => row.Cometa,
                "claro" => row.Claro,
                _ => row.Sodio,
            };

            _colors[row.Key] = (Color)ColorConverter.ConvertFromString(hex);
        }
    }
}
