using System.Globalization;

namespace JellyfinEncoder;

public sealed record AudioInfo(string Codec, int Channels, string Lang, int? BitrateKbps);

public sealed record CropRect(int W, int H, int X, int Y);

public sealed record VideoInfo(
    string File, double DurationSeconds, string Codec, int Width, int Height, double Fps,
    string PixFmt, bool Interlaced, bool Hdr, string ColorTransfer, double ContainerMb,
    List<AudioInfo> Audio,
    string? X265MasterDisplay = null, string? SvtMasterDisplay = null, string? MaxCll = null,
    string? ChromaLocation = null);

public sealed class Settings
{
    public double SizeGb { get; set; } = 1.6;
    public bool Gib { get; set; }                 // treat SizeGb as GiB (1024^3) like Windows Explorer
    public double MinScore { get; set; } = 7.0;   // quality floor used by the "Best size" option
    public bool UseX265 { get; set; } = true;
    public bool UseAv1 { get; set; } = true;
    public int Samples { get; set; } = 3;
    public int SampleSeconds { get; set; } = 6;
    public int AudioTracks { get; set; } = 1;
    public bool Quick { get; set; }               // faster presets, fewer samples (rougher answers)
    public bool IncludeHandBrake { get; set; }    // also list HandBrake commands in the text file (off by default)
    public bool AllowDownscale { get; set; }      // allow stepping the width down to fit the size budget (off by default)
    public int MinWidth { get; set; } = 1280;     // never downscale below this width (1280 = "720p")
    public int FilmGrain { get; set; }            // AV1 film grain synthesis level 1-50; 0 = OFF (default)
    public int Av1Texture { get; set; }           // AV1 texture/grain retention: 0 = off (default), 1 = moderate, 2 = strong (grainy film)
    public bool FilmGrainDenoise { get; set; }    // SVT film-grain-denoise (only used when FilmGrain > 0)
    public int ThemeMode { get; set; } = 0;      // 0 = follow Windows, 1 = light, 2 = dark
    public int UiScale { get; set; } = 100;      // percent: 80-150, scales the whole window
}

public sealed class EncodeOption
{
    public string Label { get; set; } = "";       // Best quality / Best size / Fastest
    public string Codec { get; set; } = "";       // x265 / SVT-AV1
    public string Preset { get; set; } = "";
    public double Crf { get; set; }
    public int? OutWidth { get; set; }            // null = source size (no resize)
    public int? OutHeight { get; set; }
    public double Score { get; set; }             // 1..10
    public double WorstScene { get; set; }        // 1..10, worst sample
    public double RawMetric { get; set; }         // VMAF or SSIM mean
    public double EstSizeGb { get; set; }         // whole file: video + audio + container overhead
    public double EstNoAudioGb { get; set; }      // same file without the audio (video + container overhead)
    public double EstVideoGb { get; set; }        // video stream alone
    public double EstAudioGb { get; set; }        // the audio tracks you chose to keep
    public double VideoKbps { get; set; }
    public double SpeedX { get; set; }            // x realtime on this machine
    public double EstEncodeHours { get; set; }
    public string FfmpegCommand { get; set; } = "";               // primary output: complete ffmpeg command line
    public List<string> HandBrakeOptions { get; set; } = new();   // everything except -i / -o
    public string HandBrakeCommand { get; set; } = "";            // secondary: HandBrakeCLI command line
    public string PresetName { get; set; } = "";
    public string Tuning { get; set; } = "";      // what was switched on/off and why
    public string Note { get; set; } = "";
}

public sealed class FileResult
{
    public string File { get; set; } = "";
    public VideoInfo? Info { get; set; }
    public string Metric { get; set; } = "";
    public CropRect? Crop { get; set; }
    public bool Deinterlace { get; set; }
    public double BudgetVideoKbps { get; set; }
    public string SizeUnit { get; set; } = "GB";
    public List<string> AudioAdvice { get; set; } = new();
    public string SceneSummary { get; set; } = "";
    public string Av1Info { get; set; } = "";                     // detected SVT-AV1 version and features
    public double? HardestSceneStartSeconds { get; set; }
    public double? MedianSceneStartSeconds { get; set; }
    public bool IncludeHandBrake { get; set; }
    public bool AllowDownscale { get; set; }
    public int MinWidth { get; set; }
    public int FilmGrainLevel { get; set; }                       // 0 = AV1 film grain synthesis OFF
    public List<EncodeOption> Options { get; set; } = new();
}

public static class Fmt
{
    public static string N(double v, string f = "0.##") => v.ToString(f, CultureInfo.InvariantCulture);

    public static string Hours(double h)
    {
        if (double.IsNaN(h) || double.IsInfinity(h)) return "?";
        var t = TimeSpan.FromHours(h);
        return t.TotalHours >= 1 ? $"{(int)t.TotalHours}h {t.Minutes:00}m" : $"{t.Minutes}m {t.Seconds:00}s";
    }
}
