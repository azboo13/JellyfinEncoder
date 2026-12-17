using System.Globalization;
using System.Text.RegularExpressions;

namespace EncodeOptimizer;

public sealed record AudioPlan(string Text, int Kbps, bool Copy);

/// <summary>Secondary output: HandBrakeCLI commands (listed in the text file only when requested).</summary>
public static class HandBrake
{
    private static string F(double v) => v.ToString("0.##", CultureInfo.InvariantCulture);

    /// <summary>
    /// The option list shared by the full command and the preset-export command (no -i / -o).
    /// HDR10 metadata and x265 hdr-opt are NOT added: HandBrake passes them through by itself.
    /// </summary>
    public static List<string> Options(CodecSpec spec, string preset, double crf, VideoInfo info, CropRect? crop,
                                       bool deinterlace, int width, int height, bool aq3,
                                       List<AudioPlan> audio)
    {
        var a = new List<string>
        {
            "-f", "av_mkv", "-e", spec.HandBrakeEncoder, "--encoder-preset", preset,
            "-q", F(spec.Kind == CodecKind.Av1 ? Math.Round(crf) : crf)
        };

        string adv = spec.AdvancedOptions(info, aq3);
        if (adv.Length > 0)
        {
            if (spec.Kind == CodecKind.Av1) FilmGrainGuard.VerifyAv1(adv, spec.FilmGrain); else FilmGrainGuard.Verify(adv, 0);
            a.Add("-x"); a.Add(adv);
        }

        if (crop != null)
        {
            int top = crop.Y, bottom = info.Height - crop.H - crop.Y, left = crop.X, right = info.Width - crop.W - crop.X;
            a.Add("--crop"); a.Add($"{top}:{bottom}:{left}:{right}");
        }
        else { a.Add("--crop-mode"); a.Add("none"); }
        a.Add("--non-anamorphic");
        a.Add("--modulus"); a.Add("2");
        if (width > 0)
        {
            a.Add("-w"); a.Add(width.ToString(CultureInfo.InvariantCulture));
            a.Add("-l"); a.Add(height.ToString(CultureInfo.InvariantCulture));
        }
        if (deinterlace) { a.Add("--comb-detect"); a.Add("--decomb"); }

        if (audio.Count == 0) { a.Add("-a"); a.Add("none"); }
        else
        {
            a.Add("-a"); a.Add(string.Join(",", Enumerable.Range(1, audio.Count)));
            a.Add("-E"); a.Add(string.Join(",", audio.Select(p => p.Copy ? "copy" : "av_aac")));
            if (audio.Any(p => !p.Copy)) { a.Add("-B"); a.Add(string.Join(",", audio.Select(p => p.Kbps.ToString(CultureInfo.InvariantCulture)))); }
            a.Add("--audio-fallback"); a.Add("av_aac");
        }
        a.Add("-m");
        return a;
    }

    private static string Q(string arg) => Regex.IsMatch(arg, @"^[A-Za-z0-9._:=/\\-]+$") ? arg : $"\"{arg}\"";

    public static string ToLine(IEnumerable<string> args) => string.Join(" ", args.Select(Q));

    public static string Command(string inputPath, string outputName, List<string> options) =>
        $"HandBrakeCLI -i \"{inputPath}\" -o \"{outputName}\" {ToLine(options)}";

    public static string SafeName(string s)
    {
        foreach (var c in Path.GetInvalidFileNameChars()) s = s.Replace(c, '_');
        return s;
    }
}
