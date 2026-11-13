using System.Collections.Generic;
using System.Linq;
using Trulic.Compiler.Ast;

namespace Trulic.Compiler.Analysis;

/// <summary>
/// Resolves the author's half of a transition block's rejection channel (#415,
/// #744). A transition can fail two ways: an arrow's
/// <c>check … rejects U.Variant(…)</c> (a member of the author's error union
/// <c>U</c>), or being invoked from a state it lists no arrow for. The block
/// owns its channel, <c>TransitionRejection&lt;State, U&gt;</c>: the second way
/// is its built-in <c>NotAllowed(State, Command)</c>, and nothing is added to
/// <c>U</c>. A block that rejects nothing uses <c>NoRejection</c> for <c>U</c>.
/// A block whose arrows reject more than one distinct union has no single
/// typed channel and is rejected at analysis time (TRULIC2056).
/// </summary>
internal static class TransitionRejections
{
    /// <summary>The member a row names to say the transition lists no arrow
    /// from the state (<c>rejects NotAllowed</c>).</summary>
    internal const string NotAllowed = "NotAllowed";

    /// <summary>The distinct domain error union names a block's arrows reject,
    /// in declaration order, after the union's a decorating block passes on
    /// (<see cref="TransitionsBlock.LentErrorUnion"/>). Empty when the block
    /// rejects nothing.</summary>
    internal static IReadOnlyList<string> BlockErrorUnions(TransitionsBlock block)
    {
        // A decorating block passes on its union's channel (#744, Q5).
        var unions = block.LentErrorUnion is { } lent ? new List<string> { lent } : new List<string>();
        foreach (var payload in RejectionPayloads(block))
        {
            // A rejection that reads a field contributes the error of the
            // value it reads (TransitionDecoration.Expand), not its owner.
            var union = block.FieldValueErrors?.TryGetValue(payload.Location, out var valueError) == true
                ? valueError
                : ErrorUnionOf(payload);
            if (union is not null && !unions.Contains(union))
                unions.Add(union);
        }
        return unions;
    }

    /// <summary>Every author rejection a block declares, in source order: each
    /// arrow's <c>check … rejects</c> payload, then the transition's
    /// <c>otherwise rejects</c> (#744 guarded arrows). Both feed the block's
    /// error channel.</summary>
    internal static IEnumerable<AstNode> RejectionPayloads(TransitionsBlock block)
    {
        foreach (var entry in block.Entries)
        {
            foreach (var arrow in entry.Arrows)
                foreach (var check in arrow.Checks)
                    yield return check.RejectsExpr;
            if (entry.OtherwiseRejects is { } otherwise)
                yield return otherwise;
        }
    }

    /// <summary>
    /// The author's error union a block's arrows reject, or null when it
    /// rejects nothing. When the block rejects more than one union (a
    /// TRULIC2056 error) the first is chosen defensively — analysis has
    /// already failed the build.
    /// </summary>
    internal static string? BlockErrorType(TransitionsBlock block)
    {
        var unions = BlockErrorUnions(block);
        return unions.Count == 0 ? null : unions[0];
    }

    /// <summary>Whether a <c>rejects</c> row names the block's own
    /// <c>NotAllowed</c>: the bare name, with no owner and no payload.</summary>
    internal static bool NamesNotAllowed(AstNode rejectsValue) =>
        rejectsValue is IdentifierExpr { Name: NotAllowed };

    /// <summary>
    /// Whether a transition row's <c>rejects</c> names the retired injected
    /// member (#744): bare, or qualified by the author's union. The block's
    /// <c>NotAllowed</c> replaces it, and <c>compile fix</c> rewrites it.
    /// </summary>
    internal static bool NamesRetiredInvalidState(AstNode rejectsValue) => rejectsValue switch
    {
        IdentifierExpr id => id.Name == Syntax.RetiredTransitionSpellings.InjectedMember,
        QualifiedIdentifierExpr q => q.Parts.Count >= 2
            && q.Parts[^1] == Syntax.RetiredTransitionSpellings.InjectedMember,
        _ => false,
    };

    /// <summary>Every transitions block a module declares, on a shape, an
    /// entity or a union.</summary>
    internal static IEnumerable<TransitionsBlock> BlocksOf(ModuleDecl module)
    {
        foreach (var declaration in module.Declarations)
        {
            var block = declaration switch
            {
                ShapeDecl s => s.Transitions,
                EntityDecl e => e.Transitions,
                UnionDecl u => u.Transitions,
                _ => null,
            };
            if (block is not null)
                yield return block;
        }
    }

    /// <summary>The <c>rejects</c> values of every transition row in
    /// <paramref name="module"/> that names the retired member.</summary>
    internal static IEnumerable<AstNode> RetiredInvalidStateRows(ModuleDecl module) =>
        BlocksOf(module)
            .SelectMany(block => block.VerifyBlocks)
            .SelectMany(verify => verify.Assertions)
            .Select(assertion => assertion.Expected.RejectsValue)
            .OfType<AstNode>()
            .Where(NamesRetiredInvalidState);

    // A rejection target is `<…>.<Union>.<Variant>`: the union's *simple* name is
    // the second-to-last segment — `OrderError` in both `OrderError.Bad` and a
    // module-qualified `Shared.OrderError.Bad`. That simple name is what an error
    // declaration is keyed by (CollectUnions membership vs `decl.Name`) and what
    // the emitter references for `Result<Shape, U>`, so a qualified target resolves
    // identically to an unqualified one. (Taking `Parts[0]` mis-read a qualified
    // target's module segment as the union; taking the full qualified path would
    // emit an unresolvable C# type.)
    /// <summary>The error union a <c>rejects</c> payload names (<c>E</c> in
    /// <c>E.Member</c>), or null.</summary>
    internal static string? ErrorUnionOf(AstNode rejectsExpr) => rejectsExpr switch
    {
        CallExpr { Target: QualifiedIdentifierExpr q } when q.Parts.Count >= 2 => q.Parts[^2],
        QualifiedIdentifierExpr q when q.Parts.Count >= 2 => q.Parts[^2],
        // Named-record variant rejection `E.Variant { … }` (ADR-0013): the union
        // is the segment before the variant in the construct type.
        ConstructExpr { Type: var t } when t.Name.Contains('.') => t.Name.Split('.')[^2],
        _ => null
    };
}
