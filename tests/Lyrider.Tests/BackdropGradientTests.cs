using Lyrider.Services;
using Microsoft.VisualStudio.TestTools.UnitTesting;

namespace Lyrider.Tests;

[TestClass]
public sealed class BackdropGradientTests
{
    // 右侧面板放队列和歌词，时长等弱化文字都在这一带。
    private static readonly (int Left, int Top, int Right, int Bottom) TextPanel = (403, 60, 930, 560);

    [DataTestMethod]
    [DataRow(255, 255, 255)]
    [DataRow(0, 0, 0)]
    [DataRow(255, 0, 0)]
    [DataRow(255, 255, 0)]
    [DataRow(0, 255, 0)]
    [DataRow(0, 255, 255)]
    [DataRow(0, 0, 255)]
    [DataRow(255, 0, 255)]
    public void Render_AnyCoverColor_KeepsTextReadable(int red, int green, int blue)
    {
        var palette = ArtworkPalette.FromPixels(Cover((red, green, blue)));

        // 主文字、70% 次要文字看整张图；44% 弱化文字看右侧面板。
        var dark = Render(palette, light: false);
        Assert.IsTrue(LowestContrast(dark, 255, 1, null) >= 7);
        Assert.IsTrue(LowestContrast(dark, 255, 0.70, null) >= 4.5);
        Assert.IsTrue(LowestContrast(dark, 255, 0.44, TextPanel) >= 3.9);

        var light = Render(palette, light: true);
        Assert.IsTrue(LowestContrast(light, 0, 1, null) >= 7);
        Assert.IsTrue(LowestContrast(light, 0, 0.70, null) >= 4.5);
        Assert.IsTrue(LowestContrast(light, 0, 0.44, TextPanel) >= 3);
    }

    [TestMethod]
    public void FromPixels_GrayscaleCover_AddsNoColor()
    {
        var palette = ArtworkPalette.FromPixels(Cover((255, 255, 255), (0, 0, 0), (128, 128, 128)));

        Assert.AreEqual(0, palette.Primary.Chroma);
        Assert.AreEqual(0, palette.Secondary.Chroma);
        Assert.AreEqual(0, palette.Tertiary.Chroma);
    }

    [TestMethod]
    public void FromPixels_TwoColorCover_OrdersTonesByShare()
    {
        var palette = ArtworkPalette.FromPixels(Cover((20, 60, 200), (20, 60, 200), (20, 60, 200), (210, 60, 30)));

        AssertHue(OkLab.FromSrgb(20, 60, 200), palette.Primary);
        AssertHue(OkLab.FromSrgb(210, 60, 30), palette.Secondary);
    }

    [TestMethod]
    public void FromPixels_SingleHueCover_StaysNearThatHue()
    {
        var palette = ArtworkPalette.FromPixels(Cover((30, 120, 200)));

        foreach (var tone in new[] { palette.Primary, palette.Secondary, palette.Tertiary })
        {
            Assert.IsTrue(HueDistance(palette.Primary.Hue, tone.Hue) <= MathF.PI / 6);
        }
    }

    [TestMethod]
    public void FromPixels_YellowCover_DoesNotDriftToGreen()
    {
        var palette = ArtworkPalette.FromPixels(Cover((250, 235, 20), (0, 0, 0)));

        Assert.IsTrue(palette.Secondary.Hue < palette.Primary.Hue);
        Assert.IsTrue(palette.Tertiary.Hue < palette.Primary.Hue);
    }

    [TestMethod]
    public void RenderBitmap_SamePalette_IsDeterministicTopDownBitmap()
    {
        var palette = ArtworkPalette.FromPixels(Cover((200, 80, 40)));

        var bitmap = BackdropGradient.RenderBitmap(palette, light: false);

        Assert.AreEqual((byte)'B', bitmap[0]);
        Assert.AreEqual((byte)'M', bitmap[1]);
        Assert.AreEqual(bitmap.Length, BitConverter.ToInt32(bitmap, 2));
        Assert.AreEqual(BackdropGradient.Width, BitConverter.ToInt32(bitmap, 18));
        Assert.AreEqual(-BackdropGradient.Height, BitConverter.ToInt32(bitmap, 22));
        CollectionAssert.AreEqual(bitmap, BackdropGradient.RenderBitmap(palette, light: false));
    }

    private static byte[] Render(ArtworkPalette palette, bool light)
    {
        var pixels = new byte[BackdropGradient.Width * BackdropGradient.Height * 4];
        BackdropGradient.Render(palette, light, pixels);
        return pixels;
    }

    private static byte[] Cover(params (int Red, int Green, int Blue)[] stripes)
    {
        const int size = 48;
        var pixels = new byte[size * size * 4];
        for (var index = 0; index < size * size; index++)
        {
            var (red, green, blue) = stripes[index % size * stripes.Length / size];
            pixels[index * 4] = (byte)blue;
            pixels[index * 4 + 1] = (byte)green;
            pixels[index * 4 + 2] = (byte)red;
            pixels[index * 4 + 3] = 255;
        }

        return pixels;
    }

    private static double LowestContrast(
        byte[] bgra, double text, double opacity, (int Left, int Top, int Right, int Bottom)? region)
    {
        var (left, top, right, bottom) = region ?? (0, 0, BackdropGradient.Width, BackdropGradient.Height);
        var lowest = double.MaxValue;
        for (var y = top; y < bottom; y += 4)
        {
            for (var x = left; x < right; x += 4)
            {
                var offset = (y * BackdropGradient.Width + x) * 4;
                double red = bgra[offset + 2], green = bgra[offset + 1], blue = bgra[offset];
                var background = Luminance(red, green, blue);
                double Blend(double channel) => text * opacity + channel * (1 - opacity);
                var foreground = Luminance(Blend(red), Blend(green), Blend(blue));
                var contrast = (Math.Max(foreground, background) + 0.05) / (Math.Min(foreground, background) + 0.05);
                lowest = Math.Min(lowest, contrast);
            }
        }

        return lowest;
    }

    private static double Luminance(double red, double green, double blue)
    {
        static double Linear(double channel)
        {
            channel /= 255;
            return channel <= 0.04045 ? channel / 12.92 : Math.Pow((channel + 0.055) / 1.055, 2.4);
        }

        return 0.2126 * Linear(red) + 0.7152 * Linear(green) + 0.0722 * Linear(blue);
    }

    private static void AssertHue(OkLab expected, PaletteTone actual) =>
        Assert.IsTrue(HueDistance(MathF.Atan2(expected.B, expected.A), actual.Hue) < 0.1f);

    private static float HueDistance(float first, float second) =>
        MathF.Abs(MathF.IEEERemainder(first - second, MathF.Tau));
}
