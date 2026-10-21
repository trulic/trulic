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
/// <para>An aggregate operand, a built-in container or a map's entry, is in
/// the table too (#1103). Its operand is named by its bound type
/// (<see cref="ExpressionTypes.ArithmeticOperands"/>), because a name-keyed
/// scope does not name an entry.</para>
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
                    {
                        var (left, right) = ExpressionTypes.ArithmeticOperands(binary, site, analysis);
                        Check(binary.Operator, left, right, binary.Location, diagnostics);
                        CheckUnorderableSide(binary.Operator, left, right, binary.Location, diagnostics);
                        break;
                    }
                    case UnaryExpr unary:
                        CheckNegation(unary, site, analysis, diagnostics);
                        break;
                    case RoundedExpr rounded:
                        CheckRounded(rounded, site, analysis, diagnostics);
                        break;
                }
            }
        }

        return diagnostics;
    }

    private static bool IsCandidate(AstNode node) =>
        node is BinaryExpr binary && Operators.Contains(binary.Operator)
        || node is UnaryExpr { Operator: "-" }
        || node is RoundedExpr;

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

        diagnostics.Add(Refuse(
            $"`{op}` over {MapEntry.DescribeName(known) ?? $"a `{known}`"}", Remedy(op, known, known), location));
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

        diagnostics.Add(Refuse(ScalarSlotFit.Operation(op, left!, right!), Remedy(op, left!, right!), location));
    }

    private static void CheckNegation(
        UnaryExpr node, BoundSite site, ModuleAnalysis analysis, List<Diagnostic> diagnostics)
    {
        var operand = ExpressionTypes.ArithmeticOperand(node.Operand, site, analysis);
        if (!ExpressionTypes.IsGovernedNonNumeric(operand)) return;

        diagnostics.Add(Refuse(
            ScalarSlotFit.Negation(operand!),
            ExpressionTypes.IsAggregateName(operand)
                ? $"`-` takes a scalar operand, and {MapEntry.SpellName(operand!)} is not one"
                : $"{ScalarSlotFit.DescribeCapitalised(operand!)} is not a quantity, so it has no sign to flip",
            node.Location));
    }

    /// <summary>
    /// A <c>rounded</c> term over a governed non-numeric operand has no value
    /// to round (TRULIC2117). Over a whole number, a rounding that changes
    /// nothing is refused too (TRULIC2155, #749): it reads as if it did work.
    /// </summary>
    private static void CheckRounded(
        RoundedExpr node, BoundSite site, ModuleAnalysis analysis, List<Diagnostic> diagnostics)
    {
        var operand = ExpressionTypes.ArithmeticOperand(node.Operand, site, analysis);
        // A governed non-number, an aggregate, or a declared type that is no
        // number (an enum, a union, a record) has no value to round. The host
        // would round an enum's ordinal. A `Byte` is a whole number. A
        // temporal operand is TemporalArithmeticAnalyzer's (TRULIC2107).
        if (ExpressionTypes.IsGovernedNonNumeric(operand)
            || operand is not null && !ScalarSlotFit.IsNumeric(operand) && !Rounding.IsWholeNumberBase(operand)
               && !ExpressionTypes.IsTemporalBase(operand))
        {
            diagnostics.Add(Refuse(
                $"`{Rounding.Suffix(node)}` over {ScalarSlotFit.Describe(operand!)}",
                ExpressionTypes.IsAggregateName(operand)
                    ? $"`rounded` takes a scalar operand, and {MapEntry.SpellName(operand!)} is not one"
                    : $"{ScalarSlotFit.DescribeCapitalised(operand!)} is not a quantity, so it has no value to round",
                node.Location));
            return;
        }

        // Whole is read as the emitter reads it, by shape and bound type: the
        // name-keyed reading guesses `Integer` for `done / total * 100`.
        if (Rounding.IsWholeNumber(node.Operand, ExpressionTypes.BuiltInBaseOfParts(
                node.Operand, site.Scope, site.Types, site.BoundTypes, analysis, site.Binders)) != true
            || Rounding.WholeNumberNoOp(node) is not { } reason)
        {
            return;
        }

        var described = Rounding.IsWholeNumberBase(operand) ? ScalarSlotFit.Describe(operand!) : "a whole number";
        diagnostics.Add(new Diagnostic(
            DiagnosticCodes.RoundedWholeNumberNoOp,
            $"`{Rounding.Suffix(node)}` over {described} changes nothing: {reason}",
            DiagnosticSeverity.Error,
            node.Location)
        {
            Help = "remove the rounding, or round to a whole grid such as `rounded HalfUp by 10`",
        });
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
        if (ExpressionTypes.IsAggregateName(left) || ExpressionTypes.IsAggregateName(right))
        {
            return $"`{op}` takes scalar operands, and "
                + $"{MapEntry.SpellName(ExpressionTypes.IsAggregateName(left) ? left : right)} is not one";
        }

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
