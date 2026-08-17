using System.Collections.Generic;
using System.Linq;
using Trulic.Compiler.Analysis.Binding;
using Trulic.Compiler.Ast;

namespace Trulic.Compiler.Analysis;

/// <summary>
/// The string literals a comparison target-types against the OTHER operand
/// (#794). <c>d &gt;= "180.00:00:00"</c> over a <c>Duration</c> reads the
/// literal as a <c>Duration</c>, the way <c>x &gt;= 1</c> over a
/// <c>Decimal</c> has always read <c>1</c> as a number.
/// <para>
/// The literal already target-types in a <c>verify</c> row, a shape field, an
/// <c>example</c> and a call argument. Only the binary operand missed, so this
/// removes an inconsistency rather than adding a capability. The zero-argument
/// <c>pure</c> returning the constant stays the better style; it is no longer
/// the only spelling that works.
/// </para>
/// <para>
/// Three consumers read this one collector. <c>TemporalArithmeticAnalyzer</c>
/// takes the effective operand type, so it stops refusing a pair that is not a
/// mixup. <c>ScalarLiteralSpellingAnalyzer</c> takes the literal, so a text
/// outside the accepted set keeps its own refusal here. The emitters take the
/// map, so the literal lowers to the scalar rather than to a C# string.
/// </para>
/// </summary>
public static class ScalarLiteralOperands
{
    /// <summary>
    /// The operators a literal operand target-types under. Relational lowers
    /// to the host operator, and equality lowers through
    /// <c>TrulicEquality.AreEqual&lt;T&gt;</c>; a string operand against a
    /// scalar one leaves both of those with no answer.
    /// </summary>
    private static readonly HashSet<string> Operators =
        new(System.StringComparer.Ordinal) { "==", "!=", "<", "<=", ">", ">=" };

    /// <summary>One literal, and the scalar it reads as.</summary>
    public readonly record struct TargetTypedLiteral(LiteralExpr Literal, string TypeName);

    /// <summary>
    /// Every target-typed literal operand in <paramref name="module"/>, over
    /// every expression <see cref="ExpressionRootEnumerator"/> enumerates —
    /// the executable roots PLUS the <c>verify</c> / <c>proof</c> /
    /// <c>conjecture</c> rows, <c>example</c> values and <c>@Tag(…)</c>
    /// arguments. The question is "what text will be lowered".
    /// </summary>
    public static IReadOnlyList<TargetTypedLiteral> Collect(
        ModuleDecl module, IReadOnlyList<ModuleDecl> allModules)
    {
        if (module is null) throw new System.ArgumentNullException(nameof(module));
        if (allModules is null) throw new System.ArgumentNullException(nameof(allModules));
        return Collect(module, ModuleAnalysis.Build(module, allModules));
    }

    /// <summary>
    /// <see cref="Collect(ModuleDecl, IReadOnlyList{ModuleDecl})"/> over an
    /// analysis the caller already built.
    /// </summary>
    internal static IReadOnlyList<TargetTypedLiteral> Collect(
        ModuleDecl module, ModuleAnalysis analysis)
    {
        var roots = ExpressionRootEnumerator.Enumerate(module).ToList();
        if (roots.Count == 0) return [];

        var found = new List<TargetTypedLiteral>();
        var seen = new HashSet<SourceLocation>();
        foreach (var root in roots)
        {
            foreach (var site in BoundSites.Collect(root.Node, root.Scope, analysis, [], IsCandidate))
            {
                if (site.Node is not BinaryExpr binary) continue;
                if (ExpressionTypes.TargetTypedLiteralOperand(
                        binary, site.Scope, analysis) is not { } hit)
                {
                    continue;
                }
                if (seen.Add(hit.Literal.Location))
                    found.Add(hit);
            }
        }
        return found;
    }

    /// <summary>
    /// Both location maps an emitter registers, over ONE analysis build: the
    /// literal spellings keyed by their call, and the target-typed literal
    /// operands keyed by their literal.
    /// <para>
    /// Keyed by LOCATION rather than by node, which is what an emitter can
    /// match: the rewrites between analysis and emission rebuild nodes, so
    /// reference identity does not survive them. Two literals cannot share one
    /// location.
    /// </para>
    /// </summary>
    public static (IReadOnlyDictionary<SourceLocation, string> Spellings,
                   IReadOnlyDictionary<SourceLocation, string> Operands) EmitMaps(
        ModuleDecl module, IReadOnlyList<ModuleDecl> allModules)
    {
        if (module is null) throw new System.ArgumentNullException(nameof(module));
        if (allModules is null) throw new System.ArgumentNullException(nameof(allModules));

        var analysis = ModuleAnalysis.Build(module, allModules);
        var spellings = new Dictionary<SourceLocation, string>();
        foreach (var hit in ScalarLiteralConstructors.Collect(module, analysis))
            spellings[hit.Call.Location] = hit.TypeName;
        var operands = new Dictionary<SourceLocation, string>();
        foreach (var hit in Collect(module, analysis))
            operands[hit.Literal.Location] = hit.TypeName;
        return (spellings, operands);
    }

    private static bool IsCandidate(AstNode node) =>
        node is BinaryExpr binary && Operators.Contains(binary.Operator);

    /// <summary>Whether <paramref name="op"/> target-types a literal operand.</summary>
    internal static bool IsTargetTypingOperator(string op) => Operators.Contains(op);
}
