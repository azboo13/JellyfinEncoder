using System.Globalization;
using System.Text.RegularExpressions;

namespace EncodeOptimizer;

/// <summary>
/// For each codec finds three options at the user's size budget:
///   Best quality - slow preset, lowest CRF whose projected file still fits the size budget.
///   Best size    - slow preset, highest CRF that still scores at least MinScore (smallest file).
///   Fastest      - fast preset, CRF chosen to fit the same size budget.
///
/// Scene awareness: CRF modes already spend bits per frame/scene (x265 CU-tree, AQ and scenecut; SVT-AV1
/// mode decision). To make the test representative the tool first scans the whole film for scene
/// complexity, tests one sample from each complexity band (so easy and hard scenes both count toward the size
/// estimate) and adds the single hardest scene as a stress sample that guards the quality score.
/// </summary>
public sealed class Optimizer
{
    private const double Overhead = 0.01;               // container/mux overhead
    private const double LowBppThreshold = 0.08;        // bits per pixel per frame below which x265 uses aq-mode 3
    private static readonly int[] WidthLadder = { 3840, 2560, 1920, 1600, 1280, 1024, 854 };   // downscale steps (width)

    private readonly Settings _s;
    private readonly Action<string> _log;
    private readonly Action<double> _progress;
    private readonly CancellationToken _ct;
    private double _ticks, _tickTotal = 1;

    public Optimizer(Settings s, Action<string> log, Action<double> progress, CancellationToken ct)
    {
        _s = s; _log = log; _progress = progress; _ct = ct;
    }

    private sealed class Ctx
    {
        public VideoInfo Info = null!;
        public string Metric = "ssim";
        public string Tmp = "";
        public List<string> Refs = new();          // first SizeCount = size samples, optional last = stress sample
        public int SizeCount;
        public bool HasStress;
        public int RefW, RefH, SampleSeconds;
        public double Dur, Fps, AudioKbps, UnitBytes, BudgetKbps;
        public CropRect? Crop;
        public bool Deinterlace;
        public List<AudioPlan> Audio = new();

        /// <summary>Bits per pixel per frame the budget allows at encode width w (0 = the source's own size).</summary>
        public double Bpp(int w)
        {
            double ww = w > 0 ? w : RefW;
            double hh = w > 0 ? ScaledHeight(w) : RefH;
            return BudgetKbps * 1000 / (ww * hh * Math.Max(1, Fps));
        }
        public bool Aq3(int w) => Bpp(w) < LowBppThreshold;
        public int ScaledHeight(int w) => (int)(Math.Round(RefH * (double)w / RefW / 2) * 2);
    }

    private sealed class EncodeStat
    {
        public double Kbps;
        public double Seconds;
        public List<string> Files = new();
        public string? StressFile;
    }

    private sealed class CodecState
    {
        public CodecSpec Spec = null!;
        public Dictionary<(string, double, int), EncodeStat> Enc = new();
        public Dictionary<(string, double, int), (double Mean, double Worst)> Met = new();
    }

    private void Tick() { _ticks++; _progress(Math.Min(0.97, _ticks / _tickTotal)); }

    // ---------------------------------------------------------------- main
    public FileResult Run(string path)
    {
        _log($"=== {Path.GetFileName(path)} ===");
        _log($"  ffmpeg: {(Bin.Bundled ? Bin.Ffmpeg : "from PATH")}  {Ff.VersionLine()}");
        Ff.RequireEncoders(_s.UseX265, _s.UseAv1);          // clear message now, not a cryptic failure later
        var info = Ff.Probe(path, _ct);
        double dur = info.DurationSeconds;
        if (dur < 20) throw new InvalidOperationException("The video is too short to analyze (needs at least 20 seconds).");
        _log($"  {info.Width}x{info.Height} @ {info.Fps} fps, {info.Codec}, {info.PixFmt}, {dur / 60:0.#} min" +
             (info.Hdr ? ", HDR" : "") + (info.Interlaced ? ", interlaced" : ""));
        if (info.Hdr)
            _log(info.X265MasterDisplay != null || info.MaxCll != null
                ? "  HDR10 mastering metadata found and will be copied into the ffmpeg commands."
                : "  HDR source: no static metadata found in the first frame (HLG sources normally have none).");

        string metric = Ff.HasFilter("libvmaf") ? "vmaf" : "ssim";
        if (info.Hdr && metric == "vmaf") { metric = "ssim"; _log("  HDR source: using SSIM (the standard VMAF model is built for SDR)."); }
        _log($"  Quality metric: {metric.ToUpperInvariant()}");

        var crop = Ff.DetectCrop(info, _ct);
        var vfParts = new List<string>();
        if (crop != null) { vfParts.Add($"crop={crop.W}:{crop.H}:{crop.X}:{crop.Y}"); _log($"  Crop: {crop.W}x{crop.H} at {crop.X},{crop.Y}"); }
        if (info.Interlaced) { vfParts.Add("yadif"); _log("  Interlaced: samples are deinterlaced with yadif."); }
        string? vf = vfParts.Count > 0 ? string.Join(",", vfParts) : null;

        // ---- audio + size budget
        var advice = new List<string>();
        var audioPlans = new List<AudioPlan>();
        double audioKbps = 0;
        foreach (var t in info.Audio.Take(_s.AudioTracks))
        {
            var plan = PlanAudio(t);
            advice.Add(plan.Text); audioKbps += plan.Kbps; audioPlans.Add(plan);
        }
        double unit = _s.Gib ? 1024.0 * 1024 * 1024 : 1e9;
        double videoBytes = _s.SizeGb * unit * (1 - Overhead) - audioKbps * 1000 / 8 * dur;
        if (videoBytes <= 0) throw new InvalidOperationException("The size target is too small for this video's audio.");
        double budgetKbps = videoBytes * 8 / 1000 / dur;
        string unitName = _s.Gib ? "GiB" : "GB";
        _log($"  Budget: {Fmt.N(_s.SizeGb)} {unitName} -> video {budgetKbps:0} kbps (audio {audioKbps:0} kbps)");

        // ---- sample plan
        int sampleSec = Math.Max(2, Math.Min(_s.SampleSeconds, (int)(dur / 4)));
        int n = Math.Max(1, Math.Min(_s.Samples, (int)(dur / (sampleSec * 2))));
        if (_s.Quick) { n = Math.Min(n, 2); sampleSec = Math.Min(sampleSec, 4); }

        var codecs = new List<CodecSpec>();
        if (_s.UseX265) codecs.Add(CodecSpec.X265(_s.Quick));
        int grain = _s.UseAv1 ? Math.Clamp(_s.FilmGrain, 0, 50) : 0;
        SvtCaps? caps = null;
        if (_s.UseAv1)
        {
            _log("  Checking which SVT-AV1 features your ffmpeg supports...");
            caps = Ff.DetectSvtAv1(_ct);
            _log("  " + caps.Describe(_s.Av1Texture));
            codecs.Add(CodecSpec.Av1(_s.Quick, grain, _s.FilmGrainDenoise, caps, _s.Av1Texture));
        }
        if (grain > 0)
            _log($"  AV1 film grain synthesis is ON for this analysis (level {grain}, denoise {(_s.FilmGrainDenoise ? "on" : "off")}), as requested.");
        if (codecs.Count == 0) throw new InvalidOperationException("Select at least one codec.");
        _ticks = 0;

        var result = new FileResult
        {
            File = path, Info = info, Metric = metric, Crop = crop, Deinterlace = info.Interlaced,
            BudgetVideoKbps = Math.Round(budgetKbps), SizeUnit = unitName, AudioAdvice = advice,
            IncludeHandBrake = _s.IncludeHandBrake, FilmGrainLevel = grain,
            AllowDownscale = _s.AllowDownscale, MinWidth = _s.MinWidth,
            Av1Info = caps?.Describe(_s.Av1Texture) ?? ""
        };

        var tmpDir = Directory.CreateTempSubdirectory("srip_opt_");
        try
        {
            var (starts, stress, summary, hardestAt, medianAt) = PickSamples(path, info, vf, n, sampleSec, tmpDir.FullName);
            result.SceneSummary = summary;
            result.HardestSceneStartSeconds = hardestAt;
            result.MedianSceneStartSeconds = medianAt;
            _tickTotal = codecs.Count * starts.Count * 22.0;

            var c = new Ctx
            {
                Info = info, Metric = metric, Tmp = tmpDir.FullName, RefW = crop?.W ?? info.Width,
                RefH = crop?.H ?? info.Height, SizeCount = n, HasStress = stress, SampleSeconds = sampleSec,
                Dur = dur, Fps = info.Fps, AudioKbps = audioKbps, UnitBytes = unit, BudgetKbps = budgetKbps,
                Crop = crop, Deinterlace = info.Interlaced, Audio = audioPlans
            };

            _log($"Cutting {starts.Count} lossless reference sample(s) of {sampleSec}s" + (stress ? " (the last one is the hardest scene)..." : "..."));
            for (int i = 0; i < starts.Count; i++)
            {
                string refPath = Path.Combine(c.Tmp, $"ref{i}.mkv");
                Ff.ExtractReference(path, starts[i], sampleSec, vf, refPath, _ct);
                c.Refs.Add(refPath);
            }

            foreach (var spec in codecs)
                result.Options.AddRange(RunCodec(c, new CodecState { Spec = spec }));
        }
        finally
        {
            try { tmpDir.Delete(true); } catch { /* best effort */ }
        }

        _progress(1.0);
        return result;
    }

    /// <summary>
    /// Scans the film in k windows, ranks them by a fast probe encode, then takes the median window of each of
    /// n equal-sized complexity bands. The hardest window becomes an extra stress sample when not already chosen.
    /// </summary>
    private (List<double> Starts, bool Stress, string Summary, double? Hardest, double? Median) PickSamples(string path, VideoInfo info, string? vf,
                                                                           int n, int sampleSec, string tmp)
    {
        double dur = info.DurationSeconds;
        int k = Math.Min(Math.Max(n * 4, 12), (int)(dur / sampleSec));
        if (k < n + 1)
        {
            var even = new List<double>();
            for (int i = 0; i < n; i++) even.Add(Math.Max(0, dur * (i + 1) / (n + 1) - sampleSec / 2.0));
            return (even, false, "Short video: evenly spaced samples.", null, null);
        }

        _log($"Scanning {k} scenes across the film to choose representative samples...");
        var cand = new List<double>();
        var kb = new List<double>();
        for (int i = 0; i < k; i++)
        {
            double st = Math.Max(0, Math.Min(dur - sampleSec, dur * (i + 0.5) / k - sampleSec / 2.0));
            cand.Add(st);
            kb.Add(Ff.ProbeComplexity(path, st, sampleSec, vf, tmp, _ct));
        }

        var order = Enumerable.Range(0, k).OrderBy(i => kb[i]).ToList();
        var picks = new List<int>();
        for (int b = 0; b < n; b++)
        {
            int lo = b * k / n, hi = Math.Max(lo, (b + 1) * k / n - 1);
            picks.Add(order[(lo + hi) / 2]);
        }
        int hardest = order[k - 1];
        bool stress = !picks.Contains(hardest);
        var starts = picks.Select(i => cand[i]).ToList();
        if (stress) starts.Add(cand[hardest]);

        string summary = $"Scene complexity (probe bitrate): easiest {kb[order[0]]:0} kbps, median {kb[order[k / 2]]:0} kbps, " +
                         $"hardest {kb[hardest]:0} kbps. Samples: {n} across the complexity range" +
                         (stress ? " + the hardest scene as a stress test." : ".");
        _log("  " + summary);
        return (starts, stress, summary, cand[hardest], cand[order[k / 2]]);
    }

    // ----------------------------------------------------------- per codec
    private List<EncodeOption> RunCodec(Ctx c, CodecState st)
    {
        var spec = st.Spec;
        _log($"\n--- {spec.Name} ---");

        // 1) BEST QUALITY: lowest CRF that fits the size budget WITHOUT making the image soft (CRF stays at or below
        //    the ceiling). If it cannot fit at the source's own size and downscaling is allowed, step the width
        //    down (never up, never below MinWidth) until it fits.
        var widths = new List<int> { 0 };
        if (_s.AllowDownscale)
            widths.AddRange(WidthLadder.Where(x => x < c.RefW && x >= _s.MinWidth));
        int w = 0;
        double? crfQ = null;
        foreach (var ww in widths)
        {
            if (ww > 0) _log($"  Does not fit without softening, trying {ww}x{c.ScaledHeight(ww)}...");
            crfQ = SolveBudget(c, st, spec.QualityPreset, ww, spec.CrfCeiling);
            if (crfQ != null) { w = ww; break; }
        }
        string qNote = "";
        if (crfQ == null)
        {
            w = widths[^1];
            crfQ = spec.CrfCeiling;
            string sizeText = w > 0 ? $"{w}x{c.ScaledHeight(w)} (the smallest size allowed)" : $"{c.RefW}x{c.RefH}";
            qNote = $"The size budget is too tight for {sizeText}. CRF is held at {Fmt.N(spec.CrfCeiling)} to avoid a soft image, so the file will be larger than the budget." +
                    (_s.AllowDownscale ? " Lower the minimum width or raise the size budget." : " Turn on downscaling to fit the budget.");
        }
        else if (w > 0) qNote = $"Downscaled to {w}x{c.ScaledHeight(w)} so the size budget fits without a soft image.";

        var list = new List<EncodeOption>();
        _log("  Measuring Best quality...");
        var best = MakeOption(c, st, "Best quality", spec.QualityPreset, crfQ.Value, w, qNote);
        list.Add(best);

        // 2) BEST SIZE: highest CRF whose mean score >= MinScore and whose hardest scene is not far below it.
        double crfS = crfQ.Value;
        string sNote = "";
        if (GoodEnough(best.Score, best.WorstScene))
        {
            _log($"  Searching for the smallest file that still scores {Fmt.N(_s.MinScore)}/10...");
            crfS = SolveScore(c, st, spec.QualityPreset, w, crfQ.Value, spec.CrfMax);
            if (crfS <= crfQ.Value) sNote = "Quality is already near the minimum score at this size.";
        }
        else sNote = $"The size budget already scores below {Fmt.N(_s.MinScore)}/10 (or the hardest scene does), so this equals Best quality.";
        list.Add(MakeOption(c, st, "Best size", spec.QualityPreset, crfS, w, sNote));

        // 3) FASTEST: fast preset, CRF chosen to fit the same size budget.
        _log("  Finding settings for the fastest preset...");
        double? crfF = SolveBudget(c, st, spec.FastPreset, w, spec.CrfCeiling);
        string fNote = "";
        if (crfF == null)
        {
            crfF = spec.CrfCeiling;
            fNote = $"The fast preset is less efficient: at CRF {Fmt.N(spec.CrfCeiling)} (held to avoid a soft image) the file is larger than the budget.";
        }
        list.Add(MakeOption(c, st, "Fastest", spec.FastPreset, crfF.Value, w, fNote));

        // 4) SMALLEST 10/10: the highest CRF that still scores 10/10 (visually identical to the original).
        //    It ignores the size budget and always uses the source's own size, because a smaller picture cannot score 10/10.
        _log("  Searching for the smallest file that still scores 10/10...");
        bool budgetIsTransparent = w == 0 && best.Score >= 10.0 && best.WorstScene >= 9.0;
        var (crfT, tNote) = SolveTransparent(c, st, spec.QualityPreset, w == 0 ? crfQ : null, budgetIsTransparent);
        list.Add(MakeOption(c, st, "Smallest 10/10", spec.QualityPreset, crfT, 0, tNote));

        foreach (var o in list)
            _log($"  {o.Label,-15} CRF {Fmt.N(o.Crf),-5} preset {o.Preset,-8} score {o.Score:0.0}/10 (worst scene {o.WorstScene:0.0})  ~{o.EstSizeGb:0.00} with audio, ~{o.EstNoAudioGb:0.00} without  {o.SpeedX:0.00}x realtime");
        return list;
    }

    /// <summary>10/10 means a mean score of 10 and no sampled scene (including the hardest) below 9.</summary>
    private static bool IsTransparent(Ctx c, (double Mean, double Worst) q) =>
        Scoring.ToScore(c.Metric, q.Mean) >= 10.0 && Scoring.ToScore(c.Metric, q.Worst) >= 9.0;

    /// <summary>
    /// Highest CRF that still scores 10/10 at the source's own size. When the budget CRF is already known to pass (or
    /// fail) at the source size, that narrows the search and reuses the encodes already done.
    /// </summary>
    private (double Crf, string Note) SolveTransparent(Ctx c, CodecState st, string preset, double? budgetCrf, bool budgetPasses)
    {
        var spec = st.Spec;
        double lo = spec.CrfTransparentMin, hi = spec.CrfMax;
        bool loPasses = false;
        if (budgetCrf != null)
        {
            if (budgetPasses) { lo = budgetCrf.Value; loPasses = true; }
            else hi = Math.Min(hi, budgetCrf.Value);
        }
        if (!loPasses && !IsTransparent(c, Quality(c, st, preset, lo, 0)))
            return (lo, $"10/10 was not reached even at CRF {Fmt.N(lo)} (the lowest tried), so this is the closest this tool tested. " +
                        "Very grainy or noisy sources can need an impractically large file.");
        while (hi - lo > 1)
        {
            double mid = Math.Round((lo + hi) / 2);
            if (mid <= lo || mid >= hi) break;
            var q = Quality(c, st, preset, mid, 0);
            bool ok = IsTransparent(c, q);
            _log($"    CRF {Fmt.N(mid)}: score {Scoring.ToScore(c.Metric, q.Mean):0.0}/10 (worst scene {Scoring.ToScore(c.Metric, q.Worst):0.0}) {(ok ? "passes" : "too low")}");
            if (ok) lo = mid; else hi = mid;
        }
        return (lo, "Ignores the size budget: the highest CRF that still scores 10/10 (mean 10, no scene below 9), always at the source size.");
    }

    private bool GoodEnough(double meanScore, double worstScore) =>
        meanScore >= _s.MinScore && worstScore >= _s.MinScore - 2.0;

    // ---------------------------------------------------- encode + measure
    private EncodeStat Encode(Ctx c, CodecState st, string preset, double crf, int w)
    {
        crf = Math.Round(crf, 2);
        var key = (preset, crf, w);
        if (st.Enc.TryGetValue(key, out var cached)) return cached;

        var stat = new EncodeStat();
        long bytes = 0;
        bool aq3 = st.Spec.Kind == CodecKind.X265 && c.Aq3(w);
        for (int i = 0; i < c.SizeCount; i++)
        {
            _ct.ThrowIfCancellationRequested();
            string outPath = Path.Combine(c.Tmp, $"{st.Spec.Key}_{i}_{preset}_{crf.ToString(CultureInfo.InvariantCulture)}_{w}.mkv");
            stat.Seconds += Ff.EncodeSample(c.Refs[i], st.Spec, c.Info, preset, crf, aq3, w, outPath, _ct);
            bytes += new FileInfo(outPath).Length;
            stat.Files.Add(outPath);
            Tick();
        }
        stat.Kbps = bytes * 8 / 1000.0 / (c.SizeCount * c.SampleSeconds);
        _log($"    {(w > 0 ? w + "x" + c.ScaledHeight(w) : c.RefW + "x" + c.RefH)} {st.Spec.Key} preset {preset} CRF {Fmt.N(crf)}: ~{stat.Kbps:0} kbps");
        st.Enc[key] = stat;
        return stat;
    }

    private (double Mean, double Worst) Quality(Ctx c, CodecState st, string preset, double crf, int w)
    {
        crf = Math.Round(crf, 2);
        var key = (preset, crf, w);
        if (st.Met.TryGetValue(key, out var cached)) return cached;
        var stat = Encode(c, st, preset, crf, w);

        // lazily encode the stress sample (it is not part of the size estimate)
        if (c.HasStress && stat.StressFile == null)
        {
            _ct.ThrowIfCancellationRequested();
            bool aq3 = st.Spec.Kind == CodecKind.X265 && c.Aq3(w);
            string outPath = Path.Combine(c.Tmp, $"{st.Spec.Key}_stress_{preset}_{crf.ToString(CultureInfo.InvariantCulture)}_{w}.mkv");
            Ff.EncodeSample(c.Refs[c.SizeCount], st.Spec, c.Info, preset, crf, aq3, w, outPath, _ct);
            stat.StressFile = outPath;
            Tick();
        }

        var up = w > 0 ? ((int W, int H)?)(c.RefW, c.RefH) : null;
        var means = new List<double>();
        for (int i = 0; i < stat.Files.Count; i++)
        {
            _ct.ThrowIfCancellationRequested();
            means.Add(Ff.Measure(c.Refs[i], stat.Files[i], c.Metric, c.Tmp, up, _ct));
        }
        double worst = means.Min();
        if (stat.StressFile != null)
            worst = Math.Min(worst, Ff.Measure(c.Refs[c.SizeCount], stat.StressFile, c.Metric, c.Tmp, up, _ct));

        var res = (means.Average(), worst);
        st.Met[key] = res;
        return res;
    }

    private EncodeOption MakeOption(Ctx c, CodecState st, string label, string preset, double crf, int w, string note)
    {
        crf = Math.Round(crf, 2);
        var stat = Encode(c, st, preset, crf, w);
        var q = Quality(c, st, preset, crf, w);
        bool aq3 = st.Spec.Kind == CodecKind.X265 && c.Aq3(w);
        int outH = w > 0 ? c.ScaledHeight(w) : 0;
        double speed = c.SizeCount * c.SampleSeconds / Math.Max(0.01, stat.Seconds);
        double videoBytes = stat.Kbps * 1000 / 8 * c.Dur;
        double audioBytes = c.AudioKbps * 1000 / 8 * c.Dur;
        double totalBytes = (videoBytes + audioBytes) / (1 - Overhead);     // with audio, incl. container overhead
        double noAudioBytes = totalBytes - audioBytes;                       // video + container overhead only
        string movie = Path.GetFileNameWithoutExtension(c.Info.File);
        string slug = Regex.Replace(label.ToLowerInvariant(), "[^a-z0-9]+", "-").Trim('-');
        string outName = $"{movie}.{st.Spec.Key}-{slug}.mkv";
        var hb = HandBrake.Options(st.Spec, preset, crf, c.Info, c.Crop, c.Deinterlace, w, outH, aq3, c.Audio);
        if (st.Spec.Kind == CodecKind.Av1 && st.Spec.FilmGrain > 0)
            note = (note.Length > 0 ? note + " " : "") +
                   "Film grain synthesis is ON: the score compares against the original's real grain, so synthetic grain scores lower than it may look." +
                   (label == "Fastest" ? " The fastest preset is limited to 6 because SVT-AV1 warns that film grain at higher presets is very slow." : "");
        return new EncodeOption
        {
            Label = label, Codec = st.Spec.Name, Preset = preset, Crf = crf,
            OutWidth = w > 0 ? w : null, OutHeight = w > 0 ? outH : null,
            Score = Scoring.ToScore(c.Metric, q.Mean), WorstScene = Scoring.ToScore(c.Metric, q.Worst),
            RawMetric = Math.Round(q.Mean, 3), EstSizeGb = Math.Round(totalBytes / c.UnitBytes, 2),
            EstNoAudioGb = Math.Round(noAudioBytes / c.UnitBytes, 2),
            EstVideoGb = Math.Round(videoBytes / c.UnitBytes, 2),
            EstAudioGb = Math.Round(audioBytes / c.UnitBytes, 2),
            VideoKbps = Math.Round(stat.Kbps), SpeedX = Math.Round(speed, 2),
            EstEncodeHours = c.Dur / speed / 3600,
            FfmpegCommand = st.Spec.FfmpegCommand(c.Info, preset, crf, w, c.Crop, c.Deinterlace, aq3, c.Audio, outName),
            HandBrakeOptions = hb,
            HandBrakeCommand = HandBrake.Command(c.Info.File, outName, hb),
            PresetName = $"{movie} - {st.Spec.Name} {label}",
            Tuning = st.Spec.Describe(c.Info, aq3),
            Note = note
        };
    }

    // -------------------------------------------------------------- solvers
    private double? SolveBudget(Ctx c, CodecState st, string preset, int w, double crfMax) =>
        SolveCrf(crf => Encode(c, st, preset, crf, w).Kbps, c.BudgetKbps, st.Spec.CrfMin, crfMax,
                 st.Spec.CrfStart, st.Spec.Step, st.Spec.Octave, 0.03);

    /// <summary>Lowest CRF whose bitrate fits the budget (within tol below it); null if even cmax is too big.</summary>
    public static double? SolveCrf(Func<double, double> kbpsOf, double budget, double cmin, double cmax,
                                   double start, double step, double octave, double tol)
    {
        var pts = new SortedDictionary<double, double>();
        double R(double v) => Math.Round(Math.Round(Math.Min(Math.Max(v, cmin), cmax) / step) * step, 2);
        double c = R(start);
        for (int iter = 0; iter < 8; iter++)
        {
            if (!pts.ContainsKey(c)) pts[c] = kbpsOf(c);
            double k = pts[c];
            if (k <= budget && k >= budget * (1 - tol)) return c;
            if (c >= cmax && k > budget) return null;
            if (c <= cmin && k <= budget) return c;

            var fit = pts.Where(p => p.Value <= budget).Select(p => p.Key).ToList();
            var over = pts.Where(p => p.Value > budget).Select(p => p.Key).ToList();
            double next;
            if (fit.Count > 0 && over.Count > 0 && over.Max() < fit.Min())
            {
                double lo = over.Max(), hi = fit.Min();
                if (hi - lo <= step + 1e-9) return hi;
                double kl = Math.Log(pts[lo]), kh = Math.Log(pts[hi]);
                next = kl != kh ? lo + (kl - Math.Log(budget)) / (kl - kh) * (hi - lo) : (lo + hi) / 2;
                next = Math.Max(lo + step, Math.Min(next, hi - step));
            }
            else
            {
                next = c + octave * Math.Log2(k / budget);   // bitrate roughly halves every +octave CRF
            }
            c = R(next);
        }
        var fits = pts.Where(p => p.Value <= budget).Select(p => p.Key).ToList();
        return fits.Count > 0 ? fits.Min() : null;
    }

    /// <summary>Highest CRF (searched in whole steps) that still passes the quality floor.</summary>
    private double SolveScore(Ctx c, CodecState st, string preset, int w, double goodCrf, double cmax)
    {
        double lo = goodCrf, hi = cmax;
        while (hi - lo > 1)
        {
            double mid = Math.Round((lo + hi) / 2);
            if (mid <= lo || mid >= hi) break;
            var q = Quality(c, st, preset, mid, w);
            double mean = Scoring.ToScore(c.Metric, q.Mean), worst = Scoring.ToScore(c.Metric, q.Worst);
            _log($"    CRF {Fmt.N(mid)}: score {mean:0.0}/10 (worst scene {worst:0.0})");
            if (GoodEnough(mean, worst)) lo = mid; else hi = mid;
        }
        return lo;
    }

    // ---------------------------------------------------------------- audio
    private static AudioPlan PlanAudio(AudioInfo a)
    {
        int target = a.Channels switch { 1 => 64, 2 => 128, 6 => 320, 8 => 448, _ => 64 * a.Channels };
        bool lossless = (a.Codec is "truehd" or "flac" or "dts" or "pcm_s16le" or "pcm_s24le") && (a.BitrateKbps ?? 0) > 700;
        if (lossless)
            return new AudioPlan($"{a.Lang}: {a.Codec} {a.Channels}ch lossless - re-encode to AAC ~{target} kbps", target, false);
        int kbps = a.BitrateKbps ?? target;
        return new AudioPlan($"{a.Lang}: {a.Codec} {a.Channels}ch {kbps} kbps - pass through (copy)", kbps, true);
    }
}
