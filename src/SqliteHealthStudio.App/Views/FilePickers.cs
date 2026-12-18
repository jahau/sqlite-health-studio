using Avalonia.Platform.Storage;

namespace SqliteHealthStudio.App.Views;

/// <summary>The open and save dialogs shared by the application's windows.</summary>
internal static class FilePickers
{
    public static async Task<string?> PickDatabaseAsync(IStorageProvider storage)
    {
        var files = await storage.OpenFilePickerAsync(new FilePickerOpenOptions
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

    public static async Task<string?> PickSaveFileAsync(IStorageProvider storage, string suggestedName, string extension, string typeName)
    {
        var file = await storage.SaveFilePickerAsync(new FilePickerSaveOptions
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
