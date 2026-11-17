using Trulic.Compiler.Analysis;
using Trulic.Compiler.Ast;

namespace Trulic.Verification.Smt;

/// <summary>
/// The rejection a node in a function constructs, as the function's channels
/// judge it in its module's scope (<see cref="RejectionHeads"/>): rejection
/// completeness, producibility and the witness index key a kind by its
/// declaring identity (<see cref="RejectionKind.Identity"/>), so a whole
/// imported error and one behind a module qualifier
/// (<c>rejects L.E</c>) match the constructions and rows that name it.
/// </summary>
internal sealed class RejectionConstructions
{
    private readonly ChannelSet _channels;
    private readonly RejectionScope _scope;

    private RejectionConstructions(ChannelSet channels, RejectionScope scope)
    {
        _channels = channels;
        _scope = scope;
    }

    /// <summary>The channels <paramref name="fn"/> declares, resolved in
    /// <paramref name="scope"/>, the scope of its module.</summary>
    public static RejectionConstructions For(FunctionDecl fn, RejectionScope scope) =>
        new(RejectionChannels.Of(fn, scope.Domains), scope);

    public ChannelSet Channels => _channels;

    /// <summary>
    /// The identity of the kind <paramref name="node"/> constructs: a
    /// qualified member, a call over one or a braced construction. A bare
    /// name constructs only in braced form, where the clause carries one kind
    /// of that name. Null when the node constructs no kind a visible owner
    /// declares.
    /// </summary>
    public string? IdentityOf(AstNode? node)
    {
        if (node is not (QualifiedIdentifierExpr or CallExpr or ConstructExpr)
            || RejectionForms.Resolve(node) is not { } form
            || form.Owner is null && node is not ConstructExpr)
            return null;
        return RejectionHeads.Judge(form, _channels, _scope).Kind?.Identity;
    }

    /// <summary>The identity of the kind a <c>rejects</c> row names, among
    /// the kinds the clause carries; null when it names none of them.</summary>
    public string? RowIdentityOf(AstNode rejectsValue) =>
        RejectionForms.Resolve(rejectsValue) is { } form
        && RejectionHeads.Judge(form, _channels, _scope) is { Verdict: HeadVerdict.Resolved, Kind: { } kind }
            ? kind.Identity
            : null;
}
