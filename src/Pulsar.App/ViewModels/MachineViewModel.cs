using System.Collections.ObjectModel;
using System.IO.Ports;
using System.Windows;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using Pulsar.App.Services;
using Pulsar.Core.Jobs;

namespace Pulsar.App.ViewModels;

public partial class MachineViewModel : ObservableObject
{
    private readonly MachineService _service = new();
    private readonly Action<string> _status;
    private string? _gcode;

    public ObservableCollection<string> Ports { get; } = new();

    [ObservableProperty] private string? selectedPort;
    [ObservableProperty] private int baud = 115200;
    [ObservableProperty] private bool connected;
    [ObservableProperty] private string status = "Desconectado";
    [ObservableProperty] private string position = "X 0.000   Y 0.000   Z 0.000";
    [ObservableProperty] private double jogStep = 1;
    [ObservableProperty] private double jogFeed = 1000;
    [ObservableProperty] private double probeDepth = 3;
    [ObservableProperty] private double probeFeed = 50;
    [ObservableProperty] private string log = "";
    [ObservableProperty] private bool running;
    [ObservableProperty] private bool paused;
    [ObservableProperty] private string jobInfo = "Nenhum G-code gerado.";
    [ObservableProperty] private string probeState = "Probe: aberto";

    public MachineViewModel(Action<string> status)
    {
        _status = status;
        _service.Changed += OnChanged;
        _service.Message += AppendLog;
        RefreshPorts();

        var profile = SettingsViewModel.LoadOrDefault();
        JogFeed = 1000;
        ProbeDepth = Math.Min(5, Math.Max(1, profile.MaxDepthMm));
    }

    private void OnChanged()
    {
        var dispatcher = Application.Current?.Dispatcher;
        if (dispatcher is null) return;

        dispatcher.BeginInvoke(() =>
        {
            var machine = _service.Machine;
            Connected = machine?.Connected == true;

            if (machine is null || !machine.Connected)
            {
                Status = "Desconectado";
                return;
            }

            Status = machine.Status;
            var p = machine.WorkPosition;
            Position = $"X {p.X,9:0.000}    Y {p.Y,9:0.000}    Z {p.Z,9:0.000}";
            ProbeState = machine.PinStateProbe ? "Probe: fechado (encostado)" : "Probe: aberto";
        });
    }

    private void AppendLog(string message)
    {
        var dispatcher = Application.Current?.Dispatcher;
        if (dispatcher is null) return;

        dispatcher.BeginInvoke(() =>
        {
            Log = message + Environment.NewLine + Log;
            if (Log.Length > 8000) Log = Log[..8000];
        });
    }

    [RelayCommand]
    private void RefreshPorts()
    {
        Ports.Clear();
        foreach (var port in SerialPort.GetPortNames().OrderBy(p => p)) Ports.Add(port);
        SelectedPort ??= Ports.FirstOrDefault();
    }

    [RelayCommand]
    private void Connect()
    {
        if (string.IsNullOrWhiteSpace(SelectedPort))
        {
            _status("Escolha uma porta serial.");
            return;
        }

        try
        {
            _service.Connect(SelectedPort!, Baud);
            _status($"Conectado em {SelectedPort}.");
        }
        catch (Exception ex)
        {
            _status("Falha ao conectar: " + ex.Message);
        }
    }

    [RelayCommand]
    private void Disconnect()
    {
        _service.Disconnect();
        _status("Desconectado.");
    }

    [RelayCommand] private void Home() => _service.Send("$H");
    [RelayCommand] private void Unlock() => _service.Send("$X");
    [RelayCommand] private void ZeroAll() => _service.Send("G10 L20 P1 X0 Y0 Z0");
    [RelayCommand] private void ZeroXY() => _service.Send("G10 L20 P1 X0 Y0");
    [RelayCommand] private void ZeroZ() => _service.Send("G10 L20 P1 Z0");

    [RelayCommand] private void JogX(string direction) => Jog('X', direction);
    [RelayCommand] private void JogY(string direction) => Jog('Y', direction);
    [RelayCommand] private void JogZ(string direction) => Jog('Z', direction);

    private void Jog(char axis, string direction)
    {
        double sign = direction == "-" ? -1 : 1;
        _service.Jog(axis, sign * JogStep, JogFeed);
    }

    [RelayCommand]
    private async Task ProbeZ()
    {
        _status("Sondando Z...");
        bool touched = await _service.ProbeZAsync(ProbeDepth, ProbeFeed);
        _status(touched ? "Probe tocou a placa; Z zerado no contato." : "O probe não tocou a placa.");
    }

    public void SetJob(CamJob job)
    {
        _gcode = job.ToGCode();
        JobInfo = $"{job.Operations.Count} operações · {job.TotalLengthMm:0} mm de corte";
    }

    [RelayCommand]
    private void Run()
    {
        if (_gcode is null)
        {
            _status("Gere o CAM primeiro.");
            return;
        }

        if (_service.Run(_gcode))
        {
            Running = true;
            Paused = false;
            _status("Executando o G-code.");
        }
        else
        {
            _status("Não foi possível iniciar: verifique a conexão e o arquivo.");
        }
    }

    [RelayCommand]
    private void Pause()
    {
        _service.Pause();
        Paused = true;
    }

    [RelayCommand]
    private void Resume()
    {
        _service.Resume();
        Paused = false;
    }

    [RelayCommand]
    private void Stop()
    {
        _service.Stop();
        Running = false;
        Paused = false;
        _status("Job interrompido. A posição pode ter sido perdida; faça homing antes do próximo.");
    }
}
