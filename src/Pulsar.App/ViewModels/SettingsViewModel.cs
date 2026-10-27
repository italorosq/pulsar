using System.IO;
using System.Text.Json;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;

namespace Pulsar.App.ViewModels;

public sealed record MachineProfile(
    string Name,
    double WidthMm,
    double HeightMm,
    double ZMm,
    double WorkOriginXMm,
    double WorkOriginYMm,
    double MaxDepthMm);

public static class MachineProfileExtensions
{
    public static Pulsar.Core.Safety.MachineLimits ToLimits(this MachineProfile profile) => new(
        profile.WidthMm,
        profile.HeightMm,
        profile.ZMm,
        profile.WorkOriginXMm,
        profile.WorkOriginYMm,
        profile.MaxDepthMm);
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
    [ObservableProperty] private string savedMessage = "";

    public static MachineProfile LoadOrDefault()
    {
        try
        {
            if (File.Exists(SettingsPath))
            {
                var loaded = JsonSerializer.Deserialize<MachineProfile>(File.ReadAllText(SettingsPath));
                if (loaded is not null) return loaded;
            }
        }
        catch (Exception) { /* fall back to the defaults */ }

        return new MachineProfile("TwoTrees TTC450 Pro", 450, 450, 80, 5, 5, 3);
    }

    [RelayCommand]
    private void Save()
    {
        var profile = new MachineProfile(
            MachineName, WidthMm, HeightMm, ZMm, WorkOriginXMm, WorkOriginYMm, MaxDepthMm);

        Directory.CreateDirectory(Path.GetDirectoryName(SettingsPath)!);
        File.WriteAllText(SettingsPath, JsonSerializer.Serialize(profile, new JsonSerializerOptions { WriteIndented = true }));
        Pulsar.App.Services.AppServices.Machine.Limits = profile.ToLimits();
        SavedMessage = $"Salvo em {SettingsPath}";
    }
}

