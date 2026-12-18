using Pulsar.Engine;
using Pulsar.Engine.GCode;
using System.Globalization;
using System.IO;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using Microsoft.Win32;
using Pulsar.Core.Leveling;

namespace Pulsar.App.ViewModels;

/// <summary>Applies a saved height map to a G-code file with no machine connected.</summary>
public partial class LevelViewModel : ObservableObject
{
    private readonly FileViewModel _file;
    private OfflineLevelingResult? _result;

    public LevelViewModel(FileViewModel file)
    {
        _file = file;
        _file.FileChanged += (_, loaded) => GcodePath = loaded.FilePath ?? "";
    }

    [ObservableProperty] private string gcodePath = "";
    [ObservableProperty] private string mapPath = "";
    [ObservableProperty] private bool mapIsMachineBased;
    [ObservableProperty] private bool zeroSaved;
    [ObservableProperty] private bool zeroReference = true;
    [ObservableProperty] private bool zeroCorner;
    [ObservableProperty] private bool hasSavedZero;
    [ObservableProperty] private string referenceX = "0";
    [ObservableProperty] private string referenceY = "0";
    [ObservableProperty] private string maxSegmentMm = "1";
    [ObservableProperty] private string summary = "Escolha o G-code e o mapa.";
    [ObservableProperty] private bool failed;
    [ObservableProperty] private bool canSave;

    public string GcodeName => GcodePath.Length == 0 ? "Nenhum" : Path.GetFileName(GcodePath);
    public string MapName => MapPath.Length == 0 ? "Nenhum" : Path.GetFileName(MapPath);

    partial void OnGcodePathChanged(string value) { OnPropertyChanged(nameof(GcodeName)); Reset(); }
    partial void OnMapPathChanged(string value) { OnPropertyChanged(nameof(MapName)); Reset(); }
    // As três opções são exclusivas também aqui, não só nos botões: a tela nasce depois do mapa.
    partial void OnZeroSavedChanged(bool value) { if (value) { ZeroReference = false; ZeroCorner = false; } Reset(); }
    partial void OnZeroReferenceChanged(bool value) { if (value) { ZeroSaved = false; ZeroCorner = false; } Reset(); }
    partial void OnZeroCornerChanged(bool value) { if (value) { ZeroSaved = false; ZeroReference = false; } Reset(); }
    partial void OnReferenceXChanged(string value) => Reset();
    partial void OnReferenceYChanged(string value) => Reset();
    partial void OnMaxSegmentMmChanged(string value) => Reset();

    private void Reset()
    {
        _result = null;
        CanSave = false;
        Failed = false;
        Summary = GcodePath.Length > 0 && MapPath.Length > 0 ? "Clique em Corrigir." : "Escolha o G-code e o mapa.";
    }

    [RelayCommand]
    private async Task PickGcode()
    {
        var dialog = new OpenFileDialog { Filter = "G-code (*.nc;*.ngc;*.tap;*.gcode)|*.nc;*.ngc;*.tap;*.gcode|Todos (*.*)|*.*" };
        if (dialog.ShowDialog() != true) return;

        GcodePath = dialog.FileName;
        await _file.LoadPathAsync(dialog.FileName);
    }

    [RelayCommand]
    private void PickMap()
    {
        var dialog = new OpenFileDialog { Filter = "Mapas (*.pmap;*.pgrid)|*.pmap;*.pgrid|Todos (*.*)|*.*" };
        if (dialog.ShowDialog() == true) UseMap(dialog.FileName);
    }

    public void UseMap(string path)
    {
        MapPath = path;
        MapIsMachineBased = string.Equals(Path.GetExtension(path), ".pmap", StringComparison.OrdinalIgnoreCase);
        HasSavedZero = false;
        if (!MapIsMachineBased) return;

        try
        {
            var map = HeightMap.Load(path);
            HasSavedZero = map is { WorkOffsetX: not null, WorkOffsetY: not null };
            if (HasSavedZero) ZeroSaved = true; else ZeroReference = true;
        }
        catch (Exception ex) when (ex is IOException or InvalidDataException or ArgumentException)
        {
            Fail(ex.Message);
        }
    }

    [RelayCommand]
    private void Apply()
    {
        if (GcodePath.Length == 0 || MapPath.Length == 0)
        {
            Fail("Escolha o G-code e o mapa.");
            return;
        }

        if (!TryNumber(ReferenceX, out double x) || !TryNumber(ReferenceY, out double y)
            || !TryNumber(MaxSegmentMm, out double segment) || segment <= 0)
        {
            Fail("Informe números válidos (o segmento máximo precisa ser maior que zero).");
            return;
        }

        try
        {
            IHeightField field;
            if (MapIsMachineBased)
            {
                var zero = ZeroSaved ? MapZero.SavedInMap : ZeroCorner ? MapZero.LowerLeftCorner : MapZero.ReferenceAt;
                field = OfflineLeveling.FieldFrom(HeightMap.Load(MapPath), zero, x, y);
            }
            else
            {
                field = new ProbeGridField(ProbeGrid.Load(MapPath));
            }

            _result = OfflineLeveling.Apply(File.ReadAllLines(GcodePath), field, segment);
            Failed = _result.OutsideGrid > 0;
            Summary = _result.Summary;
            CanSave = true;
            _file.SetLevelled(GCodeProgram.Parse(_result.Lines));
        }
        catch (Exception ex)
        {
            Fail(ex.Message);
        }
    }

    [RelayCommand]
    private void Save()
    {
        if (_result is null) return;

        var dialog = new SaveFileDialog
        {
            Filter = "G-code (*.nc)|*.nc",
            InitialDirectory = Path.GetDirectoryName(GcodePath),
            FileName = Path.GetFileNameWithoutExtension(GcodePath) + "-nivelado.nc",
        };
        if (dialog.ShowDialog() != true) return;

        try
        {
            File.WriteAllLines(dialog.FileName, _result.Lines);
            Summary = "Salvo em " + dialog.FileName + Environment.NewLine + _result.Summary;
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            Fail("Não foi possível salvar: " + ex.Message);
        }
    }

    private void Fail(string message)
    {
        _result = null;
        CanSave = false;
        Failed = true;
        Summary = message;
    }

    private static bool TryNumber(string text, out double value) =>
        double.TryParse(text.Replace(',', '.'), NumberStyles.Float, CultureInfo.InvariantCulture, out value)
        && double.IsFinite(value);
}
