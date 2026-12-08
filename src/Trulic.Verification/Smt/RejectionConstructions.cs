using Trulic.Compiler.Analysis;
using Trulic.Compiler.Ast;

namespace Trulic.Verification.Smt;

internal sealed class RejectionConstructions
{
    private readonly ChannelSet _channels;
    private readonly RejectionScope _scope;

    private RejectionConstructions(ChannelSet channels, RejectionScope scope)
    {
        _channels = channels;
        _scope = scope;
    }

    public static RejectionConstructions For(FunctionDecl fn, RejectionScope scope) =>
        new(RejectionChannels.Of(fn, scope.Domains), scope);

    public ChannelSet Channels => _channels;

    public string? IdentityOf(AstNode? node)
    {
        if (node is not (QualifiedIdentifierExpr or CallExpr or ConstructExpr)
            || RejectionForms.Resolve(node) is not { } form
            || form.Owner is null && node is not ConstructExpr)
            return null;
        return RejectionHeads.Judge(form, _channels, _scope).Kind?.Identity;
    }

    public string? RowIdentityOf(AstNode rejectsValue) =>
        RejectionForms.Resolve(rejectsValue) is { } form
        && RejectionHeads.Judge(form, _channels, _scope) is { Verdict: HeadVerdict.Resolved, Kind: { } kind }
            ? kind.Identity
            : null;
}
