using System.Buffers.Binary;

namespace Lyrider.Services;

/// <summary>
/// 把封面主色画成播放页背景：底色加三团柔和的光，分别在左上、右下和右上。
/// 在 OKLab 中混色并固定各处亮度，文字对比度因此基本不随封面变化。
/// </summary>
internal static class BackdropGradient
{
    public const int Width = 960;
    public const int Height = 600;
    private const int HeaderSize = 54;

    private const int GammaTableLength = 1 << 14;
    private static readonly ushort[] GammaSteps = CreateGammaSteps();

    /// <summary>画成 32 位 BMP，可直接交给 LoadedImageSurface 解码，不需要额外的图形库。</summary>
    public static byte[] RenderBitmap(ArtworkPalette palette, bool light)
    {
        var file = new byte[HeaderSize + Width * Height * 4];
        file[0] = (byte)'B';
        file[1] = (byte)'M';
        BinaryPrimitives.WriteInt32LittleEndian(file.AsSpan(2), file.Length);
        BinaryPrimitives.WriteInt32LittleEndian(file.AsSpan(10), HeaderSize);
        BinaryPrimitives.WriteInt32LittleEndian(file.AsSpan(14), HeaderSize - 14);
        BinaryPrimitives.WriteInt32LittleEndian(file.AsSpan(18), Width);
        // 高度为负表示像素从上往下排列。
        BinaryPrimitives.WriteInt32LittleEndian(file.AsSpan(22), -Height);
        BinaryPrimitives.WriteInt16LittleEndian(file.AsSpan(26), 1);
        BinaryPrimitives.WriteInt16LittleEndian(file.AsSpan(28), 32);
        Render(palette, light, file.AsSpan(HeaderSize));
        return file;
    }

    /// <summary>写入 <see cref="Width"/>×<see cref="Height"/> 的不透明 BGRA 像素。</summary>
    public static void Render(ArtworkPalette palette, bool light, Span<byte> bgra)
    {
        var theme = light ? Theme.Light : Theme.Dark;
        var background = Tone(palette.Secondary, theme, theme.BaseLightness, theme.BaseChroma);
        ReadOnlySpan<Glow> glows =
        [
            new(0.06f, 0.04f, 0.68f, 0.92f, 0.90f, Tone(palette.Primary, theme, theme.PrimaryLightness, theme.MaximumChroma)),
            new(0.98f, 1.00f, 0.74f, 0.96f, 0.90f, Tone(palette.Secondary, theme, theme.SecondaryLightness, theme.MaximumChroma)),
            new(0.90f, 0.00f, 0.56f, 0.66f, 0.70f, Tone(palette.Tertiary, theme, theme.TertiaryLightness, theme.MaximumChroma))
        ];

        // 固定种子：同一封面每次画出的图完全相同。
        var noise = 0x9E3779B9u;
        var offset = 0;
        for (var row = 0; row < Height; row++)
        {
            var y = (row + 0.5f) / Height;
            for (var column = 0; column < Width; column++)
            {
                var x = (column + 0.5f) / Width;
                var color = background;
                foreach (ref readonly var glow in glows)
                {
                    var dx = (x - glow.X) / glow.RadiusX;
                    var dy = (y - glow.Y) / glow.RadiusY;
                    var falloff = 1 - MathF.Sqrt(dx * dx + dy * dy);
                    if (falloff <= 0)
                    {
                        continue;
                    }

                    var amount = glow.Strength * falloff * falloff * (3 - 2 * falloff);
                    color = new OkLab(
                        color.L + (glow.Color.L - color.L) * amount,
                        color.A + (glow.Color.A - color.A) * amount,
                        color.B + (glow.Color.B - color.B) * amount);
                }

                var (red, green, blue) = color.ToLinearSrgb();
                // 三角分布抖动约一个色阶，打散暗部渐变的色带。
                var dither = NextNoise(ref noise) + NextNoise(ref noise) - 1;
                bgra[offset] = Encode(blue, dither);
                bgra[offset + 1] = Encode(green, dither);
                bgra[offset + 2] = Encode(red, dither);
                bgra[offset + 3] = 255;
                offset += 4;
            }
        }
    }

    private static OkLab Tone(PaletteTone tone, Theme theme, float lightness, float maximumChroma)
    {
        var hue = theme.WarmYellows ? WarmYellow(tone.Hue) : tone.Hue;
        var chroma = MathF.Min(tone.Chroma * theme.ChromaScale, maximumChroma);
        var color = new OkLab(lightness, chroma * MathF.Cos(hue), chroma * MathF.Sin(hue));
        // OKLab 明度相同时，绿和青的亮度仍高于红和蓝。对比度按亮度计算，因此把亮度对齐到同明度的灰。
        var (red, green, blue) = color.ToLinearSrgb();
        var luminance = 0.2126f * MathF.Max(red, 0) + 0.7152f * MathF.Max(green, 0) + 0.0722f * MathF.Max(blue, 0);
        return color with { L = lightness * MathF.Cbrt(lightness * lightness * lightness / luminance) };
    }

    /// <summary>黄色压暗后会变成发脏的橄榄绿，把它平滑地转向琥珀色，其余色相不变。</summary>
    private static float WarmYellow(float hue)
    {
        const float center = 98 * MathF.PI / 180;
        const float halfWidth = 42 * MathF.PI / 180;
        const float shift = 26 * MathF.PI / 180;
        var distance = MathF.Abs(MathF.IEEERemainder(hue - center, MathF.Tau));
        if (distance >= halfWidth)
        {
            return hue;
        }

        var amount = MathF.Cos(distance / halfWidth * MathF.PI / 2);
        return hue - shift * amount * amount;
    }

    private static float NextNoise(ref uint state)
    {
        state ^= state << 13;
        state ^= state >> 17;
        state ^= state << 5;
        return (state >> 8) * (1f / (1 << 24));
    }

    // 伽马表按 1/16 色阶细分，抖动才能落在相邻两个色阶之间。
    private static byte Encode(float linear, float dither)
    {
        var index = (int)(Math.Clamp(linear, 0, 1) * (GammaTableLength - 1) + 0.5f);
        var value = GammaSteps[index] / 16f + dither;
        return (byte)Math.Clamp((int)(value + 0.5f), 0, 255);
    }

    private static ushort[] CreateGammaSteps()
    {
        var table = new ushort[GammaTableLength];
        for (var index = 0; index < table.Length; index++)
        {
            var linear = index / (float)(table.Length - 1);
            var value = linear <= 0.0031308f ? linear * 12.92f : 1.055f * MathF.Pow(linear, 1 / 2.4f) - 0.055f;
            table[index] = (ushort)(value * 255 * 16 + 0.5f);
        }

        return table;
    }

    private readonly record struct Glow(float X, float Y, float RadiusX, float RadiusY, float Strength, OkLab Color);

    private readonly record struct Theme(
        float BaseLightness,
        float BaseChroma,
        float PrimaryLightness,
        float SecondaryLightness,
        float TertiaryLightness,
        float MaximumChroma,
        float ChromaScale,
        bool WarmYellows)
    {
        public static readonly Theme Dark = new(0.20f, 0.022f, 0.385f, 0.285f, 0.28f, 0.095f, 1.05f, true);
        public static readonly Theme Light = new(0.96f, 0.010f, 0.89f, 0.905f, 0.92f, 0.055f, 0.6f, false);
    }
}
