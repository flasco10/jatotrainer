using System.Text;
using Jatotrainer.Core.Osu;
using Xunit;

namespace Jatotrainer.Core.Tests;

public sealed class OsuDbReaderTests
{
    private static void WriteOsuString(BinaryWriter bw, string value)
    {
        if (string.IsNullOrEmpty(value))
        {
            bw.Write((byte)0);
            return;
        }
        bw.Write((byte)0x0B);
        var utf8 = Encoding.UTF8.GetBytes(value);
        var len = (uint)utf8.Length;
        while (len >= 0x80)
        {
            bw.Write((byte)((len & 0x7F) | 0x80));
            len >>= 7;
        }
        bw.Write((byte)len);
        bw.Write(utf8);
    }

    private static byte[] BuildSyntheticOsuDb(int version, byte mode, float cs, float od, long modifiedTicks, string tags)
    {
        using var ms = new MemoryStream();
        using var bw = new BinaryWriter(ms, Encoding.UTF8, leaveOpen: true);

        bw.Write(version);
        bw.Write(1);       // folder count
        bw.Write((byte)1); // account unlocked
        bw.Write(0L);      // unlock date
        WriteOsuString(bw, "Player");
        bw.Write(1);       // beatmap count

        byte[] entryBytes;
        using (var ems = new MemoryStream())
        using (var ebw = new BinaryWriter(ems, Encoding.UTF8, leaveOpen: true))
        {
            WriteOsuString(ebw, "Artist");
            WriteOsuString(ebw, "ArtistU");
            WriteOsuString(ebw, "Title");
            WriteOsuString(ebw, "TitleU");
            WriteOsuString(ebw, "Mapper");
            WriteOsuString(ebw, "Hard");
            WriteOsuString(ebw, "audio.mp3");
            WriteOsuString(ebw, "0123456789abcdef0123456789abcdef");
            WriteOsuString(ebw, "map.osu");
            ebw.Write((byte)4);       // ranked
            ebw.Write(new byte[6]);   // circle/slider/spinner
            ebw.Write(modifiedTicks);
            ebw.Write(5f);            // AR
            ebw.Write(cs);
            ebw.Write(5f);            // HP
            ebw.Write(od);
            ebw.Write(1.4);           // SV

            for (var m = 0; m < 4; m++)
            {
                ebw.Write(m == 3 ? 1 : 0);
                if (m == 3)
                {
                    ebw.Write((byte)0x08);
                    ebw.Write(0);
                    if (version >= OsuDbReader.FloatStarsVersion)
                    {
                        ebw.Write((byte)0x0C);
                        ebw.Write(4.25f);
                    }
                    else
                    {
                        ebw.Write((byte)0x0D);
                        ebw.Write(4.25);
                    }
                }
            }

            ebw.Write(120);   // drain
            ebw.Write(120000);// total
            ebw.Write(10000); // preview
            ebw.Write(1);     // timing count
            ebw.Write(500.0); // 120 BPM
            ebw.Write(0.0);
            ebw.Write(true);
            ebw.Write(4242);  // beatmap id
            ebw.Write(100);   // set id
            ebw.Write(0);     // thread id
            ebw.Write(new byte[4]); // grades
            ebw.Write((short)0);
            ebw.Write(0.7f);
            ebw.Write(mode);
            WriteOsuString(ebw, "Source");
            WriteOsuString(ebw, tags);
            ebw.Write((short)0);
            WriteOsuString(ebw, "");
            ebw.Write((byte)0);
            ebw.Write(0L);
            ebw.Write((byte)0);
            WriteOsuString(ebw, "SetFolder");
            ebw.Write(0L);
            ebw.Write(new byte[5]);
            ebw.Write(0);     // last modification
            ebw.Write((byte)15);
            entryBytes = ems.ToArray();
        }

        if (version < OsuDbReader.NoEntrySizeVersion)
            bw.Write(entryBytes.Length);
        bw.Write(entryBytes);

        return ms.ToArray();
    }

    [Theory]
    [InlineData(20180101)]
    [InlineData(20200101)]
    [InlineData(20261118)]
    public void ReadsAllStarRatingAndEntrySizeFormats(int dbVersion)
    {
        var temp = Path.GetTempFileName();
        try
        {
            var ticks = DateTime.UtcNow.Ticks;
            File.WriteAllBytes(temp, BuildSyntheticOsuDb(dbVersion, mode: 3, cs: 4f, od: 8.25f, ticks, "mania tag"));

            var (version, entries) = OsuDbReader.Read(temp);
            Assert.Equal(dbVersion, version);
            Assert.Single(entries);

            var info = OsuDbReader.ToBeatmapInfo(entries[0], @"C:\Songs\SetFolder\map.osu");
            Assert.NotNull(info);
            Assert.Equal(4, info!.Keys);
            Assert.Equal("8.25", info.Od);
            Assert.Equal(120, info.Bpm);
            Assert.Equal(4242, info.BeatmapId);
            Assert.False(info.Generated);
        }
        finally
        {
            File.Delete(temp);
        }
    }

    [Fact]
    public void FiltersNonManiaAndChecksFileTimeTolerance()
    {
        var now = DateTime.UtcNow;
        Assert.True(OsuDbReader.SameFileTime(now, now.Ticks + TimeSpan.TicksPerSecond));
        Assert.False(OsuDbReader.SameFileTime(now, now.Ticks + 5 * TimeSpan.TicksPerSecond));

        var entry = new OsuDbEntry("A", "T", "C", "V", "", "F", "f.osu", now.Ticks, 0, 4f, 8f, 180, 1, "mmr-gen");
        Assert.Null(OsuDbReader.ToBeatmapInfo(entry, "f.osu"));
    }
}
