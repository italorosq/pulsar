using CommunityToolkit.Mvvm.ComponentModel;
using Pulsar.Core.Jobs;

namespace Pulsar.App.ViewModels;

public partial class PreviewViewModel : ObservableObject
{
    [ObservableProperty] private CamJob? job;
    [ObservableProperty] private string summary = "Gere o CAM para ver a prévia.";

    partial void OnJobChanged(CamJob? value)
    {
        Summary = value is null
            ? "Gere o CAM para ver a prévia."
            : $"{value.BoardBounds.Width:0.##} × {value.BoardBounds.Height:0.##} mm · " +
              $"{value.Operations.Count} operações · {value.TotalLengthMm:0} mm";
    }
}
