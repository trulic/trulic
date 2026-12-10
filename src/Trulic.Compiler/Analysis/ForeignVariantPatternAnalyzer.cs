using System;
using System.Collections.Generic;
using System.Linq;
using Trulic.Compiler.Analysis.Binding;
using Trulic.Compiler.Ast;
using Trulic.Compiler.Diagnostics;
using Trulic.Compiler.Hir;

namespace Trulic.Compiler.Analysis;

public static class ForeignVariantPatternAnalyzer
{
    public static IReadOnlyList<Diagnostic> Analyze(ModuleDecl module, SymbolTable symbols) =>
        Analyze(module, symbols, [module]);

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
        var injectionScope = analysis.VariantInjectionScope();
        CheckTransitionPatterns(module, symbols, analysis, injectionScope, diagnostics);
        var roots = ExpressionRootEnumerator.Enumerate(module, analysis.BuiltOver).ToList();
        if (roots.Count == 0)
            return diagnostics;

        var moduleLookup = analysis.ModuleLookup;
        var functions = RejectionSites.IndexModuleFunctions(module);
        var conversions = TemporalRejectionSites.Collect(module, analysis);
        foreach (var root in roots)
            foreach (var site in HirReader.After.Collect(root, analysis, IsPatternSite))
                CheckSite(site, analysis, symbols, moduleLookup, module.Name,
                    injectionScope, functions, conversions, diagnostics);
        return diagnostics;
    }

    internal static IReadOnlyDictionary<AstNode, VariantDomain> SubjectUnions(
        ModuleDecl module, SymbolTable symbols, IReadOnlyList<ModuleDecl> allModules,
        ModuleAnalysis analysis)
    {
        var unions = new Dictionary<AstNode, VariantDomain>(RejectionSites.ReferenceComparer<AstNode>.Instance);
        var roots = ExpressionRootEnumerator.Enumerate(module, analysis.BuiltOver).ToList();
        if (roots.Count == 0)
            return unions;

        var moduleLookup = analysis.ModuleLookup;
        var injectionScope = analysis.VariantInjectionScope();
        foreach (var root in roots)
            foreach (var site in HirReader.After.Collect(root, analysis, IsPatternSite))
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
                var cased = HirReader.CaseOf(pattern);
                if (MatchArmSubsumption.VariantName(cased) is not { } variant)
                    return;
                if (WrittenOwners.PatternUnionOwner(cased, analysis) is null && !union.Declares(variant))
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
            && TemporalRejectionSites.InitializerOf(matchSite.Subject, analysis.Facts) is CallExpr call
            && temporal.Decisions.TryGetValue(call, out var decision)
            && decision.NarrowedBy is { } constructor)
        {
            var member = decision.Member;
            var kinds = TemporalMembers.RejectionKindsOf(member.Receiver, member.Name);
            var impossible = matchSite.Arms
                .Select(arm => (Arm: arm, Kind: MatchArmSubsumption.VariantName(arm.Pattern)))
                .Where(pair => pair.Kind is { } kind && kinds.Contains(kind)
                    && (WrittenOwners.PatternUnionOwner(pair.Arm.Pattern, analysis) is null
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
                WrittenOwners.PatternOwnerPrefix(arm.Pattern, analysis) is null
                || analysis.BindPatternQualifier(arm.Pattern) is not null).ToList();
            if (checkable.Count == 0) return;
            node = matchSite with { Arms = checkable };
        }
        switch (node)
        {
            case MatchExpr match when analysis.HandlingOf(match) is { } handling:
            {
                var subjectText = $"match subject '{TransitionAnalyzer.DescribeSubject(match.Subject)}'";
                var success = analysis.BindType(handling.Success);
                var successUnion = success is null ? null : analysis.VariantDomainOf(success, injectionScope);
                foreach (var arm in match.Arms)
                {
                    if (HirReader.IsWildcard(arm.Pattern)) continue;
                    if (HirReader.CaseOf(arm.Pattern) is QualifiedIdentifierExpr read
                        && analysis.Facts.SymbolOf(read) is not Symbol.Variant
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
                var cause = CallCause.Of(match.Subject, site.Scope, symbols, functions, conversions, analysis);
                foreach (var arm in match.Arms)
                    CheckValuePaths(
                        arm.Pattern, match.Subject, matchSubject, site.Binders, analysis, symbols,
                        injectionScope, Site.MatchArm, diagnostics, cause);
                var (union, noVariants) = SubjectTypingOf(
                    match.Subject, site.Scope, site.Types, site.BoundTypes,
                    analysis, symbols, moduleLookup, consumingModule, injectionScope);
                if (union is null)
                {
                    CheckUntypedCallback(match, site, diagnostics);
                    if (noVariants is not null && !MayReject(match.Subject, site, analysis, symbols, functions, conversions))
                    {
                        var isOption = analysis.ResolveBaseType(noVariants)?.Base.Identity
                            is BoundTypeIdentity.BuiltIn { Name: "Option" };
                        foreach (var arm in match.Arms)
                        {
                            if (isOption)
                                CheckQualifiedRejection(arm.Pattern, analysis, diagnostics, cause);
                            CheckBareName(
                                arm.Pattern, noVariants, match.Subject, Site.MatchArm, analysis, symbols, diagnostics, cause);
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
        AstNode pattern, ModuleAnalysis analysis, List<Diagnostic> diagnostics, CallCause? cause = null)
    {
        if (HirReader.CaseOf(pattern) is not QualifiedIdentifierExpr head)
            return;

        var isRejection = analysis.Facts.SymbolOf(head) switch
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
                + (cause?.For(pattern, analysis) is { } why ? $"The arm can never match. {why}" : "The arm can never match."),
                DiagnosticSeverity.Error, head.Location));
    }

    private static DeclaredTypeSubject? ValuePathSubjectOf(
        AstNode subjectExpr,
        BoundSite site,
        ModuleAnalysis analysis,
        SymbolTable symbols,
        IReadOnlyDictionary<string, FunctionDecl> functions,
        IReadOnlyDictionary<CallExpr, TemporalMembers.Member> conversions,
        VariantDomains.InjectionScope injectionScope) =>
        !MayReject(subjectExpr, site, analysis, symbols, functions, conversions)
        && HirReader.After.Read(
            subjectExpr, site.Scope, site.Types, site.BoundTypes, analysis) is { } bound
            ? DeclaredTypeSubjects.ResolveBound(bound, analysis, injectionScope)
            : null;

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
        pattern = HirReader.CaseOf(pattern);
        var positions = new List<PatternPosition>();
        if (QualifiedCaseHead(pattern, analysis) is not null)
            positions.Add(new PatternPosition(pattern, subject.Bound, null));
        Gather(pattern, subject.Bound, null);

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
            if (slot.Node is QualifiedIdentifierExpr holder
                && analysis.EnumReadThroughAHolder(holder.Parts, at.Slot ?? analysis.Facts.PatternSlotOf(holder)) is not null)
                continue;
            if (slot.Node is LiteralExpr literal)
            {
                ReportLiteralOverAggregate(literal, slot, pattern, subjectExpr, where, diagnostics);
                continue;
            }
            if (slot.Node is QualifiedIdentifierExpr reads
                && analysis.Facts.SymbolOf(reads) is not Binding.Symbol.Variant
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

    private static string? MemberPathText(MemberAccessExpr member, ISet<string> binders) =>
        member.Object switch
        {
            IdentifierExpr root when binders.Contains(root.Name) => $"{root.Name}.{member.MemberName}",
            MemberAccessExpr inner when MemberPathText(inner, binders) is { } prefix =>
                $"{prefix}.{member.MemberName}",
            _ => null,
        };

    private static bool IsValuePath(
        QualifiedIdentifierExpr path,
        ISet<string> binders,
        ModuleAnalysis analysis,
        VariantDomains.InjectionScope injectionScope) =>
        path.Parts.Count >= 2
        && (analysis.ExampleRoot(path.Parts) is not null
            || analysis.Facts.SymbolOf(path) is not Binding.Symbol.Variant && analysis.CaseMemberReadOf(path.Parts) is not null
            || binders.Contains(path.Parts[0])
            && (analysis.BindPatternQualifier(path) is not { } qualifier
                || analysis.VariantDomainOf(qualifier, injectionScope) is null));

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

    private static string? BareVariantName(AstNode pattern) => HirReader.CaseOf(pattern) switch
    {
        IdentifierExpr id when !HirReader.IsValueName(id.Name) => id.Name,
        CallExpr { Target: IdentifierExpr head } when !HirReader.IsValueName(head.Name) => head.Name,
        _ => null,
    };

    private readonly record struct Slot(AstNode Node, DeclaredTypeSubject? Subject, string? Describes);

    private enum Site
    {
        MatchArm,
        TableRow,
        Source,
        Head,
    }

    private static string NounOf(Site site) => site switch
    {
        Site.MatchArm => "arm",
        Site.TableRow => "row",
        Site.Source => "source",
        _ => "head",
    };

    private static string SubjectNounOf(Site site) => site switch
    {
        Site.MatchArm => "match subject",
        Site.TableRow => "table input",
        Site.Source => "state",
        _ => "fact",
    };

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
        var bound = HirReader.After.Read(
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
        if (HirReader.OwnsBoundResult(subject, scope))
            return (null, null);

        var declared = HirReader.After.TypeNameOf(subject, scope, analysis);
        return declared is null
            ? (null, null)
            : (VariantDomains.DomainThroughAliases(
                declared, symbols, moduleLookup, consumingModule), null);
    }

    /// <summary>Whether <paramref name="subject"/> calls a member of its receiver's type, not a declared function the
    /// receiver is the first argument of.</summary>
    private static bool IsMemberCall(AstNode subject, IReadOnlyDictionary<string, string> scope, ModuleAnalysis analysis) =>
        subject is CallExpr call && analysis.ReceiverCallOf(call) is null
        && (call.Target is MemberAccessExpr
            || call.Target is QualifiedIdentifierExpr { Parts.Count: >= 2 } path && scope.ContainsKey(path.Parts[0]));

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
        if (subject is CallExpr call && IsMemberCall(call, site.Scope, analysis))
            return conversions.ContainsKey(call);
        var (qualifier, name) = CalleeNameOf(subject, analysis, functions);
        return name is null
            || RejectionSites.ResolveCallee(qualifier, name, symbols, functions) is not { } callee
            || ExternContracts.GetEffectiveRejects(callee) is not null
               && !(HirReader.After.Read(subject, site.Scope, site.Types, site.BoundTypes, analysis) is { } read
                    && analysis.ResolveBaseType(read)?.Base.Identity is not BoundTypeIdentity.BuiltIn { Name: "Result" });
    }

    internal sealed record LetRejectionOrigin(
        LetStatement Binding,
        CallExpr Call,
        string CalleeDescription,
        IReadOnlyList<VariantDomain> Owners,
        string? NoHandlingReason)
    {
        public bool HasHandlingForm => NoHandlingReason is null;

        public bool MatchesPattern(AstNode pattern, ModuleAnalysis analysis) =>
            PatternNamesOwner(pattern, Owners, analysis);
    }

    internal static LetRejectionOrigin? LetRejectionOriginOf(
        AstNode subject,
        IReadOnlyDictionary<string, string> scope,
        SymbolTable symbols,
        IReadOnlyDictionary<string, FunctionDecl> functions,
        IReadOnlyDictionary<CallExpr, TemporalMembers.Member> conversions,
        ModuleAnalysis analysis)
    {
        if (subject is not IdentifierExpr)
            return null;
        LetStatement? binding = null;
        var current = subject;
        var visited = new HashSet<AstNode>(RejectionSites.ReferenceComparer<AstNode>.Instance);
        while (current is IdentifierExpr && visited.Add(current) && analysis.Facts.LetReadBy(current) is { } letStmt)
        {
            binding = letStmt;
            current = letStmt.Value;
        }
        if (binding is null || current is not CallExpr initCall)
            return null;

        if (conversions.TryGetValue(initCall, out var member)
            && member.Rejects is { } temporalRejects
            && VariantDomains.BuiltInErrorDomains.FirstOrDefault(d =>
                string.Equals(d.Name, temporalRejects, StringComparison.Ordinal)) is { } temporalDomain)
        {
            return new LetRejectionOrigin(
                binding, initCall, TemporalRejection.Describe(member), [temporalDomain], NoHandlingReason: null);
        }

        if (IsMemberCall(initCall, scope, analysis))
            return null;

        if (analysis.AliasCall(initCall.Target) is { } plan
            && analysis.DeclarationOf(plan.AliasType) is { Declaration: TypeAliasDecl alias } decl
            && AliasRejectionKinds.HandledOwners(alias, decl.Module, analysis) is { Count: > 0 } aliasOwners)
        {
            return new LetRejectionOrigin(
                binding, initCall, $"'{alias.Name}'", aliasOwners, NoHandlingReason: null);
        }

        var (qualifier, name) = CalleeNameOf(initCall, analysis, functions);
        if (name is null
            || RejectionSites.ResolveCallee(qualifier, name, symbols, functions, out var declaring) is not { } callee
            || ExternContracts.GetEffectiveRejects(callee) is null
            || declaring is null
            || analysis.DomainsOfModule(declaring) is not { } calleeScope)
            return null;

        var channels = RejectionChannels.Of(callee, calleeScope);
        if (channels.Groups.Count == 0)
            return null;

        var written = qualifier is null ? name : qualifier + "." + name;
        var noHandling = RejectionSites.Describe(RejectionSites.WhyNoHandlingForm(callee, calleeScope));
        return new LetRejectionOrigin(binding, initCall, $"'{written}'", channels.Groups, noHandling);
    }

    private static bool PatternNamesOwner(
        AstNode pattern, IReadOnlyList<VariantDomain> owners, ModuleAnalysis analysis)
    {
        pattern = HirReader.CaseOf(pattern);
        if (MatchArmSubsumption.VariantName(pattern) is not { } member)
            return false;
        var head = pattern is CallExpr call ? call.Target : pattern;
        BoundType? owner;
        switch (head)
        {
            case QualifiedIdentifierExpr qualified:
                owner = analysis.Facts.SymbolOf(qualified) is Symbol.Variant variant
                    ? variant.Owner
                    : analysis.BindPatternQualifier(qualified);
                break;
            case ConstructExpr { Bare: false } construct when construct.Type.Name.LastIndexOf('.') is var dot and > 0:
                owner = analysis.ConstructType(
                    new TypeRef(construct.Type.Name[..dot], [], construct.Type.Location));
                break;
            default:
                return owners.Any(o => o.Declares(member));
        }
        if (owner is null)
            return false;
        if (analysis.VariantDomainOf(owner, analysis.VariantInjectionScope()) is { } domain
            && owners.Any(o => string.Equals(o.Name, domain.Name, StringComparison.Ordinal)
                && string.Equals(o.DeclaringModule, domain.DeclaringModule, StringComparison.Ordinal)))
            return true;
        return analysis.DeclarationOf(owner) is { Declaration: TypeAliasDecl alias } decl
            && owners.Any(o => o.IsAliasRejection
                && string.Equals(o.Name, alias.Name, StringComparison.Ordinal)
                && string.Equals(o.DeclaringModule, decl.Module.Name, StringComparison.Ordinal));
    }

    private sealed record CallCause(string Text, IReadOnlyList<VariantDomain> Owners)
    {
        public static CallCause? Of(
            AstNode subject,
            IReadOnlyDictionary<string, string> scope,
            SymbolTable symbols,
            IReadOnlyDictionary<string, FunctionDecl> functions,
            IReadOnlyDictionary<CallExpr, TemporalMembers.Member> conversions,
            ModuleAnalysis analysis)
        {
            if (subject is IdentifierExpr subjectId
                && LetRejectionOriginOf(subject, scope, symbols, functions, conversions, analysis) is { } origin)
            {
                var propagated =
                    $"The rejection of {origin.CalleeDescription} already propagated at `let {origin.Binding.Name}` "
                    + $"(line {origin.Binding.Location.Line}), so '{subjectId.Name}' holds only the success value";
                var guidance = origin.NoHandlingReason is { } noHandling
                    ? ". " + char.ToUpperInvariant(noHandling[0]) + noHandling[1..] + "; remove the arm."
                    : $"; match `{TransitionAnalyzer.DescribeSubject(origin.Call)}` directly to handle it.";
                return new CallCause(propagated + guidance, origin.Owners);
            }
            if (subject is not (CallExpr or ItExpr) || IsMemberCall(subject, scope, analysis))
                return null;
            var (qualifier, name) = CalleeNameOf(subject, analysis, functions);
            if (name is null
                || RejectionSites.ResolveCallee(qualifier, name, symbols, functions, out var declaring) is not { } callee
                || declaring is null || analysis.DomainsOfModule(declaring) is not { } calleeScope
                || RejectionSites.Describe(RejectionSites.WhyNoHandlingForm(callee, calleeScope)) is not { } reason)
                return null;
            var written = qualifier is null ? name : qualifier + "." + name;
            return new CallCause(
                char.ToUpperInvariant(reason[0]) + reason[1..]
                + $", so the rejection of '{written}' propagates and the arms see its success value; remove the arm.",
                RejectionChannels.Of(callee, calleeScope).Groups);
        }

        public string? For(AstNode pattern, ModuleAnalysis analysis) =>
            PatternNamesOwner(pattern, Owners, analysis) ? Text : null;
    }

    private static (string? Qualifier, string? Name) CalleeNameOf(
        AstNode subject, ModuleAnalysis analysis, IReadOnlyDictionary<string, FunctionDecl> functions)
    {
        var target = subject is CallExpr call ? call.Target : subject;
        var underTest = target is ItExpr && analysis.Facts.SymbolOf(target) is Symbol.Declaration declaration
            && functions.TryGetValue(declaration.Name, out var function) ? function : null;
        if (SubjectApplicationLowerer.AppliedFunction(subject, underTest) is { } applied)
            return (null, applied.Name);
        if (subject is CallExpr receiverCall && RejectionSites.CallSiteOf(receiverCall, analysis) is { OnReceiver: true } site)
            return (site.Qualifier, site.Name);
        return target switch
        {
            IdentifierExpr id => (null, id.Name),
            QualifiedIdentifierExpr { Parts.Count: >= 2 } path =>
                (string.Join(".", path.Parts.Take(path.Parts.Count - 1)), path.Parts[path.Parts.Count - 1]),
            _ => (null, null),
        };
    }

    private static string? QualifiedCaseHead(AstNode node, ModuleAnalysis analysis) => node switch
    {
        CallExpr { Target: QualifiedIdentifierExpr target }
            when analysis.Facts.SymbolOf(target) is Symbol.Variant => string.Join(".", target.Parts),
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

    private static bool BraceCaseHead(ConstructExpr construct, ModuleAnalysis analysis, SymbolTable symbols) =>
        !construct.Bare && construct.Type.Name.Length > 0 && !construct.Type.Name.Contains('.')
        && analysis.ConstructType(construct.Type) is null
        && UnionsDeclaring(construct.Type.Name, symbols).Count > 0;

    private static SortedSet<string> UnionsDeclaring(string member, SymbolTable symbols)
    {
        var owners = new SortedSet<string>(StringComparer.Ordinal);
        foreach (var entry in symbols.AllTypes)
            if (VariantDomains.DomainOf(entry, symbols) is { } owner && owner.Declares(member))
                owners.Add(owner.Name);
        return owners;
    }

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
        var matched = HirReader.CaseOf(pattern);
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

        var head = matched switch
        {
            CallExpr { Target: IdentifierExpr target } => target,
            ConstructExpr construct when BraceCaseHead(construct, analysis, symbols) =>
                new IdentifierExpr(construct.Type.Name, construct.Type.Location),
            _ => matched,
        };
        if (head is not IdentifierExpr { Name: not "_" } name
            || HirReader.IsValueName(name.Name))
            return;
        var baseName = analysis.ResolveBaseType(subjectType)?.Base.Identity switch
        {
            BoundTypeIdentity.Declared declared => declared.Name,
            BoundTypeIdentity.BuiltIn builtIn => builtIn.Name,
            _ => null,
        };
        var owners = UnionsDeclaring(name.Name, symbols);
        if (owners.Count == 0 && cause is not null)
            foreach (var owner in cause.Owners)
                if (owner.Declares(name.Name))
                    owners.Add(owner.Name);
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
        pattern = HirReader.CaseOf(pattern);
        var variant = MatchArmSubsumption.VariantName(pattern);
        if (variant is null || variant.Length == 0)
            return;

        if (pattern is QualifiedIdentifierExpr valuePath
            && IsValuePath(valuePath, binders, analysis, injectionScope))
            return;

        var verdict = Classify(pattern, variant, subjectUnion, symbols, analysis, injectionScope);
        if (verdict.Kind == VerdictKind.Silent)
        {
            var namesSubjectUnion = WrittenOwners.PatternUnionOwner(pattern, analysis) is null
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
            if (field is not null && (analysis.Facts.PatternSlotOf(subPattern) ?? analysis.BindType(field.Type)) is { } fieldType)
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
        subPattern = HirReader.CaseOf(subPattern);
        switch (subPattern)
        {
            case IdentifierExpr { Name: not "_" } name
                when nested && !HirReader.IsValueName(name.Name)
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

    private enum VerdictKind
    {
        Silent,

        Foreign,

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

        public IReadOnlyList<string> Owners { get; }

        public string SubjectLabel { get; }

        public bool ClaimIsSubjectUnion { get; }

        public bool NameCollision { get; }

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

    private static Verdict Classify(
        AstNode pattern,
        string variant,
        VariantDomain subjectUnion,
        SymbolTable symbols,
        ModuleAnalysis analysis,
        VariantDomains.InjectionScope injectionScope)
    {
        var qualifier = WrittenOwners.PatternUnionOwner(pattern, analysis);
        if (qualifier is not null)
        {
            var bound = analysis.BindPatternQualifier(pattern);
            var owner = bound is not null ? analysis.VariantDomainOf(bound, injectionScope) : null;
            if (owner is null && bound is not null)
            {
                var chain = analysis.ResolveBaseType(bound) is { } resolved
                    ? resolved.AliasPath.Append(resolved.Base)
                    : [bound];
                foreach (var step in chain)
                    if (step.Identity is BoundTypeIdentity.Declared { ModuleName: { } declaring } declared
                        && analysis.DomainsOfModule(declaring)?.AliasRejectionsOf(declared.Name) is { } rejections
                        && string.Equals(rejections.DeclaringModule, declaring, StringComparison.Ordinal))
                    {
                        owner ??= rejections;
                        if (rejections.Declares(variant))
                        {
                            owner = rejections;
                            break;
                        }
                    }
            }
            if (owner is null)
                return bound is not null && analysis.ResolveBaseType(bound) is not null
                    ? Verdict.NonUnion(qualifier)
                    : Verdict.Silent;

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

        if (candidates.Count == 0)
            return Verdict.Unknown(subjectUnion.Name, subjectUnion.Name, claimIsSubjectUnion: true);

        var found = new SortedSet<string>(StringComparer.Ordinal);
        foreach (var owner in candidates)
            found.Add(Label(owner, bareCollision));
        return Verdict.Foreign(found.ToList(), Label(subjectUnion, bareCollision), bareCollision);
    }

    private static string Label(VariantDomain domain, bool collision) =>
        collision && domain.DeclaringModule is not null
            ? $"{domain.DeclaringModule}.{domain.Name}"
            : domain.Name;

    private static bool IsOption(BoundType type, ModuleAnalysis analysis) =>
        analysis.ResolveBaseType(type)?.Base.Identity is BoundTypeIdentity.BuiltIn { Name: "Option" };
}
