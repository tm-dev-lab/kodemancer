using System.Globalization;
using Kodemancer.Presentation.Board;
using Kodemancer.Presentation.Settings;

namespace Kodemancer.Presentation.Shell;

/// <summary>M3-09: the words of live cost: tokens per model, unreadable spend lines, a model with no price.</summary>
public static class SpendText
{
    public const string TokensPerModel = "Tokens per model";

    /// <summary>What Narrator reads for the lane's details button (the visible word is "Show details").</summary>
    public const string ShowSpendDetails = "Show spend details";

    public const string HideSpendDetails = "Hide spend details";

    /// <summary>"claude-opus-4-5 450k" (frame 2's figures), with the model's dollars: "claude-opus-4-5 450k · $3.10".</summary>
    public static string ModelLine(ModelTokens m)
    {
        ArgumentNullException.ThrowIfNull(m);
        return m.Model + " " + Tokens(m.Tokens) + " · " + ShellText.Usd(m.Usd);
    }

    /// <summary>"950", "12.4k", "742k", "1.2M".</summary>
    public static string Tokens(long count) => count switch
    {
        < 1_000 => count.ToString(CultureInfo.InvariantCulture),
        < 100_000 => (count / 1_000m).ToString("0.#", CultureInfo.InvariantCulture) + "k",
        < 1_000_000 => (count / 1_000).ToString(CultureInfo.InvariantCulture) + "k",
        _ => (count / 1_000_000m).ToString("0.#", CultureInfo.InvariantCulture) + "M",
    };

    /// <summary>A skipped line is said, never dropped (behind Show details): "1 line of the spending record could not be read and is not counted".</summary>
    public static string Skipped(int lines) => lines == 1
        ? "1 line of the spending record could not be read and is not counted"
        : lines.ToString(CultureInfo.InvariantCulture) + " lines of the spending record could not be read and are not counted";

    /// <summary>Behind Show details: "The spending record could not be read; the figures are the last ones read (code)".</summary>
    public static string Unreadable(string code) => "The spending record could not be read; the figures are the last ones read (" + code + ")";

    /// <summary>
    /// M3-35 (audit B11): the main path's one plain line for every model that spent without a price, never naming the model or
    /// the connection (those are <see cref="NoPrice"/>, behind Show details). Still never a silent $0 (M3-27). Empty when every
    /// model is priced.
    /// </summary>
    public static IReadOnlyList<string> NoPricePlain(IReadOnlyList<UnpricedModel> models)
    {
        ArgumentNullException.ThrowIfNull(models);
        if (models.Count == 0)
            return [];
        var partly = models.All(m => m.Partly);
        if (models.Count == 1)
            return [partly ? "One AI model has no price for part of its work, so part of its spend may show as $0"
                : "One AI model has no price list, so its spend shows as $0"];
        return [models.Count.ToString(CultureInfo.InvariantCulture) + " AI models have no price list, so their spend "
            + (partly ? "may show" : "shows") + " as $0"];
    }

    /// <summary>M3-27's one sentence per model (behind Show details, and Settings' Models page): "No price found for m on c; spend shows as $0".</summary>
    public static string NoPrice(UnpricedModel m)
    {
        ArgumentNullException.ThrowIfNull(m);
        return m.Partly ? ModelsText.NoPricePartly(m.Model, m.Connection) : ModelsText.NoPriceFound(m.Model, m.Connection);
    }
}
