using System.Collections.Immutable;

namespace Trulic.Compiler.CoreIr;

internal abstract record CoreStmt(CoreOrigin Origin) : CoreNode(Origin);

internal sealed record CoreLet(CoreOrigin Origin, CoreLocal Local, CoreExpr Value) : CoreStmt(Origin);

internal sealed record CoreReturn(CoreOrigin Origin, CoreExpr Value) : CoreStmt(Origin);

internal sealed record CoreReject(CoreOrigin Origin, CoreExpr Error) : CoreStmt(Origin);

internal sealed record CoreEmit(CoreOrigin Origin, CoreExpr Event) : CoreStmt(Origin);

internal sealed record CoreIf(CoreOrigin Origin, CoreExpr Condition, CoreBlock Then, CoreBlock? Else) : CoreStmt(Origin);

internal sealed record CoreExprStatement(CoreOrigin Origin, CoreExpr Expression) : CoreStmt(Origin);

/// <summary>A body that runs in one frame. <see cref="NeedsLandingCatch"/> holds when a landing or a record check in it
/// rejects through the enclosing function's channels, so the frame turns that rejection into the function's
/// error result.</summary>
internal sealed record CoreBody(CoreOrigin Origin, CoreBlock Block, bool NeedsLandingCatch) : CoreNode(Origin);

/// <summary>A <c>check</c>: <see cref="Condition"/> holds, else <see cref="Rejects"/> is the rejection.
/// <see cref="NeedsLandingCatch"/> holds when the condition lands a value that rejects through the caller.</summary>
internal sealed record CoreCheck(
    CoreOrigin Origin, string? Label, CoreExpr Condition, CoreExpr Rejects, string? Because, bool NeedsLandingCatch)
    : CoreNode(Origin)
{
    /// <summary>The fields of its own record that the condition reads.</summary>
    public ImmutableHashSet<string> FieldsRead =>
        [.. CoreWalk.DescendantsAndSelf(Condition).Select(node => node is CoreMember { Object: CoreSelf, Member: var name } ? name : null).OfType<string>()];
}
