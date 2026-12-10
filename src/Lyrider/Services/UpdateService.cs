using System.Net.Http;
using System.Net.Http.Headers;
using System.Text.Json;

namespace Lyrider.Services;

/// <summary>GitHub Release 上比当前安装版本更新的 MSIX 包。</summary>
public sealed record AppUpdate(Version Version, string Tag, string PackageName, Uri PackageUrl);

/// <summary>
/// 查询 GitHub 最新 Release 并下载对应架构的 MSIX。安装交给系统 App Installer，
/// 由它校验签名、关闭正在运行的 Lyrider 并完成升级。
/// </summary>
public sealed class UpdateService : IDisposable
{
    private static readonly Uri LatestReleaseUri =
        new("https://api.github.com/repos/Ayor1337/Lyrider/releases/latest");

    private readonly HttpClient _httpClient;

    public UpdateService(string userAgentVersion, HttpMessageHandler? handler = null)
    {
        _httpClient = handler is null ? new HttpClient() : new HttpClient(handler, disposeHandler: false);
        _httpClient.Timeout = TimeSpan.FromMinutes(5);
        // GitHub API 拒绝没有 User-Agent 的请求。
        _httpClient.DefaultRequestHeaders.UserAgent.Add(new ProductInfoHeaderValue("Lyrider", userAgentVersion));
    }

    /// <summary>返回可用更新；已是最新版本时返回 null。</summary>
    public async Task<AppUpdate?> CheckAsync(
        Version currentVersion,
        string architecture,
        CancellationToken cancellationToken)
    {
        using var request = new HttpRequestMessage(HttpMethod.Get, LatestReleaseUri);
        request.Headers.Accept.Add(new MediaTypeWithQualityHeaderValue("application/vnd.github+json"));
        using var timeout = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken);
        timeout.CancelAfter(TimeSpan.FromSeconds(15));
        using var response = await _httpClient.SendAsync(request, timeout.Token);
        response.EnsureSuccessStatusCode();
        var json = await response.Content.ReadAsStringAsync(timeout.Token);
        return ParseLatestRelease(json, currentVersion, architecture);
    }

    /// <summary>把安装包下载到 <paramref name="directory"/>，返回文件完整路径。</summary>
    public async Task<string> DownloadAsync(
        AppUpdate update,
        string directory,
        IProgress<double>? progress,
        CancellationToken cancellationToken)
    {
        Directory.CreateDirectory(directory);
        var path = Path.Combine(directory, update.PackageName);
        var partialPath = path + ".download";

        using (var response = await _httpClient.GetAsync(
            update.PackageUrl, HttpCompletionOption.ResponseHeadersRead, cancellationToken))
        {
            response.EnsureSuccessStatusCode();
            var total = response.Content.Headers.ContentLength;
            await using var source = await response.Content.ReadAsStreamAsync(cancellationToken);
            await using var target = File.Create(partialPath);
            var buffer = new byte[81920];
            long received = 0;
            int read;
            while ((read = await source.ReadAsync(buffer, cancellationToken)) > 0)
            {
                await target.WriteAsync(buffer.AsMemory(0, read), cancellationToken);
                received += read;
                if (total > 0)
                {
                    progress?.Report((double)received / total.Value);
                }
            }
        }

        File.Move(partialPath, path, overwrite: true);
        return path;
    }

    /// <summary>
    /// 解析 releases/latest 的响应。tag 形如 vMajor.Minor.Patch，与包版本的前三段比较；
    /// 安装包按 <c>_{architecture}.msix</c> 结尾匹配。
    /// </summary>
    public static AppUpdate? ParseLatestRelease(string json, Version currentVersion, string architecture)
    {
        using var document = JsonDocument.Parse(json);
        var root = document.RootElement;
        var tag = root.GetProperty("tag_name").GetString() ?? string.Empty;
        if (!Version.TryParse(tag.TrimStart('v', 'V'), out var latest) || latest.Build < 0)
        {
            throw new FormatException($"Unexpected release tag: {tag}");
        }

        var current = new Version(currentVersion.Major, currentVersion.Minor, Math.Max(0, currentVersion.Build));
        if (latest <= current)
        {
            return null;
        }

        var suffix = $"_{architecture}.msix";
        if (root.TryGetProperty("assets", out var assets) && assets.ValueKind == JsonValueKind.Array)
        {
            foreach (var asset in assets.EnumerateArray())
            {
                var name = asset.GetProperty("name").GetString();
                var url = asset.GetProperty("browser_download_url").GetString();
                if (name is not null
                    && url is not null
                    && name.EndsWith(suffix, StringComparison.OrdinalIgnoreCase)
                    && Path.GetFileName(name) == name
                    && Uri.TryCreate(url, UriKind.Absolute, out var packageUrl)
                    && packageUrl.Scheme == Uri.UriSchemeHttps)
                {
                    return new AppUpdate(latest, tag, name, packageUrl);
                }
            }
        }

        throw new InvalidDataException($"Release {tag} has no {architecture} MSIX package.");
    }

    public void Dispose() => _httpClient.Dispose();
}
