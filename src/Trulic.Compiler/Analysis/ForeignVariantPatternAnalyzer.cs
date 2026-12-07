using System;
using System.Collections.Generic;
using System.Linq;
using Trulic.Compiler.Analysis.Binding;
using Trulic.Compiler.Ast;
using Trulic.Compiler.Diagnostics;

namespace Trulic.Compiler.Analysis;

/// <summary>
/// Refuses a <c>match</c> arm — or a <c>table</c> row pattern — that cannot name
/// a value of the subject's union. Two disjoint refusals over one walk:
/// <list type="bullet">
///   <item>#597 / <see cref="DiagnosticCodes.ForeignUnionVariantPattern"/>
///   (TRULIC2098): the pattern names a variant of a union OTHER than the
///   subject's (<c>Other.Bumped(a)</c> over an <c>Ev</c> subject). The branch is
///   dead: the verification tier types the arm's payload bindings from the
///   foreign union and reports a green <c>Verified</c> for an obligation no
///   execution can exercise, while codegen refuses the same program with a raw
///   Roslyn CS8121.</item>
///   <item>#592 / <see cref="DiagnosticCodes.UnknownVariantPattern"/>
///   (TRULIC2100): the pattern names a variant NO union declares — the union it
///   answers to (its own qualifier, or the subject's when bare) has no such
///   member. The branch is equally dead, and codegen lowered the name verbatim:
///   CS0103 bare, CS0246 + CS0103 positional, CS0117 union-qualified. The
///   same code refuses a bare name over a subject whose type declares no
///   variants at all (#674); see <see cref="CheckBareName"/>.</item>
/// </list>
/// One located diagnostic replaces the host error in both cases, naming the
/// variant and the union it answers to. The two partition the space — a name
/// some visible union declares is foreign, one none declares is unknown — so
/// exactly one fires per pattern.
/// <para>
/// This is a GATE, not a repair. The tier still PRODUCES the vacuous
/// <c>Verified</c> — <c>ExtendWithArmBindings</c> takes
/// <c>PatternUnionOwner(pattern) ?? subjectOwner</c>, so a qualified pattern
/// types its bindings from the foreign union whether or not the subject pins —
/// and this error simply stops the pipeline before that outcome can be
/// reported. Where the subject does NOT pin (below), the tier's behaviour is
/// unchanged and the vacuous <c>Verified</c> remains, contained only by
/// <c>IncrementalDriver</c>'s early returns on semantic and Roslyn errors,
/// which is why no green row was ever surfaced through the CLI or LSP. Closing
/// the class needs the OWNER to reconcile the pattern's qualifier with the
/// subject's union; that is not this analyzer.
/// </para>
/// <para>
/// SCOPE — the load-bearing restriction inherited from #587/#598: a pattern is
/// judged only against a subject whose union is <b>positively</b> determined
/// from its declared type, resolved by the binder
/// (<see cref="ExpressionTypes.Read"/>) over the scope and owned
/// type facts <see cref="BoundSites"/> threads, so a <c>let</c> rebinding, a lambda
/// parameter, or an arm payload binding is honoured rather than shadowed by the
/// root's parameter of the same name — and a call result types by the callee's
/// declared return type (#603). Where the subject does not type — a
/// generic-returning or ambiguous callee, a <c>let</c> whose initializer is
/// itself untypeable — the analyzer stays SILENT, and such a module still
/// passes analysis and emits the CS8121 this code exists to
/// replace. An ALIAS-typed subject
/// (<c>type EvA: Ev</c>) is not in that set: it resolves through its
/// chain to the union it renames, matching the value rule (TRULIC2099).
/// It never infers the subject's union
/// from the arm names: that
/// approach produces both a false positive and a false negative, with the extra
/// weight that this code is a hard, non-overridable error.
/// </para>
/// <para>
/// Two neighbours are deliberately not this analyzer's business.
/// A transition arrow whose target is
/// qualified with a foreign union is reported by
/// <c>TransitionAnalyzer.CheckExhaustiveness</c> under TRULIC2006, which
/// already owns arrow-variant validity. A foreign variant in VALUE position
/// (<c>d with { S: Other.Active }</c>, <c>return Other.Draft</c>) is #612: an
/// assignability question over the declared target type, with no dead branch
/// and no obligation discharged — owned by <see cref="TypeChecker"/>
/// (TRULIC2099, <c>TypeChecker.ForeignVariantValues.cs</c>) rather than by
/// this pattern-scoped walk.
/// </para>
/// </summary>
public static class ForeignVariantPatternAnalyzer
{
    /// <summary>Single-module entry point (tests and single-file tooling).</summary>
    public static IReadOnlyList<Diagnostic> Analyze(ModuleDecl module, SymbolTable symbols) =>
        Analyze(module, symbols, [module]);

    /// <summary>
    /// Walks every expression <see cref="ExpressionRootEnumerator"/> enumerates
    /// — the executable roots (function bodies and <c>check</c> clauses, shape /
    /// entity checks, transition arrows and facts, refined-alias checks) PLUS the specification blocks
    /// (<c>verify</c>, with or without <c>forall</c>), <c>example</c>
    /// assignment values, and <c>@Tag(…)</c> arguments — so a pattern is caught
    /// wherever an emitter would lower it, including in a declaration that
    /// lowers no executable code at all (a shape with examples and no
    /// functions). <paramref name="allModules"/> is the analysis set, used to
    /// type members declared in imported modules.
    /// <para>
    /// Not <see cref="CodeRootEnumerator"/>: that answers "what must be proved",
    /// and these rules exist to replace a raw Roslyn error over emitted C#, so
    /// the question is "what text will be lowered". See the comment at the walk
    /// for which surfaces that adds and which of them can fire today.
    /// </para>
    /// </summary>
    public static IReadOnlyList<Diagnostic> Analyze(
        ModuleDecl module, SymbolTable symbols, IReadOnlyList<ModuleDecl> allModules)
        => Analyze(module, symbols, allModules, ModuleAnalysis.Build(module, allModules));

    internal static IReadOnlyList<Diagnostic> Analyze(
        ModuleDecl module, SymbolTable symbols, IReadOnlyList<ModuleDecl> allModules,
        ModuleAnalysis analysis)
    {
        if (module is null) throw new ArgumentNullException(nameof(module));
        if (symbols is null) throw new ArgumentNullException(nameof(symbols));
        if (allModules is null) throw new ArgumentNullException(nameof(allModules));
        if (analysis is null) throw new ArgumentNullException(nameof(analysis));

        var diagnostics = new List<Diagnostic>();
        CheckTransitionPatterns(module, symbols, analysis, VariantDomains.InjectionScope.Build(allModules), diagnostics);
        // EVERY expression the module carries, not just the executable ones.
        // These rules exist to replace a raw Roslyn error over emitted C#, so
        // the question is "what text will be lowered" — which is
        // ExpressionRootEnumerator's, not CodeRootEnumerator's. Reading VC
        // roots would miss `verify` inputs and `example` values, both of which
        // ManifestEmitter / ShapeEmitter lower through the same
        // ExpressionEmitter as a function body, and would also skip a ROOTLESS
        // declaration entirely (a shape with examples and no functions). It
        // also reaches `verify … forall` rows, whose `forall` bindings
        // supply a TYPED scope — the one non-executable position where a
        // pattern's subject positively types today, and so the position that
        // makes this widening observable rather than theoretical.
        var roots = ExpressionRootEnumerator.Enumerate(module, analysis.BuiltOver).ToList();
        // A module carrying no expressions at all never pays for the
        // member-typing index.
        if (roots.Count == 0)
            return diagnostics;

        var moduleLookup = UfcsRewriter.BuildModuleLookup(allModules);
        var injectionScope = VariantDomains.InjectionScope.Build(allModules);
        var functions = RejectionSites.IndexModuleFunctions(module);
        var conversions = TemporalRejectionSites.Collect(module, analysis);
        foreach (var root in roots)
            foreach (var site in BoundSites.Collect(root, analysis, IsPatternSite))
                CheckSite(site, analysis, symbols, moduleLookup, module.Name,
                    injectionScope, functions, conversions, diagnostics);
        return diagnostics;
    }

    /// <summary>
    /// The union each <c>match</c> subject and <c>table</c> input of
    /// <paramref name="module"/> positively denotes, keyed by the subject node.
    /// It is the reading TRULIC2098 and TRULIC2100 judge a pattern against, so a
    /// consumer that resolves a bare variant pattern agrees with them. A subject
    /// that types to no union is absent. The LSP symbol graph reads it (#611).
    /// </summary>
    internal static IReadOnlyDictionary<AstNode, VariantDomain> SubjectUnions(
        ModuleDecl module, SymbolTable symbols, IReadOnlyList<ModuleDecl> allModules,
        ModuleAnalysis analysis)
    {
        var unions = new Dictionary<AstNode, VariantDomain>(RejectionSites.ReferenceComparer<AstNode>.Instance);
        var roots = ExpressionRootEnumerator.Enumerate(module, analysis.BuiltOver).ToList();
        if (roots.Count == 0)
            return unions;

        var moduleLookup = UfcsRewriter.BuildModuleLookup(allModules);
        var injectionScope = VariantDomains.InjectionScope.Build(allModules);
        foreach (var root in roots)
            foreach (var site in BoundSites.Collect(root, analysis, IsPatternSite))
            {
                IReadOnlyList<AstNode> subjects = site.Node switch
                {
                    MatchExpr match => [match.Subject],
                    TableExpr table => table.InputVars,
                    _ => [],
                };
                foreach (var subject in subjects)
                    if (SubjectUnionOf(
                            subject, site.Scope, site.Types, site.BoundTypes, analysis, symbols,
                            moduleLookup, module.Name, injectionScope) is { } union)
                        unions[subject] = union;
            }
        return unions;
    }

    private static bool IsPatternSite(AstNode node) => node is MatchExpr or TableExpr;

    /// <summary>
    /// A fact's head and an arrow's source (#744 with #1241, D16) are
    /// patterns of the <c>match</c> grammar, over the group's union and the
    /// block's state union, and are judged as an arm's pattern is (Codex
    /// 4407730446): a qualifier that names another union is TRULIC2098,
    /// whether or not the pattern binds, where it was read past and the
    /// arrow became one of this machine's. A bare name is the block's own,
    /// which <c>TransitionAnalyzer</c> checks; only its payload is judged
    /// here. A qualifier that names nothing is the typing pass's TRULIC2157.
    /// An inherited arrow's patterns are its union's.
    /// </summary>
    private static void CheckTransitionPatterns(
        ModuleDecl module, SymbolTable symbols, ModuleAnalysis analysis,
        VariantDomains.InjectionScope injectionScope, List<Diagnostic> diagnostics)
    {
        foreach (var declaration in module.Declarations)
        {
            var (name, transitions) = declaration switch
            {
                ShapeDecl shape => (shape.Name, shape.Transitions),
                EntityDecl entity => (entity.Name, entity.Transitions),
                UnionDecl union => (union.Name, union.Transitions),
                _ => (null, null),
            };
            if (name is null || transitions is null)
                continue;
            var owner = analysis.BindType(TypeRef.Simple(name, declaration.Location));
            var state = owner is null ? null
                : transitions.TargetField is { } field ? analysis.MemberTypeOf(owner, field)
                : declaration is UnionDecl ? owner
                : null;
            var states = state is null ? null : analysis.VariantDomainOf(state, injectionScope);
            var statesText = transitions.TargetField is { } governed
                ? $"the field '{governed}' of '{name}' the arrow leaves"
                : $"the state of '{name}' the arrow leaves";
            void Sources(TransitionArrow arrow)
            {
                if (arrow.Inherited || states is null || arrow.SourcePatterns is not { } sources)
                    return;
                foreach (var source in sources)
                    if (source is not IdentifierExpr)
                        Judge(source, states, statesText, Site.Source);
            }
            void Judge(AstNode pattern, VariantDomain union, string subjectText, Site site)
            {
                var cased = ExpressionTypes.CaseOf(pattern);
                if (MatchArmSubsumption.VariantName(cased) is not { } variant)
                    return;
                if (ExpressionTypes.PatternUnionOwner(cased, analysis) is null && !union.Declares(variant))
                    return;
                var binders = new HashSet<string>(
                    TransitionPatterns.Binders(pattern).Select(binder => binder.Name), StringComparer.Ordinal);
                CheckPattern(pattern, union, subjectText, symbols, analysis, injectionScope, site, diagnostics, binders);
            }
            foreach (var entry in transitions.Entries)
                foreach (var arrow in entry.Arrows)
                    Sources(arrow);
            foreach (var group in transitions.Handles)
            {
                var events = analysis.BindType(group.Union) is { } bound
                    ? analysis.VariantDomainOf(bound, injectionScope)
                    : null;
                foreach (var fact in group.Facts)
                {
                    if (events is not null && fact.HeadPattern is { } head and not IdentifierExpr)
                        Judge(head, events, $"the facts of '{group.Union.Name}' in '{name}'", Site.Head);
                    foreach (var arrow in fact.Arrows)
                        Sources(arrow);
                }
            }
        }
    }

    private static void CheckSite(
        BoundSite site,
        ModuleAnalysis analysis,
        SymbolTable symbols,
        IReadOnlyDictionary<string, ModuleDecl> moduleLookup,
        string consumingModule,
        VariantDomains.InjectionScope injectionScope,
        IReadOnlyDictionary<string, FunctionDecl> functions,
        TemporalRejectionSites.Sites temporal,
        List<Diagnostic> diagnostics)
    {
        var conversions = temporal.ByNode;
        var node = site.Node;
        if (node is MatchExpr matchSite
            && TemporalRejectionSites.InitializerOf(matchSite.Subject, analysis.Typed) is CallExpr call
            && temporal.Decisions.TryGetValue(call, out var decision)
            && decision.NarrowedBy is { } constructor)
        {
            var member = decision.Member;
            var kinds = TemporalMembers.RejectionKindsOf(member.Receiver, member.Name);
            var impossible = matchSite.Arms
                .Select(arm => (Arm: arm, Kind: MatchArmSubsumption.VariantName(arm.Pattern)))
                .Where(pair => pair.Kind is { } kind && kinds.Contains(kind)
                    && (ExpressionTypes.PatternUnionOwner(pair.Arm.Pattern, analysis) is null
                        || analysis.PatternQualifierNames(pair.Arm.Pattern, member.Rejects!, VariantDomains.BuiltInModule)))
                .ToList();
            var remaining = matchSite.Arms.Except(impossible.Select(pair => pair.Arm)).ToList();
            foreach (var (arm, kind) in impossible)
            {
                diagnostics.Add(new Diagnostic(
                    DiagnosticCodes.UnknownVariantPattern,
                    $"This arm cannot match '{kind}'. `{constructor}` rules out '{member.Rejects}' at this call."
                    + (remaining.Count == 0 ? " Add an arm for the successful value." : ""),
                    DiagnosticSeverity.Error, arm.Pattern.Location)
                {
                    Fix = remaining.Count > 0 && arm.End is { } end
                        ? new SourceFix($"Remove the '{kind}' arm", [new SourceChange(arm.Location, end, "")], RemoveTrailingComma: true)
                        : null,
                });
            }
            var checkable = remaining.Where(arm =>
                ExpressionTypes.PatternOwnerPrefix(arm.Pattern, analysis) is null
                || analysis.BindPatternQualifier(arm.Pattern) is not null).ToList();
            if (checkable.Count == 0) return;
            node = matchSite with { Arms = checkable };
        }
        switch (node)
        {
            case MatchExpr match when RejectionSites.HandlingOf(match) is { } handling:
            {
                // The handling form: a kind arm answers to the callee's error
                // union, and a value arm to its success value (#1241, D16): a
                // case there answers to the success type as it would over a
                // subject of that type, so a misspelled kind is a name nothing
                // declares rather than a binding.
                var subjectText = $"match subject '{TransitionAnalyzer.DescribeSubject(match.Subject)}'";
                var success = analysis.BindType(handling.Success);
                var successUnion = success is null ? null : analysis.VariantDomainOf(success, injectionScope);
                foreach (var arm in match.Arms)
                {
                    if (ExpressionTypes.IsWildcard(arm.Pattern)) continue;
                    // A member read off a case (`Fault.Bad.Text`) is a value,
                    // neither a kind nor a case of the success value; a member
                    // its value lacks is the member rule's (TRULIC2123).
                    if (ExpressionTypes.CaseOf(arm.Pattern) is QualifiedIdentifierExpr read
                        && analysis.Typed.SymbolOf(read) is not Symbol.Variant
                        && analysis.CaseMemberReadOf(read.Parts) is { } caseRead)
                    {
                        if (caseRead.Lacks is null)
                            diagnostics.Add(new Diagnostic(
                                DiagnosticCodes.QualifiedPatternOverNonUnion,
                                $"Pattern '{string.Join(".", read.Parts)}' is a value, not a kind or a case of the success value "
                                + $"of the {subjectText}. An arm of the handling form is a kind, a case or literal of the "
                                + "success value, a name that binds it, or `_`; compare with a value in an `if` instead.",
                                DiagnosticSeverity.Error,
                                read.Location));
                        continue;
                    }
                    if (!RejectionSites.IsValueArm(handling, arm.Pattern, analysis))
                    {
                        // Over a call of several owners, each arm answers to
                        // the owner its qualifier names (#751). A bare name
                        // two owners declare answers to neither: TRULIC2170
                        // reports it.
                        if (RejectionSites.ErrorDomainOfArm(handling, arm.Pattern, moduleLookup) is not { } errors)
                        {
                            if (handling.Owners is null)
                                return;
                            continue;
                        }
                        var before = diagnostics.Count;
                        CheckPattern(
                            arm.Pattern, errors, subjectText, symbols, analysis, injectionScope,
                            Site.MatchArm, diagnostics, site.Binders);
                        // A member of the error that the call never rejects
                        // with (#751): the union declares it, so the pattern
                        // rules pass it, and the emitted arm would name a
                        // value where a kind pattern belongs.
                        if (diagnostics.Count == before
                            && MatchArmSubsumption.VariantName(arm.Pattern) is { } kind
                            && !errors.EffectiveVariants.Any(v => string.Equals(v.Name, kind, StringComparison.Ordinal)))
                        {
                            diagnostics.Add(new Diagnostic(
                                DiagnosticCodes.UnknownVariantPattern,
                                $"Pattern '{kind}' names a member of '{errors.Name}' that {subjectText} never rejects with; "
                                + "it rejects with " + string.Join(", ", errors.EffectiveVariants.Select(v => v.Name))
                                + ". The arm can never match; name one of those or remove it.",
                                DiagnosticSeverity.Error,
                                arm.Pattern.Location));
                        }
                        continue;
                    }
                    if (successUnion is not null)
                        CheckPattern(
                            arm.Pattern, successUnion, $"the success value of {subjectText}", symbols, analysis,
                            injectionScope, Site.MatchArm, diagnostics, site.Binders);
                    else if (success is not null)
                    {
                        if (analysis.ResolveBaseType(success)?.Base.Identity is BoundTypeIdentity.BuiltIn { Name: var name }
                            && (name == "Option" || SymbolTable.BuiltInTypeNames.Contains(name)))
                            CheckQualifiedRejection(arm.Pattern, analysis, diagnostics);
                        CheckBareName(arm.Pattern, success, match.Subject, Site.MatchArm, analysis, symbols, diagnostics);
                    }
                }
                return;
            }
            case MatchExpr match:
            {
                var matchSubject = ValuePathSubjectOf(
                    match.Subject, site, analysis, symbols, functions, conversions, injectionScope);
                var cause = CallCause.Of(match.Subject, site.Scope, symbols, functions, analysis);
                foreach (var arm in match.Arms)
                    CheckValuePaths(
                        arm.Pattern, match.Subject, matchSubject, site.Binders, analysis, symbols,
                        injectionScope, Site.MatchArm, diagnostics, cause);
                var (union, noVariants) = SubjectTypingOf(
                    match.Subject, site.Scope, site.Types, site.BoundTypes,
                    analysis, symbols, moduleLookup, consumingModule, injectionScope);
                if (union is null)
                {
                    // The subject types to no union. Where it is a CALLBACK
                    // parameter the call could not type, that is a decision and
                    // not a gap, so a variant arm over it is refused rather than
                    // lowered verbatim (TRULIC2124).
                    CheckUntypedCallback(match, site, diagnostics);
                    if (noVariants is not null && !MayReject(match.Subject, site, analysis, symbols, functions, conversions))
                    {
                        var isOption = analysis.ResolveBaseType(noVariants)?.Base.Identity
                            is BoundTypeIdentity.BuiltIn { Name: "Option" };
                        foreach (var arm in match.Arms)
                        {
                            if (isOption)
                                CheckQualifiedRejection(arm.Pattern, analysis, diagnostics);
                            CheckBareName(
                                arm.Pattern, noVariants, match.Subject, Site.MatchArm, analysis, symbols, diagnostics, cause);
                            // An `Option` subject: a variant in its `Some(…)` payload answers to
                            // the type argument, as one in a variant payload answers to the field.
                            CheckSubPattern(
                                arm.Pattern, noVariants,
                                $"the payload of match subject '{TransitionAnalyzer.DescribeSubject(match.Subject)}'",
                                symbols, analysis, injectionScope, Site.MatchArm, diagnostics, site.Binders,
                                nested: false, cause);
                        }
                    }
                    return;
                }
                var subjectText =
                    $"match subject '{TransitionAnalyzer.DescribeSubject(match.Subject)}'";
                foreach (var arm in match.Arms)
                    CheckPattern(
                        arm.Pattern, union, subjectText, symbols, analysis, injectionScope,
                        Site.MatchArm, diagnostics, site.Binders, cause);
                return;
            }

            case TableExpr table:
            {
                // Each input var is its own subject: column i's patterns answer
                // to column i's union, never to a neighbour's.
                // A column is a name, never a call, so no column can reject.
                var columns = table.InputVars
                    .Select(v => (
                        Subject: v,
                        Typing: SubjectTypingOf(
                            v, site.Scope, site.Types, site.BoundTypes,
                            analysis, symbols, moduleLookup, consumingModule, injectionScope)))
                    .ToList();
                var columnSubjects = table.InputVars
                    .Select(v => ValuePathSubjectOf(
                        v, site, analysis, symbols, functions, conversions, injectionScope))
                    .ToList();
                foreach (var row in table.Rows)
                {
                    var width = Math.Min(row.Patterns.Count, columns.Count);
                    for (var col = 0; col < width; col++)
                        CheckValuePaths(
                            row.Patterns[col], columns[col].Subject, columnSubjects[col], site.Binders, analysis,
                            symbols, injectionScope, Site.TableRow, diagnostics);
                    for (var col = 0; col < width; col++)
                    {
                        if (columns[col].Typing.Union is { } union)
                            CheckPattern(
                                row.Patterns[col], union,
                                $"table input '{TransitionAnalyzer.DescribeSubject(columns[col].Subject)}'",
                                symbols, analysis, injectionScope, Site.TableRow, diagnostics, site.Binders);
                        else if (columns[col].Typing.NoVariants is { } noVariants)
                        {
                            CheckBareName(
                                row.Patterns[col], noVariants, columns[col].Subject, Site.TableRow, analysis,
                                symbols, diagnostics);
                            CheckSubPattern(
                                row.Patterns[col], noVariants,
                                $"the payload of table input '{TransitionAnalyzer.DescribeSubject(columns[col].Subject)}'",
                                symbols, analysis, injectionScope, Site.TableRow, diagnostics, site.Binders,
                                nested: false);
                        }
                    }
                }
                return;
            }
        }
    }

    private static void CheckQualifiedRejection(
        AstNode pattern, ModuleAnalysis analysis, List<Diagnostic> diagnostics)
    {
        if (ExpressionTypes.CaseOf(pattern) is not QualifiedIdentifierExpr head)
            return;

        var isRejection = analysis.Typed.SymbolOf(head) switch
        {
            Symbol.Variant variant => analysis.ResolvedDeclarationOf(variant.Owner)?.Declaration is ErrorDecl,
            Symbol.Member { Owner: null, ExampleOwner: null } =>
                analysis.BindPatternQualifier(head) is { } owner
                && analysis.DeclaresInlineRejection(owner, head.Parts[^1]),
            _ => false,
        };
        if (isRejection)
            diagnostics.Add(new Diagnostic(
                DiagnosticCodes.ForeignUnionVariantPattern,
                $"Pattern '{string.Join(".", head.Parts)}' names a rejection that this match does not handle. "
                + "The arm can never match.",
                DiagnosticSeverity.Error, head.Location));
    }

    /// <summary>
    /// The subject TRULIC2131 judges a pattern against: the binder's bound type
    /// of the subject expression, so an intrinsic result, an alias whose base an
    /// import hides and an <c>Option</c>'s type argument all type. A subject
    /// that may be a rejecting call declines (<see cref="MayReject"/>),
    /// because its arms may name the rejection kinds (language reference §4.2).
    /// </summary>
    private static DeclaredTypeSubject? ValuePathSubjectOf(
        AstNode subjectExpr,
        BoundSite site,
        ModuleAnalysis analysis,
        SymbolTable symbols,
        IReadOnlyDictionary<string, FunctionDecl> functions,
        IReadOnlyDictionary<CallExpr, TemporalMembers.Member> conversions,
        VariantDomains.InjectionScope injectionScope) =>
        !MayReject(subjectExpr, site, analysis, symbols, functions, conversions)
        && ExpressionTypes.Read(
            subjectExpr, site.Scope, site.Types, site.BoundTypes, analysis) is { } bound
            ? DeclaredTypeSubjects.ResolveBound(bound, analysis, injectionScope)
            : null;

    /// <summary>
    /// Refuse a qualified name at a pattern position whose subject has no
    /// variants (TRULIC2131). The positions and their types are the typing
    /// pass's (<see cref="PatternPositions"/>): the subject itself, each
    /// payload a variant pattern destructures, and a <c>Some(…)</c> payload. A
    /// position is judged only where its type is positively a built-in scalar or
    /// a declared shape or entity, so an untyped subject, a type parameter and a
    /// generic type decline. A comparison's operand is a value and not a
    /// pattern; this rule does not read it.
    /// </summary>
    private static void CheckValuePaths(
        AstNode pattern,
        AstNode subjectExpr,
        DeclaredTypeSubject? subject,
        ISet<string> binders,
        ModuleAnalysis analysis,
        SymbolTable symbols,
        VariantDomains.InjectionScope injectionScope,
        Site where,
        List<Diagnostic> diagnostics,
        CallCause? cause = null)
    {
        if (subject is null)
            return;
        pattern = ExpressionTypes.CaseOf(pattern);
        var positions = new List<PatternPosition>();
        if (QualifiedCaseHead(pattern, analysis) is not null)
            positions.Add(new PatternPosition(pattern, subject.Bound, null));
        Gather(pattern, subject.Bound, null);

        // A qualified case with a payload is a position of its own, and the
        // walk still descends below it where its head agrees with the slot: a
        // payload under a case of the subject's own union is a position too.
        void Gather(AstNode node, BoundType? slot, string? describes)
        {
            var found = new List<PatternPosition>();
            PatternPositions.Collect(
                node, slot, describes, analysis,
                n => n is QualifiedIdentifierExpr or MemberAccessExpr or BinaryExpr or LiteralExpr or IdentifierExpr
                    || !ReferenceEquals(n, node) && QualifiedCaseHead(n, analysis) is not null,
                found);
            foreach (var at in found)
            {
                positions.Add(at);
                if (QualifiedCaseHead(at.Node, analysis) is not null)
                    Gather(at.Node, at.Slot, at.Describes);
            }
        }

        foreach (var at in positions)
        {
            var slot = new Slot(
                at.Node,
                ReferenceEquals(at.Node, pattern) ? subject
                : at.Slot is { } held ? DeclaredTypeSubjects.ResolveBound(held, analysis, injectionScope)
                : null,
                at.Describes);
            if (slot.Node is QualifiedIdentifierExpr ambiguous
                && !binders.Contains(ambiguous.Parts[0])
                && analysis.HasTwoExampleRoots(ambiguous.Parts))
                continue;
            // An enum member through a holder has its own refusal, the one
            // mistake (UndefinedReferenceAnalyzer, TRULIC2002).
            if (slot.Node is QualifiedIdentifierExpr holder
                && analysis.EnumReadThroughAHolder(holder.Parts, at.Slot ?? analysis.Typed.PatternSlotOf(holder)) is not null)
                continue;
            if (slot.Node is LiteralExpr literal)
            {
                ReportLiteralOverAggregate(literal, slot, pattern, subjectExpr, where, diagnostics);
                continue;
            }
            // A member a case's value lacks is the member rule's, the one
            // mistake (UndefinedReferenceAnalyzer, TRULIC2123).
            if (slot.Node is QualifiedIdentifierExpr reads
                && analysis.Typed.SymbolOf(reads) is not Binding.Symbol.Variant
                && analysis.CaseMemberReadOf(reads.Parts) is { Lacks: not null })
                continue;
            var (text, isValue) = slot.Node switch
            {
                QualifiedIdentifierExpr qualified => (
                    string.Join(".", qualified.Parts),
                    IsValuePath(qualified, binders, analysis, injectionScope)),
                MemberAccessExpr member when MemberPathText(member, binders) is { } memberText => (memberText, true),
                CallExpr or ConstructExpr => (QualifiedCaseHead(slot.Node, analysis), false),
                _ => ((string?)null, false),
            };
            if (text is null) continue;
            var atTopLevel = ReferenceEquals(slot.Node, pattern);
            var position = atTopLevel
                ? $"the {SubjectNounOf(where)} "
                  + $"'{TransitionAnalyzer.DescribeSubject(subjectExpr)}'"
                : $"the pattern position '{slot.Describes}'";

            // A union or an enum: a qualified name there is a variant, which
            // TRULIC2098 and TRULIC2100 judge, unless it is a value path.
            if (slot.Subject?.Identity is { HasVariants: true, UnionName: { } union } && isValue)
            {
                var forms = atTopLevel
                    ? $"a variant of '{union}' or `_`"
                    : $"a name that binds it, a variant of '{union}' or `_`";
                diagnostics.Add(new Diagnostic(
                    DiagnosticCodes.QualifiedPatternOverNonUnion,
                    $"Pattern '{text}' is a value, not a variant of {position}, whose "
                    + $"type '{union}' has variants. A pattern over a value of type '{union}' is {forms}; "
                    + "compare with a value in an `if` instead.",
                    DiagnosticSeverity.Error,
                    slot.Node.Location));
                continue;
            }

            if (slot.Subject is not { Identity: { HasVariants: false, TerminalTypeName: { } type } } typed)
                continue;
            if (RemedyFor(type, typed.Terminal, atTopLevel) is not { } remedy) continue;

            // No program can write the entry type, so the message describes it (#1126).
            var (subjectType, over) = typed.Bound is { } bound && MapEntry.Describe(bound, '\'') is { } entry
                ? ($"which is {entry} and", "an entry")
                : ($"whose type '{type}'", $"a value of type '{type}'");
            diagnostics.Add(new Diagnostic(
                DiagnosticCodes.QualifiedPatternOverNonUnion,
                $"Pattern '{text}' is not a variant of {position}, {subjectType} has no variants. "
                + (cause?.For(slot.Node, analysis) is { } why
                    ? why
                    : $"A pattern over {over} is {remedy}; compare with a value in an `if` instead."),
                DiagnosticSeverity.Error,
                slot.Node.Location));
        }
    }

    /// <summary>
    /// A literal at a position whose type is a shape, an entity or a map's
    /// entry can never match, and the host refuses its case label
    /// (TRULIC2101). A position of a built-in scalar is
    /// <c>TransitionAnalyzer</c>'s, which reads the scalar classes.
    /// </summary>
    private static void ReportLiteralOverAggregate(
        LiteralExpr literal,
        Slot slot,
        AstNode pattern,
        AstNode subjectExpr,
        Site where,
        List<Diagnostic> diagnostics)
    {
        if (slot.Subject is not { Identity: { HasVariants: false, TerminalTypeName: { } type }, Terminal: TerminalKind.Aggregate } typed)
            return;
        // A declaration that takes a built-in name is already TRULIC2003.
        if (SymbolTable.AllBuiltInTypeNames(includeErrorTypes: true).Contains(type, StringComparer.Ordinal)) return;
        var atTopLevel = ReferenceEquals(slot.Node, pattern);
        if (RemedyFor(type, typed.Terminal, atTopLevel) is not { } remedy) return;
        var position = atTopLevel
            ? $"the {SubjectNounOf(where)} "
              + $"'{TransitionAnalyzer.DescribeSubject(subjectExpr)}'"
            : $"the pattern position '{slot.Describes}'";
        var (subjectType, over) = typed.Bound is { } bound && MapEntry.Describe(bound, '\'') is { } entry
            ? ($"is {entry}", "an entry")
            : ($"has type '{type}'", $"a value of type '{type}'");
        diagnostics.Add(new Diagnostic(
            DiagnosticCodes.LiteralPatternTypeMismatch,
            $"Pattern '{literal.RawValue}' is {TypeProse.ArticleFor(literal.Kind.ToString()) ?? "a"} {literal.Kind} literal, and {position} {subjectType}, "
            + $"which no literal spells, so the {NounOf(where)} can never match. "
            + $"A pattern over {over} is {remedy}; compare with a value in an `if` instead.",
            DiagnosticSeverity.Error,
            literal.Location));
    }

    /// <summary>The text of a member path rooted at a name bound at the match,
    /// such as <c>h.St</c> over a parameter <c>h</c>, or null for any other
    /// member access.</summary>
    private static string? MemberPathText(MemberAccessExpr member, ISet<string> binders) =>
        member.Object switch
        {
            IdentifierExpr root when binders.Contains(root.Name) => $"{root.Name}.{member.MemberName}",
            MemberAccessExpr inner when MemberPathText(inner, binders) is { } prefix =>
                $"{prefix}.{member.MemberName}",
            _ => null,
        };

    /// <summary>A path that is a value, which no union declares as a variant:
    /// one rooted at a declared example (<c>Holder.Sample.Count</c>), one that
    /// reads a member off a case (<c>Color.Red.Text</c>), or one rooted at a
    /// name bound at the match, such as a parameter or a <c>let</c>
    /// (<c>h.St</c>, #1130). A path whose qualifier names a union or an enum
    /// is that union's variant even under a value of the same name, as the
    /// rewriter reads it, and TRULIC2098 and TRULIC2100 judge it.</summary>
    private static bool IsValuePath(
        QualifiedIdentifierExpr path,
        ISet<string> binders,
        ModuleAnalysis analysis,
        VariantDomains.InjectionScope injectionScope) =>
        path.Parts.Count >= 2
        && (analysis.ExampleRoot(path.Parts) is not null
            || analysis.Typed.SymbolOf(path) is not Binding.Symbol.Variant && analysis.CaseMemberReadOf(path.Parts) is not null
            || binders.Contains(path.Parts[0])
            && (analysis.BindPatternQualifier(path) is not { } qualifier
                || analysis.VariantDomainOf(qualifier, injectionScope) is null));

    /// <summary>The patterns a value of <paramref name="typeName"/> takes, when
    /// the type positively has no variants: a built-in scalar, whose literal and
    /// comparison remedies are <c>MatchPatternPolicy.RemediesFor</c>'s, or a
    /// shape or entity. A payload position also binds a name; the top level of
    /// an arm does not. Null for every other type.</summary>
    private static string? RemedyFor(string typeName, TerminalKind kind, bool atTopLevel)
    {
        var forms = new List<string>();
        if (!atTopLevel) forms.Add("a name that binds it");
        if (kind == TerminalKind.BuiltInScalar)
        {
            switch (MatchPatternPolicy.MatchPatternPolicyFunctions.RemediesFor(
                MatchPatternPolicy.MatchPatternPolicyFunctions.ClassOfType(typeName)))
            {
                case MatchPatternPolicy.LiteralRemedy.Variants.LiteralOrComparison:
                    forms.Add("a literal");
                    forms.Add("a comparison");
                    break;
                case MatchPatternPolicy.LiteralRemedy.Variants.LiteralOnly:
                    forms.Add("a literal");
                    break;
            }
        }
        else if (kind != TerminalKind.Aggregate)
        {
            return null;
        }
        forms.Add("`_`");
        return forms.Count == 1
            ? "only `_`"
            : string.Join(", ", forms.Take(forms.Count - 1)) + " or " + forms[forms.Count - 1];
    }

    /// <summary>
    /// Refuse a variant arm whose subject is a callback lambda parameter the
    /// call could not type (TRULIC2124).
    /// </summary>
    /// <remarks>
    /// <para>The predicate is <see cref="BoundSite.UntypedCallbacks"/> and
    /// nothing wider. A <c>let</c> can never enter that set — only the binder's
    /// lambda walk adds to it — so a <c>let</c> over an untypeable initializer
    /// stays silent BY CONSTRUCTION rather than by a list of exceptions. An
    /// earlier attempt used "bound and untyped", which fired on such a
    /// <c>let</c>.</para>
    /// <para>The grammar says the same thing one step earlier, which is the
    /// complete answer to "could a <c>let</c> ever shadow a name already in the
    /// set". It could not: a lambda body is an EXPRESSION. A block-bodied
    /// lambda does not parse (TRULIC1001), and a block-bodied arm in expression
    /// position is refused (TRULIC2050), so there is no position inside a
    /// lambda body where a <c>let</c> can be written.</para>
    /// <para>Why a callback parameter is different from every other untypeable
    /// subject: the call is what supplies the type, and a call over an untyped
    /// receiver supplies none. Nothing further out can close it, so silence
    /// would only postpone the same CS0103. A callback over a typed <c>Map</c>
    /// receives an entry (#1103), and TRULIC2100 judges a variant arm over
    /// it.</para>
    /// <para>Only a BARE name fires it. Trulic has no identifier BINDING
    /// pattern — the non-variant arm grammar is the wildcard, a literal and a
    /// comparison — so a bare name in a pattern IS a variant reference. A
    /// wildcard or literal arm over the same subject lowers, and stays silent.</para>
    /// </remarks>
    private static void CheckUntypedCallback(
        MatchExpr match,
        BoundSite site,
        List<Diagnostic> diagnostics)
    {
        if (match.Subject is not IdentifierExpr subject) return;
        if (!site.UntypedCallbacks.Contains(subject.Name)) return;

        foreach (var arm in match.Arms)
        {
            if (BareVariantName(arm.Pattern) is not { } variant) continue;
            diagnostics.Add(new Diagnostic(
                DiagnosticCodes.VariantPatternOverUntypedCallback,
                $"Match arm names variant '{variant}', but '{subject.Name}' is a callback parameter "
                + "with no Trulic type: nothing types the receiver of its call, so the arm answers "
                + "to no union.",
                DiagnosticSeverity.Error,
                arm.Pattern.Location));
        }
    }

    /// <summary>The bare variant name a pattern writes, or null when the
    /// pattern is not one — a wildcard, a literal, a comparison, or an
    /// already-qualified variant, which answers to its own union.</summary>
    private static string? BareVariantName(AstNode pattern) => ExpressionTypes.CaseOf(pattern) switch
    {
        IdentifierExpr id when !ExpressionTypes.IsValueName(id.Name) => id.Name,
        CallExpr { Target: IdentifierExpr head } when !ExpressionTypes.IsValueName(head.Name) => head.Name,
        _ => null,
    };

    /// <summary>A position of a pattern with the subject its value denotes,
    /// read from the typed table (<see cref="PatternPositions"/>).</summary>
    private readonly record struct Slot(AstNode Node, DeclaredTypeSubject? Subject, string? Describes);

    /// <summary>The construct the pattern sits in — vocabulary for the message.</summary>
    private enum Site
    {
        MatchArm,
        TableRow,
        /// <summary>An arrow's source (#744, D16).</summary>
        Source,
        /// <summary>A fact's head (#744, D16).</summary>
        Head,
    }

    /// <summary>What the pattern is, in the message: the arm, the row, the
    /// source or the head that can never match.</summary>
    private static string NounOf(Site site) => site switch
    {
        Site.MatchArm => "arm",
        Site.TableRow => "row",
        Site.Source => "source",
        _ => "head",
    };

    /// <summary>What the pattern matches, in the message.</summary>
    private static string SubjectNounOf(Site site) => site switch
    {
        Site.MatchArm => "match subject",
        Site.TableRow => "table input",
        Site.Source => "state",
        _ => "fact",
    };

    /// <summary>
    /// The union a subject expression denotes, or null when it does not
    /// positively type to one. Typing is the binder's
    /// (<see cref="ExpressionTypes.Read"/>); turning its resolved
    /// identity into a variant domain is <c>ModuleAnalysis.VariantDomainOf</c>'s,
    /// so the effective error variants (with the extern faults) are the
    /// same set the exhaustiveness tier sees.
    /// A refined alias over a union resolves THROUGH its chain to that union,
    /// via the shared walk <see cref="VariantDomains.ResolveThroughAliases"/> —
    /// the alias renames the union, so its subject admits exactly that union's
    /// variants, and the pattern rule follows the VALUE rule (TRULIC2099).
    /// <para>
    /// <c>includeErrorTypes</c> matches the exhaustiveness tier's own strategy-1
    /// lookup so a built-in error subject (<c>ExternFault</c>) is admitted. It
    /// happens to be unobservable today — <c>ExternFault</c> is also in the
    /// built-in TYPE set — so a mutant flipping it survives; it is kept because
    /// a future built-in error name that is not also a type would otherwise be
    /// skipped silently.
    /// </para>
    /// </summary>
    private static VariantDomain? SubjectUnionOf(
        AstNode subject,
        IReadOnlyDictionary<string, string> scope,
        IReadOnlyDictionary<string, TypeRef> types,
        IReadOnlyDictionary<string, BoundType> boundTypes,
        ModuleAnalysis analysis,
        SymbolTable symbols,
        IReadOnlyDictionary<string, ModuleDecl> moduleLookup,
        string consumingModule,
        VariantDomains.InjectionScope injectionScope) =>
        SubjectTypingOf(
            subject, scope, types, boundTypes, analysis, symbols, moduleLookup, consumingModule,
            injectionScope).Union;

    /// <summary>
    /// <see cref="SubjectUnionOf"/>, together with the subject's bound type when
    /// that type positively declares no variants: its alias chain ends at a
    /// built-in that is no variant domain, or at a declared shape or entity. A
    /// type parameter, a trait, or a type the binder cannot follow is neither,
    /// so both halves are null. A <c>Result</c> is neither too: its arms may
    /// name the rejection kinds of its error union.
    /// </summary>
    private static (VariantDomain? Union, BoundType? NoVariants) SubjectTypingOf(
        AstNode subject,
        IReadOnlyDictionary<string, string> scope,
        IReadOnlyDictionary<string, TypeRef> types,
        IReadOnlyDictionary<string, BoundType> boundTypes,
        ModuleAnalysis analysis,
        SymbolTable symbols,
        IReadOnlyDictionary<string, ModuleDecl> moduleLookup,
        string consumingModule,
        VariantDomains.InjectionScope injectionScope)
    {
        var bound = ExpressionTypes.Read(
            subject, scope, types, boundTypes, analysis);
        if (bound is not null)
        {
            var domain = analysis.VariantDomainOf(bound, injectionScope);
            if (domain is not null)
                return (domain, null);
            var resolved = analysis.ResolveBaseType(bound)?.Base;
            var declaresNoVariants = resolved?.Identity switch
            {
                BoundTypeIdentity.BuiltIn { Name: "Result" } => false,
                BoundTypeIdentity.BuiltIn => true,
                BoundTypeIdentity.Declared =>
                    analysis.DeclarationOf(resolved)?.Declaration is ShapeDecl or EntityDecl,
                _ => false,
            };
            return (null, declaresNoVariants ? bound : null);
        }
        if (ExpressionTypes.OwnsBoundResult(subject, scope))
            return (null, null);

        var declared = ExpressionTypes.TypeNameOf(subject, scope, analysis);
        return declared is null
            ? (null, null)
            : (VariantDomains.DomainThroughAliases(
                declared, symbols, moduleLookup, consumingModule), null);
    }

    /// <summary>Whether a call is a member call: its target is a member access,
    /// or a dotted name whose head is a value.</summary>
    private static bool IsMemberCall(AstNode subject, IReadOnlyDictionary<string, string> scope) =>
        subject is CallExpr { Target: MemberAccessExpr }
        || subject is CallExpr { Target: QualifiedIdentifierExpr { Parts.Count: >= 2 } path }
            && scope.ContainsKey(path.Parts[0]);

    /// <summary>
    /// Whether a match subject may be a call that rejects. A subject that is not
    /// the handling form (an alias construction, or a call the rewriter could not
    /// resolve) then declines, because its arms may name rejection kinds while the
    /// binder types the call by its success type. The answer comes from the two owners the rejection
    /// call graph reads: <see cref="RejectionSites"/> for a function, and
    /// <see cref="TemporalRejectionSites"/> for a member call, so an intrinsic or
    /// temporal member that does not reject is judged and <c>day.plus(span)</c> is
    /// not. A call that names no function and no member, such as an alias
    /// construction, declines. A call of a function that rejects declines
    /// unless the typing pass reads it as its success value, which it does for
    /// a call that is no handling form (<see cref="RejectionSites.WhyNoHandlingForm"/>).
    /// </summary>
    internal static bool MayReject(
        AstNode subject,
        BoundSite site,
        ModuleAnalysis analysis,
        SymbolTable symbols,
        IReadOnlyDictionary<string, FunctionDecl> functions,
        IReadOnlyDictionary<CallExpr, TemporalMembers.Member> conversions)
    {
        if (subject is not (CallExpr or ItExpr))
            return false;
        if (subject is CallExpr call && IsMemberCall(call, site.Scope))
            return conversions.ContainsKey(call);
        var (qualifier, name) = CalleeNameOf(subject, analysis, functions);
        return name is null
            || RejectionSites.ResolveCallee(qualifier, name, symbols, functions) is not { } callee
            || ExternContracts.GetEffectiveRejects(callee) is not null
               && !(ExpressionTypes.Read(subject, site.Scope, site.Types, site.BoundTypes, analysis) is { } read
                    && analysis.ResolveBaseType(read)?.Base.Identity is not BoundTypeIdentity.BuiltIn { Name: "Result" });
    }

    /// <summary>
    /// Why a refused pattern under a <c>match</c> subject cannot handle a
    /// rejection: the subject calls a function that rejects and is no handling
    /// form (<see cref="RejectionSites.WhyNoHandlingForm"/>), so its rejection
    /// propagates. <see cref="Owners"/> are the error domains the callee's
    /// clause names, read in the callee's module.
    /// </summary>
    private sealed record CallCause(string Text, IReadOnlyList<VariantDomain> Owners)
    {
        /// <summary>The cause of a call that is no handling form; null for
        /// any other subject.</summary>
        public static CallCause? Of(
            AstNode subject,
            IReadOnlyDictionary<string, string> scope,
            SymbolTable symbols,
            IReadOnlyDictionary<string, FunctionDecl> functions,
            ModuleAnalysis analysis)
        {
            if (subject is not (CallExpr or ItExpr) || IsMemberCall(subject, scope))
                return null;
            var (qualifier, name) = CalleeNameOf(subject, analysis, functions);
            if (name is null
                || RejectionSites.ResolveCallee(qualifier, name, symbols, functions, out var declaring) is not { } callee
                || declaring is null || analysis.DomainsOfModule(declaring) is not { } calleeScope
                || RejectionSites.Describe(RejectionSites.WhyNoHandlingForm(
                    callee, analysis.CallEmits(subject is CallExpr { Target: not ItExpr } called
                        ? called.Target : new IdentifierExpr(name, subject.Location)), calleeScope)) is not { } reason)
                return null;
            var written = qualifier is null ? name : qualifier + "." + name;
            return new CallCause(
                char.ToUpperInvariant(reason[0]) + reason[1..]
                + $", so the rejection of '{written}' propagates and the arms see its success value; remove the arm.",
                RejectionChannels.Of(callee, calleeScope).Groups);
        }

        /// <summary>
        /// The sentence, where <paramref name="pattern"/> names a member of one
        /// of the owners: a qualified head by the owner the binder resolves
        /// its qualifier to (the variant the typing pass recorded, or the type
        /// a brace head's qualifier binds), a bare name by an owner declaring
        /// it. Null for a pattern that names no rejection of the callee, whose
        /// refusal keeps the advice for its position's type.
        /// </summary>
        public string? For(AstNode pattern, ModuleAnalysis analysis)
        {
            pattern = ExpressionTypes.CaseOf(pattern);
            if (MatchArmSubsumption.VariantName(pattern) is not { } member)
                return null;
            var head = pattern is CallExpr call ? call.Target : pattern;
            BoundType? owner;
            switch (head)
            {
                case QualifiedIdentifierExpr qualified:
                    owner = analysis.Typed.SymbolOf(qualified) is Symbol.Variant variant ? variant.Owner : null;
                    break;
                case ConstructExpr { Bare: false } construct when construct.Type.Name.LastIndexOf('.') is var dot and > 0:
                    owner = analysis.ConstructType(
                        new TypeRef(construct.Type.Name[..dot], [], construct.Type.Location));
                    break;
                default:
                    return Owners.Any(o => o.Declares(member)) ? Text : null;
            }
            return owner is not null
                && analysis.VariantDomainOf(owner, analysis.VariantInjectionScope()) is { } domain
                && Owners.Any(o => string.Equals(o.Name, domain.Name, StringComparison.Ordinal)
                    && string.Equals(o.DeclaringModule, domain.DeclaringModule, StringComparison.Ordinal))
                    ? Text
                    : null;
        }
    }

    private static (string? Qualifier, string? Name) CalleeNameOf(
        AstNode subject, ModuleAnalysis analysis, IReadOnlyDictionary<string, FunctionDecl> functions)
    {
        var target = subject is CallExpr call ? call.Target : subject;
        var underTest = target is ItExpr && analysis.Typed.SymbolOf(target) is Symbol.Declaration declaration
            && functions.TryGetValue(declaration.Name, out var function) ? function : null;
        if (SubjectApplicationLowerer.AppliedFunction(subject, underTest) is { } applied)
            return (null, applied.Name);
        return target switch
        {
            IdentifierExpr id => (null, id.Name),
            QualifiedIdentifierExpr { Parts.Count: >= 2 } path =>
                (string.Join(".", path.Parts.Take(path.Parts.Count - 1)), path.Parts[path.Parts.Count - 1]),
            _ => (null, null),
        };
    }

    /// <summary>
    /// The qualified head of a case written with a payload, <c>E.Bad(w)</c>
    /// or <c>E.Bad { Why: w }</c>, as written; null for any other node. A
    /// call head counts when the typing pass resolved it to a variant. A brace
    /// head counts when it names no type and its qualifier binds a type whose
    /// variants hold its last segment (through an alias, as <c>Alias.Bad</c>
    /// over <c>type Alias: E</c>), so neither a shape destructure nor a head
    /// that names nothing (<c>TRULIC2001</c>'s) is one.
    /// </summary>
    private static string? QualifiedCaseHead(AstNode node, ModuleAnalysis analysis) => node switch
    {
        CallExpr { Target: QualifiedIdentifierExpr target }
            when analysis.Typed.SymbolOf(target) is Symbol.Variant => string.Join(".", target.Parts),
        ConstructExpr { Bare: false } construct
            when construct.Type.Name.LastIndexOf('.') is var dot and > 0
                 && analysis.ConstructType(construct.Type) is null
                 && analysis.ConstructType(new TypeRef(construct.Type.Name[..dot], [], construct.Type.Location))
                     is { } owner
                 && analysis.VariantDomainOf(owner, analysis.VariantInjectionScope()) is { } domain
                 && domain.Declares(construct.Type.Name[(dot + 1)..]) =>
            construct.Type.Name,
        _ => null,
    };

    /// <summary>Whether a brace pattern's bare head names no type and some
    /// visible union declares it, so it is a case (<c>Bad { Why: w }</c>) and
    /// neither a destructure nor an undefined type.</summary>
    private static bool BraceCaseHead(ConstructExpr construct, ModuleAnalysis analysis, SymbolTable symbols) =>
        !construct.Bare && construct.Type.Name.Length > 0 && !construct.Type.Name.Contains('.')
        && analysis.ConstructType(construct.Type) is null
        && UnionsDeclaring(construct.Type.Name, symbols).Count > 0;

    /// <summary>The visible unions that declare <paramref name="member"/>, by name.</summary>
    private static SortedSet<string> UnionsDeclaring(string member, SymbolTable symbols)
    {
        var owners = new SortedSet<string>(StringComparer.Ordinal);
        foreach (var entry in symbols.AllTypes)
            if (VariantDomains.DomainOf(entry, symbols) is { } owner && owner.Declares(member))
                owners.Add(owner.Name);
        return owners;
    }

    /// <summary>
    /// Refuses a case at the top of a pattern over a subject whose type
    /// declares no variants (#674, #1241 D16). A PascalCase name is a case,
    /// and the subject has none, so the arm can never match: a name another
    /// union declares is <c>TRULIC2098</c>, and one nothing declares is
    /// <c>TRULIC2100</c>. A lowercase name binds and is not judged here.
    /// </summary>
    private static void CheckBareName(
        AstNode pattern,
        BoundType subjectType,
        AstNode subject,
        Site site,
        ModuleAnalysis analysis,
        SymbolTable symbols,
        List<Diagnostic> diagnostics,
        CallCause? cause = null)
    {
        var subjectNoun = SubjectNounOf(site);
        CheckBareName(
            pattern, subjectType, subjectNoun, $"{subjectNoun} '{TransitionAnalyzer.DescribeSubject(subject)}'",
            site, analysis, symbols, diagnostics, cause);
    }

    /// <summary>The same refusal at any position: <paramref name="described"/>
    /// names the position (<c>match subject 'n'</c>, <c>payload field 'V' of
    /// 'Gold'</c>) and <paramref name="subjectNoun"/> what it is.
    /// <paramref name="cause"/> replaces the remedy where the subject is a
    /// call no match handles and the pattern names one of its rejections
    /// (<see cref="CallCause"/>).</summary>
    private static void CheckBareName(
        AstNode pattern,
        BoundType subjectType,
        string subjectNoun,
        string described,
        Site site,
        ModuleAnalysis analysis,
        SymbolTable symbols,
        List<Diagnostic> diagnostics,
        CallCause? cause = null)
    {
        var matched = ExpressionTypes.CaseOf(pattern);
        var siteNoun = NounOf(site);
        var subjectText = $"{described} {MapEntry.TypeClause(subjectType, '\'')}";

        // `Some(…)` and `None` are the cases of an Option, and of nothing else.
        if (matched is SomeExpr or NoneExpr)
        {
            if (analysis.ResolveBaseType(subjectType)?.Base.Identity is BoundTypeIdentity.BuiltIn { Name: "Option" })
                return;
            diagnostics.Add(new Diagnostic(
                DiagnosticCodes.UnknownVariantPattern,
                $"Pattern '{TransitionAnalyzer.DescribeSubject(matched)}' is a case of 'Option', and {subjectText}, "
                + $"which is not an Option. The {siteNoun} can never match; bind the value with a lowercase name "
                + "such as `v`, or write `_`.",
                DiagnosticSeverity.Error,
                matched.Location));
            return;
        }

        // A case with a payload names its case by its head; a brace head
        // that names no type is a case too.
        var head = matched switch
        {
            CallExpr { Target: IdentifierExpr target } => target,
            ConstructExpr construct when BraceCaseHead(construct, analysis, symbols) =>
                new IdentifierExpr(construct.Type.Name, construct.Type.Location),
            _ => matched,
        };
        if (head is not IdentifierExpr { Name: not "_" } name
            || ExpressionTypes.IsValueName(name.Name))
            return;
        var baseName = analysis.ResolveBaseType(subjectType)?.Base.Identity switch
        {
            BoundTypeIdentity.Declared declared => declared.Name,
            BoundTypeIdentity.BuiltIn builtIn => builtIn.Name,
            _ => null,
        };
        var owners = UnionsDeclaring(name.Name, symbols);
        // A call of a function or of a built-in type's constructor is a value
        // the pattern would compare with, and the typing pass refuses it as
        // no constant (TRULIC2158), which says more than "no case".
        if (owners.Count == 0 && matched is CallExpr
            && (analysis.FunctionsByName.ContainsKey(name.Name)
                || SymbolTable.IsBuiltInTypeName(name.Name)))
            return;
        var binding = char.ToLowerInvariant(name.Name[0]) + name.Name[1..];
        if (string.Equals(name.Name, subjectType.Type.Name, StringComparison.Ordinal)
            || string.Equals(name.Name, baseName, StringComparison.Ordinal))
        {
            diagnostics.Add(new Diagnostic(
                DiagnosticCodes.UnknownVariantPattern,
                $"Pattern '{name.Name}' names the type of the {subjectNoun}, not a case: {subjectText}. "
                + $"Write `_` to match every value, or a lowercase name such as `{binding}` to bind it.",
                DiagnosticSeverity.Error,
                name.Location));
            return;
        }

        // Another type's name is no case either: a bare type is not a
        // pattern (D16), and "names nothing" would be false about it.
        if (owners.Count == 0 && symbols.ResolveType(name.Name, includeErrorTypes: true) is not null)
        {
            diagnostics.Add(new Diagnostic(
                DiagnosticCodes.UnknownVariantPattern,
                $"Pattern '{name.Name}' names a type, not a case: {subjectText}, which declares no variants. "
                + $"A bare type is no pattern, so the {siteNoun} can never match; write `_`, or a lowercase "
                + $"name such as `{binding}` to bind the value.",
                DiagnosticSeverity.Error,
                name.Location));
            return;
        }
        diagnostics.Add(owners.Count > 0
            ? new Diagnostic(
                DiagnosticCodes.ForeignUnionVariantPattern,
                $"Pattern '{name.Name}' is a variant of {string.Join(" or ", owners.Select(o => $"'{o}'"))}, "
                + $"and {subjectText}, which declares no variants. The {siteNoun} can never match"
                + (cause?.For(matched, analysis) is { } why
                    ? $". {why}"
                    : $"; write `_`, a literal, a comparison, or a lowercase name such as `{binding}` to bind the value."),
                DiagnosticSeverity.Error,
                name.Location)
            : new Diagnostic(
                DiagnosticCodes.UnknownVariantPattern,
                $"Pattern '{name.Name}' names nothing: no union declares '{name.Name}', and {subjectText}, "
                + $"which declares no variants. A PascalCase name in a pattern is a case, so the {siteNoun} can "
                + $"never match; check the spelling, or write a lowercase name such as `{binding}` to bind the value.",
                DiagnosticSeverity.Error,
                name.Location));
    }

    private static void CheckPattern(
        AstNode pattern,
        VariantDomain subjectUnion,
        string subjectText,
        SymbolTable symbols,
        ModuleAnalysis analysis,
        VariantDomains.InjectionScope injectionScope,
        Site site,
        List<Diagnostic> diagnostics,
        ISet<string> binders,
        CallCause? cause = null)
    {
        // Wildcards, literals, and comparison patterns name no variant. The
        // early return is a clarity guard rather than a behavioural one: without
        // it the owner lookup below simply finds nothing for a null name, so a
        // mutant removing it is equivalent.
        pattern = ExpressionTypes.CaseOf(pattern);
        var variant = MatchArmSubsumption.VariantName(pattern);
        // A destructure with no head names no case; the typing pass refuses
        // a field the union does not hold (TRULIC2123).
        if (variant is null || variant.Length == 0)
            return;

        if (pattern is QualifiedIdentifierExpr valuePath
            && IsValuePath(valuePath, binders, analysis, injectionScope))
            return;

        var verdict = Classify(pattern, variant, subjectUnion, symbols, analysis, injectionScope);
        if (verdict.Kind == VerdictKind.Silent)
        {
            // A Silent verdict also covers a qualifier that names nothing; its
            // payload is then not the subject's, so the descent waits for a bare
            // head or one the rewriter would re-root onto this union.
            var namesSubjectUnion = ExpressionTypes.PatternUnionOwner(pattern, analysis) is null
                || analysis.PatternQualifierNames(pattern, subjectUnion.Name, subjectUnion.DeclaringModule);
            if (namesSubjectUnion && subjectUnion.PayloadOf(variant) is { } payload)
                CheckSubPatterns(
                    pattern, variant, payload, symbols, analysis, injectionScope, site, diagnostics, binders, cause);
            return;
        }

        var siteNoun = NounOf(site);

        if (verdict.Kind == VerdictKind.NonUnionQualifier)
        {
            diagnostics.Add(new Diagnostic(
                DiagnosticCodes.UnknownVariantPattern,
                $"Pattern '{TransitionAnalyzer.DescribeSubject(pattern)}' is not a variant of '{subjectUnion.Name}': "
                + $"qualifier '{verdict.Owners[0]}' names a type with no variants. "
                + $"The {siteNoun} can never match; name a variant of '{subjectUnion.Name}'.",
                DiagnosticSeverity.Error,
                pattern.Location));
            return;
        }

        if (verdict.Kind == VerdictKind.Foreign)
        {
            var ownerText = string.Join(" or ", verdict.Owners.Select(o => $"'{o}'"));
            // Under a NAME COLLISION the spelling is already right and the
            // declaration is wrong, so "qualify it with 'Status'" names no fix
            // the author can act on — the value rule words this case the same
            // way. Otherwise: the subject's union may carry a SAME-NAMED
            // variant (the #597 repro: both unions declare `Bumped`), in which
            // case re-qualifying is the fix; failing that the name is simply
            // not part of the domain being matched.
            var fix = verdict.NameCollision
                ? $"they are different declarations that share a name — the pattern must name a " +
                  $"variant of '{verdict.SubjectLabel}'"
                : subjectUnion.Declares(variant)
                    ? $"qualify it with '{verdict.SubjectLabel}'"
                    : $"name a variant of '{verdict.SubjectLabel}'";
            diagnostics.Add(new Diagnostic(
                DiagnosticCodes.ForeignUnionVariantPattern,
                $"Pattern '{variant}' is a variant of {ownerText}, not of '{verdict.SubjectLabel}' — the declared " +
                $"union of {subjectText}. " +
                (cause?.For(pattern, analysis) is { } why
                    ? $"The {siteNoun} can never match. {why}"
                    : subjectUnion.Declares(variant) && analysis.ModuleAliasRemedy(pattern, subjectUnion.Name, variant) is { } alias
                        ? $"The {siteNoun} can never match. {alias}."
                        : $"The {siteNoun} can never match; {fix} or remove it."),
                DiagnosticSeverity.Error,
                pattern.Location));
            return;
        }

        // UNKNOWN (#592): the pattern names a variant of the union it claims —
        // its own qualifier, or the subject's when it is bare — and that union
        // declares no such variant. Every claim in the message is read off a
        // declaration, so an unresolved import (which contributes no union and
        // is its own TRULIC2009) cannot make it false.
        var claimed = verdict.Owners[0];
        var claimText = verdict.ClaimIsSubjectUnion
            ? $"'{claimed}' — the declared union of {subjectText}"
            : $"'{claimed}', the {(verdict.ClaimIsAType ? "type" : "union")} the pattern names";
        diagnostics.Add(new Diagnostic(
            DiagnosticCodes.UnknownVariantPattern,
            $"Pattern '{variant}' is not a variant of {claimText}. " +
            $"The {siteNoun} can never match; check the spelling or name a variant of " +
            $"'{claimed}'.",
            DiagnosticSeverity.Error,
            pattern.Location));
    }

    /// <summary>
    /// Judges each nested variant pattern against the declared type of the
    /// payload field it sits in, read in the module that declared the field:
    /// <c>Holds(Inner.Box(r))</c> answers to <c>Holds</c>'s field type, not to
    /// the subject's union. The positions are the ones
    /// <c>UfcsRewriter.QualifySubPattern</c> qualifies: positional arguments,
    /// single-segment named fields, and a pattern inside <c>Some(…)</c> over an
    /// <c>Option</c> field. A qualified nullary leaf (<c>Holds(Inner.Empty)</c>)
    /// is a head too. A bare name leaf binds, and a field that types to no
    /// union has nothing to judge against.
    /// </summary>
    private static void CheckSubPatterns(
        AstNode pattern,
        string variant,
        IReadOnlyList<FieldDecl> payload,
        SymbolTable symbols,
        ModuleAnalysis analysis,
        VariantDomains.InjectionScope injectionScope,
        Site site,
        List<Diagnostic> diagnostics,
        ISet<string> binders,
        CallCause? cause = null)
    {
        void Check(AstNode subPattern, FieldDecl? field)
        {
            if (field is not null && analysis.BindType(field.Type) is { } fieldType)
                CheckSubPattern(
                    subPattern, fieldType, $"payload field '{field.Name}' of '{variant}'",
                    symbols, analysis, injectionScope, site, diagnostics, binders, cause: cause);
        }

        switch (pattern)
        {
            case CallExpr call:
                for (var i = 0; i < call.Arguments.Count && i < payload.Count; i++)
                    Check(call.Arguments[i], payload[i]);
                break;
            case ConstructExpr ctor:
                foreach (var assignment in ctor.Assignments)
                    if (assignment.Path.Count == 1)
                        Check(assignment.Value, payload.FirstOrDefault(f =>
                            string.Equals(f.Name, assignment.Path[0], StringComparison.Ordinal)));
                break;
        }
    }

    private static void CheckSubPattern(
        AstNode subPattern,
        BoundType fieldType,
        string fieldText,
        SymbolTable symbols,
        ModuleAnalysis analysis,
        VariantDomains.InjectionScope injectionScope,
        Site site,
        List<Diagnostic> diagnostics,
        ISet<string> binders,
        bool nested = true,
        CallCause? cause = null)
    {
        subPattern = ExpressionTypes.CaseOf(subPattern);
        switch (subPattern)
        {
            // A PascalCase name in a payload is a case, as at the top (D16):
            // over a union it names one of its variants, and over a type with
            // no variants it can never match. The top of a pattern is the
            // caller's (`CheckBareName` over the subject), so only a nested
            // position is judged here.
            case IdentifierExpr { Name: not "_" } name
                when nested && !ExpressionTypes.IsValueName(name.Name)
                     && analysis.VariantDomainOf(fieldType, injectionScope) is { } nameUnion:
                CheckPattern(
                    name, nameUnion, fieldText, symbols, analysis, injectionScope, site, diagnostics, binders, cause);
                break;
            case IdentifierExpr or CallExpr { Target: IdentifierExpr } or SomeExpr or NoneExpr
                when nested && analysis.VariantDomainOf(fieldType, injectionScope) is null
                     && !(subPattern is SomeExpr && IsOption(fieldType, analysis)):
                CheckBareName(
                    subPattern, fieldType, "payload field", fieldText, site, analysis, symbols, diagnostics, cause);
                break;
            case SomeExpr some
                when analysis.ResolveBaseType(fieldType)?.Base is
                {
                    Identity: BoundTypeIdentity.BuiltIn { Name: "Option" },
                    TypeArguments.Count: 1,
                } option:
                CheckSubPattern(
                    some.Value, option.TypeArguments[0], fieldText,
                    symbols, analysis, injectionScope, site, diagnostics, binders, cause: cause);
                break;
            case ConstructExpr or CallExpr or QualifiedIdentifierExpr
                when analysis.VariantDomainOf(fieldType, injectionScope) is { } union:
                CheckPattern(
                    subPattern, union, fieldText, symbols, analysis, injectionScope, site, diagnostics, binders, cause);
                break;
            case ConstructExpr braceCase
                when nested && BraceCaseHead(braceCase, analysis, symbols)
                     && analysis.VariantDomainOf(fieldType, injectionScope) is null:
                CheckBareName(
                    braceCase, fieldType, "payload field", fieldText, site, analysis, symbols, diagnostics, cause);
                break;
            // A shape or entity destructure: each field answers to its declared
            // type, as a variant payload field does (#1130). The shared walk
            // decides the head, the owner and the scope of each field.
            case ConstructExpr ctor
                when DeclaredTypeSubjects.ResolveBound(fieldType, analysis, injectionScope)
                    is { Terminal: TerminalKind.Aggregate } aggregate:
                var positions = new List<PatternPosition>();
                PatternPositions.Collect(
                    ctor, aggregate.Bound, describes: null, analysis, node => !ReferenceEquals(node, ctor), positions);
                foreach (var position in positions)
                {
                    if (position.Slot is not { } memberType || position.Describes is not { } describes)
                        continue;
                    var dot = describes.LastIndexOf('.');
                    CheckSubPattern(
                        position.Node, memberType, $"field '{describes[(dot + 1)..]}' of '{describes[..dot]}'",
                        symbols, analysis, injectionScope, site, diagnostics, binders, cause: cause);
                }
                break;
        }
    }

    /// <summary>What a pattern is, once judged against the subject's union.</summary>
    private enum VerdictKind
    {
        /// <summary>Nothing true to say — see <see cref="Classify"/>.</summary>
        Silent,

        /// <summary>The variant exists, in a union that is not the subject's
        /// (TRULIC2098). <c>Owners</c> names the union(s) that declare it.</summary>
        Foreign,

        /// <summary>The union the pattern claims declares no such variant
        /// (TRULIC2100, #592). <c>Owners</c> holds exactly the claimed
        /// union.</summary>
        Unknown,

        NonUnionQualifier,
    }

    private readonly struct Verdict
    {
        private Verdict(
            VerdictKind kind,
            IReadOnlyList<string> owners,
            string subjectLabel,
            bool claimIsSubjectUnion,
            bool nameCollision)
        {
            Kind = kind;
            Owners = owners;
            SubjectLabel = subjectLabel;
            ClaimIsSubjectUnion = claimIsSubjectUnion;
            NameCollision = nameCollision;
        }

        public VerdictKind Kind { get; }

        /// <summary>Empty for <see cref="VerdictKind.Silent"/>; the declaring
        /// union(s) for <see cref="VerdictKind.Foreign"/>; the single claimed
        /// union for <see cref="VerdictKind.Unknown"/>. Each is a RENDERED
        /// label — module-qualified where a bare name would collide with the
        /// subject's (see <see cref="Label"/>).</summary>
        public IReadOnlyList<string> Owners { get; }

        /// <summary>How the subject's own union is rendered in the message,
        /// qualified on the same terms as <see cref="Owners"/> so the two
        /// sides of "is a variant of X, not of Y" can never read alike.</summary>
        public string SubjectLabel { get; }

        /// <summary>Whether the union an UNKNOWN pattern claims IS the
        /// subject's declaration — decided by <see cref="VariantDomain.SameAs"/>
        /// where both domains are in hand, never by comparing the rendered
        /// names, which two distinct declarations can share.</summary>
        public bool ClaimIsSubjectUnion { get; }

        /// <summary>Whether a FOREIGN owner shares the subject union's simple
        /// name while being a different declaration — the case where
        /// re-qualifying cannot help.</summary>
        public bool NameCollision { get; }

        /// <summary>Whether the owner an UNKNOWN pattern claims is an alias's
        /// or a record's own rejections, so the message calls it a type, not
        /// a union.</summary>
        public bool ClaimIsAType { get; private init; }

        public static readonly Verdict Silent =
            new(VerdictKind.Silent, [], string.Empty, claimIsSubjectUnion: false, nameCollision: false);

        public static Verdict Foreign(
            IReadOnlyList<string> owners, string subjectLabel, bool nameCollision) =>
            new(VerdictKind.Foreign, owners, subjectLabel, claimIsSubjectUnion: false, nameCollision);

        public static Verdict Unknown(
            string claimedUnion, string subjectLabel, bool claimIsSubjectUnion, bool claimIsAType = false) =>
            new(VerdictKind.Unknown, [claimedUnion], subjectLabel, claimIsSubjectUnion, nameCollision: false)
            {
                ClaimIsAType = claimIsAType,
            };

        public static Verdict NonUnion(string qualifier) =>
            new(VerdictKind.NonUnionQualifier, [qualifier], string.Empty, claimIsSubjectUnion: false, nameCollision: false);
    }

    /// <summary>
    /// Judges one pattern against the subject's union. Both refusals are
    /// positively determined; everything else is silent.
    /// <list type="bullet">
    ///   <item>A QUALIFIED pattern answers to the union its qualifier names in
    ///   this module, compared by declaration; a type alias names the union it
    ///   renames. That union declaring the variant makes it correct (same union) or dead
    ///   (foreign, TRULIC2098); that union NOT declaring it makes the pattern
    ///   unknown (TRULIC2100) — the qualifier itself is the evidence, so the
    ///   claim holds whichever union the subject has.</item>
    ///   <item>A BARE pattern answers to the subject's union. Declared there,
    ///   it is correct; declared by some other VISIBLE union, it is foreign;
    ///   declared nowhere visible, it is unknown.</item>
    /// </list>
    /// SILENT cases, each for a reason that is true rather than merely
    /// convenient: an unresolved qualifier supplies no declaration; a value
    /// path belongs to <see cref="CheckValuePaths"/>. A resolved non-union
    /// qualifier is refused rather than mistaken for an unresolved one.
    /// </summary>
    private static Verdict Classify(
        AstNode pattern,
        string variant,
        VariantDomain subjectUnion,
        SymbolTable symbols,
        ModuleAnalysis analysis,
        VariantDomains.InjectionScope injectionScope)
    {
        // The owner comes from the SAME extractor the verification tier's
        // `ExtendWithArmBindings` uses to type the arm's payload bindings, so
        // this refuses exactly the patterns that tier would otherwise type from
        // the wrong union — the defect #597 reports.
        var qualifier = ExpressionTypes.PatternUnionOwner(pattern, analysis);
        if (qualifier is not null)
        {
            // The prefix and the owner are ONE question, answered in this
            // module by the binder (`ModuleAnalysis.BindPatternQualifier`): a
            // prefix must bind the module that declares the owner, and a type
            // alias resolves to the union it renames. The rewriter re-roots a
            // pattern on the same answer, so the two cannot disagree about
            // which declaration a spelling names.
            var bound = analysis.BindPatternQualifier(pattern);
            var owner = bound is not null ? analysis.VariantDomainOf(bound, injectionScope) : null;
            // An alias or a record whose checks name rejections of its own
            // (#751) owns those rejections: they are its variants here, so a
            // same-spelled owner of another module is another declaration.
            if (owner is null
                && bound?.Identity is BoundTypeIdentity.Declared { ModuleName: { } declaring } declared
                && analysis.DomainsOfModule(declaring)?.AliasRejectionsOf(declared.Name) is { } rejections
                && string.Equals(rejections.DeclaringModule, declaring, StringComparison.Ordinal))
                owner = rejections;
            if (owner is null)
                return bound is not null && analysis.ResolveBaseType(bound) is not null
                    ? Verdict.NonUnion(qualifier)
                    : Verdict.Silent;

            // NOMINAL IDENTITY IS NOT ENOUGH. The qualifier resolves in the
            // CONSUMER's scope while an alias-typed subject resolves in the
            // module that declared the alias, so the two lookups can reach
            // DIFFERENT declarations that share a simple name — a dependency's
            // hidden `Status` and an unrelated `B.Status`. Comparing names
            // equated them and this rule went silent on exactly the arm it
            // exists to refuse: analysis clean, then CS0029 over generated C#.
            // `SameAs` compares declaring module + name, the identity the
            // shared owner carries and the one the VALUE twin already used.
            var sameDeclaration = owner.SameAs(subjectUnion);
            var collision = !sameDeclaration
                && string.Equals(owner.Name, subjectUnion.Name, StringComparison.Ordinal);
            if (owner.Declares(variant))
                return sameDeclaration
                    ? Verdict.Silent
                    : Verdict.Foreign(
                        [Label(owner, collision)], Label(subjectUnion, collision), collision);
            return Verdict.Unknown(
                Label(owner, collision), Label(subjectUnion, collision), sameDeclaration, owner.IsAliasRejection);
        }

        if (subjectUnion.Declares(variant))
            return Verdict.Silent;

        // A bare pattern the subject's union does not declare. It is FOREIGN
        // when some visible union POSITIVELY declares it, and UNKNOWN (#592)
        // otherwise — a typo, or a name that belongs to no variant domain at
        // all. Reached only on the error path, so the scan never sits on the
        // compile hot path.
        //
        // Every candidate goes through the SAME `VariantDomains.DomainOf` the qualified
        // path above uses, so both spellings of one arm answer to one variant
        // set. Reading `ErrorDecl.Variants` raw here instead would miss the
        // extern faults, and a bare arm naming one
        // would find no owner and pass silently — the raw-vs-effective split
        // in a second place.
        //
        // No need to exclude the subject's own union: it is here precisely
        // because that union does NOT declare the variant, and both sides now
        // read the same effective set.
        //
        // A NAME COLLISION IS REACHABLE HERE TOO, and the reason is not the one
        // "a module cannot see two same-named unions" would suggest. That is
        // true of the CANDIDATES — this scan reads `symbols.AllTypes`, which is
        // one module's own name table, and a second `Status` in it is refused
        // (TRULIC2003 against a local declaration, TRULIC2082 between two
        // imports). But the SUBJECT does not come from that table: an
        // alias-typed subject resolves in the module that DECLARED the alias.
        // So the PAIR can straddle two declarations sharing a name — a
        // consumer's own `Status` and a dependency's `Status` reached through
        // an imported alias whose base the consumer never imports.
        //
        // Measured: that program produced "Pattern 'Archived' is a variant of
        // 'Status', not of 'Status'". The labels are therefore qualified on the
        // same terms as the qualified path.
        var candidates = new List<VariantDomain>();
        var bareCollision = false;
        foreach (var entry in symbols.AllTypes)
        {
            var owner = VariantDomains.DomainOf(entry, symbols);
            if (owner is null || !owner.Declares(variant))
                continue;
            candidates.Add(owner);
            bareCollision |= !owner.SameAs(subjectUnion)
                && string.Equals(owner.Name, subjectUnion.Name, StringComparison.Ordinal);
        }

        // With no candidate the claim IS the subject's union, by construction —
        // nothing else was consulted — so the message may say so.
        if (candidates.Count == 0)
            return Verdict.Unknown(subjectUnion.Name, subjectUnion.Name, claimIsSubjectUnion: true);

        var found = new SortedSet<string>(StringComparer.Ordinal);
        foreach (var owner in candidates)
            found.Add(Label(owner, bareCollision));
        return Verdict.Foreign(found.ToList(), Label(subjectUnion, bareCollision), bareCollision);
    }

    /// <summary>How a domain is NAMED in a message. Under a collision — a
    /// different declaration sharing the subject union's simple name — the
    /// declaring module is prefixed, so the two sides of "is a variant of X,
    /// not of Y" cannot render alike. Mirrors the value rule's labelling.</summary>
    private static string Label(VariantDomain domain, bool collision) =>
        collision && domain.DeclaringModule is not null
            ? $"{domain.DeclaringModule}.{domain.Name}"
            : domain.Name;

    private static bool IsOption(BoundType type, ModuleAnalysis analysis) =>
        analysis.ResolveBaseType(type)?.Base.Identity is BoundTypeIdentity.BuiltIn { Name: "Option" };
}
