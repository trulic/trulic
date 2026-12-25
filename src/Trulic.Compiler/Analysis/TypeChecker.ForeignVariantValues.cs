using System.Collections.Immutable;
using Trulic.Compiler.Analysis.Binding;
using Trulic.Compiler.Diagnostics;
using Trulic.Compiler.Hir;
using Trulic.Compiler.Lowering;
using Trulic.Compiler.Syntax;
using Trulic.Compiler.Syntax.Tree;
using Trulic.Compiler.Syntax.Views;

namespace Trulic.Compiler.Analysis;

public sealed partial class TypeChecker
{
    private static readonly Dictionary<string, string> EmptyScope = new(0, StringComparer.Ordinal);

    private static Dictionary<string, string> ScopeNamesOf(
        BoundScope? scope, Dictionary<string, string>? fallback = null)
    {
        if (scope is null)
            return fallback ?? EmptyScope;
        var map = new Dictionary<string, string>(scope.Types.Count + scope.BoundTypes.Count, StringComparer.Ordinal);
        foreach (var pair in scope.Types)
            map[pair.Key] = pair.Value.Head;
        foreach (var pair in scope.BoundTypes)
            if (!map.TryGetValue(pair.Key, out var existing) || existing.Length == 0)
                map[pair.Key] = HirReader.ScopeName(pair.Value);
        return map;
    }

    private static WrittenType Spelled(BoundTypeRef type) => type.WrittenType;

    private static Dictionary<string, string> FunctionBodyScope(BoundFunctionDecl fn)
    {
        var scope = new Dictionary<string, string>(StringComparer.Ordinal);
        foreach (var p in fn.Parameters)
            scope[p.Name] = p.Type.Head;
        foreach (var capability in fn.Capabilities)
            if (Capabilities.DeclaredType(capability) is { } type)
                scope[capability] = type.Head;
        return scope;
    }

    private void CheckForeignVariantValues(BoundModule hir)
    {
        var hasWork = false;
        foreach (var decl in hir.Declarations)
        {
            switch (decl)
            {
                case BoundFunctionDecl fn when fn.Body is not null || fn.Checks.Length > 0 || fn.Verify.Length > 0 || fn.Forall.Length > 0:
                case BoundRecordDecl rec when rec.Checks.Length > 0 || rec.Examples.Length > 0 || ActiveTransitionsOf(rec, hir) is not null:
                case BoundUnionDecl { Transitions: not null }:
                case BoundTypeAliasDecl alias when alias.Checks.Length > 0 || alias.Verify.Length > 0:
                    hasWork = true;
                    break;
            }
            if (hasWork) break;
        }
        if (!hasWork)
            return;

        _currentModule = hir.Analysis.Module;
        var analysis = hir.Analysis;
        var moduleFunctions = RejectionSites.IndexModuleFunctions(hir.Analysis.Module);
        _bareModuleFunctions = moduleFunctions;
        CollectSubjectMembers(hir);

        foreach (var decl in hir.Declarations)
        {
            switch (decl)
            {
                case BoundFunctionDecl fn:
                    if (fn.Body is { } body)
                    {
                        var fnScope = FunctionBodyScope(fn);
                        CheckValueSitesUnder(body, owningFunction: fn, hir, moduleFunctions, fallbackScope: fnScope, checkAnnotatedLets: true);
                        CheckValueAgainst(
                            body,
                            Spelled(fn.ReturnType),
                            $"the return type of function '{fn.Name}'",
                            fnScope);
                    }
                    foreach (var check in fn.Checks)
                    {
                        CheckValueSitesUnder(check.Condition, owningFunction: null, hir, moduleFunctions, checkAnnotatedLets: true);
                        CheckValueSitesUnder(check.Rejects, owningFunction: null, hir, moduleFunctions, checkAnnotatedLets: true);
                    }
                    break;
                case BoundRecordDecl record:
                    foreach (var check in record.Checks)
                    {
                        CheckValueSitesUnder(check.Condition, owningFunction: null, hir, moduleFunctions, checkAnnotatedLets: true);
                        CheckValueSitesUnder(check.Rejects, owningFunction: null, hir, moduleFunctions, checkAnnotatedLets: true);
                    }
                    if (ActiveTransitionsOf(record, hir) is { } recordTransitions)
                        foreach (var root in TransitionCodeRoots(recordTransitions))
                            CheckValueSitesUnder(root, owningFunction: null, hir, moduleFunctions, checkAnnotatedLets: true);
                    break;
                case BoundUnionDecl { Transitions: { } unionTransitions }:
                    foreach (var root in TransitionCodeRoots(unionTransitions))
                        CheckValueSitesUnder(root, owningFunction: null, hir, moduleFunctions, checkAnnotatedLets: true);
                    break;
                case BoundTypeAliasDecl alias:
                    foreach (var check in alias.Checks)
                    {
                        CheckValueSitesUnder(check.Condition, owningFunction: null, hir, moduleFunctions, checkAnnotatedLets: true);
                        CheckValueSitesUnder(check.Rejects, owningFunction: null, hir, moduleFunctions, checkAnnotatedLets: true);
                    }
                    break;
            }
        }

        foreach (var decl in hir.Declarations)
        {
            switch (decl)
            {
                case BoundRecordDecl record:
                    if (ActiveTransitionsOf(record, hir) is { } recordTransitions)
                    {
                        CheckTransitionUpdates(record.Name, record.Fields, recordTransitions, hir);
                        CheckTransitionVerifyInputs(
                            record.Name, record.TypeParameters, record.Fields, recordTransitions, hir, moduleFunctions);
                    }
                    CheckExampleBlocks(record, record.Name, record.Examples, hir, moduleFunctions);
                    break;
                case BoundUnionDecl { Transitions: { } unionTransitions } union:
                    CheckTransitionUpdates(union.Name, ImmutableArray<BoundField>.Empty, unionTransitions, hir);
                    CheckTransitionVerifyInputs(union.Name, union.TypeParameters, ImmutableArray<BoundField>.Empty, unionTransitions, hir, moduleFunctions);
                    break;
                case BoundFunctionDecl fn:
                    CheckVerifyRowInputs(fn, hir, moduleFunctions);
                    break;
                case BoundTypeAliasDecl alias:
                    CheckAliasVerifyInputs(alias, hir, moduleFunctions);
                    break;
            }
        }

        ReportUnresolvedBareVariants(hir);
    }

    private void CheckValueSitesUnder(
        BoundNode root,
        BoundFunctionDecl? owningFunction,
        BoundModule hir,
        Dictionary<string, FunctionDeclarationSyntax> moduleFunctions,
        Dictionary<string, string>? fallbackScope = null,
        bool checkAnnotatedLets = false,
        bool skipRoot = false)
    {
        var unwrappedRoot = root is BoundExpr rootExpr ? HirBinder.Unwrap(rootExpr) : root;
        // A `return` in a lambda block gives the lambda's value; the callback's slot judges it, not the function.
        var lambdaReturns = new HashSet<BoundNode>(
            HirWalk.EvaluatedDescendantsAndSelf(root).OfType<BoundLambda>()
                .SelectMany(lambda => HirWalk.DescendantsAndSelf(lambda.Body)).OfType<BoundReturn>(),
            RejectionSites.ReferenceComparer<BoundNode>.Instance);
        foreach (var node in HirWalk.EvaluatedDescendantsAndSelf(root))
        {
            if (node is BoundReturn && lambdaReturns.Contains(node))
                continue;
            if (node is BoundConversion or BoundLanding or BoundPresentRead)
                continue;
            if (skipRoot && ReferenceEquals(node, unwrappedRoot))
                continue;
            if (checkAnnotatedLets && node is BoundLet { Annotation: { } annotation } let)
            {
                var letScope = hir.ScopeAt(let.Value) ?? hir.ScopeAt(let);
                _siteBinders = letScope?.Binders;
                CheckValueAgainst(
                    let.Value,
                    Spelled(annotation),
                    $"the annotated binding '{let.Name}'",
                    ScopeNamesOf(letScope, fallbackScope));
                _siteBinders = null;
                continue;
            }
            if (node is BoundReturn or BoundWith or BoundRecord or BoundCall
                or BoundBinary { Operator: "==" or "!=" })
            {
                var scope = hir.ScopeAt(node);
                _siteBinders = scope?.Binders;
                CheckValueSite(node, scope, ScopeNamesOf(scope, fallbackScope), owningFunction, hir, moduleFunctions);
                _siteBinders = null;
            }
        }
    }

    private void CheckExampleBlocks(
        BoundRecordDecl declaration,
        string declName,
        ImmutableArray<BoundExample> examples,
        BoundModule hir,
        Dictionary<string, FunctionDeclarationSyntax> moduleFunctions)
    {
        if (examples.Length == 0)
            return;

        var analysis = hir.Analysis;
        foreach (var example in examples)
        {
            var instance = example.Type is { } spelled && spelled.Head == declName
                ? Spelled(spelled)
                : WrittenType.Simple(declName);
            foreach (var assignment in example.Fields)
            {
                var fieldType = ResolveAssignmentPathType(
                    instance, assignment.Path, analysis, out var fieldOrigin);
                if (fieldType is not null)
                {
                    CheckValueAgainst(
                        assignment.Value,
                        fieldType,
                        $"field '{assignment.Path[assignment.Path.Length - 1]}' of '{declName}'",
                        EmptyScope,
                        fieldOrigin);
                }

                CheckValueSitesUnder(assignment.Value, owningFunction: null, hir, moduleFunctions, fallbackScope: EmptyScope);
            }
        }
    }

    private void CheckTransitionUpdates(
        string declName,
        ImmutableArray<BoundField> fields,
        BoundTransitions transitions,
        BoundModule hir)
    {
        var analysis = hir.Analysis;
        var fieldScope = new Dictionary<string, string>(StringComparer.Ordinal);
        foreach (var field in fields)
            fieldScope[field.Name] = field.Type.Head;
        // A union block's state is the union itself; a shape's is its field.
        var stateType = transitions.TargetField is null
            ? WrittenType.Simple(declName)
            : fields.FirstOrDefault(f => string.Equals(f.Name, transitions.TargetField, StringComparison.Ordinal)) is { } targetField
                ? Spelled(targetField.Type)
                : null;

        foreach (var assignment in transitions.InitRecord ?? [])
        {
            var fieldType = ResolveAssignmentPathType(
                WrittenType.Simple(declName), assignment.Path, analysis, out var fieldOrigin);
            if (fieldType is null)
                continue;
            CheckValueAgainst(
                assignment.Value,
                fieldType,
                $"field '{assignment.Path[assignment.Path.Length - 1]}' of '{declName}'",
                EmptyScope,
                fieldOrigin);
        }

        UnionDeclarationSyntax? UnionNamed(string union) => _symbols.ResolveType(union)?.Syntax as UnionDeclarationSyntax;
        IReadOnlyList<FieldDeclarationSyntax>? FieldsOf(string type) => _symbols.ResolveType(type)?.Syntax is RecordDeclarationSyntax record
            ? record.Fields
            : null;

        void CheckUpdates(ImmutableArray<BoundFieldInit> updates, Dictionary<string, string> scope)
        {
            foreach (var update in updates)
            {
                var fieldType = ResolveAssignmentPathType(
                    WrittenType.Simple(declName), update.Path, analysis, out var fieldOrigin);
                if (fieldType is null)
                    continue;
                CheckValueAgainst(
                    update.Value,
                    fieldType,
                    $"field '{update.Path[update.Path.Length - 1]}' of '{declName}'",
                    scope,
                    fieldOrigin);
            }
        }

        if (transitions.Decorating)
        {
            var seenClauses = new HashSet<BoundNode>(SameSyntax.Instance);
            foreach (var lent in transitions.Lent)
            {
                if (lent.Clauses is not { } clauses || !seenClauses.Add(clauses))
                    continue;
                var entryScope = new Dictionary<string, string>(fieldScope, StringComparer.Ordinal);
                foreach (var param in lent.BoundParameters)
                    entryScope[param.Name] = param.Type.Head;
                CheckUpdates(clauses.Updates, entryScope);
            }
        }
        else
        {
            foreach (var entry in transitions.Entries)
            {
                var entryScope = new Dictionary<string, string>(fieldScope, StringComparer.Ordinal);
                foreach (var param in entry.Parameters)
                    entryScope[param.Name] = param.Type.Head;
                foreach (var arrow in entry.Arrows)
                {
                    var scope = entryScope;
                    if (BoundArrowScope(entry.HeadPattern, groupUnion: null, arrow.SourcePatterns,
                            transitions.WholeRecord ? null : stateType, UnionNamed, FieldsOf) is { Count: > 0 } bound)
                    {
                        scope = new Dictionary<string, string>(entryScope, StringComparer.Ordinal);
                        foreach (var (binder, typeName) in bound)
                        {
                            if (typeName is null) scope.Remove(binder);
                            else scope[binder] = typeName;
                        }
                    }
                    CheckTransitionTargetPayload(arrow, stateType, scope);
                    CheckUpdates(arrow.Updates, scope);
                }
            }
        }

        foreach (var group in transitions.Handles)
        {
            var groupUnion = group.Union.Head;
            foreach (var fact in group.Facts)
            {
                var entryScope = new Dictionary<string, string>(fieldScope, StringComparer.Ordinal);
                if (fact.Binding is { } binding)
                    entryScope[binding] = TransitionPatterns.HeldBy(
                        groupUnion, UnionNamed(groupUnion), fact.Name).TypeName;
                foreach (var arrow in fact.Arrows)
                {
                    var scope = entryScope;
                    if (BoundArrowScope(fact.HeadPattern, groupUnion, arrow.SourcePatterns,
                            transitions.WholeRecord ? null : stateType, UnionNamed, FieldsOf) is { Count: > 0 } bound)
                    {
                        scope = new Dictionary<string, string>(entryScope, StringComparer.Ordinal);
                        foreach (var (binder, typeName) in bound)
                        {
                            if (typeName is null) scope.Remove(binder);
                            else scope[binder] = typeName;
                        }
                    }
                    CheckTransitionTargetPayload(arrow, stateType, scope);
                    CheckUpdates(arrow.Updates, scope);
                }
            }
        }
    }

    private static List<(string Name, string? TypeName)> BoundArrowScope(
        BoundPattern? head,
        string? groupUnion,
        ImmutableArray<BoundPattern> sources,
        WrittenType? stateUnion,
        Func<string, UnionDeclarationSyntax?> unionNamed,
        Func<string, IReadOnlyList<FieldDeclarationSyntax>?> fieldsOf)
    {
        var scope = new List<(string Name, string? TypeName)>();
        if (groupUnion is not null && head is not null and not BoundAsPattern)
            AddBinderScope(head, groupUnion, unionNamed(groupUnion), fieldsOf, scope);
        if (stateUnion is not null && !sources.IsDefaultOrEmpty)
        {
            foreach (var source in sources)
            {
                if (TransitionPatterns.Binds(source))
                {
                    AddBinderScope(source, stateUnion.Head, unionNamed(stateUnion.Head), fieldsOf, scope);
                    break;
                }
            }
        }
        return scope;
    }

    private static void AddBinderScope(
        BoundPattern pattern,
        string unionName,
        UnionDeclarationSyntax? union,
        Func<string, IReadOnlyList<FieldDeclarationSyntax>?> fieldsOf,
        List<(string Name, string? TypeName)> scope)
    {
        var caseName = TransitionPatterns.StateName(pattern);
        var typeCase = caseName is null || union is null
            ? null
            : union.TypeCases.FirstOrDefault(t => string.Equals(UnionCases.NameOf(t), caseName, StringComparison.Ordinal));
        var inline = caseName is null || union is null
            ? null
            : union.Variants.FirstOrDefault(v => string.Equals(v.Name, caseName, StringComparison.Ordinal));
        IReadOnlyList<FieldDeclarationSyntax>? fields = inline?.Fields
            ?? (typeCase?.Name is { } typeCaseName ? fieldsOf(typeCaseName) : null);

        switch (pattern)
        {
            case BoundAsPattern binding:
                AddBinderScope(binding.Inner, unionName, union, fieldsOf, scope);
                if (caseName is null)
                    scope.Add((binding.Name, null));
                else
                    scope.Add((binding.Name, TransitionPatterns.HeldBy(unionName, union, caseName).TypeName));
                break;
            case BoundVariantPattern variant when typeCase is not null:
                if (variant.Payload.Length == 1 && variant.Payload[0] is BoundBinderPattern only)
                    scope.Add((only.Name, typeCase.Name));
                else
                    foreach (var argument in variant.Payload)
                        if (argument is BoundBinderPattern binder)
                            scope.Add((binder.Name, null));
                break;
            case BoundVariantPattern variant:
                for (var i = 0; i < variant.Payload.Length; i++)
                    if (variant.Payload[i] is BoundBinderPattern binder)
                        scope.Add((binder.Name, fields is not null && i < fields.Count ? fields[i].Type?.Name : null));
                break;
            case BoundRecordPattern construct:
                foreach (var field in construct.Fields)
                    if (field.Path.Length == 1 && field.Pattern is BoundBinderPattern binder)
                        scope.Add((binder.Name, fields?.FirstOrDefault(f => string.Equals(f.Name, field.Path[0], StringComparison.Ordinal))?.Type?.Name));
                break;
        }
    }

    private static Dictionary<string, string> TransitionClaimScope(
        BoundForall block, BoundTransitions transitions, string hostName)
    {
        ImmutableArray<BoundParameter>? parameters = null;
        if (transitions.Decorating)
        {
            var capabilities = transitions.CapabilitiesInForce.IsDefaultOrEmpty
                ? transitions.Capabilities
                : transitions.CapabilitiesInForce;
            BoundLentTransition? found = null;
            foreach (var row in block.Rows)
            {
                if (row.Inputs.Length != 1 || row.CalledTransition is not { } name
                    || HirBinder.Unwrap(row.Inputs[0].Value) is not BoundCall call)
                {
                    continue;
                }
                var lent = MatchTransition(
                    transitions.Lent, name, call, capabilities.Length,
                    static t => t.Name, static t => 1 + t.Parameters.Length);
                if (lent is null || (found is not null && !ReferenceEquals(found, lent)))
                {
                    found = null;
                    break;
                }
                found = lent;
            }
            if (found is not null)
                parameters = found.BoundParameters;
        }
        else
        {
            BoundTransitionEntry? found = null;
            foreach (var row in block.Rows)
            {
                if (row.Inputs.Length != 1 || row.CalledTransition is not { } name
                    || HirBinder.Unwrap(row.Inputs[0].Value) is not BoundCall call)
                {
                    continue;
                }
                var entry = MatchTransition(
                    transitions.Entries, name, call, transitions.Capabilities.Length,
                    static e => e.Name, static e => (e.IsCreation ? 0 : 1) + e.Parameters.Length);
                if (entry is null || (found is not null && !ReferenceEquals(found, entry)))
                {
                    found = null;
                    break;
                }
                found = entry;
            }
            if (found is not null)
                parameters = found.Parameters;
        }

        var scope = new Dictionary<string, string>(StringComparer.Ordinal);
        foreach (var binding in block.Bindings)
        {
            BoundParameter? matching = null;
            if (parameters is { } paramList)
            {
                foreach (var p in paramList)
                {
                    if (string.Equals(p.Name, binding.Name, StringComparison.Ordinal))
                    {
                        matching = p;
                        break;
                    }
                }
            }
            var declared = binding.WrittenType?.Head
                ?? matching?.Type.Head
                ?? (string.Equals(binding.Name, TransitionClaims.StateBinding, StringComparison.Ordinal) ? hostName : null);
            scope[binding.Name] = declared ?? "";
        }
        return scope;
    }

    private static T? MatchTransition<T>(
        ImmutableArray<T> candidates,
        string name,
        BoundCall call,
        int capabilityCount,
        Func<T, string> nameOf,
        Func<T, int> leastOf) where T : class
    {
        var named = new List<T>();
        foreach (var candidate in candidates)
            if (string.Equals(nameOf(candidate), name, StringComparison.Ordinal))
                named.Add(candidate);
        if (named.Count <= 1)
            return named.Count == 1 ? named[0] : null;

        var positional = 0;
        foreach (var argument in call.Arguments)
            if (HirBinder.Unwrap(argument) is not BoundFieldInit)
                positional++;

        var exact = named.FindAll(c => leastOf(c) == positional);
        if (exact.Count > 0)
            return exact.Count == 1 ? exact[0] : null;
        var withCapabilities = named.FindAll(c =>
            positional > leastOf(c) && positional <= leastOf(c) + capabilityCount);
        return withCapabilities.Count == 1 ? withCapabilities[0] : null;
    }

    private static (string Owner, string Variant)? QualifiedVariantOf(BoundExpr value, ModuleAnalysis? analysis)
    {
        var unwrapped = HirBinder.Unwrap(value);
        switch (unwrapped)
        {
            case BoundCall call:
                return QualifiedVariantOf(call.Callee, analysis);
            case BoundRecord construct:
            {
                var parts = construct.Written.Head.Split('.');
                if (OwnerSpellingOf(parts, analysis) is not { } owner)
                    return null;
                var variant = construct.Written.Arity > 0
                    ? construct.Written.CaseName
                    : parts[parts.Length - 1];
                return (owner, variant);
            }
            default:
            {
                if (unwrapped.WrittenPath is not { Count: >= 2 } parts
                    || OwnerSpellingOf(parts, analysis) is not { } owner)
                    return null;
                return (owner, parts[parts.Count - 1]);
            }
        }
    }

    private static string? OwnerSpellingOf(IReadOnlyList<string> parts, ModuleAnalysis? analysis)
    {
        if (parts.Count < 2)
            return null;
        var index = parts[parts.Count - 2] == "Variants" && analysis?.ReadsTheHolder(parts) != false
            ? parts.Count >= 3 ? parts.Count - 3 : -1
            : parts.Count - 2;
        return index < 0 ? null : string.Join(".", parts.Take(index + 1));
    }

    private static Dictionary<string, string> FunctionClaimScope(BoundForall block, BoundFunctionDecl fn)
    {
        var scope = new Dictionary<string, string>(StringComparer.Ordinal);
        foreach (var binding in block.Bindings)
        {
            var declared = binding.WrittenType?.Head
                ?? fn.Parameters.FirstOrDefault(p => string.Equals(p.Name, binding.Name, StringComparison.Ordinal))?.Type.Head;
            scope[binding.Name] = declared ?? "";
        }
        return scope;
    }

    private static IEnumerable<(ImmutableArray<BoundVerifyRow> Rows, Dictionary<string, string> Scope, string Kind)>
        RowsOf(BoundFunctionDecl fn)
    {
        foreach (var block in fn.Verify) yield return (block.Rows, EmptyScope, "verify");
        foreach (var block in fn.Forall)
            yield return (block.Rows, FunctionClaimScope(block, fn), "forall");
    }

    private void CheckVerifyRowInputs(
        BoundFunctionDecl fn,
        BoundModule hir,
        Dictionary<string, FunctionDeclarationSyntax> moduleFunctions)
    {
        foreach (var (rows, scope, kind) in RowsOf(fn))
            foreach (var row in rows)
                CheckFunctionExample(fn, hir, moduleFunctions, row, scope, kind);
    }

    private void CheckFunctionExample(
        BoundFunctionDecl fn, BoundModule hir, Dictionary<string, FunctionDeclarationSyntax> moduleFunctions,
        BoundVerifyRow row, Dictionary<string, string> emptyScope, string rowKind)
    {
        var successType = Spelled(fn.SuccessType);
        var effectiveRejects = fn.EffectiveRejects?.Head;
        foreach (var (value, slot) in DeclaredRowSlots(row, hir))
        {
            var what = slot.Kind == RowSlotKind.Capability ? "capability" : "parameter";
            CheckValueAgainst(
                value,
                slot.Declared!,
                $"{what} '{slot.Name}' of function '{fn.Name}'",
                emptyScope);
        }

        if (row.Expectation.Equality is { } expected)
        {
            CheckValueFlow(
                expected,
                successType,
                $"the expected value of a {rowKind} row on function '{fn.Name}'",
                emptyScope,
                boundNames: null,
                origin: null,
                unionRule: false);
        }
        CheckExpectationValues(
            row.Expectation, successType, $"function '{fn.Name}'",
            hir, moduleFunctions, equalityValueChecked: true,
            effectiveRejects, emptyScope, rowKind, subject: fn);

        foreach (var input in row.Inputs)
            CheckValueSitesUnder(input.Value, owningFunction: null, hir, moduleFunctions, fallbackScope: emptyScope);
    }

    private void CheckAliasVerifyInputs(
        BoundTypeAliasDecl alias,
        BoundModule hir,
        Dictionary<string, FunctionDeclarationSyntax> moduleFunctions)
    {
        var baseType = Spelled(alias.Base);
        foreach (var row in alias.Verify.SelectMany(b => b.Rows))
        {
            foreach (var (value, slot) in DeclaredRowSlots(row, hir))
                CheckValueAgainst(
                    value, slot.Declared!,
                    $"input of type alias '{alias.Name}'", EmptyScope);

            if (row.Expectation.Equality is { } expected)
                CheckValueFlow(
                    expected, baseType,
                    $"the expected value of a verify row on type alias '{alias.Name}'",
                    EmptyScope, boundNames: null, origin: null, unionRule: false);
            CheckExpectationValues(
                row.Expectation, baseType, $"type alias '{alias.Name}'",
                hir, moduleFunctions, equalityValueChecked: true);

            foreach (var input in row.Inputs)
                CheckValueSitesUnder(input.Value, owningFunction: null, hir, moduleFunctions, fallbackScope: EmptyScope);
        }
    }

    private static IEnumerable<(BoundExpr Value, RowSlot Slot)> DeclaredRowSlots(BoundVerifyRow row, BoundModule hir)
    {
        foreach (var slot in hir.Facts.RowSlotsOf(row.Syntax))
            if (slot.Declared is not null)
                yield return (hir.Slotted(slot.Input) ?? hir.Bind(slot.Input), slot);
    }

    private static string TransitionSlotPosition(
        RowSlot slot, string entryName, string declName) => slot.Kind switch
    {
        RowSlotKind.Receiver => $"the subject '{declName}' of transition '{entryName}'",
        RowSlotKind.Capability => $"capability '{slot.Name}' of transition '{entryName}'",
        _ => $"parameter '{slot.Name}' of transition '{entryName}'",
    };

    private void CheckTransitionVerifyInputs(
        string declName,
        ImmutableArray<string> typeParams,
        ImmutableArray<BoundField> fields,
        BoundTransitions transitions,
        BoundModule hir,
        Dictionary<string, FunctionDeclarationSyntax> moduleFunctions)
    {
        if (transitions.Verify.Length == 0 && transitions.Forall.Length == 0)
            return;

        var analysis = hir.Analysis;
        // A claim row (#744) sees what its claim binds, as a function's does.
        var blocks = transitions.Verify
            .Select(block => (block.Rows, Scope: EmptyScope))
            .Concat(transitions.Forall.Select(block => (
                block.Rows,
                Scope: TransitionClaimScope(block, transitions, declName))));
        foreach (var (rows, emptyScope) in blocks)
        {
            foreach (var row in rows)
            {
                if (row.ObservationIn(hir) is { } query)
                {
                    CheckFunctionExample(query, hir, moduleFunctions, row, emptyScope, "verify");
                    continue;
                }
                if (row.CalledTransition is not { } entryName)
                {
                    CheckFactRow(declName, typeParams, fields, transitions, row, hir, moduleFunctions);
                    continue;
                }

                foreach (var (value, slot) in DeclaredRowSlots(row, hir))
                {
                    CheckValueAgainst(
                        value,
                        slot.Declared!,
                        TransitionSlotPosition(slot, entryName, declName),
                        emptyScope);
                }

                // Skip the entry call itself: it is not a function/variant call.
                var boundCall = row.Inputs[0].Value;
                CheckValueSitesUnder(boundCall, owningFunction: null, hir, moduleFunctions, fallbackScope: emptyScope, skipRoot: true);

                var expectedChecked = CheckTransitionExpectedValue(declName, typeParams, row, emptyScope, analysis);
                var error = transitions.ErrorIn(analysis);
                CheckExpectationValues(
                    row.Expectation, WrittenType.Simple(declName), $"'{declName}'",
                    hir, moduleFunctions, equalityValueChecked: expectedChecked,
                    error?.Name, patternItemsChecked: expectedChecked,
                    rejectsChannels: error is null ? null : RejectionHeads.SingleChannel(error));
            }
        }
    }

    private void CheckFactRow(
        string declName,
        ImmutableArray<string> typeParams,
        ImmutableArray<BoundField> fields,
        BoundTransitions transitions,
        BoundVerifyRow row,
        BoundModule hir,
        Dictionary<string, FunctionDeclarationSyntax> moduleFunctions)
    {
        if (TransitionFacts.SequenceOf(row) is not { } sequence)
            return;
        var analysis = hir.Analysis;
        var fromStateType = transitions.WholeRecord ? null
            : transitions.TargetField is { } governed
                ? fields.FirstOrDefault(f => string.Equals(f.Name, governed, StringComparison.Ordinal)) is { } governedField
                    ? Spelled(governedField.Type)
                    : null
                : WrittenType.Simple(declName);
        if (TransitionFacts.FromStateOf(row) is { } from && fromStateType is not null)
            CheckValueAgainst(from, fromStateType, TransitionFacts.FromStatePosition(declName), EmptyScope);
        var expectedChecked = CheckTransitionExpectedValue(declName, typeParams, row, EmptyScope, analysis);
        if (TransitionFacts.GroupOf(transitions, sequence, analysis, TransitionFacts.UnionsIn(analysis)) is not { } group)
            return;
        var error = TransitionRejections.FactError(group, analysis);
        CheckExpectationValues(
            row.Expectation, WrittenType.Simple(declName), $"'{declName}'",
            hir, moduleFunctions, equalityValueChecked: expectedChecked,
            error?.Name, patternItemsChecked: expectedChecked,
            rejectsChannels: error is null ? null : RejectionHeads.SingleChannel(error));
        var groupUnion = Spelled(group.Union);
        foreach (var boundFact in sequence.Elements)
        {
            CheckValueAgainst(boundFact, groupUnion, $"the row of facts of '{declName}'", EmptyScope);
            CheckValueSitesUnder(boundFact, owningFunction: null, hir, moduleFunctions, fallbackScope: EmptyScope);
        }
    }

    private bool CheckTransitionExpectedValue(
        string declName, ImmutableArray<string> typeParams, BoundVerifyRow row,
        Dictionary<string, string> scope, ModuleAnalysis analysis)
    {
        if (TransitionFacts.ExpectedValueType(declName, typeParams) is not { } result)
            return false;
        if (row.Expectation.Equality is { } expected)
            CheckValueAgainst(expected, result, TransitionFacts.ExpectedValuePosition(declName), scope);
        foreach (var item in row.Expectation.PatternItems ?? [])
            if (item.Field is { } field
                && ResolveAssignmentPathType(result, field.Path, analysis, out var fieldOrigin) is { } fieldType)
                CheckValueAgainst(
                    field.Value, fieldType,
                    $"field '{field.Path[field.Path.Length - 1]}' of {TransitionFacts.ExpectedValuePosition(declName)}",
                    scope, fieldOrigin);
        return true;
    }

    private void CheckValueSite(
        BoundNode node,
        BoundScope? scope,
        Dictionary<string, string> scopeNames,
        BoundFunctionDecl? owningFunction,
        BoundModule hir,
        Dictionary<string, FunctionDeclarationSyntax> moduleFunctions)
    {
        var analysis = hir.Analysis;
        switch (node)
        {
            case BoundReturn ret when owningFunction is not null:
                CheckValueAgainst(
                    ret.Value,
                    Spelled(owningFunction.ReturnType),
                    $"the return type of function '{owningFunction.Name}'",
                    scopeNames);
                break;

            case BoundWith with:
            {
                var unwrappedBase = HirBinder.Unwrap(with.Base);
                var baseType = unwrappedBase.Type is { } boundBase
                    ? HirReader.NameHere(boundBase, unwrappedBase.Syntax, analysis)
                    : HirReader.After.TypeNameOf(unwrappedBase.Syntax, scopeNames, analysis);
                if (baseType is null)
                    return;
                var instance = InstanceHere(baseType, unwrappedBase.Type, analysis);
                foreach (var assignment in with.Updates)
                {
                    switch (HirBinder.Unwrap(assignment))
                    {
                        case BoundFieldInit plain:
                        {
                            var fieldType = ResolveAssignmentPathType(
                                instance, plain.Path, analysis, out var fieldOrigin);
                            if (fieldType is null)
                                continue;
                            CheckValueAgainst(
                                plain.Value,
                                fieldType,
                                $"field '{plain.Path[plain.Path.Length - 1]}' of '{baseType}'",
                                scopeNames,
                                fieldOrigin);
                            break;
                        }

                        case BoundIndexedFieldUpdate indexed:
                        {
                            var targetType = ResolveIndexedPathType(
                                instance, indexed.Segments, analysis, out var elementOrigin);
                            if (targetType is null)
                                continue;
                            var last = indexed.Segments[indexed.Segments.Length - 1];
                            var where = last.Index is not null
                                ? $"the element type of field '{last.Field}' of '{baseType}'"
                                : $"field '{last.Field}' of '{baseType}'";
                            CheckValueAgainst(indexed.Value, targetType, where, scopeNames, elementOrigin);
                            break;
                        }
                    }
                }
                break;
            }

            case BoundRecord construct:
                CheckConstruction(construct, scopeNames, analysis);
                break;

            case BoundCall call:
                CheckCall(call, scopeNames, analysis, moduleFunctions);
                CheckIntrinsicArguments(call, scope, scopeNames, hir);
                break;

            case BoundBinary comparison:
                CheckComparisonOperand(comparison.Left, comparison.Right, scope, scopeNames, analysis);
                CheckComparisonOperand(comparison.Right, comparison.Left, scope, scopeNames, analysis);
                break;
        }
    }

    private void CheckConstruction(
        BoundRecord construct,
        Dictionary<string, string> scope,
        ModuleAnalysis analysis)
    {
        var typeName = construct.Written.Head;
        var typeEntry = ResolveTypeEntry(typeName);
        var declaration = typeEntry?.Syntax;
        if (declaration is RecordDeclarationSyntax)
        {
            var instance = construct.Written.Arity > 0
                ? Spelled(construct.Written)
                : InstanceHere(typeName, construct.Type, analysis);
            foreach (var assignment in construct.Fields)
            {
                var fieldType = ResolveAssignmentPathType(
                    instance, assignment.Path, analysis, out var fieldOrigin);
                if (fieldType is null)
                    continue;
                CheckValueAgainst(
                    assignment.Value,
                    fieldType,
                    $"field '{assignment.Path[assignment.Path.Length - 1]}' of '{typeName}'",
                    scope,
                    fieldOrigin);
            }
            return;
        }

        if (QualifiedVariantOf(construct, analysis) is not var (ownerName, variantName))
            return;
        var owner = ResolveValueOwner(ownerName);
        var variant = owner?.Variant(variantName);
        if (owner is null || variant is null)
            return;
        if (owner.IsEnum)
        {
            ReportEnumMemberApplied(owner.Name, variantName, "a record", construct.Location);
            return;
        }
        foreach (var assignment in construct.Fields)
        {
            if (assignment.Path.Length != 1)
                continue;
            var field = FindField(variant, assignment.Path[0]);
            if (field is null)
                continue;
            var (payloadType, payloadOrigin) = PayloadTypeOf(field, owner, construct.Type);
            CheckValueAgainst(
                assignment.Value,
                payloadType,
                $"payload field '{field.Name}' of variant '{owner.Name}.{variant.Name}'",
                scope,
                payloadOrigin);
        }
    }

    private void CheckCall(
        BoundCall call,
        Dictionary<string, string> scope,
        ModuleAnalysis analysis,
        Dictionary<string, FunctionDeclarationSyntax> moduleFunctions)
    {
        string? qualifier;
        string name;
        switch (HirBinder.Unwrap(call.Callee))
        {
            case BoundReference { WrittenName: { } idName }:
                qualifier = null;
                name = idName;
                break;
            case BoundPath { Parts.Length: >= 2 } path:
                name = path.Parts[path.Parts.Length - 1];
                qualifier = string.Join(".", path.Parts.Take(path.Parts.Length - 1));
                break;
            case BoundIt { Applied: BoundDeclarationSymbol subject }
                when analysis.FunctionsByName.TryGetValue(subject.Name, out var underTest):
                WithRules(ValueRules.All, () =>
                {
                    foreach (var (value, type, source) in HirTyping.SubjectArguments(underTest, call))
                        CheckValueAgainst(value, type, source, scope);
                });
                return;
            default:
                return;
        }

        var callee = ResolveCalleeEntry(qualifier, name, moduleFunctions, out var calleeModule);
        if (callee is not null)
        {
            var calleeOrigin = ModuleNamed(calleeModule);
            var count = Math.Min(call.Arguments.Length, callee.Params.Count);
            for (var i = 0; i < count; i++)
            {
                if (callee.Params[i].Type is not { } paramType)
                    continue;
                CheckValueAgainst(
                    call.Arguments[i],
                    WrittenType.Of(paramType),
                    $"parameter '{callee.Params[i].Name}' of function '{callee.Name}'",
                    scope,
                    calleeOrigin);
            }
            return;
        }

        if (QualifiedVariantOf(call, analysis) is not var (ownerName, variantName)
            || RootIsInScope(call.Callee, scope))
            return;
        var owner = ResolveValueOwner(ownerName);
        var variant = owner?.Variant(variantName);
        if (owner is null || variant is null)
            return;
        if (owner.IsEnum)
        {
            ReportEnumMemberApplied(owner.Name, variantName, "a call", call.Location);
            return;
        }
        var payloadCount = Math.Min(call.Arguments.Length, variant.Fields.Count);
        for (var i = 0; i < payloadCount; i++)
        {
            var (payloadType, payloadOrigin) = PayloadTypeOf(variant.Fields[i], owner, call.Type);
            CheckValueAgainst(
                call.Arguments[i],
                payloadType,
                $"payload field '{variant.Fields[i].Name}' of variant '{owner.Name}.{variant.Name}'",
                scope,
                payloadOrigin);
        }
    }

    private void CheckValueAgainst(
        BoundExpr value,
        WrittenType requiredType,
        string position,
        Dictionary<string, string> scope,
        ParsedModule? origin = null) =>
        CheckValueFlow(value, requiredType, position, scope, boundNames: null, origin);

    private void CheckValueFlow(
        BoundExpr value,
        WrittenType requiredType,
        string position,
        Dictionary<string, string> scope,
        HashSet<string>? boundNames,
        ParsedModule? origin,
        bool unionRule = true)
    {
        switch (HirBinder.Unwrap(value))
        {
            // A match arm's expression body parses wrapped in an ExprStatement.
            case BoundBlock { Form: BoundBlockForm.ExpressionStatement, Result: { } exprResult }:
                CheckValueFlow(exprResult, requiredType, position, scope, boundNames, origin, unionRule);
                return;

            case BoundBlock { Form: BoundBlockForm.Statement }:
                return;

            case BoundMatch match:
                foreach (var arm in match.Arms)
                {
                    HashSet<string>? armBound = null;
                    foreach (var bound in arm.Pattern.Binders)
                    {
                        armBound ??= CopyBound(boundNames);
                        armBound.Add(bound.Name);
                    }
                    CheckValueFlow(arm.Body, requiredType, position, scope, armBound ?? boundNames, origin, unionRule);
                }
                return;

            case BoundConditional ifExpr:
                CheckValueFlow(ifExpr.Then, requiredType, position, scope, boundNames, origin, unionRule);
                CheckValueFlow(ifExpr.Else, requiredType, position, scope, boundNames, origin, unionRule);
                return;

            case BoundTable table:
                foreach (var row in table.Rows)
                {
                    HashSet<string>? rowBound = null;
                    foreach (var pattern in row.Patterns)
                    {
                        foreach (var bound in pattern.Binders)
                        {
                            rowBound ??= CopyBound(boundNames);
                            rowBound.Add(bound.Name);
                        }
                    }
                    CheckValueFlow(row.Result, requiredType, position, scope, rowBound ?? boundNames, origin, unionRule);
                }
                return;

            case BoundBlock block:
            {
                foreach (var (expr, armsCrossed, letsCrossed) in ReturnedExpressions(block))
                {
                    var merged = boundNames;
                    foreach (var letName in letsCrossed)
                    {
                        if (ReferenceEquals(merged, boundNames))
                            merged = CopyBound(boundNames);
                        merged!.Add(letName);
                    }
                    foreach (var crossed in armsCrossed)
                    {
                        foreach (var bound in crossed.Pattern.Binders)
                        {
                            if (ReferenceEquals(merged, boundNames))
                                merged = CopyBound(boundNames);
                            merged!.Add(bound.Name);
                        }
                    }
                    CheckValueFlow(expr, requiredType, position, scope, merged, origin, unionRule);
                }
                return;
            }

            case BoundCall call when FoldSeedArgument(call) is { } seed:
                CheckValueFlow(seed, requiredType, position, scope, boundNames, origin, unionRule);
                return;

            case BoundLambda:
                return;

            default:
                CheckLeafValue(value, requiredType, position, scope, boundNames, origin, unionRule);
                return;
        }
    }

    private static List<(BoundExpr Expr, List<BoundMatchArm> ArmsCrossed, List<string> LetsCrossed)> ReturnedExpressions(BoundBlock block)
    {
        var results = new List<(BoundExpr, List<BoundMatchArm>, List<string>)>();
        CollectFromBlock(block, [], [], results);
        return results;
    }

    private static void CollectFromBlock(
        BoundBlock block,
        List<BoundMatchArm> arms,
        List<string> lets,
        List<(BoundExpr Expr, List<BoundMatchArm> ArmsCrossed, List<string> LetsCrossed)> results)
    {
        var letCountBefore = lets.Count;
        foreach (var statement in block.Statements)
        {
            switch (statement)
            {
                case BoundLet let:
                    lets.Add(let.Name);
                    break;
                case BoundIf ifStatement:
                    CollectFromBlock(ifStatement.Then, arms, lets, results);
                    if (ifStatement.Else is not null)
                        CollectFromBlock(ifStatement.Else, arms, lets, results);
                    break;
                case BoundExpressionStatement { Expression: var wrapped }
                    when HirBinder.Unwrap(wrapped) is BoundMatch wrappedMatch:
                    CollectFromStatementMatch(wrappedMatch, arms, lets, results);
                    break;
            }
        }

        if (block.Result is { } trailing)
            results.Add((trailing, [.. arms], [.. lets]));

        lets.RemoveRange(letCountBefore, lets.Count - letCountBefore);
    }

    private static void CollectFromStatementMatch(
        BoundMatch match,
        List<BoundMatchArm> arms,
        List<string> lets,
        List<(BoundExpr Expr, List<BoundMatchArm> ArmsCrossed, List<string> LetsCrossed)> results)
    {
        foreach (var arm in match.Arms)
        {
            arms.Add(arm);
            switch (HirBinder.Unwrap(arm.Body))
            {
                case BoundBlock { Form: BoundBlockForm.Block } armBlock:
                    CollectFromBlock(armBlock, arms, lets, results);
                    break;
                case BoundBlock { Form: BoundBlockForm.Statement, Statements: [BoundIf armIf] }:
                    CollectFromBlock(armIf.Then, arms, lets, results);
                    if (armIf.Else is not null)
                        CollectFromBlock(armIf.Else, arms, lets, results);
                    break;
                case BoundBlock { Form: BoundBlockForm.ExpressionStatement, Result: { } expr }
                    when HirBinder.Unwrap(expr) is BoundMatch nestedWrapped:
                    CollectFromStatementMatch(nestedWrapped, arms, lets, results);
                    break;
                case BoundMatch nested:
                    CollectFromStatementMatch(nested, arms, lets, results);
                    break;
            }
            arms.RemoveAt(arms.Count - 1);
        }
    }

    private static HashSet<string> CopyBound(HashSet<string>? boundNames) =>
        boundNames is null
            ? new HashSet<string>(StringComparer.Ordinal)
            : new HashSet<string>(boundNames, StringComparer.Ordinal);

    private static bool HasToCaseConversion(BoundExpr value)
    {
        for (var at = value; ;)
        {
            switch (at)
            {
                case BoundConversion { Conversion: BoundConversionKind.ToCase }:
                    return true;
                case BoundConversion conversion:
                    at = conversion.Operand;
                    break;
                case BoundLanding landing:
                    at = landing.Operand;
                    break;
                case BoundPresentRead read:
                    at = read.Operand;
                    break;
                default:
                    return false;
            }
        }
    }

    private void CheckLeafValue(
        BoundExpr value,
        WrittenType requiredType,
        string position,
        Dictionary<string, string> scope,
        HashSet<string>? boundNames,
        ParsedModule? origin,
        bool unionRule = true)
    {
        var unwrapped = HirBinder.Unwrap(value);
        requiredType = ResolveContainerShape(requiredType, origin);

        if (_rules != ValueRules.BareOnly)
            CheckScalarLiteralText(unwrapped, requiredType, position, origin);

        if (requiredType.Arguments.Count == 1)
        {
            switch (unwrapped)
            {
                case BoundList listValue when string.Equals(requiredType.Head, "List", StringComparison.Ordinal):
                    foreach (var element in listValue.Elements)
                    {
                        CheckValueFlow(
                            element, requiredType.Arguments[0], $"the element type of {position}",
                            scope, boundNames, origin);
                    }
                    return;
                case BoundSome someValue when string.Equals(requiredType.Head, "Option", StringComparison.Ordinal):
                    CheckValueFlow(
                        someValue.Value, requiredType.Arguments[0], $"the element type of {position}",
                        scope, boundNames, origin);
                    return;
            }
        }

        if (BareVariantSpelling(unwrapped) is { } bareName
            && BareVariantOwners(unwrapped, bareName, scope, boundNames) is { } bareOwners)
        {
            JudgeBareVariant(unwrapped, bareName, bareOwners, requiredType, position, scope, boundNames, origin);
            return;
        }

        if (!unionRule || _rules != ValueRules.All)
            return;

        var required = ResolveUnionEntry(requiredType.Head, origin);
        if (required is null)
            return;

        if (QualifiedVariantOf(unwrapped, _activeAnalysis) is not var (ownerName, variantName))
            return;
        if (RootDeclines(unwrapped, scope, boundNames))
            return;
        var owner = ResolveValueOwner(ownerName);
        if (owner is null)
        {
            ReportOwnerOfAnotherKind(unwrapped, ownerName, variantName, required, position);
            return;
        }
        if (!owner.Declares(variantName))
        {
            if (!owner.SameAs(required))
                ReportOwnerOfAnotherKind(unwrapped, ownerName, variantName, required, position, owner);
            return;
        }
        if (owner.SameAs(required))
            return;
        if (HasToCaseConversion(value)
            || required.TypeCaseOf(owner.Name) is not null)
            return;

        ReportForeignVariant(unwrapped, variantName, [owner], required, position);
    }

    private void ReportForeignVariant(
        BoundExpr value,
        string variantName,
        List<VariantDomain> owners,
        VariantDomain required,
        string position) =>
        _diagnostics.Add(new Diagnostic(
            DiagnosticCodes.ForeignUnionVariantValue,
            ForeignVariantMessage(variantName, owners, required, position,
                required.Declares(variantName) ? _activeAnalysis?.ModuleAliasRemedy(value.Syntax, required.Name, variantName) : null),
            DiagnosticSeverity.Error,
            value.Location));

    private void ReportOwnerOfAnotherKind(
        BoundExpr value, string ownerName, string variantName, VariantDomain required, string position,
        VariantDomain? union = null)
    {
        if (ownerName.IndexOf('.') >= 0
            || !required.Declares(variantName)
            || ResolveTypeEntry(ownerName) is not { } entry)
            return;
        var kind = union is not null
            ? entry.Syntax is TypeAliasDeclarationSyntax ? "alias" : union.IsEnum ? "enum" : entry.Syntax is ErrorDeclarationSyntax ? "error" : "union"
            : entry.Syntax switch
            {
                ShapeDeclarationSyntax => "shape",
                EntityDeclarationSyntax => "entity",
                TraitDeclarationSyntax => "trait",
                TypeAliasDeclarationSyntax => "alias",
                _ => null,
            };
        var applied = value is BoundCall or BoundRecord;
        if (kind is null
            || !applied && entry.Syntax is RecordDeclarationSyntax { Examples: var recordExamples } && recordExamples.Any(e => e.Name == variantName)
            || _activeAnalysis?.DomainsOfModule(entry.ModuleName)?.AliasRejectionsOf(ownerName)?.Declares(variantName) == true)
            return;
        var requiredLabel = required.DeclaringModule is { } module ? $"{module}.{required.Name}" : required.Name;
        var lacks = union is null ? ""
            : entry.Syntax is TypeAliasDeclarationSyntax
                ? $" over the {(union.IsEnum ? "enum" : "union")} '{union.DeclaringModule}.{union.Name}', which declares no '{variantName}'"
                : $", which declares no '{variantName}'";
        var remedy = string.Equals(entry.ModuleName, _currentModule?.Name, StringComparison.Ordinal)
            ? $"or rename the local {kind}"
            : $"or leave '{ownerName}' out of the import of '{entry.ModuleName}'";
        _diagnostics.Add(new Diagnostic(
            DiagnosticCodes.ForeignUnionVariantValue,
            $"Value '{ownerName}.{variantName}' names '{ownerName}', which here is the {kind} " +
            $"'{entry.ModuleName}.{ownerName}'{lacks}, not '{requiredLabel}' — the declared union of {position}. " +
            $"Write the case through an import of '{required.DeclaringModule ?? required.Name}' that reaches " +
            $"'{required.Name}', {remedy}.",
            DiagnosticSeverity.Error,
            value.Location));
    }

    internal static string ForeignVariantMessage(
        string variantName, List<VariantDomain> owners, VariantDomain required, string position,
        string? moduleAliasRemedy = null)
    {
        var nameCollision = owners.Any(o => string.Equals(o.Name, required.Name, StringComparison.Ordinal));
        var labels = OwnerLabels([.. owners, required]);
        var ownerLabel = string.Join(" and ", labels.Take(owners.Count).Select(l => $"'{l}'"));
        var requiredLabel = labels[^1];

        var fix = nameCollision
            ? $"they are different declarations that share a name — the value must come from " +
              $"'{requiredLabel}'"
            : required.Declares(variantName)
                ? $"qualify it with '{required.Name}'"
                : $"use a variant of '{required.Name}'";
        return $"Value '{variantName}' is a variant of {ownerLabel}, not of '{requiredLabel}' — the declared " +
            $"union of {position}. The value can never be a '{requiredLabel}'"
            + (moduleAliasRemedy is not null ? $". {moduleAliasRemedy}." : $"; {fix}.");
    }

    private VariantDomain? ResolveUnionEntry(string typeName, ParsedModule? origin)
    {
        if (origin is not null && !ReferenceEquals(origin, _currentModule))
            return ResolveUnionInOrigin(typeName, origin);

        return VariantDomains.ResolveThroughAliases<VariantDomain>(
            typeName,
            _currentModule?.Name,
            stepAtHome: name =>
            {
                var entry = ResolveTypeEntry(name, includeErrorTypes: true);
                var domain = VariantDomains.DomainOf(entry, _symbols);
                if (domain is not null)
                    return (domain, null, null);
                return entry?.Syntax is TypeAliasDeclarationSyntax { BaseType: { } baseType }
                    ? (null, WrittenType.Of(baseType), entry.ModuleName)
                    : (null, null, null);
            },
            stepInDeclaringModule: ResolveUnionStepInOrigin,
            out _);
    }

    private VariantDomain? ResolveUnionInOrigin(string typeName, ParsedModule origin)
    {
        return VariantDomains.ResolveThroughAliases<VariantDomain>(
            typeName,
            origin.Name,
            stepAtHome: name => StepInOrigin(name, origin),
            stepInDeclaringModule: ResolveUnionStepInOrigin,
            out _);
    }

    private (VariantDomain? Domain, WrittenType? AliasBase, string? DeclaringModule) StepInOrigin(
        string name, ParsedModule origin)
    {
        var scope = OriginScopeOf(origin);
        if (scope.LookupDomain(name) is { } domain)
            return (domain, null, null);
        var alias = scope.LookupAlias(name);
        return alias is null ? (null, null, null) : (null, alias.Value.Base, alias.Value.DeclaringModule);
    }

    private (VariantDomain? Domain, WrittenType? AliasBase, string? DeclaringModule) ResolveUnionStepInOrigin(
        string name, string moduleName)
    {
        var module = ModuleNamed(moduleName);
        return module is null ? (null, null, null) : StepInOrigin(name, module);
    }

    private SymbolEntry? ResolveTypeEntry(string typeName, bool includeErrorTypes = false)
    {
        if (_currentModule is not null && OriginScopeOf(_currentModule).IsAmbiguous(typeName))
            return null;
        return _symbols.ResolveType(typeName, includeErrorTypes);
    }

    private FunctionDeclarationSyntax? ResolveCalleeEntry(
        string? qualifier,
        string name,
        Dictionary<string, FunctionDeclarationSyntax> moduleFunctions,
        out string? declaringModule)
    {
        declaringModule = null;
        if (_currentModule is not null)
        {
            var spelling = qualifier is null
                ? name
                : LastPathSegment(qualifier) + "." + name;
            if (OriginScopeOf(_currentModule).IsAmbiguousFunction(spelling))
                return null;
        }
        return RejectionSites.ResolveCallee(
            qualifier, name, _symbols, moduleFunctions, out declaringModule);
    }

    private static string LastPathSegment(string path)
    {
        var index = path.LastIndexOf('.');
        return index < 0 ? path : path.Substring(index + 1);
    }

    private sealed class OriginScope
    {
        private readonly VariantDomainIndex _domains;
        private readonly Dictionary<string, (WrittenType Base, string DeclaringModule)> _aliasBases;
        private readonly Dictionary<string, Aggregate> _aggregates;
        private readonly HashSet<string> _ambiguous;
        private readonly HashSet<string> _ambiguousFunctions;

        internal OriginScope(
            VariantDomainIndex domains,
            Dictionary<string, (WrittenType Base, string DeclaringModule)> aliasBases,
            Dictionary<string, Aggregate> aggregates,
            HashSet<string> ambiguous,
            HashSet<string> ambiguousFunctions)
        {
            _domains = domains;
            _aliasBases = aliasBases;
            _aggregates = aggregates;
            _ambiguous = ambiguous;
            _ambiguousFunctions = ambiguousFunctions;
        }

        public bool IsAmbiguous(string name) => _ambiguous.Contains(name);

        public bool IsAmbiguousFunction(string spelling) => _ambiguousFunctions.Contains(spelling);

        public VariantDomain? LookupDomain(string name) =>
            _ambiguous.Contains(name) ? null : _domains.DomainOf(name);

        public (WrittenType Base, string DeclaringModule)? LookupAlias(string name) =>
            !_ambiguous.Contains(name) && _aliasBases.TryGetValue(name, out var found)
                ? found
                : null;

        public Aggregate? LookupAggregate(string name) =>
            !_ambiguous.Contains(name) && _aggregates.TryGetValue(name, out var aggregate)
                ? aggregate
                : null;
    }

    private sealed record Aggregate(RecordDeclarationSyntax Declaration, ParsedModule Owner);

    private Dictionary<ParsedModule, OriginScope>? _originScopes;
    private IReadOnlyDictionary<string, ParsedModule>? _allModuleLookup;

    private OriginScope OriginScopeOf(ParsedModule origin)
    {
        _originScopes ??= new Dictionary<ParsedModule, OriginScope>(NodeIdentityComparer.Instance);
        if (_originScopes.TryGetValue(origin, out var cached))
            return cached;
        var placeholder = new OriginScope(
            new VariantDomainIndex([]),
            new Dictionary<string, (WrittenType Base, string DeclaringModule)>(StringComparer.Ordinal),
            new Dictionary<string, Aggregate>(StringComparer.Ordinal),
            new HashSet<string>(StringComparer.Ordinal),
            new HashSet<string>(StringComparer.Ordinal));
        _originScopes[origin] = placeholder;

        var allModules = ActiveAllModules;
        _allModuleLookup ??= allModules.Count > 0
            ? ModuleVisibility.BuildModuleLookup(allModules)
            : null;
        var domains = _activeAnalysis?.DomainsOfModule(origin.Name)
            ?? VariantDomains.BuildIndex(origin, allModules.Count > 0 ? allModules : null, _allModuleLookup);

        var aliasBases = new Dictionary<string, (WrittenType Base, string DeclaringModule)>(StringComparer.Ordinal);
        var aggregates = new Dictionary<string, Aggregate>(StringComparer.Ordinal);
        var originTable = _symbolTables is not null
            && _symbolTables.TryGetValue(origin.Name, out var found)
                ? found
                : ReferenceEquals(origin, _currentModule) ? _symbols : null;
        var ambiguous = originTable is null
            ? new HashSet<string>(StringComparer.Ordinal)
            : new HashSet<string>(originTable.ContestedTypeNames, StringComparer.Ordinal);
        var ambiguousFunctions = originTable is null
            ? new HashSet<string>(StringComparer.Ordinal)
            : new HashSet<string>(originTable.ContestedFunctionNames, StringComparer.Ordinal);

        void AddDeclarations(ParsedModule module, HashSet<string>? nameFilter)
        {
            if (VariantDomains.TryModuleSyntax(module) is not { } moduleSyntax)
                return;
            foreach (var declaration in moduleSyntax.Declarations)
            {
                var name = declaration switch
                {
                    TypeAliasDeclarationSyntax a => a.Name,
                    ShapeDeclarationSyntax sh => sh.Name,
                    EntityDeclarationSyntax e => e.Name,
                    UnionDeclarationSyntax u => u.Name,
                    EnumDeclarationSyntax en => en.Name,
                    ErrorDeclarationSyntax er => er.Name,
                    _ => null,
                };
                if (name is null || (nameFilter is not null && !nameFilter.Contains(name)))
                    continue;

                switch (declaration)
                {
                    case TypeAliasDeclarationSyntax { BaseType: { } baseType } when !aliasBases.ContainsKey(name):
                        aliasBases[name] = (WrittenType.Of(baseType), module.Name);
                        break;
                    case RecordDeclarationSyntax record when !aggregates.ContainsKey(name):
                        aggregates[name] = new Aggregate(record, module);
                        break;
                }
            }
        }

        AddDeclarations(origin, nameFilter: null);
        if (allModules.Count > 0 && VariantDomains.TryModuleSyntax(origin) is { } originSyntax)
        {
            foreach (var import in originSyntax.Imports)
            {
                foreach (var imported in allModules)
                {
                    if (!string.Equals(imported.Name, import.ModulePath, StringComparison.Ordinal)
                        || ReferenceEquals(imported, origin))
                    {
                        continue;
                    }
                    AddDeclarations(
                        imported,
                        import.TypeList.Count > 0
                            ? new HashSet<string>(import.TypeList, StringComparer.Ordinal)
                            : null);
                }
            }
        }

        var scope = new OriginScope(
            domains, aliasBases, aggregates, ambiguous, ambiguousFunctions);
        _originScopes[origin] = scope;
        return scope;
    }

    private ParsedModule? ModuleNamed(string? moduleName)
    {
        if (moduleName is null)
            return null;
        if (_currentModule is not null
            && string.Equals(_currentModule.Name, moduleName, StringComparison.Ordinal))
        {
            return _currentModule;
        }
        foreach (var module in ActiveAllModules)
            if (string.Equals(module.Name, moduleName, StringComparison.Ordinal))
                return module;
        return null;
    }

    private ParsedModule? _currentModule;

    private void ReportEnumMemberApplied(string owner, string member, string form, SourceLocation location) =>
        _diagnostics.Add(new Diagnostic(
            DiagnosticCodes.EnumMemberApplied,
            $"Enum member '{owner}.{member}' is a constant and cannot be applied as {form}. "
            + $"An enum member carries no payload; write '{owner}.{member}'.",
            DiagnosticSeverity.Error,
            location));

    private VariantDomain? ResolveValueOwner(string ownerName) =>
        ownerName.IndexOf('.') >= 0 && _activeAnalysis is { } analysis
            ? analysis.ConstructType(WrittenType.Simple(ownerName)) is { } qualified
                ? analysis.VariantDomainOf(qualified, analysis.VariantInjectionScope())
                : null
            : ResolveUnionEntry(ownerName[(ownerName.LastIndexOf('.') + 1)..], _currentModule);

    private const int AliasChainDepthCap = 32;

    private static VariantField? FindField(VariantCase variant, string name)
    {
        for (var i = 0; i < variant.Fields.Count; i++)
        {
            if (string.Equals(variant.Fields[i].Name, name, StringComparison.Ordinal))
                return variant.Fields[i];
        }
        return null;
    }

    private bool RootIsInScope(BoundExpr value, Dictionary<string, string> scope) =>
        HirBinder.Unwrap(value) switch
        {
            BoundPath { Parts.Length: >= 1 } q => scope.ContainsKey(q.Parts[0]) || _siteBinders?.Contains(q.Parts[0]) == true,
            BoundCall c => RootIsInScope(c.Callee, scope),
            BoundMemberAccess m => RootIsInScope(m.Object, scope),
            BoundReference { WrittenName: { } name } => scope.ContainsKey(name) || _siteBinders?.Contains(name) == true,
            BoundFieldReference { WrittenWithSelf: true, WrittenPath: { Count: >= 1 } parts } =>
                scope.ContainsKey(parts[0]) || _siteBinders?.Contains(parts[0]) == true,
            _ => false,
        };

    private bool RootDeclines(
        BoundExpr value, Dictionary<string, string> scope, HashSet<string>? boundNames)
    {
        if (RootIsInScope(value, scope))
            return true;
        if (boundNames is null || boundNames.Count == 0)
            return false;
        return HirBinder.Unwrap(value) switch
        {
            BoundPath { Parts.Length: >= 1 } q => boundNames.Contains(q.Parts[0]),
            BoundCall c => RootDeclines(c.Callee, scope, boundNames),
            BoundMemberAccess m => RootDeclines(m.Object, scope, boundNames),
            BoundReference { WrittenName: { } name } => boundNames.Contains(name),
            BoundFieldReference { WrittenWithSelf: true, WrittenPath: { Count: >= 1 } parts } => boundNames.Contains(parts[0]),
            _ => false,
        };
    }

    private sealed class NodeIdentityComparer : IEqualityComparer<ParsedModule>
    {
        public static readonly NodeIdentityComparer Instance = new();
        public bool Equals(ParsedModule? x, ParsedModule? y) => ReferenceEquals(x, y);
        public int GetHashCode(ParsedModule obj) =>
            System.Runtime.CompilerServices.RuntimeHelpers.GetHashCode(obj);
    }

    private WrittenType? ResolveIndexedPathType(
        WrittenType root,
        ImmutableArray<BoundPathSegment> segments,
        ModuleAnalysis analysis,
        out ParsedModule? origin)
    {
        WrittenType? current = null;
        origin = _currentModule;
        foreach (var segment in segments)
        {
            current = ResolveAssignmentPathType(
                current ?? root, ImmutableArray.Create(segment.Field), analysis, out origin, rootOrigin: origin);
            if (current is null)
                return null;
            if (segment.Index is not null)
            {
                current = ElementTypeOf(ResolveContainerShape(current, origin));
                if (current is null)
                    return null;
            }
        }
        return current;
    }

    /// <summary>The type <paramref name="name"/> with the type arguments of <paramref name="instance"/>, each as this
    /// module spells it.</summary>
    private static WrittenType InstanceHere(string name, BoundType? instance, ModuleAnalysis analysis) =>
        instance is null || instance.TypeArguments.Count == 0
            ? WrittenType.Simple(name)
            : WrittenType.Of(new TypeName(name, [.. instance.TypeArguments.Select(argument =>
                analysis.ConstructType(argument.Name) is { } here && ModuleAnalysis.SameType(here, argument)
                    ? argument.Name
                    : UnreadArgument)]));

    private static readonly TypeName UnreadArgument = TypeName.Simple(ModuleAnalysis.ParameterTypeName(""));

    /// <summary>The type a member declared <paramref name="declared"/> in <paramref name="owner"/> takes in
    /// <paramref name="instance"/>, and the module that resolves it. A type parameter is the instance's argument, never a
    /// declaration of its name, and names nothing while the instance gives no argument.</summary>
    private static (WrittenType Type, ParsedModule? Origin) MemberTypeOf(
        WrittenType declared, ParsedModule? owner, IReadOnlyList<string> typeParams, WrittenType? instance, ParsedModule? instanceOrigin)
    {
        if (typeParams.Count == 0)
            return (declared, owner);
        if (declared.Arguments.Count == 0)
        {
            for (var i = 0; i < typeParams.Count; i++)
                if (string.Equals(typeParams[i], declared.Head, StringComparison.Ordinal))
                    return instance?.Arguments.Count == typeParams.Count
                        ? (instance.Arguments[i], instanceOrigin)
                        : (WrittenType.Of(UnreadArgument, declared.Location), owner);
            return (declared, owner);
        }

        // Only a container's values are read on, so they alone take the instance's arguments with their module.
        var origin = owner;
        var arguments = new List<TypeName>(declared.Arguments.Count);
        for (var i = 0; i < declared.Arguments.Count; i++)
        {
            var isValue = declared.Head is "List" or "Option" or "Map" && i == declared.Arguments.Count - 1;
            var (argument, argumentOrigin) = MemberTypeOf(
                declared.Arguments[i], owner, typeParams, isValue ? instance : null, instanceOrigin);
            if (isValue)
                origin = argumentOrigin;
            arguments.Add(argument.Name);
        }
        return (WrittenType.Of(new TypeName(declared.Head, arguments), declared.Location), origin);
    }

    private (WrittenType Type, ParsedModule? Origin) PayloadTypeOf(VariantField field, VariantDomain owner, BoundType? instance)
    {
        var built = _activeAnalysis is { } analysis ? InstanceHere(owner.Name, instance, analysis) : null;
        return MemberTypeOf(field.Type, ModuleNamed(owner.DeclaringModule), owner.TypeParameters, built, _currentModule);
    }

    private WrittenType ResolveContainerShape(WrittenType declared, ParsedModule? origin)
    {
        var foreign = origin is not null && !ReferenceEquals(origin, _currentModule)
            ? OriginScopeOf(origin)
            : null;

        var current = declared;
        for (var depth = 0; depth < AliasChainDepthCap; depth++)
        {
            if (current.Arguments.Count > 0)
                return current;

            if (foreign is not null)
            {
                var foreignAlias = foreign.LookupAlias(current.Head);
                if (foreignAlias is null)
                    return declared;
                current = foreignAlias.Value.Base;
                continue;
            }

            if (ResolveTypeEntry(current.Head)?.Syntax is TypeAliasDeclarationSyntax { BaseType: { } baseType })
            {
                current = WrittenType.Of(baseType);
                continue;
            }

            return declared;
        }
        return declared;
    }

    private string ResolveScalarBaseName(WrittenType declared, ParsedModule? origin)
    {
        var foreign = origin is not null && !ReferenceEquals(origin, _currentModule)
            ? OriginScopeOf(origin)
            : null;

        var current = declared;
        for (var depth = 0; depth < AliasChainDepthCap; depth++)
        {
            if (current.Arguments.Count > 0)
                return current.Head;

            if (foreign is not null)
            {
                var foreignAlias = foreign.LookupAlias(current.Head);
                if (foreignAlias is null)
                    return current.Head;
                current = foreignAlias.Value.Base;
                continue;
            }

            if (ResolveTypeEntry(current.Head)?.Syntax is TypeAliasDeclarationSyntax { BaseType: { } baseType })
            {
                current = WrittenType.Of(baseType);
                continue;
            }

            return current.Head;
        }
        return current.Head;
    }

    private void CheckScalarLiteralText(
        BoundExpr value, WrittenType requiredType, string position, ParsedModule? origin)
    {
        if (value is not BoundLiteral { Kind: Syntax.LiteralKind.String } literal)
            return;
        var baseName = ResolveScalarBaseName(requiredType, origin);
        if (baseName is null)
            return;
        var refusal = ScalarLiteralTextRules.Check(
            baseName, literal.Value, $"the declared type of {position}", literal.Location);
        if (refusal is not null)
            _diagnostics.Add(refusal);
    }

    private static WrittenType? ElementTypeOf(WrittenType container) => container switch
    {
        { Head: "List", Arguments.Count: 1 } => container.Arguments[0],
        { Head: "Map", Arguments.Count: 2 } => container.Arguments[1],
        _ => null,
    };

    private WrittenType? ResolveAssignmentPathType(
        WrittenType root,
        ImmutableArray<string> path,
        ModuleAnalysis analysis,
        out ParsedModule? origin,
        ParsedModule? rootOrigin = null)
    {
        WrittenType? current = null;
        origin = rootOrigin ?? _currentModule;
        foreach (var segment in path)
        {
            var aggregate = ResolveAggregate((current ?? root).Head, origin);
            var declared = aggregate?.Declaration.Fields.FirstOrDefault(f =>
                string.Equals(f.Name, segment, StringComparison.Ordinal))?.Type;
            if (declared is not null)
            {
                (current, origin) = MemberTypeOf(
                    WrittenType.Of(declared), aggregate!.Owner, aggregate.Declaration.TypeParams, current ?? root, origin);
                continue;
            }

            var next = origin is null || ReferenceEquals(origin, _currentModule)
                ? HirReader.ResolveMember((current ?? root).Head, segment, analysis)
                : null;
            if (next is null)
            {
                origin = null;
                return null;
            }
            origin = _currentModule;
            current = WrittenType.Simple(next);
        }
        return current;
    }

    private Aggregate? ResolveAggregate(string typeName, ParsedModule? origin)
    {
        if (origin is null || ReferenceEquals(origin, _currentModule))
        {
            if (ResolveTypeEntry(typeName) is not { Syntax: RecordDeclarationSyntax record } entry)
                return null;
            var owner = ModuleNamed(entry.ModuleName) ?? _currentModule;
            return owner is null ? null : new Aggregate(record, owner);
        }

        return OriginScopeOf(origin).LookupAggregate(typeName);
    }
}
