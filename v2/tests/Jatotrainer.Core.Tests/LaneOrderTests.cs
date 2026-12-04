using Jatotrainer.Core.Osu;
using Jatotrainer.Core.Transform;
using Xunit;

namespace Jatotrainer.Core.Tests;

public sealed class LaneOrderTests
{
    private static LaneOrder Parse(string text, int keys)
    {
        Assert.True(LaneOrder.TryParse(text, keys, out var order, out var error), error);
        return order!;
    }

    private static string Error(string text, int keys)
    {
        Assert.False(LaneOrder.TryParse(text, keys, out _, out var error));
        return error;
    }

    [Fact]
    public void ParsesDigitsTenAndSeparators()
    {
        var order = Parse("2143", 4);
        Assert.Equal(new[] { 1, 0, 3, 2 }, order.Sources);
        Assert.Equal(1, order.LaneFor(0));  // column 1 now plays in lane 2
        Assert.Equal("2143", order.Pattern);

        Assert.Equal("21436587109", Parse("21436587109", 10).Pattern);
        Assert.True(Parse("10987654321", 10).IsMirror);
        Assert.Equal("2143", Parse("2, 1 4-3", 4).Pattern);
        Assert.Equal("2 1 3 4 5 6 7 8 9 10 11 12", Parse("2 1 3 4 5 6 7 8 9 10 11 12", 12).Pattern);
        Assert.True(Parse("1234", 4).IsIdentity);
    }

    [Fact]
    public void ErrorsSayWhatIsWrong()
    {
        Assert.Equal("8 isn't a column on 7K (columns are 1–7).", Error("1234568", 7));
        Assert.Equal("7K needs each of 1–7 once: 5 is repeated, 6 is missing.", Error("1234557", 7));
        Assert.Equal("4K needs each of 1–4 once: 4 is missing.", Error("213", 4));
        Assert.Contains("0 isn't a column", Error("2140", 4));
        Assert.Contains("\"x\" isn't a column number", Error("21x3", 4));
        Assert.Contains("Type an order like 4321", Error("  ", 4));
    }

    [Theory]
    [InlineData(LanePreset.Mirror, 4, "4321")]
    [InlineData(LanePreset.SwapHands, 4, "3412")]
    [InlineData(LanePreset.SwapHands, 7, "5674123")]
    [InlineData(LanePreset.FlipHands, 4, "2143")]
    [InlineData(LanePreset.FlipHands, 7, "3214765")]
    [InlineData(LanePreset.SwapPairs, 7, "2143657")]
    [InlineData(LanePreset.RotateLeft, 4, "2341")]
    [InlineData(LanePreset.RotateRight, 4, "4123")]
    [InlineData(LanePreset.FlipHands, 3, "321")]  // a hand of one can't flip: the whole chart flips
    [InlineData(LanePreset.SwapHands, 2, "21")]
    public void PresetsFollowTheirRule(LanePreset preset, int keys, string expected)
        => Assert.Equal(expected, LaneOrder.Preset(preset, keys).Pattern);

    [Fact]
    public void RandomNeverKeepsTheOrderAndPerHandStaysInItsHand()
    {
        var random = new Random(7);
        for (var i = 0; i < 200; i++)
        {
            Assert.False(LaneOrder.Preset(LanePreset.Random, 4, random).IsIdentity);
            var perHand = LaneOrder.Preset(LanePreset.RandomPerHand, 7, random);
            Assert.False(perHand.IsIdentity);
            Assert.Equal(3, perHand.Sources[3]);  // the middle column stays
            Assert.All(perHand.Sources.Take(3), c => Assert.InRange(c, 0, 2));
            Assert.All(perHand.Sources.Skip(4), c => Assert.InRange(c, 4, 6));
        }
        Assert.Equal("21", LaneOrder.Preset(LanePreset.Random, 2, random).Pattern);
        Assert.False(LaneOrder.IsAvailable(LanePreset.Mirror, 1));
        Assert.False(LaneOrder.IsAvailable(LanePreset.RandomPerHand, 3));
        Assert.True(LaneOrder.IsAvailable(LanePreset.RandomPerHand, 4));
    }

    [Fact]
    public void ScratchColumnStaysWhenKept()
    {
        Assert.Equal("18765432", LaneOrder.Preset(LanePreset.Mirror, 8, keepColumn: 0).Pattern);
        for (var i = 0; i < 50; i++)
            Assert.Equal(0, LaneOrder.Preset(LanePreset.Random, 8, keepColumn: 0).Sources[0]);

        var doc = OsuFile.ParseText("osu file format v14\n[General]\nMode: 3\nSpecialStyle: 1\n[Difficulty]\nCircleSize:8\n[HitObjects]\n");
        Assert.Equal(0, LaneOrder.SpecialColumn(doc));
        Assert.Null(LaneOrder.SpecialColumn(OsuFile.ParseText("osu file format v14\n[General]\nMode: 3\n")));
    }

    [Fact]
    public void LaneOrderMovesNotesAndTagsTheName()
    {
        var lines = new List<string> { "64,192,1000,1,0,0:0:0:0:", "448,192,2000,128,0,2500:0:0:0:0:" };
        var order = Parse("2143", 4);
        var moved = MapMirror.MirrorObjects(lines, 4, null, null, order);
        Assert.StartsWith("192,", moved[0]);  // column 1 → lane 2
        Assert.StartsWith("320,", moved[1]);  // column 4 → lane 3
        Assert.Equal("Lanes 2143", MapMirror.TagFor(null, null, order));
        Assert.Equal("Mirror", MapMirror.TagFor(null, null, LaneOrder.Mirror(4)));
        Assert.Equal("Lanes 2143 1:30-2:00", MapMirror.TagFor(90_000, 120_000, order));
        Assert.Throws<ArgumentException>(() => MapMirror.MirrorObjects(lines, 7, null, null, order));
    }
}
