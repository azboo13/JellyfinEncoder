using System.Text;

namespace EncodeOptimizer;

/// <summary>Writes one plain-text file per video. Nothing else (no JSON, no extra files).</summary>
public static class Report
{
    public static string BuildText(FileResult r)
    {
        var info = r.Info!;
        var sb = new StringBuilder();
        sb.AppendLine($"Encode options for: {Path.GetFileName(r.File)}");
        sb.AppendLine(new string('=', 78));
        sb.AppendLine($"Source: {info.Width}x{info.Height} @ {info.Fps} fps, {info.Codec}, {info.PixFmt}" +
                      (info.Hdr ? ", HDR" : "") + (info.Interlaced ? ", interlaced" : "") +
                      $", {info.DurationSeconds / 60:0.#} min, {info.ContainerMb} MB");
        sb.AppendLine($"Quality score = 1-10 (10 = looks identical to the original, 1 = badly degraded). Metric: {r.Metric.ToUpperInvariant()}.");
        sb.AppendLine("Crop: " + (r.Crop is { } c ? $"{c.W}x{c.H} at {c.X},{c.Y}" : "none") +
                      "   Deinterlace: " + (r.Deinterlace ? "yes" : "no"));
        sb.AppendLine($"Resolution: source size is {(r.Crop?.W ?? info.Width)}x{(r.Crop?.H ?? info.Height)} after cropping. Nothing is ever upscaled. " +
                      (r.AllowDownscale
                          ? $"Downscaling is ON: the width is only reduced (not below {r.MinWidth}px) if the size budget cannot be met without a soft image."
                          : "Downscaling is OFF: every option keeps the source size."));
        sb.AppendLine("Quality limit: CRF is never pushed past the usual limit just to hit the size, so the image is not made soft to save space (Best size is the exception: it trades quality down to your minimum score)."); 
        foreach (var a in r.AudioAdvice) sb.AppendLine("Audio: " + a);
        if (r.Options.Count > 0 && r.Options[0].EstAudioGb > 0)
            sb.AppendLine($"Audio adds about {r.Options[0].EstAudioGb:0.00} {r.SizeUnit} to every total below. The 'No audio' column is the same file without it (video + container only).");
        if (r.SceneSummary.Length > 0) sb.AppendLine("Scenes: " + r.SceneSummary);
        if (r.Options.Any(o => o.Codec == "SVT-AV1"))
            sb.AppendLine(r.FilmGrainLevel > 0
                ? $"AV1 film grain synthesis: ON (level {r.FilmGrainLevel}) - requested by you. Synthetic grain lowers the metric scores."
                : "AV1 film grain synthesis: OFF (default). Grain in the source is encoded, not replaced by fake grain.");
        if (r.Av1Info.Length > 0) sb.AppendLine("AV1 encoder: " + r.Av1Info);
        sb.AppendLine();

        sb.AppendLine($"{"Codec",-13}{"Option",-16}{"Score",-8}{"With audio",-12}{"No audio",-12}{"Speed",-9}{"Encode time",-13}Resolution");
        sb.AppendLine(new string('-', 96));
        foreach (var o in r.Options)
        {
            string res = o.OutWidth is int ow ? $"{ow}x{o.OutHeight}" : "source size";
            string score = Fmt.N(o.Score, "0.0") + "/10";
            string size = Fmt.N(o.EstSizeGb, "0.00") + " " + r.SizeUnit;
            string noAudio = Fmt.N(o.EstNoAudioGb, "0.00") + " " + r.SizeUnit;
            string speed = Fmt.N(o.SpeedX, "0.00") + "x";
            sb.AppendLine($"{o.Codec,-13}{o.Label,-16}{score,-8}{size,-12}{noAudio,-12}{speed,-9}{Fmt.Hours(o.EstEncodeHours),-13}{res}");
        }
        sb.AppendLine();

        foreach (var group in r.Options.GroupBy(o => o.Codec))
        {
            sb.AppendLine(group.Key);
            sb.AppendLine(new string('-', group.Key.Length));
            foreach (var o in group)
            {
                sb.AppendLine($"  {o.Label.ToUpperInvariant()}  -  score {o.Score:0.0}/10 ({Scoring.Describe(o.Score)}), worst scene {o.WorstScene:0.0}/10");
                sb.AppendLine($"    Size ~{o.EstSizeGb:0.00} {r.SizeUnit} with audio, ~{o.EstNoAudioGb:0.00} {r.SizeUnit} without audio" +
                              $"  (video {o.EstVideoGb:0.00} + audio {o.EstAudioGb:0.00} + container overhead)");
                sb.AppendLine($"    Video {o.VideoKbps:0} kbps, preset {o.Preset}, CRF {Fmt.N(o.Crf)}" +
                              (o.OutWidth != null ? $", resized to {o.OutWidth}x{o.OutHeight}" : ""));
                sb.AppendLine($"    Speed on this PC: {o.SpeedX:0.00}x realtime -> about {Fmt.Hours(o.EstEncodeHours)} for the whole video");
                if (o.Tuning.Length > 0) sb.AppendLine($"    Tuning: {o.Tuning}");
                if (o.Note.Length > 0) sb.AppendLine($"    Note: {o.Note}");
                sb.AppendLine($"    ffmpeg command : {o.FfmpegCommand}");
                if (r.IncludeHandBrake)
                {
                    sb.AppendLine($"    HandBrake      : {o.HandBrakeCommand}");
                    sb.AppendLine($"    HandBrake preset (run once to create a GUI preset): HandBrakeCLI {HandBrake.ToLine(o.HandBrakeOptions)} --preset-export \"{o.PresetName}\" --preset-export-file \"{HandBrake.SafeName(o.PresetName)}.json\"");
                }
                sb.AppendLine();
            }
        }

        sb.AppendLine("Sizes and speeds are projected from short samples: expect roughly +/-10% on the real encode.");
        sb.AppendLine();
        sb.AppendLine("USING THE FFMPEG COMMANDS");
        sb.AppendLine("  - Paste a command into a command prompt (ffmpeg 5.1+ with libx265 / libsvtav1). The output is .mkv, next to where you run it.");
        sb.AppendLine("  - Audio: the first track(s) you chose are copied or re-encoded as listed above. Subtitles are not included;");
        sb.AppendLine("    add   -map 0:s? -c:s copy   before the output name to keep them.");
        sb.AppendLine("  - To test first, add  -ss <start> -t 60  before  -i  to encode 60 seconds only" +
                      (r.MedianSceneStartSeconds is double ms && r.HardestSceneStartSeconds is double hs
                          ? $" (typical scene: {ms:0} s, hardest scene: {hs:0} s)." : "."));
        if (info.Hdr) sb.AppendLine("  - HDR: colour tags and HDR10 mastering/MaxCLL (when found) are in the commands. HLG sources should be checked after encoding.");
        if (r.Deinterlace) sb.AppendLine("  - Interlaced source: the commands include yadif.");
        if (r.IncludeHandBrake)
            sb.AppendLine("  - HandBrake lines: HandBrake bundles its own x265/SVT-AV1, so results can differ slightly; HandBrake passes HDR10 metadata through itself.");
        return sb.ToString();
    }

    public static string Write(FileResult r)
    {
        var path = Path.Combine(Path.GetDirectoryName(r.File) ?? ".", Path.GetFileNameWithoutExtension(r.File) + ".encode-options.txt");
        File.WriteAllText(path, BuildText(r), Encoding.UTF8);
        return path;
    }
}

public static class Batch
{
    public static List<FileResult> Run(IEnumerable<string> files, Settings s, Action<string> log,
                                       Action<double> progress, CancellationToken ct,
                                       Action<int, string>? fileState = null)
    {
        var list = files.ToList();
        var results = new List<FileResult>();
        for (int i = 0; i < list.Count; i++)
        {
            ct.ThrowIfCancellationRequested();
            int idx = i;
            try
            {
                fileState?.Invoke(idx, "running");
                var opt = new Optimizer(s, log, p => progress((idx + p) / list.Count), ct);
                var r = opt.Run(list[i]);
                log($"Saved: {Report.Write(r)}");
                results.Add(r);
                fileState?.Invoke(idx, "done");
            }
            catch (OperationCanceledException) { throw; }
            catch (Exception ex)
            {
                log($"ERROR on {Path.GetFileName(list[i])}: {ex.Message}");
                fileState?.Invoke(idx, "error:" + ex.Message);
            }
        }
        if (results.Count > 1)
        {
            foreach (var g in results.SelectMany(r => r.Options).GroupBy(o => (o.Codec, o.Label)))
                log($"Average {g.Key.Codec} / {g.Key.Label}: {g.Average(o => o.EstSizeGb):0.00} {results[0].SizeUnit}, score {g.Average(o => o.Score):0.0}/10");
        }
        return results;
    }

    public static readonly string[] VideoExtensions =
        { ".mkv", ".mp4", ".avi", ".mov", ".ts", ".m2ts", ".wmv", ".webm", ".m4v", ".mpg", ".mpeg" };

    public static List<string> Collect(IEnumerable<string> inputs)
    {
        var files = new List<string>();
        foreach (var i in inputs)
        {
            if (Directory.Exists(i))
                files.AddRange(Directory.EnumerateFiles(i, "*", new EnumerationOptions { RecurseSubdirectories = true, IgnoreInaccessible = true })
                    .Where(f => VideoExtensions.Contains(Path.GetExtension(f).ToLowerInvariant())).OrderBy(f => f));
            else if (File.Exists(i)) files.Add(i);
        }
        return files;
    }
}
