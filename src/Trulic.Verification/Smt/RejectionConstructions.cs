using Trulic.Compiler.Analysis;
using Trulic.Compiler.Ast;
using Trulic.Compiler.Hir;

namespace Trulic.Verification.Smt;

internal sealed class RejectionConstructions
{
    private readonly ChannelSet _channels;
    private readonly RejectionScope _scope;
    private readonly BoundModule? _hir;

    private RejectionConstructions(ChannelSet channels, RejectionScope scope, BoundModule? hir)
    {
        _channels = channels;
        _scope = scope;
        _hir = hir;
    }

    /// <summary>The rejections <paramref name="fn"/> constructs. With <paramref name="hir"/>, a head written bare,
    /// such as <c>ZeroDivisor</c> or <c>Bad(code)</c>, counts as the case the typed IR resolves it to.</summary>
    public static RejectionConstructions For(FunctionDecl fn, RejectionScope scope, BoundModule? hir = null) =>
        new(RejectionChannels.Of(fn, scope.Domains), scope, hir);

    public ChannelSet Channels => _channels;

    /// <summary>As <see cref="IdentityOf(AstNode?)"/>, at the construct of <paramref name="node"/>.</summary>
    public string? IdentityOf(BoundNode? node) => IdentityOf(node?.Syntax);

    public string? IdentityOf(AstNode? node)
    {
        if (node is not (IdentifierExpr or QualifiedIdentifierExpr or CallExpr or ConstructExpr)
            || RejectionForms.Resolve(node) is not { } form)
            return null;
        if (form.Owner is null && node is not ConstructExpr)
            return BareCaseOf(node) is { } bare
                && RejectionHeads.Judge(form, _channels, _scope).Kind is { } kind && kind.Group.SameAs(bare.Union)
                ? kind.Identity
                : null;
        return RejectionHeads.Judge(form, _channels, _scope).Kind?.Identity;
    }

    /// <summary>The case a bare head names, when the typed IR resolves it to one; a value such as a local of an error
    /// type names none.</summary>
    private BareVariantValue? BareCaseOf(AstNode node) => _hir?.Owning(node).BareVariantOf(node);

    public string? RowIdentityOf(AstNode rejectsValue) =>
        RejectionForms.Resolve(rejectsValue) is { } form
        && RejectionHeads.Judge(form, _channels, _scope) is { Verdict: HeadVerdict.Resolved, Kind: { } kind }
            ? kind.Identity
            : null;
}
