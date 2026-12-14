using Trulic.Compiler.Analysis;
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
    public static RejectionConstructions For(BoundFunctionDecl fn, RejectionScope scope, BoundModule? hir = null) =>
        new(fn.ChannelsIn(scope.Domains), scope, hir);

    public ChannelSet Channels => _channels;

    public string? IdentityOf(BoundNode? node)
    {
        if (node is BoundExpr expr)
            node = HirBinder.Unwrap(expr);
        if (node is not (BoundReference or BoundPath or BoundCall or BoundRecord or BoundMap)
            || node.Synthesized
            || RejectionForms.Resolve(node.Syntax) is not { } form)
            return null;
        if (form.Owner is null && node is not BoundRecord and not BoundMap)
            return BareCaseOf(node) is { } bare
                && RejectionHeads.Judge(form, _channels, _scope).Kind is { } kind && kind.Group.SameAs(bare.Union)
                ? kind.Identity
                : null;
        return RejectionHeads.Judge(form, _channels, _scope).Kind?.Identity;
    }

    /// <summary>The case a bare head names, when the typed IR resolves it to one; a value such as a local of an error
    /// type names none.</summary>
    private BareVariantValue? BareCaseOf(BoundNode node) => _hir?.Owning(node).BareVariantOf(node.Syntax);

    public string? RowIdentityOf(BoundExpr rejectsValue)
    {
        var unwrapped = HirBinder.Unwrap(rejectsValue);
        return !unwrapped.Synthesized
            && RejectionForms.Resolve(unwrapped.Syntax) is { } form
            && RejectionHeads.Judge(form, _channels, _scope) is { Verdict: HeadVerdict.Resolved, Kind: { } kind }
                ? kind.Identity
                : null;
    }
}
