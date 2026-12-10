using Lyrider.Services;
using Microsoft.VisualStudio.TestTools.UnitTesting;

namespace Lyrider.Tests;

[TestClass]
public sealed class UpdateServiceTests
{
    private const string ReleaseJson = """
        {
          "tag_name": "v1.10.0",
          "assets": [
            {"name": "Lyrider-Cider-Plugin_1.0.0.zip", "browser_download_url": "https://github.com/Ayor1337/Lyrider/releases/download/v1.10.0/Lyrider-Cider-Plugin_1.0.0.zip"},
            {"name": "Lyrider.cer", "browser_download_url": "https://github.com/Ayor1337/Lyrider/releases/download/v1.10.0/Lyrider.cer"},
            {"name": "Lyrider_1.10.0.0_x64.msix", "browser_download_url": "https://github.com/Ayor1337/Lyrider/releases/download/v1.10.0/Lyrider_1.10.0.0_x64.msix"}
          ]
        }
        """;

    [TestMethod]
    public void ParseLatestRelease_NewerTag_ReturnsMatchingMsix()
    {
        var update = UpdateService.ParseLatestRelease(ReleaseJson, new Version(1, 9, 0, 0), "x64");

        Assert.IsNotNull(update);
        Assert.AreEqual(new Version(1, 10, 0), update.Version);
        Assert.AreEqual("Lyrider_1.10.0.0_x64.msix", update.PackageName);
        Assert.AreEqual(
            "https://github.com/Ayor1337/Lyrider/releases/download/v1.10.0/Lyrider_1.10.0.0_x64.msix",
            update.PackageUrl.AbsoluteUri);
    }

    [TestMethod]
    public void ParseLatestRelease_SameVersionWithRevision_ReturnsNull()
    {
        Assert.IsNull(UpdateService.ParseLatestRelease(ReleaseJson, new Version(1, 10, 0, 0), "x64"));
    }

    [TestMethod]
    public void ParseLatestRelease_InstalledVersionIsNewer_ReturnsNull()
    {
        Assert.IsNull(UpdateService.ParseLatestRelease(ReleaseJson, new Version(1, 11, 0, 0), "x64"));
    }

    [TestMethod]
    public void ParseLatestRelease_NoPackageForArchitecture_Throws()
    {
        Assert.ThrowsException<InvalidDataException>(
            () => UpdateService.ParseLatestRelease(ReleaseJson, new Version(1, 9, 0, 0), "arm64"));
    }

    [TestMethod]
    public void ParseLatestRelease_MalformedTag_Throws()
    {
        const string json = """{"tag_name": "nightly", "assets": []}""";

        Assert.ThrowsException<FormatException>(
            () => UpdateService.ParseLatestRelease(json, new Version(1, 9, 0, 0), "x64"));
    }
}
