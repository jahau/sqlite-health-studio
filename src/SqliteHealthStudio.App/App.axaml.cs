using Avalonia;
using Avalonia.Controls.ApplicationLifetimes;
using Avalonia.Markup.Xaml;
using SqliteHealthStudio.App.ViewModels;
using SqliteHealthStudio.App.Views;
using SqliteHealthStudio.Core;

namespace SqliteHealthStudio.App;

public partial class App : Application
{
    public override void Initialize() => AvaloniaXamlLoader.Load(this);

    public override void OnFrameworkInitializationCompleted()
    {
        if (ApplicationLifetime is IClassicDesktopStyleApplicationLifetime desktop)
        {
            var viewModel = new MainWindowViewModel(new DatabaseInspector());
            desktop.MainWindow = new MainWindow { DataContext = viewModel };
            if (desktop.Args is [var path, ..] && !string.IsNullOrWhiteSpace(path))
            {
                _ = viewModel.InspectAsync(path);
            }
        }

        base.OnFrameworkInitializationCompleted();
    }
}
