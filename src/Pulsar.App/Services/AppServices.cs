namespace Pulsar.App.Services;

/// <summary>One machine connection shared by the machine and probe screens.</summary>
public static class AppServices
{
    public static MachineService Machine { get; } = new();
}
