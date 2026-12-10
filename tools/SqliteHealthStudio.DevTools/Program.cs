using SqliteHealthStudio.DevTools;

switch (args)
{
    case ["demo-db", var path]:
        DemoDatabase.Build(path);
        Console.WriteLine($"Wrote {path} ({new FileInfo(path).Length} bytes)");
        return 0;
    case ["screenshots", var database, var outputDirectory]:
        foreach (var file in await Screenshots.CaptureAsync(database, outputDirectory))
        {
            Console.WriteLine("Wrote " + file);
        }

        // The headless UI thread is a foreground thread; end the process explicitly.
        Environment.Exit(0);

        return 0;
    default:
        Console.Error.WriteLine("""
            Usage:
              SqliteHealthStudio.DevTools demo-db PATH                  build the synthetic demo database
              SqliteHealthStudio.DevTools screenshots DATABASE OUTDIR   render the real UI headlessly to PNG files
            """);
        return 2;
}
