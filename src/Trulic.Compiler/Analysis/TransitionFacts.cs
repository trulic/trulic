using System;
using System.Collections.Generic;
using System.Linq;
using Trulic.Compiler.Ast;
using Trulic.Compiler.Diagnostics;
using Trulic.Compiler.Syntax;

namespace Trulic.Compiler.Analysis;

internal static class TransitionFacts
{
    internal static IReadOnlyList<(TransitionEntry Fact, TransitionArrow Arrow)> ArrowsOf(HandlesGroup group, string variant) =>
        [.. group.Facts
            .Where(fact => string.Equals(fact.Name, variant, StringComparison.Ordinal))
            .SelectMany(fact => fact.Arrows.Select(arrow => (fact, arrow)))];

    internal static IReadOnlyList<string> StatesOf(UnionDecl union) =>
        [.. UnionCases.Of(union).Select(variant => variant.Name)];

    internal static IReadOnlyList<string> MembersOf(UnionDecl union) => StatesOf(union);

    /// <summary>Whether <paramref name="state"/> is a type case, not a variant, of the union
    /// <paramref name="union"/> resolves to.</summary>
    internal static bool IsTypeCase(SymbolEntry? union, string state) =>
        union?.Declaration is UnionDecl declared
        && !declared.Variants.Any(variant => variant.Name == state)
        && MembersOf(declared).Contains(state);

    internal static IReadOnlyList<string> VariantsNamed(HandlesGroup group) =>
        [.. group.Facts.Select(fact => fact.Name).Distinct(StringComparer.Ordinal)];

    internal static bool Leaves(TransitionArrow arrow, string? state) =>
        arrow.FromAny || (state is not null && arrow.SourceVariants.Contains(state, StringComparer.Ordinal));

    internal static ListExpr? SequenceOf(VerifyAssertion assertion) =>
        assertion.Inputs.Count == (assertion.StartsFromState ? 2 : 1) && assertion.Inputs[0] is ListExpr sequence ? sequence : null;

    internal static AstNode? FromStateOf(VerifyAssertion assertion) =>
        assertion.StartsFromState && SequenceOf(assertion) is not null ? assertion.Inputs[1] : null;

    internal static TypeRef? FromStateType(string declName, IReadOnlyList<FieldDecl> fields, TransitionsBlock transitions) =>
        transitions.WholeRecord ? null
        : transitions.TargetField is { } governed ? fields.FirstOrDefault(field => field.Name == governed)?.Type
        : TypeRef.Simple(declName);

    internal static TypeRef? ExpectedValueType(string declName, IReadOnlyList<string> typeParams) =>
        typeParams.Count > 0 ? null : TypeRef.Simple(declName);

    internal static string ExpectedValuePosition(string declName) =>
        $"the expected value of a verify row on '{declName}'";

    internal static string FromStatePosition(string declName) =>
        $"the state a row of facts of '{declName}' folds from";

    internal static HandlesGroup? GroupOf(
        TransitionsBlock transitions, ListExpr sequence, ModuleAnalysis? analysis, Func<string, UnionDecl?>? unionNamed = null)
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
            : transitions.Handles.FirstOrDefault(group => string.Equals(group.Union.Name, owner, StringComparison.Ordinal));
        if (named is not null || unionNamed is null
            || sequence.Elements.Count == 0 || SpelledCase(sequence.Elements[0]) is not { } held)
            return named;
        var holding = transitions.Handles
            .Where(group => unionNamed(group.Union.Name) is { } union
                && union.TypeCases.Any(t => string.Equals(UnionCases.NameOf(t), held, StringComparison.Ordinal)))
            .ToList();
        return holding.Count == 1 ? holding[0] : null;
    }

    internal static string? SpelledCase(AstNode value) => value switch
    {
        ConstructExpr { Type: { TypeArgs.Count: 0 } held } => held.Name,
        LiteralExpr { Kind: LiteralKind.Integer } => "Integer",
        LiteralExpr { Kind: LiteralKind.Decimal } => "Decimal",
        LiteralExpr { Kind: LiteralKind.String } => "String",
        LiteralExpr { Kind: LiteralKind.Boolean } => "Boolean",
        ListExpr { Elements: [var first, ..] } when SpelledCase(first) is { } item => $"List<{item}>",
        _ => null,
    };

    internal static Func<string, UnionDecl?> UnionsIn(ModuleAnalysis analysis) =>
        name => analysis.BindType(TypeRef.Simple(name)) is { } bound
            && analysis.ResolvedDeclarationOf(bound)?.Declaration is UnionDecl union
                ? union
                : null;

    internal static Func<string, UnionDecl?> UnionsIn(SymbolTable symbols) =>
        name => symbols.ResolveType(name)?.Declaration as UnionDecl;

    internal static Func<string, UnionDecl?> UnionsIn(ModuleDecl module, IEnumerable<ModuleDecl> modules)
    {
        var lookup = new Dictionary<string, ModuleDecl>(StringComparer.Ordinal);
        foreach (var m in modules.Prepend(module))
            if (!lookup.ContainsKey(m.Name)) lookup[m.Name] = m;
        return name => TransitionOwnership.UnionNamed(module, name, lookup)?.Union;
    }

    internal static Func<string, IReadOnlyList<FieldDecl>?> RecordFieldsIn(ModuleDecl module, IEnumerable<ModuleDecl> modules)
    {
        var byType = RecordFieldsByTypeIn(module, modules);
        return name => byType(TypeRef.Simple(name));
    }

    internal static Func<TypeRef, IReadOnlyList<FieldDecl>?> RecordFieldsByTypeIn(ModuleDecl module, IEnumerable<ModuleDecl> modules)
    {
        var lookup = new Dictionary<string, ModuleDecl>(StringComparer.Ordinal);
        foreach (var m in modules.Prepend(module))
            if (!lookup.ContainsKey(m.Name)) lookup[m.Name] = m;
        return type =>
        {
            var simple = type.Name.Contains('.') ? type.Name[(type.Name.LastIndexOf('.') + 1)..] : type.Name;
            var decl = VariantDomains.TypeDeclaringModule(module, simple, lookup)?.Declarations
                .FirstOrDefault(d => VariantDomains.DeclaredTypeName(d) == simple);
            var (typeParams, fields) = decl switch
            {
                ShapeDecl shape => (shape.TypeParams, shape.Fields),
                EntityDecl entity => (entity.TypeParams, entity.Fields),
                _ => ((IReadOnlyList<string>?)null, (IReadOnlyList<FieldDecl>?)null),
            };
            if (fields is null || typeParams is null || typeParams.Count == 0 || type.TypeArgs.Count != typeParams.Count)
                return fields;
            var subst = new Dictionary<string, TypeRef>(StringComparer.Ordinal);
            for (var i = 0; i < typeParams.Count; i++)
                subst[typeParams[i]] = type.TypeArgs[i];
            return [.. fields.Select(f => f with { Type = SubstituteTypeRef(f.Type, subst) })];
        };
    }

    private static TypeRef SubstituteTypeRef(TypeRef type, IReadOnlyDictionary<string, TypeRef> subst)
    {
        if (type.TypeArgs.Count == 0 && subst.TryGetValue(type.Name, out var replacement))
            return replacement;
        if (type.TypeArgs.Count == 0)
            return type;
        return type with { TypeArgs = [.. type.TypeArgs.Select(arg => SubstituteTypeRef(arg, subst))] };
    }

    internal static bool HasSeed(TransitionsBlock block) =>
        block.InitRecord is not null || (block.TargetField is null && !block.WholeRecord && block.InitState is not null);

    private static Diagnostic? Unseeded(string declKind, string declName, TransitionsBlock transitions)
    {
        if (transitions.TargetField is not { } field || transitions.Handles.Count == 0 || transitions.InitRecord is not null)
            return null;
        if (transitions.InitState is { } state && !transitions.Decorating)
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
        string declKind, string declName, TransitionsBlock transitions, bool seedRefused,
        ModuleAnalysis analysis, Func<string, UnionDecl?> unionNamed)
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
        string declKind, string declName, IReadOnlyList<string> typeParams, TransitionsBlock transitions,
        IReadOnlyList<string>? states, SymbolTable symbols, ModuleAnalysis analysis)
    {
        if (typeParams.Count > 0)
            foreach (var group in transitions.Handles)
                yield return new Diagnostic(
                    DiagnosticCodes.InvalidTransitionState,
                    $"the `{group.Union.Format()}` facts in {declKind} '{declName}', which is generic in " +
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
            if (symbols.ResolveType(entry.Name)?.Declaration is UnionDecl named)
                yield return new Diagnostic(
                    DiagnosticCodes.DuplicateDeclaration,
                    $"transition '{entry.Name}' in {declKind} '{declName}' is named after union '{named.Name}'; " +
                        "a member named after a union is that union's fact group",
                    DiagnosticSeverity.Error,
                    entry.Location)
                {
                    Help = $"rename the transition, or write the facts it takes as `{entry.Name} {{ Variant: From => To }}`",
                };
        object UnionOf(HandlesGroup group) =>
            symbols.ResolveType(group.Union.Name)?.Declaration as UnionDecl as object ?? group.Union.Name;
        static bool Same(object a, object b) =>
            ReferenceEquals(a, b) || (a is string x && b is string y && string.Equals(x, y, StringComparison.Ordinal));
        var heads = new List<(object Union, HandlesGroup First)>();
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
                $"a second group of union '{(union as UnionDecl)?.Name ?? group.Union.Name}' in {declKind} '{declName}', " +
                    $"whose first is at {first.Line}:{first.Column}; a block names a union's group once",
                DiagnosticSeverity.Error,
                group.Location)
            {
                Help = "merge its members into the first group",
            };
        }
        foreach (var group in transitions.Handles)
        {
            var union = symbols.ResolveType(group.Union.Name)?.Declaration as UnionDecl;
            var declared = union is null ? null : new HashSet<string>(MembersOf(union), StringComparer.Ordinal);
            foreach (var fact in group.Facts)
            {
                if (declared is not null && !declared.Contains(fact.Name))
                    yield return new Diagnostic(
                        DiagnosticCodes.InvalidTransitionState,
                        $"the `{group.Union.Name}` facts in {declKind} '{declName}' name '{fact.Name}', " +
                            $"which is not a variant of union '{union!.Name}'",
                        DiagnosticSeverity.Error,
                        fact.Location);
                if (commands.Contains(fact.Name))
                    yield return new Diagnostic(
                        DiagnosticCodes.DuplicateDeclaration,
                        $"'{fact.Name}' in {declKind} '{declName}' is both a transition and a fact of `{group.Union.Name}`; " +
                            "a command is refused where it is not allowed and a fact never is, so one name cannot be both",
                        DiagnosticSeverity.Error,
                        fact.Location)
                    {
                        Help = "rename the transition",
                    };
                foreach (var arrow in fact.Arrows)
                {
                    if (arrow.FromInit)
                        yield return new Diagnostic(
                            DiagnosticCodes.InvalidTransitionState,
                            $"fact '{fact.Name}' in {declKind} '{declName}' leaves `init`, but a fact moves a state that exists; " +
                                "a creation arrow is a transition's",
                            DiagnosticSeverity.Error,
                            arrow.Location);
                    foreach (var check in arrow.Checks)
                    {
                        if (RejectionForms.Resolve(check.RejectsExpr) is not { Owner: null } bare
                            || TransitionRejections.ReadsAValue(check.RejectsExpr, analysis.Facts))
                            continue;
                        yield return new Diagnostic(
                            DiagnosticCodes.ProjectionRejectionWithoutContract,
                            $"fact '{fact.Name}' in {declKind} '{declName}' rejects '{bare.Variant}', which names no error union; " +
                                "a fact is refused only through its own `check … rejects E.Member`",
                            DiagnosticSeverity.Error,
                            check.RejectsExpr.Location)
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
                    var dead = arrow.FromAny
                        ? taken.Count == 0 ? ["`_`"] : []
                        : arrow.SourceVariants.Except(taken, StringComparer.Ordinal).Select(source => $"'{source}'").ToList();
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
            foreach (var variant in MembersOf(union))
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
                    $"{Capitalized(declKind)} '{declName}' does not handle fact '{variant}' of '{group.Union.Name}'{where}: " +
                        "a fact has already happened, so it cannot be refused, and every state must take it",
                    DiagnosticSeverity.Error,
                    group.Union.Location)
                {
                    Help = (arrows.Count == 0
                        ? $"add `{variant}: _ => unchanged` to the `{group.Union.Name}` group to take it and change nothing"
                        : $"close the chain with an unguarded arrow, or add `{variant}: _ => unchanged` after it in the `{group.Union.Name}` group")
                        + "; to reject it instead, give it an arrow with `check … rejects SomeError.Member`",
                };
            }
        }
    }

    private static string Capitalized(string kind) =>
        kind.Length == 0 ? kind : char.ToUpperInvariant(kind[0]) + kind[1..];
}
