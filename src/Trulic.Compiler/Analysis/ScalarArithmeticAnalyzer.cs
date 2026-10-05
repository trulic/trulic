using System.Collections.Generic;
using System.Linq;
using Trulic.Compiler.Analysis.Binding;
using Trulic.Compiler.Ast;
using Trulic.Compiler.Diagnostics;

namespace Trulic.Compiler.Analysis;

/// <summary>
/// Refuses an arithmetic or ordering operator over two non-temporal governed
/// scalars that §3.1 does not define (#882, <c>TRULIC2117</c>).
///
/// <para>The table is <see cref="ExpressionTypes.ClassifyScalarArithmetic"/>,
/// which the binder also reads. One owner, so the type a consumer reads and
/// the refusal an author sees cannot disagree.</para>
///
/// <para>Without this rule the pair reaches the host. <c>Decimal / Uuid</c>
/// is CS0019 naming <c>Guid</c>, and <c>Boolean / Decimal</c> is CS0030 — a
/// C# type nothing in the source spells, on a program <c>compile check</c>
/// accepted. <c>Uuid &lt; Uuid</c> is sharper: the host defines an ordering
/// over <c>Guid</c>, so it COMPILED into an operation the language never
/// named.</para>
///
/// <para>Positive determination on BOTH operands. An operand the binder cannot
/// type declines, because over-fire is the expensive failure for a
/// non-overridable error. A temporal operand is
/// <see cref="TemporalArithmeticAnalyzer"/>'s, <c>String + T</c> is
/// <see cref="ImplicitRenderingAnalyzer"/>'s and equality is
/// <see cref="ScalarEqualityAnalyzer"/>'s; the table declines all three, so
/// one fault keeps one cause.</para>
/// </summary>
public static class ScalarArithmeticAnalyzer
{
    /// <summary>
    /// The operators this rule answers for. Equality is
    /// <see cref="ScalarEqualityAnalyzer"/>'s. <c>%</c> is the row the lexer
    /// has no token for yet, kept so the day it lands it is refused rather
    /// than emitted.
    /// </summary>
    private static readonly HashSet<string> Operators =
        new(System.StringComparer.Ordinal) { "+", "-", "*", "/", "%", "<", "<=", ">", ">=" };

    /// <summary>
    /// Walks each expression <see cref="ExpressionRootEnumerator"/> enumerates.
    /// <see cref="ComparisonOperatorAnalyzer"/> also hands each claim-row
    /// comparison to <see cref="CheckBinary"/>.
    /// </summary>
    public static IReadOnlyList<Diagnostic> Analyze(
        ModuleDecl module, IReadOnlyList<ModuleDecl> allModules)
        => Analyze(module, ModuleAnalysis.Build(module, allModules));

    internal static IReadOnlyList<Diagnostic> Analyze(ModuleDecl module, ModuleAnalysis analysis)
    {
        if (module is null) throw new System.ArgumentNullException(nameof(module));
        if (analysis is null) throw new System.ArgumentNullException(nameof(analysis));

        var diagnostics = new List<Diagnostic>();
        var roots = ExpressionRootEnumerator.Enumerate(module).ToList();
        if (roots.Count == 0)
            return diagnostics;

        foreach (var root in roots)
        {
            foreach (var site in BoundSites.Collect(root, analysis, IsCandidate))
            {
                switch (site.Node)
                {
                    case BinaryExpr binary:
                        CheckBinary(binary, site.Scope, analysis, diagnostics);
                        CheckAggregateOperand(binary, site, analysis, diagnostics);
                        break;
                    case UnaryExpr unary:
                        CheckNegation(unary, site.Scope, analysis, diagnostics);
                        break;
                    case RoundedDivisionExpr rounded:
                        CheckRoundedDivision(rounded, site.Scope, analysis, diagnostics);
                        break;
                }
            }
        }

        return diagnostics;
    }

    private static bool IsCandidate(AstNode node) =>
        node is BinaryExpr binary && Operators.Contains(binary.Operator)
        || node is UnaryExpr { Operator: "-" }
        || node is RoundedDivisionExpr;

    /// <summary>
    /// One binary comparison, from this rule's table. Reachable so a row can be
    /// LOWERED to the <see cref="BinaryExpr"/> its `where` twin is and checked
    /// here, rather than a second copy of the question living beside a row
    /// (#908). <see cref="ComparisonOperatorAnalyzer"/> is the caller.
    /// </summary>
    internal static void CheckBinary(
        BinaryExpr node,
        IReadOnlyDictionary<string, string> scope,
        ModuleAnalysis analysis,
        List<Diagnostic> diagnostics)
    {
        // Through the operand-pair owner, so a target-typed literal arrives as
        // the scalar it denotes (#794): `s < "abc"` over a String is two
        // Strings, not a mixup of two types the author never wrote.
        var (left, right) = ExpressionTypes.OperandBaseTypes(node, scope, analysis);
        Check(node.Operator, left, right, node.Location, diagnostics);
        CheckUnorderableSide(node.Operator, left, right, node.Location, diagnostics);
    }

    /// <summary>
    /// An ORDERING over a name that carries none is refused whatever the other
    /// side is — including a side nothing types.
    /// <para>
    /// The pair rule needs both operands determined, and that is right for a
    /// question about a PAIR: whether two names combine depends on both. This
    /// one does not. A name the table refuses every ordering over refuses it
    /// against every partner, so an untyped partner withholds nothing. Waiting
    /// for it let `(Bytes.Empty) &gt;= Decode("00ff")` past a
    /// <c>rejects</c>-bearing callee the binder declines to type, and the
    /// emitter's own refusal — the throw its comment calls unreachable — was
    /// the only answer left (#404, #908).
    /// </para>
    /// <para>
    /// Read off the table rather than listed: a name is unorderable exactly
    /// when the table refuses the operator over it and itself. Orderings only
    /// ever hold between one name and itself or between two numbers, so a name
    /// that fails against itself fails against everything.
    /// </para>
    /// </summary>
    private static void CheckUnorderableSide(
        string op, string? left, string? right, SourceLocation location,
        List<Diagnostic> diagnostics)
    {
        if (!ExpressionTypes.IsOrderingOperator(op)) return;
        if (left is not null && right is not null) return;

        var known = left ?? right;
        if (known is null) return;
        if (ExpressionTypes.ClassifyScalarArithmetic(op, known, known)
            is not { Governed: true, Result: null })
        {
            return;
        }

        diagnostics.Add(Refuse($"`{op}` over a `{known}`", Remedy(op, known, known), location));
    }

    /// <summary>
    /// Arithmetic over a value that is no scalar: a built-in container, or a
    /// map's entry (#1103). The pair table above reads base type NAMES and
    /// declines every name that is no governed scalar, so without this rule
    /// <c>kv + kv</c> reached the host as a sum of two
    /// <c>KeyValuePair</c> values (CS0019). Both operands must type, and
    /// <c>String + T</c> stays <see cref="ImplicitRenderingAnalyzer"/>'s.
    /// </summary>
    private static void CheckAggregateOperand(
        BinaryExpr node, BoundSite site, ModuleAnalysis analysis, List<Diagnostic> diagnostics)
    {
        if (node.Operator is not ("+" or "-" or "*" or "/" or "%")) return;
        var left = ExpressionTypes.ResolveBoundType(
            node.Left, site.Scope, site.Types, site.BoundTypes, analysis, site.Binders);
        var right = ExpressionTypes.ResolveBoundType(
            node.Right, site.Scope, site.Types, site.BoundTypes, analysis, site.Binders);
        if (left is null || right is null) return;
        var aggregate = ExpressionTypes.IsAggregateBuiltIn(left, analysis) ? left
            : ExpressionTypes.IsAggregateBuiltIn(right, analysis) ? right
            : null;
        if (aggregate is null) return;
        if (node.Operator == "+"
            && (ExpressionTypes.BuiltInBaseName(left, analysis) == "String"
                || ExpressionTypes.BuiltInBaseName(right, analysis) == "String"))
            return;
        diagnostics.Add(Refuse(
            $"`{left.Type.Format()} {node.Operator} {right.Type.Format()}`",
            $"`{node.Operator}` takes scalar operands, and `{aggregate.Type.Format()}` is not one",
            node.Location));
    }

    private static void CheckRoundedDivision(
        RoundedDivisionExpr node,
        IReadOnlyDictionary<string, string> scope,
        ModuleAnalysis analysis,
        List<Diagnostic> diagnostics)
    {
        var left = ExpressionTypes.BaseTypeOf(node.Left, scope, analysis);
        var right = ExpressionTypes.BaseTypeOf(node.Right, scope, analysis);
        Check("/", left, right, node.Location, diagnostics);
    }

    private static void Check(
        string op, string? left, string? right, SourceLocation location,
        List<Diagnostic> diagnostics)
    {
        if (ExpressionTypes.ClassifyScalarArithmetic(op, left, right)
            is not { Governed: true, Result: null })
        {
            return;
        }

        diagnostics.Add(Refuse($"`{left} {op} {right}`", Remedy(op, left!, right!), location));
    }

    private static void CheckNegation(
        UnaryExpr node,
        IReadOnlyDictionary<string, string> scope,
        ModuleAnalysis analysis,
        List<Diagnostic> diagnostics)
    {
        var operand = ExpressionTypes.BaseTypeOf(node.Operand, scope, analysis);
        if (operand is null
            || !ScalarSlotFit.Governs(operand, operand)
            || ScalarSlotFit.IsNumeric(operand)
            || ExpressionTypes.IsTemporalBase(operand))
        {
            return;
        }

        diagnostics.Add(Refuse(
            $"`-{operand}`",
            $"{ScalarSlotFit.DescribeCapitalised(operand)} is not a quantity, so it has no sign to flip",
            node.Location));
    }

    private static Diagnostic Refuse(string operation, string remedy, SourceLocation location) =>
        new(
            DiagnosticCodes.UndefinedScalarArithmetic,
            $"{operation} is not an operation this language defines. {remedy}.",
            DiagnosticSeverity.Error,
            location);

    /// <summary>
    /// What is true of the pair, naming the types the author wrote. Each
    /// remedy states what the refused operand DOES carry, so the author is
    /// pointed at the operators that exist rather than told only that this one
    /// does not.
    /// </summary>
    private static string Remedy(string op, string left, string right)
    {
        var leftNumber = ScalarSlotFit.IsNumeric(left);
        var rightNumber = ScalarSlotFit.IsNumeric(right);

        if (left == "String" && right == "String")
        {
            return "Two `String` values join with `+` and order against each other; "
                + $"this language defines no `{op}` over them";
        }

        if (leftNumber != rightNumber)
        {
            var (number, other) = leftNumber ? (left, right) : (right, left);
            return $"{ScalarSlotFit.DescribeCapitalised(other)} is not a quantity, so it does not "
                + $"combine with {ScalarSlotFit.Describe(number)}. {Carries(other)}";
        }

        return string.Equals(left, right, System.StringComparison.Ordinal)
            ? $"{ScalarSlotFit.DescribeCapitalised(left)} is not a quantity. {Carries(left)}"
            : $"{ScalarSlotFit.DescribeCapitalised(left)} and {ScalarSlotFit.Describe(right)} "
              + "are not quantities, and this language defines no operator between them";
    }

    /// <summary>The operators a non-numeric governed name DOES carry.</summary>
    private static string Carries(string name) => name switch
    {
        "String" => "A `String` joins with another `String` through `+`, orders against one, "
                    + "and compares with `==` and `!=`",
        "Uuid" => "A `Uuid` is an identifier: it compares with `==` and `!=`, and an identifier "
                  + "has no order",
        _ => $"{ScalarSlotFit.DescribeCapitalised(name)} compares with `==` and `!=` and nothing else",
    };
}
