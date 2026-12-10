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
