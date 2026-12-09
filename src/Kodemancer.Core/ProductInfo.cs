namespace Kodemancer.Core;

/// <summary>Product identity shown by every surface (CLI, app, receipts).</summary>
public static class ProductInfo
{
    public const string Name = "Kodemancer";
    public const string Maker = "TM Dev Lab";
    public const string Tagline = "The coding agent that proves what it delivered.";

    public static string Version =>
        typeof(ProductInfo).Assembly.GetName().Version?.ToString(3) ?? "0.0.0";

    public static string Banner => $"{Name} {Version} by {Maker}. {Tagline}";
}
