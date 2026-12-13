using Trulic.Compiler.Analysis.Binding;
using Trulic.Compiler.Ast;
using Trulic.Compiler.Diagnostics;
using Trulic.Compiler.Hir;
using Trulic.Compiler.Syntax;

namespace Trulic.Compiler.Analysis;

public sealed partial class TypeChecker
{
    private void CheckForeignVariantValues(ModuleDecl module)
    {
        var roots = CodeRootEnumerator.Enumerate(module, _activeAnalysis?.BuiltOver).ToList();
        var hasDeclarationSurface = module.Declarations.Any(d =>
            (d is ShapeDecl s && (s.Examples.Count > 0 || s.Transitions is not null))
            || (d is EntityDecl e && (e.Examples.Count > 0 || e.Transitions is not null))
            || d is UnionDecl { Transitions: not null }
            || (d is FunctionDecl f && (f.VerifyBlocks.Count > 0 || f.ForallBlocks.Count > 0))
            || (d is TypeAliasDecl a && a.VerifyBlocks.Count > 0));
        if (roots.Count == 0 && !hasDeclarationSurface)
            return;

        _currentModule = module;
        var analysis = _activeAnalysis!;
        var moduleFunctions = RejectionSites.IndexModuleFunctions(module);
        _bareModuleFunctions = moduleFunctions;
        CollectSubjectMembers(module, analysis);
        var bodiedFunctions = module.Declarations
            .OfType<FunctionDecl>()
            .Where(f => f.Body is not null)
            .ToList();

        foreach (var root in roots)
        {
            FunctionDecl? owningFunction = null;
            foreach (var fn in bodiedFunctions)
            {
                if (ReferenceEquals(fn.Body, root.Node))
                {
                    owningFunction = fn;
                    break;
                }
            }

            var annotatedLets = new Dictionary<AstNode, LetStatement>(NodeIdentityComparer.Instance);
            CollectAnnotatedLets(root.Node, annotatedLets);
            var select = annotatedLets.Count == 0
                ? IsValuePositionSite
                : (Func<AstNode, bool>)(n => IsValuePositionSite(n) || annotatedLets.ContainsKey(n));

            foreach (var site in HirReader.After.Collect(root, analysis, select))
            {
                _siteBinders = site.Binders;
                if (annotatedLets.TryGetValue(site.Node, out var let))
                {
                    CheckValueAgainst(
                        site.Node,
                        let.TypeAnnotation!,
                        $"the annotated binding '{let.Name}'",
                        site.Scope);
                }
                CheckValueSite(site, owningFunction, analysis, moduleFunctions);
                _siteBinders = null;
            }

            if (owningFunction is not null)
            {
                CheckValueAgainst(
                    owningFunction.Body!,
                    owningFunction.ReturnType,
                    $"the return type of function '{owningFunction.Name}'",
                    root.Scope);
            }
        }

        foreach (var decl in module.Declarations)
        {
            switch (decl)
            {
                case ShapeDecl shape:
                    if (shape.Transitions is not null)
                    {
                        CheckTransitionUpdates(shape.Name, shape.Fields, shape.Transitions, analysis);
                        CheckTransitionVerifyInputs(
                            shape.Name, shape.TypeParams, shape.Fields, shape.Transitions, analysis, moduleFunctions);
                    }
                    CheckExampleBlocks(shape, shape.Name, shape.Examples, analysis, moduleFunctions);
                    break;
                case EntityDecl entity:
                    if (entity.Transitions is not null)
                    {
                        CheckTransitionUpdates(entity.Name, entity.Fields, entity.Transitions, analysis);
                        CheckTransitionVerifyInputs(
                            entity.Name, entity.TypeParams, entity.Fields, entity.Transitions, analysis, moduleFunctions);
                    }
                    CheckExampleBlocks(entity, entity.Name, entity.Examples, analysis, moduleFunctions);
                    break;
                case UnionDecl { Transitions: { } unionTransitions } union:
                    CheckTransitionUpdates(union.Name, [], unionTransitions, analysis);
                    CheckTransitionVerifyInputs(union.Name, union.TypeParams, [], unionTransitions, analysis, moduleFunctions);
                    break;
                case FunctionDecl fn:
                    CheckVerifyRowInputs(fn, analysis, moduleFunctions);
                    break;
                case TypeAliasDecl alias:
                    CheckAliasVerifyInputs(alias, analysis, moduleFunctions);
                    break;
            }
        }

        ReportUnresolvedBareVariants(module, analysis);
    }

    private void CheckExampleBlocks(
        AstNode declaration,
        string declName,
        IReadOnlyList<ExampleBlock> examples,
        ModuleAnalysis analysis,
        Dictionary<string, FunctionDecl> moduleFunctions)
    {
        if (examples.Count == 0)
            return;

        var emptyScope = new Dictionary<string, string>(StringComparer.Ordinal);
        foreach (var example in examples)
        {
            var substitution = example.Type is { } spelled && spelled.Name == declName
                ? BuildTypeSubstitution(declaration, spelled)
                : null;
            foreach (var assignment in example.Assignments)
            {
                var fieldType = ResolveAssignmentPathType(
                    declName, assignment.Path, analysis, out var fieldOrigin);
                if (fieldType is not null)
                {
                    var substituted = Substitute(fieldType, substitution);
                    if (!ReferenceEquals(substituted, fieldType))
                        fieldOrigin = _currentModule;
                    CheckValueAgainst(
                        assignment.Value,
                        substituted,
                        $"field '{assignment.Path[assignment.Path.Count - 1]}' of '{declName}'",
                        emptyScope,
                        fieldOrigin);
                }

                foreach (var site in HirReader.After.Collect(
                    assignment.Value, emptyScope, analysis, [], IsValuePositionSite))
                {
                    CheckValueSite(site, owningFunction: null, analysis, moduleFunctions);
                }
            }
        }
    }

    private void CheckTransitionUpdates(
        string declName,
        IReadOnlyList<FieldDecl> fields,
        TransitionsBlock transitions,
        ModuleAnalysis analysis)
    {
        var fieldScope = new Dictionary<string, string>(StringComparer.Ordinal);
        foreach (var field in fields)
            fieldScope[field.Name] = field.Type.Name;
        // A union block's state is the union itself; a shape's is its field.
        var stateType = transitions.TargetField is null
            ? TypeRef.Simple(declName)
            : fields.FirstOrDefault(f => string.Equals(f.Name, transitions.TargetField, StringComparison.Ordinal))?.Type;

        var closed = new Dictionary<string, string>(StringComparer.Ordinal);
        foreach (var assignment in transitions.InitRecord ?? [])
        {
            var fieldType = ResolveAssignmentPathType(
                declName, assignment.Path, analysis, out var fieldOrigin);
            if (fieldType is null)
                continue;
            CheckValueAgainst(
                assignment.Value,
                fieldType,
                $"field '{assignment.Path[assignment.Path.Count - 1]}' of '{declName}'",
                closed,
                fieldOrigin);
        }

        UnionDecl? UnionNamed(string union) => _symbols.ResolveType(union)?.Declaration as UnionDecl;
        var members = transitions.Entries
            .Select(entry => (Entry: entry, Group: (HandlesGroup?)null, Names: entry.Params.Select(p => (p.Name, Type: p.Type.Name)).ToList()))
            .Concat(transitions.Handles.SelectMany(group => group.Facts.Select(fact => (
                Entry: fact,
                Group: (HandlesGroup?)group,
                Names: fact.Binding is { } binding
                    ? [(binding, TransitionPatterns.HeldBy(group.Union.Name, UnionNamed(group.Union.Name), fact.Name, group.Union).TypeName)]
                    : new List<(string Name, string Type)>()))));
        IReadOnlyList<FieldDecl>? FieldsOf(string type) => _symbols.ResolveType(type)?.Declaration switch
        {
            ShapeDecl shape => shape.Fields,
            EntityDecl entity => entity.Fields,
            _ => null,
        };
        foreach (var (entry, group, names) in members)
        {
            var entryScope = new Dictionary<string, string>(fieldScope, StringComparer.Ordinal);
            foreach (var (name, type) in names)
                entryScope[name] = type;

            foreach (var arrow in entry.Arrows)
            {
                var scope = entryScope;
                if (TransitionPatterns.ArrowScope(entry.HeadPattern, group, arrow.SourcePatterns,
                        transitions.WholeRecord ? null : stateType, UnionNamed, FieldsOf) is { Count: > 0 } bound)
                {
                    scope = new Dictionary<string, string>(entryScope, StringComparer.Ordinal);
                    foreach (var (binder, typeName, _) in bound)
                    {
                        if (typeName is null) scope.Remove(binder);
                        else scope[binder] = typeName;
                    }
                }
                CheckTransitionTargetPayload(arrow, stateType, scope);
                foreach (var update in arrow.WithUpdates)
                {
                    var fieldType = ResolveAssignmentPathType(
                        declName, update.Path, analysis, out var fieldOrigin);
                    if (fieldType is null)
                        continue;
                    CheckValueAgainst(
                        update.Value,
                        fieldType,
                        $"field '{update.Path[update.Path.Count - 1]}' of '{declName}'",
                        scope,
                        fieldOrigin);
                }
            }
        }
    }

    private static IEnumerable<(IReadOnlyList<VerifyAssertion> Rows, IReadOnlyDictionary<string, string> Scope, string Kind)>
        RowsOf(FunctionDecl fn)
    {
        var closed = new Dictionary<string, string>(StringComparer.Ordinal);
        foreach (var block in fn.VerifyBlocks) yield return (block.Assertions, closed, "verify");
        foreach (var block in fn.ForallBlocks)
            yield return (block.Assertions,
                ExpressionRootEnumerator.ClaimScope(block.Bindings, fn).Scope, "forall");
    }

    private void CheckVerifyRowInputs(
        FunctionDecl fn,
        ModuleAnalysis analysis,
        Dictionary<string, FunctionDecl> moduleFunctions)
    {
        foreach (var (assertions, emptyScope, rowKind) in RowsOf(fn))
        {
            foreach (var assertion in assertions)
            {
                foreach (var slot in DeclaredRowSlots(assertion, analysis))
                {
                    var what = slot.Kind == RowSlotKind.Capability ? "capability" : "parameter";
                    CheckValueAgainst(
                        slot.Input,
                        slot.Declared!,
                        $"{what} '{slot.Name}' of function '{fn.Name}'",
                        emptyScope);
                }

                if (assertion.Expected.EqualityValue is { } expected)
                {
                    CheckValueFlow(
                        expected,
                        ExternContracts.GetSuccessType(fn),
                        $"the expected value of a {rowKind} row on function '{fn.Name}'",
                        emptyScope,
                        boundNames: null,
                        origin: null,
                        unionRule: false);
                }
                CheckExpectationValues(
                    assertion.Expected, ExternContracts.GetSuccessType(fn), $"function '{fn.Name}'",
                    analysis, moduleFunctions, equalityValueChecked: true,
                    ExternContracts.GetEffectiveRejects(fn)?.Name, emptyScope, rowKind, subject: fn);

                foreach (var input in assertion.Inputs)
                {
                    var sites = HirReader.After.Collect(
                        input, emptyScope, analysis, [], IsValuePositionSite);
                    foreach (var site in sites)
                        CheckValueSite(site, owningFunction: null, analysis, moduleFunctions);
                }
            }
        }
    }

    private void CheckAliasVerifyInputs(
        TypeAliasDecl alias,
        ModuleAnalysis analysis,
        Dictionary<string, FunctionDecl> moduleFunctions)
    {
        var emptyScope = new Dictionary<string, string>(StringComparer.Ordinal);
        var baseType = alias.BaseType;
        foreach (var assertion in alias.VerifyBlocks.SelectMany(b => b.Assertions))
        {
            foreach (var slot in DeclaredRowSlots(assertion, analysis))
                CheckValueAgainst(
                    slot.Input, slot.Declared!,
                    $"input of type alias '{alias.Name}'", emptyScope);

            if (assertion.Expected.EqualityValue is { } expected)
                CheckValueFlow(
                    expected, baseType,
                    $"the expected value of a verify row on type alias '{alias.Name}'",
                    emptyScope, boundNames: null, origin: null, unionRule: false);
            CheckExpectationValues(
                assertion.Expected, baseType, $"type alias '{alias.Name}'",
                analysis, moduleFunctions, equalityValueChecked: true);

            foreach (var input in assertion.Inputs)
                foreach (var site in HirReader.After.Collect(
                    input, emptyScope, analysis, [], IsValuePositionSite))
                    CheckValueSite(site, owningFunction: null, analysis, moduleFunctions);
        }
    }

    private static IEnumerable<RowSlot> DeclaredRowSlots(VerifyAssertion assertion, ModuleAnalysis analysis) =>
        analysis.Facts.RowSlotsOf(assertion).Where(slot => slot.Declared is not null);

    private static string TransitionSlotPosition(
        RowSlot slot, string entryName, string declName) => slot.Kind switch
    {
        RowSlotKind.Receiver => $"the subject '{declName}' of transition '{entryName}'",
        RowSlotKind.Capability => $"capability '{slot.Name}' of transition '{entryName}'",
        _ => $"parameter '{slot.Name}' of transition '{entryName}'",
    };

    private void CheckTransitionVerifyInputs(
        string declName,
        IReadOnlyList<string> typeParams,
        IReadOnlyList<FieldDecl> fields,
        TransitionsBlock transitions,
        ModuleAnalysis analysis,
        Dictionary<string, FunctionDecl> moduleFunctions)
    {
        if (transitions.VerifyBlocks.Count == 0 && transitions.ForallBlocks.Count == 0)
            return;

        // A claim row (#744) sees what its claim binds, as a function's does.
        var closed = new Dictionary<string, string>(StringComparer.Ordinal);
        var host = TypeRef.Simple(declName);
        var blocks = transitions.VerifyBlocks
            .Select(block => (block.Assertions, Scope: (IReadOnlyDictionary<string, string>)closed))
            .Concat(transitions.ForallBlocks.Select(block => (
                block.Assertions,
                Scope: (IReadOnlyDictionary<string, string>)TransitionClaims.Scope(block, transitions, host).Scope)));
        foreach (var (assertions, emptyScope) in blocks)
        {
            foreach (var assertion in assertions)
            {
                if (assertion.TransitionHead() is not { } call)
                {
                    CheckFactRow(declName, typeParams, fields, transitions, assertion, analysis, moduleFunctions);
                    continue;
                }
                var entryName = ((IdentifierExpr)call.Target).Name;

                foreach (var slot in DeclaredRowSlots(assertion, analysis))
                {
                    CheckValueAgainst(
                        slot.Input,
                        slot.Declared!,
                        TransitionSlotPosition(slot, entryName, declName),
                        emptyScope);
                }

                foreach (var site in HirReader.After.Collect(call, emptyScope, analysis, [], IsValuePositionSite))
                {
                    if (ReferenceEquals(site.Node, call))
                        continue; // the entry call itself is not a function/variant call
                    CheckValueSite(site, owningFunction: null, analysis, moduleFunctions);
                }

                var expectedChecked = CheckTransitionExpectedValue(declName, typeParams, assertion, emptyScope, analysis);
                var error = TransitionRejections.BlockError(transitions, analysis);
                CheckExpectationValues(
                    assertion.Expected, TypeRef.Simple(declName), $"'{declName}'",
                    analysis, moduleFunctions, equalityValueChecked: expectedChecked,
                    error?.Name, patternItemsChecked: expectedChecked,
                    rejectsChannels: error is null ? null : RejectionHeads.SingleChannel(error));
            }
        }
    }

    private void CheckFactRow(
        string declName,
        IReadOnlyList<string> typeParams,
        IReadOnlyList<FieldDecl> fields,
        TransitionsBlock transitions,
        VerifyAssertion assertion,
        ModuleAnalysis analysis,
        Dictionary<string, FunctionDecl> moduleFunctions)
    {
        if (TransitionFacts.SequenceOf(assertion) is not { } sequence)
            return;
        var closed = new Dictionary<string, string>(StringComparer.Ordinal);
        if (TransitionFacts.FromStateOf(assertion) is { } from
            && TransitionFacts.FromStateType(declName, fields, transitions) is { } state)
            CheckValueAgainst(from, state, TransitionFacts.FromStatePosition(declName), closed);
        var expectedChecked = CheckTransitionExpectedValue(declName, typeParams, assertion, closed, analysis);
        if (TransitionFacts.GroupOf(transitions, sequence, analysis, TransitionFacts.UnionsIn(analysis)) is not { } group)
            return;
        var error = TransitionRejections.FactError(group, analysis);
        CheckExpectationValues(
            assertion.Expected, TypeRef.Simple(declName), $"'{declName}'",
            analysis, moduleFunctions, equalityValueChecked: expectedChecked,
            error?.Name, patternItemsChecked: expectedChecked,
            rejectsChannels: error is null ? null : RejectionHeads.SingleChannel(error));
        foreach (var fact in sequence.Elements)
        {
            CheckValueAgainst(fact, group.Union, $"the row of facts of '{declName}'", closed);
            foreach (var site in HirReader.After.Collect(fact, closed, analysis, [], IsValuePositionSite))
                CheckValueSite(site, owningFunction: null, analysis, moduleFunctions);
        }
    }

    private bool CheckTransitionExpectedValue(
        string declName, IReadOnlyList<string> typeParams, VerifyAssertion assertion,
        IReadOnlyDictionary<string, string> scope, ModuleAnalysis analysis)
    {
        if (TransitionFacts.ExpectedValueType(declName, typeParams) is not { } result)
            return false;
        if (assertion.Expected.EqualityValue is { } expected)
            CheckValueAgainst(expected, result, TransitionFacts.ExpectedValuePosition(declName), scope);
        foreach (var item in assertion.Expected.PatternItems ?? [])
            if (item.Field is { } field
                && ResolveAssignmentPathType(result.Name, field.Path, analysis, out var fieldOrigin) is { } fieldType)
                CheckValueAgainst(
                    field.Value, fieldType,
                    $"field '{field.Path[^1]}' of {TransitionFacts.ExpectedValuePosition(declName)}",
                    scope, fieldOrigin);
        return true;
    }

    private static bool IsValuePositionSite(AstNode node) =>
        node is ReturnStatement or WithExpr or ConstructExpr or CallExpr
            or BinaryExpr { Operator: "==" or "!=" };

    private void CheckValueSite(
        BoundSite site,
        FunctionDecl? owningFunction,
        ModuleAnalysis analysis,
        Dictionary<string, FunctionDecl> moduleFunctions)
    {
        switch (site.Node)
        {
            case ReturnStatement ret when owningFunction is not null:
                CheckValueAgainst(
                    ret.Value,
                    owningFunction.ReturnType,
                    $"the return type of function '{owningFunction.Name}'",
                    site.Scope);
                break;

            case WithExpr with:
            {
                var baseType = HirReader.After.TypeNameOf(with.Base, site.Scope, analysis);
                if (baseType is null)
                    return;
                foreach (var assignment in with.Assignments)
                {
                    switch (assignment)
                    {
                        case FieldAssignment plain:
                        {
                            var fieldType = ResolveAssignmentPathType(
                                baseType, plain.Path, analysis, out var fieldOrigin);
                            if (fieldType is null)
                                continue;
                            CheckValueAgainst(
                                plain.Value,
                                fieldType,
                                $"field '{plain.Path[plain.Path.Count - 1]}' of '{baseType}'",
                                site.Scope,
                                fieldOrigin);
                            break;
                        }

                        case IndexedFieldAssignment indexed:
                        {
                            var targetType = ResolveIndexedPathType(
                                baseType, indexed.Segments, analysis, out var elementOrigin);
                            if (targetType is null)
                                continue;
                            var last = indexed.Segments[indexed.Segments.Count - 1];
                            var where = last.Index is not null
                                ? $"the element type of field '{last.FieldName}' of '{baseType}'"
                                : $"field '{last.FieldName}' of '{baseType}'";
                            CheckValueAgainst(indexed.Value, targetType, where, site.Scope, elementOrigin);
                            break;
                        }
                    }
                }
                break;
            }

            case ConstructExpr construct:
                CheckConstruction(construct, site.Scope, analysis);
                break;

            case CallExpr call:
                CheckCall(call, site.Scope, analysis, moduleFunctions);
                CheckIntrinsicArguments(site, analysis);
                break;

            case BinaryExpr comparison:
                CheckComparisonOperand(comparison.Left, comparison.Right, site, analysis);
                CheckComparisonOperand(comparison.Right, comparison.Left, site, analysis);
                break;
        }
    }

    private void CheckConstruction(
        ConstructExpr construct,
        IReadOnlyDictionary<string, string> scope,
        ModuleAnalysis analysis)
    {
        var typeName = construct.Type.Name;
        var typeEntry = ResolveTypeEntry(typeName);
        var declaration = typeEntry?.Declaration;
        if (declaration is ShapeDecl or EntityDecl)
        {
            var substitution = BuildTypeSubstitution(declaration, construct.Type);
            foreach (var assignment in construct.Assignments)
            {
                var fieldType = ResolveAssignmentPathType(
                    typeName, assignment.Path, analysis, out var fieldOrigin);
                if (fieldType is null)
                    continue;
                var substituted = Substitute(fieldType, substitution);
                if (!ReferenceEquals(substituted, fieldType))
                    fieldOrigin = _currentModule;
                CheckValueAgainst(
                    assignment.Value,
                    substituted,
                    $"field '{assignment.Path[assignment.Path.Count - 1]}' of '{typeName}'",
                    scope,
                    fieldOrigin);
            }
            return;
        }

        var ownerName = WrittenOwners.PatternOwnerSpelling(construct, analysis);
        var variantName = MatchArmSubsumption.VariantName(construct);
        if (ownerName is null || variantName is null)
            return;
        var owner = ResolveValueOwner(ownerName, out var ownerOrigin);
        var variant = owner?.Variant(variantName);
        if (owner is null || variant is null)
            return;
        if (owner.IsEnum)
        {
            ReportEnumMemberApplied(owner.Name, variantName, "a record", construct.Location);
            return;
        }
        foreach (var assignment in construct.Assignments)
        {
            if (assignment.Path.Count != 1)
                continue;
            var field = FindField(variant, assignment.Path[0]);
            if (field is null)
                continue;
            CheckValueAgainst(
                assignment.Value,
                field.Type,
                $"payload field '{field.Name}' of variant '{owner.Name}.{variant.Name}'",
                scope,
                ownerOrigin);
        }
    }

    private void CheckCall(
        CallExpr call,
        IReadOnlyDictionary<string, string> scope,
        ModuleAnalysis analysis,
        Dictionary<string, FunctionDecl> moduleFunctions)
    {
        string? qualifier;
        string name;
        switch (call.Target)
        {
            case IdentifierExpr id:
                qualifier = null;
                name = id.Name;
                break;
            case QualifiedIdentifierExpr q when q.Parts.Count >= 2:
                name = q.Parts[q.Parts.Count - 1];
                qualifier = string.Join(".", q.Parts.Take(q.Parts.Count - 1));
                break;
            case ItExpr when analysis.Facts.SymbolOf(call.Target) is Binding.Symbol.Declaration subject
                             && analysis.FunctionsByName.TryGetValue(subject.Name, out var underTest):
                WithRules(ValueRules.All, () =>
                {
                    for (var i = 0; i < call.Arguments.Count; i++)
                        if (HirTyping.PositionalRowSlot(underTest, i) is ({ } type, var slotName, var kind))
                            CheckValueAgainst(
                                call.Arguments[i], type,
                                Binding.RowSlot.SourceIn(kind, slotName, $"function '{underTest.Name}'"), scope);
                });
                return;
            default:
                return;
        }

        var callee = ResolveCalleeEntry(qualifier, name, moduleFunctions, out var calleeModule);
        if (callee is not null)
        {
            var calleeOrigin = ModuleNamed(calleeModule);
            var count = Math.Min(call.Arguments.Count, callee.Params.Count);
            for (var i = 0; i < count; i++)
            {
                CheckValueAgainst(
                    call.Arguments[i],
                    callee.Params[i].Type,
                    $"parameter '{callee.Params[i].Name}' of function '{callee.Name}'",
                    scope,
                    calleeOrigin);
            }
            return;
        }

        var ownerName = WrittenOwners.PatternOwnerSpelling(call, analysis);
        var variantName = MatchArmSubsumption.VariantName(call);
        if (ownerName is null || variantName is null || RootIsInScope(call.Target, scope))
            return;
        var owner = ResolveValueOwner(ownerName, out var ownerOrigin);
        var variant = owner?.Variant(variantName);
        if (owner is null || variant is null)
            return;
        if (owner.IsEnum)
        {
            ReportEnumMemberApplied(owner.Name, variantName, "a call", call.Location);
            return;
        }
        var payloadCount = Math.Min(call.Arguments.Count, variant.Fields.Count);
        for (var i = 0; i < payloadCount; i++)
        {
            CheckValueAgainst(
                call.Arguments[i],
                variant.Fields[i].Type,
                $"payload field '{variant.Fields[i].Name}' of variant '{owner.Name}.{variant.Name}'",
                scope,
                ownerOrigin);
        }
    }

    private void CheckValueAgainst(
        AstNode value,
        TypeRef requiredType,
        string position,
        IReadOnlyDictionary<string, string> scope,
        ModuleDecl? origin = null) =>
        CheckValueFlow(value, requiredType, position, scope, boundNames: null, origin);

    private void CheckValueFlow(
        AstNode value,
        TypeRef requiredType,
        string position,
        IReadOnlyDictionary<string, string> scope,
        HashSet<string>? boundNames,
        ModuleDecl? origin,
        bool unionRule = true)
    {
        switch (value)
        {
            // A match arm's expression body parses wrapped in an ExprStatement.
            case ExprStatement exprStatement:
                CheckValueFlow(exprStatement.Expression, requiredType, position, scope, boundNames, origin, unionRule);
                return;

            case MatchExpr match:
                foreach (var arm in match.Arms)
                {
                    HashSet<string>? armBound = null;
                    foreach (var bound in HirReader.ArmBoundNames(match, arm))
                    {
                        armBound ??= CopyBound(boundNames);
                        armBound.Add(bound);
                    }
                    CheckValueFlow(arm.Body, requiredType, position, scope, armBound ?? boundNames, origin, unionRule);
                }
                return;

            case IfExpr ifExpr:
                CheckValueFlow(ifExpr.ThenBranch, requiredType, position, scope, boundNames, origin, unionRule);
                CheckValueFlow(ifExpr.ElseBranch, requiredType, position, scope, boundNames, origin, unionRule);
                return;

            case TableExpr table:
                foreach (var row in table.Rows)
                {
                    HashSet<string>? rowBound = null;
                    foreach (var pattern in row.Patterns)
                    {
                        foreach (var bound in HirReader.ArmBoundNames(pattern))
                        {
                            rowBound ??= CopyBound(boundNames);
                            rowBound.Add(bound);
                        }
                    }
                    CheckValueFlow(row.Result, requiredType, position, scope, rowBound ?? boundNames, origin, unionRule);
                }
                return;

            case Block block:
            {
                foreach (var returned in BlockReturnSemantics.ReturnedExpressions(block))
                {
                    var merged = boundNames;
                    foreach (var letName in returned.LetsCrossed)
                    {
                        if (ReferenceEquals(merged, boundNames))
                            merged = CopyBound(boundNames);
                        merged!.Add(letName);
                    }
                    foreach (var crossed in returned.ArmsCrossed)
                    {
                        foreach (var bound in HirReader.ArmBoundNames(crossed.Match, crossed.Arm))
                        {
                            if (ReferenceEquals(merged, boundNames))
                                merged = CopyBound(boundNames);
                            merged!.Add(bound);
                        }
                    }
                    CheckValueFlow(returned.Expr, requiredType, position, scope, merged, origin, unionRule);
                }
                return;
            }

            case CallExpr { Target: MemberAccessExpr member } call
                when FoldSeedArgument(member.MemberName, call) is { } seed:
                CheckValueFlow(seed, requiredType, position, scope, boundNames, origin, unionRule);
                return;

            case ReturnStatement or RejectStatement or LambdaExpr:
                return;

            default:
                CheckLeafValue(value, requiredType, position, scope, boundNames, origin, unionRule);
                return;
        }
    }

    private static HashSet<string> CopyBound(HashSet<string>? boundNames) =>
        boundNames is null
            ? new HashSet<string>(StringComparer.Ordinal)
            : new HashSet<string>(boundNames, StringComparer.Ordinal);

    private void CheckLeafValue(
        AstNode value,
        TypeRef requiredType,
        string position,
        IReadOnlyDictionary<string, string> scope,
        HashSet<string>? boundNames,
        ModuleDecl? origin,
        bool unionRule = true)
    {
        requiredType = ResolveContainerShape(requiredType, origin);

        if (_rules != ValueRules.BareOnly)
            CheckScalarLiteralText(value, requiredType, position, origin);

        if (requiredType.TypeArgs.Count == 1)
        {
            switch (value)
            {
                case ListExpr listValue when string.Equals(requiredType.Name, "List", StringComparison.Ordinal):
                    foreach (var element in listValue.Elements)
                    {
                        CheckValueFlow(
                            element, requiredType.TypeArgs[0], $"the element type of {position}",
                            scope, boundNames, origin);
                    }
                    return;
                case SomeExpr someValue when string.Equals(requiredType.Name, "Option", StringComparison.Ordinal):
                    CheckValueFlow(
                        someValue.Value, requiredType.TypeArgs[0], $"the element type of {position}",
                        scope, boundNames, origin);
                    return;
            }
        }

        if (BareVariantSpelling(value) is { } bareName
            && BareVariantOwners(value, bareName, scope, boundNames) is { } bareOwners)
        {
            JudgeBareVariant(value, bareName, bareOwners, requiredType, position, scope, boundNames, origin);
            return;
        }

        if (!unionRule || _rules != ValueRules.All)
            return;

        var required = ResolveUnionEntry(requiredType.Name, origin);
        if (required is null)
            return;

        var variantName = MatchArmSubsumption.VariantName(value);
        var ownerName = WrittenOwners.PatternOwnerSpelling(value, _activeAnalysis);
        if (variantName is null || ownerName is null)
            return;
        if (RootDeclines(value, scope, boundNames))
            return;
        var owner = ResolveValueOwner(ownerName);
        if (owner is null)
        {
            ReportOwnerOfAnotherKind(value, ownerName, variantName, required, position);
            return;
        }
        if (!owner.Declares(variantName))
        {
            if (!owner.SameAs(required))
                ReportOwnerOfAnotherKind(value, ownerName, variantName, required, position, owner);
            return;
        }
        if (owner.SameAs(required))
            return;
        if (_activeAnalysis?.Facts.ConversionAt(value) is Binding.Conversion.ToCase
            || required.TypeCaseOf(owner.Name) is not null)
            return;

        ReportForeignVariant(value, variantName, [owner], required, position);
    }

    private void ReportForeignVariant(
        AstNode value,
        string variantName,
        List<VariantDomain> owners,
        VariantDomain required,
        string position) =>
        _diagnostics.Add(new Diagnostic(
            DiagnosticCodes.ForeignUnionVariantValue,
            ForeignVariantMessage(variantName, owners, required, position,
                required.Declares(variantName) ? _activeAnalysis?.ModuleAliasRemedy(value, required.Name, variantName) : null),
            DiagnosticSeverity.Error,
            value.Location));

    private void ReportOwnerOfAnotherKind(
        AstNode value, string ownerName, string variantName, VariantDomain required, string position,
        VariantDomain? union = null)
    {
        if (ownerName.IndexOf('.') >= 0
            || !required.Declares(variantName)
            || ResolveTypeEntry(ownerName) is not { } entry)
            return;
        var kind = union is not null
            ? entry.Declaration is TypeAliasDecl ? "alias" : union.IsEnum ? "enum" : entry.Declaration is ErrorDecl ? "error" : "union"
            : entry.Declaration switch
            {
                ShapeDecl => "shape",
                EntityDecl => "entity",
                TraitDecl => "trait",
                TypeAliasDecl => "alias",
                _ => null,
            };
        var applied = value is CallExpr or ConstructExpr;
        if (kind is null
            || !applied && entry.Declaration is ShapeDecl { Examples: var shapeExamples } && shapeExamples.Any(e => e.Name == variantName)
            || !applied && entry.Declaration is EntityDecl { Examples: var entityExamples } && entityExamples.Any(e => e.Name == variantName)
            || _activeAnalysis?.DomainsOfModule(entry.ModuleName)?.AliasRejectionsOf(ownerName)?.Declares(variantName) == true)
            return;
        var requiredLabel = required.DeclaringModule is { } module ? $"{module}.{required.Name}" : required.Name;
        var lacks = union is null ? ""
            : entry.Declaration is TypeAliasDecl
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

    private VariantDomain? ResolveUnionEntry(string typeName, ModuleDecl? origin)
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
                return entry?.Declaration is TypeAliasDecl alias
                    ? (null, alias.BaseType, entry.ModuleName)
                    : (null, null, null);
            },
            stepInDeclaringModule: ResolveUnionStepInOrigin,
            out _);
    }

    private VariantDomain? ResolveUnionInOrigin(string typeName, ModuleDecl origin)
    {
        return VariantDomains.ResolveThroughAliases<VariantDomain>(
            typeName,
            origin.Name,
            stepAtHome: name => StepInOrigin(name, origin),
            stepInDeclaringModule: ResolveUnionStepInOrigin,
            out _);
    }

    private (VariantDomain? Domain, TypeRef? AliasBase, string? DeclaringModule) StepInOrigin(
        string name, ModuleDecl origin)
    {
        var scope = OriginScopeOf(origin);
        if (scope.LookupDomain(name) is { } domain)
            return (domain, null, null);
        var alias = scope.LookupAlias(name);
        return alias is null ? (null, null, null) : (null, alias.Value.Base, alias.Value.DeclaringModule);
    }

    private (VariantDomain? Domain, TypeRef? AliasBase, string? DeclaringModule) ResolveUnionStepInOrigin(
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

    private FunctionDecl? ResolveCalleeEntry(
        string? qualifier,
        string name,
        Dictionary<string, FunctionDecl> moduleFunctions,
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
        private readonly Dictionary<string, (TypeRef Base, string DeclaringModule)> _aliasBases;
        private readonly Dictionary<string, Aggregate> _aggregates;
        private readonly HashSet<string> _ambiguous;
        private readonly HashSet<string> _ambiguousFunctions;

        internal OriginScope(
            VariantDomainIndex domains,
            Dictionary<string, (TypeRef Base, string DeclaringModule)> aliasBases,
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

        public (TypeRef Base, string DeclaringModule)? LookupAlias(string name) =>
            !_ambiguous.Contains(name) && _aliasBases.TryGetValue(name, out var found)
                ? found
                : null;

        public Aggregate? LookupAggregate(string name) =>
            !_ambiguous.Contains(name) && _aggregates.TryGetValue(name, out var aggregate)
                ? aggregate
                : null;
    }

    private sealed record Aggregate(IReadOnlyList<FieldDecl> Fields, ModuleDecl Owner);

    private Dictionary<AstNode, OriginScope>? _originScopes;
    private IReadOnlyDictionary<string, ModuleDecl>? _allModuleLookup;

    private OriginScope OriginScopeOf(ModuleDecl origin)
    {
        _originScopes ??= new Dictionary<AstNode, OriginScope>(NodeIdentityComparer.Instance);
        if (_originScopes.TryGetValue(origin, out var cached))
            return cached;
        var placeholder = new OriginScope(
            new VariantDomainIndex([]),
            new Dictionary<string, (TypeRef Base, string DeclaringModule)>(StringComparer.Ordinal),
            new Dictionary<string, Aggregate>(StringComparer.Ordinal),
            new HashSet<string>(StringComparer.Ordinal),
            new HashSet<string>(StringComparer.Ordinal));
        _originScopes[origin] = placeholder;

        _allModuleLookup ??= _allModules is not null
            ? ModuleVisibility.BuildModuleLookup(_allModules)
            : null;
        var domains = _activeAnalysis?.DomainsOfModule(origin.Name)
            ?? VariantDomains.BuildIndex(origin, _allModules, _allModuleLookup);

        var aliasBases = new Dictionary<string, (TypeRef Base, string DeclaringModule)>(StringComparer.Ordinal);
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

        void AddDeclarations(ModuleDecl module, HashSet<string>? nameFilter)
        {
            foreach (var declaration in module.Declarations)
            {
                var name = declaration switch
                {
                    TypeAliasDecl a => a.Name,
                    ShapeDecl sh => sh.Name,
                    EntityDecl e => e.Name,
                    UnionDecl u => u.Name,
                    EnumDecl en => en.Name,
                    ErrorDecl er => er.Name,
                    _ => null,
                };
                if (name is null || (nameFilter is not null && !nameFilter.Contains(name)))
                    continue;

                switch (declaration)
                {
                    case TypeAliasDecl typeAlias when !aliasBases.ContainsKey(typeAlias.Name):
                        aliasBases[typeAlias.Name] = (typeAlias.BaseType, module.Name);
                        break;
                    case ShapeDecl shape when !aggregates.ContainsKey(shape.Name):
                        aggregates[shape.Name] = new Aggregate(shape.Fields, module);
                        break;
                    case EntityDecl entity when !aggregates.ContainsKey(entity.Name):
                        aggregates[entity.Name] = new Aggregate(entity.Fields, module);
                        break;
                }
            }
        }

        AddDeclarations(origin, nameFilter: null);
        if (_allModules is not null)
        {
            foreach (var import in origin.Imports)
            {
                foreach (var imported in _allModules)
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

    private ModuleDecl? ModuleNamed(string? moduleName)
    {
        if (moduleName is null)
            return null;
        if (_currentModule is not null
            && string.Equals(_currentModule.Name, moduleName, StringComparison.Ordinal))
        {
            return _currentModule;
        }
        if (_allModules is null)
            return null;
        foreach (var module in _allModules)
            if (string.Equals(module.Name, moduleName, StringComparison.Ordinal))
                return module;
        return null;
    }

    private ModuleDecl? _currentModule;

    private VariantDomain? ResolveValueOwner(string ownerName) =>
        ResolveValueOwner(ownerName, out _);

    private void ReportEnumMemberApplied(string owner, string member, string form, SourceLocation location) =>
        _diagnostics.Add(new Diagnostic(
            DiagnosticCodes.EnumMemberApplied,
            $"Enum member '{owner}.{member}' is a constant and cannot be applied as {form}. "
            + $"An enum member carries no payload; write '{owner}.{member}'.",
            DiagnosticSeverity.Error,
            location));

    private VariantDomain? ResolveValueOwner(string ownerName, out ModuleDecl? declaringModule)
    {
        var domain = ownerName.IndexOf('.') >= 0 && _activeAnalysis is { } analysis
            ? analysis.ConstructType(TypeRef.Simple(ownerName)) is { } qualified
                ? analysis.VariantDomainOf(qualified, analysis.VariantInjectionScope())
                : null
            : ResolveUnionEntry(ownerName[(ownerName.LastIndexOf('.') + 1)..], _currentModule);
        declaringModule = domain?.DeclaringModule is { } moduleName
            ? ModuleNamed(moduleName)
            : null;
        return domain;
    }

    private const int AliasChainDepthCap = 32;

    private static FieldDecl? FindField(UnionVariant variant, string name)
    {
        for (var i = 0; i < variant.Fields.Count; i++)
        {
            if (string.Equals(variant.Fields[i].Name, name, StringComparison.Ordinal))
                return variant.Fields[i];
        }
        return null;
    }

    private static bool RootIsInScope(AstNode value, IReadOnlyDictionary<string, string> scope) =>
        value switch
        {
            QualifiedIdentifierExpr q when q.Parts.Count >= 1 => scope.ContainsKey(q.Parts[0]),
            CallExpr c => RootIsInScope(c.Target, scope),
            MemberAccessExpr m => RootIsInScope(m.Object, scope),
            IdentifierExpr id => scope.ContainsKey(id.Name),
            _ => false,
        };

    private static bool RootDeclines(
        AstNode value, IReadOnlyDictionary<string, string> scope, HashSet<string>? boundNames)
    {
        if (RootIsInScope(value, scope))
            return true;
        if (boundNames is null || boundNames.Count == 0)
            return false;
        return value switch
        {
            QualifiedIdentifierExpr q when q.Parts.Count >= 1 => boundNames.Contains(q.Parts[0]),
            CallExpr c => RootDeclines(c.Target, scope, boundNames),
            MemberAccessExpr m => RootDeclines(m.Object, scope, boundNames),
            IdentifierExpr id => boundNames.Contains(id.Name),
            _ => false,
        };
    }

    private static void CollectAnnotatedLets(AstNode node, Dictionary<AstNode, LetStatement> map)
    {
        if (node is LetStatement { TypeAnnotation: not null } let)
            map[let.Value] = let;
        foreach (var child in AstWalk.Children(node))
            CollectAnnotatedLets(child, map);
    }

    private sealed class NodeIdentityComparer : IEqualityComparer<AstNode>
    {
        public static readonly NodeIdentityComparer Instance = new();
        public bool Equals(AstNode? x, AstNode? y) => ReferenceEquals(x, y);
        public int GetHashCode(AstNode obj) =>
            System.Runtime.CompilerServices.RuntimeHelpers.GetHashCode(obj);
    }

    private TypeRef? ResolveIndexedPathType(
        string rootTypeName,
        IReadOnlyList<PathSegment> segments,
        ModuleAnalysis analysis,
        out ModuleDecl? origin)
    {
        var currentName = rootTypeName;
        TypeRef? current = null;
        origin = _currentModule;
        foreach (var segment in segments)
        {
            current = ResolveAssignmentPathType(
                currentName, [segment.FieldName], analysis, out origin, rootOrigin: origin);
            if (current is null)
                return null;
            if (segment.Index is not null)
            {
                current = ElementTypeOf(ResolveContainerShape(current, origin));
                if (current is null)
                    return null;
            }
            currentName = current.Name;
        }
        return current;
    }

    private static Dictionary<string, TypeRef>? BuildTypeSubstitution(
        AstNode declaration, TypeRef written)
    {
        var typeParams = declaration switch
        {
            ShapeDecl shape => shape.TypeParams,
            EntityDecl entity => entity.TypeParams,
            UnionDecl union => union.TypeParams,
            _ => null,
        };
        if (typeParams is null || typeParams.Count == 0 || written.TypeArgs.Count != typeParams.Count)
            return null;

        var map = new Dictionary<string, TypeRef>(typeParams.Count, StringComparer.Ordinal);
        for (var i = 0; i < typeParams.Count; i++)
            map[typeParams[i]] = written.TypeArgs[i];
        return map;
    }

    private static TypeRef Substitute(TypeRef type, Dictionary<string, TypeRef>? substitution)
    {
        if (substitution is null)
            return type;
        if (type.TypeArgs.Count == 0)
            return substitution.TryGetValue(type.Name, out var concrete) ? concrete : type;

        var args = new List<TypeRef>(type.TypeArgs.Count);
        var changed = false;
        foreach (var arg in type.TypeArgs)
        {
            var substituted = Substitute(arg, substitution);
            changed |= !ReferenceEquals(substituted, arg);
            args.Add(substituted);
        }
        return changed ? type with { TypeArgs = args } : type;
    }

    private TypeRef ResolveContainerShape(TypeRef declared, ModuleDecl? origin)
    {
        var foreign = origin is not null && !ReferenceEquals(origin, _currentModule)
            ? OriginScopeOf(origin)
            : null;

        var current = declared;
        for (var depth = 0; depth < AliasChainDepthCap; depth++)
        {
            if (current.TypeArgs.Count > 0)
                return current;

            if (foreign is not null)
            {
                var foreignAlias = foreign.LookupAlias(current.Name);
                if (foreignAlias is null)
                    return declared;
                current = foreignAlias.Value.Base;
                continue;
            }

            if (ResolveTypeEntry(current.Name)?.Declaration is TypeAliasDecl alias)
            {
                current = alias.BaseType;
                continue;
            }

            return declared;
        }
        return declared;
    }

    private string ResolveScalarBaseName(TypeRef declared, ModuleDecl? origin)
    {
        var foreign = origin is not null && !ReferenceEquals(origin, _currentModule)
            ? OriginScopeOf(origin)
            : null;

        var current = declared;
        for (var depth = 0; depth < AliasChainDepthCap; depth++)
        {
            if (current.TypeArgs.Count > 0)
                return current.Name;

            if (foreign is not null)
            {
                var foreignAlias = foreign.LookupAlias(current.Name);
                if (foreignAlias is null)
                    return current.Name;
                current = foreignAlias.Value.Base;
                continue;
            }

            if (ResolveTypeEntry(current.Name)?.Declaration is TypeAliasDecl alias)
            {
                current = alias.BaseType;
                continue;
            }

            return current.Name;
        }
        return current.Name;
    }

    private void CheckScalarLiteralText(
        AstNode value, TypeRef requiredType, string position, ModuleDecl? origin)
    {
        if (value is not LiteralExpr { Kind: LiteralKind.String } literal)
            return;
        var baseName = ResolveScalarBaseName(requiredType, origin);
        if (baseName is null)
            return;
        var refusal = ScalarLiteralTextRules.Check(
            baseName, literal.RawValue, $"the declared type of {position}", literal.Location);
        if (refusal is not null)
            _diagnostics.Add(refusal);
    }

    private static TypeRef? ElementTypeOf(TypeRef container) => container switch
    {
        { Name: "List", TypeArgs.Count: 1 } => container.TypeArgs[0],
        { Name: "Map", TypeArgs.Count: 2 } => container.TypeArgs[1],
        _ => null,
    };

    private TypeRef? ResolveAssignmentPathType(
        string rootTypeName,
        IReadOnlyList<string> path,
        ModuleAnalysis analysis,
        out ModuleDecl? origin,
        ModuleDecl? rootOrigin = null)
    {
        var currentName = rootTypeName;
        TypeRef? current = null;
        origin = rootOrigin ?? _currentModule;
        foreach (var segment in path)
        {
            var aggregate = ResolveAggregate(currentName, origin);
            var declared = aggregate?.Fields.FirstOrDefault(f =>
                string.Equals(f.Name, segment, StringComparison.Ordinal))?.Type;
            if (declared is not null)
            {
                origin = aggregate!.Owner;
                current = declared;
                currentName = declared.Name;
                continue;
            }

            var next = origin is null || ReferenceEquals(origin, _currentModule)
                ? HirReader.ResolveMember(currentName, segment, analysis)
                : null;
            if (next is null)
            {
                origin = null;
                return null;
            }
            origin = _currentModule;
            current = TypeRef.Simple(next);
            currentName = next;
        }
        return current;
    }

    private Aggregate? ResolveAggregate(string typeName, ModuleDecl? origin)
    {
        if (origin is null || ReferenceEquals(origin, _currentModule))
        {
            var entry = ResolveTypeEntry(typeName);
            var fields = entry?.Declaration switch
            {
                ShapeDecl shape => shape.Fields,
                EntityDecl entity => entity.Fields,
                _ => null,
            };
            if (fields is null)
                return null;
            var owner = ModuleNamed(entry!.ModuleName) ?? _currentModule;
            return owner is null ? null : new Aggregate(fields, owner);
        }

        return OriginScopeOf(origin).LookupAggregate(typeName);
    }
}
