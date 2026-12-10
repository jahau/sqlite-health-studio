using Avalonia;
using Avalonia.Media;

namespace SqliteHealthStudio.App;

internal static class Program
{
    /// <summary>The bundled Inter font, used everywhere so the UI looks the same on every OS.</summary>
    public const string DefaultFontFamily = "fonts:Inter#Inter";

    [STAThread]
    public static int Main(string[] args) => BuildAvaloniaApp().StartWithClassicDesktopLifetime(args);

    public static AppBuilder BuildAvaloniaApp() =>
        AppBuilder.Configure<App>()
            .UsePlatformDetect()
            .WithInterFont()
            .With(new FontManagerOptions { DefaultFamilyName = DefaultFontFamily })
            .LogToTrace();
}
