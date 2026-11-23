using System.Collections.Generic;
using System.Globalization;
using System.Linq;
using System.Runtime.CompilerServices;
using System.Threading;
using Trulic.Compiler.Analysis.Binding;
using Trulic.Compiler.Ast;

namespace Trulic.Compiler.Analysis;

/// <summary>
/// The single source of truth for when one <c>match</c> arm subsumes another by
/// union variant (#377). Shared by <see cref="TransitionAnalyzer"/>'s
/// redundant-arm warning (TRULIC2086), <c>ExpressionEmitter</c>'s dead-arm drop,
/// and the verification-obligation counters (<see cref="CyclomaticComplexity"/> /
/// <see cref="BranchSites"/>) so all four reason over exactly the arms codegen
/// executes — an arm the emitter drops must be one the analyzer flags and one the
/// obligation count excludes, so codegen never silently deletes a live arm and
/// the trace-coverage requirement never exceeds what the emitted code can produce.
/// <para>
/// It answers two related questions: <see cref="ClosingArmIndex"/> — where do
/// the arms stop being reachable; and <see cref="ClosedByUnguardedArms"/> — is
/// the Trulic match total. Emission preserves that answer through ordered
/// independent tests and never asks host-switch exhaustiveness.
/// </para>
/// </summary>
internal static class MatchArmSubsumption
{
    private static readonly ConditionalWeakTable<MatchExpr, StrongBox<int>> ClosingIndices = new();
    private static readonly ConditionalWeakTable<MatchExpr,
        ConditionalWeakTable<ModuleAnalysis, StrongBox<int>>> TypedClosingIndices = new();
    private static readonly ConditionalWeakTable<MatchExpr,
        ConditionalWeakTable<ModuleAnalysis,
            System.Collections.ObjectModel.ReadOnlyCollection<(MatchArm Arm, int Index)>>> TypedLiveArmRows = new();
    private static readonly ConditionalWeakTable<MatchExpr, StrongBox<int>> ValueClosingIndices = new();
    private static readonly ConditionalWeakTable<MatchExpr, ReadOnlyIndexSet> RedundantNumericIndices = new();
    private static readonly ConditionalWeakTable<MatchExpr, ParsedNumericArms> ParsedNumericRows = new();
    private static readonly ConditionalWeakTable<MatchExpr, IReadOnlyList<(MatchArm Arm, int Index)>> LiveArmRows = new();
    private static readonly ConditionalWeakTable<TableExpr, StrongBox<int>> TableClosingIndices = new();
    private static readonly ConditionalWeakTable<TableExpr,
        ConditionalWeakTable<ModuleAnalysis, StrongBox<int>>> TypedTableClosingIndices = new();
    private static readonly AsyncLocal<CoverageWork?> Work = new();

    /// <summary>
    /// The coverage work done in the current flow since <see cref="CountWork"/>:
    /// each per-match computation behind the caches above, and each arm or
    /// matrix row the computations visit. A test bounds the work with it,
    /// where a wall clock varies with the machine's load.
    /// </summary>
    internal sealed class CoverageWork
    {
        private int _computations;
        private long _rows;

        public int Computations => Volatile.Read(ref _computations);
        public long RowsVisited => Interlocked.Read(ref _rows);
        internal void Computed(int rows)
        {
            Interlocked.Increment(ref _computations);
            Interlocked.Add(ref _rows, rows);
        }
        internal void Visited(int rows) => Interlocked.Add(ref _rows, rows);
    }

    /// <summary>Starts counting coverage work in the current flow.</summary>
    internal static CoverageWork CountWork() => Work.Value = new CoverageWork();

    /// <summary>
    /// The subject of <paramref name="match"/> as the verification tier's
    /// <c>MatchExhaustivenessUnderGuards</c> claim models it, or null when the
    /// claim does not: a name the binder types at <paramref name="site"/>,
    /// whose base type is an integer width, <c>Decimal</c>, or a union with an
    /// effective variant list (through an alias, only one whose chain reads by
    /// name in the module as its author declared it). The claim's generator gates on this, and
    /// TRULIC2097 leaves a guarded match over such a subject to it (#605), so
    /// the two cannot disagree about who answers. The analyzer reads the source
    /// and the generator the rewritten module, where a refined-alias subject is
    /// unwrapped to <c>.Value</c>; peeling that unwrap gives both one name.
    /// </summary>
    public static GuardCoverSubject? GuardCoverSubjectOf(
        MatchExpr match, BoundSite site, ModuleAnalysis analysis)
    {
        if (ExpressionTypes.PeelValueAccess(match.Subject, site.Scope, analysis) is not IdentifierExpr subject)
            return null;
        if (!site.Scope.TryGetValue(subject.Name, out var declaredTypeName)) return null;
        var typeName = analysis.BaseTypeName(declaredTypeName);
        var variants = analysis.EffectiveVariantsOf(typeName);
        // The proof reads an alias chain hop by hop by bare name, so each hop
        // must name here the declaration the author's chain names.
        if (declaredTypeName != typeName && !analysis.AliasChainReadsAsDeclared(declaredTypeName))
            return null;
        return typeName is "Integer" or "Decimal" or "Rational" || variants is not null
            ? new GuardCoverSubject(
                subject.Name,
                declaredTypeName,
                typeName,
                variants,
                analysis.BindTypeName(declaredTypeName) is { } bound
                    ? TransitionAnalyzer.CoverageDomainOf(bound, analysis)
                    : null)
            : null;
    }

    /// <summary>
    /// The names in scope other than the subject that the guards of
    /// <paramref name="match"/> read, in ordinal order. The proof reads each as
    /// a free value of its declared type.
    /// </summary>
    public static IReadOnlyList<string> GuardCoverOtherNames(
        MatchExpr match, GuardCoverSubject subject, BoundSite site, ModuleAnalysis analysis)
    {
        var heads = new SortedSet<string>(System.StringComparer.Ordinal);
        foreach (var arm in GuardCoverArms(match, analysis))
            FreeIdentifiers.CollectHeads(arm.Guard, heads);
        return heads.Where(name => name != subject.Name && site.Scope.ContainsKey(name)).ToList();
    }

    /// <summary>
    /// The arms the guard-cover tier reads: the arms the emitter keeps
    /// (<see cref="LiveArms(MatchExpr, ModuleAnalysis)"/>), which are the arms
    /// the proof's coverage encodes. An arm the emitter drops never runs, so
    /// its pattern, its guard and the names its guard reads take no match away
    /// from the proof.
    /// </summary>
    public static IEnumerable<MatchArm> GuardCoverArms(MatchExpr match, ModuleAnalysis analysis) =>
        LiveArms(match, analysis).Select(entry => entry.Arm);

    public static bool GuardCoverOwns(
        MatchExpr match, GuardCoverSubject subject, ModuleAnalysis analysis) =>
        GuardCoverArms(match, analysis).Any(arm => arm.Guard is not null)
        || analysis.CollectInheritedChecks(subject.DeclaredTypeName).Count > 0
           && GuardCoverArms(match, analysis).All(arm => arm.Guard is null
               && UnwrapPattern(arm.Pattern) is LiteralExpr { Kind: LiteralKind.Integer or LiteralKind.Decimal });

    /// <summary>
    /// Why the guard-cover claim declines a match whose subject it models, or
    /// null when it answers. Each reason is context that narrows a value the
    /// guards read and that the claim does not encode: a path guard or entry
    /// precondition in <paramref name="site"/> that mentions the subject or a
    /// guard name, a <c>let</c>-bound subject or guard name, or another
    /// mention of one in the root, which control flow the binder does not
    /// record may have narrowed.
    /// <para>
    /// A path guard over other names only is no reason (#751): the claim
    /// reads the subject and each guard name as a free value of its type, and
    /// a condition over other free values constrains none of them, so the
    /// answer is the same with the condition as without it. A name that
    /// links them, a <c>let</c> over the subject or a guard name, is another
    /// mention of that name in the root, which the loop below declines. A
    /// guard that reads <c>self</c> may read a field the subject names, so it
    /// counts as a mention.
    /// </para>
    /// </summary>
    public static string? GuardCoverContextDecline(
        MatchExpr match, GuardCoverSubject subject, BoundSite site, string contextName, ModuleAnalysis analysis)
    {
        var names = GuardCoverOtherNames(match, subject, site, analysis).Prepend(subject.Name).ToList();
        if (site.Guards.Any(guard => Mentions(guard, names)))
            return "the site is under a path guard this tier does not encode";
        foreach (var name in names)
        {
            var role = name == subject.Name ? "the subject" : "the guard name";
            if (site.Lets.ContainsKey(name))
                return $"{role} `{name}` is `let`-bound and its defining equality is not encoded";
            if (FreeIdentifiers.ReferencesNameOutside(site.Root, match, name))
                return $"{role} `{name}` is referenced elsewhere in `{contextName}`, "
                    + "so it may be narrowed by control flow this tier cannot see";
        }
        return null;
    }

    /// <summary>Whether <paramref name="guard"/> reads one of
    /// <paramref name="names"/>, or <c>self</c>, in any of its parts.</summary>
    private static bool Mentions(PathGuard guard, IReadOnlyList<string> names)
    {
        bool Named(string name) => name == "self" || names.Contains(name, System.StringComparer.Ordinal);
        return FreeIdentifiers.ReferencesAny(guard.Node, Named)
            || FreeIdentifiers.ReferencesAny(guard.CompanionGuard, Named)
            || (guard.SubjectVar is { } subjectVar && Named(subjectVar))
            || (guard.RowPatterns?.Any(row => Named(row.Var) || FreeIdentifiers.ReferencesAny(row.Pattern, Named)) ?? false);
    }

    /// <summary>
    /// Why the guard-cover claim cannot STATE a match whose subject and
    /// context it models, or null when every arm is in the forms its encoder
    /// writes (#605). An allow-list, so a form added to the language is
    /// declined until the encoder states it:
    /// <list type="bullet">
    /// <item>a pattern is <c>_</c>, a signed integer literal in decimal digits or a signed decimal literal
    /// of at most 28 plain digits over a numeric subject,
    /// or a variant of a union subject, unqualified or qualified by any
    /// spelling that names the subject's union declaration (<c>Ev.Payload</c>,
    /// <c>L.Ev.Payload</c>, <c>Alpha.Lib.Ev.Payload</c>), bare or with payload slots that are
    /// each <c>_</c> or a binding of a built-in number or <c>Boolean</c>
    /// field;</item>
    /// <item>a guard is built from <c>true</c>, <c>false</c>, integer
    /// literals in decimal digits (not hexadecimal, which the encoder does not state), decimal literals of at most 28 plain digits, the numeric subject, the arm's own numeric or
    /// <c>Boolean</c> payload bindings, any other name in scope of a number or
    /// <c>Boolean</c> type, a negated literal, the comparisons,
    /// and <c>&amp;&amp; || !</c>. No arithmetic: the proof reads numbers as
    /// unbounded and exact, while the run time overflows an integer and
    /// rounds a <c>Decimal</c>, so a guard over a sum could be proved and then
    /// throw.</item>
    /// <item>each <c>check</c> clause the subject's type and each other
    /// name's type inherit is in the guard forms, read over <c>value</c>,
    /// because the proof asserts it.</item>
    /// </list>
    /// <c>GuardCoverAgreementTests</c> holds every form on the list, and one
    /// form past each, to the proof's answer.
    /// </summary>
    public static string? GuardCoverFormDecline(
        MatchExpr match, GuardCoverSubject subject, BoundSite site, ModuleAnalysis analysis)
    {
        // Another name in scope is a free value of its type to the proof,
        // which is sound: leaving it unconstrained only widens the search.
        var inScope = new Dictionary<string, GuardSort>(System.StringComparer.Ordinal);
        foreach (var entry in site.Scope)
        {
            inScope[entry.Key] = analysis.BaseTypeName(entry.Value) switch
            {
                "Integer" or "Decimal" or "Rational" => GuardSort.Number,
                "Boolean" => GuardSort.Boolean,
                _ => GuardSort.None,
            };
        }
        var numericSubject = subject.TypeName is "Integer" or "Decimal" or "Rational";
        var union = !numericSubject && subject.Variants is { } variants && !analysis.IsVisibleEnum(subject.TypeName)
            ? variants
            : null;
        // The proof asserts the `check` clauses of the subject's type and of
        // each other guard name's type, so each must be a form it states too.
        foreach (var name in GuardCoverOtherNames(match, subject, site, analysis).Prepend(subject.Name))
        {
            var declared = name == subject.Name ? subject.DeclaredTypeName : site.Scope[name];
            if (analysis.BaseTypeName(declared) != declared && !analysis.AliasChainReadsAsDeclared(declared))
                return $"the alias chain of `{declared}` does not read as declared in this module";
            var value = new Dictionary<string, GuardSort>(System.StringComparer.Ordinal)
            {
                ["value"] = inScope.TryGetValue(name, out var sort) ? sort : GuardSort.None,
            };
            foreach (var clause in analysis.CollectInheritedChecks(declared))
            {
                if (SortOf(clause.Condition, value, analysis) != GuardSort.Boolean)
                    return $"a `check` clause of `{declared}` is not a form this tier states";
            }
        }
        // The module that declares the subject's union, so a qualified arm is
        // read against that declaration and not a same-named one.
        var unionModule = union is null ? null : analysis.DeclaringModuleOfTypeName(subject.TypeName);
        foreach (var arm in GuardCoverArms(match, analysis))
        {
            var bindings = new Dictionary<string, GuardSort>(inScope, System.StringComparer.Ordinal);
            bindings[subject.Name] = numericSubject ? GuardSort.Number : GuardSort.None;
            if (!StatedPattern(arm.Pattern, numericSubject, union, subject.TypeName, unionModule, analysis, bindings))
                return $"the arm pattern `{arm.Pattern.GetType().Name}` is not a form this tier states";
            if (arm.Guard is not null && SortOf(arm.Guard, bindings, analysis) != GuardSort.Boolean)
                return "a guard reads a name or an operator this tier does not state";
        }
        return null;
    }

    private enum GuardSort { None, Number, Boolean }

    /// <summary>Whether a decimal literal is the value the run time holds: plain
    /// digits around one point, captured exactly as Rational.</summary>
    private static bool ExactDecimal(string raw) =>
        raw.TrimStart('-', '+').Count(c => c == '.') <= 1
        && raw.TrimStart('-', '+').All(c => c == '.' || c is >= '0' and <= '9')
        && raw.Any(c => c is >= '0' and <= '9');

    private static bool StatedPattern(
        AstNode pattern,
        bool numericSubject,
        IReadOnlyList<EffectiveVariant>? union,
        string unionName,
        string? unionModule,
        ModuleAnalysis analysis,
        Dictionary<string, GuardSort> bindings)
    {
        if (pattern is IdentifierExpr { Name: "_" }) return true;
        // A name at the top binds the subject (#1241, D16): a number the
        // guard may read, as the subject itself.
        if (ExpressionTypes.TopBinder(pattern) is { } top)
        {
            if (numericSubject) bindings[top.Name] = GuardSort.Number;
            return true;
        }
        if (pattern is LiteralExpr literal)
            return numericSubject
                   && (literal.Kind is LiteralKind.Integer
                       || literal.Kind is LiteralKind.Decimal && ExactDecimal(literal.RawValue));
        if (union is null) return false;

        var (head, slots) = pattern switch
        {
            CallExpr call => (call.Target, call.Arguments),
            ConstructExpr construct => (
                (AstNode)new IdentifierExpr(construct.Type.Name, construct.Location),
                (IReadOnlyList<AstNode>)construct.Assignments),
            _ => (pattern, (IReadOnlyList<AstNode>)System.Array.Empty<AstNode>()),
        };
        // A qualified head, `Ev.Payload`, `L.Ev.Payload` or
        // `Alpha.Lib.Ev.Payload`, must name the subject's union declaration;
        // the binder answers that for every spelling, through any alias the
        // qualifier spells.
        var variantName = ExpressionTypes.PatternUnionOwner(pattern, analysis) is null
            ? head is IdentifierExpr { Name: var bare } && !bare.Contains('.') ? bare : null
            : analysis.PatternQualifierNames(pattern, unionName, unionModule)
                ? head switch
                {
                    QualifiedIdentifierExpr q => q.Parts[^1],
                    IdentifierExpr id => id.Name.Split('.')[^1],
                    _ => null,
                }
                : null;
        var variant = union.FirstOrDefault(v => v.Name == variantName);
        if (variant is null || slots.Count > variant.PayloadFields.Count) return false;

        for (var i = 0; i < slots.Count; i++)
        {
            var (field, slot) = slots[i] switch
            {
                FieldAssignment { Path.Count: 1, Key: null } named => (named.Path[0], named.Value),
                FieldAssignment => (null, null),
                var positional => (variant.PayloadFields[i], positional),
            };
            if (field is null || slot is null) return false;
            if (slot is IdentifierExpr { Name: "_" }) continue;
            if (slot is not IdentifierExpr binder) return false;
            // A binding reads its field through the field's declared type, and
            // the proof asserts what that type implies, an alias's `check`
            // among it. Only a built-in number or Boolean implies nothing the
            // proof could refuse; any other field is matched with `_`.
            var declared = analysis.VariantNamedFieldTypeName(unionName, variant.Name, field);
            var sort = declared switch
            {
                "Integer" or "Decimal" or "Rational" => GuardSort.Number,
                "Boolean" => GuardSort.Boolean,
                _ => GuardSort.None,
            };
            if (sort == GuardSort.None) return false;
            bindings[binder.Name] = sort;
        }
        return true;
    }

    private static GuardSort SortOf(AstNode node, IReadOnlyDictionary<string, GuardSort> names, ModuleAnalysis analysis) => node switch
    {
        LiteralExpr { Kind: LiteralKind.Boolean } => GuardSort.Boolean,
        LiteralExpr { Kind: LiteralKind.Integer } => GuardSort.Number,
        LiteralExpr { Kind: LiteralKind.Decimal } literal => ExactDecimal(literal.RawValue) ? GuardSort.Number : GuardSort.None,
        IdentifierExpr id => names.TryGetValue(id.Name, out var sort) ? sort : GuardSort.None,
        UnaryExpr { Operator: "!" } not => SortOf(not.Operand, names, analysis) == GuardSort.Boolean ? GuardSort.Boolean : GuardSort.None,
        UnaryExpr { Operator: "-", Operand: LiteralExpr } neg => SortOf(neg.Operand, names, analysis),
        BinaryExpr { Operator: "&&" or "||" } b =>
            SortOf(b.Left, names, analysis) == GuardSort.Boolean && SortOf(b.Right, names, analysis) == GuardSort.Boolean
                ? GuardSort.Boolean : GuardSort.None,
        BinaryExpr { Operator: "+" or "-" or "*" } arithmetic
            when ExpressionTypes.BuiltInBaseName(analysis.Typed.RecordedTypeOf(arithmetic), analysis) == "Rational"
                && SortOf(arithmetic.Left, names, analysis) == GuardSort.Number
                && SortOf(arithmetic.Right, names, analysis) == GuardSort.Number => GuardSort.Number,
        BinaryExpr { Operator: "==" or "!=" or "<" or "<=" or ">" or ">=" } b =>
            SortOf(b.Left, names, analysis) == GuardSort.Number && SortOf(b.Right, names, analysis) == GuardSort.Number
                ? GuardSort.Boolean : GuardSort.None,
        _ => GuardSort.None,
    };

    /// <summary>
    /// The arms actually emitted, dropping statically-unreachable ones: an arm
    /// past the point the match CLOSES (<see cref="ClosingArmIndex"/>), or an
    /// arm whose variant an earlier <b>unguarded total</b> arm of the same
    /// variant already matches in full. These are exactly the arms flagged dead
    /// by TRULIC2049 (past the closer) and TRULIC2086 (variant-duplicate).
    /// Original arm indices are preserved so branch-outcome ids stay stable.
    /// Literal collisions are never dropped here — they are refused up front
    /// (TRULIC2087, fail-closed). That stays true across the Boolean closer:
    /// TRULIC2087 admits numeric and String literals. Boolean is not a
    /// collidable literal kind, so a Boolean subject's arms are outside its
    /// domain by construction, and
    /// <see cref="ReachablePrefix"/> does not read the emission closer at
    /// all — its boundary is the unguarded wildcard.
    /// </summary>
    public static IReadOnlyList<(MatchArm Arm, int Index)> LiveArms(MatchExpr match) =>
        LiveArmRows.GetValue(match, static current =>
            LiveArmsUnder(current, current.SubjectIsBoolean, analysis: null, typed: null));

    public static IReadOnlyList<(MatchArm Arm, int Index)> LiveArms(
        MatchExpr match, ModuleAnalysis analysis) =>
        !ReadsAScalarMeaning(match, analysis.Typed)
            ? LiveArms(match)
            : TypedLiveArmRows.GetValue(match, static _ => new())
                .GetValue(analysis, _ => LiveArmsUnder(
                    match, match.SubjectIsBoolean, analysis, typed: null));

    internal static IReadOnlyList<(MatchArm Arm, int Index)> LiveArmsDuringTyping(
        MatchExpr match, bool subjectIsBoolean, Binding.TypedModule typed)
    {
        var effective = subjectIsBoolean || match.SubjectIsBoolean;
        return !ReadsAScalarMeaning(match, typed)
            ? LiveArms(match, effective, analysis: null)
            : LiveArmsUnder(match, effective, analysis: null, typed);
    }

    /// <summary>Whether an arm pattern of <paramref name="match"/> holds a
    /// scalar pattern the typing pass recorded. That meaning is the only fact
    /// the typed coverage reads, so without one the typed answer is the
    /// untyped one, which is computed once per match.</summary>
    private static bool ReadsAScalarMeaning(MatchExpr match, Binding.TypedModule typed)
    {
        static bool Holds(AstNode node, Binding.TypedModule typed) =>
            typed.ScalarPatternOf(node) is not null || AstWalk.Children(node).Any(child => Holds(child, typed));
        return match.Arms.Any(arm => Holds(arm.Pattern, typed));
    }

    /// <summary>
    /// The same arm set for a caller that has POSITIVELY typed the subject
    /// itself. The rewriter's annotation and the caller's resolution are two
    /// determinations of one fact, unioned here: neither ever asserts "not
    /// Boolean", so the union is sound whenever either answers. Without it the
    /// two entry points disagree about which arms exist for
    /// <c>match b { true  false  "a" }</c>.
    /// </summary>
    public static IReadOnlyList<(MatchArm Arm, int Index)> LiveArms(
        MatchExpr match, bool subjectIsBoolean, ModuleAnalysis? analysis)
    {
        if (match is null) throw new System.ArgumentNullException(nameof(match));
        var effective = subjectIsBoolean || match.SubjectIsBoolean;
        return effective == match.SubjectIsBoolean
            ? analysis is null ? LiveArms(match) : LiveArms(match, analysis)
            : LiveArmsUnder(match, effective, analysis, typed: null);
    }

    /// <summary>The arm set under <paramref name="subjectIsBoolean"/> taken
    /// literally, with no union against the tree's annotation.</summary>
    private static System.Collections.ObjectModel.ReadOnlyCollection<(MatchArm Arm, int Index)> LiveArmsUnder(
        MatchExpr match,
        bool subjectIsBoolean,
        ModuleAnalysis? analysis,
        Binding.TypedModule? typed)
    {
        Work.Value?.Computed(match.Arms.Count);
        var live = new List<(MatchArm Arm, int Index)>();
        var closingIndex = subjectIsBoolean == match.SubjectIsBoolean
            ? typed is null ? ClosingArmIndexFor(match, analysis)
                : ComputeClosingArmIndex(match, subjectIsBoolean, analysis: null, typed)
            : ComputeClosingArmIndex(match, subjectIsBoolean, analysis, typed);
        var handling = RejectionSites.HandlingOf(match);
        var valueClosingIndex = ValueClosingArmIndex(match);
        var redundantNumeric = RedundantNumericArmIndices(match);
        var coveredVariants = new HashSet<string>(System.StringComparer.Ordinal);
        for (int i = 0; i < match.Arms.Count; i++)
        {
            var arm = match.Arms[i];
            if (redundantNumeric.Contains(i))
                continue;
            if (closingIndex >= 0 && i > closingIndex)
                continue;

            // Over the handling form a value arm reads the success value and
            // names no kind; one after the arm that binds that value is dead.
            if (handling is not null && RejectionSites.IsValueArm(handling, arm.Pattern, analysis))
            {
                if (valueClosingIndex >= 0 && i > valueClosingIndex)
                    continue;
                live.Add((arm, i));
                continue;
            }

            // Over the handling form a kind is the member name, or the
            // owner's where two owners share it (#751).
            var variant = handling is null ? VariantName(arm.Pattern) : RejectionSites.KindKey(handling, arm.Pattern);
            if (variant is not null && coveredVariants.Contains(variant))
                continue;

            live.Add((arm, i));

            if (FullyCoveredVariant(arm) is not null && variant is not null)
                coveredVariants.Add(variant);
        }
        return live.AsReadOnly();
    }

    /// <summary>
    /// The index of the arm that CLOSES the match — after which no later arm can
    /// ever fire, whatever the values — or <c>-1</c> when nothing closes it.
    /// The single owner of the "everything after here is dead" boundary, shared
    /// by <see cref="LiveArms"/> (which drops those arms) and by
    /// <c>TransitionAnalyzer</c>'s TRULIC2049, which reports them — the emitter
    /// must never drop an arm the analyzer leaves unflagged.
    /// <para>
    /// The boundary is the first unguarded wildcard, top-level binding, total
    /// scalar member pattern, or a matrix cover over the declared domain.
    /// </para>
    /// <para>
    /// The Boolean closer requires the subject to be POSITIVELY typed
    /// (<see cref="MatchExpr.SubjectIsBoolean"/>). Two unguarded literal arms
    /// do not close a match whose subject is not Boolean, and reading the arms
    /// alone therefore reports an arm dead that a user can plainly see is
    /// reachable — TRULIC2049 saying so out loud, in the editor, on a program
    /// whose real error is elsewhere (#602). "It fails to compile anyway" does
    /// not make the claim true; the test is whether the answer is determined.
    /// </para>
    /// <para>
    /// Consumers agree because they are all handed the same typed AST, not
    /// because the question was made type-free; asking it of a tree that has
    /// not been rewritten counts arms codegen drops.
    /// </para>
    /// </summary>
    internal static StrongBox<int> ClosingArmIndexResult(MatchExpr match) =>
        ClosingIndices.GetValue(match, static current =>
            new StrongBox<int>(ComputeClosingArmIndex(
                current, current.SubjectIsBoolean, analysis: null, typed: null)));

    public static int ClosingArmIndex(MatchExpr match) => ClosingArmIndexResult(match).Value;

    public static int ClosingArmIndexFor(MatchExpr match, ModuleAnalysis? analysis) =>
        analysis is null || !ReadsAScalarMeaning(match, analysis.Typed)
        ? ClosingArmIndex(match)
        : TypedClosingIndices.GetValue(match, static _ => new())
            .GetValue(analysis, _ => new StrongBox<int>(
                ComputeClosingArmIndex(match, match.SubjectIsBoolean, analysis, typed: null))).Value;

    /// <summary>
    /// The index of the row that CLOSES a <c>table</c>, after which no later
    /// row can run, or <c>-1</c> when nothing closes it: the first row at
    /// which the rows so far cover every value of the columns' domains
    /// (<see cref="TableExpr.ColumnCoverageDomains"/>), judged by the matrix
    /// that judges a match's payloads. An all-wildcard row, a total scalar
    /// row, both Booleans or every union case close a table as they close a
    /// match. TRULIC2013 reports every row after it, the emitter drops them
    /// (<see cref="LiveRows"/>), and the decision-table proof reads the same
    /// boundary, so no consumer drops a row another leaves unflagged.
    /// <para>
    /// A row whose pattern count is not the column count is malformed and
    /// covers nothing. A table has no guard, so every row may close it.
    /// </para>
    /// </summary>
    public static int ClosingRowIndex(TableExpr table, ModuleAnalysis? analysis)
    {
        if (table is null) throw new System.ArgumentNullException(nameof(table));
        return analysis is null
            ? TableClosingIndices.GetValue(table, static current =>
                new StrongBox<int>(ComputeClosingRowIndex(current, analysis: null))).Value
            : TypedTableClosingIndices.GetValue(table, static _ => new())
                .GetValue(analysis, _ => new StrongBox<int>(ComputeClosingRowIndex(table, analysis))).Value;
    }

    /// <summary>The rows a table runs, in order, with their original indices:
    /// every row up to and including <see cref="ClosingRowIndex"/>.</summary>
    public static IReadOnlyList<(TableRow Row, int Index)> LiveRows(TableExpr table, ModuleAnalysis? analysis)
    {
        var closing = ClosingRowIndex(table, analysis);
        var live = new List<(TableRow Row, int Index)>();
        for (var i = 0; i < table.Rows.Count && (closing < 0 || i <= closing); i++)
            live.Add((table.Rows[i], i));
        return live.AsReadOnly();
    }

    /// <summary>Whether row <paramref name="index"/> alone matches every
    /// value of every column: each of its patterns is a wildcard, a binder or
    /// a total scalar pattern over its column.</summary>
    public static bool RowMatchesEveryValue(TableExpr table, int index, ModuleAnalysis? analysis)
    {
        var domains = TableColumnDomains(table, analysis);
        var row = table.Rows[index];
        return row.Patterns.Count == domains.Count
            && row.Patterns.Select((pattern, i) => IsWildcardColumn(domains[i], pattern, analysis)).All(wildcard => wildcard);
    }

    /// <summary>The domain each column closes over, as a match subject's:
    /// a union or a product column is open at the top, so a cover of every
    /// case keeps the row after it, as a match keeps the wildcard after every
    /// case for the value the host passes as null.
    /// <para>
    /// The rewrite records the domain on its own tree. A reader of the source
    /// tree (the complexity ceiling, the docs, coverage) holds a table the
    /// rewrite never saw, so the domain comes from the type the given
    /// analysis gives the column there, through the same owner.
    /// </para></summary>
    private static List<CoverageDomain> TableColumnDomains(TableExpr table, ModuleAnalysis? analysis) =>
        table.InputVars
            .Select((input, i) => ColumnDomain(table.ColumnCoverageDomains is { } recorded
                ? recorded[i] as CoverageDomain
                : analysis?.Typed.TypeOf(input) is { } type
                    ? TransitionAnalyzer.CoverageDomainOf(type, analysis)
                    : null))
            .ToList();

    private static CoverageDomain ColumnDomain(CoverageDomain? domain) =>
        domain is { Kind: not CoverageKind.Union } closable ? closable : CoverageDomain.Open;

    /// <summary>
    /// The live rows while the typing pass builds its table, over the column
    /// types the pass has just given and the scalar meanings it has recorded
    /// so far, so the pass can type a row the emitter drops as dead
    /// (§3.15.12), as it types a dead match arm
    /// (<see cref="LiveArmsDuringTyping"/>). It may keep a row live that
    /// <see cref="LiveRows"/> drops, where the pass has not yet recorded what
    /// closes the table, and never drops a row <see cref="LiveRows"/> keeps.
    /// </summary>
    internal static IReadOnlyList<(TableRow Row, int Index)> LiveRowsDuringTyping(
        TableExpr table, IReadOnlyList<BoundType?> columns, ModuleAnalysis analysis, Binding.TypedModule typed)
    {
        var domains = table.InputVars
            .Select((_, i) => ColumnDomain(i < columns.Count && columns[i] is { } type
                ? TransitionAnalyzer.CoverageDomainOf(type, analysis)
                : null))
            .ToList();
        var closing = ClosingRowIndexOver(table, domains, analysis: null, typed);
        var live = new List<(TableRow Row, int Index)>();
        for (var i = 0; i < table.Rows.Count && (closing < 0 || i <= closing); i++)
            live.Add((table.Rows[i], i));
        return live;
    }

    private static int ComputeClosingRowIndex(TableExpr table, ModuleAnalysis? analysis) =>
        ClosingRowIndexOver(table, TableColumnDomains(table, analysis), analysis, typed: null);

    private static int ClosingRowIndexOver(
        TableExpr table, List<CoverageDomain> domains, ModuleAnalysis? analysis, Binding.TypedModule? typed)
    {
        Work.Value?.Computed(table.Rows.Count);
        var rows = new List<(IReadOnlyList<AstNode?> Patterns, int Index)>();
        for (var i = 0; i < table.Rows.Count; i++)
            if (table.Rows[i].Patterns.Count == domains.Count)
                rows.Add(([.. table.Rows[i].Patterns], i));
        bool CoversPrefix(int count) =>
            CoversColumns(domains, rows.Take(count).Select(row => row.Patterns).ToList(), analysis, typed);
        if (rows.Count == 0 || !CoversPrefix(rows.Count))
            return -1;
        var low = 1;
        var high = rows.Count;
        while (low < high)
        {
            var middle = low + (high - low) / 2;
            if (CoversPrefix(middle))
                high = middle;
            else
                low = middle + 1;
        }
        return rows[low - 1].Index;
    }

    public static ReadOnlyIndexSet RedundantNumericArmIndices(MatchExpr match) =>
        RedundantNumericIndices.GetValue(match, static current =>
        {
            Work.Value?.Computed(current.Arms.Count);
            if (ParsedNumericArmsOf(current) is not { } parsed)
                return new ReadOnlyIndexSet([]);
            var ranges = new List<NumericCell>();
            var redundant = new HashSet<int>();
            var exactLiterals = new HashSet<decimal>();
            for (var i = 0; i < current.Arms.Count; i++)
            {
                var arm = current.Arms[i];
                if (parsed.Ranges[i] is not { } range)
                    continue;
                var exactLiteral = NumericLiteralConstant(arm.Pattern);
                if (exactLiteral is { } duplicate && exactLiterals.Contains(duplicate))
                    continue;
                var containing = FindContainingNumericRange(ranges, range);
                if (containing >= 0 && !IsExactNumericDuplicate(ranges[containing], range))
                    redundant.Add(i);
                else if (arm.Guard is null)
                {
                    if (exactLiteral is { } literal)
                        exactLiterals.Add(literal);
                    AddNumericRange(ranges, range, parsed.Kind);
                }
            }
            return new ReadOnlyIndexSet(redundant);
        });

    public sealed class ReadOnlyIndexSet : IReadOnlyCollection<int>
    {
        private readonly HashSet<int> _values;

        public ReadOnlyIndexSet(HashSet<int> values) => _values = values;
        public int Count => _values.Count;
        public bool Contains(int value) => _values.Contains(value);
        public IEnumerator<int> GetEnumerator() => _values.GetEnumerator();
        System.Collections.IEnumerator System.Collections.IEnumerable.GetEnumerator() => GetEnumerator();
    }

    private static decimal? NumericLiteralConstant(AstNode pattern) =>
        UnwrapPattern(pattern) is LiteralExpr
            ? NumericConstant(pattern)
            : null;

    private static ParsedNumericArms? ParsedNumericArmsOf(MatchExpr match)
    {
        if (match.CoverageDomain is not CoverageDomain
            { Kind: CoverageKind.Integer or CoverageKind.Decimal or CoverageKind.Rational })
            return null;
        return ParsedNumericRows.GetValue(match, static current =>
        {
            Work.Value?.Computed(current.Arms.Count);
            var kind = ((CoverageDomain)current.CoverageDomain!).Kind;
            return new ParsedNumericArms(kind, current.Arms
                .Select(arm => NumericRangeOf(kind, arm.Pattern)).ToArray());
        });
    }

    /// <summary>
    /// Over the handling form (<see cref="MatchExpr.Handling"/>), the index of
    /// the first unguarded arm that closes the success value, after which no
    /// value arm can fire: an arm that binds it, or, over a Boolean success
    /// value, the second of an unguarded <c>true</c> and <c>false</c> pair.
    /// <c>-1</c> for any other match or when no arm closes it. Kind arms after
    /// it stay reachable.
    /// </summary>
    public static int ValueClosingArmIndex(MatchExpr match) =>
        ValueClosingIndices.GetValue(match, static current =>
            new StrongBox<int>(ComputeValueClosingArmIndex(current))).Value;

    private static int ComputeValueClosingArmIndex(MatchExpr match)
    {
        Work.Value?.Computed(match.Arms.Count);
        var handling = RejectionSites.HandlingOf(match);
        if (handling is null) return -1;
        var booleanSuccess = SuccessIsBoolean(match, handling);
        var sawTrue = false;
        var sawFalse = false;
        for (var i = 0; i < match.Arms.Count; i++)
        {
            if (match.Arms[i].Guard is not null) continue;
            var pattern = match.Arms[i].Pattern;
            if (RejectionSites.ValueBinding(handling, pattern) is not null)
                return i;
            if (booleanSuccess && pattern is LiteralExpr { Kind: LiteralKind.Boolean } literal)
            {
                sawTrue |= string.Equals(literal.RawValue, "true", System.StringComparison.Ordinal);
                sawFalse |= string.Equals(literal.RawValue, "false", System.StringComparison.Ordinal);
                if (sawTrue && sawFalse)
                    return i;
            }
        }
        return -1;
    }

    /// <summary>Whether a handling form's success value is a Boolean: the
    /// rewrite's Boolean typing of the subject, or a success type written
    /// <c>Boolean</c>. A literal arm tests the success value, so this is the
    /// typing a <c>true</c>/<c>false</c> pair closes it under.</summary>
    private static bool SuccessIsBoolean(MatchExpr match, RejectionHandling handling) =>
        match.SubjectIsBoolean
        || (handling.SuccessAliasHops == 0
            && string.Equals(handling.Success.Name, "Boolean", System.StringComparison.Ordinal));

    /// <remarks>
    /// The Boolean pair is recognised here rather than through
    /// <see cref="ClosureEvidence"/>, and the two are not interchangeable: this
    /// asks WHERE a prefix completes and returns an index, while the evidence
    /// asks WHETHER a set closes a domain and returns a Boolean. A closure form
    /// added to the evidence therefore does not move this boundary, which is
    /// the conservative direction — a wider emission closer drops arms the
    /// analyzer has not flagged.
    /// </remarks>
    private static int ComputeClosingArmIndex(
        MatchExpr match, bool subjectIsBoolean, ModuleAnalysis? analysis, Binding.TypedModule? typed)
    {
        // Over the handling form a `true`/`false` pair closes the success
        // value only (ValueClosingArmIndex); the kinds stay open, so only `_`
        // closes the whole match.
        Work.Value?.Computed(match.Arms.Count);
        var handled = RejectionSites.HandlingOf(match) is not null;
        if (handled)
            subjectIsBoolean = false;
        var patterns = new List<(AstNode Pattern, int Index)>();
        var parsedNumeric = !handled ? ParsedNumericArmsOf(match) : null;
        var numericKind = parsedNumeric?.Kind;
        var numericCover = numericKind is null ? null : new List<NumericCell>();
        var immediateCloser = -1;
        for (var i = 0; i < match.Arms.Count; i++)
        {
            var arm = match.Arms[i];
            // A guard is an arbitrary runtime predicate: a guarded arm may fail
            // to fire, so it never closes anything.
            if (arm.Guard is not null)
                continue;

            if (ExpressionTypes.IsWildcard(arm.Pattern) || !handled && ExpressionTypes.TopBinder(arm.Pattern) is not null)
            {
                immediateCloser = i;
                break;
            }

            // A field pattern over a built-in scalar whose every field binds
            // matches every value of it (#1249).
            if (!handled && IsTotalScalarMemberPattern(
                    arm.Pattern, match.CoverageDomain as CoverageDomain, analysis, typed))
            {
                immediateCloser = i;
                break;
            }

            patterns.Add((arm.Pattern, i));
            if (numericCover is not null && parsedNumeric is not null
                && parsedNumeric.Ranges[i] is { } range)
            {
                AddNumericRange(numericCover, range, parsedNumeric.Kind);
                if (CoversNumericDomain(numericCover, parsedNumeric.Kind))
                    return i;
            }
        }

        var domain = !handled && match.CoverageDomain is CoverageDomain
            { Kind: CoverageKind.Boolean or CoverageKind.Integer or CoverageKind.Decimal or CoverageKind.Rational or CoverageKind.Option } recorded
                ? recorded
                : !handled && subjectIsBoolean ? CoverageDomain.Boolean : null;
        if (numericKind is not null)
            return immediateCloser;
        if (domain is null || patterns.Count == 0
            || !Covers(domain, patterns.Select(item => item.Pattern).ToList(), analysis, typed))
            return immediateCloser;

        var low = 0;
        var high = patterns.Count - 1;
        while (low < high)
        {
            var middle = low + (high - low) / 2;
            if (Covers(domain, patterns.Take(middle + 1).Select(item => item.Pattern).ToList(), analysis, typed))
                high = middle;
            else
                low = middle + 1;
        }
        return patterns[low].Index;
    }

    /// <summary>
    /// The reachable prefix of a match: every arm up to and <b>including</b> an
    /// unguarded wildcard or top-level binding. Later arms are statically dead — already
    /// reported by TRULIC2049 and dropped by <see cref="LiveArms"/> — so
    /// redundancy (TRULIC2086) and literal-collision (TRULIC2087) diagnostics
    /// scan only this prefix and never double-diagnose an already-unreachable
    /// arm, nor escalate a warning-only dead arm into a fail-closed error.
    /// Indices are the arms' positions in the full match.
    /// </summary>
    public static IEnumerable<(MatchArm Arm, int Index)> ReachablePrefix(
        MatchExpr match, ModuleAnalysis? analysis)
    {
        for (int i = 0; i < match.Arms.Count; i++)
        {
            yield return (match.Arms[i], i);
            if (match.Arms[i].Guard is null
                && (ExpressionTypes.IsWildcard(match.Arms[i].Pattern)
                    || RejectionSites.HandlingOf(match) is null
                       && (ExpressionTypes.TopBinder(match.Arms[i].Pattern) is not null
                           || match.SubjectIsScalar
                              && IsTotalScalarMemberPattern(
                                  match.Arms[i].Pattern,
                                  match.CoverageDomain as CoverageDomain,
                                  analysis))))
                yield break;
        }
    }

    /// <summary>
    /// The union variant a match-arm pattern concerns (whether it matches the
    /// whole variant or only a subset), or null for wildcard, comparison, and
    /// literal patterns. Handles the rewritten AST the emitter sees (UfcsRewriter
    /// qualifies variant patterns to <c>Union.Variants.Variant</c>), so the last
    /// dotted segment is the variant name.
    /// </summary>
    public static string? VariantName(AstNode pattern) => pattern switch
    {
        // A lowercase name binds and names no variant (#1241, D16).
        IdentifierExpr id when id.Name != "_" && !ExpressionTypes.IsValueName(id.Name) => id.Name,
        BindingPattern binding => VariantName(binding.Case),
        // A type case written with type arguments, `List<Integer> xs`
        // (#1241, D8b): the case its spelling names.
        TypeCasePattern typeCase => UnionCases.NameOf(typeCase.Type),
        QualifiedIdentifierExpr q when q.Parts.Count >= 1 => q.Parts[^1],
        CallExpr call => VariantName(call.Target),
        // A record pattern on a type case written with its type arguments,
        // `Pair<Integer> { V: 4 }` or `Hold.Pair<Integer> { V: 4 }`, names the
        // case as `Pair<Integer> p` does. The arguments are the last
        // segment's: a generic union's own variant is a path, not a record
        // head.
        ConstructExpr { Type: { TypeArgs.Count: > 0 } written } => UnionCases.NameOf(written),
        ConstructExpr ctor => ctor.Type.Name.Split('.')[^1],
        _ => null
    };

    /// <summary>
    /// Whether a pattern matches <b>every</b> value of its variant — a bare
    /// variant (<c>Active</c>, <c>Status.Active</c>) or a destructuring whose
    /// every present field binds a plain name / discard (<c>Rect(w, h)</c>,
    /// <c>Rect { Width: w, Height: _ }</c>). A field carrying a literal or
    /// relational sub-pattern makes the match partial, so it does not subsume.
    /// Only a total pattern on an <b>unguarded</b> arm covers the variant; the
    /// guard/unguarded distinction is the caller's to apply.
    /// </summary>
    public static bool IsTotalVariantPattern(AstNode pattern) => pattern switch
    {
        IdentifierExpr id => id.Name != "_" && !ExpressionTypes.IsValueName(id.Name),
        BindingPattern binding => IsTotalVariantPattern(binding.Case),
        TypeCasePattern => true,
        QualifiedIdentifierExpr => true,
        CallExpr call => call.Arguments.All(IsBindingSubPattern) && IsTotalVariantPattern(call.Target),
        ConstructExpr ctor => ctor.Assignments.All(a => a is FieldAssignment fa && IsBindingSubPattern(fa.Value)),
        _ => false
    };

    /// <summary>A field/argument sub-pattern that binds rather than constrains: a
    /// plain identifier or the <c>_</c> discard.</summary>
    private static bool IsBindingSubPattern(AstNode node) =>
        node is IdentifierExpr id && (id.Name == "_" || ExpressionTypes.IsValueName(id.Name));

    /// <summary>
    /// Why one arm does not cover the variant it names. The owner answers this
    /// beside <see cref="FullyCoveredVariant"/>, so a consumer that must explain
    /// the gap — TRULIC2077's <c>help:</c> line — reads the reason rather than
    /// re-deriving this composition inverted.
    /// </summary>
    internal enum CoverageGap
    {
        /// <summary>The arm covers every value of its variant.</summary>
        None,

        /// <summary>The pattern names no variant: a wildcard, a literal, a comparison.</summary>
        NamesNoVariant,

        /// <summary>A guard is an arbitrary runtime predicate, so the arm may not fire.</summary>
        Guarded,

        /// <summary>A field carries a sub-pattern that constrains rather than binds.</summary>
        ConstrainedField,
    }

    /// <summary>
    /// The variant this arm names, and whether it covers it. One answer, so no
    /// consumer asks half the question.
    /// </summary>
    public static (string? Variant, CoverageGap Gap) ArmCoverage(MatchArm arm)
    {
        if (arm is null) throw new System.ArgumentNullException(nameof(arm));
        var variant = VariantName(arm.Pattern);
        if (variant is null) return (null, CoverageGap.NamesNoVariant);
        if (arm.Guard is not null) return (variant, CoverageGap.Guarded);
        return IsTotalVariantPattern(arm.Pattern)
            ? (variant, CoverageGap.None)
            : (variant, CoverageGap.ConstrainedField);
    }

    /// <summary>
    /// The variant this arm covers IN FULL, or null. An arm covers a variant
    /// when it has no guard and its pattern is total for that variant, so this
    /// is <see cref="VariantName"/> and <see cref="IsTotalVariantPattern"/>
    /// asked together.
    /// <para>
    /// It answers a DIFFERENT question from <see cref="VariantName"/> alone,
    /// and the difference is the whole point. "Which variant does this arm
    /// concern" resolves the subject's union and must read a partial pattern
    /// too; "which variant does this arm cover" decides exhaustiveness and must
    /// not. A consumer that asks the first question for the second answer
    /// credits <c>Rect { Width: 1, Height: 1 }</c> with every <c>Rect</c>, so
    /// analysis passes and the emitted <c>switch</c> throws
    /// <c>InvalidOperationException("Non-exhaustive match")</c> on the rest of
    /// the variant.
    /// </para>
    /// <para>
    /// ONE arm is the whole question here. A SET of arms can close a variant no
    /// single one of them covers, and <see cref="CoveredVariants"/> decides
    /// that; a consumer holding the subject's payload types asks there.
    /// </para>
    /// </summary>
    public static string? FullyCoveredVariant(MatchArm arm)
    {
        var (variant, gap) = ArmCoverage(arm);
        return gap == CoverageGap.None ? variant : null;
    }

    // -----------------------------------------------------------------------
    // Field-level closure (#696)
    // -----------------------------------------------------------------------

    /// <summary>
    /// The closure form one payload field's declared type admits, as far as the
    /// CALLER positively determined it. The caller owns type resolution; this
    /// carries only what a closure form needs.
    /// <para>
    /// Each kind names the declared domain that supplies its constructors.
    /// <c>MatchCoverageAgreementGridTests.EveryClosureFormThisTypeNames_HasAPredicateAndCells</c>
    /// crosses the three sets, so a domain added here without a predicate or a
    /// grid cell fails rather than reading as covered.
    /// </para>
    /// </summary>
    internal enum CoverageKind
    {
        Open,
        Boolean,
        Integer,
        Decimal,
        Rational,
        Option,
        Union,
    }

    internal sealed record CoverageField(string Name, CoverageDomain Domain);

    internal sealed record CoverageCase(string Name, IReadOnlyList<CoverageField> Fields);

    internal sealed class CoverageDomain
    {
        private readonly System.Lazy<CoverageDomain?>? _payload;
        private readonly System.Lazy<IReadOnlyList<CoverageCase>>? _cases;

        public CoverageDomain(
            CoverageKind Kind,
            string? Scalar = null,
            CoverageDomain? Payload = null,
            System.Func<CoverageDomain?>? PayloadFactory = null,
            System.Func<IReadOnlyList<CoverageCase>>? CasesFactory = null,
            bool IsProduct = false)
        {
            this.Kind = Kind;
            this.Scalar = Scalar;
            this.IsProduct = IsProduct;
            _payload = PayloadFactory is not null
                ? new System.Lazy<CoverageDomain?>(PayloadFactory)
                : Payload is not null
                    ? new System.Lazy<CoverageDomain?>(() => Payload)
                    : null;
            _cases = CasesFactory is not null
                ? new System.Lazy<IReadOnlyList<CoverageCase>>(CasesFactory)
                : null;
        }

        public CoverageKind Kind { get; }
        public string? Scalar { get; }
        public bool IsProduct { get; }
        public CoverageDomain? Payload => _payload?.Value;
        public IReadOnlyList<CoverageCase>? Cases => _cases?.Value;

        public static CoverageDomain Open { get; } = new(CoverageKind.Open);
        public static CoverageDomain Boolean { get; } = new(CoverageKind.Boolean, "Boolean");
        public static CoverageDomain Integer { get; } = new(CoverageKind.Integer, "Integer");
        public static CoverageDomain Decimal { get; } = new(CoverageKind.Decimal, "Decimal");
        public static CoverageDomain Rational { get; } = new(CoverageKind.Rational, "Rational");
        public static CoverageDomain OpenScalar(string scalar) => new(CoverageKind.Open, scalar);
    }

    /// <summary>
    /// What a set of unguarded patterns says about a domain, and the ONE place
    /// closure is decided from it. Both positions ask here: the SUBJECT's own
    /// patterns in <see cref="ClosedByUnguardedArms"/>, and each payload field's
    /// sub-patterns in <see cref="CoversProduct"/>. A closure form added to
    /// <see cref="Add"/> therefore reaches both, which makes "the field position
    /// credits what the subject position credits" a fact rather than a claim.
    /// </summary>
    /// <remarks>
    /// A struct, because <see cref="ClosedByUnguardedArms"/> asks this for every
    /// match in a compilation and stays allocation-free on the path where the
    /// wildcard decides.
    /// </remarks>
    private struct ClosureEvidence
    {
        private bool _true;
        private bool _false;
        private bool _totalSome;
        private bool _none;

        /// <summary>An unguarded <c>Some</c> pattern holds an Option pattern,
        /// so the layers may close the subject together.</summary>
        public bool HasNestedOption { readonly get; private set; }

        /// <summary>Records what one unguarded pattern contributes.</summary>
        public void Add(AstNode pattern)
        {
            switch (pattern)
            {
                // Only a payload that matches EVERY payload covers `Some`. A
                // literal payload (`Some(0)`) leaves the rest of the domain
                // open, so the fallback stays load-bearing.
                case SomeExpr { Value: IdentifierExpr payload } when IsBindingSubPattern(payload):
                    _totalSome = true;
                    break;
                case BindingPattern binding:
                    Add(binding.Case);
                    break;
                case SomeExpr { Value: SomeExpr or NoneExpr or ConstructExpr { OptionAliasWrap: true } }:
                    HasNestedOption = true;
                    break;
                case NoneExpr:
                    _none = true;
                    break;
                case LiteralExpr { Kind: LiteralKind.Boolean } lit
                    when string.Equals(lit.RawValue, "true", System.StringComparison.Ordinal):
                    _true = true;
                    break;
                case LiteralExpr { Kind: LiteralKind.Boolean } lit
                    when string.Equals(lit.RawValue, "false", System.StringComparison.Ordinal):
                    _false = true;
                    break;
            }
        }

        /// <summary>Both values of a <c>Boolean</c> domain are written.</summary>
        public readonly bool ClosesBoolean => _true && _false;

        /// <summary>Both cases of an <c>Option</c> domain are written.</summary>
        public readonly bool ClosesOption => _totalSome && _none;

    }

    /// <summary>The payload fields of one variant, in declared order, each with
    /// its closure form. Null when the caller could not type that variant.</summary>
    internal delegate IReadOnlyList<CoverageField>? PayloadResolver(string variant);

    /// <summary>
    /// The variants the arm set covers: one unguarded total arm, or a matrix of
    /// unguarded payload patterns that covers the fields' declared domains.
    /// </summary>
    /// <remarks>
    /// Reference §4.7.6 states the derived rule. The agreement grid crosses
    /// every domain form with direct and alias routes and a missing-value twin.
    /// </remarks>
    public static HashSet<string> CoveredVariants(
        MatchExpr match, PayloadResolver? payloadOf = null, ModuleAnalysis? analysis = null)
    {
        if (match is null) throw new System.ArgumentNullException(nameof(match));

        var covered = new HashSet<string>(System.StringComparer.Ordinal);
        Dictionary<string, List<MatchArm>>? constrained = null;

        foreach (var arm in match.Arms)
        {
            var (variant, gap) = ArmCoverage(arm);
            if (variant is null) continue;
            if (gap == CoverageGap.None) { covered.Add(variant); continue; }
            if (gap != CoverageGap.ConstrainedField || payloadOf is null) continue;

            constrained ??= new Dictionary<string, List<MatchArm>>(System.StringComparer.Ordinal);
            if (!constrained.TryGetValue(variant, out var arms))
                constrained[variant] = arms = new List<MatchArm>();
            arms.Add(arm);
        }

        if (constrained is null) return covered;

        foreach (var entry in constrained)
        {
            if (covered.Contains(entry.Key)) continue;
            if (payloadOf!(entry.Key) is not { Count: > 0 } fields) continue;
            if (CoversProduct(fields, entry.Value.Select(a => a.Pattern).ToList(), analysis))
                covered.Add(entry.Key);
        }

        return covered;
    }

    /// <summary>The sub-pattern this pattern writes at one declared field, in
    /// either destructuring form, or null when it writes none.</summary>
    private static AstNode? SubPatternAt(
        AstNode pattern, IReadOnlyList<CoverageField> fields, int index)
    {
        switch (ExpressionTypes.CaseOf(pattern))
        {
            case CallExpr call:
                return index < call.Arguments.Count ? call.Arguments[index] : null;
            case ConstructExpr ctor:
                foreach (var assignment in ctor.Assignments)
                {
                    if (assignment is FieldAssignment { Path.Count: 1 } fa
                        && string.Equals(fa.Path[0], fields[index].Name, System.StringComparison.Ordinal))
                        return fa.Value;
                }
                return null;
            default:
                return null;
        }
    }

    private static bool CoversProduct(
        IReadOnlyList<CoverageField> fields, IReadOnlyList<AstNode> patterns, ModuleAnalysis? analysis,
        Binding.TypedModule? typed = null)
    {
        var rows = patterns
            .Select(pattern => (IReadOnlyList<AstNode?>)fields.Select((_, i) => SubPatternAt(pattern, fields, i)).ToList())
            .ToList();
        return CoversColumns(fields.Select(f => f.Domain).ToList(), rows, analysis, typed);
    }

    private static bool CoversColumns(
        List<CoverageDomain> domains,
        List<IReadOnlyList<AstNode?>> rows,
        ModuleAnalysis? analysis,
        Binding.TypedModule? typed = null)
    {
        Work.Value?.Visited(rows.Count);
        if (domains.Count == 0) return rows.Count > 0;
        if (rows.Count == 0) return false;
        if (rows.Any(row => row.Select((pattern, index) =>
                IsWildcardColumn(domains[index], pattern, analysis, typed)).All(isWildcard => isWildcard))) return true;

        var tails = domains.Skip(1).ToList();
        var domain = domains[0];
        if (rows.All(row => IsWildcardColumn(domain, row[0], analysis, typed)))
            return CoversColumns(tails, rows.Select(Tail).ToList(), analysis, typed);

        if (domain.Kind is CoverageKind.Integer or CoverageKind.Decimal or CoverageKind.Rational)
            return CoversNumericColumn(domain, tails, rows, analysis, typed);

        var constructors = ConstructorsOf(domain);
        if (constructors is null)
            return CoversColumns(tails, DefaultMatrix(domain, rows, analysis, typed), analysis, typed);

        var named = constructors.Where(constructor =>
            rows.Any(row => NamesConstructor(domain, row[0], constructor.Name, analysis, typed))).ToList();
        if (named.Count != constructors.Count)
            return CoversColumns(tails, DefaultMatrix(domain, rows, analysis, typed), analysis, typed);

        foreach (var constructor in constructors)
        {
            var specialized = Specialize(domain, constructor, rows, analysis, typed);
            var specializedDomains = constructor.Fields.Select(field => field.Domain).Concat(tails).ToList();
            if (!CoversColumns(specializedDomains, specialized, analysis, typed)) return false;
        }
        return true;
    }

    private static bool Covers(
        CoverageDomain domain, IReadOnlyList<AstNode> patterns, ModuleAnalysis? analysis,
        Binding.TypedModule? typed = null) =>
        CoversColumns(
            [domain],
            patterns.Select(pattern => (IReadOnlyList<AstNode?>)new AstNode?[] { pattern }).ToList(),
            analysis,
            typed);

    private sealed record CoverageConstructor(string Name, IReadOnlyList<CoverageField> Fields);

    private static List<CoverageConstructor>? ConstructorsOf(CoverageDomain domain) => domain.Kind switch
    {
        CoverageKind.Boolean =>
            [new CoverageConstructor("true", []), new CoverageConstructor("false", [])],
        CoverageKind.Option =>
            [new CoverageConstructor("Some", [new CoverageField("Value", domain.Payload ?? CoverageDomain.Open)]),
             new CoverageConstructor("None", [])],
        CoverageKind.Union => (domain.Cases ?? [])
            .Select(@case => new CoverageConstructor(@case.Name, @case.Fields)).ToList(),
        _ => null,
    };

    private static bool IsWildcardColumn(
        CoverageDomain domain, AstNode? written, ModuleAnalysis? analysis,
        Binding.TypedModule? typed = null)
    {
        if (written is null) return true;
        var pattern = UnwrapPattern(written);
        return ExpressionTypes.IsWildcard(pattern)
            || IsBindingSubPattern(pattern)
            || (domain.Kind is CoverageKind.Open or CoverageKind.Boolean
                    or CoverageKind.Integer or CoverageKind.Decimal or CoverageKind.Rational
                && IsTotalScalarMemberPattern(pattern, domain, analysis, typed));
    }

    private static bool IsTotalScalarMemberPattern(
        AstNode pattern, CoverageDomain? domain, ModuleAnalysis? analysis,
        Binding.TypedModule? typed = null)
    {
        var @case = ExpressionTypes.CaseOf(pattern);
        var table = typed ?? analysis?.Typed;
        return table?.ScalarPatternOf(@case) is { Scalar.Type.Name: var recorded }
            && (domain?.Scalar is not { } scalar
                || string.Equals(recorded, scalar, System.StringComparison.Ordinal))
            && ScalarMemberPatterns.MatchesEveryValue(@case, table);
    }

    private static IReadOnlyList<AstNode?> Tail(IReadOnlyList<AstNode?> row) => row.Skip(1).ToList();

    private static List<IReadOnlyList<AstNode?>> DefaultMatrix(
        CoverageDomain domain,
        IReadOnlyList<IReadOnlyList<AstNode?>> rows,
        ModuleAnalysis? analysis,
        Binding.TypedModule? typed = null) =>
        rows.Where(row => IsWildcardColumn(domain, row[0], analysis, typed)).Select(Tail).ToList();

    private static bool NamesConstructor(
        CoverageDomain domain, AstNode? written, string constructor, ModuleAnalysis? analysis,
        Binding.TypedModule? typed = null)
    {
        if (written is null || IsWildcardColumn(domain, written, analysis, typed)) return false;
        var pattern = PeelOptionAlias(UnwrapPattern(written));
        return domain.Kind switch
        {
            CoverageKind.Boolean => pattern is LiteralExpr { Kind: LiteralKind.Boolean } literal
                && string.Equals(literal.RawValue, constructor, System.StringComparison.Ordinal),
            CoverageKind.Option => constructor == "Some" ? pattern is SomeExpr : pattern is NoneExpr,
            CoverageKind.Union => (domain.IsProduct && pattern is ConstructExpr)
                || string.Equals(VariantName(pattern), constructor, System.StringComparison.Ordinal),
            _ => false,
        };
    }

    private static AstNode PeelOptionAlias(AstNode pattern)
    {
        while (pattern is ConstructExpr { OptionAliasWrap: true, Assignments: [{ Path: ["Value"] } wrapped] })
            pattern = UnwrapPattern(wrapped.Value);
        return pattern;
    }

    private static List<IReadOnlyList<AstNode?>> Specialize(
        CoverageDomain domain,
        CoverageConstructor constructor,
        IReadOnlyList<IReadOnlyList<AstNode?>> rows,
        ModuleAnalysis? analysis,
        Binding.TypedModule? typed = null)
    {
        var specialized = new List<IReadOnlyList<AstNode?>>();
        foreach (var row in rows)
        {
            if (IsWildcardColumn(domain, row[0], analysis, typed))
            {
                specialized.Add(Enumerable.Repeat<AstNode?>(null, constructor.Fields.Count)
                    .Concat(row.Skip(1)).ToList());
                continue;
            }
            if (!NamesConstructor(domain, row[0], constructor.Name, analysis, typed)) continue;

            var pattern = PeelOptionAlias(UnwrapPattern(row[0]!));
            IEnumerable<AstNode?> fields = domain.Kind switch
            {
                CoverageKind.Option when pattern is SomeExpr some => [some.Value],
                CoverageKind.Union => constructor.Fields.Select((_, index) =>
                    SubPatternAt(pattern, constructor.Fields, index)),
                _ => [],
            };
            specialized.Add(fields.Concat(row.Skip(1)).ToList());
        }
        return specialized;
    }

    private readonly record struct NumericCell(
        decimal Lower, bool LowerInclusive, decimal Upper, bool UpperInclusive);

    private sealed record ParsedNumericArms(
        CoverageKind Kind, IReadOnlyList<NumericCell?> Ranges);

    private static NumericCell? NumericRangeOf(CoverageKind kind, AstNode written)
    {
        var pattern = UnwrapPattern(written);
        var (minimum, maximum) = NumericBounds(kind);
        if (pattern is LiteralExpr && NumericConstant(pattern) is { } literal)
            return literal >= minimum && literal <= maximum && InsideRationalBounds(kind, pattern, literal)
                ? new NumericCell(literal, true, literal, true)
                : null;
        if (ComparisonPatterns.AsLeadingOperatorPattern(pattern) is not { } comparison
            || NumericConstant(comparison.Operand) is not { } boundary
            || !InsideRationalBounds(kind, comparison.Operand, boundary))
            return null;
        return comparison.Operator switch
        {
            "<" when boundary > minimum => new NumericCell(minimum, true,
                System.Math.Min(boundary, maximum), boundary > maximum),
            "<=" when boundary >= minimum => new NumericCell(minimum, true,
                System.Math.Min(boundary, maximum), true),
            ">" when boundary < maximum => new NumericCell(
                System.Math.Max(boundary, minimum), boundary < minimum, maximum, true),
            ">=" when boundary <= maximum => new NumericCell(
                System.Math.Max(boundary, minimum), true, maximum, true),
            _ => null,
        };
    }

    private static void AddNumericRange(
        List<NumericCell> ranges, NumericCell added, CoverageKind kind)
    {
        var index = ranges.BinarySearch(added, NumericCellLowerComparer);
        if (index < 0) index = ~index;
        ranges.Insert(index, added);
        if (index > 0 && NumericRangesJoin(ranges[index - 1], ranges[index], kind))
        {
            ranges[index - 1] = MergeNumericRanges(ranges[index - 1], ranges[index]);
            ranges.RemoveAt(index);
            index--;
        }
        while (index + 1 < ranges.Count
            && NumericRangesJoin(ranges[index], ranges[index + 1], kind))
        {
            ranges[index] = MergeNumericRanges(ranges[index], ranges[index + 1]);
            ranges.RemoveAt(index + 1);
        }
    }

    private static int FindContainingNumericRange(
        IReadOnlyList<NumericCell> ranges, NumericCell range)
    {
        var low = 0;
        var high = ranges.Count - 1;
        while (low <= high)
        {
            var middle = low + (high - low) / 2;
            var candidate = ranges[middle];
            if (candidate.Lower > range.Lower)
            {
                high = middle - 1;
            }
            else if (candidate.Upper < range.Lower
                || candidate.Upper == range.Lower
                    && !candidate.UpperInclusive && range.LowerInclusive)
            {
                low = middle + 1;
            }
            else
            {
                return CoversCell(candidate, range) ? middle : -1;
            }
        }
        return -1;
    }

    private static bool IsExactNumericDuplicate(NumericCell existing, NumericCell range) =>
        existing.Lower == existing.Upper
        && range.Lower == range.Upper
        && existing.Lower == range.Lower;

    private static readonly IComparer<NumericCell> NumericCellLowerComparer =
        Comparer<NumericCell>.Create((left, right) => left.Lower.CompareTo(right.Lower));

    private static bool NumericRangesJoin(NumericCell left, NumericCell right, CoverageKind kind)
    {
        if (right.Lower < left.Upper) return true;
        if (right.Lower == left.Upper)
            return left.UpperInclusive || right.LowerInclusive;
        if (!left.UpperInclusive || !right.LowerInclusive)
            return false;
        // Rational is dense: a value lies between any two distinct points.
        return kind switch
        {
            CoverageKind.Integer => left.Upper < long.MaxValue && left.Upper + 1 >= right.Lower,
            CoverageKind.Rational => false,
            _ => NextDecimal(left.Upper) is { } next && next >= right.Lower,
        };
    }

    /// <summary>
    /// The ends of a numeric coverage column. Integer and Decimal end at their
    /// host range. Rational has no end, so the Decimal range stands in for its
    /// two infinities, and <see cref="InsideRationalBounds"/> keeps every
    /// written value strictly inside it: only the open side of a comparison
    /// reaches an end.
    /// </summary>
    private static (decimal Minimum, decimal Maximum) NumericBounds(CoverageKind kind) =>
        kind == CoverageKind.Integer
            ? (long.MinValue, long.MaxValue)
            : (decimal.MinValue, decimal.MaxValue);

    /// <summary>
    /// Whether a value written over a Rational column stands for itself: it
    /// lies strictly inside the stand-in ends, and the literal reads exactly as
    /// that decimal (a literal past 28 digits rounds, which would move the
    /// boundary). Always true over another column.
    /// </summary>
    private static bool InsideRationalBounds(CoverageKind kind, AstNode written, decimal value)
    {
        if (kind != CoverageKind.Rational) return true;
        if (value <= decimal.MinValue || value >= decimal.MaxValue) return false;
        var node = UnwrapPattern(written);
        var magnitude = value;
        while (node is UnaryExpr { Operator: "-", Operand: var operand })
        {
            node = UnwrapPattern(operand);
            magnitude = -magnitude;
        }
        return node is not LiteralExpr { Kind: LiteralKind.Decimal } literal
            || Trulic.Runtime.Rational.ParseExact(literal.RawValue.Replace("_", ""))
                == Trulic.Runtime.Rational.FromDecimal(magnitude);
    }

    private static NumericCell MergeNumericRanges(NumericCell left, NumericCell right)
    {
        var lowerInclusive = left.Lower == right.Lower
            ? left.LowerInclusive || right.LowerInclusive
            : left.LowerInclusive;
        if (left.Upper > right.Upper)
            return left with { LowerInclusive = lowerInclusive };
        if (left.Upper < right.Upper)
            return new NumericCell(left.Lower, lowerInclusive, right.Upper, right.UpperInclusive);
        return new NumericCell(
            left.Lower, lowerInclusive, left.Upper, left.UpperInclusive || right.UpperInclusive);
    }

    private static bool CoversNumericDomain(List<NumericCell> ranges, CoverageKind kind)
    {
        if (ranges.Count != 1) return false;
        var (minimum, maximum) = NumericBounds(kind);
        return ranges[0] is { LowerInclusive: true, UpperInclusive: true } range
            && range.Lower == minimum && range.Upper == maximum;
    }

    private static bool CoversNumericColumn(
        CoverageDomain domain,
        List<CoverageDomain> tails,
        IReadOnlyList<IReadOnlyList<AstNode?>> rows,
        ModuleAnalysis? analysis,
        Binding.TypedModule? typed = null)
    {
        var parsed = rows.Select(row => (
            Row: row,
            Wildcard: IsWildcardColumn(domain, row[0], analysis, typed),
            Range: row[0] is { } pattern ? NumericRangeOf(domain.Kind, pattern) : null)).ToList();
        var kind = domain.Kind;
        if (tails.Count == 0)
        {
            if (parsed.Any(item => item.Wildcard)) return true;
            var orderedRanges = parsed.Where(item => item.Range is not null)
                .Select(item => item.Range!.Value)
                .OrderBy(range => range.Lower)
                .ThenBy(range => range.LowerInclusive ? 0 : 1)
                .ToList();
            if (orderedRanges.Count == 0) return false;
            var merged = new List<NumericCell> { orderedRanges[0] };
            for (var i = 1; i < orderedRanges.Count; i++)
            {
                var last = merged[^1];
                if (NumericRangesJoin(last, orderedRanges[i], kind))
                    merged[^1] = MergeNumericRanges(last, orderedRanges[i]);
                else
                    merged.Add(orderedRanges[i]);
            }
            return CoversNumericDomain(merged, kind);
        }
        var (minimum, maximum) = NumericBounds(kind);
        var points = new SortedSet<decimal> { minimum, maximum };
        foreach (var item in parsed)
        {
            if (item.Range is not { } range) continue;
            points.Add(range.Lower);
            points.Add(range.Upper);
        }

        var ordered = points.ToList();
        var cells = new List<NumericCell>();
        for (var i = 0; i < ordered.Count; i++)
        {
            cells.Add(new NumericCell(ordered[i], true, ordered[i], true));
            if (i + 1 >= ordered.Count) continue;
            var left = ordered[i];
            var right = ordered[i + 1];
            if (kind == CoverageKind.Integer)
            {
                if (left + 1 <= right - 1)
                    cells.Add(new NumericCell(left + 1, true, right - 1, true));
            }
            else if (left < right && (kind == CoverageKind.Rational || NextDecimal(left) is { } next && next < right))
            {
                cells.Add(new NumericCell(left, false, right, false));
            }
        }

        foreach (var cell in cells)
        {
            var matching = parsed.Where(item => item.Wildcard
                    || item.Range is { } range && CoversCell(range, cell))
                .Select(item => Tail(item.Row)).ToList();
            if (!CoversColumns(tails, matching, analysis, typed)) return false;
        }
        return true;
    }

    private static bool CoversCell(NumericCell range, NumericCell cell) =>
        (range.Lower < cell.Lower
            || range.Lower == cell.Lower && (range.LowerInclusive || !cell.LowerInclusive))
        && (range.Upper > cell.Upper
            || range.Upper == cell.Upper && (range.UpperInclusive || !cell.UpperInclusive));

    private static decimal? NextDecimal(decimal value)
    {
        var bits = decimal.GetBits(value);
        var coefficient = new System.Numerics.BigInteger((uint)bits[0])
            | new System.Numerics.BigInteger((uint)bits[1]) << 32
            | new System.Numerics.BigInteger((uint)bits[2]) << 64;
        var sourceScale = (bits[3] >> 16) & 0x7F;
        var negative = (bits[3] & int.MinValue) != 0 && !coefficient.IsZero;
        var sourceDenominator = System.Numerics.BigInteger.Pow(10, sourceScale);
        var maximumCoefficient = (System.Numerics.BigInteger.One << 96) - 1;
        decimal? best = null;

        for (var scale = 0; scale <= 28; scale++)
        {
            var numerator = coefficient * System.Numerics.BigInteger.Pow(10, scale);
            System.Numerics.BigInteger candidateCoefficient;
            if (negative)
            {
                var ceiling = System.Numerics.BigInteger.DivRem(
                    numerator, sourceDenominator, out var remainder);
                if (!remainder.IsZero) ceiling++;
                candidateCoefficient = System.Numerics.BigInteger.Min(
                    ceiling - 1, maximumCoefficient);
            }
            else
            {
                candidateCoefficient = numerator / sourceDenominator + 1;
            }

            if (candidateCoefficient < 0 || candidateCoefficient > maximumCoefficient)
                continue;
            var candidate = DecimalFromCoefficient(candidateCoefficient, scale, negative);
            if (candidate > value && (best is null || candidate < best.Value))
                best = candidate;
        }
        return best;
    }

    private static decimal DecimalFromCoefficient(
        System.Numerics.BigInteger coefficient, int scale, bool negative)
    {
        var mask = new System.Numerics.BigInteger(uint.MaxValue);
        var low = (uint)(coefficient & mask);
        var middle = (uint)(coefficient >> 32 & mask);
        var high = (uint)(coefficient >> 64 & mask);
        return new decimal(
            unchecked((int)low),
            unchecked((int)middle),
            unchecked((int)high),
            negative && !coefficient.IsZero,
            (byte)scale);
    }

    private static decimal? NumericConstant(AstNode pattern)
    {
        pattern = UnwrapPattern(pattern);
        if (pattern is UnaryExpr { Operator: "-", Operand: var operand }
            && NumericConstant(operand) is { } unsigned)
            return CanonicalNumericZero(-unsigned);
        if (pattern is LiteralExpr { Kind: LiteralKind.Decimal } decimalLiteral
            && decimal.TryParse(decimalLiteral.RawValue.Replace("_", ""), NumberStyles.Number, CultureInfo.InvariantCulture, out var decimalValue))
            return CanonicalNumericZero(decimalValue);
        if (pattern is LiteralExpr { Kind: LiteralKind.Integer or LiteralKind.HexByte } integerLiteral
            && TransitionAnalyzer.IntegerLiteralValue(integerLiteral, negative: false, integerLiteral.RawValue) is { } integer
            && integer >= new System.Numerics.BigInteger(decimal.MinValue)
            && integer <= new System.Numerics.BigInteger(decimal.MaxValue))
            return (decimal)integer;
        return ComparisonPatterns.AsLeadingOperatorPattern(pattern) is { Operand: var comparisonOperand }
            ? NumericConstant(comparisonOperand)
            : null;
    }

    private static decimal CanonicalNumericZero(decimal value) => value == 0m ? 0m : value;

    private static AstNode UnwrapPattern(AstNode pattern) =>
        pattern is BindingPattern binding ? UnwrapPattern(binding.Case) : ExpressionTypes.CaseOf(pattern);

    // -----------------------------------------------------------------------
    // Totality (#587)
    // -----------------------------------------------------------------------

    /// <summary>
    /// Whether the match's <b>unguarded</b> arms alone cover every value of the
    /// subject — the only way a match can be total. A guard is an arbitrary
    /// runtime predicate, so a guarded arm may fail to fire and can never be
    /// counted towards the cover; when nothing else closes the match, every guard
    /// being false leaves no arm to run and emission reaches its fallback throw.
    /// <para>
    /// The decidable closers include an unguarded wildcard <c>_</c>; a field
    /// pattern over a built-in scalar whose every field binds
    /// (<see cref="ScalarMemberPatterns.MatchesEveryValue"/>); an unguarded
    /// <b>total</b> arm for every variant of the subject's union
    /// (<paramref name="subjectVariants"/>, null when the subject is not a
    /// union); both Boolean literals when the subject is Boolean
    /// (<paramref name="subjectIsBoolean"/>); a total <c>Some</c> beside a
    /// <c>None</c> over an Option subject (#729); and a variant whose payload
    /// payload matrix the arms close between them (<see cref="CoveredVariants"/>).
    /// </para>
    /// <para>
    /// PRECONDITION: the caller must have <b>positively typed</b> the subject.
    /// Both parameters describe a known domain, never a guess, and the answer is
    /// sound in both directions only under that precondition. A caller that
    /// cannot type the subject must SKIP the question rather than approximate it
    /// — see <c>TransitionAnalyzer.CheckGuardedArmTotality</c> for the proof that
    /// no approximation exists: two modules identical but for one type name can
    /// present identical arm names over an identical set of visible unions while
    /// one match is total and the other is not, so no predicate over inferred
    /// candidates can separate them.
    /// </para>
    /// <para>
    /// This is the single owner of "what closes a match": TransitionAnalyzer's
    /// TRULIC2097 asks it, and it credits a variant only through
    /// <see cref="CoveredVariants"/> so a partial destructuring
    /// (<c>Rect { Width: 1, Height: 1 }</c>) never counts as covering its variant
    /// unless the arms beside it close the field. TRULIC2077 asks the same, over
    /// the variants of the same union — <c>TransitionAnalyzer.MatchedUnion</c>
    /// answers WHICH union for both, so the two cannot disagree about one
    /// program in either half of the question.
    /// </para>
    /// <para>
    /// The rewrite stores the derived domain on the typed match tree, so
    /// <see cref="ReachablePrefix"/>, <see cref="LiveArms(MatchExpr)"/>, and the
    /// emitter consume this answer without resolving types again.
    /// </para>
    /// </summary>
    public static bool ClosedByUnguardedArms(
        MatchExpr match,
        IReadOnlyCollection<string>? subjectVariants,
        bool subjectIsBoolean,
        PayloadResolver? payloadOf = null,
        System.Func<string, string>? caseName = null,
        CoverageDomain? subjectDomain = null,
        ModuleAnalysis? analysis = null)
    {
        // ONE pass, and deliberately allocation-free on the path that matters.
        // TransitionAnalyzer asks this for EVERY match in the codebase — the
        // `_` closer sits on a compile hot path — and almost always with no
        // domain at all, where the answer is decided by the wildcard alone.
        // Materializing the unguarded arms first would allocate a list (and a
        // closure) per match to serve three separate scans. Indexed access,
        // not `foreach`:
        // `Arms` is an IReadOnlyList, so an enumerator would box.

        // Two positive determinations of the same fact, unioned in ONE place so
        // no consumer has to pick between them: the caller's, resolved from the
        // symbol table (TRULIC2097), and the annotation the rewriter records
        // when it types the subject (#602). Neither ever asserts "not Boolean" —
        // `false` means "not determined" on both sides — so the union is sound
        // whenever either side answers, and no caller can see one and miss the
        // other.
        subjectIsBoolean |= match.SubjectIsBoolean;

        var wantVariants = subjectVariants is { Count: > 0 };
        HashSet<string>? covered = null;

        // The Option closer needs no subject typing, unlike the Boolean one:
        // `true`/`false` are ordinary literals that any subject may carry,
        // while a Some/None pattern can only stand over an Option. Seeing both
        // unguarded IS the evidence (#729).
        var evidence = default(ClosureEvidence);

        for (var i = 0; i < match.Arms.Count; i++)
        {
            var arm = match.Arms[i];

            // A guard is an arbitrary runtime predicate, so a guarded arm may
            // fail to fire and can never be counted towards the cover.
            if (arm.Guard is not null)
                continue;

            // An unguarded `_` matches every value, whatever the subject's
            // domain — nothing later can change that, so answer here. So does
            // a name at the top, which binds the value (#1241, D16).
            if (ExpressionTypes.IsWildcard(arm.Pattern)
                || RejectionSites.HandlingOf(match) is null && ExpressionTypes.TopBinder(arm.Pattern) is not null)
                return true;

            // So does a field pattern over a built-in scalar whose every
            // field binds (#1249).
            if (RejectionSites.HandlingOf(match) is null
                && IsTotalScalarMemberPattern(
                    arm.Pattern, subjectDomain ?? match.CoverageDomain as CoverageDomain, analysis))
                return true;

            // The two domain-specific closers accumulate only when the caller
            // actually supplied that domain; they are independent because a
            // subject is never both a union and Boolean, and making them an
            // if/else would couple two unrelated answers.
            // A generic union's case spelled at an instantiation covers the
            // case it names (#1241, D8).
            if (wantVariants && FullyCoveredVariant(arm) is { } variant)
                (covered ??= new HashSet<string>(System.StringComparer.Ordinal)).Add(caseName?.Invoke(variant) ?? variant);

            // The SAME owner each payload field asks, one level up.
            evidence.Add(ExpressionTypes.CaseOf(arm.Pattern));
        }

        if (subjectDomain is not null
            && Covers(subjectDomain,
                match.Arms.Where(a => a.Guard is null).Select(a => a.Pattern).ToList(), analysis))
            return true;

        // `covered` stays null when nothing was credited, which cannot cover a
        // non-empty variant set — the same answer the old empty-set scan gave.
        if (wantVariants && covered is not null && subjectVariants!.All(covered.Contains))
            return true;

        // A variant no single arm covers can still be closed by the arms that
        // name it together. Asked ONLY when the fast scan above fell short and
        // the caller supplied payload types, so the `_`-closer hot path never
        // pays for the second pass. This and TRULIC2077 must give one answer:
        // TRULIC2097 is an ERROR, so a disagreement here refuses a program the
        // coverage rule calls total.
        if (wantVariants && payloadOf is not null)
        {
            var jointly = CoveredVariants(match, payloadOf, analysis);
            if (caseName is not null)
                jointly = new HashSet<string>(jointly.Select(caseName), System.StringComparer.Ordinal);
            if (subjectVariants!.All(jointly.Contains))
                return true;
        }

        if (evidence.ClosesOption)
            return true;

        if (evidence.HasNestedOption && ClosesOptionLayers(UnguardedPatterns(match), top: true))
            return true;

        return subjectIsBoolean && evidence.ClosesBoolean;
    }

    private static IEnumerable<AstNode> UnguardedPatterns(MatchExpr match)
    {
        foreach (var arm in match.Arms)
            if (arm.Guard is null)
                yield return ExpressionTypes.CaseOf(arm.Pattern);
    }

    /// <summary>
    /// Whether Option patterns close the Option one layer at a time: a
    /// <c>None</c> beside <c>Some</c> arms whose payloads close the payload
    /// Option, down to a payload a binding or a discard matches in full. So
    /// <c>Some(Some(_))</c>, <c>Some(None)</c> and <c>None</c> close an
    /// <c>Option&lt;Option&lt;T&gt;&gt;</c>, also through an alias of the payload Option.
    /// </summary>
    private static bool ClosesOptionLayers(IEnumerable<AstNode> patterns, bool top)
    {
        var none = false;
        var payloads = new List<AstNode>();
        foreach (var written in patterns)
        {
            // The rewriter marks the `Value` wrap of an alias over an Option;
            // a variant or shape destructure is never peeled.
            var pattern = ExpressionTypes.CaseOf(written);
            while (!top && pattern is ConstructExpr { OptionAliasWrap: true, Assignments: [{ Path: ["Value"] } wrapped] })
                pattern = ExpressionTypes.CaseOf(wrapped.Value);
            switch (pattern)
            {
                case IdentifierExpr payload when !top && IsBindingSubPattern(payload):
                    return true;
                case NoneExpr:
                    none = true;
                    break;
                case SomeExpr some:
                    payloads.Add(some.Value);
                    break;
            }
        }
        return none && payloads.Count > 0 && ClosesOptionLayers(payloads, top: false);
    }
}

/// <summary>A match subject the guard-cover claim models; see
/// <see cref="MatchArmSubsumption.GuardCoverSubjectOf"/>.</summary>
internal sealed record GuardCoverSubject(
    string Name,
    string DeclaredTypeName,
    string TypeName,
    IReadOnlyList<EffectiveVariant>? Variants,
    MatchArmSubsumption.CoverageDomain? Coverage);
