using System.Globalization;
using System.Runtime.InteropServices;

namespace JellyfinEncoder;

internal static class Program
{
    [DllImport("kernel32.dll")]
    private static extern bool AttachConsole(int processId);

    [STAThread]
    private static int Main(string[] args)
    {
        if (args.Length == 0)
        {
            CrashLog.Install();
            return new App().Run();
        }
        // Built as a Windows app (no console), so attach to the terminal that started us for command-line use.
        if (OperatingSystem.IsWindows()) AttachConsole(-1);
        return Cli.Run(args);
    }

}

internal static class Cli
{
    private const string Usage = @"Jellyfin Encoder - x265 and AV1 ffmpeg commands with a 1-10 quality score

Usage:
  JellyfinEncoder                       open the GUI
  JellyfinEncoder <files/folders...> [options]

Options:
  --size <GB>          target size per movie (default 1.6)
  --gib                treat --size as GiB (1024^3 bytes, what Windows Explorer shows)
  --min-score <1-10>   quality floor for the ""Best size"" option (default 7)
  --codecs <list>      x265, av1 or x265,av1 (default both)
  --samples <n>        number of test samples (default 3)
  --sample-seconds <n> length of each sample (default 6)
  --audio-tracks <n>   audio tracks you plan to keep (default 1)
  --film-grain <1-50>  AV1 only: use film grain synthesis in the analysis (default: OFF)
  --film-grain-denoise with --film-grain: let SVT-AV1 denoise before adding grain (default: no denoise)
  --downscale          allow reducing the width (never upscaling) to fit the size without a soft image (default: OFF)
  --min-width <px>     with --downscale: smallest width allowed (default 1280, about 720p; 1920 is about 1080p)
  --av1-texture <off|moderate|strong>  AV1: keep real grain/texture by encoding it (AC bias); default off
  --handbrake          also list HandBrake commands in the text file (default: ffmpeg only)
  --quick              faster presets and fewer samples (rougher answers)
  -h, --help           show this help

Needs ffmpeg 5.1+ and ffprobe on PATH (libx265 and libsvtav1; libvmaf recommended).
Output: one <movie>.encode-options.txt next to each video (ffmpeg commands first).";

    public static int Run(string[] args)
    {
        var s = new Settings();
        var inputs = new List<string>();
        try
        {
            for (int i = 0; i < args.Length; i++)
            {
                switch (args[i])
                {
                    case "-h": case "--help": Console.WriteLine(Usage); return 0;
                    case "--size": s.SizeGb = D(args[++i]); break;
                    case "--gib": s.Gib = true; break;
                    case "--min-score": s.MinScore = D(args[++i]); break;
                    case "--samples": s.Samples = (int)D(args[++i]); break;
                    case "--sample-seconds": s.SampleSeconds = (int)D(args[++i]); break;
                    case "--audio-tracks": s.AudioTracks = (int)D(args[++i]); break;
                    case "--quick": s.Quick = true; break;
                    case "--handbrake": s.IncludeHandBrake = true; break;
                    case "--downscale": s.AllowDownscale = true; break;
                    case "--av1-texture":
                        var tex = args[++i].ToLowerInvariant();
                        s.Av1Texture = tex.StartsWith("mod") ? 1 : tex.StartsWith("str") ? 2 : 0;
                        break;
                    case "--min-width": s.MinWidth = (int)D(args[++i]); break;
                    case "--film-grain": s.FilmGrain = (int)D(args[++i]); break;
                    case "--film-grain-denoise": s.FilmGrainDenoise = true; break;
                    case "--codecs":
                        var v = args[++i].ToLowerInvariant();
                        s.UseX265 = v.Contains("x265") || v.Contains("hevc");
                        s.UseAv1 = v.Contains("av1");
                        break;
                    default: inputs.Add(args[i]); break;
                }
            }
        }
        catch (Exception)
        {
            Console.Error.WriteLine("Invalid arguments.\n\n" + Usage);
            return 2;
        }

        var files = Batch.Collect(inputs);
        if (files.Count == 0) { Console.Error.WriteLine("No video files found.\n\n" + Usage); return 2; }

        using var cts = new CancellationTokenSource();
        Console.CancelKeyPress += (_, e) => { e.Cancel = true; cts.Cancel(); };
        try
        {
            var results = Batch.Run(files, s, Console.WriteLine, _ => { }, cts.Token);
            foreach (var r in results) Console.WriteLine("\n" + Report.BuildText(r));
            return results.Count > 0 ? 0 : 1;
        }
        catch (OperationCanceledException)
        {
            Console.WriteLine("Cancelled.");
            return 130;
        }
    }

    private static double D(string v) => double.Parse(v, CultureInfo.InvariantCulture);
}
