using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using SqliteHealthStudio.Core;
using SqliteHealthStudio.Core.Comparison;
using SqliteHealthStudio.Reports;

namespace SqliteHealthStudio.App.ViewModels;

/// <summary>One added, removed or changed element. <see cref="Before"/> and <see cref="After"/> are set when the sentence does not already contain them.</summary>
public sealed record DifferenceRow(string Change, string Tone, string Description, string? Before, string? After)
{
    public bool HasBefore => Before is not null;
    public bool HasAfter => After is not null;
}

public sealed record DifferenceGroup(string Title, IReadOnlyList<DifferenceRow> Rows)
{
    public string Header => $"{Title} ({Rows.Count})";
}

public sealed record ComparedDatabaseCard(string Side, string FileName, string Status, string Tone, string Detail);

/// <summary>Picks two databases, compares their schemas read-only on a background thread, and exports the result.</summary>
public sealed class SchemaComparisonViewModel : ObservableObject
{
    private readonly SchemaComparer _comparer;
    private CancellationTokenSource? _cancellation;
    private string? _leftPath;
    private string? _rightPath;
    private bool _isBusy;
    private bool _includeFullPath;
    private string _statusText = "Choose two databases. Both are opened read-only; only their schemas are read.";
    private SchemaComparison? _result;

    public SchemaComparisonViewModel(SchemaComparer comparer, string? leftPath = null)
    {
        _comparer = comparer;
        _leftPath = leftPath is null ? null : Path.GetFullPath(leftPath);
        ChooseLeftCommand = new AsyncRelayCommand(() => ChooseAsync(left: true), () => !IsBusy);
        ChooseRightCommand = new AsyncRelayCommand(() => ChooseAsync(left: false), () => !IsBusy);
        SwapCommand = new RelayCommand(Swap, () => !IsBusy && (LeftPath is not null || RightPath is not null));
        CompareCommand = new AsyncRelayCommand(CompareAsync, () => !IsBusy && LeftPath is not null && RightPath is not null);
        CancelCommand = new RelayCommand(Cancel, () => IsBusy);
        ExportJsonCommand = new AsyncRelayCommand(() => ExportAsync("json"), () => !IsBusy && Result is not null);
        ExportTextCommand = new AsyncRelayCommand(() => ExportAsync("txt"), () => !IsBusy && Result is not null);
    }

    public IFileDialogService? Dialogs { get; set; }

    public AsyncRelayCommand ChooseLeftCommand { get; }
    public AsyncRelayCommand ChooseRightCommand { get; }
    public RelayCommand SwapCommand { get; }
    public AsyncRelayCommand CompareCommand { get; }
    public RelayCommand CancelCommand { get; }
    public AsyncRelayCommand ExportJsonCommand { get; }
    public AsyncRelayCommand ExportTextCommand { get; }

    public string? LeftPath
    {
        get => _leftPath;
        set
        {
            if (SetProperty(ref _leftPath, value is null ? null : Path.GetFullPath(value)))
            {
                OnPropertyChanged(nameof(LeftName));
                RefreshCommands();
            }
        }
    }

    public string? RightPath
    {
        get => _rightPath;
        set
        {
            if (SetProperty(ref _rightPath, value is null ? null : Path.GetFullPath(value)))
            {
                OnPropertyChanged(nameof(RightName));
                RefreshCommands();
            }
        }
    }

    public string LeftName => LeftPath is null ? "No database chosen" : Path.GetFileName(LeftPath);

    public string RightName => RightPath is null ? "No database chosen" : Path.GetFileName(RightPath);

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

    public bool IncludeFullPath
    {
        get => _includeFullPath;
        set => SetProperty(ref _includeFullPath, value);
    }

    public SchemaComparison? Result
    {
        get => _result;
        private set
        {
            if (SetProperty(ref _result, value))
            {
                Databases = value is null ? [] : [Card("Left (before)", value.Left), Card("Right (after)", value.Right)];
                Groups = value is null ? [] : BuildGroups(value);
                Notices = value is null ? [] : BuildNotices(value);
                OnPropertyChanged(nameof(HasResult));
                OnPropertyChanged(nameof(ShowIntro));
                OnPropertyChanged(nameof(ResultStatus));
                OnPropertyChanged(nameof(ResultTone));
                OnPropertyChanged(nameof(Summary));
                OnPropertyChanged(nameof(Databases));
                OnPropertyChanged(nameof(Groups));
                OnPropertyChanged(nameof(Notices));
                OnPropertyChanged(nameof(HasDifferences));
                RefreshCommands();
            }
        }
    }

    public bool HasResult => Result is not null;

    public bool ShowIntro => Result is null;

    public string ResultStatus => Result is null ? "" : Format.Status(Result.Status);

    public string ResultTone => Result is null ? Tone.Neutral : Tone.Of(Result.Status);

    public string Summary => Result?.Summary ?? "";

    public IReadOnlyList<ComparedDatabaseCard> Databases { get; private set; } = [];

    public IReadOnlyList<DifferenceGroup> Groups { get; private set; } = [];

    public bool HasDifferences => Groups.Count > 0;

    public IReadOnlyList<NoticeRow> Notices { get; private set; } = [];

    /// <summary>Compares the chosen databases on a background thread and shows the result.</summary>
    public async Task CompareAsync()
    {
        if (IsBusy || LeftPath is null || RightPath is null)
        {
            return;
        }

        IsBusy = true;
        StatusText = $"Comparing {LeftName} with {RightName} (read-only)…";
        using var cancellation = new CancellationTokenSource();
        _cancellation = cancellation;
        try
        {
            var result = await _comparer.CompareAsync(LeftPath, RightPath, cancellationToken: cancellation.Token);
            Result = result;
            StatusText = result.Cancelled
                ? "Cancelled. No differences are shown."
                : $"Done in {Format.Duration(result.ElapsedMs)}. {Format.Status(result.Status)}.";
        }
        catch (Exception ex) when (ex is ArgumentException or IOException or UnauthorizedAccessException or InvalidOperationException)
        {
            StatusText = "Could not compare: " + ex.Message;
        }
        finally
        {
            _cancellation = null;
            IsBusy = false;
        }
    }

    /// <summary>Writes the comparison as JSON (<c>json</c>) or text (<c>txt</c>). Returns the path written, or null.</summary>
    public async Task<string?> ExportAsync(string format, string? targetPath = null)
    {
        if (Result is not { } result || LeftPath is null || RightPath is null)
        {
            return null;
        }

        var baseName = $"{Path.GetFileNameWithoutExtension(result.Left.FileName)}-vs-{Path.GetFileNameWithoutExtension(result.Right.FileName)}-schema";
        targetPath ??= Dialogs is null
            ? null
            : await Dialogs.PickSaveFileAsync(baseName + "." + format, format, format == "json" ? "JSON comparison" : "Text comparison");
        if (targetPath is null)
        {
            return null;
        }

        var options = new ReportOptions { IncludeFullPath = IncludeFullPath };
        var content = format == "json"
            ? SchemaComparisonJsonWriter.Render(result, options)
            : SchemaComparisonTextWriter.Render(result, options);
        try
        {
            ReportFiles.Write(targetPath, content, [LeftPath, RightPath]);
            StatusText = $"Saved the comparison to {Path.GetFileName(targetPath)}. It contains schema names and SQL text, no row values" +
                         (IncludeFullPath ? "." : " and no full paths.");
            return targetPath;
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or InvalidOperationException)
        {
            StatusText = "Could not save the comparison: " + ex.Message;
            return null;
        }
    }

    private async Task ChooseAsync(bool left)
    {
        if (Dialogs is null)
        {
            return;
        }

        var path = await Dialogs.PickDatabaseAsync();
        if (path is null)
        {
            return;
        }

        if (left)
        {
            LeftPath = path;
        }
        else
        {
            RightPath = path;
        }
    }

    private void Swap() => (LeftPath, RightPath) = (RightPath, LeftPath);

    private void Cancel()
    {
        _cancellation?.Cancel();
        StatusText = "Cancelling…";
    }

    private static ComparedDatabaseCard Card(string side, ComparedDatabase db) => new(
        side,
        db.FileName,
        Format.Status(db.Status),
        Tone.Of(db.Status),
        db.Status == CheckStatus.Ok
            ? $"{Format.Bytes(db.SizeBytes)} · {Plural(db.TableCount, "table")} · {Plural(db.IndexCount, "index", "indexes")} · " +
              $"{Plural(db.ViewCount, "view")} · {Plural(db.TriggerCount, "trigger")}" + (db.JournalMode is { } mode ? $" · journal mode {mode}" : "")
            : db.Message);

    private static string Plural(int n, string singular, string? plural = null) =>
        n.ToString(System.Globalization.CultureInfo.InvariantCulture) + " " + (n == 1 ? singular : plural ?? singular + "s");

    private static List<DifferenceGroup> BuildGroups(SchemaComparison result) =>
        result.Differences
            .GroupBy(d => d.ObjectType)
            .Select(g => new DifferenceGroup(SchemaComparisonTextWriter.SectionTitle(g.Key), g.Select(Row).ToList()))
            .ToList();

    private static DifferenceRow Row(SchemaDifference d)
    {
        var showValues = d.Change != SchemaChange.Changed || d.Property == SchemaProperties.Definition;
        return new DifferenceRow(
            d.Change switch
            {
                SchemaChange.Added => "Added",
                SchemaChange.Removed => "Removed",
                _ => "Changed",
            },
            d.Change switch
            {
                SchemaChange.Added => Tone.Ok,
                SchemaChange.Removed => Tone.Bad,
                _ => Tone.Warn,
            },
            d.Description,
            showValues ? d.Left : null,
            showValues ? d.Right : null);
    }

    private static List<NoticeRow> BuildNotices(SchemaComparison result) =>
        result.Notices.Select(n => (Side: "", Notice: n))
            .Concat(result.Left.Notices.Select(n => (Side: "Left: ", Notice: n)))
            .Concat(result.Right.Notices.Select(n => (Side: "Right: ", Notice: n)))
            .Select(x => new NoticeRow(x.Side + x.Notice.Title, x.Notice.Text, x.Notice.Severity == NoticeSeverity.Warning ? "Warning" : "Note",
                x.Notice.Severity == NoticeSeverity.Warning ? Tone.Warn : Tone.Info))
            .ToList();

    private void RefreshCommands()
    {
        ChooseLeftCommand.NotifyCanExecuteChanged();
        ChooseRightCommand.NotifyCanExecuteChanged();
        SwapCommand.NotifyCanExecuteChanged();
        CompareCommand.NotifyCanExecuteChanged();
        CancelCommand.NotifyCanExecuteChanged();
        ExportJsonCommand.NotifyCanExecuteChanged();
        ExportTextCommand.NotifyCanExecuteChanged();
    }
}
