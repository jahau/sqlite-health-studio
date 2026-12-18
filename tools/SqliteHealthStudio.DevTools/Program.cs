using SqliteHealthStudio.DevTools;

switch (args)
{
    case ["demo-db", var path]:
        DemoDatabase.Build(path);
        Console.WriteLine($"Wrote {path} ({new FileInfo(path).Length} bytes)");
        return 0;
    case ["demo-db-next", var path]:
        DemoDatabase.BuildNext(path);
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
    case ["comparison-screenshot", var left, var right, var outputFile]:
        Console.WriteLine("Wrote " + await Screenshots.CaptureComparisonAsync(left, right, outputFile));
        Environment.Exit(0);

        return 0;
    default:
        Console.Error.WriteLine("""
            Usage:
              SqliteHealthStudio.DevTools demo-db PATH                  build the synthetic demo database
              SqliteHealthStudio.DevTools demo-db-next PATH             build its schema-only "next version" for schema comparison
              SqliteHealthStudio.DevTools screenshots DATABASE OUTDIR   render the real UI headlessly to PNG files
              SqliteHealthStudio.DevTools comparison-screenshot LEFT RIGHT FILE
                                                                        render the schema comparison window to a PNG file
            """);
        return 2;
}
