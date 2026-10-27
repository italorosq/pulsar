using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;

namespace Pulsar.App.ViewModels;

public partial class MainViewModel : ObservableObject
{
    public FileViewModel File { get; }
    public ProbeViewModel Probe { get; }
    public MachineViewModel Machine { get; }
    public SettingsViewModel Settings { get; }

    public event Action<string>? PageRequested;

    [ObservableProperty] private string pageTitle = "Abrir G-code";
    [ObservableProperty] private string pageSubtitle = "Carregue o .nc gerado pelo FlatCAM.";
    [ObservableProperty] private string statusMessage = "Pronto.";

    public MainViewModel()
    {
        File = new FileViewModel();
        Probe = new ProbeViewModel();
        Machine = new MachineViewModel(SetStatus);
        Settings = new SettingsViewModel();

        File.FileChanged += (_, file) =>
        {
            Probe.SetFile(file);
            Machine.SetFile(file);
            SetStatus($"G-code carregado: {file.FileName}");
        };

        Probe.Applied += (_, levelled) =>
        {
            Machine.SetFile(levelled, heightMapApplied: true);
            SetStatus("Height map aplicado; o G-code nivelado está pronto para executar.");
        };
    }

    [RelayCommand]
    private void Navigate(string page)
    {
        (PageTitle, PageSubtitle) = page switch
        {
            "probe" => ("Probe / Height map", "Sonda a superfície e aplica o mapa ao G-code."),
            "machine" => ("Máquina", "Conexão, jog, zero, probe e execução."),
            "settings" => ("Configurações", "Área de trabalho e parâmetros da máquina."),
            _ => ("Abrir G-code", "Carregue o .nc gerado pelo FlatCAM."),
        };

        PageRequested?.Invoke(page);
    }

    private void SetStatus(string message) => StatusMessage = message;
}
