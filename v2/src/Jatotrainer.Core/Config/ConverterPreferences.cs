using Jatotrainer.Core.Builders;
using Jatotrainer.Core.Difficulty;

namespace Jatotrainer.Core.Config;

// Stored in the user profile, outside the installation directory and independent of app version.
public sealed class ConverterPreferences
{
    public int DefaultOptionsVersion { get; set; }
    public ConversionDirection Direction { get; set; }
    public bool FollowOsu { get; set; } = true;
    public ConverterProfile SmToOsu { get; set; } = new()
    {
        OutputPath = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.UserProfile), "Downloads")
    };
    public ConverterProfile OsuToSm { get; set; } = new();
}

public sealed class ConverterProfile
{
    public string SourcePath { get; set; } = "";
    public string OutputPath { get; set; } = "";
    public string FilterText { get; set; } = "";
    public bool RemoveMiniHolds { get; set; }
    public bool SeparatePackSongs { get; set; }
    public string MinimumHoldText { get; set; } = "50";
    public string OdText { get; set; } = "8";
    public string HpText { get; set; } = "5";
    public bool CorrectTimingDrift { get; set; } = true;
    public string? ExportAudioFormat { get; set; }
    public bool SyncMp3AsWav { get; set; } = true;
    public bool AutoSyncAudio { get; set; } = true;
    public bool StrictSync { get; set; } = true;
    public bool Approximate { get; set; } = true;
    public bool IncludeExternalAssets { get; set; } = true;
    public bool IncludeMsd { get; set; } = true;
    public string MsdVersion { get; set; } = MsdCalculator.DefaultVersion;
    public string MsdPlacement { get; set; } = "Prefix";
    public string MsdCustomTemplate { get; set; } = MsdCalculator.SuffixTemplate;
    public List<ConverterCatalogSelection> Catalog { get; set; } = new();
}

public sealed record ConverterCatalogSelection(
    ConversionCatalogEntry Entry, bool IsSelected, bool FromLibrary = false, bool Pinned = false);
