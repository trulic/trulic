using System.Collections.Generic;
using System.Globalization;
using System.Linq;
using Trulic.Compiler.Analysis.Binding;
using Trulic.Compiler.Ast;
using Trulic.Compiler.Diagnostics;
using Trulic.Compiler.Formatting;

namespace Trulic.Compiler.Analysis;

/// <summary>
/// Requires every divisor reachable in a shared expression root to be provably
/// non-zero (#355, #883, #887). Trulic does not make <c>/</c> implicitly
/// fallible; instead the author
/// guards the divisor — a function-level <c>check d != 0 rejects E</c>
/// precondition, an enclosing <c>if</c> branch, an early-return guard
/// (<c>if d == 0 { reject E }</c> before dividing), an <c>if</c> EXPRESSION
/// around the division (<c>if (d != 0) { a / d } else { 0 }</c>), or a
/// short-circuit operand (<c>d != 0 &amp;&amp; a / d &gt; 1</c>) — and the
/// rejection carries whatever error type the author chose. An unguarded divisor is a
/// <see cref="DiagnosticSeverity.Error"/>: the generated code would throw
/// <c>DivideByZeroException</c> at runtime, outside the Result contract.
///
/// <para>
/// Non-zeroness is established by a small set of recognised facts: a non-zero
/// numeric literal divisor, or a comparison in scope that pins the divisor's
/// sign (<c>d != 0</c>, <c>d &gt; 0</c>, <c>d &gt;= 1</c>, <c>d &lt; 0</c>,
/// <c>d &lt;= -1</c>, <c>d == 5</c>, and their mirrors). Facts flow through the
/// root: entry preconditions hold throughout it, an <c>if</c> condition holds in its
/// then-branch (its negation in the else-branch), a diverging guard
/// (<c>if C { return/reject }</c>) makes <c>!C</c> hold for the statements that
/// follow it, and a short-circuit operator's left operand holds entering its
/// right one (<c>C</c> for <c>&amp;&amp;</c>, <c>!C</c> for <c>||</c>) because
/// the host runs the right operand only in that case. An input typed by a
/// constrained alias carries its alias's checks (#751): a <c>parts: Quantity</c>
/// with <c>check value &gt; 0</c> is non-zero as a <c>check parts &gt; 0</c>
/// precondition is. Anything the analyzer
/// cannot prove is reported, so the diagnostic
/// is conservative — it may ask for a guard the author can see is redundant.
/// </para>
///
/// <para>
/// The root set comes from <see cref="ExpressionRootEnumerator"/>. Executable
/// roots retain the entry preconditions from <see cref="CodeRootEnumerator"/>.
/// Thus function and alias checks sequence, shape and entity checks remain
/// independent, and specification roots use the scope of their own tier.
/// </para>
/// </summary>
public static class DivisionGuardAnalyzer
{
    public static IReadOnlyList<Diagnostic> Analyze(ModuleDecl module) =>
        Analyze(module, new[] { module });

    public static IReadOnlyList<Diagnostic> Analyze(
        ModuleDecl module, IReadOnlyList<ModuleDecl> allModules)
        => Analyze(module, ModuleAnalysis.Build(module, allModules));

    internal static IReadOnlyList<Diagnostic> Analyze(ModuleDecl module, ModuleAnalysis analysis)
    {
        if (module is null) throw new System.ArgumentNullException(nameof(module));
        if (analysis is null) throw new System.ArgumentNullException(nameof(analysis));

        var diagnostics = new List<Diagnostic>();
        // The FULL tier. The decline reads each site's TYPED scope, and typing
        // a `let` over a call needs the call-return index — without it the
        // binding drops out, reads as unknown, and the rule demands a guard
        // that is itself TRULIC2116. The reduced tier cannot answer that, and
        // the difference is silent.
        // The accumulating boundary parser runs every alias check, so an
        // earlier alias check guards no divisor in a later one.
        var codeRoots = CodeRootEnumerator.Enumerate(module, analysis.BuiltOver, boundaryParser: true).ToList();
        foreach (var root in ExpressionRootEnumerator.Enumerate(module, analysis.BuiltOver))
        {
            var divisors = DivisorTypes.Of(root, analysis);
            GuardFlow.Walk(
                divisors.WalkRoot, EntryFacts(root, codeRoots, analysis), new Divisions(diagnostics, divisors));
        }
        return diagnostics;
    }

    private static IReadOnlyList<AstNode> EntryFacts(
        ExpressionRoot expressionRoot, IReadOnlyList<CodeRoot> codeRoots, ModuleAnalysis analysis)
    {
        foreach (var root in codeRoots)
        {
            if (!ReferenceEquals(root.Node, expressionRoot.Node)) continue;

            var facts = new List<AstNode>();
            // Each typed input holds a value its alias accepted, so each of the
            // alias's checks holds of it, read with `value` as the input.
            if (root.Types is { } types)
            {
                foreach (var input in types)
                {
                    foreach (var check in analysis.AliasChecksOf(input.Value))
                        foreach (var fact in GuardFlow.FactsOf(check.Condition))
                            if (AsInput(fact, input.Key) is { } stated)
                                facts.Add(stated);
                }
            }
            facts.AddRange(GuardFlow.EntryGuards(expressionRoot, codeRoots));
            return facts;
        }
        return System.Array.Empty<AstNode>();
    }

    /// <summary>An alias check's fact about <c>value</c>, stated of the input
    /// <paramref name="name"/>; null for a fact over any other form.</summary>
    private static AstNode? AsInput(AstNode fact, string name) => fact switch
    {
        IdentifierExpr { Name: "value" } id => new IdentifierExpr(name, id.Location),
        LiteralExpr literal => literal,
        UnaryExpr unary => AsInput(unary.Operand, name) is { } operand ? unary with { Operand = operand } : null,
        BinaryExpr binary => AsInput(binary.Left, name) is { } left && AsInput(binary.Right, name) is { } right
            ? binary with { Left = left, Right = right }
            : null,
        _ => null,
    };

    /// <summary>Checks each division or integer remainder call the guard walk reaches.</summary>
    private sealed class Divisions(List<Diagnostic> diagnostics, DivisorTypes divisors) : GuardFlow.Visitor
    {
        public override void Node(AstNode node, IReadOnlyList<AstNode> facts)
        {
            if (TryGetDivisor(node, out var divisor, out var isRemainder))
                CheckDivisor(node, divisor, isRemainder, facts, diagnostics, divisors);
        }

        /// <summary>
        /// A division written inside a match-arm or table-row PATTERN. The
        /// divisor's type is read against the root scope, which is the whole
        /// resolution a pattern position has. C# requires a CONSTANT pattern,
        /// so no pattern division with a non-constant operand can emit
        /// whatever this rule says; <c>probes/874-a-pattern-division-needs-a-constant</c>
        /// records that gap.
        /// </summary>
        public override void Pattern(AstNode node, IReadOnlyList<AstNode> facts)
        {
            if (!TryGetDivisor(node, out var divisor, out var isRemainder)) return;
            if (isRemainder && node is CallExpr { Target: QualifiedIdentifierExpr path }
                && !divisors.RootTypes.ContainsKey(path.Parts[0]))
                return;
            if (divisors.RootNameIsKnownNonNumeric(divisor)) return;
            if (ProvesNonZero(divisor, facts)) return;
            Report(divisor, diagnostics);
        }
    }

    internal static bool TryGetDivisor(AstNode node, out AstNode divisor, out bool isRemainder)
    {
        if (node is BinaryExpr { Operator: "/" } div)
        {
            divisor = div.Right;
            isRemainder = false;
            return true;
        }
        if (node is CallExpr { Arguments.Count: 1 } call && RemainderCalleeName(call.Target) is not null)
        {
            divisor = call.Arguments[0];
            isRemainder = true;
            return true;
        }
        divisor = null!;
        isRemainder = false;
        return false;
    }

    private static string? RemainderCalleeName(AstNode target) => target switch
    {
        MemberAccessExpr { MemberName: "mod" or "rem" } member => member.MemberName,
        QualifiedIdentifierExpr { Parts.Count: >= 2 } path when path.Parts[^1] is "mod" or "rem" => path.Parts[^1],
        _ => null,
    };

    private static void CheckDivisor(
        AstNode division, AstNode divisor, bool isRemainder, IReadOnlyList<AstNode> facts,
        List<Diagnostic> diagnostics, DivisorTypes divisors)
    {
        // A remainder call that does not resolve to an Integer remainder
        // (wrong receiver, wrong divisor type, or a non-intrinsic target) is
        // owned by TRULIC2118/2120/2122/2132 and needs no stacked divisor guard.
        if (isRemainder && divisors.SkipsRemainder(division))
            return;

        // The zero rule is for NUMERIC division. A governed non-numeric divisor
        // cannot be "zero" in that sense — temporal / scalar-equality rules own
        // those sites, and requiring `b != 0` would stack a second cause (#789).
        if (divisors.IsKnownNonNumeric(division, divisor))
            return;

        if (ProvesNonZero(divisor, facts))
            return;

        Report(divisor, diagnostics);
    }

    /// <summary>
    /// The help names a remedy the author can WRITE at the position that drew
    /// the diagnostic (#885), so each spelling is offered where it is legal.
    /// A block-bodied match arm takes the early return. A lambda body, a
    /// decision-table row and an expression-bodied arm hold no statement, and
    /// there the <c>if</c> expression is the universal answer: the
    /// short-circuit spelling turns the position's value into a
    /// <c>Boolean</c>, which <c>TRULIC2115</c> refuses wherever the position
    /// is not Boolean itself.
    /// </summary>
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
                   $"or an early return `if {rendered} == 0 {{ reject MathError.DivideByZero }}` before dividing — " +
                   "a block-bodied match arm takes that early return as well; " +
                   "where no statement reaches the division — a lambda body, a decision-table row, an " +
                   $"expression-bodied match arm — write the guard into the expression, as " +
                   $"`if ({rendered} != 0) {{ <the division> }} else {{ ... }}`, or, where the position holds a " +
                   $"`Boolean`, as `{rendered} != 0 && <a comparison over the division>`; " +
                   "the rejection carries a variant of your own domain error, and a non-zero literal divisor needs no guard",
        });
    }

    /// <summary>The binder's answer at one division: which names it rebinds
    /// there, the type it gives them, and whether a remainder call is already
    /// owned by a non-Integer receiver or argument rule.</summary>
    private readonly record struct SiteBinders(
        ISet<string> Rebound, IReadOnlyDictionary<string, string> Types, bool SkipRemainder);

    /// <summary>
    /// What the binder knows AT each division, so a bare divisor name is read
    /// where it is written. The decline below asserts a positive claim — this
    /// divisor needs no guard — and neither direction of a wrong answer is
    /// safe: a missed shadow drops the guard on a divisor that can be zero,
    /// and a shadow read where there is none demands a guard the author cannot
    /// write, since `b != 0` over a governed non-numeric is TRULIC2116. So the
    /// question is asked per SITE and never once per function.
    /// <para>
    /// Two answers per site, and BOTH are needed.
    /// <see cref="BoundSite.Binders"/> is SYNTACTIC: it says whether the name
    /// is bound here at all, and so whether the root scope may be consulted for
    /// it. <see cref="BoundSite.Scope"/> is TYPED: it says what a bound name
    /// holds. Reading `Scope` alone would fall back to the root for an unowned
    /// lambda parameter, which `Scope` leaves untyped — the shadow would go
    /// unseen and the guard would be dropped.
    /// </para>
    /// <para>
    /// So a rebound name takes the binder's OWN type, and a binding `Scope`
    /// could not resolve reads as unknown, which requires the guard. That is
    /// the direction to be wrong in: a demanded guard costs a second code on a
    /// program the operand-type rules already refuse, where a dropped guard
    /// costs a `DivideByZeroException` at runtime. A name NOT bound here takes
    /// the declared type from its root. A declared `self` is one such root
    /// binding and therefore carries its own type into every `Scope`.
    /// `DivisionGuardAnalyzerTests` crosses the binder kinds and
    /// `probes/789-divisor-shadowed-by-an-arm-binder` pins the reachable one.
    /// </para>
    /// </summary>
    private readonly record struct DivisorTypes(
        IReadOnlyDictionary<string, string> RootTypes,
        IReadOnlyDictionary<AstNode, SiteBinders> At,
        AstNode WalkRoot)
    {
        public static DivisorTypes Of(ExpressionRoot root, ModuleAnalysis analysis)
        {
            // Keyed by the NODE, and by reference. A `SourceLocation` cannot
            // key this: a chained `a / b / c` starts both its divisions at the
            // same token, so the two carry the same line and column.
            var at = new Dictionary<AstNode, SiteBinders>(ByIdentity.Instance);
            var sites = BoundSites.Collect(root, analysis, IsDivision);
            foreach (var site in sites)
            {
                var skipRemainder = site.Node is CallExpr && ShouldSkipRemainder(site, analysis);
                at[site.Node] = new SiteBinders(site.Binders, ArithmeticScope(site, analysis), skipRemainder);
            }

            return new DivisorTypes(root.Scope, at, sites.Count == 0 ? root.Node : sites[0].Root);
        }

        private static bool ShouldSkipRemainder(BoundSite site, ModuleAnalysis analysis)
        {
            var attempt = IntrinsicOperations.Resolve(site, analysis);
            if (attempt is null)
                return true;
            if (attempt.Receiver is not null && attempt.ResolvedReceiver is null)
                return true;
            if (attempt.ArgumentTypes.Count == 1)
            {
                if (attempt.ResolvedReceiver is not null)
                {
                    if (attempt.ArgumentTypes[0] is not null
                        && attempt.Conversions.Count == 1
                        && attempt.Conversions[0] is null)
                        return true;
                    if (attempt.ArgumentSlots.Count == 1
                        && attempt.ArgumentSlots[0] is { } slot
                        && IntrinsicCallAnalyzer.BranchArgumentMismatches(attempt.Arguments[0], slot, analysis).Any())
                        return true;
                }
                else if (attempt.ArgumentTypes[0] is { } argType
                    && analysis.ResolveBaseType(argType)?.Base is not { Identity: BoundTypeIdentity.BuiltIn { Name: "Integer" } })
                {
                    return true;
                }
            }
            return false;
        }

        /// <summary>
        /// The site's scope, with each aggregate named by its bound type. A
        /// name-keyed scope does not name a map's entry
        /// (<see cref="ExpressionTypes.ScopeName(BoundType)"/>).
        /// </summary>
        private static Dictionary<string, string> ArithmeticScope(
            BoundSite site, ModuleAnalysis analysis)
        {
            var scope = new Dictionary<string, string>(System.StringComparer.Ordinal);
            foreach (var pair in site.Scope) scope[pair.Key] = pair.Value;
            foreach (var pair in site.BoundTypes)
                if (ExpressionTypes.AggregateName(pair.Value, analysis) is { } aggregate)
                    scope[pair.Key] = aggregate;
            return scope;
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
            TryGetDivisor(node, out _, out _);

        public bool SkipsRemainder(AstNode division) =>
            At.TryGetValue(division, out var site) && site.SkipRemainder;

        /// <summary>
        /// A divisor whose declared type at THIS division is a governed
        /// non-numeric scalar — the civil / temporal grid's `b: LocalDateTime` and
        /// friends. Aliases and untyped expressions decline (keep requiring a
        /// guard), and so does a name the binder rebinds here to a type it
        /// could not resolve.
        /// </summary>
        public bool IsKnownNonNumeric(AstNode division, AstNode divisor)
        {
            if (divisor is not IdentifierExpr id) return false;

            // Every division that reaches here is in an EVALUATED position,
            // and `BoundSites.Collect` returns all of those — which
            // `EveryDivision_TheReflectionWalkReaches_IsCollectedByTheBinderWalk`
            // holds over the corpus. A miss would be that gate broken, so it
            // declines rather than guessing.
            if (!At.TryGetValue(division, out var site)) return false;

            return IsGovernedNonNumeric(
                site.Rebound.Contains(id.Name)
                    ? Lookup(site.Types, id.Name)
                    : Lookup(RootTypes, id.Name));
        }

        /// <summary>
        /// The same question with no binder in play — a divisor written in a
        /// PATTERN, where <see cref="BoundSites"/> collects no site at all.
        /// </summary>
        public bool RootNameIsKnownNonNumeric(AstNode divisor) =>
            divisor is IdentifierExpr id && IsGovernedNonNumeric(Lookup(RootTypes, id.Name));

        private static string? Lookup(IReadOnlyDictionary<string, string> types, string name) =>
            types.TryGetValue(name, out var declared) ? declared : null;

        private static bool IsGovernedNonNumeric(string? name) =>
            ExpressionTypes.IsAggregateName(name)
            || name is not null
               && ConversionLattice.Governs(name, name)
               && !ConversionLattice.IsNumeric(name);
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
        Trulic.Runtime.Rational k;
        if (SameExpr(cmp.Left, divisor) && AsNumericLiteral(cmp.Right) is { } kr)
        {
            op = cmp.Operator;
            k = kr;
        }
        else if (SameExpr(cmp.Right, divisor) && AsNumericLiteral(cmp.Left) is { } kl)
        {
            op = ScalarArithmeticPolicy.ScalarArithmeticPolicyFunctions.MirrorComparison(cmp.Operator);
            k = kl;
        }
        else
        {
            return false;
        }

        return ScalarArithmeticPolicy.ScalarArithmeticPolicyFunctions.GuardExcludesZero(op, k.Numerator.Sign);
    }

    private static Trulic.Runtime.Rational? AsNumericLiteral(AstNode node)
    {
        if (node is UnaryExpr { Operator: "-" } neg && AsNumericLiteral(neg.Operand) is { } inner) return -inner;
        if (node is not LiteralExpr { Kind: LiteralKind.Integer or LiteralKind.Decimal } literal) return null;
        try { return Trulic.Runtime.Rational.ParseExact(literal.RawValue); }
        catch (FormatException) { return null; }
    }

    // -------------------------------------------------------------------------
    // Structural equality (location-insensitive)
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
}
