using System.Collections.ObjectModel;
using System.Text;
using Trulic.Compiler.CoreIr;
using Trulic.Compiler.Lowering;
using Trulic.Compiler.Lowering.ConstructorPolicy;
using Trulic.Compiler.Naming;
using Trulic.Compiler.Syntax;

namespace Trulic.Compiler.CodeGen;

internal sealed partial class ExpressionEmitSession
{
    private readonly CodeGenSession _session;

    private CommonEmitContext Common => _session.Common;

    private BranchTableSession Branches => _session.Branches;

    internal ExpressionEmitSession(CodeGenSession session) => _session = session;

    private bool _emitBranchTracking;

    internal bool IsProductionEmit => _session.IsProductionEmit;

    private (string? Module, string Name)? _transitionOwner;

    internal IDisposable InTransitionOwner(string? moduleName, string ownerName)
    {
        var previous = _transitionOwner;
        _transitionOwner = (moduleName, ownerName);
        return new ScopeExit(() => _transitionOwner = previous);
    }

    private sealed class ScopeExit(Action onDispose) : IDisposable
    {
        public void Dispose() => onDispose();
    }

    public void ResetBranchCounter() => Branches.BranchIdCounter = 0;

    public bool BranchIdSessionActive => Branches.BranchIdSessionActive;

    public void SetBranchTrackingEnabled(bool enabled) => _emitBranchTracking = enabled;

    public bool BranchTrackingEnabled => _emitBranchTracking;

    private int NextBranchId() => Branches.NextBranchId();

    internal int RecordTransitionOutcome(SourceLocation location, SourceLocation? end, BranchSiteKind kind)
    {
        var id = NextBranchId();
        Branches.Record(new EmittedBranchSite(id, kind, location, [new BranchOutcome(0, location, end)]));
        return id;
    }

    private string? _sourceFile;

    public void SetSourceFile(string? path) => _sourceFile = path;

    private string LineDirective(SourceLocation location, string indent) =>
        _sourceFile is null || location.Line <= 0
            ? string.Empty
            : $"{indent}#line {location.Line} \"{EscapeLinePath(_sourceFile)}\"\n";

    public string ResetLineMapping(string indent) =>
        _sourceFile is null ? string.Empty : $"{indent}#line default\n";

    private bool _recordStatementLines;

    internal void SetStatementLineRecording(bool enabled) => _recordStatementLines = enabled;

    private string? _returnExitOpen;

    internal void SetReturnExit(string? open) => _returnExitOpen = open;

    internal string ReturnOperand(string value) =>
        _returnExitOpen is null ? value : $"{_returnExitOpen}{value})";

    private string StatementLineStore(SourceLocation location, string indent) =>
        _recordStatementLines && location.Line > 0
            ? $"{ResetLineMapping(indent)}{indent}__line = {location.Line};\n"
            : string.Empty;

    private static string EscapeLinePath(string path) =>
        path.Replace("\\", "\\\\").Replace("\"", "\\\"");

    private string RecordBranchCall(int branchId, int outcomeId, string indent) =>
        _emitBranchTracking
            ? $"{ResetLineMapping(indent)}{indent}{EmittedTypeNames.VerificationContext}.RecordBranch({branchId}, {outcomeId});\n"
            : string.Empty;

    private IReadOnlyDictionary<CoreLocal, int>? _bindingIds;

    /// <summary>Records each local that <paramref name="ids"/> numbers, or none when it is null.</summary>
    public void SetBindingTracking(IReadOnlyDictionary<CoreLocal, int>? ids) => _bindingIds = ids;

    private Analysis.ModuleAnalysis? _typeAnalysis;

    /// <summary>Resolves the types the written values carry with <paramref name="analysis"/>.</summary>
    internal void SetTypes(Analysis.ModuleAnalysis? analysis) => _typeAnalysis = analysis;

    private IReadOnlyDictionary<string, string>? _boundTypeNamespaces;

    internal void SetBoundTypeNamespaces(
        IReadOnlyDictionary<string, string>? namespaces) =>
        _boundTypeNamespaces = namespaces;

    private string? _rejectsSourceName;

    internal void SetRejectsSourceName(string? name) => _rejectsSourceName = name;

    private static string FormatTemporal(string shape, string receiver, string? argument = null) =>
        string.Format(
            System.Globalization.CultureInfo.InvariantCulture, shape, receiver, argument ?? "");

    private IReadOnlyCollection<string>? _namesOwnedInCSharp;

    public void SetBuiltInNamesOwnedInCSharp(IReadOnlyCollection<string>? names) =>
        _namesOwnedInCSharp = names;

    private string MapVariantOwner(string ownerName) =>
        _variantOwnerCSharpNames is not null
        && _variantOwnerCSharpNames.TryGetValue(ownerName, out var resolved)
            ? resolved
            : HostTypeMapping.MapVariantOwner(ownerName, _namesOwnedInCSharp);

    private Dictionary<string, string>? _variantOwnerCSharpNames;

    internal void SetVariantOwnerCSharpNames(Dictionary<string, string>? names) =>
        _variantOwnerCSharpNames = names;

    internal Dictionary<string, string> BuildVariantOwnerCSharpNames(
        Analysis.VariantDomainIndex index) =>
        index.Domains
            .Concat(index.AliasRejections)
            .Select(domain => domain.Name)
            .Distinct(StringComparer.Ordinal)
            .ToDictionary(
                name => name,
                name => (index.DomainOf(name) ?? index.AliasRejectionsOf(name))?.DeclaringModule is { } declaringModule
                    ? Common.ResolveEmissionTypeName(declaringModule, name)
                    : Common.ResolveTypeName(name),
                StringComparer.Ordinal);

    /// <summary>The C# spelling of the type <paramref name="type"/> resolves to below its aliases.</summary>
    internal string ResolveBaseType(Hir.BoundTypeRef type) =>
        _typeAnalysis is not null && type.Type is { } bound && _typeAnalysis.ResolveBaseType(bound) is { } resolved
            ? Common.SpellBoundType(resolved.Base, BoundTypeNamespace)
            : Common.ResolveType(type);

    internal const string UntypedFragment = "var";

    private readonly record struct ErrorChannel(
        string TypeName, string? DeclaringModule, Analysis.ChannelSet? Channels = null);

    private Dictionary<string, ErrorChannel>? _visibleRejects;

    private Analysis.VariantDomainIndex? _emittingDomains;

    private Analysis.RejectionScope? _emittingScope;

    internal void SetCalleeScope(
        Hir.BoundModule hir,
        IReadOnlyList<Syntax.ParsedModule>? allModules,
        IReadOnlyDictionary<string, Syntax.ParsedModule>? moduleLookup)
    {
        var emittingModule = hir.Syntax;
        var rejects = new Dictionary<string, ErrorChannel>(StringComparer.Ordinal);
        var domainsByModule = new Dictionary<string, Analysis.VariantDomainIndex>(StringComparer.Ordinal);

        Analysis.VariantDomainIndex DomainsOf(Syntax.ParsedModule module)
        {
            if (!domainsByModule.TryGetValue(module.Name, out var index))
            {
                index = Analysis.VariantDomains.BuildIndex(module, allModules, moduleLookup);
                domainsByModule[module.Name] = index;
            }
            return index;
        }

        void Record(string name, Analysis.ChannelSet channels, Analysis.VariantDomainIndex domains)
        {
            if (channels.IsEmpty || rejects.ContainsKey(name))
                return;
            var typeName = channels.Entries[0].Spelling;
            rejects[name] = new ErrorChannel(typeName, domains.DomainOf(typeName)?.DeclaringModule, channels);
        }

        var ownDomains = DomainsOf(emittingModule);
        foreach (var fn in hir.DeclarationsOf<Hir.BoundFunctionDecl>())
            Record(fn.Name, fn.ChannelsIn(ownDomains), ownDomains);

        var lookup = moduleLookup ?? (allModules is not null ? Analysis.ModuleVisibility.BuildModuleLookup(allModules) : null);
        if (lookup is not null)
        {
            foreach (var import in hir.Imports)
            {
                if (!lookup.TryGetValue(import.Module, out var imported) || ReferenceEquals(imported, emittingModule))
                    continue;
                var filter = import.Types.Length > 0
                    ? new HashSet<string>(import.Types, StringComparer.Ordinal)
                    : null;
                var importedDomains = DomainsOf(imported);
                foreach (var entry in Analysis.ModuleVisibility.DeclaredNamesIn(imported))
                {
                    if (entry.Kind is not null
                        || (filter is not null && !filter.Contains(entry.Name))
                        || hir.Analysis.FunctionIn(imported.Name, entry.Name) is not { } declared
                        || !declared.Visibility.IsImportable())
                        continue;
                    Record(declared.Name, declared.ChannelsIn(importedDomains), importedDomains);
                }
            }
        }

        _visibleRejects = rejects;
        _emittingDomains = ownDomains;
        _emittingScope = new Analysis.RejectionScope(
            _emittingDomains,
            Analysis.ImportBindings.For(emittingModule, lookup));
        _emittingModuleName = emittingModule.Name;
    }

    private int _seqTempCounter;

    private int _matchTempCounter;

    private string NextSeqTemp() => $"__seq{_seqTempCounter++}";

    private string NextMatchTemp(string role) =>
        $"@__trulic_match_{role}{_matchTempCounter++}";

    public string EmitBindingRecord(CoreLocal local, string csharpName, string csharpType, System.Collections.Immutable.ImmutableArray<Hir.BoundTag> tags, string indent)
    {
        if (_bindingIds is null || !_bindingIds.TryGetValue(local, out var id)) return string.Empty;
        var metadata = tags.IsEmpty ? "" : ", new string[] { " +
            string.Join(", ", tags.Select(tag => $"\"{tag.Name}\"")) + " }" + (_session.Hides(tags) ? ", true" : "");
        // A fragment with no typed table leaves the record's type to the host too.
        var typeArgument = csharpType == UntypedFragment ? "" : $"<{csharpType}>";
        return $"{ResetLineMapping(indent)}{indent}{EmittedTypeNames.VerificationContext}.RecordBinding{typeArgument}"
            + $"({id}, \"{CSharpSpelling.EscapeStringLiteral(local.SourceName)}\", {csharpName}{metadata});\n";
    }

    private string? NumericPayloadConversion(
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
        var hostTarget = Common.MapType(to);
        return string.Equals(Common.MapType(from), hostTarget, StringComparison.Ordinal)
            ? null
            : $"checked(({hostTarget})({value}))";
    }

    private static string Unwrapped(string read) =>
        System.Text.RegularExpressions.Regex.IsMatch(read, @"^@?[A-Za-z_][\w.@]*$") ? $"{read}.Value" : $"({read}).Value";

    private string EmitLength(string receiver, Analysis.BoundType? receiverType)
    {
        if (BuiltInNameOf(receiverType) == "Set") return $"((long)({receiver}).Length)";
        var types = CollectionTypes.Of(this, receiverType);
        var arguments = types.Key is not null ? $"<{types.Key}, {types.Value}>"
            : types.Element is not null && !types.Text ? $"<{types.Element}>"
            : "";
        return $"{EmittedTypeNames.TrulicString}.Length{arguments}({receiver})";
    }

    private sealed record CollectionTypes(string? Element, string? Key, string? Value, bool Text)
    {
        public static readonly CollectionTypes None = new(null, null, null, false);

        public static CollectionTypes Of(ExpressionEmitSession session, Analysis.BoundType? type)
        {
            if (type is null || session._typeAnalysis?.ResolveBaseType(type)?.Base is not { } resolved)
                return None;
            return resolved switch
            {
                { Identity: Analysis.BoundTypeIdentity.BuiltIn { Name: "List" }, TypeArguments: [var element] } =>
                    new(session.Common.ResolveType(element), null, null, false),
                { Identity: Analysis.BoundTypeIdentity.BuiltIn { Name: "Map" }, TypeArguments: [var key, var value] } =>
                    new($"{EmittedFrameworkTypeNames.KeyValuePair}<{session.Common.ResolveType(key)}, {session.Common.ResolveType(value)}>",
                        session.Common.ResolveType(key), session.Common.ResolveType(value), false),
                { Identity: Analysis.BoundTypeIdentity.BuiltIn { Name: "String" } } => new("string", null, null, true),
                _ => None,
            };
        }
    }

    private sealed record IntrinsicTypes(
        CollectionTypes Receiver, string? Result, string? ResultElement, string? SelectorResult,
        Analysis.BoundType? ResultType = null, string? OtherElement = null)
    {
        public static readonly IntrinsicTypes None = new(CollectionTypes.None, null, null, null);

        public string? HostResultElement => Receiver.Text ? null : ResultElement ?? Receiver.Element;

        public string ArgumentsOf(string hostMember, int argumentCount)
        {
            var e = Receiver.Element;
            string?[] arguments = hostMember switch
            {
                ".Select" => [e, ResultElement],
                ".GroupBy" => [SelectorResult],
                ".Zip" => [OtherElement, SelectorResult],
                ".Where" or ".Any" or ".All" or ".TrulicSum" or ".TrulicCount" => [e],
                ".TrulicSortBy" => argumentCount == 2 ? [e] : [e, SelectorResult],
                ".TrulicMinBy" or ".TrulicMaxBy" => [e, SelectorResult],
                ".TrulicKeys" or ".TrulicValues" => [Receiver.Key, Receiver.Value],
                ".Aggregate" => argumentCount == 2 ? [e, Result] : [e],
                _ => [],
            };
            return arguments.Length == 0 || arguments.Any(argument => argument is null)
                ? ""
                : $"<{string.Join(", ", arguments)}>";
        }
    }

    private string EmitTextProjection(string receiver, Analysis.BoundType? receiverType)
    {
        var method = receiverType is not null
                     && _typeAnalysis?.ResolvedDeclarationOf(receiverType)?.Kind == Analysis.TypeDeclarationKind.Enum
            ? "OfEnum"
            : "Of";
        return method == "OfEnum"
            ? $"{EmittedTypeNames.TrulicText}.OfEnum<{Common.ResolveType(_typeAnalysis!.ResolveBaseType(receiverType!)?.Base ?? receiverType!)}>({receiver})"
            : $"{EmittedTypeNames.TrulicText}.{method}({receiver})";
    }

    private static string Unexpected(string error) =>
        $"throw new {EmittedFrameworkTypeNames.InvalidOperationException}(\"Unexpected rejection: \" + {error})";

    internal static string EmitIntegerLiteral(string raw)
    {
        if (string.Equals(raw, "-9223372036854775808", System.StringComparison.Ordinal))
            return "long.MinValue";
        return long.TryParse(raw, out var value)
               && (value > int.MaxValue || value < int.MinValue)
            ? raw + "L"
            : raw;
    }

    private string? ThroughAliases(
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
                    converted = $"({Common.SpellBoundType(target.AliasPath[i], BoundTypeNamespace)})({converted})";
                return converted;
            }
        }
        return null;
    }

    private string WidenedNumber(
        string value, Analysis.BoundType? source, Analysis.BoundType? target, int landings) =>
        landings == 0
        && source is { Identity: Analysis.BoundTypeIdentity.BuiltIn, TypeArguments.Count: 0 }
        && target is { Identity: Analysis.BoundTypeIdentity.BuiltIn, TypeArguments.Count: 0 }
        && !SameHostType(source, target)
            ? $"(({Common.SpellBoundType(target, BoundTypeNamespace)})({value}))"
            : value;

    private static bool IsContainerType(Analysis.BoundType? type) =>
        type is { Identity: Analysis.BoundTypeIdentity.BuiltIn, TypeArguments.Count: > 0 };

    private bool SameHostType(Analysis.BoundType source, Analysis.BoundType target) =>
        source.Identity is Analysis.BoundTypeIdentity.BuiltIn
        && target.Identity is Analysis.BoundTypeIdentity.BuiltIn
        && string.Equals(
            Common.SpellBoundType(source, BoundTypeNamespace),
            Common.SpellBoundType(target, BoundTypeNamespace),
            StringComparison.Ordinal);

    internal string? ConvertComparisonValue(string value, Analysis.BoundType source, Analysis.BoundType target) =>
        _typeAnalysis is { } analysis ? ConvertContainerValue(value, source, target, analysis, depth: 0) : null;

    private string? ConvertContainerValue(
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
            var from = Common.ResolveType(source);
            var function = $"{EmittedFrameworkTypeNames.Func}<{from}, {Common.ResolveType(target)}>";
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

    private string? ConvertContainerLayer(
        string value,
        Analysis.BoundType source,
        Analysis.BoundType target,
        Analysis.ModuleAnalysis analysis,
        int depth,
        Dictionary<string, Recursion> converting)
    {
        if (analysis.UnionOfCase(source) is { } union)
            return ConvertContainerValue($"(({Common.SpellBoundType(union, BoundTypeNamespace)})({value}))", union, target, analysis, depth, converting);
        var sourceResolution = analysis.ResolveBaseType(source);
        var targetResolution = analysis.ResolveBaseType(target);
        var sourceBase = sourceResolution?.Base;
        var targetBase = targetResolution?.Base;
        if ((depth > 0 || IsContainerType(sourceBase)) && TypeUnionAt(target) is { } at
            && Analysis.Binding.ConversionLattice.ElementCase(source, target, analysis) is { } caseType
            && ConvertContainerValue(value, source, caseType, analysis, depth, converting) is { } entered)
        {
            return LandUpThePath(ToCaseValue(entered, at.Union, Analysis.UnionCases.NameOf(caseType.Name)), targetResolution!);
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
                return $"(({Common.SpellBoundType(target, BoundTypeNamespace)})({converted}))";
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
            var from = Common.ResolveType(sourceElement);
            var to = Common.ResolveType(targetElement);
            return $"{EmittedTypeNames.TrulicList}.From<{to}>(({value}).Select<{from}, {to}>(({from} {item}) => {element}))";
        }
        if (sourceName == "Option" && sourceBase.TypeArguments is [var sourcePayload]
            && targetBase.TypeArguments is [var targetPayload]
            && (EnterPayloadCase(item, sourcePayload, targetPayload, analysis, depth, converting)
                ?? ConvertContainerValue(item, sourcePayload, targetPayload, analysis, depth + 1, converting)) is { } payload)
        {
            return $"({value}).Map<{Common.ResolveType(targetPayload)}>(({Common.ResolveType(sourcePayload)} {item}) => {payload})";
        }
        if (sourceName == "Map"
            && sourceBase.TypeArguments is [var sourceKey, var sourceValue]
            && targetBase.TypeArguments is [var targetKey, var targetValue]
            && ConvertContainerValue($"{item}.Key", sourceKey, targetKey, analysis, depth + 1, converting) is { } key
            && ConvertContainerValue($"{item}.Value", sourceValue, targetValue, analysis, depth + 1, converting) is { } mapped)
        {
            var to = $"({Common.ResolveType(targetKey)}, {Common.ResolveType(targetValue)})";
            var entry = $"{EmittedFrameworkTypeNames.KeyValuePair}<{Common.ResolveType(sourceKey)}, {Common.ResolveType(sourceValue)}>";
            return $"{EmittedTypeNames.TrulicMap}.Of<"
                + $"{Common.SpellBoundType(targetKey, BoundTypeNamespace)}, "
                + $"{Common.SpellBoundType(targetValue, BoundTypeNamespace)}>("
                + $"({value}).Select<{entry}, {to}>(({entry} {item}) => ({key}, {mapped})).ToArray<{to}>())";
        }
        if (sourceName == "Result"
            && sourceBase.TypeArguments is [var sourceSuccess, var sourceError]
            && targetBase.TypeArguments is [var targetSuccess, var targetError]
            && ConvertContainerValue(item, sourceSuccess, targetSuccess, analysis, depth + 1, converting) is { } success
            && ConvertContainerValue(item, sourceError, targetError, analysis, depth + 1, converting) is { } error)
        {
            var arms = $"{Common.ResolveType(targetSuccess)}, {Common.ResolveType(targetError)}";
            return $"({value}).Match<{EmittedTypeNames.Result}<{arms}>>("
                + $"({Common.ResolveType(sourceSuccess)} {item}) => {EmittedTypeNames.Result}.Ok<{arms}>({success}), "
                + $"({Common.ResolveType(sourceError)} {item}) => {EmittedTypeNames.Result}.Error<{arms}>({error}))";
        }
        return null;
    }

    private string? RebuildInstance(
        string value,
        Analysis.BoundType source,
        Analysis.BoundType target,
        Analysis.ModuleAnalysis analysis,
        int depth,
        Dictionary<string, Recursion> converting)
    {
        var held = $"__instance{depth}";
        var from = Common.SpellBoundType(source, BoundTypeNamespace);
        var to = Common.SpellBoundType(target, BoundTypeNamespace);
        string? Fields(
            string receiver, IReadOnlyList<string> names, Func<int, Analysis.BoundType, Analysis.BoundType?> typeAt, bool named)
        {
            var parts = new List<string>(names.Count);
            for (var i = 0; i < names.Count; i++)
            {
                if (typeAt(i, source) is not { } from
                    || typeAt(i, target) is not { } at
                    || ConvertContainerValue($"{receiver}.{names[i]}", from, at, analysis, depth + 1, converting) is not { } part)
                    return null;
                parts.Add(named ? $"{names[i]}: {part}" : part);
            }
            return string.Join(", ", parts);
        }
        var declaration = analysis.DeclarationOf(target);
        if (declaration is { IsRecord: true })
        {
            var recordFields = declaration.FieldNames;
            var fields = Fields(held, recordFields, (i, instance) => analysis.MemberTypeOf(instance, recordFields[i]), named: true);
            return fields is null ? null : $"(({value}) switch {{ {from} {held} => new {to}({fields}) }})";
        }
        if (declaration is not { Kind: Analysis.TypeDeclarationKind.Union } union)
            return null;
        var cases = union.CaseNames;
        bool Bare(string caseName) => union.CaseFieldNames(caseName)!.Count == 0;
        string? Payload(string receiver, string caseName)
        {
            var payload = analysis.CaseFieldsOf(union, caseName)!;
            return Fields(receiver, [.. payload.Select(field => field.Name)], (i, instance) => payload[i].Type is { } declared
                ? analysis.Instantiated(declared, instance) : null, named: false);
        }
        if (union.TypeCaseCount > 0)
        {
            var typeCases = analysis.TypeCaseTypesOf(union);
            var chain = $"throw new {EmittedFrameworkTypeNames.InvalidOperationException}()";
            for (var i = cases.Count - 1; i >= 0; i--)
            {
                var variant = cases[i];
                var record = $"{from}.{ReservedMemberNames.InlineVariantsHolder}.{variant}";
                var item = $"__variant{depth}_{i}";
                if (Bare(variant))
                {
                    chain = $"{held}.TryGet(out {record} _) ? {to}.{variant} : {chain}";
                    continue;
                }
                if (Payload(item, variant) is not { } payload)
                    return null;
                chain = $"{held}.TryGet(out {record} {item}) ? {to}.{variant}({payload}) : {chain}";
            }
            for (var i = typeCases.Count - 1; i >= 0; i--)
            {
                var item = $"__case{depth}_{i}";
                if (typeCases[i] is not { } declared
                    || analysis.Instantiated(declared, source) is not { } fromCase
                    || analysis.Instantiated(declared, target) is not { } toCase
                    || ConvertContainerValue(item, fromCase, toCase, analysis, depth + 1, converting) is not { } entered)
                    return null;
                chain = $"{held}.TryGet(out {Common.SpellBoundType(fromCase, BoundTypeNamespace)} {item}) ? new {to}({entered}) : {chain}";
            }
            return $"(({value}) switch {{ {from} {held} => {chain} }})";
        }
        var arms = new List<string>(cases.Count + 1);
        foreach (var variant in cases)
        {
            var record = $"{from}.{ReservedMemberNames.InlineVariantsHolder}.{variant}";
            if (Bare(variant))
            {
                arms.Add($"{record} => {to}.{variant}");
                continue;
            }
            if (Payload(held, variant) is not { } payload)
                return null;
            arms.Add($"{record} {held} => {to}.{variant}({payload})");
        }
        arms.Add($"_ => throw new {EmittedFrameworkTypeNames.InvalidOperationException}()");
        return $"(({value}) switch {{ {string.Join(", ", arms)} }})";
    }

    private string? EnterPayloadCase(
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
            ? ToCaseValue(entered, at.Union, Analysis.UnionCases.NameOf(caseType.Name))
            : null;

    private string ScalarRead(Analysis.BoundType? type, string emitted) =>
        _typeAnalysis is { } analysis && type is not null
        && analysis.ResolveBaseType(type) is
            { AliasHops: > 0 and var hops, Base: { Identity: Analysis.BoundTypeIdentity.BuiltIn, TypeArguments.Count: 0 } }
            ? UnwrapAlias(emitted, hops)
            : emitted;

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
        new(".union", ".Union", MemberLoweringRoute.Native, MemberContractOwner.Other),
        new(".intersect", ".Intersect", MemberLoweringRoute.Native, MemberContractOwner.Other),
        new(".except", ".Except", MemberLoweringRoute.Native, MemberContractOwner.Other),
        new(".isSubsetOf", ".IsSubsetOf", MemberLoweringRoute.Native, MemberContractOwner.Other),
        new(".concat", ".Concat", MemberLoweringRoute.Native, MemberContractOwner.CollectionOperation),
        new(".zip", ".Zip", MemberLoweringRoute.Native, MemberContractOwner.CollectionOperation),
        new(".groupBy", ".GroupBy", MemberLoweringRoute.Native, MemberContractOwner.CollectionOperation),
        new(".Entries", ".Entries", MemberLoweringRoute.Native, MemberContractOwner.CollectionOperation),
        new(".indexOf", ".IndexOf", MemberLoweringRoute.Native, MemberContractOwner.Other),
        new(".IsAsciiDigit", null, MemberLoweringRoute.Native, MemberContractOwner.IntrinsicSignature),
        new(".IsAsciiLetter", null, MemberLoweringRoute.Native, MemberContractOwner.IntrinsicSignature),
        new(".IsAsciiLetterOrDigit", null, MemberLoweringRoute.Native, MemberContractOwner.IntrinsicSignature),
        new(".IsAsciiHexDigit", null, MemberLoweringRoute.Native, MemberContractOwner.IntrinsicSignature),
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
        new(".all", ".All", MemberLoweringRoute.Scalar, MemberContractOwner.CollectionOperation),
        new(".sum", ".TrulicSum", MemberLoweringRoute.Scalar, MemberContractOwner.CollectionOperation),
        new(".count", ".TrulicCount", MemberLoweringRoute.Scalar, MemberContractOwner.CollectionOperation),
        new(".min", ".TrulicMinBy", MemberLoweringRoute.Scalar, MemberContractOwner.CollectionOperation),
        new(".max", ".TrulicMaxBy", MemberLoweringRoute.Scalar, MemberContractOwner.CollectionOperation),
        new(".FirstOrNone", ".First", MemberLoweringRoute.Option, MemberContractOwner.IntrinsicSignature),
        new(".LastOrNone", ".Last", MemberLoweringRoute.Option, MemberContractOwner.IntrinsicSignature),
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

    private static string LowerIntrinsicConstructor(IntrinsicConstructorKind kind, IReadOnlyList<string> args) => kind switch
    {
        IntrinsicConstructorKind.ListRange => $"{EmittedTypeNames.TrulicList}.Range({args[0]}, {args[1]})",
        IntrinsicConstructorKind.IntegerTryParse => $"{EmittedTypeNames.TrulicString}.TryParseInteger({args[0]})",
        IntrinsicConstructorKind.DecimalTryParse => $"{EmittedTypeNames.TrulicString}.TryParseDecimal({args[0]})",
        IntrinsicConstructorKind.ListRepeat => $"{EmittedTypeNames.TrulicList}.Repeat({args[0]}, {args[1]})",
        IntrinsicConstructorKind.BytesFromHex => $"{EmittedTypeNames.TrulicBytes}.FromHex({SoleArgument(args)})",
        IntrinsicConstructorKind.BytesFromString => $"{EmittedTypeNames.TrulicBytes}.FromUtf8({SoleArgument(args)})",
        IntrinsicConstructorKind.ZoneFixedOffset => $"{EmittedTypeNames.Zone}.FixedOffset({args[0]}, {args[1]})",
        IntrinsicConstructorKind.ZoneOf => $"{EmittedTypeNames.Zone}.Named({args[0]})",
        IntrinsicConstructorKind.CalendarDurationOf => $"{EmittedTypeNames.CalendarDuration}.Of({args[0]}, {args[1]}, {args[2]})",
        IntrinsicConstructorKind.CalendarDurationYears => $"{EmittedTypeNames.CalendarDuration}.OfYears({args[0]})",
        IntrinsicConstructorKind.CalendarDurationMonths => $"{EmittedTypeNames.CalendarDuration}.OfMonths({args[0]})",
        IntrinsicConstructorKind.CalendarDurationDays => $"{EmittedTypeNames.CalendarDuration}.OfDays({args[0]})",
        _ => throw new InvalidOperationException($"Unhandled intrinsic constructor kind: {kind}"),
    };

    private static string SoleArgument(IReadOnlyList<string> args) => args.Count == 1 ? args[0] : "";

    private static string CallbackReceiver(MemberLowering lowering, string receiver, CollectionTypes types) =>
        lowering.Route != MemberLoweringRoute.Native
        && Analysis.IntrinsicCallSignatures.CollectionOperation(lowering.Suffix.Substring(1)) is
            { CallbackKind: not Analysis.CollectionCallbackKind.None }
            ? types is { Element: { } element, Text: false }
                ? $"{EmittedTypeNames.TrulicSequence}.Elements<{element}>({receiver})"
                : $"{EmittedTypeNames.TrulicSequence}.Elements({receiver})"
            : receiver;

    private static bool GivesEveryElement(string member, int index) =>
        Analysis.IntrinsicCallSignatures.CollectionOperation(member) is
            { ResultKind: Analysis.CollectionResultKind.LambdaList, ResultArgumentIndex: var callback }
        && callback == index;

    private Analysis.BoundType? ListElementOf(Analysis.BoundType? slot) =>
        slot is not null
        && _typeAnalysis is { } analysis
        && analysis.ResolveBaseType(slot)?.Base is
            { Identity: Analysis.BoundTypeIdentity.BuiltIn { Name: "List" }, TypeArguments: [{ } element] }
            ? element
            : null;

    private string? BoundTypeNamespace(string moduleName) =>
        _boundTypeNamespaces is { } namespaces
        && namespaces.TryGetValue(moduleName, out var resolved)
            ? resolved
            : null;

    private string EmitOptionWrapped(string receiver, string method, string? element)
    {
        var sequence = NextSeqTemp();
        if (element is null)
            return $"({receiver} is var {sequence} && global::System.Linq.Enumerable.Any({sequence}) "
                + $"? {EmittedTypeNames.Option}.Some(global::System.Linq.Enumerable.{method}({sequence})) : default)";
        return $"({receiver} is {EmittedFrameworkTypeNames.IEnumerable}<{element}> {sequence} && global::System.Linq.Enumerable.Any<{element}>({sequence}) "
            + $"? {EmittedTypeNames.Option}.Some<{element}>(global::System.Linq.Enumerable.{method}<{element}>({sequence})) : default)";
    }

    private static string UnwrapAlias(string value, int hops)
    {
        for (var i = 0; i < hops; i++) value = $"({value}).Value";
        return value;
    }

    private string LandUpThePath(string value, Analysis.ResolvedBoundType resolution)
    {
        for (var i = resolution.AliasPath.Count - 2; i >= 0; i--)
            value = LandAt(resolution.AliasPath[i], value);
        return value;
    }

    private string RewrapAlias(string value, Analysis.ResolvedBoundType resolution)
    {
        for (var i = resolution.AliasPath.Count - 2; i >= 0; i--)
            value = $"({Common.SpellBoundType(resolution.AliasPath[i], BoundTypeNamespace)})({value})";
        return value;
    }

    /// <summary>The statement that adds the events a handled subject emitted, when <paramref name="subjectEmits"/>
    /// holds and the body collects events.</summary>
    private string? HandlingIntentMergeStatement(bool subjectEmits, string subjectName) =>
        _intentsBagInScope && subjectEmits
            ? $"if (!{subjectName}.IsError) __intents.AddRange({subjectName}.Value.Intents);"
            : null;

    private static Analysis.BoundType MatchLocalResultType(Analysis.BoundType type) =>
        type is
        {
            Identity: Analysis.BoundTypeIdentity.BuiltIn { Name: "Result" },
            TypeArguments: [var success, _],
        }
            ? success
            : type;

    private (Analysis.BoundType Union, Analysis.VariantDomain Domain)? TypeUnionAt(Analysis.BoundType? target)
    {
        if (target is null || _typeAnalysis is not { } analysis
            || analysis.ResolveBaseType(target)?.Base is not { } union
            || analysis.VariantDomainOf(union, analysis.VariantInjectionScope()) is not { HasTypeCases: true } domain)
            return null;
        return (union, domain);
    }

    internal static string TypeUnionValuePattern(Analysis.BoundTypeDeclaration union, string casePattern) =>
        union.TypeCaseCount > 0 ? $"{{ Value: {casePattern} }}" : casePattern;

    internal string? TypeCaseValueType(Hir.BoundTypeRef union, string caseName) => TypeCaseValueType(union.Type, caseName);

    /// <summary>The type the case <paramref name="caseName"/> of the union named <paramref name="union"/> holds.</summary>
    internal string? TypeCaseValueType(string union, string caseName) => TypeCaseValueType(_typeAnalysis?.BindTypeNamed(union), caseName);

    private string? TypeCaseValueType(Analysis.BoundType? bound, string caseName)
    {
        if (_typeAnalysis is not { } analysis
            || bound is null
            || analysis.CaseTypeOf(bound, caseName, analysis.VariantInjectionScope()) is not { } caseType
            || caseType.Identity is Analysis.BoundTypeIdentity.Case)
            return null;
        return Common.SpellBoundType(caseType, BoundTypeNamespace);
    }

    internal Analysis.BoundTypeDeclaration? UnionDeclarationOf(Hir.BoundTypeRef union) =>
        _typeAnalysis is { } analysis && union.Type is { } bound
            && analysis.ResolvedDeclarationOf(bound) is { Kind: Analysis.TypeDeclarationKind.Union } declaration
            ? declaration
            : null;

    internal string? CaseHoldingPattern(Analysis.BoundType union, string caseName, string binder, Analysis.ModuleAnalysis? scope = null)
    {
        if ((scope ?? _typeAnalysis) is not { } analysis
            || analysis.ResolveBaseType(union)?.Base is not { } resolved
            || analysis.VariantDomainOf(resolved, analysis.VariantInjectionScope()) is not { } domain
            || analysis.CaseTypeOf(
                resolved, domain.CaseName(caseName), analysis.VariantInjectionScope()) is not { } caseType
            || analysis.ResolvedDeclarationOf(resolved) is not { Kind: Analysis.TypeDeclarationKind.Union } declaration)
            return null;
        var held = $"{Common.SpellBoundType(caseType, BoundTypeNamespace)} {binder}";
        return declaration.TypeCaseCount > 0
            ? $"{Common.SpellBoundType(resolved, BoundTypeNamespace)} {TypeUnionValuePattern(declaration, held)}"
            : held;
    }

    private static string FormatLongPatternLiteral(System.Numerics.BigInteger value) =>
        value == long.MinValue
            ? "long.MinValue"
            : value.ToString(System.Globalization.CultureInfo.InvariantCulture) + "L";

    private string? PatternNumericType(Analysis.BoundType? target)
    {
        var name = target is null
            ? null
            : _typeAnalysis?.ResolveBaseType(target)?.Base.Name.Head ?? target.Name.Head;
        return name is not null && Analysis.Binding.ConversionLattice.IsNumeric(name) ? name : null;
    }

    private int _scalarPatternCounter;

    private string EmitScalarMember(string receiver, Analysis.BoundType scalar, string member) =>
        Analysis.TemporalMembers.Of(scalar.Name.Head, member) is { Arity: 0 } temporal
            ? FormatTemporal(temporal.Shape, receiver)
            : member switch
            {
                "Length" => EmitLength(receiver, scalar),
                "Text" => EmitTextProjection(receiver, scalar),
                _ => throw new InvalidOperationException(
                    $"a pattern reads no member `{member}` of a `{scalar.Name.Head}`"),
            };
}

internal sealed class UnlowerableMemberException(string member) : InvalidOperationException(
    $"Intrinsic member '{member}' reached the verbatim member lowering; every intrinsic "
    + "lowers through its owner or is refused in analysis (#1036).");
