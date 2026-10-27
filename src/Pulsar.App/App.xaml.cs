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

        string? import = null;
        string page = "import";

        for (int i = 0; i < e.Args.Length; i++)
        {
            if (e.Args[i] == "--import" && i + 1 < e.Args.Length) import = e.Args[++i];
            else if (e.Args[i] == "--page" && i + 1 < e.Args.Length) page = e.Args[++i];
        }

        if (import is not null)
        {
            viewModel.Import.LoadFolder(import);
        }

        if (page != "import")
        {
            viewModel.NavigateCommand.Execute(page);
        }
    }
}

