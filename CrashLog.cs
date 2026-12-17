namespace JellyfinEncoder;

/// <summary>
/// If something goes wrong the program writes the full details to crash.log (in %APPDATA%\JellyfinEncoder),
/// so a problem can be diagnosed instead of the window simply disappearing.
/// </summary>
public static class CrashLog
{
    public static string FilePath => Path.Combine(
        Environment.GetFolderPath(Environment.SpecialFolder.ApplicationData), "JellyfinEncoder", "crash.log");

    public static void Write(string where, Exception ex)
    {
        try
        {
            Directory.CreateDirectory(Path.GetDirectoryName(FilePath)!);
            File.AppendAllText(FilePath, $"[{DateTime.Now:yyyy-MM-dd HH:mm:ss}] {where}{Environment.NewLine}{ex}{Environment.NewLine}{Environment.NewLine}");
        }
        catch { /* logging must never cause a second failure */ }
    }

    /// <summary>Records exceptions that would otherwise end the program silently.</summary>
    public static void Install()
    {
        AppDomain.CurrentDomain.UnhandledException += (_, e) =>
            Write("Unhandled exception" + (e.IsTerminating ? " (the program is closing)" : ""),
                  e.ExceptionObject as Exception ?? new Exception(e.ExceptionObject?.ToString() ?? "unknown error"));
        TaskScheduler.UnobservedTaskException += (_, e) =>
        {
            Write("Unobserved background task exception", e.Exception);
            e.SetObserved();
        };
    }
}
