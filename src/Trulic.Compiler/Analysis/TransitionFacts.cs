using System;
using System.Collections.Generic;
using System.Linq;
using Trulic.Compiler.Ast;
using Trulic.Compiler.Diagnostics;

namespace Trulic.Compiler.Analysis;

/// <summary>
/// The facts of a <c>transitions</c> block (#744): the members of its
/// groups, each headed by its union's name, <c>Union { … }</c>. A fact is a
/// variant of the group's union; its arrows are read top down, every member
/// that names the variant in order, and the first whose source matches and
/// whose <c>when</c> holds is taken. A fact has already happened, so every
/// (state, variant) pair is covered by an unguarded arrow (TRULIC2029), and
/// a fact is refused only through its own <c>check … rejects</c>, which
/// names its error or reads a value of one (TRULIC2095). An arrow an earlier unguarded
/// arrow takes first is never taken (TRULIC2049). A transition named after
/// a union in scope is refused (TRULIC2003): that name heads the union's
/// facts.
/// </summary>
internal static class TransitionFacts
{
    /// <summary>The arrows of one variant of a group, top down across every
    /// member that names it.</summary>
    internal static IReadOnlyList<(TransitionEntry Fact, TransitionArrow Arrow)> ArrowsOf(HandlesGroup group, string variant) =>
        [.. group.Facts
            .Where(fact => string.Equals(fact.Name, variant, StringComparison.Ordinal))
            .SelectMany(fact => fact.Arrows.Select(arrow => (fact, arrow)))];

    /// <summary>The states of a union a block governs: the cases its
    /// author declared, type cases first (<see cref="UnionCases.Of"/>), the
    /// names a row's <c>from</c> may give (#744). A type case is named by its
    /// type (#1241, D8). A state union is no error union, so no injected
    /// variant joins it.</summary>
    internal static IReadOnlyList<string> StatesOf(UnionDecl union) =>
        [.. UnionCases.Of(union).Select(variant => variant.Name)];

    /// <summary>The members a group over <paramref name="union"/> owes: its
    /// cases, type cases first, each named by its type (#1241, D8).</summary>
    internal static IReadOnlyList<string> MembersOf(UnionDecl union) => StatesOf(union);

    /// <summary>The variants a group names, in order of first appearance.</summary>
    internal static IReadOnlyList<string> VariantsNamed(HandlesGroup group) =>
        [.. group.Facts.Select(fact => fact.Name).Distinct(StringComparer.Ordinal)];

    /// <summary>Whether an arrow leaves <paramref name="state"/>; a whole
    /// record's one state is <c>null</c>, which only <c>_</c> leaves.</summary>
    internal static bool Leaves(TransitionArrow arrow, string? state) =>
        arrow.FromAny || (state is not null && arrow.SourceVariants.Contains(state, StringComparer.Ordinal));

    /// <summary>The fact sequence a verify row folds (<c>[e1, e2] is …</c>,
    /// or <c>[e1, e2] from State is …</c>), or null for a row that calls a
    /// transition. A second input makes it a row of facts only when the
    /// parser read a <c>from</c> (<see cref="VerifyAssertion.StartsFromState"/>).</summary>
    internal static ListExpr? SequenceOf(VerifyAssertion assertion) =>
        assertion.Inputs.Count == (assertion.StartsFromState ? 2 : 1) && assertion.Inputs[0] is ListExpr sequence ? sequence : null;

    /// <summary>The state a row of facts folds from when it says so
    /// (<c>[e1] from Paid is …</c>, #744), its second input; null for a row
    /// that folds from the block's seed, or for a row that is no row of
    /// facts.</summary>
    internal static AstNode? FromStateOf(VerifyAssertion assertion) =>
        assertion.StartsFromState && SequenceOf(assertion) is not null ? assertion.Inputs[1] : null;

    /// <summary>The type the state a row of facts folds from is a value of
    /// (<see cref="FromStateOf"/>): a union block's own union, or the declared
    /// type of the field a field machine governs, a decorating block's among
    /// them. Null on a whole record, which has no state to name.</summary>
    internal static TypeRef? FromStateType(string declName, IReadOnlyList<FieldDecl> fields, TransitionsBlock transitions) =>
        transitions.WholeRecord ? null
        : transitions.TargetField is { } governed ? fields.FirstOrDefault(field => field.Name == governed)?.Type
        : TypeRef.Simple(declName);

    /// <summary>
    /// The type a transition row's expected value (<c>== value</c>) is a
    /// value of: the row's result, which is the block's owner for a row that
    /// calls a transition and for a row of facts alike (the union on a
    /// union's block, the record on a field machine, a decorating block and a
    /// whole record), as the verify manifest compares it. Null for a generic
    /// owner, whose rows read the instantiation their values pin.
    /// </summary>
    internal static TypeRef? ExpectedValueType(string declName, IReadOnlyList<string> typeParams) =>
        typeParams.Count > 0 ? null : TypeRef.Simple(declName);

    /// <summary>How a refusal names the slot <see cref="ExpectedValueType"/> types.</summary>
    internal static string ExpectedValuePosition(string declName) =>
        $"the expected value of a verify row on '{declName}'";

    /// <summary>How a refusal names the slot <see cref="FromStateOf"/> fills.</summary>
    internal static string FromStatePosition(string declName) =>
        $"the state a row of facts of '{declName}' folds from";

    /// <summary>
    /// The group a fact sequence folds through: the block's one group, or the
    /// group whose union qualifies the sequence's first fact. A type-case fact
    /// is written as its value (#1241, D8), so a first fact whose syntax
    /// names its type (<see cref="SpelledCase"/>) names the one group whose
    /// union holds that type as a case, read through
    /// <paramref name="unionNamed"/>. Null when no group answers.
    /// </summary>
    internal static HandlesGroup? GroupOf(
        TransitionsBlock transitions, ListExpr sequence, ModuleAnalysis? analysis, Func<string, UnionDecl?>? unionNamed = null)
    {
        if (transitions.Handles.Count == 1)
            return transitions.Handles[0];
        // The union the first fact's qualifier binds names the group, through
        // any alias of it (`M.L.Tick` over a library's `type L: Ev`); a bare
        // name is compared only where the qualifier binds nothing here.
        var first = sequence.Elements.Count > 0 ? sequence.Elements[0] : null;
        var named = first is null
            ? null
            : analysis?.BindPatternQualifier(first) is { } qualifier
                ? analysis.ResolveBaseType(qualifier)?.Base.Identity is BoundTypeIdentity.Declared resolved
                    ? transitions.Handles.FirstOrDefault(
                        group => string.Equals(group.Union.Name, resolved.Name, StringComparison.Ordinal))
                    : null
                : Binding.ExpressionTypes.PatternUnionOwner(first, analysis) is { } owner
                    ? transitions.Handles.FirstOrDefault(
                        group => string.Equals(group.Union.Name, owner, StringComparison.Ordinal))
                    : null;
        if (named is not null || unionNamed is null
            || sequence.Elements.Count == 0 || SpelledCase(sequence.Elements[0]) is not { } held)
            return named;
        var holding = transitions.Handles
            .Where(group => unionNamed(group.Union.Name) is { } union
                && union.TypeCases.Any(t => string.Equals(UnionCases.NameOf(t), held, StringComparison.Ordinal)))
            .ToList();
        return holding.Count == 1 ? holding[0] : null;
    }

    /// <summary>
    /// The type case a value's syntax names, with no typed table to read
    /// (#744 with #1241, D8), in <see cref="UnionCases.NameOf"/>'s form: a
    /// construction of a type (<c>Card { … }</c>), a literal's own type
    /// (<c>2</c> is <c>Integer</c>), or a list of what its first element
    /// names (<c>[1, 2]</c> is <c>List&lt;Integer&gt;</c>). Null for any
    /// other value, whose case only the typed table reads.
    /// </summary>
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

    /// <summary>The unions a module's analysis reads by name, for
    /// <see cref="GroupOf"/>.</summary>
    internal static Func<string, UnionDecl?> UnionsIn(ModuleAnalysis analysis) =>
        name => analysis.BindType(TypeRef.Simple(name)) is { } bound
            && analysis.ResolvedDeclarationOf(bound)?.Declaration is UnionDecl union
                ? union
                : null;

    /// <summary>The unions a symbol table reads by name, for
    /// <see cref="GroupOf"/>.</summary>
    internal static Func<string, UnionDecl?> UnionsIn(SymbolTable symbols) =>
        name => symbols.ResolveType(name)?.Declaration as UnionDecl;

    /// <summary>The unions visible from <paramref name="module"/> by name,
    /// for <see cref="GroupOf"/>.</summary>
    internal static Func<string, UnionDecl?> UnionsIn(ModuleDecl module, IEnumerable<ModuleDecl> modules)
    {
        var lookup = new Dictionary<string, ModuleDecl>(StringComparer.Ordinal);
        foreach (var m in modules.Prepend(module))
            if (!lookup.ContainsKey(m.Name)) lookup[m.Name] = m;
        return name => TransitionOwnership.UnionNamed(module, name, lookup)?.Union;
    }

    /// <summary>The fields of the shape or entity a name spells, visible
    /// from <paramref name="module"/> (its own, or one it imports), or null
    /// when the name spells no record.</summary>
    internal static Func<string, IReadOnlyList<FieldDecl>?> RecordFieldsIn(ModuleDecl module, IEnumerable<ModuleDecl> modules)
    {
        var lookup = new Dictionary<string, ModuleDecl>(StringComparer.Ordinal);
        foreach (var m in modules.Prepend(module))
            if (!lookup.ContainsKey(m.Name)) lookup[m.Name] = m;
        return name =>
        {
            var simple = name.Contains('.') ? name[(name.LastIndexOf('.') + 1)..] : name;
            return VariantDomains.TypeDeclaringModule(module, simple, lookup)?.Declarations
                .FirstOrDefault(d => VariantDomains.DeclaredTypeName(d) == simple) switch
            {
                ShapeDecl shape => shape.Fields,
                EntityDecl entity => entity.Fields,
                _ => null,
            };
        };
    }

    /// <summary>
    /// Whether the block has a seed to fold from (#744): a union block's
    /// <c>init State</c>, or a shape's <c>init { … }</c> record. A field
    /// machine's <c>init State</c> is its start node only.
    /// </summary>
    internal static bool HasSeed(TransitionsBlock block) =>
        block.InitRecord is not null || (block.TargetField is null && !block.WholeRecord && block.InitState is not null);

    /// <summary>
    /// A field machine that handles facts is seeded by a record (#744). Its
    /// <c>init State</c> is the start node only (D7): it seeds no record, so
    /// <c>Replay</c> and every row of facts would have nothing to fold from,
    /// and a fact that moves the state could never discharge the row it owes.
    /// One refusal for the cause, so each row does not repeat it.
    /// </summary>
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

    /// <summary>
    /// The rules of a block's fact rows: a sequence folds through one group,
    /// from the block's seed. <c>RejectionRowAnalyzer</c> owns its
    /// <c>rejects</c> expectation, against the group's channel.
    /// </summary>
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
            // A union block's row that names its state folds from it, seed
            // or not; a field machine's builds that state into its seed record.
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

    /// <summary>
    /// The rules of a block's facts. <paramref name="states"/> are the
    /// states of the block's union, or null on a whole-record block, whose
    /// one state is the record.
    /// </summary>
    internal static IEnumerable<Diagnostic> Diagnose(
        string declKind, string declName, IReadOnlyList<string> typeParams, TransitionsBlock transitions,
        IReadOnlyList<string>? states, SymbolTable symbols, ModuleAnalysis analysis)
    {
        // A generic owner's block has no `Apply` or `Replay` (its type
        // arguments are the host's to name per call), and a row of facts
        // names none, so there is no fold to run.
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
        // A block names a union's group once (Codex 4406176836): a second
        // group would emit a second `Apply` and `Replay` over the same fact
        // type, which the host compiler refuses. Two heads name one union
        // when they resolve to one declaration; a head that resolves to no
        // union is one union's with a head that reads alike.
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
                    // A fact is refused only through its own check, which
                    // names the error it rejects into: no group head declares
                    // one. A bare name a value binds is that value
                    // (TransitionRejections.ReadsAValue), as in a command.
                    foreach (var check in arrow.Checks)
                    {
                        if (RejectionForms.Resolve(check.RejectsExpr) is not { Owner: null } bare
                            || TransitionRejections.ReadsAValue(check.RejectsExpr, analysis.Typed))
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

            // An arrow an earlier unguarded arrow of its variant takes first
            // is never taken (TRULIC2049), as a command's is. A `_` is dead
            // only when every state is taken before it.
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
