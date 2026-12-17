using System.Runtime.InteropServices;

namespace EncodeOptimizer;

/// <summary>
/// Turns a user-entered FFmpeg command into an argument list. Uses the Windows command-line rules
/// (CommandLineToArgvW), so quoting works the same way it did in the original FFmpeg Command Runner.
/// </summary>
internal static class CommandLine
{
    public static List<string> BuildArguments(string command, string input, string output)
    {
        if (string.IsNullOrWhiteSpace(command))
            throw new InvalidOperationException("Enter your FFmpeg command or its arguments.");

        var hasInputPlaceholder = command.Contains("{input}", StringComparison.Ordinal);
        var hasOutputPlaceholder = command.Contains("{output}", StringComparison.Ordinal);
        command = command.Replace("{input}", input, StringComparison.Ordinal)
                         .Replace("{output}", output, StringComparison.Ordinal);

        var args = ParseWindowsCommandLine(command);
        if (args.Count > 0 &&
            (string.Equals(Path.GetFileName(args[0]), "ffmpeg", StringComparison.OrdinalIgnoreCase) ||
             string.Equals(Path.GetFileName(args[0]), "ffmpeg.exe", StringComparison.OrdinalIgnoreCase)))
            args.RemoveAt(0);

        var inputIndex = args.FindIndex(a => string.Equals(a, "-i", StringComparison.OrdinalIgnoreCase));
        if (inputIndex < 0 || inputIndex + 1 >= args.Count)
            throw new InvalidOperationException("The command must contain -i followed by an input filename.");

        if (!hasInputPlaceholder)
            args[inputIndex + 1] = input;
        if (!hasOutputPlaceholder)
        {
            if (args.Count <= inputIndex + 1)
                throw new InvalidOperationException("The command is missing its output filename.");
            args[^1] = output;
        }
        return args;
    }

    public static bool IsOnPath(string executable)
    {
        var paths = (Environment.GetEnvironmentVariable("PATH") ?? "")
            .Split(Path.PathSeparator, StringSplitOptions.RemoveEmptyEntries);
        return paths.Any(path => File.Exists(Path.Combine(path.Trim(), executable)));
    }

    private static List<string> ParseWindowsCommandLine(string commandLine)
    {
        var pointer = CommandLineToArgvW(commandLine, out var count);
        if (pointer == IntPtr.Zero)
            throw new InvalidOperationException("Could not parse the command line. Check the quotation marks.");

        try
        {
            var result = new List<string>(count);
            for (var i = 0; i < count; i++)
            {
                var item = Marshal.ReadIntPtr(pointer, i * IntPtr.Size);
                result.Add(Marshal.PtrToStringUni(item) ?? "");
            }
            return result;
        }
        finally
        {
            LocalFree(pointer);
        }
    }

    [DllImport("shell32.dll", SetLastError = true, CharSet = CharSet.Unicode)]
    private static extern IntPtr CommandLineToArgvW(string commandLine, out int argumentCount);

    [DllImport("kernel32.dll")]
    private static extern IntPtr LocalFree(IntPtr memory);
}
