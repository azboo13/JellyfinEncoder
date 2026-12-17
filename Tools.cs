using System.ComponentModel;
using System.Diagnostics;
using System.Globalization;
using System.Text;
using System.Text.Json;
using System.Text.RegularExpressions;

namespace JellyfinEncoder;

public sealed record ProcResult(int ExitCode, string StdOut, string StdErr, double Seconds);

/// <summary>What the user's ffmpeg / SVT-AV1 build really supports, found with tiny test encodes.</summary>
public sealed record SvtCaps(string? Version, bool QuarterCrf, bool VarianceBoost, bool VarianceBoostStrength,
                             bool AcBias, bool ChromaPosition)
{
    public string Describe(int textureMode)
    {
        string yn(bool b) => b ? "yes" : "no";
        var s = $"SVT-AV1 {Version ?? "(version unknown)"} found in your ffmpeg. Quarter-step CRF: {yn(QuarterCrf)}; " +
                $"Variance Boost: {yn(VarianceBoost)}; AC bias: {yn(AcBias)}.";
        if (!VarianceBoost || !QuarterCrf)
            s += " This SVT-AV1 lacks some of the newer quality features, which older builds silently ignore. " +
                 "Updating to an ffmpeg build with SVT-AV1 4.x gives better quality at the same size.";
        if (textureMode > 0 && !AcBias)
            s += " Texture retention was requested but this SVT-AV1 has no AC bias option, so it was skipped.";
        return s;
    }
}

public static class Proc
{
    public static ProcResult Run(string exe, IEnumerable<string> args, string? workDir = null, CancellationToken ct = default)
    {
        var psi = new ProcessStartInfo(exe)
        {
            RedirectStandardOutput = true,
            RedirectStandardError = true,
            UseShellExecute = false,
            CreateNoWindow = true
        };
        if (workDir != null) psi.WorkingDirectory = workDir;
        foreach (var a in args) psi.ArgumentList.Add(a);

        var so = new StringBuilder();
        var se = new StringBuilder();
        var sw = Stopwatch.StartNew();
        using var p = new Process { StartInfo = psi };
        p.OutputDataReceived += (_, e) => { if (e.Data != null) lock (so) so.AppendLine(e.Data); };
        p.ErrorDataReceived += (_, e) => { if (e.Data != null) lock (se) se.AppendLine(e.Data); };
        try { p.Start(); }
        catch (Win32Exception)
        {
            throw new InvalidOperationException($"Could not start '{exe}'. Put ffmpeg.exe and ffprobe.exe in the 'tools' folder next to the program (run update-ffmpeg.bat to download them), or install them on your PATH.");
        }
        using var reg = ct.Register(() => { try { p.Kill(true); } catch { } });
        p.BeginOutputReadLine();
        p.BeginErrorReadLine();
        p.WaitForExit();
        sw.Stop();
        ct.ThrowIfCancellationRequested();
        return new ProcResult(p.ExitCode, so.ToString(), se.ToString(), sw.Elapsed.TotalSeconds);
    }

    public static ProcResult RunChecked(string exe, IEnumerable<string> args, string? workDir = null, CancellationToken ct = default)
    {
        var r = Run(exe, args, workDir, ct);
        if (r.ExitCode != 0)
        {
            var tail = r.StdErr.Length > 1500 ? r.StdErr[^1500..] : r.StdErr;
            // -1129203192 is ffmpeg's "encoder not found" code (AVERROR_ENCODER_NOT_FOUND); its message names the encoder.
            var missing = Regex.Match(r.StdErr, @"Unknown encoder '([^']+)'|Encoder (\S+) not found", RegexOptions.IgnoreCase);
            if (r.ExitCode == -1129203192 || missing.Success)
            {
                string enc = missing.Success ? (missing.Groups[1].Success ? missing.Groups[1].Value : missing.Groups[2].Value) : "a required encoder";
                throw new InvalidOperationException(
                    $"This ffmpeg does not include the encoder '{enc}' (ffmpeg: {exe}). This tool needs a full ffmpeg build with libx265, " +
                    "libsvtav1 and ffv1. Run update-ffmpeg.bat to download one into the tools folder next to the program.");
            }
            throw new InvalidOperationException($"{exe} failed (exit {r.ExitCode}):\n{tail}");
        }
        return r;
    }
}

/// <summary>
/// Finds ffmpeg and ffprobe: first in a "tools" folder next to the program (or next to the exe itself), otherwise on the PATH.
/// </summary>
public static class Bin
{
    private static string Find(string name)
    {
        string exe = OperatingSystem.IsWindows() ? name + ".exe" : name;
        foreach (var dir in new[] { Path.Combine(AppContext.BaseDirectory, "tools"), AppContext.BaseDirectory })
        {
            var p = Path.Combine(dir, exe);
            if (File.Exists(p)) return p;
        }
        return name;                                   // not bundled: rely on the PATH
    }

    public static readonly string Ffmpeg = Find("ffmpeg");
    public static readonly string Ffprobe = Find("ffprobe");
    public static bool Bundled => Ffmpeg != "ffmpeg";
}

public static class Ff
{
    private static readonly string[] Base = { "-hide_banner", "-nostats", "-y" };

    private static IEnumerable<string> With(params string[] rest) => Base.Concat(rest);

    private static HashSet<string>? _encoders;

    /// <summary>The names of every encoder this ffmpeg has (from "ffmpeg -encoders").</summary>
    public static HashSet<string> Encoders()
    {
        if (_encoders != null) return _encoders;
        var r = Proc.Run(Bin.Ffmpeg, new[] { "-hide_banner", "-encoders" });
        var set = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        int start = r.StdOut.IndexOf("------", StringComparison.Ordinal);        // skip the legend above the list
        string list = start >= 0 ? r.StdOut.Substring(start) : r.StdOut;
        foreach (Match m in Regex.Matches(list, @"^\s*[VAS][A-Za-z\.]{5}\s+(\S+)", RegexOptions.Multiline))
            set.Add(m.Groups[1].Value);
        _encoders = set;
        return set;
    }

    /// <summary>Stops early, naming exactly what is missing, instead of failing in the middle of an analysis.</summary>
    public static void RequireEncoders(bool needX265, bool needAv1)
    {
        var have = Encoders();
        var missing = new List<string>();
        if (!have.Contains("ffv1")) missing.Add("ffv1 (lossless samples)");
        if (needX265 && !have.Contains("libx265")) missing.Add("libx265 (x265)");
        if (needAv1 && !have.Contains("libsvtav1")) missing.Add("libsvtav1 (SVT-AV1)");
        if (missing.Count == 0) return;
        string which = Bin.Bundled ? $"The ffmpeg in your tools folder ({Bin.Ffmpeg})" : "The ffmpeg found on your PATH";
        throw new InvalidOperationException(
            $"{which} does not include: {string.Join(", ", missing)}. This tool needs a full ffmpeg build. " +
            "Run update-ffmpeg.bat to download one into the tools folder next to the program, " +
            "or turn the missing codec off in Settings.");
    }

    /// <summary>The encoder used for the quick scene-complexity scan: libx264 if present, else libx265, else built-in mpeg4.</summary>
    private static string[] ProbeEncoderArgs()
    {
        var have = Encoders();
        if (have.Contains("libx264"))
            return new[] { "-c:v", "libx264", "-preset", "ultrafast", "-crf", "26", "-pix_fmt", "yuv420p" };
        if (have.Contains("libx265"))
            return new[] { "-c:v", "libx265", "-preset", "ultrafast", "-crf", "28", "-pix_fmt", "yuv420p", "-x265-params", "log-level=error" };
        return new[] { "-c:v", "mpeg4", "-q:v", "6", "-pix_fmt", "yuv420p" };
    }

    /// <summary>First line of "ffmpeg -version", e.g. the version and build date.</summary>
    public static string VersionLine()
    {
        try
        {
            var r = Proc.Run(Bin.Ffmpeg, new[] { "-hide_banner", "-version" });
            return r.StdOut.Split('\n').FirstOrDefault()?.Trim() ?? "";
        }
        catch (InvalidOperationException) { throw; }
        catch { return ""; }
    }

    // ------------------------------------------------------------------ probe
    private static string Str(JsonElement e, string name) =>
        e.TryGetProperty(name, out var v) && v.ValueKind == JsonValueKind.String ? v.GetString() ?? "" : "";

    private static int Int(JsonElement e, string name)
    {
        if (!e.TryGetProperty(name, out var v)) return 0;
        if (v.ValueKind == JsonValueKind.Number) return v.GetInt32();
        return int.TryParse(v.GetString(), NumberStyles.Integer, CultureInfo.InvariantCulture, out var i) ? i : 0;
    }

    private static double Dbl(string s) =>
        double.TryParse(s, NumberStyles.Float, CultureInfo.InvariantCulture, out var d) ? d : 0;

    public static VideoInfo Probe(string path, CancellationToken ct)
    {
        var r = Proc.RunChecked(Bin.Ffprobe,
            new[] { "-v", "error", "-show_format", "-show_streams", "-of", "json", path }, null, ct);
        using var doc = JsonDocument.Parse(r.StdOut);
        var root = doc.RootElement;

        JsonElement? video = null;
        var audio = new List<AudioInfo>();
        foreach (var s in root.GetProperty("streams").EnumerateArray())
        {
            var type = Str(s, "codec_type");
            if (type == "video" && video == null)
            {
                bool attached = s.TryGetProperty("disposition", out var d) && Int(d, "attached_pic") == 1;
                if (!attached) video = s;
            }
            else if (type == "audio")
            {
                string lang = "und";
                if (s.TryGetProperty("tags", out var tags))
                {
                    var l = Str(tags, "language");
                    if (l.Length > 0) lang = l;
                }
                int br = Int(s, "bit_rate");
                int ch = Int(s, "channels");
                audio.Add(new AudioInfo(Str(s, "codec_name"), ch == 0 ? 2 : ch, lang, br > 0 ? br / 1000 : null));
            }
        }
        if (video == null) throw new InvalidOperationException("No video stream found.");
        var v = video.Value;

        double fps = 0;
        var fr = Str(v, "avg_frame_rate").Split('/');
        if (fr.Length == 2 && Dbl(fr[1]) > 0) fps = Dbl(fr[0]) / Dbl(fr[1]);

        var fmt = root.GetProperty("format");
        double dur = Dbl(Str(fmt, "duration"));
        if (dur <= 0) dur = Dbl(Str(v, "duration"));
        string fo = Str(v, "field_order");
        string transfer = Str(v, "color_transfer");

        var info = new VideoInfo(
            path, dur, Str(v, "codec_name"), Int(v, "width"), Int(v, "height"), Math.Round(fps, 3),
            Str(v, "pix_fmt"), fo != "" && fo != "progressive" && fo != "unknown",
            transfer == "smpte2084" || transfer == "arib-std-b67", transfer,
            Math.Round(Dbl(Str(fmt, "size")) / 1e6, 1), audio);
        if (info.Hdr)
        {
            var (x265, svt, cll) = ReadHdrMetadata(path, ct);
            var loc = Str(v, "chroma_location");
            info = info with { X265MasterDisplay = x265, SvtMasterDisplay = svt, MaxCll = cll, ChromaLocation = loc != "" ? loc : null };
        }
        return info;
    }

    // ------------------------------------------------- HDR10 static metadata
    private static double Rat(JsonElement e, string name)
    {
        var s = Str(e, name);
        if (s == "") return 0;
        var p = s.Split('/');
        if (p.Length == 2 && Dbl(p[1]) != 0) return Dbl(p[0]) / Dbl(p[1]);
        return Dbl(s);
    }

    /// <summary>Reads mastering-display and MaxCLL/MaxFALL from the first frame so they can be copied to the output.</summary>
    public static (string? X265, string? Svt, string? Cll) ReadHdrMetadata(string path, CancellationToken ct)
    {
        try
        {
            var r = Proc.Run(Bin.Ffprobe, new[] { "-v", "error", "-select_streams", "v:0", "-read_intervals", "%+#1",
                "-show_frames", "-show_entries", "frame=side_data_list", "-of", "json", path }, null, ct);
            if (r.ExitCode != 0) return (null, null, null);
            using var doc = JsonDocument.Parse(r.StdOut);
            if (!doc.RootElement.TryGetProperty("frames", out var frames) || frames.GetArrayLength() == 0) return (null, null, null);
            if (!frames[0].TryGetProperty("side_data_list", out var list)) return (null, null, null);

            string? x265 = null, svt = null, cll = null;
            foreach (var sd in list.EnumerateArray())
            {
                var type = Str(sd, "side_data_type");
                if (type == "Mastering display metadata")
                {
                    double rx = Rat(sd, "red_x"), ry = Rat(sd, "red_y"), gx = Rat(sd, "green_x"), gy = Rat(sd, "green_y"),
                           bx = Rat(sd, "blue_x"), by = Rat(sd, "blue_y"), wx = Rat(sd, "white_point_x"), wy = Rat(sd, "white_point_y"),
                           minL = Rat(sd, "min_luminance"), maxL = Rat(sd, "max_luminance");
                    if (rx > 0 && gx > 0 && bx > 0 && wx > 0 && maxL > 0)
                    {
                        // x265 units: chromaticity 0.00002, luminance 0.0001 cd/m2
                        string U(double v, double scale) => ((long)Math.Round(v * scale)).ToString(CultureInfo.InvariantCulture);
                        string D(double v) => v.ToString("0.####", CultureInfo.InvariantCulture);
                        x265 = $"G({U(gx, 50000)},{U(gy, 50000)})B({U(bx, 50000)},{U(by, 50000)})R({U(rx, 50000)},{U(ry, 50000)})WP({U(wx, 50000)},{U(wy, 50000)})L({U(maxL, 10000)},{U(minL, 10000)})";
                        svt = $"G({D(gx)},{D(gy)})B({D(bx)},{D(by)})R({D(rx)},{D(ry)})WP({D(wx)},{D(wy)})L({D(maxL)},{D(minL)})";
                    }
                }
                else if (type == "Content light level metadata")
                {
                    int maxC = Int(sd, "max_content"), maxA = Int(sd, "max_average");
                    if (maxC > 0) cll = $"{maxC},{maxA}";
                }
            }
            return (x265, svt, cll);
        }
        catch (OperationCanceledException) { throw; }
        catch { return (null, null, null); }
    }

    // ------------------------------------------------- SVT-AV1 feature detection
    private static SvtCaps? _svtCaps;
    private static readonly object SvtLock = new();
    private static readonly Regex ParamRejected = new(@"Error parsing option|Failed to parse", RegexOptions.IgnoreCase);

    /// <summary>
    /// Older SVT-AV1 builds do not fail on options they don't know: ffmpeg only logs a warning and carries on, so the
    /// output would silently lack the feature. This runs tiny test encodes and reads the log to see what is really supported.
    /// </summary>
    public static SvtCaps DetectSvtAv1(CancellationToken ct)
    {
        lock (SvtLock)
        {
            if (_svtCaps != null) return _svtCaps;
            string? version = null;

            bool Accepts(string param, bool withCrf = true, string? mustMatch = null)
            {
                var args = new List<string> { "-f", "lavfi", "-i", "color=c=gray:s=256x144:r=24:d=0.25",
                    "-c:v", "libsvtav1", "-preset", "12", "-pix_fmt", "yuv420p10le" };
                if (withCrf) { args.Add("-crf"); args.Add("35"); }
                args.Add("-svtav1-params"); args.Add(param);
                args.AddRange(new[] { "-f", "null", "-" });
                var r = Proc.Run(Bin.Ffmpeg, With(args.ToArray()), null, ct);
                if (version == null)
                {
                    var m = Regex.Match(r.StdErr, @"SVT-AV1 Encoder Lib v(\d+(?:\.\d+)*)");
                    if (m.Success) version = m.Groups[1].Value;
                }
                if (r.ExitCode != 0)
                {
                    if (r.StdErr.Contains("Unknown encoder", StringComparison.OrdinalIgnoreCase))
                        throw new InvalidOperationException("This ffmpeg has no SVT-AV1 encoder (libsvtav1). Use an ffmpeg build that includes it, or turn AV1 off in Settings.");
                    return false;
                }
                if (ParamRejected.IsMatch(r.StdErr)) return false;
                return mustMatch == null || Regex.IsMatch(r.StdErr, mustMatch);
            }

            Accepts("tune=0:film-grain=0");                                    // baseline; also reads the version
            bool vb = Accepts("enable-variance-boost=1");
            bool vbs = vb && Accepts("enable-variance-boost=1:variance-boost-strength=2");
            bool ac = Accepts("ac-bias=1.0");
            // quarter-step CRF: the encoder's own config line must echo the fractional value (CRF / 32.25)
            bool qc = Accepts("crf=32.25", withCrf: false, mustMatch: @"CRF\s*/\s*32\.25");
            bool cp = Accepts("chroma-sample-position=left");
            _svtCaps = new SvtCaps(version, qc, vb, vbs, ac, cp);
            return _svtCaps;
        }
    }

    // ------------------------------------------------- scene complexity probe
    /// <summary>Fast fixed-quality encode of one window; its bitrate is a cheap proxy for how complex the scene is.</summary>
    public static double ProbeComplexity(string src, double start, int seconds, string? vf, string workDir, CancellationToken ct)
    {
        string outPath = Path.Combine(workDir, $"probe_{Guid.NewGuid():N}.mkv");
        var a = new List<string> { "-ss", Fmt.N(start, "0.00"), "-i", src, "-t", seconds.ToString(CultureInfo.InvariantCulture),
            "-map", "0:v:0", "-an", "-sn", "-dn" };
        if (!string.IsNullOrEmpty(vf)) { a.Add("-vf"); a.Add(vf); }
        a.AddRange(ProbeEncoderArgs());
        a.Add(outPath);
        Proc.RunChecked(Bin.Ffmpeg, With(a.ToArray()), null, ct);
        double kbps = new FileInfo(outPath).Length * 8 / 1000.0 / seconds;
        File.Delete(outPath);
        return kbps;
    }

    // ------------------------------------------------------------------- crop
    public static CropRect? DetectCrop(VideoInfo info, CancellationToken ct, int probes = 6)
    {
        var votes = new Dictionary<CropRect, int>();
        for (int i = 0; i < probes; i++)
        {
            double t = info.DurationSeconds * (i + 1) / (probes + 1);
            var r = Proc.Run(Bin.Ffmpeg, With("-ss", Fmt.N(t, "0.00"), "-i", info.File, "-t", "4",
                "-vf", "cropdetect=limit=24:round=2:reset=0", "-an", "-sn", "-f", "null", "-"), null, ct);
            var m = Regex.Matches(r.StdErr, @"crop=(\d+):(\d+):(\d+):(\d+)");
            if (m.Count == 0) continue;
            var g = m[^1].Groups;
            var c = new CropRect(int.Parse(g[1].Value), int.Parse(g[2].Value), int.Parse(g[3].Value), int.Parse(g[4].Value));
            votes[c] = votes.TryGetValue(c, out var n) ? n + 1 : 1;
        }
        if (votes.Count == 0) return null;
        var best = votes.OrderByDescending(kv => kv.Value).First().Key;
        return best.W == info.Width && best.H == info.Height ? null : best;
    }

    public static bool HasFilter(string name)
    {
        var r = Proc.Run(Bin.Ffmpeg, new[] { "-hide_banner", "-filters" });
        return Regex.IsMatch(r.StdOut, $@"\b{Regex.Escape(name)}\b");
    }

    // --------------------------------------------------------------- samples
    /// <summary>Cut a lossless, filtered reference segment so encode and metric see identical frames.</summary>
    public static void ExtractReference(string src, double start, int seconds, string? vf, string output, CancellationToken ct)
    {
        var a = new List<string> { "-ss", Fmt.N(start, "0.00"), "-i", src, "-t", seconds.ToString(CultureInfo.InvariantCulture),
            "-map", "0:v:0", "-an", "-sn", "-dn" };
        if (!string.IsNullOrEmpty(vf)) { a.Add("-vf"); a.Add(vf); }
        a.AddRange(new[] { "-fps_mode", "cfr", "-pix_fmt", "yuv420p10le", "-c:v", "ffv1", output });
        Proc.RunChecked(Bin.Ffmpeg, With(a.ToArray()), null, ct);
    }

    /// <summary>Encode one sample; returns wall-clock seconds the encode took.</summary>
    public static double EncodeSample(string reference, CodecSpec codec, VideoInfo info, string preset, double crf,
                                      bool aq3, int width, string output, CancellationToken ct)
    {
        var a = new List<string> { "-i", reference, "-an", "-sn", "-dn" };
        if (width > 0) { a.Add("-vf"); a.Add($"scale={width}:-2:flags=lanczos"); }
        var video = codec.FfmpegVideoArgs(preset, crf, info, aq3, export: false).ToList();
        FilmGrainGuard.Verify(string.Join(" ", video), codec.Kind == CodecKind.Av1 ? codec.FilmGrain : 0);
        a.AddRange(video);
        a.Add(output);
        return Proc.RunChecked(Bin.Ffmpeg, With(a.ToArray()), null, ct).Seconds;
    }

    /// <summary>Raw quality metric of an encoded sample vs its lossless reference (VMAF or SSIM).</summary>
    public static double Measure(string reference, string encoded, string metric, string workDir,
                                 (int W, int H)? upscaleTo, CancellationToken ct)
    {
        // A downscaled encode is scaled back up to the reference size so the metric compares like with like.
        string up = upscaleTo is { } s ? $"scale={s.W}:{s.H}:flags=bicubic," : "";
        string d = $"[0:v]{up}format=yuv420p10le,setpts=PTS-STARTPTS[d]";
        string r = "[1:v]format=yuv420p10le,setpts=PTS-STARTPTS[r]";
        if (metric == "vmaf")
        {
            // Relative log path + working directory avoids Windows "C:" colon escaping inside filtergraphs.
            string log = $"vmaf_{Guid.NewGuid():N}.json";
            string filt = $"{d};{r};[d][r]libvmaf=log_fmt=json:log_path={log}:n_threads={Environment.ProcessorCount}";
            Proc.RunChecked(Bin.Ffmpeg, With("-i", encoded, "-i", reference, "-filter_complex", filt, "-f", "null", "-"), workDir, ct);
            var logPath = Path.Combine(workDir, log);
            using var doc = JsonDocument.Parse(File.ReadAllText(logPath));
            double v = doc.RootElement.GetProperty("pooled_metrics").GetProperty("vmaf").GetProperty("mean").GetDouble();
            File.Delete(logPath);
            return v;
        }
        else
        {
            string filt = $"{d};{r};[d][r]ssim";
            var res = Proc.RunChecked(Bin.Ffmpeg, With("-i", encoded, "-i", reference, "-filter_complex", filt, "-f", "null", "-"), null, ct);
            var m = Regex.Match(res.StdErr, @"All:([0-9.]+)");
            if (!m.Success) throw new InvalidOperationException("Could not read the SSIM result from ffmpeg.");
            return double.Parse(m.Groups[1].Value, CultureInfo.InvariantCulture);
        }
    }
}
