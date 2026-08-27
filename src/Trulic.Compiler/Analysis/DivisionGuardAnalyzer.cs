using System.Collections.Generic;
using System.Globalization;
using System.Linq;
using System.Reflection;
using Trulic.Compiler.Analysis.Binding;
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
    public static IReadOnlyList<Diagnostic> Analyze(ModuleDecl module) =>
        Analyze(module, new[] { module });

    public static IReadOnlyList<Diagnostic> Analyze(
        ModuleDecl module, IReadOnlyList<ModuleDecl> allModules)
    {
        if (module is null) throw new System.ArgumentNullException(nameof(module));
        if (allModules is null) throw new System.ArgumentNullException(nameof(allModules));

        var diagnostics = new List<Diagnostic>();
        // The binder tier is all this reads: `BindersUnder` walks scope and
        // binders and never asks a call for its return type. The full build
        // indexes those on every module for nothing.
        var analysis = ModuleAnalysis.BuildWithoutCallReturnTypes(module, allModules);
        foreach (var func in module.Declarations.OfType<FunctionDecl>())
        {
            if (func.Body is not { } body)
                continue;

            // Check clauses are preconditions: their conditions hold throughout
            // the body, so they seed the fact set.
            var entryFacts = func.Checks
                .SelectMany(c => FactsOf(c.Condition))
                .ToList();

            WalkBlock(body, entryFacts, diagnostics, DivisorTypes.Of(func, body, analysis));
        }
        return diagnostics;
    }

    // -------------------------------------------------------------------------
    // Flow walk
    // -------------------------------------------------------------------------

    private static void WalkBlock(
        Block block, IReadOnlyList<AstNode> facts, List<Diagnostic> diagnostics, DivisorTypes divisors)
    {
        // `facts` accumulates as diverging guards narrow the remaining statements.
        var current = new List<AstNode>(facts);
        foreach (var stmt in block.Statements)
        {
            WalkStatement(stmt, current, diagnostics, divisors);

            // An early-return guard establishes its negation for everything after
            // it: once `if d == 0 { reject }` has run, the rest of the block only
            // executes when `d != 0`.
            if (stmt is IfStatement { ElseBlock: null } guard && Diverges(guard.ThenBlock))
                current.AddRange(FactsOfNegated(guard.Condition));
        }

        if (block.TrailingExpr is not null)
            WalkExpr(block.TrailingExpr, current, diagnostics, divisors);
    }

    private static void WalkStatement(
        AstNode stmt, IReadOnlyList<AstNode> facts, List<Diagnostic> diagnostics, DivisorTypes divisors)
    {
        switch (stmt)
        {
            case LetStatement let:
                WalkExpr(let.Value, facts, diagnostics, divisors);
                break;
            case ReturnStatement ret:
                WalkExpr(ret.Value, facts, diagnostics, divisors);
                break;
            case RejectStatement rej:
                WalkExpr(rej.Error, facts, diagnostics, divisors);
                break;
            case EmitStatement emit:
                WalkExpr(emit.Event, facts, diagnostics, divisors);
                break;
            case ExprStatement es:
                WalkExpr(es.Expression, facts, diagnostics, divisors);
                break;
            case IfStatement ifs:
                WalkExpr(ifs.Condition, facts, diagnostics, divisors);
                WalkBlock(ifs.ThenBlock, Concat(facts, FactsOf(ifs.Condition)), diagnostics, divisors);
                if (ifs.ElseBlock is { } elseBlock)
                    WalkBlock(elseBlock, Concat(facts, FactsOfNegated(ifs.Condition)), diagnostics, divisors);
                break;
            // The statement set is closed; every form is handled above. A future
            // statement kind carrying an expression must be added here so its
            // divisions are checked.
        }
    }

    private static void WalkExpr(
        AstNode node, IReadOnlyList<AstNode> facts, List<Diagnostic> diagnostics, DivisorTypes divisors)
    {
        switch (node)
        {
            case BinaryExpr { Operator: "/" } div:
                WalkExpr(div.Left, facts, diagnostics, divisors);
                WalkExpr(div.Right, facts, diagnostics, divisors);
                CheckDivisor(div, div.Right, facts, diagnostics, divisors);
                break;
            case RoundedDivisionExpr rd:
                WalkExpr(rd.Left, facts, diagnostics, divisors);
                WalkExpr(rd.Right, facts, diagnostics, divisors);
                if (rd.Increment is { } inc) WalkExpr(inc, facts, diagnostics, divisors);
                CheckDivisor(rd, rd.Right, facts, diagnostics, divisors);
                break;
            case IfExpr ife:
                WalkExpr(ife.Condition, facts, diagnostics, divisors);
                WalkExpr(ife.ThenBranch, Concat(facts, FactsOf(ife.Condition)), diagnostics, divisors);
                WalkExpr(ife.ElseBranch, Concat(facts, FactsOfNegated(ife.Condition)), diagnostics, divisors);
                break;
            default:
                foreach (var child in AstWalk.EvaluatedChildren(node))
                    WalkExpr(child, facts, diagnostics, divisors);
                foreach (var pattern in AstWalk.PatternChildren(node))
                    WalkPattern(pattern, diagnostics);
                break;
        }
    }

    /// <summary>
    /// A division written inside a match-arm or table-row PATTERN. C# requires
    /// a constant pattern, so the ONLY such division that can emit has a
    /// constant divisor — measured: a runtime one is refused with "A constant
    /// value of type 'decimal' is expected" however this rule answers. So the
    /// question here is the divisor's FORM, and no binder is consulted: a
    /// constant needs none, and for a non-constant a guard names a remedy that
    /// does not help.
    /// <para>
    /// A constant ZERO still reports, because it is the language's job to
    /// refuse it — the host's own answer would be a raw CS error on a program
    /// `compile check` had passed.
    /// </para>
    /// </summary>
    private static void WalkPattern(AstNode pattern, List<Diagnostic> diagnostics)
    {
        foreach (var node in PatternDescend(pattern))
        {
            var divisor = node switch
            {
                BinaryExpr { Operator: "/" } div => div.Right,
                RoundedDivisionExpr rounded => rounded.Right,
                _ => null,
            };
            if (divisor is null) continue;
            if (AsNumericLiteral(divisor) is not { } literal || literal != 0) continue;
            Report(divisor, diagnostics);
        }
    }

    private static IEnumerable<AstNode> PatternDescend(AstNode node)
    {
        yield return node;
        foreach (var child in AstWalk.Children(node))
            foreach (var deeper in PatternDescend(child))
                yield return deeper;
    }

    private static void CheckDivisor(
        AstNode division, AstNode divisor, IReadOnlyList<AstNode> facts,
        List<Diagnostic> diagnostics, DivisorTypes divisors)
    {
        // The zero rule is for NUMERIC division. A governed non-numeric divisor
        // cannot be "zero" in that sense — temporal / scalar-equality rules own
        // those sites, and requiring `b != 0` would stack a second cause (#789).
        if (divisors.IsKnownNonNumeric(division, divisor))
            return;

        if (ProvesNonZero(divisor, facts))
            return;

        Report(divisor, diagnostics);
    }

    private static void Report(AstNode divisor, List<Diagnostic> diagnostics)
    {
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
    /// Which names the binder rebinds AT each division, so a bare divisor name
    /// is read where it is written. The decline below asserts a positive claim
    /// — this divisor needs no guard — and neither direction of a wrong answer
    /// is safe: a missed shadow drops the guard on a divisor that can be zero,
    /// and a shadow read where there is none demands a guard the author cannot
    /// write, since `b != 0` over a governed non-numeric is TRULIC2116. So the
    /// question is asked per SITE and never once per function.
    /// <para>
    /// The walk carries an EMPTY base scope, which is what makes
    /// <see cref="BoundSite.Binders"/> answer it: that set holds the root's own
    /// scope as well as the enclosing binders, so seeding it with the
    /// parameters would put every parameter into every answer. Emptied, it is
    /// exactly the `let`, lambda, match-arm and table-row names enclosing the
    /// division. It is also SYNTACTIC, where
    /// <see cref="BoundSite.Scope"/> drops an arm binding whose payload type
    /// will not resolve and reports the parameter's type in its place — the
    /// wrong answer, with nothing to distinguish it from a right one.
    /// `DivisionGuardAnalyzerTests` crosses the binder kinds and
    /// `probes/789-divisor-shadowed-by-an-arm-binder` pins the reachable one.
    /// </para>
    /// </summary>
    private readonly record struct DivisorTypes(
        IReadOnlyDictionary<string, string> Parameters,
        IReadOnlyDictionary<AstNode, ISet<string>> ReboundAt)
    {
        public static DivisorTypes Of(FunctionDecl func, Block body, ModuleAnalysis analysis)
        {
            var parameters = new Dictionary<string, string>(System.StringComparer.Ordinal);
            foreach (var param in func.Params)
                parameters[param.Name] = param.Type.Name;

            // Keyed by the NODE, because a `SourceLocation` is a line/column
            // pair and a chained `a / b / c` starts both its divisions at the
            // same token: measured, every chain put two sites on one key and
            // the last write won. They shared a scope, which is why nothing
            // failed. Reference identity rather than the record's value
            // equality is belt-and-braces — two distinct divisions differ by
            // the `Location` every `AstNode` carries, so value equality would
            // not coalesce them either, and this cannot begin to.
            var rebound = new Dictionary<AstNode, ISet<string>>(ByIdentity.Instance);
            var walkScope = WalkScopeFor(func);
            foreach (var site in BoundSites.Collect(body, walkScope, analysis, [], IsDivision))
                rebound[site.Node] = site.Binders;

            return new DivisorTypes(parameters, rebound);
        }

        /// <summary>Reference identity. netstandard2.0 has no
        /// <c>ReferenceEqualityComparer</c>.</summary>
        private sealed class ByIdentity : IEqualityComparer<AstNode>
        {
            public static readonly ByIdentity Instance = new();
            public bool Equals(AstNode? x, AstNode? y) => ReferenceEquals(x, y);
            public int GetHashCode(AstNode obj) =>
                System.Runtime.CompilerServices.RuntimeHelpers.GetHashCode(obj);
        }

        private static bool IsDivision(AstNode node) =>
            node is BinaryExpr { Operator: "/" } or RoundedDivisionExpr;

        /// <summary>
        /// A divisor whose declared type at THIS division is a governed
        /// non-numeric scalar — the civil / temporal grid's `b: DateTime` and
        /// friends. Aliases and untyped expressions decline (keep requiring a
        /// guard), as does any name the binder rebinds here.
        /// </summary>
        public bool IsKnownNonNumeric(AstNode division, AstNode divisor)
        {
            if (divisor is not IdentifierExpr id) return false;

            // Every division that reaches here is in an EVALUATED position,
            // and `BoundSites.Collect` returns all of those — which
            // `EveryDivision_TheReflectionWalkReaches_IsCollectedByTheBinderWalk`
            // holds over the corpus. A miss would be that gate broken, so it
            // declines rather than guessing.
            if (!ReboundAt.TryGetValue(division, out var rebound)) return false;
            if (rebound.Contains(id.Name)) return false;

            return Parameters.TryGetValue(id.Name, out var name)
                && ScalarSlotFit.Governs(name, name)
                && !ScalarSlotFit.IsNumeric(name);
        }
    }

    /// <summary>
    /// The base scope the divisor walk runs under: empty EXCEPT a declared
    /// <c>self</c>. <c>Collect</c> normalizes <c>self.&lt;field&gt;</c> whenever
    /// the base scope lacks the key, and <c>SelfFieldNormalizer</c> requires its
    /// callers to gate on <c>self</c> not being a real binding — a genuine
    /// <c>self: Order</c> parameter keeps its accesses. Violating that hands
    /// every consumer on this path a rewritten tree.
    /// <para>
    /// Internal because the convergence gate crosses the walks under THIS
    /// scope. A gate holding its own copy of the rule cannot fail when the
    /// rule here changes, which is what a copy of it did.
    /// </para>
    /// </summary>
    internal static IReadOnlyDictionary<string, string> WalkScopeFor(FunctionDecl func)
    {
        var scope = new Dictionary<string, string>(System.StringComparer.Ordinal);
        if (func is null) return scope;
        foreach (var param in func.Params)
        {
            if (string.Equals(param.Name, "self", System.StringComparison.Ordinal))
                scope["self"] = param.Type.Name;
        }
        return scope;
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
