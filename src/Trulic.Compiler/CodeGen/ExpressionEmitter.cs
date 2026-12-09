using System.Collections.ObjectModel;
using System.Text;
using Trulic.Compiler.Ast;

namespace Trulic.Compiler.CodeGen;

public static partial class ExpressionEmitter
{
    [System.ThreadStatic]
    private static int _branchIdCounter;

    [System.ThreadStatic]
    private static bool _emitBranchTracking;

    [System.ThreadStatic]
    private static bool _productionEmit;

    internal static bool IsProductionEmit => _productionEmit;

    internal static void SetProductionEmit(bool enabled) => _productionEmit = enabled;

    public static void ResetBranchCounter() => _branchIdCounter = 0;

    [System.ThreadStatic]
    private static bool _branchIdSessionActive;

    public static bool BranchIdSessionActive => _branchIdSessionActive;

    public static void BeginBranchIdSession()
    {
        _branchIdSessionActive = true;
        _branchIdCounter = 0;
    }

    public static void EndBranchIdSession() => _branchIdSessionActive = false;

    internal static int GetBranchIdCounter() => _branchIdCounter;

    internal static void SetBranchIdCounter(int value) => _branchIdCounter = value;

    public static void SetBranchTrackingEnabled(bool enabled) => _emitBranchTracking = enabled;

    public static bool BranchTrackingEnabled => _emitBranchTracking;

    private static int NextBranchId() => _branchIdCounter++;

    internal static int RecordTransitionOutcome(AstNode node, BranchSiteKind kind)
    {
        var id = NextBranchId();
        BranchTableCollector.Record(new EmittedBranchSite(id, kind, node.Location,
            [new BranchOutcome(0, node.Location, node.End)]));
        return id;
    }

    internal static string EmitTransitionGuard(AstNode guard) => EmitGuard(guard);

    private static void RecordMatchSite(int branchId, MatchExpr match, IReadOnlyList<(MatchArm Arm, int Index)> liveArms) =>
        BranchTableCollector.Record(new EmittedBranchSite(branchId, BranchSiteKind.Match, match.Location,
            [.. liveArms.Select(a => new BranchOutcome(a.Index, a.Arm.Body.Location, a.Arm.Body.End))]));

    private static IReadOnlyList<(MatchArm Arm, int Index)> LiveArms(MatchExpr match) =>
        _typeAnalysis is { } analysis
            ? Analysis.MatchArmSubsumption.LiveArms(match, analysis)
            : Analysis.MatchArmSubsumption.LiveArms(match);

    [System.ThreadStatic]
    private static string? _sourceFile;

    public static void SetSourceFile(string? path) => _sourceFile = path;

    private static string LineDirective(SourceLocation location, string indent) =>
        _sourceFile is null || location.Line <= 0
            ? string.Empty
            : $"{indent}#line {location.Line} \"{EscapeLinePath(_sourceFile)}\"\n";

    public static string ResetLineMapping(string indent) =>
        _sourceFile is null ? string.Empty : $"{indent}#line default\n";

    [System.ThreadStatic]
    private static bool _recordStatementLines;

    internal static void SetStatementLineRecording(bool enabled) => _recordStatementLines = enabled;

    [System.ThreadStatic]
    private static string? _returnExitOpen;

    internal static void SetReturnExit(string? open) => _returnExitOpen = open;

    internal static string ReturnOperand(string value) =>
        _returnExitOpen is null ? value : $"{_returnExitOpen}{value})";

    private static string StatementLineStore(SourceLocation location, string indent) =>
        _recordStatementLines && location.Line > 0
            ? $"{ResetLineMapping(indent)}{indent}__line = {location.Line};\n"
            : string.Empty;

    private static string EscapeLinePath(string path) =>
        path.Replace("\\", "\\\\").Replace("\"", "\\\"");

    private static string RecordBranchCall(int branchId, int outcomeId, string indent) =>
        _emitBranchTracking
            ? $"{ResetLineMapping(indent)}{indent}{EmittedTypeNames.VerificationContext}.RecordBranch({branchId}, {outcomeId});\n"
            : string.Empty;

    internal static string EmitCheckCondition(AstNode condition) => EmitGuard(condition, BranchSiteKind.Check);

    private static string EmitCondition(AstNode condition) =>
        condition is BinaryExpr { Operator: "&&" or "||" }
            ? EmitGuard(condition, BranchSiteKind.Condition)
            : Emit(condition);

    private static string EmitGuard(AstNode guard, BranchSiteKind kind = BranchSiteKind.Guard)
    {
        if (!_emitBranchTracking)
            return Emit(guard);

        var guardBranchId = NextBranchId();
        var leaves = GuardLeaves(guard);
        BranchTableCollector.Record(new EmittedBranchSite(guardBranchId, kind, guard.Location,
        [
            .. leaves.SelectMany((leaf, i) => new[]
            {
                new BranchOutcome(2 * i, leaf.Location, leaf.End),
                new BranchOutcome((2 * i) + 1, leaf.Location, leaf.End),
            }),
        ]));

        var leafIndex = 0;
        return EmitGuardSpine(guard, guardBranchId, ref leafIndex);
    }

    internal static List<AstNode> GuardLeaves(AstNode guard)
    {
        var leaves = new List<AstNode>();
        CollectGuardLeaves(guard, leaves);
        return leaves;
    }

    private static void CollectGuardLeaves(AstNode node, List<AstNode> leaves)
    {
        if (node is BinaryExpr { Operator: "&&" or "||" } bin)
        {
            CollectGuardLeaves(bin.Left, leaves);
            CollectGuardLeaves(bin.Right, leaves);
            return;
        }
        leaves.Add(node);
    }

    private static string EmitGuardSpine(AstNode node, int branchId, ref int leafIndex)
    {
        if (node is BinaryExpr { Operator: "&&" or "||" } bin)
        {
            var left = EmitGuardSpine(bin.Left, branchId, ref leafIndex);
            var right = EmitGuardSpine(bin.Right, branchId, ref leafIndex);
            return $"({left} {CommonEmitter.MapOperator(bin.Operator)} {right})";
        }

        var falseOutcome = 2 * leafIndex;
        leafIndex++;
        return EmittedTypeNames.VerificationContext + ".RecordGuard("
            + $"{branchId}, {falseOutcome}, {falseOutcome + 1}, {Emit(node)})";
    }

    private static bool IsUntypedNone(AstNode node) => node switch
    {
        NoneExpr => true,
        IdentifierExpr { Name: "None" } => true,
        LiteralExpr { Kind: LiteralKind.None } => true,
        IfExpr ife => IsUntypedNone(ife.ThenBranch) && IsUntypedNone(ife.ElseBranch),
        _ => false,
    };

    private static string EmitRecordedOutcome(
        int branchId, int outcomeId, AstNode body, Func<AstNode, string>? emitBody = null)
    {
        var emitted = (emitBody ?? Emit)(body);
        if (!_emitBranchTracking) return emitted;
        return $"({EmittedTypeNames.VerificationContext}.RecordBranchTaken({branchId}, {outcomeId}) ? {emitted} : default!)";
    }

    [System.ThreadStatic]
    private static bool _emitBindingTracking;

    [System.ThreadStatic]
    private static int _bindingIdCounter;

    public static void SetBindingTrackingEnabled(bool enabled) => _emitBindingTracking = enabled;

    public static void ResetBindingCounter() => _bindingIdCounter = 0;

    private static int NextBindingId() => _bindingIdCounter++;

    [System.ThreadStatic]
    private static IReadOnlyDictionary<string, IReadOnlyList<FieldDecl>>? _constructFieldTypes;

    public static void SetConstructFieldTypes(
        IReadOnlyDictionary<string, IReadOnlyList<FieldDecl>>? fieldsByTypeName) =>
        _constructFieldTypes = fieldsByTypeName;

    [System.ThreadStatic]
    private static IReadOnlyDictionary<SourceLocation, string>? _literalOperandTypes;

    public static void SetScalarLiteralOperandTypes(
        IReadOnlyDictionary<SourceLocation, string>? typesByLocation) =>
        _literalOperandTypes = typesByLocation;

    [System.ThreadStatic]
    private static IReadOnlyDictionary<SourceLocation, string>? _literalSpellings;

    public static void SetScalarLiteralSpellings(
        IReadOnlyDictionary<SourceLocation, string>? typesByLocation) =>
        _literalSpellings = typesByLocation;

    [System.ThreadStatic]
    private static IReadOnlyDictionary<Analysis.TemporalMembers.Site, string>? _temporalMembers;

    public static void SetTemporalMemberShapes(
        IReadOnlyDictionary<Analysis.TemporalMembers.Site, string>? shapesBySite) =>
        _temporalMembers = shapesBySite;

    internal static void AddTemporalMemberShapes(
        Analysis.Binding.ExpressionRoot root, Analysis.ModuleAnalysis analysis)
    {
        _temporalMembers = Merged(_temporalMembers,
            Analysis.TemporalMembers.Collect(root, analysis).Select(pair => (pair.Key, pair.Value.Shape)));
        _temporalMembers = Merged(_temporalMembers,
            Analysis.TemporalRejectionSites.InRoot(root, analysis)
                .Where(site => site.Decision.NarrowedBy is not null)
                .Select(site => (Analysis.TemporalRejectionSites.LocationOf(site.Call), site.Decision.Shape)));
    }

    private static Dictionary<TKey, TValue> Merged<TKey, TValue>(
        IReadOnlyDictionary<TKey, TValue>? current, IEnumerable<(TKey Key, TValue Value)> added)
        where TKey : notnull
    {
        var merged = current?.ToDictionary(pair => pair.Key, pair => pair.Value) ?? [];
        foreach (var (key, value) in added)
            merged[key] = value;
        return merged;
    }

    [System.ThreadStatic]
    private static IReadOnlyDictionary<Analysis.TemporalMembers.Site, string>? _temporalRejects;

    public static void SetTemporalMemberRejections(
        IReadOnlyDictionary<Analysis.TemporalMembers.Site, string>? unionsBySite) =>
        _temporalRejects = unionsBySite;

    [System.ThreadStatic]
    private static IReadOnlyDictionary<Analysis.BytesMembers.Site, string>? _bytesMembers;

    public static void SetBytesMemberShapes(
        IReadOnlyDictionary<Analysis.BytesMembers.Site, string>? shapesBySite) =>
        _bytesMembers = shapesBySite;

    internal static void AddBytesMemberShapes(
        IReadOnlyDictionary<Analysis.BytesMembers.Site, Analysis.BytesMembers.Found> found) =>
        _bytesMembers = Merged(_bytesMembers, found
            .Where(pair => pair.Value.Shape is not null)
            .Select(pair => (pair.Key, pair.Value.Shape!)));

    [System.ThreadStatic]
    private static IReadOnlyDictionary<Analysis.IntrinsicOperations.Site, Analysis.IntrinsicOperations.Found>?
        _intrinsicOperations;

    internal static void SetIntrinsicOperations(
        IReadOnlyDictionary<Analysis.IntrinsicOperations.Site, Analysis.IntrinsicOperations.Found>? operations) =>
        _intrinsicOperations = operations;

    internal static void AddIntrinsicOperations(
        IReadOnlyDictionary<Analysis.IntrinsicOperations.Site, Analysis.IntrinsicOperations.Found> operations) =>
        _intrinsicOperations = Merged(_intrinsicOperations, operations.Select(pair => (pair.Key, pair.Value)));

    [System.ThreadStatic]
    private static IReadOnlyDictionary<Analysis.Binding.ExpressionTypes.ExpressionSite, Analysis.BoundType>?
        _numericListElementTargets;

    [System.ThreadStatic]
    private static IReadOnlyDictionary<Analysis.Binding.ExpressionTypes.ExpressionSite, Analysis.BoundType>?
        _expressionTypes;

    [System.ThreadStatic]
    private static Analysis.ModuleAnalysis? _typeAnalysis;

    internal static void SetNumericListElementTargets(
        IReadOnlyDictionary<Analysis.Binding.ExpressionTypes.ExpressionSite, Analysis.BoundType>? targets) =>
        _numericListElementTargets = targets;

    [System.ThreadStatic]
    private static IReadOnlyDictionary<Analysis.Binding.ExpressionTypes.ExpressionSite, Analysis.BoundType>? _patternExpressionTypes;

    internal static void SetExpressionTypes(
        Analysis.ModuleAnalysis? analysis,
        IReadOnlyDictionary<Analysis.Binding.ExpressionTypes.ExpressionSite, Analysis.BoundType>? types,
        IReadOnlyDictionary<Analysis.Binding.ExpressionTypes.ExpressionSite, Analysis.BoundType>? patternTypes = null)
    {
        _patternExpressionTypes = patternTypes;
        _typeAnalysis = analysis;
        _expressionTypes = types;
    }

    internal static void AddExpressionTypes(
        IReadOnlyDictionary<Analysis.Binding.ExpressionTypes.ExpressionSite, Analysis.BoundType> types) =>
        _expressionTypes = Merged(_expressionTypes, types.Select(pair => (pair.Key, pair.Value)));

    [System.ThreadStatic]
    private static IReadOnlyDictionary<string, string>? _boundTypeNamespaces;

    internal static void SetBoundTypeNamespaces(
        IReadOnlyDictionary<string, string>? namespaces) =>
        _boundTypeNamespaces = namespaces;

    private static Analysis.IntrinsicOperations.Found? IntrinsicOperationOf(AstNode node)
    {
        if (_intrinsicOperations is not { } operations)
            return null;
        return operations.TryGetValue(
            new Analysis.IntrinsicOperations.Site(node.Location, node.End), out var exact)
            ? exact
            : null;
    }

    private static string? BytesShapeOf(AstNode node) =>
        _bytesMembers is { } shapes
        && shapes.TryGetValue(
            new Analysis.BytesMembers.Site(node.Location, node.End), out var shape)
            ? shape
            : null;

    private static AstNode? BytesReceiverOf(AstNode target) => target switch
    {
        MemberAccessExpr member => member.Object,
        QualifiedIdentifierExpr { Parts.Count: 2 } qualified =>
            new IdentifierExpr(qualified.Parts[0], qualified.Location),
        _ => null,
    };

    private static string? TemporalRejectsOf(AstNode node) =>
        _temporalRejects is { } unions
        && unions.TryGetValue(
            new Analysis.TemporalMembers.Site(node.Location, node.End, 0), out var union)
            ? union
            : null;

    [System.ThreadStatic]
    private static string? _rejectsSourceName;

    internal static void SetRejectsSourceName(string? name) => _rejectsSourceName = name;

    private static string? TemporalShapeOf(AstNode node, int segment) =>
        _temporalMembers is { } shapes
        && shapes.TryGetValue(
            new Analysis.TemporalMembers.Site(node.Location, node.End, segment), out var shape)
            ? shape
            : null;

    private static string FormatTemporal(string shape, string receiver, string? argument = null) =>
        string.Format(
            System.Globalization.CultureInfo.InvariantCulture, shape, receiver, argument ?? "");

    [System.ThreadStatic]
    private static IReadOnlyCollection<string>? _namesOwnedInCSharp;

    public static void SetBuiltInNamesOwnedInCSharp(IReadOnlyCollection<string>? names) =>
        _namesOwnedInCSharp = names;

    private static string MapVariantOwner(string ownerName) =>
        _variantOwnerCSharpNames is not null
        && _variantOwnerCSharpNames.TryGetValue(ownerName, out var resolved)
            ? resolved
            : CommonEmitter.MapVariantOwner(ownerName, _namesOwnedInCSharp);

    [System.ThreadStatic]
    private static Dictionary<string, string>? _variantOwnerCSharpNames;

    internal static void SetVariantOwnerCSharpNames(Dictionary<string, string>? names) =>
        _variantOwnerCSharpNames = names;

    internal static Dictionary<string, string> BuildVariantOwnerCSharpNames(
        Analysis.VariantDomainIndex index) =>
        index.Domains
            .Concat(index.AliasRejections)
            .Select(domain => domain.Name)
            .Distinct(StringComparer.Ordinal)
            .ToDictionary(
                name => name,
                name => (index.DomainOf(name) ?? index.AliasRejectionsOf(name))?.DeclaringModule is { } declaringModule
                    ? CommonEmitter.ResolveEmissionTypeName(declaringModule, name)
                    : CommonEmitter.ResolveTypeName(name),
                StringComparer.Ordinal);

    [System.ThreadStatic]
    private static IReadOnlyDictionary<Analysis.Binding.ExpressionTypes.ExpressionSite, Analysis.BoundAliasCall>?
        _aliasCalls;

    internal static void SetAliasCalls(
        IReadOnlyDictionary<Analysis.Binding.ExpressionTypes.ExpressionSite, Analysis.BoundAliasCall>? calls) =>
        _aliasCalls = calls;

    [System.ThreadStatic]
    private static IReadOnlyDictionary<string, string>? _declaredTypeNames;

    internal static void SetDeclaredTypeNames(IReadOnlyDictionary<string, string>? names) =>
        _declaredTypeNames = names;

    [System.ThreadStatic]
    private static IReadOnlyCollection<Analysis.Binding.ValueHeadedQualifiedNames.Site>?
        _valueHeadedQualifiedNames;

    internal static void SetValueHeadedQualifiedNames(
        IReadOnlyCollection<Analysis.Binding.ValueHeadedQualifiedNames.Site>? sites) =>
        _valueHeadedQualifiedNames = sites;

    internal static void AddValueHeadedQualifiedName(Analysis.Binding.ValueHeadedQualifiedNames.Site site) =>
        _valueHeadedQualifiedNames = new HashSet<Analysis.Binding.ValueHeadedQualifiedNames.Site>(
            _valueHeadedQualifiedNames ?? []) { site };

    [System.ThreadStatic]
    private static IReadOnlyCollection<Analysis.Binding.ValueHeadedQualifiedNames.Site>?
        _builtInHeadedQualifiedNames;

    internal static void SetBuiltInHeadedQualifiedNames(
        IReadOnlyCollection<Analysis.Binding.ValueHeadedQualifiedNames.Site>? sites) =>
        _builtInHeadedQualifiedNames = sites;

    private static bool HeadIsTheBuiltIn(QualifiedIdentifierExpr path) =>
        _builtInHeadedQualifiedNames is not { } sites
        || sites.Contains(new(path.Location, path.End, path.Parts[0]));

    private static (string TypeName, LiteralExpr Literal)? LiteralSpellingOf(CallExpr call) =>
        _literalSpellings is { } spellings
        && spellings.TryGetValue(call.Location, out var typeName)
        && call.Arguments.Count == 1
        && call.Arguments[0] is LiteralExpr { Kind: LiteralKind.String } literal
            ? (typeName, literal)
            : null;

    private static List<TypeRef> AliasChain(TypeRef target) =>
        _typeAnalysis?.BindType(target) is { } bound
        && _typeAnalysis.ResolveBaseType(bound) is { } resolved
            ? resolved.AliasPath.Select(hop => hop.Type).ToList()
            : [target];

    [System.ThreadStatic]
    private static IReadOnlyCollection<string>? _liftableAliases;

    public static void SetLiftableAliases(IReadOnlyCollection<string>? names) =>
        _liftableAliases = names;

    public static string EmitAliasLift(string expr, TypeRef? declaredType) =>
        declaredType is { TypeArgs.Count: 0 } named
        && _liftableAliases is { } liftable
        && liftable.Contains(named.Name)
        && AliasChain(declaredType) is { Count: <= 2 }
            ? $"({CommonEmitter.ResolveType(declaredType)})({expr})"
            : expr;

    public static string EmitAliasHopsDown(string expr, TypeRef? declaredType)
    {
        if (declaredType is null) return expr;
        var chain = AliasChain(declaredType);
        for (var i = 1; i < chain.Count; i++)
            expr = $"({CommonEmitter.ResolveType(chain[i])})({expr})";
        return expr;
    }

    public static void ClearRegistries()
    {
        _constructFieldTypes = null;
        _literalOperandTypes = null;
        _literalSpellings = null;
        _temporalMembers = null;
        _temporalRejects = null;
        _variantFactories = null;
        _variantCalls = null;
        _ambiguousBareVariantNames = null;
        _importedTypesByQualifier = null;
        _hiddenTypesByQualifier = null;
        _calleeCapabilities = null;
        _enclosingCapabilities = null;
        _calleeParams = null;
        _visibleRejects = null;
        _emittingDomains = null;
        _emittingScope = null;
        _emittingModuleName = null;
        _callerChannels = null;
        _callerIsUnion = false;
        _landingEmitted = false;
        _lambdaDepth = 0;
        _visibleEmits = null;
        _hoisted = null;
        _ownEmits = null;
        _intentsBagInScope = false;
        _calleeParamsFromBuild = null;
        _aliasCalls = null;
        _declaredTypeNames = null;
        _variantOwnerCSharpNames = null;
        _valueHeadedQualifiedNames = null;
        _builtInHeadedQualifiedNames = null;
        _bytesMembers = null;
        _intrinsicOperations = null;
        _numericListElementTargets = null;
        _expressionTypes = null;
        _patternExpressionTypes = null;
        _typeAnalysis = null;
        _boundTypeNamespaces = null;
        _namesOwnedInCSharp = null;
        _liftableAliases = null;
        _sourceBindingNames = null;
    }

    internal static bool RegistriesCleared =>
        _patternExpressionTypes is null
        && _constructFieldTypes is null
        && _literalOperandTypes is null
        && _literalSpellings is null
        && _temporalMembers is null
        && _temporalRejects is null
        && _variantFactories is null
        && _variantCalls is null
        && _ambiguousBareVariantNames is null
        && _importedTypesByQualifier is null
        && _hiddenTypesByQualifier is null
        && _calleeCapabilities is null
        && _enclosingCapabilities is null
        && _calleeParams is null
        && _visibleRejects is null
        && _emittingDomains is null
        && _emittingModuleName is null
        && _callerChannels is null
        && !_callerIsUnion
        && _visibleEmits is null
        && _hoisted is null
        && _ownEmits is null
        && !_intentsBagInScope
        && _calleeParamsFromBuild is null
        && _aliasCalls is null
        && _declaredTypeNames is null
        && _variantOwnerCSharpNames is null
        && _valueHeadedQualifiedNames is null
        && _builtInHeadedQualifiedNames is null
        && _bytesMembers is null
        && _intrinsicOperations is null
        && _numericListElementTargets is null
        && _expressionTypes is null
        && _typeAnalysis is null
        && _boundTypeNamespaces is null
        && _namesOwnedInCSharp is null
        && _liftableAliases is null
        && _sourceBindingNames is null;

    internal static TypeRef? LookupFieldType(string typeName, string fieldName) =>
        _constructFieldTypes is not null
        && _constructFieldTypes.TryGetValue(typeName, out var fields)
            ? fields.FirstOrDefault(f => f.Name == fieldName)?.Type
            : null;

    internal static string ResolveBaseType(TypeRef type)
    {
        if (_typeAnalysis?.BindType(type) is { } bound
            && _typeAnalysis.ResolveBaseType(bound) is { } resolved)
        {
            return CommonEmitter.SpellBoundType(resolved.Base, BoundTypeNamespace);
        }
        return CommonEmitter.ResolveType(type);
    }

    internal static string EmittedTypeOf(AstNode node)
    {
        var bound = _typeAnalysis?.Typed.TypeOf(node) ?? SourceTypeOf(node);
        // A branch returns its owner's member before a composite channel wraps it.
        if (bound?.Identity is Analysis.BoundTypeIdentity.BuiltIn { Name: "ValidationError" }
            && Analysis.Binding.ResultFlow.Branches(node) && _callerChannels is { IsEmpty: false } channels)
            return channels.Groups is [{ IsAliasRejection: true } owner] ? GroupTypeName(owner) : "object";
        return bound is not null ? CommonEmitter.ResolveType(bound) : UntypedFragment;
    }

    internal const string UntypedFragment = "var";

    internal static IReadOnlyList<string> UnionTypeArgumentsOf(AstNode node) =>
        _typeAnalysis?.Typed.TypeOf(node) is { TypeArguments.Count: > 0 } bound
            && !bound.TypeArguments.Any(a => a.Identity is Analysis.BoundTypeIdentity.TypeParameter)
            && _typeAnalysis.DeclarationOf(bound)?.Declaration is UnionDecl
            ? bound.TypeArguments.Select(CommonEmitter.ResolveType).ToList()
            : [];

    internal static TypeRef? AtRowInstance(AstNode call, TypeRef? slot)
    {
        if (slot is null || _typeAnalysis is not { } analysis
            || analysis.Typed.TypeOf(call) is not { TypeArguments.Count: > 0 } instance
            || instance.TypeArguments.Any(a => a.Identity is Analysis.BoundTypeIdentity.TypeParameter)
            || analysis.BindType(slot) is not { } declared)
            return slot;
        return analysis.Instantiated(declared, instance).Type;
    }

    internal static bool FillsSlot(AstNode value, TypeRef target) =>
        _typeAnalysis is not { } analysis
        || analysis.Typed.TypeOf(value) is not { } type
        || analysis.BindType(target) is not { } slot
        || analysis.ValueFitsSlot(type, slot)
        || InstancesOfOneDeclaration(type, slot, analysis) && Analysis.Binding.ConversionLattice.StoredLands(type, slot, analysis)
        || (analysis.ResolveBaseType(type)?.Base.Identity is Analysis.BoundTypeIdentity.BuiltIn { Name: var kind }
            && analysis.ResolveBaseType(slot)?.Base.Identity is Analysis.BoundTypeIdentity.BuiltIn { Name: var slotKind }
            && (string.Equals(kind, slotKind, StringComparison.Ordinal)
                || Analysis.Binding.ConversionLattice.IsNumeric(kind) && Analysis.Binding.ConversionLattice.IsNumeric(slotKind)));

    internal static (string Raw, string RawType, string AliasType)? EmitAliasExpectation(
        AstNode value, TypeRef targetType)
    {
        if (_typeAnalysis?.BindType(targetType) is not { } bound
            || _typeAnalysis.ResolveBaseType(bound) is not { AliasHops: > 0 } resolved)
        {
            return null;
        }
        string? widened = null;
        if (SourceTypeOf(value) is { } source
            && Analysis.Binding.ConversionLattice.HasNumericComparisonValue(source, _typeAnalysis)
            && Analysis.Binding.ConversionLattice.ComparisonJoin(source, resolved.Base, _typeAnalysis) is { } common)
        {
            if (!Analysis.Binding.ConversionLattice.StoredLands(common, resolved.Base, _typeAnalysis))
                return null;
            if (!IsListBuilder(value)
                && Analysis.Binding.ExpressionTypes.IsStoredContainer(source, _typeAnalysis)
                && !Analysis.Binding.ConversionLattice.StoredLands(source, resolved.Base, _typeAnalysis))
                widened = EmitComparisonValue(value, source, resolved.Base);
        }
        var node = value is ExprStatement { Expression: var statement } ? statement : value;
        var spelled = SpelledConversions;
        var before = spelled?.Count ?? 0;
        var raw = widened ?? EmitCoerced(value, resolved.Base, typeUntypedNone: true);
        if (spelled is not null && SourceTypeOf(value) is { } landed)
        {
            for (var i = spelled.Count - 1; i >= before; i--)
                if (ReferenceEquals(spelled[i].Node, node)) spelled.RemoveAt(i);
            var recorded = _typeAnalysis.Typed.ConversionChecked(node, landed, bound);
            spelled.Add(new SpelledConversion(node, landed, bound,
                recorded ?? Analysis.Binding.ConversionLattice.Between(landed, bound, _typeAnalysis),
                recorded is not null, _typeAnalysis));
        }
        return (
            raw,
            CommonEmitter.ResolveType(resolved.Base),
            CommonEmitter.SpellBoundType(bound, BoundTypeNamespace));
    }

    internal sealed record StagedConstructExpectation(
        IReadOnlyList<(string Type, string Expression)> Inputs,
        string Lift);

    internal static StagedConstructExpectation? StageConstructExpectation(
        ConstructExpr construct, TypeRef targetType, string inputPrefix)
    {
        var inputs = new List<(string Type, string Expression)>();
        var hasAliasLanding = false;
        string? selected = null;

        string Stage(string expression, string type)
        {
            var name = inputPrefix + inputs.Count;
            inputs.Add((type, selected is null ? expression : $"({selected} ? {expression} : default)"));
            return name;
        }

        string Branch(string condition, AstNode branch, TypeRef? target)
        {
            var outer = selected;
            selected = outer is null ? condition : $"({outer} && {condition})";
            var lifted = Value(branch is ExprStatement statement ? statement.Expression : branch, target);
            selected = outer;
            return lifted;
        }

        string Value(AstNode value, TypeRef? target)
        {
            if (HoistedTextOf(value) is { } hoistedValue)
                return hoistedValue;
            if (value is ConstructExpr nested)
                return EmitConstruct(nested, Value);
            var buildsAList = target is not null && IsListBuilder(value);
            if (buildsAList && value is IfExpr conditional)
            {
                var condition = Stage(Emit(conditional.Condition), "bool");
                var thenValue = Branch(condition, conditional.ThenBranch, target);
                var elseValue = Branch($"!{condition}", conditional.ElseBranch, target);
                return $"({condition} ? {thenValue} : {elseValue})";
            }
            if (buildsAList && value is MatchExpr match
                && match.Arms.All(arm => !BindsAName(arm.Pattern)
                    && Analysis.RejectionSites.ValueBinding(match.Handling, arm.Pattern) is null))
            {
                var arm = Stage(EmitArmSelector(match), "int");
                var arms = LiveArms(match)
                    .Select(live => (live.Index, Value: Branch($"{arm} == {live.Index}", live.Arm.Body, target)))
                    .ToList();
                var chosen = $"throw new {EmittedFrameworkTypeNames.InvalidOperationException}(\"Non-exhaustive match\")";
                for (var i = arms.Count - 1; i >= 0; i--)
                    chosen = $"({arm} == {arms[i].Index} ? {arms[i].Value} : {chosen})";
                return chosen;
            }
            if (target is not null
                && _typeAnalysis is { } analysis
                && analysis.BindType(target) is { } bound
                && analysis.ResolveBaseType(bound) is { } resolved)
            {
                if (IsListBuilder(value)
                    && resolved.Base is
                    {
                        Identity: Analysis.BoundTypeIdentity.BuiltIn { Name: "List" },
                        TypeArguments: [var listElement],
                    }
                    && EmitListAtSlot(
                        value, bound,
                        node => Value(node, listElement.Type),
                        node => Stage(Emit(node), EmittedTypeOf(node))) is { } liftedList)
                {
                    hasAliasLanding |= resolved.AliasHops > 0;
                    return liftedList;
                }

                if (value is SomeExpr some
                    && resolved.Base is
                    {
                        Identity: Analysis.BoundTypeIdentity.BuiltIn { Name: "Option" },
                        TypeArguments.Count: 1,
                    } optionType)
                {
                    var element = optionType.TypeArguments[0];
                    var elementType = element.Type;
                    var elementCs = CommonEmitter.SpellBoundType(
                        element, BoundTypeNamespace);
                    var lifted = $"{EmittedTypeNames.Option}.Some<{elementCs}>("
                        + $"{Value(some.Value, elementType)})";
                    if (resolved.AliasHops > 0)
                    {
                        hasAliasLanding = true;
                        lifted = RewrapAlias(lifted, resolved);
                    }
                    return lifted;
                }

                if (value is CallExpr call
                    && IsVariantConstruction(call.Target))
                {
                    var emittedTarget = EmitCallTarget(call.Target);
                    if (ResolveVariantFactory(emittedTarget, call) is { } factory
                        && factory.Fields.Count == call.Arguments.Count)
                        return $"{emittedTarget}({VariantArguments(call, factory, Value)})";
                }

                if (resolved.AliasHops == 0)
                    return Stage(EmitCoerced(value, target, typeUntypedNone: true), CommonEmitter.ResolveType(target));

                if (Analysis.Binding.ExpressionTypes.AsNumericLiteral(value) is not null
                    && resolved.Base.Identity is Analysis.BoundTypeIdentity.BuiltIn { Name: var number }
                    && Analysis.Binding.ConversionLattice.IsNumeric(number))
                {
                    var captured = Stage(EmitCoercedCore(value, resolved.Base.Type, typeUntypedNone: true),
                        CommonEmitter.ResolveType(resolved.Base));
                    hasAliasLanding = true;
                    return RewrapAlias(captured, resolved);
                }
                if (SourceTypeOf(value) is { } source)
                {
                    if (Analysis.ModuleAnalysis.SameType(source, bound))
                        return Stage(Emit(value), CommonEmitter.ResolveType(source));
                    if (LandingAt(value, source, bound, analysis) is { } conversion
                        && conversion.TargetLandings.Count > 0)
                    {
                        var (read, readAt) = ReadForLanding(value, conversion);
                        var staged = Stage(read, CommonEmitter.ResolveType(readAt));
                        hasAliasLanding = true;
                        foreach (var landing in conversion.TargetLandings)
                        {
                            staged = $"({CommonEmitter.SpellBoundType(
                                landing, BoundTypeNamespace)})({staged})";
                        }
                        return staged;
                    }
                }

                var raw = Stage(EmitCoercedCore(
                    value, resolved.Base.Type, typeUntypedNone: true), CommonEmitter.ResolveType(resolved.Base));
                hasAliasLanding = true;
                return RewrapAlias(raw, resolved);
            }
            return Stage(EmitCoerced(value, target, typeUntypedNone: true),
                target is null ? EmittedTypeOf(value) : CommonEmitter.ResolveType(target));
        }

        var lifted = EmitConstruct(construct, Value);
        if (_typeAnalysis?.BindType(targetType) is { } outer
            && _typeAnalysis.ResolveBaseType(outer) is { AliasHops: > 0 } outerResolution
            && SourceTypeOf(construct) is { } source
            && !Analysis.ModuleAnalysis.SameType(source, outer)
            && LandingAt(construct, source, outer, _typeAnalysis) is { TargetLandings.Count: > 0 } conversion)
        {
            hasAliasLanding = true;
            foreach (var landing in conversion.TargetLandings)
            {
                lifted = $"({CommonEmitter.SpellBoundType(
                    landing, BoundTypeNamespace)})({lifted})";
            }
        }
        return hasAliasLanding ? new StagedConstructExpectation(inputs, lifted) : null;
    }

    private static bool BindsAName(AstNode pattern) =>
        pattern is CallExpr or ConstructExpr or SomeExpr or BindingPattern;

    private static string EmitArmSelector(MatchExpr match)
    {
        var liveArms = LiveArms(match);
        var subject = EmitMatchSubject(match);
        if (CanEmitDirectBooleanSwitch(match, liveArms))
        {
            var arms = liveArms.Select(live =>
                $"{EmitArmPattern(match, live.Arm.Pattern)} => {live.Index}");
            return $"({subject} switch {{ {string.Join(", ", arms)} }})";
        }

        var subjectName = NextMatchTemp("subject");
        var sb = new StringBuilder();
        sb.Append("((global::System.Func<int>)(() => { ").Append(MatchSubjectType(match)).Append(' ').Append(subjectName)
            .Append(" = ").Append(subject).Append("; ");
        foreach (var (arm, index) in liveArms)
        {
            var (pattern, when) = EmitArm(() => EmitArmPattern(match, arm.Pattern), arm.Guard);
            sb.Append("{ if (").Append(IndependentArmTest(match, arm.Pattern, subjectName, pattern, when))
                .Append(") return ").Append(index).Append("; } ");
        }
        sb.Append("return -1; }))()");
        return sb.ToString();
    }

    private static bool CanEmitDirectBooleanSwitch(
        MatchExpr match, IReadOnlyList<(MatchArm Arm, int Index)> liveArms)
    {
        if (!match.SubjectIsBoolean || match.Handling is not null
            || match.Arms.Count != 2 || liveArms.Count != 2
            || liveArms.Any(item => item.Arm.Guard is not null))
            return false;
        var values = new HashSet<string>(liveArms
            .Select(item => item.Arm.Pattern)
            .OfType<LiteralExpr>()
            .Where(literal => literal.Kind == LiteralKind.Boolean)
            .Select(literal => literal.RawValue), StringComparer.Ordinal);
        return values.SetEquals(["true", "false"]);
    }

    private static string IndependentArmTest(
        MatchExpr match, AstNode sourcePattern, string subject, string pattern, string when)
    {
        var test = IndependentTest(match.Handling is not null, sourcePattern, subject, pattern);
        return when.Length == 0 ? test : $"{test} && ({when[6..]})";
    }

    public readonly record struct VariantFactory(string OwnerName, string VariantName, IReadOnlyList<FieldDecl> Fields);

    [System.ThreadStatic]
    private static IReadOnlyDictionary<string, VariantFactory>? _variantFactories;

    [System.ThreadStatic]
    private static IReadOnlyDictionary<string, IReadOnlyList<string>>? _calleeCapabilities;

    [System.ThreadStatic]
    private static IReadOnlyCollection<string>? _enclosingCapabilities;

    public static void SetCapabilityContext(
        IReadOnlyDictionary<string, IReadOnlyList<string>>? calleeCapabilities,
        IReadOnlyCollection<string>? enclosingCapabilities)
    {
        _calleeCapabilities = calleeCapabilities;
        _enclosingCapabilities = enclosingCapabilities;
    }

    [System.ThreadStatic]
    private static IReadOnlyDictionary<string, IReadOnlyList<Ast.ParamDecl>>? _calleeParams;

    private readonly record struct ErrorChannel(
        string TypeName, string? DeclaringModule, Analysis.ChannelSet? Channels = null);

    [System.ThreadStatic]
    private static Dictionary<string, ErrorChannel>? _visibleRejects;

    [System.ThreadStatic]
    private static Analysis.VariantDomainIndex? _emittingDomains;

    [ThreadStatic]
    private static Analysis.RejectionScope? _emittingScope;

    [System.ThreadStatic]
    private static IReadOnlyDictionary<string, IReadOnlyList<Ast.ParamDecl>>? _calleeParamsFromBuild;

    public static void SetCalleeParams(
        IReadOnlyDictionary<string, IReadOnlyList<Ast.ParamDecl>>? calleeParams)
    {
        _calleeParams = calleeParams;
        if (ReferenceEquals(calleeParams, _calleeParamsFromBuild))
            return;
        _visibleRejects = null;
        _emittingDomains = null;
        _emittingScope = null;
        _visibleEmits = null;
    }

    public static IReadOnlyDictionary<string, IReadOnlyList<Ast.ParamDecl>> BuildCalleeParams(
        IEnumerable<Ast.FunctionDecl> scope)
    {
        var map = new Dictionary<string, IReadOnlyList<Ast.ParamDecl>>(StringComparer.Ordinal);
        foreach (var fn in scope)
        {
            if (!map.ContainsKey(fn.Name))
                map[fn.Name] = fn.Params;
        }
        _visibleRejects = null;
        _emittingDomains = null;
        _emittingScope = null;
        _visibleEmits = null;
        _calleeParamsFromBuild = map;
        return map;
    }

    public static IReadOnlyDictionary<string, IReadOnlyList<Ast.ParamDecl>> BuildCalleeParams(
        IEnumerable<(Ast.AstNode Decl, Ast.ModuleDecl Owner)> scope,
        Ast.ModuleDecl emittingModule,
        IReadOnlyList<Ast.ModuleDecl>? allModules,
        IReadOnlyDictionary<string, Ast.ModuleDecl>? moduleLookup)
    {
        var map = new Dictionary<string, IReadOnlyList<Ast.ParamDecl>>(StringComparer.Ordinal);
        var rejects = new Dictionary<string, ErrorChannel>(StringComparer.Ordinal);
        var emits = new HashSet<string>(StringComparer.Ordinal);
        var domainsByModule = new Dictionary<string, Analysis.VariantDomainIndex>(StringComparer.Ordinal);
        var emitsByModule = new Dictionary<string, IReadOnlyDictionary<string, string>>(StringComparer.Ordinal);

        IReadOnlyDictionary<string, string> EmitsOf(Ast.ModuleDecl module)
        {
            if (!emitsByModule.TryGetValue(module.Name, out var inferred))
            {
                inferred = Analysis.IntentInferrer.InferEmits(module, allModules, moduleLookup);
                emitsByModule[module.Name] = inferred;
            }
            return inferred;
        }

        Analysis.VariantDomainIndex DomainsOf(Ast.ModuleDecl module)
        {
            if (!domainsByModule.TryGetValue(module.Name, out var index))
            {
                index = Analysis.VariantDomains.BuildIndex(module, allModules, moduleLookup);
                domainsByModule[module.Name] = index;
            }
            return index;
        }

        foreach (var (decl, owner) in scope)
        {
            if (decl is not Ast.FunctionDecl fn || map.ContainsKey(fn.Name))
                continue;
            map[fn.Name] = fn.Params;
            if (Analysis.ExternContracts.GetEffectiveRejects(fn) is { } declared)
            {
                var typeName = declared.Name;
                rejects[fn.Name] = new ErrorChannel(
                    typeName, DomainsOf(owner).DomainOf(typeName)?.DeclaringModule,
                    Analysis.RejectionChannels.Of(fn, DomainsOf(owner)));
            }
            if (EmitsOf(owner).ContainsKey(fn.Name))
                emits.Add(fn.Name);
        }

        _visibleRejects = rejects;
        _emittingDomains = DomainsOf(emittingModule);
        _emittingScope = new Analysis.RejectionScope(
            _emittingDomains,
            Analysis.ImportBindings.For(
                emittingModule,
                moduleLookup ?? (allModules is not null ? Analysis.UfcsRewriter.BuildModuleLookup(allModules) : null)));
        _emittingModuleName = emittingModule.Name;
        _visibleEmits = emits;
        _calleeParamsFromBuild = map;
        return map;
    }

    private static IReadOnlyList<string> CapabilityArgumentsFor(
        Ast.AstNode target, string calleeName)
    {
        if (_calleeCapabilities is null
            || !_calleeCapabilities.TryGetValue(calleeName, out var required)
            || required.Count == 0)
            return System.Array.Empty<string>();

        if (IsVariantConstruction(target))
            return System.Array.Empty<string>();

        var available = _enclosingCapabilities;
        if (available is null)
            return System.Array.Empty<string>();
        foreach (var cap in required)
            if (!available.Contains(cap))
                return System.Array.Empty<string>();

        return required;
    }

    public static void SetVariantFactories(IReadOnlyDictionary<string, VariantFactory>? variants) =>
        _variantFactories = variants;

    [System.ThreadStatic]
    private static Analysis.VariantConstructionAnalyzer.VariantCallResolver? _variantCalls;

    internal static TypeRef FieldTypeAt(AstNode typed, string field, TypeRef declared)
    {
        if (_typeAnalysis is not { } analysis
            || analysis.Typed.TypeOf(typed) is not { } typedType
            || analysis.ResolveBaseType(typedType)?.Base is not { TypeArguments.Count: > 0 } instance)
            return declared;
        if (analysis.GenericUnionOf(instance) is not null)
            return analysis.BindType(declared) is { } bound ? analysis.Instantiated(bound, instance).Type : declared;
        return analysis.DeclarationOf(instance)?.Declaration is ShapeDecl or EntityDecl
               && analysis.MemberTypeOf(instance, field) is { } member
            ? member.Type
            : declared;
    }

    private static bool IsVariantConstruction(AstNode target) =>
        (_typeAnalysis is { } analysis ? Analysis.VariantConstructionAnalyzer.NamesAVariant(target, analysis) : null)
            ?? _variantCalls?.IsVariantConstruction(target) is true;

    internal static Analysis.VariantDomainIndex SetVariantScope(
        Analysis.VariantDomainIndex index,
        Analysis.VariantDomainIndex projectIndex,
        IReadOnlyList<Ast.ModuleDecl> callScope)
    {
        var factories = new Dictionary<string, VariantFactory>(StringComparer.Ordinal);
        foreach (var entry in BuildVariantFactories(index))
            factories[entry.Key] = entry.Value;
        foreach (var domain in projectIndex.Domains)
        {
            if (domain.DeclaringModule is not { } declaringModule)
                continue;
            var owner = CommonEmitter.ResolveDeclaredTypeName(declaringModule, domain.Name);
            foreach (var variant in domain.EffectiveVariants)
            {
                var key = $"{owner}.{variant.Name}";
                if (!factories.ContainsKey(key))
                    factories[key] = new VariantFactory(
                        domain.Name, variant.Name, variant.Fields);
            }
        }
        SetVariantFactories(factories);
        _variantCalls = Analysis.VariantConstructionAnalyzer.BuildCallResolver(index.Module, callScope);
        return index;
    }

    [System.ThreadStatic]
    private static HashSet<string>? _ambiguousBareVariantNames;

    private static HashSet<string> AmbiguousBareVariantNames =>
        _ambiguousBareVariantNames ??= new HashSet<string>(StringComparer.Ordinal);

    internal static IReadOnlyDictionary<string, VariantFactory> BuildVariantFactories(
        Analysis.VariantDomainIndex index)
    {
        var map = new Dictionary<string, VariantFactory>(StringComparer.Ordinal);
        var ambiguous = new HashSet<string>(StringComparer.Ordinal);
        void Add(string owner, Ast.UnionVariant v)
        {
            var factory = new VariantFactory(owner, v.Name, v.Fields);
            map[$"{owner}.{v.Name}"] = factory;
            if (!map.TryGetValue(v.Name, out var existing))
                map[v.Name] = factory;
            else if (!string.Equals(existing.OwnerName, owner, StringComparison.Ordinal))
                ambiguous.Add(v.Name);
        }
        foreach (var domain in index.Visible)
            foreach (var v in domain.EffectiveVariants)
                Add(domain.Name, v);
        _ambiguousBareVariantNames = ambiguous;
        return map;
    }

    private static string VariantArguments(CallExpr call, VariantFactory factory) =>
        VariantArguments(call, factory, (argument, target) => EmitCoerced(argument, target));

    private static string VariantArguments(
        CallExpr call, VariantFactory factory, Func<AstNode, TypeRef?, string> emitValue) =>
        string.Join(", ", call.Arguments.Select((argument, index) =>
            index < factory.Fields.Count
                ? emitValue(argument, FieldTypeAt(call, factory.Fields[index].Name, factory.Fields[index].Type))
                : Emit(argument)));

    internal static string EmitVariantArguments(CallExpr call, string target) =>
        ResolveVariantFactory(target, call) is { } factory
            ? VariantArguments(call, factory)
            : string.Join(", ", call.Arguments.Select(Emit));

    private static VariantFactory? ResolveVariantFactory(string typeName, AstNode? node = null)
    {
        if (_variantFactories is null) return null;
        if (node is not null)
            foreach (var bound in BoundVariantKeys(node))
                if (_variantFactories.TryGetValue(bound, out var byBound))
                    return byBound;
        return ResolveSpelledVariantFactory(typeName) ?? ResolveBareVariantFactory(typeName);
    }

    private static VariantFactory? ResolveSpelledVariantFactory(string typeName)
    {
        if (_variantFactories is null) return null;
        var name = WithoutTypeArguments(typeName);
        if (name.IndexOf('.') < 0 && AmbiguousBareVariantNames.Contains(name)) return null;
        if (_variantFactories.TryGetValue(name, out var byFull)) return byFull;
        var emittedHolder = name.IndexOf(".Variants.", StringComparison.Ordinal);
        if (emittedHolder >= 0)
        {
            var emittedKey = name.Remove(emittedHolder, ".Variants".Length);
            if (_variantFactories.TryGetValue(emittedKey, out var byEmittedIdentity))
                return byEmittedIdentity;
        }
        return null;
    }

    private static (VariantFactory Factory, string Owner)? TypedVariantFactory(ConstructExpr ctor)
    {
        if (_typeAnalysis is not { } analysis
            || Analysis.VariantConstructionAnalyzer.PayloadCases.For(analysis).Of(ctor) is not { } found
            || found.Union.DeclaringModule is not { } module)
            return null;
        var owner = analysis.Typed.TypeOf(ctor.Type) is { } typed
                    && analysis.ResolveBaseType(typed)?.Base is { TypeArguments.Count: > 0 } instance
            ? CommonEmitter.SpellBoundType(instance, BoundTypeNamespace)
            : CommonEmitter.ResolveEmissionTypeName(module, found.Union.Name);
        return (new VariantFactory(found.Union.Name, found.Variant.Name, found.Variant.Fields), owner);
    }

    private static VariantFactory? ResolveBareVariantFactory(string typeName)
    {
        if (_variantFactories is null) return null;
        var name = WithoutTypeArguments(typeName);
        var lastDot = name.LastIndexOf('.');
        if (lastDot < 0) return null;
        var ownerDot = name.LastIndexOf('.', lastDot - 1);
        if (ownerDot >= 0 && _variantFactories.TryGetValue(name[(ownerDot + 1)..], out var byOwner))
            return byOwner;
        var bare = name[(lastDot + 1)..];
        return !AmbiguousBareVariantNames.Contains(bare) && _variantFactories.TryGetValue(bare, out var byBare)
            ? byBare
            : null;
    }

    private static IEnumerable<string> BoundVariantKeys(AstNode node)
    {
        if (_typeAnalysis is not { } analysis)
            yield break;
        var (owner, variant) = node switch
        {
            CallExpr call when analysis.Typed.SymbolOf(call.Target) is Analysis.Binding.Symbol.Variant bound
                => (bound.Owner, bound.Name),
            ConstructExpr construct when analysis.Typed.TypeOf(construct) is { } built
                => (built, construct.Type.Name[(construct.Type.Name.LastIndexOf('.') + 1)..]),
            _ => (null, null),
        };
        if (owner is null
            || analysis.ResolveBaseType(owner)?.Base.Identity is not Analysis.BoundTypeIdentity.Declared declared)
            yield break;
        yield return $"{CommonEmitter.ResolveDeclaredTypeName(declared.ModuleName, declared.Name)}.{variant}";
        yield return $"{declared.Name}.{variant}";
    }

    private static string WithoutTypeArguments(string name)
    {
        if (name.IndexOf('<') < 0)
            return name;
        var kept = new StringBuilder(name.Length);
        var depth = 0;
        foreach (var c in name)
        {
            if (c == '<') depth++;
            else if (c == '>') depth--;
            else if (depth == 0) kept.Append(c);
        }
        return kept.ToString();
    }

    [System.ThreadStatic]
    private static IReadOnlyDictionary<string, IReadOnlyCollection<string>>? _importedTypesByQualifier;

    public static void SetImportedTypesByQualifier(
        IReadOnlyDictionary<string, IReadOnlyCollection<string>>? typesByQualifier,
        IReadOnlyDictionary<(string Qualifier, string Type), string>? hiddenTypesByQualifier = null)
    {
        _importedTypesByQualifier = typesByQualifier;
        _hiddenTypesByQualifier = hiddenTypesByQualifier;
    }

    [System.ThreadStatic]
    private static IReadOnlyDictionary<(string Qualifier, string Type), string>? _hiddenTypesByQualifier;

    public static IReadOnlyDictionary<(string Qualifier, string Type), string> BuildHiddenTypesByQualifier(
        Ast.ModuleDecl module,
        IReadOnlyDictionary<string, Ast.ModuleDecl>? moduleLookup)
    {
        var map = new Dictionary<(string, string), string>();
        if (moduleLookup is null) return map;
        var shadowed = Analysis.Binding.BoundNames.OfModule(module, moduleLookup.Values);
        var listedSpellings = new HashSet<(string, string)>();
        var ambiguous = new HashSet<(string, string)>();
        foreach (var import in module.Imports)
        {
            if (!moduleLookup.TryGetValue(import.ModulePath, out var source))
                continue;
            var selected = import.TypeList.Count > 0
                ? new HashSet<string>(import.TypeList, StringComparer.Ordinal)
                : null;
            foreach (var qualifier in Analysis.ImportBindings.QualifiersOf(import))
            {
                if (shadowed.Contains(qualifier.Split('.')[0]))
                    continue;
                foreach (var name in EmittedTypeNames.DeclaredIn(source))
                {
                    var key = (qualifier, name);
                    if (selected is null || selected.Contains(name))
                        listedSpellings.Add(key);
                    else if (map.TryGetValue(key, out var existing))
                    {
                        if (!string.Equals(existing, source.Name, StringComparison.Ordinal))
                            ambiguous.Add(key);
                    }
                    else
                        map[key] = source.Name;
                }
            }
        }
        foreach (var key in listedSpellings.Concat(ambiguous))
            map.Remove(key);
        return map;
    }

    public static IReadOnlyDictionary<string, IReadOnlyCollection<string>> BuildImportedTypesByQualifier(
        Ast.ModuleDecl module,
        IReadOnlyDictionary<string, Ast.ModuleDecl>? moduleLookup)
    {
        var map = new Dictionary<string, IReadOnlyCollection<string>>(StringComparer.Ordinal);
        if (moduleLookup is null) return map;

        var shadowed = Analysis.Binding.BoundNames.OfModule(module, moduleLookup.Values);

        foreach (var import in module.Imports)
        {
            if (!moduleLookup.TryGetValue(import.ModulePath, out var source))
                continue;

            var selected = import.TypeList.Count > 0
                ? new HashSet<string>(import.TypeList, StringComparer.Ordinal)
                : null;
            var names = new HashSet<string>(StringComparer.Ordinal);
            foreach (var name in EmittedTypeNames.DeclaredIn(source))
                if (selected is null || selected.Contains(name))
                    names.Add(name);
            if (names.Count == 0)
                continue;

            foreach (var qualifier in Analysis.ImportBindings.QualifiersOf(import))
            {
                if (shadowed.Contains(qualifier.Split('.')[0]))
                    continue;

                if (map.TryGetValue(qualifier, out var existing))
                {
                    var merged = new HashSet<string>(existing, StringComparer.Ordinal);
                    merged.UnionWith(names);
                    map[qualifier] = merged;
                }
                else
                {
                    map[qualifier] = names;
                }
            }
        }

        return map;
    }

    internal static IReadOnlyList<string> StripImportQualifier(IReadOnlyList<string> parts)
        => StripImportQualifier(parts, _importedTypesByQualifier);

    internal static IReadOnlyList<string> StripImportQualifier(
        IReadOnlyList<string> parts,
        IReadOnlyDictionary<string, IReadOnlyCollection<string>>? importedTypesByQualifier)
    {
        if (importedTypesByQualifier is null || parts.Count < 3)
            return parts;

        for (var take = parts.Count - 2; take >= 1; take--)
        {
            var qualifier = take == 1 ? parts[0] : string.Join(".", parts.Take(take));
            if (importedTypesByQualifier.TryGetValue(qualifier, out var types)
                && types.Contains(parts[take]))
            {
                return parts.Skip(take).ToList();
            }
            if (_hiddenTypesByQualifier is not null
                && _hiddenTypesByQualifier.TryGetValue((qualifier, parts[take]), out var declaring))
            {
                return [CommonEmitter.ResolveDeclaredTypeName(declaring, parts[take]), .. parts.Skip(take + 1)];
            }
        }

        return parts;
    }

    internal static IReadOnlyList<string> EmittedPathParts(
        IReadOnlyList<string> parts,
        Analysis.ModuleAnalysis? analysis,
        IReadOnlyDictionary<string, IReadOnlyCollection<string>>? importedTypesByQualifier) =>
        analysis?.ExampleRoot(parts) is { } exampleRoot
            ? parts.Skip(exampleRoot.Length - 2).ToList()
            : StripImportQualifier(parts, importedTypesByQualifier);

    internal static string StripImportQualifier(string dottedName) =>
        dottedName.IndexOf('.') < 0
            ? dottedName
            : string.Join(".", StripImportQualifier(dottedName.Split('.')));

    [System.ThreadStatic]
    private static TypeRef? _successReturnType;

    public static void SetSuccessReturnType(TypeRef? typeRef) => _successReturnType = typeRef;

    [System.ThreadStatic]
    private static int _seqTempCounter;

    [System.ThreadStatic]
    private static int _matchTempCounter;

    private static string NextSeqTemp() => $"__seq{_seqTempCounter++}";

    private static string NextMatchTemp(string role) =>
        $"@__trulic_match_{role}{_matchTempCounter++}";

    public static void ResetSeqCounter()
    {
        _seqTempCounter = 0;
        _scalarPatternCounter = 0;
        _matchTempCounter = 0;
    }

    public static string EmitBindingRecord(string csharpName, string csharpType, string sourceName, bool pii, string indent)
    {
        if (!_emitBindingTracking) return string.Empty;
        var id = NextBindingId();
        var method = pii ? "RecordBindingPii" : "RecordBinding";
        // A fragment with no typed table leaves the record's type to the host too.
        var typeArgument = csharpType == UntypedFragment ? "" : $"<{csharpType}>";
        return $"{ResetLineMapping(indent)}{indent}{EmittedTypeNames.VerificationContext}.{method}{typeArgument}"
            + $"({id}, \"{CommonEmitter.EscapeStringLiteral(sourceName)}\", {csharpName});\n";
    }

    internal static string EmitAtCheckedSlot(AstNode value, TypeRef? targetType)
    {
        if (_typeAnalysis?.Typed.SlotAt(value) is { } slot
            && EmitAtTypeUnion(value, slot, typeUntypedNone: false) is { } atUnion)
            return atUnion;
        return EmitCoerced(value, targetType);
    }

    public static string EmitCoerced(AstNode value, TypeRef? targetType, bool typeUntypedNone = false)
    {
        var analysis = _typeAnalysis;
        var bound = targetType is not null && analysis is not null ? analysis.BindType(targetType) : null;
        var resolved = bound is not null ? analysis!.ResolveBaseType(bound) : null;

        if (bound is not null
            && TryEmitBoundCoercion(value, bound, resolved, analysis!, typeUntypedNone, checkTraitEarly: false) is { } common)
            return common;

        if (resolved is { AliasHops: > 0 }
            && (SourceTypeOf(value) is null
                || value is ListExpr or SomeExpr
                || IsUntypedNone(value)
                || value is LiteralExpr { Kind: LiteralKind.String } literal
                && CommonEmitter.EmitStringLiteralScalar(resolved.Base.Type.Name, EmitLiteral(literal)) is not null))
        {
            return LandUpThePath(EmitCoercedCore(value, resolved.Base.Type, typeUntypedNone: true), resolved);
        }

        if (resolved is { AliasHops: > 0 }
            && EmitIntrinsicCallAtListSlot(value, resolved.Base.Type) is { } atBaseList)
            return atBaseList;

        if (targetType is not null && AliasChain(targetType) is { Count: > 2 } chain)
        {
            var coerced = EmitCoerced(value, chain[chain.Count - 1], typeUntypedNone);
            for (var i = chain.Count - 2; i >= 0; i--)
                coerced = $"({CommonEmitter.ResolveType(chain[i])})({coerced})";
            return coerced;
        }

        if (bound is not null && Analysis.TraitConformance.TraitOf(bound, analysis!) is not null)
        {
            if (Analysis.Binding.ResultFlow.Branches(value))
                return EmitResultsAtSlot(value, bound);
            if (AliasValueAtTrait(value, bound) is { } unwrapped)
                return unwrapped;
        }

        if (resolved is { AliasHops: > 0 } && Analysis.Binding.WholeNumberConstants.Fold(value) is not null)
            return EmitCoerced(value, bound!, typeUntypedNone);

        return EmitCoercedCore(value, targetType, typeUntypedNone);
    }

    private static string EmitCoerced(AstNode value, Analysis.BoundType target, bool typeUntypedNone = false)
    {
        var analysis = _typeAnalysis;
        var resolved = analysis?.ResolveBaseType(target);
        if (analysis is not null
            && TryEmitBoundCoercion(value, target, resolved, analysis, typeUntypedNone, checkTraitEarly: true) is { } common)
            return common;
        if (resolved is { AliasHops: > 0 })
            return LandUpThePath(EmitCoercedCore(value, resolved.Base.Type, typeUntypedNone: true), resolved);
        return EmitCoercedCore(value, target.Type, typeUntypedNone);
    }

    private static string? TryEmitBoundCoercion(
        AstNode value, Analysis.BoundType target, Analysis.ResolvedBoundType? resolved,
        Analysis.ModuleAnalysis analysis, bool typeUntypedNone, bool checkTraitEarly)
    {
        if (EmitNumericAliasLiteral(value, resolved) is { } numericLiteral)
            return numericLiteral;
        if (EmitAtTypeUnion(value, target, typeUntypedNone) is { } atUnion)
            return atUnion;
        if (checkTraitEarly)
        {
            if (Analysis.TraitConformance.TraitOf(target, analysis) is not null && Analysis.Binding.ResultFlow.Branches(value))
                return EmitResultsAtSlot(value, target);
            if (AliasValueAtTrait(value, target) is { } unwrapped)
                return unwrapped;
        }
        if (IsListBuilder(value) && EmitListAtSlot(value, target) is { } list)
            return list;
        if ((value is SomeExpr some
                ? EmitSomeAt(some, target, analysis)
                : EmitOptionPayloadConversion(value, target) ?? EmitBranchesAtSlot(value, target))
            is { } payloadConverted)
            return payloadConverted;
        if (EmitAliasedContainer(value, target) is { } container)
            return container;
        if (value is not ListExpr
            && !IsUntypedNone(value)
            && SourceTypeOf(value) is { } source
            && LandingAt(value, source, target, analysis) is { } conversion
            && (conversion.SourceResolution.AliasHops > 0 || conversion.TargetResolution.AliasHops > 0))
        {
            if (Analysis.ModuleAnalysis.SameType(source, target))
                return Emit(value);
            var converted = ReadForLanding(value, conversion).Value;
            foreach (var landing in conversion.TargetLandings)
                converted = LandAt(landing, converted);
            return converted;
        }
        return null;
    }

    private static string? EmitOptionPayloadConversion(AstNode value, Analysis.BoundType target) =>
        SourceTypeOf(value) is { } source && PayloadConversion(source, target, depth: 0) is { } convert
            ? convert(Emit(value))
            : null;

    private static Func<string, string>? PayloadConversion(
        Analysis.BoundType source, Analysis.BoundType target, int depth)
    {
        if (OptionPayloadOf(source) is not { } sourcePayload || OptionPayloadOf(target) is not { } targetPayload)
            return null;
        var name = $"__payload{depth}";
        var inner = NumericPayloadConversion(name, sourcePayload, targetPayload)
            ?? PayloadConversion(sourcePayload, targetPayload, depth + 1)?.Invoke(name);
        if (inner is null)
            return null;
        var from = CommonEmitter.ResolveType(sourcePayload);
        var to = CommonEmitter.ResolveType(targetPayload);
        return value => $"({value}).Map<{to}>(({from} {name}) => {inner})";
    }

    private static Analysis.BoundType? OptionPayloadOf(Analysis.BoundType type) =>
        type is
        {
            Identity: Analysis.BoundTypeIdentity.BuiltIn { Name: "Option" },
            TypeArguments: [var payload],
        }
            ? payload
            : null;

    private static string? NumericPayloadConversion(
        string value, Analysis.BoundType source, Analysis.BoundType target)
    {
        if (source is not { Identity: Analysis.BoundTypeIdentity.BuiltIn { Name: var from }, TypeArguments.Count: 0 }
            || target is not { Identity: Analysis.BoundTypeIdentity.BuiltIn { Name: var to }, TypeArguments.Count: 0 }
            || !Analysis.Binding.ConversionLattice.IsNumeric(from)
            || !Analysis.Binding.ConversionLattice.IsNumeric(to)
            || !Analysis.Binding.ConversionLattice.Accepts(from, to))
        {
            return null;
        }
        var hostTarget = CommonEmitter.MapType(to);
        return string.Equals(CommonEmitter.MapType(from), hostTarget, StringComparison.Ordinal)
            ? null
            : $"checked(({hostTarget})({value}))";
    }

    internal static Analysis.BoundType? SourceTypeOf(AstNode value) => SourceTypeOf(value, 0);

    private static Analysis.BoundType? SourceTypeOf(AstNode value, int segment)
    {
        if (_expressionTypes is not { } expressionTypes)
            return null;
        return expressionTypes.TryGetValue(
            new Analysis.Binding.ExpressionTypes.ExpressionSite(value.Location, value.End, segment), out var exact)
            ? exact
            : null;
    }

    private static Analysis.BoundType? PatternSubjectTypeOf(AstNode value)
    {
        var site = new Analysis.Binding.ExpressionTypes.ExpressionSite(value.Location, value.End);
        if (_patternExpressionTypes?.TryGetValue(site, out var rewritten) == true) return rewritten;
        return _expressionTypes?.TryGetValue(site, out var original) == true ? original : null;
    }

    private static string? ExactLiteralText(AstNode value)
    {
        if (Analysis.Binding.WholeNumberConstants.TryLiteral(value, out var whole))
            return whole.ToString(System.Globalization.CultureInfo.InvariantCulture);
        return Analysis.Binding.ExpressionTypes.AsNumericLiteral(value) is { } literal
            ? (value is UnaryExpr { Operator: "-" } ? "-" : "") + literal.RawValue
            : null;
    }

    private static string EmitCoercedCore(
        AstNode value, TypeRef? targetType, bool typeUntypedNone)
    {
        if (targetType is not null && Analysis.Binding.ResultFlow.Branches(value)
            && _typeAnalysis?.BindType(targetType) is { } branchSlot)
            return EmitResultsAtSlot(value, branchSlot);
        if (targetType is not null
            && value is LiteralExpr { Kind: LiteralKind.String } strLit
            && CommonEmitter.EmitStringLiteralScalar(targetType.Name, EmitLiteral(strLit)) is { } scalar)
        {
            return scalar;
        }
        if (typeUntypedNone && targetType is not null && IsUntypedNone(value))
            return TypedNone(value, CommonEmitter.ResolveType(targetType));
        if (targetType?.Name is "Rational" or "Decimal"
            && ExactLiteralText(value) is { } literalText)
        {
            var captured = $"global::Trulic.Runtime.Rational.ParseExact(\"{literalText}\")";
            return targetType.Name == "Decimal" ? captured + ".ToDecimalExact()" : captured;
        }
        if (WideDecimalConstant(value, targetType?.Name) is { } wideDecimal)
            return wideDecimal;
        if (value is SomeExpr someValue
            && targetType is { Name: "Option", TypeArgs.Count: 1 }
            && targetType.TypeArgs[0] is { TypeArgs.Count: 0 } scalarElement
            && CommonEmitter.MapType(scalarElement.Name) != scalarElement.Name)
        {
            return $"{EmittedTypeNames.Option}.Some<{CommonEmitter.ResolveType(scalarElement)}>({EmitCoerced(someValue.Value, scalarElement)})";
        }
        if (value is SomeExpr nestedSome
            && targetType is { Name: "Option", TypeArgs: [{ Name: "Option" }] }
            && _typeAnalysis is { } nestedAnalysis
            && nestedAnalysis.BindType(targetType) is { } nestedTarget
            && EmitSomeAt(nestedSome, nestedTarget, nestedAnalysis) is { } nestedEmitted)
        {
            return nestedEmitted;
        }
        if (value is SomeExpr aliasSome
            && targetType is { Name: "Option", TypeArgs.Count: 1 }
            && _typeAnalysis is { } analysis
            && analysis.BindType(targetType.TypeArgs[0]) is { } aliasElement
            && analysis.ResolveBaseType(aliasElement) is { AliasHops: > 0 })
        {
            return $"{EmittedTypeNames.Option}.Some<{CommonEmitter.SpellBoundType(aliasElement, BoundTypeNamespace)}>"
                + $"({EmitCoerced(aliasSome.Value, aliasElement, typeUntypedNone)})";
        }
        if (targetType is { Name: "Bytes" } && value is ListExpr list)
            return $"{EmittedTypeNames.TrulicBytes}.From(new byte[] {{ {string.Join(", ", list.Elements.Select(element => element is BinaryExpr or UnaryExpr { Operand: not LiteralExpr } ? $"checked((byte)({Emit(element)}))" : Emit(element)))} }})";
        if (targetType is { Name: "List", TypeArgs.Count: 1 }
            && EmitListForElement(value, new ListElement(null, targetType.TypeArgs[0])) is { } typedList)
        {
            return typedList;
        }
        if (value is CallExpr call
            && targetType is { Name: "Integer" or "Decimal", TypeArgs.Count: 0 })
        {
            return EmitCall(call, new IntrinsicCallSlots(CommonEmitter.MapType(targetType.Name), null));
        }
        if (EmitIntrinsicCallAtListSlot(value, targetType) is { } atListSlot)
            return atListSlot;
        return Emit(value);
    }

    private static string? EmitIntrinsicCallAtListSlot(AstNode value, TypeRef? targetType) =>
        value is CallExpr call
        && (targetType is { Name: "List", TypeArgs.Count: 1 }
            || (targetType is { Name: "Option", TypeArgs.Count: 1 } && IsNoneSeededFold(call)))
        && IntrinsicReceiverOf(call.Target) is not null
        && _typeAnalysis?.BindType(targetType) is { } listSlot
            ? EmitCall(call, new IntrinsicCallSlots(null, listSlot))
            : null;

    private readonly record struct ListElement(Analysis.BoundType? Bound, TypeRef Type)
    {
        public string Render() => Bound is { } bound
            ? CommonEmitter.SpellBoundType(bound, BoundTypeNamespace)
            : CommonEmitter.ResolveType(Type);
    }

    private static string? EmitListAtSlot(
        AstNode value,
        Analysis.BoundType slot,
        Func<AstNode, string>? emitElement = null,
        Func<AstNode, string>? emitCount = null)
    {
        if (_typeAnalysis?.ResolveBaseType(slot) is not
            {
                Base:
                {
                    Identity: Analysis.BoundTypeIdentity.BuiltIn { Name: "List" },
                    TypeArguments: [var element],
                },
            } resolved)
        {
            return null;
        }
        if (Analysis.Binding.ResultFlow.Branches(value))
        {
            if (emitElement is not null || emitCount is not null)
                return null;
            return EmitResultsAtSlot(value, slot);
        }
        if (value is CallExpr
            {
                Target: MemberAccessExpr { Object: var receiver, MemberName: "add" },
                Arguments: [var argument],
            }
            && IsListBuilder(receiver)
            && EmitListAtSlot(receiver, resolved.Base) is { } emittedReceiver)
        {
            var addedTo = ReceiverStaysBare(receiver) ? emittedReceiver : $"({emittedReceiver})";
            var added = $"{addedTo}.Add({EmitListElement(argument, new ListElement(element, element.Type))})";
            return resolved.AliasHops > 0 ? LandUpThePath(added, resolved) : added;
        }
        var list = EmitListForElement(value, new ListElement(element, element.Type), emitElement, emitCount);
        return list is not null && resolved.AliasHops > 0 ? LandUpThePath(list, resolved) : list;
    }

    private static string? EmitListForElement(
        AstNode value,
        ListElement element,
        Func<AstNode, string>? emitElement = null,
        Func<AstNode, string>? emitCount = null)
    {
        emitElement ??= node => EmitListElement(node, element);
        emitCount ??= Emit;
        var elementCs = element.Render();
        if (value is ListExpr list)
            return $"{EmittedTypeNames.TrulicList}.Of<{elementCs}>({string.Join(", ", list.Elements.Select(emitElement))})";
        if (value is CallExpr call && IsListRepeat(call))
            return $"{EmittedTypeNames.TrulicList}.Repeat<{elementCs}>({emitElement(call.Arguments[0])}, {emitCount(call.Arguments[1])})";
        return null;
    }

    private static string EmitListElement(AstNode node, ListElement element)
    {
        if (IsUntypedNone(node))
            return TypedNone(node, element.Render());
        if (element.Bound is not { } bound)
            return EmitCoerced(node, element.Type, typeUntypedNone: true);
        if (node is SomeExpr some
            && _typeAnalysis is { } analysis
            && EmitSomeAt(some, bound, analysis) is { } typedSome)
        {
            return typedSome;
        }
        return EmitCoerced(node, bound, typeUntypedNone: true);
    }

    private static string TypedNone(AstNode value, string csType) =>
        Analysis.Binding.ResultFlow.Branches(value) ? $"(({csType})({Emit(value)}))" : $"default({csType})";

    private static bool IsUntypedNoneFlow(AstNode node) =>
        IsUntypedNone(node)
        || Analysis.Binding.ResultFlow.Branches(node)
           && Analysis.Binding.ResultFlow.Leaves(node).ToList() is { Count: > 0 } leaves
           && leaves.All(IsUntypedNone);

    private static bool IsListBuilder(AstNode node) =>
        Analysis.Binding.ResultFlow.Leaves(node).Any(leaf =>
            leaf is ListExpr
            || IsListRepeat(leaf)
            || leaf is CallExpr { Target: MemberAccessExpr { Object: var receiver, MemberName: "add" } }
               && IsListBuilder(receiver));

    private static bool IsListRepeat(AstNode node) =>
        node is CallExpr call
        && Analysis.Binding.ListBuilders.IsRepeat(call)
        && IntrinsicConstructorFor(call) is not null;

    public static bool CanEmit(AstNode node) => node switch
    {
        LiteralExpr or IdentifierExpr or QualifiedIdentifierExpr or BinaryExpr
            or UnaryExpr or CallExpr or MemberAccessExpr or IndexExpr or WithExpr
            or MatchExpr or TableExpr or ConstructExpr or SomeExpr or NoneExpr
            or IfExpr or ListExpr or RoundedExpr or FieldAssignment
            or LambdaExpr => true,
        ExprStatement es => CanEmit(es.Expression),
        _ => false,
    };

    private static string Unwrapped(string read) =>
        System.Text.RegularExpressions.Regex.IsMatch(read, @"^@?[A-Za-z_][\w.@]*$") ? $"{read}.Value" : $"({read}).Value";

    public static string Emit(AstNode node)
    {
        var read = node switch
        {
            // A call the statement's prelude hoisted reads as its temp (#694).
            { } hoisted when HoistedTextOf(hoisted) is { } hoistedText => hoistedText,
            LiteralExpr { Kind: LiteralKind.String } lit
                when _literalOperandTypes is { } typed
                     && typed.TryGetValue(lit.Location, out var scalarType)
                     && CommonEmitter.EmitStringLiteralScalar(scalarType, EmitLiteral(lit)) is { } scalar => scalar,
            LiteralExpr lit => EmitLiteral(lit),
            IdentifierExpr id => EmitIdentifier(id),
            QualifiedIdentifierExpr bytesQualified
                when BytesShapeOf(bytesQualified) is { } qualifiedShape
                     && BytesReceiverOf(bytesQualified) is { } qualifiedReceiver
                => FormatTemporal(qualifiedShape, Emit(qualifiedReceiver)),
            QualifiedIdentifierExpr intrinsicQualified
                when IntrinsicOperationOf(intrinsicQualified) is { } operation
                     && IntrinsicReceiverOf(intrinsicQualified) is { } receiver
                => EmitIntrinsicOperation(
                    operation, intrinsicQualified, receiver, [],
                    emittedReceiver: intrinsicQualified.Parts.Count > 2
                        ? EmitPath(intrinsicQualified, intrinsicQualified.Parts.Count - 1)
                        : null),
            QualifiedIdentifierExpr qid when GenericUnionSpelling(qid, qid) is { } instance => $"{instance}.{qid.Parts[^1]}",
            QualifiedIdentifierExpr qid => EmitQualifiedIdentifier(qid),
            BinaryExpr bin => EmitBinary(bin),
            UnaryExpr un => EmitUnary(un),
            CallExpr call => EmitCall(call),
            MemberAccessExpr component when TemporalShapeOf(component, 0) is { } shape
                => FormatTemporal(shape, EmitResolvedReceiver(component.Object)),
            MemberAccessExpr bytesMember when BytesShapeOf(bytesMember) is { } bytesShape
                => FormatTemporal(bytesShape, Emit(bytesMember.Object)),
            MemberAccessExpr { MemberName: "Length" } ma when !ReadsDeclaredMember(ma) => EmitLength(EmitResolvedReceiver(ma.Object), SourceTypeOf(ma.Object)),
            MemberAccessExpr { MemberName: "Text" } tx when !ReadsDeclaredMember(tx) =>
                EmitTextProjection(EmitResolvedReceiver(tx.Object), SourceTypeOf(tx.Object)),
            MemberAccessExpr ma when Analysis.IntrinsicMemberCalls.ZeroArgument(ma.MemberName) && !ReadsDeclaredMember(ma)
                => EmitZeroArgumentIntrinsic(ma),
            MemberAccessExpr ma => DeclaredMember(
                UnwrapAliasOfADeclaration(SourceTypeOf(ma.Object), ma.MemberName, EmitReceiver(ma.Object)), ma.MemberName,
                declared: ReadsDeclaredMember(ma)),
            IndexExpr idx => $"{Emit(idx.Collection)}[{Emit(idx.Index)}]",
            WithExpr with => EmitWith(with),
            MatchExpr match => EmitMatch(match),
            TableExpr table => EmitTable(table),
            ConstructExpr ctor => EmitConstruct(ctor),
            SomeExpr some => EmitSome(some),
            NoneExpr => "default",
            IfExpr ife => EmitIfExpr(ife),
            ListExpr list => EmitList(list),
            RoundedExpr rounded => EmitRounded(rounded),
            FieldAssignment fa => EmitFieldAssignment(fa),
            LambdaExpr lambda => EmitLambdaExpr(lambda),
            ExprStatement es => Emit(es.Expression),
            ItExpr => throw new InvalidOperationException(
                "ExpressionEmitter reached a raw `it` subject keyword; verify rows must be lowered "
                + "via SubjectApplicationLowerer before emission."),
            _ => throw new InvalidOperationException(
                $"ExpressionEmitter cannot lower {node.GetType().Name} as a C# expression; "
                + "it is not expression-emittable (see ExpressionEmitter.CanEmit / TRULIC2050)."),
        };
        return _typeAnalysis?.Typed.Unwraps(node) == true ? Unwrapped(read) : read;
    }

    private static string EmitLength(string receiver, Analysis.BoundType? receiverType)
    {
        var types = CollectionTypes.Of(receiverType);
        var arguments = types.Key is not null ? $"<{types.Key}, {types.Value}>"
            : types.Element is not null && !types.Text ? $"<{types.Element}>"
            : "";
        return $"{EmittedTypeNames.TrulicString}.Length{arguments}({receiver})";
    }

    private sealed record CollectionTypes(string? Element, string? Key, string? Value, bool Text)
    {
        public static readonly CollectionTypes None = new(null, null, null, false);

        public static CollectionTypes Of(Analysis.BoundType? type)
        {
            if (type is null || _typeAnalysis?.ResolveBaseType(type)?.Base is not { } resolved)
                return None;
            return resolved switch
            {
                { Identity: Analysis.BoundTypeIdentity.BuiltIn { Name: "List" }, TypeArguments: [var element] } =>
                    new(CommonEmitter.ResolveType(element), null, null, false),
                { Identity: Analysis.BoundTypeIdentity.BuiltIn { Name: "Map" }, TypeArguments: [var key, var value] } =>
                    new($"{EmittedFrameworkTypeNames.KeyValuePair}<{CommonEmitter.ResolveType(key)}, {CommonEmitter.ResolveType(value)}>",
                        CommonEmitter.ResolveType(key), CommonEmitter.ResolveType(value), false),
                { Identity: Analysis.BoundTypeIdentity.BuiltIn { Name: "String" } } => new("string", null, null, true),
                _ => None,
            };
        }
    }

    private sealed record IntrinsicTypes(
        CollectionTypes Receiver, string? Result, string? ResultElement, string? Key, Analysis.BoundType? ResultType = null)
    {
        public static readonly IntrinsicTypes None = new(CollectionTypes.None, null, null, null);

        public string? HostResultElement => Receiver.Text ? null : ResultElement ?? Receiver.Element;

        public string ArgumentsOf(string hostMember, int argumentCount)
        {
            var e = Receiver.Element;
            string?[] arguments = hostMember switch
            {
                ".Select" => [e, ResultElement],
                ".Where" or ".Any" or ".All" or ".TrulicSum" or ".TrulicCount" => [e],
                ".TrulicSortBy" => argumentCount == 2 ? [e] : [e, Key],
                ".TrulicMinBy" or ".TrulicMaxBy" => [e, Key],
                ".TrulicKeys" or ".TrulicValues" => [Receiver.Key, Receiver.Value],
                ".Aggregate" => argumentCount == 2 ? [e, Result] : [e],
                _ => [],
            };
            return arguments.Length == 0 || arguments.Any(argument => argument is null)
                ? ""
                : $"<{string.Join(", ", arguments)}>";
        }
    }

    private static IntrinsicTypes IntrinsicTypesOf(
        AstNode? site, Analysis.BoundType? receiver, IReadOnlyList<AstNode> arguments,
        Analysis.BoundType? segmentResult = null, bool segment = false)
    {
        if (site is null) return IntrinsicTypes.None;
        receiver ??= _typeAnalysis?.Typed.ReceiverOf(site)
            ?? (site is MemberAccessExpr member ? _typeAnalysis?.Typed.TypeOf(member.Object) : null)
            ?? (site is QualifiedIdentifierExpr { Parts.Count: > 1 } receiverPath
                ? _typeAnalysis?.Typed.PathPrefixTypeOf(receiverPath.Location, receiverPath.Parts.Count - 1)
                : null);
        var result = segment
            ? segmentResult
            : (site is QualifiedIdentifierExpr path
                  ? _typeAnalysis?.Typed.PathPrefixTypeOf(path.Location, path.Parts.Count)
                  : null)
              ?? _typeAnalysis?.Typed.TypeOf(site);
        var resultElement = result is not null
            && _typeAnalysis?.ResolveBaseType(result)?.Base is
                { Identity: Analysis.BoundTypeIdentity.BuiltIn { Name: "List" or "Option" }, TypeArguments: [var element] }
            ? CommonEmitter.ResolveType(element)
            : null;
        var key = arguments.Count > 0 && arguments[^1] is LambdaExpr callback
            && _typeAnalysis?.Typed.TypeOf(callback.Body is ExprStatement { Expression: var body } ? body : callback.Body) is { } keyType
            ? CommonEmitter.ResolveType(keyType)
            : null;
        return new IntrinsicTypes(
            CollectionTypes.Of(receiver),
            result is null ? null : CommonEmitter.ResolveType(result),
            resultElement,
            key,
            result);
    }

    private static string EmitResolvedReceiver(AstNode receiver)
    {
        var emitted = Emit(receiver);
        return SourceTypeOf(receiver) is { } source
               && _typeAnalysis?.ResolveBaseType(source) is { } resolved
            ? UnwrapAlias(emitted, resolved.AliasHops)
            : emitted;
    }

    private static string EmitTextProjection(string receiver, Analysis.BoundType? receiverType)
    {
        var method = receiverType is not null
                     && _typeAnalysis?.ResolvedDeclarationOf(receiverType)?.Declaration is EnumDecl
            ? "OfEnum"
            : "Of";
        return method == "OfEnum"
            ? $"{EmittedTypeNames.TrulicText}.OfEnum<{CommonEmitter.ResolveType(_typeAnalysis!.ResolveBaseType(receiverType!)?.Base ?? receiverType!)}>({receiver})"
            : $"{EmittedTypeNames.TrulicText}.{method}({receiver})";
    }

    public static string EmitBlock(Block block, string indent = "        ",
        string? resultReturnType = null, string? resultErrorType = null,
        IReadOnlyDictionary<string, string>? rejectingFunctions = null, int firstTemp = 0)
    {
        if (_blockDepth == 0)
        {
            _tempCounter = firstTemp;
        }
        _blockDepth++;
        try
        {
            return EmitBlockCore(block, indent, resultReturnType, resultErrorType, rejectingFunctions, ref _tempCounter);
        }
        finally
        {
            _blockDepth--;
        }
    }

    [ThreadStatic]
    private static int _tempCounter;

    [ThreadStatic]
    private static int _blockDepth;

    [ThreadStatic]
    private static IReadOnlyDictionary<LetStatement, string>? _sourceBindingNames;

    internal static void SetSourceBindingNames(
        IReadOnlyDictionary<LetStatement, string>? sourceBindingNames) =>
        _sourceBindingNames = sourceBindingNames;

    private static string EmitBlockCore(Block block, string indent,
        string? resultReturnType, string? resultErrorType,
        IReadOnlyDictionary<string, string>? rejectingFunctions, ref int tempCounter)
    {
        var sb = new StringBuilder();
        foreach (var stmt in block.Statements)
        {
            sb.Append(EmitStatement(stmt, indent, resultReturnType, resultErrorType, rejectingFunctions, ref tempCounter));
        }
        if (block.TrailingExpr is not null)
        {
            // #344: map the trailing/return expression to its .trulic line.
            sb.Append(StatementLineStore(block.TrailingExpr.Location, indent));
            sb.Append(LineDirective(block.TrailingExpr.Location, indent));
            var propagated = StatementRulePropagates(block.TrailingExpr, resultErrorType, rejectingFunctions);
            var hoisted = EmitHoistPrelude(sb, block.TrailingExpr, indent,
                resultReturnType, resultErrorType, rejectingFunctions, ref tempCounter,
                exempt: propagated ? block.TrailingExpr : null);
            try
            {
                if (block.TrailingExpr is MatchExpr trailingMatch && BlockReturnSemantics.IsStatementShaped(trailingMatch))
                    sb.Append(EmitMatchStatement(trailingMatch, indent, resultReturnType, resultErrorType, rejectingFunctions, ref tempCounter));
                else if (block.TrailingExpr is MatchExpr valueMatch && !propagated)
                    sb.Append(EmitMatchReturn(valueMatch, indent, resultReturnType, resultErrorType));
                else if (propagated)
                    sb.AppendLine($"{indent}return {ReturnOperand(Emit(block.TrailingExpr))};");
                else
                    sb.AppendLine($"{indent}return {ReturnOperand(EmitResultOk(block.TrailingExpr, resultReturnType, resultErrorType))};");
            }
            finally
            {
                ReleaseHoisted(hoisted);
            }
        }
        return sb.ToString();
    }

    public static string EmitStatement(AstNode node, string indent,
        string? resultReturnType, string? resultErrorType,
        IReadOnlyDictionary<string, string>? rejectingFunctions, ref int tempCounter, bool mapSource = true)
    {
        var sb = new StringBuilder();
        if (mapSource)
        {
            sb.Append(StatementLineStore(node.Location, indent));
            sb.Append(LineDirective(node.Location, indent));
        }
        var (hoistRoot, exempt) = node switch
        {
            LetStatement let => (let.Value, StatementRulePropagates(let.Value, resultErrorType, rejectingFunctions) ? let.Value : null),
            ReturnStatement ret => (ret.Value, StatementRulePropagates(ret.Value, resultErrorType, rejectingFunctions) ? ret.Value : null),
            RejectStatement rej => (rej.Error, null),
            EmitStatement emit => (emit.Event, null),
            IfStatement ifs => (ifs.Condition, null),
            ExprStatement { Expression: MatchExpr matchExprStmt } => (matchExprStmt, null),
            ExprStatement expr => (expr.Expression, StatementRulePropagates(expr.Expression, resultErrorType, rejectingFunctions) ? expr.Expression : null),
            _ => (node, null),
        };
        var hoisted = EmitHoistPrelude(sb, hoistRoot, indent,
            resultReturnType, resultErrorType, rejectingFunctions, ref tempCounter, exempt);
        try
        {
            EmitStatementCore(sb, node, indent, resultReturnType, resultErrorType, rejectingFunctions, ref tempCounter);
        }
        finally
        {
            ReleaseHoisted(hoisted);
        }
        return sb.ToString();
    }

    private static void EmitStatementCore(StringBuilder sb, AstNode node, string indent,
        string? resultReturnType, string? resultErrorType,
        IReadOnlyDictionary<string, string>? rejectingFunctions, ref int tempCounter)
    {
        switch (node)
        {
            case LetStatement let:
                var letName = CommonEmitter.EscapeCSharpIdentifier(let.Name);
                string letType;
                if (StatementRulePropagates(let.Value, resultErrorType, rejectingFunctions))
                {
                    var temp = $"@__trulic_r{tempCounter++}";
                    letType = EmittedTypeOf(let.Value);
                    sb.AppendLine($"{indent}{EmittedTypeNames.Result}<{letType}, {resultErrorType}> {temp} = {Emit(let.Value)};");
                    sb.AppendLine($"{indent}if ({temp}.IsError) return {ReturnOperand($"{EmittedTypeNames.Result}.Error<{resultReturnType}, {resultErrorType}>({temp}.Error)")};");
                    var held = $"{temp}.Value";
                    if (let.TypeAnnotation is not null
                        && _typeAnalysis?.BindType(let.TypeAnnotation) is { } annotated
                        && LandPropagated(held, let.Value, annotated) is { } landed)
                    {
                        letType = CommonEmitter.ResolveType(let.TypeAnnotation);
                        held = landed;
                    }
                    sb.AppendLine($"{indent}{letType} {letName} = {held};");
                }
                else
                {
                    var constantLet = let.TypeAnnotation is null
                        && Analysis.Binding.WholeNumberConstants.AllResultsFold(let.Value);
                    letType = let.TypeAnnotation is not null
                        ? CommonEmitter.ResolveType(let.TypeAnnotation)
                        : constantLet ? "long" : EmittedTypeOf(let.Value);
                    var pin = let.TypeAnnotation is null ? _typeAnalysis?.Typed.PinOf(let) : null;
                    if (let.Value is MatchExpr letMatch)
                    {
                        var stagedName = $"@__trulic_m{tempCounter++}";
                        sb.AppendLine($"{indent}{letType} {stagedName} = default!;");
                        var join = let.TypeAnnotation is null ? UntargetedJoinOf(letMatch) : null;
                        sb.Append(EmitMatchAssignment(letMatch, stagedName, indent, arm =>
                        {
                            var value = arm is ExprStatement { Expression: var expression } ? expression : arm;
                            return let.TypeAnnotation is not null
                                ? EmitCoerced(value, let.TypeAnnotation)
                                : EmitBranchValue(value, join);
                        }));
                        sb.AppendLine($"{indent}{letType} {letName} = {stagedName};");
                    }
                    else if (let.Value is TableExpr letTable
                             && !CanEmitDirectBooleanTable(letTable, LiveRows(letTable)))
                    {
                        var stagedName = $"@__trulic_m{tempCounter++}";
                        sb.AppendLine($"{indent}{letType} {stagedName} = default!;");
                        var join = let.TypeAnnotation is null ? UntargetedJoinOf(letTable) : null;
                        sb.Append(EmitTableAssignment(letTable, stagedName, indent, row =>
                        {
                            var value = row is ExprStatement { Expression: var expression } ? expression : row;
                            return let.TypeAnnotation is not null
                                ? EmitCoerced(value, let.TypeAnnotation)
                                : EmitBranchValue(value, join);
                        }));
                        sb.AppendLine($"{indent}{letType} {letName} = {stagedName};");
                    }
                    else
                    {
                        var held = pin is not null && HoldsStoredOfAnotherType(let.Value, pin)
                            ? EmitCoerced(let.Value, pin)
                            : EmitCoerced(let.Value, let.TypeAnnotation);
                        sb.AppendLine($"{indent}{letType} {letName} = {held};");
                    }
                }
                var sourceBindingName = _sourceBindingNames is not null
                    && _sourceBindingNames.TryGetValue(let, out var sourceName)
                        ? sourceName
                        : let.Name;
                sb.Append(EmitBindingRecord(letName, letType, sourceBindingName, pii: false, indent));
                break;

            case ReturnStatement ret:
                if (ret.Value is MatchExpr returnMatch
                    && !StatementRulePropagates(ret.Value, resultErrorType, rejectingFunctions)
                    && !CanEmitDirectBooleanSwitch(returnMatch, LiveArms(returnMatch)))
                {
                    sb.Append(EmitMatchReturn(returnMatch, indent, resultReturnType, resultErrorType));
                }
                else if (ret.Value is TableExpr returnTable
                    && !StatementRulePropagates(ret.Value, resultErrorType, rejectingFunctions)
                    && !CanEmitDirectBooleanTable(returnTable, LiveRows(returnTable)))
                {
                    sb.Append(EmitTableReturn(returnTable, indent, resultReturnType, resultErrorType));
                }
                else if (StatementRulePropagates(ret.Value, resultErrorType, rejectingFunctions))
                {
                    var returned = $"@__trulic_r{tempCounter}";
                    if (_successReturnType is not null
                        && LandPropagated($"{returned}.Value", ret.Value, _typeAnalysis?.BindType(_successReturnType)) is { } landed)
                    {
                        tempCounter++;
                        sb.AppendLine($"{indent}{EmittedTypeNames.Result}<{EmittedTypeOf(ret.Value)}, {resultErrorType}> {returned} = {Emit(ret.Value)};");
                        sb.AppendLine($"{indent}if ({returned}.IsError) return {ReturnOperand($"{EmittedTypeNames.Result}.Error<{resultReturnType}, {resultErrorType}>({returned}.Error)")};");
                        sb.AppendLine($"{indent}return {ReturnOperand($"{EmittedTypeNames.Result}.Ok<{resultReturnType}, {resultErrorType}>({landed})")};");
                    }
                    else
                    {
                        // Both return Result<T, E> — pass through directly
                        sb.AppendLine($"{indent}return {ReturnOperand(Emit(ret.Value))};");
                    }
                }
                else
                {
                    sb.AppendLine($"{indent}return {ReturnOperand(EmitResultOk(ret.Value, resultReturnType, resultErrorType))};");
                }
                break;

            case RejectStatement rej:
                if (resultReturnType is not null && resultErrorType is not null)
                    sb.AppendLine($"{indent}return {ReturnOperand(EmitResultError(rej.Error, resultReturnType, resultErrorType))};");
                else
                    sb.AppendLine($"{indent}{Unexpected(OwnedValue(_typeAnalysis?.ClauseFreeReject(rej.Error).OwnedRejection) ?? Emit(rej.Error))};");
                break;

            case EmitStatement emit:
                sb.AppendLine($"{indent}__intents.Add({EmitResolvedReceiver(emit.Event)});");
                break;

            case IfStatement ifs:
                var ifBranchId = _emitBranchTracking ? NextBranchId() : 0;
                if (_emitBranchTracking)
                {
                    BranchTableCollector.Record(new EmittedBranchSite(ifBranchId, BranchSiteKind.If, ifs.Location,
                    [
                        new BranchOutcome(1, ifs.ThenBlock.Location, ifs.ThenBlock.End),
                        new BranchOutcome(0, ifs.ElseBlock?.Location ?? ifs.Location, ifs.ElseBlock?.End),
                    ]));
                }
                sb.AppendLine($"{indent}if ({EmitCondition(ifs.Condition)})");
                sb.AppendLine($"{indent}{{");
                sb.Append(RecordBranchCall(ifBranchId, 1, indent + "    "));
                sb.Append(EmitBlock(ifs.ThenBlock, indent + "    ", resultReturnType, resultErrorType, rejectingFunctions));
                sb.AppendLine($"{indent}}}");
                if (ifs.ElseBlock is not null)
                {
                    sb.AppendLine($"{indent}else");
                    sb.AppendLine($"{indent}{{");
                    sb.Append(RecordBranchCall(ifBranchId, 0, indent + "    "));
                    sb.Append(EmitBlock(ifs.ElseBlock, indent + "    ", resultReturnType, resultErrorType, rejectingFunctions));
                    sb.AppendLine($"{indent}}}");
                }
                else if (_emitBranchTracking)
                {
                    sb.AppendLine($"{indent}else");
                    sb.AppendLine($"{indent}{{");
                    sb.Append(RecordBranchCall(ifBranchId, 0, indent + "    "));
                    sb.AppendLine($"{indent}}}");
                }
                break;

            case MatchExpr matchStmt:
                sb.Append(EmitMatchStatement(matchStmt, indent, resultReturnType, resultErrorType, rejectingFunctions, ref tempCounter));
                break;

            case ExprStatement { Expression: MatchExpr matchExprStmt }:
                sb.Append(EmitMatchStatement(matchExprStmt, indent, resultReturnType, resultErrorType, rejectingFunctions, ref tempCounter));
                break;

            case ExprStatement expr:
                if (StatementRulePropagates(expr.Expression, resultErrorType, rejectingFunctions))
                {
                    var temp = $"@__trulic_r{tempCounter++}";
                    sb.AppendLine($"{indent}{EmittedTypeNames.Result}<{EmittedTypeOf(expr.Expression)}, {resultErrorType}> {temp} = {Emit(expr.Expression)};");
                    sb.AppendLine($"{indent}if ({temp}.IsError) return {ReturnOperand($"{EmittedTypeNames.Result}.Error<{resultReturnType}, {resultErrorType}>({temp}.Error)")};");
                }
                else if (HoistedTextOf(expr.Expression) is not null)
                {
                }
                else
                {
                    sb.AppendLine($"{indent}{Emit(expr.Expression)};");
                }
                break;

            default:
                // If it looks like an expression used as a statement in a block
                sb.AppendLine($"{indent}{Emit(node)};");
                break;
        }
    }

    public static string EmitStatement(AstNode node, string indent = "        ",
        string? resultReturnType = null, string? resultErrorType = null)
    {
        var counter = 0;
        return EmitStatement(node, indent, resultReturnType, resultErrorType, null, ref counter);
    }

    private static bool IsSameTypeRejectingCall(AstNode value,
        string? currentErrorType, IReadOnlyDictionary<string, string>? rejectingFunctions)
    {
        if (currentErrorType is null)
            return false;
        var currentErrorName = _rejectsSourceName ?? currentErrorType;
        if (value is CallExpr { Target: MemberAccessExpr } conversion
            && TemporalRejectsOf(conversion) is { } union)
        {
            return _callerChannels is { } channels
                ? Analysis.TemporalRejection.IsCarriedBy(union, channels)
                : string.Equals(union, currentErrorName, StringComparison.Ordinal);
        }
        if (rejectingFunctions is null)
            return false;
        if (value is not CallExpr call)
            return false;
        var calleeName = RejectingCalleeName(call);
        if (calleeName is null)
            return false;
        return CarriesTheCallersChannel(call.Target, calleeName, currentErrorName, rejectingFunctions);
    }

    private static bool CarriesTheCallersChannel(
        AstNode target, string calleeName, string currentErrorType,
        IReadOnlyDictionary<string, string> rejectingFunctions)
    {
        if (_visibleRejects is null)
        {
            return target is not QualifiedIdentifierExpr
                   && rejectingFunctions.TryGetValue(calleeName, out var projectWide)
                   && projectWide == currentErrorType;
        }

        if (!_visibleRejects.TryGetValue(calleeName, out var callee))
            return false;
        if (CalleeChannelsIncluded(calleeName) is { } included)
            return included;
        if (callee.TypeName != currentErrorType)
            return false;

        if (Analysis.VariantDomains.IsBuiltInErrorName(currentErrorType)
            || string.Equals(currentErrorType, "ExternFault", StringComparison.Ordinal))
        {
            return true;
        }

        var callerOwner = _emittingDomains?.DomainOf(currentErrorType)?.DeclaringModule;
        return callee.DeclaringModule is not null
               && callerOwner is not null
               && string.Equals(callee.DeclaringModule, callerOwner, StringComparison.Ordinal);
    }

    private static string? RejectingCalleeName(CallExpr call)
    {
        var target = call.Target;
        var name = target switch
        {
            IdentifierExpr id => id.Name,
            QualifiedIdentifierExpr { Parts.Count: >= 2 } qualified
                => qualified.Parts[qualified.Parts.Count - 1],
            _ => null,
        };
        if (name is null)
            return null;
        if (IsIntrinsicallyLowered(call))
            return null;
        if (IsVariantConstruction(target))
            return null;
        if (_calleeParams is not null)
            return _calleeParams.ContainsKey(name) ? name : null;
        return target is IdentifierExpr ? name : null;
    }

    private static string EmitResultOk(AstNode valueExpr, string? resultReturnType, string? resultErrorType)
    {
        var value = EmitCoerced(valueExpr, _successReturnType);
        if (resultReturnType is not null && resultErrorType is not null)
            return $"{EmittedTypeNames.Result}.Ok<{resultReturnType}, {resultErrorType}>({value})";
        return value;
    }

    internal static string EmitResultError(AstNode errorExpr, string? resultReturnType, string? resultErrorType)
    {
        var error = (_callerIsUnion && resultErrorType is not null ? EmitMixedRejectionWithAliases(errorExpr) : null)
            ?? AliasRejectionValue(errorExpr) ?? EmitResolvedReceiver(errorExpr);
        error = PropagatedError(error, resultErrorType);
        if (resultReturnType is not null && resultErrorType is not null)
            return $"{EmittedTypeNames.Result}.Error<{resultReturnType}, {resultErrorType}>({error})";
        // Without a Result context, as where codegen runs without analysis, the rejection is thrown.
        return Unexpected(error);
    }

    private static string? EmitMixedRejectionWithAliases(AstNode head)
    {
        if (!Analysis.Binding.ResultFlow.Branches(head)
            || SourceTypeOf(head)?.Identity is not Analysis.BoundTypeIdentity.BuiltIn { Name: "ValidationError" })
            return null;

        // From(object) needs the carried error type before the branch boxes its result.
        foreach (var leaf in Analysis.Binding.ResultFlow.Leaves(head))
            if (ErrorAliasOf(leaf) is not null)
                return EmitRejectionResults(head, EmittedTypeOf(head), EmitResolvedReceiver);
        return null;
    }

    internal static string EmitUnclosedCheckRejection(AstNode head)
    {
        var exception = Analysis.Binding.ResultFlow.Branches(head)
            && Analysis.Binding.ResultFlow.Leaves(head).Any(leaf => UnclosedAliasRejectionValue(leaf) is not null)
                ? EmitRejectionResults(head, EmittedFrameworkTypeNames.InvalidOperationException, EmitThrowingCheckException)
                : EmitThrowingCheckException(head);
        return $"throw {exception}";
    }

    private static string EmitRejectionResults(AstNode result, string resultType, Func<AstNode, string> emitLeaf)
    {
        string EmitBranch(AstNode branch) => EmitRejectionResults(branch, resultType, emitLeaf);

        return result switch
        {
            IfExpr conditional => EmitIfExpr(conditional, EmitBranch),
            MatchExpr match => EmitMatch(match, EmitBranch, orderedResultType: resultType),
            TableExpr table => EmitTable(table, EmitBranch, orderedResultType: resultType),
            ExprStatement statement => EmitRejectionResults(statement.Expression, resultType, emitLeaf),
            Block { Statements.Count: 0, TrailingExpr: { } trailing } => EmitRejectionResults(trailing, resultType, emitLeaf),
            _ => emitLeaf(result),
        };
    }

    private static (Analysis.BoundType Source, int Hops)? ErrorAliasOf(AstNode node) =>
        SourceTypeOf(node) is { } source && _typeAnalysis?.ResolveBaseType(source) is { AliasHops: > 0 } resolved
            ? (source, resolved.AliasHops)
            : null;

    private static string EmitThrowingCheckException(AstNode result)
    {
        const string throwingCheck = EmittedTypeNames.VerificationContext + ".ThrowingCheck";
        if (UnclosedAliasRejectionValue(result) is { } owned)
            return $"{throwingCheck}(__checkSubject, {owned})";
        var value = Emit(result);
        if (ErrorAliasOf(result) is not { } alias)
            return $"{throwingCheck}(__checkSubject, {value})";
        var type = CommonEmitter.ResolveType(alias.Source);
        return $"{throwingCheck}<{type}>(__checkSubject, {value}, ({type} __errorAlias) => {UnwrapAlias("__errorAlias", alias.Hops)})";
    }

    private static string Unexpected(string error) =>
        $"throw new {EmittedFrameworkTypeNames.InvalidOperationException}(\"Unexpected rejection: \" + {error})";

    private static string EmitLiteral(LiteralExpr lit) => lit.Kind switch
    {
        LiteralKind.String => $"\"{CommonEmitter.EscapeStringLiteral(lit.RawValue)}\"",
        LiteralKind.Integer => EmitIntegerLiteral(lit.RawValue),
        LiteralKind.Decimal => $"global::Trulic.Runtime.Rational.ParseExact(\"{lit.RawValue}\")",
        LiteralKind.Boolean => lit.RawValue.ToLowerInvariant(),
        LiteralKind.None => "default",
        // RawValue already carries the `0x` prefix from the lexer.
        LiteralKind.HexByte => lit.RawValue,
        _ => lit.RawValue
    };

    private static string EmitIntegerLiteral(string raw)
    {
        if (string.Equals(raw, "-9223372036854775808", System.StringComparison.Ordinal))
            return "long.MinValue";
        return long.TryParse(raw, out var value)
               && (value > int.MaxValue || value < int.MinValue)
            ? raw + "L"
            : raw;
    }

    private static string EmitQualifiedIdentifier(QualifiedIdentifierExpr qid) =>
        HiddenOwnerVariantTarget(qid) ?? DeclaringRejectionOwnerTarget(qid) ?? EmitPath(qid, qid.Parts.Count);

    private static string? SubjectInstance(Analysis.BoundType? subject, IReadOnlyList<string> parts)
    {
        if (subject is null || _typeAnalysis is not { } analysis || parts.Count < 2
            || analysis.ResolveBaseType(subject)?.Base is not { TypeArguments.Count: > 0 } instance
            || analysis.GenericUnionOf(instance) is not { } generic)
            return null;
        var owner = parts.Count >= 3 && parts[^2] == "Variants" ? parts[^3] : parts[^2];
        owner = owner[(owner.LastIndexOf('.') + 1)..];
        return string.Equals(owner, generic.Name, StringComparison.Ordinal)
            ? CommonEmitter.SpellBoundType(instance, BoundTypeNamespace)
            : null;
    }

    private static string? GenericUnionSpelling(AstNode name, AstNode typed)
    {
        if (_typeAnalysis is not { } analysis
            || analysis.Typed.SymbolOf(name) is not Analysis.Binding.Symbol.Variant
            || analysis.Typed.TypeOf(typed) is not { TypeArguments.Count: > 0 } instance
            || analysis.GenericUnionOf(instance) is null)
            return null;
        return CommonEmitter.SpellBoundType(analysis.ResolveBaseType(instance)?.Base ?? instance, BoundTypeNamespace);
    }

    private static string EmitPath(QualifiedIdentifierExpr qid, int count)
    {
        if (qid.Parts.Count == 0)
            return "";
        var start = 1;
        var typeHeaded = false;
        string path;
        if (count >= 2
            && IntrinsicValueDenotes(qid.Parts[0], qid.Parts[1]) is { } denotes
            && HeadIsTheBuiltIn(qid))
        {
            path = denotes == "Bytes"
                ? EmittedTypeNames.TrulicBytes + ".Empty"
                : $"{CommonEmitter.MapType(qid.Parts[0])}.{qid.Parts[1]}";
            start = 2;
        }
        else
        {
            var valueHeaded = _valueHeadedQualifiedNames?.Contains(
                new Analysis.Binding.ValueHeadedQualifiedNames.Site(
                    qid.Location, qid.End, qid.Parts[0])) == true;
            var parts = valueHeaded
                ? StripImportQualifier(qid.Parts)
                : EmittedPathParts(qid.Parts, _typeAnalysis, _importedTypesByQualifier);
            var stripped = qid.Parts.Count - parts.Count;
            path = valueHeaded
                ? EmitName(parts[0])
                : parts.Count >= 2
                && ResolveVariantFactory($"{parts[0]}.{parts[1]}") is not null
                    ? MapVariantOwner(parts[0])
                    : _declaredTypeNames is not null
                      && _declaredTypeNames.TryGetValue(parts[0], out var declaredType)
                        ? declaredType
                        : CommonEmitter.MapType(parts[0]);
            start = stripped + 1;
            typeHeaded = !valueHeaded;
        }
        if (_typeAnalysis?.Typed.PathPrefixRejectionOf(qid.Location) is { } prefixRejection && prefixRejection.Parts < count
            && DeclaringRejectionOwnerTarget(qid, prefixRejection.Parts) is { } spelledRejection)
        {
            path = spelledRejection;
            start = prefixRejection.Parts;
            typeHeaded = false;
        }
        if (_typeAnalysis?.Typed.PathPrefixCaseOf(qid.Location) is { } prefixCase && prefixCase.Parts < count
            && HiddenOwnerVariantTarget(qid, prefixCase.Parts, prefixCase.Case) is { } spelledCase)
        {
            path = spelledCase;
            start = prefixCase.Parts;
            typeHeaded = false;
        }
        for (var i = start; i < count; i++)
            path = LowerSegment(qid, i, path, staticMember: typeHeaded && i == start);
        return path;
    }

    private static bool ReadsDeclaredMember(MemberAccessExpr access) =>
        SourceTypeOf(access.Object) is { } receiver && _typeAnalysis?.DeclaresMember(receiver, access.MemberName) == true;

    private static string LowerSegment(QualifiedIdentifierExpr path, int index, string receiver, bool staticMember = false)
    {
        if (TemporalShapeOf(path, index) is { } temporal)
            return FormatTemporal(temporal, UnwrapMemberReceiver(path, index, receiver));
        if (_bytesMembers is { } bytes
            && bytes.TryGetValue(
                new Analysis.BytesMembers.Site(path.Location, path.End, index), out var bytesShape))
        {
            return FormatTemporal(bytesShape, receiver);
        }
        var segment = path.Parts[index];
        var ownerType = SourceTypeOf(path, index) ?? _typeAnalysis?.Typed.PathPrefixTypeOf(path.Location, index);
        if (staticMember
            || ownerType is not null && _typeAnalysis?.DeclaresMember(ownerType, segment) == true)
            return DeclaredMember(UnwrapAliasOfADeclaration(ownerType, segment, receiver), segment, declared: true);
        if (Analysis.IntrinsicMemberCalls.IsReserved(segment))
            receiver = ownerType is not null && _typeAnalysis?.ResolveBaseType(ownerType) is { } resolved
                ? UnwrapAlias(receiver, resolved.AliasHops)
                : UnwrapMemberReceiver(path, index, receiver);
        return segment switch
        {
            "Length" => EmitLength(receiver, ownerType),
            "Text" => EmitTextProjection(receiver, ownerType),
            _ when Analysis.IntrinsicMemberCalls.ZeroArgument(segment)
                => TryEmitMemberIntrinsic($"{receiver}.{segment}", static () => "", [], default,
                       IntrinsicTypesOf(
                           path,
                           ownerType,
                           [],
                           index == path.Parts.Count - 1
                               ? _typeAnalysis?.Typed.TypeOf(path)
                               : _typeAnalysis?.Typed.PathPrefixTypeOf(path.Location, index + 1),
                           segment: true))
                   ?? $"{receiver}.{CommonEmitter.EscapeCSharpIdentifier(segment)}",
            _ => DeclaredMember(UnwrapAliasOfADeclaration(ownerType, segment, receiver), segment),
        };
    }

    private static string UnwrapAliasOfADeclaration(Analysis.BoundType? receiverType, string member, string receiver) =>
        receiverType is { } type
        && _typeAnalysis?.ResolveBaseType(type) is { AliasHops: > 0 } resolved
        && _typeAnalysis.DeclarationOf(resolved.Base)?.Declaration switch
        {
            ShapeDecl shape => shape.Fields,
            EntityDecl entity => entity.Fields,
            _ => null,
        } is { } fields
        && (member != "Value" || fields.Any(field => field.Name == member))
            ? UnwrapAlias(receiver, resolved.AliasHops)
            : receiver;

    private static string? EmitCallReceiver(AstNode target, bool unwrapAliases = false)
    {
        var receiver = target switch
        {
            MemberAccessExpr member => Emit(member.Object),
            QualifiedIdentifierExpr { Parts.Count: 2 } path =>
                Emit(new IdentifierExpr(path.Parts[0], path.Location)),
            QualifiedIdentifierExpr { Parts.Count: > 2 } path => EmitPath(path, path.Parts.Count - 1),
            _ => null,
        };
        var segment = target is QualifiedIdentifierExpr qualified ? qualified.Parts.Count - 1 : 1;
        return receiver is not null && unwrapAliases
            ? UnwrapMemberReceiver(target, segment, receiver)
            : receiver;
    }

    private static string UnwrapMemberReceiver(AstNode target, int segment, string receiver) =>
        SourceTypeOf(target, segment) is { } type
        && _typeAnalysis?.ResolveBaseType(type) is { } resolved
            ? UnwrapAlias(receiver, resolved.AliasHops)
            : receiver;

    [System.ThreadStatic]
    private static int _callTargetDepth;

    private static string EmitCallTarget(AstNode target)
    {
        _callTargetDepth++;
        try
        {
            return HiddenOwnerVariantTarget(target) ?? Emit(target);
        }
        finally
        {
            _callTargetDepth--;
        }
    }

    private static string? DeclaringRejectionOwnerTarget(AstNode target, int? count = null)
    {
        if (target is not QualifiedIdentifierExpr { Parts.Count: >= 2 } qualified
            || _typeAnalysis?.Typed.PathPrefixRejectionOf(qualified.Location) is not { } prefix
            || prefix.Parts != (count ?? qualified.Parts.Count)
            || prefix.Owner.ModuleName is not { } module)
            return null;
        // Type-qualified, so a property of the owner's name cannot take it.
        return $"{CommonEmitter.ResolveDeclaredTypeName(module, prefix.Owner.Name)}."
               + CommonEmitter.EscapeCSharpIdentifier(qualified.Parts[prefix.Parts - 1]);
    }

    private static string? HiddenOwnerVariantTarget(AstNode target, int? count = null, Analysis.Binding.Symbol.Variant? prefixCase = null)
    {
        if (target is not QualifiedIdentifierExpr { Parts.Count: >= 2 } qualified || _typeAnalysis is not { } analysis)
            return null;
        var parts = count is { } prefix ? qualified.Parts.Take(prefix).ToList() : qualified.Parts;
        var variant = count is null
            ? analysis.Typed.SymbolOf(qualified) as Analysis.Binding.Symbol.Variant
              ?? (!qualified.Parts[0].StartsWith("global::", StringComparison.Ordinal)
                  && analysis.Typed.PathPrefixCaseOf(qualified.Location) is { } split
                  && split.Parts == qualified.Parts.Count
                  && string.Equals(split.Case.Name, qualified.Parts[^1], StringComparison.Ordinal)
                  ? split.Case
                  : null)
            : prefixCase;
        if (parts.Count < 2
            || variant is null
            || analysis.ResolveBaseType(variant.Owner)?.Base is not { } owner
            || analysis.DeclarationOf(owner) is null
            || analysis.VariantDomainOf(owner, analysis.VariantInjectionScope()) is not { DeclaringModule: { } module } domain
            || _variantOwnerCSharpNames is null
            || parts[^2] != "Variants"
               && _variantOwnerCSharpNames.TryGetValue(
                   Analysis.Binding.ExpressionTypes.QualifiedOwner(parts, analysis) ?? parts[0], out var visible)
               && string.Equals(visible, CommonEmitter.ResolveEmissionTypeName(module, domain.Name), StringComparison.Ordinal))
            return null;
        var spelled = owner.TypeArguments.Count > 0
            ? CommonEmitter.SpellBoundType(owner, BoundTypeNamespace)
            : CommonEmitter.ResolveEmissionTypeName(module, domain.Name);
        return $"{spelled}.{CommonEmitter.EscapeCSharpIdentifier(variant.Name)}";
    }

    private static string DeclaredMember(string receiver, string member, bool declared = false)
    {
        if (!declared && _callTargetDepth == 0 && Analysis.IntrinsicMemberCalls.IsReserved(member))
            throw new UnlowerableMemberException(member);
        return $"{receiver}.{CommonEmitter.EscapeCSharpIdentifier(member)}";
    }

    private static string EmitIdentifier(IdentifierExpr id)
    {
        var symbol = _typeAnalysis?.Typed.SymbolOf(id);
        return symbol is Analysis.Binding.Symbol.LambdaParam
                or Analysis.Binding.Symbol.Let or Analysis.Binding.Symbol.ArmBinder
            ? CommonEmitter.EscapeCSharpIdentifier(id.Name)
            : EmitName(id.Name);
    }

    private static string EmitName(string name) => name switch
    {
        "None" => "default",
        "true" => "true",
        "false" => "false",
        _ when Analysis.Capabilities.Resolve(name) is { } capability
               && EnclosingBodyDeclares(capability) =>
            CommonEmitter.CapabilityReference(capability),
        _ => CommonEmitter.EscapeCSharpIdentifier(name)
    };

    private static bool EnclosingBodyDeclares(string capability) =>
        _enclosingCapabilities is { } held
        && held.Any(declared => Analysis.Capabilities.Resolve(declared) == capability);

    private static string EmitBinary(BinaryExpr bin)
    {
        if (bin.Operator is "==" or "!=")
        {
            var same = $"{CommonEmitter.RuntimeEquality}.AreEqual{EqualityTypeArgument(bin.Left, bin.Right)}("
                + $"{EmitEqualityOperand(bin.Left, bin.Right)}, {EmitEqualityOperand(bin.Right, bin.Left)})";
            return bin.Operator == "==" ? $"({same})" : $"(!{same})";
        }
        if (EmitOptionOrdering(bin) is { } optionOrdering)
            return optionOrdering;
        var left = ScalarOperand(bin, bin.Left, bin.Right, EmitOperand(bin.Left));
        var right = ScalarOperand(bin, bin.Right, bin.Left, EmitOperand(bin.Right));
        var op = CommonEmitter.MapOperator(bin.Operator);
        if (bin.Operator == "/" || bin.Operator is "+" or "-" or "*"
            && EmittedBaseName(bin) == "Rational")
            return $"(((global::Trulic.Runtime.Rational)({left})) {op} ((global::Trulic.Runtime.Rational)({right})))";
        if (bin.Operator is "+" or "-" or "*" && EmittedBaseName(bin) == "Integer")
        {
            var method = Analysis.ScalarArithmeticPolicy.ScalarArithmeticPolicyFunctions.IntegerMethod(bin.Operator);
            return $"{EmittedTypeNames.TrulicMath}.{method}({left}, {right})";
        }
        if (bin.Operator == "*" && TemporalShapeOf(bin, 0) is { } scaling)
            return FormatTemporal(scaling, left, right);
        if (bin.Operator is "+" or "-" or "*")
            return $"checked({left} {op} {right})";
        if (bin.Operator is "<" or "<=" or ">" or ">=" && TemporalShapeOf(bin, 0) is { } ordering)
            return FormatTemporal(ordering, left, right);
        if (bin.Operator is "<" or "<=" or ">" or ">="
            && OperandType(bin.Left) is { } leftType && OperandType(bin.Right) is { } rightType
            && _typeAnalysis is { } numericAnalysis
            && numericAnalysis.ResolveBaseType(leftType)?.Base.Type.Name is { } leftName
            && numericAnalysis.ResolveBaseType(rightType)?.Base.Type.Name is { } rightName
            && Analysis.Binding.ConversionLattice.IsNumeric(leftName)
            && Analysis.Binding.ConversionLattice.IsNumeric(rightName)
            && leftName != rightName
            && Analysis.Binding.ConversionLattice.NumericJoin(leftName, rightName) is { } common)
        {
            var hostType = CommonEmitter.MapType(common);
            return $"((({hostType})({ScalarRead(leftType, EmitOperand(bin.Left))})) {op} (({hostType})({ScalarRead(rightType, EmitOperand(bin.Right))})))";
        }
        return $"({left} {op} {right})";
    }

    private static string ScalarOperand(BinaryExpr bin, AstNode operand, AstNode other, string emitted)
    {
        if (_typeAnalysis is not { } analysis
            || OperandType(operand) is not { } type
            || analysis.ResolveBaseType(type) is not
                { AliasHops: > 0, Base: { Identity: Analysis.BoundTypeIdentity.BuiltIn, TypeArguments.Count: 0 } scalar })
            return emitted;
        if (bin.Operator is "<" or "<=" or ">" or ">="
            && OperandType(other) is { } otherType
            && Analysis.ModuleAnalysis.SameType(type, otherType))
            return emitted;
        return LandingAt(operand, type, scalar, analysis) is { } read
            ? UnwrapAlias(emitted, read.SourceUnwrapHops)
            : emitted;
    }

    private static string EqualityTypeArgument(AstNode left, AstNode right) =>
        EqualityType(left, right) is { } type ? $"<{CommonEmitter.ResolveType(type)}>" : "";

    private static Analysis.BoundType? EqualityType(AstNode left, AstNode right)
    {
        if (_typeAnalysis is not { } analysis)
            return null;
        var l = OperandType(left);
        var r = OperandType(right);
        if (l is null || r is null)
            return l ?? r;
        if (!HasComputedConstant(left) && !HasComputedConstant(right)
            && IsConstantOperand(left) != IsConstantOperand(right)
            && !(l.Identity is Analysis.BoundTypeIdentity.BuiltIn { Name: var leftNumeric }
                && r.Identity is Analysis.BoundTypeIdentity.BuiltIn { Name: var rightNumeric }
                && Analysis.Binding.ConversionLattice.IsNumeric(leftNumeric)
                && Analysis.Binding.ConversionLattice.IsNumeric(rightNumeric)))
            return IsConstantOperand(left) ? r : l;
        if (Analysis.Binding.ConversionLattice.ComparisonJoin(l, r, analysis) is { } joined)
            return joined;
        return analysis.ResolveBaseType(l)?.Base is { Identity: Analysis.BoundTypeIdentity.BuiltIn { Name: var ln } } lb
            && analysis.ResolveBaseType(r)?.Base is { Identity: Analysis.BoundTypeIdentity.BuiltIn { Name: var rn } } rb
            && Analysis.Binding.ConversionLattice.NumericJoin(ln, rn) is { } numeric
                ? numeric == ln ? lb : rb
                : IsConstantOperand(left) != IsConstantOperand(right)
                    ? IsConstantOperand(left) ? r : l
                    : null;
    }

    private static Analysis.BoundType? OperandType(AstNode operand) =>
        _typeAnalysis is not { } analysis
            ? null
            : UnwrappedAliasType(operand, analysis) ?? analysis.Typed.TypeOf(operand) ?? SourceTypeOf(operand);

    private static bool IsConstantOperand(AstNode operand) =>
        operand is NoneExpr
        || Analysis.NumericNarrowingAnalyzer.IsConstant(operand)
        || IsConstantEqualityBuilder(operand);

    private static string? EmitOptionOrdering(BinaryExpr bin)
    {
        if (bin.Operator is not ("<" or "<=" or ">" or ">=")
            || _typeAnalysis is not { } analysis
            || Analysis.OptionOrdering.SharedType(bin.Left, bin.Right, OrderingOperandType, analysis) is not { } shared
            || analysis.ResolveBaseType(shared)?.Base is not { } option)
        {
            return null;
        }
        string Operand(AstNode node) => node switch
        {
            SomeExpr some when EmitSomeAt(some, option, analysis) is { } typed => typed,
            NoneExpr => "default",
            _ => UnwrapAlias(
                Emit(node),
                OrderingOperandType(node) is { } type ? analysis.ResolveBaseType(type)?.AliasHops ?? 0 : 0),
        };
        var call = CommonEmitter.OrderingCall(
            CommonEmitter.SpellBoundType(option, BoundTypeNamespace), Operand(bin.Left), Operand(bin.Right));
        return $"({call} {bin.Operator} 0)";
    }

    private static Analysis.BoundType? OrderingOperandType(AstNode node) =>
        _typeAnalysis is not { } analysis
            ? null
            : SourceTypeOf(node)
              ?? UnwrappedAliasType(node, analysis)
              ?? (node is LiteralExpr literal ? LiteralType(literal, analysis) : null);

    private static Analysis.BoundType? LiteralType(LiteralExpr literal, Analysis.ModuleAnalysis analysis) =>
        Analysis.Binding.ExpressionTypes.Read(
            literal,
            new Dictionary<string, string>(),
            new Dictionary<string, TypeRef>(),
            null,
            analysis);

    private static string EmitOperand(AstNode operand)
    {
        if (_literalOperandTypes is not { } types)
            return Emit(operand);

        // A target-typed bare numeric/string literal.
        if (operand is LiteralExpr literal
            && types.TryGetValue(literal.Location, out var trulicType))
        {
            if (literal.Kind == LiteralKind.String
                && CommonEmitter.EmitStringLiteralScalar(trulicType, EmitLiteral(literal)) is { } scalar)
            {
                return scalar;
            }

            if (literal.Kind is LiteralKind.Integer or LiteralKind.Decimal
                && Analysis.Binding.ConversionLattice.IsNumeric(trulicType))
            {
                return EmitNumericLiteralForTarget(trulicType, literal);
            }
        }

        // A target-typed negated numeric literal (`== -7` over a Decimal).
        if (operand is UnaryExpr { Operator: "-", Operand: LiteralExpr negLit }
            && types.TryGetValue(negLit.Location, out var negType)
            && negLit.Kind is LiteralKind.Integer or LiteralKind.Decimal
            && Analysis.Binding.ConversionLattice.IsNumeric(negType))
        {
            return negType != "Decimal" && LongMinimumOf(negLit) is { } minimum
                ? minimum
                : $"checked(-({EmitNumericLiteralForTarget(negType, negLit)}))";
        }

        return Emit(operand);
    }

    private static string EmitEqualityOperand(AstNode side, AstNode other) =>
        ComparisonContainerType(side, other) is { } containerType
        && EmitContainerAt(side, containerType) is { } container
            ? container
            : side is SomeExpr some
        && _typeAnalysis is { } analysis
        && EqualityTarget(other, analysis) is { } otherType
        && EmitSomeAt(some, otherType, analysis) is { } emitted
            ? emitted
            : IsListBuilder(side)
              && ComparisonListType(side, other) is { } listType
              && EmitListAtSlot(side, listType) is { } list
                ? list
                : side is SomeExpr constantSome && _typeAnalysis is { } constantAnalysis
                  && EqualityType(side, other) is { } commonOption
                  && EmitSomeAt(constantSome, commonOption, constantAnalysis) is { } sharedSome
                    ? sharedSome
                : EqualityType(side, other) is { Identity: Analysis.BoundTypeIdentity.BuiltIn { Name: var numeric } } target
                  && Analysis.Binding.ConversionLattice.IsNumeric(numeric)
                    ? $"(({CommonEmitter.ResolveType(target)})({ScalarRead(OperandType(side), EmitOperand(side))}))"
                    : EmitOperand(side);

    private static Analysis.BoundType? ComparisonContainerType(AstNode side, AstNode other)
    {
        if (_typeAnalysis is not { } analysis
            || (IsConstantEqualityBuilder(side) || IsConstantEqualityBuilder(other))
                && !HasComputedConstant(side) && !HasComputedConstant(other)
            || SourceTypeOf(side) is not { } left
            || SourceTypeOf(other) is not { } right)
        {
            return null;
        }
        return Analysis.Binding.ConversionLattice.ComparisonJoin(left, right, analysis);
    }

    private static bool HasComputedConstant(AstNode value) => value switch
    {
        BinaryExpr { Operator: "+" or "-" or "*" } => Analysis.NumericNarrowingAnalyzer.IsConstant(value),
        UnaryExpr unary => HasComputedConstant(unary.Operand),
        SomeExpr some => HasComputedConstant(some.Value),
        ListExpr list => list.Elements.Any(HasComputedConstant),
        CallExpr call when IsListRepeat(call) => HasComputedConstant(call.Arguments[0]),
        _ => false,
    };

    private static bool IsConstantEqualityBuilder(AstNode value) => value switch
    {
        SomeExpr some => IsConstantElement(some.Value),
        _ => IsListBuilder(value) && IsConstantBuilder(value),
    };

    private static string? EmitAliasedContainer(AstNode value, Analysis.BoundType target)
    {
        if (_typeAnalysis is not { } analysis
            || IsListBuilder(value)
            || IsFoldSeededAtItsSlot(value)
            || value is SomeExpr || IsUntypedNone(value)
            || Analysis.Binding.ResultFlow.Branches(value)
            || SourceTypeOf(value) is not { } source
            || Analysis.ModuleAnalysis.SameType(source, target)
            || !Analysis.Binding.ExpressionTypes.IsStoredContainer(source, analysis) && !InstancesOfOneDeclaration(source, target, analysis)
            || !Analysis.Binding.ConversionLattice.StoredLands(source, target, analysis)
            || value is CallExpr { Target: MemberAccessExpr { MemberName: var member } } call
               && LandedStoredElement(member, call.Arguments, target) is not null
               && !Analysis.Binding.ConversionLattice.StoredLandsThroughAliases(source, target, analysis))
        {
            return null;
        }
        return ConvertContainerValue(Emit(value), source, target, analysis, depth: 0);
    }

    private static bool InstancesOfOneDeclaration(
        Analysis.BoundType source, Analysis.BoundType target, Analysis.ModuleAnalysis analysis) =>
        analysis.ResolveBaseType(source)?.Base is { } sourceBase
        && analysis.ResolveBaseType(target)?.Base is { } targetBase
        && Analysis.Binding.ConversionLattice.IsGenericInstancePair(sourceBase, targetBase, analysis);

    private static string? EmitThroughAliases(AstNode value, Analysis.BoundType slot)
    {
        if (_typeAnalysis is not { } analysis
            || Analysis.Binding.ResultFlow.Branches(value)
            || SourceTypeOf(value) is not { } source
            || Analysis.ModuleAnalysis.SameType(source, slot)
            || analysis.ResolveBaseType(source) is not { } sourceResolution
            || analysis.ResolveBaseType(slot) is not { } slotResolution
            || IsContainerType(sourceResolution.Base)
            || IsContainerType(slotResolution.Base))
        {
            return null;
        }
        return ThroughAliases(Emit(value), sourceResolution, slotResolution);
    }

    private static string? ThroughAliases(
        string value, Analysis.ResolvedBoundType source, Analysis.ResolvedBoundType target)
    {
        for (var hops = 0; hops < source.AliasPath.Count; hops++)
        {
            for (var landing = 0; landing < target.AliasPath.Count; landing++)
            {
                if (!Analysis.ModuleAnalysis.SameType(source.AliasPath[hops], target.AliasPath[landing]))
                    continue;
                var converted = UnwrapAlias(value, hops);
                for (var i = landing - 1; i >= 0; i--)
                    converted = $"({CommonEmitter.SpellBoundType(target.AliasPath[i], BoundTypeNamespace)})({converted})";
                return converted;
            }
        }
        return null;
    }

    private static string WidenedNumber(
        string value, Analysis.BoundType? source, Analysis.BoundType? target, int landings) =>
        landings == 0
        && source is { Identity: Analysis.BoundTypeIdentity.BuiltIn, TypeArguments.Count: 0 }
        && target is { Identity: Analysis.BoundTypeIdentity.BuiltIn, TypeArguments.Count: 0 }
        && !SameHostType(source, target)
            ? $"(({CommonEmitter.SpellBoundType(target, BoundTypeNamespace)})({value}))"
            : value;

    private static bool IsContainerType(Analysis.BoundType? type) =>
        type is { Identity: Analysis.BoundTypeIdentity.BuiltIn, TypeArguments.Count: > 0 };

    private static bool SameHostType(Analysis.BoundType source, Analysis.BoundType target) =>
        source.Identity is Analysis.BoundTypeIdentity.BuiltIn
        && target.Identity is Analysis.BoundTypeIdentity.BuiltIn
        && string.Equals(
            CommonEmitter.SpellBoundType(source, BoundTypeNamespace),
            CommonEmitter.SpellBoundType(target, BoundTypeNamespace),
            StringComparison.Ordinal);

    private static string? EmitContainerAt(AstNode value, Analysis.BoundType target)
    {
        if (_typeAnalysis is not { } analysis || SourceTypeOf(value) is not { } source)
            return null;
        return ConvertContainerValue(Emit(value), source, target, analysis, depth: 0);
    }

    internal static string? EmitComparisonValue(
        AstNode value, Analysis.BoundType source, Analysis.BoundType target, Analysis.BoundType? slot = null)
    {
        if (_typeAnalysis is not { } analysis) return null;
        if (value is LiteralExpr or NoneExpr or UnaryExpr { Operand: LiteralExpr })
            return EmitCoerced(value, target.Type, typeUntypedNone: true);
        if (value is SomeExpr && slot is not null
            && Analysis.Binding.ConversionLattice.StoredLands(source, slot, analysis))
            return ConvertContainerValue(EmitCoerced(value, slot.Type, typeUntypedNone: true), slot, target, analysis, depth: 0);
        var spelled = SpelledConversions;
        var before = spelled?.Count ?? 0;
        var emitted = value is SomeExpr some ? EmitSomeAt(some, source, analysis)
            : IsListBuilder(value) ? EmitListAtSlot(value, source) : null;
        if (spelled is not null && slot is not null && IsListBuilder(value)
            && !Analysis.ModuleAnalysis.SameType(slot, target))
            MarkComparedAsWritten(spelled, before);
        return ConvertContainerValue(emitted ?? Emit(value), source, target, analysis, depth: 0);
    }

    internal static void MarkComparedAsWritten(List<SpelledConversion> spelled, int before)
    {
        for (var i = before; i < spelled.Count; i++)
            if (IsRowRuleGap(spelled[i]))
                spelled[i] = spelled[i] with { ComparesAsWritten = true };
    }

    internal static bool IsRowRuleGap(SpelledConversion entry) =>
        !entry.FromTable
        && entry.Analysis.Typed.SlotAt(entry.Node) is { } checkedAt
        && !Analysis.ModuleAnalysis.SameType(checkedAt, entry.Target)
        && entry.Analysis.Typed.TypeOf(entry.Node) is { } own
        && Analysis.ModuleAnalysis.SameType(own, entry.Source)
        && Analysis.Binding.ExpressionTypes.UnaliasedType(checkedAt, entry.Analysis) is { } bare
        && Analysis.ModuleAnalysis.SameType(bare, entry.Target);

    internal static string? ConvertComparisonValue(string value, Analysis.BoundType source, Analysis.BoundType target) =>
        _typeAnalysis is { } analysis ? ConvertContainerValue(value, source, target, analysis, depth: 0) : null;

    private static string? ConvertContainerValue(
        string value,
        Analysis.BoundType source,
        Analysis.BoundType target,
        Analysis.ModuleAnalysis analysis,
        int depth,
        Dictionary<string, Recursion>? converting = null)
    {
        if (Analysis.ModuleAnalysis.SameType(source, target) || SameHostType(source, target))
            return value;
        converting ??= new Dictionary<string, Recursion>(StringComparer.Ordinal);
        var pair = Analysis.Binding.ConversionLattice.Key(source) + " at " + Analysis.Binding.ConversionLattice.Key(target);
        if (converting.TryGetValue(pair, out var again))
        {
            again.Used = true;
            return $"{again.Name}[0]({value})";
        }
        var recursion = new Recursion($"__convert{converting.Count}");
        converting[pair] = recursion;
        try
        {
            var layer = ConvertContainerLayer(value, source, target, analysis, depth, converting);
            if (!recursion.Used || layer is null)
                return layer;
            var parameter = recursion.Name + "_value";
            var body = ConvertContainerLayer(parameter, source, target, analysis, depth, converting)!;
            var from = CommonEmitter.ResolveType(source);
            var function = $"{EmittedFrameworkTypeNames.Func}<{from}, {CommonEmitter.ResolveType(target)}>";
            return $"(({EmittedFrameworkTypeNames.Func}<{function}[], {function}>)(({function}[] {recursion.Name}) => "
                + $"{recursion.Name}[0] = ({from} {parameter}) => {body}))(new {function}[1])({value})";
        }
        finally
        {
            converting.Remove(pair);
        }
    }

    private sealed class Recursion(string name)
    {
        public string Name { get; } = name;

        public bool Used { get; set; }
    }

    private static string? ConvertContainerLayer(
        string value,
        Analysis.BoundType source,
        Analysis.BoundType target,
        Analysis.ModuleAnalysis analysis,
        int depth,
        Dictionary<string, Recursion> converting)
    {
        var sourceResolution = analysis.ResolveBaseType(source);
        var targetResolution = analysis.ResolveBaseType(target);
        var sourceBase = sourceResolution?.Base;
        var targetBase = targetResolution?.Base;
        if ((depth > 0 || IsContainerType(sourceBase)) && TypeUnionAt(target) is { } at
            && Analysis.Binding.ConversionLattice.ElementCase(source, target, analysis) is { } caseType
            && ConvertContainerValue(value, source, caseType, analysis, depth, converting) is { } entered)
        {
            return LandUpThePath($"new {CommonEmitter.SpellBoundType(at.Union, BoundTypeNamespace)}({entered})", targetResolution!);
        }
        if (!IsContainerType(sourceBase) && !IsContainerType(targetBase)
            && sourceResolution is not null && targetResolution is not null
            && ThroughAliases(value, sourceResolution, targetResolution) is { } aliased)
        {
            return aliased;
        }
        if (!IsContainerType(sourceBase) && !IsContainerType(targetBase)
            && Analysis.Binding.ConversionLattice.Spelled(source, target, analysis) is { } conversion)
        {
            var converted = UnwrapAlias(value, conversion.SourceUnwrapHops);
            if (sourceBase is not null && targetBase is not null
                && NumericPayloadConversion(converted, sourceBase, targetBase) is { } widened)
                converted = widened;
            foreach (var landing in conversion.TargetLandings)
                converted = LandAt(landing, converted);
            if (depth > 0 && Analysis.TraitConformance.Declares(source, target, analysis))
                return $"(({CommonEmitter.SpellBoundType(target, BoundTypeNamespace)})({converted}))";
            return WidenedNumber(converted, sourceBase, targetBase, conversion.TargetLandings.Count);
        }
        if (!IsContainerType(sourceBase) && !IsContainerType(targetBase)
            && sourceResolution is { AliasHops: > 0 } && sourceBase is not null
            && Analysis.Binding.ConversionLattice.Spelled(sourceBase, target, analysis) is { TargetLandings.Count: 0 })
        {
            return WidenedNumber(UnwrapAlias(value, sourceResolution.AliasHops), sourceBase, targetBase, 0);
        }
        if (sourceBase is not null && targetBase is not null
            && Analysis.Binding.ConversionLattice.IsGenericInstancePair(sourceBase, targetBase, analysis))
        {
            if (sourceResolution!.AliasHops == 0 && targetResolution!.AliasHops == 0)
                return RebuildInstance(value, sourceBase, targetBase, analysis, depth, converting);
            return ConvertContainerValue(UnwrapAlias(value, sourceResolution.AliasHops), sourceBase, targetBase, analysis, depth, converting)
                is { } rebuilt
                ? LandUpThePath(rebuilt, targetResolution!)
                : null;
        }
        if (sourceBase?.Identity is not Analysis.BoundTypeIdentity.BuiltIn { Name: var sourceName }
            || targetBase?.Identity is not Analysis.BoundTypeIdentity.BuiltIn { Name: var targetName }
            || sourceName != targetName
            || sourceBase.TypeArguments.Count != targetBase.TypeArguments.Count)
        {
            return null;
        }
        if (sourceResolution!.AliasHops > 0 || targetResolution!.AliasHops > 0)
        {
            if (ConvertContainerValue(UnwrapAlias(value, sourceResolution.AliasHops), sourceBase, targetBase, analysis, depth, converting)
                is not { } inner)
            {
                return null;
            }
            return LandUpThePath(inner, targetResolution!);
        }
        var item = $"__compare{depth}";
        if (sourceName == "List" && sourceBase.TypeArguments is [var sourceElement]
            && targetBase.TypeArguments is [var targetElement]
            && ConvertContainerValue(item, sourceElement, targetElement, analysis, depth + 1, converting) is { } element)
        {
            var from = CommonEmitter.ResolveType(sourceElement);
            var to = CommonEmitter.ResolveType(targetElement);
            return $"{EmittedTypeNames.TrulicList}.From<{to}>(({value}).Select<{from}, {to}>(({from} {item}) => {element}))";
        }
        if (sourceName == "Option" && sourceBase.TypeArguments is [var sourcePayload]
            && targetBase.TypeArguments is [var targetPayload]
            && (EnterPayloadCase(item, sourcePayload, targetPayload, analysis, depth, converting)
                ?? ConvertContainerValue(item, sourcePayload, targetPayload, analysis, depth + 1, converting)) is { } payload)
        {
            return $"({value}).Map<{CommonEmitter.ResolveType(targetPayload)}>(({CommonEmitter.ResolveType(sourcePayload)} {item}) => {payload})";
        }
        if (sourceName == "Map"
            && sourceBase.TypeArguments is [var sourceKey, var sourceValue]
            && targetBase.TypeArguments is [var targetKey, var targetValue]
            && ConvertContainerValue($"{item}.Key", sourceKey, targetKey, analysis, depth + 1, converting) is { } key
            && ConvertContainerValue($"{item}.Value", sourceValue, targetValue, analysis, depth + 1, converting) is { } mapped)
        {
            var to = $"({CommonEmitter.ResolveType(targetKey)}, {CommonEmitter.ResolveType(targetValue)})";
            var entry = $"{EmittedFrameworkTypeNames.KeyValuePair}<{CommonEmitter.ResolveType(sourceKey)}, {CommonEmitter.ResolveType(sourceValue)}>";
            return $"{EmittedTypeNames.TrulicMap}.Of<"
                + $"{CommonEmitter.SpellBoundType(targetKey, BoundTypeNamespace)}, "
                + $"{CommonEmitter.SpellBoundType(targetValue, BoundTypeNamespace)}>("
                + $"({value}).Select<{entry}, {to}>(({entry} {item}) => ({key}, {mapped})).ToArray<{to}>())";
        }
        if (sourceName == "Result"
            && sourceBase.TypeArguments is [var sourceSuccess, var sourceError]
            && targetBase.TypeArguments is [var targetSuccess, var targetError]
            && ConvertContainerValue(item, sourceSuccess, targetSuccess, analysis, depth + 1, converting) is { } success
            && ConvertContainerValue(item, sourceError, targetError, analysis, depth + 1, converting) is { } error)
        {
            var arms = $"{CommonEmitter.ResolveType(targetSuccess)}, {CommonEmitter.ResolveType(targetError)}";
            return $"({value}).Match<{EmittedTypeNames.Result}<{arms}>>("
                + $"({CommonEmitter.ResolveType(sourceSuccess)} {item}) => {EmittedTypeNames.Result}.Ok<{arms}>({success}), "
                + $"({CommonEmitter.ResolveType(sourceError)} {item}) => {EmittedTypeNames.Result}.Error<{arms}>({error}))";
        }
        return null;
    }

    private static string? RebuildInstance(
        string value,
        Analysis.BoundType source,
        Analysis.BoundType target,
        Analysis.ModuleAnalysis analysis,
        int depth,
        Dictionary<string, Recursion> converting)
    {
        var held = $"__instance{depth}";
        var from = CommonEmitter.SpellBoundType(source, BoundTypeNamespace);
        var to = CommonEmitter.SpellBoundType(target, BoundTypeNamespace);
        string? Fields(string receiver, IReadOnlyList<FieldDecl> fields, Func<FieldDecl, Analysis.BoundType, Analysis.BoundType?> typeAt, bool named)
        {
            var parts = new List<string>(fields.Count);
            foreach (var field in fields)
            {
                if (typeAt(field, source) is not { } from
                    || typeAt(field, target) is not { } at
                    || ConvertContainerValue($"{receiver}.{field.Name}", from, at, analysis, depth + 1, converting) is not { } part)
                    return null;
                parts.Add(named ? $"{field.Name}: {part}" : part);
            }
            return string.Join(", ", parts);
        }
        var declaration = analysis.DeclarationOf(target)?.Declaration;
        if (declaration is ShapeDecl or EntityDecl)
        {
            var recordFields = declaration is ShapeDecl shape ? shape.Fields : ((EntityDecl)declaration).Fields;
            var fields = Fields(held, recordFields, (field, instance) => analysis.MemberTypeOf(instance, field.Name), named: true);
            return fields is null ? null : $"(({value}) switch {{ {from} {held} => new {to}({fields}) }})";
        }
        if (declaration is not UnionDecl union)
            return null;
        string? Payload(string receiver, UnionVariant variant) =>
            Fields(receiver, variant.Fields, (field, instance) => analysis.BindType(field.Type) is { } declared
                ? analysis.Instantiated(declared, instance) : null, named: false);
        if (union.TypeCases.Count > 0)
        {
            var chain = $"throw new {EmittedFrameworkTypeNames.InvalidOperationException}()";
            for (var i = union.Variants.Count - 1; i >= 0; i--)
            {
                var variant = union.Variants[i];
                var record = $"{from}.{TypeEmitter.InlineVariantsHolder}.{variant.Name}";
                var item = $"__variant{depth}_{i}";
                if (variant.Fields.Count == 0)
                {
                    chain = $"{held}.TryGet(out {record} _) ? {to}.{variant.Name} : {chain}";
                    continue;
                }
                if (Payload(item, variant) is not { } payload)
                    return null;
                chain = $"{held}.TryGet(out {record} {item}) ? {to}.{variant.Name}({payload}) : {chain}";
            }
            for (var i = union.TypeCases.Count - 1; i >= 0; i--)
            {
                var item = $"__case{depth}_{i}";
                if (analysis.BindType(union.TypeCases[i]) is not { } declared
                    || analysis.Instantiated(declared, source) is not { } fromCase
                    || analysis.Instantiated(declared, target) is not { } toCase
                    || ConvertContainerValue(item, fromCase, toCase, analysis, depth + 1, converting) is not { } entered)
                    return null;
                chain = $"{held}.TryGet(out {CommonEmitter.SpellBoundType(fromCase, BoundTypeNamespace)} {item}) ? new {to}({entered}) : {chain}";
            }
            return $"(({value}) switch {{ {from} {held} => {chain} }})";
        }
        var arms = new List<string>(union.Variants.Count + 1);
        foreach (var variant in union.Variants)
        {
            var record = $"{from}.{TypeEmitter.InlineVariantsHolder}.{variant.Name}";
            if (variant.Fields.Count == 0)
            {
                arms.Add($"{record} => {to}.{variant.Name}");
                continue;
            }
            if (Payload(held, variant) is not { } payload)
                return null;
            arms.Add($"{record} {held} => {to}.{variant.Name}({payload})");
        }
        arms.Add($"_ => throw new {EmittedFrameworkTypeNames.InvalidOperationException}()");
        return $"(({value}) switch {{ {string.Join(", ", arms)} }})";
    }

    private static string? EnterPayloadCase(
        string item,
        Analysis.BoundType source,
        Analysis.BoundType target,
        Analysis.ModuleAnalysis analysis,
        int depth,
        Dictionary<string, Recursion> converting) =>
        depth == 0
        && Analysis.Binding.ConversionLattice.PayloadConvertsWhole(source, analysis)
        && TypeUnionAt(target) is { } at
        && Analysis.Binding.ConversionLattice.PayloadCase(source, target, analysis) is { } caseType
        && ConvertContainerValue(item, source, caseType, analysis, depth + 1, converting) is { } entered
            ? $"new {CommonEmitter.SpellBoundType(at.Union, BoundTypeNamespace)}({entered})"
            : null;

    private static Analysis.BoundType? ComparisonListType(AstNode side, AstNode other)
    {
        if (_typeAnalysis is not { } analysis)
            return null;
        if (!IsListBuilder(other))
            return EqualityTarget(other, analysis);
        if (IsConstantBuilder(side) && IsConstantBuilder(other))
            return Analysis.Binding.ConstantListJoin.Join(side, other, SourceTypeOf, analysis);
        var sideType = SourceTypeOf(side);
        var otherType = SourceTypeOf(other);
        var sideDeclared = sideType is not null && !IsConstantBuilder(side);
        var otherDeclared = otherType is not null && !IsConstantBuilder(other);
        if (sideDeclared != otherDeclared)
            return sideDeclared ? sideType : otherType;
        if (sideType is null || otherType is null)
            return sideType ?? otherType;
        return Analysis.ModuleAnalysis.SameType(sideType, otherType) ? sideType : null;
    }

    private static bool IsConstantBuilder(AstNode node) => node switch
    {
        ListExpr list => list.Elements.All(IsConstantElement),
        CallExpr call when IsListRepeat(call) => IsConstantElement(call.Arguments[0]),
        IfExpr conditional => IsConstantBuilder(conditional.ThenBranch) && IsConstantBuilder(conditional.ElseBranch),
        MatchExpr match => match.Arms.All(arm => IsConstantBuilder(arm.Body)),
        ExprStatement statement => IsConstantBuilder(statement.Expression),
        _ => false,
    };

    private static bool IsConstantElement(AstNode node) =>
        IsUntypedNone(node)
        || Analysis.NumericNarrowingAnalyzer.IsConstant(node)
        || node is SomeExpr some && IsConstantElement(some.Value)
        || IsListBuilder(node) && IsConstantBuilder(node);

    private static string EmitSome(SomeExpr some) =>
        _typeAnalysis is { } tableAnalysis
        && (tableAnalysis.Typed.SlotAt(some) ?? tableAnalysis.Typed.TypeOf(some)) is { } tableType
        && EmitSomeAt(some, tableType, tableAnalysis) is { } tabled
            ? tabled
            : _typeAnalysis is { } analysis
              && _expressionTypes is { } expressionTypes
              && expressionTypes.TryGetValue(
                  new Analysis.Binding.ExpressionTypes.ExpressionSite(some.Location, some.End), out var type)
              && EmitSomeAt(some, type, analysis) is { } typed
                ? typed
                : $"{EmittedTypeNames.Option}.Some{TypeArgumentOf(some.Value)}({Emit(some.Value)})";

    private static string TypeArgumentOf(AstNode node) =>
        EmittedTypeOf(node) is var type && type != UntypedFragment ? $"<{type}>" : "";

    private static string? EmitSomeAt(
        SomeExpr some, Analysis.BoundType optionType, Analysis.ModuleAnalysis analysis)
    {
        if (analysis.ResolveBaseType(optionType) is not
            {
                Base:
                {
                    Identity: Analysis.BoundTypeIdentity.BuiltIn { Name: "Option" },
                    TypeArguments: [var element],
                },
            } resolved)
        {
            return null;
        }
        var payload = some.Value is SomeExpr inner && EmitSomeAt(inner, element, analysis) is { } nested
            ? nested
            : Analysis.Binding.WholeNumberConstants.Fold(some.Value) is not null
                ? EmitCoerced(some.Value, element, typeUntypedNone: true)
            : SourceTypeOf(some.Value) is { } payloadType
              && NumericPayloadConversion("", payloadType, element) is not null
                ? NumericPayloadConversion(Emit(some.Value), payloadType, element)!
                : EmitCoerced(some.Value, element, typeUntypedNone: true);
        return LandUpThePath(
            $"{EmittedTypeNames.Option}.Some<{CommonEmitter.SpellBoundType(element, BoundTypeNamespace)}>({payload})",
            resolved);
    }

    private static Analysis.BoundType? EqualityTarget(AstNode other, Analysis.ModuleAnalysis analysis) =>
        other is SomeExpr { Value: var constant } && Analysis.NumericNarrowingAnalyzer.IsConstant(constant)
            ? null
            : SourceTypeOf(other)
              ?? UnwrappedAliasType(other, analysis)
              ?? (other is SomeExpr { Value: var payload } && SourceTypeOf(payload) is { } payloadType
                  ? analysis.BuiltInType("Option", [payloadType], other.Location)
                  : null);

    private static Analysis.BoundType? UnwrappedAliasType(AstNode node, Analysis.ModuleAnalysis analysis)
    {
        var hops = 0;
        while (node is MemberAccessExpr { MemberName: "Value" } access && SourceTypeOf(node) is null)
        {
            node = access.Object;
            hops++;
        }
        return hops > 0
            && SourceTypeOf(node) is { } alias
            && analysis.ResolveBaseType(alias) is { AliasPath: var path }
            && hops < path.Count
                ? path[hops]
                : null;
    }

    private static string? WideDecimalConstant(AstNode value, string? width)
    {
        if (width is not "Decimal" || Analysis.Binding.WholeNumberConstants.IsArithmetic(value))
            return null;
        var (negated, operand) = value is UnaryExpr { Operator: "-", Operand: var inner }
            ? (true, inner)
            : (false, value);
        if ((negated ? PastLong(operand) : PastUlong(operand)) is not { } wide)
            return null;
        var constant = EmitNumericLiteralForTarget(width, wide);
        return negated ? $"checked(-({constant}))" : constant;
    }

    private static LiteralExpr? PastLong(AstNode node) =>
        node is LiteralExpr { Kind: LiteralKind.Integer, RawValue: var raw } literal
        && !(ulong.TryParse(raw, out var magnitude) && magnitude <= 9223372036854775808UL)
            ? literal
            : null;

    private static LiteralExpr? PastUlong(AstNode node) =>
        node is LiteralExpr { Kind: LiteralKind.Integer, RawValue: var raw } literal
        && !ulong.TryParse(raw, out _)
            ? literal
            : null;

    private static string EmitNumericLiteralForTarget(string trulicType, LiteralExpr lit) =>
        trulicType == "Rational"
            ? $"global::Trulic.Runtime.Rational.ParseExact(\"{lit.RawValue}\")"
            : string.Equals(trulicType, "Decimal", System.StringComparison.Ordinal)
            ? $"global::Trulic.Runtime.Rational.ParseExact(\"{lit.RawValue}\").ToDecimalExact()"
            : EmitLiteral(lit);

    private static string ScalarRead(Analysis.BoundType? type, string emitted) =>
        _typeAnalysis is { } analysis && type is not null
        && analysis.ResolveBaseType(type) is
            { AliasHops: > 0 and var hops, Base: { Identity: Analysis.BoundTypeIdentity.BuiltIn, TypeArguments.Count: 0 } }
            ? UnwrapAlias(emitted, hops)
            : emitted;

    private static string EmitUnary(UnaryExpr un)
    {
        if (un.Operator == "-" && LongMinimumOf(un.Operand) is { } minimum)
            return minimum;
        var operand = ScalarRead(OperandType(un.Operand), Emit(un.Operand));
        var op = CommonEmitter.MapOperator(un.Operator);
        if (un.Operator == "-")
            return EmittedTypeOf(un) == EmittedTypeNames.Rational
                ? $"-((global::Trulic.Runtime.Rational)({operand}))"
                : $"checked(-({operand}))";
        return $"{op}({operand})";
    }

    private static string? LongMinimumOf(AstNode operand) =>
        Analysis.Binding.WholeNumberConstants.TryLiteral(operand, out var magnitude)
        && magnitude == (System.Numerics.BigInteger.One << 63)
            ? "long.MinValue"
            : null;

    private static string EmitPatternOver(
        AstNode pattern, AstNode? subject, Analysis.BoundType? recordedSubjectType = null)
    {
        if (subject is null)
            return EmitPattern(pattern);
        var subjectType = recordedSubjectType ?? PatternSubjectTypeOf(subject);
        if (EmitNumericPattern(pattern, subjectType) is { } numeric) return numeric;
        var width = subjectType is { } recorded && _typeAnalysis is { } analysis
                    && analysis.ResolveBaseType(recorded)?.Base.Identity is
                        Analysis.BoundTypeIdentity.BuiltIn { Name: var name }
            ? name
            : ScalarWidthOf(subject);
        var comparison = ComparisonPatterns.AsLeadingOperatorPattern(pattern);
        var operand = comparison?.Operand ?? pattern;
        var spelled = operand is UnaryExpr { Operator: "-", Operand: var negated }
            && LongMinimumOf(negated) is { } minimum
                ? minimum
                : WideDecimalConstant(operand, width);
        return comparison is { } leading
            ? $"{leading.Operator} {spelled ?? EmitPattern(leading.Operand, subjectType)}"
            : spelled ?? EmitPattern(pattern, subjectType);
    }

    private static string? ScalarWidthOf(AstNode value) =>
        SourceTypeOf(value) is { } bound
        && _typeAnalysis is { } analysis
        && analysis.ResolveBaseType(bound)?.Base.Identity is Analysis.BoundTypeIdentity.BuiltIn { Name: var name }
            ? name
            : null;

    internal enum MemberLoweringRoute
    {
        Native,
        Materialized,
        Sequence,
        Scalar,
        Option,
        Case,
        Split,
        Slice,
        StartsWith,
        EndsWith,
        Trim,
        Replace,
        Join,
        EqualsIgnoringCase,
        Flatten,
    }

    internal enum MemberContractOwner
    {
        CollectionOperation,
        IntrinsicSignature,
        Other,
    }

    internal sealed record MemberLowering(
        string Suffix,
        string? HostMember,
        MemberLoweringRoute Route,
        MemberContractOwner ContractOwner);

    private static readonly MemberLowering[] MemberLowerings =
    [
        new(".add", ".Add", MemberLoweringRoute.Native, MemberContractOwner.CollectionOperation),
        new(".contains", ".Contains", MemberLoweringRoute.Native, MemberContractOwner.Other),
        new(".containsKey", ".ContainsKey", MemberLoweringRoute.Native, MemberContractOwner.Other),
        new(".get", ".Get", MemberLoweringRoute.Native, MemberContractOwner.Other),
        new(".set", ".Set", MemberLoweringRoute.Native, MemberContractOwner.CollectionOperation),
        new(".remove", ".Remove", MemberLoweringRoute.Native, MemberContractOwner.IntrinsicSignature),
        new(".Distinct", ".Distinct", MemberLoweringRoute.Native, MemberContractOwner.CollectionOperation),
        new(".map", ".Select", MemberLoweringRoute.Materialized, MemberContractOwner.CollectionOperation),
        new(".filter", ".Where", MemberLoweringRoute.Materialized, MemberContractOwner.CollectionOperation),
        new(".sort", ".TrulicSortBy", MemberLoweringRoute.Materialized, MemberContractOwner.CollectionOperation),
        new(".take", "Take", MemberLoweringRoute.Sequence, MemberContractOwner.CollectionOperation),
        new(".drop", "Drop", MemberLoweringRoute.Sequence, MemberContractOwner.CollectionOperation),
        new(".Reverse", "Reverse", MemberLoweringRoute.Sequence, MemberContractOwner.CollectionOperation),
        new(".Keys", ".TrulicKeys", MemberLoweringRoute.Materialized, MemberContractOwner.CollectionOperation),
        new(".Values", ".TrulicValues", MemberLoweringRoute.Materialized, MemberContractOwner.CollectionOperation),
        new(".fold", ".Aggregate", MemberLoweringRoute.Scalar, MemberContractOwner.CollectionOperation),
        new(".reduce", ".Aggregate", MemberLoweringRoute.Scalar, MemberContractOwner.CollectionOperation),
        new(".any", ".Any", MemberLoweringRoute.Scalar, MemberContractOwner.CollectionOperation),
        new(".exists", ".Any", MemberLoweringRoute.Scalar, MemberContractOwner.CollectionOperation),
        new(".some", ".Any", MemberLoweringRoute.Scalar, MemberContractOwner.CollectionOperation),
        new(".all", ".All", MemberLoweringRoute.Scalar, MemberContractOwner.CollectionOperation),
        new(".forall", ".All", MemberLoweringRoute.Scalar, MemberContractOwner.CollectionOperation),
        new(".every", ".All", MemberLoweringRoute.Scalar, MemberContractOwner.CollectionOperation),
        new(".sum", ".TrulicSum", MemberLoweringRoute.Scalar, MemberContractOwner.CollectionOperation),
        new(".count", ".TrulicCount", MemberLoweringRoute.Scalar, MemberContractOwner.CollectionOperation),
        new(".min", ".TrulicMinBy", MemberLoweringRoute.Scalar, MemberContractOwner.CollectionOperation),
        new(".max", ".TrulicMaxBy", MemberLoweringRoute.Scalar, MemberContractOwner.CollectionOperation),
        new(".Head", ".First", MemberLoweringRoute.Option, MemberContractOwner.IntrinsicSignature),
        new(".FirstOrNone", ".First", MemberLoweringRoute.Option, MemberContractOwner.IntrinsicSignature),
        new(".Last", ".Last", MemberLoweringRoute.Option, MemberContractOwner.IntrinsicSignature),
        new(".toDecimalExact", ".ToDecimalExact", MemberLoweringRoute.Native, MemberContractOwner.IntrinsicSignature),
        new(".toIntegerExact", ".ToIntegerExact", MemberLoweringRoute.Native, MemberContractOwner.IntrinsicSignature),
        new(".mod", ".ModInteger", MemberLoweringRoute.Native, MemberContractOwner.IntrinsicSignature),
        new(".rem", ".RemInteger", MemberLoweringRoute.Native, MemberContractOwner.IntrinsicSignature),
        new(".toLower", "ToLower", MemberLoweringRoute.Case, MemberContractOwner.Other),
        new(".toUpper", "ToUpper", MemberLoweringRoute.Case, MemberContractOwner.Other),
        new(".split", null, MemberLoweringRoute.Split, MemberContractOwner.CollectionOperation),
        new(".slice", null, MemberLoweringRoute.Slice, MemberContractOwner.IntrinsicSignature),
        new(".startsWith", null, MemberLoweringRoute.StartsWith, MemberContractOwner.IntrinsicSignature),
        new(".endsWith", null, MemberLoweringRoute.EndsWith, MemberContractOwner.IntrinsicSignature),
        new(".Trim", null, MemberLoweringRoute.Trim, MemberContractOwner.IntrinsicSignature),
        new(".replace", null, MemberLoweringRoute.Replace, MemberContractOwner.IntrinsicSignature),
        new(".join", null, MemberLoweringRoute.Join, MemberContractOwner.IntrinsicSignature),
        new(".equalsIgnoringCase", null, MemberLoweringRoute.EqualsIgnoringCase, MemberContractOwner.IntrinsicSignature),
        new(".Flatten", null, MemberLoweringRoute.Flatten, MemberContractOwner.IntrinsicSignature),
    ];

    private sealed record IntrinsicConstructor(
        int? Arity, Func<IReadOnlyList<string>, string> Lower, string? Denotes = null);

    private static readonly Dictionary<(string Head, string Member), IntrinsicConstructor> IntrinsicConstructors = new()
    {
        [("List", "Repeat")] = new(2, args => $"{EmittedTypeNames.TrulicList}.Repeat({args[0]}, {args[1]})"),
        [("Bytes", "FromHex")] = new(
            null, args => $"{EmittedTypeNames.TrulicBytes}.FromHex({SoleArgument(args)})", "Bytes"),
        [("Bytes", "FromString")] = new(
            null, args => $"{EmittedTypeNames.TrulicBytes}.FromUtf8({SoleArgument(args)})", "Bytes"),
        [("Zone", "FixedOffset")] = new(
            2, args => $"{EmittedTypeNames.Zone}.FixedOffset({args[0]}, {args[1]})", "Zone"),
        [("Zone", "Of")] = new(1, args => $"{EmittedTypeNames.Zone}.Named({args[0]})", "Zone"),
        [("CalendarDuration", "Of")] = new(
            3, args => $"{EmittedTypeNames.CalendarDuration}.Of({args[0]}, {args[1]}, {args[2]})", "CalendarDuration"),
        [("CalendarDuration", "Years")] = new(
            1, args => $"{EmittedTypeNames.CalendarDuration}.OfYears({args[0]})", "CalendarDuration"),
        [("CalendarDuration", "Months")] = new(
            1, args => $"{EmittedTypeNames.CalendarDuration}.OfMonths({args[0]})", "CalendarDuration"),
        [("CalendarDuration", "Days")] = new(
            1, args => $"{EmittedTypeNames.CalendarDuration}.OfDays({args[0]})", "CalendarDuration"),
    };

    private static string SoleArgument(IReadOnlyList<string> args) => args.Count == 1 ? args[0] : "";

    internal static IReadOnlyCollection<(string Head, string Member)> IntrinsicConstructorNames { get; } =
        new ReadOnlyCollection<(string, string)>([.. IntrinsicConstructors.Keys]);

    private static readonly Dictionary<(string Head, string Member), string> IntrinsicValues = new()
    {
        [("Bytes", "Empty")] = "Bytes",
        [("Uuid", "Empty")] = "Uuid",
    };

    internal static string? IntrinsicValueDenotes(string head, string member) =>
        IntrinsicValues.TryGetValue((head, member), out var denotes) ? denotes : null;

    internal static IReadOnlyCollection<(string Head, string Member)> IntrinsicValueNames { get; } =
        new ReadOnlyCollection<(string, string)>([.. IntrinsicValues.Keys]);

    internal static string? IntrinsicConstructorDenotes(string head, string member, int arguments) =>
        IntrinsicConstructors.TryGetValue((head, member), out var constructor)
        && (constructor.Arity is null || constructor.Arity == arguments)
            ? constructor.Denotes
            : null;

    private static IntrinsicConstructor? IntrinsicConstructorFor(CallExpr call) =>
        call.Target is QualifiedIdentifierExpr { Parts.Count: 2 } target
        && IntrinsicConstructors.TryGetValue((target.Parts[0], target.Parts[1]), out var constructor)
        && HeadIsTheBuiltIn(target)
        && (constructor.Arity is null || constructor.Arity == call.Arguments.Count)
            ? constructor
            : null;

    private static readonly HashSet<string> IntrinsicMethodNames = new(
        MemberLowerings.Select(lowering => lowering.Suffix.TrimStart('.'))
            .Concat(new[] { "Length", "Text" })
            .Concat(Analysis.TemporalMembers.CallNames),
        StringComparer.Ordinal);

    internal static IReadOnlyCollection<string> LoweredMethodNames { get; } =
        new ReadOnlyCollection<string>([.. IntrinsicMethodNames]);

    internal static IReadOnlyCollection<string> CollectionContractMethodNames { get; } =
        CollectionContractMethodNamesFor(MemberLowerings);

    internal static IReadOnlyCollection<string> CollectionContractMethodNamesFor(
        IEnumerable<MemberLowering> lowerings) =>
        new ReadOnlyCollection<string>(lowerings
            .Where(RequiresCollectionContract)
            .Select(lowering => lowering.Suffix.TrimStart('.'))
            .ToList());

    private static bool RequiresCollectionContract(MemberLowering lowering) =>
        lowering.ContractOwner == MemberContractOwner.CollectionOperation
        || lowering.Route is MemberLoweringRoute.Materialized
            or MemberLoweringRoute.Sequence
            or MemberLoweringRoute.Scalar
            or MemberLoweringRoute.Split;

    private static bool IsIntrinsicallyLowered(CallExpr call) =>
        IntrinsicConstructorFor(call) is not null
        || LiteralSpellingOf(call) is not null
        || call.Target switch
        {
            QualifiedIdentifierExpr { Parts.Count: >= 2 } dotted
                => IntrinsicMethodNames.Contains(dotted.Parts[dotted.Parts.Count - 1]),
            MemberAccessExpr member => IntrinsicMethodNames.Contains(member.MemberName),
            _ => false,
        };

    private readonly record struct IntrinsicCallSlots(
        string? FoldSeedWidth, Analysis.BoundType? ResultSlot);

    private static string EmitCall(CallExpr call, IntrinsicCallSlots slots = default)
    {
        if (HoistedTextOf(call) is { } hoisted)
            return hoisted;
        slots = slots with { FoldSeedWidth = BoundFoldWidth(call) ?? slots.FoldSeedWidth };
        if (IntrinsicConstructorFor(call) is { } intrinsic)
        {
            if (IsListRepeat(call)
                && ListElementOf(_typeAnalysis?.Typed.TypeOf(call)) is { } item)
            {
                return $"{EmittedTypeNames.TrulicList}.Repeat<{CommonEmitter.SpellBoundType(item, BoundTypeNamespace)}>("
                    + $"{Emit(call.Arguments[0])}, {Emit(call.Arguments[1])})";
            }
            return intrinsic.Lower([.. call.Arguments.Select(Emit)]);
        }

        if (LiteralSpellingOf(call) is { } spelling
            && CommonEmitter.EmitStringLiteralScalar(
                spelling.TypeName, EmitLiteral(spelling.Literal)) is { } literalValue)
        {
            return literalValue;
        }

        if (BytesShapeOf(call) is { } bytesShape
            && EmitCallReceiver(call.Target) is { } bytesReceiver)
        {
            return FormatTemporal(
                bytesShape,
                bytesReceiver,
                call.Arguments.Count == 1 ? Emit(call.Arguments[0]) : null);
        }

        if (IntrinsicOperationOf(call) is { } operation
            && IntrinsicReceiverOf(call.Target) is { } intrinsicReceiver)
        {
            var emittedReceiver = call.Target is QualifiedIdentifierExpr { Parts.Count: > 2 } qualifiedReceiver
                ? EmitPath(qualifiedReceiver, qualifiedReceiver.Parts.Count - 1)
                : null;
            return EmitIntrinsicOperation(operation, call, intrinsicReceiver, call.Arguments, slots, emittedReceiver);
        }

        if (TemporalShapeOf(call, 0) is { } projectionShape
            && EmitCallReceiver(call.Target, unwrapAliases: true) is { } projectionReceiver)
        {
            return FormatTemporal(
                projectionShape, projectionReceiver, EmitResolvedReceiver(call.Arguments[0]));
        }

        var memberName = call.Target switch
        {
            MemberAccessExpr member => member.MemberName,
            QualifiedIdentifierExpr path => path.Parts[^1],
            _ => null,
        };
        var valueMember = memberName is not null && Analysis.IntrinsicMemberCalls.ZeroArgument(memberName);
        var target = memberName is not null
            && !valueMember
            && Analysis.IntrinsicMemberCalls.IsReserved(memberName)
            && EmitCallReceiver(call.Target, unwrapAliases: true) is { } memberReceiver
                ? $"{memberReceiver}.{CommonEmitter.EscapeCSharpIdentifier(memberName)}"
                : EmitCallTarget(call.Target);
        if (_aliasCalls is { } aliasCalls
            && aliasCalls.TryGetValue(
                new Analysis.Binding.ExpressionTypes.ExpressionSite(call.Location, call.End),
                out var aliasCall))
        {
            var aliasArgs = string.Join(", ", call.Arguments.Select(
                argument => EmitCoerced(argument, aliasCall.ParameterType)));
            return EmitAliasCall(call, aliasCall.AliasType, aliasArgs);
        }
        if (call.Target is IdentifierExpr or QualifiedIdentifierExpr
            && GenericUnionSpelling(call.Target, call) is { } instance)
            target = $"{instance}.{memberName ?? ((IdentifierExpr)call.Target).Name}";
        string? emittedArgs = null;
        string Args() => emittedArgs ??= IntrinsicReceiverOf(call.Target) is { } argumentReceiver
            ? EmitMemberArguments(argumentReceiver, target[(target.LastIndexOf('.') + 1)..], call.Arguments, slots)
            : string.Join(", ", call.Arguments.Select(EmitArgument));

        if (TypedIntrinsicName(call.Target) is { } typed && !LoweredBeforeTheirSignature.Contains(typed))
            return EmitDeclaredCall(call, target, Args);

        if (!valueMember
            && TryEmitMemberIntrinsic(target, Args, call.Arguments, slots,
                IntrinsicTypesOf(call, null, call.Arguments)) is { } memberIntrinsic)
            return memberIntrinsic;

        return EmitDeclaredCall(call, target, Args);
    }

    private static string? TryEmitMemberIntrinsic(
        string target,
        Func<string> emitArgs,
        IReadOnlyList<AstNode> arguments,
        IntrinsicCallSlots slots,
        IntrinsicTypes? types = null)
    {
        types ??= IntrinsicTypes.None;
        foreach (var lowering in MemberLowerings)
        {
            if (!target.EndsWith(lowering.Suffix)) continue;
            var obj = CallbackReceiver(
                lowering, target.Substring(0, target.Length - lowering.Suffix.Length), types.Receiver);
            var typeArguments = lowering.HostMember is null ? "" : types.ArgumentsOf(lowering.HostMember, arguments.Count);
            var args = lowering is { Route: MemberLoweringRoute.Scalar, HostMember: ".Aggregate" } ? "" : emitArgs();
            switch (lowering.Route)
            {
                case MemberLoweringRoute.Native:
                    return string.IsNullOrEmpty(args)
                        ? $"{obj}{lowering.HostMember}{typeArguments}()"
                        : $"{obj}{lowering.HostMember}{typeArguments}({args})";
                case MemberLoweringRoute.Materialized:
                {
                    var call = string.IsNullOrEmpty(args)
                        ? $"{obj}{lowering.HostMember}{typeArguments}()"
                        : $"{obj}{lowering.HostMember}{typeArguments}({args})";
                    var materialized = types.ResultElement is { } produced ? $"<{produced}>" : "";
                    return $"{EmittedTypeNames.TrulicList}.From{materialized}({call})";
                }
                case MemberLoweringRoute.Sequence:
                {
                    var sequence = types.Receiver is { Element: { } element, Text: false } ? $"<{element}>" : "";
                    return string.IsNullOrEmpty(args)
                        ? $"{EmittedTypeNames.TrulicSequence}.{lowering.HostMember}{sequence}({obj})"
                        : $"{EmittedTypeNames.TrulicSequence}.{lowering.HostMember}{sequence}({obj}, {args})";
                }
                case MemberLoweringRoute.Scalar:
                {
                    var scalarArgs = lowering.HostMember == ".Aggregate"
                        ? EmitAggregateArgs(arguments, slots, types)
                        : args;
                    return string.IsNullOrEmpty(scalarArgs)
                        ? $"{obj}{lowering.HostMember}{typeArguments}()"
                        : $"{obj}{lowering.HostMember}{typeArguments}({scalarArgs})";
                }
                case MemberLoweringRoute.Option:
                {
                    return EmitOptionWrapped(obj, lowering.HostMember!.TrimStart('.'), types.HostResultElement);
                }
                case MemberLoweringRoute.Case:
                    return $"{EmittedTypeNames.TrulicCase}.{lowering.HostMember}((string)({obj}), {args})";
                case MemberLoweringRoute.Split:
                    return $"{EmittedTypeNames.TrulicList}.From<string>(((string)({obj})).Split({args}))";
                case MemberLoweringRoute.Slice:
                    return $"{EmittedTypeNames.TrulicString}.Slice((string)({obj}), {args})";
                case MemberLoweringRoute.StartsWith:
                    return $"{EmittedTypeNames.TrulicString}.StartsWith((string)({obj}), {args})";
                case MemberLoweringRoute.EndsWith:
                    return $"{EmittedTypeNames.TrulicString}.EndsWith((string)({obj}), {args})";
                case MemberLoweringRoute.Trim:
                    return $"{EmittedTypeNames.TrulicString}.Trim((string)({obj}))";
                case MemberLoweringRoute.Replace:
                    return $"{EmittedTypeNames.TrulicString}.Replace((string)({obj}), {args})";
                case MemberLoweringRoute.Join:
                    return $"{EmittedTypeNames.TrulicString}.Join({obj}, {args})";
                case MemberLoweringRoute.EqualsIgnoringCase:
                    return $"{EmittedTypeNames.TrulicString}.EqualsIgnoringCase((string)({obj}), {args})";
                case MemberLoweringRoute.Flatten:
                    return types.ResultElement is { } flat
                        ? $"{EmittedTypeNames.TrulicList}.Flatten<{flat}>({obj})"
                        : $"{EmittedTypeNames.TrulicList}.Flatten({obj})";
                default:
                    throw new InvalidOperationException("Unknown intrinsic member lowering route.");
            }
        }

        return null;
    }

    private static string CallbackReceiver(MemberLowering lowering, string receiver, CollectionTypes types) =>
        Analysis.IntrinsicCallSignatures.CollectionOperation(lowering.Suffix.Substring(1)) is
            { CallbackKind: not Analysis.CollectionCallbackKind.None }
            ? types is { Element: { } element, Text: false }
                ? $"{EmittedTypeNames.TrulicSequence}.Elements<{element}>({receiver})"
                : $"{EmittedTypeNames.TrulicSequence}.Elements({receiver})"
            : receiver;

    private static AstNode? IntrinsicReceiverOf(AstNode target) => target switch
    {
        MemberAccessExpr member => member.Object,
        QualifiedIdentifierExpr { Parts.Count: 2 } path =>
            new IdentifierExpr(path.Parts[0], path.Location),
        QualifiedIdentifierExpr { Parts.Count: > 2 } path =>
            new QualifiedIdentifierExpr([.. path.Parts.Take(path.Parts.Count - 1)], path.Location),
        _ => null,
    };

    private static string EmitIntrinsicOperation(
        Analysis.IntrinsicOperations.Found operation,
        AstNode site,
        AstNode receiver,
        IReadOnlyList<AstNode> arguments,
        IntrinsicCallSlots slots = default,
        string? emittedReceiver = null)
    {
        if (!operation.HasCompletePlan)
            throw new InvalidOperationException(
                $"Intrinsic '{operation.Name}' has no complete conversion plan.");
        var value = UnwrapAlias(emittedReceiver ?? EmitReceiver(receiver), operation.AliasHops);
        var types = LandedElementTypes(
            operation.Name, arguments, slots,
            IntrinsicTypesOf(site, operation.Receiver?.Base ?? operation.CollectionReceiver?.Base, arguments));
        if (operation.Signature is null)
        {
            var target = value + "." + operation.Name;
            return TryEmitMemberIntrinsic(
                       target, () => EmitMemberArguments(receiver, operation.Name, arguments, slots), arguments,
                       slots, types)
                ?? throw new InvalidOperationException("Unknown collection operation.");
        }
        var args = arguments.Select((argument, index) =>
            EmitIntrinsicArgument(argument, operation.Conversions[index]!)).ToList();
        return operation.Name switch
        {
            "toDecimalExact" => $"((global::Trulic.Runtime.Rational)({value})).ToDecimalExact()",
            "toIntegerExact" => $"((global::Trulic.Runtime.Rational)({value})).ToIntegerExact()",
            "mod" => $"{EmittedTypeNames.TrulicMath}.ModInteger({value}, {args[0]})",
            "rem" => $"{EmittedTypeNames.TrulicMath}.RemInteger({value}, {args[0]})",
            "startsWith" => $"{EmittedTypeNames.TrulicString}.StartsWith({value}, {args[0]})",
            "endsWith" => $"{EmittedTypeNames.TrulicString}.EndsWith({value}, {args[0]})",
            "slice" => $"{EmittedTypeNames.TrulicString}.Slice({value}, {args[0]}, {args[1]})",
            "Trim" => $"{EmittedTypeNames.TrulicString}.Trim({value})",
            "replace" => $"{EmittedTypeNames.TrulicString}.Replace({value}, {args[0]}, {args[1]})",
            "equalsIgnoringCase" => $"{EmittedTypeNames.TrulicString}.EqualsIgnoringCase({value}, {args[0]})",
            "join" => $"{EmittedTypeNames.TrulicString}.Join({EmitTexts(value, operation.ElementAliasHops)}, {args[0]})",
            "Head" or "FirstOrNone" => EmitOptionWrapped(value, "First", types.HostResultElement),
            "Last" => EmitOptionWrapped(value, "Last", types.HostResultElement),
            "Distinct" => $"{value}.Distinct()",
            "remove" => $"{value}.Remove({args[0]})",
            "Flatten" => EmitFlatten(value, operation.ElementAliasHops, types.ResultElement),
            _ => throw new InvalidOperationException("Unknown intrinsic operation."),
        };
    }

    private static string EmitMemberArguments(
        AstNode receiver, string member, IReadOnlyList<AstNode> arguments, IntrinsicCallSlots slots = default) =>
        string.Join(", ", arguments.Select((argument, index) =>
            IsListBuilder(argument)
            && ElementArgumentSlot(receiver, member, index) is { } slot
            && EmitListAtSlot(argument, slot) is { } list
                ? list
                : GivesEveryElement(member, index) && EmitElementCallback(argument, slots.ResultSlot) is { } callback
                    ? callback
                    : TraitElementArgumentSlot(receiver, member, index) is { } trait
                        ? EmitCoerced(argument, trait)
                        : Emit(argument)));

    private static Analysis.BoundType? TraitElementArgumentSlot(AstNode receiver, string member, int index) =>
        _typeAnalysis is { } analysis
        && ElementArgumentSlot(receiver, member, index) is { } slot
        && Analysis.TraitConformance.TraitOf(slot, analysis) is not null
            ? slot
            : null;

    private static string? EmitElementCallback(AstNode argument, Analysis.BoundType? resultSlot)
    {
        if (EmitConstantCallback(argument, resultSlot) is { } constant)
            return constant;
        if (argument is LambdaExpr callback && LandedCallbackElement(callback, resultSlot) is { } element)
        {
            var body = callback.Body is ExprStatement { Expression: var inner } ? inner : callback.Body;
            var landed = EmitCoerced(body, element, typeUntypedNone: true);
            if (Analysis.Binding.ResultFlow.Branches(body))
            {
                landed = $"({CommonEmitter.SpellBoundType(element, BoundTypeNamespace)})({landed})";
            }
            return $"({LambdaParameter(callback)}) => " + landed;
        }
        return null;
    }

    private static Analysis.BoundType? LandedCallbackElement(LambdaExpr callback, Analysis.BoundType? resultSlot) =>
        ListElementOf(resultSlot) is { } element
        && (Analysis.NumericNarrowingAnalyzer.IsTargetTypedBody(callback.Body)
            || ListElementOf(element) is not null
            || IsOptionElement(element))
            ? element
            : null;

    private static IntrinsicTypes LandedElementTypes(
        string member, IReadOnlyList<AstNode> arguments, IntrinsicCallSlots slots, IntrinsicTypes types) =>
        LandedStoredElement(member, arguments, slots.ResultSlot) is { } element
            ? types with { ResultElement = CommonEmitter.ResolveType(element) }
            : types;

    private static Analysis.BoundType? LandedStoredElement(
        string member, IReadOnlyList<AstNode> arguments, Analysis.BoundType? resultSlot) =>
        _typeAnalysis is { } analysis
        && arguments.Count > 0
        && GivesEveryElement(member, arguments.Count - 1)
        && arguments[^1] is LambdaExpr callback
        && LandedCallbackElement(callback, resultSlot) is { } element
        && SourceTypeOf(callback.Body is ExprStatement { Expression: var body } ? body : callback.Body) is { } own
        && Analysis.Binding.ExpressionTypes.IsStoredContainer(own, analysis)
        && !Analysis.ModuleAnalysis.SameType(own, element)
            ? element
            : null;

    private static bool IsOptionElement(Analysis.BoundType element) =>
        _typeAnalysis is { } analysis
        && analysis.ResolveBaseType(element)?.Base.Identity is Analysis.BoundTypeIdentity.BuiltIn { Name: "Option" };

    private static bool GivesEveryElement(string member, int index) =>
        Analysis.IntrinsicCallSignatures.CollectionOperation(member) is
            { ResultKind: Analysis.CollectionResultKind.LambdaList, ResultArgumentIndex: var callback }
        && callback == index;

    private static string? EmitConstantCallback(AstNode argument, Analysis.BoundType? resultSlot)
    {
        if (argument is not LambdaExpr callback
            || !IsConstantShaped(callback.Body)
            || (ListElementOf(resultSlot) ?? BinderElementOf(callback.Body)) is not { } element)
        {
            return null;
        }
        var body = callback.Body is ExprStatement { Expression: var inner } ? inner : callback.Body;
        var width = CommonEmitter.SpellBoundType(element, BoundTypeNamespace);
        return $"({LambdaParameter(callback)}) => ({width})({EmitCoerced(body, element)})";
    }

    private static string LambdaParameter(LambdaExpr lambda, string? name = null)
    {
        var spelled = name ?? CommonEmitter.EscapeCSharpIdentifier(lambda.Parameter);
        return LambdaParameterType(lambda) is { } type ? $"{type} {spelled}" : spelled;
    }

    private static string? LambdaParameterType(LambdaExpr lambda) =>
        _typeAnalysis is { } analysis
        && analysis.Typed.TryGetLambdaParameter(lambda, out var type)
        && type is not null
            ? CommonEmitter.ResolveType(type)
            : null;

    private static Analysis.BoundType? BinderElementOf(AstNode body) =>
        _typeAnalysis is { } analysis
        && Analysis.Binding.ResultFlow.Leaves(body)
            .All(leaf => Analysis.Binding.WholeNumberConstants.Fold(leaf) is not null)
            ? analysis.BuiltInType("Integer", body.Location)
            : null;

    private static string? LandPropagated(string value, AstNode call, Analysis.BoundType? slot)
    {
        if (_typeAnalysis is not { } analysis || slot is null
            || SourceTypeOf(call) is not { } own
            || Analysis.ModuleAnalysis.SameType(own, slot)
            || string.Equals(CommonEmitter.SpellBoundType(own, BoundTypeNamespace),
                CommonEmitter.SpellBoundType(slot, BoundTypeNamespace), StringComparison.Ordinal))
        {
            return null;
        }
        if (Analysis.Binding.ExpressionTypes.IsStoredContainer(own, analysis))
            return ConvertContainerValue(value, own, slot, analysis, depth: 0);
        if (LandingAt(call, own, slot, analysis) is not { } conversion)
            return null;
        var read = conversion.SourceResolution.AliasPath[conversion.SourceUnwrapHops];
        var linkFrom = conversion.TargetResolution.AliasPath[conversion.TargetLandings.Count];
        var landed = UnwrapAlias(value, conversion.SourceUnwrapHops);
        if (!Analysis.ModuleAnalysis.SameType(read, linkFrom)
            && NumericPayloadConversion(landed, read, linkFrom) is { } widened)
            landed = widened;
        foreach (var landing in conversion.TargetLandings)
            landed = LandAt(landing, landed);
        return landed;
    }

    private static bool IsContainerOfAnotherType(AstNode value, Analysis.BoundType slot) =>
        _typeAnalysis is { } analysis
        && (value is SomeExpr or ListExpr || Analysis.Binding.ListBuilders.IsRepeat(value)
            ? BuildsAnotherType(value, slot, depth: 0)
            : analysis.Typed.TypeOf(value) is { } own
               && Analysis.Binding.ExpressionTypes.IsStoredContainer(own, analysis)
               && !Analysis.ModuleAnalysis.SameType(own, slot));

    private static bool BuildsAnotherType(AstNode value, Analysis.BoundType slot, int depth)
    {
        if (depth > 16 || _typeAnalysis is not { } analysis
            || analysis.ResolveBaseType(slot)?.Base is not { } resolved)
            return true;
        var element = ListElementOf(slot) ?? OptionPayloadOf(resolved);
        IReadOnlyList<AstNode> items = value switch
        {
            ListExpr list => list.Elements,
            SomeExpr some => [some.Value],
            CallExpr { Arguments: [var repeated, _] } => [repeated],
            _ => [],
        };
        return element is null || items.Any(item => item switch
        {
            LiteralExpr or UnaryExpr { Operand: LiteralExpr } => true,
            SomeExpr or ListExpr => BuildsAnotherType(item, element, depth + 1),
            _ when Analysis.Binding.ListBuilders.IsRepeat(item) => BuildsAnotherType(item, element, depth + 1),
            _ => SourceTypeOf(item) is not { } own || !Analysis.ModuleAnalysis.SameType(own, element),
        });
    }

    private static bool HoldsStoredOfAnotherType(AstNode value, Analysis.BoundType slot, int depth = 0)
    {
        if (depth > 16 || _typeAnalysis is not { } analysis) return false;
        foreach (var leaf in Analysis.Binding.ResultFlow.Leaves(value))
        {
            var held = leaf switch
            {
                ListExpr list when ListElementOf(slot) is { } element =>
                    list.Elements.Any(item => HoldsStoredOfAnotherType(item, element, depth + 1)),
                SomeExpr some when analysis.ResolveBaseType(slot)?.Base is { } resolved
                    && OptionPayloadOf(resolved) is { } payload =>
                    HoldsStoredOfAnotherType(some.Value, payload, depth + 1),
                _ => SourceTypeOf(leaf) is { } own
                    && (Analysis.Binding.ExpressionTypes.IsStoredContainer(own, analysis) || InstancesOfOneDeclaration(own, slot, analysis))
                    && !Analysis.ModuleAnalysis.SameType(own, slot),
            };
            if (held) return true;
        }
        return false;
    }

    private static Analysis.BoundType? ListElementOf(Analysis.BoundType? slot) =>
        slot is not null
        && _typeAnalysis is { } analysis
        && analysis.ResolveBaseType(slot)?.Base is
            { Identity: Analysis.BoundTypeIdentity.BuiltIn { Name: "List" }, TypeArguments: [{ } element] }
            ? element
            : null;

    private static bool IsConstantShaped(AstNode node)
    {
        var leaves = Analysis.Binding.ResultFlow.Leaves(node).ToList();
        return leaves.Count > 0 && leaves.All(Analysis.NumericNarrowingAnalyzer.IsConstant);
    }

    private static Analysis.BoundType? ElementArgumentSlot(AstNode receiver, string member, int index)
    {
        if (_typeAnalysis is not { } analysis
            || SourceTypeOf(receiver) is not { } receiverType
            || analysis.ResolveBaseType(receiverType)?.Base is not
                { Identity: Analysis.BoundTypeIdentity.BuiltIn kind, TypeArguments: var typeArguments }
            || Analysis.IntrinsicCallSignatures.ArgumentsOf(kind.Name, member) is not { } slots
            || index >= slots.Count)
        {
            return null;
        }
        return Analysis.IntrinsicCallSignatures.ArgumentSlot(
            slots[index],
            kind.Name == "List" && typeArguments.Count == 1 ? typeArguments[0] : null,
            kind.Name == "Map" && typeArguments.Count == 2 ? typeArguments[0] : null,
            kind.Name == "Map" && typeArguments.Count == 2 ? typeArguments[1] : null,
            analysis,
            receiver.Location);
    }

    private static bool IsFoldSeededAtItsSlot(AstNode node) =>
        node is CallExpr { Target: MemberAccessExpr member, Arguments: [var seed, _] }
        && Analysis.IntrinsicCallSignatures.CollectionOperation(member.MemberName) is
            { ResultKind: Analysis.CollectionResultKind.FoldSeed }
        && Analysis.NumericNarrowingAnalyzer.SeedTakesTheSlot(seed);

    private static string? BoundFoldWidth(CallExpr call) =>
        call.Target is MemberAccessExpr or QualifiedIdentifierExpr
        && call.Arguments.Count == 2
        && IsIntegerLiteralShaped(call.Arguments[0])
        && SourceTypeOf(call)?.Identity is Analysis.BoundTypeIdentity.BuiltIn accumulator
            ? FoldWidth(accumulator.Name)
            : null;

    private static string? FoldWidth(string typeName) =>
        typeName is "Integer" or "Decimal"
            ? CommonEmitter.MapType(typeName)
            : null;

    private static string EmitIntrinsicArgument(
        AstNode argument, Analysis.BoundTypeConversion conversion)
    {
        var value = EmitCoercedCore(
            argument, conversion.SourceResolution.Declared.Type, typeUntypedNone: false);
        value = UnwrapAlias(value, conversion.SourceUnwrapHops);
        foreach (var landing in conversion.TargetLandings)
            value = LandAt(landing, value);
        return value;
    }

    private static string? BoundTypeNamespace(string moduleName) =>
        _boundTypeNamespaces is { } namespaces
        && namespaces.TryGetValue(moduleName, out var resolved)
            ? resolved
            : null;

    private static string EmitOptionWrapped(string receiver, string method, string? element)
    {
        var sequence = NextSeqTemp();
        if (element is null)
            return $"({receiver} is var {sequence} && global::System.Linq.Enumerable.Any({sequence}) "
                + $"? {EmittedTypeNames.Option}.Some(global::System.Linq.Enumerable.{method}({sequence})) : default)";
        return $"({receiver} is {EmittedFrameworkTypeNames.IEnumerable}<{element}> {sequence} && global::System.Linq.Enumerable.Any<{element}>({sequence}) "
            + $"? {EmittedTypeNames.Option}.Some<{element}>(global::System.Linq.Enumerable.{method}<{element}>({sequence})) : default)";
    }

    private static string EmitTexts(string receiver, int elementAliasHops)
    {
        if (elementAliasHops == 0) return receiver;
        var item = NextSeqTemp();
        return $"({receiver}).Select({item} => {UnwrapAlias(item, elementAliasHops)})";
    }

    private static string EmitFlatten(string receiver, int elementAliasHops, string? element)
    {
        var flatten = element is null ? "Flatten" : $"Flatten<{element}>";
        if (elementAliasHops == 0) return $"{EmittedTypeNames.TrulicList}.{flatten}({receiver})";
        var item = NextSeqTemp();
        var inners = $"{EmittedTypeNames.TrulicList}.From(({receiver}).Select({item} => {UnwrapAlias(item, elementAliasHops)}))";
        return $"{EmittedTypeNames.TrulicList}.{flatten}({inners})";
    }

    private static string? AliasValueAtTrait(AstNode value, Analysis.BoundType slot) =>
        _typeAnalysis is { } analysis
        && Analysis.TraitConformance.TraitOf(slot, analysis) is not null
        && SourceTypeOf(value) is { } source
        && analysis.ResolveBaseType(source) is { AliasHops: > 0 }
        && LandingAt(value, source, slot, analysis) is { SourceUnwrapHops: > 0 and var hops }
            ? UnwrapAlias(Emit(value), hops)
            : null;

    internal sealed record SpelledConversion(
        AstNode Node, Analysis.BoundType Source, Analysis.BoundType Target,
        Analysis.Binding.Conversion? Conversion, bool FromTable, Analysis.ModuleAnalysis Analysis)
    {
        public bool ComparesAsWritten { get; init; }
    }

    [System.ThreadStatic]
    internal static List<SpelledConversion>? SpelledConversions;

    private static Analysis.BoundTypeConversion? LandingAt(
        AstNode value, Analysis.BoundType source, Analysis.BoundType target, Analysis.ModuleAnalysis analysis)
    {
        var node = value is ExprStatement { Expression: var inner } ? inner : value;
        var recorded = analysis.Typed.ConversionChecked(node, source, target);
        var conversion = recorded ?? Analysis.Binding.ConversionLattice.Between(source, target, analysis);
        SpelledConversions?.Add(new SpelledConversion(node, source, target, conversion, recorded is not null, analysis));
        return Analysis.Binding.ConversionLattice.Spelling(conversion, source, target, analysis);
    }

    private static (string Value, Analysis.BoundType At) ReadForLanding(
        AstNode value, Analysis.BoundTypeConversion conversion)
    {
        var read = conversion.SourceResolution.AliasPath[conversion.SourceUnwrapHops];
        var linkFrom = conversion.TargetResolution.AliasPath[conversion.TargetLandings.Count];
        var raw = EmitNumericAliasLiteral(value, conversion.SourceResolution) ?? Emit(value);
        raw = UnwrapAlias(raw, conversion.SourceUnwrapHops);
        if (!Analysis.ModuleAnalysis.SameType(read, linkFrom)
            && NumericPayloadConversion(raw, read, linkFrom) is { } widened)
            return (widened, linkFrom);
        return conversion.SourceUnwrapHops == 0 && !Analysis.ModuleAnalysis.SameType(read, linkFrom)
            ? (EmitCoercedCore(value, linkFrom.Type, typeUntypedNone: true), linkFrom)
            : (raw, read);
    }

    private static string? EmitNumericAliasLiteral(AstNode value, Analysis.ResolvedBoundType? target) =>
        target is { AliasHops: > 0 }
        && Analysis.Binding.ExpressionTypes.AsNumericLiteral(value) is not null
        && Analysis.Binding.ConversionLattice.IsNumeric(target.Base.Type.Name)
            ? LandUpThePath(EmitCoercedCore(value, target.Base.Type, typeUntypedNone: true), target)
            : null;

    private static string UnwrapAlias(string value, int hops)
    {
        for (var i = 0; i < hops; i++) value = $"({value}).Value";
        return value;
    }

    private static string EmitDeclaredCall(CallExpr call, string target, Func<string> plainArgs)
    {
        if (OwnedCollation(call) is { } owned && !ReferenceEquals(_ownedArgument?.Node, owned))
        {
            var value = EmitCoerced(owned.Value, Analysis.Capabilities.DeclaredType(OwnedCapability));
            var name = $"__collationArg{_seqTempCounter++}";
            var outer = _ownedArgument;
            _ownedArgument = (owned, name);
            try
            {
                return $"{EmittedTypeNames.VerificationContext}.Disposing({value}, {name} => {EmitDeclaredCall(call, target, plainArgs)})";
            }
            finally
            {
                _ownedArgument = outer;
            }
        }

        if (call.Arguments.Count == 1
            && _typeAnalysis is { } caseAnalysis
            && caseAnalysis.Typed.SymbolOf(call.Target) is Analysis.Binding.Symbol.Variant { Owner: var caseOwner, Name: var caseName }
            && caseAnalysis.ResolveBaseType(caseOwner)?.Base is { } caseUnion
            && caseAnalysis.VariantDomainOf(caseUnion, caseAnalysis.VariantInjectionScope())?.TypeCaseOf(caseName) is not null
            && caseAnalysis.CaseTypeOf(caseUnion, caseName, caseAnalysis.VariantInjectionScope()) is { } caseType)
        {
            var union = caseAnalysis.Typed.TypeOf(call) is { } typedUnion
                && caseAnalysis.ResolveBaseType(typedUnion)?.Base is { } instance
                && Analysis.ModuleAnalysis.SameType(instance, caseUnion)
                    ? instance
                    : caseUnion;
            return $"new {CommonEmitter.SpellBoundType(union, BoundTypeNamespace)}({EmitCoerced(call.Arguments[0], caseType)})";
        }
        string? args = null;
        var calleeName = call.Target switch
        {
            IdentifierExpr id => id.Name,
            QualifiedIdentifierExpr { Parts.Count: >= 1 } q => q.Parts[q.Parts.Count - 1],
            MemberAccessExpr member => member.MemberName,
            _ => null,
        };
        if (calleeName is not null)
        {
            if (IsVariantConstruction(call.Target)
                && ResolveVariantFactory(target, call) is { } factory)
            {
                args = VariantArguments(call, factory);
            }
            if (_calleeParams is not null
                && _calleeParams.TryGetValue(calleeName, out var declaredParams)
                && !IsVariantConstruction(call.Target))
            {
                var offset = call.Target is MemberAccessExpr ? 1 : 0;
                args = string.Join(", ", call.Arguments.Select((a, i) =>
                    i + offset < declaredParams.Count
                        ? EmitCoerced(a, declaredParams[i + offset].Type)
                        : EmitArgument(a)));
            }

            var capabilities = CapabilityArgumentsFor(call.Target, calleeName);
            if (capabilities.Count > 0)
            {
                var capArgs = string.Join(", ",
                    capabilities.Select(CommonEmitter.CapabilityReference));
                args ??= plainArgs();
                args = string.IsNullOrEmpty(args) ? capArgs : $"{args}, {capArgs}";
            }
        }

        return $"{EntryCallTarget(call, target, calleeName)}({args ?? plainArgs()})";
    }

    private static string EmitArgument(AstNode argument) =>
        argument is FieldAssignment { Path: [var label] } labelled
        && Analysis.Capabilities.Resolve(label) is { } capability
            ? $"{CommonEmitter.CapabilityReference(capability)}: "
              + (_ownedArgument is { } owned && ReferenceEquals(owned.Node, argument)
                  ? owned.Name
                  : labelled.Value is NoneExpr && ManifestEmitter.CapabilityContextAccess(capability) is { } supplied
                      ? supplied
                      : EmitCoerced(labelled.Value, Analysis.Capabilities.DeclaredType(capability)))
            : Emit(argument);

    private const string OwnedCapability = "Collation";

    private static FieldAssignment? OwnedCollation(CallExpr call) =>
        call.Arguments.OfType<FieldAssignment>().FirstOrDefault(argument =>
            argument is { Path: [var label], Value: not NoneExpr }
            && Analysis.Capabilities.Resolve(label) == OwnedCapability);

    [System.ThreadStatic]
    private static (FieldAssignment Node, string Name)? _ownedArgument;

    private static string EmitAggregateArgs(
        IReadOnlyList<AstNode> arguments, IntrinsicCallSlots slots, IntrinsicTypes types)
    {
        var accumulator = types.ResultType;
        var reduceParameterType = arguments.Count == 1 ? types.Receiver.Element : null;
        var parts = new string[arguments.Count];
        var noneSeedSlot = arguments.Count == 2 && IsUntypedNoneFlow(arguments[0])
            && slots.ResultSlot is { } optionSlot
            && _typeAnalysis?.ResolveBaseType(optionSlot)?.Base is
                { Identity: Analysis.BoundTypeIdentity.BuiltIn { Name: "Option" } } option
                ? option
                : null;
        // A decimal literal emits as Rational without a Decimal slot.
        var decimalAccumulator = accumulator is { Identity: Analysis.BoundTypeIdentity.BuiltIn { Name: "Decimal" } }
            ? accumulator : null;
        var stepSlot = noneSeedSlot
            ?? (accumulator is not null && arguments.Count == 2
                && arguments[1] is LambdaExpr { Body: LambdaExpr step }
                && (HoldsStoredOfAnotherType(step.Body, accumulator)
                    || Analysis.Binding.ResultFlow.Leaves(step.Body).Any(result =>
                        (decimalAccumulator is not null && ExactLiteralText(result) is not null)
                        || IsContainerOfAnotherType(result, accumulator)))
                    ? accumulator
                    : null);
        var listSeedSlot = slots.ResultSlot ?? (ListElementOf(accumulator) is not null ? accumulator : null);
        for (var i = 0; i < arguments.Count; i++)
        {
            parts[i] = i == arguments.Count - 1 && arguments[i] is LambdaExpr lam
                ? EmitUncurriedBinaryLambda(lam, stepSlot, reduceParameterType)
                : i == 0 && noneSeedSlot is not null
                    ? TypedNone(arguments[0], CommonEmitter.SpellBoundType(noneSeedSlot, BoundTypeNamespace))
                : i == 0 && arguments.Count == 2 && listSeedSlot is not null
                   && EmitSeedAtListSlot(arguments[0], listSeedSlot) is { } seed
                    ? seed
                    : i == 0 && arguments.Count == 2 && decimalAccumulator is not null
                        && ExactLiteralText(arguments[0]) is not null
                        ? EmitCoerced(arguments[0], decimalAccumulator)
                        : Emit(arguments[i]);
        }
        if (slots.FoldSeedWidth is { } seedWidth && arguments.Count == 2 && IsIntegerLiteralShaped(arguments[0]))
            parts[0] = $"({seedWidth})({parts[0]})";
        return string.Join(", ", parts);
    }

    private static bool IsNoneSeededFold(CallExpr call) =>
        call is { Target: MemberAccessExpr member, Arguments: [var seed, _] }
        && Analysis.IntrinsicCallSignatures.CollectionOperation(member.MemberName) is
            { ResultKind: Analysis.CollectionResultKind.FoldSeed }
        && IsUntypedNoneFlow(seed);

    private static string? EmitSeedAtListSlot(AstNode seed, Analysis.BoundType slot) =>
        !Analysis.NumericNarrowingAnalyzer.SeedTakesTheSlot(seed)
            ? null
            : seed is TableExpr table
                ? EmitTableAtSlot(table, slot)
                : IsListBuilder(seed) || seed is IfExpr or MatchExpr
                    ? EmitListAtSlot(seed, slot)
                    : seed is CallExpr call && IntrinsicReceiverOf(call.Target) is not null
                      && _typeAnalysis?.ResolveBaseType(slot) is
                          { AliasHops: 0, Base.Identity: Analysis.BoundTypeIdentity.BuiltIn { Name: "List" } }
                        ? EmitAliasedContainer(call, slot) ?? EmitCall(call, new IntrinsicCallSlots(null, slot))
                        : null;

    private static string EmitUncurriedBinaryLambda(
        LambdaExpr lambda, Analysis.BoundType? bodySlot, string? parameterType)
    {
        if (lambda.Body is not LambdaExpr inner)
            return Emit(lambda);
        var outerParam = CommonEmitter.EscapeCSharpIdentifier(lambda.Parameter);
        var innerParam = CommonEmitter.EscapeCSharpIdentifier(inner.Parameter);
        if (outerParam == innerParam)
            outerParam = "@__trulic_unused";
        var body = bodySlot is null ? Emit(inner.Body) : EmitCoerced(inner.Body, bodySlot);
        var outerType = parameterType ?? LambdaParameterType(lambda);
        var innerType = parameterType ?? LambdaParameterType(inner);
        // C# takes the parameters of one lambda all typed or all bare.
        return outerType is not null && innerType is not null
            ? $"({outerType} {outerParam}, {innerType} {innerParam}) => {body}"
            : $"({outerParam}, {innerParam}) => {body}";
    }

    private static string? WithBaseTypeName(AstNode baseExpr) => baseExpr switch
    {
        ConstructExpr ctor => ctor.Type.Name,
        // `Type.Example` — the owning type is the segment before the example.
        QualifiedIdentifierExpr q when q.Parts.Count >= 2 => q.Parts[^2],
        MemberAccessExpr { Object: IdentifierExpr id } => id.Name,
        _ => null,
    };

    private static string EmitZeroArgumentIntrinsic(MemberAccessExpr ma)
    {
        if (IntrinsicOperationOf(ma) is { } operation)
            return EmitIntrinsicOperation(operation, ma, ma.Object, []);
        var target = $"{EmitReceiver(ma.Object)}.{ma.MemberName}";
        if (Analysis.IntrinsicCallSignatures.Named(ma.MemberName).Count > 0
            && !LoweredBeforeTheirSignature.Contains(ma.MemberName))
            return target;
        return TryEmitMemberIntrinsic(target, static () => "", [], default, IntrinsicTypesOf(ma, null, [])) ?? target;
    }

    internal static readonly HashSet<string> LoweredBeforeTheirSignature =
        new(StringComparer.Ordinal) { "Head", "FirstOrNone" };

    private static string? TypedIntrinsicName(AstNode target)
    {
        var name = target switch
        {
            MemberAccessExpr member => member.MemberName,
            QualifiedIdentifierExpr { Parts.Count: >= 2 } qualified => qualified.Parts[^1],
            _ => null,
        };
        return name is not null && Analysis.IntrinsicCallSignatures.Named(name).Count > 0
            ? name
            : null;
    }

    private static string EmitReceiver(AstNode receiver) =>
        ReceiverStaysBare(receiver) ? Emit(receiver) : $"({Emit(receiver)})";

    internal static bool ReceiverStaysBare(AstNode receiver) => receiver is
        IdentifierExpr or QualifiedIdentifierExpr or MemberAccessExpr or CallExpr
        or IndexExpr or LiteralExpr or ConstructExpr or WithExpr or ListExpr
        or SomeExpr or NoneExpr or RoundedExpr;

    private static string EmitWith(WithExpr with)
    {
        var baseExpr = Emit(with.Base);
        var baseTypeName = WithBaseTypeName(with.Base);
        var baseType = SourceTypeOf(with.Base);
        var assignments = new List<string>();

        var paths = with.Assignments.Select(node => (Node: node, Path: PathOf(node))).ToList();
        foreach (var group in paths.GroupBy(entry => entry.Path.Segments[0].FieldName))
        {
            List<WithPath> named = [.. group.Select(entry => entry.Path)];
            if (named.Count > 1 && SharesAField(named, 0))
            {
                assignments.Add(EmitIndexedSegments(baseExpr, baseType, named, 0));
                continue;
            }
            foreach (var (node, path) in group)
                assignments.Add(EmitAssignment(node, path));
        }

        string EmitAssignment(AstNode node, WithPath path)
        {
            if (node is IndexedFieldAssignment)
                return EmitIndexedSegments(baseExpr, baseType, [path], 0);
            var a = (FieldAssignment)node;
            if (a.Path.Count == 1)
            {
                var fieldType = baseType is not null
                    ? _typeAnalysis?.MemberTypeOf(baseType, a.Path[0])?.Type
                    : baseTypeName is null ? null : LookupFieldType(baseTypeName, a.Path[0]);
                return $"{a.Path[0]} = {EmitCoerced(a.Value, fieldType)}";
            }
            // Deep path: Flags.Priority -> Flags = base.Flags with { Priority = value }
            var target = ResolvePathType(baseType, a.Path);
            return BuildDeepWith(baseExpr, baseType, a.Path, EmitCoerced(a.Value, target));
        }

        return Rechecked($"({baseExpr} with {{ {string.Join(", ", assignments)} }})", baseType);
    }

    internal static string Rechecked(string built, Analysis.BoundType? type, bool land = true)
    {
        if (type is null
            || _typeAnalysis?.DeclarationOf(type)?.Declaration is not (ShapeDecl { Checks.Count: > 0 } or EntityDecl { Checks.Count: > 0 }))
            return built;
        var accepted = land ? AcceptedRecordPatterns(type) : [];
        if (accepted.Count == 0)
            return $"{built}.__Rechecked()";
        _landingEmitted = true;
        return $"{built}.__Landed(static (object __k) => __k is {string.Join(" or ", accepted)})";
    }

    private static TypeRef? ResolvePathType(
        Analysis.BoundType? root, IReadOnlyList<string> path)
    {
        var current = root;
        foreach (var segment in path)
        {
            current = current is null ? null : _typeAnalysis?.MemberTypeOf(current, segment);
            if (current is null) return null;
        }
        return current?.Type;
    }

    internal static TypeRef? ResolveFieldPathType(
        IReadOnlyList<FieldDecl> rootFields, IReadOnlyList<string> path)
    {
        if (path.Count == 0)
            return null;
        var first = rootFields.FirstOrDefault(field => field.Name == path[0]);
        if (first is null || path.Count == 1)
            return first?.Type;
        var current = _typeAnalysis?.BindType(first.Type);
        for (var i = 1; i < path.Count && current is not null; i++)
            current = _typeAnalysis?.MemberTypeOf(current, path[i]);
        return current?.Type;
    }

    internal sealed record WithPath(IReadOnlyList<PathSegment> Segments, Func<Analysis.BoundType?, string> Value);

    private static WithPath PathOf(AstNode node) => node switch
    {
        IndexedFieldAssignment indexed => new(
            indexed.Segments, slot => slot is null ? Emit(indexed.Value) : EmitCoerced(indexed.Value, slot)),
        FieldAssignment a => PathOf(a, slot => EmitCoerced(a.Value, slot?.Type)),
        _ => throw new NotSupportedException($"Unsupported with-assignment node type: {node.GetType().Name}"),
    };

    internal static WithPath PathOf(FieldAssignment assignment, Func<Analysis.BoundType?, string> value) =>
        new([.. assignment.Path.Select(name => new PathSegment(name, null, assignment.Location))], value);

    internal static bool SharesAField(IReadOnlyList<WithPath> paths, int offset) =>
        paths.All(path => path.Segments[offset].Index is not null)
        || paths.All(path => path.Segments[offset].Index is null && path.Segments.Count > offset + 1);

    private static string EmitFields(
        string root, Analysis.BoundType? rootType, IReadOnlyList<WithPath> paths, int offset)
    {
        var fields = new List<string>();
        foreach (var group in paths.GroupBy(path => path.Segments[offset].FieldName))
        {
            List<WithPath> named = [.. group];
            if (SharesAField(named, offset))
                fields.Add(EmitIndexedSegments(root, rootType, named, offset));
            else
                fields.AddRange(named.Select(path => EmitIndexedSegments(root, rootType, [path], offset)));
        }
        return string.Join(", ", fields);
    }

    private static List<List<WithPath>> ByItem(IReadOnlyList<WithPath> paths, int offset)
    {
        var items = new List<(List<WithPath> Paths, int Last)>();
        for (var at = 0; at < paths.Count; at++)
        {
            var path = paths[at];
            var item = path.Segments.Count == offset + 1 ? -1 : items.FindIndex(other =>
                other.Paths[0].Segments.Count > offset + 1
                && Analysis.FieldNameAnalyzer.SameIndex(other.Paths[0].Segments[offset].Index, path.Segments[offset].Index)
                && !other.Paths.Exists(set => Overlaps(set, path, offset + 1)));
            if (item < 0)
                items.Add(([path], at));
            else
                items[item] = (items[item].Paths.Append(path).ToList(), at);
        }
        return [.. items.OrderBy(item => item.Last).Select(item => item.Paths)];
    }

    private static bool Overlaps(WithPath a, WithPath b, int offset)
    {
        for (var i = offset; i < a.Segments.Count && i < b.Segments.Count; i++)
        {
            if (a.Segments[i].FieldName != b.Segments[i].FieldName
                || a.Segments[i].Index is not null
                || b.Segments[i].Index is not null)
                return false;
        }
        return true;
    }

    private static string EmitIndexedSegments(
        string root,
        Analysis.BoundType? rootType,
        List<WithPath> paths,
        int offset) =>
        EmitIndexedSegmentsAt(
            root,
            rootType is null ? null : _typeAnalysis?.MemberTypeOf(rootType, paths[0].Segments[offset].FieldName),
            paths,
            offset);

    private static string EmitIndexedSegmentsAt(
        string root,
        Analysis.BoundType? fieldType,
        IReadOnlyList<WithPath> paths,
        int offset)
    {
        var collectionName = paths[0].Segments[offset].FieldName;

        if (paths[0].Segments[offset].Index is not null)
        {
            var resolution = fieldType is null ? null : _typeAnalysis?.ResolveBaseType(fieldType);
            var items = ByItem(paths, offset);
            if (resolution?.Base is
                {
                    Identity: Analysis.BoundTypeIdentity.BuiltIn { Name: "List" },
                    TypeArguments.Count: 1,
                } list)
            {
                var receiver = UnwrapAlias(
                    $"{root}.{collectionName}", resolution.AliasHops);
                var updated = receiver;
                foreach (var item in items)
                {
                    var indexExpr = Emit(item[0].Segments[offset].Index!);
                    if (item[0].Segments.Count == offset + 1)
                    {
                        updated += $".SetItem({indexExpr}, {item[0].Value(list.TypeArguments[0])})";
                        continue;
                    }
                    var parameter = items.Count == 1
                        ? $"__{collectionName.ToLowerInvariant()}"
                        : $"{receiver}[{indexExpr}]";
                    var element = list.TypeArguments[0];
                    var elementResolution = _typeAnalysis?.ResolveBaseType(element);
                    var elementRoot = elementResolution is null
                        ? parameter
                        : UnwrapAlias(parameter, elementResolution.AliasHops);
                    var listInner = EmitFields(elementRoot, element, item, offset + 1);
                    var replaced = Rechecked(
                        $"({elementRoot} with {{ {listInner} }})", elementResolution?.Base ?? element, land: false);
                    if (elementResolution is not null)
                        replaced = RewrapAlias(replaced, elementResolution);
                    updated += items.Count == 1
                        ? $".UpdateItem({indexExpr}, ({CommonEmitter.ResolveType(element)} {parameter}) => {replaced})"
                        : $".SetItem({indexExpr}, {replaced})";
                }
                return $"{collectionName} = {RewrapAlias(updated, resolution)}";
            }

            if (resolution?.Base is
                {
                    Identity: Analysis.BoundTypeIdentity.BuiltIn { Name: "Map" },
                    TypeArguments.Count: 2,
                } map)
            {
                var receiver = UnwrapAlias(
                    $"{root}.{collectionName}", resolution.AliasHops);
                var updated = receiver;
                foreach (var item in items)
                {
                    var key = EmitCoerced(item[0].Segments[offset].Index!, map.TypeArguments[0]);
                    string mapReplacement;
                    if (item[0].Segments.Count == offset + 1)
                    {
                        mapReplacement = item[0].Value(map.TypeArguments[1]);
                    }
                    else
                    {
                        var element = map.TypeArguments[1];
                        var elementResolution = _typeAnalysis?.ResolveBaseType(element);
                        var elementRoot = $"{receiver}.Get({key}).Value";
                        if (elementResolution is not null)
                            elementRoot = UnwrapAlias(elementRoot, elementResolution.AliasHops);
                        var mapInner = EmitFields(elementRoot, element, item, offset + 1);
                        mapReplacement = Rechecked(
                            $"({elementRoot} with {{ {mapInner} }})", elementResolution?.Base ?? element, land: false);
                        if (elementResolution is not null)
                            mapReplacement = RewrapAlias(mapReplacement, elementResolution);
                    }
                    updated += $".Set({key}, {mapReplacement})";
                }
                return $"{collectionName} = {RewrapAlias(updated, resolution)}";
            }

            var untyped = $"{root}.{collectionName}";
            foreach (var item in items)
            {
                var indexExpr = Emit(item[0].Segments[offset].Index!);
                if (item[0].Segments.Count == offset + 1)
                {
                    // Items[idx]: newItem — direct element replacement
                    untyped += $".SetItem({indexExpr}, {item[0].Value(null)})";
                    continue;
                }
                // Nested: Items[idx].Rest... — use UpdateItem with a lambda.
                var lambdaParam = $"__{collectionName.ToLowerInvariant()}";
                var inner = EmitFields(lambdaParam, null, item, offset + 1);
                untyped += $".UpdateItem({indexExpr}, {lambdaParam} => {lambdaParam} with {{ {inner} }})";
            }
            return $"{collectionName} = {untyped}";
        }

        // Non-indexed segment: plain field access
        if (paths[0].Segments.Count == offset + 1)
            return $"{collectionName} = {paths[0].Value(fieldType)}";

        var fieldResolution = fieldType is null ? null : _typeAnalysis?.ResolveBaseType(fieldType);
        var fieldRoot = fieldResolution is null
            ? $"{root}.{collectionName}"
            : UnwrapAlias($"{root}.{collectionName}", fieldResolution.AliasHops);
        var remaining = EmitFields(fieldRoot, fieldType, paths, offset + 1);
        var replacement = Rechecked(
            $"({fieldRoot} with {{ {remaining} }})", fieldResolution?.Base ?? fieldType, land: false);
        if (fieldResolution is not null)
            replacement = RewrapAlias(replacement, fieldResolution);
        return $"{collectionName} = {replacement}";
    }

    internal static string EmitSharedField(
        string root, IReadOnlyList<FieldDecl> rootFields, IReadOnlyList<WithPath> paths)
    {
        var declared = rootFields.FirstOrDefault(field => field.Name == paths[0].Segments[0].FieldName)?.Type;
        return EmitIndexedSegmentsAt(
            root, declared is null ? null : _typeAnalysis?.BindType(declared), paths, 0);
    }

    private static string LandUpThePath(string value, Analysis.ResolvedBoundType resolution)
    {
        for (var i = resolution.AliasPath.Count - 2; i >= 0; i--)
            value = LandAt(resolution.AliasPath[i], value);
        return value;
    }

    private static string RewrapAlias(string value, Analysis.ResolvedBoundType resolution)
    {
        for (var i = resolution.AliasPath.Count - 2; i >= 0; i--)
            value = $"({CommonEmitter.SpellBoundType(resolution.AliasPath[i], BoundTypeNamespace)})({value})";
        return value;
    }

    internal static string BuildDeepWith(string root, IReadOnlyList<string> path, string value)
    {
        if (path.Count == 2)
            return $"{path[0]} = {root}.{path[0]} with {{ {path[1]} = {value} }}";

        // For deeper paths, recurse
        var inner = BuildDeepWith($"{root}.{path[0]}", path.Skip(1).ToList(), value);
        return $"{path[0]} = {root}.{path[0]} with {{ {inner} }}";
    }

    internal static string BuildDeepWith(
        string root,
        IReadOnlyList<FieldDecl> rootFields,
        IReadOnlyList<string> path,
        string value)
    {
        if (path.Count < 2)
            return BuildDeepWith(root, path, value);
        var fieldType = rootFields.FirstOrDefault(field => field.Name == path[0])?.Type;
        var bound = fieldType is null ? null : _typeAnalysis?.BindType(fieldType);
        return bound is null
            ? BuildDeepWith(root, path, value)
            : BuildDeepWithField(root, bound, path, value);
    }

    private static string BuildDeepWith(
        string root,
        Analysis.BoundType? rootType,
        IReadOnlyList<string> path,
        string value)
    {
        if (rootType is null || path.Count < 2)
            return BuildDeepWith(root, path, value);

        var fieldType = _typeAnalysis?.MemberTypeOf(rootType, path[0]);
        if (fieldType is null)
            return BuildDeepWith(root, path, value);

        return BuildDeepWithField(root, fieldType, path, value);
    }

    private static string BuildDeepWithField(
        string root,
        Analysis.BoundType fieldType,
        IReadOnlyList<string> path,
        string value)
    {
        var resolution = _typeAnalysis?.ResolveBaseType(fieldType);
        if (resolution is null)
            return BuildDeepWith(root, path, value);

        var fieldRoot = UnwrapAlias($"{root}.{path[0]}", resolution.AliasHops);
        var inner = path.Count == 2
            ? $"{path[1]} = {value}"
            : BuildDeepWith(fieldRoot, fieldType, path.Skip(1).ToList(), value);
        var replacement = Rechecked($"({fieldRoot} with {{ {inner} }})", resolution.Base, land: false);
        return $"{path[0]} = {RewrapAlias(replacement, resolution)}";
    }

    private static string EmitMatchStatement(MatchExpr match, string indent,
        string? resultReturnType, string? resultErrorType,
        IReadOnlyDictionary<string, string>? rejectingFunctions, ref int tempCounter)
    {
        var matchBranchId = _emitBranchTracking ? NextBranchId() : 0;
        var liveArms = LiveArms(match);
        if (_emitBranchTracking) RecordMatchSite(matchBranchId, match, liveArms);
        var subject = EmitMatchSubject(match);
        var subjectName = NextMatchTemp("subject");
        var matchedName = NextMatchTemp("matched");
        var sb = new StringBuilder();
        sb.AppendLine($"{indent}{MatchSubjectType(match)} {subjectName} = {subject};");
        if (HandlingIntentMergeStatement(match, subjectName) is { } merge)
            sb.AppendLine($"{indent}{merge}");
        sb.AppendLine($"{indent}bool {matchedName} = false;");
        foreach (var (arm, armIndex) in liveArms)
        {
            var (pattern, when) = EmitArm(
                () => EmitArmPattern(match, arm.Pattern), arm.Guard);
            var test = IndependentArmTest(match, arm.Pattern, subjectName, pattern, when);
            sb.AppendLine($"{indent}{{");
            sb.AppendLine($"{indent}    if (!{matchedName} && ({test}))");
            sb.AppendLine($"{indent}    {{");
            var bodyIndent = indent + "        ";
            sb.AppendLine($"{bodyIndent}{matchedName} = true;");
            sb.Append(RecordBranchCall(matchBranchId, armIndex, bodyIndent));
            EmitArmBody(sb, arm.Body, bodyIndent,
                resultReturnType, resultErrorType, rejectingFunctions, ref tempCounter);
            sb.AppendLine($"{indent}    }}");
            sb.AppendLine($"{indent}}}");
        }
        if (AlwaysExits(match))
            sb.AppendLine($"{indent}throw new {EmittedFrameworkTypeNames.InvalidOperationException}(\"Non-exhaustive match\");");
        else
        {
            sb.AppendLine($"{indent}if (!{matchedName})");
            sb.AppendLine($"{indent}    throw new {EmittedFrameworkTypeNames.InvalidOperationException}(\"Non-exhaustive match\");");
        }
        return sb.ToString();
    }

    private static string EmitMatchReturn(
        MatchExpr match, string indent, string? resultReturnType, string? resultErrorType)
    {
        var matchBranchId = _emitBranchTracking ? NextBranchId() : 0;
        var liveArms = LiveArms(match);
        if (_emitBranchTracking) RecordMatchSite(matchBranchId, match, liveArms);
        var subjectName = NextMatchTemp("subject");
        var subject = new OrderedSubject(
            MatchSubjectType(match), subjectName, EmitMatchSubject(match), HandlingIntentMergeStatement(match, subjectName));
        return EmitOrderedReturn(
            [subject], MatchArms(match, liveArms, subjectName), indent, matchBranchId, resultReturnType, resultErrorType);
    }

    private static string EmitMatchAssignment(
        MatchExpr match, string target, string indent, Func<AstNode, string> emitArm)
    {
        var matchBranchId = _emitBranchTracking ? NextBranchId() : 0;
        var liveArms = LiveArms(match);
        if (_emitBranchTracking) RecordMatchSite(matchBranchId, match, liveArms);
        var subjectName = NextMatchTemp("subject");
        var matchedName = NextMatchTemp("matched");
        var subject = new OrderedSubject(
            MatchSubjectType(match), subjectName, EmitMatchSubject(match), HandlingIntentMergeStatement(match, subjectName));
        return EmitOrderedAssignment(
            [subject], MatchArms(match, liveArms, subjectName), target, matchedName, indent, matchBranchId, emitArm);
    }

    private static bool EmitArmBody(StringBuilder sb, AstNode body, string indent,
        string? resultReturnType, string? resultErrorType,
        IReadOnlyDictionary<string, string>? rejectingFunctions, ref int tempCounter)
    {
        if (body is Block block)
        {
            sb.Append(EmitBlock(block, indent, resultReturnType, resultErrorType, rejectingFunctions));
            return AlwaysExits(block);
        }

        sb.Append(EmitStatement(body, indent, resultReturnType, resultErrorType, rejectingFunctions, ref tempCounter));
        return AlwaysExits(body);
    }

    private static bool AlwaysExits(AstNode body) => FallOff(body, _typeAnalysis) is null;

    internal static AstNode? FallOff(
        AstNode body, Analysis.ModuleAnalysis? analysis,
        Func<MatchExpr, IReadOnlyList<(MatchArm Arm, int Index)>?>? keptArms = null,
        bool literalConditions = false) => body switch
    {
        ReturnStatement or RejectStatement => null,
        Block block => BlockFallOff(block, analysis, keptArms, literalConditions),
        IfStatement { Condition: LiteralExpr { Kind: LiteralKind.Boolean } literal } taken when literalConditions =>
            literal.RawValue is "true"
                ? FallOff(taken.ThenBlock, analysis, keptArms, literalConditions)
                : taken.ElseBlock is { } elseBlock ? FallOff(elseBlock, analysis, keptArms, literalConditions) : body,
        IfStatement { ElseBlock: { } elseBlock } closed =>
            FallOff(closed.ThenBlock, analysis, keptArms, literalConditions) ?? FallOff(elseBlock, analysis, keptArms, literalConditions),
        ExprStatement { Expression: MatchExpr match } => MatchFallOff(match, analysis, keptArms, literalConditions),
        MatchExpr match => MatchFallOff(match, analysis, keptArms, literalConditions),
        _ => body,
    };

    private static AstNode? BlockFallOff(
        Block block, Analysis.ModuleAnalysis? analysis, Func<MatchExpr, IReadOnlyList<(MatchArm Arm, int Index)>?>? keptArms,
        bool literalConditions)
    {
        AstNode? open = block;
        foreach (var statement in block.Statements)
            if ((open = FallOff(statement, analysis, keptArms, literalConditions)) is null)
                return null;
        return block.TrailingExpr switch
        {
            MatchExpr trailing when BlockReturnSemantics.IsStatementShaped(trailing) => FallOff(trailing, analysis, keptArms, literalConditions),
            not null => null,
            _ => open,
        };
    }

    private static AstNode? MatchFallOff(
        MatchExpr match, Analysis.ModuleAnalysis? analysis, Func<MatchExpr, IReadOnlyList<(MatchArm Arm, int Index)>?>? keptArms,
        bool literalConditions) =>
        (keptArms?.Invoke(match)
            ?? (analysis is null ? Analysis.MatchArmSubsumption.LiveArms(match) : Analysis.MatchArmSubsumption.LiveArms(match, analysis)))
            .Select(live => FallOff(live.Arm.Body, analysis, keptArms, literalConditions))
            .FirstOrDefault(point => point is not null);

    [System.ThreadStatic]
    private static Analysis.BoundType? _branchSlot;

    private static Analysis.BoundType? TakeBranchSlot()
    {
        var slot = _branchSlot;
        _branchSlot = null;
        return slot;
    }

    private static Analysis.BoundType? UntargetedJoinOf(AstNode branching)
    {
        if (_typeAnalysis is not { } analysis || branching is not (IfExpr or MatchExpr or TableExpr))
            return null;
        var recorded = SourceTypeOf(branching);
        if (recorded?.Identity is Analysis.BoundTypeIdentity.BuiltIn { Name: "ValidationError" })
            return null;
        if (recorded is not null
            && Analysis.Binding.ResultFlow.Leaves(branching).Any(result =>
                result is not (ReturnStatement or RejectStatement)
                && (SourceTypeOf(result) is not { } own
                    || !Analysis.ModuleAnalysis.SameType(own, recorded))))
            return recorded;
        // Else the join the typing pass judged the results at.
        return analysis.Typed.JoinAt(branching) is { Agrees: true, Unknown: false } join ? join.Type : null;
    }

    private static string EmitBranchValue(AstNode body, Analysis.BoundType? slot)
    {
        if (slot is null)
            return Emit(body);
        var value = body is ExprStatement { Expression: var inner } ? inner : body;
        var emitted = EmitThroughAliases(value, slot) ?? EmitCoerced(value, slot);
        if (_typeAnalysis is { } traitAnalysis
            && Analysis.Binding.ResultFlow.Branches(value)
            && Analysis.TraitConformance.TraitOf(slot, traitAnalysis) is not null)
        {
            emitted = $"(({CommonEmitter.SpellBoundType(slot, BoundTypeNamespace)})({emitted}))";
        }
        return emitted;
    }

    private static string? EmitBranchesAtSlot(AstNode value, Analysis.BoundType target)
    {
        if (!Analysis.Binding.ResultFlow.Branches(value)
            || SourceTypeOf(value) is { } source && Analysis.ModuleAnalysis.SameType(source, target)
               && !BytesListResult(value, target))
        {
            return null;
        }
        return EmitResultsAtSlot(value, target);
    }

    private static bool BytesListResult(AstNode value, Analysis.BoundType target) =>
        _typeAnalysis?.ResolveBaseType(target)?.Base.Identity
            is Analysis.BoundTypeIdentity.BuiltIn { Name: "Bytes" }
        && Analysis.Binding.ResultFlow.Leaves(value).Any(leaf =>
            leaf is ListExpr);

    private static string EmitResultsAtSlot(AstNode value, Analysis.BoundType slot)
    {
        _branchSlot = slot;
        try
        {
            return Emit(value);
        }
        finally
        {
            _branchSlot = null;
        }
    }

    private static string EmitIfExpr(IfExpr ife, Func<AstNode, string>? emitBranch = null)
    {
        var slot = TakeBranchSlot() ?? (emitBranch is null ? UntargetedJoinOf(ife) : null);
        if (emitBranch is null && slot is not null)
            emitBranch = branch => EmitBranchValue(branch, slot);
        emitBranch ??= Emit;
        if (!_emitBranchTracking)
            return $"({Emit(ife.Condition)} ? {emitBranch(ife.ThenBranch)} : {emitBranch(ife.ElseBranch)})";

        var branchId = NextBranchId();
        BranchTableCollector.Record(new EmittedBranchSite(branchId, BranchSiteKind.If, ife.Location,
        [
            new BranchOutcome(1, ife.ThenBranch.Location, ife.ThenBranch.End),
            new BranchOutcome(0, ife.ElseBranch.Location, ife.ElseBranch.End),
        ]));
        var condition = EmitCondition(ife.Condition);
        var thenValue = EmitRecordedOutcome(branchId, 1, ife.ThenBranch, emitBranch);
        var elseValue = EmitRecordedOutcome(branchId, 0, ife.ElseBranch, emitBranch);
        return $"({condition} ? {thenValue} : {elseValue})";
    }

    private static string EmitMatch(MatchExpr match, Func<AstNode, string>? emitArm = null,
        string? orderedResultType = null)
    {
        var slot = TakeBranchSlot() ?? (emitArm is null ? UntargetedJoinOf(match) : null);
        if (emitArm is null && slot is not null)
            emitArm = body => EmitBranchValue(body, slot);
        var matchBranchId = _emitBranchTracking ? NextBranchId() : 0;
        var liveArms = LiveArms(match);
        if (_emitBranchTracking) RecordMatchSite(matchBranchId, match, liveArms);
        var subject = EmitMatchSubject(match);
        if (CanEmitDirectBooleanSwitch(match, liveArms))
            return EmitDirectBooleanMatch(
                match, liveArms, subject, matchBranchId, emitArm);

        var subjectName = NextMatchTemp("subject");
        var resultType = orderedResultType ?? (slot is { } target
            ? CommonEmitter.SpellBoundType(MatchLocalResultType(target), BoundTypeNamespace)
            : BranchResultType(match, [.. liveArms.Select(live => live.Arm.Body)]));
        return EmitOrderedValue(
            [new OrderedSubject(MatchSubjectType(match), subjectName, subject, HandlingIntentMergeStatement(match, subjectName))],
            MatchArms(match, liveArms, subjectName), resultType, matchBranchId, emitArm);
    }

    private static string? HandlingIntentMergeStatement(MatchExpr match, string subjectName) =>
        _intentsBagInScope && Analysis.RejectionSites.HandlingOf(match) is { SubjectEmits: true }
            ? $"if (!{subjectName}.IsError) __intents.AddRange({subjectName}.Value.Intents);"
            : null;

    private static string BranchResultType(AstNode branching, IReadOnlyList<AstNode> bodies)
    {
        if (_typeAnalysis is not { } analysis)
            return EmittedTypeOf(branching);
        var contextual = analysis.Typed.TypeOf(branching);
        if (contextual?.Identity is Analysis.BoundTypeIdentity.BuiltIn { Name: "ValidationError" })
            return EmittedTypeOf(branching);
        if (analysis.Typed.JoinAt(branching) is { Agrees: true, Unknown: false, Type: { } joined })
            return CommonEmitter.SpellBoundType(MatchLocalResultType(joined), BoundTypeNamespace);
        var armTypes = bodies
            .Select(body => body is ExprStatement { Expression: var expression } ? expression : body)
            .Select(analysis.Typed.TypeOf)
            .OfType<Analysis.BoundType>()
            .ToList();
        return armTypes.Count == bodies.Count
               && Analysis.Binding.ExpressionTypes.CommonType(armTypes, analysis) is { } common
            ? CommonEmitter.SpellBoundType(MatchLocalResultType(common), BoundTypeNamespace)
            : contextual is { } typed
                ? CommonEmitter.SpellBoundType(MatchLocalResultType(typed), BoundTypeNamespace)
                : EmittedTypeOf(branching);
    }

    private static Analysis.BoundType MatchLocalResultType(Analysis.BoundType type) =>
        type is
        {
            Identity: Analysis.BoundTypeIdentity.BuiltIn { Name: "Result" },
            TypeArguments: [var success, _],
        }
            ? success
            : type;

    private static string MatchSubjectType(MatchExpr match)
    {
        if (Analysis.RejectionSites.HandlingOf(match) is { } handling)
        {
            var success = CommonEmitter.ResolveType(handling.Success);
            if (handling.SubjectEmits)
                success = $"{EmittedTypeNames.DomainOutcome}<{success}>";
            var errors = handling.Owners is null
                         && _typeAnalysis?.ErrorDomainOf(handling) is { IsAliasRejection: true } domain
                ? GroupTypeName(domain)
                : QualifyHandlingError(handling);
            return $"{EmittedTypeNames.Result}<{success}, {errors}>";
        }
        if (match.EmissionSubjectType is Analysis.BoundType emitted)
            return CommonEmitter.SpellBoundType(emitted, BoundTypeNamespace);
        if (SourceTypeOf(match.Subject) is { } subject)
            return CommonEmitter.ResolveType(subject);
        return (_typeAnalysis?.Typed.TypeOf(match.Subject) ?? PatternSubjectTypeOf(match.Subject)) is { } bound
            ? CommonEmitter.ResolveType(bound)
            : UntypedFragment;
    }

    private static string QualifyHandlingError(RejectionHandling handling)
    {
        if (handling.ErrorsModule is not { } module || BoundTypeNamespace(module) is not { } ns)
            return CommonEmitter.ResolveType(handling.Errors);
        return ns.Length == 0
            ? $"global::{handling.Errors.Name}"
            : $"global::{ns}.{handling.Errors.Name}";
    }

    private static string EmitDirectBooleanMatch(
        MatchExpr match,
        IReadOnlyList<(MatchArm Arm, int Index)> liveArms,
        string subject,
        int matchBranchId,
        Func<AstNode, string>? emitArm)
    {
        var arms = liveArms.Select(item =>
            $"{EmitArmPattern(match, item.Arm.Pattern)} => "
            + EmitRecordedOutcome(matchBranchId, item.Index, item.Arm.Body, emitArm));
        return $"({subject} switch {{ {string.Join(", ", arms)} }})";
    }

    private static string EmitArmPattern(MatchExpr match, AstNode pattern)
    {
        if (Analysis.RejectionSites.HandlingOf(match) is not { } handling
            || pattern is IdentifierExpr { Name: "_" })
            return EmitPatternOver(
                pattern, match.Subject, match.EmissionSubjectType as Analysis.BoundType);
        var valueMember = handling.SubjectEmits ? "Value.Result" : "Value";
        if (Analysis.RejectionSites.ValueBinding(handling, pattern) is { } binding)
            return $"{{ IsError: false, {valueMember}: {BinderPattern(binding, CommonEmitter.EscapeCSharpIdentifier(binding.Name))} }}";
        if (!Analysis.RejectionSites.IsValueArm(handling, pattern, _typeAnalysis))
            return handling.Owners is null
                ? $"{{ IsError: true, Error: {EmitPattern(pattern)} }}"
                : $"{{ IsError: true, Error: {{ Kind: {EmitPattern(pattern)} }} }}";
        var success = _typeAnalysis?.BindType(handling.Success);
        var primitive = success is null ? null : _typeAnalysis?.ResolveBaseType(success)?.Base;
        if (handling.SuccessAliasHops > 0
            && pattern is BindingPattern { Case: ConstructExpr caseCtor } recordBinding
            && primitive is not null && _typeAnalysis?.IsRecord(primitive) == true
            && _typeAnalysis.Typed.ScalarPatternOf(caseCtor) is null)
        {
            var inner = EmitPattern(caseCtor, primitive);
            for (var i = 0; i < handling.SuccessAliasHops; i++)
                inner = $"{{ Value: {inner} }}";
            var bound = BinderPattern(
                recordBinding.Name, CommonEmitter.EscapeCSharpIdentifier(recordBinding.Name.Name));
            return $"{{ IsError: false, {valueMember}: {bound} and {inner} }}";
        }
        var value = EmitPattern(pattern, primitive);
        for (var i = 0; i < handling.SuccessAliasHops; i++)
            value = $"{{ Value: {value} }}";
        return $"{{ IsError: false, {valueMember}: {value} }}";
    }

    internal static string EmitTransitionPattern(AstNode pattern) =>
        EmitPattern(pattern, _typeAnalysis?.Typed.PatternSlotOf(pattern));

    private static string EmitPattern(AstNode pattern, Analysis.BoundType? target = null) => pattern switch
    {
        _ when TypeUnionCasePattern(pattern, target) is { } wrapped => wrapped,
        _ when EmitNumericPattern(pattern, target) is { } numericPattern => numericPattern,
        IdentifierExpr { Name: "_" } => "_",
        // A lowercase name binds the value at its position (#1241, D16).
        IdentifierExpr id when Analysis.Binding.ExpressionTypes.IsBinder(id) =>
            BinderPattern(id, CommonEmitter.EscapeCSharpIdentifier(id.Name)),
        IdentifierExpr id => id.Name,
        BindingPattern binding => EmitBindingPattern(binding, target),
        QualifiedIdentifierExpr qid when SubjectInstance(target, qid.Parts) is { } instance =>
            $"{instance}.Variants.{qid.Parts[^1]}",
        QualifiedIdentifierExpr qid =>
            string.Join(
                ".", qid.Parts.Skip(1).Prepend(MapVariantOwner(qid.Parts[0]))),
        LiteralExpr lit when lit.Kind is LiteralKind.Integer or LiteralKind.Decimal
            && PatternNumericType(target) is { } numeric =>
            EmitNumericLiteralForTarget(numeric, lit),
        LiteralExpr lit => EmitLiteral(lit),
        UnaryExpr { Operator: "-", Operand: LiteralExpr lit }
            when PatternNumericType(target) is { } numeric
                 && Analysis.MatchPatternPolicy.MatchPatternPolicyFunctions.ClassOfType(numeric)
                    is Analysis.MatchPatternPolicy.ScalarClass.Variants.Fractional =>
            "-" + lit.RawValue + "m",
        UnaryExpr { Operator: "-" } unary when true => EmitUnary(unary),
        BinaryExpr { Operator: ">=" } bin => $">= {EmitPattern(bin.Right, target)}",
        BinaryExpr { Operator: "<=" } bin => $"<= {EmitPattern(bin.Right, target)}",
        BinaryExpr { Operator: ">" } bin => $"> {EmitPattern(bin.Right, target)}",
        BinaryExpr { Operator: "<" } bin => $"< {EmitPattern(bin.Right, target)}",
        CallExpr call when EmitPositionalVariantPattern(call, target) is { } positional => positional,
        CallExpr call => $"{Emit(call.Target)}({string.Join(", ", call.Arguments.Select(Emit))})",
        ConstructExpr ctor when EmitScalarMemberPattern(ctor, target) is { } scalar => scalar,
        ConstructExpr ctor => EmitVariantPropertyPattern(ctor),
        SomeExpr some => $"{{ IsSome: true, Value: {OptionPayloadPattern(some.Value, OptionPayloadTarget(target))} }}",
        NoneExpr => "{ IsSome: false }",
        _ => Emit(pattern)
    };

    private static string? EmitAtTypeUnion(AstNode value, Analysis.BoundType slot, bool typeUntypedNone)
    {
        if (_typeAnalysis is not { } analysis || TypeUnionAt(slot) is not { } at)
            return null;
        if (Analysis.Binding.ResultFlow.Branches(value))
            return SourceTypeOf(value) is { } joined && Analysis.ModuleAnalysis.SameType(joined, slot)
                && !Analysis.Binding.ResultFlow.Leaves(value).Any(leaf => SourceTypeOf(leaf) is { } own
                    && !Analysis.ModuleAnalysis.SameType(own, slot))
                ? null
                : EmitResultsAtSlot(value, slot);
        if (SourceTypeOf(value) is not { } source
            || Analysis.ModuleAnalysis.SameType(source, slot)
            || Analysis.Binding.ConversionLattice.TypeCaseFit(source, slot, analysis) is not { } fit)
            return null;
        var chosen = fit.Fit switch
        {
            Analysis.ConversionLatticePolicy.CaseFit.Variants.OwnType => fit.Cases.First(c => c.Step is Analysis.Binding.Conversion.None),
            Analysis.ConversionLatticePolicy.CaseFit.Variants.Converted => fit.Cases.Single(),
            _ => default,
        };
        if (chosen.Type is null)
            return null;
        var node = value is ExprStatement { Expression: var statement } ? statement : value;
        var spelled = SpelledConversions;
        var before = spelled?.Count ?? 0;
        var inner = EmitCoerced(value, chosen.Type, typeUntypedNone);
        if (fit.Cases.Any(c => !Analysis.ModuleAnalysis.SameType(c.Type, chosen.Type)
                && c.Type.Identity is Analysis.BoundTypeIdentity.Declared
                && analysis.ResolveBaseType(c.Type)?.Base.Identity is Analysis.BoundTypeIdentity.BuiltIn)
            && Analysis.Binding.WholeNumberConstants.TryLiteral(value, out _)
            && chosen.Type.Identity is Analysis.BoundTypeIdentity.BuiltIn)
            inner = $"({CommonEmitter.ResolveType(chosen.Type)})({inner})";
        if (spelled is not null)
        {
            for (var i = spelled.Count - 1; i >= before; i--)
                if (ReferenceEquals(spelled[i].Node, node)) spelled.RemoveAt(i);
            var recorded = analysis.Typed.ConversionChecked(node, source, slot);
            spelled.Add(new SpelledConversion(node, source, slot,
                recorded ?? Analysis.Binding.ConversionLattice.Between(source, slot, analysis), recorded is not null, analysis));
        }
        return $"new {CommonEmitter.SpellBoundType(at.Union, BoundTypeNamespace)}({inner})";
    }

    private static (Analysis.BoundType Union, Analysis.VariantDomain Domain)? TypeUnionAt(Analysis.BoundType? target)
    {
        if (target is null || _typeAnalysis is not { } analysis
            || analysis.ResolveBaseType(target)?.Base is not { } union
            || analysis.VariantDomainOf(union, analysis.VariantInjectionScope()) is not { HasTypeCases: true } domain)
            return null;
        return (union, domain);
    }

    private static string? TypeUnionCasePattern(AstNode pattern, Analysis.BoundType? target)
    {
        if (TypeUnionAt(target) is not { } at)
            return null;
        if (pattern is BindingPattern binding)
        {
            if (binding.Case is IdentifierExpr { Name: "_" }
                || TypeUnionCaseInner(binding.Case, at.Union, at.Domain) is not { } matched)
                return null;
            return ValuePattern(at.Union, $"{matched} {CommonEmitter.EscapeCSharpIdentifier(binding.Name.Name)}");
        }
        return TypeUnionCaseInner(pattern, at.Union, at.Domain) is { } inner
            ? ValuePattern(at.Union, inner)
            : null;
    }

    // TypeUnionAt resolved the union to a declaration with type cases.
    private static string ValuePattern(Analysis.BoundType union, string casePattern) =>
        TypeUnionValuePattern((UnionDecl)_typeAnalysis!.ResolvedDeclarationOf(union)!.Declaration, casePattern);

    internal static string TypeUnionValuePattern(UnionDecl union, string casePattern) =>
        union.TypeCases.Count > 0 ? $"{{ Value: {casePattern} }}" : casePattern;

    internal static string? TypeCaseValueType(TypeRef union, string caseName)
    {
        if (_typeAnalysis is not { } analysis
            || analysis.BindType(union) is not { } bound
            || analysis.CaseTypeOf(bound, caseName, analysis.VariantInjectionScope()) is not { } caseType
            || caseType.Identity is Analysis.BoundTypeIdentity.Case)
            return null;
        return CommonEmitter.SpellBoundType(caseType, BoundTypeNamespace);
    }

    internal static UnionDecl? UnionDeclarationOf(TypeRef union) =>
        _typeAnalysis is { } analysis && analysis.BindType(union) is { } bound
            ? analysis.ResolvedDeclarationOf(bound)?.Declaration as UnionDecl
            : null;

    private static string? TypeUnionCaseInner(AstNode pattern, Analysis.BoundType union, Analysis.VariantDomain domain)
    {
        var name = pattern is TypeCasePattern typeCasePattern
            ? Analysis.UnionCases.NameOf(typeCasePattern.Type)
            : Analysis.MatchArmSubsumption.VariantName(pattern);
        if (name is null || !domain.Declares(name) || _typeAnalysis is not { } analysis)
            return null;
        return TypeUnionCaseValue(pattern, domain.CaseName(name), union, domain, analysis);
    }

    internal static string? CaseHoldingPattern(Analysis.BoundType union, string caseName, string binder)
    {
        if (_typeAnalysis is not { } analysis
            || analysis.ResolveBaseType(union)?.Base is not { } resolved
            || analysis.VariantDomainOf(resolved, analysis.VariantInjectionScope()) is not { } domain
            || analysis.CaseTypeOf(
                resolved, domain.CaseName(caseName), analysis.VariantInjectionScope()) is not { } caseType
            || analysis.ResolvedDeclarationOf(resolved)?.Declaration is not UnionDecl declaration)
            return null;
        var held = $"{CommonEmitter.SpellBoundType(caseType, BoundTypeNamespace)} {binder}";
        return declaration.TypeCases.Count > 0
            ? $"{CommonEmitter.SpellBoundType(resolved, BoundTypeNamespace)} {TypeUnionValuePattern(declaration, held)}"
            : held;
    }

    private static string? TypeUnionCaseValue(
        AstNode pattern, string name, Analysis.BoundType union, Analysis.VariantDomain domain, Analysis.ModuleAnalysis analysis)
    {
        if (analysis.CaseTypeOf(union, name, analysis.VariantInjectionScope()) is not { } caseType)
            return null;
        var spelled = CommonEmitter.SpellBoundType(caseType, BoundTypeNamespace);
        if (domain.TypeCaseOf(name) is not null)
        {
            if (pattern is not ConstructExpr construct)
                return spelled;
            var declared = analysis.ResolvedDeclarationOf(caseType)?.Declaration switch
            {
                ShapeDecl shape => shape.Fields,
                EntityDecl entity => entity.Fields,
                _ => (IReadOnlyList<FieldDecl>)Array.Empty<FieldDecl>(),
            };
            var resolved = analysis.ResolveBaseType(caseType);
            var hops = resolved?.AliasHops ?? 0;
            var fields = EmitPropertyPattern(
                hops > 0 ? CommonEmitter.SpellBoundType(resolved!.Base, BoundTypeNamespace) : spelled,
                construct.Assignments.Select(a =>
                {
                    var field = a.Path[a.Path.Count - 1];
                    return (field, declared.FirstOrDefault(f => f.Name == field)?.Type, a.Value);
                }));
            if (hops == 0)
                return fields;
            for (var hop = 1; hop < hops; hop++)
                fields = $"{{ Value: {fields} }}";
            return $"{spelled} {{ Value: {fields} }}";
        }
        var payload = domain.PayloadOf(name) ?? [];
        return pattern switch
        {
            ConstructExpr construct => EmitPropertyPattern(spelled, construct.Assignments.Select(a =>
            {
                var field = a.Path[a.Path.Count - 1];
                return (field, payload.FirstOrDefault(f => f.Name == field)?.Type, a.Value);
            })),
            CallExpr call when call.Arguments.Count == payload.Count && payload.Count > 0 =>
                EmitPropertyPattern(spelled, payload.Select((f, i) => (f.Name, (TypeRef?)f.Type, call.Arguments[i]))),
            _ => spelled,
        };
    }

    private static string? EmitNumericPattern(AstNode pattern, Analysis.BoundType? target)
    {
        if (PatternNumericType(target) is not { } numericType) return null;
        var comparison = ComparisonPatterns.AsLeadingOperatorPattern(pattern);
        var operand = comparison?.Operand ?? pattern;
        var literal = Analysis.Binding.ExpressionTypes.AsNumericLiteral(operand)
            ?? (operand is LiteralExpr { Kind: LiteralKind.HexByte } hex ? hex : null);
        if (literal is null)
        {
            if (_armMemberTests is not { } computedTests
                || operand is not BinaryExpr { Operator: "+" or "-" or "*" or "/" }) return null;
            var computedName = $"__m{_scalarPatternCounter++}";
            var computedHops = target is null ? 0 : _typeAnalysis?.ResolveBaseType(target)?.AliasHops ?? 0;
            computedTests.Add($"((global::Trulic.Runtime.Rational)({UnwrapAlias(computedName, computedHops)})) {comparison?.Operator ?? "=="} ((global::Trulic.Runtime.Rational)({Emit(operand)}))");
            return CommonEmitter.ResolveType(target!) + " " + computedName;
        }
        var isWhole = Analysis.Binding.WholeNumberConstants.TryLiteral(operand, out var whole);
        var hops = target is null ? 0 : _typeAnalysis?.ResolveBaseType(target)?.AliasHops ?? 0;
        if (numericType == "Integer" && isWhole && whole >= long.MinValue && whole <= long.MaxValue)
        {
            var longLiteral = FormatLongPatternLiteral(whole);
            var direct = comparison is { } op ? $"{op.Operator} {longLiteral}" : longLiteral;
            for (var hop = 0; hop < hops; hop++)
                direct = $"{{ Value: {direct} }}";
            return direct;
        }
        if (_armMemberTests is not { } tests) return null;
        var digits = isWhole ? whole.ToString(System.Globalization.CultureInfo.InvariantCulture) : literal.RawValue;
        var sign = !isWhole && operand is UnaryExpr { Operator: "-" } ? "-" : "";
        var name = $"__m{_scalarPatternCounter++}";
        var actual = UnwrapAlias(name, hops);
        tests.Add($"((global::Trulic.Runtime.Rational)({actual})) {comparison?.Operator ?? "=="} global::Trulic.Runtime.Rational.ParseExact(\"{sign}{digits}\")");
        return CommonEmitter.ResolveType(target!) + " " + name;
    }

    private static string FormatLongPatternLiteral(System.Numerics.BigInteger value) =>
        value == long.MinValue
            ? "long.MinValue"
            : value.ToString(System.Globalization.CultureInfo.InvariantCulture) + "L";

    private static string? PatternNumericType(Analysis.BoundType? target)
    {
        var name = target is null
            ? null
            : _typeAnalysis?.ResolveBaseType(target)?.Base.Type.Name ?? target.Type.Name;
        return name is not null && Analysis.Binding.ConversionLattice.IsNumeric(name) ? name : null;
    }

    private static Analysis.BoundType? OptionPayloadTarget(Analysis.BoundType? target) =>
        target is not null
        && _typeAnalysis?.ResolveBaseType(target)?.Base is
            {
                Identity: Analysis.BoundTypeIdentity.BuiltIn { Name: "Option" },
                TypeArguments: [var payload],
            }
            ? payload
            : null;

    private static string EmitBindingPattern(BindingPattern binding, Analysis.BoundType? target)
    {
        var name = CommonEmitter.EscapeCSharpIdentifier(binding.Name.Name);
        var declared = BinderPattern(binding.Name, name);
        if (binding.Case is IdentifierExpr { Name: "_" })
            return declared;
        if (binding.Case is ConstructExpr scalarCase
            && EmitScalarMemberPattern(scalarCase, target, binding.Name) is { } scalar)
            return scalar;
        var matched = EmitPattern(binding.Case, target);
        var type = EmittedTypeOf(binding.Name);
        if (string.Equals(matched, type, StringComparison.Ordinal))
            return declared;
        if (matched.StartsWith(type + " {", StringComparison.Ordinal))
            return $"{matched} {name}";
        return $"{declared} and {matched}";
    }

    private static string BinderPattern(IdentifierExpr binder, string name) =>
        $"{EmittedTypeOf(binder)} {name}";

    private static string OptionPayloadPattern(
        AstNode payload, Analysis.BoundType? target) => payload switch
    {
        IdentifierExpr { Name: "_" } => "_",
        IdentifierExpr id => BinderPattern(id, CommonEmitter.EscapeCSharpIdentifier(id.Name)),
        _ => EmitPattern(payload, target),
    };

    private static string? EmitPositionalVariantPattern(CallExpr call, Analysis.BoundType? subject = null)
    {
        if (PatternTargetVariantName(call.Target) is not { } simpleName) return null;
        var owner = Analysis.Binding.ExpressionTypes.PatternUnionOwner(call.Target, _typeAnalysis);
        var variant = owner is not null
            ? ResolveVariantFactory($"{owner}.{simpleName}")
            : AmbiguousBareVariantNames.Contains(simpleName)
                ? null
                : ResolveVariantFactory(simpleName);
        if (variant is not { } resolved) return null;
        if (resolved.Fields.Count != call.Arguments.Count) return null;

        var emittedOwner = (call.Target is QualifiedIdentifierExpr { Parts: var targetParts }
                ? SubjectInstance(subject, targetParts)
                : SubjectInstance(subject, [resolved.OwnerName, resolved.VariantName]))
            ?? (owner?.StartsWith("global::", StringComparison.Ordinal) == true
                ? owner
                : MapVariantOwner(resolved.OwnerName));
        var typeName = $"{emittedOwner}.Variants.{resolved.VariantName}";
        return resolved.Fields.Count == 0
            ? typeName
            : EmitPropertyPattern(
                typeName,
                resolved.Fields.Select((f, i) => (f.Name, (TypeRef?)FieldTypeAt(call, f.Name, f.Type), call.Arguments[i])));
    }

    private static string? PatternTargetVariantName(AstNode target) => target switch
    {
        IdentifierExpr id => id.Name,
        QualifiedIdentifierExpr qid => qid.Parts[qid.Parts.Count - 1],
        _ => null,
    };

    [System.ThreadStatic]
    private static List<string>? _armMemberTests;

    [System.ThreadStatic]
    private static int _scalarPatternCounter;

    private static (string Pattern, string When) EmitArm(Func<string> emit, AstNode? guard)
    {
        var outer = _armMemberTests;
        _armMemberTests = [];
        try
        {
            var pattern = emit();
            var tests = _armMemberTests;
            if (guard is not null)
                tests.Add(tests.Count == 0 ? EmitGuard(guard) : $"({EmitGuard(guard)})");
            return (pattern, tests.Count == 0 ? "" : $" when {string.Join(" && ", tests)}");
        }
        finally
        {
            _armMemberTests = outer;
        }
    }

    private static string? EmitScalarMemberPattern(
        ConstructExpr ctor, Analysis.BoundType? target, IdentifierExpr? wholeName = null)
    {
        if (_typeAnalysis is not { } analysis
            || analysis.Typed.ScalarPatternOf(ctor) is not { } meaning)
            return null;
        var tests = _armMemberTests
            ?? throw new InvalidOperationException($"a field pattern over `{ctor.Type.Name}` outside a match arm");
        var written = target ?? meaning.Position;
        var scalar = meaning.Scalar;
        var value = $"__m{_scalarPatternCounter++}";
        var writtenHops = analysis.ResolveBaseType(written)?.AliasHops ?? 0;
        var receiver = UnwrapAlias(value, writtenHops);
        if (wholeName is not null)
        {
            var nameHops = analysis.Typed.TypeOf(wholeName) is { } named
                ? analysis.ResolveBaseType(named)?.AliasHops ?? 0
                : writtenHops;
            tests.Add($"{UnwrapAlias(value, Math.Max(0, writtenHops - nameHops))} is "
                + BinderPattern(wholeName, CommonEmitter.EscapeCSharpIdentifier(wholeName.Name)));
        }
        foreach (var assignment in ctor.Assignments)
        {
            if (assignment.Value is IdentifierExpr { Name: "_" })
                continue;
            var member = assignment.Path[^1];
            var read = EmitScalarMember(receiver, scalar, member);
            var nested = _armMemberTests = [];
            string pattern;
            try
            {
                pattern = assignment.Value is IdentifierExpr binder
                          && Analysis.Binding.ExpressionTypes.IsBinder(binder)
                    ? BinderPattern(binder, CommonEmitter.EscapeCSharpIdentifier(binder.Name))
                    : EmitPattern(assignment.Value,
                        Analysis.ScalarMemberPatterns.MemberTypeOf(scalar, member, assignment.Location, analysis));
            }
            finally
            {
                _armMemberTests = tests;
            }
            tests.Add($"{read} is {pattern}");
            tests.AddRange(nested);
        }
        return $"{CommonEmitter.ResolveType(written)} {value}";
    }

    private static string EmitScalarMember(string receiver, Analysis.BoundType scalar, string member) =>
        Analysis.TemporalMembers.Of(scalar.Type.Name, member) is { Arity: 0 } temporal
            ? FormatTemporal(temporal.Shape, receiver)
            : member switch
            {
                "Length" => EmitLength(receiver, scalar),
                "Text" => EmitTextProjection(receiver, scalar),
                _ => throw new InvalidOperationException(
                    $"a pattern reads no member `{member}` of a `{scalar.Type.Name}`"),
            };

    private static string EmitVariantPropertyPattern(ConstructExpr ctor)
    {
        var variant = ctor.Type.Name.Contains(".Variants.", StringComparison.Ordinal)
            ? ResolveVariantFactory(ctor.Type.Name, ctor)
            : null;
        var unionInstance = variant is not null
            && _typeAnalysis?.Typed.TypeOf(ctor) is { TypeArguments.Count: > 0 } instance
            && _typeAnalysis.GenericUnionOf(instance) is not null
                ? _typeAnalysis.ResolveBaseType(instance)?.Base ?? instance
                : null;
        var aggregateInstance = variant is null
            && ctor.Type.TypeArgs.Count == 0
            && _typeAnalysis?.ConstructType(ctor.Type) is { } writtenAggregate
            && _typeAnalysis.ResolveBaseType(writtenAggregate) is
                { AliasHops: 0, Base: var writtenAggregateBase }
            && _typeAnalysis.Typed.TypeOf(ctor) is { } typedAggregateSubject
            && _typeAnalysis.ResolveBaseType(typedAggregateSubject)?.Base is
                { TypeArguments.Count: > 0 } typedAggregate
            && writtenAggregateBase.Identity == typedAggregate.Identity
            && _typeAnalysis.DeclarationOf(typedAggregate)?.Declaration is ShapeDecl or EntityDecl
                ? typedAggregate
                : null;
        var typeName = variant is { } resolvedVariant
            ? unionInstance is not null
                ? $"{CommonEmitter.SpellBoundType(unionInstance, BoundTypeNamespace)}.Variants.{resolvedVariant.VariantName}"
                : ctor.Type.Name.StartsWith("global::", StringComparison.Ordinal)
                    ? ctor.Type.Name
                    : $"{MapVariantOwner(resolvedVariant.OwnerName)}.Variants.{resolvedVariant.VariantName}"
            : aggregateInstance is not null
                ? CommonEmitter.SpellBoundType(aggregateInstance, BoundTypeNamespace)
                : CommonEmitter.ResolveType(ctor.Type);
        var declaredFields = variant?.Fields
            ?? (_constructFieldTypes is not null
                && _constructFieldTypes.TryGetValue(ctor.Type.Name, out var aggregateFields)
                    ? aggregateFields
                    : Array.Empty<FieldDecl>());
        var boundAggregate = variant is null
            && _typeAnalysis?.Typed.TypeOf(ctor) is { } owner
            && _typeAnalysis.ResolveBaseType(owner)?.Base is
                { Identity: Analysis.BoundTypeIdentity.Declared declaration } aggregate
            && _typeAnalysis.DeclarationOf(aggregate)?.Declaration is ShapeDecl or EntityDecl
            && string.Equals(ctor.Type.Name,
                CommonEmitter.ResolveDeclaredTypeName(declaration.ModuleName, declaration.Name), StringComparison.Ordinal);
        return EmitPropertyPattern(
            typeName,
            ctor.Assignments.Select(a =>
            {
                var name = a.Path[a.Path.Count - 1];
                var fieldType = declaredFields.FirstOrDefault(f => f.Name == name)?.Type;
                if (fieldType is not null)
                    fieldType = FieldTypeAt(ctor, name, fieldType);
                return (name, fieldType, a.Value);
            }),
            useBoundSlots: boundAggregate);
    }

    private static string EmitPropertyPattern(
        string typeName, IEnumerable<(string Field, TypeRef? Type, AstNode Pattern)> fields,
        bool useBoundSlots = false)
    {
        var parts = fields.Select(f =>
        {
            var field = f.Field;
            var target = f.Type is not null ? _typeAnalysis?.BindType(f.Type)
                : useBoundSlots ? _typeAnalysis?.Typed.PatternSlotOf(f.Pattern)
                : null;
            if (PatternNeedsPrimitive(f.Pattern) && target is not null
                && _typeAnalysis?.ResolveBaseType(target) is { AliasHops: > 0 } resolved)
            {
                field += string.Concat(Enumerable.Repeat(".Value", resolved.AliasHops));
                target = resolved.Base;
            }
            var pattern = f.Pattern switch
            {
                IdentifierExpr { Name: "_" } => "_",
                IdentifierExpr id => BinderPattern(id, Emit(id)),
                _ => EmitPattern(f.Pattern, target),
            };
            return $"{field}: {pattern}";
        });
        return $"{typeName} {{ {string.Join(", ", parts)} }}";
    }

    private static bool PatternNeedsPrimitive(AstNode pattern) =>
        ComparisonPatterns.IsLeadingOperatorPattern(pattern)
        || pattern is LiteralExpr;

    private static string EmitTableAtSlot(TableExpr table, Analysis.BoundType slot)
    {
        _branchSlot = slot;
        try
        {
            return EmitTable(table);
        }
        finally
        {
            _branchSlot = null;
        }
    }

    private static string EmitConstruct(ConstructExpr ctor) =>
        EmitConstruct(ctor, (value, target) => EmitCoerced(value, target));

    private static string EmitConstruct(
        ConstructExpr ctor, Func<AstNode, TypeRef?, string> emitValue)
    {
        var resolvedConstruct = _typeAnalysis?.ConstructType(ctor.Type);
        var resolvedFields = resolvedConstruct is null
            ? null
            : _typeAnalysis?.ConstructFields(ctor.Type);
        var typedCase = resolvedFields is null ? TypedVariantFactory(ctor) : null;
        var isKnownShapeOrEntity = resolvedFields is not null
            || typedCase is null && (_constructFieldTypes?.ContainsKey(ctor.Type.Name) ?? false);
        var spelledFactory = isKnownShapeOrEntity || !ctor.Type.Name.Contains('.') ? null : ResolveSpelledVariantFactory(ctor.Type.Name);
        var typedFactory = isKnownShapeOrEntity || spelledFactory is not null ? null : typedCase;
        if (!isKnownShapeOrEntity
            && (spelledFactory ?? typedFactory?.Factory ?? ResolveBareVariantFactory(ctor.Type.Name)) is { } vf)
        {
            var byName = new Dictionary<string, AstNode>(StringComparer.Ordinal);
            foreach (var a in ctor.Assignments)
                if (a.Path.Count == 1)
                    byName[a.Path[0]] = a.Value;
            var unionInstance = _typeAnalysis?.Typed.TypeOf(ctor) is { TypeArguments.Count: > 0 } typedInstance
                && _typeAnalysis.GenericUnionOf(typedInstance) is not null
                    ? _typeAnalysis.ResolveBaseType(typedInstance)?.Base ?? typedInstance
                    : null;
            var ordered = new List<string>(vf.Fields.Count);
            var allFound = true;
            foreach (var f in vf.Fields)
            {
                if (!byName.TryGetValue(f.Name, out var value)) { allFound = false; break; }
                ordered.Add(emitValue(value, FieldTypeAt(ctor, f.Name, f.Type)));
            }
            var holder = ctor.Type.Name.IndexOf(".Variants.", StringComparison.Ordinal);
            if (allFound)
                return (unionInstance is not null
                        ? CommonEmitter.SpellBoundType(unionInstance, BoundTypeNamespace)
                        : typedFactory is { Owner: var typedOwner }
                            ? typedOwner
                        : holder > 0 && ctor.Type.Name.StartsWith("global::", StringComparison.Ordinal)
                            ? ctor.Type.Name[..holder]
                            : MapVariantOwner(vf.OwnerName))
                    + $".{vf.VariantName}({string.Join(", ", ordered)})";
        }

        var inferred = ctor.Type.TypeArgs.Count == 0
            && resolvedConstruct is not null
            && _typeAnalysis?.Typed.TypeOf(ctor) is { TypeArguments.Count: > 0 } instance
            && instance.Identity == resolvedConstruct.Identity
                ? instance
                : null;
        if (inferred is null && ctor.Type.TypeArgs.Count == 0 && resolvedConstruct is not null
            && _typeAnalysis?.DeclarationOf(resolvedConstruct) is { Arity: > 0 }
            && _typeAnalysis.Typed.HoleAtPlace(ctor) is not null)
            throw new InvalidOperationException(
                $"ExpressionEmitter reached `{TrulicExpressionFormatter.Format(ctor)}` with no type instance, "
                + "which the typing pass refused without a diagnostic");
        var typeName = inferred is not null
            ? CommonEmitter.SpellBoundType(inferred, BoundTypeNamespace)
            : resolvedConstruct is not null && ctor.Type.Name.Contains('.')
            ? CommonEmitter.SpellBoundType(resolvedConstruct, BoundTypeNamespace)
            : CommonEmitter.ResolveType(ctor.Type);

        if (ctor.Assignments.Count > 0 && ctor.Assignments[0].IsMapEntry)
        {
            // The written arguments, or the ones the typing pass inferred.
            IReadOnlyList<TypeRef>? arguments = ctor.Type.TypeArgs.Count == 2
                ? ctor.Type.TypeArgs
                : inferred is { TypeArguments: [var inferredKey, var inferredValue] }
                    ? [inferredKey.Type, inferredValue.Type]
                    : null;
            var built = new StringBuilder($"new {typeName}()");
            foreach (var entry in ctor.Assignments)
            {
                var key = arguments is null ? Emit(entry.Key!) : emitValue(entry.Key!, arguments[0]);
                var value = arguments is null ? Emit(entry.Value) : emitValue(entry.Value, arguments[1]);
                built.Append($".Set({key}, {value})");
            }
            return built.ToString();
        }

        var assignments = ctor.Assignments.Select(a =>
        {
            var path = string.Join(".", a.Path);
            var fieldType = a.Path.Count == 1
                ? resolvedFields?.FirstOrDefault(field => field.Name == a.Path[0])?.Type
                    ?? CommonEmitter.ResolveMemberType(ctor.Type, a.Path[0])
                    ?? LookupFieldType(ctor.Type.Name, a.Path[0])
                : null;
            if (fieldType is not null)
                fieldType = FieldTypeAt(ctor, a.Path[0], fieldType);
            return $"{path}: {emitValue(a.Value, fieldType)}";
        }).ToList();
        var accepted = AcceptedRecordPatterns(resolvedConstruct);
        if (accepted.Count > 0)
        {
            _landingEmitted = true;
            if (resolvedConstruct is not null)
                typeName = CommonEmitter.SpellBoundType(inferred ?? resolvedConstruct, BoundTypeNamespace);
            assignments.Add($"__accepts: static (object __k) => __k is {string.Join(" or ", accepted)}");
            return $"{typeName}.__Land({string.Join(", ", assignments)})";
        }
        return $"new {typeName}({string.Join(", ", assignments)})";
    }

    private static string EmitList(ListExpr list)
    {
        if (_numericListElementTargets is { } targets
            && targets.TryGetValue(
                new Analysis.Binding.ExpressionTypes.ExpressionSite(list.Location, list.End),
                out var target))
        {
            var type = CommonEmitter.ResolveType(target.Type);
            var coerced = string.Join(", ", list.Elements.Select(element =>
                EmitCoerced(element, target.Type)));
            return $"{EmittedTypeNames.TrulicList}.Of<{type}>({coerced})";
        }
        var elements = string.Join(", ", list.Elements.Select(Emit));
        if (list.Elements.Count > 0 && list.Elements.All(IsIntegerLiteralShaped))
            return $"{EmittedTypeNames.TrulicList}.Of<long>({elements})";
        return ListElementOf(_typeAnalysis?.Typed.TypeOf(list)) is { } element
            ? $"{EmittedTypeNames.TrulicList}.Of<{CommonEmitter.ResolveType(element)}>({elements})"
            : $"{EmittedTypeNames.TrulicList}.Of({elements})";
    }

    private static bool IsIntegerLiteralShaped(AstNode element) =>
        Analysis.Binding.ExpressionTypes.IsIntegerLiteralSeed(element);

    private static string MapRoundingMode(string mode) => mode switch
    {
        "HalfUp" or "HalfEven" or "HalfDown" or "Truncate"
            or "Floor" or "Ceiling" or "Away" => $"{EmittedTypeNames.TrulicRounding}.{mode}",
        _ => throw new InvalidOperationException($"Unknown rounding mode '{mode}'."),
    };

    private static string EmitRounded(RoundedExpr rounded)
    {
        var mode = MapRoundingMode(rounded.RoundingMode);
        var value = $"((global::Trulic.Runtime.Rational)({ScalarRead(OperandType(rounded.Operand), Emit(rounded.Operand))}))";
        return rounded.Increment is { } increment
            ? $"{value}.Round(((global::Trulic.Runtime.Rational)({Emit(increment)})), {mode})"
            : $"{EmittedTypeNames.TrulicMath}.Round({value}, {rounded.DecimalPlaces}, {mode})";
    }

    private static string? EmittedBaseName(AstNode node) =>
        _expressionTypes is { } types
        && types.TryGetValue(
            new Analysis.Binding.ExpressionTypes.ExpressionSite(node.Location, node.End), out var type)
        && _typeAnalysis?.ResolveBaseType(type)?.Base is { Identity: Analysis.BoundTypeIdentity.BuiltIn { Name: var name } }
            ? name
            : null;

    private static string EmitFieldAssignment(FieldAssignment fa)
    {
        var path = string.Join(".", fa.Path);
        return $"{path} = {Emit(fa.Value)}";
    }
}

internal sealed class UnlowerableMemberException(string member) : InvalidOperationException(
    $"Intrinsic member '{member}' reached the verbatim member lowering; every intrinsic "
    + "lowers through its owner or is refused in analysis (#1036).");
