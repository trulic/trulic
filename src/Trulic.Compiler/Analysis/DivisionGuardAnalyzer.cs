using System.Collections.Generic;
using System.Globalization;
using System.Linq;
using System.Reflection;
using Trulic.Compiler.Ast;
using Trulic.Compiler.Diagnostics;
using Trulic.Compiler.Formatting;

namespace Trulic.Compiler.Analysis;

/// <summary>
/// Requires every divisor reachable in a function body to be provably non-zero
/// (#355). Trulic does not make <c>/</c> implicitly fallible; instead the author
/// guards the divisor — a function-level <c>check d != 0 rejects E</c>
/// precondition, an enclosing <c>if</c> branch, or an early-return guard
/// (<c>if d == 0 { reject E }</c> before dividing) — and the rejection carries
/// whatever error type the author chose. An unguarded divisor is a
/// <see cref="DiagnosticSeverity.Error"/>: the generated code would throw
/// <c>DivideByZeroException</c> at runtime, outside the Result contract.
///
/// <para>
/// Non-zeroness is established by a small set of recognised facts: a non-zero
/// numeric literal divisor, or a comparison in scope that pins the divisor's
/// sign (<c>d != 0</c>, <c>d &gt; 0</c>, <c>d &gt;= 1</c>, <c>d &lt; 0</c>,
/// <c>d &lt;= -1</c>, <c>d == 5</c>, and their mirrors). Facts flow through the
/// body: check clauses hold everywhere, an <c>if</c> condition holds in its
/// then-branch (its negation in the else-branch), and a diverging guard
/// (<c>if C { return/reject }</c>) makes <c>!C</c> hold for the statements that
/// follow it. Anything the analyzer cannot prove is reported, so the diagnostic
/// is conservative — it may ask for a guard the author can see is redundant, but
/// it never lets an unguarded divisor through.
/// </para>
/// </summary>
public static class DivisionGuardAnalyzer
{
    public static IReadOnlyList<Diagnostic> Analyze(ModuleDecl module)
    {
        if (module is null) throw new System.ArgumentNullException(nameof(module));

        var diagnostics = new List<Diagnostic>();
        foreach (var func in module.Declarations.OfType<FunctionDecl>())
        {
            if (func.Body is not { } body)
                continue;

            // Check clauses are preconditions: their conditions hold throughout
            // the body, so they seed the fact set.
            var entryFacts = func.Checks
                .SelectMany(c => FactsOf(c.Condition))
                .ToList();

            WalkBlock(body, entryFacts, diagnostics, func);
        }
        return diagnostics;
    }

    // -------------------------------------------------------------------------
    // Flow walk
    // -------------------------------------------------------------------------

    private static void WalkBlock(
        Block block, IReadOnlyList<AstNode> facts, List<Diagnostic> diagnostics, FunctionDecl func)
    {
        // `facts` accumulates as diverging guards narrowing the remaining statements.
        var current = new List<AstNode>(facts);
        foreach (var stmt in block.Statements)
        {
            WalkStatement(stmt, current, diagnostics, func);

            // An early-return guard establishes its negation for everything after
            // it: once `if d == 0 { reject }` has run, the rest of the block only
            // executes when `d != 0`.
            if (stmt is IfStatement { ElseBlock: null } guard && Diverges(guard.ThenBlock))
                current.AddRange(FactsOfNegated(guard.Condition));
        }

        if (block.TrailingExpr is not null)
            WalkExpr(block.TrailingExpr, current, diagnostics, func);
    }

    private static void WalkStatement(
        AstNode stmt, IReadOnlyList<AstNode> facts, List<Diagnostic> diagnostics, FunctionDecl func)
    {
        switch (stmt)
        {
            case LetStatement let:
                WalkExpr(let.Value, facts, diagnostics, func);
                break;
            case ReturnStatement ret:
                WalkExpr(ret.Value, facts, diagnostics, func);
                break;
            case RejectStatement rej:
                WalkExpr(rej.Error, facts, diagnostics, func);
                break;
            case EmitStatement emit:
                WalkExpr(emit.Event, facts, diagnostics, func);
                break;
            case ExprStatement es:
                WalkExpr(es.Expression, facts, diagnostics, func);
                break;
            case IfStatement ifs:
                WalkExpr(ifs.Condition, facts, diagnostics, func);
                WalkBlock(ifs.ThenBlock, Concat(facts, FactsOf(ifs.Condition)), diagnostics, func);
                if (ifs.ElseBlock is { } elseBlock)
                    WalkBlock(elseBlock, Concat(facts, FactsOfNegated(ifs.Condition)), diagnostics, func);
                break;
            // The statement set is closed; every form is handled above. A future
            // statement kind carrying an expression must be added here so its
            // divisions are checked.
        }
    }

    private static void WalkExpr(
        AstNode node, IReadOnlyList<AstNode> facts, List<Diagnostic> diagnostics, FunctionDecl func)
    {
        switch (node)
        {
            case BinaryExpr { Operator: "/" } div:
                WalkExpr(div.Left, facts, diagnostics, func);
                WalkExpr(div.Right, facts, diagnostics, func);
                CheckDivisor(div.Right, facts, diagnostics, func);
                break;
            case RoundedDivisionExpr rd:
                WalkExpr(rd.Left, facts, diagnostics, func);
                WalkExpr(rd.Right, facts, diagnostics, func);
                if (rd.Increment is { } inc) WalkExpr(inc, facts, diagnostics, func);
                CheckDivisor(rd.Right, facts, diagnostics, func);
                break;
            case IfExpr ife:
                WalkExpr(ife.Condition, facts, diagnostics, func);
                WalkExpr(ife.ThenBranch, Concat(facts, FactsOf(ife.Condition)), diagnostics, func);
                WalkExpr(ife.ElseBranch, Concat(facts, FactsOfNegated(ife.Condition)), diagnostics, func);
                break;
            default:
                foreach (var child in ChildNodes(node))
                    WalkExpr(child, facts, diagnostics, func);
                break;
        }
    }

    private static void CheckDivisor(
        AstNode divisor, IReadOnlyList<AstNode> facts, List<Diagnostic> diagnostics, FunctionDecl func)
    {
        // The zero rule is for NUMERIC division. A governed non-numeric divisor
        // cannot be "zero" in that sense — temporal / scalar-equality rules own
        // those sites, and requiring `b != 0` would stack a second cause (#789).
        if (DivisorIsKnownNonNumeric(divisor, func))
            return;

        if (ProvesNonZero(divisor, facts))
            return;

        var rendered = Formatter.FormatExpression(divisor);
        diagnostics.Add(new Diagnostic(
            DiagnosticCodes.DivisionByZeroNotGuarded,
            $"divisor `{rendered}` is not guaranteed to be non-zero, so this division can throw at runtime",
            DiagnosticSeverity.Error,
            divisor.Location)
        {
            Help = $"guard it with a precondition such as `check {rendered} != 0 rejects MathError.DivideByZero`, " +
                   $"or an early return `if {rendered} == 0 {{ reject MathError.DivideByZero }}` before dividing; " +
                   "the rejection carries a variant of your own domain error, and a non-zero literal divisor needs no guard",
        });
    }

    /// <summary>
    /// A parameter whose declared type is a governed non-numeric scalar — the
    /// civil / temporal grid's `b: DateTime` and friends. Aliases and untyped
    /// expressions decline (keep requiring a guard).
    /// </summary>
    private static bool DivisorIsKnownNonNumeric(AstNode divisor, FunctionDecl func)
    {
        if (divisor is not IdentifierExpr id) return false;
        var param = func.Params.FirstOrDefault(p =>
            string.Equals(p.Name, id.Name, System.StringComparison.Ordinal));
        if (param is null) return false;
        var name = param.Type.Name;
        return ScalarSlotFit.Governs(name, name) && !ScalarSlotFit.IsNumeric(name);
    }

    // -------------------------------------------------------------------------
    // Non-zero proof
    // -------------------------------------------------------------------------

    private static bool ProvesNonZero(AstNode divisor, IReadOnlyList<AstNode> facts)
    {
        // A non-zero numeric literal (or its negation) divides safely.
        if (AsNumericLiteral(divisor) is { } literal && literal != 0)
            return true;

        return facts.Any(f => FactProvesNonZero(f, divisor));
    }

    private static bool FactProvesNonZero(AstNode fact, AstNode divisor)
    {
        if (fact is not BinaryExpr cmp)
            return false;

        // Normalise to `divisor OP k` with `k` a numeric literal. The divisor may
        // sit on either side of the comparison; mirroring the operator when it is
        // on the right keeps the sign reasoning in one place.
        string op;
        decimal k;
        if (SameExpr(cmp.Left, divisor) && AsNumericLiteral(cmp.Right) is { } kr)
        {
            op = cmp.Operator;
            k = kr;
        }
        else if (SameExpr(cmp.Right, divisor) && AsNumericLiteral(cmp.Left) is { } kl)
        {
            op = Mirror(cmp.Operator);
            k = kl;
        }
        else
        {
            return false;
        }

        return op switch
        {
            "!=" => k == 0,            // d != 0
            "==" => k != 0,            // d == 5
            ">" => k >= 0,             // d > 0 (or any non-negative bound)
            ">=" => k > 0,             // d >= 1
            "<" => k <= 0,             // d < 0
            "<=" => k < 0,             // d <= -1
            _ => false,
        };
    }

    /// <summary>Operator as seen when the operands are swapped (<c>0 &lt; d</c> ≡ <c>d &gt; 0</c>).</summary>
    private static string Mirror(string op) => op switch
    {
        "<" => ">",
        ">" => "<",
        "<=" => ">=",
        ">=" => "<=",
        _ => op, // == and != are symmetric
    };

    /// <summary>The decimal value of a numeric literal (or a negated one), else null.</summary>
    private static decimal? AsNumericLiteral(AstNode node)
    {
        if (node is UnaryExpr { Operator: "-" } neg && AsNumericLiteral(neg.Operand) is { } inner)
            return -inner;

        return node is LiteralExpr { Kind: LiteralKind.Integer or LiteralKind.Decimal } lit
               && decimal.TryParse(lit.RawValue, NumberStyles.Number, CultureInfo.InvariantCulture, out var value)
            ? value
            : null;
    }

    // -------------------------------------------------------------------------
    // Fact extraction
    // -------------------------------------------------------------------------

    /// <summary>The atomic conditions known true when <paramref name="cond"/> holds.</summary>
    private static IReadOnlyList<AstNode> FactsOf(AstNode cond) => cond switch
    {
        BinaryExpr { Operator: "&&" } and => FactsOf(and.Left).Concat(FactsOf(and.Right)).ToList(),
        UnaryExpr { Operator: "!" } not => FactsOfNegated(not.Operand),
        // A disjunction asserts neither side on its own.
        BinaryExpr { Operator: "||" } => System.Array.Empty<AstNode>(),
        _ => new[] { cond },
    };

    /// <summary>The atomic conditions known true when <paramref name="cond"/> is false.</summary>
    private static IReadOnlyList<AstNode> FactsOfNegated(AstNode cond) => cond switch
    {
        BinaryExpr cmp when Flip(cmp.Operator) is { } flipped =>
            new AstNode[] { cmp with { Operator = flipped } },
        UnaryExpr { Operator: "!" } not => FactsOf(not.Operand),
        // !(a || b) ≡ !a && !b — both negations hold.
        BinaryExpr { Operator: "||" } or =>
            FactsOfNegated(or.Left).Concat(FactsOfNegated(or.Right)).ToList(),
        // !(a && b) ≡ !a || !b — a disjunction, nothing asserted.
        _ => System.Array.Empty<AstNode>(),
    };

    private static string? Flip(string op) => op switch
    {
        ">=" => "<",
        ">" => "<=",
        "<" => ">=",
        "<=" => ">",
        "==" => "!=",
        "!=" => "==",
        _ => null,
    };

    // -------------------------------------------------------------------------
    // Control flow
    // -------------------------------------------------------------------------

    /// <summary>True when the block cannot fall through — it always returns or rejects.</summary>
    private static bool Diverges(Block block)
    {
        if (block.TrailingExpr is not null)
            return false; // a trailing expression is the block's value: it falls through.
        if (block.Statements.Count == 0)
            return false;

        return block.Statements[^1] switch
        {
            ReturnStatement or RejectStatement => true,
            IfStatement { ElseBlock: { } elseBlock } ifs => Diverges(ifs.ThenBlock) && Diverges(elseBlock),
            _ => false,
        };
    }

    // -------------------------------------------------------------------------
    // Structural equality (location-insensitive) and AST traversal
    // -------------------------------------------------------------------------

    /// <summary>
    /// Location-insensitive structural equality for the divisor shapes a guard
    /// can name: identifiers, literals, member access, indexing, unary/binary
    /// arithmetic, and calls. An unrecognised pairing is conservatively treated
    /// as "not provably equal".
    /// </summary>
    private static bool SameExpr(AstNode? a, AstNode? b)
    {
        if (a is null || b is null || a.GetType() != b.GetType()) return false;

        return (a, b) switch
        {
            (IdentifierExpr x, IdentifierExpr y) => x.Name == y.Name,
            (LiteralExpr x, LiteralExpr y) => x.Kind == y.Kind && x.RawValue == y.RawValue,
            (MemberAccessExpr x, MemberAccessExpr y) => x.MemberName == y.MemberName && SameExpr(x.Object, y.Object),
            (IndexExpr x, IndexExpr y) => SameExpr(x.Collection, y.Collection) && SameExpr(x.Index, y.Index),
            (UnaryExpr x, UnaryExpr y) => x.Operator == y.Operator && SameExpr(x.Operand, y.Operand),
            (BinaryExpr x, BinaryExpr y) => x.Operator == y.Operator && SameExpr(x.Left, y.Left) && SameExpr(x.Right, y.Right),
            (CallExpr x, CallExpr y) => SameExpr(x.Target, y.Target) && SameArgs(x.Arguments, y.Arguments),
            _ => false,
        };
    }

    private static bool SameArgs(IReadOnlyList<AstNode> a, IReadOnlyList<AstNode> b)
    {
        if (a.Count != b.Count) return false;
        for (var i = 0; i < a.Count; i++)
            if (!SameExpr(a[i], b[i])) return false;
        return true;
    }

    private static IReadOnlyList<AstNode> Concat(IReadOnlyList<AstNode> a, IReadOnlyList<AstNode> b)
    {
        if (b.Count == 0) return a;
        var list = new List<AstNode>(a);
        list.AddRange(b);
        return list;
    }

    private static readonly Dictionary<System.Type, PropertyInfo[]> ChildProps = new();

    private static IEnumerable<AstNode> ChildNodes(AstNode node)
    {
        PropertyInfo[] props;
        lock (ChildProps)
        {
            if (!ChildProps.TryGetValue(node.GetType(), out props!))
            {
                props = node.GetType()
                    .GetProperties(BindingFlags.Public | BindingFlags.Instance)
                    .Where(p => typeof(AstNode).IsAssignableFrom(p.PropertyType) ||
                                typeof(IEnumerable<AstNode>).IsAssignableFrom(p.PropertyType))
                    .ToArray();
                ChildProps[node.GetType()] = props;
            }
        }

        foreach (var p in props)
        {
            var value = p.GetValue(node);
            if (value is AstNode child)
            {
                yield return child;
            }
            else if (value is IEnumerable<AstNode> children)
            {
                foreach (var c in children)
                    yield return c;
            }
        }
    }
}
