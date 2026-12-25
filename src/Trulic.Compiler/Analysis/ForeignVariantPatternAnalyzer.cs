using System;
using System.Collections.Generic;
using System.Collections.Immutable;
using System.Linq;
using Trulic.Compiler.Analysis.Binding;
using Trulic.Compiler.Diagnostics;
using Trulic.Compiler.Hir;
using Trulic.Compiler.Syntax;
using Trulic.Compiler.Syntax.Tree;
using Trulic.Compiler.Syntax.Views;

namespace Trulic.Compiler.Analysis;

public static class ForeignVariantPatternAnalyzer
{
    private static readonly Dictionary<string, string> EmptyScope = new(0, StringComparer.Ordinal);

    private static readonly HashSet<string> EmptyBinders = new(StringComparer.Ordinal);

    public static IReadOnlyList<Diagnostic> Analyze(ParsedModule module, SymbolTable symbols) =>
        Analyze(module, symbols, [module]);

    public static IReadOnlyList<Diagnostic> Analyze(
        ParsedModule module, SymbolTable symbols, IReadOnlyList<ParsedModule> allModules) =>
        Analyze(module, symbols, allModules, ModuleAnalysis.Build(module, allModules));

    internal static IReadOnlyList<Diagnostic> Analyze(
        ParsedModule module, SymbolTable symbols, IReadOnlyList<ParsedModule> allModules,
        ModuleAnalysis analysis)
    {
        if (module is null) throw new ArgumentNullException(nameof(module));
        if (symbols is null) throw new ArgumentNullException(nameof(symbols));
        if (allModules is null) throw new ArgumentNullException(nameof(allModules));
        if (analysis is null) throw new ArgumentNullException(nameof(analysis));

        return Analyze(HirBinder.BindOver(module, analysis), symbols);
    }

    internal static IReadOnlyList<Diagnostic> Analyze(BoundModule hir, SymbolTable symbols)
    {
        if (hir is null) throw new ArgumentNullException(nameof(hir));
        if (symbols is null) throw new ArgumentNullException(nameof(symbols));

        var analysis = hir.Analysis;
        var diagnostics = new List<Diagnostic>();
        var injectionScope = analysis.VariantInjectionScope();
        CheckTransitionPatterns(hir, symbols, analysis, injectionScope, diagnostics);

        var moduleLookup = analysis.ModuleLookup;
        var functions = RejectionSites.IndexModuleFunctions(hir.Syntax);
        var temporal = TemporalRejectionSites.Collect(analysis.Module, analysis);
        foreach (var root in TransitionAnalyzer.AllHirRoots(hir))
        {
            foreach (var node in HirWalk.DescendantsAndSelf(root))
            {
                if (node is BoundMatch match)
                    CheckMatch(
                        match, hir, analysis, symbols, moduleLookup, hir.Name,
                        injectionScope, functions, temporal, diagnostics);
                else if (node is BoundTable table)
                    CheckTable(
                        table, hir, analysis, symbols, moduleLookup, hir.Name,
                        injectionScope, functions, temporal, diagnostics);
            }
        }
        return diagnostics;
    }

    internal static IReadOnlyDictionary<SyntaxNode, VariantDomain> SubjectUnions(
        ParsedModule module, SymbolTable symbols, IReadOnlyList<ParsedModule> allModules,
        ModuleAnalysis analysis) =>
        SubjectUnions(HirBinder.BindOver(module, analysis), symbols);

    internal static IReadOnlyDictionary<SyntaxNode, VariantDomain> SubjectUnions(
        BoundModule hir, SymbolTable symbols)
    {
        var analysis = hir.Analysis;
        var unions = new Dictionary<SyntaxNode, VariantDomain>(RejectionSites.ReferenceComparer<SyntaxNode>.Instance);
        var moduleLookup = analysis.ModuleLookup;
        var injectionScope = analysis.VariantInjectionScope();
        foreach (var root in TransitionAnalyzer.AllHirRoots(hir))
        {
            foreach (var node in HirWalk.DescendantsAndSelf(root))
            {
                if (node is BoundMatch match)
                {
                    var scope = hir.ScopeAt(match);
                    if (SubjectTypingOf(
                            match.Subject, scope, analysis, symbols,
                            moduleLookup, hir.Name, injectionScope).Union is { } union)
                        unions[match.Subject.Syntax] = union;
                }
                else if (node is BoundTable table)
                {
                    var scope = hir.ScopeAt(table);
                    foreach (var input in table.Inputs)
                        if (SubjectTypingOf(
                                input, scope, analysis, symbols,
                                moduleLookup, hir.Name, injectionScope).Union is { } union)
                            unions[input.Syntax] = union;
                }
            }
        }
        return unions;
    }

    private static void CheckTransitionPatterns(
        BoundModule hir, SymbolTable symbols, ModuleAnalysis analysis,
        VariantDomains.InjectionScope injectionScope, List<Diagnostic> diagnostics)
    {
        foreach (var declaration in hir.TargetDeclarations)
        {
            BoundTransitions? transitions;
            if (declaration is BoundRecordDecl record)
            {
                if (record.Transitions is null || TransitionAnalyzer.IsRefusedDecoration(record, record.Transitions, hir))
                    continue;
                transitions = record.Transitions;
            }
            else if (declaration is BoundUnionDecl union)
            {
                transitions = union.Transitions;
            }
            else
            {
                continue;
            }
            if (transitions is null)
                continue;

            var name = declaration.Name;
            var owner = analysis.BindType(WrittenType.Simple(name, declaration.Location));
            var state = owner is null ? null
                : transitions.TargetField is { } field ? analysis.MemberTypeOf(owner, field)
                : declaration is BoundUnionDecl ? owner
                : null;
            var states = state is null ? null : analysis.VariantDomainOf(state, injectionScope);
            var statesText = transitions.TargetField is { } governed
                ? $"the field '{governed}' of '{name}' the arrow leaves"
                : $"the state of '{name}' the arrow leaves";

            void Sources(BoundTransitionArrow arrow)
            {
                if (arrow.Inherited || states is null || arrow.SourcePatterns.IsEmpty)
                    return;
                foreach (var source in arrow.SourcePatterns)
                    if (source.WrittenName is null)
                        Judge(source, states, statesText, Site.Source);
            }

            void Judge(BoundPattern pattern, VariantDomain union, string subjectText, Site site)
            {
                var cased = pattern.Case;
                if (VariantNameOf(cased) is not { } variant)
                    return;
                if (cased.UnionOwner is null && !union.Declares(variant))
                    return;
                var binders = new HashSet<string>(
                    pattern.Binders.Select(binder => binder.Name), StringComparer.Ordinal);
                CheckPattern(pattern, union, subjectText, symbols, analysis, injectionScope, site, diagnostics, binders);
            }

            foreach (var entry in transitions.Entries)
                foreach (var arrow in entry.Arrows)
                    Sources(arrow);
            foreach (var group in transitions.Handles)
            {
                var events = (group.Union.Type ?? group.Union.Bind(analysis)) is { } bound
                    ? analysis.VariantDomainOf(bound, injectionScope)
                    : null;
                foreach (var fact in group.Facts)
                {
                    if (events is not null && fact.HeadPattern is { } head && head.WrittenName is null)
                        Judge(head, events, $"the facts of '{group.Union.Head}' in '{name}'", Site.Head);
                    foreach (var arrow in fact.Arrows)
                        Sources(arrow);
                }
            }
        }
    }

    private static void CheckMatch(
        BoundMatch match,
        BoundModule hir,
        ModuleAnalysis analysis,
        SymbolTable symbols,
        IReadOnlyDictionary<string, ParsedModule> moduleLookup,
        string consumingModule,
        VariantDomains.InjectionScope injectionScope,
        Dictionary<string, FunctionDeclarationSyntax> functions,
        TemporalRejectionSites.Sites temporal,
        List<Diagnostic> diagnostics)
    {
        var conversions = temporal.ByNode;
        var scope = hir.ScopeAt(match);
        var binders = scope?.Binders ?? EmptyBinders;
        IReadOnlyList<BoundMatchArm> arms = match.Arms;

        if (SyntaxView.Of(match.Subject.Syntax) is { } subjectView
            && TemporalRejectionSites.InitializerOf(subjectView, analysis.Facts) is CallExpressionSyntax call
            && temporal.Decisions.TryGetValue(call, out var decision)
            && decision.NarrowedBy is { } constructor)
        {
            var member = decision.Member;
            var kinds = TemporalMembers.RejectionKindsOf(member.Receiver, member.Name);
            var impossible = new List<(BoundMatchArm Arm, string Kind)>();
            var remaining = new List<BoundMatchArm>();
            foreach (var arm in match.Arms)
            {
                if (VariantNameOf(arm.Pattern) is { } kind
                    && kinds.Contains(kind)
                    && (arm.Pattern.UnionOwner is null
                        || analysis.PatternQualifierNames(arm.Pattern.Syntax, member.Rejects!, VariantDomains.BuiltInModule)))
                {
                    impossible.Add((arm, kind));
                }
                else
                {
                    remaining.Add(arm);
                }
            }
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
                arm.Pattern.View is not { } patternView
                || WrittenOwners.PatternOwnerPrefix(patternView, analysis) is null
                || analysis.BindPatternQualifier(arm.Pattern.Syntax) is not null).ToList();
            if (checkable.Count == 0) return;
            arms = checkable;
        }

        if (match.Handled is { } handling)
        {
            var subjectText = $"match subject '{TransitionAnalyzer.DescribeSubject(match.Subject)}'";
            var success = handling.SuccessType(analysis);
            var successUnion = success is null ? null : analysis.VariantDomainOf(success, injectionScope);
            foreach (var arm in arms)
            {
                if (arm.Pattern is BoundWildcardPattern) continue;
                var cased = arm.Pattern.Case;
                if (cased is BoundVariantPattern { Head: null } or BoundEnumPattern
                    && cased.WrittenPath is { } readParts
                    && BoundModule.SymbolOf(cased) is not BoundVariantSymbol
                    && analysis.CaseMemberReadOf(readParts) is { } caseRead)
                {
                    if (caseRead.Lacks is null)
                        diagnostics.Add(new Diagnostic(
                            DiagnosticCodes.QualifiedPatternOverNonUnion,
                            $"Pattern '{string.Join(".", readParts)}' is a value, not a kind or a case of the success value "
                            + $"of the {subjectText}. An arm of the handling form is a kind, a case or literal of the "
                            + "success value, a name that binds it, or `_`; compare with a value in an `if` instead.",
                            DiagnosticSeverity.Error,
                            cased.Location));
                    continue;
                }
                if (!RejectionSites.IsValueArm(handling, arm.Pattern.Syntax, analysis))
                {
                    if (RejectionSites.ErrorDomainOfArm(handling, arm.Pattern.Syntax, moduleLookup) is not { } errors)
                    {
                        if (handling.Owners is null)
                            return;
                        continue;
                    }
                    var before = diagnostics.Count;
                    CheckPattern(
                        arm.Pattern, errors, subjectText, symbols, analysis, injectionScope,
                        Site.MatchArm, diagnostics, binders);
                    if (diagnostics.Count == before
                        && VariantNameOf(arm.Pattern) is { } kind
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
                        injectionScope, Site.MatchArm, diagnostics, binders);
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

        var scopeNames = scope is not null ? TransitionAnalyzer.ScopeNames(scope) : EmptyScope;
        var matchSubject = ValuePathSubjectOf(
            match.Subject, scope, scopeNames, analysis, symbols, functions, conversions, injectionScope);
        var cause = CallCause.Of(match.Subject, scopeNames, symbols, functions, conversions, analysis);
        foreach (var arm in arms)
            CheckValuePaths(
                arm.Pattern, match.Subject, matchSubject, binders, analysis,
                injectionScope, Site.MatchArm, diagnostics, cause);
        var (union, noVariants) = SubjectTypingOf(
            match.Subject, scope, analysis, symbols, moduleLookup, consumingModule, injectionScope);
        if (union is null)
        {
            CheckUntypedCallback(match, arms, diagnostics);
            if (noVariants is not null && !MayReject(match.Subject, scope, scopeNames, analysis, symbols, functions, conversions))
            {
                var isOption = analysis.ResolveBaseType(noVariants)?.Base.Identity
                    is BoundTypeIdentity.BuiltIn { Name: "Option" };
                foreach (var arm in arms)
                {
                    if (isOption)
                        CheckQualifiedRejection(arm.Pattern, analysis, diagnostics, cause);
                    CheckBareName(
                        arm.Pattern, noVariants, match.Subject, Site.MatchArm, analysis, symbols, diagnostics, cause);
                    CheckSubPattern(
                        arm.Pattern, noVariants,
                        $"the payload of match subject '{TransitionAnalyzer.DescribeSubject(match.Subject)}'",
                        symbols, analysis, injectionScope, Site.MatchArm, diagnostics, binders,
                        nested: false, cause);
                }
            }
            return;
        }
        var matchSubjectText = $"match subject '{TransitionAnalyzer.DescribeSubject(match.Subject)}'";
        foreach (var arm in arms)
            CheckPattern(
                arm.Pattern, union, matchSubjectText, symbols, analysis, injectionScope,
                Site.MatchArm, diagnostics, binders, cause);
    }

    private static void CheckTable(
        BoundTable table,
        BoundModule hir,
        ModuleAnalysis analysis,
        SymbolTable symbols,
        IReadOnlyDictionary<string, ParsedModule> moduleLookup,
        string consumingModule,
        VariantDomains.InjectionScope injectionScope,
        Dictionary<string, FunctionDeclarationSyntax> functions,
        TemporalRejectionSites.Sites temporal,
        List<Diagnostic> diagnostics)
    {
        var conversions = temporal.ByNode;
        var scope = hir.ScopeAt(table);
        var scopeNames = scope is not null ? TransitionAnalyzer.ScopeNames(scope) : EmptyScope;
        var binders = scope?.Binders ?? EmptyBinders;
        var columns = table.Inputs
            .Select(v => (
                Subject: v,
                Typing: SubjectTypingOf(
                    v, scope, analysis, symbols, moduleLookup, consumingModule, injectionScope)))
            .ToList();
        var columnSubjects = table.Inputs
            .Select(v => ValuePathSubjectOf(
                v, scope, scopeNames, analysis, symbols, functions, conversions, injectionScope))
            .ToList();
        foreach (var row in table.Rows)
        {
            var width = Math.Min(row.Patterns.Length, columns.Count);
            for (var col = 0; col < width; col++)
                CheckValuePaths(
                    row.Patterns[col], columns[col].Subject, columnSubjects[col], binders, analysis,
                    injectionScope, Site.TableRow, diagnostics);
            for (var col = 0; col < width; col++)
            {
                if (columns[col].Typing.Union is { } union)
                    CheckPattern(
                        row.Patterns[col], union,
                        $"table input '{TransitionAnalyzer.DescribeSubject(columns[col].Subject)}'",
                        symbols, analysis, injectionScope, Site.TableRow, diagnostics, binders);
                else if (columns[col].Typing.NoVariants is { } noVariants)
                {
                    CheckBareName(
                        row.Patterns[col], noVariants, columns[col].Subject, Site.TableRow, analysis,
                        symbols, diagnostics);
                    CheckSubPattern(
                        row.Patterns[col], noVariants,
                        $"the payload of table input '{TransitionAnalyzer.DescribeSubject(columns[col].Subject)}'",
                        symbols, analysis, injectionScope, Site.TableRow, diagnostics, binders,
                        nested: false);
                }
            }
        }
    }

    private static string? VariantNameOf(BoundPattern pattern) => pattern switch
    {
        BoundAsPattern @as => VariantNameOf(@as.Inner),
        BoundVariantPattern { Head: { } head } variant => head.WrittenName is { } headName
            ? headName != "_" && !HirReader.IsValueName(headName) ? variant.Variant : null
            : head.WrittenPath is { Count: >= 1 } && variant.Variant.Length > 0 ? variant.Variant : null,
        BoundVariantPattern { Variant.Length: > 0 } variant => variant.Variant,
        BoundEnumPattern { Member.Length: > 0 } @enum => @enum.Member,
        BoundTypeCasePattern typeCase => typeCase.CaseType.CaseName,
        BoundRecordPattern { Head: { Arity: > 0 } head } => head.CaseName,
        BoundRecordPattern { WrittenTypeName: { Length: > 0 } name } =>
            name.Substring(name.LastIndexOf('.') + 1),
        _ => null,
    };

    /// <summary>Whether <paramref name="pattern"/> is a qualified name of a rejection, such as <c>Fault.Low</c>.</summary>
    private static bool NamesARejection(BoundPattern pattern, ModuleAnalysis analysis)
    {
        var cased = pattern.Case;
        return cased is BoundVariantPattern { Head: null } or BoundEnumPattern
            && cased.WrittenPath is { Count: >= 2 } parts
            && BoundModule.SymbolOf(cased) switch
            {
                BoundVariantSymbol variant => analysis.ResolvedDeclarationOf(variant.Owner)?.Kind == TypeDeclarationKind.Error,
                BoundMemberSymbol { Owner: null, ExampleOwner: null } =>
                    analysis.BindPatternQualifier(cased.Syntax) is { } owner
                    && analysis.DeclaresInlineRejection(owner, parts[parts.Count - 1]),
                _ => false,
            };
    }

    private static void CheckQualifiedRejection(
        BoundPattern pattern, ModuleAnalysis analysis, List<Diagnostic> diagnostics, CallCause? cause = null)
    {
        var cased = pattern.Case;
        if (NamesARejection(pattern, analysis))
            diagnostics.Add(new Diagnostic(
                DiagnosticCodes.ForeignUnionVariantPattern,
                $"Pattern '{string.Join(".", cased.WrittenPath!)}' names a rejection that this match does not handle. "
                + (cause?.For(pattern, analysis) is { } why ? $"The arm can never match. {why}" : "The arm can never match."),
                DiagnosticSeverity.Error, cased.Location));
    }

    private static DeclaredTypeSubject? ValuePathSubjectOf(
        BoundExpr subjectExpr,
        BoundScope? scope,
        Dictionary<string, string> scopeNames,
        ModuleAnalysis analysis,
        SymbolTable symbols,
        Dictionary<string, FunctionDeclarationSyntax> functions,
        IReadOnlyDictionary<CallExpressionSyntax, TemporalMembers.Member> conversions,
        VariantDomains.InjectionScope injectionScope)
    {
        if (MayReject(subjectExpr, scope, scopeNames, analysis, symbols, functions, conversions))
            return null;
        var bound = SubjectBoundTypeOf(subjectExpr, scope, scopeNames, analysis);
        return bound is not null
            ? DeclaredTypeSubjects.ResolveBound(bound, analysis, injectionScope)
            : null;
    }

    private static BoundType? SubjectBoundTypeOf(
        BoundExpr subject,
        BoundScope? scope,
        Dictionary<string, string> scopeNames,
        ModuleAnalysis analysis)
    {
        var unwrapped = HirBinder.Unwrap(subject);
        if (unwrapped.Type is { } known)
            return known;
        if (subject.Type is { } slotted)
            return slotted;
        if (scope is not null)
            return HirReader.After.Read(subject.Syntax, scopeNames, scope.Types, scope.BoundTypes, analysis);
        return null;
    }

    private readonly record struct ValuePathPosition(
        BoundNode Node, BoundType? Slot, string? Describes, BoundPattern? Pattern);

    private static void CheckValuePaths(
        BoundPattern pattern,
        BoundExpr subjectExpr,
        DeclaredTypeSubject? subject,
        ISet<string> binders,
        ModuleAnalysis analysis,
        VariantDomains.InjectionScope injectionScope,
        Site where,
        List<Diagnostic> diagnostics,
        CallCause? cause = null)
    {
        if (subject is null)
            return;
        pattern = pattern.Case;
        var positions = new List<ValuePathPosition>();
        if (QualifiedCaseHead(pattern, analysis) is not null)
            positions.Add(new ValuePathPosition(pattern, subject.Bound, null, pattern));
        Gather(pattern, subject.Bound, null);

        void Gather(BoundPattern root, BoundType? rootSlot, string? rootDescribes)
        {
            var found = new List<ValuePathPosition>();
            Collect(root, root, rootSlot, rootDescribes, found);
            foreach (var at in found)
            {
                positions.Add(at);
                if (at.Pattern is { } nestedPattern
                    && ReferenceEquals(at.Node, nestedPattern)
                    && QualifiedCaseHead(nestedPattern, analysis) is not null)
                    Gather(nestedPattern, at.Slot, at.Describes);
            }
        }

        void Collect(
            BoundPattern current, BoundPattern root, BoundType? currentSlot, string? currentDescribes,
            List<ValuePathPosition> found)
        {
            switch (current)
            {
                case BoundWildcardPattern or BoundBinderPattern or BoundComparisonPattern or BoundEnumPattern:
                    found.Add(new ValuePathPosition(current, currentSlot, currentDescribes, current));
                    return;

                case BoundVariantPattern variant:
                    if (variant.Head is null
                        || (!ReferenceEquals(current, root) && QualifiedCaseHead(current, analysis) is not null))
                    {
                        found.Add(new ValuePathPosition(current, currentSlot, currentDescribes, current));
                        return;
                    }
                    foreach (var pos in variant.Positions)
                        Collect(pos.Pattern, root, pos.Pattern.Slot, pos.Describes, found);
                    return;

                case BoundRecordPattern record:
                    if (!ReferenceEquals(current, root) && QualifiedCaseHead(current, analysis) is not null)
                    {
                        found.Add(new ValuePathPosition(current, currentSlot, currentDescribes, current));
                        return;
                    }
                    foreach (var pos in record.Positions)
                        Collect(pos.Pattern, root, pos.Pattern.Slot, pos.Describes, found);
                    return;

                case BoundLiteralPattern lit:
                {
                    var unwrapped = HirBinder.Unwrap(lit.Value);
                    if (unwrapped is BoundLiteral)
                        found.Add(new ValuePathPosition(unwrapped, currentSlot, currentDescribes, current));
                    else if (unwrapped is BoundUnary { Operator: "-" or "+", Operand: var op }
                             && HirBinder.Unwrap(op) is BoundLiteral innerLit)
                        found.Add(new ValuePathPosition(innerLit, currentSlot, currentDescribes, current));
                    return;
                }

                case BoundValuePattern val:
                {
                    var unwrapped = HirBinder.Unwrap(val.Value);
                    if (unwrapped is BoundPath or BoundMemberAccess or BoundFieldReference { SelfObject: not null }
                        or BoundBinary or BoundLiteral or BoundReference { WrittenName: not null })
                        found.Add(new ValuePathPosition(unwrapped, currentSlot, currentDescribes, current));
                    else if (unwrapped is BoundUnary { Operator: "-" or "+", Operand: var op }
                             && HirBinder.Unwrap(op) is BoundLiteral innerLit)
                        found.Add(new ValuePathPosition(innerLit, currentSlot, currentDescribes, current));
                    return;
                }

                case BoundAsPattern @as:
                    Collect(@as.Inner, root, @as.Inner.Slot ?? currentSlot, currentDescribes, found);
                    return;

                case BoundSomePattern some:
                    foreach (var pos in some.Positions)
                        Collect(pos.Pattern, root, pos.Pattern.Slot, pos.Describes, found);
                    return;
            }
        }

        foreach (var at in positions)
        {
            var atTopLevel = SameSyntax.Instance.Equals(at.Node, pattern);
            // The case that holds the position does not exist, and that is already the report.
            if (!atTopLevel && string.IsNullOrEmpty(at.Describes)) continue;
            var slot = new Slot(
                at.Node,
                atTopLevel ? subject
                : at.Slot is { } held ? DeclaredTypeSubjects.ResolveBound(held, analysis, injectionScope)
                : null,
                at.Describes);

            if (slot.Node is BoundLiteral literal)
            {
                ReportLiteralOverAggregate(literal, slot, atTopLevel, subjectExpr, where, diagnostics);
                continue;
            }

            if (slot.Node.WrittenPath is { Count: >= 1 } dottedParts)
            {
                if (!binders.Contains(dottedParts[0]) && analysis.HasTwoExampleRoots(dottedParts))
                    continue;
                if (analysis.EnumReadThroughAHolder(dottedParts, at.Slot ?? analysis.Facts.PatternSlotOf(slot.Node.Syntax)) is not null)
                    continue;
                if (BoundModule.SymbolOf(slot.Node) is not BoundVariantSymbol
                    && analysis.CaseMemberReadOf(dottedParts) is { Lacks: not null })
                    continue;
            }

            string? text;
            bool isValue;
            if (slot.Node.WrittenPath is { } qualifiedParts)
            {
                text = string.Join(".", qualifiedParts);
                isValue = IsValuePath(slot.Node, qualifiedParts, binders, analysis, injectionScope);
            }
            else if (slot.Node is BoundMemberAccess or BoundFieldReference { SelfObject: not null }
                     && MemberPathText((BoundExpr)slot.Node, binders) is { } memberText)
            {
                text = memberText;
                isValue = true;
            }
            else if (at.Pattern is { } casePattern && ReferenceEquals(at.Node, casePattern)
                     && (casePattern is BoundVariantPattern { Head: not null } or BoundRecordPattern))
            {
                text = QualifiedCaseHead(casePattern, analysis);
                isValue = false;
            }
            else
            {
                text = null;
                isValue = false;
            }

            if (text is null) continue;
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

            if (slot.Subject is { Identity: { HasVariants: true, UnionName: null } } && (!atTopLevel || !NamesARejection(pattern, analysis)))
            {
                diagnostics.Add(new Diagnostic(
                    DiagnosticCodes.QualifiedPatternOverNonUnion,
                    $"Pattern '{text}' is not a case of {position}, whose type is an Option. "
                    + "A pattern over an Option is `Some(…)`, `None`, a name that binds it or `_`; "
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
        BoundLiteral literal,
        Slot slot,
        bool atTopLevel,
        BoundExpr subjectExpr,
        Site where,
        List<Diagnostic> diagnostics)
    {
        if (slot.Subject is not { Identity: { HasVariants: false, TerminalTypeName: { } type }, Terminal: TerminalKind.Aggregate } typed)
            return;
        // A declaration that takes a built-in name is already TRULIC2003.
        if (SymbolTable.AllBuiltInTypeNames(includeErrorTypes: true).Contains(type, StringComparer.Ordinal)) return;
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
            $"Pattern '{literal.Value}' is {TypeProse.ArticleFor(literal.Kind.ToString()) ?? "a"} {literal.Kind} literal, and {position} {subjectType}, "
            + $"which no literal spells, so the {NounOf(where)} can never match. "
            + $"A pattern over {over} is {remedy}; compare with a value in an `if` instead.",
            DiagnosticSeverity.Error,
            literal.Location));
    }

    private static string? MemberPathText(BoundExpr member, ISet<string> binders) =>
        HirBinder.Unwrap(member) switch
        {
            BoundMemberAccess { Object: var obj, Member: var name } =>
                MemberRootOrPrefix(obj, binders) is { } prefix ? $"{prefix}.{name}" : null,
            BoundFieldReference { SelfObject: { } self, Name: var name } =>
                MemberRootOrPrefix(self, binders) is { } prefix ? $"{prefix}.{name}" : null,
            _ => null,
        };

    private static string? MemberRootOrPrefix(BoundExpr node, ISet<string> binders) =>
        HirBinder.Unwrap(node) switch
        {
            BoundReference { WrittenName: { } root } when binders.Contains(root) => root,
            BoundMemberAccess inner => MemberPathText(inner, binders),
            BoundFieldReference { SelfObject: not null } inner => MemberPathText(inner, binders),
            _ => null,
        };

    private static bool IsValuePath(
        BoundNode node,
        IReadOnlyList<string> parts,
        ISet<string> binders,
        ModuleAnalysis analysis,
        VariantDomains.InjectionScope injectionScope) =>
        parts.Count >= 2
        && (analysis.ExampleRoot(parts) is not null
            || BoundModule.SymbolOf(node) is not BoundVariantSymbol && analysis.CaseMemberReadOf(parts) is not null
            || binders.Contains(parts[0])
            && (analysis.BindPatternQualifier(node.Syntax) is not { } qualifier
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
        BoundMatch match,
        IReadOnlyList<BoundMatchArm> arms,
        List<Diagnostic> diagnostics)
    {
        if (HirBinder.Unwrap(match.Subject) is not BoundBinderReference
            {
                WrittenName: { } subjectName,
                Type: null,
                Symbol: BoundLambdaParameterSymbol,
            })
            return;

        foreach (var arm in arms)
        {
            if (BareVariantName(arm.Pattern) is not { } variant) continue;
            diagnostics.Add(new Diagnostic(
                DiagnosticCodes.VariantPatternOverUntypedCallback,
                $"Match arm names variant '{variant}', but '{subjectName}' is a callback parameter "
                + "with no Trulic type: nothing types the receiver of its call, so the arm answers "
                + "to no union.",
                DiagnosticSeverity.Error,
                arm.Pattern.Location));
        }
    }

    private static string? BareVariantName(BoundPattern pattern) => pattern.Case switch
    {
        BoundVariantPattern { Head: null, WrittenName: { } name } when !HirReader.IsValueName(name) => name,
        BoundEnumPattern { WrittenName: { } name } when !HirReader.IsValueName(name) => name,
        BoundVariantPattern { Head.WrittenName: { } name } when !HirReader.IsValueName(name) => name,
        _ => null,
    };

    private readonly record struct Slot(BoundNode Node, DeclaredTypeSubject? Subject, string? Describes);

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

    private static (VariantDomain? Union, BoundType? NoVariants) SubjectTypingOf(
        BoundExpr subject,
        BoundScope? scope,
        ModuleAnalysis analysis,
        SymbolTable symbols,
        IReadOnlyDictionary<string, ParsedModule> moduleLookup,
        string consumingModule,
        VariantDomains.InjectionScope injectionScope)
    {
        var scopeNames = scope is not null ? TransitionAnalyzer.ScopeNames(scope) : EmptyScope;
        var bound = SubjectBoundTypeOf(subject, scope, scopeNames, analysis);
        if (bound is not null)
        {
            var domain = analysis.VariantDomainOf(bound, injectionScope);
            if (domain is not null)
                return (domain, null);
            var resolved = analysis.ResolveBaseType(bound)?.Base;
            var declaresNoVariants = resolved?.Identity switch
            {
                BoundTypeIdentity.BuiltIn => true,
                BoundTypeIdentity.Declared =>
                    analysis.DeclarationOf(resolved)?.Declaration is RecordDeclarationSyntax or TraitDeclarationSyntax,
                _ => false,
            };
            return (null, declaresNoVariants ? bound : null);
        }
        if (HirReader.OwnsBoundResult(subject.Syntax, scopeNames))
            return (null, null);

        var declared = HirReader.After.TypeNameOf(subject.Syntax, scopeNames, analysis);
        return declared is null
            ? (null, null)
            : (VariantDomains.DomainThroughAliases(
                declared, symbols, moduleLookup, consumingModule), null);
    }

    /// <summary>Whether <paramref name="subject"/> calls a member of its receiver's type, not a declared function the
    /// receiver is the first argument of.</summary>
    private static bool IsMemberCall(SyntaxView? subject, IReadOnlyDictionary<string, string> scope, ModuleAnalysis analysis) =>
        subject is CallExpressionSyntax call && analysis.ReceiverCallOf(call) is null
        && (call.Target is MemberAccessExpressionSyntax
            || call.Target is QualifiedNameExpressionSyntax { Parts.Count: >= 2 } path && scope.ContainsKey(path.Parts[0]));

    private static bool IsMemberCall(BoundExpr subject, Dictionary<string, string> scope, ModuleAnalysis analysis) =>
        IsMemberCall(SyntaxView.Of(subject.Syntax), scope, analysis);

    private static bool MayReject(
        BoundExpr subject,
        BoundScope? scope,
        Dictionary<string, string> scopeNames,
        ModuleAnalysis analysis,
        SymbolTable symbols,
        Dictionary<string, FunctionDeclarationSyntax> functions,
        IReadOnlyDictionary<CallExpressionSyntax, TemporalMembers.Member> conversions)
    {
        var unwrapped = HirBinder.Unwrap(subject);
        if (unwrapped is not (BoundCall or BoundIt))
            return false;
        if (unwrapped is BoundCall boundCall && IsMemberCall(boundCall, scopeNames, analysis))
            return SyntaxView.Of(boundCall.Syntax) is CallExpressionSyntax call && conversions.ContainsKey(call);
        var (qualifier, name) = CalleeNameOf(unwrapped, analysis, functions);
        return name is null
            || RejectionSites.ResolveCallee(qualifier, name, symbols, functions) is not { } callee
            || ExternContracts.GetEffectiveRejects(callee) is not null
               && !(SubjectBoundTypeOf(subject, scope, scopeNames, analysis) is { } read
                    && analysis.ResolveBaseType(read)?.Base.Identity is not BoundTypeIdentity.BuiltIn { Name: "Result" });
    }

    internal sealed record LetRejectionOrigin(
        LetStatementSyntax Binding,
        CallExpressionSyntax Call,
        string CalleeDescription,
        IReadOnlyList<VariantDomain> Owners,
        string? NoHandlingReason)
    {
        public bool HasHandlingForm => NoHandlingReason is null;

        public bool MatchesPattern(BoundPattern pattern, ModuleAnalysis analysis) =>
            PatternNamesOwner(pattern, Owners, analysis);
    }

    internal static LetRejectionOrigin? LetRejectionOriginOf(
        BoundExpr subject,
        IReadOnlyDictionary<string, string> scope,
        SymbolTable symbols,
        IReadOnlyDictionary<string, FunctionDeclarationSyntax> functions,
        IReadOnlyDictionary<CallExpressionSyntax, TemporalMembers.Member> conversions,
        ModuleAnalysis analysis)
    {
        var unwrapped = HirBinder.Unwrap(subject);
        if (unwrapped.WrittenName is null || unwrapped.Synthesized)
            return null;
        LetStatementSyntax? binding = null;
        SyntaxView? current = SyntaxView.Of(unwrapped.Syntax);
        var visited = new HashSet<SyntaxNode>(RejectionSites.ReferenceComparer<SyntaxNode>.Instance);
        while (current is NameExpressionSyntax && visited.Add(current.Node) && analysis.Facts.LetReadBy(current) is { } letStmt)
        {
            binding = letStmt;
            current = letStmt.Value;
        }
        if (binding is null || current is not CallExpressionSyntax initCall)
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

        if (initCall.Target is { } initTarget
            && analysis.AliasCall(initTarget) is { } plan
            && analysis.DeclarationOf(plan.AliasType) is { Declaration: TypeAliasDeclarationSyntax alias } decl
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
        BoundNode node, IReadOnlyList<VariantDomain> owners, ModuleAnalysis analysis)
    {
        if (node is BoundPattern bp)
            node = bp.Case;
        string? member = node switch
        {
            BoundVariantPattern vp => VariantNameOf(vp),
            BoundEnumPattern ep => ep.Member.Length > 0 ? ep.Member : null,
            BoundRecordPattern rp => rp.WrittenTypeName.Length > 0
                ? rp.WrittenTypeName.Substring(rp.WrittenTypeName.LastIndexOf('.') + 1)
                : null,
            BoundPath { Parts.Length: >= 1 } p => p.Parts[p.Parts.Length - 1],
            _ => null,
        };
        if (member is null || member.Length == 0)
            return false;

        BoundType? owner;
        if (node is BoundVariantPattern { Head: { } callHead })
        {
            var headExpr = HirBinder.Unwrap(callHead);
            if (headExpr.WrittenPath is null)
                return owners.Any(o => o.Declares(member));
            owner = BoundModule.SymbolOf(headExpr) is BoundVariantSymbol variant
                ? variant.Owner
                : analysis.BindPatternQualifier(headExpr.Syntax);
        }
        else if (node is BoundVariantPattern or BoundEnumPattern or BoundPath && node.WrittenPath is not null)
        {
            owner = BoundModule.SymbolOf(node) is BoundVariantSymbol variant
                ? variant.Owner
                : analysis.BindPatternQualifier(node.Syntax);
        }
        else if (node is BoundRecordPattern { Head: { } recordHead } && recordHead.Head.LastIndexOf('.') is var dot and > 0)
        {
            owner = analysis.ConstructType(
                WrittenType.Simple(recordHead.Head[..dot], recordHead.Location));
        }
        else
        {
            return owners.Any(o => o.Declares(member));
        }

        if (owner is null)
            return false;
        if (analysis.VariantDomainOf(owner, analysis.VariantInjectionScope()) is { } domain
            && owners.Any(o => string.Equals(o.Name, domain.Name, StringComparison.Ordinal)
                && string.Equals(o.DeclaringModule, domain.DeclaringModule, StringComparison.Ordinal)))
            return true;
        return analysis.DeclarationOf(owner) is { Declaration: TypeAliasDeclarationSyntax alias } decl
            && owners.Any(o => o.IsAliasRejection
                && string.Equals(o.Name, alias.Name, StringComparison.Ordinal)
                && string.Equals(o.DeclaringModule, decl.Module.Name, StringComparison.Ordinal));
    }

    private sealed record CallCause(string Text, IReadOnlyList<VariantDomain> Owners)
    {
        public static CallCause? Of(
            BoundExpr subject,
            Dictionary<string, string> scope,
            SymbolTable symbols,
            Dictionary<string, FunctionDeclarationSyntax> functions,
            IReadOnlyDictionary<CallExpressionSyntax, TemporalMembers.Member> conversions,
            ModuleAnalysis analysis)
        {
            var unwrapped = HirBinder.Unwrap(subject);
            if (unwrapped is BoundReference { WrittenName: { } subjectName }
                && LetRejectionOriginOf(unwrapped, scope, symbols, functions, conversions, analysis) is { } origin)
            {
                var propagated =
                    $"The rejection of {origin.CalleeDescription} already propagated at `let {origin.Binding.Name}` "
                    + $"(line {origin.Binding.Location.Line}), so '{subjectName}' holds only the success value";
                var guidance = origin.NoHandlingReason is { } noHandling
                    ? ". " + char.ToUpperInvariant(noHandling[0]) + noHandling[1..] + "; remove the arm."
                    : $"; match `{TransitionAnalyzer.DescribeSubject(origin.Call)}` directly to handle it.";
                return new CallCause(propagated + guidance, origin.Owners);
            }
            if (unwrapped is not (BoundCall or BoundIt) || IsMemberCall(unwrapped, scope, analysis))
                return null;
            var (qualifier, name) = CalleeNameOf(unwrapped, analysis, functions);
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

        public string? For(BoundNode pattern, ModuleAnalysis analysis) =>
            PatternNamesOwner(pattern, Owners, analysis) ? Text : null;
    }

    private static (string? Qualifier, string? Name) CalleeNameOf(
        BoundExpr subject, ModuleAnalysis analysis, Dictionary<string, FunctionDeclarationSyntax> functions) =>
        SyntaxView.Of(subject.Syntax) is { } view ? CalleeNameOf(view, analysis, functions) : (null, null);

    private static (string? Qualifier, string? Name) CalleeNameOf(
        SyntaxView subject, ModuleAnalysis analysis, IReadOnlyDictionary<string, FunctionDeclarationSyntax> functions)
    {
        var target = subject is CallExpressionSyntax call ? call.Target : subject;
        var underTest = target is ItExpressionSyntax && analysis.Facts.SymbolOf(target) is Symbol.Declaration declaration
            && functions.TryGetValue(declaration.Name, out var function) ? function : null;
        if (SubjectApplications.AppliedFunction(subject, underTest) is { } applied)
            return (null, applied.Name);
        if (subject is CallExpressionSyntax receiverCall && RejectionSites.CallSiteOf(receiverCall, analysis) is { OnReceiver: true } site)
            return (site.Qualifier, site.Name);
        return target switch
        {
            NameExpressionSyntax { Name: { } name } => (null, name),
            QualifiedNameExpressionSyntax { Parts.Count: >= 2 } path =>
                (string.Join(".", path.Parts.Take(path.Parts.Count - 1)), path.Parts[path.Parts.Count - 1]),
            _ => (null, null),
        };
    }

    private static string? QualifiedCaseHead(BoundPattern pattern, ModuleAnalysis analysis) => pattern switch
    {
        BoundVariantPattern { Head: { WrittenPath: { } parts } } => string.Join(".", parts),
        BoundRecordPattern { Head: { } head }
            when head.Head.LastIndexOf('.') is var dot and > 0
                 && analysis.ConstructType(head.WrittenType) is null
                 && analysis.ConstructType(WrittenType.Simple(head.Head[..dot], head.Location)) is { } owner
                 && analysis.VariantDomainOf(owner, analysis.VariantInjectionScope()) is { } domain
                 && domain.Declares(head.Head[(dot + 1)..]) =>
            head.Head,
        _ => null,
    };

    private static bool BraceCaseHead(BoundRecordPattern record, ModuleAnalysis analysis, SymbolTable symbols) =>
        record.Head is { } head && head.Head.Length > 0 && head.Head.IndexOf('.') < 0
        && analysis.ConstructType(head.WrittenType) is null
        && UnionsDeclaring(head.Head, symbols).Count > 0;

    private static SortedSet<string> UnionsDeclaring(string member, SymbolTable symbols)
    {
        var owners = new SortedSet<string>(StringComparer.Ordinal);
        foreach (var entry in symbols.AllTypes)
            if (VariantDomains.DomainOf(entry, symbols) is { } owner && owner.Declares(member))
                owners.Add(owner.Name);
        return owners;
    }

    private static void CheckBareName(
        BoundPattern pattern,
        BoundType subjectType,
        BoundExpr subject,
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
        BoundPattern pattern,
        BoundType subjectType,
        string subjectNoun,
        string described,
        Site site,
        ModuleAnalysis analysis,
        SymbolTable symbols,
        List<Diagnostic> diagnostics,
        CallCause? cause = null)
    {
        var matched = pattern.Case;
        var siteNoun = NounOf(site);
        var subjectText = $"{described} {MapEntry.TypeClause(subjectType, '\'')}";

        // `Some(…)` and `None` are the cases of an Option, and of nothing else.
        if (matched is BoundSomePattern or BoundNonePattern)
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

        (string Name, SourceLocation Location)? head = matched switch
        {
            BoundVariantPattern { Head: { WrittenName: { } targetName } target } => (targetName, target.Location),
            BoundRecordPattern brace when BraceCaseHead(brace, analysis, symbols) => (brace.Head!.Head, brace.Head.Location),
            BoundVariantPattern { Head: null, WrittenName: { } bareName } => (bareName, matched.Location),
            BoundEnumPattern { WrittenName: { } enumName } => (enumName, matched.Location),
            _ => null,
        };
        if (head is not { Name: { Length: > 0 } and not "_" } named
            || HirReader.IsValueName(named.Name))
            return;
        var baseName = analysis.ResolveBaseType(subjectType)?.Base.Identity switch
        {
            BoundTypeIdentity.Declared declared => declared.Name,
            BoundTypeIdentity.BuiltIn builtIn => builtIn.Name,
            _ => null,
        };
        var owners = UnionsDeclaring(named.Name, symbols);
        if (owners.Count == 0 && cause is not null)
            foreach (var owner in cause.Owners)
                if (owner.Declares(named.Name))
                    owners.Add(owner.Name);
        if (owners.Count == 0 && matched is BoundVariantPattern { Head: not null }
            && (analysis.FunctionsByName.ContainsKey(named.Name)
                || SymbolTable.IsBuiltInTypeName(named.Name)))
            return;
        var binding = char.ToLowerInvariant(named.Name[0]) + named.Name[1..];
        if (string.Equals(named.Name, subjectType.Name.Head, StringComparison.Ordinal)
            || string.Equals(named.Name, baseName, StringComparison.Ordinal))
        {
            diagnostics.Add(new Diagnostic(
                DiagnosticCodes.UnknownVariantPattern,
                $"Pattern '{named.Name}' names the type of the {subjectNoun}, not a case: {subjectText}. "
                + $"Write `_` to match every value, or a lowercase name such as `{binding}` to bind it.",
                DiagnosticSeverity.Error,
                named.Location));
            return;
        }

        if (owners.Count == 0 && symbols.ResolveType(named.Name, includeErrorTypes: true) is not null)
        {
            diagnostics.Add(new Diagnostic(
                DiagnosticCodes.UnknownVariantPattern,
                $"Pattern '{named.Name}' names a type, not a case: {subjectText}, which declares no variants. "
                + $"A bare type is no pattern, so the {siteNoun} can never match; write `_`, or a lowercase "
                + $"name such as `{binding}` to bind the value.",
                DiagnosticSeverity.Error,
                named.Location));
            return;
        }
        diagnostics.Add(owners.Count > 0
            ? new Diagnostic(
                DiagnosticCodes.ForeignUnionVariantPattern,
                $"Pattern '{named.Name}' is a variant of {string.Join(" or ", owners.Select(o => $"'{o}'"))}, "
                + $"and {subjectText}, which declares no variants. The {siteNoun} can never match"
                + (cause?.For(matched, analysis) is { } why
                    ? $". {why}"
                    : $"; write `_`, a literal, a comparison, or a lowercase name such as `{binding}` to bind the value."),
                DiagnosticSeverity.Error,
                named.Location)
            : new Diagnostic(
                DiagnosticCodes.UnknownVariantPattern,
                $"Pattern '{named.Name}' names nothing: no union declares '{named.Name}', and {subjectText}, "
                + $"which declares no variants. A PascalCase name in a pattern is a case, so the {siteNoun} can "
                + $"never match; check the spelling, or write a lowercase name such as `{binding}` to bind the value.",
                DiagnosticSeverity.Error,
                named.Location));
    }

    private static void CheckPattern(
        BoundPattern pattern,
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
        pattern = pattern.Case;
        if (pattern is BoundSomePattern or BoundNonePattern)
        {
            var written = TransitionAnalyzer.DescribeSubject(pattern);
            diagnostics.Add(new Diagnostic(
                DiagnosticCodes.UnknownVariantPattern,
                $"Pattern '{written}' is a case of 'Option', and {subjectText} has type '{subjectUnion.Name}', which is not "
                + $"an Option. The {NounOf(site)} can never match; name a variant of '{subjectUnion.Name}', or write `_`.",
                DiagnosticSeverity.Error,
                pattern.Location));
            return;
        }
        var variant = VariantNameOf(pattern);
        if (variant is null || variant.Length == 0)
            return;

        if (pattern.WrittenPath is { } valuePathParts
            && IsValuePath(pattern, valuePathParts, binders, analysis, injectionScope))
            return;

        var verdict = Classify(pattern, variant, subjectUnion, symbols, analysis, injectionScope);
        if (verdict.Kind == VerdictKind.Silent)
        {
            var namesSubjectUnion = pattern.UnionOwner is null
                || analysis.PatternQualifierNames(pattern.Syntax, subjectUnion.Name, subjectUnion.DeclaringModule);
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
                    : subjectUnion.Declares(variant) && analysis.ModuleAliasRemedy(pattern.Syntax, subjectUnion.Name, variant) is { } alias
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
        BoundPattern pattern,
        string variant,
        IReadOnlyList<VariantField> payload,
        SymbolTable symbols,
        ModuleAnalysis analysis,
        VariantDomains.InjectionScope injectionScope,
        Site site,
        List<Diagnostic> diagnostics,
        ISet<string> binders,
        CallCause? cause = null)
    {
        void Check(BoundPattern subPattern, VariantField? field)
        {
            if (field is not null && (subPattern.Slot ?? analysis.BindType(field.Type)) is { } fieldType)
                CheckSubPattern(
                    subPattern, fieldType, $"payload field '{field.Name}' of '{variant}'",
                    symbols, analysis, injectionScope, site, diagnostics, binders, cause: cause);
        }

        switch (pattern)
        {
            case BoundVariantPattern { Head: not null } call:
                for (var i = 0; i < call.Payload.Length && i < payload.Count; i++)
                    Check(call.Payload[i], payload[i]);
                break;
            case BoundRecordPattern ctor:
                foreach (var field in ctor.Fields)
                    if (field.Path.Length == 1)
                        Check(field.Pattern, payload.FirstOrDefault(f =>
                            string.Equals(f.Name, field.Path[0], StringComparison.Ordinal)));
                break;
        }
    }

    private static void CheckSubPattern(
        BoundPattern subPattern,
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
        subPattern = subPattern.Case;
        switch (subPattern)
        {
            case BoundSomePattern or BoundNonePattern
                when nested && analysis.VariantDomainOf(fieldType, injectionScope) is { } optionless:
                CheckPattern(
                    subPattern, optionless, fieldText, symbols, analysis, injectionScope, site, diagnostics, binders, cause);
                break;

            case BoundVariantPattern { Head: null, WrittenName: { Length: > 0 } and not "_" }
                or BoundEnumPattern { WrittenName: { Length: > 0 } and not "_" }
                when nested && !HirReader.IsValueName(subPattern.WrittenName!)
                     && analysis.VariantDomainOf(fieldType, injectionScope) is { } nameUnion:
                CheckPattern(
                    subPattern, nameUnion, fieldText, symbols, analysis, injectionScope, site, diagnostics, binders, cause);
                break;

            case BoundSomePattern or BoundNonePattern
                or BoundVariantPattern { Head: null, WrittenName: not null }
                or BoundVariantPattern { Head.WrittenName: not null }
                or BoundEnumPattern { WrittenName: not null }
                when nested && analysis.VariantDomainOf(fieldType, injectionScope) is null
                     && !(subPattern is BoundSomePattern && IsOption(fieldType, analysis)):
                CheckBareName(
                    subPattern, fieldType, "payload field", fieldText, site, analysis, symbols, diagnostics, cause);
                break;

            case BoundSomePattern some
                when analysis.ResolveBaseType(fieldType)?.Base is
                {
                    Identity: BoundTypeIdentity.BuiltIn { Name: "Option" },
                    TypeArguments.Count: 1,
                } option:
                CheckSubPattern(
                    some.Value, option.TypeArguments[0], fieldText,
                    symbols, analysis, injectionScope, site, diagnostics, binders, cause: cause);
                break;

            case BoundRecordPattern
                or BoundVariantPattern { Head: not null }
                or BoundVariantPattern { Head: null, WrittenPath: not null }
                or BoundEnumPattern { WrittenPath: not null }
                when analysis.VariantDomainOf(fieldType, injectionScope) is { } union:
                CheckPattern(
                    subPattern, union, fieldText, symbols, analysis, injectionScope, site, diagnostics, binders, cause);
                break;

            case BoundRecordPattern braceCase
                when nested && BraceCaseHead(braceCase, analysis, symbols)
                     && analysis.VariantDomainOf(fieldType, injectionScope) is null:
                CheckBareName(
                    braceCase, fieldType, "payload field", fieldText, site, analysis, symbols, diagnostics, cause);
                break;

            case BoundRecordPattern ctor
                when DeclaredTypeSubjects.ResolveBound(fieldType, analysis, injectionScope)
                    is { Terminal: TerminalKind.Aggregate }:
                foreach (var position in ctor.Positions)
                {
                    if (position.Pattern.Slot is not { } memberType || position.Describes is not { } describes)
                        continue;
                    var dot = describes.LastIndexOf('.');
                    if (dot < 0)
                        continue;
                    CheckSubPattern(
                        position.Pattern, memberType, $"field '{describes[(dot + 1)..]}' of '{describes[..dot]}'",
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
        BoundPattern pattern,
        string variant,
        VariantDomain subjectUnion,
        SymbolTable symbols,
        ModuleAnalysis analysis,
        VariantDomains.InjectionScope injectionScope)
    {
        var qualifier = pattern.UnionOwner;
        if (qualifier is not null)
        {
            var bound = analysis.BindPatternQualifier(pattern.Syntax);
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
