using Avalonia.Controls;
using SqliteHealthStudio.App.ViewModels;

namespace SqliteHealthStudio.App.Views;

/// <summary>Compares the schemas of two databases. Its own window, so the inspection view stays as it is.</summary>
public partial class SchemaComparisonWindow : Window, IFileDialogService
{
    public SchemaComparisonWindow()
    {
        InitializeComponent();
        DataContextChanged += (_, _) =>
        {
            if (DataContext is SchemaComparisonViewModel vm)
            {
                vm.Dialogs = this;
            }
        };
    }

    public Task<string?> PickDatabaseAsync() => FilePickers.PickDatabaseAsync(StorageProvider);

    public Task<string?> PickSaveFileAsync(string suggestedName, string extension, string typeName) =>
        FilePickers.PickSaveFileAsync(StorageProvider, suggestedName, extension, typeName);
}
