using System.Globalization;
using Avalonia.Data.Converters;
using Avalonia.Media;
using SqliteHealthStudio.App.ViewModels;

namespace SqliteHealthStudio.App.Views;

/// <summary>Maps a <see cref="Tone"/> to a text colour, or to a light background tint with the parameter "bg".</summary>
public sealed class ToneBrushConverter : IValueConverter
{
    public static ToneBrushConverter Instance { get; } = new();

    private static readonly IBrush OkFg = new SolidColorBrush(Color.Parse("#1A7F37"));
    private static readonly IBrush InfoFg = new SolidColorBrush(Color.Parse("#0969DA"));
    private static readonly IBrush WarnFg = new SolidColorBrush(Color.Parse("#9A6700"));
    private static readonly IBrush BadFg = new SolidColorBrush(Color.Parse("#CF222E"));
    private static readonly IBrush NeutralFg = new SolidColorBrush(Color.Parse("#1F2328"));
    private static readonly IBrush OkBg = new SolidColorBrush(Color.Parse("#DAFBE1"));
    private static readonly IBrush InfoBg = new SolidColorBrush(Color.Parse("#DDF4FF"));
    private static readonly IBrush WarnBg = new SolidColorBrush(Color.Parse("#FFF8C5"));
    private static readonly IBrush BadBg = new SolidColorBrush(Color.Parse("#FFEBE9"));
    private static readonly IBrush NeutralBg = new SolidColorBrush(Color.Parse("#F6F8FA"));

    public object Convert(object? value, Type targetType, object? parameter, CultureInfo culture)
    {
        var background = parameter is "bg";
        return (value as string) switch
        {
            Tone.Ok => background ? OkBg : OkFg,
            Tone.Info => background ? InfoBg : InfoFg,
            Tone.Warn => background ? WarnBg : WarnFg,
            Tone.Bad => background ? BadBg : BadFg,
            _ => background ? NeutralBg : NeutralFg,
        };
    }

    public object ConvertBack(object? value, Type targetType, object? parameter, CultureInfo culture) =>
        throw new NotSupportedException();
}
