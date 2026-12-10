using System.Globalization;
using System.Text;
using Kodemancer.Core.Delivery;
using Kodemancer.Core.Delivery.Planner;
using Kodemancer.Core.Models;

namespace Kodemancer.Hosting.Delivery;

/// <summary>Stable codes of ideas.</summary>
public static class IdeaCodes
{
    /// <summary>The title is empty or spans lines.</summary>
    public const string InvalidTitle = "idea_invalid_title";

    /// <summary>The spec folder is not an idea (no spec.md with status IDEA).</summary>
    public const string NotAnIdea = "not_an_idea";
}

/// <summary>
/// M3-08: an idea is a spec folder whose <c>spec.md</c> has only front matter with status <see cref="SpecHeader.IdeaStatus"/>,
/// a title and the date it was added (the format <see cref="SpecHeader.Parse"/> reads). <see cref="ToDraft"/> is the status
/// transition planning makes: the idea becomes planner progress (the title is the request) and its spec.md goes, so the
/// planner writes the real spec. Running the planner is a later task.
/// </summary>
public static class IdeaService
{
    /// <summary>Writes a new idea under the next free numeric spec id ("001", "002"...); returns that id.</summary>
    public static Result<string, DeliveryError> Create(DeliveryPaths paths, string title, TimeProvider clock)
    {
        ArgumentNullException.ThrowIfNull(paths);
        ArgumentNullException.ThrowIfNull(clock);
        var clean = title?.Trim() ?? "";
        if (clean.Length == 0 || clean.Contains('\n') || clean.Contains('\r'))
            return new DeliveryError(IdeaCodes.InvalidTitle, "an idea needs a one-line title");
        try
        {
            var id = NextId(paths);
            var date = DateOnly.FromDateTime(clock.GetUtcNow().UtcDateTime).ToString("yyyy-MM-dd", CultureInfo.InvariantCulture);
            var quoted = "\"" + clean.Replace("\\", "\\\\", StringComparison.Ordinal).Replace("\"", "\\\"", StringComparison.Ordinal) + "\"";
            var text = $"---\nid: \"{id}\"\ntitle: {quoted}\nstatus: {SpecHeader.IdeaStatus}\ndate: {date}\n---\n";
            var written = AtomicFile.Write(paths.SpecFile(id), Encoding.UTF8.GetBytes(text), null);
            return written.IsSuccess ? id : written.Error;
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            return new DeliveryError(DeliveryCodes.IoError, ex.Message);
        }
    }

    /// <summary>Idea to draft: planner progress with the idea's title as the request, then the idea's spec.md is removed.</summary>
    public static DeliveryError? ToDraft(DeliveryPaths paths, string specId)
    {
        ArgumentNullException.ThrowIfNull(paths);
        if (!DeliveryIds.IsValid(specId))
            return new DeliveryError(DeliveryCodes.InvalidId, $"spec id '{specId}' is not valid");
        try
        {
            var file = paths.SpecFile(specId);
            if (!File.Exists(file))
                return new DeliveryError(IdeaCodes.NotAnIdea, $"spec '{specId}' has no spec.md");
            var header = SpecHeader.Parse(Encoding.UTF8.GetString(File.ReadAllBytes(file)));
            if (!header.TryGetValue(out var h))
                return header.Error;
            if (!h.IsIdea)
                return new DeliveryError(IdeaCodes.NotAnIdea, $"spec '{specId}' is {h.Status}, not {SpecHeader.IdeaStatus}");
            if (new PlannerStore(paths, specId).Save(PlannerState.Start(specId, h.Title)) is { } error)
                return error;
            File.Delete(file);
            return null;
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            return new DeliveryError(DeliveryCodes.IoError, ex.Message);
        }
    }

    /// <summary>The next free numeric spec id ("001", "002"...) over spec folders and state files; also a new feature's (M3-14).</summary>
    public static string NextId(DeliveryPaths paths)
    {
        var specsDir = Path.Combine(paths.Root, "specs");
        var names = Directory.Exists(specsDir) ? Directory.EnumerateDirectories(specsDir).Select(Path.GetFileName).OfType<string>() : [];
        var planners = Directory.Exists(paths.StateDir)
            ? Directory.EnumerateFiles(paths.StateDir, "*.json").Select(Path.GetFileName).OfType<string>().Select(f => f.Split('.')[0])
            : [];
        var max = names.Concat(planners).Select(n => int.TryParse(n, NumberStyles.None, CultureInfo.InvariantCulture, out var v) ? v : 0).DefaultIfEmpty(0).Max();
        return (max + 1).ToString("D3", CultureInfo.InvariantCulture);
    }
}
