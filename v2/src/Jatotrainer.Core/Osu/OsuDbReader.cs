using System.Globalization;
using System.Text;
using Jatotrainer.Core.Models;

namespace Jatotrainer.Core.Osu;

public sealed record OsuDbEntry(
    string Artist,
    string Title,
    string Creator,
    string Version,
    string Md5,
    string Folder,
    string File,
    long ModifiedTicks,
    byte Mode,
    float Cs,
    float Od,
    double Bpm,
    int BeatmapId,
    string Tags
);

public static class OsuDbReader
{
    public const int NoEntrySizeVersion = 20191106;
    public const int FloatStarsVersion = 20250107;

    private ref struct BinarySliceReader
    {
        private readonly ReadOnlySpan<byte> _data;
        private int _pos;

        public BinarySliceReader(ReadOnlySpan<byte> data)
        {
            _data = data;
            _pos = 0;
        }

        public byte ReadByte() => _data[_pos++];

        public short ReadInt16()
        {
            var value = BitConverter.ToInt16(_data.Slice(_pos, 2));
            _pos += 2;
            return value;
        }

        public int ReadInt32()
        {
            var value = BitConverter.ToInt32(_data.Slice(_pos, 4));
            _pos += 4;
            return value;
        }

        public long ReadInt64()
        {
            var value = BitConverter.ToInt64(_data.Slice(_pos, 8));
            _pos += 8;
            return value;
        }

        public float ReadSingle()
        {
            var value = BitConverter.ToSingle(_data.Slice(_pos, 4));
            _pos += 4;
            return value;
        }

        public double ReadDouble()
        {
            var value = BitConverter.ToDouble(_data.Slice(_pos, 8));
            _pos += 8;
            return value;
        }

        public bool ReadBoolean() => ReadByte() != 0;

        public void Skip(int count) => _pos += count;

        public byte ByteAtOffsetFromCurrent(int delta) => _data[_pos + delta];

        public string ReadOsuString()
        {
            var marker = ReadByte();
            if (marker == 0)
                return string.Empty;
            if (marker != 0x0B)
                throw new InvalidDataException($"Bad osu!.db string marker 0x{marker:X2} at {_pos - 1}.");

            var length = 0;
            var shift = 0;
            while (true)
            {
                var b = ReadByte();
                length |= (b & 0x7F) << shift;
                shift += 7;
                if ((b & 0x80) == 0)
                    break;
            }

            var text = Encoding.UTF8.GetString(_data.Slice(_pos, length));
            _pos += length;
            return text;
        }
    }

    private static void SkipStarRatings(ref BinarySliceReader reader, int version)
    {
        for (var mode = 0; mode < 4; mode++)
        {
            var count = reader.ReadInt32();
            if (count > 0)
            {
                reader.Skip(count * (version >= FloatStarsVersion ? 10 : 14));
            }
        }
    }

    public static (int Version, List<OsuDbEntry> Beatmaps) Read(string path)
    {
        var bytes = File.ReadAllBytes(path);
        var reader = new BinarySliceReader(bytes);

        var version = reader.ReadInt32();
        reader.ReadInt32(); // folder count
        reader.ReadByte();  // account unlocked
        reader.ReadInt64(); // unlock date
        reader.ReadOsuString(); // player name

        var count = reader.ReadInt32();
        var entries = new List<OsuDbEntry>(Math.Max(0, Math.Min(count, 250_000)));

        for (var i = 0; i < count; i++)
        {
            if (version < NoEntrySizeVersion)
                reader.ReadInt32();

            var artist = reader.ReadOsuString();
            reader.ReadOsuString(); // artist unicode
            var title = reader.ReadOsuString();
            reader.ReadOsuString(); // title unicode
            var creator = reader.ReadOsuString();
            var difficulty = reader.ReadOsuString();
            reader.ReadOsuString(); // audio filename
            var md5 = reader.ReadOsuString();
            var fileName = reader.ReadOsuString();
            reader.ReadByte(); // ranked status
            reader.Skip(6);    // circle, slider, spinner counts
            var modifiedTicks = reader.ReadInt64();

            float cs;
            float od;
            if (version < 20140609)
            {
                reader.Skip(4);
                cs = reader.ByteAtOffsetFromCurrent(-3);
                od = reader.ByteAtOffsetFromCurrent(-1);
            }
            else
            {
                reader.ReadSingle(); // AR
                cs = reader.ReadSingle();
                reader.ReadSingle(); // HP
                od = reader.ReadSingle();
            }

            reader.Skip(8); // slider velocity
            if (version >= 20140609)
                SkipStarRatings(ref reader, version);

            reader.Skip(12); // drain time, total time, preview time
            var bpm = 0.0;
            var timingCount = reader.ReadInt32();
            for (var t = 0; t < timingCount; t++)
            {
                var msPerBeat = reader.ReadDouble();
                reader.ReadDouble(); // offset
                var uninherited = reader.ReadBoolean();
                if (bpm == 0.0 && uninherited && msPerBeat > 0)
                    bpm = 60000.0 / msPerBeat;
            }

            var beatmapId = reader.ReadInt32();
            reader.ReadInt32(); // beatmap set id
            reader.ReadInt32(); // thread id
            reader.Skip(4);     // grades
            reader.ReadInt16(); // local offset
            reader.ReadSingle(); // stack leniency
            var mode = reader.ReadByte();
            reader.ReadOsuString(); // source
            var tags = reader.ReadOsuString();
            reader.ReadInt16(); // online offset
            reader.ReadOsuString(); // title font
            reader.ReadByte();  // unplayed
            reader.ReadInt64(); // last played
            reader.ReadByte();  // is osz2
            var folder = reader.ReadOsuString();
            reader.ReadInt64(); // last checked
            reader.Skip(5);     // ignore sounds/skin, disable storyboard/video, visual override
            if (version < 20140609)
                reader.ReadInt16();
            reader.ReadInt32(); // last modification
            reader.ReadByte();  // mania scroll speed

            entries.Add(new OsuDbEntry(
                artist, title, creator, difficulty, md5,
                folder, fileName, modifiedTicks, mode,
                cs, od, bpm, beatmapId, tags));
        }

        return (version, entries);
    }

    public static bool SameFileTime(DateTime lastWriteUtc, long dbTicks, int toleranceSeconds = 2)
        => Math.Abs(lastWriteUtc.Ticks - dbTicks) <= toleranceSeconds * TimeSpan.TicksPerSecond;

    public static BeatmapInfo? ToBeatmapInfo(OsuDbEntry entry, string fullPath, string genTag = "mmr-gen")
    {
        if (entry.Mode != 3)
            return null;

        var tags = entry.Tags.Split((char[]?)null, StringSplitOptions.RemoveEmptyEntries);
        var od = Math.Round(entry.Od, 3).ToString("G", CultureInfo.InvariantCulture);

        return new BeatmapInfo
        {
            Generated = tags.Contains(genTag, StringComparer.Ordinal),
            Path = fullPath,
            Artist = string.IsNullOrEmpty(entry.Artist) ? "?" : entry.Artist,
            Title = string.IsNullOrEmpty(entry.Title) ? "?" : entry.Title,
            Creator = string.IsNullOrEmpty(entry.Creator) ? "?" : entry.Creator,
            Version = string.IsNullOrEmpty(entry.Version) ? "?" : entry.Version,
            BeatmapId = entry.BeatmapId,
            Keys = (int)entry.Cs,
            Od = od,
            Bpm = (int)Math.Round(entry.Bpm)
        };
    }
}
