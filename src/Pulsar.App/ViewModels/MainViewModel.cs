using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;

namespace Pulsar.App.ViewModels;

public partial class MainViewModel : ObservableObject
{
    public ImportViewModel Import { get; }
    public CamViewModel Cam { get; }
    public PreviewViewModel Preview { get; }
    public MachineViewModel Machine { get; }
    public SettingsViewModel Settings { get; }

    public event Action<string>? PageRequested;

    [ObservableProperty] private string pageTitle = "Importar";
    [ObservableProperty] private string pageSubtitle = "Escolha a pasta Gerber ou um projeto do KiCad.";
    [ObservableProperty] private string statusMessage = "Pronto.";

    public MainViewModel()
    {
        Import = new ImportViewModel(SetStatus);
        Cam = new CamViewModel(Import, SetStatus);
        Preview = new PreviewViewModel();
        Machine = new MachineViewModel(SetStatus);
        Settings = new SettingsViewModel();
    }

    [RelayCommand]
    private void Navigate(string page)
    {
        (PageTitle, PageSubtitle) = page switch
        {
            "cam" => ("CAM", "Profundidade, passes e ferramenta do isolamento."),
            "preview" => ("Prévia 3D", "Placa, trilhas e o caminho de cada ferramenta."),
            "machine" => ("Máquina", "Conexão, jog, zero, probe e execução."),
            "settings" => ("Configurações", "Área de trabalho e parâmetros da máquina."),
            _ => ("Importar", "Escolha a pasta Gerber ou um projeto do KiCad."),
        };

        PageRequested?.Invoke(page);
    }

    private void SetStatus(string message) => StatusMessage = message;
}
