using System.IO.Compression;
using Jatotrainer.Core.Osu;
using Xunit;

namespace Jatotrainer.Core.Tests;

public sealed class OsuImportTests : IDisposable
{
    private readonly string _root = Path.Combine(Path.GetTempPath(), "jato-osz-test-" + Guid.NewGuid().ToString("N"));

    public void Dispose()
    {
        if (Directory.Exists(_root))
            Directory.Delete(_root, recursive: true);
    }

    [Fact]
    public void PackFolderZipsTheSetUnderItsOwnNameAndSkipsTempFiles()
    {
        var set = Path.Combine(_root, "Songs", "123 Artist - Title");
        Directory.CreateDirectory(Path.Combine(set, "sb"));
        File.WriteAllText(Path.Combine(set, "map [Hard].osu"), "osu file format v14");
        File.WriteAllText(Path.Combine(set, "audio x1.25 mmr.mp3"), "mp3");
        File.WriteAllText(Path.Combine(set, "sb", "bg.png"), "png");
        File.WriteAllText(Path.Combine(set, ".mmr-abc.mp3"), "half-written");

        var osz = OsuImport.PackFolder(set, Path.Combine(_root, "outbox"));

        Assert.Equal("123 Artist - Title.osz", Path.GetFileName(osz));  // osu! names the imported folder after this
        using var zip = ZipFile.OpenRead(osz);
        Assert.Equal(new[] { "audio x1.25 mmr.mp3", "map [Hard].osu", "sb/bg.png" },
                     zip.Entries.Select(e => e.FullName).OrderBy(n => n, StringComparer.Ordinal));
    }

    // FindStableExe / SendFolder deliberately aren't called here: FindOsuRoot falls back to the machine's real osu!
    // install, so a test could hand a zip to a real running osu!.
    [Fact]
    public void EachOutcomeHasItsMessage()
    {
        Assert.Equal("Sent to osu!", OsuImport.Describe(OsuSendResult.Sent));
        Assert.Equal("osu! will load it when it starts", OsuImport.Describe(OsuSendResult.OsuNotRunning));
        Assert.Equal("Press F5 in osu! song select", OsuImport.Describe(OsuSendResult.Unavailable));
    }
}
