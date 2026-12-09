using System.Collections.Concurrent;
using System.Globalization;
using System.Numerics;
using System.Runtime.CompilerServices;
using Trulic.Compiler.Analysis.Binding;
using Trulic.Compiler.Ast;
using Trulic.Compiler.Diagnostics;
using Trulic.Compiler.Lowering;
using Trulic.Compiler.Naming;

namespace Trulic.Compiler.Analysis;

public static class TransitionAnalyzer
{
    private static readonly ConditionalWeakTable<ModuleAnalysis,
        ConcurrentDictionary<BoundType, MatchArmSubsumption.CoverageDomain>> CoverageDomains = new();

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
        public Dictionary<BoundType, MatchArmSubsumption.CoverageDomain> Domains { get; } =
            new(CoverageTypeComparer.Instance);
    }
    private sealed class AliasContext(
        IReadOnlyDictionary<string, ModuleDecl>? moduleLookup,
        string? consumingModule,
        VariantDomains.InjectionScope? injectionScope = null)
    {
        public static readonly AliasContext Empty = new(null, null);

        public IReadOnlyDictionary<string, ModuleDecl>? ModuleLookup { get; } = moduleLookup;
        public string? ConsumingModule { get; } = consumingModule;

        private VariantDomains.InjectionScope? _injectionScope = injectionScope;

        public VariantDomains.InjectionScope GetOrBuildInjectionScope() =>
            _injectionScope ??= VariantDomains.InjectionScope.Build([.. ModuleLookup!.Values]);
    }

    public static IReadOnlyList<Diagnostic> CheckExhaustiveness(
        ShapeDecl shape, SymbolTable symbols, Func<AstNode, string?>? entered = null) =>
        CheckExhaustiveness(shape, symbols, entered, calls: null);

    public static IReadOnlyList<Diagnostic> CheckExhaustiveness(
        EntityDecl entity, SymbolTable symbols, Func<AstNode, string?>? entered = null) =>
        CheckExhaustiveness(entity, symbols, entered, calls: null);

    public static IReadOnlyList<Diagnostic> CheckExhaustiveness(
        UnionDecl union, SymbolTable symbols, Func<AstNode, string?>? entered = null) =>
        CheckExhaustiveness(union, symbols, entered, calls: null);

    internal static IReadOnlyList<Diagnostic> CheckExhaustiveness(
        ShapeDecl shape, SymbolTable symbols, Func<AstNode, string?>? entered, Func<AstNode, bool>? calls,
        ModuleAnalysis? analysis = null) =>
        CheckExhaustivenessCore(
            "shape", shape.Name, shape.TypeParams, shape.Fields, shape.Transitions, symbols,
            shape.Location, entered: entered, calls: calls, analysis: analysis);

    internal static IReadOnlyList<Diagnostic> CheckExhaustiveness(
        EntityDecl entity, SymbolTable symbols, Func<AstNode, string?>? entered, Func<AstNode, bool>? calls,
        ModuleAnalysis? analysis = null) =>
        CheckExhaustivenessCore(
            "entity", entity.Name, entity.TypeParams, entity.Fields, entity.Transitions, symbols,
            entity.Location, entered: entered, calls: calls, analysis: analysis);

    internal static IReadOnlyList<Diagnostic> CheckExhaustiveness(
        UnionDecl union, SymbolTable symbols, Func<AstNode, string?>? entered, Func<AstNode, bool>? calls,
        ModuleAnalysis? analysis = null) =>
        CheckExhaustivenessCore(
            "union", union.Name, union.TypeParams, [], union.Transitions, symbols,
            union.Location, hostUnion: union, entered: entered, calls: calls, analysis: analysis);

    private static IEnumerable<Diagnostic> RetiredSpellings(TransitionsBlock transitions)
    {
        foreach (var claim in transitions.Never.Where(n => n.RetiredKeyword))
        {
            yield return new Diagnostic(
                DiagnosticCodes.RetiredTransitionSpelling,
                $"`{Syntax.RetiredTransitionSpellings.Forbidden}` is now `never`: " +
                    $"write `never {(claim.SourceVariants.Count == 1 ? claim.SourceVariants[0] : "[" + string.Join(", ", claim.SourceVariants) + "]")} => {claim.TargetVariant}`, " +
                    "or `never ever` to rule out every route",
                DiagnosticSeverity.Error,
                claim.HeaderLocation ?? claim.Location);
        }

        foreach (var entry in transitions.Entries)
        {
            if (entry.EmptyParens)
            {
                yield return new Diagnostic(
                    DiagnosticCodes.RetiredTransitionSpelling,
                    $"Transition '{entry.Name}' takes no parameters, so it is written `{entry.Name}`, not `{entry.Name}()`",
                    DiagnosticSeverity.Error,
                    entry.Location);
            }

            foreach (var arrow in entry.Arrows.Where(a => a.EmptyWith))
            {
                yield return new Diagnostic(
                    DiagnosticCodes.RetiredTransitionSpelling,
                    $"An arrow of transition '{entry.Name}' writes an empty `with {{ }}`; an arrow that updates nothing writes no `with`",
                    DiagnosticSeverity.Error,
                    arrow.Location);
            }
        }

        foreach (var value in transitions.VerifyBlocks
                     .SelectMany(v => v.Assertions)
                     .Select(a => a.Expected.RejectsValue)
                     .OfType<AstNode>()
                     .Where(TransitionRejections.NamesRetiredInvalidState))
        {
            yield return new Diagnostic(
                DiagnosticCodes.RetiredTransitionSpelling,
                $"A transition row rejects `{Syntax.TrulicExpressionFormatter.Format(value)}`, which is no longer " +
                    "added to the error union; a transition refuses a state it lists no arrow from with " +
                    "the block's own `NotAllowed`",
                DiagnosticSeverity.Error,
                value.Location)
            {
                Help = "write `rejects NotAllowed`",
            };
        }
    }

    private static IEnumerable<Diagnostic> ClaimRowCalls(
        string declKind, string declName, TransitionsBlock transitions)
    {
        foreach (var row in transitions.ForallBlocks.SelectMany(block => block.Assertions))
        {
            if (row.Inputs is not [CallExpr { Target: IdentifierExpr target } call])
                continue;
            var named = transitions.Entries
                .Where(e => string.Equals(e.Name, target.Name, StringComparison.Ordinal))
                .ToList();
            if (named.Count == 0)
            {
                yield return new Diagnostic(
                    DiagnosticCodes.UndefinedSymbol,
                    $"`{target.Name}` names no transition of {declKind} '{declName}'",
                    DiagnosticSeverity.Error,
                    target.Location)
                {
                    Help = $"call one of: {string.Join(", ", transitions.Entries.Select(e => e.Name).Distinct())}",
                };
                continue;
            }
            if (RowArity(transitions, target.Name, call, capabilities: false) is { } wrong)
                yield return wrong;
        }
    }

    private static IEnumerable<Diagnostic> VerifyRowCalls(TransitionsBlock transitions)
    {
        foreach (var row in transitions.VerifyBlocks.SelectMany(block => block.Assertions))
        {
            if (row.TransitionHead() is not { Target: IdentifierExpr target } call)
                continue;
            if (RowArity(transitions, target.Name, call, capabilities: true) is { } wrong)
                yield return wrong;
        }
    }

    internal static Diagnostic? RowArity(TransitionsBlock transitions, string name, CallExpr call, bool capabilities)
    {
        var named = transitions.Entries
            .Where(e => string.Equals(e.Name, name, StringComparison.Ordinal))
            .ToList();
        if (named.Count == 0)
            return null;
        var passed = call.Arguments.Count(a => a is not FieldAssignment);
        var extra = capabilities ? transitions.Capabilities.Count : 0;
        static int Least(TransitionEntry entry) => (entry.IsCreation ? 0 : 1) + entry.Params.Count;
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
                ? Count(entry.Params.Count, "parameter")
                : entry.Params.Count == 0 ? "the state" : $"the state and {Count(entry.Params.Count, "parameter")}";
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

    private static Diagnostic? DecoratingChannel(
        string declKind, string declName, IReadOnlyList<FieldDecl> fields, TransitionsBlock transitions,
        IReadOnlyList<VariantDomain> errors, ModuleAnalysis analysis)
    {
        if (!transitions.Decorating || TransitionRejections.LentError(transitions, analysis) is not { } inherited)
            return null;
        var union = fields.FirstOrDefault(f => f.Name == transitions.TargetField)?.Type.Name ?? transitions.TargetField;
        foreach (var payload in TransitionRejections.RejectionPayloads(transitions))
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

    private static IEnumerable<string> ErrorNames(IReadOnlyList<VariantDomain> errors) =>
        errors.Select(error => errors.Count(other => other.Name == error.Name) > 1 && error.DeclaringModule is { } module
            ? $"{module}.{error.Name}"
            : error.Name);

    private static IEnumerable<Diagnostic> UnresolvedRejectionTargets(
        string declKind, string declName, TransitionsBlock transitions, SymbolTable symbols, ModuleAnalysis analysis)
    {
        foreach (var payload in TransitionRejections.RejectionPayloads(transitions))
        {
            if (TransitionRejections.ReadsAValue(payload, analysis.Typed))
                continue;
            IReadOnlyList<string>? parts = payload switch
            {
                CallExpr { Target: QualifiedIdentifierExpr q } => q.Parts,
                QualifiedIdentifierExpr q => q.Parts,
                ConstructExpr { Type.Name: var name } when name.Contains('.') => name.Split('.'),
                _ => null,
            };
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

    internal static IEnumerable<Diagnostic> CheckWrittenParameters(ModuleDecl module)
    {
        foreach (var block in module.Declarations.Select(TransitionOwnership.BlockOf).OfType<TransitionsBlock>())
        foreach (var entry in block.Entries)
        {
            var takesState = TransitionSurface.EntryArguments(entry, block.Capabilities)
                .Any(argument => argument.Kind == TransitionSurface.EntryArgumentKind.State);
            var seen = new HashSet<string>(StringComparer.Ordinal);
            foreach (var parameter in entry.Params)
            {
                var name = CSharpSpelling.EscapeCSharpIdentifier(parameter.Name);
                var code = DiagnosticCodes.DuplicateDeclaration;
                string taken;
                if (takesState && name == TransitionSurface.StateParameterName)
                {
                    code = DiagnosticCodes.ReservedTransitionReceiverParameter;
                    taken = $"its state as '{parameter.Name}'";
                }
                else if (!seen.Add(name))
                    taken = $"a parameter named '{parameter.Name}'";
                else if (block.Capabilities.FirstOrDefault(cap => CSharpSpelling.CapabilityReference(cap) == name) is { } capability)
                    taken = $"the capability '{capability}' as '{name}'";
                else
                    continue;

                yield return new Diagnostic(code, $"Transition '{entry.Name}' already takes {taken}. Rename this parameter.",
                    DiagnosticSeverity.Error, parameter.Location);
            }
        }
    }

    private static List<Diagnostic> CheckExhaustivenessCore(
        string declKind,
        string declName,
        IReadOnlyList<string> typeParams,
        IReadOnlyList<FieldDecl> fields,
        TransitionsBlock? transitions,
        SymbolTable symbols,
        SourceLocation declLocation,
        UnionDecl? hostUnion = null,
        Func<AstNode, string?>? entered = null,
        Func<AstNode, bool>? calls = null,
        ModuleAnalysis? analysis = null)
    {
        var diagnostics = new List<Diagnostic>();

        if (transitions is null)
            return diagnostics;
        analysis ??= symbols.BuildModuleAnalysis();

        diagnostics.AddRange(RetiredSpellings(transitions));
        diagnostics.AddRange(GeneratedMemberNames(declKind, declName, typeParams, transitions));
        diagnostics.AddRange(CommandUnionFieldNames(declKind, declName, typeParams, fields, transitions));
        diagnostics.AddRange(TransitionChains.Diagnose(declKind, declName, transitions));
        diagnostics.AddRange(ClaimRowCalls(declKind, declName, transitions));

        var errors = TransitionRejections.BlockErrors(transitions, analysis);
        if (errors.Count > 1)
        {
            diagnostics.Add(DecoratingChannel(declKind, declName, fields, transitions, errors, analysis)
                ?? new Diagnostic(
                    DiagnosticCodes.MixedTransitionRejectionUnions,
                    $"Transitions in {declKind} '{declName}' reject more than one error union " +
                    $"({string.Join(", ", ErrorNames(errors))}); a transition block must reject a single " +
                    "error union so its helpers share one typed error channel",
                    DiagnosticSeverity.Error,
                    transitions.Location));
        }

        diagnostics.AddRange(UnresolvedRejectionTargets(declKind, declName, transitions, symbols, analysis));
        diagnostics.AddRange(VerifyRowCalls(transitions));

        foreach (var unionName in TransitionRejections.WrittenOwnerNames(transitions, analysis))
        {
            var rejected = symbols.ResolveType(unionName, includeErrorTypes: true)?.Declaration;

            if (rejected is BuiltInMarker)
            {
                diagnostics.Add(new Diagnostic(
                    DiagnosticCodes.BuiltInTransitionRejectionType,
                    $"Transition in {declKind} '{declName}' rejects built-in error type '{unionName}'; " +
                    "a transition rejects a member of a declared error union — reject a declared error union instead",
                    DiagnosticSeverity.Error,
                    transitions.Location));
                continue;
            }

            if (rejected is not null and not ErrorDecl)
            {
                diagnostics.Add(new Diagnostic(
                    DiagnosticCodes.NonErrorTransitionRejectionType,
                    $"Transition in {declKind} '{declName}' rejects '{unionName}', which is not a " +
                    $"declared error union; a transition's rejection type must be an 'error' " +
                    $"declaration — declare '{unionName}' as an 'error'",
                    DiagnosticSeverity.Error,
                    transitions.Location));
                continue;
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
            diagnostics.AddRange(InitRecordFields(declKind, declName, fields, transitions, null, entered));
            diagnostics.AddRange(TransitionFacts.Diagnose(declKind, declName, typeParams, transitions, null, symbols, analysis));
            return diagnostics;
        }

        UnionDecl unionDecl;
        string stateSource;
        if (hostUnion is not null)
        {
            unionDecl = hostUnion;
            stateSource = $"the block governs union '{hostUnion.Name}'";
            diagnostics.AddRange(
                CapturedEmittedTypeNames(
                    declKind, declName, typeParams, hostUnion.Name, stateSource, transitions, declLocation, analysis));
            foreach (var entry in transitions.Entries.Concat(transitions.Handles.SelectMany(group => group.Facts)))
                foreach (var arrow in entry.Arrows)
                    foreach (var update in arrow.WithUpdates)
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
                     diagnostics, out stateSource, analysis) is { } fieldUnion)
        {
            unionDecl = fieldUnion;
        }
        else
        {
            return diagnostics;
        }

        var allVariants = new HashSet<string>(TransitionFacts.StatesOf(unionDecl));

        void CheckVariantDeclared(string variantName, SourceLocation location)
        {
            if (allVariants.Contains(variantName))
                return;
            diagnostics.Add(new Diagnostic(
                DiagnosticCodes.InvalidTransitionState,
                $"Transition in {declKind} '{declName}' references variant '{variantName}', " +
                $"which is not declared on union '{unionDecl.Name}'",
                DiagnosticSeverity.Error,
                location));
        }

        void CheckTargetOwner(AstNode target, string variantName)
        {
            if (!allVariants.Contains(variantName))
                return;

            var qualifier = Binding.ExpressionTypes.PatternUnionOwner(target, analysis);
            if (qualifier is null)
                return;
            var owner = DeclaredDomain(qualifier, symbols);
            if (owner is null
                || string.Equals(owner.Name, unionDecl.Name, StringComparison.Ordinal)
                || !owner.Declares(variantName))
            {
                return;
            }
            diagnostics.Add(new Diagnostic(
                DiagnosticCodes.InvalidTransitionState,
                $"Transition in {declKind} '{declName}' targets variant '{variantName}' qualified with " +
                $"union '{owner.Name}', but variant '{variantName}' must come from union " +
                $"'{unionDecl.Name}' — " +
                (transitions.TargetField is { } governed
                    ? $"the type of the governed field '{governed}'"
                    : "the union the block is declared on"),
                DiagnosticSeverity.Error,
                target.Location));
        }

        foreach (var transitionEntry in transitions.Entries.Concat(transitions.Handles.SelectMany(group => group.Facts)))
        {
            foreach (var arrow in transitionEntry.Arrows)
            {
                foreach (var source in arrow.SourceVariants)
                    CheckVariantDeclared(source, arrow.Location);

                // An inherited arrow's target is the union's, checked there.
                if (arrow.Inherited || arrow.TargetVariant is not { } target)
                    continue;
                if (entered?.Invoke(target) is not null)
                    continue;
                var targetName = ExtractPatternVariantName(target);
                if (targetName is not null && allVariants.Contains(targetName)
                    && target is CallExpr { Target: QualifiedIdentifierExpr head } && calls?.Invoke(target) == true)
                {
                    diagnostics.Add(new Diagnostic(
                        DiagnosticCodes.InvalidTransitionState,
                        $"Transition in {declKind} '{declName}' targets `{Syntax.TrulicExpressionFormatter.Format(target)}`, " +
                        $"a call of function '{string.Join(".", head.Parts)}', which builds no state of union " +
                        $"'{unionDecl.Name}' and enters none of its type cases",
                        DiagnosticSeverity.Error,
                        target.Location)
                    {
                        Help = $"build the state through its union, `{unionDecl.Name}.{targetName}(…)`, or bare, `{targetName}(…)`",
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
            foreach (var source in claim.SourceVariants)
                CheckVariantDeclared(source, claim.Location);
            CheckVariantDeclared(claim.TargetVariant, claim.Location);
        }
        if (transitions.InitState is { } init)
        {
            CheckVariantDeclared(init, transitions.InitLocation ?? transitions.Location);
            // A type case holds a value, which `init State` cannot name.
            if (unionDecl.TypeCases.Count > 0 && !unionDecl.Variants.Any(v => v.Name == init) && allVariants.Contains(init))
                diagnostics.Add(new Diagnostic(
                    DiagnosticCodes.InvalidTransitionState,
                    $"`init {init}` in {declKind} '{declName}' names the type case '{init}' of union '{unionDecl.Name}', " +
                        "which holds a value of its type that `init` cannot name",
                    DiagnosticSeverity.Error,
                    transitions.InitLocation ?? transitions.Location)
                {
                    Help = $"start in an inline case, or enter '{init}' with a creation arrow that gives its value: `Start(v: {init}): init => v`",
                });
        }
        diagnostics.AddRange(InitRecordFields(declKind, declName, fields, transitions, unionDecl, entered));
        diagnostics.AddRange(TransitionFacts.Diagnose(
            declKind, declName, typeParams, transitions, TransitionFacts.StatesOf(unionDecl), symbols, analysis));

        return diagnostics;
    }

    private static IEnumerable<Diagnostic> InitRecordFields(
        string declKind, string declName, IReadOnlyList<FieldDecl> fields, TransitionsBlock transitions,
        UnionDecl? stateUnion, Func<AstNode, string?>? entered)
    {
        if (transitions.InitRecord is not { } record)
            yield break;
        var location = transitions.InitLocation ?? transitions.Location;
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
        if (stateUnion is null || transitions.TargetField is not { } governed
            || record.FirstOrDefault(a => a.Path.Count == 1 && a.Path[0] == governed) is not { } start)
            yield break;
        var state = transitions.StartStateOf(entered);
        var named = start.Value is IdentifierExpr or QualifiedIdentifierExpr;
        var cases = named ? stateUnion.Variants.Select(v => v.Name) : TransitionFacts.StatesOf(stateUnion);
        if (state is null || (!named && !cases.Contains(state, StringComparer.Ordinal)))
            yield return new Diagnostic(
                DiagnosticCodes.InvalidTransitionState,
                $"`init` of the `transitions on {governed}` block of {declKind} '{declName}' sets '{governed}' to a value " +
                    $"that names no state of union '{stateUnion.Name}'; the governed field starts in a state",
                DiagnosticSeverity.Error,
                start.Value.Location)
            {
                Help = $"name a state: `{governed}: {(stateUnion.Variants is [var first, ..] ? first.Name : "State")}`",
            };
        else if (!cases.Contains(state, StringComparer.Ordinal))
            yield return new Diagnostic(
                DiagnosticCodes.InvalidTransitionState,
                $"Transition in {declKind} '{declName}' references variant '{state}', " +
                    $"which is not declared on union '{stateUnion.Name}'",
                DiagnosticSeverity.Error,
                start.Value.Location);
    }

    private static UnionDecl? GovernedFieldUnion(
        string declKind,
        string declName,
        IReadOnlyList<string> typeParams,
        IReadOnlyList<FieldDecl> fields,
        TransitionsBlock transitions,
        SymbolTable symbols,
        SourceLocation declLocation,
        List<Diagnostic> diagnostics,
        out string stateSource,
        ModuleAnalysis analysis)
    {
        stateSource = "";
        var targetField = fields
            .FirstOrDefault(f => f.Name == transitions.TargetField);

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

        stateSource = $"field '{targetField.Name}' is declared '{targetField.Type.Name}'";
        diagnostics.AddRange(
            CapturedEmittedTypeNames(
                declKind, declName, typeParams, targetField.Type.Name, stateSource, transitions, declLocation, analysis));

        var entry = symbols.ResolveType(targetField.Type.Name);
        if (entry?.Declaration is not UnionDecl fieldUnion)
        {
            if (entry is not null)
            {
                var viaAlias = ResolveThroughAliases(targetField.Type.Name, symbols);
                diagnostics.Add(new Diagnostic(
                    DiagnosticCodes.InvalidTransitionTargetField,
                    viaAlias is not null
                        ? $"Transitions in {declKind} '{declName}' target field '{transitions.TargetField}' " +
                          $"of type '{targetField.Type.Name}', which is an alias of union '{viaAlias.Name}'; " +
                          "transitions require the field to be declared with the union type directly"
                        : $"Transitions in {declKind} '{declName}' target field '{transitions.TargetField}' " +
                          $"of type '{targetField.Type.Name}', which is not a union; " +
                          "transitions require a union-typed field",
                    DiagnosticSeverity.Error,
                    transitions.Location));
            }
            return null;
        }
        return fieldUnion;
    }

    internal static UnionDecl? ResolveThroughAliases(
        string typeName, SymbolTable symbols, IReadOnlyDictionary<string, SymbolTable>? tables = null)
    {
        var step = ScopedStep<UnionDecl>(symbols, (entry, _) => entry.Declaration as UnionDecl, AliasContext.Empty);
        return VariantDomains.ResolveThroughAliases<UnionDecl>(
            typeName,
            consumingModule: symbols.ModuleName,
            stepAtHome: name => step(name, null),
            stepInDeclaringModule: (name, scopeModule) =>
                tables is not null && tables.TryGetValue(scopeModule, out var declaring)
                    ? ScopedStep<UnionDecl>(declaring, (entry, _) => entry.Declaration as UnionDecl, AliasContext.Empty)(name, null)
                    : step(name, scopeModule),
            out _);
    }

    private static IEnumerable<Diagnostic> CapturedEmittedTypeNames(
        string declKind,
        string declName,
        IReadOnlyList<string> typeParams,
        string stateUnion,
        string stateSource,
        TransitionsBlock transitions,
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
            var unrenamedSomewhere = transitions.Entries
                .Any(e => !e.Params.Any(p => string.Equals(p.Name, typeParam, StringComparison.Ordinal)));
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

    private static IEnumerable<Diagnostic> GeneratedMemberNames(
        string declKind, string declName, IReadOnlyList<string> typeParams, TransitionsBlock transitions)
    {
        var generated = Lowering.TransitionSurface.EmittedBlockMembers(declName, typeParams, transitions);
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
        string declKind, string declName, IReadOnlyList<string> typeParams,
        IReadOnlyList<FieldDecl> fields, TransitionsBlock transitions)
    {
        if (!TransitionOwnership.GeneratesCommands(transitions, typeParams))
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

    private static IEnumerable<(TransitionEntry Entry, ParamDecl Param, string Where)> CapturingParameters(
        Dictionary<string, string> spelled,
        IReadOnlyList<string> typeParams,
        TransitionsBlock transitions)
    {
        foreach (var entry in transitions.Entries)
            foreach (var p in entry.Params)
            {
                if (spelled.TryGetValue(p.Name, out var where) && !IsColorColor(p, typeParams))
                    yield return (entry, p, where);
            }
    }

    internal static IReadOnlyCollection<ParamDecl> CapturingParameters(ModuleDecl module, ModuleAnalysis analysis)
    {
        var captured = new List<ParamDecl>();
        foreach (var decl in module.Declarations)
        {
            var (typeParams, fields, transitions) = decl switch
            {
                ShapeDecl shape => (shape.TypeParams, shape.Fields, shape.Transitions),
                EntityDecl entity => (entity.TypeParams, entity.Fields, entity.Transitions),
                UnionDecl union => (union.TypeParams, (IReadOnlyList<FieldDecl>)[], union.Transitions),
                _ => ((IReadOnlyList<string>)[], (IReadOnlyList<FieldDecl>)[], (TransitionsBlock?)null),
            };
            if (transitions is null)
                continue;
            string stateUnion;
            if (decl is UnionDecl host)
                stateUnion = host.Name;
            else if (fields.FirstOrDefault(f => f.Name == transitions.TargetField) is { } targetField)
                stateUnion = targetField.Type.Name;
            else
                continue;
            var spelled = new Dictionary<string, string>(StringComparer.Ordinal) { [stateUnion] = "" };
            foreach (var channel in TransitionRejections.BlockErrors(transitions, analysis).Take(1))
                spelled[channel.Name] = "";
            captured.AddRange(CapturingParameters(spelled, typeParams, transitions).Select(c => c.Param));
        }
        return captured;
    }

    private static bool IsColorColor(ParamDecl p, IReadOnlyList<string> typeParams) =>
        string.Equals(p.Type.Name, p.Name, StringComparison.Ordinal)
        && p.Type.TypeArgs.Count == 0
        && !typeParams.Contains(p.Name, StringComparer.Ordinal);

    public static Diagnostic RetiredProjection(ProjectionDecl projection, ModuleDecl module)
    {
        var shape = module.Declarations.OfType<ShapeDecl>()
            .FirstOrDefault(s => string.Equals(s.Name, projection.Name, StringComparison.Ordinal));
        return new Diagnostic(
            DiagnosticCodes.RetiredTransitionSpelling,
            $"`{Syntax.RetiredTransitionSpellings.Projection}` is retired: a read model is a shape's `transitions` block " +
                $"that takes the facts of `{projection.EventUnion.Format()}`",
            DiagnosticSeverity.Error,
            projection.Location)
        {
            Help = shape is null
                ? $"declare `shape {projection.Name}` with a `transitions` block that handles the union"
                : shape.Transitions is null
                    ? $"add a `transitions` block to `shape {projection.Name}` that handles the union"
                    : $"`shape {projection.Name}` already has a `transitions` block: move its facts into that block's `{projection.EventUnion.Format()}` group by hand",
        };
    }

    internal static IReadOnlyList<Diagnostic> CheckTableExhaustiveness(
        FunctionDecl func, ModuleAnalysis analysis)
    {
        var diagnostics = new List<Diagnostic>();
        foreach (var root in FunctionCodeRoots(func))
            CheckTablesIn(root, diagnostics, analysis);
        foreach (var row in ExpressionRootEnumerator.EmittedSpecificationRoots(func))
            foreach (var table in FindTables(row.Node))
                CheckUnreachableRows(table, diagnostics, analysis);
        return diagnostics;
    }

    internal static IReadOnlyList<Diagnostic> CheckTableExhaustiveness(
        IReadOnlyList<CheckClause> checks, ModuleAnalysis analysis)
    {
        var diagnostics = new List<Diagnostic>();
        foreach (var root in CheckClauseRoots(checks))
            CheckTablesIn(root, diagnostics, analysis);
        return diagnostics;
    }

    private static IEnumerable<AstNode> FunctionCodeRoots(FunctionDecl func)
    {
        if (func.Body is not null)
            yield return func.Body;
        foreach (var root in CheckClauseRoots(func.Checks))
            yield return root;
    }

    private static IEnumerable<AstNode> CheckClauseRoots(IReadOnlyList<CheckClause> checks)
    {
        foreach (var check in checks)
        {
            yield return check.Condition;
            yield return check.RejectsExpr;
        }
    }

    private static void CheckTablesIn(AstNode root, List<Diagnostic> diagnostics, ModuleAnalysis analysis)
    {
        foreach (var table in FindTables(root))
            CheckTable(table, diagnostics, analysis);
    }

    private static void CheckTable(TableExpr table, List<Diagnostic> diagnostics, ModuleAnalysis analysis)
    {
        var inputCount = table.InputVars.Count;
        var closingRow = CheckUnreachableRows(table, diagnostics, analysis);

        var isBooleanDomain = DetectBooleanDomain(table, inputCount);
        if (isBooleanDomain)
        {
            CheckBooleanExhaustiveness(table, inputCount, diagnostics);
        }
        else if (closingRow < 0)
        {
            // For non-boolean domains the rows do not close, warn
            var hasComparisonPattern = table.Rows.Any(r =>
                r.Patterns.Any(p => p is BinaryExpr { Left: IdentifierExpr { Name: "_" } }));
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

    private static int CheckUnreachableRows(TableExpr table, List<Diagnostic> diagnostics, ModuleAnalysis analysis)
    {
        var closingRow = MatchArmSubsumption.ClosingRowIndex(table, analysis);
        if (closingRow < 0 || closingRow >= table.Rows.Count - 1)
            return closingRow;

        var reason = MatchArmSubsumption.RowMatchesEveryValue(table, closingRow, analysis)
            ? $"row {closingRow + 1} matches all cases"
            : $"rows 1-{closingRow + 1} cover every case";
        for (var i = closingRow + 1; i < table.Rows.Count; i++)
        {
            diagnostics.Add(new Diagnostic(
                DiagnosticCodes.UnreachableTableRow,
                $"Table row {i + 1} is unreachable because {reason}",
                DiagnosticSeverity.Warning,
                table.Rows[i].Location));
        }
        return closingRow;
    }

    private static bool DetectBooleanDomain(TableExpr table, int inputCount)
    {
        if (table.Rows.Count == 0) return false;

        // All non-wildcard patterns must be boolean literals for this to be a boolean domain
        var hasAnyBooleanPattern = false;
        foreach (var row in table.Rows)
        {
            foreach (var pattern in row.Patterns)
            {
                if (CoversEveryValue(pattern))
                    continue;

                if (pattern is LiteralExpr { Kind: LiteralKind.Boolean })
                {
                    hasAnyBooleanPattern = true;
                }
                else
                {
                    // Non-wildcard, non-boolean pattern → not a boolean domain
                    return false;
                }
            }
        }
        return hasAnyBooleanPattern;
    }

    private static void CheckBooleanExhaustiveness(TableExpr table, int inputCount, List<Diagnostic> diagnostics)
    {
        // Guard against overflow: 1 << n is only valid for n < 31
        if (inputCount > 20) return;

        // Generate all possible boolean combinations
        var totalCombinations = 1 << inputCount;
        var covered = new HashSet<string>();

        foreach (var row in table.Rows)
        {
            if (row.Patterns.All(CoversEveryValue))
            {
                // Wildcard covers everything
                return;
            }

            var combo = string.Join(",", row.Patterns.Select(p =>
            {
                if (CoversEveryValue(p)) return "*";
                if (p is LiteralExpr { Kind: LiteralKind.Boolean } lit)
                    return lit.RawValue;
                return "?";
            }));

            // Expand wildcards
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

    public static IReadOnlyList<Diagnostic> CheckGovernedFieldWrites(
        ModuleDecl module, SymbolTable symbols, IReadOnlyList<ModuleDecl>? allModules = null) =>
        CheckGovernedFieldWrites(
            module,
            symbols,
            allModules is null
                ? symbols.BuildModuleAnalysis()
                : ModuleAnalysis.Build(module, allModules));

    internal static IReadOnlyList<Diagnostic> CheckGovernedFieldWrites(
        ModuleDecl module, SymbolTable symbols, ModuleAnalysis analysis)
    {
        var diagnostics = new List<Diagnostic>();
        foreach (var root in CodeRootEnumerator.Enumerate(module, analysis.BuiltOver))
            CollectGovernedWrites(root, diagnostics, analysis);
        return diagnostics;
    }

    public static IReadOnlyList<Diagnostic> CheckGovernedFieldWrites(
        FunctionDecl function, SymbolTable symbols) =>
        CheckGovernedFieldWrites(function, symbols, symbols.BuildModuleAnalysis());

    internal static IReadOnlyList<Diagnostic> CheckGovernedFieldWrites(
        FunctionDecl function, SymbolTable symbols, ModuleAnalysis analysis) =>
        CheckGovernedFieldWrites(analysis, CodeRootEnumerator.Enumerate(analysis.Module, function, analysis.BuiltOver));

    public static IReadOnlyList<Diagnostic> CheckGovernedFieldWrites(
        TypeAliasDecl alias, SymbolTable symbols) =>
        CheckGovernedFieldWrites(alias, symbols, symbols.BuildModuleAnalysis());

    internal static IReadOnlyList<Diagnostic> CheckGovernedFieldWrites(
        TypeAliasDecl alias, SymbolTable symbols, ModuleAnalysis analysis) =>
        CheckGovernedFieldWrites(analysis, CodeRootEnumerator.Enumerate(analysis.Module, alias, analysis.BuiltOver));

    public static IReadOnlyList<Diagnostic> CheckGovernedFieldWrites(
        ShapeDecl shape, SymbolTable symbols) =>
        CheckGovernedFieldWrites(shape, symbols, symbols.BuildModuleAnalysis());

    internal static IReadOnlyList<Diagnostic> CheckGovernedFieldWrites(
        ShapeDecl shape, SymbolTable symbols, ModuleAnalysis analysis) =>
        CheckGovernedFieldWrites(analysis, CodeRootEnumerator.Enumerate(analysis.Module, shape, analysis.BuiltOver));

    public static IReadOnlyList<Diagnostic> CheckGovernedFieldWrites(
        EntityDecl entity, SymbolTable symbols) =>
        CheckGovernedFieldWrites(entity, symbols, symbols.BuildModuleAnalysis());

    internal static IReadOnlyList<Diagnostic> CheckGovernedFieldWrites(
        EntityDecl entity, SymbolTable symbols, ModuleAnalysis analysis) =>
        CheckGovernedFieldWrites(analysis, CodeRootEnumerator.Enumerate(analysis.Module, entity, analysis.BuiltOver));

    private static List<Diagnostic> CheckGovernedFieldWrites(
        ModuleAnalysis analysis,
        IEnumerable<CodeRoot> roots)
    {
        var diagnostics = new List<Diagnostic>();
        foreach (var root in roots)
            CollectGovernedWrites(root, diagnostics, analysis);
        return diagnostics;
    }

    private static void CollectGovernedWrites(
        CodeRoot root,
        List<Diagnostic> diagnostics,
        ModuleAnalysis analysis)
    {
        foreach (var site in BoundSites.Collect(
                     root, analysis, candidate => candidate is WithExpr))
        {
            var update = (WithExpr)site.Node;
            var baseType = ExpressionTypes.Read(
                update.Base, site.Scope, site.Types, site.BoundTypes, analysis, site.Binders);
            if (baseType is null) continue;
            foreach (var assignment in update.Assignments)
                CheckGovernedAssignment(baseType, assignment, analysis, diagnostics);
        }
    }

    private static void CheckGovernedAssignment(
        BoundType baseType,
        AstNode assignment,
        ModuleAnalysis analysis,
        List<Diagnostic> diagnostics)
    {
        if (AssignmentPath(assignment) is not { } path) return;
        var (segments, location) = path;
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

    private static (IReadOnlyList<(string Field, bool Indexed)> Segments, SourceLocation Location)?
        AssignmentPath(AstNode assignment) => assignment switch
        {
            FieldAssignment field =>
                (field.Path.Select(segment => (segment, false)).ToList(), field.Location),
            IndexedFieldAssignment indexed =>
                (indexed.Segments.Select(segment =>
                    (segment.FieldName, segment.Index is not null)).ToList(), indexed.Location),
            _ => null,
        };

    private static void AddGovernedDiagnostic(
        (string DeclKind, string DeclName, bool WholeRecord) governed,
        string field,
        SourceLocation location,
        List<Diagnostic> diagnostics)
    {
        var (declKind, declName, wholeRecord) = governed;
        diagnostics.Add(new Diagnostic(
            DiagnosticCodes.TransitionGovernedFieldWrite,
            $"Field '{field}' of {declKind} '{declName}' is governed by its " +
            (wholeRecord ? "'transitions' block, which governs the whole record," : $"'transitions on {field}' block") +
            " and cannot be assigned in a 'with' update; " +
            "state changes must go through a declared transition — only construction " +
            $"('{declName} {{ … }}') may set the initial state",
            DiagnosticSeverity.Error,
            location));
    }

    private static (string DeclKind, string DeclName, bool WholeRecord)? GovernedBy(
        BoundType type, string fieldName, ModuleAnalysis analysis)
    {
        static bool Governs(TransitionsBlock? block, string field) =>
            block is not null && (block.WholeRecord || block.TargetField == field);
        return analysis.ResolvedDeclarationOf(type)?.Declaration switch
        {
            ShapeDecl shape when Governs(shape.Transitions, fieldName) =>
                ("shape", shape.Name, shape.Transitions!.WholeRecord),
            EntityDecl entity when Governs(entity.Transitions, fieldName) =>
                ("entity", entity.Name, entity.Transitions!.WholeRecord),
            _ => null,
        };
    }

    public static IReadOnlyList<Diagnostic> CheckMatchExhaustiveness(
        ModuleDecl module, SymbolTable symbols, IReadOnlyList<ModuleDecl>? allModules = null)
        => CheckMatchExhaustiveness(
            module, symbols, allModules,
            ModuleAnalysis.Build(module, allModules ?? [module]));

    internal static IReadOnlyList<Diagnostic> CheckMatchExhaustiveness(
        ModuleDecl module, SymbolTable symbols, IReadOnlyList<ModuleDecl>? allModules,
        ModuleAnalysis analysis)
    {
        if (module is null) throw new System.ArgumentNullException(nameof(module));

        var diagnostics = new List<Diagnostic>();
        var context = allModules is null
            ? AliasContext.Empty
            : new AliasContext(analysis.ModuleLookup, module.Name, analysis.VariantInjectionScope());

        var roots = Binding.ExpressionRootEnumerator.EmittedRoots(module, analysis.BuiltOver).ToList();
        if (roots.Count == 0) return diagnostics;

        var proofRoots = Binding.CodeRootEnumerator.Enumerate(module, analysis.BuiltOver)
            .ToDictionary(r => (AstNode)r.Node, RejectionSites.ReferenceComparer<AstNode>.Instance);
        foreach (var root in roots)
        {
            var sites = Binding.BoundSites.Collect(root, analysis, static n => n is MatchExpr);
            if (sites.Count == 0)
            {
                continue;
            }

            var binderSites = new Dictionary<MatchExpr, Binding.BoundSite>(
                MatchReferenceComparer.Instance);
            foreach (var site in sites)
                binderSites[(MatchExpr)site.Node] = site;

            CheckMatchesIn(
                sites[0].Root, root.Scope, symbols, diagnostics, context, analysis, binderSites,
                proofRoots.TryGetValue(root.Node, out var proofRoot) ? proofRoot : null);
        }
        return diagnostics;
    }

    internal static IReadOnlyList<Diagnostic> CheckTableCellTyping(
        ModuleDecl module, SymbolTable symbols, IReadOnlyList<ModuleDecl>? allModules,
        ModuleAnalysis analysis)
    {
        if (module is null) throw new System.ArgumentNullException(nameof(module));

        var diagnostics = new List<Diagnostic>();
        var context = allModules is null
            ? AliasContext.Empty
            : new AliasContext(analysis.ModuleLookup, module.Name, analysis.VariantInjectionScope());

        foreach (var root in Binding.ExpressionRootEnumerator.EmittedRoots(module, analysis.BuiltOver))
            foreach (var site in Binding.BoundSites.Collect(
                         root, analysis, static n => n is TableExpr))
                CheckTableCells((TableExpr)site.Node, site, symbols, analysis, diagnostics, context);
        return diagnostics;
    }

    private static void CheckTableCells(
        TableExpr table,
        Binding.BoundSite site,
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
        var columns = new (SubjectDomain? Domain, string Text)[table.InputVars.Count];
        for (var col = 0; col < columns.Length; col++)
        {
            var input = table.InputVars[col];
            columns[col] = (
                DomainAtBinderSite(input, null, symbols, analysis, site, context),
                DescribeSubject(
                    Binding.ExpressionTypes.PeelValueAccess(input, site.Scope, analysis)));
        }

        for (var row = 0; row < table.Rows.Count; row++)
        {
            var patterns = table.Rows[row].Patterns;
            var width = System.Math.Min(patterns.Count, columns.Length);
            for (var col = 0; col < width; col++)
                ReportLiteralPatternTyping(
                    patterns[col], columns[col].Domain, columns[col].Text,
                    new PatternPosition($"Table row {row + 1}, column {col + 1}", "row"),
                    analysis, symbols, context, diagnostics);
        }
    }

    public static IReadOnlyList<Diagnostic> CheckMatchExhaustiveness(
        FunctionDecl func, SymbolTable symbols)
    {
        var diagnostics = new List<Diagnostic>();
        var paramTypes = FieldScope(func.Params.Select(p => (p.Name, p.Type.Name)));
        foreach (var root in FunctionCodeRoots(func))
            CheckMatchesIn(root, paramTypes, symbols, diagnostics, AliasContext.Empty);
        return diagnostics;
    }

    public static IReadOnlyList<Diagnostic> CheckMatchExhaustiveness(
        IReadOnlyList<CheckClause> checks, IReadOnlyList<FieldDecl> fields, SymbolTable symbols)
    {
        var diagnostics = new List<Diagnostic>();
        var fieldTypes = FieldScope(fields.Select(f => (f.Name, f.Type.Name)));
        foreach (var root in CheckClauseRoots(checks))
            CheckMatchesIn(root, fieldTypes, symbols, diagnostics, AliasContext.Empty);
        return diagnostics;
    }

    private static void CheckMatchesIn(
        AstNode root,
        IReadOnlyDictionary<string, string> paramTypes,
        SymbolTable symbols,
        List<Diagnostic> diagnostics,
        AliasContext context,
        ModuleAnalysis? analysis = null,
        Dictionary<MatchExpr, Binding.BoundSite>? binderSites = null,
        Binding.CodeRoot? proofRoot = null)
    {
        foreach (var (match, inLambdaBody) in FindMatches(root))
        {
            Binding.BoundSite? binderSite = null;
            if (binderSites is not null && binderSites.TryGetValue(match, out var found))
                binderSite = found;
            CheckMatch(match, paramTypes, symbols, diagnostics, context, analysis, binderSite, inLambdaBody, proofRoot);
        }
    }

    private static bool LeftToGuardCoverProof(
        MatchExpr match, Binding.BoundSite site, ModuleAnalysis analysis, Binding.CodeRoot root)
    {
        var arms = MatchArmSubsumption.GuardCoverArms(match, analysis).ToList();
        var candidate = arms.Any(arm => arm.Guard is not null)
            || arms.All(arm => arm.Guard is null
                && ExpressionTypes.CaseOf(arm.Pattern) is LiteralExpr
                    { Kind: LiteralKind.Integer or LiteralKind.Decimal });
        return candidate
           && root.InitialGuards.Count == 0
           && MatchArmSubsumption.GuardCoverSubjectOf(match, site, analysis) is { } subject
           && MatchArmSubsumption.GuardCoverOwns(match, subject, analysis)
           && MatchArmSubsumption.GuardCoverContextDecline(match, subject, site, root.ContextName, analysis) is null
           && MatchArmSubsumption.GuardCoverFormDecline(match, subject, site, analysis) is null;
    }

    private sealed class MatchReferenceComparer : IEqualityComparer<MatchExpr>
    {
        public static readonly MatchReferenceComparer Instance = new();

        public bool Equals(MatchExpr? x, MatchExpr? y) => ReferenceEquals(x, y);

        public int GetHashCode(MatchExpr obj) =>
            System.Runtime.CompilerServices.RuntimeHelpers.GetHashCode(obj);
    }

    private static Dictionary<string, string> FieldScope(IEnumerable<(string Name, string TypeName)> bindings)
    {
        var scope = new Dictionary<string, string>(StringComparer.Ordinal);
        foreach (var (name, typeName) in bindings)
            if (!scope.ContainsKey(name))
                scope[name] = typeName;
        return scope;
    }

    private static void CheckMatch(
        MatchExpr match,
        IReadOnlyDictionary<string, string> paramTypes,
        SymbolTable symbols,
        List<Diagnostic> diagnostics,
        AliasContext context,
        ModuleAnalysis? analysis,
        Binding.BoundSite? binderSite,
        bool inLambdaBody,
        Binding.CodeRoot? proofRoot)
    {
        if (RejectionSites.HandlingOf(match) is { } handling)
        {
            CheckHandlingMatch(match, handling, symbols, diagnostics, context, analysis);
            return;
        }

        if (inLambdaBody && binderSite is null)
        {
            CheckArmReachability(match, diagnostics, analysis);
            CheckLiteralPatternTyping(match, () => null, analysis, symbols, context, diagnostics);
            return;
        }

        // In a lambda body the binder's scope is the one in force.
        var scope = inLambdaBody ? binderSite!.Value.Scope : paramTypes;
        var diagnosticsBefore = diagnostics.Count;
        var leftToProof = proofRoot is { } root
                          && binderSite is { } site
                          && analysis is not null
                          && LeftToGuardCoverProof(match, site, analysis, root);
        var domain = CheckMatchRules(
            match, scope, symbols, diagnostics, context, analysis, binderSite, leftToProof);
        if (!leftToProof && !match.Arms.Any(arm => RefusesAHead(arm.Pattern, analysis)))
            CheckUnclosedOpenDomainMatch(match, domain, diagnostics, diagnosticsBefore, analysis);
    }

    private static bool RefusesAHead(AstNode pattern, ModuleAnalysis? analysis) =>
        analysis is not null
        && (pattern is ConstructExpr construct && analysis.Typed.HoleAt(construct.Type) is not null
            || AstWalk.Children(pattern).Any(child => RefusesAHead(child, analysis)));

    private static void CheckHandlingMatch(
        MatchExpr match,
        RejectionHandling handling,
        SymbolTable symbols,
        List<Diagnostic> diagnostics,
        AliasContext context,
        ModuleAnalysis? analysis)
    {
        CheckMatchReachability(match, diagnostics, analysis);
        var wildcardIndex = MatchArmSubsumption.ClosingArmIndexFor(match, analysis);
        var valueIndex = MatchArmSubsumption.ValueClosingArmIndex(match);
        if (valueIndex >= 0)
        {
            for (var i = valueIndex + 1; i < match.Arms.Count; i++)
            {
                if (wildcardIndex >= 0 && i > wildcardIndex) break;
                if (!RejectionSites.IsValueArm(handling, match.Arms[i].Pattern, analysis)) continue;
                diagnostics.Add(new Diagnostic(
                    DiagnosticCodes.UnreachableMatchArm,
                    RejectionSites.ValueBinding(handling, match.Arms[valueIndex].Pattern) is not null
                        ? $"Match arm {i + 1} is unreachable because arm {valueIndex + 1} binds the success value of "
                          + $"'{DescribeSubject(match.Subject)}', so it matches every value the call returns"
                        : $"Match arm {i + 1} is unreachable because the `true` and `false` arms before it "
                          + $"cover every success value of '{DescribeSubject(match.Subject)}'",
                    DiagnosticSeverity.Warning,
                    match.Arms[i].Location));
            }
        }
        CheckDuplicateVariantArms(
            match, diagnostics, pattern => !RejectionSites.IsValueArm(handling, pattern, analysis),
            pattern => RejectionSites.KindKey(handling, pattern), analysis);
        CheckLiteralPatternCollisions(match, diagnostics, analysis);

        var union = handling.Owners is null
            ? BoundVariantDomain(handling.Errors.Name, handling.ErrorsModule, symbols, context)
            : analysis?.ErrorDomainOf(handling);
        var kinds = union is null
            ? null
            : SubjectDomain.Union(union.Name, handling.Kinds, handling.ErrorsModule);
        var value = analysis?.BindType(handling.Success) is { } bound
            ? DomainOfBoundType(bound, analysis, symbols, context)
            : null;
        var subjectText = DescribeSubject(match.Subject);
        foreach (var (arm, i) in analysis is null
                     ? MatchArmSubsumption.LiveArms(match)
                     : MatchArmSubsumption.LiveArms(match, analysis))
        {
            if (ExpressionTypes.IsWildcard(arm.Pattern)) continue;
            ReportLiteralPatternTyping(
                arm.Pattern,
                RejectionSites.IsValueArm(handling, arm.Pattern, analysis) ? value : kinds,
                subjectText,
                new PatternPosition($"Match arm {i + 1}", "arm"),
                analysis, symbols, context, diagnostics);
        }

        if (wildcardIndex >= 0 || union is null)
            return;

        var kindArms = match with
        {
            Arms = match.Arms.Where(arm => !RejectionSites.IsValueArm(handling, arm.Pattern, analysis)).ToList(),
        };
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
                Help = PartialCoverageHelp(match, kind),
            });
        }
        var everySuccess = valueIndex >= 0
            || CoversHandlingSuccessValue(match, handling, value, symbols, context, analysis);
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
        foreach (var (arm, index) in match.Arms.Select((arm, index) => (arm, index)))
        {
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

    private static bool CoversHandlingSuccessValue(
        MatchExpr match,
        RejectionHandling handling,
        SubjectDomain? value,
        SymbolTable symbols,
        AliasContext context,
        ModuleAnalysis? analysis)
    {
        var valueArms = match with
        {
            Arms = match.Arms.Where(arm => RejectionSites.IsValueArm(handling, arm.Pattern, analysis)).ToList(),
        };
        if (value?.Coverage is { Kind: MatchArmSubsumption.CoverageKind.Option } option)
            return MatchArmSubsumption.ClosedByUnguardedArms(
                valueArms, null, subjectIsBoolean: false, subjectDomain: option, analysis: analysis);

        if (value?.UnionName is not { } name
            || BoundVariantDomain(name, value.UnionDeclaringModule, symbols, context)
                is not { IsEnum: false, IsError: false, EffectiveVariants.Count: > 0 } union)
            return false;

        var covered = CoveredUnionVariants(valueArms, union, PayloadDomains(() => union, () => value), analysis);
        return union.EffectiveVariants.All(variant => covered.Contains(variant.Name));
    }

    private static void CheckArmReachability(
        MatchExpr match, List<Diagnostic> diagnostics, ModuleAnalysis? analysis)
    {
        CheckMatchReachability(match, diagnostics, analysis);
        CheckDuplicateVariantArms(match, diagnostics, analysis: analysis);
        CheckLiteralPatternCollisions(match, diagnostics, analysis);
    }

    private static Func<SubjectDomain?> CheckMatchRules(
        MatchExpr match,
        IReadOnlyDictionary<string, string> paramTypes,
        SymbolTable symbols,
        List<Diagnostic> diagnostics,
        AliasContext context,
        ModuleAnalysis? analysis,
        Binding.BoundSite? binderSite,
        bool leftToProof)
    {
        CheckArmReachability(match, diagnostics, analysis);

        var hasUnguardedWildcard = MatchArmSubsumption.ClosedByUnguardedArms(
            match, subjectVariants: null, subjectIsBoolean: false, analysis: analysis);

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
                domain = ResolveSubjectDomain(
                    match, subject, paramTypes, symbols, context, analysis, binderSite);
            }
            return domain;
        }

        if (!hasUnguardedWildcard && HasComparisonPattern(match))
        {
            var comparisonDomain = Domain();
            if (comparisonDomain is null || !MatchArmSubsumption.ClosedByUnguardedArms(
                    match, comparisonDomain.VariantNames, comparisonDomain.IsBoolean,
                    subjectDomain: comparisonDomain.Coverage, analysis: analysis))
            {
                diagnostics.Add(new Diagnostic(
                    DiagnosticCodes.NonExhaustiveMatch,
                    "Match with comparison patterns should include an unguarded wildcard (_) catch-all arm",
                    DiagnosticSeverity.Warning,
                    match.Location));
            }
        }

        var modeledSubject = binderSite is { } ownedSite
                             && analysis is not null
                             && ModeledSubjectOf(match.Subject, ownedSite, analysis);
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
                    Help = PartialCoverageHelp(match, variant.Name),
                });
            }
        }

        return Domain;
    }

    private static HashSet<string> CoveredUnionVariants(
        MatchExpr match,
        VariantDomain union,
        MatchArmSubsumption.PayloadResolver payloadOf,
        ModuleAnalysis? analysis)
    {
        var coveredVariants = new HashSet<string>(
            MatchArmSubsumption.CoveredVariants(match, payloadOf, analysis).Select(union.CaseName), StringComparer.Ordinal);
        foreach (var arm in match.Arms)
            if (arm.Guard is null && RefusesAHead(arm.Pattern, analysis)
                && MatchArmSubsumption.VariantName(arm.Pattern) is { } named)
                coveredVariants.Add(union.CaseName(named));

        return coveredVariants;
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

    private static bool ModeledSubjectOf(
        AstNode subject,
        Binding.BoundSite site,
        ModuleAnalysis analysis)
    {
        var current = Binding.ExpressionTypes.PeelValueAccess(subject, site.Scope, analysis);
        var seen = new HashSet<string>(StringComparer.Ordinal);
        while (current is IdentifierExpr id
               && seen.Add(id.Name)
               && site.BindingInitializers.TryGetValue(id.Name, out var initializer))
        {
            current = Binding.ExpressionTypes.PeelValueAccess(initializer, site.Scope, analysis);
        }
        return Binding.ExpressionTypes.OwnsBoundResult(current, site.Scope);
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

            var domains = new MatchArmSubsumption.CoverageField[fields.Count];
            for (var i = 0; i < fields.Count; i++)
                domains[i] = new MatchArmSubsumption.CoverageField(
                    fields[i].Name, DomainOfFieldType(fields[i].Type));
            return domains;
        };

    private static VariantDomain? BoundVariantDomain(
        string name, string? declaringModule, SymbolTable symbols, AliasContext context)
    {
        if (declaringModule is { Length: > 0 } owner
            && context.ModuleLookup is not null
            && context.ModuleLookup.TryGetValue(owner, out var module)
            && module.Declarations.FirstOrDefault(d =>
                (d is UnionDecl u && string.Equals(u.Name, name, StringComparison.Ordinal))
                || (d is EnumDecl en && string.Equals(en.Name, name, StringComparison.Ordinal))
                || (d is ErrorDecl e && string.Equals(e.Name, name, StringComparison.Ordinal)))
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

    private static MatchArmSubsumption.CoverageDomain DomainOfFieldType(TypeRef type) =>
        type.Name switch
        {
            "Option" => new MatchArmSubsumption.CoverageDomain(
                MatchArmSubsumption.CoverageKind.Option,
                Payload: MatchArmSubsumption.CoverageDomain.Open),
            "Boolean" => MatchArmSubsumption.CoverageDomain.Boolean,
            "Integer" => MatchArmSubsumption.CoverageDomain.Integer,
            "Decimal" => MatchArmSubsumption.CoverageDomain.Decimal,
            "Rational" => MatchArmSubsumption.CoverageDomain.Rational,
            _ when ScalarMemberPatterns.IsScalar(type.Name) =>
                MatchArmSubsumption.CoverageDomain.OpenScalar(type.Name),
            _ => MatchArmSubsumption.CoverageDomain.Open,
        };

    private static string CoveredUnionLabel(VariantDomain union, ModuleAnalysis? analysis) =>
        union.DeclaringModule is { } declaring
        && analysis?.DeclaringModuleOfTypeName(union.Name) is { } here
        && !string.Equals(here, declaring, StringComparison.Ordinal)
            ? $"{declaring}.{union.Name}"
            : union.Name;

    private static string PartialCoverageHelp(MatchExpr match, string variantName)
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

    private static void CheckGuardedArmTotality(
        MatchExpr match,
        Func<SubjectDomain?> resolveDomain,
        MatchArmSubsumption.PayloadResolver? payloadOf,
        List<Diagnostic> diagnostics,
        ModuleAnalysis? analysis)
    {
        var guardedArms = match.Arms
            .Select((arm, index) => (Arm: arm, Index: index))
            .Where(a => a.Arm.Guard is not null)
            .ToList();
        if (guardedArms.Count == 0)
            return;

        if (MatchArmSubsumption.ClosedByUnguardedArms(
                match, null, subjectIsBoolean: false, analysis: analysis))
            return;

        var domain = resolveDomain();
        if (domain is null)
            return;

        if (MatchArmSubsumption.ClosedByUnguardedArms(
                match, domain.VariantNames, domain.IsBoolean, payloadOf, domain.CaseName,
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
        MatchExpr match,
        Func<SubjectDomain?> resolveDomain,
        ModuleAnalysis? analysis,
        SymbolTable symbols,
        AliasContext context,
        List<Diagnostic> diagnostics)
    {
        var anyLiteral = false;
        for (var i = 0; i < match.Arms.Count && !anyLiteral; i++)
            anyLiteral = CarriesALiteral(match.Arms[i].Pattern);
        if (!anyLiteral)
            return;

        var domain = resolveDomain();
        var subjectText = DescribeSubject(match.Subject);

        foreach (var (arm, i) in MatchArmSubsumption.LiveArms(
                     match, domain?.IsBoolean ?? false, analysis))
        {
            ReportLiteralPatternTyping(
                arm.Pattern, domain, subjectText,
                new PatternPosition($"Match arm {i + 1}", "arm"),
                analysis, symbols, context, diagnostics);
        }
    }

    private readonly record struct PatternPosition(string Label, string Branch);

    private static void ReportLiteralPatternTyping(
        AstNode pattern,
        SubjectDomain? domain,
        string subjectText,
        PatternPosition position,
        ModuleAnalysis? analysis,
        SymbolTable symbols,
        AliasContext context,
        List<Diagnostic> diagnostics)
    {
        if (LiteralPatternKind(pattern) is not null)
        {
            ReportLiteralSite(pattern, domain, null, subjectText, position, diagnostics);
            return;
        }

        var sites = new List<(AstNode Node, SubjectDomain? Domain, string? Describes)>();
        CollectLiteralSites(pattern, domain, null, analysis, symbols, context, sites);

        foreach (var (node, siteDomain, describes) in sites)
            ReportLiteralSite(node, siteDomain, describes, subjectText, position, diagnostics);
    }

    private static void ReportLiteralSite(
        AstNode node,
        SubjectDomain? siteDomain,
        string? describes,
        string subjectText,
        PatternPosition position,
        List<Diagnostic> diagnostics)
    {
        if (LiteralPatternKind(node) is not { } kind)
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
        Binding.ExpressionTypes.Orders(terminal) ? "<" : "==";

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

    private static bool CarriesALiteral(AstNode pattern)
    {
        var positions = new List<Binding.PatternPosition>();
        PatternPositions.Collect(pattern, slot: null, describes: null, analysis: null, IsLiteralLeaf, positions);
        return positions.Count > 0;
    }

    private static bool IsLiteralLeaf(AstNode node) => LiteralPatternKind(node) is not null;

    private static bool AtTheTop(AstNode node, AstNode pattern) => pattern switch
    {
        _ when ReferenceEquals(node, pattern) => true,
        BindingPattern binding => AtTheTop(node, binding.Case),
        UnaryExpr { Operator: "-" or "+" } unary => AtTheTop(node, unary.Operand),
        BinaryExpr { Operator: ">" or ">=" or "<" or "<=" } comparison => AtTheTop(node, comparison.Right),
        _ => false,
    };

    private static void CollectLiteralSites(
        AstNode pattern,
        SubjectDomain? domain,
        string? describes,
        ModuleAnalysis? analysis,
        SymbolTable symbols,
        AliasContext context,
        List<(AstNode Node, SubjectDomain? Domain, string? Describes)> sites)
    {
        var positions = new List<Binding.PatternPosition>();
        PatternPositions.Collect(
            pattern, analysis?.Typed.PatternSlotOf(pattern), describes, analysis, IsLiteralLeaf, positions);

        foreach (var position in positions)
            sites.Add((
                position.Node,
                AtTheTop(position.Node, pattern)
                    ? domain
                    : position.Slot is { } held && analysis is not null
                        ? DomainOfBoundType(held, analysis, symbols, context)
                        : null,
                position.Describes ?? describes));
    }

    internal static bool LiteralOutsideHostRepresentation(string terminal, AstNode pattern, out string range)
    {
        range = string.Empty;
        var described = string.Empty;

        var node = pattern;
        var negative = false;
        if (node is UnaryExpr { Operator: "-" or "+" } u && u.Operand is LiteralExpr)
        {
            negative = u.Operator == "-";
            node = u.Operand;
        }

        if (node is not LiteralExpr lit || lit.RawValue is not { Length: > 0 } raw)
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
                if (lit.Kind == LiteralKind.Decimal)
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
            if (IntegerLiteralValue(lit, negative, raw) is not { } value)
                return false;
            return value < lo || value > hi;
        }
    }

    internal static BigInteger? IntegerLiteralValue(LiteralExpr lit, bool negative, string raw)
    {
        BigInteger value;
        if (lit.Kind == LiteralKind.HexByte)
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
        else if (lit.Kind == LiteralKind.Integer)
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

    private static LiteralKind? LiteralPatternKind(AstNode pattern) => pattern switch
    {
        LiteralExpr literal => literal.Kind,
        UnaryExpr { Operator: "-", Operand: LiteralExpr literal } => literal.Kind,
        _ => null,
    };

    private static void CheckUnclosedOpenDomainMatch(
        MatchExpr match,
        Func<SubjectDomain?> resolveDomain,
        List<Diagnostic> diagnostics,
        int diagnosticsBefore,
        ModuleAnalysis? analysis)
    {
        if (diagnostics.Count != diagnosticsBefore)
            return;

        if (MatchArmSubsumption.ClosedByUnguardedArms(
                match, null, subjectIsBoolean: false, analysis: analysis))
            return;

        var domain = resolveDomain();
        if (domain is null)
            return;

        var product = domain.VariantNames is null
            && domain.Coverage is { IsProduct: true }
            && match.Arms.Any(arm => arm.Pattern is ConstructExpr
                or BindingPattern { Case: ConstructExpr });
        var (terminal, subjectClass) = ScalarTerminal(domain);
        if (!product
            && (subjectClass is null
                || !MatchPatternPolicy.MatchPatternPolicyFunctions.ClosableByWildcard(subjectClass)))
            return;

        if (MatchArmSubsumption.ClosedByUnguardedArms(
                match, domain.VariantNames, domain.IsBoolean,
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

    private sealed record SubjectDomain(
        IReadOnlyCollection<string>? VariantNames,
        bool IsBoolean,
        string? TerminalTypeName = null,
        bool TerminalIsBuiltIn = false,
        string? UnionName = null,
        string? UnionDeclaringModule = null)
    {
        public MatchArmSubsumption.CoverageDomain? Coverage { get; init; }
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

    private static SubjectDomain? ResolveSubjectDomain(
        MatchExpr match,
        VariantDomain? subject,
        IReadOnlyDictionary<string, string> paramTypes,
        SymbolTable symbols,
        AliasContext context,
        ModuleAnalysis? analysis,
        Binding.BoundSite? binderSite)
    {
        if (binderSite is { } site && analysis is not null)
            return DomainAtBinderSite(match.Subject, subject, symbols, analysis, site, context);

        var declared = ResolveSubjectTypeName(match.Subject, paramTypes, symbols);
        if (declared is null)
            return null;

        return DomainOfDeclaredType(declared, subject, symbols, context);
    }

    private static SubjectDomain? DomainAtBinderSite(
        AstNode subject,
        VariantDomain? subjectUnion,
        SymbolTable symbols,
        ModuleAnalysis analysis,
        Binding.BoundSite site,
        AliasContext context)
    {
        var node = Binding.ExpressionTypes.PeelValueAccess(subject, site.Scope, analysis);
        var bound = Binding.ExpressionTypes.Read(
            node, site.Scope, site.Types, site.BoundTypes, analysis);
        if (bound is not null)
            return DomainOfBoundType(bound, analysis, symbols, context);

        if (context.ModuleLookup is not null)
            return null;

        var supplied = ResolveBinderSubjectTypeName(subject, analysis, site.Scope);
        return supplied is null
            ? null
            : DomainOfDeclaredType(supplied, subjectUnion, symbols, context);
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
                    if (declaration is UnionDecl or EnumDecl or ErrorDecl)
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

    internal static MatchArmSubsumption.CoverageDomain CoverageDomainOf(
        BoundType type, ModuleAnalysis analysis)
    {
        var key = analysis.ResolveBaseType(type)?.Base ?? type;
        var domains = CoverageDomains.GetValue(analysis, static _ =>
            new ConcurrentDictionary<BoundType, MatchArmSubsumption.CoverageDomain>(
                CoverageTypeComparer.Instance));
        return domains.GetOrAdd(key, closed =>
            CoverageDomainOf(closed, analysis, new CoverageBuildMemo()));
    }

    private static MatchArmSubsumption.CoverageDomain CoverageDomainOf(
        BoundType type, ModuleAnalysis analysis,
        CoverageBuildMemo memo)
    {
        lock (memo.Gate)
        {
            if (analysis.ResolveBaseType(type)?.Base is not { } resolved)
                return MatchArmSubsumption.CoverageDomain.Open;
            if (memo.Domains.TryGetValue(resolved, out var known)) return known;
            if (resolved.Identity is BoundTypeIdentity.BuiltIn { Name: var builtIn })
            {
                if (builtIn == "Boolean") return MatchArmSubsumption.CoverageDomain.Boolean;
                if (builtIn == "Integer") return MatchArmSubsumption.CoverageDomain.Integer;
                if (builtIn == "Decimal") return MatchArmSubsumption.CoverageDomain.Decimal;
                if (builtIn == "Rational") return MatchArmSubsumption.CoverageDomain.Rational;
                if (ScalarMemberPatterns.IsScalar(builtIn))
                    return MatchArmSubsumption.CoverageDomain.OpenScalar(builtIn);
                if (builtIn == "Option" && resolved.TypeArguments.Count == 1)
                {
                    var option = new MatchArmSubsumption.CoverageDomain(
                        MatchArmSubsumption.CoverageKind.Option,
                        PayloadFactory: () => CoverageDomainOf(
                            resolved.TypeArguments[0], analysis, memo));
                    memo.Domains[resolved] = option;
                    return option;
                }
                return MatchArmSubsumption.CoverageDomain.Open;
            }
            if (resolved.Identity is not BoundTypeIdentity.Declared declared)
                return MatchArmSubsumption.CoverageDomain.Open;
            var declaration = analysis.DeclarationOf(resolved)?.Declaration;
            if (declaration is ShapeDecl or EntityDecl)
            {
                var fields = declaration is ShapeDecl shape ? shape.Fields : ((EntityDecl)declaration).Fields;
                var product = new MatchArmSubsumption.CoverageDomain(
                    MatchArmSubsumption.CoverageKind.Union,
                    CasesFactory: () =>
                    [
                        new MatchArmSubsumption.CoverageCase(
                            declared.Name,
                            fields.Select(field => new MatchArmSubsumption.CoverageField(
                                field.Name,
                                analysis.MemberTypeOf(resolved, field.Name) is { } fieldType
                                    ? CoverageDomainOf(fieldType, analysis, memo)
                                    : MatchArmSubsumption.CoverageDomain.Open)).ToList()),
                    ],
                    IsProduct: true);
                memo.Domains[resolved] = product;
                return product;
            }
            if (analysis.VariantDomainOf(resolved, analysis.VariantInjectionScope()) is not { } variants)
                return MatchArmSubsumption.CoverageDomain.Open;
            var domain = new MatchArmSubsumption.CoverageDomain(
                MatchArmSubsumption.CoverageKind.Union,
                CasesFactory: () => CoverageCasesOf(resolved, declared, variants, analysis, memo));
            memo.Domains[resolved] = domain;
            return domain;
        }
    }

    private static List<MatchArmSubsumption.CoverageCase> CoverageCasesOf(
        BoundType resolved,
        BoundTypeIdentity.Declared declared,
        VariantDomain variants,
        ModuleAnalysis analysis,
        CoverageBuildMemo memo)
    {
        lock (memo.Gate)
        {
            var cases = new List<MatchArmSubsumption.CoverageCase>();
            foreach (var variant in variants.EffectiveVariants)
            {
                var fields = new List<MatchArmSubsumption.CoverageField>();
                foreach (var field in variants.PayloadOf(variant.Name) ?? [])
                {
                    var fieldType = analysis.BindTypeIn(field.Type, declared.ModuleName) is { } bound
                        ? analysis.Instantiated(bound, resolved)
                        : null;
                    fields.Add(new MatchArmSubsumption.CoverageField(
                        field.Name,
                        fieldType is null
                            ? MatchArmSubsumption.CoverageDomain.Open
                            : CoverageDomainOf(fieldType, analysis, memo)));
                }
                cases.Add(new MatchArmSubsumption.CoverageCase(variant.Name, fields));
            }
            return cases;
        }
    }

    private static SubjectDomain? DomainOfDeclaredType(
        string declared, VariantDomain? subject, SymbolTable symbols, AliasContext context)
    {
        if (context.ModuleLookup is not null && context.ConsumingModule is not null)
        {
            var viaOwner = VariantDomains.DomainThroughAliases(
                declared, symbols, context.ModuleLookup, context.ConsumingModule, out var scopedTerminal);
            if (viaOwner is not null)
            {
                return SubjectDomain.Union(
                    viaOwner.Name,
                    viaOwner.EffectiveVariants.Select(v => v.Name).ToList(),
                    viaOwner.DeclaringModule,
                    viaOwner.CaseName);
            }

            return scopedTerminal is not { } scoped
                ? null
                : SubjectDomain.Terminal(scoped.Name, scoped.IsBuiltIn);
        }

        var baseName = ResolveAliasChain(declared, symbols, context);
        if (baseName is null)
            return null;

        if (subject is not null && string.Equals(subject.Name, baseName, StringComparison.Ordinal))
            return SubjectDomain.Union(
                subject.Name, subject.EffectiveVariants.Select(v => v.Name).ToList(),
                subject.DeclaringModule, subject.CaseName);

        var entry = symbols.ResolveType(baseName, includeErrorTypes: true);
        if (entry is null)
            return null;

        if (VariantDomains.DomainOf(entry, symbols) is { } aliasedDomain)
        {
            return SubjectDomain.Union(
                aliasedDomain.Name,
                aliasedDomain.EffectiveVariants.Select(v => v.Name).ToList(),
                aliasedDomain.DeclaringModule,
                aliasedDomain.CaseName);
        }

        return SubjectDomain.Terminal(baseName, entry.Declaration is BuiltInMarker);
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

    private static Func<string, string?, (T? Terminal, TypeRef? AliasBase, string? DeclaringModule)>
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
            return entry.Declaration is TypeAliasDecl alias
                ? (null, alias.BaseType, entry.ModuleName)
                : (terminal(entry, name), null, null);
        };
    }

    private static bool BuiltInSurvivesIn(string scopeModule, string name, SymbolEntry entry, AliasContext context) =>
        string.Equals(entry.ModuleName, VariantDomains.BuiltInModule, StringComparison.Ordinal)
        && context.ModuleLookup is not null
        && context.ModuleLookup.TryGetValue(scopeModule, out var owner)
        && !VariantDomains.BindsTypeName(owner, name, context.ModuleLookup);

    internal static string DescribeSubject(AstNode subject) => subject switch
    {
        IdentifierExpr id => id.Name,
        QualifiedIdentifierExpr q => string.Join(".", q.Parts),
        MemberAccessExpr m when IsNamePath(m.Object) =>
            $"{DescribeSubject(m.Object)}.{m.MemberName}",
        _ => Formatting.Formatter.FormatExpression(subject),
    };

    private static bool IsNamePath(AstNode node) => node switch
    {
        IdentifierExpr => true,
        QualifiedIdentifierExpr => true,
        MemberAccessExpr m => IsNamePath(m.Object),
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
        MatchExpr match,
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
            .Select(a => ExtractPatternQualifier(a.Pattern))
            .FirstOrDefault(q => q is not null);

        if (qualifier is not null)
        {
            var entry = symbols.ResolveType(qualifier);
            var subject = VariantDomains.DomainOf(entry, symbols);
            if (subject is not null) return subject;
        }

        var bareNames = new HashSet<string>(
            match.Arms
                .Select(a => ExtractPatternVariantName(a.Pattern))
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

    private static string? ResolveBinderSubjectTypeName(
        AstNode subject,
        ModuleAnalysis analysis,
        IReadOnlyDictionary<string, string> binderScope)
    {
        var node = Binding.ExpressionTypes.PeelValueAccess(subject, binderScope, analysis);
        return Binding.ExpressionTypes.TypeNameOf(node, binderScope, analysis);
    }

    private static string? ResolveSubjectTypeName(
        AstNode subject,
        IReadOnlyDictionary<string, string> paramTypes,
        SymbolTable symbols)
    {
        switch (subject)
        {
            case IdentifierExpr id:
                return paramTypes.TryGetValue(id.Name, out var typeName) ? typeName : null;
            case MemberAccessExpr member:
            {
                var objectTypeName = ResolveSubjectTypeName(member.Object, paramTypes, symbols);
                if (objectTypeName is null)
                    return null;
                var fields = symbols.ResolveType(objectTypeName)?.Declaration switch
                {
                    ShapeDecl s => s.Fields,
                    EntityDecl e => e.Fields,
                    _ => null
                };
                return fields?.FirstOrDefault(f => f.Name == member.MemberName)?.Type.Name;
            }
            default:
                return null;
        }
    }

    private static List<(MatchExpr Match, bool InLambdaBody)> FindMatches(AstNode node)
    {
        var results = new List<(MatchExpr, bool)>();
        Collect(node, inLambdaBody: false);
        return results;

        void Collect(AstNode current, bool inLambdaBody)
        {
            inLambdaBody |= current is LambdaExpr;
            if (current is MatchExpr match)
                results.Add((match, inLambdaBody));
            foreach (var child in AstWalk.EvaluatedChildren(current))
                Collect(child, inLambdaBody);
        }
    }

    private static string? ExtractPatternVariantName(AstNode pattern) =>
        MatchArmSubsumption.VariantName(pattern);

    private static string? ExtractPatternQualifier(AstNode pattern)
    {
        return pattern switch
        {
            QualifiedIdentifierExpr q when q.Parts.Count >= 2 => string.Join(".", q.Parts.Take(q.Parts.Count - 1)),
            CallExpr call => ExtractPatternQualifier(call.Target),
            ConstructExpr ctor when ctor.Type.Name.Contains('.') =>
                ctor.Type.Name.Substring(0, ctor.Type.Name.LastIndexOf('.')),
            _ => null
        };
    }

    private static bool IsWildcard(AstNode pattern) =>
        Binding.ExpressionTypes.IsWildcard(pattern);

    private static bool CoversEveryValue(AstNode pattern) =>
        IsWildcard(pattern) || Binding.ExpressionTypes.TopBinder(pattern) is not null;

    private static bool IsComparisonPattern(AstNode pattern) =>
        ComparisonPatterns.IsLeadingOperatorPattern(pattern);

    private static bool HasComparisonPattern(MatchExpr match) =>
        match.Arms.Any(a => IsComparisonPattern(a.Pattern));

    private static void CheckMatchReachability(
        MatchExpr match, List<Diagnostic> diagnostics, ModuleAnalysis? analysis)
    {
        var closingIndex = MatchArmSubsumption.ClosingArmIndexFor(match, analysis);
        var redundantNumeric = MatchArmSubsumption.RedundantNumericArmIndices(match);
        if (closingIndex < 0 && redundantNumeric.Count == 0)
            return;

        var reason = closingIndex < 0 ? null : match.Arms[closingIndex].Pattern switch
        {
            var pattern when IsWildcard(pattern) => $"arm {closingIndex + 1} is a wildcard (_) that matches all values",
            // A lowercase name at the top binds the whole value (#1241, D16).
            var pattern when Binding.ExpressionTypes.TopBinder(pattern) is { } binder =>
                $"arm {closingIndex + 1} binds '{binder.Name}', which matches all values",
            var pattern when match.SubjectIsScalar && analysis is not null
                             && ScalarMemberPatterns.MatchesEveryValue(
                                 Binding.ExpressionTypes.CaseOf(pattern), analysis.Typed) =>
                $"arm {closingIndex + 1} binds every field it reads, which matches all values",
            _ when match.CoverageDomain is MatchArmSubsumption.CoverageDomain
                { Kind: MatchArmSubsumption.CoverageKind.Integer } =>
                $"arms 1-{closingIndex + 1} cover every value of 'Integer'",
            _ when match.CoverageDomain is MatchArmSubsumption.CoverageDomain
                { Kind: MatchArmSubsumption.CoverageKind.Decimal } =>
                $"arms 1-{closingIndex + 1} cover every value of 'Decimal'",
            _ when match.CoverageDomain is MatchArmSubsumption.CoverageDomain
                { Kind: MatchArmSubsumption.CoverageKind.Rational } =>
                $"arms 1-{closingIndex + 1} cover every value of 'Rational'",
            _ when match.CoverageDomain is MatchArmSubsumption.CoverageDomain
                { Kind: MatchArmSubsumption.CoverageKind.Option } =>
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

        for (var i = closingIndex + 1; closingIndex >= 0 && i < match.Arms.Count; i++)
        {
            diagnostics.Add(new Diagnostic(
                DiagnosticCodes.UnreachableMatchArm,
                $"Match arm {i + 1} is unreachable because {reason!}",
                DiagnosticSeverity.Warning,
                match.Arms[i].Location));
        }
    }

    private static void CheckDuplicateVariantArms(
        MatchExpr match, List<Diagnostic> diagnostics, Func<AstNode, bool>? namesAVariant = null,
        Func<AstNode, string?>? kindOf = null, ModuleAnalysis? analysis = null)
    {
        var coveredBy = new Dictionary<string, int>(StringComparer.Ordinal);
        foreach (var (arm, i) in MatchArmSubsumption.ReachablePrefix(match, analysis))
        {
            if (IsWildcard(arm.Pattern) || namesAVariant?.Invoke(arm.Pattern) == false)
                continue;
            var name = kindOf is null ? MatchArmSubsumption.VariantName(arm.Pattern) : kindOf(arm.Pattern);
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
            else if (MatchArmSubsumption.FullyCoveredVariant(arm) is not null)
            {
                coveredBy[name] = i;
            }
        }
    }

    private static void CheckLiteralPatternCollisions(
        MatchExpr match, List<Diagnostic> diagnostics, ModuleAnalysis? analysis)
    {
        var seenUnguarded = new Dictionary<LiteralCollisionKey, (CollidableLiteral Lit, int Index)>();
        foreach (var (arm, j) in MatchArmSubsumption.ReachablePrefix(match, analysis))
        {
            var lit = AsCollidableLiteral(arm.Pattern);
            if (lit is null)
                continue;

            var key = new LiteralCollisionKey(
                lit.IsString, lit.IsString ? lit.StringValue : "", lit.DecimalValue);
            seenUnguarded.TryGetValue(key, out var partner);
            if (partner.Lit is not null)
            {
                var bothDecimal = lit.Kind == LiteralKind.Decimal
                                  && partner.Lit.Kind == LiteralKind.Decimal;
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

            if (arm.Guard is null)
                if (!seenUnguarded.ContainsKey(key))
                    seenUnguarded[key] = (lit, j);
        }
    }

    private readonly record struct LiteralCollisionKey(
        bool IsString, string StringValue, Trulic.Runtime.Rational DecimalValue);

    private sealed record CollidableLiteral(bool IsString, LiteralKind Kind, string StringValue, Trulic.Runtime.Rational DecimalValue, string Display);

    private static CollidableLiteral? AsCollidableLiteral(AstNode pattern)
    {
        if (pattern is not LiteralExpr lit)
            return null;

        switch (lit.Kind)
        {
            case LiteralKind.String:
                return new CollidableLiteral(true, lit.Kind, lit.RawValue, default,
                    $"\"{CSharpSpelling.EscapeStringLiteral(lit.RawValue)}\"");
            case LiteralKind.Integer or LiteralKind.Decimal:
                return new CollidableLiteral(false, lit.Kind, "", Trulic.Runtime.Rational.ParseExact(lit.RawValue), lit.RawValue);
            case LiteralKind.HexByte when IntegerLiteralValue(lit, negative: false, lit.RawValue) is { } integer:
                return new CollidableLiteral(false, lit.Kind, "", new Trulic.Runtime.Rational(integer), lit.RawValue);
            default:
                return null;
        }
    }

    private static IEnumerable<TableExpr> FindTables(AstNode node)
    {
        if (node is TableExpr table)
            yield return table;
        foreach (var child in AstWalk.EvaluatedChildren(node))
            foreach (var t in FindTables(child))
                yield return t;
    }
}
