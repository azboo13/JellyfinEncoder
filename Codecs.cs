using System.Globalization;
using System.Text.RegularExpressions;

namespace JellyfinEncoder;

public enum CodecKind { X265, Av1 }

/// <summary>
/// Film grain guard. By default (level 0) no generated parameter may enable AV1 film grain synthesis.
/// When the user explicitly opts in, only that exact level is allowed. Grain tables are never allowed.
/// Film grain synthesis removes the source's grain and re-draws synthetic grain on playback, so it can flatter
/// bitrate numbers without preserving the picture, which is why it is off unless asked for.
/// </summary>
public static class FilmGrainGuard
{
    private static readonly Regex Level = new(@"film[-_]grain(?![-_])[\s=]+(\d+)", RegexOptions.IgnoreCase);
    private static readonly Regex Denoise = new(@"film[-_]grain[-_]denoise[\s=]+(\d+)", RegexOptions.IgnoreCase);
    private static readonly Regex Tables = new(@"fgs[-_]table|film[-_]grain[-_]table|apply[-_]grain", RegexOptions.IgnoreCase);

    public static void Verify(string parameters, int allowedLevel)
    {
        if (Tables.IsMatch(parameters))
            throw new InvalidOperationException("Film grain tables are not supported by this tool.");
        foreach (Match m in Level.Matches(parameters))
            if (int.Parse(m.Groups[1].Value, CultureInfo.InvariantCulture) != allowedLevel)
                throw new InvalidOperationException(allowedLevel == 0
                    ? "Film grain synthesis is switched on in the generated parameters but was not requested."
                    : $"Film grain level in the generated parameters does not match the requested level {allowedLevel}.");
        if (allowedLevel == 0)
            foreach (Match m in Denoise.Matches(parameters))
                if (int.Parse(m.Groups[1].Value, CultureInfo.InvariantCulture) != 0)
                    throw new InvalidOperationException("Film grain denoise is switched on but film grain was not requested.");
    }

    /// <summary>AV1 parameters must state the film grain level explicitly (0 = off), never rely on defaults.</summary>
    public static void VerifyAv1(string parameters, int allowedLevel)
    {
        Verify(parameters, allowedLevel);
        if (!Level.IsMatch(parameters))
            throw new InvalidOperationException("AV1 parameters must state the film grain level explicitly.");
    }
}

/// <summary>Everything that differs between the two encoders.</summary>
public sealed class CodecSpec
{
    public CodecKind Kind { get; init; }
    public string Name { get; init; } = "";
    public string Key { get; init; } = "";
    public string HandBrakeEncoder { get; init; } = "";
    public string QualityPreset { get; init; } = "";
    public string FastPreset { get; init; } = "";
    public double CrfMin { get; init; }
    public double CrfStart { get; init; }
    public double CrfCeiling { get; init; }
    public double CrfMax { get; init; }
    public double CrfTransparentMin { get; init; }   // lowest CRF tried when searching for a 10/10 result
    public double Step { get; init; }
    public double Octave { get; init; }
    public int FilmGrain { get; init; }              // AV1 only; 0 = off (default)
    public bool FilmGrainDenoise { get; init; }      // AV1 only; used when FilmGrain > 0
    public SvtCaps? Caps { get; init; }              // AV1 only; what this ffmpeg's SVT-AV1 supports
    public int Av1Texture { get; init; }             // AV1 only; 0 off, 1 moderate AC bias, 2 strong (grainy film)

    public static CodecSpec X265(bool quick) => new()
    {
        Kind = CodecKind.X265, Name = "x265 (HEVC)", Key = "x265", HandBrakeEncoder = "x265_10bit",
        QualityPreset = quick ? "slow" : "slower", FastPreset = "veryfast",
        CrfMin = 14, CrfStart = 22, CrfCeiling = 28, CrfMax = 40, CrfTransparentMin = 10, Step = 0.1, Octave = 6
    };

    public static CodecSpec Av1(bool quick, int filmGrain, bool denoise, SvtCaps caps, int texture) => new()
    {
        Kind = CodecKind.Av1, Name = "SVT-AV1", Key = "av1", HandBrakeEncoder = "svt_av1_10bit",
        QualityPreset = quick ? "6" : "4",
        FastPreset = filmGrain > 0 ? "6" : "10",      // SVT-AV1 warns that grain at presets above 6 is very slow
        CrfMin = 18, CrfStart = 32, CrfCeiling = 40, CrfMax = 55, CrfTransparentMin = 10, Octave = 8,
        Step = caps.QuarterCrf ? 0.25 : 1,            // SVT-AV1 4.x accepts CRF in quarter steps
        FilmGrain = Math.Clamp(filmGrain, 0, 50), FilmGrainDenoise = denoise, Caps = caps, Av1Texture = Math.Clamp(texture, 0, 2)
    };

    private static string F(double v) => v.ToString("0.##", CultureInfo.InvariantCulture);
    private static bool Pq(VideoInfo i) => i.Hdr && i.ColorTransfer == "smpte2084";
    private static bool Hlg(VideoInfo i) => i.Hdr && i.ColorTransfer == "arib-std-b67";

    public string Describe(VideoInfo info, bool aq3)
    {
        if (Kind == CodecKind.X265)
            return (aq3 ? "aq-mode 3 (docs: best for low-bitrate 10-bit, limits banding in dark areas)" : "aq-mode 2 (x265 default)") +
                   ", 10-bit, scenecut/cutree/lookahead at preset defaults" +
                   (Pq(info) ? ", hdr10-opt" : Hlg(info) ? ", HLG signalling" : "");
        string grain = FilmGrain > 0
            ? $"film grain synthesis ON (level {FilmGrain}, denoise {(FilmGrainDenoise ? "on" : "off")})"
            : "film grain synthesis OFF";
        string boost = Caps == null ? "" : Caps.VarianceBoost ? ", Variance Boost on" : ", Variance Boost unavailable in this SVT-AV1";
        string tex = Av1Texture == 0 ? "" : Caps?.AcBias != true ? ", texture retention skipped (no AC bias in this SVT-AV1)"
                   : Av1Texture == 1 ? ", AC bias 1.0 (texture retention)"
                   : ", AC bias 4.0 with temporal filter and CDEF off (grain retention)";
        string quarter = Caps?.QuarterCrf == true ? ", quarter-step CRF" : "";
        return $"tune 0 (visual quality, not the PSNR or VMAF tunes), {grain}{boost}{tex}{quarter}, 10-bit, scene changes handled by SVT-AV1's mode decision";
    }

    // ------------------------------------------------------- parameter pairs
    private List<string> X265Pairs(VideoInfo info, bool aq3, bool export)
    {
        var p = new List<string>();
        if (!export) p.Add("log-level=error");
        if (aq3) p.Add("aq-mode=3");
        if (Pq(info)) p.Add("hdr10-opt=1");               // only valid for HDR10 (PQ) sources
        if (export && info.Hdr)
        {
            p.Add("colorprim=bt2020"); p.Add("colormatrix=bt2020nc"); p.Add($"transfer={info.ColorTransfer}");
            p.Add("repeat-headers=1");
            if (Pq(info))
            {
                if (info.X265MasterDisplay != null) p.Add($"master-display={info.X265MasterDisplay}");
                if (info.MaxCll != null) p.Add($"max-cll={info.MaxCll}");
            }
            else { p.Add("atc-sei=18"); p.Add("pic-struct=0"); }   // x265 docs: required to signal HLG
        }
        return p;
    }

    private List<string> Av1Pairs(VideoInfo info, bool export, bool forHandBrake = false)
    {
        // tune 0 = visual quality. Not tune 5 (VMAF): it optimises for the very metric this tool uses to score results.
        var p = new List<string> { "tune=0", $"film-grain={FilmGrain}" };
        if (FilmGrain > 0) p.Add($"film-grain-denoise={(FilmGrainDenoise ? 1 : 0)}");
        if (!forHandBrake && Caps != null)      // HandBrake bundles its own SVT-AV1, so it only gets the always-safe options
        {
            if (Caps.VarianceBoost)             // off by default in mainline; helps flat/dark areas at low bitrates
            {
                p.Add("enable-variance-boost=1");
                if (Caps.VarianceBoostStrength) p.Add("variance-boost-strength=2");
            }
            if (Av1Texture > 0 && Caps.AcBias)  // keeps real grain/texture by encoding it, instead of synthesising grain
            {
                if (Av1Texture == 1) p.Add("ac-bias=1.0");
                else { p.Add("ac-bias=4.0"); p.Add("enable-tf=0"); p.Add("enable-cdef=0"); }
            }
        }
        if (export && info.Hdr)
        {
            p.Add("color-primaries=9");
            p.Add($"transfer-characteristics={(Hlg(info) ? 18 : 16)}");
            p.Add("matrix-coefficients=9");
            if (Caps?.ChromaPosition == true && info.ChromaLocation is "left" or "topleft")
                p.Add($"chroma-sample-position={info.ChromaLocation}");   // ffmpeg does not pass this on by itself
            if (Pq(info))
            {
                if (info.SvtMasterDisplay != null) p.Add($"mastering-display={info.SvtMasterDisplay}");
                if (info.MaxCll != null) p.Add($"content-light={info.MaxCll}");
            }
        }
        return p;
    }

    /// <summary>Colon-separated encoder options for HandBrake's -x (HDR is passed through by HandBrake itself).</summary>
    public string AdvancedOptions(VideoInfo info, bool aq3) => Kind == CodecKind.X265
        ? (aq3 ? "aq-mode=3" : "")
        : string.Join(":", Av1Pairs(info, false, forHandBrake: true));

    /// <summary>Video arguments for ffmpeg: test encodes (export false) and the exported command (export true).</summary>
    public IEnumerable<string> FfmpegVideoArgs(string preset, double crf, VideoInfo info, bool aq3, bool export)
    {
        if (Kind == CodecKind.X265)
        {
            var args = new List<string> { "-c:v", "libx265", "-preset", preset, "-crf", F(crf), "-pix_fmt", "yuv420p10le" };
            var pairs = X265Pairs(info, aq3, export);
            if (pairs.Count > 0) { args.Add("-x265-params"); args.Add(string.Join(":", pairs)); }
            return args;
        }
        // ffmpeg's own -crf is whole numbers only, so quarter-step CRF goes through -svtav1-params (SVT-AV1 4.x).
        bool quarter = Caps?.QuarterCrf == true;
        double av1Crf = quarter ? Math.Round(crf * 4) / 4 : Math.Round(crf);
        var svtPairs = Av1Pairs(info, export);
        if (quarter) svtPairs.Insert(0, $"crf={F(av1Crf)}");
        var av1 = new List<string> { "-c:v", "libsvtav1", "-preset", preset };
        if (!quarter) { av1.Add("-crf"); av1.Add(F(av1Crf)); }
        av1.AddRange(new[] { "-pix_fmt", "yuv420p10le", "-svtav1-params", string.Join(":", svtPairs) });
        FilmGrainGuard.VerifyAv1(string.Join(" ", av1), FilmGrain);
        return av1;
    }

    private static string Q(string a) => a.IndexOfAny(new[] { ' ', '(', ')', ';' }) >= 0 ? $"\"{a}\"" : a;

    /// <summary>The primary output: a complete ffmpeg command line for the whole movie.</summary>
    public string FfmpegCommand(VideoInfo info, string preset, double crf, int width, CropRect? crop,
                                bool deinterlace, bool aq3, List<AudioPlan> audio, string outputName)
    {
        var vf = new List<string>();
        if (crop != null) vf.Add($"crop={crop.W}:{crop.H}:{crop.X}:{crop.Y}");
        if (deinterlace) vf.Add("yadif");
        if (width > 0) vf.Add($"scale={width}:-2:flags=lanczos");

        var parts = new List<string> { "ffmpeg", "-i", $"\"{info.File}\"", "-map", "0:v:0" };
        for (int i = 0; i < audio.Count; i++) { parts.Add("-map"); parts.Add($"0:a:{i}"); }
        parts.AddRange(new[] { "-map_chapters", "0" });
        if (vf.Count > 0) { parts.Add("-vf"); parts.Add($"\"{string.Join(",", vf)}\""); }
        parts.AddRange(FfmpegVideoArgs(preset, crf, info, aq3, export: true).Select(Q));
        if (info.Hdr)
            parts.AddRange(new[] { "-color_primaries", "bt2020", "-color_trc", info.ColorTransfer, "-colorspace", "bt2020nc" });
        for (int i = 0; i < audio.Count; i++)
            parts.AddRange(audio[i].Copy
                ? new[] { $"-c:a:{i}", "copy" }
                : new[] { $"-c:a:{i}", "aac", $"-b:a:{i}", $"{audio[i].Kbps}k" });
        parts.Add($"\"{outputName}\"");
        return string.Join(" ", parts);          // video params were already checked by FfmpegVideoArgs
    }
}
