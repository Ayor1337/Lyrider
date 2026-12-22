namespace Lyrider.Services;

/// <summary>OKLab 颜色。L 与人眼感知的明暗一致，因此固定 L 就能控制背景上文字的对比度。</summary>
internal readonly record struct OkLab(float L, float A, float B)
{
    private static readonly float[] LinearFromByte = CreateLinearTable();

    public float Chroma => MathF.Sqrt(A * A + B * B);

    public static OkLab FromSrgb(byte red, byte green, byte blue)
    {
        var r = LinearFromByte[red];
        var g = LinearFromByte[green];
        var b = LinearFromByte[blue];
        var l = MathF.Cbrt(0.4122214708f * r + 0.5363325363f * g + 0.0514459929f * b);
        var m = MathF.Cbrt(0.2119034982f * r + 0.6806995451f * g + 0.1073969566f * b);
        var s = MathF.Cbrt(0.0883024619f * r + 0.2817188376f * g + 0.6299787005f * b);
        return new OkLab(
            0.2104542553f * l + 0.7936177850f * m - 0.0040720468f * s,
            1.9779984951f * l - 2.4285922050f * m + 0.4505937099f * s,
            0.0259040371f * l + 0.7827717662f * m - 0.8086757660f * s);
    }

    /// <summary>线性 sRGB，超出色域的分量由调用方截断。</summary>
    public (float R, float G, float B) ToLinearSrgb()
    {
        var l = L + 0.3963377774f * A + 0.2158037573f * B;
        var m = L - 0.1055613458f * A - 0.0638541728f * B;
        var s = L - 0.0894841775f * A - 1.2914855480f * B;
        l = l * l * l;
        m = m * m * m;
        s = s * s * s;
        return (
            4.0767416621f * l - 3.3077115913f * m + 0.2309699292f * s,
            -1.2684380046f * l + 2.6097574011f * m - 0.3413193965f * s,
            -0.0041960863f * l - 0.7034186147f * m + 1.7076147010f * s);
    }

    private static float[] CreateLinearTable()
    {
        var table = new float[256];
        for (var index = 0; index < table.Length; index++)
        {
            var value = index / 255f;
            table[index] = value <= 0.04045f ? value / 12.92f : MathF.Pow((value + 0.055f) / 1.055f, 2.4f);
        }

        return table;
    }
}

/// <summary>封面里的一个主色：色相（弧度）和彩度。明暗由主题决定，不取封面的。</summary>
internal readonly record struct PaletteTone(float Hue, float Chroma);

/// <summary>从封面提取的三个主色，按在封面中的分量排序。</summary>
internal sealed record ArtworkPalette(PaletteTone Primary, PaletteTone Secondary, PaletteTone Tertiary)
{
    private const int HueBins = 36;
    // 低于此彩度的像素视为灰色，不参与色相统计，避免压缩噪点决定颜色。
    private const float NeutralChroma = 0.012f;
    // 再鲜艳的像素也只按此彩度计权，避免一小块高饱和图案盖过大面积的主色。
    private const float WeightChromaLimit = 0.10f;
    private const float MinimumHueDistance = MathF.PI / 4;
    private const float MinimumPeakShare = 0.12f;
    private const float FallbackHueShift = MathF.PI / 7;
    private const float YellowHue = 105 * MathF.PI / 180;
    private const float FaintTintChroma = 0.05f;

    /// <param name="bgra">缩小后的封面像素，每像素 4 字节，忽略透明度。</param>
    public static ArtworkPalette FromPixels(ReadOnlySpan<byte> bgra)
    {
        Span<float> weights = stackalloc float[HueBins];
        Span<float> sumA = stackalloc float[HueBins];
        Span<float> sumB = stackalloc float[HueBins];
        var pixelCount = bgra.Length / 4;
        for (var offset = 0; offset + 3 < bgra.Length; offset += 4)
        {
            var color = OkLab.FromSrgb(bgra[offset + 2], bgra[offset + 1], bgra[offset]);
            var chroma = color.Chroma;
            if (chroma < NeutralChroma)
            {
                continue;
            }

            var weight = MathF.Min(chroma, WeightChromaLimit);
            var bin = (int)((MathF.Atan2(color.B, color.A) + MathF.PI) / MathF.Tau * HueBins) % HueBins;
            weights[bin] += weight;
            sumA[bin] += color.A * weight;
            sumB[bin] += color.B * weight;
        }

        Span<float> smoothed = stackalloc float[HueBins];
        for (var bin = 0; bin < HueBins; bin++)
        {
            smoothed[bin] = weights[bin] + 0.6f * (weights[Wrap(bin - 1)] + weights[Wrap(bin + 1)]);
        }

        var tones = new List<PaletteTone>(3);
        var strongest = 0f;
        while (tones.Count < 3)
        {
            var best = -1;
            for (var bin = 0; bin < HueBins; bin++)
            {
                if (smoothed[bin] > 0 && (best < 0 || smoothed[bin] > smoothed[best]))
                {
                    best = bin;
                }
            }

            if (best < 0 || smoothed[best] < strongest * MinimumPeakShare)
            {
                break;
            }

            strongest = MathF.Max(strongest, smoothed[best]);
            var tone = AverageAround(best, weights, sumA, sumB, pixelCount);
            if (!tones.Exists(existing => HueDistance(existing.Hue, tone.Hue) < MinimumHueDistance))
            {
                tones.Add(tone);
            }

            smoothed[best] = 0;
        }

        if (tones.Count == 0)
        {
            // 纯黑白封面：没有色相可取，渐变只剩明暗变化。
            return new ArtworkPalette(default, default, default);
        }

        // 单色封面用相邻色相补足，渐变仍有层次，又不会出现封面里没有的对比色。
        // 黄色往前偏就成了绿色，所以只往橙色方向补。
        var primary = tones[0];
        var isYellow = HueDistance(primary.Hue, YellowHue) < MathF.PI / 5;
        var secondary = tones.Count > 1 ? tones[1] : Shift(primary, isYellow ? -FallbackHueShift : FallbackHueShift);
        var tertiary = tones.Count > 2 ? tones[2] : Shift(primary, isYellow ? -FallbackHueShift / 2 : -FallbackHueShift);
        return new ArtworkPalette(primary, secondary, tertiary);
    }

    private static PaletteTone AverageAround(
        int bin,
        ReadOnlySpan<float> weights,
        ReadOnlySpan<float> sumA,
        ReadOnlySpan<float> sumB,
        int pixelCount)
    {
        float weight = 0, a = 0, b = 0;
        for (var delta = -1; delta <= 1; delta++)
        {
            var index = Wrap(bin + delta);
            weight += weights[index];
            a += sumA[index];
            b += sumB[index];
        }

        a /= weight;
        b /= weight;
        // 颜色只占封面一小部分时按占比减弱，让近乎黑白的封面保持克制。
        var coverage = weight / (pixelCount * WeightChromaLimit);
        var presence = MathF.Min(1, 0.35f + coverage * 4);
        // 近黑白封面的淡淡色调要略微放大，否则渐变看起来就是一片灰。
        var tint = FaintTintChroma * MathF.Min(1, coverage * 16);
        return new PaletteTone(MathF.Atan2(b, a), MathF.Max(MathF.Sqrt(a * a + b * b) * presence, tint));
    }

    private static PaletteTone Shift(PaletteTone tone, float angle) => new(tone.Hue + angle, tone.Chroma * 0.8f);

    private static float HueDistance(float first, float second)
    {
        var distance = MathF.Abs(first - second) % MathF.Tau;
        return distance > MathF.PI ? MathF.Tau - distance : distance;
    }

    private static int Wrap(int bin) => (bin + HueBins) % HueBins;
}
