using System.Globalization;
using Kodemancer.Core.Binding;
using Kodemancer.Core.Models;

namespace Kodemancer.Presentation.Settings;

/// <summary>
/// M3-15: the words of Settings › Advanced › Which AI does what (the tiers table and the reviewer rule of frame 4, moved to
/// Advanced by the Simple first frames) and of the catalog's price lines (M3-27). One file, so a wording review reads one place.
/// </summary>
public static class ModelsText
{
    public const string Title = "Which AI does what";
    public const string Intro = "Tasks use a kind of work, not a model. Switching a model applies from the next task.";
    public const string KindOfWork = "Kind of work";
    public const string Service = "AI service";
    public const string Model = "Model";
    public const string Effort = "Effort";
    public const string UsedFor = "Used for";
    public const string ModelPlaceholder = "Pick or type a model";
    public const string PickService = "Pick an AI service";
    public const string NoServices = "Add an AI service first, on the Settings page.";

    public static string TierName(Tier tier) => tier switch
    {
        Tier.Deep => "Deep",
        Tier.Standard => "Standard",
        _ => "Fast",
    };

    /// <summary>The frame's "Used for" column.</summary>
    public static string TierUsedFor(Tier tier) => tier switch
    {
        Tier.Deep => "Plans, complex tasks",
        Tier.Standard => "Normal tasks",
        _ => "Simple tasks",
    };

    public const string EffortDefault = "default";

    public static string EffortName(Effort? effort) => effort switch
    {
        null => EffortDefault,
        Core.Models.Effort.Low => "low",
        Core.Models.Effort.Medium => "medium",
        _ => "high",
    };

    // The reviewer rule (frame 4).
    public const string Reviewer = "Reviewer";
    public const string Uses = "uses";
    public const string FallsBackTo = "falls back to";
    public const string NoFallback = "nothing";
    public const string DifferentLab = "Require a different lab from the task's builder";

    /// <summary>The drawn explanation, computed from the choices: "Deep tasks are reviewed on Fast, so builder and reviewer never share a lab."</summary>
    public static string ReviewerExplanation(Tier uses, Tier? fallback, bool differentLab, IReadOnlyCollection<Tier> sameLab)
    {
        ArgumentNullException.ThrowIfNull(sameLab);
        if (!differentLab)
            return "Every task is reviewed on " + TierName(uses) + ".";
        if (sameLab.Count == 0)
            return "Tasks are reviewed on " + TierName(uses) + ", whose lab differs from every builder's.";
        var who = SettingsText.Words(sameLab.Select(TierName).ToList());
        return fallback is { } f
            ? who + " tasks are reviewed on " + TierName(f) + ", so builder and reviewer never share a lab."
            : who + " tasks share " + TierName(uses) + "'s lab and have no fallback, so they cannot be reviewed until one is chosen.";
    }

    // Inline errors (nothing saved).
    public const string ModelEmpty = "Pick a model, or type its name.";
    public const string NotSaved = "This change could not be saved, so nothing changed.";

    // The catalog (M3-27), behind "Show details" on each row.
    public const string LookingUp = "Looking up prices…";

    /// <summary>"Prices from models.dev, as of 10 Dec 2026." / "Prices from the copy built into Kodemancer."</summary>
    public static string PricesAsOf(DateTimeOffset? fetched) => fetched is { } at
        ? "Prices from models.dev, as of " + at.UtcDateTime.ToString("d MMM yyyy", CultureInfo.InvariantCulture) + "."
        : "Prices from the copy built into Kodemancer; it is updated from models.dev once a day when online.";

    /// <summary>"$3.00 in and $15.00 out per million tokens."</summary>
    public static string PricePerMillion(decimal input, decimal output) =>
        "$" + input.ToString("0.00", CultureInfo.InvariantCulture) + " in and $" + output.ToString("0.00", CultureInfo.InvariantCulture)
        + " out per million tokens.";

    /// <summary>The owner's sentence (M3-27): never a silent $0.</summary>
    public static string NoPriceFound(string model, string connection) => "No price found for " + model + " on " + connection + "; spend shows as $0";

    /// <summary>M3-13 review round 2: priced for some runs only.</summary>
    public static string NoPricePartly(string model, string connection) =>
        "No price was found for " + model + " on " + connection + " for part of its runs; part of its spend may show as $0";

    public const string CatalogOffline = "The live price list could not be reached; the last saved copy is used.";

    /// <summary>A Test with no model to ask.</summary>
    public const string TestNeedsModel = "Pick a model for it under Which AI does what, then test it.";
}
