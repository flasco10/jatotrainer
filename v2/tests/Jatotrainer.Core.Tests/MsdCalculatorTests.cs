using Jatotrainer.Core.Difficulty;
using Xunit;

namespace Jatotrainer.Core.Tests;

public sealed class MsdCalculatorTests
{
    [Theory]
    [InlineData("0.72.3", 7.451)]
    [InlineData("0.73.0", 7.451)]
    [InlineData("0.75.0", 7.181994)]
    public void PinnedCalculatorsMatchReferenceStreamAndStayStableAcrossCalls(string version, double expected)
    {
        var notes = Enumerable.Range(0, 1200).Select(i => (i * 125, i % 4, (int?)null)).ToArray();
        Assert.InRange(MsdCalculator.Calculate(notes, version), expected - .002, expected + .002);
        var other = notes.Select(n => (n.Item1 / 2, n.Item2, n.Item3)).ToArray();
        Assert.True(MsdCalculator.Calculate(other, version) > expected);
        Assert.InRange(MsdCalculator.Calculate(notes, version), expected - .002, expected + .002);
    }

    [Theory]
    [InlineData("0.72.3")]
    [InlineData("0.73.0")]
    [InlineData("0.75.0")]
    public void ChordsAreGroupedAndHoldTailsDoNotChangeMsd(string version)
    {
        var taps = Enumerable.Range(0, 600).SelectMany(i => new[]
        {
            (i * 250, i % 4, (int?)null), (i * 250, (i + 1) % 4, (int?)null)
        }).ToArray();
        var holds = taps.Select(n => (n.Item1, n.Item2, (int?)(n.Item1 + 50))).Reverse().ToArray();
        Assert.Equal(MsdCalculator.Calculate(taps, version), MsdCalculator.Calculate(holds, version), 4);
    }

    [Fact]
    public void NamesUseInvariantMsdAndPreserveOriginalDifficulty()
    {
        Assert.Equal("[24.56 MSD] Hard x1.2", MsdCalculator.FormatName("Hard x1.2", 24.56, MsdCalculator.PrefixTemplate));
        Assert.Equal("Hard x1.2 [24.56 MSD]", MsdCalculator.FormatName("Hard x1.2", 24.56, MsdCalculator.SuffixTemplate));
        Assert.Equal("Level 24.56 - Hard x1.2", MsdCalculator.FormatName("Hard x1.2", 24.56, "Level {msd} - {diff}"));
        Assert.NotNull(MsdCalculator.ValidateTemplate("{diff}"));
        Assert.NotNull(MsdCalculator.ValidateTemplate("{msd} {other} {diff}"));
        Assert.NotNull(MsdCalculator.ValidateTemplate("{diff}\n{msd}"));
        Assert.Throws<ArgumentException>(() => MsdCalculator.Calculate(new[] { (0, 4, (int?)null), (100, 0, (int?)null) }, "0.72.3"));
        Assert.Throws<ArgumentException>(() => MsdCalculator.Calculate(Array.Empty<(int, int, int?)>(), "unsupported"));
    }
}
