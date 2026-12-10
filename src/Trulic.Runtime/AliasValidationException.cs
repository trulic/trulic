namespace Trulic.Runtime;

/// <summary>A structured failure from a constrained alias's check.</summary>
public sealed class AliasValidationException : ArgumentException
{
    public AliasValidationException(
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

    public ValidationError Error { get; }

    public string RejectionKind { get; }

    public string? CheckLabel { get; }

    /// <summary>
    /// The typed rejection the failing check names: a member of the alias's
    /// <c>Rejection</c> type for a name the check declares inline, or the
    /// declared error member it names. A function whose <c>rejects</c> clause
    /// carries it returns it as its error instead of throwing (#751).
    /// </summary>
    public object? Rejection { get; }

    /// <summary>
    /// The alias whose check threw, when the Core-IR evaluator ran the check (ADR-0049): no emitted method of the
    /// alias throws then, so the throwing method's declaring type does not name it.
    /// </summary>
    internal string? EvaluatedOwner { get; set; }
}
