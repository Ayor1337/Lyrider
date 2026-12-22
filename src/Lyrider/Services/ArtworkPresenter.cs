using System.Net.Http;
using System.Numerics;
using Microsoft.UI.Composition;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Hosting;
using Microsoft.UI.Xaml.Media;
using Microsoft.UI.Xaml.Media.Imaging;
using Lyrider.TaskbarWidget;
using Windows.Graphics.Imaging;

namespace Lyrider.Services;

/// <summary>
/// Owns the foreground artwork and the gradient backdrop coloured from it, including one preloaded
/// next artwork. Keeping both here lets a track transition promote the exact bitmap and palette that
/// were prepared from the queue, and lets the two share a single download.
/// The backdrop alternates between two layers so a track change cross-fades instead of cutting.
/// </summary>
public sealed class ArtworkPresenter : IDisposable
{
    private const int CrossFadeMilliseconds = 600;
    // Enough pixels to rank the cover's colours; more only slows the decode down.
    private const uint PaletteDecodeSize = 48;
    private static readonly HttpClient ArtworkClient = new() { Timeout = TimeSpan.FromSeconds(15) };

    private readonly FrameworkElement _host;
    private readonly Image _artworkImage;
    private readonly ArtworkCache? _cache;
    private readonly ContainerVisual _backdrop;
    private BackdropLayer _frontLayer;
    private BackdropLayer _backLayer;

    private LoadedImageSurface? _surface;
    // The previous cover, still shown by the back layer while it fades out.
    private LoadedImageSurface? _fadingSurface;
    private Task<ArtworkPalette?>? _palette;
    private bool _light;
    private int _backdropVersion;
    private CancellationTokenSource? _bitmapLoadCancellation;
    private string? _artworkUrl;
    private BitmapImage? _nextBitmap;
    private Task<ArtworkPalette?>? _nextPalette;
    private CancellationTokenSource? _nextBitmapLoadCancellation;
    private string? _nextArtworkUrl;
    private bool _nextBitmapFailed;
    private bool _disposed;

    public ArtworkPresenter(
        FrameworkElement host,
        Image artworkImage,
        ArtworkCache? cache = null)
    {
        _host = host;
        _artworkImage = artworkImage;
        _cache = cache;
        var compositor = ElementCompositionPreview.GetElementVisual(host).Compositor;

        _backLayer = new BackdropLayer(compositor) { Opacity = 0 };
        _frontLayer = new BackdropLayer(compositor);

        _backdrop = compositor.CreateContainerVisual();
        _backdrop.RelativeSizeAdjustment = Vector2.One;
        _backdrop.Children.InsertAtTop(_backLayer.Visual);
        _backdrop.Children.InsertAtTop(_frontLayer.Visual);
        ElementCompositionPreview.SetElementChildVisual(host, _backdrop);
    }

    public void PrepareNext(string? url)
    {
        if (_disposed)
        {
            return;
        }

        if (string.Equals(url, _artworkUrl, StringComparison.Ordinal))
        {
            ClearNext();
            return;
        }

        if (string.Equals(url, _nextArtworkUrl, StringComparison.Ordinal))
        {
            return;
        }

        ClearNext();
        if (url is null || !Uri.TryCreate(url, UriKind.Absolute, out var artworkUri))
        {
            return;
        }

        _nextArtworkUrl = url;
        var bitmap = new BitmapImage();
        bitmap.ImageFailed += (_, _) =>
        {
            if (ReferenceEquals(_nextBitmap, bitmap))
            {
                _nextBitmapFailed = true;
            }
        };
        _nextBitmap = bitmap;
        _nextBitmapLoadCancellation = new CancellationTokenSource();
        var token = _nextBitmapLoadCancellation.Token;
        var download = DownloadAsync(artworkUri, token);
        _ = LoadNextBitmapAsync(bitmap, artworkUri, download, token);
        _nextPalette = LoadPaletteAsync(download);
    }

    private Task<byte[]> DownloadAsync(Uri uri, CancellationToken cancellationToken) => _cache is null
        ? ArtworkClient.GetByteArrayAsync(uri, cancellationToken)
        : _cache.GetBytesAsync(uri, cancellationToken);

    /// <summary>Null when the cover cannot be downloaded or decoded; never throws.</summary>
    private static async Task<ArtworkPalette?> LoadPaletteAsync(Task<byte[]> download)
    {
        try
        {
            var bytes = await download.ConfigureAwait(false);
            using var stream = new MemoryStream(bytes).AsRandomAccessStream();
            var decoder = await BitmapDecoder.CreateAsync(stream).AsTask().ConfigureAwait(false);
            var transform = new BitmapTransform
            {
                ScaledWidth = PaletteDecodeSize,
                ScaledHeight = PaletteDecodeSize,
                InterpolationMode = BitmapInterpolationMode.Fant
            };
            var pixels = await decoder.GetPixelDataAsync(
                BitmapPixelFormat.Bgra8,
                BitmapAlphaMode.Ignore,
                transform,
                ExifOrientationMode.IgnoreExifOrientation,
                ColorManagementMode.ColorManageToSRgb).AsTask().ConfigureAwait(false);
            return ArtworkPalette.FromPixels(pixels.DetachPixelData());
        }
        catch (Exception)
        {
            return null;
        }
    }

    private async Task LoadNextBitmapAsync(
        BitmapImage bitmap,
        Uri uri,
        Task<byte[]> download,
        CancellationToken cancellationToken)
    {
        try
        {
            // A URI-backed BitmapImage defers loading until it is displayed. Loading a stream
            // explicitly ensures the next cover is downloaded and decoded before Show promotes it.
            var bytes = await download;
            cancellationToken.ThrowIfCancellationRequested();
            using var stream = new MemoryStream(bytes).AsRandomAccessStream();
            await bitmap.SetSourceAsync(stream).AsTask(cancellationToken);
        }
        catch (OperationCanceledException) when (cancellationToken.IsCancellationRequested)
        {
            // The queue changed, the displayed cover changed, or the presenter was disposed.
        }
        catch (Exception)
        {
            // 没命中缓存时这里是下载失败，没有文件可删；命中时说明缓存文件解不出图片。
            _cache?.Remove(uri);
            if (ReferenceEquals(_nextBitmap, bitmap))
            {
                _nextBitmapFailed = true;
            }
            else if (!_disposed && !cancellationToken.IsCancellationRequested &&
                ReferenceEquals(_artworkImage.Source, bitmap))
            {
                // The track may have started while the preload was still in flight.
                bitmap.UriSource = uri;
            }
        }
    }

    private byte[]? ReadCached(Uri uri) =>
        _cache is not null && _cache.TryReadCached(uri, out var bytes) ? bytes : null;

    /// <summary>
    /// 命中缓存时从内存解码；未命中时沿用 URI 加载（保持原有的失败回退），取色时的下载会把图片存进缓存，
    /// 下次启动或重播就不用再下载。
    /// </summary>
    private BitmapImage CreateBitmap(Uri uri, byte[]? cached)
    {
        if (cached is null)
        {
            return new BitmapImage(uri);
        }

        var bitmap = new BitmapImage();
        _ = SetCachedSourceAsync(bitmap, cached, uri);
        return bitmap;
    }

    private async Task SetCachedSourceAsync(BitmapImage bitmap, byte[] bytes, Uri uri)
    {
        try
        {
            using var stream = new MemoryStream(bytes).AsRandomAccessStream();
            await bitmap.SetSourceAsync(stream);
        }
        catch (Exception)
        {
            _cache?.Remove(uri);
            if (!_disposed)
            {
                bitmap.UriSource = uri;
            }
        }
    }

    public void Show(string? url)
    {
        if (_disposed || string.Equals(_artworkUrl, url, StringComparison.Ordinal))
        {
            return;
        }

        _artworkUrl = url;
        CancelBitmapLoad(ref _bitmapLoadCancellation);
        BitmapImage? bitmap = null;
        Task<ArtworkPalette?>? palette = null;
        var promoted = string.Equals(url, _nextArtworkUrl, StringComparison.Ordinal);

        if (url is not null && Uri.TryCreate(url, UriKind.Absolute, out var artworkUri))
        {
            var reuse = promoted && !_nextBitmapFailed;
            var cached = reuse ? null : ReadCached(artworkUri);
            bitmap = reuse ? _nextBitmap : CreateBitmap(artworkUri, cached);
            if (reuse)
            {
                palette = _nextPalette;
                _bitmapLoadCancellation = _nextBitmapLoadCancellation;
                _nextBitmapLoadCancellation = null;
            }
            else
            {
                _bitmapLoadCancellation = new CancellationTokenSource();
                palette = LoadPaletteAsync(cached is null
                    ? DownloadAsync(artworkUri, _bitmapLoadCancellation.Token)
                    : Task.FromResult(cached));
            }
        }

        _artworkImage.Source = bitmap;

        _palette = palette;
        _ = ShowBackdropAsync();
        ClearNext();
    }

    /// <param name="strength">0 leaves the plain window background, 1 shows the full gradient.</param>
    public void Apply(double strength, bool light)
    {
        _backdrop.Opacity = (float)Math.Clamp(strength, 0, 1);
        if (_light != light)
        {
            _light = light;
            _ = ShowBackdropAsync();
        }
    }

    /// <summary>
    /// Draws the current palette and fades to it. The layers are only swapped once the new image can
    /// be drawn, so the old backdrop stays up meanwhile and a superseded request leaves no trace.
    /// </summary>
    private async Task ShowBackdropAsync()
    {
        var version = ++_backdropVersion;
        var light = _light;
        LoadedImageSurface? surface = null;
        if (_palette is { } pending && await pending is { } palette)
        {
            var bitmap = await Task.Run(() => BackdropGradient.RenderBitmap(palette, light));
            if (_disposed || version != _backdropVersion)
            {
                return;
            }

            surface = await LoadSurfaceAsync(bitmap);
        }

        if (_disposed || version != _backdropVersion || (surface is null && _surface is null))
        {
            surface?.Dispose();
            return;
        }

        // The back layer no longer shows the cover it faded out before this swap.
        (_frontLayer, _backLayer) = (_backLayer, _frontLayer);
        _frontLayer.Visual.StopAnimation(nameof(Visual.Opacity));
        _frontLayer.Opacity = 0;
        _frontLayer.Surface = surface;
        _backdrop.Children.Remove(_frontLayer.Visual);
        _backdrop.Children.InsertAtTop(_frontLayer.Visual);
        _fadingSurface?.Dispose();
        _fadingSurface = _surface;
        _surface = surface;
        CrossFade();
    }

    private static async Task<LoadedImageSurface?> LoadSurfaceAsync(byte[] bitmap)
    {
        var completion = new TaskCompletionSource<LoadedImageSourceLoadStatus>();
        var surface = LoadedImageSurface.StartLoadFromStream(new MemoryStream(bitmap).AsRandomAccessStream());
        surface.LoadCompleted += (_, args) => completion.TrySetResult(args.Status);
        if (await completion.Task == LoadedImageSourceLoadStatus.Success)
        {
            return surface;
        }

        surface.Dispose();
        return null;
    }

    private void CrossFade()
    {
        if (!UiMotion.IsEnabled)
        {
            _backLayer.Visual.StopAnimation(nameof(Visual.Opacity));
            _frontLayer.Opacity = 1;
            _backLayer.Opacity = 0;
            return;
        }

        // The incoming layer rises quickly while the outgoing one lingers, so the two never
        // both sit near half opacity and let the backdrop dip in the middle of the fade.
        FadeTo(_frontLayer.Visual, 1, new Vector2(0.1f, 0.9f), new Vector2(0.2f, 1));
        FadeTo(_backLayer.Visual, 0, new Vector2(0.7f, 0), new Vector2(0.84f, 0));
    }

    private static void FadeTo(Visual visual, float opacity, Vector2 controlPoint1, Vector2 controlPoint2)
    {
        var compositor = visual.Compositor;
        var animation = compositor.CreateScalarKeyFrameAnimation();
        animation.InsertKeyFrame(1, opacity, compositor.CreateCubicBezierEasingFunction(controlPoint1, controlPoint2));
        animation.Duration = TimeSpan.FromMilliseconds(CrossFadeMilliseconds);
        visual.StartAnimation(nameof(Visual.Opacity), animation);
    }

    private void ClearNext()
    {
        CancelBitmapLoad(ref _nextBitmapLoadCancellation);
        _nextPalette = null;
        _nextBitmap = null;
        _nextArtworkUrl = null;
        _nextBitmapFailed = false;
    }

    private static void CancelBitmapLoad(ref CancellationTokenSource? cancellation)
    {
        cancellation?.Cancel();
        cancellation?.Dispose();
        cancellation = null;
    }

    public void Dispose()
    {
        if (_disposed)
        {
            return;
        }

        _disposed = true;
        CancelBitmapLoad(ref _bitmapLoadCancellation);
        ElementCompositionPreview.SetElementChildVisual(_host, null);
        _artworkImage.Source = null;
        _surface?.Dispose();
        _surface = null;
        _fadingSurface?.Dispose();
        _fadingSurface = null;
        ClearNext();
        _frontLayer.Dispose();
        _backLayer.Dispose();
        _backdrop.Dispose();
    }

    private sealed class BackdropLayer : IDisposable
    {
        private readonly CompositionSurfaceBrush _surfaceBrush;

        public BackdropLayer(Compositor compositor)
        {
            _surfaceBrush = compositor.CreateSurfaceBrush();
            _surfaceBrush.Stretch = CompositionStretch.Fill;

            Visual = compositor.CreateSpriteVisual();
            Visual.Brush = _surfaceBrush;
            Visual.RelativeSizeAdjustment = Vector2.One;
        }

        public SpriteVisual Visual { get; }

        public float Opacity
        {
            set => Visual.Opacity = value;
        }

        public LoadedImageSurface? Surface
        {
            set => _surfaceBrush.Surface = value;
        }

        public void Dispose()
        {
            _surfaceBrush.Dispose();
            Visual.Dispose();
        }
    }
}
