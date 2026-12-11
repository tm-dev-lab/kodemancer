namespace Kodemancer.Core.Delivery;

/// <summary>Expected failure of a delivery file operation: a stable machine code plus human detail (DLV-008).</summary>
public sealed record DeliveryError(string Code, string Detail)
{
    public override string ToString() => $"{Code}: {Detail}";
}

/// <summary>Non-blocking remark from a parser, for example an unknown field (RPL-015: warned, never dropped silently).</summary>
public sealed record DeliveryWarning(string Code, string Detail);

/// <summary>Stable codes of <see cref="DeliveryError"/> and <see cref="DeliveryWarning"/>.</summary>
public static class DeliveryCodes
{
    public const string MissingFrontMatter = "missing_front_matter";
    public const string UnterminatedFrontMatter = "unterminated_front_matter";
    public const string InvalidYaml = "invalid_yaml";
    public const string MissingField = "missing_field";
    public const string WrongType = "wrong_type";
    public const string InvalidId = "invalid_id";
    public const string IdMismatch = "id_mismatch";
    public const string DuplicateId = "duplicate_id";
    public const string UnknownStatus = "unknown_status";
    public const string UnknownTier = "unknown_tier";
    public const string EmptyProof = "empty_proof";

    /// <summary>M3-22a: an empty <c>setup</c> or <c>setup_inputs</c> entry.</summary>
    public const string EmptySetup = "empty_setup";
    public const string MissingSection = "missing_section";
    public const string NoCriteria = "no_criteria";
    public const string UnknownField = "unknown_field";
    public const string ExternalEdit = "external_edit";
    public const string IoError = "io_error";

    /// <summary>Another handle kept the file locked through the short retry (Windows sharing); retry later.</summary>
    public const string FileBusy = "file_busy";
    public const string InvalidState = "invalid_state";
    public const string LockHeld = "lock_held";

    /// <summary>The run lock cannot record this process's start time, so other runs could not tell it is alive.</summary>
    public const string LockUnverifiable = "lock_unverifiable";
}
