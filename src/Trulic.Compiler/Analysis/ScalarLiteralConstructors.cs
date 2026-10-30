using System.Collections.Generic;
using System.Linq;
using Trulic.Compiler.Analysis.Binding;
using Trulic.Compiler.Ast;

namespace Trulic.Compiler.Analysis;

/// <summary>
/// The literal spelling every scalar with a string form carries:
/// <c>Instant("2026-01-01T00:00:00Z")</c>, <c>Date("2026-01-01")</c>,
/// <c>Time("09:30:00")</c>, <c>LocalDateTime("2026-01-01T09:30")</c>,
/// <c>Duration("P180D")</c> and <c>Uuid("…")</c> (ADR-0029).
/// <para>
/// Each spelling matches what <c>.text</c> prints. So the text a value renders
/// to is the text that spells it back.
/// </para>
/// <para>
/// The NAME SET is read from
/// <see cref="CodeGen.CommonEmitter.StringLiteralScalarNames"/>, the table that
/// decides what a string literal lowers to. A scalar that gains a lowering
/// gains a constructor with no second edit.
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
    /// The scalar this call spells a literal of, with the literal it carries.
    /// Null when the call is not a literal spelling.
    /// <para>
    /// A BARE identifier head only. A dotted head is a member path or a
    /// qualified call. Reading its last segment would claim
    /// <c>Lib.Instant(x)</c> is a literal. The single argument must be a STRING
    /// LITERAL, because a computed argument names a run-time parse.
    /// </para>
    /// <para>
    /// A DECLARATION of the same name WINS, of any kind. A module may declare
    /// <c>pure LocalDateTime(t: String): String</c>, and reading that call as a
    /// literal refuses a legal program. The error is non-overridable, so the
    /// decline is not optional.
    /// </para>
    /// <para>
    /// The question asked is
    /// <see cref="ModuleAnalysis.DeclarationClaimsBuiltInName"/>, never
    /// <c>CallReturnTypeName</c>. The second one declines for a
    /// <c>rejects</c>-bearing function, an <c>extern</c>, a generic return and
    /// an ambiguous name. Reading those declines as "nothing declares this
    /// name" is a decline that returns an answer.
    /// <c>TimeTypeSetTests.ADeclarationOfAScalarsName_OwnsTheCall</c> crosses
    /// the declaration kinds, and
    /// <c>TimeTypeSetTests.ADeclaredCallee_IsStillCalledInTheEmittedCode</c>
    /// takes the same shapes to emission.
    /// </para>
    /// <para>
    /// It is also never <see cref="ModuleAnalysis.RebindsBuiltInName"/>. That
    /// one records type declarations only. So it misses a function that claims
    /// a scalar's name.
    /// <c>BuiltInNameOwnershipEmitDifferentialTests</c> runs one module pair.
    /// The pair differs only in the declaration. It carries the call in a
    /// verify row, so <c>ManifestEmitter</c> lowers it too.
    /// </para>
    /// <para>
    /// <paramref name="analysis"/> is REQUIRED. A caller that cannot resolve
    /// names reads <see cref="ScalarLiteralOperands.EmitMaps"/> instead.
    /// </para>
    /// </summary>
    internal static (string TypeName, LiteralExpr Literal)? Classify(
        CallExpr call, ModuleAnalysis analysis)
    {
        if (call is null) return null;
        if (analysis is null) return null;
        if (call.Target is not IdentifierExpr head) return null;
        if (!Names.Contains(head.Name)) return null;
        if (call.Arguments.Count != 1) return null;
        if (analysis.DeclarationClaimsBuiltInName(head.Name)) return null;
        return call.Arguments[0] is LiteralExpr { Kind: LiteralKind.String } literal
            ? (head.Name, literal)
            : null;
    }

    /// <summary>One spelling: the scalar it names, its literal, and its call.</summary>
    public readonly record struct Spelling(string TypeName, LiteralExpr Literal, CallExpr Call);

    /// <summary>
    /// Every literal spelling in <paramref name="module"/>, over every
    /// expression <see cref="ExpressionRootEnumerator"/> enumerates. That is
    /// the executable roots PLUS the <c>verify</c> rows
    /// (with or without <c>forall</c>), <c>example</c> values and <c>@Tag(…)</c>
    /// arguments. The question is "what text will be lowered".
    /// <para>
    /// The caller supplies the analysis, because every consumer already holds
    /// one. <see cref="ScalarLiteralOperands.EmitMaps"/> needs this walk and
    /// the operand walk, and pays for one build.
    /// </para>
    /// </summary>
    internal static IReadOnlyList<Spelling> Collect(ModuleDecl module, ModuleAnalysis analysis)
    {
        var roots = ExpressionRootEnumerator.Enumerate(module, analysis.BuiltOver).ToList();
        if (roots.Count == 0) return [];

        var found = new List<Spelling>();
        var seen = new HashSet<SourceLocation>();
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
