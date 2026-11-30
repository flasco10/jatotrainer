using Jatotrainer.Core.Models;
using Jatotrainer.Core.Transform;
using Xunit;

namespace Jatotrainer.Core.Tests;

public sealed class LnTransformerTests
{
    private static List<(int X, int Time, bool Hold, int? End, int HitSound, string Sample)> ParseResult(IEnumerable<string> lines)
    {
        var list = new List<(int, int, bool, int?, int, string)>();
        foreach (var line in lines)
        {
            var p = line.Split(',');
            var typ = int.Parse(p[3]);
            var hold = (typ & 128) != 0;
            int? end = hold ? int.Parse(p[5].Split(':')[0]) : null;
            list.Add((int.Parse(p[0]), int.Parse(p[2]), hold, end, int.Parse(p[4]), p[5]));
        }
        return list;
    }

    [Fact]
    public void BeatLengthAtHandlesMultiBpmAndIgnoresInherited()
    {
        var timing = new[]
        {
            "1000,500,4,2,0,100,1,0",
            "1500,-50,4,2,0,100,0,0",
            "2000,250,4,2,0,100,1,0"
        };
        var red = LnTransformer.ParseRedTimingPoints(timing);
        Assert.Equal(500.0, LnTransformer.BeatLengthAt(red, 500));
        Assert.Equal(500.0, LnTransformer.BeatLengthAt(red, 1750));
        Assert.Equal(250.0, LnTransformer.BeatLengthAt(red, 2000));
        Assert.Equal(LnTransformer.DefaultBeatMs, LnTransformer.BeatLengthAt([], 1000));
    }

    [Fact]
    public void LnToNotesSupportsHeadHeadTailDensitiesAndCollisionGuard()
    {
        var timing = new[] { "1000,500,4,2,0,100,1,0" };
        var ln = new[] { "64,192,1000,133,2,2000:1:2:0:0:hit.wav" };

        var headOnly = LnTransformer.TransformHitObjects(ln, timing, 4, LnMode.LnToNotes, LnDensity.Head);
        Assert.Single(headOnly);
        Assert.Equal("5", headOnly[0].Split(',')[3]); // new-combo bit preserved, 128 cleared

        var quarter = LnTransformer.TransformHitObjects(ln, timing, 4, LnMode.LnToNotes, LnDensity.Beat1_4);
        var parsed = ParseResult(quarter);
        Assert.Equal(9, parsed.Count);
        Assert.Equal([1000, 1125, 1250, 1375, 1500, 1625, 1750, 1875, 2000], parsed.Select(p => p.Time).ToArray());
        Assert.Equal(2, parsed[0].HitSound);
        Assert.All(parsed.Skip(1), p => Assert.Equal("0:0:0:0:", p.Sample));

        var colliding = new[] { "64,192,1000,128,0,2000:0:0:0:0:", "64,192,2002,1,0,0:0:0:0:" };
        var guarded = ParseResult(LnTransformer.TransformHitObjects(colliding, timing, 4, LnMode.LnToNotes, LnDensity.HeadTail));
        Assert.Equal([1000, 2002], guarded.Select(p => p.Time).ToArray());
    }

    [Fact]
    public void NotesToLnExtendsNotesRespectsJacksBreaksAndLastNote()
    {
        var timing = new[] { "0,500,4,2,0,100,1,0" };
        var events = new[] { "2,3200,4000" };
        var lines = new[]
        {
            "64,192,1000,1,0,0:0:0:0:",
            "192,192,1000,5,0,0:0:0:0:",
            "64,192,2000,1,0,0:0:0:0:",
            "64,192,2125,1,0,0:0:0:0:",
            "320,192,3000,1,0,0:0:0:0:"
        };

        var outLines = LnTransformer.TransformHitObjects(lines, timing, 4, LnMode.NotesToLn, gap: LnGap.Beat1_4, eventLines: events);
        var parsed = ParseResult(outLines);
        Assert.Equal(
            [
                (64, 1000, true, 1875),
                (192, 1000, true, 1500),
                (64, 2000, false, (int?)null),
                (64, 2125, true, 2625),
                (320, 3000, true, 3200)
            ],
            parsed.Select(p => (p.X, p.Time, p.Hold, p.End)).ToArray());
    }
}
