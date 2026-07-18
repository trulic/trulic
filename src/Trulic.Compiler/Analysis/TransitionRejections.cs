using System.Collections.Generic;
using System.Linq;
using Trulic.Compiler.Ast;

namespace Trulic.Compiler.Analysis;

/// <summary>
/// Resolves the typed error channel of a transition block (#415). A transition
/// can fail two ways: an arrow's <c>check … rejects U.Variant(…)</c> (a domain
/// error union <c>U</c>), or being invoked from a state it has no arrow for (an
/// invalid-state transition). A block returns <c>Result&lt;Shape, U&gt;</c> when
/// its arrows reject a single union <c>U</c> — with an <c>InvalidState</c>
/// variant injected into <c>U</c> for the fallback — or
/// <c>Result&lt;Shape, InvalidStateError&gt;</c> when it declares no domain
/// rejection. A block whose arrows reject more than one distinct union has no
/// single typed channel and is rejected at analysis time (TRULIC2056).
/// </summary>
internal static class TransitionRejections
{
    /// <summary>The runtime fallback error type for a block with no domain
    /// rejection of its own.</summary>
    internal const string FallbackErrorType = "InvalidStateError";

    /// <summary>The distinct domain error union names a block's arrows reject,
    /// in declaration order. Empty when the block rejects nothing.</summary>
    internal static IReadOnlyList<string> BlockErrorUnions(TransitionsBlock block)
    {
        var unions = new List<string>();
        foreach (var entry in block.Entries)
            foreach (var arrow in entry.Arrows)
                foreach (var check in arrow.Checks)
                {
                    var union = ExtractUnion(check.RejectsExpr);
                    if (union is not null && !unions.Contains(union))
                        unions.Add(union);
                }
        return unions;
    }

    /// <summary>
    /// The C# error type a block's transition helpers return: its single
    /// rejected union, or <see cref="FallbackErrorType"/> when it rejects
    /// nothing. When the block rejects more than one union (a TRULIC2056 error)
    /// the first is chosen defensively — analysis has already failed the build.
    /// </summary>
    internal static string BlockErrorType(TransitionsBlock block)
    {
        var unions = BlockErrorUnions(block);
        return unions.Count == 0 ? FallbackErrorType : unions[0];
    }

    /// <summary>Every domain error union used as a transition rejection type
    /// across <paramref name="modules"/>. These unions gain an injected
    /// <c>InvalidState</c> variant.</summary>
    internal static HashSet<string> CollectUnions(IEnumerable<ModuleDecl> modules) =>
        CollectUnions(modules.SelectMany(m => m.Declarations));

    /// <summary>
    /// Every <c>(declaring module, union name)</c> pair where a transition
    /// rejects that union, resolved across <paramref name="modules"/>. A
    /// transition rejecting a bare union name resolves it in its own module
    /// first, then through that module's imports — so codegen injects
    /// <c>InvalidState</c> only into the union the transition actually targets,
    /// not into a same-named union declared in an unrelated emit namespace.
    /// (Short, unqualified membership is correct only within a single module's
    /// symbol-table scope; the cross-module codegen surface must qualify.)
    /// </summary>
    internal static HashSet<(string Module, string Union)> CollectQualifiedUnions(
        IReadOnlyList<ModuleDecl> modules)
    {
        // Which modules declare an error/union of a given name.
        var declarers = new Dictionary<string, HashSet<string>>(System.StringComparer.Ordinal);
        foreach (var m in modules)
            foreach (var decl in m.Declarations)
            {
                var name = decl switch
                {
                    ErrorDecl e => e.Name,
                    UnionDecl u => u.Name,
                    _ => null
                };
                if (name is null) continue;
                if (!declarers.TryGetValue(name, out var set))
                    declarers[name] = set = new HashSet<string>(System.StringComparer.Ordinal);
                set.Add(m.Name);
            }

        var result = new HashSet<(string, string)>();
        foreach (var m in modules)
            foreach (var decl in m.Declarations)
            {
                var block = decl switch
                {
                    ShapeDecl s => s.Transitions,
                    EntityDecl e => e.Transitions,
                    _ => null
                };
                if (block is null) continue;

                foreach (var union in BlockErrorUnions(block))
                {
                    if (!declarers.TryGetValue(union, out var declSet))
                        continue; // built-in / undeclared — nothing to inject into
                    if (declSet.Contains(m.Name))
                        result.Add((m.Name, union)); // resolves to the transition's own module
                    else
                        foreach (var import in m.Imports)
                            if (declSet.Contains(import.ModulePath))
                            {
                                result.Add((import.ModulePath, union));
                                break;
                            }
                }
            }
        return result;
    }

    /// <summary>As <see cref="CollectUnions(IEnumerable{ModuleDecl})"/>, over a
    /// flat declaration set — used by analyzers that hold a symbol table rather
    /// than the module list.</summary>
    internal static HashSet<string> CollectUnions(IEnumerable<AstNode> declarations)
    {
        var result = new HashSet<string>(System.StringComparer.Ordinal);
        foreach (var decl in declarations)
        {
            var block = decl switch
            {
                ShapeDecl s => s.Transitions,
                EntityDecl e => e.Transitions,
                _ => null
            };
            if (block is not null)
                foreach (var union in BlockErrorUnions(block))
                    result.Add(union);
        }
        return result;
    }

    // A rejection target is `<…>.<Union>.<Variant>`: the union's *simple* name is
    // the second-to-last segment — `OrderError` in both `OrderError.Bad` and a
    // module-qualified `Shared.OrderError.Bad`. That simple name is what an error
    // declaration is keyed by (CollectUnions membership vs `decl.Name`) and what
    // the emitter references for `Result<Shape, U>`, so a qualified target resolves
    // identically to an unqualified one. (Taking `Parts[0]` mis-read a qualified
    // target's module segment as the union; taking the full qualified path would
    // emit an unresolvable C# type.)
    private static string? ExtractUnion(AstNode rejectsExpr) => rejectsExpr switch
    {
        CallExpr { Target: QualifiedIdentifierExpr q } when q.Parts.Count >= 2 => q.Parts[^2],
        QualifiedIdentifierExpr q when q.Parts.Count >= 2 => q.Parts[^2],
        // Named-record variant rejection `E.Variant { … }` (ADR-0013): the union
        // is the segment before the variant in the construct type.
        ConstructExpr { Type: var t } when t.Name.Contains('.') => t.Name.Split('.')[^2],
        _ => null
    };
}
