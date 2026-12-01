using Jatotrainer.Core.Builders;

namespace Jatotrainer.Core.Config;

// Stored in the user profile, outside the installation directory and independent of app version.
public sealed class ConverterPreferences
{
    public ConversionDirection Direction { get; set; }
    public bool FollowOsu { get; set; } = true;
    public bool IncludeFollowedChart { get; set; } = true;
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
    public string RateText { get; set; } = "1";
    public bool Pitch { get; set; } = true;
    public string OdText { get; set; } = "8";
    public string HpText { get; set; } = "5";
    public string MeterText { get; set; } = "12";
    public bool StrictSync { get; set; } = true;
    public bool Approximate { get; set; }
    public bool IncludeExternalAssets { get; set; }
    public List<ConverterCatalogSelection> Catalog { get; set; } = new();
}

public sealed record ConverterCatalogSelection(ConversionCatalogEntry Entry, bool IsSelected);
