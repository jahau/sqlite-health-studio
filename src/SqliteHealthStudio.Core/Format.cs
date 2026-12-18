using System.Globalization;

namespace SqliteHealthStudio.Core;

/// <summary>Culture-invariant formatting shared by the UI, the CLI and the reports.</summary>
public static class Format
{
    public static string Bytes(long bytes)
    {
        string[] units = ["bytes", "KiB", "MiB", "GiB", "TiB"];
        if (bytes < 1024)
        {
            return bytes.ToString(CultureInfo.InvariantCulture) + " bytes";
        }

        double value = bytes;
        var unit = 0;
        while (value >= 1024 && unit < units.Length - 1)
        {
            value /= 1024;
            unit++;
        }

        return value.ToString(value < 10 ? "0.0" : "0", CultureInfo.InvariantCulture) + " " + units[unit];
    }

    public static string Number(long value) => value.ToString("N0", CultureInfo.InvariantCulture);

    public static string Percent(double ratio) => ratio.ToString("0.0%", CultureInfo.InvariantCulture);

    public static string Duration(long milliseconds) =>
        milliseconds < 1000
            ? milliseconds.ToString(CultureInfo.InvariantCulture) + " ms"
            : (milliseconds / 1000.0).ToString("0.0", CultureInfo.InvariantCulture) + " s";

    public static string Status(CheckStatus status) => status switch
    {
        CheckStatus.Ok => "OK",
        CheckStatus.Info => "Info",
        CheckStatus.Warning => "Warning",
        CheckStatus.Problem => "Problem",
        CheckStatus.Skipped => "Skipped",
        CheckStatus.NotSupported => "Not supported",
        CheckStatus.TimedOut => "Time limit reached",
        CheckStatus.Cancelled => "Cancelled",
        CheckStatus.Failed => "Failed",
        _ => status.ToString(),
    };

    public static string Status(OverallStatus status) => status switch
    {
        OverallStatus.Healthy => "Healthy",
        OverallStatus.Attention => "Healthy, with observations to review",
        OverallStatus.Problems => "Problems found",
        OverallStatus.Incomplete => "Incomplete",
        OverallStatus.Unreadable => "Could not be inspected",
        _ => status.ToString(),
    };

    public static string Status(Comparison.ComparisonStatus status) => status switch
    {
        Comparison.ComparisonStatus.Identical => "Identical",
        Comparison.ComparisonStatus.Different => "Differences found",
        Comparison.ComparisonStatus.Incomplete => "Incomplete",
        Comparison.ComparisonStatus.Unreadable => "Could not be compared",
        _ => status.ToString(),
    };
}
