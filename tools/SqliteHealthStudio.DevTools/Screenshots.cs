using Avalonia;
using Avalonia.Controls;
using Avalonia.Headless;
using Avalonia.Media;
using Avalonia.Threading;
using SqliteHealthStudio.App.ViewModels;
using SqliteHealthStudio.App.Views;
using SqliteHealthStudio.Core;
using SqliteHealthStudio.Core.Comparison;

namespace SqliteHealthStudio.DevTools;

/// <summary>
/// Renders the actual application window with Avalonia's headless platform and the Skia renderer, inspects a real
/// database through the real view model, and saves each tab as a PNG. Nothing is drawn or edited by hand.
/// </summary>
public static class Screenshots
{
    private static readonly (int Tab, string Name)[] Tabs =
    [
        (0, "summary"), (1, "integrity"), (2, "tables"), (3, "foreign-keys"), (4, "storage"), (5, "observations"),
    ];

    public static AppBuilder BuildAvaloniaApp() =>
        AppBuilder.Configure<App.App>()
            .UseSkia()
            .UseHeadless(new AvaloniaHeadlessPlatformOptions { UseHeadlessDrawing = false })
            .WithInterFont()
            .With(new FontManagerOptions { DefaultFamilyName = "fonts:Inter#Inter" });

    public static async Task<IReadOnlyList<string>> CaptureAsync(string database, string outputDirectory)
    {
        Directory.CreateDirectory(outputDirectory);
        // Not disposed: HeadlessUnitTestSession.Dispose blocks in Avalonia 12.2 outside a test runner. The tool exits right after.
        var session = HeadlessUnitTestSession.StartNew(typeof(Screenshots));
        return await session.Dispatch<IReadOnlyList<string>>(async () =>
        {
            var written = new List<string>();
            var vm = new MainWindowViewModel(new DatabaseInspector());
            var window = new MainWindow { DataContext = vm, Width = 1280, Height = 820 };
            window.Show();
            written.Add(Save(window, Path.Combine(outputDirectory, "welcome.png")));

            await vm.InspectAsync(database);
            foreach (var (tab, name) in Tabs)
            {
                vm.SelectedTabIndex = tab;
                written.Add(Save(window, Path.Combine(outputDirectory, name + ".png")));
            }

            window.Close();
            return (IReadOnlyList<string>)written;
        }, CancellationToken.None);
    }

    /// <summary>Renders the schema comparison window after comparing two real databases through its real view model.</summary>
    public static async Task<string> CaptureComparisonAsync(string left, string right, string outputFile)
    {
        Directory.CreateDirectory(Path.GetDirectoryName(Path.GetFullPath(outputFile))!);
        var session = HeadlessUnitTestSession.StartNew(typeof(Screenshots));
        return await session.Dispatch(async () =>
        {
            var vm = new SchemaComparisonViewModel(new SchemaComparer(), left) { RightPath = right };
            var window = new SchemaComparisonWindow { DataContext = vm, Width = 1280, Height = 820 };
            window.Show();
            await vm.CompareAsync();
            var written = Save(window, outputFile);
            window.Close();
            return written;
        }, CancellationToken.None);
    }

    private static string Save(Window window, string path)
    {
        for (var i = 0; i < 3; i++)
        {
            Dispatcher.UIThread.RunJobs();
            AvaloniaHeadlessPlatform.ForceRenderTimerTick();
        }

        using var frame = window.CaptureRenderedFrame() ?? throw new InvalidOperationException("No frame was rendered.");
#pragma warning disable CS0618 // The PNG defaults of the older overload are what we want.
        frame.Save(path);
#pragma warning restore CS0618
        return path;
    }
}
