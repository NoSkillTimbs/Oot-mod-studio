namespace OotModStudio.Sound.Audio;

/// DSP-ADPCM encoding (the inverse of <see cref="DspAdpcm.Decode"/>): 8-byte frames of 14 samples, a header byte
/// (coefficient pair, scale exponent), then 14 signed 4-bit residuals. Managed and self-contained.
///
/// The 8 coefficient pairs are fitted to the sound: each frame's own best 2nd-order predictor (least squares over its
/// 14 samples), then 8 pairs by weighted k-means over those, in the decoder's 11-bit fixed point. Each frame is then
/// encoded with the pair and scale that give the smallest error, simulating the decoder exactly (its history carries
/// on from the decoded samples, so errors don't build up).
public static class DspAdpcmEncoder
{
    public sealed record Channel(short[] Coefs, byte[] Data, int Samples, byte FirstHeader);

    /// One channel's samples encoded.
    public static Channel Encode(ReadOnlySpan<short> pcm)
    {
        var coefs = FitCoefficients(pcm);
        int frames = (pcm.Length + 13) / 14;
        var data = new byte[frames * 8];
        int h1 = 0, h2 = 0;
        Span<int> x = stackalloc int[14];
        Span<int> bestNib = stackalloc int[14];
        Span<int> nib = stackalloc int[14];
        for (int f = 0; f < frames; f++)
        {
            int n0 = f * 14;
            for (int k = 0; k < 14; k++) x[k] = n0 + k < pcm.Length ? pcm[n0 + k] : 0;
            long bestErr = long.MaxValue; int bestCi = 0, bestS = 0, bh1 = h1, bh2 = h2;
            for (int ci = 0; ci < 8; ci++)
            {
                int c1 = coefs[2 * ci], c2 = coefs[2 * ci + 1];
                // the scale the first-pass residual needs, then its neighbours
                int maxRes = 0, p1 = h1, p2 = h2;
                for (int k = 0; k < 14; k++)
                {
                    int pred = (c1 * p1 + c2 * p2 + 1024) >> 11;
                    maxRes = Math.Max(maxRes, Math.Abs(x[k] - pred));
                    p2 = p1; p1 = x[k];
                }
                int s0 = 0;
                while (s0 < 12 && (maxRes >> s0) > 7) s0++;
                for (int s = Math.Max(0, s0 - 1); s <= Math.Min(12, s0 + 1); s++)
                {
                    long err = Simulate(x, c1, c2, s, h1, h2, nib, out int e1, out int e2);
                    if (err < bestErr)
                    {
                        bestErr = err; bestCi = ci; bestS = s; bh1 = e1; bh2 = e2;
                        nib.CopyTo(bestNib);
                    }
                }
            }
            int o = f * 8;
            data[o] = (byte)((bestCi << 4) | bestS);
            for (int k = 0; k < 14; k += 2)
                data[o + 1 + k / 2] = (byte)(((bestNib[k] & 0xF) << 4) | (bestNib[k + 1] & 0xF));
            h1 = bh1; h2 = bh2;
        }
        return new Channel(coefs, data, pcm.Length, data.Length > 0 ? data[0] : (byte)0);
    }

    /// Encodes a frame as the decoder would play it back; returns the squared error and the decoder's history after it.
    static long Simulate(ReadOnlySpan<int> x, int c1, int c2, int s, int h1, int h2, Span<int> nib, out int o1, out int o2)
    {
        long err = 0;
        int scale = 1 << s;
        for (int k = 0; k < 14; k++)
        {
            int pred = c1 * h1 + c2 * h2 + 1024;           // the decoder's sum before >> 11
            // nib * scale << 11 ≈ x << 11 - pred
            double want = ((x[k] << 11) - pred) / (double)(scale << 11);
            int n = (int)Math.Round(want, MidpointRounding.AwayFromZero);
            n = Math.Clamp(n, -8, 7);
            int v = Math.Clamp((((n * scale) << 11) + pred) >> 11, short.MinValue, short.MaxValue);
            nib[k] = n;
            long d = x[k] - v;
            err += d * d;
            h2 = h1; h1 = v;
        }
        o1 = h1; o2 = h2;
        return err;
    }

    /// 8 coefficient pairs (16 shorts, c1 c2 per pair) for the sound, 11-bit fixed point.
    public static short[] FitCoefficients(ReadOnlySpan<short> pcm)
    {
        // per frame: the least-squares (c1, c2) and the frame's energy as its weight
        var pts = new List<(double A, double B, double W)>();
        int frames = (pcm.Length + 13) / 14;
        for (int f = 0; f < frames; f++)
        {
            double r11 = 0, r22 = 0, r12 = 0, r01 = 0, r02 = 0, energy = 0;
            for (int k = 0; k < 14; k++)
            {
                int n = f * 14 + k;
                if (n >= pcm.Length) break;
                double x0 = pcm[n], x1 = n >= 1 ? pcm[n - 1] : 0, x2 = n >= 2 ? pcm[n - 2] : 0;
                r11 += x1 * x1; r22 += x2 * x2; r12 += x1 * x2; r01 += x0 * x1; r02 += x0 * x2; energy += x0 * x0;
            }
            if (energy < 1) continue;
            double det = r11 * r22 - r12 * r12;
            double a, b;
            if (Math.Abs(det) > 1e-6 * (r11 * r22 + 1)) { a = (r01 * r22 - r02 * r12) / det; b = (r02 * r11 - r01 * r12) / det; }
            else if (r11 > 0) { a = r01 / r11; b = 0; }
            else continue;
            a = Math.Clamp(a, -15.9, 15.9); b = Math.Clamp(b, -15.9, 15.9);
            pts.Add((a, b, Math.Log(1 + energy)));
        }
        // starting points: the usual fixed pairs (flat, first-order, typical voice/music predictors)
        double[][] centres =
        [
            [0, 0], [1, 0], [2, -1], [1.8, -0.85], [1.5, -0.6], [0.9, 0], [1.95, -0.97], [1.2, -0.3],
        ];
        for (int iter = 0; iter < 20 && pts.Count > 0; iter++)
        {
            var sum = new double[8, 3];
            foreach (var (a, b, w) in pts)
            {
                int best = 0; double bd = double.MaxValue;
                for (int c = 0; c < 8; c++) { double d = (a - centres[c][0]) * (a - centres[c][0]) + (b - centres[c][1]) * (b - centres[c][1]); if (d < bd) { bd = d; best = c; } }
                sum[best, 0] += a * w; sum[best, 1] += b * w; sum[best, 2] += w;
            }
            for (int c = 1; c < 8; c++)          // pair 0 stays (0, 0): a frame after silence or a click always has a fit
                if (sum[c, 2] > 0) centres[c] = [sum[c, 0] / sum[c, 2], sum[c, 1] / sum[c, 2]];
        }
        var r = new short[16];
        for (int c = 0; c < 8; c++)
        {
            r[2 * c] = (short)Math.Clamp(Math.Round(centres[c][0] * 2048), short.MinValue, short.MaxValue);
            r[2 * c + 1] = (short)Math.Clamp(Math.Round(centres[c][1] * 2048), short.MinValue, short.MaxValue);
        }
        return r;
    }

    /// The decoder's state at sample <paramref name="at"/> (a loop start): the frame header there and the two decoded
    /// samples before it, from the encoded data.
    public static (byte Header, short H1, short H2) ContextAt(Channel ch, int at)
    {
        if (at <= 0) return (ch.FirstHeader, 0, 0);
        var pcm = DecodeChannel(ch.Coefs, ch.Data, Math.Min(at, ch.Samples));
        int frame = at / 14;
        byte header = frame * 8 < ch.Data.Length ? ch.Data[frame * 8] : (byte)0;
        return (header, pcm.Length >= 1 ? pcm[^1] : (short)0, pcm.Length >= 2 ? pcm[^2] : (short)0);
    }

    /// One channel decoded (the same arithmetic as <see cref="DspAdpcm.Decode"/>).
    public static short[] DecodeChannel(short[] coef, byte[] data, int samples)
    {
        var pcm = new short[samples];
        int h1 = 0, h2 = 0;
        for (int s = 0; s < samples; s++)
        {
            int fo = s / 14 * 8, k = s % 14;
            int ps = data[fo], scale = 1 << (ps & 0xF), ci = (ps >> 4) & 7;
            int by = data[fo + 1 + k / 2];
            int nib = (k & 1) == 0 ? by >> 4 : by & 0xF;
            if (nib >= 8) nib -= 16;
            int v = Math.Clamp((((nib * scale) << 11) + 1024 + coef[2 * ci] * h1 + coef[2 * ci + 1] * h2) >> 11, short.MinValue, short.MaxValue);
            h2 = h1; h1 = v;
            pcm[s] = (short)v;
        }
        return pcm;
    }
}
