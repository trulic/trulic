using System.Collections.Generic;
using System.Linq;
using Trulic.Compiler.Analysis.Binding;
using Trulic.Compiler.Ast;
using Trulic.Compiler.Diagnostics;
using Trulic.Compiler.Naming;
using Trulic.Compiler.Hir;
using Trulic.Compiler.Syntax;

namespace Trulic.Compiler.Analysis;

public static class NumericNarrowingAnalyzer
{
    private enum Surface { Executable, Forall }

    public static IReadOnlyList<Diagnostic> Analyze(
        ModuleDecl module, SymbolTable symbols, IReadOnlyList<ModuleDecl>? allModules = null)
    {
        var modules = allModules ?? [module];
        var (diagnostics, afterTyping) = Analyze(module, symbols, modules, ModuleAnalysis.Build(module, modules));
        return [.. diagnostics, .. afterTyping];
    }

    internal static (IReadOnlyList<Diagnostic> Diagnostics, IReadOnlyList<Diagnostic> AfterTyping) Analyze(
        ModuleDecl module, SymbolTable symbols, IReadOnlyList<ModuleDecl> modules,
        ModuleAnalysis analysis,
        int onlyDeclarationIndex = -1,
        VisibleAliases? precomputedVisibleAliases = null)
    {
        if (module is null) throw new System.ArgumentNullException(nameof(module));
        if (symbols is null) throw new System.ArgumentNullException(nameof(symbols));

        var diagnostics = new List<Diagnostic>();
        if (analysis is null) throw new System.ArgumentNullException(nameof(analysis));

        var lookup = new Dictionary<string, ModuleDecl>(System.StringComparer.Ordinal);
        foreach (var m in modules)
            if (!lookup.ContainsKey(m.Name))
                lookup[m.Name] = m;

        var targetModule = onlyDeclarationIndex >= 0
            ? module with { Declarations = [module.Declarations[onlyDeclarationIndex]] }
            : module;
        var unannotatedLets = UnannotatedLetValues(targetModule);
        var (scopes, types, boundTypes, binders, initializers) = BinderMaps(targetModule, analysis);
        var ctx = new Context(
            symbols,
            analysis,
            lookup,
            module.Name,
            new HashSet<AstNode>(ByReference.Instance),
            diagnostics)
        {
            Scopes = scopes,
            Types = types,
            BoundTypes = boundTypes,
            Binders = binders,
            Initializers = initializers,
            InferredLetValues = unannotatedLets.Values,
            InferredLetLeaves = unannotatedLets.Leaves,
            VisibleAliases = precomputedVisibleAliases ?? VisibleAliases.For(module, modules),
        };

        foreach (var decl in targetModule.Declarations)
        {
            var (declName, typeParams, fields, transitions) = decl switch
            {
                ShapeDecl s => (s.Name, s.TypeParams, s.Fields, s.Transitions),
                EntityDecl e => (e.Name, e.TypeParams, e.Fields, e.Transitions),
                UnionDecl u => (u.Name, u.TypeParams, (IReadOnlyList<FieldDecl>)[], u.Transitions),
                _ => (null, null, null, null),
            };
            if (declName is null || typeParams is null || fields is null || transitions is null)
                continue;

            foreach (var block in transitions.VerifyBlocks)
            {
                foreach (var assertion in block.Assertions)
                {
                    var unions = ctx.Analysis is { } groups ? TransitionFacts.UnionsIn(groups) : null;
                    if (TransitionFacts.SequenceOf(assertion) is { } sequence
                        && TransitionFacts.GroupOf(transitions, sequence, ctx.Analysis, unions) is { } group
                        && unions?.Invoke(group.Union.Name) is { TypeCases.Count: > 0 })
                        TargetExpectedLists(sequence, new TypeRef("List", [group.Union], sequence.Location), ctx);
                    if (TransitionFacts.FromStateOf(assertion) is { } from
                        && TransitionFacts.FromStateType(declName, fields, transitions) is { } state)
                        CheckValue(from, state, ctx, TransitionFacts.FromStatePosition(declName));
                    if ((TransitionFacts.SequenceOf(assertion) is not null || assertion.TransitionHead() is not null)
                        && TransitionFacts.ExpectedValueType(declName, typeParams) is { } result)
                    {
                        if (assertion.Expected.EqualityValue is { } expected)
                            CheckValue(expected, result, ctx, TransitionFacts.ExpectedValuePosition(declName));
                        var resultFields = ctx.Analysis?.ConstructFieldSlots(result);
                        foreach (var item in assertion.Expected.PatternItems ?? [])
                            if (item.Field is { Path: [var name] } field
                                && resultFields?.FirstOrDefault(f => f.Field.Name == name).Type is { } declared)
                                CheckValue(field.Value, declared, ctx,
                                    $"field '{name}' of {TransitionFacts.ExpectedValuePosition(declName)}");
                    }
                    if (assertion.TransitionHead() is not { } head)
                        continue;
                    ctx.NotCalls.Add(head);
                    var entryName = ((IdentifierExpr)head.Target).Name;
                    foreach (var slot in DeclaredRowSlots(assertion, ctx))
                        CheckValue(slot.Input, slot.Declared!, ctx,
                            slot.SourceIn($"transition '{entryName}'"));
                }
            }
        }

        foreach (var decl in targetModule.Declarations)
        {
            switch (decl)
            {
                case FunctionDecl func:
                    if (func.Body is { } body)
                        WalkReturns(body, func.ReturnType, isReturnPosition: true, ctx);
                    CheckRowInputs(func, ctx);
                    break;

                case TypeAliasDecl alias:
                    foreach (var assertion in alias.VerifyBlocks.SelectMany(b => b.Assertions))
                    {
                        foreach (var slot in DeclaredRowSlots(assertion, ctx))
                            CheckValue(slot.Input, slot.Declared!, ctx, $"input of type alias '{alias.Name}'");
                        if (assertion.Expected.EqualityValue is { } expected)
                            CheckValue(expected, alias.BaseType, ctx,
                                $"expected value of type alias '{alias.Name}'");
                    }
                    break;

                case ShapeDecl s:
                    WalkStructureMembers(s.Name, s.Fields, s.Examples, s.Transitions, ctx, module);
                    break;

                case EntityDecl e:
                    WalkStructureMembers(e.Name, e.Fields, e.Examples, e.Transitions, ctx, module);
                    break;

                case UnionDecl u:
                    WalkStructureMembers(u.Name, [], [], u.Transitions, ctx, module, u);
                    break;
            }
        }

        var claimNodes = new HashSet<AstNode>(ByReference.Instance);
        foreach (var root in ExpressionRootEnumerator.ClaimRoots(targetModule))
        {
            claimNodes.Add(root.Node);
            if (root.PayloadOnly) ctx.NotCalls.Add(root.Node);
            var claimCtx = ctx with { Surface = Surface.Forall, Scope = root.Scope };
            WalkValueSites(root.Node, claimCtx);
            WalkPatternSites(root.Node, root.Scope, claimCtx);
        }

        var lowered = new HashSet<AstNode>(
            ExpressionRootEnumerator.EmittedRoots(targetModule, analysis.BuiltOver).Select(root => root.Node), ByReference.Instance);
        foreach (var root in ExpressionRootEnumerator.Enumerate(targetModule, analysis.BuiltOver))
        {
            if (claimNodes.Contains(root.Node))
                continue;
            if (root.PayloadOnly) ctx.NotCalls.Add(root.Node);
            if (root is { Expectation: true, Node: FieldAssignment field }
                && analysis.Facts.SlotAt(field.Value) is { } fieldSlot)
                TargetExpectedLists(field.Value, fieldSlot, ctx);
            WalkValueSites(root.Node, ctx with { Scope = root.Scope, Lowered = lowered.Contains(root.Node) });
            WalkPatternSites(root.Node, root.Scope, ctx);
        }

        foreach (var targeted in ctx.ListSlotOfFold)
        {
            if (targeted.Value.Bind(analysis) is { } accumulator
                && analysis.ResolveBaseType(accumulator)?.Base is
                    { Identity: BoundTypeIdentity.BuiltIn { Name: "List" }, TypeArguments: [var element] }
                && analysis.ResolveBaseType(element)?.Base.Identity is BoundTypeIdentity.Declared)
            {
                analysis.PublishFoldSlot((CallExpr)targeted.Key, accumulator);
            }
        }
        return (diagnostics, ctx.AfterTyping);
    }

    private static void CheckRowInputs(FunctionDecl func, Context ctx)
    {
        foreach (var block in func.VerifyBlocks)
        {
            CheckAssertionInputs(block.Assertions, func, ctx);
            foreach (var assertion in block.Assertions)
            {
                if (assertion.Expected.EqualityValue is { } expected)
                {
                    TargetExpectedLists(expected, func.ReturnType, ctx);
                    if (assertion.Expected.ComparisonOp is "==" or "!=")
                        CheckExpectedResults(expected, ExternContracts.GetSuccessType(func), held: false, ctx);
                }
                if (assertion.Expected.RejectsValue is { } rejected)
                    CheckRejectedPayload(rejected, ctx);
            }
        }
        foreach (var block in func.ForallBlocks)
            CheckAssertionInputs(block.Assertions, func, ctx with { Surface = Surface.Forall });
    }

    private static void CheckExpectedResults(AstNode value, ScopeType slot, bool held, Context ctx)
    {
        if (ctx.Analysis is not { } analysis)
            return;
        if (!held)
        {
            var scopes = Scopes.At(value, ctx);
            if (HirReader.After.Read(
                    Unwrap(value), scopes.Scope, scopes.Types, scopes.BoundTypes, analysis, scopes.Binders) is { } whole
                && !(slot.Bind(analysis) is { } bound && ModuleAnalysis.SameType(whole, bound)))
            {
                if (LandsAtTheAlias(whole, slot, analysis))
                {
                    if (ListSlotOf(slot, ctx) is { Identity: BoundTypeIdentity.BuiltIn { Name: "Option" }, TypeArguments.Count: 1 })
                        ReportIfOptionPayloadMismatch(value, slot, ctx, null);
                    else
                        ReportIfStoredElementMismatch(value, slot, ctx, null);
                }
                return;
            }
        }
        if (ResultFlow.Branches(value))
        {
            foreach (var leaf in ResultFlow.Leaves(value))
                CheckExpectedResults(leaf, slot, held: true, ctx);
            return;
        }
        var element = ListElementTarget(slot, ctx);
        switch (Unwrap(value))
        {
            case ListExpr list when element is not null:
                foreach (var item in list.Elements)
                    CheckExpectedResults(item, element, held: true, ctx);
                return;
            case ConstructExpr { Type: { Name: "Map", TypeArgs.Count: 0 } } map
                when ListSlotOf(slot, ctx) is
                    { Identity: BoundTypeIdentity.BuiltIn { Name: "Map" }, TypeArguments: [var keyType, var entryType] }:
                foreach (var entry in map.Assignments.Where(a => a.IsMapEntry))
                {
                    CheckExpectedResults(entry.Key!, keyType, held: true, ctx);
                    CheckExpectedResults(entry.Value, entryType, held: true, ctx);
                }
                return;
            case CallExpr call when element is not null && ElementCallbackBodyOf(call) is { } body:
                CheckExpectedResults(body, element, held: true, ctx);
                return;
            case CallExpr repeat when element is not null && ListBuilders.IsRepeat(repeat):
                CheckExpectedResults(repeat.Arguments[0], element, held: true, ctx);
                return;
            case CallExpr added when element is not null && ListBuilders.AddedTo(added) is var (receiver, _):
                if (ResultFlow.BranchesBelow(receiver))
                    CheckExpectedResults(receiver, slot, held, ctx);
                return;
            case SomeExpr some when OptionPayloadOf(slot, ctx) is { } payload:
                CheckExpectedResults(some.Value, payload, held: true, ctx);
                return;
            case var result when held
                && ListSlotOf(slot, ctx)?.Identity is BoundTypeIdentity.BuiltIn { Name: "List" or "Map" or "Option" or "Result" }:
                ReportIfStoredElementMismatch(result, slot, ctx, null);
                return;
        }
    }

    private static bool LandsAtTheAlias(BoundType value, ScopeType slot, ModuleAnalysis analysis) =>
        slot.Bind(analysis) is { } bound
        && analysis.ResolveBaseType(bound) is { AliasHops: > 0, Base: var target }
        && Binding.ConversionLattice.IsStoredContainer(value, analysis)
        && ConversionLattice.HasNumericComparisonValue(value, analysis)
        && ConversionLattice.ComparisonJoin(value, target, analysis) is { } common
        && ConversionLattice.StoredLands(common, target, analysis);

    private static void CheckRejectedPayload(AstNode rejected, Context ctx)
    {
        if (ctx.Analysis is not { } analysis)
            return;
        switch (rejected)
        {
            case ConstructExpr construct
                when (analysis.ConstructFieldSlots(construct.Type)
                      ?? (analysis.Facts.TypeOf(construct) is { } owner
                          ? WrittenSlots(analysis.VariantDomainOf(owner, analysis.VariantInjectionScope())
                              ?.PayloadOf(construct.Type.Name.Split('.')[^1]))
                          : null)) is { } fields:
                foreach (var assignment in construct.Assignments)
                {
                    if (assignment.Path.Count == 1
                        && fields.FirstOrDefault(f => f.Field.Name == assignment.Path[0]) is { Field: { } field, Type: var fieldType }
                        && !NamesAVariantOfTheSlot(assignment.Value, fieldType, analysis))
                    {
                        CheckPayloadValue(
                            assignment.Value, fieldType, ctx, $"field '{field.Name}' of '{construct.Type.Name}'");
                    }
                }
                break;
            case CallExpr { Target: var target } call
                when analysis.Facts.SymbolOf(target) is Binding.Symbol.Variant variant
                && analysis.VariantDomainOf(variant.Owner, analysis.VariantInjectionScope())?.PayloadOf(variant.Name)
                    is { } payload
                && payload.Count == call.Arguments.Count:
                for (var i = 0; i < payload.Count; i++)
                    if (!NamesAVariantOfTheSlot(call.Arguments[i], payload[i].Type, analysis))
                        CheckPayloadValue(
                        call.Arguments[i], payload[i].Type, ctx,
                        $"field '{payload[i].Name}' of '{TrulicExpressionFormatterName(target)}'");
                break;
        }
    }

    private static List<(FieldDecl Field, ScopeType Type)>? WrittenSlots(IReadOnlyList<FieldDecl>? fields) =>
        fields?.Select(field => (field, ScopeType.Of(field.Type))).ToList();

    private static BoundType? Bind(ScopeType type, Context ctx) =>
        ctx.Analysis is { } analysis ? type.Bind(analysis) : null;

    private static void CheckPayloadValue(AstNode value, ScopeType field, Context ctx, string source)
    {
        if (ResultFlow.Branches(value))
            CheckValue(value, field, ctx, source);
        else
            ReportIfKindsDiffer(value, field, ctx, source);
    }

    private static bool NamesAVariantOfTheSlot(AstNode value, ScopeType slot, ModuleAnalysis analysis) =>
        TypeChecker.BareVariantSpelling(value) is { } name
        && slot.Bind(analysis) is { } slotType
        && analysis.VariantDomainOf(slotType, analysis.VariantInjectionScope())?.Declares(name) == true;

    private static string TrulicExpressionFormatterName(AstNode target) =>
        Syntax.TrulicExpressionFormatter.Format(target);

    private static IEnumerable<RowSlot> DeclaredRowSlots(VerifyAssertion assertion, Context ctx) =>
        ctx.Analysis?.Facts.RowSlotsOf(assertion).Where(slot => slot.Declared is not null) ?? [];

    private static void CheckAssertionInputs(
        IReadOnlyList<VerifyAssertion> assertions, FunctionDecl func, Context ctx)
    {
        foreach (var assertion in assertions)
            foreach (var slot in DeclaredRowSlots(assertion, ctx))
                CheckValue(slot.Input, slot.Declared!, ctx, slot.SourceIn($"function '{func.Name}'"));
    }

    private sealed class ByReference : IEqualityComparer<AstNode>
    {
        public static readonly ByReference Instance = new();
        public bool Equals(AstNode? x, AstNode? y) => ReferenceEquals(x, y);
        public int GetHashCode(AstNode obj) =>
            System.Runtime.CompilerServices.RuntimeHelpers.GetHashCode(obj);
    }

    private sealed record Context(
        SymbolTable Symbols,
        ModuleAnalysis? Analysis,
        IReadOnlyDictionary<string, ModuleDecl>? ModuleLookup,
        string? ConsumingModule,
        HashSet<AstNode> NotCalls,
        List<Diagnostic> Diagnostics)
    {
        public Surface Surface { get; init; } = Surface.Executable;

        public bool Lowered { get; init; } = true;

        public List<Diagnostic> AfterTyping { get; } = [];

        public HashSet<AstNode> BuiltTargets { get; } = new(ByReference.Instance);

        public VisibleAliases VisibleAliases { get; init; }

        public MemberTypeScope TypeScope { get; } = new(ModuleLookup, ConsumingModule);

        public IReadOnlyDictionary<string, string> Scope { get; init; } =
            new Dictionary<string, string>(0, System.StringComparer.Ordinal);

        public Dictionary<AstNode, IReadOnlyDictionary<string, string>> Scopes
        { get; init; } = new(0, ByReference.Instance);

        public Dictionary<AstNode, IReadOnlyDictionary<string, TypeRef>> Types
        { get; init; } = new(0, ByReference.Instance);

        public Dictionary<AstNode, IReadOnlyDictionary<string, BoundType>> BoundTypes
        { get; init; } = new(0, ByReference.Instance);

        public Dictionary<AstNode, ISet<string>> Binders
        { get; init; } = new(0, ByReference.Instance);

        public HashSet<AstNode> DirectListTargets
        { get; } = new(ByReference.Instance);

        public HashSet<AstNode> TargetedElementCallbacks
        { get; } = new(ByReference.Instance);

        public HashSet<AstNode> DisagreeingBranches
        { get; } = new(ByReference.Instance);

        public HashSet<AstNode> SlottedValues
        { get; } = new(ByReference.Instance);

        public Dictionary<AstNode, IReadOnlyDictionary<string, AstNode>> Initializers
        { get; init; } = new(0, ByReference.Instance);

        public HashSet<AstNode> InferredLetValues
        { get; init; } = new(ByReference.Instance);

        public Dictionary<AstNode, AstNode> InferredLetLeaves
        { get; init; } = new(ByReference.Instance);

        public HashSet<AstNode> CheckedLets { get; } = new(ByReference.Instance);

        public HashSet<AstNode> FoldSeeds { get; } = new(ByReference.Instance);

        public HashSet<AstNode> TargetedFoldSeeds { get; } = new(ByReference.Instance);

        public Dictionary<AstNode, bool> UntypedNones { get; } = new(ByReference.Instance);

        public Dictionary<AstNode, ScopeType> ListSlotOfFold { get; } = new(ByReference.Instance);

        public IReadOnlyDictionary<string, string> ScopeAt(AstNode node) =>
            Scopes.TryGetValue(node, out var scope) ? scope : Scope;

        public IReadOnlyDictionary<string, TypeRef> TypesAt(AstNode node) =>
            Types.TryGetValue(node, out var types) ? types : NoTypes;

        public IReadOnlyDictionary<string, BoundType> BoundTypesAt(AstNode node) =>
            BoundTypes.TryGetValue(node, out var types) ? types : NoBoundTypes;

        public ISet<string>? BindersAt(AstNode node) =>
            Binders.TryGetValue(node, out var binders) ? binders : null;

        private static readonly Dictionary<string, TypeRef> NoTypes =
            new(0, System.StringComparer.Ordinal);
        private static readonly Dictionary<string, BoundType> NoBoundTypes =
            new(0, System.StringComparer.Ordinal);
    }

    private static (Dictionary<AstNode, IReadOnlyDictionary<string, string>> Scopes,
                    Dictionary<AstNode, IReadOnlyDictionary<string, TypeRef>> Types,
                    Dictionary<AstNode, IReadOnlyDictionary<string, BoundType>> BoundTypes,
                    Dictionary<AstNode, ISet<string>> Binders,
                    Dictionary<AstNode, IReadOnlyDictionary<string, AstNode>> Initializers)
        BinderMaps(ModuleDecl module, ModuleAnalysis analysis)
    {
        var scopes = new Dictionary<AstNode, IReadOnlyDictionary<string, string>>(
            ByReference.Instance);
        var types = new Dictionary<AstNode, IReadOnlyDictionary<string, TypeRef>>(
            ByReference.Instance);
        var boundTypes = new Dictionary<AstNode, IReadOnlyDictionary<string, BoundType>>(
            ByReference.Instance);
        var binders = new Dictionary<AstNode, ISet<string>>(ByReference.Instance);
        var initializers = new Dictionary<AstNode, IReadOnlyDictionary<string, AstNode>>(
            ByReference.Instance);
        foreach (var root in ExpressionRootEnumerator.Enumerate(module, analysis.BuiltOver))
        {
            foreach (var site in HirReader.After.Collect(root, analysis, _ => true))
            {
                scopes[site.Node] = site.Scope;
                types[site.Node] = site.Types;
                boundTypes[site.Node] = site.BoundTypes;
                binders[site.Node] = site.Binders;
                initializers[site.Node] = site.BindingInitializers;
            }
        }
        return (scopes, types, boundTypes, binders, initializers);
    }

    private static (HashSet<AstNode> Values, Dictionary<AstNode, AstNode> Leaves) UnannotatedLetValues(ModuleDecl module)
    {
        var values = new HashSet<AstNode>(ByReference.Instance);
        var leaves = new Dictionary<AstNode, AstNode>(ByReference.Instance);
        foreach (var root in ExpressionRootEnumerator.Enumerate(module))
            Collect(root.Node);
        return (values, leaves);

        void Collect(AstNode node)
        {
            if (node is LetStatement { TypeAnnotation: null } let)
            {
                values.Add(let.Value);
                foreach (var leaf in ListLeavesOf(let.Value))
                    leaves[leaf] = let.Value;
            }
            foreach (var child in AstWalk.Children(node))
                Collect(child);
        }
    }

    private static void WalkReturns(Block block, TypeRef returnType, bool isReturnPosition, Context ctx)
    {
        foreach (var stmt in block.Statements)
        {
            switch (stmt)
            {
                case ReturnStatement ret:
                    CheckValue(ret.Value, returnType, ctx);
                    break;

                case LetStatement { TypeAnnotation: { } annotation } let:
                    ctx.CheckedLets.Add(let);
                    CheckValue(let.Value, annotation, ctx);
                    break;

                case IfStatement ifs:
                    WalkReturns(ifs.ThenBlock, returnType, isReturnPosition, ctx);
                    if (ifs.ElseBlock is { } elseBlock)
                        WalkReturns(elseBlock, returnType, isReturnPosition, ctx);
                    break;

                case ExprStatement { Expression: MatchExpr match } when BlockReturnSemantics.IsStatementShaped(match):
                    WalkMatchReturns(match, returnType, isReturnPosition: true, ctx);
                    break;
            }
        }

        if (block.TrailingExpr is null)
            return;

        if (block.TrailingExpr is MatchExpr trailingMatch && BlockReturnSemantics.IsStatementShaped(trailingMatch))
        {
            WalkMatchReturns(trailingMatch, returnType, isReturnPosition, ctx);
            return;
        }

        if (isReturnPosition)
            CheckValue(block.TrailingExpr, returnType, ctx);
    }

    private static void WalkMatchReturns(MatchExpr match, TypeRef returnType, bool isReturnPosition, Context ctx)
    {
        foreach (var arm in match.Arms)
        {
            switch (arm.Body)
            {
                case Block armBlock:
                    WalkReturns(armBlock, returnType, isReturnPosition, ctx);
                    break;
                case ReturnStatement ret:
                    CheckValue(ret.Value, returnType, ctx);
                    break;
                default:
                    if (isReturnPosition)
                        CheckValue(arm.Body, returnType, ctx);
                    break;
            }
        }
    }

    private static void CheckValue(AstNode value, ScopeType requiredType, Context ctx, string? source = null)
    {
        ctx.SlottedValues.Add(Unwrap(value));
        if (ctx.Analysis is { } analysis)
        {
            var node = Unwrap(value);
            if (analysis.Facts.JoinAt(node)?.RefusedSiblings == true) return;
            var slot = analysis.Facts.MisfitSlotAt(node) ?? analysis.Facts.SlotAt(node) ?? requiredType.Bind(analysis);
            if (slot is not null && analysis.Facts.TypeOf(node) is { } actual
                && ConversionLattice.Siblings(actual, slot, analysis) is not null)
                return;
        }
        if (ResultFlow.Branches(value))
        {
            foreach (var leaf in ResultFlow.Leaves(value))
                CheckValue(leaf, requiredType, ctx, source);
            return;
        }
        switch (Unwrap(value))
        {
            case ListExpr list when ListElementTarget(requiredType, ctx) is { } elementType:
                ctx.DirectListTargets.Add(list);
                foreach (var element in list.Elements)
                    CheckValue(element, elementType, ctx, source);
                return;
            case ConstructExpr { Type: { Name: "Map", TypeArgs.Count: 0 } } map
                when ListSlotOf(requiredType, ctx) is
                    { Identity: BoundTypeIdentity.BuiltIn { Name: "Map" }, TypeArguments: [var keyType, var entryType] }:
                foreach (var entry in map.Assignments.Where(a => a.IsMapEntry))
                {
                    CheckValue(entry.Key!, keyType, ctx, source);
                    CheckValue(entry.Value, entryType, ctx, source);
                }
                return;
            case CallExpr map when ElementCallbackBodyOf(map) is { } body
                                   && ListElementTarget(requiredType, ctx) is { } mappedElement
                                   && (IsTargetTypedBody(body)
                                       || ListElementTarget(mappedElement, ctx) is not null
                                       || IsOptionSlot(mappedElement, ctx)):
                ctx.TargetedElementCallbacks.Add(map);
                CheckValue(body, mappedElement, ctx, source);
                return;
            case CallExpr repeat when ListBuilders.IsRepeat(repeat)
                                      && ListElementTarget(requiredType, ctx) is { } repeatedElement:
                CheckValue(repeat.Arguments[0], repeatedElement, ctx, source);
                return;
            case CallExpr added when ListBuilders.AddedTo(added) is var (receiver, item)
                                     && ListElementTarget(requiredType, ctx) is { } addedElement:
                CheckValue(receiver, requiredType, ctx, source);
                CheckValue(item, addedElement, ctx, source);
                return;
            case CallExpr noneFold when FoldSeedOf(noneFold) is { } noneSeed && IsOptionSlot(requiredType, ctx)
                                        && ResultFlow.Leaves(noneSeed).All(IsNone):
                foreach (var leaf in ResultFlow.Leaves(noneSeed))
                    ctx.TargetedFoldSeeds.Add(Unwrap(leaf));
                if (ctx.Analysis is { } foldAnalysis && requiredType.Bind(foldAnalysis) is { } optionSlot)
                    foldAnalysis.PublishFoldSlot(noneFold, optionSlot);
                ctx.ListSlotOfFold[noneFold] = requiredType;
                if (RetypeFoldCallback(noneFold, ctx) is { } noneStep)
                    CheckValue(noneStep, requiredType, ctx, source);
                return;
            case CallExpr fold when FoldSeedOf(fold) is { } seed && SeedTakesTheSlot(seed):
                if (ListElementTarget(requiredType, ctx) is not null)
                {
                    ctx.ListSlotOfFold[fold] = requiredType;
                    var step = RetypeFoldCallback(fold, ctx);
                    foreach (var leaf in ListLeavesOf(seed))
                        ctx.TargetedFoldSeeds.Add(leaf);
                    CheckValue(seed, requiredType, ctx, source);
                    if (step is not null && ListElementTarget(requiredType, ctx) is { } stepElement)
                    {
                        foreach (var result in ResultFlow.Leaves(step))
                        {
                            for (var added = Unwrap(result);
                                 added is CallExpr
                                 {
                                     Target: MemberAccessExpr { Object: var receiver, MemberName: "add" },
                                     Arguments: [var item],
                                 };
                                 added = Unwrap(receiver))
                            {
                                ctx.Analysis?.PublishFoldStepItem(item);
                                CheckValue(item, stepElement, ctx, source);
                            }
                        }
                    }
                    return;
                }
                if (!ReportIfNarrowing(fold, requiredType, ctx, source))
                    ReportIfSlotMismatch(fold, requiredType, ctx, source);
                return;
            case SomeExpr some when OptionPayloadOf(requiredType, ctx) is { } containerPayload
                                    && (ListElementTarget(containerPayload, ctx) is not null
                                        || IsOptionSlot(containerPayload, ctx)
                                        || IsBytesSlot(containerPayload, ctx)
                                        || ctx.Analysis is { } payloadAnalysis
                                            && containerPayload.Bind(payloadAnalysis) is { } bound
                                            && payloadAnalysis.DeclarationOf(bound)?.Declaration is UnionDecl { TypeCases.Count: > 0 }
                                        || ResultFlow.Branches(some.Value)):
                CheckValue(some.Value, containerPayload, ctx, source);
                return;
            case var unwrapped:
                CheckSlotValue(unwrapped, requiredType, ctx, source);
                return;
        }
    }

    private static void CheckSlotValue(AstNode unwrapped, ScopeType requiredType, Context ctx, string? source)
    {
        var literalRange = new List<Diagnostic>();
        if (ctx.Analysis is { } analysis && requiredType.Bind(analysis) is { } target)
            IntegerRangeAnalyzer.CheckSlotLiterals(unwrapped, target, analysis, ctx.ScopeAt(unwrapped), literalRange);
        ctx.Diagnostics.AddRange(literalRange);
        if (literalRange.Count == 0)
            ReportIfConstantOutsideRange(unwrapped, requiredType, ctx, source);
        ReportIfByteElementOutsideRange(unwrapped, requiredType, ctx, source);
        // Division has its specific exact-conversion remedy.
        if (!ReportIfNarrowing(unwrapped, requiredType, ctx, source))
            ReportIfSlotMismatch(unwrapped, requiredType, ctx, source);
    }

    private static void ReportIfConstantOutsideRange(
        AstNode value, ScopeType requiredType, Context ctx, string? source)
    {
        var where = source is null ? "here" : $"here by {source}";
        if (Unwrap(value) is SomeExpr some)
        {
            if (Unwrap(some.Value) is SomeExpr && OptionPayloadOf(requiredType, ctx) is { } inner)
            {
                ReportIfConstantOutsideRange(some.Value, inner, ctx, source);
                return;
            }
            if (OptionPayloadWidthOf(requiredType, ctx) is not var (payloadWidth, lead))
                return;
            if (ResultFlow.Branches(some.Value))
            {
                foreach (var leaf in ResultFlow.Leaves(some.Value))
                    ReportConstantOutsideRange(leaf, payloadWidth, lead, leaf, requiredType.Format(), where, ctx);
                return;
            }
            ReportConstantOutsideRange(some.Value, payloadWidth, lead, some, requiredType.Format(), where, ctx);
            return;
        }
        if (WidthOf(requiredType, ctx) is { } width)
            ReportConstantOutsideRange(value, width, HoldsLead(requiredType.Head, width), value, requiredType.Format(), where, ctx);
    }

    private static void ReportIfByteElementOutsideRange(
        AstNode value, ScopeType requiredType, Context ctx, string? source)
    {
        if (Unwrap(value) is not ListExpr list || !IsBytesSlot(requiredType, ctx))
            return;
        var where = source is null ? "here" : $"here by {source}";
        foreach (var element in list.Elements)
        {
            var spelled = Syntax.TrulicExpressionFormatter.Format(element);
            if (FoldByte(element) is not { } folded)
            {
                if (TypesAsNothing(element, ctx))
                    continue;
                ctx.Diagnostics.Add(new Diagnostic(
                    DiagnosticCodes.WholeNumberConstantOutsideSlotRange,
                    $"`{spelled}` cannot be an element of the `{requiredType.Format()}` slot required {where}: "
                    + "an element of a `Bytes` literal is one byte, a constant from 0 to 255. Write a constant "
                    + "in that range, or build the value with `Bytes.FromHex` or `Bytes.FromString`.",
                    DiagnosticSeverity.Error,
                    element.Location));
                continue;
            }
            if (folded >= 0 && folded <= 255)
                continue;
            var shown = IsByteArithmetic(element) ? $" (its value is {folded})" : string.Empty;
            ctx.Diagnostics.Add(new Diagnostic(
                DiagnosticCodes.WholeNumberConstantOutsideSlotRange,
                $"`{spelled}`{shown} cannot be an element of the `{requiredType.Format()}` slot required {where}: "
                + "an element of a `Bytes` literal is one byte, which holds 0 to 255. Write a value in that range.",
                DiagnosticSeverity.Error,
                element.Location));
        }
    }

    private static System.Numerics.BigInteger? FoldByte(AstNode node) => node switch
    {
        ExprStatement statement => FoldByte(statement.Expression),
        LiteralExpr { Kind: LiteralKind.HexByte, RawValue: var raw }
            when raw.Length > 2
                 && System.Numerics.BigInteger.TryParse(
                     "0" + raw.Substring(2), System.Globalization.NumberStyles.AllowHexSpecifier,
                     System.Globalization.CultureInfo.InvariantCulture, out var hex)
            => hex,
        UnaryExpr { Operator: "-", Operand: var negated } => -FoldByte(negated),
        BinaryExpr { Operator: "+" or "-" or "*" } binary
            when FoldByte(binary.Left) is { } left && FoldByte(binary.Right) is { } right
            => binary.Operator switch
            {
                "+" => left + right,
                "-" => left - right,
                _ => left * right,
            },
        _ => WholeNumberConstants.Fold(node),
    };

    private static bool IsByteArithmetic(AstNode node) =>
        FoldByte(node) is not null
        && (node is ExprStatement statement ? statement.Expression : node)
            is BinaryExpr or UnaryExpr { Operand: not LiteralExpr };

    private static bool IsBytesSlot(ScopeType slot, Context ctx)
    {
        if (slot.Arguments.Count != 0)
            return false;
        if (!ctx.VisibleAliases.Shadows(slot.Head))
            return string.Equals(slot.Head, "Bytes", System.StringComparison.Ordinal);
        return ctx.Analysis is { } analysis
               && slot.Bind(analysis) is { } bound
               && analysis.ResolveBaseType(bound)?.Base is
                   { Identity: BoundTypeIdentity.BuiltIn { Name: "Bytes" }, TypeArguments.Count: 0 };
    }

    private static string HoldsLead(string spelled, string width) =>
        string.Equals(spelled, width, System.StringComparison.Ordinal)
            ? TypeProse.Describe(width)
            : $"`{spelled}` is {TypeProse.Describe(width)}, which";

    private static ScopeType? OptionPayloadOf(ScopeType slot, Context ctx)
    {
        if (slot.Head == "Option" && slot.Arguments is [var payload] && !ctx.VisibleAliases.Shadows("Option"))
            return payload;
        return ctx.Analysis is { } analysis
               && ctx.VisibleAliases.Shadows(slot.Head)
               && slot.Bind(analysis) is { } bound
               && analysis.ResolveBaseType(bound)?.Base is
                   { Identity: BoundTypeIdentity.BuiltIn { Name: "Option" }, TypeArguments: [{ } payloadType] }
            ? ScopeType.Of(payloadType)
            : null;
    }

    private static (string Width, string Lead)? OptionPayloadWidthOf(ScopeType slot, Context ctx)
    {
        if (slot.Head == "Option" && slot.Arguments is [{ Arguments.Count: 0 } payload] && !ctx.VisibleAliases.Shadows("Option"))
            return WidthOf(payload, ctx) is { } direct ? (direct, HoldsLead(payload.Head, direct)) : null;
        if (ctx.Analysis is not { } analysis
            || !ctx.VisibleAliases.Shadows(slot.Head)
            || slot.Bind(analysis) is not { } bound
            || analysis.ResolveBaseType(bound)?.Base is not
                { Identity: BoundTypeIdentity.BuiltIn { Name: "Option" }, TypeArguments: [{ } payloadType] } option
            || analysis.ResolveBaseType(payloadType)?.Base is not
                { Identity: BoundTypeIdentity.BuiltIn { Name: var width }, TypeArguments.Count: 0 })
        {
            return null;
        }
        return (width, $"`{slot.Head}` is an `{option.Name.Format()}`, and {TypeProse.Describe(width)}");
    }

    private static void ReportIfInferredLetConstantOutsideRange(LetStatement let, Context ctx)
    {
        // Computed-constant execution checks stay separate from VC definedness.
        if (ctx.Surface != Surface.Executable)
            return;
        foreach (var leaf in ResultFlow.Leaves(let.Value))
        {
            ReportConstantOutsideRange(
                leaf, "Integer", TypeProse.Describe("Integer"), leaf, "Integer",
                "here by a `let` that states no type, which binds a whole number as an `Integer`", ctx);
        }
    }

    private static void ReportIfUntargetedCallbackConstantOutsideRange(AstNode body, Context ctx)
    {
        if (ctx.Surface != Surface.Executable)
            return;
        var leaves = ResultFlow.Leaves(body).ToList();
        if (!leaves.All(leaf => WholeNumberConstants.Fold(leaf) is not null))
            return;
        foreach (var leaf in leaves)
        {
            ReportConstantOutsideRange(
                leaf, "Integer", TypeProse.Describe("Integer"), leaf, "Integer",
                "here by a `map` callback that no declared list reaches, which gives a whole number as an `Integer`",
                ctx);
        }
    }

    private static void ReportIfConstantOperandPastTheHost(BinaryExpr operation, Context ctx)
    {
        if (ctx.Surface != Surface.Executable || ctx.Analysis is not { } analysis)
            return;
        var (constant, other) = WholeNumberConstants.Fold(operation.Left) is not null
            ? (operation.Left, operation.Right)
            : (operation.Right, operation.Left);
        if (WholeNumberConstants.Fold(constant) is null || WholeNumberConstants.Fold(other) is not null)
            return;
        // Plain literals belong to IntegerRangeAnalyzer.
        if (operation.Operator is not ("+" or "-" or "*") && !WholeNumberConstants.IsArithmetic(constant))
            return;
        if (HirReader.After.Read(
                Unwrap(other), ctx.ScopeAt(other), ctx.TypesAt(other), ctx.BoundTypesAt(other),
                analysis, ctx.BindersAt(other)) is not { } otherType
            || analysis.ResolveBaseType(otherType)?.Base.Identity is not
                BoundTypeIdentity.BuiltIn { Name: "Integer" and var otherWidth })
        {
            return;
        }
        var beside = $"by `{operation.Operator}` beside {TypeProse.ArticleFor(otherWidth)} `{otherWidth}` operand";
        ReportConstantOutsideRange(
            constant, "Integer", TypeProse.Describe("Integer"), constant, "Integer",
            beside,
            ctx);
    }

    private static void ReportConstantOutsideRange(
        AstNode constant, string width, string holdsLead, AstNode at, string slotSpelling, string where, Context ctx)
    {
        if (width == "Integer" && !WholeNumberConstants.IsArithmetic(constant))
            return;
        if (WholeNumberConstants.Fold(constant) is not { } value || HostRangeOf(width) is not var (lo, hi))
            return;
        if (value >= lo && value <= hi)
            return;
        var spelled = Syntax.TrulicExpressionFormatter.Format(at);
        var folded = WholeNumberConstants.IsArithmetic(constant) ? $" (its value is {value})" : string.Empty;
        var remedy = WholeNumberConstants.IsArithmetic(constant)
            ? "Use a `Rational` operand before arithmetic, then choose a destination that represents the result exactly"
            : "Write a value in that range, or use a `Rational` destination";
        ctx.Diagnostics.Add(new Diagnostic(
            DiagnosticCodes.WholeNumberConstantOutsideSlotRange,
            $"`{spelled}`{folded} cannot fill the `{slotSpelling}` slot required {where}: {holdsLead} holds {lo} to {hi}. {remedy}.",
            DiagnosticSeverity.Error,
            at.Location));
    }

    private static string? WidthOf(ScopeType width, Context ctx)
    {
        if (width.Arguments.Count != 0)
            return null;
        if (!ctx.VisibleAliases.Shadows(width.Head) && HostRangeOf(width.Head) is not null)
            return width.Head;
        return ctx.Analysis is { } analysis
            && width.Bind(analysis) is { } bound
            && analysis.ResolveBaseType(bound)?.Base is
                { Identity: BoundTypeIdentity.BuiltIn { Name: var baseName }, TypeArguments.Count: 0 }
                ? baseName
                : null;
    }

    private static (System.Numerics.BigInteger Lo, System.Numerics.BigInteger Hi)? HostRangeOf(string width) =>
        Naming.TypeMappingPolicy.TypeMappingPolicyFunctions.CsType(width) switch
        {
            "long" => (long.MinValue, long.MaxValue),
            "decimal" => (new System.Numerics.BigInteger(decimal.MinValue), new System.Numerics.BigInteger(decimal.MaxValue)),
            _ => null,
        };

    private static void TargetExpectedLists(AstNode value, ScopeType requiredType, Context ctx)
    {
        foreach (var leaf in ResultFlow.Leaves(value))
        {
            if (Unwrap(leaf) is not ListExpr list || ListElementTarget(requiredType, ctx) is not { } element)
                continue;
            ctx.DirectListTargets.Add(list);
            foreach (var item in list.Elements)
                TargetExpectedLists(item, element, ctx);
        }
    }

    private static ScopeType? ListElementTarget(ScopeType requiredType, Context ctx)
    {
        var target = ListSlotOf(requiredType, ctx);
        return target is
        {
            Identity: BoundTypeIdentity.BuiltIn { Name: "List" },
            TypeArguments.Count: 1
        }
            ? ScopeType.Of(target.TypeArguments[0])
            : null;
    }

    private static BoundType? ListSlotOf(ScopeType requiredType, Context ctx) =>
        ctx.Analysis is { } analysis && requiredType.Bind(analysis) is { } bound
            ? analysis.ResolveBaseType(bound)?.Base ?? bound
            : null;

    private static AstNode Unwrap(AstNode node) =>
        node is ExprStatement es ? Unwrap(es.Expression) : node;

    private static void WalkStructureMembers(
        string name,
        IReadOnlyList<FieldDecl> fields,
        IReadOnlyList<ExampleBlock> examples,
        TransitionsBlock? transitions,
        Context ctx,
        ModuleDecl module,
        UnionDecl? hostUnion = null)
    {
        foreach (var field in fields)
        {
            if (field.Default is not { } def)
                continue;
            CheckValue(def, field.Type, ctx);
            WalkValueSites(def, ctx);
        }

        foreach (var example in examples)
        {
            var exampleFields = example.Type is { } spelled && spelled.Name == name
                ? ctx.Analysis?.ConstructFieldSlots(spelled) ?? WrittenSlots(fields)!
                : WrittenSlots(fields)!;
            foreach (var assignment in example.Assignments)
                CheckFieldAssignment(assignment, exampleFields, ctx);
        }

        if (transitions is not null)
        {
            // A fact's arrows (#744) write the fields as a command's do.
            foreach (var update in transitions.Entries
                         .Concat(transitions.Handles.SelectMany(group => group.Facts))
                         .SelectMany(e => e.Arrows)
                         .SelectMany(a => a.WithUpdates))
            {
                CheckFieldAssignment(update, WrittenSlots(fields)!, ctx);
            }
            CheckBuiltStates(transitions, ctx);
            CheckComputedTargets(fields, transitions, ctx, module, hostUnion);
        }
    }

    private static void CheckBuiltStates(TransitionsBlock transitions, Context ctx)
    {
        if (ctx.Analysis is not { } analysis)
            return;
        foreach (var arrow in transitions.Entries
                     .Concat(transitions.Handles.SelectMany(group => group.Facts))
                     .SelectMany(entry => entry.Arrows))
        {
            if (arrow.Inherited || arrow.TargetVariant is not CallExpr call)
                continue;
            List<(TypeRef Declared, bool MeansTheSame)?>? slots = call.Target switch
            {
                IdentifierExpr head
                    when analysis.Facts.SymbolOf(head) is Binding.Symbol.Variant variant
                    && analysis.VariantDomainOf(variant.Owner, analysis.VariantInjectionScope())?.PayloadOf(variant.Name)
                        is { } payload
                    && payload.Count == call.Arguments.Count =>
                    [.. payload.Select(field => ((TypeRef, bool)?)(field.Type,
                        ctx.TypeScope.MemberTypeMeansTheSame(variant.Owner.Name.Head, field.Type.Name)))],
                QualifiedIdentifierExpr => VariantPayloadSlots(call, ctx),
                _ => null,
            };
            if (slots is null)
                continue;
            ctx.NotCalls.Add(call);
            ctx.BuiltTargets.Add(call);
            var caseParams = CaseTypeParams(call, ctx);
            for (var i = 0; i < call.Arguments.Count && i < slots.Count; i++)
            {
                if (slots[i] is not var (declared, meansTheSame) || call.Arguments[i] is IdentifierExpr { Name: "self" })
                    continue;
                if (NamesAny(declared, caseParams))
                    CheckPayloadLiterals(call.Arguments[i], ctx);
                CheckDeclaredSlot(call.Arguments[i], declared, meansTheSame, ctx,
                        $"payload {i + 1} of {DescribeCallee(call.Target, "variant")}");
            }
        }
    }

    private static void CheckComputedTargets(
        IReadOnlyList<FieldDecl> fields, TransitionsBlock transitions, Context ctx, ModuleDecl module, UnionDecl? hostUnion)
    {
        if (ctx.Analysis is not { } analysis)
            return;
        var stateUnion = hostUnion
            ?? (transitions.TargetField is { } governed
                && fields.FirstOrDefault(f => f.Name == governed) is { } field
                && ctx.Symbols.ResolveType(field.Type.Name)?.Declaration is UnionDecl held
                    ? held
                    : null);
        if (stateUnion is not { TypeParams.Count: 0, TypeCases.Count: > 0 })
            return;
        var local = module.Declarations.Any(declaration => ReferenceEquals(declaration, stateUnion));
        var entered = TransitionTargets.EnteredBy(analysis);
        foreach (var arrow in transitions.Entries
                     .Concat(transitions.Handles.SelectMany(group => group.Facts))
                     .SelectMany(entry => entry.Arrows))
        {
            if (arrow.Inherited || arrow.TargetVariant is not { } target || entered(target) is not { } entersCase)
                continue;
            if (stateUnion.TypeCases.FirstOrDefault(t => UnionCases.NameOf(t) == entersCase) is not { } caseType
                || (!local && !SymbolTable.IsBuiltInTypeName(caseType.Name)))
                continue;
            CheckValue(target, caseType, ctx);
        }
    }

    private static void CheckFieldAssignment(
        FieldAssignment assignment, IReadOnlyList<(FieldDecl Field, ScopeType Type)> fields, Context ctx)
    {
        if (assignment.Path.Count == 1 &&
            fields.FirstOrDefault(f => f.Field.Name == assignment.Path[0]).Type is { } field)
        {
            CheckValue(assignment.Value, field, ctx);
        }
    }

    private static void WalkValueSites(AstNode node, Context ctx)
    {
        if (node is CallExpr foldCall && FoldSeedOf(foldCall) is { } foldSeed)
        {
            foreach (var leaf in ListLeavesOf(foldSeed))
                ctx.FoldSeeds.Add(leaf);
            RecordIfUntypedNone(foldSeed, seed: true, ctx);
        }
        if (node is LetStatement { TypeAnnotation: null, Value: var noneValue })
            RecordIfUntypedNone(noneValue, seed: false, ctx);
        if (node is LetStatement { TypeAnnotation: { } letType } annotatedLet && ctx.CheckedLets.Add(annotatedLet))
            CheckValue(annotatedLet.Value, letType, ctx);
        if (node is LetStatement { TypeAnnotation: null } inferredLet)
            ReportIfInferredLetConstantOutsideRange(inferredLet, ctx);
        if (node is LetStatement { TypeAnnotation: null } pinnedLet
            && ctx.Analysis?.Facts.PinOf(pinnedLet) is { } pin
            && ctx.CheckedLets.Add(pinnedLet))
        {
            CheckValue(pinnedLet.Value, pin, ctx, "the use that types it");
        }
        if (node is CallExpr steppedFold && FoldSeedOf(steppedFold) is { } stepSeed
            && !ResultFlow.Leaves(stepSeed).All(IsNone)
            && steppedFold.Arguments[^1] is LambdaExpr { Body: LambdaExpr { Body: var step } }
            && ctx.Analysis is { } foldAnalysis
            && (EffectiveAccumulator(steppedFold, ctx) ?? foldAnalysis.Facts.TypeOf(steppedFold)) is { } accumulator)
        {
            foreach (var result in ResultFlow.Leaves(step))
                if (foldAnalysis.Facts.TypeOf(result) is { } stepType
                    && Binding.ConversionLattice.IsStoredContainer(stepType, foldAnalysis))
                    CheckValue(result, accumulator, ctx);
        }
        if (node is CallExpr untargetedMap && !ctx.TargetedElementCallbacks.Contains(untargetedMap)
            && ConstantCallbackOf(untargetedMap) is { } untargetedBody)
        {
            ReportIfUntargetedCallbackConstantOutsideRange(untargetedBody, ctx);
        }
        ReportIfUntargetedBranchesDisagree(node, ctx);
        if (node is BinaryExpr operation)
            ReportIfConstantOperandPastTheHost(operation, ctx);
        switch (node)
        {
            case var none when ctx.UntypedNones.TryGetValue(none, out var isSeed) && !ctx.TargetedFoldSeeds.Contains(none):
                ReportUntypedNone(none, isSeed, ctx);
                break;
            case ListExpr list when !ctx.DirectListTargets.Contains(list):
                if (list.Elements.Count == 0)
                    ReportUntypedEmptyList(list, ctx);
                else
                    ReportUntargetedListConflict(list, ctx);
                break;
            case WithExpr with
                when ctx.Analysis is { } withAnalysis
                     && HirReader.After.TypeNameOf(with.Base, ctx.ScopeAt(with), withAnalysis) is { } baseName
                     && FieldsOf(baseName, ctx) is { } withFields:
            {
                foreach (var assignment in with.Assignments.OfType<FieldAssignment>())
                {
                    if (assignment.Path.Count > 1)
                        CheckStoredContainerAtBoundSlot(assignment.Value, ctx);
                    else if (assignment.Path.Count == 1
                             && withFields.FirstOrDefault(f => f.Name == assignment.Path[0]) is { } field)
                    {
                        if (InstantiatedFieldSlot(assignment.Value, field.Type, TypeParamsOf(ctx.Symbols.ResolveType(baseName)?.Declaration),
                                withAnalysis.Facts.TypeOf(with.Base), ctx) is { } instantiated)
                            CheckValue(assignment.Value, instantiated, ctx, $"field '{field.Name}' of '{baseName}'");
                        else
                            CheckDeclaredSlot(assignment.Value, field.Type,
                                ctx.TypeScope.MemberTypeMeansTheSame(baseName, field.Type.Name), ctx,
                                $"field '{field.Name}' of '{baseName}'");
                    }
                }
                break;
            }
            case ConstructExpr { Type: { Name: "Map", TypeArgs.Count: 2 } } map:
                foreach (var entry in map.Assignments.Where(assignment => assignment.IsMapEntry))
                {
                    CheckStoredContainerAtBoundSlot(entry.Key!, ctx);
                    CheckStoredContainerAtBoundSlot(entry.Value, ctx);
                }
                break;
            case ConstructExpr construct:
            {
                var typeName = construct.Type.Name;
                var resolvedConstruct = ctx.Analysis?.ConstructType(construct.Type);
                var constructDeclaration = resolvedConstruct is null
                    ? null
                    : ctx.Analysis?.DeclarationOf(resolvedConstruct);
                var declFields = ctx.Analysis?.ConstructFieldSlots(construct.Type);
                string? caseOwner = null;
                var errorCase = false;
                var literalsOnly = false;
                if (declFields is null && ctx.Analysis is { } analysis
                    && analysis.Facts.TypeOf(construct) is { } built
                    && analysis.DeclarationOf(built)?.Declaration is (UnionDecl or ErrorDecl) and var builtDeclaration
                    && analysis.VariantDomainOf(built, analysis.VariantInjectionScope())?.PayloadOf(typeName.Split('.')[^1]) is { } payload)
                {
                    declFields = WrittenSlots(payload);
                    caseOwner = built.Name.Head;
                    errorCase = builtDeclaration is ErrorDecl;
                    literalsOnly = built.TypeArguments.Count > 0;
                }
                var fieldOwner = constructDeclaration?.Declaration switch
                {
                    ShapeDecl shape => shape.Name,
                    EntityDecl entity => entity.Name,
                    _ when caseOwner is not null => caseOwner,
                    _ when declFields is not null && typeName.Contains('.') =>
                        typeName.Split('.')[0],
                    _ => typeName,
                };
                var caseParams = ctx.Analysis?.Facts.TypeOf(construct) is { } instance
                    ? CaseTypeParams(instance, ctx.Analysis)
                    : [];
                if (declFields is not null)
                {
                    foreach (var assignment in construct.Assignments)
                    {
                        if (assignment.Path.Count != 1)
                            continue;
                        if (declFields.FirstOrDefault(f => f.Field.Name == assignment.Path[0])
                            is not { Field: { } field, Type: var fieldType })
                            continue;
                        if (literalsOnly || NamesAny(fieldType, caseParams))
                            CheckPayloadLiterals(assignment.Value, ctx);
                        if (literalsOnly)
                            continue;
                        if (InstantiatedFieldSlot(assignment.Value, fieldType, TypeParamsOf(constructDeclaration?.Declaration),
                                ctx.Analysis?.Facts.TypeOf(construct), ctx) is { } instantiated)
                        {
                            CheckValue(assignment.Value, instantiated, ctx, $"field '{field.Name}' of '{fieldOwner}'");
                            continue;
                        }
                        var meansTheSame = ctx.TypeScope.MemberTypeMeansTheSame(fieldOwner, fieldType.Head);
                        if (!(errorCase && meansTheSame))
                            CheckDeclaredSlot(assignment.Value, fieldType, meansTheSame, ctx,
                                $"field '{field.Name}' of '{fieldOwner}'");
                    }
                }
                break;
            }

            case CallExpr { Target: MemberAccessExpr bytesTarget } bytesCall
                when !ctx.NotCalls.Contains(bytesCall)
                     && ctx.Analysis is { } bytesAnalysis
                     && BytesMembers.Of(bytesTarget.MemberName) is { Parameter: { } slot } member
                     && member.Arity == bytesCall.Arguments.Count
                     && BytesMembers.ReceiverIsAByteString(
                         bytesTarget.Object, ctx.Scope, bytesAnalysis):
            {
                CheckValue(bytesCall.Arguments[0], TypeRef.Simple(slot), ctx,
                    $"the argument of '{member.Name}' on a 'Bytes'");
                break;
            }

            case CallExpr { Target: ItExpr } application
                when ctx.Analysis?.Facts.SymbolOf(application.Target) is Binding.Symbol.Declaration subject
                     && ctx.Analysis.FunctionsByName.TryGetValue(subject.Name, out var underTest):
            {
                for (var i = 0; i < application.Arguments.Count; i++)
                    if (HirTyping.PositionalRowSlot(underTest, i) is ({ } type, var name, var kind))
                        CheckValue(application.Arguments[i], type, ctx,
                            Binding.RowSlot.SourceIn(kind, name, $"function '{underTest.Name}'"));
                break;
            }

            case CallExpr call when !ctx.NotCalls.Contains(call)
                                    && ctx.Analysis?.CallParameterSlots(
                                        call.Target, ctx.BindersAt(call)) is { } slots
                                    && slots.Count == call.Arguments.Count:
            {
                var declared = ctx.Analysis!.DeclaredCallParameters(call.Target);
                var slotTypes = ctx.Analysis.CallParameterTypes(call.Target, ctx.BindersAt(call));
                for (var i = 0; i < call.Arguments.Count; i++)
                {
                    if (slots[i] is { } slot && slotTypes?[i] is { } slotType)
                    {
                        CheckValue(call.Arguments[i], slotType, ctx,
                            $"parameter '{slot.Name}' of {DescribeCallee(call.Target)}");
                    }
                    else if (declared is { } parameters && parameters.Count == slots.Count
                             && parameters[i] is { } foreign)
                    {
                        var source = $"parameter '{foreign.Name}' of {DescribeCallee(call.Target)}";
                        foreach (var leaf in ResultFlow.Leaves(call.Arguments[i]))
                            ReportIfConstantOutsideRange(Unwrap(leaf), foreign.Type, ctx, source);
                    }
                }
                break;
            }

            case CallExpr ctorCall when !ctx.BuiltTargets.Contains(ctorCall) && VariantPayloadSlots(ctorCall, ctx) is { } payloads:
            {
                var caseParams = CaseTypeParams(ctorCall, ctx);
                for (var i = 0; i < ctorCall.Arguments.Count && i < payloads.Count; i++)
                {
                    if (payloads[i] is not var (declared, meansTheSame))
                        continue;
                    if (NamesAny(declared, caseParams))
                        CheckPayloadLiterals(ctorCall.Arguments[i], ctx);
                    CheckDeclaredSlot(ctorCall.Arguments[i], declared, meansTheSame, ctx,
                        $"payload {i + 1} of {DescribeCallee(ctorCall.Target, "variant")}");
                }
                break;
            }

        }

        foreach (var child in AstWalk.EvaluatedChildren(node))
            WalkValueSites(child, ctx);
    }

    private static void CheckStoredContainerAtBoundSlot(AstNode value, Context ctx)
    {
        if (ctx.Analysis is { } analysis
            && analysis.Facts.MisfitSlotAt(value) is { } slot
            && analysis.ResolveBaseType(slot)?.Base.Identity is
                BoundTypeIdentity.BuiltIn { Name: "List" or "Map" or "Option" } container
            && analysis.Facts.TypeOf(value) is { } type
            && analysis.ResolveBaseType(type)?.Base.Identity == container)
            CheckValue(value, slot, ctx);
    }

    internal static bool SeedTakesTheSlot(AstNode seed) =>
        ListBuilders.Leaves(seed).Any() || IntrinsicSeed(seed);

    private static bool IntrinsicSeed(AstNode seed) =>
        ResultFlow.Leaves(seed).Any(leaf =>
            Unwrap(leaf) is CallExpr call && (ElementCallbackBodyOf(call) is not null || FoldSeedOf(call) is not null));

    private static AstNode? FoldSeedOf(CallExpr call)
    {
        var member = call.Target switch
        {
            MemberAccessExpr access => access.MemberName,
            QualifiedIdentifierExpr { Parts.Count: >= 2 } path => path.Parts[path.Parts.Count - 1],
            _ => null,
        };
        return member is not null
            && IntrinsicMemberCalls.IsReserved(member)
            && IntrinsicCallSignatures.CollectionOperation(member) is
                { ResultKind: CollectionResultKind.FoldSeed, ResultArgumentIndex: var index }
            && index >= 0 && index < call.Arguments.Count
                ? call.Arguments[index]
                : null;
    }

    private static AstNode? ConstantCallbackOf(CallExpr call) =>
        ElementCallbackBodyOf(call) is { } body && IsConstantBody(body) ? body : null;

    private static bool IsConstantBody(AstNode body)
    {
        var leaves = ResultFlow.Leaves(body).ToList();
        return leaves.Count > 0 && leaves.All(IsConstant);
    }

    public static bool IsTargetTypedBody(AstNode body)
    {
        if (ResultFlow.Branches(body))
            return true;
        var leaves = ResultFlow.Leaves(body).ToList();
        return leaves.Count > 0 && leaves.All(leaf =>
            IsConstant(leaf) || Unwrap(leaf) is SomeExpr || IsNone(leaf) || ListBuilders.Builds(Unwrap(leaf)));
    }

    private static bool IsNone(AstNode node) =>
        Unwrap(node) is NoneExpr or IdentifierExpr { Name: "None" } or LiteralExpr { Kind: LiteralKind.None };

    private static bool IsOptionSlot(ScopeType slot, Context ctx) =>
        ListSlotOf(slot, ctx) is { Identity: BoundTypeIdentity.BuiltIn { Name: "Option" }, TypeArguments.Count: 1 };

    private static AstNode? ElementCallbackBodyOf(CallExpr call)
    {
        var member = call.Target switch
        {
            MemberAccessExpr access => access.MemberName,
            QualifiedIdentifierExpr { Parts.Count: >= 2 } path => path.Parts[path.Parts.Count - 1],
            _ => null,
        };
        if (member is null
            || !IntrinsicMemberCalls.IsReserved(member)
            || IntrinsicCallSignatures.CollectionOperation(member) is not
                { ResultKind: CollectionResultKind.LambdaList, ResultArgumentIndex: var index }
            || index < 0 || index >= call.Arguments.Count
            || call.Arguments[index] is not LambdaExpr { Body: var body })
        {
            return null;
        }
        return body;
    }

    private static IEnumerable<ListExpr> ListLeavesOf(AstNode seed) =>
        ResultFlow.Leaves(seed).OfType<ListExpr>();

    private static void ReportUntypedEmptyList(ListExpr list, Context ctx)
    {
        if (ctx.Surface != Surface.Executable || TypedByAUse(list, ctx))
            return;
        if (ctx.InferredLetLeaves.TryGetValue(list, out var initializer)
            && !ReferenceEquals(initializer, list)
            && ASiblingTypesAsAList(initializer, ctx))
        {
            return;
        }
        var position = ctx.InferredLetValues.Contains(list) || ctx.InferredLetLeaves.ContainsKey(list)
            ? "the value of a `let` that states no type"
            : ctx.FoldSeeds.Contains(list) && !ctx.TargetedFoldSeeds.Contains(list)
                ? "the seed of a `fold` whose result no declared list type targets"
                : null;
        if (position is null)
            return;
        ctx.Diagnostics.Add(new Diagnostic(
            DiagnosticCodes.ListLiteralNeedsElementType,
            $"An empty list literal here is {position}, so it has no element type. "
            + "Write the typed empty list `List<T> { }`, or declare the type the value fills.",
            DiagnosticSeverity.Error,
            list.Location)
        {
            Length = list.End is { } end && end.Line == list.Location.Line
                ? System.Math.Max(1, end.Column - list.Location.Column)
                : 1,
        });
    }

    private static bool TypedByAUse(AstNode value, Context ctx) =>
        ctx.Analysis is { } analysis
        && (analysis.Facts.UsedAtTwoTypes(value)
            || analysis.Facts.IsPinnedValue(value)
            || ctx.InferredLetLeaves.TryGetValue(value, out var initializer) && analysis.Facts.IsPinnedValue(initializer));

    private static void RecordIfUntypedNone(AstNode value, bool seed, Context ctx)
    {
        var leaves = ResultFlow.Leaves(value).ToList();
        if (leaves.All(IsNone))
        {
            foreach (var leaf in leaves)
                ctx.UntypedNones[Unwrap(leaf)] = seed;
        }
    }

    private static void ReportUntypedNone(AstNode none, bool seed, Context ctx)
    {
        if (ctx.Surface != Surface.Executable || TypedByAUse(none, ctx))
            return;
        var position = seed
            ? "the seed of a `fold` whose result no declared `Option` type targets"
            : "the value of a `let` that states no type";
        ctx.Diagnostics.Add(new Diagnostic(
            DiagnosticCodes.NoneNeedsOptionType,
            $"`None` here is {position}, so it has no payload type. Declare the `Option<T>` type the value fills.",
            DiagnosticSeverity.Error,
            none.Location));
    }

    private static void ReportIfUntargetedBranchesDisagree(AstNode node, Context ctx)
    {
        if (ctx.Surface != Surface.Executable || ctx.Analysis is not { } analysis)
            return;
        IEnumerable<AstNode> roots = node switch
        {
            LetStatement { TypeAnnotation: null, Value: var value } let when analysis.Facts.PinOf(let) is null => [value],
            IfExpr conditional => [conditional.Condition],
            IfStatement conditional => [conditional.Condition],
            BinaryExpr { Operator: "==" or "!=" } equality
                when TypesAsNothing(equality.Left, ctx) && TypesAsNothing(equality.Right, ctx) =>
                [equality.Left, equality.Right],
            MemberAccessExpr { Object: var receiver, MemberName: var member }
                when IntrinsicMemberCalls.IsReserved(member) && !ctx.SlottedValues.Contains(Unwrap(receiver)) => [receiver],
            _ => [],
        };
        foreach (var root in roots)
        {
            foreach (var disagreement in analysis.Facts.DisagreementsBelow(root))
            {
                if (analysis.Facts.JoinAt(disagreement.Branch)?.RefusedSiblings == true) continue;
                if (ctx.DisagreeingBranches.Add(disagreement.Branch))
                    ctx.Diagnostics.Add(Diagnose(disagreement, node is IfExpr or IfStatement));
            }
        }
    }

    private static Diagnostic Diagnose(BranchDisagreement disagreement, bool booleanCondition)
    {
        var (earlier, other) = (disagreement.Earlier.Name.Format(), disagreement.Other.Name.Format());
        var reason = disagreement.Mismatch switch
        {
            null => disagreement.BuiltInReason ?? "neither converts to the other",
            { Kind: ConversionLattice.Misfit.TypeArguments } =>
                "their type arguments differ, and branches join no two instances of one declaration",
            _ when disagreement.Unions.Count > 0 =>
                "they fit "
                + string.Join(" and ", disagreement.Traits.Select(trait => $"the trait `{trait.Name.Format()}`")
                    .Concat(disagreement.Unions.Select(union => $"the union `{union.Name.Format()}`")))
                + ", and nothing here picks one",
            _ when disagreement.Traits.Count > 1 =>
                $"they share the traits {string.Join(" and ", disagreement.Traits.Select(trait => $"`{trait.Name.Format()}`"))}, "
                + "and nothing here picks one",
            var mismatch => TypeProse.Reason(mismatch, "their"),
        };
        var kind = disagreement.Branch switch
        {
            IfExpr => "`if`",
            MatchExpr => "`match`",
            TableExpr => "`table`",
            _ => "block",
        };
        var message = $"The branches of this {kind} give `{earlier}` and `{other}`, which have no common type: "
            + reason + (booleanCondition
                ? ". Every result of an `if` condition must convert to `Boolean`."
                : ". Nothing here states the type the value fills. "
                    + "Make every branch give one type, or state the type, as `let v: T = …` does.");
        return disagreement.Mismatch switch
        {
            null => new Diagnostic(
                DiagnosticCodes.ScalarSlotTypeMismatch, message, DiagnosticSeverity.Error, disagreement.Result.Location),
            { Kind: ConversionLattice.Misfit.TypeArguments } => new Diagnostic(
                DiagnosticCodes.GenericTypeArgumentMismatch, message, DiagnosticSeverity.Error, disagreement.Result.Location),
            _ => new Diagnostic(
                DiagnosticCodes.DeclaredTypeMismatch, message, DiagnosticSeverity.Error, disagreement.Result.Location),
        };
    }

    private static bool TypesAsNothing(AstNode operand, Context ctx) =>
        ctx.Analysis is { } analysis
        && HirReader.After.Read(
            Unwrap(operand), ctx.ScopeAt(operand), ctx.TypesAt(operand), ctx.BoundTypesAt(operand),
            analysis, ctx.BindersAt(operand)) is null;

    private static bool ASiblingTypesAsAList(AstNode initializer, Context ctx)
    {
        if (ctx.Analysis is not { } analysis)
            return false;
        var joined = HirTyping.JoinTypes(ResultFlow.Leaves(initializer), analysis.Facts.TypeOf, analysis.Facts, analysis);
        return joined is null || analysis.Facts.IsReadMerge(initializer)
            ? Lists(null) || joined is not null && Lists(joined)
            : Lists(joined);

        bool Lists(Dictionary<AstNode, BoundType?>? view)
        {
            var typed = new List<BoundType>();
            foreach (var leaf in ResultFlow.Leaves(initializer))
            {
                if (Unwrap(leaf) is ListExpr { Elements.Count: 0 })
                    continue;
                if ((view is not null && view.TryGetValue(Unwrap(leaf), out var join)
                        ? join
                        : HirReader.After.Read(
                            Unwrap(leaf), ctx.ScopeAt(leaf), ctx.TypesAt(leaf), ctx.BoundTypesAt(leaf), analysis, ctx.BindersAt(leaf))) is not { } type)
                {
                    return false;
                }
                typed.Add(type);
            }
            return Binding.ConversionLattice.CommonType(typed, analysis) is { } common
                && analysis.ResolveBaseType(common)?.Base is { Identity: BoundTypeIdentity.BuiltIn { Name: "List" } };
        }
    }

    private static void ReportUntargetedListConflict(ListExpr list, Context ctx)
    {
        if (ctx.Analysis is not { } analysis) return;
        if (analysis.Facts.JoinAt(list)?.RefusedSiblings == true) return;
        var composition = HirReader.After.ComposeList(
            list,
            ctx.ScopeAt(list),
            ctx.TypesAt(list),
            ctx.BoundTypesAt(list),
            analysis,
            ctx.BindersAt(list),
            analysis.Facts.HasNoSlot(list)
                ? HirTyping.JoinTypes(list.Elements, analysis.Facts.TypeOf, analysis.Facts, analysis)
                : null);
        if (composition.Kind != HirReader.ListCompositionKind.Conflict)
            return;

        var names = composition.ElementTypes
            .Select(type => type.Name.Format())
            .Distinct(System.StringComparer.Ordinal)
            .ToList();
        if (names.Count < 2) return;
        var choices = composition.ElementTypes
            .GroupBy(type => type.Name.Format(), System.StringComparer.Ordinal)
            .Select(group => group.First())
            .Where(target => composition.ElementTypes.All(
                source => analysis.ValueFitsSlot(source, target)))
            .Select(target => $"`List<{target.Name.Format()}>`")
            .ToList();
        var remedy = choices.Count > 0
            ? $"Add a direct {string.Join(" or ", choices)} type annotation."
            : "Make the elements compatible or add a compatible direct `List<T>` type annotation.";
        ctx.Diagnostics.Add(new Diagnostic(
            DiagnosticCodes.ListLiteralNeedsElementType,
            $"List literal mixes {string.Join(" and ", names.Select(name => $"`{name}`"))}. "
            + remedy,
            DiagnosticSeverity.Error,
            list.Location)
        {
            Length = list.End is { } end && end.Line == list.Location.Line
                ? System.Math.Max(1, end.Column - list.Location.Column)
                : 1,
        });
    }

    private static void WalkPatternSites(
        AstNode root, IReadOnlyDictionary<string, string> rootScope, Context ctx)
    {
        if (ctx.Analysis is null)
            return;

        foreach (var site in HirReader.After.Collect(
                     root, rootScope, ctx.Analysis, [], static n => n is MatchExpr or TableExpr))
        {
            switch (site.Node)
            {
                case MatchExpr match:
                    var handling = ctx.Analysis.HandlingOf(match);
                    foreach (var arm in match.Arms)
                    {
                        if (handling is not null
                            && !HirReader.IsWildcard(arm.Pattern)
                            && !RejectionSites.IsValueArm(handling, arm.Pattern, ctx.Analysis))
                        {
                            if (ctx.ModuleLookup is { } lookup
                                && RejectionSites.ErrorDomainOf(handling, lookup) is { } errors)
                                CheckPatternSlots(arm.Pattern, ctx, ContextOfDeclaringModule(errors, ctx));
                            continue;
                        }
                        CheckPatternSlots(arm.Pattern, ctx, ctx);
                    }
                    break;

                case TableExpr table:
                    foreach (var row in table.Rows)
                        for (var i = 0; i < row.Patterns.Count && i < table.InputVars.Count; i++)
                            CheckPatternSlots(row.Patterns[i], ctx, ctx);
                    break;
            }
        }
    }

    private static Context ContextOfDeclaringModule(VariantDomain union, Context ctx)
    {
        if (ctx.ModuleLookup is not { } lookup
            || union.DeclaringModule is not { } owner
            || string.Equals(owner, ctx.ConsumingModule, System.StringComparison.Ordinal)
            || !lookup.TryGetValue(owner, out var declaring))
            return ctx;
        var symbols = new SymbolTable(declaring.Name);
        symbols.Register(declaring);
        return new Context(
            symbols,
            ModuleAnalysis.Build(declaring, lookup.Values.ToList()),
            lookup,
            declaring.Name,
            ctx.NotCalls,
            ctx.Diagnostics)
        {
            Surface = ctx.Surface,
        };
    }

    private static void CheckPatternSlots(AstNode pattern, Context typing, Context ctx)
    {
        if (typing.Analysis is not { } analysis)
            return;
        var positions = new List<PatternPosition>();
        PatternPositions.Collect(
            pattern,
            analysis.Facts.PatternSlotOf(pattern),
            describes: null,
            analysis,
            node => ClassifyExpr(node, ctx) is "Integer" or "Decimal" or "Rational"
                           || ContainsPlainDivision(node),
            positions);

        var injectionScope = analysis.VariantInjectionScope();
        foreach (var position in positions)
        {
            if (position.Slot is not { } held || position.Describes is null
                || DeclaredTypeSubjects.ResolveBound(held, analysis, injectionScope)?.Identity.TerminalTypeName
                    is not { } declared)
                continue;
            ReportIfNarrowing(
                position.Node, TypeRef.Simple(declared), ctx,
                $"the pattern position '{position.Describes}'");
        }
    }

    private static List<(TypeRef Declared, bool MeansTheSame)?>? VariantPayloadSlots(CallExpr call, Context ctx)
    {
        if (ctx.Analysis is not { } analysis)
            return null;
        if (call.Target is not QualifiedIdentifierExpr qualified || qualified.Parts.Count < 2)
            return null;
        if (WrittenOwners.PatternOwnerSpelling(call.Target, analysis) is not { } owner)
            return null;

        var scope = ctx.TypeScope;

        var variant = qualified.Parts[^1];
        if (analysis.Facts.SymbolOf(call.Target) is Symbol.Variant { Owner: var union, Name: var caseName }
            && analysis.VariantDomainOf(union, analysis.VariantInjectionScope())?.TypeCaseOf(caseName) is { } caseType)
            return call.Arguments.Count == 1 ? [(caseType, scope.MemberTypeMeansTheSame(owner, caseType.Name))] : null;
        var payloads = new List<(TypeRef, bool)?>(call.Arguments.Count);
        var any = false;
        for (var i = 0; i < call.Arguments.Count; i++)
        {
            var declared = analysis.VariantPayloadTypeRef(owner, variant, i);
            any |= declared is not null;
            payloads.Add(declared is null ? null : (declared, scope.MemberTypeMeansTheSame(owner, declared.Name)));
        }
        return any ? payloads : null;
    }

    private static void CheckDeclaredSlot(AstNode value, ScopeType declared, bool meansTheSame, Context ctx, string source)
    {
        if (meansTheSame)
        {
            CheckValue(value, declared, ctx, source);
            return;
        }
        foreach (var leaf in ResultFlow.Leaves(value))
            ReportIfConstantOutsideRange(Unwrap(leaf), declared, ctx, source);
    }

    private static ScopeType? InstantiatedFieldSlot(
        AstNode value, ScopeType fieldType, IReadOnlyList<string> typeParams, BoundType? instance, Context ctx)
    {
        if (!NamesAny(fieldType, typeParams) || ctx.Analysis is not { } analysis)
            return null;
        if ((analysis.Facts.MisfitSlotAt(value) ?? analysis.Facts.SlotAt(value)) is { } slot
            && !NamesAny(slot, typeParams))
            return slot;
        if (instance is null || instance.TypeArguments.Count != typeParams.Count)
            return null;
        var arguments = new Dictionary<string, BoundType>(StringComparer.Ordinal);
        for (var i = 0; i < typeParams.Count; i++)
            arguments[typeParams[i]] = instance.TypeArguments[i];
        if (fieldType.Bind(analysis) is { } declared)
            return Substituted(declared, arguments);
        // Temporary (#1651): a written field type that does not bind is read by its spelling.
        return fieldType is ScopeType.Written { Type: var written } ? ScopeType.Of(SpelledSubstituted(written, arguments)) : null;

        // The written field type with each type parameter it names by itself read as the instance's argument.
        static BoundType Substituted(BoundType type, Dictionary<string, BoundType> arguments) =>
            type.Name.Arguments.Count == 0 && arguments.TryGetValue(type.Name.Head, out var argument)
                ? argument
                : type.TypeArguments.Count == 0
                    ? type
                    : BoundType.Made(type.Name.Head, type.Identity,
                        [.. type.TypeArguments.Select(arg => Substituted(arg, arguments))], type.Location);

        static TypeRef SpelledSubstituted(TypeRef type, Dictionary<string, BoundType> arguments) =>
            type.TypeArgs.Count == 0 && arguments.TryGetValue(type.Name, out var argument)
                ? argument.Name.SpelledAt(argument.Location)
                : new TypeRef(type.Name, [.. type.TypeArgs.Select(arg => SpelledSubstituted(arg, arguments))], type.Location);
    }

    private static void CheckPayloadLiterals(AstNode value, Context ctx)
    {
        if (ctx.Surface == Surface.Executable && ctx.Lowered && ctx.Analysis is { } analysis
            && analysis.Facts.SlotAt(value) is { } slot)
            IntegerRangeAnalyzer.CheckSlotLiterals(value, slot, analysis, ctx.ScopeAt(value), ctx.AfterTyping);
    }

    private static IReadOnlyList<string> CaseTypeParams(CallExpr construction, Context ctx) =>
        ctx.Analysis is { } analysis && analysis.Facts.SymbolOf(construction.Target) is Symbol.Variant { Owner: var union }
            ? CaseTypeParams(union, analysis)
            : [];

    private static IReadOnlyList<string> CaseTypeParams(BoundType union, ModuleAnalysis analysis) =>
        analysis.DeclarationOf(union)?.Declaration is UnionDecl declaration ? declaration.TypeParams : [];

    private static bool NamesAny(ScopeType type, IReadOnlyList<string> names) =>
        type.Arguments.Count == 0 && names.Contains(type.Head) || type.Arguments.Any(arg => NamesAny(arg, names));

    private static IReadOnlyList<string> TypeParamsOf(AstNode? declaration) => declaration switch
    {
        ShapeDecl shape => shape.TypeParams,
        EntityDecl entity => entity.TypeParams,
        _ => [],
    };

    private static string DescribeCallee(AstNode target, string noun = "function") => target switch
    {
        IdentifierExpr id => $"{noun} '{id.Name}'",
        QualifiedIdentifierExpr q => $"{noun} '{string.Join(".", q.Parts)}'",
        _ => "the callee",
    };

    private static IReadOnlyList<FieldDecl>? FieldsOf(string typeName, Context ctx) =>
        ctx.Symbols.ResolveType(typeName)?.Declaration switch
            {
                ShapeDecl s => s.Fields,
                EntityDecl e => e.Fields,
                _ => null,
            };

    private static bool IsTheBuiltInItself(string typeName, Context ctx) =>
        IsTheBuiltInItself(typeName, ctx.VisibleAliases);

    public static bool IsTheBuiltInItself(string typeName, VisibleAliases aliases) =>
        ConversionLattice.Governs(typeName, typeName) && !aliases.Shadows(typeName);

    public readonly struct VisibleAliases
    {
        private readonly HashSet<string>? _names;

        private VisibleAliases(HashSet<string> names) => _names = names;

        public static VisibleAliases For(
            ModuleDecl module, IReadOnlyList<ModuleDecl>? scope)
        {
            var names = new HashSet<string>(System.StringComparer.Ordinal);
            foreach (var alias in module.Declarations.OfType<TypeAliasDecl>())
                names.Add(alias.Name);

            if (scope is null)
                return new VisibleAliases(names);

            var byPath = new Dictionary<string, ModuleDecl>(System.StringComparer.Ordinal);
            foreach (var other in scope)
                if (!ReferenceEquals(other, module) && !byPath.ContainsKey(other.Name))
                    byPath[other.Name] = other;

            foreach (var import in module.Imports)
            {
                if (!byPath.TryGetValue(import.ModulePath, out var imported))
                    continue;
                var selective = import.TypeList.Count > 0
                    ? new HashSet<string>(import.TypeList, System.StringComparer.Ordinal)
                    : null;
                foreach (var alias in imported.Declarations.OfType<TypeAliasDecl>())
                    if (selective is null || selective.Contains(alias.Name))
                        names.Add(alias.Name);
            }

            return new VisibleAliases(names);
        }

        public bool Shadows(string typeName) => _names?.Contains(typeName) == true;
    }

    public static bool ConstantSpellsSlot(AstNode value, string slotBase) =>
        TargetTypesToItsSlot(value, slotBase);

    public static bool IsConstant(AstNode value) =>
        Unwrap(value) switch
        {
            LiteralExpr => true,
            UnaryExpr { Operator: "-" } neg => IsConstant(neg.Operand),
            BinaryExpr { Operator: "+" or "-" or "*" } b => IsConstant(b.Left) && IsConstant(b.Right),
            _ => false,
        };

    private static bool TargetTypesToItsSlot(AstNode value, string slotBase) =>
        TargetTypesToItsSlot(value, slotBase, bare: true);

    private static bool TargetTypesToItsSlot(AstNode value, string slotBase, bool bare) =>
        Unwrap(value) switch
        {
            LiteralExpr { Kind: LiteralKind.String } =>
                string.Equals(slotBase, "String", System.StringComparison.Ordinal)
                || (bare && StringLiteralScalars.Contains(slotBase)),
            LiteralExpr { Kind: LiteralKind.Integer } => ConversionLattice.IsNumeric(slotBase),
            LiteralExpr { Kind: LiteralKind.Decimal } =>
                slotBase is "Decimal" or "Rational",
            LiteralExpr { Kind: LiteralKind.Boolean } =>
                string.Equals(slotBase, "Boolean", System.StringComparison.Ordinal),
            UnaryExpr { Operator: "-" } neg => TargetTypesToItsSlot(neg.Operand, slotBase, bare: false),
            BinaryExpr { Operator: "+" or "-" or "*" } b =>
                TargetTypesToItsSlot(b.Left, slotBase, bare: false)
                && TargetTypesToItsSlot(b.Right, slotBase, bare: false),
            _ => false,
        };

    private static readonly HashSet<string> StringLiteralScalars =
        new(HostTypeMapping.StringLiteralScalarNames, System.StringComparer.Ordinal);

    private static void ReportIfSlotMismatch(
        AstNode value, ScopeType requiredType, Context ctx, string? source)
    {
        if (ctx.Analysis is null)
            return;

        if (AggregateValue(value, requiredType, ctx) is { } aggregate)
        {
            ReportSlotMismatch(value, aggregate, requiredType.Head, source, ctx);
            return;
        }
        if (ReportIfTraitNotDeclared(value, requiredType, ctx, source))
            return;
        // A value of another declaration is the typing pass's refusal.
        if (ReportIfKindsDiffer(value, requiredType, ctx, source))
            return;

        var slotName = requiredType.Head;
        if (ListSlotOf(requiredType, ctx) is { Identity: BoundTypeIdentity.BuiltIn { Name: "Option" }, TypeArguments.Count: 1 })
        {
            ReportIfOptionPayloadMismatch(value, requiredType, ctx, source);
            return;
        }
        if (ListElementTarget(requiredType, ctx) is not null
            || ListSlotOf(requiredType, ctx) is { Identity: BoundTypeIdentity.BuiltIn { Name: "Map" }, TypeArguments.Count: 2 })
        {
            ReportIfStoredElementMismatch(value, requiredType, ctx, source);
            return;
        }
        // A result converts each arm, but never across kinds.
        if (ListSlotOf(requiredType, ctx) is { Identity: BoundTypeIdentity.BuiltIn { Name: "Result" }, TypeArguments.Count: 2 }
            && ReportIfStoredElementMismatch(value, requiredType, ctx, source))
        {
            return;
        }
        if (Capabilities.IsCapabilityOnlyType(slotName) && !ctx.VisibleAliases.Shadows(slotName))
        {
            ReportIfNotALiteralText(value, slotName, ctx, source);
            return;
        }
        if (!IsTheBuiltInItself(slotName, ctx))
            return;
        if (TargetTypesToItsSlot(value, slotName))
            return;
        var baseOf = BaseOfParts(Scopes.At(value, ctx), ctx);
        if (!ConversionLattice.IsNumeric(slotName)
            && !Binding.ResultFlow.Branches(Unwrap(value))
            && HirReader.HoldsDivisionOrRounding(value))
        {
            if (TableBase(value, Scopes.At(value, ctx), ctx) is { } given
                && ConversionLattice.Governs(given, slotName) && !ConversionLattice.Accepts(given, slotName))
            {
                ReportSlotMismatch(value, given, slotName, source, ctx);
            }
            return;
        }
        if (Unwrap(value) is RoundedExpr rounded)
        {
            if (TableBase(rounded, Scopes.At(value, ctx), ctx) is { } roundedType
                && ConversionLattice.Governs(roundedType, slotName)
                && !ConversionLattice.Accepts(roundedType, slotName))
                ReportSlotMismatch(value, roundedType, slotName, source, ctx,
                    "Use an explicit exact representation conversion after rounding");
            return;
        }
        var declared = ValueType(value, Scopes.At(value, ctx), ctx);
        declared ??= HostJoinedLetType(value, ctx);
        if (declared is null || !IsTheBuiltInItself(declared, ctx))
            return;

        if (!ConversionLattice.Governs(declared, slotName))
            return;
        if (ConversionLattice.Accepts(declared, slotName))
            return;

        ReportSlotMismatch(value, declared, slotName, source, ctx);
    }

    private static bool ReportIfTraitNotDeclared(
        AstNode value, ScopeType requiredType, Context ctx, string? source)
    {
        var analysis = ctx.Analysis!;
        if (Unwrap(value) is SomeExpr some && OptionPayloadOf(requiredType, ctx) is { } payload)
        {
            var refused = false;
            foreach (var leaf in ResultFlow.Leaves(some.Value))
                refused |= ReportIfTraitNotDeclared(leaf, payload, ctx, source);
            return refused;
        }
        if (requiredType.Bind(analysis) is not { } slotType
            || TraitConformance.TraitOf(slotType, analysis) is not { } trait
            || HirReader.After.Read(
                Unwrap(value), ctx.ScopeAt(value), ctx.TypesAt(value), ctx.BoundTypesAt(value),
                analysis, ctx.BindersAt(value)) is not { } valueType
            || TraitConformance.UndeclaredBy(valueType, trait, analysis) is not { } declaration)
        {
            return false;
        }
        var where = source is null ? "here" : $"here by {source}";
        var remedy = declaration.KindWithoutTraits is { } kind
            ? $"An {kind} declares no traits, so pass a value of a type that declares `{trait.Name}`."
            : $"Add `: {trait.Name}` to the declaration of `{declaration.Name}`, or pass a value of a type that declares it.";
        ctx.Diagnostics.Add(new Diagnostic(
            DiagnosticCodes.TraitConformanceNotDeclared,
            $"A value of type `{valueType.Name.Format()}` cannot fill the `{requiredType.Format()}` slot required {where}: "
            + $"`{declaration.Name}` does not declare `{trait.Name}`, and matching members do not make it conform. "
            + remedy,
            DiagnosticSeverity.Error,
            value.Location));
        return true;
    }

    private static bool ReportIfKindsDiffer(
        AstNode value, ScopeType requiredType, Context ctx, string? source)
    {
        var analysis = ctx.Analysis!;
        if (requiredType.Bind(analysis) is not { } slotType)
            return false;
        if (HirReader.After.Read(
                Unwrap(value), ctx.ScopeAt(value), ctx.TypesAt(value), ctx.BoundTypesAt(value),
                analysis, ctx.BindersAt(value)) is { } valueType)
            return ReportIfKindsClash(value, valueType, slotType, requiredType.Format(), source, ctx);
        var refused = false;
        foreach (var result in analysis.Facts.ResultsAt(Unwrap(value), slotType, analysis))
        {
            if (!ReferenceEquals(result.Node, Unwrap(value))
                && result.Type is { } resultType)
                refused |= ReportIfKindsClash(result.Node, resultType, result.Slot, result.Slot.Name.Format(), source, ctx);
        }
        return refused;
    }

    private static bool ReportIfKindsClash(
        AstNode value, BoundType valueType, BoundType slotType, string slotName, string? source, Context ctx)
    {
        var analysis = ctx.Analysis!;
        if (ConversionLattice.KindClash(valueType, slotType, analysis) is { } clash)
        {
            ReportKindClash(value, valueType, slotName, clash, source, ctx);
            return true;
        }
        if (ConversionLattice.StoredLands(valueType, slotType, analysis)
            || ConversionLattice.ElementClash(valueType, slotType, analysis) is not { } element)
            return false;
        var where = source is null ? "here" : $"here by {source}";
        var valueName = valueType.Name.Format();
        ctx.Diagnostics.Add(new Diagnostic(
            DiagnosticCodes.DeclaredTypeMismatch,
            $"A value of type `{valueName}` cannot fill the `{slotName}` slot required {where}: it holds "
            + $"`{element.Value.Name.Format()}` where `{element.Slot.Name.Format()}` is required: "
            + $"{TypeProse.ElementReason(element, analysis)}. Pass a value of type `{slotName}`, or declare the slot as `{valueName}`.",
            DiagnosticSeverity.Error,
            value.Location));
        return true;
    }

    private static void ReportKindClash(
        AstNode value, BoundType valueType, string slotName, ConversionLattice.Clash clash, string? source, Context ctx)
    {
        var where = source is null ? "here" : $"here by {source}";
        var valueName = valueType.Name.Format();
        var declared = ctx.Analysis!.ResolveBaseType(valueType)?.Base is { } valueBase
            && ConversionLattice.IsDeclaredKind(valueBase, ctx.Analysis);
        var lead = $"A value of type `{valueName}` cannot fill the `{slotName}` slot required {where}: ";
        // Each code is raised by name, so the prose gate reads its severity.
        ctx.Diagnostics.Add(clash == ConversionLattice.Clash.NotAnOption
            ? new Diagnostic(
                declared ? DiagnosticCodes.DeclaredTypeMismatch : DiagnosticCodes.ScalarSlotTypeMismatch,
                lead + $"`{valueName}` is not an option, and nothing wraps a value in `Some`. Write `Some(…)` around it.",
                DiagnosticSeverity.Error,
                value.Location)
            : new Diagnostic(
                DiagnosticCodes.DeclaredTypeMismatch,
                lead + $"one is a declared type and the other is built in, and neither converts to the other. "
                + $"Pass a value of type `{slotName}`, or declare the slot as `{valueName}`.",
                DiagnosticSeverity.Error,
                value.Location));
    }

    private static BoundType? EffectiveAccumulator(CallExpr fold, Context ctx) =>
        ctx.ListSlotOfFold.TryGetValue(fold, out var slot) ? Bind(slot, ctx) : null;

    private static AstNode? RetypeFoldCallback(CallExpr fold, Context ctx)
    {
        if (ctx.Analysis is not { } analysis
            || EffectiveAccumulator(fold, ctx) is not { } accumulator
            || HirReader.After.FoldStep(
                fold, accumulator, ctx.ScopeAt(fold), ctx.TypesAt(fold), ctx.BoundTypesAt(fold),
                analysis, ctx.BindersAt(fold))
                is not var (_, step))
        {
            return null;
        }
        foreach (var site in HirReader.After.CollectUnder(
                     step.Body, step.Scope, step.Types, step.BoundTypes, analysis, static _ => true))
        {
            ctx.Scopes[site.Node] = site.Scope;
            ctx.Types[site.Node] = site.Types;
            ctx.BoundTypes[site.Node] = site.BoundTypes;
            ctx.Binders[site.Node] = site.Binders;
        }
        return step.Body;
    }

    private static void ReportIfNotALiteralText(AstNode value, string slotName, Context ctx, string? source)
    {
        if (Unwrap(value) is LiteralExpr { Kind: LiteralKind.String } or NoneExpr)
            return;
        var where = source is null ? "here" : $"here by {source}";
        var what = ValueType(value, Scopes.At(value, ctx), ctx) is { } declared
            ? TypeProse.Describe(declared)
            : $"`{Syntax.TrulicExpressionFormatter.Format(Unwrap(value))}`";
        ctx.Diagnostics.Add(new Diagnostic(
            DiagnosticCodes.ScalarSlotTypeMismatch,
            $"{TypeProse.Capitalised(what)} cannot fill the `{slotName}` slot required {where}: "
            + $"only a literal locale text spells a `{slotName}`. Write the text in the row, as in \"sv-SE\".",
            DiagnosticSeverity.Error,
            value.Location));
    }

    private static void ReportSlotMismatch(
        AstNode value, string declared, string slotName, string? source, Context ctx,
        string? remedy = null)
    {
        var where = source is null ? "here" : $"here by {source}";

        ctx.Diagnostics.Add(new Diagnostic(
            DiagnosticCodes.ScalarSlotTypeMismatch,
            $"{TypeProse.Describe(declared)} cannot fill the `{slotName}` "
            + $"slot required {where}: "
            + (remedy ?? TypeProse.Remedy(declared, slotName)) + ".",
            DiagnosticSeverity.Error,
            value.Location));
    }

    private static string? AggregateValue(AstNode value, ScopeType slot, Context ctx) =>
        slot.Bind(ctx.Analysis!) is { } slotType
        && ctx.Analysis!.ResolveBaseType(slotType)?.Base.Identity is BoundTypeIdentity.BuiltIn { Name: var slotBase }
        && ConversionLattice.Governs(slotBase, slotBase)
        && !(Unwrap(value) is ListExpr && slotBase == "Bytes")
            ? HirReader.After.Read(
                  value, ctx.ScopeAt(value), ctx.TypesAt(value), ctx.BoundTypesAt(value), ctx.Analysis,
                  ctx.BindersAt(value)) is { } bound
                ? HirReader.AggregateName(bound, ctx.Analysis) is { } aggregate
                    ? AliasNameOf(bound, value, ctx) ?? aggregate
                    : null
                : ListBuilders.Builds(Unwrap(value)) ? "List" : null
            : null;

    private static string? AliasNameOf(BoundType bound, AstNode value, Context ctx) =>
        bound.Identity is BoundTypeIdentity.Declared
        && HirReader.NameHere(bound, value, ctx.Analysis!) is { } name
        && ctx.Analysis!.IsAliasName(name)
            ? name
            : null;

    private static bool ReportIfStoredElementMismatch(
        AstNode value, ScopeType requiredType, Context ctx, string? source)
    {
        var scopes = Scopes.At(value, ctx);
        if (requiredType.Bind(ctx.Analysis!) is not { } slotType
            || HirReader.After.Read(
                Unwrap(value), scopes.Scope, scopes.Types, scopes.BoundTypes, ctx.Analysis!, scopes.Binders)
            is not { } valueType)
        {
            return false;
        }
        var where = source is null ? "here" : $"here by {source}";
        if (ctx.Analysis!.ResolveBaseType(slotType)?.Base.Identity is BoundTypeIdentity.BuiltIn { Name: "List" or "Map" } container
            && ctx.Analysis!.ResolveBaseType(valueType)?.Base is
                { Identity: BoundTypeIdentity.BuiltIn { Name: var scalar }, TypeArguments.Count: 0 }
            && ConversionLattice.Governs(scalar, scalar))
        {
            var noun = container.Name.ToLowerInvariant();
            ctx.Diagnostics.Add(new Diagnostic(
                DiagnosticCodes.ScalarSlotTypeMismatch,
                $"{TypeProse.DescribeCapitalised(valueType.Name.Format())} cannot fill the "
                + $"`{slotType.Name.Format()}` slot required {where}: {TypeProse.Describe(scalar)} is not a {noun}, "
                + $"and this language defines no conversion between them. Write a {noun}, or declare the slot as "
                + $"{TypeProse.Describe(valueType.Name.Format())}.",
                DiagnosticSeverity.Error,
                value.Location));
            return true;
        }
        if (StoredScalars(valueType, slotType, ctx) is not var (mismatch, code))
            return false;
        var slotContainer = ctx.Analysis!.ResolveBaseType(slotType)?.Base.Name.Format() ?? slotType.Name.Format();
        ctx.Diagnostics.Add(new Diagnostic(
            code,
            $"{TypeProse.DescribeCapitalised(valueType.Name.Format())} cannot fill the "
            + $"`{slotType.Name.Format()}` slot required {where}: {mismatch} "
            + $"Declare the value as a `{slotContainer}` (a `let` takes an annotation), "
            + $"or declare the slot as a `{valueType.Name.Format()}`.",
            DiagnosticSeverity.Error,
            value.Location));
        return true;
    }

    private static (string Reason, string Code)? StoredScalars(BoundType value, BoundType slot, Context ctx)
    {
        if (ctx.Analysis!.ResolveBaseType(value)?.Base is not
                { Identity: BoundTypeIdentity.BuiltIn { Name: "List" or "Map" or "Option" or "Result" } container } valueBase
            || ctx.Analysis.ResolveBaseType(slot)?.Base is not
                { Identity: BoundTypeIdentity.BuiltIn { Name: var slotContainer } } slotBase
            || container.Name != slotContainer
            || valueBase.TypeArguments.Count == 0
            || valueBase.TypeArguments.Count != slotBase.TypeArguments.Count
            || ConversionLattice.StoredLands(value, slot, ctx.Analysis))
        {
            return null;
        }
        if (container.Name is "Option" or "Result")
        {
            for (var i = 0; i < valueBase.TypeArguments.Count; i++)
            {
                if (DifferingKinds(valueBase.TypeArguments[i], slotBase.TypeArguments[i], ctx) is var (valueKind, slotKind))
                {
                    var part = container.Name == "Option" ? "payload" : i == 0 ? "success value" : "error";
                    return ($"an {(container.Name == "Option" ? "option" : "result")} converts its {part} only "
                        + $"within one kind, and `{valueKind}` does not fill `{slotKind}` there: one is a container "
                        + "and the other is not.", DiagnosticCodes.ScalarSlotTypeMismatch);
                }
            }
            return null;
        }
        for (var i = 0; i < valueBase.TypeArguments.Count; i++)
        {
            var part = container.Name == "List" ? "element" : i == 0 ? "key" : "value";
            var head = $"a {container.Name.ToLowerInvariant()} converts its {part}s one by one, and ";
            if (DifferingScalars(valueBase.TypeArguments[i], slotBase.TypeArguments[i], ctx) is var (valueScalar, slotScalar, aliases))
            {
                return aliases
                    ? (head + AliasElement(valueScalar, slotScalar, part), DiagnosticCodes.DeclaredTypeMismatch)
                    : (head + $"{TypeProse.Describe(valueScalar)} {part} does not convert to {TypeProse.Describe(slotScalar)} one.",
                        DiagnosticCodes.ScalarSlotTypeMismatch);
            }
            if (DifferingKinds(valueBase.TypeArguments[i], slotBase.TypeArguments[i], ctx) is var (valueKind, slotKind))
            {
                return (head + $"`{valueKind}` {part}s do not fill `{slotKind}` {part}s: one is a container and the other is not.",
                    DiagnosticCodes.ScalarSlotTypeMismatch);
            }
        }
        return null;
    }

    private static (string Value, string Slot)? DifferingKinds(BoundType value, BoundType slot, Context ctx, int depth = 0)
    {
        if (ModuleAnalysis.SameType(value, slot) || depth > 16)
            return null;
        if (ctx.Analysis!.ResolveBaseType(value)?.Base is not { Identity: BoundTypeIdentity.BuiltIn { Name: var valueName } } valueBase
            || ctx.Analysis.ResolveBaseType(slot)?.Base is not { Identity: BoundTypeIdentity.BuiltIn { Name: var slotName } } slotBase)
        {
            return null;
        }
        var valueContainer = valueName is "List" or "Option" or "Map" or "Result" && valueBase.TypeArguments.Count > 0;
        var slotContainer = slotName is "List" or "Option" or "Map" or "Result" && slotBase.TypeArguments.Count > 0;
        if (valueContainer != slotContainer)
        {
            var scalar = valueContainer ? slotName : valueName;
            return ConversionLattice.Governs(scalar, scalar) ? (value.Name.Format(), slot.Name.Format()) : null;
        }
        if (!valueContainer || valueName != slotName || valueBase.TypeArguments.Count != slotBase.TypeArguments.Count)
            return null;
        for (var i = 0; i < valueBase.TypeArguments.Count; i++)
            if (DifferingKinds(valueBase.TypeArguments[i], slotBase.TypeArguments[i], ctx, depth + 1) is { } pair)
                return pair;
        return null;
    }

    private static (string Value, string Slot, bool Aliases)? DifferingScalars(BoundType value, BoundType slot, Context ctx, int depth = 0)
    {
        if (ModuleAnalysis.SameType(value, slot) || depth > 16)
            return null;
        if (ctx.Analysis!.ResolveBaseType(value)?.Base is not { Identity: BoundTypeIdentity.BuiltIn { Name: var valueName } } valueBase
            || ctx.Analysis.ResolveBaseType(slot)?.Base is not { Identity: BoundTypeIdentity.BuiltIn { Name: var slotName } } slotBase)
        {
            return null;
        }
        if (valueBase.TypeArguments.Count == 0 && slotBase.TypeArguments.Count == 0)
        {
            if (!IsTheBuiltInItself(valueName, ctx)
                || !IsTheBuiltInItself(slotName, ctx)
                || !ConversionLattice.Governs(valueName, slotName)
                || ConversionLattice.Between(value, slot, ctx.Analysis) is not null)
                return null;
            if (!ConversionLattice.Accepts(valueName, slotName))
                return (valueName, slotName, false);
            return string.Equals(valueName, slotName, System.StringComparison.Ordinal)
                ? null
                : (value.Name.Format(), slot.Name.Format(), true);
        }
        if (valueName is not ("List" or "Option" or "Map" or "Result")
            || valueName != slotName
            || valueBase.TypeArguments.Count != slotBase.TypeArguments.Count)
        {
            return null;
        }
        for (var i = 0; i < valueBase.TypeArguments.Count; i++)
            if (DifferingScalars(valueBase.TypeArguments[i], slotBase.TypeArguments[i], ctx, depth + 1) is { } pair)
                return pair;
        return null;
    }

    private static string AliasElement(string value, string slot, string part) =>
        $"a `{value}` {part} does not convert to a `{slot}` one: an alias converts to its base, never to another alias.";

    private static void ReportIfOptionPayloadMismatch(
        AstNode value, ScopeType requiredType, Context ctx, string? source)
    {
        var scopes = Scopes.At(value, ctx);
        if (requiredType.Bind(ctx.Analysis!) is not { } slotType)
            return;
        var where = source is null ? "here" : $"here by {source}";
        if (Unwrap(value) is SomeExpr some
            && ConstantPayloadMismatch(some, slotType, scopes, ctx) is { } mismatch)
        {
            ctx.Diagnostics.Add(new Diagnostic(
                DiagnosticCodes.ScalarSlotTypeMismatch,
                $"`{Syntax.TrulicExpressionFormatter.Format(some)}` cannot fill the "
                + $"`{slotType.Name.Format()}` slot required {where}: "
                + TypeProse.PayloadRemedy(mismatch.ValueBase, mismatch.SlotBase) + ".",
                DiagnosticSeverity.Error,
                value.Location));
            return;
        }
        if (HirReader.After.Read(
                Unwrap(value), scopes.Scope, scopes.Types, scopes.BoundTypes, ctx.Analysis!, scopes.Binders)
            is not { } valueType)
            return;
        if (StoredScalars(valueType, slotType, ctx) is var (kinds, kindsCode))
        {
            ctx.Diagnostics.Add(new Diagnostic(
                kindsCode,
                $"{TypeProse.DescribeCapitalised(valueType.Name.Format())} cannot fill the "
                + $"`{slotType.Name.Format()}` slot required {where}: {kinds} Declare the value as "
                + $"`{slotType.Name.Format()}` (a `let` takes an annotation), "
                + $"or declare the slot as `{valueType.Name.Format()}`.",
                DiagnosticSeverity.Error,
                value.Location));
            return;
        }
        var valuePayload = valueType;
        var slotPayload = slotType;
        var peeled = new List<(BoundType Value, BoundType Slot)>();
        while (OptionPayload(ctx.Analysis!.ResolveBaseType(valuePayload)?.Base ?? valuePayload) is { } innerValue
               && OptionPayload(ctx.Analysis!.ResolveBaseType(slotPayload)?.Base ?? slotPayload) is { } innerSlot)
        {
            if (peeled.Any(pair => ModuleAnalysis.SameType(pair.Value, valuePayload)
                                   && ModuleAnalysis.SameType(pair.Slot, slotPayload)))
                return;
            peeled.Add((valuePayload, slotPayload));
            valuePayload = innerValue;
            slotPayload = innerSlot;
        }
        // Stored containers follow the same rule beneath Option layers.
        if (StoredScalars(valuePayload, slotPayload, ctx) is var (stored, storedCode))
        {
            ctx.Diagnostics.Add(new Diagnostic(
                storedCode,
                $"{TypeProse.DescribeCapitalised(valueType.Name.Format())} cannot fill the "
                + $"`{slotType.Name.Format()}` slot required {where}: {stored} Declare the value as "
                + $"`{slotType.Name.Format()}` (a `let` takes an annotation), "
                + $"or declare the slot as `{valueType.Name.Format()}`.",
                DiagnosticSeverity.Error,
                value.Location));
            return;
        }
        if (DifferingScalars(valuePayload, slotPayload, ctx) is (var valueAlias, var slotAlias, true))
        {
            ctx.Diagnostics.Add(new Diagnostic(
                DiagnosticCodes.DeclaredTypeMismatch,
                $"{TypeProse.DescribeCapitalised(valueType.Name.Format())} cannot fill the "
                + $"`{slotType.Name.Format()}` slot required {where}: an option converts its payload, and "
                + AliasElement(valueAlias, slotAlias, "payload") + " Declare the value as "
                + $"`{slotType.Name.Format()}` (a `let` takes an annotation), "
                + $"or declare the slot as `{valueType.Name.Format()}`.",
                DiagnosticSeverity.Error,
                value.Location));
            return;
        }
        var isSome = Unwrap(value) is SomeExpr;
        if ((isSome ? slotPayload : ctx.Analysis.ResolveBaseType(slotPayload)?.Base)
                is not { Identity: BoundTypeIdentity.BuiltIn, TypeArguments.Count: 0 }
            || isSome && valuePayload.Identity is not BoundTypeIdentity.BuiltIn
            || ctx.Analysis.ResolveBaseType(valuePayload)?.Base.TypeArguments.Count != 0
            || DifferingScalars(valuePayload, slotPayload, ctx) is not (var valueBase, var slotBase, false))
            return;

        ctx.Diagnostics.Add(new Diagnostic(
            DiagnosticCodes.ScalarSlotTypeMismatch,
            $"{TypeProse.DescribeCapitalised(valueType.Name.Format())} cannot fill the "
            + $"`{slotType.Name.Format()}` slot required {where}: "
            + TypeProse.PayloadRemedy(valueBase, slotBase) + ".",
            DiagnosticSeverity.Error,
            value.Location));
    }

    private static (string ValueBase, string SlotBase)? ConstantPayloadMismatch(
        SomeExpr some, BoundType slot, Scopes scopes, Context ctx)
    {
        if (OptionPayload(slot) is not { } payload)
            return null;
        if (some.Value is SomeExpr inner)
            return ConstantPayloadMismatch(inner, payload, scopes, ctx);
        if (!IsConstant(some.Value)
            || payload is not { Identity: BoundTypeIdentity.BuiltIn { Name: var slotBase }, TypeArguments.Count: 0 }
            || !IsTheBuiltInItself(slotBase, ctx)
            || TargetTypesToItsSlot(some.Value, slotBase))
        {
            return null;
        }
        return ValueType(some.Value, scopes, ctx) is { } valueBase && ConversionLattice.Governs(valueBase, slotBase)
            ? (valueBase, slotBase)
            : null;
    }

    private static BoundType? OptionPayload(BoundType type) =>
        type is { Identity: BoundTypeIdentity.BuiltIn { Name: "Option" }, TypeArguments: [var payload] }
            ? payload
            : null;

    private sealed record Scopes(
        IReadOnlyDictionary<string, string> Scope,
        IReadOnlyDictionary<string, TypeRef> Types,
        IReadOnlyDictionary<string, BoundType> BoundTypes,
        ISet<string>? Binders)
    {
        public static Scopes At(AstNode node, Context ctx) =>
            new(ctx.ScopeAt(node), ctx.TypesAt(node), ctx.BoundTypesAt(node), ctx.BindersAt(node));
    }

    private static Func<AstNode, string?> BaseOfParts(Scopes outer, Context ctx) => part =>
    {
        var scopes = ctx.Scopes.ContainsKey(part) ? Scopes.At(part, ctx) : outer;
        return HirReader.After.BoundBuiltInBase(
            part, scopes.Scope, scopes.Types, scopes.BoundTypes, ctx.Analysis!, scopes.Binders);
    };

    private static string? TableBase(AstNode node, Scopes scopes, Context ctx) =>
        HirReader.After.BoundBuiltInBase(
            node, scopes.Scope, scopes.Types, scopes.BoundTypes, ctx.Analysis!, scopes.Binders);

    private static string? ValueType(AstNode value, Scopes scopes, Context ctx) =>
        Unwrap(value) is BinaryExpr { Operator: "+" or "-" or "*" } or UnaryExpr { Operator: "-" }
            ? ArithmeticType(Unwrap(value), scopes, ctx)
            : HirReader.After.TypeNameOf(value, scopes.Scope, ctx.Analysis!)
              ?? IntrinsicResultType(value, scopes, ctx);

    private static string? ArithmeticType(AstNode node, Scopes scopes, Context ctx) =>
        HirReader.After.BoundBuiltInBase(node, scopes.Scope, scopes.Types,
            scopes.BoundTypes, ctx.Analysis!, scopes.Binders);

    private static string? IntrinsicResultType(AstNode value, Scopes scopes, Context ctx)
    {
        var target = Unwrap(value) is CallExpr call ? call.Target : Unwrap(value);
        var member = target switch
        {
            MemberAccessExpr access => access.MemberName,
            QualifiedIdentifierExpr { Parts.Count: >= 2 } path => path.Parts[^1],
            _ => null,
        };
        if (member is null || !IntrinsicMemberCalls.IsReserved(member))
            return null;
        var typed = Unwrap(value) is CallExpr { Arguments.Count: 0 } && IntrinsicMemberCalls.ZeroArgument(member)
            ? target
            : Unwrap(value);
        return HirReader.After.Read(
                typed, scopes.Scope, scopes.Types, scopes.BoundTypes,
                ctx.Analysis!, scopes.Binders)?.Identity
            is BoundTypeIdentity.BuiltIn builtIn
            ? builtIn.Name
            : null;
    }

    private static string? HostJoinedLetType(AstNode value, Context ctx)
    {
        if (Unwrap(value) is not IdentifierExpr id
            || !ctx.Initializers.TryGetValue(value, out var initializers)
            || !initializers.TryGetValue(id.Name, out var bound)
            || !ctx.InferredLetValues.Contains(bound)
            || !ResultFlow.Branches(Unwrap(bound)))
        {
            return null;
        }
        if (WholeNumberConstants.AllResultsFold(bound))
            return "Integer";
        string? widest = null;
        foreach (var leaf in ResultFlow.Leaves(bound))
        {
            var type = LeafType(leaf);
            if (type is null || !ConversionLattice.IsNumeric(type))
                return null;
            if (widest is null || !ConversionLattice.Accepts(type, widest))
                widest = type;
        }
        return widest;

        string? LeafType(AstNode leaf)
        {
            if (WholeNumberConstants.Fold(leaf) is not null)
                return "Integer";
            // Division and rounding retain the shared table's Rational type.
            if (HirReader.HoldsDivisionOrRounding(leaf))
            {
                return TableBase(leaf, Scopes.At(leaf, ctx), ctx);
            }
            return ValueType(leaf, Scopes.At(leaf, ctx), ctx);
        }
    }

    private static bool ReportIfNarrowing(
        AstNode value, ScopeType requiredType, Context ctx, string? source)
    {
        if (ctx.Analysis!.BaseTypeName(requiredType) != "Integer")
            return false;
        if (ClassifyExpr(value, ctx) != "Rational")
            return false;
        if (!ContainsPlainDivision(value))
            return false;

        var where = source is null ? "here" : $"here by {source}";

        ctx.Diagnostics.Add(new Diagnostic(
            DiagnosticCodes.DivisionResultRequiresExactConversion,
            $"this division produces a Rational, but a value of type '{requiredType.Format()}' is " +
            $"required {where}; `/` never truncates, so the narrowing must be explicit",
            DiagnosticSeverity.Error,
            value.Location)
        {
            Help = ctx.Surface switch
            {
                Surface.Forall => ForallHelp,
                _ => ExecutableHelp,
            },
        });
        return true;
    }

    private const string ExecutableHelp =
        "select any required grid, then use `.toIntegerExact()`; rounding retains Rational";

    private const string ForallHelp = ExecutableHelp;

    private static string? ClassifyExpr(AstNode node, Context ctx) =>
        HirReader.After.BoundBuiltInBase(node, ctx.ScopeAt(node),
            ctx.TypesAt(node), ctx.BoundTypesAt(node), ctx.Analysis!, ctx.BindersAt(node));

    private static bool ContainsPlainDivision(AstNode node) => node switch
    {
        BinaryExpr { Operator: "/" } => true,
        BinaryExpr { Operator: "+" or "-" or "*" } bin =>
            ContainsPlainDivision(bin.Left) || ContainsPlainDivision(bin.Right),
        UnaryExpr { Operator: "-" } neg => ContainsPlainDivision(neg.Operand),
        _ => false,
    };

}
