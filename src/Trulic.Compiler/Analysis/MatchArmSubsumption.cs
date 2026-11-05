using System.Collections.Generic;
using System.Globalization;
using System.Linq;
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
/// It answers three related but distinct questions, and keeping them apart is
/// the point: <see cref="ClosingArmIndex"/> — where do the arms stop being
/// reachable; <see cref="ClosedByUnguardedArms"/> — is the TRULIC match total;
/// and <see cref="ExhaustsEmittedSwitch"/> — is the emitted C# switch total. The
/// last two genuinely differ, because a full variant cover closes a Trulic match
/// but not a C# one (#602).
/// </para>
/// </summary>
internal static class MatchArmSubsumption
{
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
        return typeName is "Integer" or "Decimal" || variants is not null
            ? new GuardCoverSubject(subject.Name, declaredTypeName, typeName, variants)
            : null;
    }

    /// <summary>
    /// The names in scope other than the subject that the guards of
    /// <paramref name="match"/> read, in ordinal order. The proof reads each as
    /// a free value of its declared type.
    /// </summary>
    public static IReadOnlyList<string> GuardCoverOtherNames(
        MatchExpr match, GuardCoverSubject subject, BoundSite site)
    {
        var heads = new SortedSet<string>(System.StringComparer.Ordinal);
        foreach (var arm in match.Arms)
            FreeIdentifiers.CollectHeads(arm.Guard, heads);
        return heads.Where(name => name != subject.Name && site.Scope.ContainsKey(name)).ToList();
    }

    public static bool GuardCoverOwns(
        MatchExpr match, GuardCoverSubject subject, ModuleAnalysis analysis) =>
        match.Arms.Any(arm => arm.Guard is not null)
        || analysis.CollectInheritedChecks(subject.DeclaredTypeName).Count > 0
           && match.Arms.All(arm => arm.Guard is null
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
        MatchExpr match, GuardCoverSubject subject, BoundSite site, string contextName)
    {
        var names = GuardCoverOtherNames(match, subject, site).Prepend(subject.Name).ToList();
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
                "Integer" or "Decimal" => GuardSort.Number,
                "Boolean" => GuardSort.Boolean,
                _ => GuardSort.None,
            };
        }
        var numericSubject = subject.TypeName is "Integer" or "Decimal";
        var union = !numericSubject && subject.Variants is { } variants && !analysis.IsVisibleEnum(subject.TypeName)
            ? variants
            : null;
        // The proof asserts the `check` clauses of the subject's type and of
        // each other guard name's type, so each must be a form it states too.
        foreach (var name in GuardCoverOtherNames(match, subject, site).Prepend(subject.Name))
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
                if (SortOf(clause.Condition, value) != GuardSort.Boolean)
                    return $"a `check` clause of `{declared}` is not a form this tier states";
            }
        }
        // The module that declares the subject's union, so a qualified arm is
        // read against that declaration and not a same-named one.
        var unionModule = union is null ? null : analysis.DeclaringModuleOfTypeName(subject.TypeName);
        foreach (var arm in match.Arms)
        {
            var bindings = new Dictionary<string, GuardSort>(inScope, System.StringComparer.Ordinal);
            bindings[subject.Name] = numericSubject ? GuardSort.Number : GuardSort.None;
            if (!StatedPattern(arm.Pattern, numericSubject, union, subject.TypeName, unionModule, analysis, bindings))
                return $"the arm pattern `{arm.Pattern.GetType().Name}` is not a form this tier states";
            if (arm.Guard is not null && SortOf(arm.Guard, bindings) != GuardSort.Boolean)
                return "a guard reads a name or an operator this tier does not state";
        }
        return null;
    }

    private enum GuardSort { None, Number, Boolean }

    /// <summary>Whether a decimal literal is the value the run time holds: plain
    /// digits around one point, at most 28 of them. The run time rounds a
    /// longer literal, which the proof reads exactly.</summary>
    private static bool ExactDecimal(string raw)
    {
        var magnitude = raw.StartsWith("-", System.StringComparison.Ordinal) ? raw[1..] : raw;
        return magnitude.Count(c => c == '.') <= 1
               && magnitude.All(c => c == '.' || c is >= '0' and <= '9')
               && magnitude.Count(c => c is >= '0' and <= '9') <= 28;
    }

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
        var variantName = ExpressionTypes.PatternUnionOwner(pattern) is null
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
                "Integer" or "Decimal" => GuardSort.Number,
                "Boolean" => GuardSort.Boolean,
                _ => GuardSort.None,
            };
            if (sort == GuardSort.None) return false;
            bindings[binder.Name] = sort;
        }
        return true;
    }

    private static GuardSort SortOf(AstNode node, IReadOnlyDictionary<string, GuardSort> names) => node switch
    {
        LiteralExpr { Kind: LiteralKind.Boolean } => GuardSort.Boolean,
        LiteralExpr { Kind: LiteralKind.Integer } => GuardSort.Number,
        LiteralExpr { Kind: LiteralKind.Decimal } literal => ExactDecimal(literal.RawValue) ? GuardSort.Number : GuardSort.None,
        IdentifierExpr id => names.TryGetValue(id.Name, out var sort) ? sort : GuardSort.None,
        UnaryExpr { Operator: "!" } not => SortOf(not.Operand, names) == GuardSort.Boolean ? GuardSort.Boolean : GuardSort.None,
        UnaryExpr { Operator: "-", Operand: LiteralExpr } neg => SortOf(neg.Operand, names),
        BinaryExpr { Operator: "&&" or "||" } b =>
            SortOf(b.Left, names) == GuardSort.Boolean && SortOf(b.Right, names) == GuardSort.Boolean
                ? GuardSort.Boolean : GuardSort.None,
        BinaryExpr { Operator: "==" or "!=" or "<" or "<=" or ">" or ">=" } b =>
            SortOf(b.Left, names) == GuardSort.Number && SortOf(b.Right, names) == GuardSort.Number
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
    public static List<(MatchArm Arm, int Index)> LiveArms(MatchExpr match) =>
        LiveArmsUnder(match, match.SubjectIsBoolean);

    /// <summary>
    /// The same arm set for a caller that has POSITIVELY typed the subject
    /// itself. The rewriter's annotation and the caller's resolution are two
    /// determinations of one fact, unioned here: neither ever asserts "not
    /// Boolean", so the union is sound whenever either answers. Without it the
    /// two entry points disagree about which arms exist for
    /// <c>match b { true  false  "a" }</c>.
    /// </summary>
    public static List<(MatchArm Arm, int Index)> LiveArms(MatchExpr match, bool subjectIsBoolean)
    {
        if (match is null) throw new System.ArgumentNullException(nameof(match));
        return LiveArmsUnder(match, subjectIsBoolean || match.SubjectIsBoolean);
    }

    /// <summary>The arm set under <paramref name="subjectIsBoolean"/> taken
    /// literally, with no union against the tree's annotation.</summary>
    private static List<(MatchArm Arm, int Index)> LiveArmsUnder(MatchExpr match, bool subjectIsBoolean)
    {
        var live = new List<(MatchArm Arm, int Index)>();
        var closingIndex = ClosingArmIndex(
            match, subjectIsBoolean, match.CoverageDomain as CoverageDomain);
        var handling = RejectionSites.HandlingOf(match);
        var valueClosingIndex = ValueClosingArmIndex(match);
        var coveredVariants = new HashSet<string>(System.StringComparer.Ordinal);
        for (int i = 0; i < match.Arms.Count; i++)
        {
            var arm = match.Arms[i];
            if (closingIndex >= 0 && i > closingIndex)
                continue;

            // Over the handling form a value arm reads the success value and
            // names no kind; one after the arm that binds that value is dead.
            if (handling is not null && RejectionSites.IsValueArm(handling, arm.Pattern))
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
        return live;
    }

    /// <summary>
    /// The index of the arm that CLOSES the match — after which no later arm can
    /// ever fire, whatever the values — or <c>-1</c> when nothing closes it.
    /// The single owner of the "everything after here is dead" boundary, shared
    /// by <see cref="LiveArms"/> (which drops those arms), by
    /// <see cref="ReachablePrefix"/> (which stops there, so the redundancy
    /// checks never double-diagnose an already-dead arm) and by
    /// <c>TransitionAnalyzer</c>'s TRULIC2049, which reports them — the emitter
    /// must never drop an arm the analyzer leaves unflagged.
    /// <para>
    /// Two closers, both decidable, and both a PREFIX property (the boundary is
    /// the arm at which the closer completes): an unguarded wildcard <c>_</c>,
    /// and the later of an unguarded <c>true</c> and an unguarded <c>false</c>
    /// arm. A full unguarded variant cover deliberately does NOT close the match
    /// here: it closes it in Trulic, but the emitted C# switch still needs its
    /// fallback (a type pattern does not match null), so treating it as a closer
    /// would drop arms the emitted switch keeps.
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
    public static int ClosingArmIndex(MatchExpr match) =>
        ClosingArmIndex(match, match.SubjectIsBoolean, match.CoverageDomain as CoverageDomain);

    /// <summary>
    /// Over the handling form (<see cref="MatchExpr.Handling"/>), the index of
    /// the first unguarded arm that closes the success value, after which no
    /// value arm can fire: an arm that binds it, or, over a Boolean success
    /// value, the second of an unguarded <c>true</c> and <c>false</c> pair.
    /// <c>-1</c> for any other match or when no arm closes it. Kind arms after
    /// it stay reachable.
    /// </summary>
    public static int ValueClosingArmIndex(MatchExpr match)
    {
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
    private static int ClosingArmIndex(
        MatchExpr match, bool subjectIsBoolean, CoverageDomain? subjectDomain)
    {
        // Over the handling form a `true`/`false` pair closes the success
        // value only (ValueClosingArmIndex); the kinds stay open, so only `_`
        // closes the whole match.
        var handled = RejectionSites.HandlingOf(match) is not null;
        if (handled)
            subjectIsBoolean = false;
        var sawTrue = false;
        var sawFalse = false;
        List<AstNode>? optionPatterns = null;
        List<AstNode>? domainPatterns = subjectDomain is null ? null : [];
        for (var i = 0; i < match.Arms.Count; i++)
        {
            var arm = match.Arms[i];
            // A guard is an arbitrary runtime predicate: a guarded arm may fail
            // to fire, so it never closes anything.
            if (arm.Guard is not null)
                continue;

            if (ExpressionTypes.IsWildcard(arm.Pattern) || !handled && ExpressionTypes.TopBinder(arm.Pattern) is not null)
                return i;

            if (!handled && domainPatterns is not null)
            {
                domainPatterns.Add(arm.Pattern);
                if (Covers(subjectDomain!, domainPatterns))
                    return i;
            }

            // A field pattern over a built-in scalar whose every field binds
            // matches every value of it (#1249).
            if (!handled && match.SubjectIsScalar
                && ScalarMemberPatterns.MatchesEveryValue(ExpressionTypes.CaseOf(arm.Pattern)))
                return i;

            // Option arms that close the Option layer by layer close the match,
            // as the host switch sees, so a later arm is unreachable there.
            if (ExpressionTypes.CaseOf(arm.Pattern) is SomeExpr or NoneExpr)
            {
                (optionPatterns ??= []).Add(ExpressionTypes.CaseOf(arm.Pattern));
                if (ClosesOptionLayers(optionPatterns, top: true))
                    return i;
            }

            if (subjectIsBoolean && arm.Pattern is LiteralExpr { Kind: LiteralKind.Boolean } lit)
            {
                if (string.Equals(lit.RawValue, "true", System.StringComparison.Ordinal))
                    sawTrue = true;
                else if (string.Equals(lit.RawValue, "false", System.StringComparison.Ordinal))
                    sawFalse = true;
                if (sawTrue && sawFalse)
                    return i;
            }
        }
        return -1;
    }

    /// <summary>
    /// Whether the C# <c>switch</c> the emitter builds from this match is
    /// already EXHAUSTIVE over its scrutinee, so appending the synthesised
    /// <c>_ =&gt; throw new InvalidOperationException("Non-exhaustive match")</c>
    /// arm would be an unreachable pattern Roslyn refuses (CS8510, #602).
    /// <para>
    /// Asks <see cref="ClosedByUnguardedArms"/> — the owner — with no variant
    /// domain, because a variant cover does not exhaust the emitted switch:
    /// the arms are type patterns over the union's backing records and <c>_</c>
    /// still catches null, so the fallback is reachable and load-bearing there.
    /// Boolean is the one domain both languages agree is exhausted.
    /// </para>
    /// </summary>
    public static bool ExhaustsEmittedSwitch(MatchExpr match) =>
        ClosedByUnguardedArms(
            match, subjectVariants: null, subjectIsBoolean: false, emitted: true,
            subjectDomain: EmittedDomain(match));

    private static CoverageDomain? EmittedDomain(MatchExpr match) =>
        match.CoverageDomain is CoverageDomain { Kind: CoverageKind.Boolean or CoverageKind.Integer or CoverageKind.Decimal } domain
            ? domain
            : InferredNumericDomain(match);

    private static CoverageDomain? InferredNumericDomain(MatchExpr match)
    {
        var numeric = match.Arms.Where(a => a.Guard is null).Select(a => UnwrapPattern(a.Pattern)).ToList();
        if (!numeric.Any(p => ComparisonPatterns.IsLeadingOperatorPattern(p)
            || p is LiteralExpr { Kind: LiteralKind.Integer or LiteralKind.Decimal }))
            return null;
        return numeric.Any(p => p is LiteralExpr { Kind: LiteralKind.Decimal }
            || ComparisonPatterns.AsLeadingOperatorPattern(p)?.Operand is LiteralExpr { Kind: LiteralKind.Decimal })
            ? CoverageDomain.Decimal
            : CoverageDomain.Integer;
    }

    /// <summary>
    /// The reachable prefix of a match: every arm up to and <b>including</b> the
    /// arm that closes the subject's derived domain. Later arms are statically dead — already
    /// reported by TRULIC2049 and dropped by <see cref="LiveArms"/> — so
    /// redundancy (TRULIC2086) and literal-collision (TRULIC2087) diagnostics
    /// scan only this prefix and never double-diagnose an already-unreachable
    /// arm, nor escalate a warning-only dead arm into a fail-closed error.
    /// Indices are the arms' positions in the full match.
    /// </summary>
    public static IEnumerable<(MatchArm Arm, int Index)> ReachablePrefix(MatchExpr match)
    {
        var closingIndex = ClosingArmIndex(match);
        for (int i = 0; i < match.Arms.Count; i++)
        {
            yield return (match.Arms[i], i);
            if (i == closingIndex)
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
        Option,
        Union,
    }

    internal sealed record CoverageField(string Name, CoverageDomain Domain);

    internal sealed record CoverageCase(string Name, IReadOnlyList<CoverageField> Fields);

    internal sealed record CoverageDomain(
        CoverageKind Kind,
        CoverageDomain? Payload = null,
        IReadOnlyList<CoverageCase>? Cases = null)
    {
        public static CoverageDomain Open { get; } = new(CoverageKind.Open);
        public static CoverageDomain Boolean { get; } = new(CoverageKind.Boolean);
        public static CoverageDomain Integer { get; } = new(CoverageKind.Integer);
        public static CoverageDomain Decimal { get; } = new(CoverageKind.Decimal);
    }

    /// <summary>
    /// What a set of unguarded patterns says about a domain, and the ONE place
    /// closure is decided from it. Both positions ask here: the SUBJECT's own
    /// patterns in <see cref="ClosedByUnguardedArms"/>, and each payload field's
    /// sub-patterns in <c>ClosesEveryValue</c>. A closure form added to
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
    public static HashSet<string> CoveredVariants(MatchExpr match, PayloadResolver? payloadOf = null)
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
            if (ClosesEveryValue(entry.Value, fields))
                covered.Add(entry.Key);
        }

        return covered;
    }

    /// <summary>
    /// Whether these arms cover the cross product of every payload field.
    /// </summary>
    private static bool ClosesEveryValue(List<MatchArm> arms, IReadOnlyList<CoverageField> fields) =>
        CoversProduct(fields, arms.Select(a => a.Pattern).ToList());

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

    private abstract record CoverageValue;
    private sealed record AtomValue(string Text) : CoverageValue;
    private sealed record NumberValue(decimal Value) : CoverageValue;
    private sealed record CaseValue(
        string Name,
        IReadOnlyList<CoverageValue> Fields,
        IReadOnlyList<string>? FieldNames = null) : CoverageValue;

    private static bool CoversProduct(IReadOnlyList<CoverageField> fields, IReadOnlyList<AstNode> patterns)
    {
        var rows = patterns.Select(pattern => fields.Select((_, i) => SubPatternAt(pattern, fields, i)).ToList()).ToList();
        return CoversColumns(fields.Select(f => f.Domain).ToList(), rows);
    }

    private static bool CoversColumns(
        List<CoverageDomain> domains,
        List<List<AstNode?>> rows)
    {
        if (domains.Count == 0) return rows.Count > 0;
        var heads = rows.Select(r => r[0]).Where(p => p is not null).Cast<AstNode>().ToList();
        foreach (var value in Witnesses(domains[0], heads))
        {
            var tails = rows.Where(r => r[0] is { } head && PatternMatches(head, value))
                .Select(r => r.Skip(1).ToList()).ToList();
            if (!CoversColumns(domains.Skip(1).ToList(), tails)) return false;
        }
        return true;
    }

    private static bool Covers(CoverageDomain domain, IReadOnlyList<AstNode> patterns) =>
        Witnesses(domain, patterns).All(value => patterns.Any(pattern => PatternMatches(pattern, value)));

    private static List<CoverageValue> Witnesses(CoverageDomain domain, IReadOnlyList<AstNode> patterns)
    {
        switch (domain.Kind)
        {
            case CoverageKind.Boolean:
                return [new AtomValue("true"), new AtomValue("false")];
            case CoverageKind.Integer:
            case CoverageKind.Decimal:
                return NumericWitnesses(domain.Kind, patterns);
            case CoverageKind.Option:
            {
                var payloadPatterns = patterns.Select(UnwrapPattern).OfType<SomeExpr>().Select(s => s.Value).ToList();
                var payloads = Witnesses(domain.Payload ?? CoverageDomain.Open, payloadPatterns);
                return [new CaseValue("None", []), .. payloads.Select(v => new CaseValue("Some", [v]))];
            }
            case CoverageKind.Union:
            {
                var values = new List<CoverageValue>();
                foreach (var @case in domain.Cases ?? [])
                {
                    var casePatterns = patterns.Where(p => string.Equals(VariantName(p), @case.Name, System.StringComparison.Ordinal)).ToList();
                    var columns = new List<IReadOnlyList<CoverageValue>>();
                    for (var i = 0; i < @case.Fields.Count; i++)
                    {
                        var fieldPatterns = casePatterns.Select(p => SubPatternAt(p, @case.Fields, i)).Where(p => p is not null).Cast<AstNode>().ToList();
                        columns.Add(Witnesses(@case.Fields[i].Domain, fieldPatterns));
                    }
                    foreach (var product in Cross(columns, 0, []))
                        values.Add(new CaseValue(@case.Name, product, @case.Fields.Select(f => f.Name).ToList()));
                }
                return values;
            }
            default:
                return [new AtomValue("<open>")];
        }
    }

    private static IEnumerable<IReadOnlyList<CoverageValue>> Cross(
        IReadOnlyList<IReadOnlyList<CoverageValue>> columns, int index, IReadOnlyList<CoverageValue> prefix)
    {
        if (index == columns.Count) { yield return prefix; yield break; }
        foreach (var value in columns[index])
            foreach (var row in Cross(columns, index + 1, [.. prefix, value]))
                yield return row;
    }

    private static List<CoverageValue> NumericWitnesses(CoverageKind kind, IReadOnlyList<AstNode> patterns)
    {
        var points = new SortedSet<decimal>();
        foreach (var pattern in patterns)
            if (NumericConstant(pattern) is { } point) points.Add(point);
        points.Add(kind == CoverageKind.Integer ? long.MinValue : decimal.MinValue);
        points.Add(kind == CoverageKind.Integer ? long.MaxValue : decimal.MaxValue);
        var ordered = points.ToList();
        var samples = new SortedSet<decimal>(ordered);
        for (var i = 0; i + 1 < ordered.Count; i++)
        {
            var left = ordered[i];
            var right = ordered[i + 1];
            if (kind == CoverageKind.Integer)
            {
                if (left < right - 1) samples.Add(left + 1);
            }
            else if (left < right)
            {
                var midpoint = left / 2m + right / 2m;
                if (midpoint > left && midpoint < right) samples.Add(midpoint);
            }
        }
        return samples.Select(v => (CoverageValue)new NumberValue(v)).ToList();
    }

    private static decimal? NumericConstant(AstNode pattern)
    {
        pattern = UnwrapPattern(pattern);
        if (pattern is LiteralExpr { Kind: LiteralKind.Integer or LiteralKind.Decimal } literal
            && decimal.TryParse(literal.RawValue.Replace("_", ""), NumberStyles.Number, CultureInfo.InvariantCulture, out var value))
            return value;
        return ComparisonPatterns.AsLeadingOperatorPattern(pattern) is { Operand: var operand }
            ? NumericConstant(operand)
            : null;
    }

    private static AstNode UnwrapPattern(AstNode pattern) =>
        pattern is BindingPattern binding ? UnwrapPattern(binding.Case) : ExpressionTypes.CaseOf(pattern);

    private static bool PatternMatches(AstNode written, CoverageValue value)
    {
        var pattern = UnwrapPattern(written);
        if (ExpressionTypes.IsWildcard(pattern) || IsBindingSubPattern(pattern)) return true;
        if (value is AtomValue atom && pattern is LiteralExpr literal)
            return string.Equals(literal.RawValue, atom.Text, System.StringComparison.OrdinalIgnoreCase);
        if (value is NumberValue number)
        {
            if (NumericConstant(pattern) is { } literalValue && pattern is LiteralExpr)
                return number.Value == literalValue;
            if (ComparisonPatterns.AsLeadingOperatorPattern(pattern) is { } comparison
                && NumericConstant(comparison.Operand) is { } boundary)
                return comparison.Operator switch
                {
                    "<" => number.Value < boundary,
                    "<=" => number.Value <= boundary,
                    ">" => number.Value > boundary,
                    ">=" => number.Value >= boundary,
                    _ => false,
                };
            return false;
        }
        if (value is not CaseValue @case) return false;
        if (@case.Name == "None") return pattern is NoneExpr;
        if (@case.Name == "Some")
            return pattern is SomeExpr some && @case.Fields.Count == 1 && PatternMatches(some.Value, @case.Fields[0]);
        if (!string.Equals(VariantName(pattern), @case.Name, System.StringComparison.Ordinal)) return false;
        var fields = Enumerable.Range(0, @case.Fields.Count)
            .Select(i => new CoverageField(@case.FieldNames?[i] ?? i.ToString(CultureInfo.InvariantCulture), CoverageDomain.Open)).ToList();
        for (var i = 0; i < @case.Fields.Count; i++)
        {
            var sub = SubPatternAt(pattern, fields, i);
            if (sub is null || !PatternMatches(sub, @case.Fields[i])) return false;
        }
        return true;
    }

    // -----------------------------------------------------------------------
    // Totality (#587)
    // -----------------------------------------------------------------------

    /// <summary>
    /// Whether the match's <b>unguarded</b> arms alone cover every value of the
    /// subject — the only way a match can be total. A guard is an arbitrary
    /// runtime predicate, so a guarded arm may fail to fire and can never be
    /// counted towards the cover; when nothing else closes the match, every guard
    /// being false leaves no arm to run and the emitted <c>switch</c> throws.
    /// <para>
    /// The decidable closers include an unguarded wildcard <c>_</c>; a field
    /// pattern over a built-in scalar whose every field binds
    /// (<see cref="ScalarMemberPatterns.MatchesEveryValue"/>), which closes the
    /// <paramref name="emitted"/> switch only where it reads no member, since
    /// that switch tests a bound member in a <c>when</c>; an unguarded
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
        bool emitted = false,
        CoverageDomain? subjectDomain = null)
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
            // field binds (#1249). The emitted arm tests a bound member in a
            // `when`, which the host switch cannot read as total.
            if (RejectionSites.HandlingOf(match) is null && match.SubjectIsScalar
                && (emitted
                    ? ScalarMemberPatterns.ReadsNoMember(ExpressionTypes.CaseOf(arm.Pattern))
                    : ScalarMemberPatterns.MatchesEveryValue(ExpressionTypes.CaseOf(arm.Pattern))))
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
            && Covers(subjectDomain, match.Arms.Where(a => a.Guard is null).Select(a => a.Pattern).ToList()))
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
            var jointly = CoveredVariants(match, payloadOf);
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
    /// <c>Option&lt;Option&lt;T&gt;&gt;</c>, as the host switch sees, also
    /// through an alias of the payload Option.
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
    IReadOnlyList<EffectiveVariant>? Variants);
