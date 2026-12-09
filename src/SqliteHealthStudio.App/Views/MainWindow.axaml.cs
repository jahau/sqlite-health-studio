using Avalonia.Controls;
using Avalonia.Platform.Storage;
using SqliteHealthStudio.App.ViewModels;

namespace SqliteHealthStudio.App.Views;

public partial class MainWindow : Window, IFileDialogService
{
    public MainWindow()
    {
        InitializeComponent();
        DataContextChanged += (_, _) =>
        {
            if (DataContext is MainWindowViewModel vm)
            {
                vm.Dialogs = this;
            }
        };
    }

    public async Task<string?> PickDatabaseAsync()
    {
        var files = await StorageProvider.OpenFilePickerAsync(new FilePickerOpenOptions
        {
            Title = "Open a SQLite database (read-only)",
            AllowMultiple = false,
            FileTypeFilter =
            [
                new FilePickerFileType("SQLite databases") { Patterns = ["*.sqlite", "*.sqlite3", "*.db", "*.db3", "*.s3db", "*.sl3"] },
                FilePickerFileTypes.All,
            ],
        });
        return files.Count > 0 ? files[0].TryGetLocalPath() : null;
    }

    public async Task<string?> PickSaveFileAsync(string suggestedName, string extension, string typeName)
    {
        var file = await StorageProvider.SaveFilePickerAsync(new FilePickerSaveOptions
        {
            Title = "Save " + typeName,
            SuggestedFileName = suggestedName,
            DefaultExtension = extension,
            ShowOverwritePrompt = true,
            FileTypeChoices = [new FilePickerFileType(typeName) { Patterns = ["*." + extension] }],
        });
        return file?.TryGetLocalPath();
    }
}
