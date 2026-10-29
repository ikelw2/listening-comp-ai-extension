namespace LComp.Api.Services;

/// <summary>
/// Estimates a speaker's typical voice pitch from 8 kHz mono PCM, by autocorrelation over short
/// frames. Adult male voices typically sit around 85–155 Hz and female voices around 165–255 Hz.
/// </summary>
public static class VoicePitch
{
    public const int SampleRate = 8000;

    private const int Frame = SampleRate / 25;           // 40 ms
    private const int MinLag = SampleRate / 350;          // 350 Hz
    private const int MaxLag = SampleRate / 70;           // 70 Hz
    private const double VoicedCorrelation = 0.5;
    private const int MaxFrames = 2000;                   // enough for a stable median

    /// <summary>The median pitch, in Hz, of the voiced frames inside the given spans (in seconds); 0 if none.</summary>
    public static double MedianHz(short[] samples, IReadOnlyList<(double Start, double End)> spans)
    {
        var starts = spans
            .SelectMany(span =>
            {
                var from = (int)(span.Start * SampleRate);
                var to = Math.Min(samples.Length - Frame - MaxLag, (int)(span.End * SampleRate) - Frame);
                return Enumerable.Range(0, Math.Max(0, (to - from) / Frame)).Select(i => from + i * Frame);
            })
            .ToList();
        if (starts.Count > MaxFrames)
        {
            var step = (double)starts.Count / MaxFrames;
            starts = Enumerable.Range(0, MaxFrames).Select(i => starts[(int)(i * step)]).ToList();
        }

        var pitches = new List<double>();
        foreach (var start in starts)
        {
            if (Rms(samples, start, Frame) < 300) continue; // silence or very quiet
            var bestLag = 0;
            var best = 0.0;
            for (var lag = MinLag; lag <= MaxLag; lag++)
            {
                double xy = 0, xx = 0, yy = 0;
                for (var n = 0; n < Frame; n++)
                {
                    double x = samples[start + n], y = samples[start + n + lag];
                    xy += x * y;
                    xx += x * x;
                    yy += y * y;
                }
                var r = xx > 0 && yy > 0 ? xy / Math.Sqrt(xx * yy) : 0;
                if (r > best)
                {
                    best = r;
                    bestLag = lag;
                }
            }
            if (best >= VoicedCorrelation) pitches.Add((double)SampleRate / bestLag);
        }

        if (pitches.Count == 0) return 0;
        pitches.Sort();
        return pitches[pitches.Count / 2];
    }

    private static double Rms(short[] s, int start, int length)
    {
        double sum = 0;
        for (var i = start; i < start + length; i++) sum += (double)s[i] * s[i];
        return Math.Sqrt(sum / length);
    }
}
