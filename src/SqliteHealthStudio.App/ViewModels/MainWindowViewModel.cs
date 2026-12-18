using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using SqliteHealthStudio.Core;
using SqliteHealthStudio.Core.Comparison;
using SqliteHealthStudio.Reports;

namespace SqliteHealthStudio.App.ViewModels;

/// <summary>Opens files through the view so the view model stays testable without dialogs.</summary>
public interface IFileDialogService
{
    Task<string?> PickDatabaseAsync();

    Task<string?> PickSaveFileAsync(string suggestedName, string extension, string typeName);
}

/// <summary>Opens other windows through the view.</summary>
public interface IWindowService
{
    void ShowSchemaComparison(SchemaComparisonViewModel comparison);
}

public sealed class MainWindowViewModel : ObservableObject
{
    public const int TotalSteps = 8;

    private readonly DatabaseInspector _inspector;
    private CancellationTokenSource? _cancellation;
    private string? _databasePath;
    private bool _isBusy;
    private string _statusText = "Open a SQLite database to inspect it. It is opened read-only and never modified.";
    private int _progressValue;
    private ReportViewModel? _report;
    private int _integrityModeIndex;
    private bool _countRows = true;
    private bool _sizeBreakdown = true;
    private decimal? _timeLimitSeconds = 120;
    private decimal? _maxErrors = 100;
    private bool _includeFullPath;
    private int _selectedTabIndex;

    public MainWindowViewModel(DatabaseInspector inspector)
    {
        _inspector = inspector;
        OpenCommand = new AsyncRelayCommand(OpenAsync, () => !IsBusy);
        InspectAgainCommand = new AsyncRelayCommand(() => InspectAsync(DatabasePath!), () => !IsBusy && DatabasePath is not null);
        CancelCommand = new RelayCommand(Cancel, () => IsBusy);
        ExportHtmlCommand = new AsyncRelayCommand(() => ExportAsync("html"), () => !IsBusy && Report is not null);
        ExportJsonCommand = new AsyncRelayCommand(() => ExportAsync("json"), () => !IsBusy && Report is not null);
        CompareSchemasCommand = new RelayCommand(() => Windows?.ShowSchemaComparison(CreateSchemaComparison()));
    }

    public IFileDialogService? Dialogs { get; set; }

    public IWindowService? Windows { get; set; }

    /// <summary>Opens the schema comparison window, with the current database (if any) as the left side.</summary>
    public RelayCommand CompareSchemasCommand { get; }

    public SchemaComparisonViewModel CreateSchemaComparison() => new(new SchemaComparer(), DatabasePath);

    public AsyncRelayCommand OpenCommand { get; }
    public AsyncRelayCommand InspectAgainCommand { get; }
    public RelayCommand CancelCommand { get; }
    public AsyncRelayCommand ExportHtmlCommand { get; }
    public AsyncRelayCommand ExportJsonCommand { get; }

    public IReadOnlyList<string> IntegrityModes { get; } =
        ["Full integrity_check", "Quick quick_check", "No integrity check"];

    public string? DatabasePath
    {
        get => _databasePath;
        private set
        {
            if (SetProperty(ref _databasePath, value))
            {
                RefreshCommands();
            }
        }
    }

    public bool IsBusy
    {
        get => _isBusy;
        private set
        {
            if (SetProperty(ref _isBusy, value))
            {
                RefreshCommands();
            }
        }
    }

    public string StatusText
    {
        get => _statusText;
        private set => SetProperty(ref _statusText, value);
    }

    public int ProgressValue
    {
        get => _progressValue;
        private set => SetProperty(ref _progressValue, value);
    }

    public ReportViewModel? Report
    {
        get => _report;
        private set
        {
            if (SetProperty(ref _report, value))
            {
                OnPropertyChanged(nameof(HasReport));
                OnPropertyChanged(nameof(ShowWelcome));
                RefreshCommands();
            }
        }
    }

    public bool HasReport => Report is not null;

    public bool ShowWelcome => Report is null;

    public int IntegrityModeIndex
    {
        get => _integrityModeIndex;
        set => SetProperty(ref _integrityModeIndex, Math.Clamp(value, 0, 2));
    }

    public bool CountRows
    {
        get => _countRows;
        set => SetProperty(ref _countRows, value);
    }

    public bool SizeBreakdown
    {
        get => _sizeBreakdown;
        set => SetProperty(ref _sizeBreakdown, value);
    }

    public decimal? TimeLimitSeconds
    {
        get => _timeLimitSeconds;
        set => SetProperty(ref _timeLimitSeconds, value);
    }

    public decimal? MaxErrors
    {
        get => _maxErrors;
        set => SetProperty(ref _maxErrors, value);
    }

    public bool IncludeFullPath
    {
        get => _includeFullPath;
        set => SetProperty(ref _includeFullPath, value);
    }

    public int SelectedTabIndex
    {
        get => _selectedTabIndex;
        set => SetProperty(ref _selectedTabIndex, value);
    }

    public InspectionOptions BuildOptions()
    {
        var limit = TimeSpan.FromSeconds((double)Math.Clamp(TimeLimitSeconds ?? 120, 1, 3600));
        return new InspectionOptions
        {
            IntegrityCheck = IntegrityModeIndex switch
            {
                1 => IntegrityCheckMode.Quick,
                2 => IntegrityCheckMode.Skip,
                _ => IntegrityCheckMode.Full,
            },
            MaxIntegrityErrors = (int)Math.Clamp(MaxErrors ?? 100, 1, 10_000),
            IntegrityTimeLimit = limit,
            CountRows = CountRows,
            RowCountTimeLimit = limit,
            ForeignKeyTimeLimit = limit,
            SizeBreakdown = SizeBreakdown,
            SizeBreakdownTimeLimit = limit,
        };
    }

    /// <summary>Inspects <paramref name="path"/> on a background thread and shows the result.</summary>
    public async Task InspectAsync(string path)
    {
        if (IsBusy)
        {
            return;
        }

        DatabasePath = Path.GetFullPath(path);
        IsBusy = true;
        ProgressValue = 0;
        StatusText = $"Inspecting {Path.GetFileName(DatabasePath)} (read-only)…";
        using var cancellation = new CancellationTokenSource();
        _cancellation = cancellation;
        var progress = new Progress<InspectionProgress>(p =>
        {
            if (!IsBusy)
            {
                return; // A late progress callback must not overwrite the final status.
            }

            ProgressValue = p.Step;
            StatusText = $"Step {p.Step} of {p.TotalSteps}: {p.Message}…";
        });
        try
        {
            var report = await _inspector.InspectAsync(DatabasePath, BuildOptions(), progress, cancellation.Token);
            Report = new ReportViewModel(report);
            SelectedTabIndex = 0;
            ProgressValue = TotalSteps;
            StatusText = report.Cancelled
                ? "Cancelled. The results shown are partial."
                : $"Done in {Format.Duration(report.ElapsedMs)}. {Format.Status(report.Status)}.";
        }
        catch (Exception ex) when (ex is ArgumentException or IOException or UnauthorizedAccessException or InvalidOperationException)
        {
            StatusText = "Could not inspect the file: " + ex.Message;
        }
        finally
        {
            _cancellation = null;
            IsBusy = false;
        }
    }

    private async Task OpenAsync()
    {
        if (Dialogs is null)
        {
            return;
        }

        var path = await Dialogs.PickDatabaseAsync();
        if (path is not null)
        {
            await InspectAsync(path);
        }
    }

    private void Cancel()
    {
        _cancellation?.Cancel();
        StatusText = "Cancelling…";
    }

    /// <summary>Writes a report file. Returns the path written, or null if nothing was written.</summary>
    public async Task<string?> ExportAsync(string format, string? targetPath = null)
    {
        if (Report is null || DatabasePath is null)
        {
            return null;
        }

        var baseName = Path.GetFileNameWithoutExtension(Report.FileName) + "-health";
        targetPath ??= Dialogs is null
            ? null
            : await Dialogs.PickSaveFileAsync(baseName + "." + format, format, format == "html" ? "HTML report" : "JSON report");
        if (targetPath is null)
        {
            return null;
        }

        var options = new ReportOptions { IncludeFullPath = IncludeFullPath };
        var content = format == "html"
            ? HtmlReportWriter.Render(Report.Report, options)
            : JsonReportWriter.Render(Report.Report, options);
        try
        {
            ReportFiles.Write(targetPath, content, DatabasePath);
            StatusText = $"Saved {format.ToUpperInvariant()} report to {Path.GetFileName(targetPath)}. It contains no row values" +
                         (IncludeFullPath ? "." : " and no full path.");
            return targetPath;
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or InvalidOperationException)
        {
            StatusText = "Could not save the report: " + ex.Message;
            return null;
        }
    }

    private void RefreshCommands()
    {
        OpenCommand.NotifyCanExecuteChanged();
        InspectAgainCommand.NotifyCanExecuteChanged();
        CancelCommand.NotifyCanExecuteChanged();
        ExportHtmlCommand.NotifyCanExecuteChanged();
        ExportJsonCommand.NotifyCanExecuteChanged();
    }
}
