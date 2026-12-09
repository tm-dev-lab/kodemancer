using System.Text.Json;

namespace Kodemancer.Core.Models;

/// <summary>A tool offered to the model: name, description and JSON-Schema parameters (PRV-002).</summary>
public sealed record ToolDefinition
{
    public ToolDefinition(string name, string description, JsonElement parametersSchema)
    {
        Name = name;
        Description = description;
        // Clone detaches the schema from its JsonDocument, so disposing the document is safe.
        ParametersSchema = parametersSchema.Clone();
    }

    public string Name { get; }

    public string Description { get; }

    public JsonElement ParametersSchema { get; }

    public bool Equals(ToolDefinition? other) =>
        other is not null
        && Name == other.Name
        && Description == other.Description
        && JsonElement.DeepEquals(ParametersSchema, other.ParametersSchema);

    public override int GetHashCode() => HashCode.Combine(Name, Description);
}
