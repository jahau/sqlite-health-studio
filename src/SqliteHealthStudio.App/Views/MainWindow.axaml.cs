using Avalonia.Controls;
using SqliteHealthStudio.App.ViewModels;

namespace SqliteHealthStudio.App.Views;

public partial class MainWindow : Window, IFileDialogService, IWindowService
{
    public MainWindow()
    {
        InitializeComponent();
        DataContextChanged += (_, _) =>
        {
            if (DataContext is MainWindowViewModel vm)
            {
                vm.Dialogs = this;
                vm.Windows = this;
            }
        };
    }

    public Task<string?> PickDatabaseAsync() => FilePickers.PickDatabaseAsync(StorageProvider);

    public Task<string?> PickSaveFileAsync(string suggestedName, string extension, string typeName) =>
        FilePickers.PickSaveFileAsync(StorageProvider, suggestedName, extension, typeName);

    public void ShowSchemaComparison(SchemaComparisonViewModel comparison) =>
        new SchemaComparisonWindow { DataContext = comparison }.Show(this);
}
