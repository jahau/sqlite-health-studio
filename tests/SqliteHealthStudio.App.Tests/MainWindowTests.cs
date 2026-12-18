using System.Security.Cryptography;
using Avalonia;
using Avalonia.Controls;
using Avalonia.Headless;
using Avalonia.Headless.XUnit;
using Avalonia.Media;
using Avalonia.Threading;
using Avalonia.VisualTree;
using SqliteHealthStudio.App.Tests;
using SqliteHealthStudio.App.ViewModels;
using SqliteHealthStudio.App.Views;
using SqliteHealthStudio.Core;
using SqliteHealthStudio.Core.Comparison;

[assembly: AvaloniaTestApplication(typeof(TestAppBuilder))]

namespace SqliteHealthStudio.App.Tests;

/// <summary>Builds the real application on Avalonia's headless platform with the Skia renderer.</summary>
public static class TestAppBuilder
{
    public static AppBuilder BuildAvaloniaApp() =>
        AppBuilder.Configure<App>()
            .UseSkia()
            .UseHeadless(new AvaloniaHeadlessPlatformOptions { UseHeadlessDrawing = false })
            .WithInterFont()
            .With(new FontManagerOptions { DefaultFamilyName = Program.DefaultFontFamily });
}

/// <summary>The real main window, driven through its view model on Avalonia's UI thread.</summary>
public class MainWindowTests
{
    private static string Demo { get; } = FindDemo();

    private static (MainWindow Window, MainWindowViewModel Vm) Open()
    {
        var vm = new MainWindowViewModel(new DatabaseInspector());
        var window = new MainWindow { DataContext = vm, Width = 1280, Height = 820 };
        window.Show();
        Pump();
        return (window, vm);
    }

    private static void Pump()
    {
        Dispatcher.UIThread.RunJobs();
        AvaloniaHeadlessPlatform.ForceRenderTimerTick();
        Dispatcher.UIThread.RunJobs();
    }

    private static T Find<T>(Window window, string name) where T : Control =>
        window.GetVisualDescendants().OfType<T>().FirstOrDefault(c => c.Name == name)
        ?? throw new InvalidOperationException($"control {name} not found");

    [AvaloniaFact]
    public void WelcomeIsShownBeforeOpening()
    {
        var (window, vm) = Open();
        Assert.True(vm.ShowWelcome);
        Assert.False(vm.HasReport);
        Assert.Contains("read-only", Find<TextBlock>(window, "StatusLine").Text, StringComparison.Ordinal);
        Assert.True(vm.OpenCommand.CanExecute(null));
        Assert.False(vm.ExportHtmlCommand.CanExecute(null));
        Assert.False(vm.CancelCommand.CanExecute(null));
        window.Close();
    }

    [AvaloniaFact]
    public async Task InspectingTheDemoShowsEverySection()
    {
        var before = Fingerprint(Demo);
        var (window, vm) = Open();
        await vm.InspectAsync(Demo);
        Pump();

        Assert.True(vm.HasReport);
        Assert.Equal("demo.sqlite", Find<TextBlock>(window, "FileTitle").Text);
        Assert.Equal("Problems found", Find<TextBlock>(window, "OverallStatus").Text);
        Assert.StartsWith("Done in", Find<TextBlock>(window, "StatusLine").Text, StringComparison.Ordinal);
        Assert.True(vm.ExportHtmlCommand.CanExecute(null));

        var report = vm.Report!;
        Assert.Contains(report.Tables, t => t.Name == "loans" && t.Rows == "6,003");
        Assert.Contains(report.Violations, v => v.Table == "loans" && v.ParentTable == "members" && v.Rows == "3");
        Assert.Contains(report.Observations, o => o.RuleId == IndexAnalyzer.DuplicateIndex);
        Assert.Equal(report.Report.Engine!.DbstatAvailable, report.HasBreakdown);

        var tabs = Find<TabControl>(window, "Tabs");
        for (var i = 0; i < tabs.ItemCount; i++)
        {
            vm.SelectedTabIndex = i;
            Pump();
            Assert.Equal(i, tabs.SelectedIndex);
        }

        vm.SelectedTabIndex = 2;
        Pump();
        Assert.Equal(report.Tables.Count, Find<ItemsControl>(window, "TablesList").ItemCount);
        vm.SelectedTabIndex = 5;
        Pump();
        Assert.Equal(report.Observations.Count, Find<ItemsControl>(window, "ObservationsList").ItemCount);

        window.Close();
        Assert.Equal(before, Fingerprint(Demo));
    }

    [AvaloniaFact]
    public async Task ExportsContainNoRowValuesAndNeverOverwriteTheDatabase()
    {
        var (window, vm) = Open();
        await vm.InspectAsync(Demo);
        var dir = Directory.CreateTempSubdirectory("shs-ui-");
        try
        {
            var html = await vm.ExportAsync("html", Path.Combine(dir.FullName, "r.html"));
            var json = await vm.ExportAsync("json", Path.Combine(dir.FullName, "r.json"));
            Assert.NotNull(html);
            Assert.NotNull(json);
            foreach (var file in new[] { html, json })
            {
                var text = await File.ReadAllTextAsync(file);
                Assert.DoesNotContain("Member 0001", text, StringComparison.Ordinal);
                Assert.DoesNotContain("example.invalid", text, StringComparison.Ordinal);
                Assert.DoesNotContain(Path.GetFullPath(Demo), text, StringComparison.Ordinal);
            }

            var before = Fingerprint(Demo);
            Assert.Null(await vm.ExportAsync("html", Demo));
            Assert.Contains("Refusing", vm.StatusText, StringComparison.Ordinal);
            Assert.Equal(before, Fingerprint(Demo));
        }
        finally
        {
            window.Close();
            dir.Delete(recursive: true);
        }
    }

    [AvaloniaFact]
    public async Task UnreadableFilesAreExplained()
    {
        var path = Path.Combine(Path.GetTempPath(), "shs-ui-" + Guid.NewGuid().ToString("N") + ".sqlite");
        await File.WriteAllTextAsync(path, "this is not a database, just text");
        try
        {
            var (window, vm) = Open();
            await vm.InspectAsync(path);
            Pump();
            Assert.Equal("Could not be inspected", Find<TextBlock>(window, "OverallStatus").Text);
            Assert.Contains(vm.Report!.Cards, c => c.Title == "Opening" && c.Detail.Contains("not a SQLite 3 database", StringComparison.Ordinal));
            window.Close();
        }
        finally
        {
            File.Delete(path);
        }
    }

    [AvaloniaFact]
    public void OptionsMapToInspectionOptions()
    {
        var vm = new MainWindowViewModel(new DatabaseInspector())
        {
            IntegrityModeIndex = 1,
            CountRows = false,
            SizeBreakdown = false,
            TimeLimitSeconds = 5,
            MaxErrors = 7,
        };
        var options = vm.BuildOptions();
        Assert.Equal(IntegrityCheckMode.Quick, options.IntegrityCheck);
        Assert.False(options.CountRows);
        Assert.False(options.SizeBreakdown);
        Assert.Equal(TimeSpan.FromSeconds(5), options.IntegrityTimeLimit);
        Assert.Equal(7, options.MaxIntegrityErrors);
        vm.TimeLimitSeconds = null;
        vm.MaxErrors = 0;
        options = vm.BuildOptions();
        options.Validate();
        Assert.Equal(1, options.MaxIntegrityErrors);
    }

    [AvaloniaFact]
    public async Task WindowRendersWithSkia()
    {
        var (window, vm) = Open();
        await vm.InspectAsync(Demo);
        Pump();
        using var frame = window.CaptureRenderedFrame();
        Assert.NotNull(frame);
        Assert.Equal(1280, frame.PixelSize.Width);
        Assert.Equal(820, frame.PixelSize.Height);
        window.Close();
    }

    [AvaloniaFact]
    public async Task CompareSchemasOpensAComparisonWindowWithTheCurrentDatabase()
    {
        var (window, vm) = Open();
        Assert.True(vm.CompareSchemasCommand.CanExecute(null));
        await vm.InspectAsync(Demo);
        vm.CompareSchemasCommand.Execute(null);
        Pump();

        var comparison = Assert.IsType<SchemaComparisonWindow>(Assert.Single(window.OwnedWindows));
        var cvm = Assert.IsType<SchemaComparisonViewModel>(comparison.DataContext);
        Assert.Equal(Path.GetFullPath(Demo), cvm.LeftPath);
        Assert.Null(cvm.RightPath);
        Assert.True(cvm.ShowIntro);
        Assert.False(cvm.CompareCommand.CanExecute(null));
        comparison.Close();
        window.Close();
    }

    [AvaloniaFact]
    public async Task ComparisonWindowShowsGroupedDifferencesAndExports()
    {
        var next = Path.Combine(Path.GetDirectoryName(Demo)!, "demo-next.sqlite");
        var before = (Fingerprint(Demo), Fingerprint(next));
        var vm = new SchemaComparisonViewModel(new SchemaComparer(), Demo) { RightPath = next };
        var window = new SchemaComparisonWindow { DataContext = vm, Width = 1280, Height = 820 };
        window.Show();
        Assert.True(vm.CompareCommand.CanExecute(null));

        await vm.CompareAsync();
        Pump();

        Assert.Equal("Differences found", Find<TextBlock>(window, "ComparisonStatus").Text);
        Assert.Equal("demo.sqlite", Find<TextBlock>(window, "LeftName").Text);
        Assert.Equal("demo-next.sqlite", Find<TextBlock>(window, "RightName").Text);
        Assert.StartsWith("Done in", Find<TextBlock>(window, "ComparisonStatusLine").Text, StringComparison.Ordinal);
        Assert.Equal(vm.Groups.Count, Find<ItemsControl>(window, "DifferenceGroups").ItemCount);
        Assert.Equal(["Tables", "Columns", "Indexes and UNIQUE constraints", "Foreign keys", "Views"],
            vm.Groups.Select(g => g.Title).ToList());
        var tables = vm.Groups[0].Rows;
        Assert.Contains(tables, r => r.Change == "Added" && r.Description.StartsWith("Table reservations", StringComparison.Ordinal) && r.HasAfter && !r.HasBefore);
        Assert.Contains(tables, r => r.Change == "Removed" && r.Description.StartsWith("Table import_staging", StringComparison.Ordinal));
        Assert.Contains(vm.Groups[1].Rows, r => r.Change == "Changed" && r.Description.Contains("NOT NULL changed from no to yes", StringComparison.Ordinal) && !r.HasBefore);

        var dir = Directory.CreateTempSubdirectory("shs-ui-");
        try
        {
            var json = await vm.ExportAsync("json", Path.Combine(dir.FullName, "c.json"));
            var text = await vm.ExportAsync("txt", Path.Combine(dir.FullName, "c.txt"));
            Assert.NotNull(json);
            Assert.NotNull(text);
            Assert.Contains("\"kind\": \"schema_comparison\"", await File.ReadAllTextAsync(json), StringComparison.Ordinal);
            foreach (var file in new[] { json, text })
            {
                var content = await File.ReadAllTextAsync(file);
                Assert.DoesNotContain("Member 0001", content, StringComparison.Ordinal);
                Assert.DoesNotContain(Path.GetFullPath(Demo), content, StringComparison.Ordinal);
            }

            Assert.Null(await vm.ExportAsync("json", next));
            Assert.Contains("Refusing", vm.StatusText, StringComparison.Ordinal);
        }
        finally
        {
            window.Close();
            dir.Delete(recursive: true);
        }

        vm.SwapCommand.Execute(null);
        Assert.Equal(Path.GetFullPath(next), vm.LeftPath);
        Assert.Equal(before, (Fingerprint(Demo), Fingerprint(next)));
    }

    [AvaloniaFact]
    public async Task ComparisonWindowExplainsUnreadableFiles()
    {
        var path = Path.Combine(Path.GetTempPath(), "shs-ui-" + Guid.NewGuid().ToString("N") + ".sqlite");
        await File.WriteAllTextAsync(path, "this is not a database, just text");
        try
        {
            var vm = new SchemaComparisonViewModel(new SchemaComparer(), Demo) { RightPath = path };
            var window = new SchemaComparisonWindow { DataContext = vm, Width = 1280, Height = 820 };
            window.Show();
            await vm.CompareAsync();
            Pump();
            Assert.Equal("Could not be compared", Find<TextBlock>(window, "ComparisonStatus").Text);
            Assert.Contains(vm.Databases, d => d.Side.StartsWith("Right", StringComparison.Ordinal) && d.Detail.Contains("not a SQLite 3 database", StringComparison.Ordinal));
            Assert.False(vm.HasDifferences);
            window.Close();
        }
        finally
        {
            File.Delete(path);
        }
    }

    private static string Fingerprint(string path)
    {
        using var stream = File.OpenRead(path);
        return Convert.ToHexString(SHA256.HashData(stream)) + "@" + File.GetLastWriteTimeUtc(path).Ticks;
    }

    private static string FindDemo()
    {
        var dir = new DirectoryInfo(AppContext.BaseDirectory);
        while (dir is not null && !File.Exists(Path.Combine(dir.FullName, "sqlite-health-studio.slnx")))
        {
            dir = dir.Parent;
        }

        return Path.Combine(dir?.FullName ?? throw new InvalidOperationException("repository root not found"), "examples", "demo.sqlite");
    }
}
