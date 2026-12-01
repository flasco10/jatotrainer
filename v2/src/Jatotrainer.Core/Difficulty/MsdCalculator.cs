using System.Collections.Concurrent;
using System.Globalization;
using System.Runtime.InteropServices;

namespace Jatotrainer.Core.Difficulty;

public static class MsdCalculator
{
    public const string DefaultVersion = "0.72.3";
    public static IReadOnlyList<string> Versions { get; } = new[] { "0.72.3", "0.73.0", "0.75.0" };
    public const string PrefixTemplate = "[{msd} MSD] {diff}";
    public const string SuffixTemplate = "{diff} [{msd} MSD]";

    [UnmanagedFunctionPointer(CallingConvention.Cdecl)]
    private delegate int CalculateNative(uint[] notes, float[] times, int count, out float overall);
    [UnmanagedFunctionPointer(CallingConvention.Cdecl)]
    private delegate int GetVersionNative();
    private static readonly ConcurrentDictionary<string, Lazy<CalculateNative>> Calculators = new();

    public static string? ValidateTemplate(string template)
    {
        if (string.IsNullOrWhiteSpace(template) || !template.Contains("{diff}") || !template.Contains("{msd}"))
            return "The MSD name template must contain {diff} and {msd}.";
        var rest = template.Replace("{diff}", "").Replace("{msd}", "");
        if (rest.IndexOfAny(new[] { '{', '}', '\r', '\n' }) >= 0)
            return "Use only {diff} and {msd} placeholders, on a single line.";
        return null;
    }

    public static string FormatName(string difficulty, double msd, string template)
    {
        if (ValidateTemplate(template) is { } error) throw new ArgumentException(error);
        if (!double.IsFinite(msd) || msd < 0) throw new ArgumentOutOfRangeException(nameof(msd));
        return template.Replace("{msd}", msd.ToString("F2", CultureInfo.InvariantCulture))
            .Replace("{diff}", difficulty).Trim();
    }

    // Object timestamps already include the requested conversion rate. Never apply it a second time.
    // Hold heads count as notes; hold tails do not. Simultaneous notes form a single bitmask row.
    public static double Calculate(IReadOnlyList<(int StartMs, int Column, int? EndMs)> objects, string version)
    {
        if (!Versions.Contains(version)) throw new ArgumentException("Choose a supported MSD calculator version.");
        if (objects.Any(o => o.Column is < 0 or > 3)) throw new ArgumentException("MSD calculation requires a 4K chart.");
        var rows = objects.GroupBy(o => o.StartMs).OrderBy(g => g.Key).ToList();
        if (rows.Count <= 1) return 0;
        var masks = rows.Select(g => g.Aggregate(0u, (mask, o) => mask | (1u << o.Column))).ToArray();
        var times = rows.Select(g => g.Key / 1000f).ToArray();
        var calculate = Calculators.GetOrAdd(version, v => new Lazy<CalculateNative>(() => Load(v))).Value;
        var status = calculate(masks, times, rows.Count, out var rating);
        if (status != 0 || !float.IsFinite(rating) || rating < 0)
            throw new InvalidOperationException($"MSD {version} could not calculate this chart (code {status}).");
        return rating;
    }

    private static CalculateNative Load(string version)
    {
        var name = OperatingSystem.IsWindows() ? $"jato_msd_{version}.dll" : $"libjato_msd_{version}.so";
        var path = Path.Combine(AppContext.BaseDirectory, "minacalc", name);
        try
        {
            var handle = NativeLibrary.Load(path);
            var getVersion = Marshal.GetDelegateForFunctionPointer<GetVersionNative>(NativeLibrary.GetExport(handle, "jato_calc_version"));
            var expected = version switch { "0.72.3" => 505, "0.73.0" => 514, "0.75.0" => 527, _ => -1 };
            if (getVersion() != expected)
            {
                NativeLibrary.Free(handle);
                throw new InvalidOperationException($"MSD {version} library has the wrong calculator revision. Reinstall the bundled calculators.");
            }
            // Keep each module loaded for the process lifetime: its delegate points into this module.
            return Marshal.GetDelegateForFunctionPointer<CalculateNative>(NativeLibrary.GetExport(handle, "jato_msd"));
        }
        catch (Exception ex) when (ex is DllNotFoundException or BadImageFormatException or EntryPointNotFoundException)
        {
            throw new InvalidOperationException($"MSD {version} is unavailable. Rebuild/bundle the native calculators or disable MSD naming.", ex);
        }
    }
}
