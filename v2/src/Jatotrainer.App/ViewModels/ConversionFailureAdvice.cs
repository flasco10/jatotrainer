using Jatotrainer.Core.Builders;

namespace Jatotrainer.App.ViewModels;

internal sealed record ConversionRecovery(string Advice, bool DisableStrictSync, bool EnableApproximation,
    bool EnableExternalAssets, bool DisableMsd);

internal static class ConversionFailureAdvice
{
    public static ConversionRecovery For(IReadOnlyList<string> failures, ConversionDirection direction,
        bool strictSync, bool approximate, bool externalAssets, bool includeMsd)
    {
        bool Has(string text) => failures.Any(f => f.Contains(text, StringComparison.OrdinalIgnoreCase));
        var advice = new List<string>();
        var disableSync = direction == ConversionDirection.OsuToSm && strictSync && Has("StepMania tick grid would shift judgments");
        if (disableSync)
            advice.Add("Disable Strict sync, then export again. This accepts the measured timing deviation shown in the error details.");
        var enableApprox = !approximate && (Has("enable gameplay approximations") || Has("enable approximations")
            || Has("Gameplay attacks require approximations") || Has("Custom hitsound files cannot be preserved"));
        if (enableApprox)
            advice.Add("Enable Allow gameplay approximations, then export again. Unsupported gameplay effects will be omitted or approximated.");
        var missingAudio = Has("required audio") || Has("Missing audio attachment") || Has("no music filename") || Has("Missing attachment:");
        var enableExternal = direction == ConversionDirection.SmToOsu && !externalAssets && missingAudio;
        if (enableExternal)
            advice.Add("Enable Include external attachments within pack if the audio is shared by the pack. If it still fails, restore the audio and correct the chart's MUSIC path.");
        else if (missingAudio)
            advice.Add("Restore the missing audio and correct its chart reference. Shared StepMania audio must be inside the chart's pack folder.");
        var disableMsd = direction == ConversionDirection.SmToOsu && includeMsd && Has("MSD ")
            && (Has("is unavailable") || Has("could not calculate this chart") || Has("wrong calculator revision"));
        if (disableMsd)
            advice.Add("Disable Add MSD to difficulty name to export without a rating, or reinstall the bundled calculator libraries.");
        if (Has("FFmpeg is required"))
            advice.Add("Install or restore FFmpeg next to the app, then restart it. For rate-only failures, you can also try rate 1.0; charts needing audio padding still require FFmpeg.");
        if (Has("output folder"))
            advice.Add("Choose an existing, writable output folder, then export again.");
        if (Has("collide") || Has("zero length") || Has("collapses to zero"))
            advice.Add("This chart has notes or holds that overlap on the destination timing grid. Edit the conflicting notes or choose another chart; disabling Strict sync will not fix note collisions.");
        if (Has("Keysounded notes require audio mixing") || Has("Auto keysounds need audio mixing"))
            advice.Add("Keysounded charts need their audio mixed into one track before conversion. Changing Strict sync will not resolve this.");
        if (Has("numeric rate") || Has("Rate must be between"))
            advice.Add("Enter a numeric rate from 0.1 to 5, such as 1 or 1.2, then export again.");
        if (Has("OD and HP must") || Has("OD/HP must"))
            advice.Add("Enter OD and HP values between 0 and 10.");
        if (Has("MSD name template") || Has("placeholders"))
            advice.Add("Correct the custom MSD template using {diff} and {msd}, or select Prefix or Suffix.");
        if (advice.Count == 0)
            advice.Add("Review the error details below. Check the source chart, required files and output-folder permissions, then try again.");
        return new(string.Join(Environment.NewLine + Environment.NewLine, advice.Distinct()), disableSync, enableApprox, enableExternal, disableMsd);
    }
}
