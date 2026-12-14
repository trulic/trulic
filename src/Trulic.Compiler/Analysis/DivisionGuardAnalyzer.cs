using System.Collections.Generic;
using System.Globalization;
using System.Linq;
using Trulic.Compiler.Analysis.Binding;
using Trulic.Compiler.Ast;
using Trulic.Compiler.Diagnostics;
using Trulic.Compiler.Formatting;
using Trulic.Compiler.Hir;
using Trulic.Compiler.Syntax;

namespace Trulic.Compiler.Analysis;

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
        var codeRoots = CodeRootEnumerator.Enumerate(module, analysis.BuiltOver, boundaryParser: true).ToList();
        foreach (var root in ExpressionRootEnumerator.Enumerate(module, analysis.BuiltOver))
        {
            // Where no `self` is in scope, a transition reads `self.Field` as the field `Field`: a guard and a divisor
            // then name the same read whether either writes it through `self` or by the field's name.
            var byName = GuardFlow.EntryGuardsReadSelfFieldsByName(root);
            var divisors = DivisorTypes.Of(root, analysis, byName);
            GuardFlow.Walk(
                divisors.WalkRoot, EntryFacts(root, codeRoots, analysis),
                new Divisions(diagnostics, divisors, byName));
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

    private sealed class Divisions(List<Diagnostic> diagnostics, DivisorTypes divisors, bool byName) : GuardFlow.Visitor
    {
        public override void Node(AstNode node, IReadOnlyList<AstNode> facts)
        {
            if (TryGetDivisor(node, out var divisor, out var isRemainder, byName))
                CheckDivisor(
                    node, byName ? SelfFieldReads.ByName(divisor) : divisor, isRemainder, ByName(facts),
                    diagnostics, divisors);
        }

        // A pattern is read as written; only the facts that hold at it read `self.Field` by the field's name.
        public override void Pattern(AstNode node, IReadOnlyList<AstNode> facts)
        {
            facts = ByName(facts);
            if (!TryGetDivisor(node, out var divisor, out var isRemainder)) return;
            if (isRemainder && node is CallExpr { Target: QualifiedIdentifierExpr path }
                && !divisors.RootTypes.ContainsKey(path.Parts[0]))
                return;
            if (divisors.RootNameIsKnownNonNumeric(divisor)) return;
            if (ProvesNonZero(divisor, facts)) return;
            Report(divisor, diagnostics);
        }

        private IReadOnlyList<AstNode> ByName(IReadOnlyList<AstNode> facts) =>
            byName && facts.Count > 0 ? facts.Select(SelfFieldReads.ByName).ToList() : facts;
    }

    /// <summary>Whether <paramref name="node"/> divides, and by what. Where <paramref name="selfFieldsByName"/> holds,
    /// <c>self.mod(…)</c> calls the field <c>mod</c> and takes no remainder.</summary>
    internal static bool TryGetDivisor(
        AstNode node, out AstNode divisor, out bool isRemainder, bool selfFieldsByName = false)
    {
        if (node is BinaryExpr { Operator: "/" } div)
        {
            divisor = div.Right;
            isRemainder = false;
            return true;
        }
        if (node is CallExpr { Arguments.Count: 1 } call && RemainderCalleeName(call.Target) is not null
            && !(selfFieldsByName && SelfFieldReads.PathOf(call.Target) is [_]))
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
        if (isRemainder && divisors.SkipsRemainder(division))
            return;

        if (divisors.IsKnownNonNumeric(division, divisor))
            return;

        if (ProvesNonZero(divisor, facts))
            return;

        Report(divisor, diagnostics);
    }

    private static void Report(AstNode divisor, List<Diagnostic> diagnostics)
    {
        var rendered = Formatter.FormatExpression(AstFragmentText.Expression(divisor));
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

    private readonly record struct SiteBinders(
        ISet<string> Rebound, IReadOnlyDictionary<string, string> Types, bool SkipRemainder);

    private readonly record struct DivisorTypes(
        IReadOnlyDictionary<string, string> RootTypes,
        IReadOnlyDictionary<AstNode, SiteBinders> At,
        AstNode WalkRoot)
    {
        public static DivisorTypes Of(ExpressionRoot root, ModuleAnalysis analysis, bool byName)
        {
            var at = new Dictionary<AstNode, SiteBinders>(ByIdentity.Instance);
            var sites = HirReader.After.Collect(root, analysis, node => TryGetDivisor(node, out _, out _, byName));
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

        private static Dictionary<string, string> ArithmeticScope(
            BoundSite site, ModuleAnalysis analysis)
        {
            var scope = new Dictionary<string, string>(System.StringComparer.Ordinal);
            foreach (var pair in site.Scope) scope[pair.Key] = pair.Value;
            foreach (var pair in site.BoundTypes)
                if (HirReader.AggregateName(pair.Value, analysis) is { } aggregate)
                    scope[pair.Key] = aggregate;
            return scope;
        }

        private sealed class ByIdentity : IEqualityComparer<AstNode>
        {
            public static readonly ByIdentity Instance = new();
            public bool Equals(AstNode? x, AstNode? y) => ReferenceEquals(x, y);
            public int GetHashCode(AstNode obj) =>
                System.Runtime.CompilerServices.RuntimeHelpers.GetHashCode(obj);
        }

        public bool SkipsRemainder(AstNode division) =>
            At.TryGetValue(division, out var site) && site.SkipRemainder;

        public bool IsKnownNonNumeric(AstNode division, AstNode divisor)
        {
            if (divisor is not IdentifierExpr id) return false;

            if (!At.TryGetValue(division, out var site)) return false;

            return IsGovernedNonNumeric(
                site.Rebound.Contains(id.Name)
                    ? Lookup(site.Types, id.Name)
                    : Lookup(RootTypes, id.Name));
        }

        public bool RootNameIsKnownNonNumeric(AstNode divisor) =>
            divisor is IdentifierExpr id && IsGovernedNonNumeric(Lookup(RootTypes, id.Name));

        private static string? Lookup(IReadOnlyDictionary<string, string> types, string name) =>
            types.TryGetValue(name, out var declared) ? declared : null;

        private static bool IsGovernedNonNumeric(string? name) =>
            HirReader.IsAggregateName(name)
            || name is not null
               && ConversionLattice.Governs(name, name)
               && !ConversionLattice.IsNumeric(name);
    }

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
