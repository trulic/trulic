namespace Trulic.Runtime;

/// <summary>A structured failure from a refined alias's fail-fast construction path.</summary>
public sealed class AliasValidationException : ArgumentException
{
    public AliasValidationException(
        ValidationError error,
        string rejectionKind,
        string? checkLabel,
        string? paramName = null,
        string? message = null)
        : base(message ?? error?.Message ?? $"Validation failed for rejection '{rejectionKind}'", paramName)
    {
        Error = error ?? throw new ArgumentNullException(nameof(error));
        RejectionKind = string.IsNullOrWhiteSpace(rejectionKind)
            ? throw new ArgumentException("A rejection kind is required.", nameof(rejectionKind))
            : rejectionKind;
        CheckLabel = checkLabel;
    }

    public ValidationError Error { get; }

    public string RejectionKind { get; }

    public string? CheckLabel { get; }
}
