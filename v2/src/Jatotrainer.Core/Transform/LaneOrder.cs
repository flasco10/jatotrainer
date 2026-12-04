using System.Globalization;
using Jatotrainer.Core.Osu;

namespace Jatotrainer.Core.Transform;

/// <summary>The built-in lane orders. Each is a rule, so it gives the right order for any key count.</summary>
public enum LanePreset
{
    Mirror,
    SwapHands,
    FlipHands,
    SwapPairs,
    RotateLeft,
    RotateRight,
    Random,
    RandomPerHand,
}

/// <summary>
/// A fixed reordering of a chart's columns, read left to right as the new lanes: on 4K, "2143" means the new lane 1
/// plays what column 2 had, lane 2 plays column 1, and so on. Mirror is the reverse order. Every column moves to exactly
/// one lane, so applying it to a whole map can never make two notes meet. Patterns are written with the plain column
/// numbers: "10" is column 10, and since 0 is never a column on its own, a 10K order needs no separators
/// ("21436587109"). Spaces or commas also work.
/// </summary>
public sealed class LaneOrder : IEquatable<LaneOrder>
{
    public const int MaxKeys = 18;
    private readonly int[] _sources;  // _sources[newLane] = original column, 0-based
    private readonly int[] _targets;  // _targets[originalColumn] = new lane, 0-based

    private LaneOrder(int[] sources)
    {
        _sources = sources;
        _targets = new int[sources.Length];
        for (var lane = 0; lane < sources.Length; lane++)
            _targets[sources[lane]] = lane;
    }

    public int Keys => _sources.Length;

    /// <summary>Original column (0-based) shown in each new lane, left to right.</summary>
    public IReadOnlyList<int> Sources => _sources;

    /// <summary>The new lane (0-based) a note in this original column moves to.</summary>
    public int LaneFor(int column) => _targets[column];

    public bool IsIdentity => _sources.Select((c, i) => c == i).All(x => x);
    public bool IsMirror => _sources.Select((c, i) => c == Keys - 1 - i).All(x => x);

    /// <summary>"2143"; "21436587109" for 10K; space-separated past 10K (digits alone would be ambiguous there).</summary>
    public string Pattern => Keys > 10
        ? string.Join(" ", _sources.Select(c => (c + 1).ToString(CultureInfo.InvariantCulture)))
        : string.Concat(_sources.Select(c => (c + 1).ToString(CultureInfo.InvariantCulture)));

    public override string ToString() => Pattern;
    public bool Equals(LaneOrder? other) => other is not null && _sources.SequenceEqual(other._sources);
    public override bool Equals(object? obj) => Equals(obj as LaneOrder);
    public override int GetHashCode() => _sources.Aggregate(17, (h, c) => h * 31 + c);

    public static LaneOrder Identity(int keys) => new(Enumerable.Range(0, CheckKeys(keys)).ToArray());
    public static LaneOrder Mirror(int keys) => new(Enumerable.Range(0, CheckKeys(keys)).Reverse().ToArray());

    /// <summary>Builds an order from 0-based source columns (must use each of 0..keys-1 once).</summary>
    public static LaneOrder FromSources(IReadOnlyList<int> sources)
    {
        CheckKeys(sources.Count);
        if (sources.Any(c => c < 0 || c >= sources.Count) || sources.Distinct().Count() != sources.Count)
            throw new ArgumentException("A lane order must use every column exactly once.");
        return new LaneOrder(sources.ToArray());
    }

    /// <summary>Parses a typed order for this key count. On failure, error is a message to show as is.</summary>
    public static bool TryParse(string? text, int keys, out LaneOrder? order, out string error)
    {
        order = null;
        error = "";
        if (keys < 1 || keys > MaxKeys)
        {
            error = $"Lane orders work on 1K to {MaxKeys}K.";
            return false;
        }
        var raw = (text ?? "").Trim();
        if (raw.Length == 0)
        {
            error = $"Type an order like {Preset(LanePreset.Mirror, keys).Pattern} (each of 1–{keys} once).";
            return false;
        }

        var numbers = new List<int>();
        if (raw.Any(ch => ch is ' ' or ',' or ';' or '-' or '/'))
        {
            foreach (var token in raw.Split([' ', ',', ';', '-', '/'], StringSplitOptions.RemoveEmptyEntries))
            {
                if (!int.TryParse(token, NumberStyles.None, CultureInfo.InvariantCulture, out var n))
                {
                    error = $"\"{token}\" isn't a column number.";
                    return false;
                }
                numbers.Add(n);
            }
        }
        else
        {
            for (var i = 0; i < raw.Length; i++)
            {
                var ch = raw[i];
                if (!char.IsAsciiDigit(ch))
                {
                    error = $"\"{ch}\" isn't a column number. Use the digits 1–9 and 10.";
                    return false;
                }
                if (ch == '1' && i + 1 < raw.Length && raw[i + 1] == '0')
                {
                    numbers.Add(10);  // 0 is never a column on its own, so "10" is always column 10
                    i++;
                }
                else if (ch == '0')
                {
                    error = "0 isn't a column. Column ten is written 10.";
                    return false;
                }
                else
                {
                    numbers.Add(ch - '0');
                }
            }
        }

        var outOfRange = numbers.Where(n => n < 1 || n > keys).Distinct().ToList();
        if (outOfRange.Count > 0)
        {
            error = $"{string.Join(", ", outOfRange)} isn't a column on {keys}K (columns are 1–{keys}).";
            return false;
        }
        var repeated = numbers.GroupBy(n => n).Where(g => g.Count() > 1).Select(g => g.Key).OrderBy(n => n).ToList();
        var missing = Enumerable.Range(1, keys).Except(numbers).ToList();
        if (repeated.Count > 0 || missing.Count > 0)
        {
            var parts = new List<string>();
            if (repeated.Count > 0) parts.Add($"{string.Join(", ", repeated)} {(repeated.Count == 1 ? "is" : "are")} repeated");
            if (missing.Count > 0) parts.Add($"{string.Join(", ", missing)} {(missing.Count == 1 ? "is" : "are")} missing");
            error = $"{keys}K needs each of 1–{keys} once: {string.Join(", ", parts)}.";
            return false;
        }

        order = new LaneOrder(numbers.Select(n => n - 1).ToArray());
        return true;
    }

    /// <summary>
    /// A built-in order for this key count. keepColumn (0-based) stays where it is and the rule runs over the other
    /// columns: used for the special (scratch) column of special-style maps. Odd key counts keep their middle column
    /// in the hand-based presets.
    /// </summary>
    public static LaneOrder Preset(LanePreset preset, int keys, Random? random = null, int? keepColumn = null)
    {
        CheckKeys(keys);
        var movable = Enumerable.Range(0, keys).Where(c => c != keepColumn).ToArray();
        var perm = PresetPermutation(preset, movable.Length, random ?? Random.Shared);
        var sources = Enumerable.Range(0, keys).ToArray();
        for (var i = 0; i < movable.Length; i++)
            sources[movable[i]] = movable[perm[i]];
        return new LaneOrder(sources);
    }

    /// <summary>Whether this preset can change anything at this key count (random-per-hand needs two columns a hand).</summary>
    public static bool IsAvailable(LanePreset preset, int keys, int? keepColumn = null)
    {
        var m = keys - (keepColumn is not null ? 1 : 0);
        return preset == LanePreset.RandomPerHand ? m >= 4 : m >= 2;
    }

    public static string Label(LanePreset preset) => preset switch
    {
        LanePreset.Mirror => "Mirror",
        LanePreset.SwapHands => "Swap hands",
        LanePreset.FlipHands => "Flip each hand",
        LanePreset.SwapPairs => "Swap pairs",
        LanePreset.RotateLeft => "Rotate left",
        LanePreset.RotateRight => "Rotate right",
        LanePreset.Random => "Random",
        LanePreset.RandomPerHand => "Random per hand",
        _ => preset.ToString(),
    };

    public static bool IsRandom(LanePreset preset) => preset is LanePreset.Random or LanePreset.RandomPerHand;

    // perm[i] = which of the m movable columns lane i shows.
    private static int[] PresetPermutation(LanePreset preset, int m, Random random)
    {
        var perm = Enumerable.Range(0, m).ToArray();
        if (m < 2)
            return perm;
        var half = m / 2;
        var rightStart = m - half;  // odd m: the middle column (index half) stays
        switch (preset)
        {
            case LanePreset.Mirror:
                Array.Reverse(perm);
                break;
            case LanePreset.SwapHands:
                for (var i = 0; i < half; i++)
                {
                    perm[i] = rightStart + i;
                    perm[rightStart + i] = i;
                }
                break;
            case LanePreset.FlipHands:
                Array.Reverse(perm, 0, half);
                Array.Reverse(perm, rightStart, half);
                if (half < 2)
                    Array.Reverse(perm);  // 2K/3K: a hand of one can't flip, so flip the whole
                break;
            case LanePreset.SwapPairs:
                for (var i = 0; i + 1 < m; i += 2)
                    (perm[i], perm[i + 1]) = (perm[i + 1], perm[i]);
                break;
            case LanePreset.RotateLeft:
                for (var i = 0; i < m; i++) perm[i] = (i + 1) % m;
                break;
            case LanePreset.RotateRight:
                for (var i = 0; i < m; i++) perm[i] = (i - 1 + m) % m;
                break;
            case LanePreset.Random:
                ShuffleUntilChanged(perm, 0, m, random);
                break;
            case LanePreset.RandomPerHand:
                if (half < 2)
                {
                    ShuffleUntilChanged(perm, 0, m, random);
                    break;
                }
                do
                {
                    Shuffle(perm, 0, half, random);
                    Shuffle(perm, rightStart, half, random);
                } while (perm.Select((c, i) => c == i).All(x => x));
                break;
        }
        return perm;
    }

    private static void ShuffleUntilChanged(int[] perm, int start, int count, Random random)
    {
        do Shuffle(perm, start, count, random);
        while (perm.Select((c, i) => c == i).All(x => x));
    }

    private static void Shuffle(int[] a, int start, int count, Random random)
    {
        for (var i = count - 1; i > 0; i--)
        {
            var j = random.Next(i + 1);
            (a[start + i], a[start + j]) = (a[start + j], a[start + i]);
        }
    }

    private static int CheckKeys(int keys) => keys is >= 1 and <= MaxKeys
        ? keys
        : throw new ArgumentException($"Lane orders work on 1K to {MaxKeys}K, not {keys}K.");

    /// <summary>
    /// The special (scratch) column of a special-style map ([General] SpecialStyle: 1): osu! puts it on the left, so
    /// column 0. Null for normal maps.
    /// </summary>
    public static int? SpecialColumn(OsuDocument doc)
        => OsuFile.GetKv(doc.GetSection("General"), "SpecialStyle")?.Trim() == "1" ? 0 : null;

    /// <summary>Same as <see cref="SpecialColumn(OsuDocument)"/>, reading only the [General] section of a file.</summary>
    public static int? SpecialColumn(string osuPath)
    {
        try
        {
            var inGeneral = false;
            foreach (var line in File.ReadLines(osuPath))
            {
                var t = line.Trim();
                if (t.StartsWith('['))
                {
                    if (inGeneral) break;
                    inGeneral = t == "[General]";
                    continue;
                }
                if (inGeneral && t.StartsWith("SpecialStyle", StringComparison.Ordinal))
                    return t[(t.IndexOf(':') + 1)..].Trim() == "1" ? 0 : null;
            }
        }
        catch (IOException) { }
        catch (UnauthorizedAccessException) { }
        return null;
    }
}
