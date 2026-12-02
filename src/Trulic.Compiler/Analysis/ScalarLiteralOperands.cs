using System.Collections.Generic;
using System.Linq;
using Trulic.Compiler.Analysis.Binding;
using Trulic.Compiler.Ast;

namespace Trulic.Compiler.Analysis;

/// <summary>
/// The literals a comparison target-types against the OTHER operand
/// (#794, #789), bare or as a <c>Some</c> payload (#970).
/// <c>d &gt;= "180.00:00:00"</c> over a <c>Duration</c> reads
/// the string as a <c>Duration</c>. <c>price == 0</c> over a <c>Decimal</c>
/// reads <c>0</c> as a <c>Decimal</c> the same way.
/// <para>
/// The literal target-types in a <c>verify</c> row, a shape field, an
/// <c>example</c> and a call argument. Only the binary operand missed, so this
/// removes an inconsistency. A zero-argument <c>pure</c> returning the constant
/// stays the better style.
/// </para>
/// <para>
/// Three consumers read this one collector. <c>TemporalArithmeticAnalyzer</c>
/// takes the effective operand type, so it refuses only a real mixup.
/// <c>ScalarLiteralSpellingAnalyzer</c> takes the literal, so a text outside
/// the accepted set keeps its refusal. The emitters take the map, so the
/// literal lowers to the scalar.
/// </para>
/// </summary>
public static class ScalarLiteralOperands
{
    /// <summary>
    /// The operators a literal operand target-types under. Relational lowers to
    /// the host operator, and equality lowers through
    /// <c>TrulicEquality.AreEqual&lt;T&gt;</c>. A string operand against a
    /// scalar one leaves both with no answer.
    /// </summary>
    private static readonly HashSet<string> Operators =
        new(System.StringComparer.Ordinal) { "==", "!=", "<", "<=", ">", ">=" };

    /// <summary>One literal, and the scalar it reads as.</summary>
    public readonly record struct TargetTypedLiteral(LiteralExpr Literal, string TypeName);

    /// <summary>
    /// Every target-typed literal operand in <paramref name="module"/>, over
    /// every expression <see cref="ExpressionRootEnumerator"/> enumerates. That
    /// is the executable roots PLUS the <c>verify</c> rows
    /// (with or without <c>forall</c>), <c>example</c> values and <c>@Tag(…)</c>
    /// arguments. The question is "what text will be lowered".
    /// <para>
    /// The caller supplies the analysis, because every consumer already holds
    /// one.
    /// </para>
    /// </summary>
    internal static IReadOnlyList<TargetTypedLiteral> Collect(
        ModuleDecl module, ModuleAnalysis analysis)
    {
        var roots = ExpressionRootEnumerator.Enumerate(module, analysis.BuiltOver).ToList();
        if (roots.Count == 0) return [];

        var found = new List<TargetTypedLiteral>();
        var seen = new HashSet<SourceLocation>();
        foreach (var root in roots)
        {
            foreach (var site in BoundSites.Collect(root, analysis, IsCandidate))
            {
                if (site.Node is not BinaryExpr binary) continue;
                if (ExpressionTypes.TargetTypedLiteralOperand(
                        binary, site.Scope, site.Types, site.BoundTypes, analysis,
                        site.Binders) is not { } hit)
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
    /// Every site map an emitter registers, over ONE analysis build. The
    /// literal spellings key on their call, the target-typed operands key on
    /// their literal, and the temporal lowerings key on the site they name
    /// (ADR-0029).
    /// <para>
    /// Keyed by SITE rather than by node, which is what an emitter can match.
    /// The rewrites between analysis and emission rebuild nodes, so reference
    /// identity does not survive.
    /// </para>
    /// <para>
    /// One build, because every consumer of a resolved name pays for it and
    /// three separate builds would answer the same question three times.
    /// </para>
    /// </summary>
    internal static (IReadOnlyDictionary<SourceLocation, string> Spellings,
                   IReadOnlyDictionary<SourceLocation, string> Operands,
                   IReadOnlyDictionary<TemporalMembers.Site, string> TimeComponents,
                   IReadOnlyDictionary<TemporalMembers.Site, string> TimeRejections,
                   IReadOnlyDictionary<BytesMembers.Site, string> BytesMemberShapes,
                   IReadOnlyDictionary<IntrinsicOperations.Site, IntrinsicOperations.Found> IntrinsicOperations) EmitMaps(
        ModuleDecl module, IReadOnlyList<ModuleDecl> allModules)
    {
        if (module is null) throw new System.ArgumentNullException(nameof(module));
        if (allModules is null) throw new System.ArgumentNullException(nameof(allModules));

        return EmitMaps(module, ModuleAnalysis.Build(module, allModules));
    }

    internal static (IReadOnlyDictionary<SourceLocation, string> Spellings,
                   IReadOnlyDictionary<SourceLocation, string> Operands,
                   IReadOnlyDictionary<TemporalMembers.Site, string> TimeComponents,
                   IReadOnlyDictionary<TemporalMembers.Site, string> TimeRejections,
                   IReadOnlyDictionary<BytesMembers.Site, string> BytesMemberShapes,
                   IReadOnlyDictionary<IntrinsicOperations.Site, IntrinsicOperations.Found> IntrinsicOperations) EmitMaps(
        ModuleDecl module, ModuleAnalysis analysis)
    {
        if (module is null) throw new System.ArgumentNullException(nameof(module));
        if (analysis is null) throw new System.ArgumentNullException(nameof(analysis));

        var spellings = new Dictionary<SourceLocation, string>();
        foreach (var hit in ScalarLiteralConstructors.Collect(module, analysis))
            spellings[hit.Call.Location] = hit.TypeName;
        var operands = new Dictionary<SourceLocation, string>();
        foreach (var hit in Collect(module, analysis))
            operands[hit.Literal.Location] = hit.TypeName;
        // An intrinsic argument slot target-types a string literal the same
        // way (#1115), so `at.add("PT1H")` parses its literal.
        foreach (var (literal, typeName) in IntrinsicCallAnalyzer.TargetTypedArgumentLiterals(module, analysis))
            operands[literal.Location] = typeName;
        // ONE site map for every type-dependent lowering the emitter must be
        // told about: the time members, the window scaling, and text ordering.
        // Each answers "what C# does this site lower to", and each construct
        // keeps one owner.
        var temporal = new Dictionary<TemporalMembers.Site, string>();
        foreach (var member in TemporalMembers.Collect(module, analysis))
            temporal[member.Key] = member.Value.Shape;
        foreach (var scaling in TemporalScaling.Collect(module, analysis))
            temporal[scaling.Key] = scaling.Value;
        foreach (var ordering in StringOrdering.Collect(module, analysis))
            temporal[ordering.Key] = ordering.Value;
        // WHICH sites reject is not decided here. TemporalRejectionSites answers
        // it for the analyzers too, so the emitter's `Result` wrapping and the
        // obligations cannot disagree about one program (#797).
        var conversions = TemporalRejectionSites.Collect(module, analysis);
        foreach (var pair in conversions.Decisions)
        {
            if (pair.Value.NarrowedBy is not null)
                temporal[TemporalRejectionSites.LocationOf(pair.Key)] = pair.Value.Shape;
        }
        // The members a `Bytes` receiver carries whose lowering the emitter
        // cannot read off the spelling. Only the sites that resolved to a
        // shape reach the emitter; the refusals are BytesReceiverAnalyzer's
        // half of the same table.
        var bytesMembers = new Dictionary<BytesMembers.Site, string>();
        foreach (var entry in BytesMembers.Collect(module, analysis))
        {
            if (entry.Value.Shape is { } shape) bytesMembers[entry.Key] = shape;
        }
        return (spellings, operands, temporal, conversions.ByLocation, bytesMembers,
            IntrinsicOperations.Collect(module, analysis));
    }

    private static bool IsCandidate(AstNode node) =>
        node is BinaryExpr binary && Operators.Contains(binary.Operator);

    /// <summary>Whether <paramref name="op"/> target-types a literal operand.</summary>
    internal static bool IsTargetTypingOperator(string op) => Operators.Contains(op);
}
