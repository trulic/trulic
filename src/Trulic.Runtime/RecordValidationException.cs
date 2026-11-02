namespace Trulic.Runtime;

/// <summary>
/// A structured failure from a checked record's fail-fast guard: the
/// validating constructor of a shape or an entity whose <c>check</c> fails,
/// or a generated entry point handed a record argument that fails one. It
/// names the first failing check, as <see cref="AliasValidationException"/>
/// does for an alias.
/// </summary>
public sealed class RecordValidationException : ArgumentException
{
    public RecordValidationException(
        ValidationError error,
        string rejectionKind,
        string? checkLabel,
        string? paramName = null,
        string? message = null,
        object? rejection = null)
        : base(message ?? error?.Message ?? $"Validation failed for rejection '{rejectionKind}'", paramName)
    {
        Rejection = rejection;
        Error = error ?? throw new ArgumentNullException(nameof(error));
        RejectionKind = string.IsNullOrWhiteSpace(rejectionKind)
            ? throw new ArgumentException("A rejection kind is required.", nameof(rejectionKind))
            : rejectionKind;
        CheckLabel = checkLabel;
    }

    /// <summary>The failure, with the record's name as its path.</summary>
    public ValidationError Error { get; }

    /// <summary>The identity of the rejection the failing check names:
    /// module, owner and member.</summary>
    public string RejectionKind { get; }

    /// <summary>The failing check's label, or null.</summary>
    public string? CheckLabel { get; }

    /// <summary>
    /// The typed rejection the failing check names: a member of the record's
    /// <c>Rejection</c> type for a name the check declares inline, or the
    /// declared error member it names. Null for a check that names a text.
    /// </summary>
    public object? Rejection { get; }
}
