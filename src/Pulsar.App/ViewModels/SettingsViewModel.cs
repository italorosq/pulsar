using System.IO;
using System.Text.Json;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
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
    string RenderMode = "auto");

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

    /// <summary>SP3 (auditoria 09): auto (teste de render no início), gpu ou software.</summary>
    [ObservableProperty] private string renderMode = "auto";

    [ObservableProperty] private string savedMessage = "";

    public event Action? Saved;

    public SettingsViewModel()
    {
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
            SavedMessage = "A busca do probe deve ser maior que " + $"{MachineLimits.MinimumProbeDepthMm:0.###} mm e ficar abaixo de {Math.Min(50, ZMm):0.###} mm.";
            return;
        }

        if (RenderMode is not ("auto" or "gpu" or "software"))
        {
            SavedMessage = "A aceleração 3D precisa ser Auto, GPU ou Software.";
            return;
        }

        var profile = new MachineProfile(
            MachineName, WidthMm, HeightMm, ZMm, WorkOriginXMm, WorkOriginYMm, MaxDepthMm, ProbeMaxDepthMm,
            RenderMode);

        // A origem tem que descrever uma área de trabalho útil; sem isto o preflight bloquearia
        // todo job com um perfil que a tela de Configurações aceitou sem reclamar.
        if (!profile.ToLimits().IsUsable)
        {
            SavedMessage = "A origem de trabalho não descreve uma área útil dentro do curso da máquina.";
            return;
        }

        Directory.CreateDirectory(Path.GetDirectoryName(SettingsPath)!);
        File.WriteAllText(SettingsPath, JsonSerializer.Serialize(profile, new JsonSerializerOptions { WriteIndented = true }));
        Pulsar.App.Services.AppServices.Machine.Limits = profile.ToLimits();
        SavedMessage = $"Salvo em {SettingsPath}";
        Saved?.Invoke();
    }
}
