using System.Collections.Generic;
using System.Linq;
using Trulic.Compiler.Analysis.Binding;
using Trulic.Compiler.Ast;

namespace Trulic.Compiler.Analysis;

/// <summary>
/// The literal spelling every scalar with a string form carries:
/// <c>Instant("2026-01-01T00:00:00Z")</c>, <c>Date("2026-01-01")</c>,
/// <c>Time("09:30:00")</c>, <c>DateTime("2026-01-01T09:30")</c>,
/// <c>Duration("P180D")</c> and <c>Uuid("…")</c> (ADR-0029).
/// <para>
/// Each spelling matches what <c>.text</c> already prints, so the text a value
/// renders to is the text that spells it back. Before this, the shape parsed,
/// analysed clean, and emitted a call to a name nothing declares (#677).
/// </para>
/// <para>
/// The NAME SET is read from <see cref="CodeGen.CommonEmitter.StringLiteralScalarNames"/>
/// — the table that decides what a string literal lowers to in a target-typed
/// position — so the constructor spelling and the target-typed spelling can
/// never name different types. A scalar that gains a lowering gains a
/// constructor with no second edit.
/// </para>
/// </summary>
public static class ScalarLiteralConstructors
{
    /// <summary>The scalar names a one-string-literal call constructs.</summary>
    public static IReadOnlyCollection<string> Names { get; } =
        new HashSet<string>(
            CodeGen.CommonEmitter.StringLiteralScalarNames,
            System.StringComparer.Ordinal);

    /// <summary>
    /// The scalar this call spells a literal of, with the literal it carries —
    /// or <c>null</c> when the call is not a literal spelling.
    /// <para>
    /// A BARE identifier head only. A dotted head is a member path or a
    /// qualified call, and reading its last segment would claim
    /// <c>Lib.Instant(x)</c> is a literal on the strength of a name. The single
    /// argument must be a STRING LITERAL: a computed argument names a run-time
    /// parse, which is the boundary parser's job and not a literal's.
    /// </para>
    /// <para>
    /// A DECLARED callable of the same name WINS, and that decline is not
    /// optional. Nothing stops a module from declaring
    /// <c>pure DateTime(t: String): String</c>, and reading that call as a
    /// literal refuses a legal program through a non-overridable error — found
    /// by this rule's silence corpus. So <paramref name="analysis"/> is asked
    /// wherever a caller has it, and a caller that cannot resolve names must
    /// read a map built where one could (<see cref="Map"/>).
    /// </para>
    /// </summary>
    internal static (string TypeName, LiteralExpr Literal)? Classify(
        CallExpr call, ModuleAnalysis? analysis = null)
    {
        if (call is null) return null;
        if (call.Target is not IdentifierExpr head) return null;
        if (!Names.Contains(head.Name)) return null;
        if (call.Arguments.Count != 1) return null;
        if (analysis is not null && analysis.CallReturnTypeName(call.Target) is not null)
            return null;
        return call.Arguments[0] is LiteralExpr { Kind: LiteralKind.String } literal
            ? (head.Name, literal)
            : null;
    }

    /// <summary>
    /// Every literal spelling in <paramref name="module"/>, keyed by the CALL's
    /// source location, over every expression
    /// <see cref="ExpressionRootEnumerator"/> enumerates.
    /// <para>
    /// Keyed by location rather than by node, because the rewrites between
    /// analysis and emission rebuild nodes and reference identity does not
    /// survive them. Two calls cannot share one location.
    /// </para>
    /// </summary>
    public static IReadOnlyDictionary<SourceLocation, string> Map(
        ModuleDecl module, IReadOnlyList<ModuleDecl> allModules)
    {
        var map = new Dictionary<SourceLocation, string>();
        foreach (var hit in Collect(module, allModules))
            map[hit.Call.Location] = hit.TypeName;
        return map;
    }

    /// <summary>One spelling: the scalar it names, its literal, and its call.</summary>
    public readonly record struct Spelling(string TypeName, LiteralExpr Literal, CallExpr Call);

    /// <inheritdoc cref="Map"/>
    public static IReadOnlyList<Spelling> Collect(
        ModuleDecl module, IReadOnlyList<ModuleDecl> allModules)
    {
        if (module is null) throw new System.ArgumentNullException(nameof(module));
        if (allModules is null) throw new System.ArgumentNullException(nameof(allModules));

        var roots = ExpressionRootEnumerator.Enumerate(module).ToList();
        if (roots.Count == 0) return [];

        var found = new List<Spelling>();
        var seen = new HashSet<SourceLocation>();
        var analysis = ModuleAnalysis.Build(module, allModules);
        foreach (var root in roots)
        {
            foreach (var node in Descendants(root.Node))
            {
                if (node is not CallExpr call) continue;
                if (Classify(call, analysis) is not { } hit) continue;
                if (seen.Add(call.Location))
                    found.Add(new Spelling(hit.TypeName, hit.Literal, call));
            }
        }
        return found;
    }

    private static IEnumerable<AstNode> Descendants(AstNode root)
    {
        yield return root;
        foreach (var child in AstWalk.Children(root))
            foreach (var descendant in Descendants(child))
                yield return descendant;
    }
}
