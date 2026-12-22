using System;
using System.Collections.Generic;
using System.Collections.Immutable;
using System.Linq;
using Trulic.Compiler.Diagnostics;
using Trulic.Compiler.Hir;
using Trulic.Compiler.Syntax;
using Trulic.Compiler.Syntax.Views;
using Trulic.Compiler.Syntax.Tree;

namespace Trulic.Compiler.Analysis;

internal static class TransitionFacts
{
    internal static bool Participates(ModuleSyntax? module) => module?.Declarations.OfType<EntityDeclarationSyntax>()
        .Any(entity => entity.Transitions is { } block && (block.Handles.Any(g => g.Key.Count > 0)
            || block.VerifyBlocks.Any(v => v.Assertions.Any(r => r.Given is not null)))) == true;

    // A key can cross an untagged field before it reaches its recipient.
    internal static bool ProtectsFlow(IEnumerable<ParsedModule> modules, ISet<string> redacts)
    {
        var syntax = modules.GroupBy(m => m.Name).ToDictionary(g => g.Key, g => VariantDomains.TryModuleSyntax(g.First()));
        var pending = new Queue<string>(syntax.Where(p => Participates(p.Value)).Select(p => p.Key));
        while (pending.Count > 0)
        {
            var name = pending.Dequeue();
            if (!syntax.TryGetValue(name, out var module) || module is null) continue;
            syntax.Remove(name);
            if (module.Node.DescendantNodes().Any(n => n.Kind == SyntaxKind.TagApplication &&
                new TagApplicationSyntax(n).Name is { } tag && redacts.Contains(tag))) return true;
            foreach (var import in module.Imports)
                if (import.ModulePath is { } path) pending.Enqueue(path);
        }
        return false;
    }

    internal static IEnumerable<Diagnostic> Participants(BoundModule hir, Config.TrulicProjectConfig? config)
    {
        foreach (var entity in hir.DeclarationsOf<BoundEntityDecl>())
        foreach (var row in entity.VerificationRows())
        foreach (var item in row.Participants)
            if (item.Type is not { Identity: BoundTypeIdentity.Declared owner } type
                || config?.ProjectOf(owner.ModuleName) != config?.ProjectOf(hir.Name)
                || hir.Analysis.DeclarationOf(type)?.Declaration is not EntityDeclarationSyntax { TypeParams.Count: 0 })
                yield return new Diagnostic(DiagnosticCodes.InvalidTransitionState,
                    "Give a non-generic project entity for each instance in a flow.", DiagnosticSeverity.Error, item.Location);
    }

    internal static IEnumerable<Diagnostic> Keys(BoundHandlesGroup group, ImmutableArray<BoundField> fields,
        string? status, string owner, ModuleAnalysis analysis)
    {
        Diagnostic Error(BoundNode node, string message) =>
            new(DiagnosticCodes.InvalidTransitionState, message, DiagnosticSeverity.Error, node.Location);
        if (group.Identity.IsEmpty)
        {
            yield return Error(group, $"A keyed fact group needs an entity with a declared identity. '{owner}' has none.");
            yield break;
        }
        if (group.Key.Length != group.Identity.Length || group.Key.Distinct(StringComparer.Ordinal).Count() != group.Key.Length)
        {
            yield return Error(group, $"The key of '{group.Union.Head}' must name one distinct event field for each field of {owner}({string.Join(", ", group.Identity)}).");
            yield break;
        }
        foreach (var name in group.VariantsNamed)
        {
            if (group.Union.Type is { } union)
                for (var i = 0; i < group.Key.Length; i++)
                {
                    var field = fields.FirstOrDefault(f => f.Name == group.Identity[i]);
                    if (field?.Type.Type is not { } expected) continue;
                    var key = $"The key '{group.Union.Head}.{name}.{group.Key[i]}'";
                    if (analysis.CaseTypeOf(union, name, analysis.VariantInjectionScope()) is not { } held ||
                        (analysis.UnionOfCase(held) is null && analysis.DeclarationOf(held)?.Declaration is not (RecordDeclarationSyntax or TraitDeclarationSyntax)) ||
                        analysis.MemberTypeOf(held, group.Key[i]) is not { } actual)
                        yield return Error(group, $"{key} must name a field on the case or the shape, entity or trait it holds.");
                    else if (!ModuleAnalysis.SameType(actual, expected))
                        yield return Error(group, $"{key} must have type '{field.Type.Spelling}' for {owner}.{field.Name}.");
                }
            var closed = false;
            foreach (var (_, arrow) in ArrowsOf(group, name).Where(pair => pair.Arrow.FromInit))
            {
                if (closed) yield return Error(arrow, $"An earlier init arrow already handles '{name}' on a missing '{owner}'.");
                closed |= arrow.Guard is null;
                if (HirWalk.DescendantsAndSelf(arrow).Any(node => node is BoundFieldReference))
                    yield return Error(arrow, $"A missing '{owner}' has no fields to read. Use the event payload.");
                if (arrow.Target is null && arrow.Updates.IsEmpty)
                {
                    if (!arrow.Events.IsEmpty || !arrow.Checks.IsEmpty)
                        yield return Error(arrow, "An init arrow to unchanged skips delivery. It cannot check or emit.");
                    continue;
                }
                foreach (var field in fields)
                    if (!(field.Name == status && arrow.Target is not null) && !group.Identity.Contains(field.Name)
                        && !arrow.Updates.Any(update => update.Path.Length == 1 && update.Path[0] == field.Name))
                        yield return Error(arrow, $"The init arrow must set '{owner}.{field.Name}'.");
            }
        }
    }

    internal static string? KnownCaseOf(BoundExpr element, BoundType union)
    {
        var conversion = element is BoundConversion converted ? converted.Conversion : null;
        if (conversion is BoundConversionKind.Path path)
            conversion = path.Then;
        if (conversion is BoundConversionKind.ToCase injected && ModuleAnalysis.SameType(injected.Union, union))
            return injected.Case;

        var value = HirBinder.Unwrap(element);
        if (BoundModule.SymbolOf(value) is BoundVariantSymbol variant && ModuleAnalysis.SameType(variant.Owner, union))
            return variant.Name;
        return value is BoundRecord { Type: { } type } && ModuleAnalysis.SameType(type, union)
            ? TransitionGraph.TargetName(value)
            : null;
    }

    internal static IReadOnlyList<(BoundTransitionEntry Fact, BoundTransitionArrow Arrow)> ArrowsOf(BoundHandlesGroup group, string? variant) =>
        [.. group.Facts
            .Where(fact => variant is null || string.Equals(fact.Name, variant, StringComparison.Ordinal))
            .SelectMany(fact => fact.Arrows.Select(arrow => (fact, arrow)))];

    internal static IReadOnlyList<(FactSyntax Fact, TransitionArrowSyntax Arrow)> ArrowsOf(
        FactGroupSyntax group, string variant) =>
        [.. group.Facts
            .Where(fact => string.Equals(TransitionPatterns.StateName(fact.HeadPattern), variant, StringComparison.Ordinal))
            .SelectMany(fact => fact.Arrows.Select(arrow => (fact, arrow)))];

    internal static IReadOnlyList<string> StatesOf(BoundUnionDecl union) =>
        [.. union.TypeCases.Select(typeCase => typeCase.CaseName), .. union.Variants.Select(variant => variant.Name)];

    internal static IReadOnlyList<string> StatesOf(UnionDeclarationSyntax union) =>
        UnionCases.NamesOf(union);

    /// <summary>Whether <paramref name="state"/> is a type case, not a variant, of the union
    /// <paramref name="union"/> resolves to.</summary>
    internal static bool IsTypeCase(SymbolEntry? union, string state) =>
        IsTypeCase(union?.Syntax as UnionDeclarationSyntax, state);

    internal static bool IsTypeCase(BoundUnionDecl? union, string state) =>
        union is not null
        && !union.Variants.Any(variant => variant.Name == state)
        && union.TypeCases.Any(typeCase => typeCase.CaseName == state);

    internal static bool IsTypeCase(UnionDeclarationSyntax? union, string state) =>
        union is not null
        && !union.Variants.Any(variant => variant.Name == state)
        && union.TypeCases.Any(typeCase => UnionCases.NameOf(typeCase) == state);

    internal static IReadOnlyList<string> VariantsNamed(BoundHandlesGroup group) =>
        [.. group.Facts.Select(fact => fact.Name).Distinct(StringComparer.Ordinal)];

    internal static IReadOnlyList<string> VariantsNamed(FactGroupSyntax group) =>
        [.. group.Facts.Select(fact => TransitionPatterns.StateName(fact.HeadPattern)).OfType<string>().Distinct(StringComparer.Ordinal)];

    internal static bool Leaves(BoundTransitionArrow arrow, string? state) =>
        arrow.FromAny || (state is not null && arrow.Sources.Contains(state, StringComparer.Ordinal));

    internal static bool Leaves(TransitionArrowSyntax arrow, string? state) =>
        arrow.FromAny || (state is not null && TransitionPatterns.SourceStates(arrow).Contains(state, StringComparer.Ordinal));

    internal static BoundList? SequenceOf(BoundVerifyRow row) =>
        row.Inputs.Length == (row.StartsFromState ? 2 : 1) && HirBinder.Unwrap(row.Inputs[0].Value) is BoundList sequence ? sequence : null;

    internal static VerifyFactSequenceSyntax? SequenceOf(VerifyRowSyntax row) =>
        row.Inputs.Count == (row.StartsFromState ? 2 : 1) && row.Inputs[0] is VerifyFactSequenceSyntax sequence ? sequence : null;

    internal static BoundExpr? FromStateOf(BoundVerifyRow row) =>
        row.StartsFromState && SequenceOf(row) is not null ? row.Inputs[1].Value : null;

    internal static SyntaxView? FromStateOf(VerifyRowSyntax row) =>
        row.StartsFromState && SequenceOf(row) is not null ? row.Inputs[1] : null;

    internal static WrittenType? FromStateType(string declName, IReadOnlyList<FieldDeclarationSyntax> fields, TransitionsBlockSyntax transitions) =>
        transitions.WholeRecord ? null
        : transitions.TargetField is { } governed
            ? fields.FirstOrDefault(field => string.Equals(field.Name, governed, StringComparison.Ordinal))?.Type is { } t
                ? WrittenType.Of(t)
                : null
        : WrittenType.Simple(declName);

    internal static WrittenType? ExpectedValueType(string declName, IReadOnlyList<string> typeParams) =>
        typeParams.Count > 0 ? null : WrittenType.Simple(declName);

    internal static string ExpectedValuePosition(string declName) =>
        $"the expected value of a verify row on '{declName}'";

    internal static string FromStatePosition(string declName) =>
        $"the state a row of facts of '{declName}' folds from";

    internal static FactGroupSyntax? GroupOf(
        TransitionsBlockSyntax transitions, VerifyFactSequenceSyntax sequence, ModuleAnalysis? analysis, Func<string, UnionDeclarationSyntax?>? unionNamed = null)
    {
        if (transitions.Handles.Count == 1)
            return transitions.Handles[0];
        var first = sequence.Elements.Count > 0 ? sequence.Elements[0] : null;
        var owner = first is null
            ? null
            : analysis?.BindPatternQualifier(first) is { } qualifier
                ? (analysis.ResolveBaseType(qualifier)?.Base.Identity as BoundTypeIdentity.Declared)?.Name
                : Binding.WrittenOwners.PatternUnionOwner(first, analysis);
        var named = owner is null
            ? null
            : transitions.Handles.FirstOrDefault(group => string.Equals(group.Union?.Name, owner, StringComparison.Ordinal));
        if (named is not null || unionNamed is null
            || sequence.Elements.Count == 0 || SpelledCase(sequence.Elements[0]) is not { } held)
            return named;
        var holding = transitions.Handles
            .Where(group => group.Union?.Name is { } unionName
                && unionNamed(unionName) is { } union
                && union.TypeCases.Any(t => string.Equals(UnionCases.NameOf(t), held, StringComparison.Ordinal)))
            .ToList();
        return holding.Count == 1 ? holding[0] : null;
    }

    internal static BoundHandlesGroup? GroupOf(
        BoundTransitions transitions, BoundList sequence, ModuleAnalysis? analysis, Func<string, UnionDeclarationSyntax?>? unionNamed = null)
    {
        if (transitions.Handles.Length == 1)
            return transitions.Handles[0];
        var first = sequence.Elements.Length > 0 ? sequence.Elements[0] : null;
        var owner = first?.View is not { } firstView
            ? null
            : analysis?.BindPatternQualifier(firstView) is { } qualifier
                ? (analysis.ResolveBaseType(qualifier)?.Base.Identity as BoundTypeIdentity.Declared)?.Name
                : Binding.WrittenOwners.PatternUnionOwner(firstView, analysis);
        var named = owner is null
            ? null
            : transitions.Handles.FirstOrDefault(group => string.Equals(group.Union.Head, owner, StringComparison.Ordinal));
        if (named is not null || unionNamed is null
            || sequence.Elements.Length == 0 || SpelledCase(sequence.Elements[0]) is not { } held)
            return named;
        var holding = transitions.Handles
            .Where(group => unionNamed(group.Union.Head) is { } union
                && union.TypeCases.Any(t => string.Equals(UnionCases.NameOf(t), held, StringComparison.Ordinal)))
            .ToList();
        return holding.Count == 1 ? holding[0] : null;
    }

    internal static string? SpelledCase(SyntaxView value) => value switch
    {
        ConstructExpressionSyntax { Type: { TypeArgs.Count: 0, Name: { } held } } => held,
        LiteralExpressionSyntax { LiteralKind: LiteralKind.Integer } => "Integer",
        LiteralExpressionSyntax { LiteralKind: LiteralKind.Decimal } => "Decimal",
        LiteralExpressionSyntax { LiteralKind: LiteralKind.String } => "String",
        LiteralExpressionSyntax { LiteralKind: LiteralKind.Boolean } => "Boolean",
        ListExpressionSyntax { Elements: [var first, ..] } when SpelledCase(first) is { } item => $"List<{item}>",
        _ => null,
    };

    internal static string? SpelledCase(BoundExpr value) => HirBinder.Unwrap(value) switch
    {
        BoundRecord { Written: { Arity: 0, Head: var held } } => held,
        BoundLiteral { Kind: LiteralKind.Integer } => "Integer",
        BoundLiteral { Kind: LiteralKind.Decimal } => "Decimal",
        BoundLiteral { Kind: LiteralKind.String } => "String",
        BoundLiteral { Kind: LiteralKind.Boolean } => "Boolean",
        BoundList { Elements: [var first, ..] } when SpelledCase(first) is { } item => $"List<{item}>",
        _ => null,
    };

    internal static Func<string, UnionDeclarationSyntax?> UnionsIn(ModuleAnalysis analysis) =>
        name => analysis.BindType(WrittenType.Simple(name)) is { } bound
            && analysis.ResolvedDeclarationOf(bound)?.Declaration is UnionDeclarationSyntax union
                ? union
                : null;

    internal static Func<string, UnionDeclarationSyntax?> UnionsIn(SymbolTable symbols) =>
        name => symbols.ResolveType(name)?.Syntax as UnionDeclarationSyntax;

    internal static Func<string, UnionDeclarationSyntax?> UnionsIn(ParsedModule module, IEnumerable<ParsedModule> modules)
    {
        var lookup = new Dictionary<string, ParsedModule>(StringComparer.Ordinal);
        foreach (var m in modules.Prepend(module))
            if (!lookup.ContainsKey(m.Name)) lookup[m.Name] = m;
        return name => TransitionOwnership.UnionNamed(module, name, lookup)?.Union;
    }

    internal static Func<string, IReadOnlyList<VariantField>?> RecordFieldsIn(ParsedModule module, IEnumerable<ParsedModule> modules)
    {
        var byType = RecordFieldsByTypeIn(module, modules);
        return name => byType(WrittenType.Simple(name));
    }

    internal static Func<WrittenType, IReadOnlyList<VariantField>?> RecordFieldsByTypeIn(ParsedModule module, IEnumerable<ParsedModule> modules)
    {
        var lookup = new Dictionary<string, ParsedModule>(StringComparer.Ordinal);
        foreach (var m in modules.Prepend(module))
            if (!lookup.ContainsKey(m.Name)) lookup[m.Name] = m;
        return type =>
        {
            var dot = type.Head.LastIndexOf('.');
            var simple = dot >= 0 ? type.Head.Substring(dot + 1) : type.Head;
            var declaring = VariantDomains.TypeDeclaringModule(module, simple, lookup);
            var decl = declaring is not null && VariantDomains.TryModuleSyntax(declaring) is { } syntax
                ? syntax.Declarations.FirstOrDefault(d => string.Equals(VariantDomains.DeclaredTypeName(d), simple, StringComparison.Ordinal))
                : null;
            if (decl is not RecordDeclarationSyntax record)
                return null;
            var fields = record.Fields.Select(VariantField.Of).ToArray();
            var typeParams = record.TypeParams;
            if (typeParams.Count == 0 || type.Arguments.Count != typeParams.Count)
                return fields;
            var subst = new Dictionary<string, WrittenType>(StringComparer.Ordinal);
            for (var i = 0; i < typeParams.Count; i++)
                subst[typeParams[i]] = type.Arguments[i];
            return [.. fields.Select(f => f with { Type = SubstituteWrittenType(f.Type, subst) })];
        };
    }

    private static WrittenType SubstituteWrittenType(WrittenType type, Dictionary<string, WrittenType> subst)
    {
        if (type.Name.Arguments.Count == 0 && subst.TryGetValue(type.Head, out var replacement))
            return replacement;
        if (type.Name.Arguments.Count == 0)
            return type;
        var substituted = SubstituteTypeName(type.Name, subst);
        return substituted.Equals(type.Name) ? type : WrittenType.Of(substituted, type.Location);
    }

    private static TypeName SubstituteTypeName(TypeName name, Dictionary<string, WrittenType> subst)
    {
        if (name.Arguments.Count == 0)
            return subst.TryGetValue(name.Head, out var replacement) ? replacement.Name : name;
        var changed = false;
        var args = new TypeName[name.Arguments.Count];
        for (var i = 0; i < name.Arguments.Count; i++)
        {
            args[i] = SubstituteTypeName(name.Arguments[i], subst);
            if (!ReferenceEquals(args[i], name.Arguments[i]))
                changed = true;
        }
        return changed ? new TypeName(name.Head, args) : name;
    }

    internal static bool HasSeed(BoundTransitions block) =>
        block.InitRecord is not null || (block.TargetField is null && !block.WholeRecord && block.InitState is not null);

    internal static bool HasSeed(TransitionsBlockSyntax block) =>
        block.InitRecord is not null || (block.TargetField is null && !block.WholeRecord && block.InitState is not null);

    private static Diagnostic? Unseeded(string declKind, string declName, TransitionsBlockSyntax transitions, bool decorating)
    {
        if (transitions.TargetField is not { } field || transitions.Handles.Count == 0 || transitions.InitRecord is not null)
            return null;
        if (transitions.InitState is { } state && !decorating)
            return new Diagnostic(
                DiagnosticCodes.InvalidTransitionState,
                $"`init {state}` in the `transitions on {field}` block of {declKind} '{declName}' is its start state only, " +
                    $"but the block handles facts, which fold from a record that `init {state}` does not seed",
                DiagnosticSeverity.Error,
                transitions.InitLocation ?? transitions.Location)
            {
                Help = $"write the record the facts fold from: `init {{ {field}: {state}, ... }}`, setting every field",
            };
        return new Diagnostic(
            DiagnosticCodes.InvalidTransitionState,
            $"the `transitions on {field}` block of {declKind} '{declName}' handles facts, which fold from a record, " +
                "but it seeds none",
            DiagnosticSeverity.Error,
            transitions.Handles[0].Location)
        {
            Help = $"write the record the facts fold from: `init {{ {field}: {transitions.InitState ?? "<State>"}, ... }}`, setting every field",
        };
    }

    private static IEnumerable<Diagnostic> SequenceRows(
        string declKind, string declName, TransitionsBlockSyntax transitions, bool seedRefused,
        ModuleAnalysis analysis, Func<string, UnionDeclarationSyntax?> unionNamed)
    {
        foreach (var assertion in transitions.VerifyBlocks.SelectMany(block => block.Assertions))
        {
            if (SequenceOf(assertion) is not { } sequence)
                continue;
            var group = GroupOf(transitions, sequence, analysis, unionNamed);
            var from = FromStateOf(assertion);
            if (from is not null && transitions.WholeRecord)
            {
                // A whole record is its one state: there is no other to start from.
                yield return new Diagnostic(
                    DiagnosticCodes.InvalidTransitionState,
                    $"a row of facts in {declKind} '{declName}' starts `from` a state, but the block governs the whole record, " +
                        "which is its one state",
                    DiagnosticSeverity.Error,
                    from.Location)
                {
                    Help = "drop `from …`: the row folds from the `init { … }` record",
                };
                continue;
            }
            if (group is null)
                yield return new Diagnostic(
                    DiagnosticCodes.InvalidTransitionState,
                    transitions.Handles.Count == 0
                        ? $"a row of facts in {declKind} '{declName}', whose `transitions` block handles no facts"
                        : $"a row of facts in {declKind} '{declName}' names no union of its `handles` groups; qualify its first fact",
                    DiagnosticSeverity.Error,
                    assertion.Location);
            else if (!HasSeed(transitions) && !seedRefused && (from is null || transitions.TargetField is not null))
                yield return new Diagnostic(
                    DiagnosticCodes.InvalidTransitionState,
                    $"a row of facts in {declKind} '{declName}' folds from the block's `init`, which the block does not seed",
                    DiagnosticSeverity.Error,
                    assertion.Location)
                {
                    Help = transitions.TargetField is null
                        ? "declare the state the block starts in: `init State`, or `init { Field: value, ... }` on a shape"
                        : "declare the record the block starts from: `init { Field: value, ... }`",
                };
        }
    }

    internal static IEnumerable<Diagnostic> Diagnose(
        string declKind, string declName, IReadOnlyList<string> typeParams, TransitionsBlockSyntax transitions,
        IReadOnlyList<string>? states, SymbolTable symbols, ModuleAnalysis analysis)
    {
        if (typeParams.Count > 0)
            foreach (var group in transitions.Handles)
                yield return new Diagnostic(
                    DiagnosticCodes.InvalidTransitionState,
                    $"the `{group.Union?.Format() ?? ""}` facts in {declKind} '{declName}', which is generic in " +
                        $"{string.Join(", ", typeParams.Select(p => $"`{p}`"))}: a generic owner's block has no `Apply` or `Replay`, " +
                        "since its type arguments are the host's to name per call, and a row of facts names none",
                    DiagnosticSeverity.Error,
                    group.Location)
                {
                    Help = "handle the facts in a block whose owner is not generic",
                };
        var decorating = analysis.TransitionFold.OfBlock(transitions) is { Refused: false };
        var unseeded = Unseeded(declKind, declName, transitions, decorating);
        if (unseeded is not null)
            yield return unseeded;
        foreach (var diagnostic in SequenceRows(declKind, declName, transitions, seedRefused: unseeded is not null, analysis, UnionsIn(symbols)))
            yield return diagnostic;
        var commands = new HashSet<string>(transitions.Entries.Select(entry => entry.Name).OfType<string>(), StringComparer.Ordinal);
        foreach (var entry in transitions.Entries)
            if (entry.Name is { } entryName && symbols.ResolveType(entryName)?.Syntax is UnionDeclarationSyntax named)
                yield return new Diagnostic(
                    DiagnosticCodes.DuplicateDeclaration,
                    $"transition '{entryName}' in {declKind} '{declName}' is named after union '{named.Name}'; " +
                        "a member named after a union is that union's fact group",
                    DiagnosticSeverity.Error,
                    entry.Location)
                {
                    Help = $"rename the transition, or write the facts it takes as `{entryName} {{ Variant: From => To }}`",
                };
        object UnionOf(FactGroupSyntax group)
        {
            var unionName = group.Union?.Name ?? "";
            return symbols.ResolveType(unionName)?.Syntax as UnionDeclarationSyntax as object ?? unionName;
        }
        static bool Same(object a, object b) =>
            Equals(a, b) || (a is string x && b is string y && string.Equals(x, y, StringComparison.Ordinal));
        var heads = new List<(object Union, FactGroupSyntax First)>();
        foreach (var group in transitions.Handles)
        {
            var union = UnionOf(group);
            var earlier = heads.FindIndex(seen => Same(seen.Union, union));
            if (earlier < 0)
            {
                heads.Add((union, group));
                continue;
            }
            var first = heads[earlier].First.Location;
            yield return new Diagnostic(
                DiagnosticCodes.DuplicateDeclaration,
                $"a second group of union '{(union as UnionDeclarationSyntax)?.Name ?? group.Union?.Name ?? ""}' in {declKind} '{declName}', " +
                    $"whose first is at {first.Line}:{first.Column}; a block names a union's group once",
                DiagnosticSeverity.Error,
                group.Location)
            {
                Help = "merge its members into the first group",
            };
        }
        foreach (var group in transitions.Handles)
        {
            var groupUnionName = group.Union?.Name ?? "";
            var union = symbols.ResolveType(groupUnionName)?.Syntax as UnionDeclarationSyntax;
            var declared = union is null ? null : new HashSet<string>(StatesOf(union), StringComparer.Ordinal);
            foreach (var fact in group.Facts)
            {
                var factName = fact.Name ?? "";
                if (declared is not null && !declared.Contains(factName))
                    yield return new Diagnostic(
                        DiagnosticCodes.InvalidTransitionState,
                        $"the `{groupUnionName}` facts in {declKind} '{declName}' name '{factName}', " +
                            $"which is not a variant of union '{union!.Name}'",
                        DiagnosticSeverity.Error,
                        fact.Location);
                if (commands.Contains(factName))
                    yield return new Diagnostic(
                        DiagnosticCodes.DuplicateDeclaration,
                        $"'{factName}' in {declKind} '{declName}' is both a transition and a fact of `{groupUnionName}`; " +
                            "a command is refused where it is not allowed and a fact never is, so one name cannot be both",
                        DiagnosticSeverity.Error,
                        fact.Location)
                    {
                        Help = "rename the transition",
                    };
                foreach (var arrow in fact.Arrows)
                {
                    if (arrow.FromInit && group.Key.Count == 0)
                        yield return new Diagnostic(
                            DiagnosticCodes.InvalidTransitionState,
                            $"fact '{factName}' in {declKind} '{declName}' leaves `init`, but a fact moves a state that exists; " +
                                "a creation arrow is a transition's",
                            DiagnosticSeverity.Error,
                            arrow.Location);
                    foreach (var rejects in arrow.Checks.Select(check => check.RejectsExpr)
                        .OfType<SyntaxView>().SelectMany(Binding.ResultFlow.Leaves))
                    {
                        if (RejectionForms.Resolve(rejects) is not { Owner: null } bare
                            || TransitionRejections.ReadsAValue(rejects, analysis.Facts))
                            continue;
                        yield return new Diagnostic(
                            DiagnosticCodes.ProjectionRejectionWithoutContract,
                            $"fact '{factName}' in {declKind} '{declName}' rejects '{bare.Variant}', which names no error union; " +
                                "a fact is refused only through its own `check … rejects E.Member`",
                            DiagnosticSeverity.Error,
                            rejects.Location)
                        {
                            Help = $"name the error union the member belongs to, `rejects SomeError.{bare.Variant}`, or drop the check",
                        };
                    }
                }
            }

            foreach (var variant in VariantsNamed(group))
                foreach (var (_, arrow) in ArrowsOf(group, variant))
                {
                    if (arrow.FromInit)
                        continue;
                    var taken = TransitionChains.FactArmSources(group, variant, arrow, states);
                    List<string> dead = arrow.FromAny
                        ? (taken.Count == 0 ? ["`_`"] : [])
                        : TransitionPatterns.SourceStates(arrow).Except(taken, StringComparer.Ordinal).Select(source => $"'{source}'").ToList();
                    if (dead.Count == 0)
                        continue;
                    yield return new Diagnostic(
                        DiagnosticCodes.UnreachableMatchArm,
                        $"An arrow of fact '{variant}' in {declKind} '{declName}' is never taken from {string.Join(", ", dead)}: " +
                            "an earlier arrow from there has no `when` guard and is taken first",
                        DiagnosticSeverity.Warning,
                        arrow.Location)
                    {
                        Help = "move the arrow above the unguarded one, or remove it",
                    };
                }

            if (union is null)
                continue;
            foreach (var variant in StatesOf(union))
            {
                var arrows = ArrowsOf(group, variant);
                var open = (states ?? [null!])
                    .Where(state => !arrows.Any(a => a.Arrow.Guard is null && Leaves(a.Arrow, state)))
                    .ToList();
                if (open.Count == 0)
                    continue;
                var where = states is null
                    ? ""
                    : $" in state{(open.Count == 1 ? "" : "s")} {string.Join(", ", open.Select(s => $"'{s}'"))}";
                yield return new Diagnostic(
                    DiagnosticCodes.NonExhaustiveProjection,
                    $"{Capitalized(declKind)} '{declName}' does not handle fact '{variant}' of '{groupUnionName}'{where}: " +
                        "a fact has already happened, so it cannot be refused, and every state must take it",
                    DiagnosticSeverity.Error,
                    group.Union?.Location ?? group.Location)
                {
                    Help = (arrows.Count == 0
                        ? $"add `{variant}: _ => unchanged` to the `{groupUnionName}` group to take it and change nothing"
                        : $"close the chain with an unguarded arrow, or add `{variant}: _ => unchanged` after it in the `{groupUnionName}` group")
                        + "; to reject it instead, give it an arrow with `check … rejects SomeError.Member`",
                };
            }
        }
    }

    private static Diagnostic? Unseeded(string declKind, string declName, BoundTransitions transitions)
    {
        if (transitions.TargetField is not { } field || transitions.Handles.All(g => !g.Key.IsEmpty) || transitions.InitRecord is not null)
            return null;
        if (transitions.InitState is { } state && !transitions.Decorating)
            return new Diagnostic(
                DiagnosticCodes.InvalidTransitionState,
                $"`init {state}` in the `transitions on {field}` block of {declKind} '{declName}' is its start state only, " +
                    $"but the block handles facts, which fold from a record that `init {state}` does not seed",
                DiagnosticSeverity.Error,
                transitions.InitSite)
            {
                Help = $"write the record the facts fold from: `init {{ {field}: {state}, ... }}`, setting every field",
            };
        return new Diagnostic(
            DiagnosticCodes.InvalidTransitionState,
            $"the `transitions on {field}` block of {declKind} '{declName}' handles facts, which fold from a record, " +
                "but it seeds none",
            DiagnosticSeverity.Error,
            transitions.Handles[0].Location)
        {
            Help = $"write the record the facts fold from: `init {{ {field}: {transitions.InitState ?? "<State>"}, ... }}`, setting every field",
        };
    }

    private static IEnumerable<Diagnostic> SequenceRows(
        string declKind, string declName, BoundTransitions transitions, bool seedRefused,
        ModuleAnalysis analysis, Func<string, UnionDeclarationSyntax?> unionNamed)
    {
        foreach (var row in transitions.Verify.SelectMany(block => block.Rows))
        {
            if (SequenceOf(row) is not { } sequence)
                continue;
            var group = GroupOf(transitions, sequence, analysis, unionNamed);
            var from = FromStateOf(row);
            if (from is not null && transitions.WholeRecord)
            {
                yield return new Diagnostic(
                    DiagnosticCodes.InvalidTransitionState,
                    $"a row of facts in {declKind} '{declName}' starts `from` a state, but the block governs the whole record, " +
                        "which is its one state",
                    DiagnosticSeverity.Error,
                    from.Location)
                {
                    Help = "drop `from …`: the row folds from the `init { … }` record",
                };
                continue;
            }
            if (group is null)
                yield return new Diagnostic(
                    DiagnosticCodes.InvalidTransitionState,
                    transitions.Handles.Length == 0
                        ? $"a row of facts in {declKind} '{declName}', whose `transitions` block handles no facts"
                        : $"a row of facts in {declKind} '{declName}' names no union of its `handles` groups; qualify its first fact",
                    DiagnosticSeverity.Error,
                    row.Location);
            else if (!HasSeed(transitions) && !seedRefused && (from is null || transitions.TargetField is not null))
                yield return new Diagnostic(
                    DiagnosticCodes.InvalidTransitionState,
                    $"a row of facts in {declKind} '{declName}' folds from the block's `init`, which the block does not seed",
                    DiagnosticSeverity.Error,
                    row.Location)
                {
                    Help = transitions.TargetField is null
                        ? "declare the state the block starts in: `init State`, or `init { Field: value, ... }` on a shape"
                        : "declare the record the block starts from: `init { Field: value, ... }`",
                };
        }
    }

    internal static IEnumerable<Diagnostic> Diagnose(
        string declKind, string declName, IReadOnlyList<string> typeParams, BoundTransitions transitions,
        IReadOnlyList<string>? states, SymbolTable symbols, ModuleAnalysis analysis)
    {
        if (typeParams.Count > 0)
            foreach (var group in transitions.Handles)
                yield return new Diagnostic(
                    DiagnosticCodes.InvalidTransitionState,
                    $"the `{group.Union.Spelling}` facts in {declKind} '{declName}', which is generic in " +
                        $"{string.Join(", ", typeParams.Select(p => $"`{p}`"))}: a generic owner's block has no `Apply` or `Replay`, " +
                        "since its type arguments are the host's to name per call, and a row of facts names none",
                    DiagnosticSeverity.Error,
                    group.Location)
                {
                    Help = "handle the facts in a block whose owner is not generic",
                };
        var unseeded = Unseeded(declKind, declName, transitions);
        if (unseeded is not null)
            yield return unseeded;
        foreach (var diagnostic in SequenceRows(declKind, declName, transitions, seedRefused: unseeded is not null, analysis, UnionsIn(symbols)))
            yield return diagnostic;
        var commands = new HashSet<string>(transitions.Entries.Select(entry => entry.Name), StringComparer.Ordinal);
        foreach (var entry in transitions.Entries)
            if (symbols.ResolveType(entry.Name)?.Syntax is UnionDeclarationSyntax named)
                yield return new Diagnostic(
                    DiagnosticCodes.DuplicateDeclaration,
                    $"transition '{entry.Name}' in {declKind} '{declName}' is named after union '{named.Name}'; " +
                        "a member named after a union is that union's fact group",
                    DiagnosticSeverity.Error,
                    entry.Location)
                {
                    Help = $"rename the transition, or write the facts it takes as `{entry.Name} {{ Variant: From => To }}`",
                };
        object UnionOf(BoundHandlesGroup group) =>
            symbols.ResolveType(group.Union.Head)?.Syntax as UnionDeclarationSyntax as object ?? group.Union.Head;
        static bool Same(object a, object b) =>
            Equals(a, b) || (a is string x && b is string y && string.Equals(x, y, StringComparison.Ordinal));
        var heads = new List<(object Union, BoundHandlesGroup First)>();
        foreach (var group in transitions.Handles)
        {
            var union = UnionOf(group);
            var earlier = heads.FindIndex(seen => Same(seen.Union, union));
            if (earlier < 0)
            {
                heads.Add((union, group));
                continue;
            }
            var first = heads[earlier].First.Location;
            yield return new Diagnostic(
                DiagnosticCodes.DuplicateDeclaration,
                $"a second group of union '{(union as UnionDeclarationSyntax)?.Name ?? group.Union.Head}' in {declKind} '{declName}', " +
                    $"whose first is at {first.Line}:{first.Column}; a block names a union's group once",
                DiagnosticSeverity.Error,
                group.Location)
            {
                Help = "merge its members into the first group",
            };
        }
        foreach (var group in transitions.Handles)
        {
            var union = symbols.ResolveType(group.Union.Head)?.Syntax as UnionDeclarationSyntax;
            var declared = union is null ? null : new HashSet<string>(StatesOf(union), StringComparer.Ordinal);
            foreach (var fact in group.Facts)
            {
                if (declared is not null && !declared.Contains(fact.Name))
                    yield return new Diagnostic(
                        DiagnosticCodes.InvalidTransitionState,
                        $"the `{group.Union.Head}` facts in {declKind} '{declName}' name '{fact.Name}', " +
                            $"which is not a variant of union '{union!.Name}'",
                        DiagnosticSeverity.Error,
                        fact.Location);
                if (commands.Contains(fact.Name))
                    yield return new Diagnostic(
                        DiagnosticCodes.DuplicateDeclaration,
                        $"'{fact.Name}' in {declKind} '{declName}' is both a transition and a fact of `{group.Union.Head}`; " +
                            "a command is refused where it is not allowed and a fact never is, so one name cannot be both",
                        DiagnosticSeverity.Error,
                        fact.Location)
                    {
                        Help = "rename the transition",
                    };
                foreach (var arrow in fact.Arrows)
                {
                    if (arrow.FromInit && group.Key.Length == 0)
                        yield return new Diagnostic(
                            DiagnosticCodes.InvalidTransitionState,
                            $"fact '{fact.Name}' in {declKind} '{declName}' leaves `init`, but a fact moves a state that exists; " +
                                "a creation arrow is a transition's",
                            DiagnosticSeverity.Error,
                            arrow.Location);
                    foreach (var rejects in arrow.Checks.SelectMany(check => Binding.ResultFlow.Leaves(check.Rejects)))
                    {
                        if (RejectionForms.Resolve(rejects) is not { Owner: null } bare
                            || TransitionRejections.ReadsAValue(rejects))
                            continue;
                        yield return new Diagnostic(
                            DiagnosticCodes.ProjectionRejectionWithoutContract,
                            $"fact '{fact.Name}' in {declKind} '{declName}' rejects '{bare.Variant}', which names no error union; " +
                                "a fact is refused only through its own `check … rejects E.Member`",
                            DiagnosticSeverity.Error,
                            rejects.Location)
                        {
                            Help = $"name the error union the member belongs to, `rejects SomeError.{bare.Variant}`, or drop the check",
                        };
                    }
                }
            }

            foreach (var variant in VariantsNamed(group))
                foreach (var (_, arrow) in ArrowsOf(group, variant))
                {
                    if (arrow.FromInit)
                        continue;
                    var taken = TransitionChains.FactArmSources(group, variant, arrow, states);
                    List<string> dead = arrow.FromAny
                        ? (taken.Count == 0 ? ["`_`"] : [])
                        : arrow.Sources.Except(taken, StringComparer.Ordinal).Select(source => $"'{source}'").ToList();
                    if (dead.Count == 0)
                        continue;
                    yield return new Diagnostic(
                        DiagnosticCodes.UnreachableMatchArm,
                        $"An arrow of fact '{variant}' in {declKind} '{declName}' is never taken from {string.Join(", ", dead)}: " +
                            "an earlier arrow from there has no `when` guard and is taken first",
                        DiagnosticSeverity.Warning,
                        arrow.Location)
                    {
                        Help = "move the arrow above the unguarded one, or remove it",
                    };
                }

            if (union is null)
                continue;
            foreach (var variant in StatesOf(union))
            {
                var arrows = ArrowsOf(group, variant);
                var open = (states ?? [null!])
                    .Where(state => !arrows.Any(a => a.Arrow.Guard is null && Leaves(a.Arrow, state)))
                    .ToList();
                if (open.Count == 0)
                    continue;
                var where = states is null
                    ? ""
                    : $" in state{(open.Count == 1 ? "" : "s")} {string.Join(", ", open.Select(s => $"'{s}'"))}";
                yield return new Diagnostic(
                    DiagnosticCodes.NonExhaustiveProjection,
                    $"{Capitalized(declKind)} '{declName}' does not handle fact '{variant}' of '{group.Union.Head}'{where}: " +
                        "a fact has already happened, so it cannot be refused, and every state must take it",
                    DiagnosticSeverity.Error,
                    group.Union.Location)
                {
                    Help = (arrows.Count == 0
                        ? $"add `{variant}: _ => unchanged` to the `{group.Union.Head}` group to take it and change nothing"
                        : $"close the chain with an unguarded arrow, or add `{variant}: _ => unchanged` after it in the `{group.Union.Head}` group")
                        + "; to reject it instead, give it an arrow with `check … rejects SomeError.Member`",
                };
            }
        }
    }

    private static string Capitalized(string kind) =>
        kind.Length == 0 ? kind : char.ToUpperInvariant(kind[0]) + kind.Substring(1);
}
