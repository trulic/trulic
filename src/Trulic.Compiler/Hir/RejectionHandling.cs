using Trulic.Compiler.Ast;

namespace Trulic.Compiler.Hir;

/// <summary>How a <c>match</c> over a rejecting call takes the callee's rejections: the success type, the error
/// union with the kinds it carries, and, for a call that rejects through several channels, each channel's owner.</summary>
internal sealed record RejectionHandling(
    TypeRef Success, TypeRef Errors, string? ErrorsModule, IReadOnlyList<string> Kinds)
{
    public int SuccessAliasHops { get; init; }

    public string? ErrorsNamespace { get; init; }

    public bool SubjectEmits { get; init; }

    public IReadOnlyList<RejectionHandling>? Owners { get; init; }

    public bool Equals(RejectionHandling? other) =>
        other is not null
        && Success == other.Success
        && Errors == other.Errors
        && string.Equals(ErrorsModule, other.ErrorsModule, System.StringComparison.Ordinal)
        && string.Equals(ErrorsNamespace, other.ErrorsNamespace, System.StringComparison.Ordinal)
        && System.Linq.Enumerable.SequenceEqual(Kinds, other.Kinds)
        && SuccessAliasHops == other.SuccessAliasHops
        && SubjectEmits == other.SubjectEmits
        && (Owners is null
            ? other.Owners is null
            : other.Owners is not null && System.Linq.Enumerable.SequenceEqual(Owners, other.Owners));

    public override int GetHashCode() =>
        unchecked((Success.GetHashCode() * 397) ^ Errors.GetHashCode() ^ Kinds.Count ^ (SubjectEmits ? 1 : 0));
}
