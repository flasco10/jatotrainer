using System.Diagnostics;
using System.Text;
using System.Text.Json;
using System.Text.Json.Serialization;
using Jatotrainer.Core.Models;
using Jatotrainer.Core.Transform;

namespace Jatotrainer.Core.Config;

public sealed class AppConfig
{
    public ConverterPreferences Converter { get; set; } = new();
    public string? SongsDir { get; set; }
    public string RateMsdVersion { get; set; } = "0.72.3";
    public bool IncludeBaseMsd { get; set; }
    public string BaseMsdFormat { get; set; } = "{diff} [{msd} MSD]";
    public string Rates { get; set; } = "1.1, 1.2, 1.3";
    public string Format { get; set; } = RateBuilder.DefaultFormat;
    public bool Pitch { get; set; } = true;
    public bool ScaleOd { get; set; }
    public bool OdOverrideEnabled { get; set; } = true;
    public string OdOverride { get; set; } = "8";
    public bool HpOverrideEnabled { get; set; }
    public bool TrimRateAudio { get; set; } = true;
    public bool SendToOsu { get; set; } = true;
    public bool ReviewBeforeConvert { get; set; } = true;
    public bool DisableUpdateCheck { get; set; }  // set by hand in the config file to stop the launch-time check
    /// <summary>Last normal (not maximised) window: x, y in screen pixels; width, height in DIPs.</summary>
    public int[]? WindowRect { get; set; }
    public bool WindowMaximized { get; set; }
    public string HpOverride { get; set; } = "5";
    public int Bitrate { get; set; } = RateBuilder.DefaultBitrate;
    public LnMode LnMode { get; set; } = LnMode.Off;
    public LnDensity LnDensity { get; set; } = LnDensity.Head;
    public LnGap LnGap { get; set; } = LnGap.Beat1_4;
    public bool SidebarExpanded { get; set; } = true;
    public bool LogsExpanded { get; set; }
    public bool FollowOsu { get; set; } = true;
    public int PreviewNoteSpeed { get; set; } = 26;
    public double PreviewDimOpacity { get; set; } = 0.78;
    public double PreviewVolume { get; set; } = 0.7;
    public string? PreviewSkinName { get; set; }
    /// <summary>Lane orders the player saved by name. Each belongs to one key count. (The lane setting itself is
    /// not saved: it starts Off on every launch, so a restart never shuffles by surprise.)</summary>
    public List<SavedLaneOrder> LaneOrders { get; set; } = new();
}

public sealed class SavedLaneOrder
{
    public string Name { get; set; } = "";
    public int Keys { get; set; }
    public string Pattern { get; set; } = "";
}

public static class ConfigStore
{
    private sealed class LegacyConfig
    {
        [JsonPropertyName("songs_dir")] public string? SongsDir { get; set; }
        [JsonPropertyName("rates")] public string? Rates { get; set; }
        [JsonPropertyName("format")] public string? Format { get; set; }
        [JsonPropertyName("pitch")] public bool? Pitch { get; set; }
        [JsonPropertyName("od")] public bool? Od { get; set; }
        [JsonPropertyName("od_override_enabled")] public bool? OdOverrideEnabled { get; set; }
        [JsonPropertyName("od_override")] public JsonElement? OdOverride { get; set; }
        [JsonPropertyName("bitrate")] public int? Bitrate { get; set; }
        [JsonPropertyName("sidebar_expanded")] public bool? SidebarExpanded { get; set; }
        [JsonPropertyName("logs_expanded")] public bool? LogsExpanded { get; set; }
        [JsonPropertyName("follow_osu")] public bool? FollowOsu { get; set; }
    }

    public static string ConfigPath => Path.Combine(
        Environment.GetFolderPath(Environment.SpecialFolder.UserProfile),
        ".jatotrainer_v2.json");

    public static AppConfig Load(string? path = null)
    {
        var target = path ?? ConfigPath;
        try
        {
            if (File.Exists(target))
            {
                var cfg = JsonSerializer.Deserialize<AppConfig>(File.ReadAllText(target, Encoding.UTF8));
                if (cfg is not null)
                    return cfg;
            }

            // Migrate basic user preferences from v1 config on first launch.
            var legacyPath = Path.Combine(
                Environment.GetFolderPath(Environment.SpecialFolder.UserProfile),
                ".mania_multirate.json");
            if (path is null && File.Exists(legacyPath))
            {
                var legacy = JsonSerializer.Deserialize<LegacyConfig>(File.ReadAllText(legacyPath, Encoding.UTF8));
                if (legacy is not null)
                {
                    return new AppConfig
                    {
                        SongsDir = legacy.SongsDir,
                        Rates = legacy.Rates ?? "1.1, 1.2, 1.3",
                        Format = legacy.Format ?? RateBuilder.DefaultFormat,
                        Pitch = legacy.Pitch ?? true,
                        ScaleOd = legacy.Od ?? false,
                        OdOverrideEnabled = legacy.OdOverrideEnabled ?? true,
                        OdOverride = legacy.OdOverride is { ValueKind: JsonValueKind.String } s
                            ? (s.GetString() ?? "8")
                            : legacy.OdOverride is { ValueKind: JsonValueKind.Number } n
                                ? n.ToString()
                                : "8",
                        Bitrate = legacy.Bitrate is int br && RateBuilder.Bitrates.Contains(br) ? br : RateBuilder.DefaultBitrate,
                        SidebarExpanded = legacy.SidebarExpanded ?? true,
                        LogsExpanded = legacy.LogsExpanded ?? false,
                        FollowOsu = legacy.FollowOsu ?? true
                    };
                }
            }
        }
        catch
        {
            // Return defaults if config is unreadable.
        }
        return new AppConfig();
    }

    public static void Save(AppConfig config, string? path = null)
    {
        try
        {
            var target = path ?? ConfigPath;
            File.WriteAllText(target, JsonSerializer.Serialize(config, new JsonSerializerOptions { WriteIndented = true }), Encoding.UTF8);
        }
        catch
        {
            // Non-fatal.
        }
    }
}

public static class ShellHelper
{
    /// <summary>Opens an http(s) link in the default browser.</summary>
    public static bool OpenUrl(string url)
    {
        if (!Uri.TryCreate(url, UriKind.Absolute, out var uri) || (uri.Scheme != Uri.UriSchemeHttps && uri.Scheme != Uri.UriSchemeHttp))
            return false;
        try
        {
            Process.Start(new ProcessStartInfo { FileName = uri.AbsoluteUri, UseShellExecute = true });
            return true;
        }
        catch
        {
            return false;
        }
    }

    public static bool OpenFolder(string? path)
    {
        if (string.IsNullOrWhiteSpace(path))
            return false;
        try
        {
            var target = Path.GetFullPath(path);
            if (File.Exists(target))
                target = Path.GetDirectoryName(target)!;
            if (!Directory.Exists(target))
                return false;

            if (OperatingSystem.IsWindows())
            {
                Process.Start(new ProcessStartInfo { FileName = target, UseShellExecute = true });
            }
            else if (OperatingSystem.IsMacOS())
            {
                Process.Start("open", target);
            }
            else
            {
                Process.Start("xdg-open", target);
            }
            return true;
        }
        catch
        {
            return false;
        }
    }
}
