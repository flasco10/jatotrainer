using System.Text;
using System.Text.Json;

namespace Jatotrainer.Core.Config;

public sealed class PackDraftEntry
{
    public string Path { get; set; } = "";
    public string Rates { get; set; } = "1";
    public string? Diffname { get; set; }
    public string? Artist { get; set; }
    public string? ArtistUnicode { get; set; }
    public string? Tags { get; set; }
    public bool Pitch { get; set; } = true;
    public bool Mirror { get; set; }
    /// <summary>Lane order pattern ("2143"); null = none, or the old Mirror flag.</summary>
    public string? Lanes { get; set; }
    public bool VariousArtists { get; set; }
}

public sealed class PackDraft
{
    public string Name { get; set; } = "";
    public string Creator { get; set; } = "";
    public string Od { get; set; } = "8";
    public string Hp { get; set; } = "5";
    public string AudioQuality { get; set; } = "Original";
    public bool VariousArtists { get; set; }
    public bool IncludeArtistInDiffname { get; set; }
    public bool Backgrounds8Bit { get; set; }
    public bool Pitch { get; set; } = true;
    public List<PackDraftEntry> Entries { get; set; } = new();
}

public sealed class MarathonDraftEntry
{
    public string Path { get; set; } = "";
    public double Rate { get; set; } = 1.0;
    public bool Pitch { get; set; } = true;
    public bool Mirror { get; set; }
    /// <summary>Lane order pattern ("2143"); null = none, or the old Mirror flag.</summary>
    public string? Lanes { get; set; }
    public double BreakAfter { get; set; }
    public double? Weight { get; set; }
    public int? Row { get; set; }
    public double FocusX { get; set; } = 0.5;
    public double FocusY { get; set; } = 0.5;
    public double Zoom { get; set; } = 1.0;
    public string? BackgroundPath { get; set; }
}

public sealed class MarathonDraft
{
    public string Name { get; set; } = "";
    public string Creator { get; set; } = "";
    public string Version { get; set; } = "Marathon";
    public string Od { get; set; } = "8";
    public string Hp { get; set; } = "5";
    public int Bitrate { get; set; } = 192;
    public bool Trim { get; set; } = true;
    public bool StopAtLastNote { get; set; }
    public bool SizeTilesByLength { get; set; }
    public int Gap { get; set; } = 4;
    public int? PerRow { get; set; } = 4;
    public List<MarathonDraftEntry> Entries { get; set; } = new();
}

public static class DraftStore
{
    private static readonly JsonSerializerOptions JsonOptions = new()
    {
        WriteIndented = true
    };

    public static string DraftPath(string configPath, string kind)
    {
        var dir = Path.GetDirectoryName(Path.GetFullPath(configPath)) ?? ".";
        return Path.Combine(dir, $".jatotrainer_{kind}_draft.json");
    }

    public static void SaveDraft<T>(string path, T draft)
    {
        var full = Path.GetFullPath(path);
        var dir = Path.GetDirectoryName(full) ?? ".";
        Directory.CreateDirectory(dir);
        var tmp = Path.Combine(dir, $".jato-draft-{Guid.NewGuid():N}.tmp");
        try
        {
            var json = JsonSerializer.Serialize(draft, JsonOptions);
            using (var fs = new FileStream(tmp, FileMode.Create, FileAccess.Write, FileShare.None))
            using (var writer = new StreamWriter(fs, new UTF8Encoding(false)))
            {
                writer.Write(json);
                writer.Flush();
                fs.Flush(flushToDisk: true);
            }
            File.Move(tmp, full, overwrite: true);
        }
        finally
        {
            if (File.Exists(tmp))
            {
                try { File.Delete(tmp); } catch { }
            }
        }
    }

    public static T? LoadDraft<T>(string path) where T : class
    {
        try
        {
            if (!File.Exists(path))
                return null;
            var json = File.ReadAllText(path, Encoding.UTF8);
            return JsonSerializer.Deserialize<T>(json);
        }
        catch
        {
            return null;
        }
    }

    public static void ClearDraft(string path)
    {
        try
        {
            if (File.Exists(path))
                File.Delete(path);
        }
        catch
        {
        }
    }

    public static string DraftSummary(string? name, int count, string itemWord = "charts")
    {
        var clean = string.IsNullOrWhiteSpace(name) ? "Untitled" : name.Trim();
        var singular = itemWord.EndsWith('s') && itemWord.Length > 1 ? itemWord[..^1] : itemWord;
        var unit = count == 1 ? singular : itemWord;
        return $"{clean} ({count} {unit})";
    }
}
