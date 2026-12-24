using System.Collections.Concurrent;
using System.Collections.Immutable;
using System.Globalization;
using System.Numerics;
using System.Runtime.CompilerServices;
using Trulic.Compiler.Analysis.Binding;
using Trulic.Compiler.Diagnostics;
using Trulic.Compiler.Lowering;
using Trulic.Compiler.Naming;
using Trulic.Compiler.Hir;
using Trulic.Compiler.Syntax;
using Trulic.Compiler.Syntax.Tree;
using Trulic.Compiler.Syntax.Views;

namespace Trulic.Compiler.Analysis;

public static class TransitionAnalyzer
{
    private static readonly Dictionary<string, string> EmptyScope = new(0, StringComparer.Ordinal);

    private static readonly ConditionalWeakTable<ModuleAnalysis,
        ConcurrentDictionary<BoundType, CoverageDomain>> CoverageDomains = new();

    private sealed class CoverageTypeComparer : IEqualityComparer<BoundType>
    {
        public static CoverageTypeComparer Instance { get; } = new();

        public bool Equals(BoundType? left, BoundType? right) =>
            ReferenceEquals(left, right)
            || left is not null && right is not null && ModuleAnalysis.SameType(left, right);

        public int GetHashCode(BoundType type)
        {
            unchecked
            {
                var hash = type.Identity.GetHashCode();
                foreach (var argument in type.TypeArguments)
                    hash = hash * 31 + GetHashCode(argument);
                return hash;
            }
        }
    }

    private sealed class CoverageBuildMemo
    {
        public object Gate { get; } = new();
        public Dictionary<BoundType, CoverageDomain> Domains { get; } =
            new(CoverageTypeComparer.Instance);
    }
    private sealed class AliasContext(
        IReadOnlyDictionary<string, ParsedModule>? moduleLookup,
        string? consumingModule,
        VariantDomains.InjectionScope? injectionScope = null)
    {
        public static readonly AliasContext Empty = new(null, null);

        public IReadOnlyDictionary<string, ParsedModule>? ModuleLookup { get; } = moduleLookup;
        public string? ConsumingModule { get; } = consumingModule;

        private VariantDomains.InjectionScope? _injectionScope = injectionScope;

        public VariantDomains.InjectionScope GetOrBuildInjectionScope() =>
            _injectionScope ??= VariantDomains.InjectionScope.Build([.. ModuleLookup!.Values]);
    }

    internal static bool IsRefusedDecoration(BoundRecordDecl record, BoundTransitions transitions, BoundModule hir) =>
        transitions.RefusedDecoration;

    internal static IReadOnlyList<Diagnostic> CheckExhaustiveness(
        BoundModule hir,
        SymbolTable symbols,
        Func<BoundExpr, string?>? entered = null,
        Func<BoundExpr, bool>? calls = null)
    {
        var effectiveEntered = entered ?? TransitionTargets.EnteredBy(hir);
        var effectiveCalls = calls ?? TransitionTargets.CallsBy(hir);
        var diagnostics = new List<Diagnostic>();
        foreach (var shape in hir.DeclarationsOf<BoundShapeDecl>())
        {
            if (shape.Transitions is not null)
                diagnostics.AddRange(CheckExhaustiveness(shape, hir, symbols, effectiveEntered, effectiveCalls));
        }
        foreach (var entity in hir.DeclarationsOf<BoundEntityDecl>())
        {
            if (entity.Transitions is not null)
                diagnostics.AddRange(CheckExhaustiveness(entity, hir, symbols, effectiveEntered, effectiveCalls));
        }
        foreach (var union in hir.DeclarationsOf<BoundUnionDecl>())
        {
            if (union.Transitions is not null)
                diagnostics.AddRange(CheckExhaustiveness(union, hir, symbols, effectiveEntered, effectiveCalls));
        }
        return diagnostics;
    }

    internal static IReadOnlyList<Diagnostic> CheckExhaustiveness(
        BoundRecordDecl record,
        BoundModule hir,
        SymbolTable symbols,
        Func<BoundExpr, string?>? entered = null,
        Func<BoundExpr, bool>? calls = null)
    {
        if (record.Transitions is not { } transitions || IsRefusedDecoration(record, transitions, hir))
            return [];
        return CheckExhaustivenessCore(
            record is BoundEntityDecl ? "entity" : "shape",
            record.Name,
            record.TypeParameters,
            record.Fields,
            transitions,
            hir,
            symbols,
            record.Location,
            hostUnion: null,
            entered: entered ?? TransitionTargets.EnteredBy(hir),
            calls: calls ?? TransitionTargets.CallsBy(hir));
    }

    internal static IReadOnlyList<Diagnostic> CheckExhaustiveness(
        BoundUnionDecl union,
        BoundModule hir,
        SymbolTable symbols,
        Func<BoundExpr, string?>? entered = null,
        Func<BoundExpr, bool>? calls = null) =>
        union.Transitions is not { } transitions
            ? []
            : CheckExhaustivenessCore(
                "union",
                union.Name,
                union.TypeParameters,
                ImmutableArray<BoundField>.Empty,
                transitions,
                hir,
                symbols,
                union.Location,
                hostUnion: union,
                entered: entered ?? TransitionTargets.EnteredBy(hir),
                calls: calls ?? TransitionTargets.CallsBy(hir));

    private readonly record struct StateUnionInfo(
        string Name,
        IReadOnlyList<string> VariantNames,
        IReadOnlyList<string> AllStates,
        IReadOnlyList<string> PayloadStates,
        bool HasTypeCases);

    private static IEnumerable<Diagnostic> RetiredSpellings(BoundTransitions transitions)
    {
        foreach (var claim in transitions.Never)
        {
            if (claim.View is not NeverClaimSyntax { RetiredKeyword: true } neverClaim)
                continue;
            var headerLocation = neverClaim.Node.Parent is { Kind: SyntaxKind.NeverBlock } block
                ? block.Location
                : neverClaim.Location;
            yield return new Diagnostic(
                DiagnosticCodes.RetiredTransitionSpelling,
                $"`{Syntax.RetiredTransitionSpellings.Forbidden}` is now `never`: " +
                    $"write `never {(claim.Sources.Length == 1 ? claim.Sources[0] : "[" + string.Join(", ", claim.Sources) + "]")} => {claim.Target}`, " +
                    "or `never ever` to rule out every route",
                DiagnosticSeverity.Error,
                headerLocation);
        }

        foreach (var entry in transitions.Entries)
        {
            if (entry.View is TransitionSyntax { EmptyParens: true })
            {
                yield return new Diagnostic(
                    DiagnosticCodes.RetiredTransitionSpelling,
                    $"Transition '{entry.Name}' takes no parameters, so it is written `{entry.Name}`, not `{entry.Name}()`",
                    DiagnosticSeverity.Error,
                    entry.Location);
            }

            foreach (var arrow in entry.Arrows)
            {
                if (arrow.View is not TransitionArrowSyntax { EmptyWith: true })
                    continue;
                yield return new Diagnostic(
                    DiagnosticCodes.RetiredTransitionSpelling,
                    $"An arrow of transition '{entry.Name}' writes an empty `with {{ }}`; an arrow that updates nothing writes no `with`",
                    DiagnosticSeverity.Error,
                    arrow.Location);
            }
        }

        foreach (var block in transitions.Verify)
        {
            foreach (var row in block.Rows)
            {
                if (row.Expectation.Rejects is not { } value
                    || !TransitionRejections.NamesRetiredInvalidState(value))
                    continue;
                yield return new Diagnostic(
                    DiagnosticCodes.RetiredTransitionSpelling,
                    $"A transition row rejects `{value.Spelling}`, which is no longer " +
                        "added to the error union; a transition refuses a state it lists no arrow from with " +
                        "the block's own `NotAllowed`",
                    DiagnosticSeverity.Error,
                    value.Location)
                {
                    Help = "write `rejects NotAllowed`",
                };
            }
        }
    }

    private static IEnumerable<Diagnostic> ClaimRowCalls(
        string declKind, string declName, BoundTransitions transitions)
    {
        foreach (var block in transitions.Forall)
        {
            foreach (var row in block.Rows)
            {
                if (row.Inputs.Length != 1
                    || row.CalledTransition is not { } name
                    || HirBinder.Unwrap(row.Inputs[0].Value) is not BoundCall call)
                    continue;
                var hasNamed = transitions.Decorating
                    ? transitions.Lent.Any(e => string.Equals(e.Name, name, StringComparison.Ordinal))
                    : transitions.Entries.Any(e => string.Equals(e.Name, name, StringComparison.Ordinal));
                if (!hasNamed)
                {
                    var available = transitions.Decorating
                        ? transitions.Lent.Select(e => e.Name).Distinct()
                        : transitions.Entries.Select(e => e.Name).Distinct();
                    yield return new Diagnostic(
                        DiagnosticCodes.UndefinedSymbol,
                        $"`{name}` names no transition of {declKind} '{declName}'",
                        DiagnosticSeverity.Error,
                        call.Callee.Location)
                    {
                        Help = $"call one of: {string.Join(", ", available)}",
                    };
                    continue;
                }
                if (RowArity(transitions, name, call, row.CallArgumentNames, capabilities: false) is { } wrong)
                    yield return wrong;
            }
        }
    }

    private static IEnumerable<Diagnostic> VerifyRowCalls(BoundModule hir, string owner, BoundTransitions transitions)
    {
        foreach (var block in transitions.Verify)
        {
            BoundVerifyRow? previous = null;
            foreach (var row in block.Rows)
            {
                if (row.GivenCount.HasValue)
                {
                    if (row.CalledTransition is null || row.Expectation.Rejects is not null ||
                        !hir.DeclarationsOf<BoundEntityDecl>().Any(e => e.Name == owner && e.TypeParameters.IsEmpty))
                        yield return new Diagnostic(DiagnosticCodes.InvalidTransitionState,
                            "Start a flow with a successful command on a non-generic entity.", DiagnosticSeverity.Error, row.Location);
                }
                if (row.ContinuesHistory && previous?.GivenCount is not null)
                    yield return new Diagnostic(DiagnosticCodes.InvalidTransitionState,
                        "A flow ends after the transaction. Start a new row.", DiagnosticSeverity.Error, row.Location);
                if (row.ContinuesHistory && previous is { Expectation.Rejects: not null }
                    && transitions.EntryCalledBy(previous) is { IsCreation: true })
                    yield return new Diagnostic(DiagnosticCodes.FunctionCallArity,
                        "A rejected creation leaves no state for this step.", DiagnosticSeverity.Error, row.Location);
                previous = row;
                if (row.Query is { } query)
                {
                    var fn = row.ObservationIn(hir);
                    if (fn is null || fn.Kind == FunctionKind.Extern || fn.Parameters.Length == 0
                        || fn.Parameters[0].Type.Head != owner)
                        yield return new Diagnostic(DiagnosticCodes.UndefinedSymbol,
                            $"Use a pure or contextual query that takes '{owner}' first after `and`. Check '{query}'.",
                            DiagnosticSeverity.Error, row.Location);
                    continue;
                }
                if (row.ContinuesHistory && transitions.EntryCalledBy(row) is { IsCreation: true })
                    yield return new Diagnostic(DiagnosticCodes.FunctionCallArity,
                        "A creation command cannot take the state from a previous step.", DiagnosticSeverity.Error, row.Location);
                if (row.CalledTransition is not { } name
                    || row.Inputs.Length == 0
                    || HirBinder.Unwrap(row.Inputs[0].Value) is not BoundCall call)
                    continue;
                if (RowArity(transitions, name, call, row.CallArgumentNames, capabilities: true) is { } wrong)
                    yield return wrong;
            }
        }
    }

    private static Diagnostic? RowArity(
        BoundTransitions transitions,
        string name,
        BoundCall call,
        ImmutableArray<string?> argumentNames,
        bool capabilities)
    {
        var named = new List<(bool IsCreation, int ParamCount)>();
        if (transitions.Decorating)
        {
            foreach (var lent in transitions.Lent)
                if (string.Equals(lent.Name, name, StringComparison.Ordinal))
                    named.Add((false, lent.Parameters.Length));
        }
        else
        {
            foreach (var entry in transitions.Entries)
                if (string.Equals(entry.Name, name, StringComparison.Ordinal))
                    named.Add((entry.IsCreation, entry.Parameters.Length));
        }
        if (named.Count == 0)
            return null;
        var passed = argumentNames.Count(argName => argName is null);
        var extra = capabilities ? transitions.CapabilitiesInForce.Length : 0;
        static int Least((bool IsCreation, int ParamCount) entry) => (entry.IsCreation ? 0 : 1) + entry.ParamCount;
        var counts = named
            .SelectMany(entry => Enumerable.Range(Least(entry), extra + 1))
            .Distinct()
            .OrderBy(n => n)
            .ToList();
        if (counts.Contains(passed))
            return null;
        string message;
        if (counts.Count == 1)
        {
            var entry = named[0];
            var what = entry.IsCreation
                ? Count(entry.ParamCount, "parameter")
                : entry.ParamCount == 0 ? "the state" : $"the state and {Count(entry.ParamCount, "parameter")}";
            message = $"'{name}' takes {Count(counts[0], "argument")} ({what}), and this row passes {passed}.";
        }
        else
        {
            var parts = (named.Count > 1 ? "one for each parameter of an overload" : "one for each parameter")
                + (extra > 0 ? ", then the block's capabilities" : "");
            var state = named.All(e => e.IsCreation) ? "" : "the state first, ";
            message = $"'{name}' takes {string.Join(" or ", counts)} arguments, {state}{parts}, and this row passes {passed}.";
        }
        return new Diagnostic(DiagnosticCodes.FunctionCallArity, message, DiagnosticSeverity.Error, call.Location);

        static string Count(int n, string noun) => n == 1 ? $"1 {noun}" : $"{n} {noun}s";
    }

    private static IEnumerable<BoundExpr> RejectionPayloads(BoundTransitions transitions)
    {
        foreach (var entry in transitions.Entries)
        {
            foreach (var arrow in entry.Arrows)
                foreach (var check in arrow.Checks)
                    yield return check.Rejects;
            if (entry.Clauses is { } clauses)
                foreach (var check in clauses.Checks)
                    yield return check.Rejects;
            if (entry.OtherwiseRejects is { } otherwise)
                yield return otherwise;
        }
    }

    private static Diagnostic? DecoratingChannel(
        string declKind, string declName, ImmutableArray<BoundField> fields, BoundTransitions transitions,
        ModuleAnalysis analysis)
    {
        if (!transitions.Decorating || transitions.LentErrorIn(analysis) is not { } inherited)
            return null;
        var union = fields.FirstOrDefault(f => f.Name == transitions.TargetField)?.Type.Head ?? transitions.TargetField;
        foreach (var payload in RejectionPayloads(transitions))
        {
            if (TransitionRejections.ErrorOf(payload, analysis) is not { } own || own.SameAs(inherited))
                continue;
            return new Diagnostic(
                DiagnosticCodes.MixedTransitionRejectionUnions,
                $"the `transitions on {transitions.TargetField}` block of {declKind} '{declName}' rejects "
                    + $"{TransitionRejections.Spelling(own, analysis)}, but union '{union}' rejects "
                    + $"{TransitionRejections.Spelling(inherited, analysis)} in the transitions the block takes over; a transition "
                    + "block rejects a single error union, so its helpers share one typed error channel",
                DiagnosticSeverity.Error,
                payload.Location)
            {
                Help = $"reject a member of '{TransitionRejections.Spelling(inherited, analysis)}' here, as the union's transitions do",
            };
        }
        return null;
    }

    private static IEnumerable<Diagnostic> UnresolvedRejectionTargets(
        string declKind, string declName, BoundTransitions transitions, SymbolTable symbols, ModuleAnalysis analysis)
    {
        foreach (var payload in RejectionPayloads(transitions))
        {
            if (TransitionRejections.ReadsAValue(payload))
                continue;
            var unwrapped = HirBinder.Unwrap(payload);
            IReadOnlyList<string>? parts = unwrapped.WrittenCallPath
                ?? unwrapped.WrittenPath
                ?? (unwrapped is BoundRecord { Written.Head: var name } && name.IndexOf('.') >= 0
                    ? name.Split('.')
                    : null);
            if (parts is not { Count: 2 })
                continue;
            var written = string.Join(".", parts.Take(parts.Count - 1));
            if (symbols.ResolveType(written, includeErrorTypes: true) is not null
                || symbols.ResolveType(parts[^2], includeErrorTypes: true) is not null)
                continue;
            yield return new Diagnostic(
                DiagnosticCodes.UndefinedType,
                $"Transition in {declKind} '{declName}' rejects '{string.Join(".", parts)}', but "
                    + $"'{written}' names no error union in scope; declare it as an 'error' "
                    + "or import the module that declares it",
                DiagnosticSeverity.Error,
                payload.Location);
        }
    }

    private static List<Diagnostic> CheckExhaustivenessCore(
        string declKind,
        string declName,
        ImmutableArray<string> typeParams,
        ImmutableArray<BoundField> fields,
        BoundTransitions transitions,
        BoundModule hir,
        SymbolTable symbols,
        SourceLocation declLocation,
        BoundUnionDecl? hostUnion,
        Func<BoundExpr, string?>? entered,
        Func<BoundExpr, bool>? calls)
    {
        var diagnostics = new List<Diagnostic>();
        var analysis = hir.Analysis;

        foreach (var group in transitions.Handles)
            if (!group.Key.IsEmpty)
            {
                if (!typeParams.IsEmpty)
                    diagnostics.Add(new Diagnostic(DiagnosticCodes.InvalidTransitionState,
                        "A keyed fact group needs a non-generic recipient.", DiagnosticSeverity.Error, group.Location));
                diagnostics.AddRange(TransitionFacts.Keys(group, fields, transitions.TargetField, declName, analysis));
            }
        diagnostics.AddRange(RetiredSpellings(transitions));
        diagnostics.AddRange(DuplicateSignatures(hir.Name, declName, typeParams, transitions));
        diagnostics.AddRange(GeneratedMemberNames(declKind, declName, typeParams, transitions));
        diagnostics.AddRange(CommandUnionFieldNames(declKind, declName, typeParams, fields, transitions));
        diagnostics.AddRange(TransitionChains.Diagnose(declKind, declName, transitions));
        diagnostics.AddRange(ClaimRowCalls(declKind, declName, transitions));

        var errors = TransitionRejections.BlockErrors(transitions, analysis);
        if (errors.Count > 1)
        {
            diagnostics.Add(DecoratingChannel(declKind, declName, fields, transitions, analysis)
                ?? new Diagnostic(
                    DiagnosticCodes.MixedTransitionRejectionUnions,
                    $"Transitions in {declKind} '{declName}' reject more than one error union " +
                    $"({string.Join(", ", ErrorNames(errors))}); a transition block must reject a single " +
                    "error union so its helpers share one typed error channel",
                    DiagnosticSeverity.Error,
                    transitions.Location));
        }

        diagnostics.AddRange(UnresolvedRejectionTargets(declKind, declName, transitions, symbols, analysis));
        diagnostics.AddRange(VerifyRowCalls(hir, declName, transitions));

        foreach (var unionName in TransitionRejections.WrittenOwnerNames(transitions, analysis))
        {
            var resolved = symbols.ResolveType(unionName, includeErrorTypes: true);

            if (resolved is { IsBuiltIn: true })
            {
                diagnostics.Add(new Diagnostic(
                    DiagnosticCodes.BuiltInTransitionRejectionType,
                    $"Transition in {declKind} '{declName}' rejects built-in error type '{unionName}'; " +
                    "a transition rejects a member of a declared error union — reject a declared error union instead",
                    DiagnosticSeverity.Error,
                    transitions.Location));
                continue;
            }

            if (resolved is { IsBuiltIn: false, Syntax: not ErrorDeclarationSyntax })
            {
                diagnostics.Add(new Diagnostic(
                    DiagnosticCodes.NonErrorTransitionRejectionType,
                    $"Transition in {declKind} '{declName}' rejects '{unionName}', which is not a " +
                    $"declared error union; a transition's rejection type must be an 'error' " +
                    $"declaration — declare '{unionName}' as an 'error'",
                    DiagnosticSeverity.Error,
                    transitions.Location));
            }
        }

        foreach (var error in errors.Where(error => error.IsError && error.Declares(TransitionRejections.NotAllowed)))
        {
            diagnostics.Add(new Diagnostic(
                DiagnosticCodes.DuplicateDeclaration,
                $"Error '{error.Name}' declares a member 'NotAllowed', and the transitions in {declKind} " +
                    $"'{declName}' reject with '{error.Name}'; `NotAllowed` is the block's own refusal, " +
                    "so the name is taken twice",
                DiagnosticSeverity.Error,
                transitions.Location)
            {
                Help = $"rename the member of '{error.Name}'",
            });
        }

        if (transitions.WholeRecord)
        {
            // The whole record is the state (#744): one node, no graph.
            foreach (var claim in transitions.Never)
                diagnostics.Add(new Diagnostic(
                    DiagnosticCodes.InvalidTransitionState,
                    $"`never` in the `transitions` block of {declKind} '{declName}': the whole record is the state, " +
                        "so there is no other state to rule out",
                    DiagnosticSeverity.Error,
                    claim.Location));
            diagnostics.AddRange(InitRecordFields(declKind, declName, fields, transitions, null, entered, analysis));
            diagnostics.AddRange(TransitionFacts.Diagnose(declKind, declName, typeParams, transitions, null, symbols, analysis));
            return diagnostics;
        }

        StateUnionInfo stateUnion;
        string stateSource;
        if (hostUnion is not null)
        {
            stateUnion = new StateUnionInfo(
                hostUnion.Name,
                [.. hostUnion.Variants.Select(v => v.Name)],
                TransitionFacts.StatesOf(hostUnion),
                [.. hostUnion.Variants.Where(v => v.Fields.Length > 0).Select(v => v.Name)],
                hostUnion.TypeCases.Length > 0);
            stateSource = $"the block governs union '{hostUnion.Name}'";
            diagnostics.AddRange(
                CapturedEmittedTypeNames(
                    declKind, declName, typeParams, hostUnion.Name, stateSource, transitions, declLocation, analysis));
            foreach (var entry in transitions.Entries.Concat(transitions.Handles.SelectMany(group => group.Facts)))
                foreach (var arrow in entry.Arrows)
                    foreach (var update in arrow.Updates)
                        diagnostics.Add(new Diagnostic(
                            DiagnosticCodes.InvalidFieldAccess,
                            $"Transition '{entry.Name}' in union '{hostUnion.Name}' sets '{string.Join(".", update.Path)}' " +
                                "with `with`, but a union's own transitions have no fields to set: the state is the union value",
                            DiagnosticSeverity.Error,
                            update.Location)
                        {
                            Help = "drop the `with` clause, or put the data in the target state's payload: `=> Shipped(At: now)`",
                        });
        }
        else if (GovernedFieldUnion(
                     declKind, declName, typeParams, fields, transitions, symbols, declLocation,
                     diagnostics, out _, analysis) is { } fieldUnion)
        {
            stateUnion = new StateUnionInfo(
                fieldUnion.Name ?? "",
                [.. fieldUnion.Variants.Select(v => v.Name ?? "")],
                TransitionFacts.StatesOf(fieldUnion),
                [.. fieldUnion.Variants.Where(v => v.Fields.Count > 0).Select(v => v.Name ?? "")],
                fieldUnion.TypeCases.Count > 0);
        }
        else
        {
            return diagnostics;
        }

        var allVariants = new HashSet<string>(stateUnion.AllStates);

        void CheckVariantDeclared(string variantName, SourceLocation location)
        {
            if (allVariants.Contains(variantName))
                return;
            diagnostics.Add(new Diagnostic(
                DiagnosticCodes.InvalidTransitionState,
                $"Transition in {declKind} '{declName}' references variant '{variantName}', " +
                $"which is not declared on union '{stateUnion.Name}'",
                DiagnosticSeverity.Error,
                location));
        }

        void CheckTargetOwner(BoundExpr target, string variantName)
        {
            if (!allVariants.Contains(variantName))
                return;

            var qualifier = TargetUnionOwner(target, analysis);
            if (qualifier is null)
                return;
            var owner = DeclaredDomain(qualifier, symbols);
            if (owner is null
                || string.Equals(owner.Name, stateUnion.Name, StringComparison.Ordinal)
                || !owner.Declares(variantName))
            {
                return;
            }
            diagnostics.Add(new Diagnostic(
                DiagnosticCodes.InvalidTransitionState,
                $"Transition in {declKind} '{declName}' targets variant '{variantName}' qualified with " +
                $"union '{owner.Name}', but variant '{variantName}' must come from union " +
                $"'{stateUnion.Name}' — " +
                (transitions.TargetField is { } governed
                    ? $"the type of the governed field '{governed}'"
                    : "the union the block is declared on"),
                DiagnosticSeverity.Error,
                target.Location));
        }

        void CheckGovernedUpdate(string transition, BoundTransitionArrow arrow, string help)
        {
            foreach (var update in arrow.Updates)
                if (transitions.TargetField is { } governedField && update.Path.Length > 0 && update.Path[0] == governedField)
                    diagnostics.Add(new Diagnostic(
                        DiagnosticCodes.InvalidFieldAccess,
                        $"The `with` of '{transition}' in {declKind} '{declName}' sets '{governedField}', which the target of the arrow sets",
                        DiagnosticSeverity.Error,
                        update.Location)
                    {
                        Help = help,
                    });
        }

        foreach (var lent in transitions.Lent)
            if (lent.Clauses is { } clauses)
                CheckGovernedUpdate(lent.Name, clauses,
                    $"the arrows of '{stateUnion.Name}' name the target; set only the other fields of '{declName}' in `with`");

        foreach (var transitionEntry in transitions.Entries.Concat(transitions.Handles.SelectMany(group => group.Facts)))
        {
            foreach (var arrow in transitionEntry.Arrows)
            {
                foreach (var source in arrow.Sources)
                    CheckVariantDeclared(source, arrow.Location);
                foreach (var repeated in arrow.Sources.GroupBy(source => source, StringComparer.Ordinal).Where(group => group.Count() > 1))
                    diagnostics.Add(new Diagnostic(
                        DiagnosticCodes.DuplicateDeclaration,
                        $"Transition '{transitionEntry.Name}' in {declKind} '{declName}' lists the state '{repeated.Key}' twice in one arrow",
                        DiagnosticSeverity.Error,
                        arrow.Location));
                CheckGovernedUpdate(transitionEntry.Name, arrow,
                    $"name the state as the target: `=> <state>`, and set only the other fields of '{declName}' in `with`");

                // An inherited arrow's target is the union's, checked there.
                if (arrow.Inherited || arrow.Target is not { } target)
                    continue;
                if (entered?.Invoke(target) is not null)
                    continue;
                var targetName = VariantNameOf(target);
                if (targetName is not null && allVariants.Contains(targetName)
                    && target.WrittenCallPath is { } headParts && calls?.Invoke(target) == true)
                {
                    diagnostics.Add(new Diagnostic(
                        DiagnosticCodes.InvalidTransitionState,
                        $"Transition in {declKind} '{declName}' targets `{target.Spelling}`, " +
                        $"a call of function '{string.Join(".", headParts)}', which builds no state of union " +
                        $"'{stateUnion.Name}' and enters none of its type cases",
                        DiagnosticSeverity.Error,
                        target.Location)
                    {
                        Help = $"build the state through its union, `{stateUnion.Name}.{targetName}(…)`, or bare, `{targetName}(…)`",
                    });
                    continue;
                }
                if (targetName is not null)
                {
                    CheckVariantDeclared(targetName, target.Location);
                    CheckTargetOwner(target, targetName);
                }
            }
        }

        foreach (var claim in transitions.Never)
        {
            foreach (var source in claim.Sources)
                CheckVariantDeclared(source, claim.Location);
            CheckVariantDeclared(claim.Target, claim.Location);
        }
        if (transitions.InitState is { } init)
        {
            CheckVariantDeclared(init, transitions.InitSite);
            if (stateUnion.PayloadStates.Contains(init, StringComparer.Ordinal))
                diagnostics.Add(new Diagnostic(
                    DiagnosticCodes.InvalidTransitionState,
                    $"`init {init}` in {declKind} '{declName}' names a state that carries a payload, which `init` gives no value",
                    DiagnosticSeverity.Error,
                    transitions.InitSite)
                {
                    Help = "start in a state without a payload, or "
                        + (transitions.TargetField is { } seeded
                            ? $"seed the record: `init {{ {seeded}: {init}(…), … }}`"
                            : $"enter '{init}' with a creation arrow: `Start(…): init => {init}(…)`"),
                });
            // A type case holds a value, which `init State` cannot name.
            if (stateUnion.HasTypeCases && !stateUnion.VariantNames.Any(v => v == init) && allVariants.Contains(init))
                diagnostics.Add(new Diagnostic(
                    DiagnosticCodes.InvalidTransitionState,
                    $"`init {init}` in {declKind} '{declName}' names the type case '{init}' of union '{stateUnion.Name}', " +
                        "which holds a value of its type that `init` cannot name",
                    DiagnosticSeverity.Error,
                    transitions.InitSite)
                {
                    Help = $"start in an inline case, or enter '{init}' with a creation arrow that gives its value: `Start(v: {init}): init => v`",
                });
        }
        diagnostics.AddRange(InitRecordFields(declKind, declName, fields, transitions, stateUnion, entered, analysis));
        diagnostics.AddRange(TransitionFacts.Diagnose(
            declKind, declName, typeParams, transitions, stateUnion.AllStates, symbols, analysis));

        return diagnostics;
    }

    private static IEnumerable<Diagnostic> InitRecordFields(
        string declKind, string declName, ImmutableArray<BoundField> fields, BoundTransitions transitions,
        StateUnionInfo? stateUnion, Func<BoundExpr, string?>? entered, ModuleAnalysis analysis)
    {
        if (transitions.InitRecord is not { } record)
            yield break;
        var location = transitions.InitSite;
        var set = new HashSet<string>(StringComparer.Ordinal);
        foreach (var assignment in record)
        {
            var name = assignment.Path[0];
            if (!fields.Any(f => f.Name == name))
                yield return new Diagnostic(
                    DiagnosticCodes.InvalidFieldAccess,
                    $"`init` of the `transitions` block of {declKind} '{declName}' sets '{name}', " +
                        $"which is not a field of '{declName}'",
                    DiagnosticSeverity.Error,
                    assignment.Location);
            // A field set twice, or through a path, is FieldNameAnalyzer's, as in every list (#1353).
            else
                set.Add(name);
        }
        var missing = fields.Where(f => !set.Contains(f.Name)).Select(f => $"'{f.Name}'").ToList();
        if (missing.Count > 0)
            yield return new Diagnostic(
                DiagnosticCodes.ConstructionMissingField,
                $"`init` of the `transitions` block of {declKind} '{declName}' leaves {string.Join(", ", missing)} unset; " +
                    "the record it seeds is the first state, so it sets every field",
                DiagnosticSeverity.Error,
                location);
        if (stateUnion is not { } union || transitions.TargetField is not { } governed
            || record.FirstOrDefault(a => a.Path.Length == 1 && a.Path[0] == governed) is not { } start)
            yield break;
        // A value of another type is the slot rule's to refuse.
        if (analysis.Facts.MisfitSlotAt(start.Value.Syntax) is not null)
            yield break;
        var state = TransitionTargets.StartStateOf(transitions, entered);
        var named = start.Value.IsWrittenName;
        var cases = named ? union.VariantNames : union.AllStates;
        if (state is null || (!named && !cases.Contains(state, StringComparer.Ordinal)))
            yield return new Diagnostic(
                DiagnosticCodes.InvalidTransitionState,
                $"`init` of the `transitions on {governed}` block of {declKind} '{declName}' sets '{governed}' to a value " +
                    $"that names no state of union '{union.Name}'; the governed field starts in a state",
                DiagnosticSeverity.Error,
                start.Value.Location)
            {
                Help = $"name a state: `{governed}: {(union.VariantNames is [var first, ..] ? first : "State")}`",
            };
        else if (!cases.Contains(state, StringComparer.Ordinal))
            yield return new Diagnostic(
                DiagnosticCodes.InvalidTransitionState,
                $"Transition in {declKind} '{declName}' references variant '{state}', " +
                    $"which is not declared on union '{union.Name}'",
                DiagnosticSeverity.Error,
                start.Value.Location);
    }

    private static UnionDeclarationSyntax? GovernedFieldUnion(
        string declKind,
        string declName,
        ImmutableArray<string> typeParams,
        ImmutableArray<BoundField> fields,
        BoundTransitions transitions,
        SymbolTable symbols,
        SourceLocation declLocation,
        List<Diagnostic> diagnostics,
        out string stateSource,
        ModuleAnalysis analysis)
    {
        stateSource = "";
        var targetField = fields.FirstOrDefault(f => f.Name == transitions.TargetField);

        if (targetField is null)
        {
            diagnostics.Add(new Diagnostic(
                DiagnosticCodes.InvalidTransitionTargetField,
                $"Transitions in {declKind} '{declName}' target field '{transitions.TargetField}', " +
                $"but {declKind} '{declName}' declares no such field",
                DiagnosticSeverity.Error,
                transitions.Location));
            return null;
        }

        var fieldTypeName = targetField.Type.Head;
        stateSource = $"field '{targetField.Name}' is declared '{fieldTypeName}'";
        diagnostics.AddRange(
            CapturedEmittedTypeNames(
                declKind, declName, typeParams, fieldTypeName, stateSource, transitions, declLocation, analysis));

        var entry = symbols.ResolveType(fieldTypeName);
        if (entry?.Syntax is not UnionDeclarationSyntax fieldUnion)
        {
            if (entry is not null)
            {
                var viaAlias = ResolveThroughAliases(fieldTypeName, symbols);
                diagnostics.Add(new Diagnostic(
                    DiagnosticCodes.InvalidTransitionTargetField,
                    viaAlias is not null
                        ? $"Transitions in {declKind} '{declName}' target field '{transitions.TargetField}' " +
                          $"of type '{fieldTypeName}', which is an alias of union '{viaAlias.Name}'; " +
                          "transitions require the field to be declared with the union type directly"
                        : $"Transitions in {declKind} '{declName}' target field '{transitions.TargetField}' " +
                          $"of type '{fieldTypeName}', which is not a union; " +
                          "transitions require a union-typed field",
                    DiagnosticSeverity.Error,
                    transitions.Location));
            }
            return null;
        }
        return fieldUnion;
    }

    private static IEnumerable<Diagnostic> CapturedEmittedTypeNames(
        string declKind,
        string declName,
        ImmutableArray<string> typeParams,
        string stateUnion,
        string stateSource,
        BoundTransitions transitions,
        SourceLocation declLocation,
        ModuleAnalysis analysis)
    {
        var spelled = new Dictionary<string, string>(StringComparer.Ordinal)
        {
            [stateUnion] = stateSource,
        };
        foreach (var channel in TransitionRejections.BlockErrors(transitions, analysis).Take(1))
            spelled[channel.Name] = $"the block returns rejections through '{channel.Name}'";

        foreach (var typeParam in typeParams)
        {
            if (!spelled.TryGetValue(typeParam, out var whereForParam)) continue;
            var unrenamedSomewhere = transitions.Decorating
                ? transitions.Lent.Any(e => !e.Parameters.Any(p => string.Equals(p.Name, typeParam, StringComparison.Ordinal)))
                : transitions.Entries.Any(e => !e.Parameters.Any(p => string.Equals(p.Name, typeParam, StringComparison.Ordinal)));
            if (!unrenamedSomewhere) continue;
            yield return new Diagnostic(
                DiagnosticCodes.TransitionNameCapturesEmittedType,
                $"Type parameter '{typeParam}' of {declKind} '{declName}' has a name the generated " +
                $"entry method reads members off ({whereForParam}); a type parameter hides that name " +
                "and C# offers no way past it, so the generated code does not compile — rename the " +
                $"type parameter, after which a field declared '{typeParam}' no longer refers to the " +
                "parameter",
                DiagnosticSeverity.Error,
                declLocation);
        }
    }

    private static IEnumerable<Diagnostic> DuplicateSignatures(
        string module, string host, ImmutableArray<string> typeParams, BoundTransitions block)
    {
        IEnumerable<(string Name, bool Creation, ImmutableArray<BoundParameter> Parameters, SourceLocation Site)> entries =
            block.Decorating
                ? block.Lent.Select(e => (e.Name, false, e.BoundParameters, e.Location))
                : block.Entries.Select(e => (e.Name, e.IsCreation, e.Parameters, e.Location));
        BoundType? receiver = null;
        foreach (var group in entries.GroupBy(e => e.Name, StringComparer.Ordinal))
        {
            if (group.Count() < 2)
                continue;
            receiver ??= BoundType.Made(host, new BoundTypeIdentity.Declared(module, host),
                [.. typeParams.Select(t => BoundType.Made(t, new BoundTypeIdentity.TypeParameter(module, host, t), [], block.Location))],
                block.Location);
            var seen = new List<BoundType[]>();
            foreach (var entry in group)
            {
                if (entry.Parameters.Any(p => p.Type.Type is null))
                    continue;
                // All entries in the block have the same capability suffix.
                var inputs = TransitionSurface.EntryArguments(entry.Creation, entry.Parameters.Length, 0)
                    .Select(arg => arg.Kind == TransitionSurface.EntryArgumentKind.State ? receiver : entry.Parameters[arg.Index].Type.Type!)
                    .ToArray();
                if (seen.Any(previous => previous.SequenceEqual(inputs, CoverageTypeComparer.Instance)))
                {
                    // A lent entry without a local clause can point into the union's source file.
                    var site = block.Decorating
                        ? block.Entries.FirstOrDefault(e => e.Name == entry.Name)?.Location ?? block.Location
                        : entry.Site;
                    yield return new Diagnostic(DiagnosticCodes.DuplicateDeclaration,
                        $"Transition '{entry.Name}' on '{host}' already takes ({string.Join(", ", inputs.Select(t => t.Name.Format()))}). "
                            + "Change the name or parameter types.", DiagnosticSeverity.Error, site);
                }
                else
                    seen.Add(inputs);
            }
        }
    }

    private static IEnumerable<Diagnostic> GeneratedMemberNames(
        string declKind, string declName, ImmutableArray<string> typeParams, BoundTransitions transitions)
    {
        var generated = Lowering.TransitionSurface.EmittedBlockMembers(declName, typeParams, transitions);
        if (transitions.Decorating)
        {
            foreach (var lent in transitions.Lent)
            {
                if (!generated.TryGetValue(lent.Name, out var member)) continue;
                yield return new Diagnostic(
                    DiagnosticCodes.TransitionNameCapturesEmittedType,
                    $"Transition '{declName}.{lent.Name}' in {declKind} '{declName}' takes the name of {member}, " +
                        "which the block generates beside its entries; rename the transition",
                    DiagnosticSeverity.Error,
                    lent.Location);
            }
            yield break;
        }
        foreach (var entry in transitions.Entries)
        {
            if (!generated.TryGetValue(entry.Name, out var member)) continue;
            yield return new Diagnostic(
                DiagnosticCodes.TransitionNameCapturesEmittedType,
                $"Transition '{declName}.{entry.Name}' in {declKind} '{declName}' takes the name of {member}, " +
                    "which the block generates beside its entries; rename the transition",
                DiagnosticSeverity.Error,
                entry.Location);
        }
    }

    private static IEnumerable<Diagnostic> CommandUnionFieldNames(
        string declKind, string declName, ImmutableArray<string> typeParams,
        ImmutableArray<BoundField> fields, BoundTransitions transitions)
    {
        if (!transitions.GeneratesCommands(typeParams))
            yield break;
        foreach (var field in fields)
        {
            if (!string.Equals(field.Name, TransitionOwnership.CommandUnion, StringComparison.Ordinal))
                continue;
            yield return new Diagnostic(
                DiagnosticCodes.ReservedVariantsHolderName,
                $"{declKind} '{declName}' declares a field named '{field.Name}'; its transitions block generates " +
                    $"the nested `{TransitionOwnership.CommandUnion}` union (`{declName}.{TransitionOwnership.CommandUnion}`) — rename the field",
                DiagnosticSeverity.Error,
                field.Location);
        }
    }

    public static IReadOnlyList<Diagnostic> CheckExhaustiveness(
        ShapeDeclarationSyntax shape, SymbolTable symbols, Func<SyntaxNode, string?>? entered = null) =>
        CheckExhaustiveness(shape, symbols, entered, calls: null);

    public static IReadOnlyList<Diagnostic> CheckExhaustiveness(
        EntityDeclarationSyntax entity, SymbolTable symbols, Func<SyntaxNode, string?>? entered = null) =>
        CheckExhaustiveness(entity, symbols, entered, calls: null);

    public static IReadOnlyList<Diagnostic> CheckExhaustiveness(
        UnionDeclarationSyntax union, SymbolTable symbols, Func<SyntaxNode, string?>? entered = null) =>
        CheckExhaustiveness(union, symbols, entered, calls: null);

    internal static IReadOnlyList<Diagnostic> CheckExhaustiveness(
        ShapeDeclarationSyntax shape, SymbolTable symbols, Func<SyntaxNode, string?>? entered, Func<SyntaxNode, bool>? calls,
        ModuleAnalysis? analysis = null)
    {
        var effective = analysis ?? symbols.BuildModuleAnalysis();
        var hir = HirBinder.BindOver(effective.Module, effective);
        var bound = hir.DeclarationsOf<BoundShapeDecl>().FirstOrDefault(s => ReferenceEquals(s.Syntax, shape.Node))
            ?? (BoundShapeDecl)HirBinder.BindDeclarationsOver(effective.Module, effective, [shape])[0];
        return CheckExhaustiveness(
            bound, hir, symbols,
            entered is null ? null : expr => entered(expr.Syntax),
            calls is null ? null : expr => calls(expr.Syntax));
    }

    internal static IReadOnlyList<Diagnostic> CheckExhaustiveness(
        EntityDeclarationSyntax entity, SymbolTable symbols, Func<SyntaxNode, string?>? entered, Func<SyntaxNode, bool>? calls,
        ModuleAnalysis? analysis = null)
    {
        var effective = analysis ?? symbols.BuildModuleAnalysis();
        var hir = HirBinder.BindOver(effective.Module, effective);
        var bound = hir.DeclarationsOf<BoundEntityDecl>().FirstOrDefault(e => ReferenceEquals(e.Syntax, entity.Node))
            ?? (BoundEntityDecl)HirBinder.BindDeclarationsOver(effective.Module, effective, [entity])[0];
        return CheckExhaustiveness(
            bound, hir, symbols,
            entered is null ? null : expr => entered(expr.Syntax),
            calls is null ? null : expr => calls(expr.Syntax));
    }

    internal static IReadOnlyList<Diagnostic> CheckExhaustiveness(
        UnionDeclarationSyntax union, SymbolTable symbols, Func<SyntaxNode, string?>? entered, Func<SyntaxNode, bool>? calls,
        ModuleAnalysis? analysis = null)
    {
        var effective = analysis ?? symbols.BuildModuleAnalysis();
        var hir = HirBinder.BindOver(effective.Module, effective);
        var bound = hir.DeclarationsOf<BoundUnionDecl>().FirstOrDefault(u => ReferenceEquals(u.Syntax, union.Node))
            ?? (BoundUnionDecl)HirBinder.BindDeclarationsOver(effective.Module, effective, [union])[0];
        return CheckExhaustiveness(
            bound, hir, symbols,
            entered is null ? null : expr => entered(expr.Syntax),
            calls is null ? null : expr => calls(expr.Syntax));
    }

    private static IEnumerable<string> ErrorNames(IReadOnlyList<VariantDomain> errors) =>
        errors.Select(error => errors.Count(other => other.Name == error.Name) > 1 && error.DeclaringModule is { } module
            ? $"{module}.{error.Name}"
            : error.Name);

    internal static IEnumerable<Diagnostic> CheckWrittenParameters(ParsedModule module) =>
        VariantDomains.TryModuleSyntax(module) is { } syntax
            ? CheckWrittenParameters(syntax)
            : [];

    internal static IEnumerable<Diagnostic> CheckWrittenParameters(ModuleSyntax module)
    {
        foreach (var decl in module.Declarations)
        {
            var block = decl switch
            {
                RecordDeclarationSyntax record => record.Transitions,
                UnionDeclarationSyntax union => union.Transitions,
                _ => null,
            };
            if (block is null)
                continue;
            var capabilities = block.Capabilities;
            foreach (var entry in block.Entries)
            {
                var entryName = entry.Name ?? "";
                var takesState = TransitionSurface.EntryArguments(entry.IsCreation, entry.Params.Count, capabilities.Count)
                    .Any(argument => argument.Kind == TransitionSurface.EntryArgumentKind.State);
                var seen = new HashSet<string>(StringComparer.Ordinal);
                foreach (var parameter in entry.Params)
                {
                    var paramName = parameter.Name ?? "";
                    var name = CSharpSpelling.EscapeCSharpIdentifier(paramName);
                    var code = DiagnosticCodes.DuplicateDeclaration;
                    string taken;
                    if (takesState && name == TransitionSurface.StateParameterName)
                    {
                        code = DiagnosticCodes.ReservedTransitionReceiverParameter;
                        taken = $"its state as '{paramName}'";
                    }
                    else if (!seen.Add(name))
                        taken = $"a parameter named '{paramName}'";
                    else if (capabilities.FirstOrDefault(cap => CSharpSpelling.CapabilityReference(cap) == name) is { } capability)
                        taken = $"the capability '{capability}' as '{name}'";
                    else
                        continue;

                    yield return new Diagnostic(code, $"Transition '{entryName}' already takes {taken}. Rename this parameter.",
                        DiagnosticSeverity.Error, parameter.Location);
                }
            }
        }
    }

    internal static UnionDeclarationSyntax? ResolveThroughAliases(
        string typeName, SymbolTable symbols, IReadOnlyDictionary<string, SymbolTable>? tables = null)
    {
        var step = ScopedStep<UnionDeclarationSyntax>(symbols, (entry, _) => entry.Syntax as UnionDeclarationSyntax, AliasContext.Empty);
        return VariantDomains.ResolveThroughAliases<UnionDeclarationSyntax>(
            typeName,
            consumingModule: symbols.ModuleName,
            stepAtHome: name => step(name, null),
            stepInDeclaringModule: (name, scopeModule) =>
                tables is not null && tables.TryGetValue(scopeModule, out var declaring)
                    ? ScopedStep<UnionDeclarationSyntax>(declaring, (entry, _) => entry.Syntax as UnionDeclarationSyntax, AliasContext.Empty)(name, null)
                    : step(name, scopeModule),
            out _);
    }

    private static IEnumerable<(TransitionSyntax Entry, ParameterSyntax Param, string Where)> CapturingParameters(
        Dictionary<string, string> spelled,
        IReadOnlyList<string> typeParams,
        TransitionsBlockSyntax transitions)
    {
        foreach (var entry in transitions.Entries)
            foreach (var p in entry.Params)
            {
                if (p.Name is { } paramName && spelled.TryGetValue(paramName, out var where) && !IsColorColor(p, typeParams))
                    yield return (entry, p, where);
            }
    }

    internal static IReadOnlyCollection<ParameterSyntax> CapturingParameters(ParsedModule module, ModuleAnalysis analysis)
    {
        var captured = new List<ParameterSyntax>();
        if (VariantDomains.TryModuleSyntax(module) is not { } syntax)
            return captured;
        foreach (var decl in syntax.Declarations)
        {
            var (typeParams, fields, transitions) = decl switch
            {
                RecordDeclarationSyntax record => (record.TypeParams, record.Fields, record.Transitions),
                UnionDeclarationSyntax union => (union.TypeParams, (IReadOnlyList<FieldDeclarationSyntax>)[], union.Transitions),
                _ => ((IReadOnlyList<string>)[], (IReadOnlyList<FieldDeclarationSyntax>)[], (TransitionsBlockSyntax?)null),
            };
            if (transitions is null)
                continue;
            string? stateUnion;
            if (decl is UnionDeclarationSyntax host)
                stateUnion = host.Name;
            else if (fields.FirstOrDefault(f => f.Name == transitions.TargetField)?.Type?.Name is { } targetType)
                stateUnion = targetType;
            else
                continue;
            if (stateUnion is null)
                continue;
            var spelled = new Dictionary<string, string>(StringComparer.Ordinal) { [stateUnion] = "" };
            foreach (var channel in TransitionRejections.BlockErrors(transitions, analysis).Take(1))
                spelled[channel.Name] = "";
            captured.AddRange(CapturingParameters(spelled, typeParams, transitions).Select(c => c.Param));
        }
        return captured;
    }

    private static bool IsColorColor(ParameterSyntax p, IReadOnlyList<string> typeParams) =>
        p.Name is { } paramName
        && p.Type is { Name: { } typeName, TypeArgs.Count: 0 }
        && string.Equals(typeName, paramName, StringComparison.Ordinal)
        && !typeParams.Contains(paramName, StringComparer.Ordinal);

    public static Diagnostic RetiredProjection(ProjectionDeclarationSyntax projection, ParsedModule module) =>
        VariantDomains.TryModuleSyntax(module) is { } syntax
            ? RetiredProjection(projection, syntax)
            : RetiredProjectionDiagnostic(
                projection.Name ?? "", SyntaxSpelling.Spell(projection.EventUnion), projection.Location,
                hasShape: false, hasTransitions: false);

    internal static Diagnostic RetiredProjection(
        ProjectionDeclarationSyntax projection, ModuleSyntax module)
    {
        var name = projection.Name ?? "";
        var shape = module.Declarations.OfType<ShapeDeclarationSyntax>()
            .FirstOrDefault(s => string.Equals(s.Name, name, StringComparison.Ordinal));
        return RetiredProjectionDiagnostic(
            name, SyntaxSpelling.Spell(projection.EventUnion), projection.Location,
            hasShape: shape is not null, hasTransitions: shape?.Transitions is not null);
    }

    private static Diagnostic RetiredProjectionDiagnostic(
        string projectionName, string eventUnionSpelling, SourceLocation location, bool hasShape, bool hasTransitions) =>
        new(
            DiagnosticCodes.RetiredTransitionSpelling,
            $"`{Syntax.RetiredTransitionSpellings.Projection}` is retired: a read model is a shape's `transitions` block " +
                $"that takes the facts of `{eventUnionSpelling}`",
            DiagnosticSeverity.Error,
            location)
        {
            Help = !hasShape
                ? $"declare `shape {projectionName}` with a `transitions` block that handles the union"
                : !hasTransitions
                    ? $"add a `transitions` block to `shape {projectionName}` that handles the union"
                    : $"`shape {projectionName}` already has a `transitions` block: move its facts into that block's `{eventUnionSpelling}` group by hand",
        };

    internal static IReadOnlyList<Diagnostic> CheckTableExhaustiveness(BoundModule hir)
    {
        var diagnostics = new List<Diagnostic>();
        var analysis = hir.Analysis;
        foreach (var func in hir.DeclarationsOf<BoundFunctionDecl>())
        {
            if (func.Body is not null)
                CheckTablesIn(func.Body, diagnostics, analysis);
            CheckTableChecks(func.Checks, diagnostics, analysis);
            foreach (var root in VerifyRowRoots(func.Verify))
                foreach (var table in FindTables(root))
                    CheckUnreachableRows(table, diagnostics, analysis);
        }
        foreach (var shape in hir.DeclarationsOf<BoundShapeDecl>())
            CheckTableChecks(shape.Checks, diagnostics, analysis);
        foreach (var entity in hir.DeclarationsOf<BoundEntityDecl>())
            CheckTableChecks(entity.Checks, diagnostics, analysis);
        return diagnostics;
    }

    private static void CheckTableChecks(
        ImmutableArray<BoundCheck> checks, List<Diagnostic> diagnostics, ModuleAnalysis analysis)
    {
        foreach (var check in checks)
        {
            CheckTablesIn(check.Condition, diagnostics, analysis);
            CheckTablesIn(check.Rejects, diagnostics, analysis);
        }
    }

    private static void CheckTablesIn(BoundNode root, List<Diagnostic> diagnostics, ModuleAnalysis analysis)
    {
        foreach (var table in FindTables(root))
            CheckTable(table, diagnostics, analysis);
    }

    private static void CheckTable(BoundTable table, List<Diagnostic> diagnostics, ModuleAnalysis analysis)
    {
        var inputCount = table.Inputs.Length;
        var closingRow = CheckUnreachableRows(table, diagnostics, analysis);

        if (DetectBooleanDomain(table))
        {
            CheckBooleanExhaustiveness(table, inputCount, diagnostics);
        }
        else if (closingRow < 0)
        {
            // For non-boolean domains the rows do not close, warn
            var hasComparisonPattern = table.Rows.Any(r => r.Patterns.Any(IsWildcardComparisonPattern));
            if (hasComparisonPattern)
            {
                diagnostics.Add(new Diagnostic(
                    DiagnosticCodes.NonExhaustiveTable,
                    "Decision table with comparison patterns should include a wildcard (_) catch-all row",
                    DiagnosticSeverity.Warning,
                    table.Location));
            }
        }
    }

    private static bool IsWildcardComparisonPattern(BoundPattern pattern) => pattern switch
    {
        BoundComparisonPattern { Subject.WrittenName: "_" } => true,
        BoundValuePattern { Value: var value } when HirBinder.Unwrap(value) is BoundBinary { Left.WrittenName: "_" } => true,
        _ => false,
    };

    private static int CheckUnreachableRows(BoundTable table, List<Diagnostic> diagnostics, ModuleAnalysis analysis)
    {
        if (table.View is not TableExpressionSyntax syntax)
            return -1;
        var closingRow = MatchArmSubsumption.ClosingRowIndex(syntax, analysis);
        if (closingRow < 0 || closingRow >= table.Rows.Length - 1)
            return closingRow;

        var reason = MatchArmSubsumption.RowMatchesEveryValue(syntax, closingRow, analysis)
            ? $"row {closingRow + 1} matches all cases"
            : $"rows 1-{closingRow + 1} cover every case";
        for (var i = closingRow + 1; i < table.Rows.Length; i++)
        {
            diagnostics.Add(new Diagnostic(
                DiagnosticCodes.UnreachableTableRow,
                $"Table row {i + 1} is unreachable because {reason}",
                DiagnosticSeverity.Warning,
                table.Rows[i].Location));
        }
        return closingRow;
    }

    private static bool DetectBooleanDomain(BoundTable table)
    {
        if (table.Rows.IsEmpty) return false;

        var hasAnyBooleanPattern = false;
        foreach (var row in table.Rows)
        {
            foreach (var pattern in row.Patterns)
            {
                if (CoversEveryValue(pattern))
                    continue;

                if (pattern is BoundLiteralPattern { Value: var value }
                    && HirBinder.Unwrap(value) is BoundLiteral { Kind: Syntax.LiteralKind.Boolean })
                {
                    hasAnyBooleanPattern = true;
                }
                else
                {
                    return false;
                }
            }
        }
        return hasAnyBooleanPattern;
    }

    private static void CheckBooleanExhaustiveness(BoundTable table, int inputCount, List<Diagnostic> diagnostics)
    {
        if (inputCount > 20) return;

        var totalCombinations = 1 << inputCount;
        var covered = new HashSet<string>();

        foreach (var row in table.Rows)
        {
            if (row.Patterns.All(CoversEveryValue))
                return;

            var combo = string.Join(",", row.Patterns.Select(p =>
            {
                if (CoversEveryValue(p)) return "*";
                if (p is BoundLiteralPattern { Value: var value }
                    && HirBinder.Unwrap(value) is BoundLiteral { Kind: Syntax.LiteralKind.Boolean } lit)
                    return lit.Value;
                return "?";
            }));

            ExpandBooleanCombination(combo.Split(','), 0, new List<string>(), covered);
        }

        if (covered.Count < totalCombinations)
        {
            diagnostics.Add(new Diagnostic(
                DiagnosticCodes.NonExhaustiveTable,
                $"Decision table is not exhaustive; {totalCombinations - covered.Count} boolean combination(s) are not covered",
                DiagnosticSeverity.Warning,
                table.Location));
        }
    }

    private static IEnumerable<BoundTable> FindTables(BoundNode node) =>
        HirWalk.EvaluatedDescendantsAndSelf(node).OfType<BoundTable>();

    private static bool CoversEveryValue(BoundPattern pattern) => pattern.IsWildcard;

    internal static IEnumerable<BoundNode> VerifyRowRoots(
        ImmutableArray<BoundVerify> verifyBlocks, bool wholeRecord = false)
    {
        foreach (var block in verifyBlocks)
            foreach (var root in RowRoots(block.Rows, wholeRecord))
                yield return root;
    }

    internal static IEnumerable<BoundNode> RowRoots(
        ImmutableArray<BoundVerifyRow> rows, bool wholeRecord = false)
    {
        foreach (var row in rows)
        {
            for (var i = 0; i < row.Inputs.Length; i++)
            {
                if (wholeRecord && row.HasFromState && i == 1)
                    continue;
                yield return row.Inputs[i].Value;
            }
            foreach (var participant in row.Participants)
                yield return participant;
            var expected = row.Expectation;
            if (expected.Equality is not null)
                yield return expected.Equality;
            if (expected.Rejects is not null)
                yield return expected.Rejects;
            if (expected.Emits is { IsDefaultOrEmpty: false } emits)
                foreach (var emitted in emits)
                    yield return emitted;
            if (expected.PatternItems is { IsDefaultOrEmpty: false } items)
            {
                foreach (var item in items)
                {
                    if (item.Field is not null)
                        yield return item.Field;
                    if (item.Predicate is not null)
                        yield return item.Predicate;
                }
            }
        }
    }

    internal static IReadOnlyList<Diagnostic> CheckTableExhaustiveness(
        FunctionDeclarationSyntax func, ModuleAnalysis analysis)
    {
        var hir = HirBinder.BindOver(analysis.Module, analysis);
        var bound = hir.DeclarationsOf<BoundFunctionDecl>().FirstOrDefault(f => ReferenceEquals(f.Syntax, func.Node))
            ?? (BoundFunctionDecl)HirBinder.BindDeclarationsOver(analysis.Module, analysis, [func])[0];
        var diagnostics = new List<Diagnostic>();
        if (bound.Body is not null)
            CheckTablesIn(bound.Body, diagnostics, analysis);
        CheckTableChecks(bound.Checks, diagnostics, analysis);
        foreach (var root in VerifyRowRoots(bound.Verify))
            foreach (var table in FindTables(root))
                CheckUnreachableRows(table, diagnostics, analysis);
        return diagnostics;
    }

    private static void ExpandBooleanCombination(string[] parts, int index, List<string> current, HashSet<string> result)
    {
        if (index == parts.Length)
        {
            result.Add(string.Join(",", current));
            return;
        }

        if (parts[index] == "*")
        {
            current.Add("true");
            ExpandBooleanCombination(parts, index + 1, current, result);
            current[current.Count - 1] = "false";
            ExpandBooleanCombination(parts, index + 1, current, result);
            current.RemoveAt(current.Count - 1);
        }
        else
        {
            current.Add(parts[index]);
            ExpandBooleanCombination(parts, index + 1, current, result);
            current.RemoveAt(current.Count - 1);
        }
    }

    internal static IReadOnlyList<Diagnostic> CheckGovernedFieldWrites(BoundModule hir) =>
        CheckGovernedFieldWritesInRoots(hir, CodeHirRoots(hir));

    private static List<Diagnostic> CheckGovernedFieldWritesInRoots(
        BoundModule hir, IEnumerable<BoundNode> roots)
    {
        var diagnostics = new List<Diagnostic>();
        var analysis = hir.Analysis;
        foreach (var root in roots)
        {
            foreach (var update in HirWalk.EvaluatedDescendantsAndSelf(root).OfType<BoundWith>())
            {
                var baseType = BaseTypeOf(update.Base, hir);
                if (baseType is null) continue;
                foreach (var assignment in update.Updates)
                    CheckGovernedAssignment(baseType, assignment, analysis, diagnostics);
            }
        }
        return diagnostics;
    }

    internal static IEnumerable<BoundNode> CodeHirRoots(BoundModule hir) =>
        hir.TargetDeclarations.SelectMany(decl => DeclCodeRoots(decl, hir));

    private static IEnumerable<BoundNode> DeclCodeRoots(BoundDecl decl, BoundModule hir)
    {
        switch (decl)
        {
            case BoundFunctionDecl fn:
                if (fn.Body is not null)
                    yield return fn.Body;
                foreach (var check in fn.Checks)
                {
                    yield return check.Condition;
                    yield return check.Rejects;
                }
                break;
            case BoundRecordDecl record:
                foreach (var field in record.Fields)
                    if (field.Default is not null)
                        yield return field.Default;
                foreach (var check in record.Checks)
                {
                    yield return check.Condition;
                    yield return check.Rejects;
                }
                if (record.Transitions is { } recordTransitions
                    && !IsRefusedDecoration(record, recordTransitions, hir))
                {
                    foreach (var root in TransitionCodeRoots(recordTransitions))
                        yield return root;
                }
                break;
            case BoundUnionDecl { Transitions: { } unionTransitions }:
                foreach (var root in TransitionCodeRoots(unionTransitions))
                    yield return root;
                break;
            case BoundTypeAliasDecl alias:
                foreach (var check in alias.Checks)
                {
                    yield return check.Condition;
                    yield return check.Rejects;
                }
                break;
            case BoundProjectionDecl projection:
                yield return projection.Init;
                foreach (var handler in projection.Handlers)
                    yield return handler.Body;
                break;
            case BoundConstDecl constant:
                yield return constant.Value;
                break;
        }
    }


    internal static IEnumerable<BoundNode> AllHirRoots(BoundModule hir)
    {
        foreach (var (root, _) in HirRoots(hir, includeForall: true))
            yield return root;
    }

    private static IEnumerable<(BoundNode Root, bool IsCodeRoot)> HirRoots(
        BoundModule hir, bool includeForall)
    {
        foreach (var root in CodeHirRoots(hir))
            yield return (root, true);

        foreach (var decl in hir.TargetDeclarations)
        {
            switch (decl)
            {
                case BoundTypeAliasDecl alias:
                    foreach (var root in VerifyRowRoots(alias.Verify))
                        yield return (root, false);
                    break;
                case BoundFunctionDecl fn:
                    foreach (var root in VerifyRowRoots(fn.Verify))
                        yield return (root, false);
                    if (includeForall)
                        foreach (var root in ForallRoots(fn.Forall))
                            yield return (root, false);
                    foreach (var param in fn.Parameters)
                        foreach (var tag in param.Tags)
                            foreach (var arg in tag.Arguments)
                                yield return (arg.Value, false);
                    break;
                case BoundRecordDecl record:
                    if (record.Transitions is { } recordTransitions
                        && !IsRefusedDecoration(record, recordTransitions, hir))
                    {
                        foreach (var root in VerifyRowRoots(recordTransitions.Verify, recordTransitions.WholeRecord))
                            yield return (root, false);
                        if (includeForall)
                            foreach (var root in ForallRoots(recordTransitions.Forall))
                                yield return (root, false);
                        foreach (var entry in recordTransitions.Entries)
                            foreach (var param in entry.Parameters)
                                foreach (var tag in param.Tags)
                                    foreach (var arg in tag.Arguments)
                                        yield return (arg.Value, false);
                    }
                    foreach (var example in record.Examples)
                        foreach (var field in example.Fields)
                            yield return (field.Value, false);
                    foreach (var field in record.Fields)
                        foreach (var tag in field.Tags)
                            foreach (var arg in tag.Arguments)
                                yield return (arg.Value, false);
                    break;
                case BoundUnionDecl { Transitions: { } unionTransitions }:
                    foreach (var root in VerifyRowRoots(unionTransitions.Verify, unionTransitions.WholeRecord))
                        yield return (root, false);
                    if (includeForall)
                        foreach (var root in ForallRoots(unionTransitions.Forall))
                            yield return (root, false);
                    foreach (var entry in unionTransitions.Entries)
                        foreach (var param in entry.Parameters)
                            foreach (var tag in param.Tags)
                                foreach (var arg in tag.Arguments)
                                    yield return (arg.Value, false);
                    break;
            }
        }
    }

    private static IEnumerable<BoundNode> ForallRoots(
        ImmutableArray<BoundForall> forallBlocks)
    {
        foreach (var block in forallBlocks)
        {
            if (block.Where is not null)
                yield return block.Where;
            foreach (var root in RowRoots(block.Rows))
                yield return root;
        }
    }

    private static IEnumerable<BoundNode> TransitionCodeRoots(BoundTransitions transitions)
    {
        if (transitions.InitRecord is { } record)
            foreach (var assignment in record)
                yield return assignment.Value;

        foreach (var entry in transitions.Entries.Concat(transitions.Handles.SelectMany(group => group.Facts)))
        {
            foreach (var arrow in entry.Arrows)
            {
                if (arrow.Guard is not null)
                    yield return arrow.Guard;
                foreach (var check in arrow.Checks)
                {
                    yield return check.Condition;
                    yield return check.Rejects;
                }
                if (!arrow.Inherited && arrow.Target is not null)
                    yield return arrow.Target;
                foreach (var value in arrow.WrittenValues) yield return value;
            }
            if (entry.Clauses is { } clauses)
            {
                foreach (var check in clauses.Checks)
                {
                    yield return check.Condition;
                    yield return check.Rejects;
                }
                foreach (var value in clauses.WrittenValues) yield return value;
            }
            if (entry.OtherwiseRejects is not null)
                yield return entry.OtherwiseRejects;
        }
    }

    private static BoundType? BaseTypeOf(BoundExpr expr, BoundModule hir)
    {
        var unwrapped = HirBinder.Unwrap(expr);
        if (unwrapped.Type is { } known)
            return known;
        if (expr.Type is { } slotted)
            return slotted;
        if (hir.ScopeAt(expr) is { } scope)
            return HirReader.After.Read(
                expr.Syntax, ScopeNames(scope), scope.Types, scope.BoundTypes, hir.Analysis, scope.Binders);
        return null;
    }

    internal static Dictionary<string, string> ScopeNames(BoundScope scope)
    {
        var names = new Dictionary<string, string>(scope.Types.Count + scope.BoundTypes.Count, StringComparer.Ordinal);
        foreach (var pair in scope.Types)
            names[pair.Key] = pair.Value.Head;
        foreach (var pair in scope.BoundTypes)
            if (!names.ContainsKey(pair.Key))
                names[pair.Key] = pair.Value.Name.Head;
        return names;
    }

    private static void CheckGovernedAssignment(
        BoundType baseType,
        BoundExpr assignment,
        ModuleAnalysis analysis,
        List<Diagnostic> diagnostics)
    {
        if (AssignmentPath(assignment) is not { } path) return;
        CheckGovernedSegments(baseType, path.Segments, path.Location, analysis, diagnostics);
    }

    private static (List<(string Field, bool Indexed)> Segments, SourceLocation Location)?
        AssignmentPath(BoundExpr assignment) => HirBinder.Unwrap(assignment) switch
        {
            BoundFieldInit field =>
                (field.Path.Select(segment => (segment, false)).ToList(), field.Location),
            BoundIndexedFieldUpdate indexed =>
                (indexed.Segments.Select(segment =>
                    (segment.Field, segment.Index is not null)).ToList(), indexed.Location),
            _ => null,
        };

    public static IReadOnlyList<Diagnostic> CheckGovernedFieldWrites(
        ParsedModule module, SymbolTable symbols, IReadOnlyList<ParsedModule>? allModules = null) =>
        CheckGovernedFieldWrites(
            module,
            symbols,
            allModules is null
                ? symbols.BuildModuleAnalysis()
                : ModuleAnalysis.Build(module, allModules));

    internal static IReadOnlyList<Diagnostic> CheckGovernedFieldWrites(
        ParsedModule module, SymbolTable symbols, ModuleAnalysis analysis) =>
        CheckGovernedFieldWrites(HirBinder.BindOver(module, analysis));

    public static IReadOnlyList<Diagnostic> CheckGovernedFieldWrites(
        FunctionDeclarationSyntax function, SymbolTable symbols) =>
        CheckGovernedFieldWrites(function, symbols, symbols.BuildModuleAnalysis());

    internal static IReadOnlyList<Diagnostic> CheckGovernedFieldWrites(
        FunctionDeclarationSyntax function, SymbolTable symbols, ModuleAnalysis analysis) =>
        CheckGovernedFieldWritesForDecl(function, analysis);

    public static IReadOnlyList<Diagnostic> CheckGovernedFieldWrites(
        TypeAliasDeclarationSyntax alias, SymbolTable symbols) =>
        CheckGovernedFieldWrites(alias, symbols, symbols.BuildModuleAnalysis());

    internal static IReadOnlyList<Diagnostic> CheckGovernedFieldWrites(
        TypeAliasDeclarationSyntax alias, SymbolTable symbols, ModuleAnalysis analysis) =>
        CheckGovernedFieldWritesForDecl(alias, analysis);

    public static IReadOnlyList<Diagnostic> CheckGovernedFieldWrites(
        ShapeDeclarationSyntax shape, SymbolTable symbols) =>
        CheckGovernedFieldWrites(shape, symbols, symbols.BuildModuleAnalysis());

    internal static IReadOnlyList<Diagnostic> CheckGovernedFieldWrites(
        ShapeDeclarationSyntax shape, SymbolTable symbols, ModuleAnalysis analysis) =>
        CheckGovernedFieldWritesForDecl(shape, analysis);

    public static IReadOnlyList<Diagnostic> CheckGovernedFieldWrites(
        EntityDeclarationSyntax entity, SymbolTable symbols) =>
        CheckGovernedFieldWrites(entity, symbols, symbols.BuildModuleAnalysis());

    internal static IReadOnlyList<Diagnostic> CheckGovernedFieldWrites(
        EntityDeclarationSyntax entity, SymbolTable symbols, ModuleAnalysis analysis) =>
        CheckGovernedFieldWritesForDecl(entity, analysis);

    private static List<Diagnostic> CheckGovernedFieldWritesForDecl(
        DeclarationSyntax decl, ModuleAnalysis analysis)
    {
        var hir = HirBinder.BindOver(analysis.Module, analysis);
        var bound = hir.Declarations.FirstOrDefault(d => ReferenceEquals(d.Syntax, decl.Node))
            ?? HirBinder.BindDeclarationsOver(analysis.Module, analysis, [decl])[0];
        return CheckGovernedFieldWritesInRoots(hir, DeclCodeRoots(bound, hir));
    }

    private static void CheckGovernedSegments(
        BoundType baseType,
        List<(string Field, bool Indexed)> segments,
        SourceLocation location,
        ModuleAnalysis analysis,
        List<Diagnostic> diagnostics)
    {
        var containerType = baseType;
        for (var i = 0; i < segments.Count; i++)
        {
            var (field, indexed) = segments[i];
            var governed = GovernedBy(containerType, field, analysis);
            if (governed is not null)
            {
                AddGovernedDiagnostic(governed.Value, field, location, diagnostics);
                return;
            }
            if (i == segments.Count - 1) return;
            var next = analysis.MemberTypeOf(containerType, field);
            if (next is null) return;
            if (indexed)
            {
                next = analysis.ResolveBaseType(next)?.Base switch
                {
                    {
                        Identity: BoundTypeIdentity.BuiltIn { Name: "List" },
                        TypeArguments.Count: 1,
                    } list => list.TypeArguments[0],
                    _ => null,
                };
                if (next is null) return;
            }
            containerType = next;
        }
    }

    private static void AddGovernedDiagnostic(
        (string DeclKind, string DeclName, bool WholeRecord) governed,
        string field,
        SourceLocation location,
        List<Diagnostic> diagnostics)
    {
        var (declKind, declName, _) = governed;
        diagnostics.Add(new Diagnostic(
            DiagnosticCodes.TransitionGovernedFieldWrite,
            $"Field '{field}' of {declKind} '{declName}' is governed by its 'transitions' block " +
            "and cannot be assigned in a 'with' update; " +
            $"every change to '{declName}' must go through a declared transition",
            DiagnosticSeverity.Error,
            location));
    }

    private static (string DeclKind, string DeclName, bool WholeRecord)? GovernedBy(
        BoundType type, string fieldName, ModuleAnalysis analysis)
    {
        return analysis.ResolvedDeclarationOf(type)?.Declaration switch
        {
            ShapeDeclarationSyntax { Transitions: { } block } shape =>
                ("shape", shape.Name ?? "", block.WholeRecord),
            EntityDeclarationSyntax { Transitions: { } block } entity =>
                ("entity", entity.Name ?? "", block.WholeRecord),
            _ => null,
        };
    }

    /// <summary>Enforces declared creation rules (#1763) in production code: governed records with
    /// <c>init State</c> accept omitted or matching initial states and reject any other state or null; governed
    /// records without <c>init State</c> (including read-model seeds and no-<c>init</c> records) refuse direct
    /// construction; governed standalone unions permit only their <c>init State</c> outside their own transition
    /// arrow targets.</summary>
    internal static IReadOnlyList<Diagnostic> CheckGovernedCreations(BoundModule hir)
    {
        var diagnostics = new List<Diagnostic>();
        var analysis = hir.Analysis;

        // Arrow targets of a union's own transitions block (or a record decorating that union) legitimately construct
        // non-initial cases of that union.
        var allowedUnionTargets = new Dictionary<BoundNode, UnionDeclarationSyntax>(
            RejectionSites.ReferenceComparer<BoundNode>.Instance);
        foreach (var decl in hir.TargetDeclarations)
        {
            if (decl is BoundUnionDecl { Transitions: { } ut } unionDecl
                && unionDecl.Syntax is { } uNode
                && SyntaxView.Of(uNode) is UnionDeclarationSyntax uSyntax)
            {
                RegisterAllowedTargets(ut, uSyntax, allowedUnionTargets);
            }
            else if (decl is BoundRecordDecl { Transitions: { WholeRecord: false, TargetField: { } tf } rt } recordDecl
                && !IsRefusedDecoration(recordDecl, rt, hir))
            {
                var field = recordDecl.Fields.FirstOrDefault(f => string.Equals(f.Name, tf, StringComparison.Ordinal));
                if (field?.Type.Bind(analysis) is { } fieldBound
                    && analysis.ResolvedDeclarationOf(fieldBound)?.Declaration is UnionDeclarationSyntax { Transitions: not null } decorated)
                {
                    RegisterAllowedTargets(rt, decorated, allowedUnionTargets);
                }
            }
        }

        var skipCallee = new HashSet<BoundNode>(RejectionSites.ReferenceComparer<BoundNode>.Instance);
        foreach (var root in CodeHirRoots(hir))
        {
            foreach (var node in HirWalk.EvaluatedDescendantsAndSelf(root))
            {
                if (node is BoundConversion conv)
                {
                    if (ToCaseOf(conv.Conversion) is { } toCase)
                    {
                        CheckGovernedUnionConstruction(conv, toCase.Union, toCase.Case, analysis, allowedUnionTargets, diagnostics);
                        continue;
                    }
                    if (HasContentsConversion(conv.Conversion) && conv.Operand.Type is { } srcType && conv.Type is { } dstType)
                    {
                        CheckGovernedContentsConversion(conv, srcType, dstType, analysis, allowedUnionTargets, diagnostics);
                        continue;
                    }
                }

                if (node is BoundCall call)
                {
                    var callee = HirBinder.Unwrap(call.Callee);
                    if ((BoundModule.SymbolOf(callee) ?? call.Target) is BoundVariantSymbol variant)
                    {
                        skipCallee.Add(callee);
                        CheckGovernedUnionConstruction(call, variant.Owner, variant.Name, analysis, allowedUnionTargets, diagnostics);
                    }
                    continue;
                }

                if (node is BoundRecord record)
                {
                    var caseInfo = CaseConstructionOf(record, hir, analysis);
                    if (caseInfo is { } ci)
                    {
                        CheckGovernedUnionConstruction(record, ci.Owner, ci.CaseName, analysis, allowedUnionTargets, diagnostics);
                    }
                    else
                    {
                        CheckGovernedRecordConstruction(record, hir, analysis, diagnostics);
                    }
                    continue;
                }

                if ((node is BoundReference or BoundMemberAccess or BoundPath)
                    && !skipCallee.Contains(node)
                    && BoundModule.SymbolOf(node) is BoundVariantSymbol unitVariant)
                {
                    CheckGovernedUnionConstruction(node, unitVariant.Owner, unitVariant.Name, analysis, allowedUnionTargets, diagnostics);
                }
            }
        }

        return diagnostics;
    }

    private static void RegisterAllowedTargets(
        BoundTransitions transitions,
        UnionDeclarationSyntax union,
        Dictionary<BoundNode, UnionDeclarationSyntax> allowed)
    {
        foreach (var entry in transitions.Entries.Concat(transitions.Handles.SelectMany(g => g.Facts)))
        {
            foreach (var arrow in entry.Arrows)
            {
                if (!arrow.Inherited && arrow.Target is not null)
                {
                    allowed[arrow.Target] = union;
                    allowed[HirBinder.Unwrap(arrow.Target)] = union;
                }
            }
        }
    }

    private static BoundConversionKind.ToCase? ToCaseOf(BoundConversionKind kind) => kind switch
    {
        BoundConversionKind.ToCase toCase => toCase,
        BoundConversionKind.Path path => ToCaseOf(path.Then) ?? ToCaseOf(path.First),
        _ => null,
    };

    private static bool HasContentsConversion(BoundConversionKind kind) => kind switch
    {
        BoundConversionKind.Contents => true,
        BoundConversionKind.Path path => HasContentsConversion(path.First) || HasContentsConversion(path.Then),
        _ => false,
    };

    private static void CheckGovernedContentsConversion(
        BoundNode site,
        BoundType source,
        BoundType target,
        ModuleAnalysis analysis,
        Dictionary<BoundNode, UnionDeclarationSyntax> allowedUnionTargets,
        List<Diagnostic> diagnostics,
        HashSet<string>? visited = null)
    {
        visited ??= new HashSet<string>(StringComparer.Ordinal);
        if (!visited.Add($"{source}->{target}"))
            return;
        var srcBase = analysis.ResolveBaseType(source)?.Base ?? source;
        var dstBase = analysis.ResolveBaseType(target)?.Base ?? target;
        if (dstBase.Identity is BoundTypeIdentity.Declared
            && analysis.VariantDomainOf(dstBase, analysis.VariantInjectionScope()) is { HasTypeCases: true }
            && Binding.ConversionLattice.ElementCase(source, target, analysis) is { } caseType)
        {
            var caseName = UnionCases.NameOf(caseType.Name);
            CheckGovernedUnionConstruction(site, dstBase, caseName, analysis, allowedUnionTargets, diagnostics);
            CheckGovernedContentsConversion(site, source, caseType, analysis, allowedUnionTargets, diagnostics, visited);
            return;
        }
        if (srcBase.TypeArguments.Count > 0 && srcBase.TypeArguments.Count == dstBase.TypeArguments.Count)
        {
            for (var i = 0; i < srcBase.TypeArguments.Count; i++)
                CheckGovernedContentsConversion(site, srcBase.TypeArguments[i], dstBase.TypeArguments[i], analysis, allowedUnionTargets, diagnostics, visited);
        }
    }

    private static (BoundType? Owner, string CaseName)? CaseConstructionOf(
        BoundRecord record, BoundModule hir, ModuleAnalysis analysis)
    {
        if (hir.WrittenCase(record.Written, record.Type) is { } written)
            return (written.Owner, written.Case);
        if (record.Written.Type?.Identity is BoundTypeIdentity.Case writtenCase)
            return (analysis.BindTypeNamedIn(writtenCase.UnionName, writtenCase.ModuleName) ?? record.Type, writtenCase.CaseName);
        if (record.Type?.Identity is BoundTypeIdentity.Case typedCase)
            return (analysis.BindTypeNamedIn(typedCase.UnionName, typedCase.ModuleName), typedCase.CaseName);
        return null;
    }

    private static void CheckGovernedRecordConstruction(
        BoundRecord record,
        BoundModule hir,
        ModuleAnalysis analysis,
        List<Diagnostic> diagnostics)
    {
        var type = record.Type ?? record.Written.Type;
        if (type is null)
            return;
        if (analysis.ResolvedDeclarationOf(type)?.Declaration is not RecordDeclarationSyntax { Transitions: { } transitions } decl)
            return;

        var declKind = decl is EntityDeclarationSyntax ? "entity" : "shape";
        var declName = decl.Name ?? "";

        if (!transitions.WholeRecord && transitions.InitRecord is null && transitions.InitState is { } initState && transitions.TargetField is { } targetField)
        {
            var assigned = record.Fields.FirstOrDefault(f =>
                f.Path.Length > 0 && string.Equals(f.Path[0], targetField, StringComparison.Ordinal));
            if (assigned is null)
                return;

            if (!IsStaticInitState(assigned.Value, initState, hir))
            {
                diagnostics.Add(new Diagnostic(
                    DiagnosticCodes.GovernedCreationStateNotInitial,
                    $"Construction of {declKind} '{declName}' must set governed field '{targetField}' to its declared initial state '{initState}' (or omit '{targetField}')",
                    DiagnosticSeverity.Error,
                    assigned.Location)
                {
                    Help = $"omit '{targetField}' to supply '{initState}' automatically, or assign '{initState}' explicitly",
                });
            }
            return;
        }

        var help = transitions.InitRecord is not null
            ? $"start from the declared seed via '{declName}Transitions.Initial' instead of constructing '{declName}' directly"
            : $"declare 'init <State>' in '{declName}'s transitions block to allow public creation";
        diagnostics.Add(new Diagnostic(
            DiagnosticCodes.GovernedCreationNotAllowed,
            $"Direct construction of {declKind} '{declName}' is not allowed because its 'transitions' block declares no 'init <State>' entry",
            DiagnosticSeverity.Error,
            record.Location)
        {
            Help = help,
        });
    }

    private static void CheckGovernedUnionConstruction(
        BoundNode node,
        BoundType? owner,
        string caseName,
        ModuleAnalysis analysis,
        Dictionary<BoundNode, UnionDeclarationSyntax> allowedUnionTargets,
        List<Diagnostic> diagnostics)
    {
        if (owner is null)
            return;
        if (analysis.ResolvedDeclarationOf(owner)?.Declaration is not UnionDeclarationSyntax { Transitions: { } transitions } union)
            return;
        if (allowedUnionTargets.TryGetValue(node, out var allowedUnion) && ReferenceEquals(allowedUnion.Node, union.Node))
            return;

        var unionName = union.Name ?? "";
        if (transitions.InitState is { } initState)
        {
            if (string.Equals(caseName, initState, StringComparison.Ordinal))
                return;

            diagnostics.Add(new Diagnostic(
                DiagnosticCodes.GovernedCreationStateNotInitial,
                $"Case '{caseName}' of governed union '{unionName}' is not its declared initial state '{initState}' and cannot be constructed directly in production code",
                DiagnosticSeverity.Error,
                node.Location)
            {
                Help = $"start from '{unionName}.{initState}' and move through a declared transition",
            });
            return;
        }

        var hasInitArrows = transitions.Entries.Any(e => e.Arrows.Any(a => a.FromInit));
        var help = hasInitArrows
            ? $"call a declared 'init => ...' creation transition on '{unionName}' instead"
            : $"declare 'init <State>' or an 'init => ...' transition on '{unionName}' to allow creation";
        diagnostics.Add(new Diagnostic(
            DiagnosticCodes.GovernedCreationNotAllowed,
            $"Direct construction of governed union '{unionName}' case '{caseName}' is not allowed without a declared 'init <State>'",
            DiagnosticSeverity.Error,
            node.Location)
        {
            Help = help,
        });
    }

    private static bool IsStaticInitState(BoundExpr value, string initState, BoundModule hir)
    {
        var unwrapped = HirBinder.Unwrap(value);
        if (unwrapped is BoundLiteral { Kind: LiteralKind.None })
            return false;
        if (BoundModule.SymbolOf(unwrapped) is BoundVariantSymbol variant)
            return string.Equals(variant.Name, initState, StringComparison.Ordinal);
        if (unwrapped is BoundCall call
            && (BoundModule.SymbolOf(HirBinder.Unwrap(call.Callee)) ?? call.Target) is BoundVariantSymbol calledVariant)
            return string.Equals(calledVariant.Name, initState, StringComparison.Ordinal);
        if (unwrapped is BoundRecord rec)
        {
            if (hir.WrittenCase(rec.Written, rec.Type) is { } written)
                return string.Equals(written.Case, initState, StringComparison.Ordinal);
            if (rec.Written.Type?.Identity is BoundTypeIdentity.Case wc)
                return string.Equals(wc.CaseName, initState, StringComparison.Ordinal);
            if (rec.Type?.Identity is BoundTypeIdentity.Case tc)
                return string.Equals(tc.CaseName, initState, StringComparison.Ordinal);
        }
        return false;
    }

    internal static IReadOnlyList<Diagnostic> CheckMatchExhaustiveness(
        BoundModule hir, SymbolTable symbols)
    {
        if (hir is null) throw new ArgumentNullException(nameof(hir));
        return CheckMatchExhaustivenessInRoots(
            hir, symbols, HirRoots(hir, includeForall: false));
    }

    private static List<Diagnostic> CheckMatchExhaustivenessInRoots(
        BoundModule hir, SymbolTable symbols, IEnumerable<(BoundNode Root, bool IsCodeRoot)> roots,
        bool standalone = false)
    {
        var diagnostics = new List<Diagnostic>();
        var analysis = hir.Analysis;
        var context = new AliasContext(analysis.ModuleLookup, hir.Name, analysis.VariantInjectionScope());
        Dictionary<SyntaxNode, Binding.CodeRoot>? proofRoots = null;
        var siteCache = new Dictionary<SyntaxNode, Dictionary<BoundNode, Binding.BoundSite>>(
            RejectionSites.ReferenceComparer<SyntaxNode>.Instance);

        foreach (var (root, isCodeRoot) in roots)
        {
            var matches = FindBoundMatches(root);
            if (matches.Count == 0)
                continue;

            var rootScope = hir.ScopeAt(root) is { } rs ? ScopeNames(rs) : EmptyScope;
            foreach (var (match, inLambdaBody) in matches)
                CheckMatch(
                    match, root, isCodeRoot, rootScope, symbols, diagnostics, context, hir,
                    inLambdaBody, ref proofRoots, siteCache, standalone);
        }
        return diagnostics;
    }

    internal static IReadOnlyList<Diagnostic> CheckTableCellTyping(
        BoundModule hir, SymbolTable symbols)
    {
        if (hir is null) throw new ArgumentNullException(nameof(hir));

        var diagnostics = new List<Diagnostic>();
        var analysis = hir.Analysis;
        var context = new AliasContext(analysis.ModuleLookup, hir.Name, analysis.VariantInjectionScope());

        foreach (var (root, _) in HirRoots(hir, includeForall: false))
            foreach (var table in FindTables(root))
                CheckTableCells(table, hir, symbols, analysis, diagnostics, context);
        return diagnostics;
    }

    private static void CheckTableCells(
        BoundTable table,
        BoundModule hir,
        SymbolTable symbols,
        ModuleAnalysis analysis,
        List<Diagnostic> diagnostics,
        AliasContext context)
    {
        var anyLiteral = false;
        foreach (var row in table.Rows)
            foreach (var pattern in row.Patterns)
                anyLiteral |= CarriesALiteral(pattern);
        if (!anyLiteral)
            return;

        // Once per column, not once per cell.
        var columns = new (SubjectDomain? Domain, string Text)[table.Inputs.Length];
        for (var col = 0; col < columns.Length; col++)
        {
            var input = table.Inputs[col];
            columns[col] = (
                DomainOfBoundSubject(input, hir, symbols, context),
                DescribePeeledSubject(input, hir));
        }

        for (var row = 0; row < table.Rows.Length; row++)
        {
            var patterns = table.Rows[row].Patterns;
            var width = Math.Min(patterns.Length, columns.Length);
            for (var col = 0; col < width; col++)
                ReportLiteralPatternTyping(
                    patterns[col], columns[col].Domain, columns[col].Text,
                    new PatternPosition($"Table row {row + 1}, column {col + 1}", "row"),
                    analysis, symbols, context, diagnostics);
        }
    }

    private static string DescribePeeledSubject(BoundExpr input, BoundModule hir)
    {
        var unwrapped = HirBinder.Unwrap(input);
        if (hir.ScopeAt(input) is { } scope)
        {
            if (unwrapped is BoundFieldReference { WrittenWithSelf: true, SelfObject: not null, Name: var selfField }
                && !scope.Types.ContainsKey("self") && !scope.BoundTypes.ContainsKey("self"))
                return selfField;
            return DescribeSubject(PeelAliasValue(unwrapped, hir));
        }
        if (unwrapped is BoundFieldReference { WrittenWithSelf: true, Name: var field })
            return field;
        return DescribeSubject(input);
    }

    private static SubjectDomain? DomainOfBoundSubject(
        BoundExpr subject, BoundModule hir, SymbolTable symbols, AliasContext context)
    {
        var bound = BoundTypeOfSubject(subject, hir);
        return bound is null ? null : DomainOfBoundType(bound, hir.Analysis, symbols, context);
    }

    private static BoundType? BoundTypeOfSubject(BoundExpr subject, BoundModule hir)
    {
        var unwrapped = HirBinder.Unwrap(subject);
        if (unwrapped.Type is { } known)
            return known;
        if (subject.Type is { } slotted)
            return slotted;
        if (hir.ScopeAt(subject) is { } scope)
        {
            var names = ScopeNames(scope);
            var peeled = HirReader.After.PeelValueAccess(subject.Syntax, names, hir.Analysis);
            return HirReader.After.Read(peeled, names, scope.Types, scope.BoundTypes, hir.Analysis, scope.Binders);
        }
        return null;
    }

    private static List<(BoundMatch Match, bool InLambdaBody)> FindBoundMatches(BoundNode node)
    {
        var results = new List<(BoundMatch, bool)>();
        Collect(node, inLambdaBody: false);
        return results;

        void Collect(BoundNode current, bool inLambdaBody)
        {
            inLambdaBody |= current is BoundLambda;
            if (current is BoundMatch match)
                results.Add((match, inLambdaBody));
            foreach (var child in HirWalk.EvaluatedChildren(current))
                Collect(child, inLambdaBody);
        }
    }

    private static void CheckMatch(
        BoundMatch match,
        BoundNode root,
        bool isCodeRoot,
        Dictionary<string, string> rootScope,
        SymbolTable symbols,
        List<Diagnostic> diagnostics,
        AliasContext context,
        BoundModule hir,
        bool inLambdaBody,
        ref Dictionary<SyntaxNode, Binding.CodeRoot>? proofRoots,
        Dictionary<SyntaxNode, Dictionary<BoundNode, Binding.BoundSite>> siteCache,
        bool standalone = false)
    {
        var analysis = hir.Analysis;
        if (match.Handled is { } handling)
        {
            CheckHandlingMatch(match, handling, symbols, diagnostics, context, hir);
            return;
        }

        // In a lambda body the binder's scope is the one in force.
        var scope = inLambdaBody && hir.ScopeAt(match) is { } matchScope
            ? ScopeNames(matchScope)
            : rootScope;
        var diagnosticsBefore = diagnostics.Count;
        var leftToProof = isCodeRoot && LeftToGuardCoverProof(match, root, hir, ref proofRoots, siteCache);
        var domain = CheckMatchRules(match, scope, symbols, diagnostics, context, hir, leftToProof, standalone);
        if (!leftToProof && !match.Arms.Any(arm => RefusesAHead(arm.Pattern, analysis)))
            CheckUnclosedOpenDomainMatch(match, domain, diagnostics, diagnosticsBefore, analysis);
    }

    private static bool LeftToGuardCoverProof(
        BoundMatch match,
        BoundNode root,
        BoundModule hir,
        ref Dictionary<SyntaxNode, Binding.CodeRoot>? proofRoots,
        Dictionary<SyntaxNode, Dictionary<BoundNode, Binding.BoundSite>> siteCache)
    {
        var analysis = hir.Analysis;
        var arms = hir.LiveArms(match);
        var candidate = arms.Any(entry => entry.Arm.Guard is not null)
            || arms.All(entry => entry.Arm.Guard is null
                && entry.Arm.Pattern.Case is BoundLiteralPattern { Value: var value }
                && HirBinder.Unwrap(value) is BoundLiteral
                    { Kind: Syntax.LiteralKind.Integer or Syntax.LiteralKind.Decimal });
        if (!candidate)
            return false;
        proofRoots ??= hir.CodeRoots()
            .ToDictionary(r => r.Node.Node, RejectionSites.ReferenceComparer<SyntaxNode>.Instance);
        if (!proofRoots.TryGetValue(root.Syntax, out var proofRoot) || proofRoot.InitialGuards.Count != 0)
            return false;
        if (!siteCache.TryGetValue(proofRoot.Node.Node, out var byMatch))
        {
            byMatch = new Dictionary<BoundNode, Binding.BoundSite>(SameSyntax.Instance);
            foreach (var (site, boundMatch) in hir.MatchSitesIn(proofRoot))
                byMatch[boundMatch] = site;
            siteCache[proofRoot.Node.Node] = byMatch;
        }
        if (!byMatch.TryGetValue(match, out var matchSite))
            return false;
        return match.View is MatchExpressionSyntax matchView
            && hir.GuardCoverSubjectOf(match, matchSite) is { } subject
            && hir.GuardCoverOwns(match, subject)
            && hir.GuardCoverContextDecline(match, subject, matchSite, proofRoot.ContextName) is null
            && MatchArmSubsumption.GuardCoverFormDecline(matchView, subject, matchSite, analysis) is null;
    }

    private static bool RefusesAHead(BoundPattern pattern, ModuleAnalysis analysis)
    {
        if (pattern is BoundRecordPattern { Head: { } head } && analysis.Facts.HoleAt(head.Syntax) is not null)
            return true;
        return pattern switch
        {
            BoundAsPattern @as => RefusesAHead(@as.Inner, analysis),
            BoundVariantPattern variant => variant.Payload.Any(p => RefusesAHead(p, analysis)),
            BoundSomePattern some => RefusesAHead(some.Value, analysis),
            BoundRecordPattern record => record.Fields.Any(f => RefusesAHead(f.Pattern, analysis)),
            _ => false,
        };
    }

    private static MatchExpressionSyntax FilterMatchArms(
        MatchExpressionSyntax match, Func<MatchArmSyntax, bool> keep)
    {
        var children = match.Node.ChildrenArray;
        var green = new GreenElement[children.Length];
        for (var i = 0; i < children.Length; i++)
        {
            if (children[i] is SyntaxNode child && child.Kind == SyntaxKind.MatchArm
                && SyntaxView.Of(child) is MatchArmSyntax arm && !keep(arm))
            {
                green[i] = new GreenNode(SyntaxKind.Error, [child.Green]);
            }
            else
            {
                green[i] = children[i].GreenElement;
            }
        }
        var filtered = new SyntaxNode(
            match.Node.Tree, new GreenNode(SyntaxKind.MatchExpression, green), match.Node.Parent, match.Node.Position);
        return (MatchExpressionSyntax)SyntaxView.Of(filtered)!;
    }

    private static void CheckHandlingMatch(
        BoundMatch match,
        RejectionHandling handling,
        SymbolTable symbols,
        List<Diagnostic> diagnostics,
        AliasContext context,
        BoundModule hir)
    {
        if (match.View is not MatchExpressionSyntax matchSyntax)
            return;
        var analysis = hir.Analysis;
        CheckMatchReachability(match, diagnostics, analysis);
        var wildcardIndex = MatchArmSubsumption.ClosingArmIndexFor(matchSyntax, analysis);
        var valueIndex = MatchArmSubsumption.ValueClosingArmIndex(matchSyntax, analysis);
        if (valueIndex >= 0)
        {
            for (var i = valueIndex + 1; i < match.Arms.Length; i++)
            {
                if (wildcardIndex >= 0 && i > wildcardIndex) break;
                if (!RejectionSites.IsValueArm(handling, match.Arms[i].Pattern.Syntax, analysis)) continue;
                diagnostics.Add(new Diagnostic(
                    DiagnosticCodes.UnreachableMatchArm,
                    RejectionSites.ValueBinding(handling, match.Arms[valueIndex].Pattern.Syntax) is not null
                        ? $"Match arm {i + 1} is unreachable because arm {valueIndex + 1} binds the success value of "
                          + $"'{DescribeSubject(match.Subject)}', so it matches every value the call returns"
                        : $"Match arm {i + 1} is unreachable because the `true` and `false` arms before it "
                          + $"cover every success value of '{DescribeSubject(match.Subject)}'",
                    DiagnosticSeverity.Warning,
                    match.Arms[i].Location));
            }
        }
        CheckDuplicateVariantArms(
            match, diagnostics, pattern => !RejectionSites.IsValueArm(handling, pattern.Syntax, analysis),
            pattern => RejectionSites.KindKey(handling, pattern.Syntax), analysis);
        CheckLiteralPatternCollisions(match, diagnostics, analysis);

        var union = handling.Owners is null
            ? BoundVariantDomain(handling.Errors.Head, handling.ErrorsModule, symbols, context)
            : analysis.ErrorDomainOf(handling);
        var kinds = union is null
            ? null
            : SubjectDomain.Union(union.Name, handling.Kinds, handling.ErrorsModule);
        var value = handling.SuccessType(analysis) is { } bound
            ? DomainOfBoundType(bound, analysis, symbols, context)
            : null;
        var subjectText = DescribeSubject(match.Subject);
        foreach (var (arm, i) in hir.LiveArms(match))
        {
            if (arm.Pattern is BoundWildcardPattern) continue;
            ReportLiteralPatternTyping(
                arm.Pattern,
                RejectionSites.IsValueArm(handling, arm.Pattern.Syntax, analysis) ? value : kinds,
                subjectText,
                new PatternPosition($"Match arm {i + 1}", "arm"),
                analysis, symbols, context, diagnostics);
        }

        if (wildcardIndex >= 0 || union is null)
            return;

        var kindArms = FilterMatchArms(matchSyntax, arm => !RejectionSites.IsValueArm(handling, arm.Pattern, analysis));
        var payloadOf = PayloadDomains(() => union, () => null);
        var kindKeys = RejectionSites.KindKeys(handling);
        var covered = kindKeys.Count == handling.Kinds.Count
            ? MatchArmSubsumption.CoveredVariants(kindArms, payloadOf, analysis)
            : new HashSet<string>(
                kindArms.Arms
                    .Where(arm => MatchArmSubsumption.FullyCoveredVariant(arm) is not null)
                    .Select(arm => RejectionSites.KindKey(handling, arm.Pattern))
                    .OfType<string>(),
                StringComparer.Ordinal);
        var everyKind = kindKeys.All(covered.Contains);
        foreach (var kind in kindKeys.Where(kind => !covered.Contains(kind)))
        {
            diagnostics.Add(new Diagnostic(
                DiagnosticCodes.NonExhaustiveVariantMatch,
                $"Match on '{CoveredUnionLabel(union, analysis)}' does not cover variant '{kind}'",
                DiagnosticSeverity.Error,
                match.Location)
            {
                Help = PartialCoverageHelp(matchSyntax, kind),
            });
        }
        var everySuccess = valueIndex >= 0
            || CoversHandlingSuccessValue(match, matchSyntax, handling, value, symbols, context, analysis);
        if (!everySuccess)
        {
            diagnostics.Add(new Diagnostic(
                DiagnosticCodes.NonExhaustiveVariantMatch,
                $"Match on '{subjectText}' does not cover its success value: add an arm that binds it "
                + "(`v => …`) or an unguarded wildcard (_)",
                DiagnosticSeverity.Error,
                match.Location));
        }

        if (everyKind && everySuccess)
            return;
        for (var index = 0; index < match.Arms.Length; index++)
        {
            var arm = match.Arms[index];
            if (arm.Guard is null) continue;
            diagnostics.Add(new Diagnostic(
                DiagnosticCodes.GuardedArmCannotCloseMatch,
                $"Non-exhaustive match on '{subjectText}': arm {index + 1} carries a guard, " +
                "so it cannot close the match — when the guard is false no arm matches. " +
                "Add an unguarded wildcard (_) catch-all arm.",
                DiagnosticSeverity.Error,
                arm.Location));
        }
    }

    private static void CheckArmReachability(
        BoundMatch match, List<Diagnostic> diagnostics, ModuleAnalysis analysis)
    {
        CheckMatchReachability(match, diagnostics, analysis);
        CheckDuplicateVariantArms(match, diagnostics, analysis: analysis);
        CheckLiteralPatternCollisions(match, diagnostics, analysis);
    }

    private static Func<SubjectDomain?> CheckMatchRules(
        BoundMatch match,
        Dictionary<string, string> paramTypes,
        SymbolTable symbols,
        List<Diagnostic> diagnostics,
        AliasContext context,
        BoundModule hir,
        bool leftToProof,
        bool standalone = false)
    {
        if (match.View is not MatchExpressionSyntax matchSyntax)
            return static () => null;
        var analysis = hir.Analysis;
        CheckArmReachability(match, diagnostics, analysis);

        var hasUnguardedWildcard = MatchArmSubsumption.ClosedByUnguardedArms(
            matchSyntax, subjectVariants: null, subjectIsBoolean: false, analysis: analysis);

        var subject = hasUnguardedWildcard
            ? null
            : ResolveMatchSubject(match, paramTypes, symbols, context);

        SubjectDomain? domain = null;
        var domainResolved = false;
        SubjectDomain? Domain()
        {
            if (!domainResolved)
            {
                domainResolved = true;
                domain = DomainOfBoundSubject(match.Subject, hir, symbols, context);
            }
            return domain;
        }

        if (!hasUnguardedWildcard && HasComparisonPattern(match))
        {
            var comparisonDomain = standalone ? null : Domain();
            if (comparisonDomain is null || !MatchArmSubsumption.ClosedByUnguardedArms(
                    matchSyntax, comparisonDomain.VariantNames, comparisonDomain.IsBoolean,
                    subjectDomain: comparisonDomain.Coverage, analysis: analysis))
            {
                diagnostics.Add(new Diagnostic(
                    DiagnosticCodes.NonExhaustiveMatch,
                    "Match with comparison patterns should include an unguarded wildcard (_) catch-all arm",
                    DiagnosticSeverity.Warning,
                    match.Location));
            }
        }

        var modeledSubject = !standalone && ModeledSubjectOf(match.Subject, hir);
        var matchedUnion = MatchedUnion(subject, Domain, symbols, context, !modeledSubject);
        var payloadOf = PayloadDomains(matchedUnion, Domain);

        if (!leftToProof)
            CheckGuardedArmTotality(match, Domain, payloadOf, diagnostics, analysis);

        CheckLiteralPatternTyping(match, Domain, analysis, symbols, context, diagnostics);

        if (hasUnguardedWildcard || leftToProof)
            return Domain;

        if (matchedUnion() is not { } union) return Domain;

        var coveredVariants = CoveredUnionVariants(match, union, payloadOf, analysis);
        foreach (var variant in union.EffectiveVariants)
        {
            if (!coveredVariants.Contains(variant.Name))
            {
                diagnostics.Add(new Diagnostic(
                    DiagnosticCodes.NonExhaustiveVariantMatch,
                    $"Match on '{CoveredUnionLabel(union, analysis)}' does not cover variant '{variant.Name}'",
                    DiagnosticSeverity.Error,
                    match.Location)
                {
                    Help = PartialCoverageHelp(matchSyntax, variant.Name),
                });
            }
        }

        return Domain;
    }

    private static bool HasComparisonPattern(BoundMatch match) =>
        match.Arms.Any(arm => arm.Pattern is BoundComparisonPattern);

    private static HashSet<string> CoveredUnionVariants(
        BoundMatch match,
        VariantDomain union,
        MatchArmSubsumption.PayloadResolver payloadOf,
        ModuleAnalysis analysis)
    {
        var coveredVariants = match.View is MatchExpressionSyntax matchSyntax
            ? new HashSet<string>(
                MatchArmSubsumption.CoveredVariants(matchSyntax, payloadOf, analysis).Select(union.CaseName),
                StringComparer.Ordinal)
            : new HashSet<string>(StringComparer.Ordinal);
        foreach (var arm in match.Arms)
            if (arm.Guard is null && RefusesAHead(arm.Pattern, analysis)
                && VariantNameOf(arm.Pattern) is { } named)
                coveredVariants.Add(union.CaseName(named));

        return coveredVariants;
    }

    private static bool ModeledSubjectOf(BoundExpr subject, BoundModule hir)
    {
        var current = PeelAliasValue(subject, hir);
        var seen = new HashSet<SyntaxNode>(RejectionSites.ReferenceComparer<SyntaxNode>.Instance);
        while (current is BoundLocalReference { Symbol: BoundLocalSymbol local }
               && seen.Add(local.Declaration.Node))
        {
            if (local.Declaration.Value is not { } initView || hir.Expression(initView) is not { } init)
                break;
            current = PeelAliasValue(init, hir);
        }
        var scope = hir.ScopeAt(current) is { } boundScope ? ScopeNames(boundScope) : EmptyScope;
        return HirReader.OwnsBoundResult(current.Syntax, scope);
    }

    private static BoundExpr PeelAliasValue(BoundExpr expr, BoundModule hir)
    {
        var current = HirBinder.Unwrap(expr);
        while (current is BoundMemberAccess { Member: "Value", Object: var obj })
        {
            var objType = BaseTypeOf(obj, hir);
            if (objType is not null && hir.Analysis.ResolveBaseType(objType)?.AliasHops > 0)
                current = HirBinder.Unwrap(obj);
            else
                break;
        }
        return current;
    }

    private static void CheckGuardedArmTotality(
        BoundMatch match,
        Func<SubjectDomain?> resolveDomain,
        MatchArmSubsumption.PayloadResolver? payloadOf,
        List<Diagnostic> diagnostics,
        ModuleAnalysis analysis)
    {
        var guardedArms = new List<(BoundMatchArm Arm, int Index)>();
        for (var i = 0; i < match.Arms.Length; i++)
            if (match.Arms[i].Guard is not null)
                guardedArms.Add((match.Arms[i], i));
        if (guardedArms.Count == 0)
            return;

        if (match.View is not MatchExpressionSyntax matchSyntax)
            return;
        if (MatchArmSubsumption.ClosedByUnguardedArms(
                matchSyntax, null, subjectIsBoolean: false, analysis: analysis))
            return;

        var domain = resolveDomain();
        if (domain is null)
            return;

        if (MatchArmSubsumption.ClosedByUnguardedArms(
                matchSyntax, domain.VariantNames, domain.IsBoolean, payloadOf, domain.CaseName,
                subjectDomain: domain.Coverage, analysis: analysis))
            return;

        var subjectText = DescribeSubject(match.Subject);
        foreach (var (arm, index) in guardedArms)
        {
            diagnostics.Add(new Diagnostic(
                DiagnosticCodes.GuardedArmCannotCloseMatch,
                $"Non-exhaustive match on '{subjectText}': arm {index + 1} carries a guard, " +
                "so it cannot close the match — when the guard is false no arm matches. " +
                "Add an unguarded wildcard (_) catch-all arm.",
                DiagnosticSeverity.Error,
                arm.Location));
        }
    }

    private static void CheckLiteralPatternTyping(
        BoundMatch match,
        Func<SubjectDomain?> resolveDomain,
        ModuleAnalysis analysis,
        SymbolTable symbols,
        AliasContext context,
        List<Diagnostic> diagnostics)
    {
        var anyLiteral = false;
        for (var i = 0; i < match.Arms.Length && !anyLiteral; i++)
            anyLiteral = CarriesALiteral(match.Arms[i].Pattern);
        if (!anyLiteral)
            return;

        if (match.View is not MatchExpressionSyntax matchSyntax)
            return;
        var domain = resolveDomain();
        var subjectText = DescribeSubject(match.Subject);

        foreach (var (_, i) in MatchArmSubsumption.LiveArms(
                     matchSyntax, domain?.IsBoolean ?? false, analysis))
        {
            ReportLiteralPatternTyping(
                match.Arms[i].Pattern, domain, subjectText,
                new PatternPosition($"Match arm {i + 1}", "arm"),
                analysis, symbols, context, diagnostics);
        }
    }

    private static bool CarriesALiteral(BoundPattern pattern)
    {
        if (LiteralLeafOf(pattern) is not null)
            return true;
        if (PlusLiteralOf(pattern) is not null)
            return true;
        foreach (var pos in pattern.Positions)
            if (CarriesALiteral(pos.Pattern))
                return true;
        return false;
    }

    private static BoundExpr? LiteralLeafOf(BoundPattern pattern)
    {
        var value = pattern switch
        {
            BoundLiteralPattern lit => HirBinder.Unwrap(lit.Value),
            BoundValuePattern val => HirBinder.Unwrap(val.Value),
            _ => null,
        };
        return value switch
        {
            BoundLiteral => value,
            BoundUnary { Operator: "-", Operand: var op } when HirBinder.Unwrap(op) is BoundLiteral => value,
            _ => null,
        };
    }

    private static BoundLiteral? PlusLiteralOf(BoundPattern pattern)
    {
        var value = pattern switch
        {
            BoundLiteralPattern lit => HirBinder.Unwrap(lit.Value),
            BoundValuePattern val => HirBinder.Unwrap(val.Value),
            _ => null,
        };
        return value is BoundUnary { Operator: "+", Operand: var op }
               && HirBinder.Unwrap(op) is BoundLiteral inner
            ? inner
            : null;
    }

    private static Syntax.LiteralKind? LiteralKindOf(BoundExpr expr) => HirBinder.Unwrap(expr) switch
    {
        BoundLiteral lit => lit.Kind,
        BoundUnary { Operator: "-", Operand: var op } when HirBinder.Unwrap(op) is BoundLiteral lit => lit.Kind,
        _ => null,
    };

    private static void ReportLiteralPatternTyping(
        BoundPattern pattern,
        SubjectDomain? domain,
        string subjectText,
        PatternPosition position,
        ModuleAnalysis analysis,
        SymbolTable symbols,
        AliasContext context,
        List<Diagnostic> diagnostics)
    {
        if (LiteralLeafOf(pattern) is { } leaf)
        {
            ReportLiteralSite(leaf, domain, null, subjectText, position, diagnostics);
            return;
        }

        var sites = new List<(BoundExpr Node, SubjectDomain? Domain, string? Describes)>();
        CollectLiteralSites(pattern, atTop: true, pattern.Slot, describes: null, domain, analysis, symbols, context, sites);

        foreach (var (node, siteDomain, describes) in sites)
            ReportLiteralSite(node, siteDomain, describes, subjectText, position, diagnostics);
    }

    private static void CollectLiteralSites(
        BoundPattern current,
        bool atTop,
        BoundType? slot,
        string? describes,
        SubjectDomain? topDomain,
        ModuleAnalysis analysis,
        SymbolTable symbols,
        AliasContext context,
        List<(BoundExpr Node, SubjectDomain? Domain, string? Describes)> sites)
    {
        if (LiteralLeafOf(current) is { } leaf)
        {
            sites.Add((
                leaf,
                atTop ? topDomain : slot is { } held ? DomainOfBoundType(held, analysis, symbols, context) : null,
                describes));
            return;
        }

        if (PlusLiteralOf(current) is { } plusLeaf)
        {
            sites.Add((
                plusLeaf,
                atTop ? topDomain : slot is { } held ? DomainOfBoundType(held, analysis, symbols, context) : null,
                describes));
            return;
        }

        switch (current)
        {
            case BoundAsPattern @as:
                CollectLiteralSites(@as.Inner, atTop, @as.Inner.Slot ?? slot, describes, topDomain, analysis, symbols, context, sites);
                break;
            case BoundComparisonPattern cmp:
                if (cmp.Positions.Length == 1)
                    CollectLiteralSites(
                        cmp.Positions[0].Pattern, atTop, cmp.Positions[0].Pattern.Slot ?? slot,
                        describes, topDomain, analysis, symbols, context, sites);
                break;
            default:
                foreach (var pos in current.Positions)
                    CollectLiteralSites(
                        pos.Pattern, atTop: false, pos.Describes is null ? null : pos.Pattern.Slot, pos.Describes,
                        topDomain, analysis, symbols, context, sites);
                break;
        }
    }

    private static void ReportLiteralSite(
        BoundExpr node,
        SubjectDomain? siteDomain,
        string? describes,
        string subjectText,
        PatternPosition position,
        List<Diagnostic> diagnostics)
    {
        if (LiteralKindOf(node) is not { } kind)
            return;

        var (terminal, siteClass) = ScalarTerminal(siteDomain);
        if (siteClass is null)
            return;

        var fit = MatchPatternPolicy.MatchPatternPolicyFunctions.ClassifyLiteralPattern(
            MatchPatternPolicy.MatchPatternPolicyFunctions.ClassOfLiteral(kind.ToString()), siteClass);
        if (fit is not MatchPatternPolicy.LiteralPatternFit.Variants.Incompatible)
        {
            if (fit is MatchPatternPolicy.LiteralPatternFit.Variants.Compatible
                && LiteralOutsideHostRepresentation(terminal, node, out var range))
            {
                diagnostics.Add(new Diagnostic(
                    DiagnosticCodes.LiteralPatternTypeMismatch,
                    $"{position.Label} uses a literal that " +
                    $"'{describes ?? subjectText}' cannot represent exactly, which has type {terminal} and holds " +
                    $"{range} — the {position.Branch} can never match. " +
                    $"Use an exactly representable value, {RemedyTail(siteClass, terminal)}",
                    DiagnosticSeverity.Error,
                    node.Location));
            }
            return;
        }

        var advice = RemedyAdvice(siteClass, terminal);
        var article = TypeProse.ArticleFor(kind.ToString()) ?? "a";
        diagnostics.Add(new Diagnostic(
            DiagnosticCodes.LiteralPatternTypeMismatch,
            $"{position.Label} uses {article} {kind} literal pattern, but " +
            $"'{describes ?? subjectText}' has type {terminal} — the {position.Branch} " +
            $"can never match. {advice}",
            DiagnosticSeverity.Error,
            node.Location));
    }

    private static bool LiteralOutsideHostRepresentation(string terminal, BoundExpr pattern, out string range)
    {
        range = string.Empty;
        var described = string.Empty;

        var node = HirBinder.Unwrap(pattern);
        var negative = false;
        if (node is BoundUnary { Operator: "-" or "+" } u && HirBinder.Unwrap(u.Operand) is BoundLiteral operand)
        {
            negative = u.Operator == "-";
            node = operand;
        }

        if (node is not BoundLiteral lit || lit.Value is not { Length: > 0 } raw)
            return false;

        switch (Naming.TypeMappingPolicy.TypeMappingPolicyFunctions.CsType(terminal))
        {
            case "long":
            {
                var outside = OutsideIntegerBounds(long.MinValue, long.MaxValue);
                range = described;
                return outside;
            }
            case "decimal":
                described = "values with a coefficient below 2^96 and a scale from 0 to 28";
                range = described;
                if (lit.Kind == Syntax.LiteralKind.Decimal)
                {
                    try { _ = Trulic.Runtime.Rational.ParseExact(raw).ToDecimalExact(); return false; }
                    catch (InvalidOperationException) { return true; }
                    catch (OverflowException) { return true; }
                }
                return OutsideIntegerBounds(
                    new BigInteger(decimal.MinValue), new BigInteger(decimal.MaxValue));
            default:
                return false;
        }

        bool OutsideIntegerBounds(BigInteger lo, BigInteger hi)
        {
            if (described.Length == 0)
                described = $"{lo} to {hi}";
            if (IntegerLiteralValue(lit.Kind, negative, raw) is not { } value)
                return false;
            return value < lo || value > hi;
        }
    }

    private static void CheckUnclosedOpenDomainMatch(
        BoundMatch match,
        Func<SubjectDomain?> resolveDomain,
        List<Diagnostic> diagnostics,
        int diagnosticsBefore,
        ModuleAnalysis analysis)
    {
        if (diagnostics.Count != diagnosticsBefore)
            return;

        if (match.View is not MatchExpressionSyntax matchSyntax)
            return;
        if (MatchArmSubsumption.ClosedByUnguardedArms(
                matchSyntax, null, subjectIsBoolean: false, analysis: analysis))
            return;

        var domain = resolveDomain();
        if (domain is null)
            return;

        var product = domain.VariantNames is null
            && domain.Coverage is { IsProduct: true }
            && match.Arms.Any(arm => arm.Pattern.Case is BoundRecordPattern);
        var (terminal, subjectClass) = ScalarTerminal(domain);
        if (!product
            && (subjectClass is null
                || !MatchPatternPolicy.MatchPatternPolicyFunctions.ClosableByWildcard(subjectClass)))
            return;

        if (MatchArmSubsumption.ClosedByUnguardedArms(
                matchSyntax, domain.VariantNames, domain.IsBoolean,
                subjectDomain: domain.Coverage, analysis: analysis))
            return;

        diagnostics.Add(new Diagnostic(
            DiagnosticCodes.NonExhaustiveValueMatch,
            $"Non-exhaustive match on '{DescribeSubject(match.Subject)}': the unguarded arms " +
            $"cover only specific values of {terminal ?? domain.TerminalTypeName ?? "the product"}, and nothing closes the match — " +
            "an uncovered value throws InvalidOperationException(\"Non-exhaustive match\") " +
            "at run time. Add an unguarded wildcard (_) catch-all arm.",
            DiagnosticSeverity.Warning,
            match.Location));
    }

    private static void CheckMatchReachability(
        BoundMatch match, List<Diagnostic> diagnostics, ModuleAnalysis analysis)
    {
        if (match.View is not MatchExpressionSyntax matchSyntax)
            return;
        var closingIndex = MatchArmSubsumption.ClosingArmIndexFor(matchSyntax, analysis);
        var redundantNumeric = MatchArmSubsumption.RedundantNumericArmIndices(matchSyntax, analysis);
        if (closingIndex < 0 && redundantNumeric.Count == 0)
            return;
        var decided = match.Decision;

        var reason = closingIndex < 0 ? null : match.Arms[closingIndex].Pattern switch
        {
            BoundWildcardPattern => $"arm {closingIndex + 1} is a wildcard (_) that matches all values",
            // A lowercase name at the top binds the whole value (#1241, D16).
            BoundAsPattern { Inner: BoundWildcardPattern, Binder: var binder } =>
                $"arm {closingIndex + 1} binds '{binder.Name}', which matches all values",
            var pattern when decided.ScalarSubject
                             && IsTotalScalarPattern(pattern.Case) =>
                $"arm {closingIndex + 1} binds every field it reads, which matches all values",
            _ when decided.Coverage is { Kind: CoverageKind.Integer } =>
                $"arms 1-{closingIndex + 1} cover every value of 'Integer'",
            _ when decided.Coverage is { Kind: CoverageKind.Decimal } =>
                $"arms 1-{closingIndex + 1} cover every value of 'Decimal'",
            _ when decided.Coverage is { Kind: CoverageKind.Rational } =>
                $"arms 1-{closingIndex + 1} cover every value of 'Rational'",
            _ when decided.Coverage is { Kind: CoverageKind.Option } =>
                $"arms 1-{closingIndex + 1} cover every value of 'Option'",
            _ => $"arms 1-{closingIndex + 1} already cover both Boolean values (true and false)",
        };

        foreach (var index in redundantNumeric.Where(index => closingIndex < 0 || index <= closingIndex))
        {
            diagnostics.Add(new Diagnostic(
                DiagnosticCodes.UnreachableMatchArm,
                $"Match arm {index + 1} is unreachable because earlier numeric arms cover every value it matches",
                DiagnosticSeverity.Warning,
                match.Arms[index].Location));
        }

        for (var i = closingIndex + 1; closingIndex >= 0 && i < match.Arms.Length; i++)
        {
            diagnostics.Add(new Diagnostic(
                DiagnosticCodes.UnreachableMatchArm,
                $"Match arm {i + 1} is unreachable because {reason!}",
                DiagnosticSeverity.Warning,
                match.Arms[i].Location));
        }
    }

    private static void CheckDuplicateVariantArms(
        BoundMatch match, List<Diagnostic> diagnostics, Func<BoundPattern, bool>? namesAVariant = null,
        Func<BoundPattern, string?>? kindOf = null, ModuleAnalysis? analysis = null)
    {
        if (match.View is not MatchExpressionSyntax matchSyntax)
            return;
        var coveredBy = new Dictionary<string, int>(StringComparer.Ordinal);
        foreach (var (armSyntax, i) in MatchArmSubsumption.ReachablePrefix(matchSyntax, analysis))
        {
            var arm = match.Arms[i];
            if (arm.Pattern is BoundWildcardPattern || namesAVariant?.Invoke(arm.Pattern) == false)
                continue;
            var name = kindOf is null ? VariantNameOf(arm.Pattern) : kindOf(arm.Pattern);
            if (name is null)
                continue;

            if (coveredBy.TryGetValue(name, out var firstIndex))
            {
                var advice = arm.Guard is not null
                    ? $"Move it above arm {firstIndex + 1} if it should take precedence, or remove it."
                    : $"Remove it, or guard arm {firstIndex + 1} if the earlier match was meant to be conditional.";
                var shape = arm.Guard is not null ? "guarded arm" : "arm";
                diagnostics.Add(new Diagnostic(
                    DiagnosticCodes.RedundantVariantMatchArm,
                    $"Match arm {i + 1} is redundant: the unguarded arm {firstIndex + 1} already " +
                    $"matches every '{name}', so this {shape} can never be reached. {advice}",
                    DiagnosticSeverity.Warning,
                    arm.Location));
            }
            else if (MatchArmSubsumption.FullyCoveredVariant(armSyntax) is not null)
            {
                coveredBy[name] = i;
            }
        }
    }

    private static void CheckLiteralPatternCollisions(
        BoundMatch match, List<Diagnostic> diagnostics, ModuleAnalysis analysis)
    {
        if (match.View is not MatchExpressionSyntax matchSyntax)
            return;
        var seenUnguarded = new Dictionary<LiteralCollisionKey, (CollidableLiteral Lit, int Index)>();
        foreach (var (_, j) in MatchArmSubsumption.ReachablePrefix(matchSyntax, analysis))
        {
            var arm = match.Arms[j];
            var lit = AsCollidableLiteral(arm.Pattern);
            if (lit is null)
                continue;

            var key = new LiteralCollisionKey(
                lit.IsString, lit.IsString ? lit.StringValue : "", lit.DecimalValue);
            seenUnguarded.TryGetValue(key, out var partner);
            if (partner.Lit is not null)
            {
                var bothDecimal = lit.Kind == Syntax.LiteralKind.Decimal
                                  && partner.Lit.Kind == Syntax.LiteralKind.Decimal;
                var kind = lit.IsString ? "String" : bothDecimal ? "Decimal" : "numeric";
                var rule = lit.IsString
                    ? "String equality is ordinal"
                    : bothDecimal
                        ? "Decimal equality is value-based and scale-insignificant"
                        : "numeric equality is value-based";
                var advice = arm.Guard is not null
                    ? $"Move it above arm {partner.Index + 1} if its guard should take precedence, or remove it."
                    : $"Remove the duplicate arm, make the values distinct, or guard arm {partner.Index + 1} " +
                      "if the earlier match was meant to be conditional.";
                diagnostics.Add(new Diagnostic(
                    DiagnosticCodes.LiteralPatternHostCollision,
                    $"Match arms {partner.Index + 1} and {j + 1} use {kind} literal patterns " +
                    $"({partner.Lit.Display} and {lit.Display}) that denote the same value: {rule}, " +
                    $"so arm {j + 1} duplicates arm {partner.Index + 1} and can never match. {advice}",
                    DiagnosticSeverity.Error,
                    arm.Location));
            }

            if (arm.Guard is null && !seenUnguarded.ContainsKey(key))
                seenUnguarded[key] = (lit, j);
        }
    }

    private static CollidableLiteral? AsCollidableLiteral(BoundPattern pattern)
    {
        if (pattern is not BoundLiteralPattern litPattern
            || HirBinder.Unwrap(litPattern.Value) is not BoundLiteral lit)
            return null;

        switch (lit.Kind)
        {
            case Syntax.LiteralKind.String:
                return new CollidableLiteral(true, lit.Kind, lit.Value, default,
                    $"\"{CSharpSpelling.EscapeStringLiteral(lit.Value)}\"");
            case Syntax.LiteralKind.Integer or Syntax.LiteralKind.Decimal:
                return new CollidableLiteral(false, lit.Kind, "", Trulic.Runtime.Rational.ParseExact(lit.Value), lit.Value);
            case Syntax.LiteralKind.HexByte when IntegerLiteralValue(lit.Kind, negative: false, lit.Value) is { } integer:
                return new CollidableLiteral(false, lit.Kind, "", new Trulic.Runtime.Rational(integer), lit.Value);
            default:
                return null;
        }
    }

    public static IReadOnlyList<Diagnostic> CheckMatchExhaustiveness(
        ParsedModule module, SymbolTable symbols, IReadOnlyList<ParsedModule>? allModules = null) =>
        CheckMatchExhaustiveness(
            module, symbols, allModules,
            ModuleAnalysis.Build(module, allModules ?? [module]));

    internal static IReadOnlyList<Diagnostic> CheckMatchExhaustiveness(
        ParsedModule module, SymbolTable symbols, IReadOnlyList<ParsedModule>? allModules,
        ModuleAnalysis analysis)
    {
        if (module is null) throw new ArgumentNullException(nameof(module));
        return CheckMatchExhaustiveness(HirBinder.BindOver(module, analysis), symbols);
    }

    public static IReadOnlyList<Diagnostic> CheckMatchExhaustiveness(
        FunctionDeclarationSyntax func, SymbolTable symbols)
    {
        var analysis = symbols.BuildModuleAnalysis();
        var hir = HirBinder.BindOver(analysis.Module, analysis);
        var bound = hir.DeclarationsOf<BoundFunctionDecl>().FirstOrDefault(f => ReferenceEquals(f.Syntax, func.Node))
            ?? (BoundFunctionDecl)HirBinder.BindDeclarationsOver(analysis.Module, analysis, [func])[0];
        var roots = new List<(BoundNode Root, bool IsCodeRoot)>();
        if (bound.Body is not null)
            roots.Add((bound.Body, false));
        foreach (var check in bound.Checks)
        {
            roots.Add((check.Condition, false));
            roots.Add((check.Rejects, false));
        }
        return CheckMatchExhaustivenessInRoots(hir, symbols, roots, standalone: true);
    }

    public static IReadOnlyList<Diagnostic> CheckMatchExhaustiveness(
        IReadOnlyList<CheckClauseSyntax> checks, IReadOnlyList<FieldDeclarationSyntax> fields, SymbolTable symbols)
    {
        var analysis = symbols.BuildModuleAnalysis();
        var hir = HirBinder.BindOver(analysis.Module, analysis);
        var roots = new List<(BoundNode Root, bool IsCodeRoot)>(checks.Count * 2);
        foreach (var check in checks)
        {
            var bound = hir.CheckOf(check);
            roots.Add((bound.Condition, true));
            roots.Add((bound.Rejects, true));
        }
        return CheckMatchExhaustivenessInRoots(hir, symbols, roots);
    }

    private static bool IsTotalScalarPattern(BoundPattern pattern) =>
        pattern is BoundRecordPattern { Scalar: not null } scalarPattern
        && scalarPattern.Fields.All(field => field.Pattern is BoundWildcardPattern or BoundBinderPattern);

    private static string? TargetUnionOwner(BoundExpr target, ModuleAnalysis analysis) => HirBinder.Unwrap(target) switch
    {
        BoundCall call => call.WrittenCallPath is { } parts
            ? Binding.WrittenOwners.QualifiedOwner(parts, analysis)
            : TargetUnionOwner(call.Callee, analysis),
        BoundRecord record => Binding.WrittenOwners.QualifiedOwner(record.Written.Head.Split('.'), analysis),
        var expr when expr.WrittenPath is { } parts => Binding.WrittenOwners.QualifiedOwner(parts, analysis),
        _ => null,
    };

    private static string? VariantNameOf(BoundExpr expr) => HirBinder.Unwrap(expr) switch
    {
        BoundCall call => VariantNameOf(call.Callee),
        BoundRecord record => record.Written.Arity > 0
            ? record.Written.CaseName
            : record.Written.Head.Split('.')[^1],
        BoundMap map => map.Written.Arity > 0
            ? map.Written.CaseName
            : map.Written.Head.Split('.')[^1],
        var value when value.WrittenName is { } name && name != "_" && !HirReader.IsValueName(name) => name,
        var value when value.WrittenPath is { Count: >= 1 } parts => parts[parts.Count - 1],
        _ => null,
    };

    private static string? VariantNameOf(BoundPattern pattern)
    {
        var current = pattern;
        while (current is BoundAsPattern @as)
            current = @as.Inner;
        return current switch
        {
            BoundTypeCasePattern typeCase => typeCase.CaseType.CaseName,
            BoundVariantPattern { Head: { } head } => VariantNameOf(head),
            BoundVariantPattern variant => variant.WrittenName is { } name
                ? (name != "_" && !HirReader.IsValueName(name) ? name : null)
                : variant.WrittenPath is { Count: >= 1 } parts ? parts[parts.Count - 1]
                : variant.Variant,
            BoundEnumPattern member => member.WrittenName is { } name
                ? (name != "_" && !HirReader.IsValueName(name) ? name : null)
                : member.WrittenPath is { Count: >= 1 } parts ? parts[parts.Count - 1]
                : member.WrittenCallPath is { Count: >= 1 } callParts ? callParts[callParts.Count - 1]
                : member.Member,
            BoundRecordPattern { Head: { } head } => head.Arity > 0
                ? head.CaseName
                : head.Head.Split('.')[^1],
            BoundRecordPattern => "",
            BoundValuePattern value => VariantNameOf(value.Value),
            _ => null,
        };
    }

    private static bool CoversHandlingSuccessValue(
        BoundMatch match,
        MatchExpressionSyntax matchSyntax,
        RejectionHandling handling,
        SubjectDomain? value,
        SymbolTable symbols,
        AliasContext context,
        ModuleAnalysis analysis)
    {
        var valueArms = FilterMatchArms(matchSyntax, arm => RejectionSites.IsValueArm(handling, arm.Pattern, analysis));
        if (value?.Coverage is { Kind: CoverageKind.Option } option)
            return MatchArmSubsumption.ClosedByUnguardedArms(
                valueArms, null, subjectIsBoolean: false, subjectDomain: option, analysis: analysis);

        if (value?.UnionName is not { } name
            || BoundVariantDomain(name, value.UnionDeclaringModule, symbols, context)
                is not { IsEnum: false, IsError: false, EffectiveVariants.Count: > 0 } union)
            return false;

        var boundValueArms = match with
        {
            Syntax = valueArms.Node,
            Arms = [.. match.Arms.Where(arm => RejectionSites.IsValueArm(handling, arm.Pattern.Syntax, analysis))],
        };
        var covered = CoveredUnionVariants(boundValueArms, union, PayloadDomains(() => union, () => value), analysis);
        return union.EffectiveVariants.All(variant => covered.Contains(variant.Name));
    }

    private static Func<VariantDomain?> MatchedUnion(
        VariantDomain? subject,
        Func<SubjectDomain?> resolveDomain,
        SymbolTable symbols,
        AliasContext context,
        bool allowLegacySubject)
    {
        VariantDomain? union = null;
        var resolved = false;

        return () =>
        {
            if (!resolved)
            {
                resolved = true;
                var bound = resolveDomain();
                union = bound?.UnionName is { Length: > 0 } named
                    ? BoundVariantDomain(named, bound.UnionDeclaringModule, symbols, context)
                    : allowLegacySubject ? subject : null;
            }

            return union;
        };
    }

    private static MatchArmSubsumption.PayloadResolver PayloadDomains(
        Func<VariantDomain?> matchedUnion,
        Func<SubjectDomain?> subjectDomain) =>
        variant =>
        {
            var union = matchedUnion();
            var fields = union?.PayloadOf(variant);
            if (fields is not { Count: > 0 }) return null;

            var derived = subjectDomain()?.Coverage?.Cases?
                .FirstOrDefault(c => string.Equals(c.Name, union!.CaseName(variant), StringComparison.Ordinal));
            if (derived is not null) return derived.Fields;

            var domains = new CoverageField[fields.Count];
            for (var i = 0; i < fields.Count; i++)
                domains[i] = new CoverageField(
                    fields[i].Name, DomainOfFieldType(fields[i].Type));
            return domains;
        };

    private static VariantDomain? BoundVariantDomain(
        string name, string? declaringModule, SymbolTable symbols, AliasContext context)
    {
        if (declaringModule is { Length: > 0 } owner
            && context.ModuleLookup is not null
            && context.ModuleLookup.TryGetValue(owner, out var module)
            && VariantDomains.TryModuleSyntax(module) is { } syntax
            && syntax.Declarations.FirstOrDefault(d =>
                (d is UnionDeclarationSyntax u && string.Equals(u.Name, name, StringComparison.Ordinal))
                || (d is EnumDeclarationSyntax en && string.Equals(en.Name, name, StringComparison.Ordinal))
                || (d is ErrorDeclarationSyntax e && string.Equals(e.Name, name, StringComparison.Ordinal)))
                is { } declaration)
        {
            return VariantDomains.DomainOf(owner, declaration, context.GetOrBuildInjectionScope());
        }

        if (string.Equals(declaringModule, VariantDomains.BuiltInModule, StringComparison.Ordinal))
            return BuiltInDomain(name);

        return VariantDomains.DomainOf(symbols.ResolveType(name, includeErrorTypes: true), symbols)
            ?? AliasedVariantDomain(name, symbols, context)
            ?? BuiltInDomain(name);
    }

    private static VariantDomain? DeclaredDomain(string name, SymbolTable symbols) =>
        VariantDomains.DomainOf(symbols.ResolveType(name, includeErrorTypes: true), symbols);

    private static VariantDomain? BuiltInDomain(string name) =>
        VariantDomains.BuiltInUnionDomains
            .Concat(VariantDomains.BuiltInErrorDomains)
            .FirstOrDefault(d => string.Equals(d.Name, name, StringComparison.Ordinal));

    private static CoverageDomain DomainOfFieldType(WrittenType type) =>
        type.Head switch
        {
            "Option" => new CoverageDomain(
                CoverageKind.Option,
                Payload: CoverageDomain.Open),
            "Boolean" => CoverageDomain.Boolean,
            "Integer" => CoverageDomain.Integer,
            "Decimal" => CoverageDomain.Decimal,
            "Rational" => CoverageDomain.Rational,
            _ when ScalarMemberPatterns.IsScalar(type.Head) =>
                CoverageDomain.OpenScalar(type.Head),
            _ => CoverageDomain.Open,
        };

    private static string CoveredUnionLabel(VariantDomain union, ModuleAnalysis? analysis) =>
        union.DeclaringModule is { } declaring
        && analysis?.DeclaringModuleOfTypeName(union.Name) is { } here
        && !string.Equals(here, declaring, StringComparison.Ordinal)
            ? $"{declaring}.{union.Name}"
            : union.Name;

    private static string PartialCoverageHelp(MatchExpressionSyntax match, string variantName)
    {
        for (var i = 0; i < match.Arms.Count; i++)
        {
            var (variant, gap) = MatchArmSubsumption.ArmCoverage(match.Arms[i]);
            if (gap != MatchArmSubsumption.CoverageGap.ConstrainedField) continue;
            if (!string.Equals(variant, variantName, StringComparison.Ordinal)) continue;

            return $"Arm {i + 1} matches only some '{variantName}' values because it constrains "
                + "a field. Add an unguarded wildcard (_) arm.";
        }

        return $"Add an arm for '{variantName}', or an unguarded wildcard (_) arm.";
    }

    private readonly record struct PatternPosition(string Label, string Branch);

    private static string RemedyAdvice(
        MatchPatternPolicy.ScalarClass siteClass, string terminal) =>
        MatchPatternPolicy.MatchPatternPolicyFunctions.RemediesFor(siteClass)
            is MatchPatternPolicy.LiteralRemedy.Variants.NoLiteral
            ? $"{terminal} has no literal spelling — use a guard "
              + $"(`_ when … {GuardOperator(terminal)} …`) or a wildcard (`_`)."
            : $"Use a literal of type {terminal}, {RemedyTail(siteClass, terminal)}";

    private static string RemedyTail(
        MatchPatternPolicy.ScalarClass siteClass, string terminal) =>
        MatchPatternPolicy.MatchPatternPolicyFunctions.RemediesFor(siteClass)
            is MatchPatternPolicy.LiteralRemedy.Variants.LiteralOrComparison
            ? $"a comparison pattern, a guard (`_ when … {GuardOperator(terminal)} …`), or a wildcard (`_`)."
            : $"a guard (`_ when … {GuardOperator(terminal)} …`), or a wildcard (`_`).";

    private static string GuardOperator(string terminal) =>
        HirReader.Orders(terminal) ? "<" : "==";

    private static (string Terminal, MatchPatternPolicy.ScalarClass? Class) ScalarTerminal(
        SubjectDomain? domain)
    {
        var terminal = domain?.TerminalTypeName;
        var terminalIsBuiltIn = domain?.TerminalIsBuiltIn ?? false;
        if (terminal is null
            && string.Equals(domain?.UnionDeclaringModule,
                VariantDomains.BuiltInModule, StringComparison.Ordinal))
        {
            terminal = domain!.UnionName;
            terminalIsBuiltIn = terminal is not null;
        }
        if (terminal is null)
            return (string.Empty, null);

        if (!terminalIsBuiltIn)
            return (terminal, null);

        return (terminal, MatchPatternPolicy.MatchPatternPolicyFunctions.ClassOfType(terminal));
    }

    internal static BigInteger? IntegerLiteralValue(Syntax.LiteralKind kind, bool negative, string raw)
    {
        BigInteger value;
        if (kind == Syntax.LiteralKind.HexByte)
        {
            var sign = negative ? -1 : 1;
            if (raw.StartsWith("-", StringComparison.Ordinal))
            {
                sign = -sign;
                raw = raw[1..];
            }
            if (!raw.StartsWith("0x", StringComparison.OrdinalIgnoreCase)
                || !BigInteger.TryParse(
                    "0" + raw.Substring(2), NumberStyles.HexNumber, CultureInfo.InvariantCulture, out value))
                return null;

            return sign < 0 ? -value : value;
        }
        else if (kind == Syntax.LiteralKind.Integer)
        {
            if (!BigInteger.TryParse(raw, NumberStyles.Integer, CultureInfo.InvariantCulture, out value))
                return null;
        }
        else
        {
            return null;
        }

        return negative ? -value : value;
    }

    private sealed record SubjectDomain(
        IReadOnlyCollection<string>? VariantNames,
        bool IsBoolean,
        string? TerminalTypeName = null,
        bool TerminalIsBuiltIn = false,
        string? UnionName = null,
        string? UnionDeclaringModule = null)
    {
        public CoverageDomain? Coverage { get; init; }
        public SubjectDomain? OptionPayload { get; init; }

        public Func<string, string>? CaseName { get; init; }

        public static SubjectDomain Terminal(string? terminalTypeName, bool terminalIsBuiltIn) =>
            new(VariantNames: null,
                IsBoolean: string.Equals(terminalTypeName, "Boolean", StringComparison.Ordinal),
                TerminalTypeName: terminalTypeName,
                TerminalIsBuiltIn: terminalIsBuiltIn);

        public static SubjectDomain OwnedTerminal(
            string terminalTypeName, bool terminalIsBuiltIn, bool isBoolean) =>
            new(VariantNames: null,
                IsBoolean: isBoolean,
                TerminalTypeName: terminalTypeName,
                TerminalIsBuiltIn: terminalIsBuiltIn);

        public static SubjectDomain Union(
            string? unionName,
            IReadOnlyCollection<string> variantNames,
            string? declaringModule = null,
            Func<string, string>? caseName = null) =>
            new(variantNames, IsBoolean: false,
                UnionName: unionName, UnionDeclaringModule: declaringModule) { CaseName = caseName };
    }

    private static SubjectDomain? DomainOfBoundType(
        BoundType bound,
        ModuleAnalysis analysis,
        SymbolTable symbols,
        AliasContext context) =>
        DomainOfBoundType(
            bound, analysis, symbols, context, new HashSet<BoundType>(CoverageTypeComparer.Instance));

    private static SubjectDomain? DomainOfBoundType(
        BoundType bound,
        ModuleAnalysis analysis,
        SymbolTable symbols,
        AliasContext context,
        HashSet<BoundType> visiting)
    {
        var resolved = analysis.ResolveBaseType(bound);
        if (resolved is null) return null;
        if (!visiting.Add(resolved.Base)) return null;

        try
        {
            switch (resolved.Base.Identity)
            {
                case BoundTypeIdentity.TypeParameter:
                    return null;

                case BoundTypeIdentity.BuiltIn builtIn:
                {
                    var domain = BoundVariantDomain(
                        builtIn.Name, VariantDomains.BuiltInModule, symbols, context);
                    var subject = domain is null
                        ? SubjectDomain.OwnedTerminal(
                            builtIn.Name,
                            terminalIsBuiltIn: true,
                            isBoolean: string.Equals(
                                builtIn.Name, "Boolean", StringComparison.Ordinal))
                        : SubjectDomain.Union(
                            domain.Name,
                            domain.EffectiveVariants.Select(v => v.Name).ToList(),
                            VariantDomains.BuiltInModule,
                            domain.CaseName);
                    subject = subject with { Coverage = CoverageDomainOf(resolved.Base, analysis) };
                    return string.Equals(builtIn.Name, "Option", StringComparison.Ordinal)
                           && resolved.Base.TypeArguments.Count == 1
                        ? subject with
                        {
                            OptionPayload = DomainOfBoundType(
                                resolved.Base.TypeArguments[0], analysis, symbols, context, visiting),
                        }
                        : subject;
                }

                case BoundTypeIdentity.Declared declared:
                {
                    var declaration = analysis.DeclarationOf(resolved.Base)?.Declaration;
                    if (declaration is UnionDeclarationSyntax or EnumDeclarationSyntax or ErrorDeclarationSyntax)
                    {
                        var domain = BoundVariantDomain(declared.Name, declared.ModuleName, symbols, context);
                        return domain is null
                            ? null
                            : SubjectDomain.Union(
                                domain.Name,
                                domain.EffectiveVariants.Select(v => v.Name).ToList(),
                                declared.ModuleName,
                                domain.CaseName) with { Coverage = CoverageDomainOf(resolved.Base, analysis) };
                    }

                    return declaration is null
                        ? null
                        : SubjectDomain.OwnedTerminal(
                            declared.Name, terminalIsBuiltIn: false, isBoolean: false)
                            with { Coverage = CoverageDomainOf(resolved.Base, analysis) };
                }

                default:
                    return null;
            }
        }
        finally
        {
            visiting.Remove(resolved.Base);
        }
    }

    internal static CoverageDomain CoverageDomainOf(
        BoundType type, ModuleAnalysis analysis)
    {
        var key = analysis.ResolveBaseType(type)?.Base ?? type;
        var domains = CoverageDomains.GetValue(analysis, static _ =>
            new ConcurrentDictionary<BoundType, CoverageDomain>(
                CoverageTypeComparer.Instance));
        return domains.GetOrAdd(key, closed =>
            CoverageDomainOf(closed, analysis, new CoverageBuildMemo()));
    }

    private static CoverageDomain CoverageDomainOf(
        BoundType type, ModuleAnalysis analysis,
        CoverageBuildMemo memo)
    {
        lock (memo.Gate)
        {
            if (analysis.ResolveBaseType(type)?.Base is not { } resolved)
                return CoverageDomain.Open;
            if (memo.Domains.TryGetValue(resolved, out var known)) return known;
            if (resolved.Identity is BoundTypeIdentity.BuiltIn { Name: var builtIn })
            {
                if (builtIn == "Boolean") return CoverageDomain.Boolean;
                if (builtIn == "Integer") return CoverageDomain.Integer;
                if (builtIn == "Decimal") return CoverageDomain.Decimal;
                if (builtIn == "Rational") return CoverageDomain.Rational;
                if (ScalarMemberPatterns.IsScalar(builtIn))
                    return CoverageDomain.OpenScalar(builtIn);
                if (builtIn == "Option" && resolved.TypeArguments.Count == 1)
                {
                    var option = new CoverageDomain(
                        CoverageKind.Option,
                        PayloadFactory: () => CoverageDomainOf(
                            resolved.TypeArguments[0], analysis, memo));
                    memo.Domains[resolved] = option;
                    return option;
                }
                return CoverageDomain.Open;
            }
            if (resolved.Identity is not BoundTypeIdentity.Declared declared)
                return CoverageDomain.Open;
            var declaration = analysis.DeclarationOf(resolved)?.Declaration;
            if (declaration is RecordDeclarationSyntax record)
            {
                var fields = record.Fields;
                var product = new CoverageDomain(
                    CoverageKind.Union,
                    CasesFactory: () =>
                    [
                        new CoverageCase(
                            declared.Name,
                            fields.Select(field => new CoverageField(
                                field.Name ?? "",
                                field.Name is { } fieldName && analysis.MemberTypeOf(resolved, fieldName) is { } fieldType
                                    ? CoverageDomainOf(fieldType, analysis, memo)
                                    : CoverageDomain.Open)).ToList()),
                    ],
                    IsProduct: true);
                memo.Domains[resolved] = product;
                return product;
            }
            if (analysis.VariantDomainOf(resolved, analysis.VariantInjectionScope()) is not { } variants)
                return CoverageDomain.Open;
            var domain = new CoverageDomain(
                CoverageKind.Union,
                CasesFactory: () => CoverageCasesOf(resolved, declared, variants, analysis, memo));
            memo.Domains[resolved] = domain;
            return domain;
        }
    }

    private static List<CoverageCase> CoverageCasesOf(
        BoundType resolved,
        BoundTypeIdentity.Declared declared,
        VariantDomain variants,
        ModuleAnalysis analysis,
        CoverageBuildMemo memo)
    {
        lock (memo.Gate)
        {
            var cases = new List<CoverageCase>();
            foreach (var variant in variants.EffectiveVariants)
            {
                var fields = new List<CoverageField>();
                foreach (var field in variants.PayloadOf(variant.Name) ?? [])
                {
                    var fieldType = analysis.BindTypeIn(field.Type, declared.ModuleName) is { } bound
                        ? analysis.Instantiated(bound, resolved)
                        : null;
                    fields.Add(new CoverageField(
                        field.Name,
                        fieldType is null
                            ? CoverageDomain.Open
                            : CoverageDomainOf(fieldType, analysis, memo)));
                }
                cases.Add(new CoverageCase(variant.Name, fields));
            }
            return cases;
        }
    }

    private static string? ResolveAliasChain(string typeName, SymbolTable symbols, AliasContext context)
    {
        var step = ScopedStep<string>(symbols, (_, name) => name, context);
        return VariantDomains.ResolveThroughAliases<string>(
            typeName,
            consumingModule: symbols.ModuleName,
            stepAtHome: name => step(name, null),
            stepInDeclaringModule: (name, scopeModule) => step(name, scopeModule),
            out _);
    }

    private static Func<string, string?, (T? Terminal, WrittenType? AliasBase, string? DeclaringModule)>
        ScopedStep<T>(SymbolTable symbols, Func<SymbolEntry, string, T?> terminal, AliasContext context)
        where T : class
    {
        return (name, scopeModule) =>
        {
            var entry = symbols.ResolveType(name, includeErrorTypes: true);
            if (entry is null)
                return (null, null, null);
            if (scopeModule is not null
                && !string.Equals(entry.ModuleName, scopeModule, StringComparison.Ordinal)
                && !BuiltInSurvivesIn(scopeModule, name, entry, context))
            {
                return (null, null, null);
            }
            return entry.Syntax is TypeAliasDeclarationSyntax { BaseType: { } baseType }
                ? (null, WrittenType.Of(baseType), entry.ModuleName)
                : (terminal(entry, name), null, null);
        };
    }

    private static bool BuiltInSurvivesIn(string scopeModule, string name, SymbolEntry entry, AliasContext context) =>
        string.Equals(entry.ModuleName, VariantDomains.BuiltInModule, StringComparison.Ordinal)
        && context.ModuleLookup is not null
        && context.ModuleLookup.TryGetValue(scopeModule, out var owner)
        && !VariantDomains.BindsTypeName(owner, name, context.ModuleLookup);

    internal static string DescribeSubject(BoundExpr subject)
    {
        if (subject.Synthesized)
            return Formatting.Formatter.FormatExpression(Mutation.AstShape.Format(subject));
        var unwrapped = HirBinder.Unwrap(subject);
        if (TryBoundNamePath(unwrapped) is { } namePath)
            return namePath;
        if (!unwrapped.Synthesized
            && !ReferenceEquals(unwrapped.Syntax, Synthesis.NoSyntax)
            && SyntaxSpelling.Spells(unwrapped.Syntax.Kind))
            return Formatting.Formatter.FormatNode(unwrapped.Syntax, Formatting.FragmentKind.Expression);
        return Formatting.Formatter.FormatFragment(
            Formatting.FragmentKind.Expression,
            Docs.DocBoundSpelling.Format(unwrapped));
    }

    internal static string DescribeSubject(BoundPattern pattern)
    {
        if (pattern.Synthesized)
            return Formatting.Formatter.FormatPattern(Mutation.AstShape.Format(pattern));
        if (pattern.WrittenName is { } name)
            return name;
        if (pattern.WrittenPath is { Count: > 0 } parts)
            return string.Join(".", parts);
        if (pattern is BoundValuePattern value && TryBoundNamePath(value.Value) is { } valuePath)
            return valuePath;
        if (!pattern.Synthesized
            && !ReferenceEquals(pattern.Syntax, Synthesis.NoSyntax)
            && SyntaxSpelling.Spells(pattern.Syntax.Kind))
            return Formatting.Formatter.FormatNode(pattern.Syntax, Formatting.FragmentKind.Pattern);
        return Formatting.Formatter.FormatFragment(
            Formatting.FragmentKind.Pattern,
            Docs.DocBoundSpelling.Format(pattern));
    }

    private static string? TryBoundNamePath(BoundExpr expr) => HirBinder.Unwrap(expr) switch
    {
        BoundReference { SelfObject: { } self } reference =>
            TryBoundNamePath(self) is { } owner ? $"{owner}.{reference.Name}" : null,
        BoundReference { WrittenPath: { Count: > 0 } parts } => string.Join(".", parts),
        BoundReference { WrittenName: { } name } => name,
        BoundPath path => string.Join(".", path.Parts),
        BoundMemberAccess member =>
            TryBoundNamePath(member.Object) is { } owner ? $"{owner}.{member.Member}" : null,
        _ => null,
    };

    internal static string DescribeSubject(
        SyntaxView subject,
        Formatting.FragmentKind kind = Formatting.FragmentKind.Expression) => subject switch
    {
        NameExpressionSyntax { Name: { } name } => name,
        QualifiedNameExpressionSyntax { Parts.Count: > 0 } q => string.Join(".", q.Parts),
        MemberAccessExpressionSyntax { Object: { } obj, MemberName: { } member } when IsNamePath(obj) =>
            $"{DescribeSubject(obj, kind)}.{member}",
        _ => Formatting.Formatter.FormatNode(subject.Node, kind),
    };

    internal static string DescribeSubject(
        SyntaxNode subject,
        Formatting.FragmentKind kind = Formatting.FragmentKind.Expression) =>
        SyntaxView.Of(subject) is { } view
            ? DescribeSubject(view, kind)
            : Formatting.Formatter.FormatNode(subject, kind);

    private static bool IsNamePath(SyntaxView node) => node switch
    {
        NameExpressionSyntax => true,
        QualifiedNameExpressionSyntax => true,
        MemberAccessExpressionSyntax { Object: { } obj } => IsNamePath(obj),
        _ => false,
    };

    private static VariantDomain? AliasedVariantDomain(string declaredTypeName, SymbolTable symbols, AliasContext context)
    {
        if (context.ModuleLookup is not null && context.ConsumingModule is not null)
            return VariantDomains.DomainThroughAliases(
                declaredTypeName, symbols, context.ModuleLookup, context.ConsumingModule);

        var baseName = ResolveAliasChain(declaredTypeName, symbols, context);
        return baseName is null || string.Equals(baseName, declaredTypeName, StringComparison.Ordinal)
            ? null
            : VariantDomains.DomainOf(
                symbols.ResolveType(baseName, includeErrorTypes: true), symbols);
    }

    private static VariantDomain? ResolveMatchSubject(
        BoundMatch match,
        IReadOnlyDictionary<string, string> paramTypes,
        SymbolTable symbols,
        AliasContext context)
    {
        var declaredTypeName = ResolveSubjectTypeName(match.Subject, paramTypes, symbols);
        if (declaredTypeName is not null)
        {
            var entry = symbols.ResolveType(declaredTypeName, includeErrorTypes: true);
            var subject = VariantDomains.DomainOf(entry, symbols);
            if (subject is not null) return subject;

            var viaAlias = AliasedVariantDomain(declaredTypeName, symbols, context);
            if (viaAlias is not null) return viaAlias;

            if (entry is not null) return null;
        }

        // Strategy 2: arm patterns are qualified (e.g. Status.Draft or Status.Draft(x))
        var qualifier = match.Arms
            .Select(a => a.Pattern.OwnerSpelling ?? a.Pattern.UnionOwner)
            .FirstOrDefault(q => q is not null);

        if (qualifier is not null)
        {
            var entry = symbols.ResolveType(qualifier);
            var subject = VariantDomains.DomainOf(entry, symbols);
            if (subject is not null) return subject;
        }

        var bareNames = new HashSet<string>(
            match.Arms
                .Select(a => ExtractBoundPatternVariantName(a.Pattern))
                .Where(n => n is not null)
                .Select(n => n!),
            StringComparer.Ordinal);

        if (bareNames.Count > 0)
        {
            VariantDomain? onlyCandidate = null;
            foreach (var entry in symbols.AllTypes)
            {
                var candidate = VariantDomains.DomainOf(entry, symbols);
                if (candidate is null)
                    continue;
                var variantNames = new HashSet<string>(
                    candidate.EffectiveVariants.Select(v => v.Name), StringComparer.Ordinal);
                if (!bareNames.IsSubsetOf(variantNames))
                    continue;

                if (onlyCandidate is not null && !onlyCandidate.SameAs(candidate))
                    return null;
                onlyCandidate = candidate;
            }
            return onlyCandidate;
        }

        return null;
    }

    private static string? ResolveSubjectTypeName(
        BoundExpr subject,
        IReadOnlyDictionary<string, string> paramTypes,
        SymbolTable symbols)
    {
        switch (HirBinder.Unwrap(subject))
        {
            case BoundReference { SelfObject: null, Name: var name } and not BoundFieldReference { WrittenWithSelf: true }:
                return paramTypes.TryGetValue(name, out var typeName) ? typeName : null;
            case BoundMemberAccess member:
            {
                var objectTypeName = ResolveSubjectTypeName(member.Object, paramTypes, symbols);
                return objectTypeName is null ? null : FieldTypeName(objectTypeName, member.Member, symbols);
            }
            case BoundPath { Parts.Length: >= 2 } path:
            {
                if (!paramTypes.TryGetValue(path.Parts[0], out var current))
                    return null;
                for (var i = 1; i < path.Parts.Length && current is not null; i++)
                    current = FieldTypeName(current, path.Parts[i], symbols);
                return current;
            }
            default:
                return null;
        }
    }

    private static string? FieldTypeName(string objectTypeName, string memberName, SymbolTable symbols)
    {
        var fields = symbols.ResolveType(objectTypeName)?.Syntax is RecordDeclarationSyntax record
            ? record.Fields
            : null;
        return fields?.FirstOrDefault(f => f.Name == memberName)?.Type?.Name;
    }

    private static string? ExtractBoundPatternVariantName(BoundPattern pattern) => pattern.Case switch
    {
        BoundVariantPattern variant => variant.Variant,
        BoundEnumPattern member => member.Member,
        BoundRecordPattern { Head: { } head } => head.Head.IndexOf('.') >= 0
            ? head.Head.Substring(head.Head.LastIndexOf('.') + 1)
            : head.Head,
        _ => null,
    };

    private readonly record struct LiteralCollisionKey(
        bool IsString, string StringValue, Trulic.Runtime.Rational DecimalValue);

    private sealed record CollidableLiteral(bool IsString, LiteralKind Kind, string StringValue, Trulic.Runtime.Rational DecimalValue, string Display);

}
