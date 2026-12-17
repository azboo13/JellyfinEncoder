namespace EncodeOptimizer;

/// <summary>
/// Maps a raw metric (VMAF 0-100, or SSIM 0-1) to a 1-10 score.
/// 10 = visually indistinguishable from the original, 1 = badly degraded.
/// The anchor points are a practical rule of thumb, not an industry standard.
/// </summary>
public static class Scoring
{
    private static readonly (double Metric, double Score)[] Vmaf =
    {
        (40, 1), (55, 2), (65, 3), (73, 4), (80, 5), (85, 6), (89, 7), (92.5, 8), (95.5, 9), (98, 10)
    };

    private static readonly (double Metric, double Score)[] Ssim =
    {
        (0.80, 1), (0.86, 2), (0.90, 3), (0.93, 4), (0.95, 5), (0.965, 6), (0.975, 7), (0.983, 8), (0.990, 9), (0.996, 10)
    };

    public static double ToScore(string metric, double value)
    {
        var t = metric == "vmaf" ? Vmaf : Ssim;
        if (value <= t[0].Metric) return 1;
        if (value >= t[^1].Metric) return 10;
        for (int i = 1; i < t.Length; i++)
        {
            if (value <= t[i].Metric)
            {
                double f = (value - t[i - 1].Metric) / (t[i].Metric - t[i - 1].Metric);
                return Math.Round(t[i - 1].Score + f * (t[i].Score - t[i - 1].Score), 1);
            }
        }
        return 10;
    }

    public static string Describe(double s) =>
        s >= 9.5 ? "visually identical" :
        s >= 8.5 ? "excellent" :
        s >= 7.0 ? "good" :
        s >= 5.5 ? "noticeable softening" :
        s >= 4.0 ? "clearly degraded" : "poor";
}
