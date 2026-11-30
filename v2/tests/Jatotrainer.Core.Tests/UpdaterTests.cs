using System.Security.Cryptography;
using System.Text.Json;
using Jatotrainer.Core.Update;
using Xunit;

namespace Jatotrainer.Core.Tests;

public sealed class UpdaterTests
{
    private static JsonElement Release(string tag, string setupName = "jatotrainer-2.1.0-Setup.exe", bool prerelease = false, bool draft = false)
        => JsonDocument.Parse(JsonSerializer.Serialize(new
        {
            tag_name = tag,
            prerelease,
            draft,
            html_url = "https://github.com/flasco10/jatotrainer/releases/tag/" + tag,
            assets = new object[]
            {
                new { name = "jatotrainer-portable.zip", browser_download_url = "zip", size = 5 },
                new { name = setupName, browser_download_url = "https://example/setup.exe", size = 10, digest = "sha256:ab" }
            }
        })).RootElement;

    [Theory]
    [InlineData("v1.6.0", 1, 6, 0)]
    [InlineData("2.0", 2, 0, 0)]
    [InlineData("v2.1.3-beta1", 2, 1, 3)]
    [InlineData("junk", 0, 0, 0)]
    public void ParsesVersions(string text, int a, int b, int c) => Assert.Equal((a, b, c), Updater.VersionTuple(text));

    [Fact]
    public void PicksTheSetupOfANewerRelease()
    {
        var update = Updater.PickUpdate(Release("v2.1.0"), "2.0.0");
        Assert.NotNull(update);
        Assert.Equal("2.1.0", update!.Version);
        Assert.Equal("jatotrainer-2.1.0-Setup.exe", update.AssetName);
        Assert.Equal("sha256:ab", update.Digest);
        Assert.Equal(10, update.Size);
    }

    [Fact]
    public void IgnoresSameOlderPreAndDraftReleasesAndReleasesWithoutASetup()
    {
        Assert.Null(Updater.PickUpdate(Release("v2.0.0"), "2.0.0"));
        Assert.Null(Updater.PickUpdate(Release("v1.6.2"), "2.0.0"));
        Assert.Null(Updater.PickUpdate(Release("v2.1.0", prerelease: true), "2.0.0"));
        Assert.Null(Updater.PickUpdate(Release("v2.1.0", draft: true), "2.0.0"));
        Assert.Null(Updater.PickUpdate(Release("v2.1.0", setupName: "notes.txt"), "2.0.0"));
    }

    [Fact]
    public void VerifyDigestAcceptsAMatchAndDeletesAMismatch()
    {
        var path = Path.Combine(Path.GetTempPath(), "jato-digest-" + Guid.NewGuid().ToString("N") + ".exe");
        File.WriteAllText(path, "installer bytes");
        var good = "sha256:" + Convert.ToHexString(SHA256.HashData(File.ReadAllBytes(path))).ToLowerInvariant();

        Updater.VerifyDigest(path, good);
        Assert.True(File.Exists(path));

        Assert.Throws<InvalidOperationException>(() => Updater.VerifyDigest(path, ""));  // no checksum: refuse
        Assert.True(File.Exists(path));
        Assert.Throws<InvalidOperationException>(() => Updater.VerifyDigest(path, "sha256:00"));
        Assert.False(File.Exists(path));  // a bad download is never left around to be run
    }
}
