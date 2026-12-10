using Kodemancer.Core.Models;

namespace Kodemancer.Core.Delivery;

/// <summary>
/// M3-04: the front matter of a <c>spec.md</c> without its body checks, so a reader can tell an idea (status
/// <see cref="IdeaStatus"/>: a title and a date, no sections yet; M3-08 writes them) from a spec before
/// <see cref="SpecDocument.Parse"/> asks for the four sections. <see cref="Status"/> is the raw code as written.
/// </summary>
public sealed record SpecHeader(string Id, string Title, string Status, string? Date)
{
    public const string IdeaStatus = "IDEA";

    public bool IsIdea => Status == IdeaStatus;

    /// <summary>Reads <c>id</c>, <c>title</c>, <c>status</c> and the optional <c>date</c>; bad input is a coded error.</summary>
    public static Result<SpecHeader, DeliveryError> Parse(string text)
    {
        ArgumentNullException.ThrowIfNull(text);
        var parsed = FrontMatter.Parse(text);
        if (!parsed.TryGetValue(out var doc))
            return parsed.Error;
        var id = doc.RequireString("id");
        var title = doc.RequireString("title");
        var status = doc.RequireString("status");
        foreach (var field in new[] { id, title, status })
        {
            if (!field.IsSuccess)
                return field.Error;
        }
        if (!DeliveryIds.IsValid(id.Value))
            return new DeliveryError(DeliveryCodes.InvalidId, $"spec id '{id.Value}' is not valid (DLV-007)");
        var date = doc.RequireString("date");
        return new SpecHeader(id.Value, title.Value, status.Value, date.IsSuccess ? date.Value : null);
    }
}
