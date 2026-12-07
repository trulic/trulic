using System.Collections.Generic;
using System.Linq;
using Trulic.Compiler.Analysis.Binding;
using Trulic.Compiler.Ast;
using Trulic.Compiler.Diagnostics;

namespace Trulic.Compiler.Analysis;

public static class ScalarArithmeticAnalyzer
{
    private static readonly HashSet<string> Operators =
        new(System.StringComparer.Ordinal) { "+", "-", "*", "/", "%", "<", "<=", ">", ">=" };

    public static IReadOnlyList<Diagnostic> Analyze(
        ModuleDecl module, IReadOnlyList<ModuleDecl> allModules)
        => Analyze(module, ModuleAnalysis.Build(module, allModules));

    internal static IReadOnlyList<Diagnostic> Analyze(ModuleDecl module, ModuleAnalysis analysis)
    {
        if (module is null) throw new System.ArgumentNullException(nameof(module));
        if (analysis is null) throw new System.ArgumentNullException(nameof(analysis));

        var diagnostics = new List<Diagnostic>();
        var roots = ExpressionRootEnumerator.Enumerate(module, analysis.BuiltOver).ToList();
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

    internal static void CheckBinary(
        BinaryExpr node,
        IReadOnlyDictionary<string, string> scope,
        ModuleAnalysis analysis,
        List<Diagnostic> diagnostics)
    {
        var (left, right) = ExpressionTypes.OperandBaseTypes(node, scope, analysis);
        Check(node.Operator, left, right, node.Location, diagnostics);
        CheckUnorderableSide(node.Operator, left, right, node.Location, diagnostics);
    }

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

        diagnostics.Add(Refuse(TypeProse.Operation(op, left!, right!), Remedy(op, left!, right!), location));
    }

    private static void CheckNegation(
        UnaryExpr node, BoundSite site, ModuleAnalysis analysis, List<Diagnostic> diagnostics)
    {
        var operand = ExpressionTypes.ArithmeticOperand(node.Operand, site, analysis);
        if (!ExpressionTypes.IsGovernedNonNumeric(operand)) return;

        diagnostics.Add(Refuse(
            TypeProse.Negation(operand!),
            ExpressionTypes.IsAggregateName(operand)
                ? $"`-` takes a scalar operand, and {MapEntry.SpellName(operand!)} is not one"
                : $"{TypeProse.DescribeCapitalised(operand!)} is not a quantity, so it has no sign to flip",
            node.Location));
    }

    private static void CheckRounded(
        RoundedExpr node, BoundSite site, ModuleAnalysis analysis, List<Diagnostic> diagnostics)
    {
        var operand = ExpressionTypes.ArithmeticOperand(node.Operand, site, analysis);
        if (ExpressionTypes.IsGovernedNonNumeric(operand)
            || operand is not null && !ConversionLattice.IsNumeric(operand) && !Rounding.IsWholeNumberBase(operand)
               && !ExpressionTypes.IsTemporalBase(operand))
        {
            diagnostics.Add(Refuse(
                $"`{Rounding.Suffix(node)}` over {TypeProse.Describe(operand!)}",
                ExpressionTypes.IsAggregateName(operand)
                    ? $"`rounded` takes a scalar operand, and {MapEntry.SpellName(operand!)} is not one"
                    : $"{TypeProse.DescribeCapitalised(operand!)} is not a quantity, so it has no value to round",
                node.Location));
            return;
        }

    }

    private static Diagnostic Refuse(string operation, string remedy, SourceLocation location) =>
        new(
            DiagnosticCodes.UndefinedScalarArithmetic,
            $"{operation} is not an operation this language defines. {remedy}.",
            DiagnosticSeverity.Error,
            location);

    private static string Remedy(string op, string left, string right)
    {
        if (ExpressionTypes.IsAggregateName(left) || ExpressionTypes.IsAggregateName(right))
        {
            return $"`{op}` takes scalar operands, and "
                + $"{MapEntry.SpellName(ExpressionTypes.IsAggregateName(left) ? left : right)} is not one";
        }

        var leftNumber = ConversionLattice.IsNumeric(left);
        var rightNumber = ConversionLattice.IsNumeric(right);

        if (left == "String" && right == "String")
        {
            return "Two `String` values join with `+` and order against each other; "
                + $"this language defines no `{op}` over them";
        }

        if (leftNumber != rightNumber)
        {
            var (number, other) = leftNumber ? (left, right) : (right, left);
            return $"{TypeProse.DescribeCapitalised(other)} is not a quantity, so it does not "
                + $"combine with {TypeProse.Describe(number)}. {Carries(other)}";
        }

        return string.Equals(left, right, System.StringComparison.Ordinal)
            ? $"{TypeProse.DescribeCapitalised(left)} is not a quantity. {Carries(left)}"
            : $"{TypeProse.DescribeCapitalised(left)} and {TypeProse.Describe(right)} "
              + "are not quantities, and this language defines no operator between them";
    }

    private static string Carries(string name) => name switch
    {
        "String" => "A `String` joins with another `String` through `+`, orders against one, "
                    + "and compares with `==` and `!=`",
        "Uuid" => "A `Uuid` is an identifier: it compares with `==` and `!=`, and an identifier "
                  + "has no order",
        _ => $"{TypeProse.DescribeCapitalised(name)} compares with `==` and `!=` and nothing else",
    };
}
