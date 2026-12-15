using System.IO;
using System.Text.Json;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using Pulsar.Core.Probing;
using Pulsar.Core.Safety;

namespace Pulsar.App.ViewModels;

public sealed record MachineProfile(
    string Name,
    double WidthMm,
    double HeightMm,
    double ZMm,
    double WorkOriginXMm,
    double WorkOriginYMm,
    double MaxDepthMm,
    double ProbeMaxDepthMm = 10,
    string RenderMode = "auto",
    ProbeSettings? Probe = null,
    MachineEnvelope? Envelope = null);

public static class MachineProfileExtensions
{
    public static MachineLimits ToLimits(this MachineProfile profile) => new(
        profile.WidthMm,
        profile.HeightMm,
        profile.ZMm,
        profile.WorkOriginXMm,
        profile.WorkOriginYMm,
        profile.MaxDepthMm,
        profile.ProbeMaxDepthMm > MachineLimits.MinimumProbeDepthMm ? profile.ProbeMaxDepthMm : 10);

    /// <summary>Machine travel in MPos: the saved bounds, or GRBL's default [−travel, 0] per axis.</summary>
    public static MachineEnvelope ToEnvelope(this MachineProfile profile) =>
        profile.Envelope is { IsUsable: true } envelope
            ? envelope
            : MachineEnvelope.FromTravel(profile.WidthMm, profile.HeightMm, profile.ZMm);

    public static ProbeSettings ToProbeSettings(this MachineProfile profile) => profile.Probe ?? new ProbeSettings();
}

public partial class SettingsViewModel : ObservableObject
{
    private static readonly string SettingsPath = Path.Combine(
        Environment.GetFolderPath(Environment.SpecialFolder.ApplicationData), "Pulsar", "settings.json");

    [ObservableProperty] private string machineName = "TwoTrees TTC450 Pro";
    [ObservableProperty] private double widthMm = 450;
    [ObservableProperty] private double heightMm = 450;
    [ObservableProperty] private double zMm = 80;
    [ObservableProperty] private double workOriginXMm = 5;
    [ObservableProperty] private double workOriginYMm = 5;
    [ObservableProperty] private double maxDepthMm = 3;
    [ObservableProperty] private double probeMaxDepthMm = 10;

    // Apalpador lateral e bolacha (Pulsar.Core.Probing.ProbeSettings).
    [ObservableProperty] private double probeOffsetX;
    [ObservableProperty] private double probeOffsetY;
    [ObservableProperty] private double probeFastFeed = 200;
    [ObservableProperty] private double probeSlowFeed = 30;
    [ObservableProperty] private double probeBackoffMm = 0.5;
    [ObservableProperty] private double probeSearchMm = 5;
    [ObservableProperty] private double probeClearanceMm = 2;
    [ObservableProperty] private double plateThicknessMm;

    // Avanços quando a própria fresa é o apalpador (mapa com a fresa, zero no cobre; ADR 0005).
    [ObservableProperty] private double probeToolFastFeed = 60;
    [ObservableProperty] private double probeToolSlowFeed = 10;

    /// <summary>Spindle position for tool changes, machine coordinates; null = not set.</summary>
    [ObservableProperty] private double? toolChangeX;
    [ObservableProperty] private double? toolChangeY;
    [ObservableProperty] private double? toolChangeZ;

    // Curso em coordenadas de máquina (MPos), para os movimentos G53 das rotinas.
    [ObservableProperty] private double envelopeXMin = -450;
    [ObservableProperty] private double envelopeXMax;
    [ObservableProperty] private double envelopeYMin = -450;
    [ObservableProperty] private double envelopeYMax;
    [ObservableProperty] private double envelopeZMin = -80;
    [ObservableProperty] private double envelopeZMax;

    private ProbeSettings _probe = new();

    /// <summary>SP3 (auditoria 09): auto (teste de render no início), gpu ou software.</summary>
    [ObservableProperty] private string renderMode = "auto";

    [ObservableProperty] private string savedMessage = "";
    [ObservableProperty] private bool savedOk;

    partial void OnSavedMessageChanged(string value) => SavedOk = value.StartsWith("Salvo ", StringComparison.Ordinal);

    public event Action? Saved;

    /// <summary>Repeatability test and offset calibration of the side probe.</summary>
    public ProbeSetupViewModel ProbeSetup { get; }

    public SettingsViewModel()
    {
        ProbeSetup = new ProbeSetupViewModel(this);
        var profile = LoadOrDefault();

        MachineName = profile.Name;
        WidthMm = profile.WidthMm;
        HeightMm = profile.HeightMm;
        ZMm = profile.ZMm;
        WorkOriginXMm = profile.WorkOriginXMm;
        WorkOriginYMm = profile.WorkOriginYMm;
        MaxDepthMm = profile.MaxDepthMm;
        ProbeMaxDepthMm = profile.ProbeMaxDepthMm > MachineLimits.MinimumProbeDepthMm ? profile.ProbeMaxDepthMm : 10;
        RenderMode = NormalizeRenderMode(profile.RenderMode);
        LoadProbe(profile.ToProbeSettings());

        var envelope = profile.ToEnvelope();
        EnvelopeXMin = envelope.XMin; EnvelopeXMax = envelope.XMax;
        EnvelopeYMin = envelope.YMin; EnvelopeYMax = envelope.YMax;
        EnvelopeZMin = envelope.ZMin; EnvelopeZMax = envelope.ZMax;
    }

    private void LoadProbe(ProbeSettings probe)
    {
        _probe = probe;
        ProbeOffsetX = probe.OffsetX;
        ProbeOffsetY = probe.OffsetY;
        ProbeFastFeed = probe.FastFeed;
        ProbeSlowFeed = probe.SlowFeed;
        ProbeBackoffMm = probe.BackoffMm;
        ProbeSearchMm = probe.MaxSearchMm;
        ProbeClearanceMm = probe.ClearanceMm;
        PlateThicknessMm = probe.PlateThicknessMm;
        ProbeToolFastFeed = probe.ToolFastFeed;
        ProbeToolSlowFeed = probe.ToolSlowFeed;
        ToolChangeX = probe.ToolChangePosition?.X;
        ToolChangeY = probe.ToolChangePosition?.Y;
        ToolChangeZ = probe.ToolChangePosition?.Z;
    }

    /// <summary>The spindle's current machine position becomes the tool-change position (save after).</summary>
    [RelayCommand]
    private void RecordToolChangePosition()
    {
        var machine = Pulsar.App.Services.AppServices.Machine;
        if (!machine.IsConnected || !machine.IsHomed)
        {
            SavedMessage = "Conecte e faça homing antes de gravar a posição de troca.";
            return;
        }

        var p = machine.MachinePosition;
        ToolChangeX = Math.Round(p.X, 3);
        ToolChangeY = Math.Round(p.Y, 3);
        ToolChangeZ = Math.Round(p.Z, 3);
        SavedMessage = "Posição de troca lida da máquina. Clique em Salvar.";
    }

    /// <summary>The probe settings as edited (fields the screen does not show keep their saved value).</summary>
    public ProbeSettings EditedProbe() => _probe with
    {
        OffsetX = ProbeOffsetX,
        OffsetY = ProbeOffsetY,
        FastFeed = ProbeFastFeed,
        SlowFeed = ProbeSlowFeed,
        BackoffMm = ProbeBackoffMm,
        MaxSearchMm = ProbeSearchMm,
        ClearanceMm = ProbeClearanceMm,
        PlateThicknessMm = PlateThicknessMm,
        ToolFastFeed = ProbeToolFastFeed,
        ToolSlowFeed = ProbeToolSlowFeed,
        // Chosen on the map screen, maybe after this screen loaded: the live value wins.
        DefaultMapProbe = Pulsar.App.Services.AppServices.Machine.ProbeSettings.DefaultMapProbe,
        ToolChangePosition = ToolChangeX is double x && ToolChangeY is double y && ToolChangeZ is double z
            ? new MachinePoint(x, y, z)
            : null,
    };

    /// <summary>
    /// Saves new probe settings coming from a wizard (offset calibration), keeping the rest of the
    /// profile as saved.
    /// </summary>
    public static string? SaveProbe(ProbeSettings probe)
    {
        var errors = probe.Validate(LoadOrDefault().ProbeMaxDepthMm);
        if (errors.Count > 0) return errors[0];

        var profile = LoadOrDefault() with { Probe = probe };
        Write(profile);
        Pulsar.App.Services.AppServices.Machine.ProbeSettings = probe;
        return null;
    }

    private static void Write(MachineProfile profile)
    {
        Directory.CreateDirectory(Path.GetDirectoryName(SettingsPath)!);
        File.WriteAllText(SettingsPath, JsonSerializer.Serialize(profile, new JsonSerializerOptions { WriteIndented = true }));
    }

    /// <summary>SP3: JSON editado à mão pode trazer qualquer coisa — só os três nomes valem.</summary>
    public static string NormalizeRenderMode(string? mode) => mode is "gpu" or "software" ? mode : "auto";

    public static MachineProfile LoadOrDefault()
    {
        try
        {
            if (File.Exists(SettingsPath))
            {
                var loaded = JsonSerializer.Deserialize<MachineProfile>(File.ReadAllText(SettingsPath));
                if (loaded is not null)
                {
                    return loaded.ProbeMaxDepthMm > MachineLimits.MinimumProbeDepthMm
                        ? loaded
                        : loaded with { ProbeMaxDepthMm = 10 };
                }
            }
        }
        catch (Exception) { /* fall back to the defaults */ }

        return new MachineProfile("TwoTrees TTC450 Pro", 450, 450, 80, 5, 5, 3, 10);
    }

    [RelayCommand]
    private void Save()
    {
        // S8 (artifacts/audit/07-safety-security.md): o preflight confia no perfil salvo —
        // impossibilidades precisam ser recusadas AQUI, com o motivo, e não na hora de executar.
        if (WidthMm <= 0 || HeightMm <= 0 || ZMm <= 0)
        {
            SavedMessage = "O curso de X, Y e Z precisa ser positivo.";
            return;
        }

        if (MaxDepthMm <= 0 || MaxDepthMm >= ZMm)
        {
            SavedMessage = $"A profundidade de corte precisa ser positiva e menor que o curso Z (ate {ZMm:0.###} mm).";
            return;
        }

        if (ProbeMaxDepthMm <= MachineLimits.MinimumProbeDepthMm || ProbeMaxDepthMm > 50 || ProbeMaxDepthMm > ZMm)
        {
            SavedMessage = "O teto de busca deve ser maior que " + $"{MachineLimits.MinimumProbeDepthMm:0.###} mm e ficar abaixo de {Math.Min(50, ZMm):0.###} mm.";
            return;
        }

        if (RenderMode is not ("auto" or "gpu" or "software"))
        {
            SavedMessage = "A aceleração 3D precisa ser Auto, GPU ou Software.";
            return;
        }

        var probe = EditedProbe();
        var probeErrors = probe.Validate(ProbeMaxDepthMm);
        if (probeErrors.Count > 0)
        {
            SavedMessage = probeErrors[0];
            return;
        }

        var envelope = new MachineEnvelope(EnvelopeXMin, EnvelopeXMax, EnvelopeYMin, EnvelopeYMax, EnvelopeZMin, EnvelopeZMax);
        if (!envelope.IsUsable)
        {
            SavedMessage = "O curso em MPos precisa ter mínimo menor que máximo em X, Y e Z.";
            return;
        }

        var profile = new MachineProfile(
            MachineName, WidthMm, HeightMm, ZMm, WorkOriginXMm, WorkOriginYMm, MaxDepthMm, ProbeMaxDepthMm,
            RenderMode, probe, envelope);

        // A origem tem que descrever uma área de trabalho útil; sem isto o preflight bloquearia
        // todo job com um perfil que a tela de Configurações aceitou sem reclamar.
        if (!profile.ToLimits().IsUsable)
        {
            SavedMessage = "A origem de trabalho não descreve uma área útil dentro do curso da máquina.";
            return;
        }

        Write(profile);
        _probe = probe;
        Pulsar.App.Services.AppServices.Machine.Limits = profile.ToLimits();
        Pulsar.App.Services.AppServices.Machine.Envelope = envelope;
        Pulsar.App.Services.AppServices.Machine.ProbeSettings = probe;
        SavedMessage = $"Salvo em {SettingsPath}";
        Saved?.Invoke();
    }
}
