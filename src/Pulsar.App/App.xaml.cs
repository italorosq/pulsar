using System.Windows;
using Pulsar.App.ViewModels;

namespace Pulsar.App;

public partial class App : Application
{
    protected override void OnStartup(StartupEventArgs e)
    {
        base.OnStartup(e);

        var viewModel = new MainViewModel();
        var window = new MainWindow(viewModel);
        MainWindow = window;
        window.Show();

        string? file = null;
        string page = "file";

        for (int i = 0; i < e.Args.Length; i++)
        {
            if (e.Args[i] == "--file" && i + 1 < e.Args.Length)
            {
                file = e.Args[++i];
                page = "probe";
            }
            else if (e.Args[i] == "--page" && i + 1 < e.Args.Length)
            {
                page = e.Args[++i];
            }
        }

        if (file is not null) viewModel.File.LoadPath(file);
        if (page != "file") viewModel.NavigateCommand.Execute(page);
    }
}
