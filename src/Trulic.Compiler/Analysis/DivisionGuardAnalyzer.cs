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
        var codeRoots = CodeRootEnumerator.Enumerate(module, analysis.BuiltOver).ToList();
        foreach (var root in ExpressionRootEnumerator.Enumerate(module, analysis.BuiltOver))
        {
            var divisors = DivisorTypes.Of(root, analysis);
            var entryFacts = EntryFacts(root, codeRoots, analysis);
            if (divisors.WalkRoot is Block block)
                WalkBlock(block, entryFacts, diagnostics, divisors);
            else
                WalkExpr(divisors.WalkRoot, entryFacts, diagnostics, divisors);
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
                    foreach (var check in analysis.CollectInheritedChecks(input.Value.Name))
                        foreach (var fact in FactsOf(check.Condition))
                            if (AsInput(fact, input.Key) is { } stated)
                                facts.Add(stated);
                }
            }
            foreach (var guard in root.InitialGuards)
            {
                var node = !expressionRoot.Scope.ContainsKey("self")
                    && FreeIdentifiers.ReferencesName(guard.Node, "self")
                        ? SelfFieldNormalizer.Normalize(guard.Node)
                        : guard.Node;
                facts.AddRange(guard.Negated ? FactsOfNegated(node) : FactsOf(node));
            }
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
            // A form the statement walk does not know still has its divisions
            // checked — it loses the narrowing, never a division. Discarding
            // this answer is what made the claim false: a statement kind
            // dropped from the switch took its divisions with it.
            if (!WalkStatement(stmt, current, diagnostics, divisors))
                foreach (var child in AstWalk.EvaluatedChildren(stmt))
                    WalkExpr(child, current, diagnostics, divisors);

            // An early-return guard establishes its negation for everything after
            // it: once `if d == 0 { reject }` has run, the rest of the block only
            // executes when `d != 0`.
            if (stmt is IfStatement { ElseBlock: null } guard && Diverges(guard.ThenBlock))
                current.AddRange(FactsOfNegated(guard.Condition));

            // A `let` that rebinds a name drops every fact naming it: the
            // fact's `b` and a later `b` are different bindings.
            if (stmt is LetStatement let)
                current = new List<AstNode>(DropShadowed(current, new[] { let.Name }));
        }

        if (block.TrailingExpr is not null)
            WalkExpr(block.TrailingExpr, current, diagnostics, divisors);
    }

    /// <summary>
    /// Walk one statement, and report whether this is a form that carries
    /// facts. FALSE rather than a silent skip: a statement kind added to the
    /// language reaches the generic child descent instead of vanishing, which
    /// costs the narrowing but never a division.
    /// </summary>
    private static bool WalkStatement(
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
            default:
                return false;
        }
        return true;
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
            case IfExpr ife:
                WalkExpr(ife.Condition, facts, diagnostics, divisors);
                WalkExpr(ife.ThenBranch, Concat(facts, FactsOf(ife.Condition)), diagnostics, divisors);
                WalkExpr(ife.ElseBranch, Concat(facts, FactsOfNegated(ife.Condition)), diagnostics, divisors);
                break;
            // A match arm's body and a table row's result are STATEMENTS, and
            // they reach this walk as evaluated children. Route them back to
            // the statement walk: the facts a guard establishes — an early
            // return, an if/else branch — live there and nowhere else, so
            // descending them as plain expressions loses every guard written
            // inside an arm and demands one the author has already written.
            case Block block:
                WalkBlock(block, facts, diagnostics, divisors);
                break;
            default:
                if (WalkStatement(node, facts, diagnostics, divisors))
                    break;
                foreach (var child in AstWalk.EvaluatedChildren(node))
                    WalkExpr(child, FactsEntering(node, child, facts), diagnostics, divisors);
                foreach (var pattern in AstWalk.PatternChildren(node))
                    WalkPattern(pattern, facts, diagnostics, divisors);
                break;
        }
    }

    /// <summary>
    /// A division written inside a match-arm or table-row PATTERN. The rule is
    /// the same one evaluated positions get — a divisor must be provably
    /// non-zero — but the divisor's TYPE is resolved differently, because the
    /// binder walk does not enter a pattern and so has no site to answer from.
    /// Here the name is read against the root scope, which is the whole
    /// resolution a pattern position has.
    /// <para>
    /// Refining it further would be answering a question the host has already
    /// closed: C# requires a CONSTANT pattern, so no pattern division with a
    /// non-constant operand can emit whatever this rule says.
    /// <c>probes/874-a-pattern-division-needs-a-constant</c> records that gap,
    /// which is wider than division and not this change's to close.
    /// </para>
    /// </summary>
    private static void WalkPattern(
        AstNode pattern, IReadOnlyList<AstNode> facts,
        List<Diagnostic> diagnostics, DivisorTypes divisors)
    {
        foreach (var node in PatternDescend(pattern))
        {
            var divisor = node switch
            {
                BinaryExpr { Operator: "/" } div => div.Right,
                _ => null,
            };
            if (divisor is null) continue;
            if (divisors.RootNameIsKnownNonNumeric(divisor)) continue;
            if (ProvesNonZero(divisor, facts)) continue;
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
    /// there, and the type it gives them.</summary>
    private readonly record struct SiteBinders(
        ISet<string> Rebound, IReadOnlyDictionary<string, string> Types);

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
                at[site.Node] = new SiteBinders(site.Binders, ArithmeticScope(site, analysis));

            return new DivisorTypes(root.Scope, at, sites.Count == 0 ? root.Node : sites[0].Root);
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
            node is BinaryExpr { Operator: "/" };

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

    /// <summary>
    /// The boolean spine's operator vocabulary, read from one place. Three
    /// sites in this file branch on it — <see cref="FactsOf"/>,
    /// <see cref="FactsOfNegated"/> and <see cref="FactsEntering"/> — and a
    /// site that learns a spelling the others do not stops honouring a guard
    /// in silence, which is the defect this rule keeps re-acquiring.
    /// <para>
    /// The keyword spellings are the ones the rest of the toolchain already
    /// reads for the same operators: <c>CommonEmitter.MapOperator</c> lowers
    /// <c>and</c> to <c>&amp;&amp;</c>, and <c>MutationVariantGenerator</c>
    /// and <c>UfcsRewriter</c> take both spellings. No parser rule builds them
    /// today, so <c>DivisionGuardAnalyzerTests</c> pins them at the AST.
    /// </para>
    /// </summary>
    private static bool IsConjunction(string op) => op is "&&" or "and";

    /// <inheritdoc cref="IsConjunction"/>
    private static bool IsDisjunction(string op) => op is "||" or "or";

    /// <summary>The atomic conditions known true when <paramref name="cond"/> holds.</summary>
    private static IReadOnlyList<AstNode> FactsOf(AstNode cond) => cond switch
    {
        BinaryExpr bin when IsConjunction(bin.Operator) =>
            FactsOf(bin.Left).Concat(FactsOf(bin.Right)).ToList(),
        UnaryExpr { Operator: "!" } not => FactsOfNegated(not.Operand),
        // A disjunction asserts neither side on its own.
        BinaryExpr bin when IsDisjunction(bin.Operator) => System.Array.Empty<AstNode>(),
        _ => new[] { cond },
    };

    /// <summary>The atomic conditions known true when <paramref name="cond"/> is false.</summary>
    private static IReadOnlyList<AstNode> FactsOfNegated(AstNode cond) => cond switch
    {
        BinaryExpr cmp when Flip(cmp.Operator) is { } flipped =>
            new AstNode[] { cmp with { Operator = flipped } },
        UnaryExpr { Operator: "!" } not => FactsOf(not.Operand),
        // !(a || b) ≡ !a && !b — both negations hold.
        BinaryExpr bin when IsDisjunction(bin.Operator) =>
            FactsOfNegated(bin.Left).Concat(FactsOfNegated(bin.Right)).ToList(),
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

    /// <summary>
    /// What holds INSIDE one evaluated child. A binder rebinds its name for
    /// its body, so a fact about the OUTER name is not a fact about this one —
    /// the same rule <c>BoundSites.DropShadowed</c> applies to a path guard. A
    /// fact written inside the body is established after the rebind and
    /// survives. An arm's <c>when</c> clause holds in that arm's body, which is
    /// the only place it can be read.
    /// <para>
    /// REACHING the children stays <see cref="AstWalk.EvaluatedChildren"/>'s
    /// job; this says only what is true once you are there. That split is the
    /// point: a new evaluated edge is descended whether or not this knows how
    /// to narrow it, where a hand-written child set here would drop it. Every
    /// round of this rule's history is one place a private copy of a walk was
    /// weaker than the walk it copied.
    /// </para>
    /// </summary>
    private static IReadOnlyList<AstNode> FactsEntering(
        AstNode parent, AstNode child, IReadOnlyList<AstNode> facts)
    {
        switch (parent)
        {
            case MatchExpr match:
            {
                foreach (var arm in match.Arms)
                {
                    var isGuard = ReferenceEquals(child, arm.Guard);
                    if (!isGuard && !ReferenceEquals(child, arm.Body)) continue;

                    var inside = DropShadowed(facts, ExpressionTypes.ArmBoundNames(match, arm));
                    return isGuard || arm.Guard is null
                        ? inside
                        : Concat(inside, FactsOf(arm.Guard));
                }
                return facts; // the subject, evaluated outside every arm
            }
            case TableExpr table:
            {
                foreach (var row in table.Rows)
                {
                    if (!ReferenceEquals(child, row.Result)) continue;
                    var bound = new List<string>();
                    foreach (var pattern in row.Patterns)
                        bound.AddRange(ExpressionTypes.ArmBoundNames(pattern));
                    return DropShadowed(facts, bound);
                }
                return facts; // an input column
            }
            case LambdaExpr lambda when ReferenceEquals(child, lambda.Body):
                return DropShadowed(facts, new[] { lambda.Parameter });

            // The cases above are SCOPE: a binder rebinds a name, so facts
            // about the old binding are dropped. The cases below are CONTROL
            // FLOW: the host reaches this child only under a condition, so
            // facts are added. The two read alike and mean opposite things, so
            // a new case belongs in whichever group its question falls in.

            // The host short-circuits both operators, so the LEFT operand is a
            // guard for the right one: a conjunction runs the right operand
            // only when the left one is true, a disjunction only when it is
            // false. The fact holds entering the RIGHT child and nowhere else —
            // a guard written after the division proves nothing, because the
            // division already ran.
            case BinaryExpr conjunction when IsConjunction(conjunction.Operator)
                && ReferenceEquals(child, conjunction.Right):
                return Concat(facts, FactsOf(conjunction.Left));
            case BinaryExpr disjunction when IsDisjunction(disjunction.Operator)
                && ReferenceEquals(child, disjunction.Right):
                return Concat(facts, FactsOfNegated(disjunction.Left));
            default:
                return facts;
        }
    }

    /// <summary>
    /// The facts that survive rebinding <paramref name="bound"/>. A fact whose
    /// text names a rebound identifier is about the OLD binding and proves
    /// nothing about the new one — matching facts to divisors by name without
    /// this lets a `check b != 0` on a parameter satisfy the guard for a
    /// shadowing arm binder, and the division throws at runtime.
    /// </summary>
    private static IReadOnlyList<AstNode> DropShadowed(
        IReadOnlyList<AstNode> facts, IEnumerable<string> bound)
    {
        var names = new List<string>(bound);
        if (names.Count == 0 || facts.Count == 0) return facts;
        var kept = new List<AstNode>(facts.Count);
        foreach (var fact in facts)
        {
            var shadowed = false;
            foreach (var name in names)
                if (FreeIdentifiers.ReferencesName(fact, name)) { shadowed = true; break; }
            if (!shadowed) kept.Add(fact);
        }
        return kept;
    }

    private static IReadOnlyList<AstNode> Concat(IReadOnlyList<AstNode> a, IReadOnlyList<AstNode> b)
    {
        if (b.Count == 0) return a;
        var list = new List<AstNode>(a);
        list.AddRange(b);
        return list;
    }


}
