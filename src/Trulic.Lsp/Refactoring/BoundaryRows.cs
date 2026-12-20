using System.Globalization;
using Trulic.Compiler.Analysis;
using Trulic.Compiler.Hir;
using Trulic.Compiler.Syntax.Tree;
using Trulic.Compiler.Syntax.Views;
using Trulic.Runtime;

namespace Trulic.Lsp.Refactoring;

/// <summary>
/// The rows that try a parameter at a threshold it is compared with, and one step to each side (#1880). The step is
/// the grid of the parameter's declared type: one for an <c>Integer</c>, or the increment of an alias check that keeps
/// the value rounded (<c>value == value rounded HalfUp by 0.01</c>). A <c>Decimal</c> or <c>Rational</c> with no such
/// check has no grid (§3.1.4), so no row is drafted for it. Every other input and the result stay blank.
/// </summary>
internal static class BoundaryRows
{
    /// <param name="Threshold">The threshold as written: a number, or the name of a constant.</param>
    /// <param name="Values">The parameter's values, in ascending order.</param>
    internal sealed record Plan(string Parameter, string Threshold, IReadOnlyList<string> Values, IReadOnlyList<string> Rows);

    public static Plan? At(BoundModule module, BoundFunctionDecl function, int offset)
    {
        if (function.Body is null || function.Parameters.Any(parameter => parameter.Name.Length == 0))
            return null;
        var comparison = HirWalk.DescendantsAndSelf(function.Body).SelectMany(Comparisons)
            .LastOrDefault(found => found.Syntax.Span.Start <= offset && offset <= found.Syntax.Span.End);
        if (comparison.Syntax is null)
            return null;
        var (parameter, threshold) = ParameterOf(function, comparison.Left) is { } left && ThresholdOf(module, comparison.Right) is { } right
            ? (left, right)
            : (ParameterOf(function, comparison.Right), ThresholdOf(module, comparison.Left));
        if (parameter is null || threshold is null)
            return null;
        if (parameter.Type.Type is not { } type || GridOf(module, type) is not { } grid || !threshold.Value.IsOnGrid(grid.Step))
            return null;
        var bounds = BoundsOf(module, type);
        var written = WrittenValues(function, parameter.Name);
        var values = new[] { threshold.Value - grid.Step, threshold.Value, threshold.Value + grid.Step }
            .Where(value => bounds.All(bound => bound(value)) && !written.Contains(value))
            .ToList();
        if (values.Count == 0)
            return null;
        var places = Math.Max(Places(grid.Step), Places(threshold.Value));
        var spelled = values.Select(value => grid.Integral ? value.ToString() : value.ToDecimalExact().ToString("F" + places, CultureInfo.InvariantCulture)).ToList();
        var blank = TrulicIdentifier.RowBlank;
        var rows = spelled.Select(value => "(" + string.Join(", ",
                function.Parameters.Select(p => $"{p.Name}: {(p.Name == parameter.Name ? value : blank)}")
                    .Concat(function.Capabilities.Select(capability => $"{capability}: {blank}")))
            + $") == {blank}").ToList();
        return new Plan(parameter.Name, threshold.Spelling, spelled, rows);
    }

    private sealed record Threshold(Rational Value, string Spelling);

    /// <summary>The comparisons <paramref name="node"/> makes: an operator over two operands, or a comparison
    /// pattern over the subject of its match or the input of its table column.</summary>
    private static IEnumerable<(SyntaxNode Syntax, BoundExpr Left, BoundExpr Right)> Comparisons(BoundNode node) => node switch
    {
        BoundBinary { Operator: "<" or "<=" or ">" or ">=" or "==" or "!=" } binary => [(binary.Syntax, binary.Left, binary.Right)],
        BoundMatch match => match.Arms.Select(arm => arm.Pattern)
            .OfType<BoundComparisonPattern>().Select(pattern => (pattern.Syntax, match.Subject, pattern.Operand)),
        BoundTable table => table.Rows.SelectMany(row => row.Patterns.Select((pattern, column) => (pattern, column)))
            .Where(cell => cell.pattern is BoundComparisonPattern && cell.column < table.Inputs.Length)
            .Select(cell => (cell.pattern.Syntax, table.Inputs[cell.column], ((BoundComparisonPattern)cell.pattern).Operand)),
        _ => [],
    };

    private sealed record Grid(Rational Step, bool Integral);

    private static BoundParameter? ParameterOf(BoundFunctionDecl function, BoundExpr expression) =>
        HirBinder.Unwrap(expression) is BoundParameterReference { Name: var name }
            ? function.Parameters.FirstOrDefault(parameter => parameter.Name == name)
            : null;

    private static Threshold? ThresholdOf(BoundModule module, BoundExpr expression) => HirBinder.Unwrap(expression) switch
    {
        BoundReference { Symbol: BoundDeclarationSymbol symbol, Name: var name } when symbol.Module == module.Name
            && module.Declaration<BoundConstDecl>(symbol.Name) is { } constant
            && NumberOf(constant.Value) is { } value => new Threshold(value, name),
        var other when NumberOf(other) is { } value => new Threshold(value, other.Syntax.ToString().Trim()),
        _ => null,
    };

    private static Rational? NumberOf(BoundExpr expression) => HirBinder.Unwrap(expression) switch
    {
        BoundLiteral { Kind: LiteralKind.Integer or LiteralKind.Decimal, Value: var text } => Parse(text),
        BoundUnary { Operator: "-", Operand: var operand } when NumberOf(operand) is { } value => -value,
        _ => null,
    };

    private static Rational? Parse(string text)
    {
        try
        {
            return Rational.ParseExact(text);
        }
        catch (FormatException)
        {
            return null;
        }
    }

    /// <summary>The grid of <paramref name="type"/>: the increment of a rounding check of its alias chain, else one
    /// for an <c>Integer</c>; null for any other type.</summary>
    private static Grid? GridOf(BoundModule module, BoundType type)
    {
        var integral = module.Analysis.ResolveBaseType(type)?.Base is { Identity: BoundTypeIdentity.BuiltIn, Name.Head: "Integer" };
        foreach (var check in module.Checks(module.Analysis.AliasChecksOf(type)))
            if (HirBinder.Unwrap(check.Condition) is BoundBinary { Operator: "==" } equal
                && (RoundedValue(equal.Left, equal.Right) ?? RoundedValue(equal.Right, equal.Left)) is { } rounded)
            {
                var step = rounded.Increment is { } increment ? NumberOf(increment) : new Rational(System.Numerics.BigInteger.One, System.Numerics.BigInteger.Pow(10, rounded.DecimalPlaces));
                if (step is { } positive && positive > Zero)
                    return new Grid(positive, integral && positive.IsOnGrid(One));
            }
        return integral ? new Grid(One, true) : null;
    }

    private static BoundRounded? RoundedValue(BoundExpr value, BoundExpr rounded) =>
        IsValue(value) && HirBinder.Unwrap(rounded) is BoundRounded { Operand: var operand } found && IsValue(operand) ? found : null;

    private static bool IsValue(BoundExpr expression) => HirBinder.Unwrap(expression) is BoundReference { Name: "value" };

    /// <summary>The bounds the alias checks of <paramref name="type"/> state as <c>value OP number</c>, joined by
    /// <c>&amp;&amp;</c>. A check of another form is left to the row's own analysis.</summary>
    private static List<Func<Rational, bool>> BoundsOf(BoundModule module, BoundType type)
    {
        var bounds = new List<Func<Rational, bool>>();
        void Read(BoundExpr condition)
        {
            if (HirBinder.Unwrap(condition) is not BoundBinary binary)
                return;
            if (binary.Operator == "&&")
            {
                Read(binary.Left);
                Read(binary.Right);
                return;
            }
            var (op, limit) = IsValue(binary.Left) && NumberOf(binary.Right) is { } right ? (binary.Operator, right)
                : IsValue(binary.Right) && NumberOf(binary.Left) is { } left ? (Flip(binary.Operator), left)
                : (null, default(Rational));
            Func<Rational, bool>? bound = op switch
            {
                "<" => value => value < limit,
                "<=" => value => value <= limit,
                ">" => value => value > limit,
                ">=" => value => value >= limit,
                _ => null,
            };
            if (bound is not null)
                bounds.Add(bound);
        }
        foreach (var check in module.Checks(module.Analysis.AliasChecksOf(type)))
            Read(check.Condition);
        return bounds;
    }

    private static string Flip(string op) => op switch { "<" => ">", "<=" => ">=", ">" => "<", ">=" => "<=", _ => op };

    /// <summary>The values a row of a one-parameter function already gives the parameter. With more parameters the
    /// drafted rows leave the others blank, so no written row repeats one.</summary>
    private static HashSet<Rational> WrittenValues(BoundFunctionDecl function, string parameter)
    {
        var written = new HashSet<Rational>();
        if (function.Parameters.Length != 1)
            return written;
        foreach (var row in function.Verify.SelectMany(block => block.Rows))
            if (row.Inputs is [var input] && NumberOf(input.Value is BoundFieldInit named ? named.Value : input.Value) is { } value)
                written.Add(value);
        return written;
    }

    private static readonly Rational Zero = new(System.Numerics.BigInteger.Zero);
    private static readonly Rational One = new(System.Numerics.BigInteger.One);
    private static readonly Rational Ten = new(new System.Numerics.BigInteger(10));

    private static int Places(Rational value)
    {
        var places = 0;
        while (!value.IsOnGrid(One) && places < 28)
        {
            value *= Ten;
            places++;
        }
        return places;
    }
}
